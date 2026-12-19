using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using PhotonVR.Core;
using UnityEngine;
using UnityEngine.Video;

namespace PhotonVR.Playback
{
    /// <summary>
    /// Path A Playback Backend (Section 5.1 + Round 4 Q1/Q2): Unity VideoPlayer -> pooled RenderTexture.
    /// - Zero CPU readback, directly sampleable by SpatialVideoScreen and AmbientLightSampler.
    /// - Strictly seals stale native prepare/frame/error callbacks across rapid switching & retries.
    /// - Reuses a bounded 2-slot RenderTexture pool across portrait/landscape transitions.
    /// - Separates FirstFrameSubmitted (decoder callback) from FirstFrameDisplayed (first render-tick commit).
    /// </summary>
    [RequireComponent(typeof(VideoPlayer))]
    [RequireComponent(typeof(AudioSource))]
    public sealed class UnityVideoPlayerBackend : MonoBehaviour, IPlaybackBackend
    {
        [Header("Path A Settings")]
        [SerializeField] private float prepareTimeoutSeconds = 15.0f;
        [SerializeField] private float firstFrameWatchdogSeconds = 6.0f;
        [SerializeField] private int maxRenderTextureDimension = 1920;

        private const int MaxPooledRenderTextures = 2;

        private VideoPlayer _videoPlayer;
        private AudioSource _audioSource;
        private VideoPlayer _standby;
        private AudioSource _standbyAudio;
        private MediaItem _standbyItem;
        private float _standbyDeadline;
        private bool _standbyFailed;
        public int PreloadHits { get; private set; }
        public bool NextPrepared => _standbyItem != null && !_standbyFailed && _standby != null && _standby.isPrepared;
        private RenderTexture _renderTexture;
        private readonly List<RenderTexture> _rtPool = new List<RenderTexture>(MaxPooledRenderTextures);

        private long _activeRequestId = -1;
        private long _boundPreparedRequestId = -1;
        private long _pendingRenderCommitRequestId = -1;
        private string _boundTargetUrl = "";
        private MediaItem _activeItem;
        private CancellationTokenSource _deferredResolveCts;

        private bool _preparing;
        private bool _nativePlayerBound;
        private int _stopRequestedFrame = -1;
        private string _queuedUrl;
        private bool _awaitingFirstFrame;
        private float _prepareElapsed;
        private float _bindAt; // R18 load timing
        private float _firstFrameElapsed;
        private bool _firstFrameSubmitted;
        private bool _firstFrameReported;
        private long _lastFrameIndex = -1;
        private bool _hasNewFrameThisTick;
        private float _audioFadeElapsed = 1f;
        private const float AudioFadeDurationSec = 0.14f;

        public PlaybackTelemetry Telemetry { get; set; }
        public long LastAttemptRequestId { get { return _activeRequestId; } }
        public long LastRenderedFrameIndex { get { return _lastFrameIndex; } }
        public int RenderTextureAllocationCount { get; private set; }
        public int RenderTexturePoolHitCount { get; private set; }

        public string BackendName { get { return "PathA_UnityVideoPlayer_RenderTexture"; } }
        public PlaybackOutputType OutputType { get { return PlaybackOutputType.SampleableTexture; } }
        public bool CanSampleTexture { get { return _renderTexture != null; } }
        public bool HasRenderedFrameForCurrentVideo { get { return _firstFrameReported && _renderTexture != null; } }
        public RenderTexture OutputTexture { get { return _renderTexture; } }
        public bool HasNewFrameSinceLastConsume { get { return _hasNewFrameThisTick; } }

        private bool _isSeeking;
        private double _pendingSeekTargetSec;
        private float _pendingSeekElapsed;
        private const float MaxPendingSeekHoldSeconds = 2.2f;

        public double CurrentTimeSeconds
        {
            get
            {
                if (_isSeeking) return _pendingSeekTargetSec;
                return _videoPlayer != null ? _videoPlayer.time : 0.0;
            }
        }
        public double DurationSeconds { get { return _videoPlayer != null ? _videoPlayer.length : 0.0; } }
        public bool IsPlaying { get { return _videoPlayer != null && _videoPlayer.isPlaying; } }

        public event Action<long> Prepared;
        public event Action<long> FirstFrameSubmitted;
        public event Action<long> FirstFrameDisplayed;
        public event Action<long, int, int, int, float> VideoGeometryReady;
        public event Action<long, PlaybackErrorKind, string> PlaybackFailed;
        public event Action<long> PlaybackCompleted;
        public event Action<RenderTexture> RenderTextureChanged;

        private void Awake()
        {
            _videoPlayer = GetComponent<VideoPlayer>();
            _audioSource = GetComponent<AudioSource>();

            ConfigurePlayer(_videoPlayer, _audioSource);
            BindForeground();
        }

        private static void ConfigurePlayer(VideoPlayer player, AudioSource audio)
        {
            player.playOnAwake = false;
            player.isLooping = false;
            player.source = VideoSource.Url;
            player.renderMode = VideoRenderMode.RenderTexture;
            player.audioOutputMode = VideoAudioOutputMode.AudioSource;
            player.EnableAudioTrack(0, true);
            player.SetTargetAudioSource(0, audio);
            player.skipOnDrop = true;
            player.sendFrameReadyEvents = true;
            audio.playOnAwake = false;
            audio.spatialBlend = 0f;
        }

        private void BindForeground()
        {
            _videoPlayer.prepareCompleted += OnVideoPrepared;
            _videoPlayer.errorReceived += OnVideoError;
            _videoPlayer.loopPointReached += OnVideoCompleted;
            _videoPlayer.frameReady += OnVideoFrameReady;
            _videoPlayer.seekCompleted += OnVideoSeekCompleted;
        }

        // Only local files can use the spare decoder. A second HTTP player could interrupt
        // the foreground Range stream. Prepare without Play, a target texture or audible audio.
        public void PreloadLocal(MediaItem next)
        {
            if (!_firstFrameReported || !IsPlaying || _standbyFailed || _standbyItem != null || next == null ||
                string.IsNullOrEmpty(next.Uri) || !Path.IsPathRooted(next.Uri) || !File.Exists(next.Uri)) return;
            if (_standby == null)
            {
                var host = new GameObject("LocalVideoStandby");
                host.transform.SetParent(transform, false);
                _standbyAudio = host.AddComponent<AudioSource>();
                _standby = host.AddComponent<VideoPlayer>();
                ConfigurePlayer(_standby, _standbyAudio);
                _standby.errorReceived += OnStandbyError;
            }
            _standbyAudio.mute = true;
            _standbyAudio.volume = 0f;
            _standbyItem = next;
            _standbyDeadline = Time.unscaledTime + 4f;
            _standby.url = FormatUrl(next.Uri);
            _standby.Prepare();
        }

        private void OnStandbyError(VideoPlayer player, string message)
        {
            if (player == _standby && _standbyItem != null) _standbyFailed = true;
        }

        public void CancelLocalPreload()
        {
            if (_standbyItem == null) return;
            _standbyItem = null;
            if (_standby != null) _standby.Stop();
        }

        private bool PromoteStandby(string formatted)
        {
            if (!NextPrepared || _activeItem != _standbyItem || _standby.url != formatted) return false;
            UnbindForeground();
            _videoPlayer.targetTexture = null;
            _standby.errorReceived -= OnStandbyError;
            _standbyAudio.mute = _audioSource.mute;
            (_videoPlayer, _standby) = (_standby, _videoPlayer);
            (_audioSource, _standbyAudio) = (_standbyAudio, _audioSource);
            _standbyAudio.mute = true;
            _standbyAudio.volume = 0f;
            if (_standby.isPlaying) _standby.Stop();
            _standby.errorReceived += OnStandbyError;
            _standbyItem = null;
            BindForeground();
            PreloadHits++;
            OnVideoPrepared(_videoPlayer);
            return true;
        }

        private void Update()
        {
            if (_standbyItem != null && (_standbyFailed || (!NextPrepared && Time.unscaledTime >= _standbyDeadline)))
                CancelLocalPreload();
            // Let the input frame present first. All VideoPlayer calls stay on Unity's main thread.
            if (_stopRequestedFrame >= 0 && Time.frameCount != _stopRequestedFrame)
            {
                StopNativePlayer();
                string next = _queuedUrl;
                _queuedUrl = null;
                if (_preparing && next != null) BeginNativePrepare(next, _activeRequestId);
            }

            // Q0 + Q1.3: Commit FirstFrameDisplayed on the actual render tick when texture enters display,
            // strictly decoupled from decoder frameReady callback!
            if (_pendingRenderCommitRequestId > 0)
            {
                long commitReq = _pendingRenderCommitRequestId;
                _pendingRenderCommitRequestId = -1;
                if (commitReq == _activeRequestId && commitReq == _boundPreparedRequestId && !_firstFrameReported)
                {
                    _firstFrameReported = true;
                    Debug.Log("[PhotonR18] load firstFrame ms=" + Mathf.RoundToInt((Time.realtimeSinceStartup - _bindAt) * 1000f));
                    _awaitingFirstFrame = false;
                    _audioFadeElapsed = 0f;
                    if (Telemetry != null)
                    {
                        Telemetry.Record(TelemetryStage.FirstFrameRendered, commitReq, commitReq);
                    }
                    if (FirstFrameDisplayed != null)
                    {
                        FirstFrameDisplayed(commitReq);
                    }
                }
            }

            if (_audioSource != null && _audioFadeElapsed >= 0f && _audioFadeElapsed < AudioFadeDurationSec)
            {
                _audioFadeElapsed += Time.unscaledDeltaTime;
                _audioSource.volume = Mathf.Clamp01(_audioFadeElapsed / AudioFadeDurationSec);
            }

            if (_isSeeking)
            {
                _pendingSeekElapsed += Time.unscaledDeltaTime;
                double liveTime = _videoPlayer != null ? _videoPlayer.time : 0.0;
                if (Math.Abs(liveTime - _pendingSeekTargetSec) <= 1.25 || _pendingSeekElapsed >= MaxPendingSeekHoldSeconds)
                {
                    _isSeeking = false;
                }
            }

            if (_preparing)
            {
                _prepareElapsed += Time.unscaledDeltaTime;
                if (_prepareElapsed >= prepareTimeoutSeconds)
                {
                    long timedOutReq = _activeRequestId;
                    CancelActivePrepareInternal();
                    if (PlaybackFailed != null)
                    {
                        PlaybackFailed(timedOutReq, PlaybackErrorKind.PrepareTimeout, "视频准备超时 (" + prepareTimeoutSeconds + "s)");
                    }
                }
            }
            else if (_awaitingFirstFrame && _videoPlayer != null && _videoPlayer.isPlaying && Application.isFocused)
            {
                // Q1.3: First-frame watchdog runs ONLY while actively playing & focused (never false-timeouts while paused or unmounted!)
                _firstFrameElapsed += Time.unscaledDeltaTime;
                if (_firstFrameElapsed >= firstFrameWatchdogSeconds)
                {
                    long timedOutReq = _activeRequestId;
                    CancelActivePrepareInternal();
                    if (PlaybackFailed != null)
                    {
                        PlaybackFailed(timedOutReq, PlaybackErrorKind.PrepareTimeout, "视频首帧等待超时");
                    }
                }
            }
        }

        public bool ConsumeNewFrameFlag()
        {
            if (!_hasNewFrameThisTick)
            {
                return false;
            }
            _hasNewFrameThisTick = false;
            return true;
        }

        public Func<string, CancellationToken, System.Threading.Tasks.Task<string>> CacheUriResolverWithCancel { get; set; }
        public Func<string, System.Threading.Tasks.Task<string>> CacheUriResolver { get; set; }
        public Action<string> OnCancelForegroundCacheRequested { get; set; }

        public void Prepare(MediaItem item, long requestId)
        {
            if (_activeRequestId > 0) StopAudioImmediately();

            if (item == null || string.IsNullOrEmpty(item.Uri))
            {
                if (PlaybackFailed != null)
                {
                    PlaybackFailed(requestId, PlaybackErrorKind.FileCorrupted, "无效的视频路径");
                }
                return;
            }

            // Q1.3: Invalidate prior attempt BEFORE stopping VideoPlayer so any synchronous late callbacks are sealed!
            _activeRequestId = requestId;
            _boundPreparedRequestId = -1;
            _pendingRenderCommitRequestId = -1;
            _boundTargetUrl = "";
            _activeItem = item;
            _preparing = true;
            _awaitingFirstFrame = false;
            _isSeeking = false;
            _pendingSeekElapsed = 0f;
            _prepareElapsed = 0f;
            _firstFrameElapsed = 0f;
            _firstFrameSubmitted = false;
            _firstFrameReported = false;
            _lastFrameIndex = -1;
            _hasNewFrameThisTick = false;
            _audioFadeElapsed = -1f;
            if (_audioSource != null) _audioSource.volume = 0f;

            if (Telemetry != null)
            {
                Telemetry.Record(TelemetryStage.PrepareCalled, requestId, requestId);
                if (Telemetry.InjectNextPrepareTimeout)
                {
                    Telemetry.InjectNextPrepareTimeout = false;
                    _prepareElapsed = prepareTimeoutSeconds;
                    return;
                }
            }

            // Q2.1: If a previously resolved local cache file was evicted since metadata arrived, re-resolve by media ID!
            bool needsCacheResolve = item.Uri.StartsWith("douyincache://", StringComparison.OrdinalIgnoreCase);
            if (!needsCacheResolve && !string.IsNullOrEmpty(item.Id) &&
                !item.Uri.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                !item.Uri.StartsWith("https://", StringComparison.OrdinalIgnoreCase) &&
                !item.Uri.StartsWith("content://", StringComparison.OrdinalIgnoreCase) &&
                !item.Uri.StartsWith("jar:", StringComparison.OrdinalIgnoreCase))
            {
                string probePath = item.Uri.StartsWith("file://", StringComparison.OrdinalIgnoreCase)
                    ? item.Uri.Substring("file://".Length)
                    : item.Uri;
                if (!File.Exists(probePath) && (CacheUriResolverWithCancel != null || CacheUriResolver != null))
                {
                    needsCacheResolve = true;
                    item.Uri = "douyincache://" + item.Id;
                }
            }

            if (needsCacheResolve)
            {
                PrepareDeferredCacheAsync(item, requestId);
                return;
            }

            if (Telemetry != null)
            {
                Telemetry.Record(TelemetryStage.CacheHit, requestId, requestId);
            }
            BeginNativePrepare(item.Uri, requestId);
        }

        private void BeginNativePrepare(string uri, long requestId)
        {
            if (requestId != _activeRequestId || _videoPlayer == null) return;
            if (_stopRequestedFrame >= 0)
            {
                _queuedUrl = uri;
                return;
            }
            string formatted = FormatUrl(uri);
            _nativePlayerBound = true;
            _boundTargetUrl = formatted;
            _prepareElapsed = 0f;
            _bindAt = Time.realtimeSinceStartup;
            if (PromoteStandby(formatted)) { Debug.Log("[PhotonR18] load standby-hit"); return; }
            CancelLocalPreload();
            _videoPlayer.url = formatted;
            _videoPlayer.Prepare();
        }

        private async void PrepareDeferredCacheAsync(MediaItem item, long requestId)
        {
            if (CacheUriResolverWithCancel == null && CacheUriResolver == null)
            {
                if (requestId == _activeRequestId && PlaybackFailed != null)
                {
                    _preparing = false;
                    PlaybackFailed(requestId, PlaybackErrorKind.NetworkError, "缺少缓存解析器");
                }
                return;
            }

            var cts = new CancellationTokenSource();
            _deferredResolveCts = cts;
            string awemeId = item.Uri.StartsWith("douyincache://", StringComparison.OrdinalIgnoreCase)
                ? item.Uri.Substring("douyincache://".Length)
                : item.Id;

            if (Telemetry != null)
            {
                Telemetry.Record(TelemetryStage.CacheDownloadStart, requestId, requestId);
            }

            string localPath = null;
            try
            {
                if (CacheUriResolverWithCancel != null)
                {
                    localPath = await CacheUriResolverWithCancel(awemeId, cts.Token);
                }
                else
                {
                    localPath = await CacheUriResolver(awemeId);
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception)
            {
                localPath = null;
            }

            // Q1.3: Strictly discard late resolution — NEVER mutate item.Uri or start native prepare if superseded!
            if (requestId != _activeRequestId || cts.IsCancellationRequested)
            {
                if (Telemetry != null) Telemetry.Record(TelemetryStage.CacheCanceled, requestId, requestId);
                return;
            }
            if (string.IsNullOrEmpty(localPath))
            {
                _preparing = false;
                if (PlaybackFailed != null)
                {
                    PlaybackFailed(requestId, PlaybackErrorKind.NetworkError, "抖音视频下载缓存失败");
                }
                return;
            }

            if (Telemetry != null)
            {
                Telemetry.Record(TelemetryStage.CacheFileReady, requestId, requestId);
            }
            item.Uri = localPath;
            BeginNativePrepare(localPath, requestId);
        }

        private void CancelDeferredResolve()
        {
            if (_deferredResolveCts != null)
            {
                try { _deferredResolveCts.Cancel(); } catch { }
                try { _deferredResolveCts.Dispose(); } catch { }
                _deferredResolveCts = null;
            }
            else return;
            if (CacheUriResolverWithCancel == null && OnCancelForegroundCacheRequested != null)
            {
                try { OnCancelForegroundCacheRequested(_activeItem != null ? _activeItem.Id : ""); } catch { }
            }
        }

        private void CancelActivePrepareInternal()
        {
            StopAudioImmediately();
            StopNativePlayer();
        }

        public void Play()
        {
            if (_videoPlayer == null) return;
            _videoPlayer.Play();
            if (_audioSource != null && !_audioSource.mute)
            {
                _audioSource.UnPause();
            }
        }

        public void Pause()
        {
            if (_videoPlayer == null) return;
            _videoPlayer.Pause();
            if (_audioSource != null)
            {
                _audioSource.Pause();
            }
        }

        public void StopAudioImmediately()
        {
            _activeRequestId = _boundPreparedRequestId = _pendingRenderCommitRequestId = -1;
            _boundTargetUrl = "";
            _queuedUrl = null;
            _preparing = _awaitingFirstFrame = _firstFrameReported = _isSeeking = false;
            _audioFadeElapsed = -1f;
            if (_audioSource != null)
            {
                _audioSource.volume = 0f;
                _audioSource.Stop();
            }
            CancelDeferredResolve();
            if (_nativePlayerBound && _stopRequestedFrame < 0) _stopRequestedFrame = Time.frameCount;
        }

        private void StopNativePlayer()
        {
            _stopRequestedFrame = -1;
            if (!_nativePlayerBound) return;
            _nativePlayerBound = false;
            if (_videoPlayer != null) _videoPlayer.Stop();
        }

        public void Seek(double seconds)
        {
            if (_videoPlayer == null || !_videoPlayer.canSetTime) return;
            double dur = DurationSeconds;
            double clamped = Math.Max(0.0, seconds);
            if (dur > 0.2) clamped = Math.Min(clamped, dur - 0.05);
            _isSeeking = true;
            _pendingSeekTargetSec = clamped;
            _pendingSeekElapsed = 0f;
            _videoPlayer.time = clamped;
        }

        private void OnVideoSeekCompleted(VideoPlayer source)
        {
            _isSeeking = false;
        }

        public void SetMuted(bool muted)
        {
            if (_audioSource != null)
            {
                _audioSource.mute = muted;
            }
        }

        public void Release()
        {
            CancelLocalPreload();
            CancelActivePrepareInternal();
            _activeRequestId = -1;
            if (_videoPlayer != null)
            {
                _videoPlayer.targetTexture = null;
            }
            if (_renderTexture != null)
            {
                _renderTexture.Release();
                Destroy(_renderTexture);
                _renderTexture = null;
            }
            for (int i = 0; i < _rtPool.Count; i++)
            {
                if (_rtPool[i] != null)
                {
                    _rtPool[i].Release();
                    Destroy(_rtPool[i]);
                }
            }
            _rtPool.Clear();
        }

        private void UnbindForeground()
        {
            if (_videoPlayer != null)
            {
                _videoPlayer.prepareCompleted -= OnVideoPrepared;
                _videoPlayer.errorReceived -= OnVideoError;
                _videoPlayer.loopPointReached -= OnVideoCompleted;
                _videoPlayer.frameReady -= OnVideoFrameReady;
                _videoPlayer.seekCompleted -= OnVideoSeekCompleted;
            }
        }

        private void OnDestroy()
        {
            UnbindForeground();
            if (_standby != null) _standby.errorReceived -= OnStandbyError;
            Release();
        }

        private void OnVideoPrepared(VideoPlayer source)
        {
            // Q1.3: Seal late native prepareCompleted callbacks from stopped/replaced attempts!
            if (!_preparing || _activeRequestId <= 0 || source == null || string.IsNullOrEmpty(_boundTargetUrl))
            {
                return;
            }
            if (!string.IsNullOrEmpty(_boundTargetUrl) &&
                !string.Equals(source.url, _boundTargetUrl, StringComparison.Ordinal))
            {
                return;
            }

            long req = _activeRequestId;
            Debug.Log("[PhotonR18] load prepared ms=" + Mathf.RoundToInt((Time.realtimeSinceStartup - _bindAt) * 1000f));
            _preparing = false;
            _boundPreparedRequestId = req;
            _awaitingFirstFrame = true;
            _firstFrameElapsed = 0f;

            if (Telemetry != null)
            {
                Telemetry.Record(TelemetryStage.PrepareCompleted, req, req);
            }

            int w = (int)source.width;
            int h = (int)source.height;
            if (w <= 0) w = 1080;
            if (h <= 0) h = 1920;

            float par = 1.0f;
            if (source.pixelAspectRatioDenominator > 0 && source.pixelAspectRatioNumerator > 0)
            {
                par = (float)source.pixelAspectRatioNumerator / source.pixelAspectRatioDenominator;
            }

            EnsureRenderTexture(w, h);
            source.targetTexture = _renderTexture;

            int rot = _activeItem != null ? _activeItem.RotationDegrees : 0;
            if (VideoGeometryReady != null)
            {
                VideoGeometryReady(req, w, h, rot, par);
            }
            if (Prepared != null)
            {
                Prepared(req);
            }
        }

        private void OnVideoFrameReady(VideoPlayer source, long frameIdx)
        {
            // Q1.3: Strictly discard frames from superseded or unprepared attempts!
            if (_activeRequestId <= 0 || _boundPreparedRequestId != _activeRequestId)
            {
                return;
            }
            if (frameIdx == _lastFrameIndex)
            {
                return;
            }
            _lastFrameIndex = frameIdx;
            _hasNewFrameThisTick = true;

            if (!_firstFrameSubmitted)
            {
                _firstFrameSubmitted = true;
                long req = _activeRequestId;
                _pendingRenderCommitRequestId = req;
                if (Telemetry != null)
                {
                    Telemetry.Record(TelemetryStage.FirstFrameSubmitted, req, req);
                }
                if (FirstFrameSubmitted != null)
                {
                    FirstFrameSubmitted(req);
                }
            }
        }

        private void OnVideoError(VideoPlayer source, string message)
        {
            if (_activeRequestId <= 0 || string.IsNullOrEmpty(_boundTargetUrl)) return;
            if (source != null && !string.IsNullOrEmpty(source.url) &&
                !string.Equals(source.url, _boundTargetUrl, StringComparison.Ordinal))
            {
                return; // Stale error from a superseded URL
            }
            long failedReq = _activeRequestId;
            CancelActivePrepareInternal();
            if (PlaybackFailed != null)
            {
                PlaybackFailed(failedReq, PlaybackErrorKind.FileCorrupted, message);
            }
        }

        private void OnVideoCompleted(VideoPlayer source)
        {
            if (_activeRequestId <= 0 || _boundPreparedRequestId != _activeRequestId)
            {
                return;
            }
            if (PlaybackCompleted != null)
            {
                PlaybackCompleted(_activeRequestId);
            }
        }

        private void EnsureRenderTexture(int videoWidth, int videoHeight)
        {
            int targetW = videoWidth;
            int targetH = videoHeight;
            int maxDim = Mathf.Max(targetW, targetH);
            if (maxDim > maxRenderTextureDimension && maxRenderTextureDimension > 0)
            {
                float scale = (float)maxRenderTextureDimension / maxDim;
                targetW = Mathf.Max(16, Mathf.RoundToInt(targetW * scale));
                targetH = Mathf.Max(16, Mathf.RoundToInt(targetH * scale));
            }

            if (_renderTexture != null && _renderTexture.width == targetW && _renderTexture.height == targetH)
            {
                return;
            }

            // Q2.2: Bounded 2-slot RenderTexture reuse pool eliminates portrait<->landscape GPU alloc spikes!
            RenderTexture previous = _renderTexture;
            if (previous != null)
            {
                _videoPlayer.targetTexture = null;
                bool alreadyInPool = false;
                for (int i = 0; i < _rtPool.Count; i++)
                {
                    if (_rtPool[i] == previous) { alreadyInPool = true; break; }
                }
                if (!alreadyInPool)
                {
                    if (_rtPool.Count >= MaxPooledRenderTextures)
                    {
                        RenderTexture oldest = _rtPool[0];
                        _rtPool.RemoveAt(0);
                        if (oldest != null)
                        {
                            oldest.Release();
                            Destroy(oldest);
                        }
                    }
                    _rtPool.Add(previous);
                }
            }

            RenderTexture pooled = null;
            for (int i = 0; i < _rtPool.Count; i++)
            {
                RenderTexture cand = _rtPool[i];
                if (cand != null && cand.width == targetW && cand.height == targetH)
                {
                    pooled = cand;
                    _rtPool.RemoveAt(i);
                    break;
                }
            }

            if (pooled != null)
            {
                if (!pooled.IsCreated()) pooled.Create();
                _renderTexture = pooled;
                RenderTexturePoolHitCount++;
            }
            else
            {
                _renderTexture = new RenderTexture(targetW, targetH, 0, RenderTextureFormat.ARGB32)
                {
                    name = "VideoPathA_RT_" + targetW + "x" + targetH,
                    wrapMode = TextureWrapMode.Clamp,
                    filterMode = FilterMode.Bilinear,
                    useMipMap = false,
                    autoGenerateMips = false
                };
                _renderTexture.Create();
                RenderTextureAllocationCount++;
            }

            if (RenderTextureChanged != null)
            {
                RenderTextureChanged(_renderTexture);
            }
        }

        private static string FormatUrl(string uri)
        {
            if (uri.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                uri.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                uri.StartsWith("file://", StringComparison.OrdinalIgnoreCase) ||
                uri.StartsWith("content://", StringComparison.OrdinalIgnoreCase))
            {
                return uri;
            }
            return "file://" + uri.Replace("\\", "/");
        }
    }
}
