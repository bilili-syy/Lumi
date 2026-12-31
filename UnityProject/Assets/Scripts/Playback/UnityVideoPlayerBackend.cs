using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using PhotonVR.Core;
using UnityEngine;
using UnityEngine.Video;
#if UNITY_ANDROID && !UNITY_EDITOR && ENABLE_PERSONAL_DOUYIN
using Unity.Collections;
using UnityEngine.Rendering;
#endif

namespace PhotonVR.Playback
{
    /// <summary>
    /// Path A Playback Backend (Section 5.1 + Round 4 Q1/Q2): Unity VideoPlayer -> pooled RenderTexture.
    /// - Zero CPU readback, directly sampleable by SpatialVideoScreen and AmbientLightSampler.
    /// - Strictly seals stale native prepare/frame/error callbacks across rapid switching & retries.
    /// - Reuses a bounded 4-slot RenderTexture pool across portrait/landscape and VOD/Live transitions.
    /// - Separates FirstFrameSubmitted (decoder callback) from FirstFrameDisplayed (first render-tick commit).
    /// </summary>
    [RequireComponent(typeof(VideoPlayer))]
    [RequireComponent(typeof(AudioSource))]
    public sealed class UnityVideoPlayerBackend : MonoBehaviour, IPlaybackBackend
    {
        [Header("Path A Settings")]
        [SerializeField] private float prepareTimeoutSeconds = 15.0f;
        [SerializeField] private float livePrepareTimeoutSeconds = 20.0f;
        [SerializeField] private float firstFrameWatchdogSeconds = 6.0f;
        private const int MaxRenderTextureDimension = 8192;
        private const long MaxMipPixels = 4096L * 2160L;
        private static readonly int VideoNoMips = Shader.PropertyToID("_PhotonVideoNoMips");
        private const string LocalReadFailure = "本地视频读取失败，请重新导入";
        private bool _packedStereo;

        public void SetPackedStereo(bool packed)
        {
            _packedStereo = packed;
            if (_renderTexture != null) ApplyVideoSampler();
        }

        private const int MaxPooledRenderTextures = 4;

        private VideoPlayer _videoPlayer;
        private float _preferredSpeed = 1f;
        internal float PlaybackSpeed => _activeItem?.IsLive == true ? 1f : _preferredSpeed;
        private AudioSource _audioSource;
        private VideoPlayer _standby;
        private AudioSource _standbyAudio;
        private MediaItem _standbyItem;
        private float _standbyDeadline;
        private bool _standbyPreparing;
        private string _standbyFailedItemId;
        private static string PreloadKey(MediaItem item) => string.IsNullOrEmpty(item.Id) ? item.Uri : item.Id;
        private bool StandbyFailed => _standbyItem != null && _standbyFailedItemId == PreloadKey(_standbyItem);
        public int PreloadHits { get; private set; }
        public bool NextPrepared => _standbyItem != null && !StandbyFailed && _standby != null && _standby.isPrepared;
        private RenderTexture _renderTexture;
        private bool _underlaySampling;
        private bool _videoMipsDirty;
        private readonly List<RenderTexture> _rtPool = new List<RenderTexture>(MaxPooledRenderTextures);

        private long _activeRequestId = -1;
        private long _boundPreparedRequestId = -1;
        private long _pendingRenderCommitRequestId = -1;
        private string _boundTargetUrl = "";
        private string _resolvedPlayUri = "";
        private MediaItem _activeItem;
        private CancellationTokenSource _deferredResolveCts;
        private CancellationTokenSource _liveResolveCts;

        private bool _preparing;
        private bool _nativePlayerBound;
        private bool _videoPlayerActive;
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
        private bool _muted;
        private float _volume = 1f;

#if UNITY_ANDROID && !UNITY_EDITOR && ENABLE_PERSONAL_DOUYIN
        private const int LiveStateFlagsIdx = 0;
        private const int LiveStateFrameSeqIdx = 1;
        private const int LiveStateFrameWidthIdx = 2;
        private const int LiveStateFrameHeightIdx = 3;
        private const int LiveStateVideoWidthIdx = 4;
        private const int LiveStateVideoHeightIdx = 5;
        private const int LiveStateGenerationIdx = 6;
        private const int LiveStateSlotEpochIdx = 7;
        private const int LiveStatePinnedSeqIdx = 8;
        private const int LiveStatePinnedWidthIdx = 9;
        private const int LiveStatePinnedHeightIdx = 10;
        private const int LiveStatePinnedByteCountIdx = 11;
        private const int LiveStateMilliFpsIdx = 12;
        private const int LiveStateIntCount = 13;

        private const int LiveFlagPrepared = 1;
        private const int LiveFlagPlaying = 2;
        private const int LiveFlagEnded = 4;
        private const int LiveFlagHasError = 8;
        private const int LiveFlagDirectSurfaceActive = LiveDirectSurfaceCoordinator.FlagDirectSurfaceActive;
        private const int LiveFlagDirectFirstFrame = LiveDirectSurfaceCoordinator.FlagDirectFirstFrame;

        private const int LiveFrameSlotCount = 3;
        private const int MaxPooledLiveTextures = 2;

        private AndroidJavaObject _androidLivePlayer;
        private IntPtr _livePlayerRawObj;
        private IntPtr _livePlayerRawClass;
        private IntPtr _mGetStateBuffer;
        private IntPtr _mAcquireLatestFrameSlot;
        private IntPtr _mGetFrameSlotBuffer;
        private IntPtr _mReleaseFrameSlot;
        private IntPtr _mSetExternalSurface;
        private IntPtr _mClearExternalSurfaceSync;
        private readonly jvalue[] _jniArgs0 = new jvalue[0];
        private readonly jvalue[] _jniIntArg1 = new jvalue[1];
        private readonly jvalue[] _jniBindSurfaceArgs3 = new jvalue[3];
        private readonly jvalue[] _jniClearSurfaceArgs2 = new jvalue[2];

        private IntPtr _stateBufGlobalRef;
        private NativeArray<byte> _stateBytes;
        private NativeArray<int> _stateInts;
        private bool _stateBufferReady;

        private readonly IntPtr[] _slotBufGlobalRefs = new IntPtr[LiveFrameSlotCount];
        private readonly NativeArray<byte>[] _slotBytes = new NativeArray<byte>[LiveFrameSlotCount];
        private int _cachedSlotEpoch = -1;

        private Texture2D _nativeLiveTexture;
        private readonly List<Texture2D> _liveTexturePool = new List<Texture2D>(MaxPooledLiveTextures);
        private bool _usingNativeLivePlayer;
        private bool _nativeLivePreparedReported;
        private bool _nativeLiveGeometryReported;
        private bool _nativeLiveIsPlaying;
        private int _nativeLiveFrameSeq;
        private int _expectedLiveGeneration;
#endif

        private LiveDirectSurfaceCoordinator _liveDirectCoordinator;

        public PlaybackTelemetry Telemetry { get; set; }
        public long LastAttemptRequestId { get { return _activeRequestId; } }
        public long LastRenderedFrameIndex { get { return _lastFrameIndex; } }
        public string ResolvedPlayUri { get { return _resolvedPlayUri; } }
        public int VideoWidth { get; private set; }
        public int VideoHeight { get; private set; }
        public bool IsMuted { get { return _muted; } }
        public float Volume { get { return _volume; } }
        public int RenderTextureAllocationCount { get; private set; }
        public int RenderTexturePoolHitCount { get; private set; }

        public string BackendName { get { return "PathA_UnityVideoPlayer_RenderTexture"; } }
        public PlaybackOutputType OutputType { get { return PlaybackOutputType.SampleableTexture; } }
        public float DetectedVideoFrameRate
        {
            get
            {
                if (!_firstFrameReported || _activeItem == null) return 0f;
#if UNITY_ANDROID && !UNITY_EDITOR && ENABLE_PERSONAL_DOUYIN
                if (_usingNativeLivePlayer)
                    return _stateBufferReady && _stateInts[LiveStateGenerationIdx] == _expectedLiveGeneration
                        ? _stateInts[LiveStateMilliFpsIdx] * 0.001f : 0f;
#endif
                return _videoPlayer != null && _videoPlayer.isPrepared ? _videoPlayer.frameRate : 0f;
            }
        }

        public bool CanSampleTexture { get { return _renderTexture != null && !IsLiveDirectSurfaceActive; } }
        public bool HasRenderedFrameForCurrentVideo { get { return _firstFrameReported && (_renderTexture != null || IsLiveDirectSurfaceActive); } }
        public RenderTexture OutputTexture { get { return _renderTexture; } }
        public bool HasNewFrameSinceLastConsume { get { return _hasNewFrameThisTick; } }

        // Phase C Live Direct Android Surface API (compiles on Quest, PICO, Editor; default OFF)
        public bool IsNativeLivePlayerActive
        {
            get
            {
#if UNITY_ANDROID && !UNITY_EDITOR && ENABLE_PERSONAL_DOUYIN
                return _usingNativeLivePlayer;
#else
                return false;
#endif
            }
        }
        public bool IsLiveDirectSurfaceActive { get { return _liveDirectCoordinator != null && _liveDirectCoordinator.IsDirectSurfaceBound; } }
        public bool HasLiveDirectFirstFrame { get { return _liveDirectCoordinator != null && _liveDirectCoordinator.IsDirectFirstFrameReported; } }
        public int ActiveLiveGeneration { get { return _liveDirectCoordinator != null ? _liveDirectCoordinator.ActiveLiveGeneration : 0; } }
        public int ActiveLiveDirectSurfaceGeneration { get { return _liveDirectCoordinator != null ? _liveDirectCoordinator.BoundSurfaceGeneration : 0; } }
        public long LiveReadbackUploadCount { get { return _liveDirectCoordinator != null ? _liveDirectCoordinator.TotalReadbackUploads : 0L; } }
        public long LiveReadbackUploadsWhileDirect { get { return _liveDirectCoordinator != null ? _liveDirectCoordinator.ReadbackUploadsWhileDirect : 0L; } }
        public long LiveDirectBindCount { get { return _liveDirectCoordinator != null ? _liveDirectCoordinator.DirectBindCount : 0L; } }
        public long LiveDirectUnbindCount { get { return _liveDirectCoordinator != null ? _liveDirectCoordinator.DirectUnbindCount : 0L; } }
        public string LiveDirectFallbackReason { get { return _liveDirectCoordinator != null ? _liveDirectCoordinator.LastFallbackReason : ""; } }

        public event Action<long, int> LiveDirectFirstFrameReady;
        public event Action<long, int, string> LiveDirectSurfaceFallbackRequested;

        private bool _isSeeking;
        private double _pendingSeekTargetSec;
        private float _pendingSeekElapsed;
        private const float MaxPendingSeekHoldSeconds = 2.2f;

        public bool IsSeeking => _isSeeking;

        public double CurrentTimeSeconds
        {
            get
            {
#if UNITY_ANDROID && !UNITY_EDITOR && ENABLE_PERSONAL_DOUYIN
                if (_usingNativeLivePlayer) return 0.0;
#endif
                if (_isSeeking) return _pendingSeekTargetSec;
                return _videoPlayer != null ? _videoPlayer.time : 0.0;
            }
        }
        public double DurationSeconds
        {
            get
            {
#if UNITY_ANDROID && !UNITY_EDITOR && ENABLE_PERSONAL_DOUYIN
                if (_usingNativeLivePlayer) return 0.0;
#endif
                if (_videoPlayer == null) return 0.0;
                double len = _videoPlayer.length;
                if (double.IsNaN(len) || double.IsInfinity(len) || len <= 0.0) return 0.0;
                return len;
            }
        }
        public bool IsPlaying
        {
            get
            {
#if UNITY_ANDROID && !UNITY_EDITOR && ENABLE_PERSONAL_DOUYIN
                if (_usingNativeLivePlayer) return _nativeLiveIsPlaying;
#endif
                return _videoPlayer != null && _videoPlayer.isPlaying;
            }
        }

        private float ActivePrepareTimeoutSeconds
        {
            get { return (_activeItem != null && _activeItem.IsLive) ? livePrepareTimeoutSeconds : prepareTimeoutSeconds; }
        }

        public event Action<long> Prepared;
        public event Action<long> FirstFrameSubmitted;
        public event Action<long> FirstFrameDisplayed;
        public event Action<long, int, int, int, float> VideoGeometryReady;
        public event Action<long, PlaybackErrorKind, string> PlaybackFailed;
        public event Action<long> PlaybackCompleted;
        public event Action<RenderTexture> RenderTextureChanged;

        public static bool VerboseLogs = false;

        [System.Diagnostics.Conditional("DEVELOPMENT_BUILD"), System.Diagnostics.Conditional("UNITY_EDITOR")]
        private static void LogDev(string msg)
        {
            if (VerboseLogs) Debug.Log(msg);
        }

        private void Awake()
        {
            _videoPlayer = GetComponent<VideoPlayer>();
            _audioSource = GetComponent<AudioSource>();

            ConfigurePlayer(_videoPlayer, _audioSource);
            BindForeground();
            EnsureLiveDirectCoordinator();
        }

        private void EnsureLiveDirectCoordinator()
        {
            if (_liveDirectCoordinator != null) return;
            _liveDirectCoordinator = new LiveDirectSurfaceCoordinator(new BackendLiveDirectSurfaceBridge(this));
            _liveDirectCoordinator.DirectFirstFrameArrived += HandleLiveDirectFirstFrameArrived;
            _liveDirectCoordinator.DirectFallbackTriggered += HandleLiveDirectFallbackTriggered;
        }

        private void HandleLiveDirectFirstFrameArrived(long requestId, int surfaceGeneration)
        {
            if (requestId <= 0 || requestId != _activeRequestId || requestId != _boundPreparedRequestId)
            {
                return;
            }
            if (!_firstFrameSubmitted)
            {
                _firstFrameSubmitted = true;
                _pendingRenderCommitRequestId = requestId;
                if (Telemetry != null)
                {
                    Telemetry.Record(TelemetryStage.FirstFrameSubmitted, requestId, requestId);
                }
                if (FirstFrameSubmitted != null)
                {
                    FirstFrameSubmitted(requestId);
                }
            }
            LiveDirectFirstFrameReady?.Invoke(requestId, surfaceGeneration);
        }

        private void HandleLiveDirectFallbackTriggered(long requestId, int surfaceGeneration, string reason)
        {
            Debug.LogWarning("[UnityVideoPlayerBackend] Live direct surface fallback req=" + requestId
                + " surfGen=" + surfaceGeneration + " reason=" + reason);
            LiveDirectSurfaceFallbackRequested?.Invoke(requestId, surfaceGeneration, reason);
        }

        public bool TryBindLiveDirectAndroidSurface(
            IntPtr surfaceJObject,
            int surfaceGeneration,
            long expectedRequestId,
            out string failureReason)
        {
            EnsureLiveDirectCoordinator();
            return _liveDirectCoordinator.TryBindSurface(surfaceJObject, surfaceGeneration, expectedRequestId, out failureReason);
        }

        public void UnbindLiveDirectAndroidSurfaceSync(int surfaceGeneration, string reason)
        {
            if (_liveDirectCoordinator == null) return;
            bool restoreInternal = IsNativeLivePlayerActive && _activeRequestId > 0;
            _liveDirectCoordinator.UnbindSurfaceSync(surfaceGeneration, restoreInternal, reason);
        }

        public void SetLiveDirectFirstFrameTimeoutSeconds(float seconds)
        {
            EnsureLiveDirectCoordinator();
            _liveDirectCoordinator.FirstFrameTimeoutSeconds = seconds;
        }

        public string FormatLiveDirectDiagnosticLine()
        {
            return _liveDirectCoordinator != null
                ? _liveDirectCoordinator.FormatDiagnosticLine()
                : "LiveDirect=uninitialized";
        }

        private sealed class BackendLiveDirectSurfaceBridge : ILiveDirectSurfaceBridge
        {
            private readonly UnityVideoPlayerBackend _owner;

            public BackendLiveDirectSurfaceBridge(UnityVideoPlayerBackend owner)
            {
                _owner = owner;
            }

            public bool TryBindExternalSurface(IntPtr surfaceHandle, int surfaceGeneration, int expectedLiveGeneration, out string failureReason)
            {
#if UNITY_ANDROID && !UNITY_EDITOR && ENABLE_PERSONAL_DOUYIN
                return _owner.TryBindNativeLiveExternalSurfaceJni(surfaceHandle, surfaceGeneration, expectedLiveGeneration, out failureReason);
#else
                failureReason = "android_live_player_unavailable";
                return false;
#endif
            }

            public void ClearExternalSurfaceSync(int expectedSurfaceGeneration, bool restoreInternalSurface)
            {
#if UNITY_ANDROID && !UNITY_EDITOR && ENABLE_PERSONAL_DOUYIN
                _owner.ClearNativeLiveExternalSurfaceJni(expectedSurfaceGeneration, restoreInternalSurface);
#endif
            }

            public bool ReadLiveFlags(out int flags, out int currentLiveGeneration)
            {
#if UNITY_ANDROID && !UNITY_EDITOR && ENABLE_PERSONAL_DOUYIN
                return _owner.ReadNativeLiveFlagsJni(out flags, out currentLiveGeneration);
#else
                flags = 0;
                currentLiveGeneration = 0;
                return false;
#endif
            }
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
            if (!_firstFrameReported || !IsPlaying || _standbyItem != null || next == null ||
                next.IsLive || (_activeItem != null && _activeItem.IsLive) ||
                string.IsNullOrEmpty(next.Uri) || _standbyFailedItemId == PreloadKey(next)) return;
            string localPath = next.Uri.StartsWith("file://", StringComparison.OrdinalIgnoreCase)
                ? next.Uri.Substring("file://".Length)
                : next.Uri;
            if (string.IsNullOrEmpty(localPath) || !Path.IsPathRooted(localPath) || !File.Exists(localPath)) return;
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
            _standby.url = FormatUrl(localPath);
            _standbyFailedItemId = null;
            _standbyPreparing = true;
            _standby.Prepare();
        }

        private void OnStandbyError(VideoPlayer player, string message)
        {
            if (player == _standby && _standbyItem != null) _standbyFailedItemId = PreloadKey(_standbyItem);
        }

        public void CancelLocalPreload()
        {
            if (_standbyItem == null && !_standbyPreparing) return;
            bool preparing = _standbyPreparing;
            _standbyPreparing = false;
            _standbyItem = null;
            if (_standby != null && (preparing || _standby.isPlaying || _standby.isPrepared)) _standby.Stop();
        }

        private bool PromoteStandby(string formatted)
        {
            if (!NextPrepared || _activeItem != _standbyItem || _standby.url != formatted) return false;
            bool previousForegroundActive = _videoPlayerActive;
            UnbindForeground();
            _videoPlayer.targetTexture = null;
            _standby.errorReceived -= OnStandbyError;
            _standbyAudio.mute = _audioSource.mute;
            (_videoPlayer, _standby) = (_standby, _videoPlayer);
            (_audioSource, _standbyAudio) = (_standbyAudio, _audioSource);
            _standbyAudio.mute = true;
            _standbyAudio.volume = 0f;
            if (previousForegroundActive || _standby.isPlaying) _standby.Stop();
            _standby.errorReceived += OnStandbyError;
            _standbyItem = null;
            _standbyPreparing = false;
            _videoPlayerActive = true;
            BindForeground();
            PreloadHits++;
            OnVideoPrepared(_videoPlayer);
            return true;
        }

        private void Update()
        {
            if (_standbyItem != null)
            {
                if (NextPrepared) _standbyPreparing = false;
                else if (StandbyFailed || Time.unscaledTime >= _standbyDeadline) CancelLocalPreload();
            }
            // Let the input frame present first. All VideoPlayer calls stay on Unity's main thread.
            if (_stopRequestedFrame >= 0 && Time.frameCount != _stopRequestedFrame)
            {
                StopNativePlayer();
                string next = _queuedUrl;
                _queuedUrl = null;
                if (_preparing && next != null) BeginNativePrepare(next, _activeRequestId);
            }

#if UNITY_ANDROID && !UNITY_EDITOR && ENABLE_PERSONAL_DOUYIN
            if (_usingNativeLivePlayer)
            {
                TickNativeLivePlayer();
            }
#endif

            // Q0 + Q1.3: Commit FirstFrameDisplayed on the actual render tick when texture enters display,
            // strictly decoupled from decoder frameReady callback!
            if (_pendingRenderCommitRequestId > 0)
            {
                long commitReq = _pendingRenderCommitRequestId;
                _pendingRenderCommitRequestId = -1;
                if (commitReq == _activeRequestId && commitReq == _boundPreparedRequestId && !_firstFrameReported)
                {
                    _firstFrameReported = true;
                    LogDev("[PhotonR18] load firstFrame ms=" + Mathf.RoundToInt((Time.realtimeSinceStartup - _bindAt) * 1000f));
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
                _audioSource.volume = Mathf.Clamp01(_audioFadeElapsed / AudioFadeDurationSec) * _volume;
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
                float timeoutSec = ActivePrepareTimeoutSeconds;
                if (_prepareElapsed >= timeoutSec)
                {
                    long timedOutReq = _activeRequestId;
                    CancelActivePrepareInternal();
                    if (PlaybackFailed != null)
                    {
                        PlaybackFailed(timedOutReq, PlaybackErrorKind.PrepareTimeout, "视频准备超时（" + timeoutSec + " 秒）");
                    }
                }
            }
            else if (_awaitingFirstFrame && IsPlaying && Application.isFocused)
            {
                // Q1.3: First-frame watchdog runs ONLY while actively playing & focused (never false-timeouts while paused or unmounted!)
                _firstFrameElapsed += Time.unscaledDeltaTime;
                float watchdogSec = (_activeItem != null && _activeItem.IsLive)
                    ? Mathf.Max(firstFrameWatchdogSeconds, 10.0f)
                    : firstFrameWatchdogSeconds;
                if (_firstFrameElapsed >= watchdogSec)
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
        public Func<MediaItem, CancellationToken, System.Threading.Tasks.Task<MediaItem>> LiveRoomResolverWithCancel { get; set; }

        public void Prepare(MediaItem item, long requestId)
        {
            if (_activeRequestId > 0) StopAudioImmediately();
            else
            {
                CancelDeferredResolve();
                CancelLiveResolve();
            }

            bool needsLiveResolve = item != null && item.IsLive &&
                (item.NeedsStreamResolve || string.IsNullOrEmpty(item.Uri)) &&
                !string.IsNullOrEmpty(item.LiveWebRid) &&
                LiveRoomResolverWithCancel != null;

            if (item == null || (string.IsNullOrEmpty(item.Uri) && !needsLiveResolve))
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
            _resolvedPlayUri = "";
            _activeItem = item;
            if (item.IsLive) ApplyPlaybackSpeed();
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
                    _prepareElapsed = ActivePrepareTimeoutSeconds;
                    return;
                }
            }

            if (needsLiveResolve)
            {
                PrepareDeferredLiveRoomAsync(item, requestId);
                return;
            }

            // Q2.1 + B13: If a previously resolved local cache file was evicted since metadata arrived,
            // re-resolve by media ID without mutating item.Uri on shared queue/search snapshot items.
            // Live streams bypass local cache resolution completely.
            bool needsCacheResolve = false;
            string cacheResolveAwemeId = null;
            if (!item.IsLive)
            {
                if (item.Uri.StartsWith("douyincache://", StringComparison.OrdinalIgnoreCase))
                {
                    needsCacheResolve = true;
                    cacheResolveAwemeId = item.Uri.Substring("douyincache://".Length);
                }
                else if (!string.IsNullOrEmpty(item.Id) &&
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
                        cacheResolveAwemeId = item.Id;
                    }
                }
            }

            if (needsCacheResolve)
            {
                PrepareDeferredCacheAsync(item, cacheResolveAwemeId, requestId);
                return;
            }

            if (Telemetry != null)
            {
                Telemetry.Record(TelemetryStage.CacheHit, requestId, requestId);
            }
            _resolvedPlayUri = item.Uri;
            BeginNativePrepare(_resolvedPlayUri, requestId);
        }

        private void BeginNativePrepare(string uri, long requestId)
        {
            if (requestId != _activeRequestId || _videoPlayer == null) return;
            string formatted = FormatUrl(uri);

#if UNITY_ANDROID && !UNITY_EDITOR && ENABLE_PERSONAL_DOUYIN
            // Fast Live -> Live switch (room swipe or quality switch): skip redundant stop() and 1-frame delay.
            // AndroidLivePlayer.prepare supersedes generation and asynchronously tears down the prior MediaPlayer.
            if (_usingNativeLivePlayer && ShouldUseNativeLivePlayer(_activeItem, formatted))
            {
                _stopRequestedFrame = -1;
                _queuedUrl = null;
                _prepareElapsed = 0f;
                _bindAt = Time.realtimeSinceStartup;
                BeginNativeLivePrepare(formatted, requestId);
                return;
            }
#endif

            if (_stopRequestedFrame >= 0)
            {
                _queuedUrl = uri;
                return;
            }
            _prepareElapsed = 0f;
            _bindAt = Time.realtimeSinceStartup;

#if UNITY_ANDROID && !UNITY_EDITOR && ENABLE_PERSONAL_DOUYIN
            if (ShouldUseNativeLivePlayer(_activeItem, formatted))
            {
                BeginNativeLivePrepare(formatted, requestId);
                return;
            }
            StopNativeLivePlayerOnly();
#endif

#if UNITY_ANDROID && !UNITY_EDITOR
            if (formatted.StartsWith("content://", StringComparison.OrdinalIgnoreCase))
            {
                formatted = GetLocalPlaybackUrl(formatted);
                if (string.IsNullOrEmpty(formatted))
                {
                    CancelActivePrepareInternal();
                    PlaybackFailed?.Invoke(requestId, PlaybackErrorKind.FileCorrupted, LocalReadFailure);
                    return;
                }
            }
#endif
            _nativePlayerBound = true;
            _boundTargetUrl = formatted;
            if (PromoteStandby(formatted)) { LogDev("[PhotonR18] load standby-hit"); return; }
            CancelLocalPreload();
            _videoPlayerActive = true;
            _videoPlayer.url = formatted;
            _videoPlayer.Prepare();
        }

#if UNITY_ANDROID && !UNITY_EDITOR && ENABLE_PERSONAL_DOUYIN
        private static bool ShouldUseNativeLivePlayer(MediaItem item, string formattedUrl)
        {
            if (item == null || !item.IsLive || string.IsNullOrEmpty(formattedUrl))
            {
                return false;
            }
            return formattedUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                   formattedUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
        }

        private bool ClearJniExceptionIfAny(string op)
        {
            IntPtr ex = AndroidJNI.ExceptionOccurred();
            if (ex == IntPtr.Zero)
            {
                return false;
            }
            AndroidJNI.ExceptionClear();
            AndroidJNI.DeleteLocalRef(ex);
            Debug.LogWarning("[UnityVideoPlayerBackend] AndroidJNI exception in " + op);
            return true;
        }

        private void EnsureNativeLivePlayerInitialized()
        {
            if (_androidLivePlayer != null && _stateBufferReady)
            {
                return;
            }

            DisposeNativeLivePlayer();

            try
            {
                _androidLivePlayer = new AndroidJavaObject("com.photonvr.douyin.AndroidLivePlayer");
                _livePlayerRawObj = _androidLivePlayer.GetRawObject();
                _livePlayerRawClass = _androidLivePlayer.GetRawClass();
                if (_livePlayerRawObj == IntPtr.Zero || _livePlayerRawClass == IntPtr.Zero)
                {
                    throw new InvalidOperationException("AndroidLivePlayer raw JNI handles unavailable");
                }

                _mGetStateBuffer = AndroidJNI.GetMethodID(_livePlayerRawClass, "getStateBuffer", "()Ljava/nio/ByteBuffer;");
                if (ClearJniExceptionIfAny("GetMethodID(getStateBuffer)") || _mGetStateBuffer == IntPtr.Zero)
                {
                    throw new MissingMethodException("AndroidLivePlayer.getStateBuffer()Ljava/nio/ByteBuffer;");
                }

                _mAcquireLatestFrameSlot = AndroidJNI.GetMethodID(_livePlayerRawClass, "acquireLatestFrameSlot", "(I)I");
                if (ClearJniExceptionIfAny("GetMethodID(acquireLatestFrameSlot)") || _mAcquireLatestFrameSlot == IntPtr.Zero)
                {
                    throw new MissingMethodException("AndroidLivePlayer.acquireLatestFrameSlot(I)I");
                }

                _mGetFrameSlotBuffer = AndroidJNI.GetMethodID(_livePlayerRawClass, "getFrameSlotBuffer", "(I)Ljava/nio/ByteBuffer;");
                if (ClearJniExceptionIfAny("GetMethodID(getFrameSlotBuffer)") || _mGetFrameSlotBuffer == IntPtr.Zero)
                {
                    throw new MissingMethodException("AndroidLivePlayer.getFrameSlotBuffer(I)Ljava/nio/ByteBuffer;");
                }

                _mReleaseFrameSlot = AndroidJNI.GetMethodID(_livePlayerRawClass, "releaseFrameSlot", "(I)V");
                if (ClearJniExceptionIfAny("GetMethodID(releaseFrameSlot)") || _mReleaseFrameSlot == IntPtr.Zero)
                {
                    throw new MissingMethodException("AndroidLivePlayer.releaseFrameSlot(I)V");
                }

                // Phase C optional direct Android Surface JNI methods (gracefully disabled if missing)
                _mSetExternalSurface = AndroidJNI.GetMethodID(_livePlayerRawClass, "setExternalSurface", "(Ljava/lang/Object;II)Z");
                if (ClearJniExceptionIfAny("GetMethodID(setExternalSurface)"))
                {
                    _mSetExternalSurface = IntPtr.Zero;
                }
                _mClearExternalSurfaceSync = AndroidJNI.GetMethodID(_livePlayerRawClass, "clearExternalSurfaceSync", "(IZ)V");
                if (ClearJniExceptionIfAny("GetMethodID(clearExternalSurfaceSync)"))
                {
                    _mClearExternalSurfaceSync = IntPtr.Zero;
                }

                IntPtr localStateBuf = AndroidJNI.CallObjectMethod(_livePlayerRawObj, _mGetStateBuffer, _jniArgs0);
                if (ClearJniExceptionIfAny("getStateBuffer") || localStateBuf == IntPtr.Zero)
                {
                    if (localStateBuf != IntPtr.Zero) AndroidJNI.DeleteLocalRef(localStateBuf);
                    throw new InvalidOperationException("AndroidLivePlayer.getStateBuffer returned null");
                }

                _stateBufGlobalRef = AndroidJNI.NewGlobalRef(localStateBuf);
                AndroidJNI.DeleteLocalRef(localStateBuf);
                if (_stateBufGlobalRef == IntPtr.Zero)
                {
                    throw new InvalidOperationException("Failed to create GlobalRef for AndroidLivePlayer stateBuffer");
                }

                _stateBytes = AndroidJNI.GetDirectByteBuffer(_stateBufGlobalRef);
                if (!_stateBytes.IsCreated || _stateBytes.Length < LiveStateIntCount * 4)
                {
                    throw new InvalidOperationException("AndroidLivePlayer stateBuffer is invalid or smaller than 48 bytes");
                }

                _stateInts = _stateBytes.Reinterpret<int>(1);
                _stateBufferReady = true;
                _cachedSlotEpoch = -1;
            }
            catch
            {
                DisposeNativeLivePlayer();
                throw;
            }
        }

        private void ClearNativeLiveSlotBuffers()
        {
            for (int i = 0; i < LiveFrameSlotCount; i++)
            {
                if (_slotBufGlobalRefs[i] != IntPtr.Zero)
                {
                    try { AndroidJNI.DeleteGlobalRef(_slotBufGlobalRefs[i]); } catch { }
                    _slotBufGlobalRefs[i] = IntPtr.Zero;
                }
                _slotBytes[i] = default(NativeArray<byte>);
            }
            _cachedSlotEpoch = -1;
        }

        private bool EnsureNativeLiveSlotBuffer(int slot, int slotEpoch)
        {
            if (slot < 0 || slot >= LiveFrameSlotCount || _livePlayerRawObj == IntPtr.Zero || _mGetFrameSlotBuffer == IntPtr.Zero)
            {
                return false;
            }

            if (slotEpoch != _cachedSlotEpoch)
            {
                ClearNativeLiveSlotBuffers();
                for (int i = 0; i < LiveFrameSlotCount; i++)
                {
                    CacheNativeLiveSlotBuffer(i);
                }
                _cachedSlotEpoch = slotEpoch;
            }
            else if (_slotBufGlobalRefs[slot] == IntPtr.Zero || !_slotBytes[slot].IsCreated)
            {
                CacheNativeLiveSlotBuffer(slot);
            }

            return _slotBufGlobalRefs[slot] != IntPtr.Zero && _slotBytes[slot].IsCreated;
        }

        private void CacheNativeLiveSlotBuffer(int slot)
        {
            if (_slotBufGlobalRefs[slot] != IntPtr.Zero)
            {
                AndroidJNI.DeleteGlobalRef(_slotBufGlobalRefs[slot]);
                _slotBufGlobalRefs[slot] = IntPtr.Zero;
            }
            _slotBytes[slot] = default(NativeArray<byte>);

            _jniIntArg1[0].i = slot;
            IntPtr localRef = AndroidJNI.CallObjectMethod(_livePlayerRawObj, _mGetFrameSlotBuffer, _jniIntArg1);
            if (ClearJniExceptionIfAny("getFrameSlotBuffer") || localRef == IntPtr.Zero)
            {
                if (localRef != IntPtr.Zero)
                {
                    AndroidJNI.DeleteLocalRef(localRef);
                }
                return;
            }

            IntPtr globalRef = AndroidJNI.NewGlobalRef(localRef);
            AndroidJNI.DeleteLocalRef(localRef);
            if (globalRef == IntPtr.Zero)
            {
                return;
            }

            NativeArray<byte> buf = AndroidJNI.GetDirectByteBuffer(globalRef);
            if (!buf.IsCreated || buf.Length <= 0)
            {
                AndroidJNI.DeleteGlobalRef(globalRef);
                return;
            }

            _slotBufGlobalRefs[slot] = globalRef;
            _slotBytes[slot] = buf;
        }

        private void ReleaseNativeLiveFrameSlot(int slot)
        {
            if (slot < 0 || slot >= LiveFrameSlotCount || _livePlayerRawObj == IntPtr.Zero || _mReleaseFrameSlot == IntPtr.Zero)
            {
                return;
            }
            _jniIntArg1[0].i = slot;
            AndroidJNI.CallVoidMethod(_livePlayerRawObj, _mReleaseFrameSlot, _jniIntArg1);
            ClearJniExceptionIfAny("releaseFrameSlot");
        }

        private void EnsureNativeLiveTexture(int width, int height)
        {
            if (_nativeLiveTexture != null && _nativeLiveTexture.width == width && _nativeLiveTexture.height == height)
            {
                return;
            }

            Texture2D previous = _nativeLiveTexture;
            if (previous != null)
            {
                bool alreadyInPool = false;
                for (int i = 0; i < _liveTexturePool.Count; i++)
                {
                    if (_liveTexturePool[i] == previous) { alreadyInPool = true; break; }
                }
                if (!alreadyInPool)
                {
                    if (_liveTexturePool.Count >= MaxPooledLiveTextures)
                    {
                        Texture2D oldest = _liveTexturePool[0];
                        _liveTexturePool.RemoveAt(0);
                        if (oldest != null)
                        {
                            Destroy(oldest);
                        }
                    }
                    _liveTexturePool.Add(previous);
                }
            }

            Texture2D pooled = null;
            for (int i = 0; i < _liveTexturePool.Count; i++)
            {
                Texture2D cand = _liveTexturePool[i];
                if (cand != null && cand.width == width && cand.height == height)
                {
                    pooled = cand;
                    _liveTexturePool.RemoveAt(i);
                    break;
                }
            }

            if (pooled != null)
            {
                _nativeLiveTexture = pooled;
            }
            else
            {
                _nativeLiveTexture = new Texture2D(width, height, TextureFormat.RGBA32, false, false)
                {
                    name = "AndroidLiveFrame_" + width + "x" + height,
                    wrapMode = TextureWrapMode.Clamp,
                    filterMode = FilterMode.Bilinear
                };
            }
        }

        private static bool CanCopyTextureToRenderTexture(Texture2D src, RenderTexture dst)
        {
            if (src == null || dst == null) return false;
            if (src.width != dst.width || src.height != dst.height) return false;
            if (dst.antiAliasing != 1 || !dst.IsCreated()) return false;
            if ((SystemInfo.copyTextureSupport & CopyTextureSupport.TextureToRT) == 0) return false;
            return src.graphicsFormat == dst.graphicsFormat;
        }

        private bool TryBindNativeLiveExternalSurfaceJni(
            IntPtr surfaceHandle,
            int surfaceGeneration,
            int expectedLiveGeneration,
            out string failureReason)
        {
            failureReason = "";
            if (!_usingNativeLivePlayer || _androidLivePlayer == null || !_stateBufferReady || _livePlayerRawObj == IntPtr.Zero)
            {
                failureReason = "live_player_not_ready";
                return false;
            }
            if (_mSetExternalSurface == IntPtr.Zero || _mClearExternalSurfaceSync == IntPtr.Zero)
            {
                failureReason = "direct_surface_jni_missing";
                return false;
            }
            if (surfaceHandle == IntPtr.Zero || surfaceGeneration <= 0)
            {
                failureReason = "invalid_surface_handle";
                return false;
            }
            _jniBindSurfaceArgs3[0].l = surfaceHandle;
            _jniBindSurfaceArgs3[1].i = surfaceGeneration;
            _jniBindSurfaceArgs3[2].i = expectedLiveGeneration;
            bool ok = AndroidJNI.CallBooleanMethod(_livePlayerRawObj, _mSetExternalSurface, _jniBindSurfaceArgs3);
            _jniBindSurfaceArgs3[0].l = IntPtr.Zero;
            if (ClearJniExceptionIfAny("setExternalSurface"))
            {
                failureReason = "set_external_surface_jni_exception";
                return false;
            }
            if (!ok)
            {
                failureReason = "set_external_surface_rejected";
                return false;
            }
            return true;
        }

        private void ClearNativeLiveExternalSurfaceJni(int expectedSurfaceGeneration, bool restoreInternalSurface)
        {
            if (_androidLivePlayer == null || _livePlayerRawObj == IntPtr.Zero || _mClearExternalSurfaceSync == IntPtr.Zero)
            {
                return;
            }
            _jniClearSurfaceArgs2[0].i = expectedSurfaceGeneration;
            _jniClearSurfaceArgs2[1].z = restoreInternalSurface;
            AndroidJNI.CallVoidMethod(_livePlayerRawObj, _mClearExternalSurfaceSync, _jniClearSurfaceArgs2);
            ClearJniExceptionIfAny("clearExternalSurfaceSync");
        }

        private bool ReadNativeLiveFlagsJni(out int flags, out int currentLiveGeneration)
        {
            if (!_usingNativeLivePlayer || !_stateBufferReady)
            {
                flags = 0;
                currentLiveGeneration = 0;
                return false;
            }
            Thread.MemoryBarrier();
            flags = _stateInts[LiveStateFlagsIdx];
            currentLiveGeneration = _stateInts[LiveStateGenerationIdx];
            return true;
        }

        private void DisposeNativeLivePlayer()
        {
            _liveDirectCoordinator?.UnbindSurfaceSync(0, restoreInternalSurface: false, reason: "dispose_live_player");
            _liveDirectCoordinator?.NotifyLiveStopped(unbindExternalSurface: false);

            _usingNativeLivePlayer = false;
            _nativeLiveIsPlaying = false;
            _expectedLiveGeneration = 0;
            _stateBufferReady = false;
            _livePlayerRawObj = IntPtr.Zero;
            _livePlayerRawClass = IntPtr.Zero;
            _mGetStateBuffer = IntPtr.Zero;
            _mAcquireLatestFrameSlot = IntPtr.Zero;
            _mGetFrameSlotBuffer = IntPtr.Zero;
            _mReleaseFrameSlot = IntPtr.Zero;
            _mSetExternalSurface = IntPtr.Zero;
            _mClearExternalSurfaceSync = IntPtr.Zero;

            if (_androidLivePlayer != null)
            {
                try { _androidLivePlayer.Call("release"); } catch { }
            }

            ClearNativeLiveSlotBuffers();

            if (_stateBufGlobalRef != IntPtr.Zero)
            {
                try { AndroidJNI.DeleteGlobalRef(_stateBufGlobalRef); } catch { }
                _stateBufGlobalRef = IntPtr.Zero;
            }
            _stateBytes = default(NativeArray<byte>);
            _stateInts = default(NativeArray<int>);

            if (_androidLivePlayer != null)
            {
                try { _androidLivePlayer.Dispose(); } catch { }
                _androidLivePlayer = null;
            }

            if (_nativeLiveTexture != null)
            {
                Destroy(_nativeLiveTexture);
                _nativeLiveTexture = null;
            }
            TrimIdleLiveTextures();
        }

        private void TrimIdleLiveTextures()
        {
            foreach (Texture2D texture in _liveTexturePool)
                if (texture != null && texture != _nativeLiveTexture) Destroy(texture);
            _liveTexturePool.Clear();
        }

        private void BeginNativeLivePrepare(string url, long requestId)
        {
            if (!_usingNativeLivePlayer)
            {
                CancelLocalPreload();
                StopVideoPlayerIfActive();
                if (_videoPlayer != null)
                {
                    _videoPlayer.targetTexture = null;
                }
                if (_audioSource != null)
                {
                    _audioSource.Stop();
                }
            }

            try
            {
                EnsureNativeLivePlayerInitialized();
                _usingNativeLivePlayer = true;
                _nativePlayerBound = true;
                _boundTargetUrl = url;
                _nativeLivePreparedReported = false;
                _nativeLiveGeometryReported = false;
                _nativeLiveIsPlaying = false;
                _nativeLiveFrameSeq = 0;
                _expectedLiveGeneration = 0;
                // Only PlaybackSession may start audio, after Prepared and the focus/intent checks.
                _androidLivePlayer.Call("prepare", url, false);
                Thread.MemoryBarrier();
                _expectedLiveGeneration = _stateInts[LiveStateGenerationIdx];
                EnsureLiveDirectCoordinator();
                _liveDirectCoordinator.NotifyLivePrepareStarted(requestId, _expectedLiveGeneration);
            }
            catch (Exception ex)
            {
                Debug.LogError("[UnityVideoPlayerBackend] AndroidLivePlayer.prepare failed: " + ex.Message);
                CancelActivePrepareInternal();
                if (PlaybackFailed != null)
                {
                    PlaybackFailed(requestId, PlaybackErrorKind.NetworkError, UiStrings.LivePlaybackFailed);
                }
            }
        }

        private void ApplyNativeLiveVolume()
        {
            if (_androidLivePlayer == null) return;
            try
            {
                _androidLivePlayer.Call("setVolume", _muted ? 0f : _volume);
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[UnityVideoPlayerBackend] AndroidLivePlayer.setVolume failed: " + ex.Message);
            }
        }

        private void StopNativeLivePlayerOnly()
        {
            bool wasUsing = _usingNativeLivePlayer;
            _liveDirectCoordinator?.NotifyLiveStopped(unbindExternalSurface: true);
            _usingNativeLivePlayer = false;
            _nativeLiveIsPlaying = false;
            _nativeLivePreparedReported = false;
            _nativeLiveGeometryReported = false;
            _nativeLiveFrameSeq = 0;
            _expectedLiveGeneration = 0;
            if (wasUsing && _androidLivePlayer != null)
            {
                try
                {
                    _androidLivePlayer.Call("setVolume", 0f);
                    _androidLivePlayer.Call("stop");
                }
                catch (Exception ex)
                {
                    Debug.LogWarning("[UnityVideoPlayerBackend] AndroidLivePlayer.stop failed: " + ex.Message);
                }
            }
        }

        private void TickNativeLivePlayer()
        {
            if (!_usingNativeLivePlayer || _androidLivePlayer == null || !_stateBufferReady || _activeRequestId <= 0)
            {
                return;
            }

            long req = _activeRequestId;
            try
            {
                Thread.MemoryBarrier();
                if (_expectedLiveGeneration <= 0 || _stateInts[LiveStateGenerationIdx] != _expectedLiveGeneration)
                {
                    return;
                }
                int flags = _stateInts[LiveStateFlagsIdx];

                if ((flags & LiveFlagHasError) != 0)
                {
                    string errorMsg = _androidLivePlayer.Call<string>("getErrorMessage");
                    if (string.IsNullOrEmpty(errorMsg))
                    {
                        errorMsg = "直播播放异常";
                    }
                    PlaybackErrorKind kind = ClassifyNativeLiveError(errorMsg);
                    CancelActivePrepareInternal();
                    if (PlaybackFailed != null)
                    {
                        PlaybackFailed(req, kind, errorMsg);
                    }
                    return;
                }

                if ((flags & LiveFlagEnded) != 0)
                {
                    if (_boundPreparedRequestId == req)
                    {
                        StopNativeLivePlayerOnly();
                        _nativePlayerBound = false;
                        if (PlaybackCompleted != null)
                        {
                            PlaybackCompleted(req);
                        }
                    }
                    else
                    {
                        CancelActivePrepareInternal();
                        if (PlaybackFailed != null)
                        {
                            PlaybackFailed(req, PlaybackErrorKind.StreamEnded, "主播暂未开播或直播已结束");
                        }
                    }
                    return;
                }

                bool prepared = (flags & LiveFlagPrepared) != 0;
                _nativeLiveIsPlaying = prepared && (flags & LiveFlagPlaying) != 0;
                if (!prepared)
                {
                    return;
                }

                int videoW = _stateInts[LiveStateVideoWidthIdx];
                int videoH = _stateInts[LiveStateVideoHeightIdx];

                if (!_nativeLivePreparedReported)
                {
                    _nativeLivePreparedReported = true;
                    _preparing = false;
                    _boundPreparedRequestId = req;
                    _awaitingFirstFrame = true;
                    _firstFrameElapsed = 0f;
                    ApplyNativeLiveVolume();

                    LogDev("[PhotonR18] load prepared(nativeLive) ms=" + Mathf.RoundToInt((Time.realtimeSinceStartup - _bindAt) * 1000f));
                    if (Telemetry != null)
                    {
                        Telemetry.Record(TelemetryStage.PrepareCompleted, req, req);
                    }

                    if (videoW > 0 && videoH > 0)
                    {
                        VideoWidth = videoW;
                        VideoHeight = videoH;
                        _nativeLiveGeometryReported = true;
                        int rot = _activeItem != null ? _activeItem.RotationDegrees : 0;
                        if (VideoGeometryReady != null)
                        {
                            VideoGeometryReady(req, videoW, videoH, rot, 1.0f);
                        }
                    }

                    if (Prepared != null)
                    {
                        Prepared(req);
                    }

                    if (!_usingNativeLivePlayer || _activeRequestId != req || _androidLivePlayer == null || !_stateBufferReady ||
                        _stateInts[LiveStateGenerationIdx] != _expectedLiveGeneration)
                    {
                        return;
                    }
                }

                if (_stateInts[LiveStateGenerationIdx] != _expectedLiveGeneration)
                {
                    return;
                }

                // Phase C: tick direct Android Surface state & timeout; while direct Surface is active,
                // keep VideoGeometryReady synced (e.g. quality switch) and STOP all readback/upload/Blit!
                EnsureLiveDirectCoordinator();
                _liveDirectCoordinator.Tick(Time.unscaledDeltaTime, prepared, _nativeLiveIsPlaying, Application.isFocused);
                if (!_usingNativeLivePlayer || _activeRequestId != req || !_stateBufferReady ||
                    _stateInts[LiveStateGenerationIdx] != _expectedLiveGeneration)
                {
                    return;
                }

                flags = _stateInts[LiveStateFlagsIdx];
                if (_liveDirectCoordinator.ShouldSkipReadbackUpload() || (flags & LiveFlagDirectSurfaceActive) != 0)
                {
                    int directW = _stateInts[LiveStateVideoWidthIdx];
                    int directH = _stateInts[LiveStateVideoHeightIdx];
                    if (directW > 0 && directH > 0 &&
                        (!_nativeLiveGeometryReported || VideoWidth != directW || VideoHeight != directH))
                    {
                        VideoWidth = directW;
                        VideoHeight = directH;
                        _nativeLiveGeometryReported = true;
                        int rot = _activeItem != null ? _activeItem.RotationDegrees : 0;
                        if (VideoGeometryReady != null)
                        {
                            VideoGeometryReady(req, directW, directH, rot, 1.0f);
                        }
                    }
                    return;
                }

                int seq = _stateInts[LiveStateFrameSeqIdx];
                if (seq == 0 && _nativeLiveFrameSeq != 0)
                {
                    _nativeLiveFrameSeq = 0;
                }
                if (seq <= 0 || seq == _nativeLiveFrameSeq)
                {
                    return;
                }

                _jniIntArg1[0].i = _nativeLiveFrameSeq;
                int slot = AndroidJNI.CallIntMethod(_livePlayerRawObj, _mAcquireLatestFrameSlot, _jniIntArg1);
                if (ClearJniExceptionIfAny("acquireLatestFrameSlot") || slot < 0 || slot >= LiveFrameSlotCount)
                {
                    return;
                }

                int uploadedSeq = 0;
                int uploadedFw = 0;
                int uploadedFh = 0;
                bool uploaded = false;
                try
                {
                    Thread.MemoryBarrier();
                    int slotEpoch = _stateInts[LiveStateSlotEpochIdx];
                    if (!EnsureNativeLiveSlotBuffer(slot, slotEpoch))
                    {
                        return;
                    }

                    int pinnedSeq = _stateInts[LiveStatePinnedSeqIdx];
                    int fw = _stateInts[LiveStatePinnedWidthIdx];
                    int fh = _stateInts[LiveStatePinnedHeightIdx];
                    int byteCount = _stateInts[LiveStatePinnedByteCountIdx];
                    long expectedLen = (long)fw * fh * 4L;
                    NativeArray<byte> slotNative = _slotBytes[slot];
                    if (fw <= 0 || fh <= 0 || byteCount <= 0 || expectedLen != byteCount ||
                        !slotNative.IsCreated || slotNative.Length < byteCount)
                    {
                        return;
                    }

                    EnsureNativeLiveTexture(fw, fh);
                    _nativeLiveTexture.LoadRawTextureData(slotNative.GetSubArray(0, byteCount));
                    _nativeLiveTexture.Apply(false, false);

                    EnsureRenderTexture(fw, fh);
                    if (CanCopyTextureToRenderTexture(_nativeLiveTexture, _renderTexture))
                    {
                        Graphics.CopyTexture(_nativeLiveTexture, 0, 0, _renderTexture, 0, 0);
                    }
                    else
                    {
                        RenderTexture prevActive = RenderTexture.active;
                        try { Graphics.Blit(_nativeLiveTexture, _renderTexture); }
                        finally { RenderTexture.active = prevActive; }
                    }
                    OnVideoTextureWritten();

                    uploadedSeq = pinnedSeq > 0 ? pinnedSeq : seq;
                    uploadedFw = fw;
                    uploadedFh = fh;
                    uploaded = true;
                    _liveDirectCoordinator?.RecordReadbackUpload();
                }
                finally
                {
                    ReleaseNativeLiveFrameSlot(slot);
                }

                if (!uploaded || !_usingNativeLivePlayer || _activeRequestId != req || !_stateBufferReady)
                {
                    return;
                }

                _nativeLiveFrameSeq = uploadedSeq;
                _lastFrameIndex = uploadedSeq;
                _hasNewFrameThisTick = true;

                int rawW = _stateInts[LiveStateVideoWidthIdx];
                int rawH = _stateInts[LiveStateVideoHeightIdx];
                int geomW = rawW > 0 ? rawW : uploadedFw;
                int geomH = rawH > 0 ? rawH : uploadedFh;
                if (!_nativeLiveGeometryReported || VideoWidth != geomW || VideoHeight != geomH)
                {
                    VideoWidth = geomW;
                    VideoHeight = geomH;
                    _nativeLiveGeometryReported = true;
                    int rot = _activeItem != null ? _activeItem.RotationDegrees : 0;
                    if (VideoGeometryReady != null)
                    {
                        VideoGeometryReady(req, geomW, geomH, rot, 1.0f);
                    }
                }

                if (!_firstFrameSubmitted)
                {
                    _firstFrameSubmitted = true;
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
            catch (Exception ex)
            {
                Debug.LogError("[UnityVideoPlayerBackend] AndroidLivePlayer poll failed: " + ex.Message);
                CancelActivePrepareInternal();
                if (PlaybackFailed != null)
                {
                    PlaybackFailed(req, PlaybackErrorKind.NetworkError, UiStrings.LivePlaybackFailed);
                }
            }
        }

        private static PlaybackErrorKind ClassifyNativeLiveError(string message)
        {
            if (string.IsNullOrEmpty(message)) return PlaybackErrorKind.NetworkError;
            if (message.IndexOf("ended", StringComparison.OrdinalIgnoreCase) >= 0 ||
                message.IndexOf("offline", StringComparison.OrdinalIgnoreCase) >= 0 ||
                message.IndexOf("404", StringComparison.Ordinal) >= 0 ||
                message.IndexOf("410", StringComparison.Ordinal) >= 0 ||
                message.IndexOf("已结束", StringComparison.Ordinal) >= 0 ||
                message.IndexOf("未开播", StringComparison.Ordinal) >= 0)
            {
                return PlaybackErrorKind.StreamEnded;
            }
            return PlaybackErrorKind.NetworkError;
        }
#endif

        private async void PrepareDeferredCacheAsync(MediaItem item, string awemeIdOverride, long requestId)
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
            string awemeId = !string.IsNullOrEmpty(awemeIdOverride)
                ? awemeIdOverride
                : (item.Uri.StartsWith("douyincache://", StringComparison.OrdinalIgnoreCase)
                    ? item.Uri.Substring("douyincache://".Length)
                    : item.Id);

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
            // B13: Keep shared MediaItem.Uri stable; store the resolved local cache path on the backend only.
            _resolvedPlayUri = localPath;
            BeginNativePrepare(_resolvedPlayUri, requestId);
        }

        private async void PrepareDeferredLiveRoomAsync(MediaItem item, long requestId)
        {
            if (LiveRoomResolverWithCancel == null)
            {
                if (requestId == _activeRequestId && PlaybackFailed != null)
                {
                    _preparing = false;
                    PlaybackFailed(requestId, PlaybackErrorKind.StreamEnded, "主播暂未开播或直播连接已断开");
                }
                return;
            }

            CancelLiveResolve();
            var cts = new CancellationTokenSource();
            CancellationToken token = cts.Token;
            _liveResolveCts = cts;

            bool canceled = false;
            MediaItem resolved = null;
            try
            {
                resolved = await LiveRoomResolverWithCancel(item, token);
            }
            catch (OperationCanceledException)
            {
                canceled = true;
            }
            catch (Exception)
            {
                resolved = null;
            }
            finally
            {
                if (token.IsCancellationRequested)
                {
                    canceled = true;
                }
                if (_liveResolveCts == cts)
                {
                    try { cts.Dispose(); } catch { }
                    _liveResolveCts = null;
                }
            }

            if (canceled || requestId != _activeRequestId)
            {
                return;
            }

            if (resolved == null || string.IsNullOrEmpty(resolved.Uri))
            {
                _preparing = false;
                if (PlaybackFailed != null)
                {
                    PlaybackFailed(requestId, PlaybackErrorKind.StreamEnded, "主播暂未开播或直播连接已断开");
                }
                return;
            }

            item.Uri = resolved.Uri;
            if (!string.IsNullOrEmpty(resolved.LiveRoomId)) item.LiveRoomId = resolved.LiveRoomId;
            if (!string.IsNullOrEmpty(resolved.LiveWebRid)) item.LiveWebRid = resolved.LiveWebRid;
            item.NeedsStreamResolve = false;
            if (resolved.ViewerCount > 0) item.ViewerCount = resolved.ViewerCount;
            if (!string.IsNullOrEmpty(resolved.ActiveQualityKey)) item.ActiveQualityKey = resolved.ActiveQualityKey;
            if (resolved.QualityOptions != null && resolved.QualityOptions.Count > 0)
            {
                item.QualityOptions = resolved.QualityOptions;
            }
            if (!string.IsNullOrEmpty(resolved.Title)) item.Title = resolved.Title;
            if (!string.IsNullOrEmpty(resolved.Author)) item.Author = resolved.Author;
            if (!string.IsNullOrEmpty(resolved.CoverUrl)) item.CoverUrl = resolved.CoverUrl;
            if (!string.IsNullOrEmpty(resolved.AuthorAvatarUrl)) item.AuthorAvatarUrl = resolved.AuthorAvatarUrl;
            if (resolved.Width > 0) item.Width = resolved.Width;
            if (resolved.Height > 0) item.Height = resolved.Height;

            _resolvedPlayUri = item.Uri;
            BeginNativePrepare(_resolvedPlayUri, requestId);
        }

        private void CancelLiveResolve()
        {
            if (_liveResolveCts != null)
            {
                try { _liveResolveCts.Cancel(); } catch { }
                try { _liveResolveCts.Dispose(); } catch { }
                _liveResolveCts = null;
            }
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
#if UNITY_ANDROID && !UNITY_EDITOR && ENABLE_PERSONAL_DOUYIN
            if (_usingNativeLivePlayer && _androidLivePlayer != null)
            {
                try
                {
                    _androidLivePlayer.Call("play");
                    ApplyNativeLiveVolume();
                    _nativeLiveIsPlaying = true;
                }
                catch (Exception ex)
                {
                    Debug.LogWarning("[UnityVideoPlayerBackend] AndroidLivePlayer.play failed: " + ex.Message);
                }
                return;
            }
#endif
            if (_videoPlayer == null) return;
            _videoPlayer.Play();
            if (_audioSource != null && !_audioSource.mute)
            {
                _audioSource.UnPause();
            }
        }

        public void Pause()
        {
#if UNITY_ANDROID && !UNITY_EDITOR && ENABLE_PERSONAL_DOUYIN
            if (_usingNativeLivePlayer && _androidLivePlayer != null)
            {
                try
                {
                    _androidLivePlayer.Call("pause");
                }
                catch (Exception ex)
                {
                    Debug.LogWarning("[UnityVideoPlayerBackend] AndroidLivePlayer.pause failed: " + ex.Message);
                }
                _nativeLiveIsPlaying = false;
                return;
            }
#endif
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
            _resolvedPlayUri = "";
            _queuedUrl = null;
            _preparing = _awaitingFirstFrame = _firstFrameReported = _isSeeking = false;
            _audioFadeElapsed = -1f;
            if (_audioSource != null)
            {
                _audioSource.volume = 0f;
                _audioSource.Stop();
            }
#if UNITY_ANDROID && !UNITY_EDITOR && ENABLE_PERSONAL_DOUYIN
            if (_usingNativeLivePlayer && _androidLivePlayer != null)
            {
                _nativeLiveIsPlaying = false;
                try { _androidLivePlayer.Call("setVolume", 0f); } catch { }
            }
#endif
            CancelDeferredResolve();
            CancelLiveResolve();
            if (_nativePlayerBound && _stopRequestedFrame < 0) _stopRequestedFrame = Time.frameCount;
        }

        private void StopVideoPlayerIfActive()
        {
            if (!_videoPlayerActive) return;
            _videoPlayerActive = false;
            if (_videoPlayer != null)
            {
                _videoPlayer.Stop();
            }
        }

        private void StopNativePlayer()
        {
            _stopRequestedFrame = -1;
#if UNITY_ANDROID && !UNITY_EDITOR && ENABLE_PERSONAL_DOUYIN
            StopNativeLivePlayerOnly();
#endif
            if (!_nativePlayerBound) return;
            _nativePlayerBound = false;
            StopVideoPlayerIfActive();
        }

        public void Seek(double seconds)
        {
#if UNITY_ANDROID && !UNITY_EDITOR && ENABLE_PERSONAL_DOUYIN
            if (_usingNativeLivePlayer) return;
#endif
            if (_videoPlayer == null || !_videoPlayer.canSetTime || (_activeItem != null && _activeItem.IsLive)) return;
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

        public void SetPlaybackSpeed(float speed)
        {
            if (_activeItem?.IsLive == true) return;
            _preferredSpeed = float.IsNaN(speed) ? 1f : Mathf.Clamp(speed, .75f, 2f);
            ApplyPlaybackSpeed();
        }

        private void ApplyPlaybackSpeed()
        {
            if (_videoPlayer != null && _videoPlayer.canSetPlaybackSpeed)
                _videoPlayer.playbackSpeed = PlaybackSpeed;
        }

        public void SetMuted(bool muted)
        {
            _muted = muted;
            if (_audioSource != null)
            {
                _audioSource.mute = muted;
            }
#if UNITY_ANDROID && !UNITY_EDITOR && ENABLE_PERSONAL_DOUYIN
            if (_usingNativeLivePlayer)
            {
                ApplyNativeLiveVolume();
            }
#endif
        }

        public void SetVolume(float volume)
        {
            _volume = Mathf.Clamp01(volume);
            if (_audioSource != null && (_audioFadeElapsed < 0f || _audioFadeElapsed >= AudioFadeDurationSec))
            {
                _audioSource.volume = _volume;
            }
#if UNITY_ANDROID && !UNITY_EDITOR && ENABLE_PERSONAL_DOUYIN
            if (_usingNativeLivePlayer)
            {
                ApplyNativeLiveVolume();
            }
#endif
        }

        public void Release()
        {
            CancelLocalPreload();
            CancelActivePrepareInternal();
            _activeRequestId = -1;
#if UNITY_ANDROID && !UNITY_EDITOR && ENABLE_PERSONAL_DOUYIN
            DisposeNativeLivePlayer();
#endif
            if (_liveDirectCoordinator != null)
            {
                _liveDirectCoordinator.DirectFirstFrameArrived -= HandleLiveDirectFirstFrameArrived;
                _liveDirectCoordinator.DirectFallbackTriggered -= HandleLiveDirectFallbackTriggered;
                _liveDirectCoordinator.Dispose();
                _liveDirectCoordinator = null;
            }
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
            Shader.SetGlobalFloat(VideoNoMips, 0f);
            TrimIdleVideoTexturePools();
        }

        public void TrimIdleVideoTexturePools()
        {
            foreach (RenderTexture rt in _rtPool)
            {
                if (rt == null || rt == _renderTexture || (_videoPlayer != null && rt == _videoPlayer.targetTexture) ||
                    (_standby != null && rt == _standby.targetTexture)) continue;
                rt.Release();
                Destroy(rt);
            }
            _rtPool.Clear();
#if UNITY_ANDROID && !UNITY_EDITOR && ENABLE_PERSONAL_DOUYIN
            TrimIdleLiveTextures();
#endif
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

#if UNITY_ANDROID && !UNITY_EDITOR
        private const string LocalProxyClass = "com.photonvr.media.LocalContentHttpProxy";

        private static string GetLocalPlaybackUrl(string uri)
        {
            try
            {
                using var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer");
                using var activity = player.GetStatic<AndroidJavaObject>("currentActivity");
                using var proxy = new AndroidJavaClass(LocalProxyClass);
                string url = proxy.CallStatic<string>("getPlaybackUrl", activity, uri);
                if (Uri.TryCreate(url, UriKind.Absolute, out var parsed) && parsed.Scheme == Uri.UriSchemeHttp &&
                    parsed.Host == "127.0.0.1" && parsed.Port > 0 && parsed.AbsolutePath.StartsWith("/media/", StringComparison.Ordinal))
                    return url;
            }
            catch (AndroidJavaException) { /* Never log the SAF URI or the capability URL. */ }
            Debug.LogWarning("[UnityVideoPlayerBackend] Local content proxy unavailable");
            return null;
        }

        // Foreground and standby players share one process-wide proxy.
        private void OnApplicationQuit()
        {
            try
            {
                using var proxy = new AndroidJavaClass(LocalProxyClass);
                proxy.CallStatic("shutdown");
            }
            catch (AndroidJavaException) { }
        }
#endif

        private void OnDestroy()
        {
            UnbindForeground();
            if (_standby != null) _standby.errorReceived -= OnStandbyError;
            Release();
        }

        private void OnVideoPrepared(VideoPlayer source)
        {
#if UNITY_ANDROID && !UNITY_EDITOR && ENABLE_PERSONAL_DOUYIN
            if (_usingNativeLivePlayer) return;
#endif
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
            LogDev("[PhotonR18] load prepared ms=" + Mathf.RoundToInt((Time.realtimeSinceStartup - _bindAt) * 1000f));
            _preparing = false;
            _boundPreparedRequestId = req;
            _awaitingFirstFrame = true;
            _firstFrameElapsed = 0f;
            ApplyPlaybackSpeed(); // Also runs after promoting the preloaded player.

            if (Telemetry != null)
            {
                Telemetry.Record(TelemetryStage.PrepareCompleted, req, req);
            }

            int w = (int)source.width;
            int h = (int)source.height;
            bool hasGeometry = w > 0 && h > 0;
            VideoWidth = hasGeometry ? w : 0;
            VideoHeight = hasGeometry ? h : 0;

            float par = 1.0f;
            if (source.pixelAspectRatioDenominator > 0 && source.pixelAspectRatioNumerator > 0)
            {
                par = (float)source.pixelAspectRatioNumerator / source.pixelAspectRatioDenominator;
            }

            // The allocation fallback is not evidence of a portrait video.
            EnsureRenderTexture(hasGeometry ? w : 1080, hasGeometry ? h : 1920);
            source.targetTexture = _renderTexture;

            int rot = _activeItem != null ? _activeItem.RotationDegrees : 0;
            if (hasGeometry && VideoGeometryReady != null)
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
#if UNITY_ANDROID && !UNITY_EDITOR && ENABLE_PERSONAL_DOUYIN
            if (_usingNativeLivePlayer) return;
#endif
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
            OnVideoTextureWritten();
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
#if UNITY_ANDROID && !UNITY_EDITOR && ENABLE_PERSONAL_DOUYIN
            if (_usingNativeLivePlayer) return;
#endif
            if (_activeRequestId <= 0 || string.IsNullOrEmpty(_boundTargetUrl)) return;
            if (source != null && !string.IsNullOrEmpty(source.url) &&
                !string.Equals(source.url, _boundTargetUrl, StringComparison.Ordinal))
            {
                return; // Stale error from a superseded URL
            }
            long failedReq = _activeRequestId;
            string uri = _resolvedPlayUri ?? string.Empty;
            bool remote = uri.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                          uri.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
            bool local = !remote && uri.Length != 0 && (uri.StartsWith("content://", StringComparison.OrdinalIgnoreCase) ||
                         uri.StartsWith("file://", StringComparison.OrdinalIgnoreCase) || !uri.Contains("://"));
            // Query parameters (e.g. format=mp4) and filenames are not decoder diagnostics.
            string error = (message ?? string.Empty).Replace(_boundTargetUrl, string.Empty);
            if (uri.Length != 0) error = error.Replace(uri, string.Empty);
            error = error.ToLowerInvariant();
            // Network failures can mention resolution or decoder initialization. Preserve their retry path.
            bool network = remote && (error.Contains("dns") || error.Contains("name resolution") ||
                error.Contains("resolution failed") || error.Contains("timeout") || error.Contains("timed out") ||
                error.Contains("connect") || error.Contains("network") || error.Contains("socket") ||
                error.Contains("403") || error.Contains("404") || error.Contains("500") || error.Contains("502") ||
                error.Contains("503") || error.Contains("http") || error.Contains("ssl") || error.Contains("tls") ||
                error.Contains("host") || error.Contains("unreachable"));
            bool unsupported = !network && (error.Contains("unsupported") || error.Contains("not supported") ||
                error.Contains("invalid format") || error.Contains("codec fail") || error.Contains("decoder init") ||
                error.Contains("exceeds max") || error.Contains("no suitable decoder") || error.Contains("-1010"));
            bool localRead = local && (error.Contains("content://") || error.Contains("permission") || error.Contains("not found") ||
                error.Contains("no such file") || error.Contains("403") || error.Contains("404") || error.Contains("access denied"));
            var kind = unsupported ? PlaybackErrorKind.UnsupportedFormat :
                remote ? PlaybackErrorKind.NetworkError : PlaybackErrorKind.FileCorrupted;
            string hint = unsupported ? "该视频编码或分辨率暂不支持播放" : localRead ? LocalReadFailure : UiStrings.PlaybackFailed;
            // Native errors can contain the entire URL, query, token or filesystem path.
            Debug.LogWarning("[UnityVideoPlayerBackend] VideoPlayer error: " + hint + " req=" + failedReq);
            CancelActivePrepareInternal();
            PlaybackFailed?.Invoke(failedReq, kind, hint);
        }

        private void OnVideoCompleted(VideoPlayer source)
        {
#if UNITY_ANDROID && !UNITY_EDITOR && ENABLE_PERSONAL_DOUYIN
            if (_usingNativeLivePlayer) return;
#endif
            if (_activeRequestId <= 0 || _boundPreparedRequestId != _activeRequestId)
            {
                return;
            }
            if (PlaybackCompleted != null)
            {
                PlaybackCompleted(_activeRequestId);
            }
        }

        // Keep the decoder target bound across layer/mesh transitions, including paused frames.
        internal void SetUnderlaySampling(bool active)
        {
            if (_underlaySampling == active) return;
            _underlaySampling = active;
            if (_renderTexture == null) return;
            ApplyVideoSampler();
            if (!active && _renderTexture.useMipMap && _videoMipsDirty && _renderTexture.IsCreated())
            {
                _renderTexture.GenerateMips();
                _videoMipsDirty = false;
            }
        }

        private void ApplyVideoSampler()
        {
            Shader.SetGlobalFloat(VideoNoMips, _renderTexture.useMipMap ? 0f : 1f);
            if (!_renderTexture.useMipMap)
            {
                _renderTexture.filterMode = FilterMode.Bilinear;
                _renderTexture.mipMapBias = 0f;
                _renderTexture.anisoLevel = 0;
                return;
            }
            // The oriented underlay bake is 1:1. Bias implicit LOD reads (including glass tint) to mip 0.
            _renderTexture.mipMapBias = _underlaySampling ? -_renderTexture.mipmapCount : 0f;
            _renderTexture.filterMode = _underlaySampling ? FilterMode.Bilinear : FilterMode.Trilinear;
            // Packed stereo uses a bounded isotropic footprint inside each eye.
            _renderTexture.anisoLevel = _underlaySampling ? 0 : _packedStereo ? 1 : 8;
        }

        private void OnVideoTextureWritten()
        {
            if (_renderTexture == null || !_renderTexture.useMipMap) return;
            _videoMipsDirty = _underlaySampling;
            if (!_underlaySampling) _renderTexture.GenerateMips();
        }

        private void EnsureRenderTexture(int videoWidth, int videoHeight)
        {
            int targetW = videoWidth;
            int targetH = videoHeight;
            int maxDim = Mathf.Max(targetW, targetH);
            int hardwareLimit = SystemInfo.maxTextureSize;
            int limit = hardwareLimit > 0 ? Mathf.Min(MaxRenderTextureDimension, hardwareLimit) : MaxRenderTextureDimension;
            if (maxDim > limit)
            {
                float scale = (float)limit / maxDim;
                targetW = Mathf.Max(16, Mathf.RoundToInt(targetW * scale));
                targetH = Mathf.Max(16, Mathf.RoundToInt(targetH * scale));
            }

            if (_renderTexture != null && _renderTexture.width == targetW && _renderTexture.height == targetH)
            {
                return;
            }

            // Q2.2: Bounded 4-slot RenderTexture reuse pool eliminates portrait<->landscape & VOD<->Live GPU alloc spikes!
            RenderTexture previous = _renderTexture;
            if (previous != null)
            {
                if (_videoPlayer != null) _videoPlayer.targetTexture = null;
                bool alreadyInPool = false;
                for (int i = 0; i < _rtPool.Count; i++)
                {
                    if (_rtPool[i] == previous) { alreadyInPool = true; break; }
                }
                // Don't retain large panoramic targets between videos.
                if (!alreadyInPool && (long)previous.width * previous.height > MaxMipPixels)
                {
                    previous.Release();
                    Destroy(previous);
                }
                else if (!alreadyInPool)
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
                    useMipMap = (long)targetW * targetH <= MaxMipPixels,
                    autoGenerateMips = false
                };
                _renderTexture.Create();
                RenderTextureAllocationCount++;
            }

            _videoMipsDirty = false;
            ApplyVideoSampler();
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
