using System;
using System.Collections;
using System.IO;
using System.Security.Cryptography;
using PhotonVR.Core;
using PhotonVR.Playback;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Networking;
using UnityEngine.Rendering;

namespace PhotonVR.Rendering.Depth3D
{
    public sealed class PlayerPrefsDepth3DSettingsStorage : IDepth3DSettingsStorage
    {
        public static readonly PlayerPrefsDepth3DSettingsStorage Instance = new PlayerPrefsDepth3DSettingsStorage();

        public bool HasKey(string key) => PlayerPrefs.HasKey(key);
        public int GetInt(string key, int defaultValue) => PlayerPrefs.GetInt(key, defaultValue);
        public void SetInt(string key, int value) => PlayerPrefs.SetInt(key, value);
        public float GetFloat(string key, float defaultValue) => PlayerPrefs.GetFloat(key, defaultValue);
        public void SetFloat(string key, float value) => PlayerPrefs.SetFloat(key, value);
        public void DeleteKey(string key) => PlayerPrefs.DeleteKey(key);
        public void Save() => PlayerPrefs.Save();
    }

    /// <summary>
    /// Orchestrates real-time 2D-to-3D video depth inference (backend-paced AsyncGPUReadback),
    /// R8 depth texture upload, eligibility & health gating, zero-overhead default-OFF behavior,
    /// independent depthVersion invalidation (switch/seek/geometry/toggle/ineligible), and shader binding.
    /// </summary>
    public sealed class VideoDepth3DController : MonoBehaviour
    {
        private static readonly int PropRotationDeg = Shader.PropertyToID("_RotationDeg");
        private static readonly int PropFlipY = Shader.PropertyToID("_FlipY");
        private static readonly int PropRotatePortrait = Shader.PropertyToID("_RotatePortrait");

        private const int InferWidth = NativeMnnDepthProvider.DefaultInputWidth;
        private const int InferHeight = NativeMnnDepthProvider.DefaultInputHeight;
        private const int InferWarmupSamples = 8;
        private float _smoothedInferMs;
        private int _timingSamples;
        private float TargetInferIntervalSeconds =>
            _timingSamples >= InferWarmupSamples && _smoothedInferMs >= 32f ? 1f / 20f : 1f / 30f;
        private const float StrengthFadeRate = 4.0f; // ~0.25s smooth fade
        private const int MaxConsecutiveReadbackErrors = 5;
        private const double SeekJumpThresholdSeconds = 0.35;
        private const float SeekNewFrameTimeoutSeconds = 0.50f;

        [Header("Bundled Shader (Serialized to Prevent Android Shader Stripping)")]
        [SerializeField] private Shader preprocessShader;

        [Header("Scene References")]
        [SerializeField] private SpatialScreenController screenController;
        [SerializeField] private UnityVideoPlayerBackend videoBackend;

        private Depth3DSettingsStore _settingsStore;
        private IVideoDepthProvider _provider;
        private NativeMnnDepthProvider _nativeProvider;
        private bool _ownsProvider;

        private RenderTexture _preprocessRt;
        private Material _preprocessMat;
        private Texture2D _depthTex;
        private byte[] _uploadR8;

        private bool _userEnabled = Depth3DSettingsStore.DefaultEnabled;
        private float _strength = Depth3DSettingsStore.DefaultStrength;
        private float _convergence = Depth3DSettingsStore.DefaultConvergence;
        private Depth3DDebugView _debugView = Depth3DDebugView.Stereo;

        private float _appliedStrength;
        private bool _lastUploadedRotated;
        private float _lastDepthUploadTime;
        internal bool PortraitPriority { get; set; }

        // Allow two 8 Hz intervals, never carrying detail across video requests or invalidations.
        internal bool HasFreshPortraitDetail(long request) => isActiveAndEnabled && _userEnabled &&
            IsEffectivelyActive && _hasValidDepthForCurrentRequest && _currentRequestSeq == request &&
            !IsUnhealthy && Time.unscaledTime - _lastDepthUploadTime <= 0.25f;
        private bool _loggedFirstDepth;
        private float _nextDepthLogTime;
        private float _inferMsSum;
        private int _inferSampleCount;
        private bool _hasValidDepthForCurrentRequest;
        private long _currentRequestSeq = -1;
        private long _depthVersion;
        private long _lastSubmittedVideoFrame = -1;
        private double _submitClock = double.NegativeInfinity;
        private bool _readbackInFlight;
        private bool _destroyed;
        private bool _androidStagingStarted;
        private bool _androidStagingFailed;
        private bool _forceRestageOnNextRetry;
        private bool _readbackUnsupported;
        private bool _gpuResourcesFailed;
        private int _consecutiveReadbackErrors;
        private string _localFailureReason = string.Empty;

        // Track playback time, seeking state, and geometry to invalidate stale depth immediately
        private bool _hasObservedVideoTime;
        private double _lastObservedVideoTimeSec;
        private bool _wasSeeking;
        private bool _awaitingPostSeekFrame;
        private long _seekStartFrameIndex = -1;
        private float _postSeekWaitStartTime;
        private int _lastGeometryRotDeg = -1;
        private bool _lastGeometryFlipY;
        private int _lastGeometryW = -1;
        private int _lastGeometryH = -1;

        private bool _isMono2D = true;
        private bool _isPanorama;
        private bool _isLiveVideo;
        private bool _lastEffectivelyActive;
        private bool _lastYieldCompositionLayer;
        private string _lastEligibilityReason = "disabled";
        private bool _lastSceneCut;
        private bool _initialized;

        // Cached shader state so default-OFF incurs zero per-frame material writes
        private bool _hasPushedVisuals;
        private Texture _pushedDepthTex;
        private float _pushedStrength;
        private float _pushedConvergence;
        private bool _pushedRotated;
        private int _pushedDebugView;

        public bool IsUserEnabled => _userEnabled;
        public float Strength => _strength;
        public float Convergence => _convergence;
        public Depth3DDebugView DebugView => _debugView;
        public float AppliedStrength => _appliedStrength;
        public bool IsEffectivelyActive => _lastEffectivelyActive;
        public string LastEligibilityReason => _lastEligibilityReason;
        public bool IsProviderReady => _provider != null && _provider.IsReady;
        public string BackendName => _provider != null ? _provider.BackendName : "none";
        public float LastInferMs => _provider != null ? _provider.LastInferMs : 0f;
        public long CompletedFrames => _provider != null ? _provider.CompletedFrames : 0L;
        public bool LastSceneCut => _lastSceneCut;
        public bool HasValidDepthForCurrentRequest => _hasValidDepthForCurrentRequest;
        public bool IsDepthRotated => _lastUploadedRotated;
        public long DepthVersion => _depthVersion;
        public Texture2D DepthTexture => _depthTex;
        public byte[] LatestDepthR8Copy => _uploadR8;

        public bool IsUnhealthy
        {
            get
            {
                if (_readbackUnsupported || _gpuResourcesFailed || _androidStagingFailed ||
                    _consecutiveReadbackErrors >= MaxConsecutiveReadbackErrors)
                {
                    return true;
                }
                if (_provider != null)
                {
                    if (_provider.HasInitFailed || _provider.ConsecutiveErrors >= NativeMnnDepthProvider.MaxConsecutiveErrors)
                    {
                        return true;
                    }
                }
                return false;
            }
        }

        public string LastError
        {
            get
            {
                if (!string.IsNullOrEmpty(_localFailureReason)) return _localFailureReason;
                return _provider != null ? _provider.LastError : string.Empty;
            }
        }

        /// <summary>
        /// True only when 2D-to-3D is enabled, eligible for the current flat mono VOD clip,
        /// and healthy/initializing. On failure, returns false so composition layer rendering resumes automatically.
        /// </summary>
        public bool ShouldYieldCompositionLayer
        {
            get
            {
                if (!isActiveAndEnabled) return false;
                if (!_userEnabled || !_isMono2D || _isPanorama || _isLiveVideo || IsUnhealthy)
                {
                    return false;
                }
                if (_androidStagingStarted)
                {
                    return true;
                }
                return _provider != null && (_provider.IsReady || _provider.IsInitializing);
            }
        }

        public event Action<bool> EffectiveActiveChanged;
        public event Action<bool> YieldCompositionLayerChanged;

        public void Configure(
            SpatialScreenController screen,
            UnityVideoPlayerBackend backend,
            Shader preprocess = null)
        {
            if (screen != null) screenController = screen;
            if (backend != null) videoBackend = backend;
            if (preprocess != null) preprocessShader = preprocess;
        }

        public void Initialize(
            Depth3DSettingsStore settingsStore = null,
            IVideoDepthProvider customProvider = null)
        {
            if (_initialized) return;
            _initialized = true;

            _settingsStore = settingsStore ?? new Depth3DSettingsStore(PlayerPrefsDepth3DSettingsStorage.Instance);
            _userEnabled = _settingsStore.LoadEnabled();
            _strength = _settingsStore.LoadStrength();
            _convergence = _settingsStore.LoadConvergence();

            if (customProvider != null)
            {
                _provider = customProvider;
                _nativeProvider = customProvider as NativeMnnDepthProvider;
                _ownsProvider = false;
            }

            // Lazy-allocate NativeMnnDepthProvider and GPU textures only when user enables 2D-to-3D.
            if (_userEnabled)
            {
                BeginOrRetryProviderInitialization(forceRestage: false);
            }
            SyncYieldCompositionLayerFlag();
        }

        public void SetUserEnabled(bool enabled)
        {
            EnsureInitialized();
            if (_userEnabled == enabled)
            {
                if (enabled && IsUnhealthy)
                {
                    bool shouldForceRestage = _forceRestageOnNextRetry || _androidStagingFailed ||
                        (_provider != null && _provider.HasInitFailed);
                    ClearTransientHealthErrors();
                    BeginOrRetryProviderInitialization(forceRestage: shouldForceRestage);
                    SyncYieldCompositionLayerFlag();
                }
                return;
            }

            _userEnabled = enabled;
            _settingsStore.SaveEnabled(enabled);

            if (enabled)
            {
                bool shouldForceRestage = _forceRestageOnNextRetry || _androidStagingFailed ||
                    (_provider != null && _provider.HasInitFailed);
                ClearTransientHealthErrors();
                InvalidateDepth("user_enabled");
                BeginOrRetryProviderInitialization(forceRestage: shouldForceRestage);
            }
            else
            {
                if (IsUnhealthy)
                {
                    _forceRestageOnNextRetry = true;
                }
                _loggedFirstDepth = false;
                _inferMsSum = 0f;
                _inferSampleCount = 0;
                _debugView = Depth3DDebugView.Stereo;
                _lastEligibilityReason = "disabled";
                StopDepthPipeline();
            }

            SyncYieldCompositionLayerFlag();
        }

        private void StopDepthPipeline()
        {
            StopAllCoroutines();
            _timingSamples = 0;
            _smoothedInferMs = 0f;
            _androidStagingStarted = false;
            _wasSeeking = _awaitingPostSeekFrame = false;
            // Advance the version before a quick re-enable can accept an older GPU or worker result.
            InvalidateDepth("disabled");
            UpdateEffectiveActiveFlag(false);
        }

        private void OnDisable()
        {
            if (!_initialized) return;
            StopDepthPipeline();
            SyncYieldCompositionLayerFlag();
        }

        private void OnEnable()
        {
            if (!_initialized || !_userEnabled) return;
            if (!IsUnhealthy) BeginOrRetryProviderInitialization(_forceRestageOnNextRetry);
            SyncYieldCompositionLayerFlag();
        }

        public void SetStrength(float strength)
        {
            EnsureInitialized();
            _strength = Depth3DSettingsStore.ClampStrength(strength);
            _settingsStore.SaveStrength(_strength);
            RefreshPausedVisuals();
        }

        public void SetConvergence(float convergence)
        {
            EnsureInitialized();
            _convergence = Depth3DSettingsStore.ClampConvergence(convergence);
            _settingsStore.SaveConvergence(_convergence);
            RefreshPausedVisuals();
        }

        private void RefreshPausedVisuals()
        {
            // Apply menu edits immediately to the last valid depth, even without a new decoder frame.
            if (videoBackend == null || videoBackend.IsPlaying || videoBackend.IsSeeking ||
                !_userEnabled || !IsEffectivelyActive || !_hasValidDepthForCurrentRequest || IsUnhealthy ||
                videoBackend.LastAttemptRequestId != _currentRequestSeq || screenController == null ||
                screenController.IsTransitionActive) return;
            _appliedStrength = _strength;
            PushVisualsToScreen((int)_debugView);
        }

        public Depth3DDebugView CycleDebugView()
        {
            EnsureInitialized();
            _debugView = (Depth3DDebugView)(((int)_debugView + 1) % 3);
            return _debugView;
        }

        public void SetDebugView(Depth3DDebugView view)
        {
            EnsureInitialized();
            _debugView = view;
        }

        /// <summary>
        /// Explicitly invalidates cached depth, in-flight readbacks, and temporal stabilizer history.
        /// Used on video switch, seek, restart, re-enable, ineligibility, or geometry/orientation changes.
        /// </summary>
        public void InvalidateDepth(string reason = null)
        {
            _depthVersion++;
            _hasValidDepthForCurrentRequest = false;
            _lastSubmittedVideoFrame = -1;
            _submitClock = double.NegativeInfinity;
            _lastSceneCut = false;
            _hasObservedVideoTime = false;
            _appliedStrength = 0f;
            _provider?.NotifyVideoChanged(_depthVersion);
            if (_hasPushedVisuals || _userEnabled)
            {
                PushVisualsToScreen(0);
            }
        }

        public void NotifyVideoContext(long requestSeq, bool isMono2D, bool isPanorama, bool isLiveVideo)
        {
            EnsureInitialized();
            bool seqChanged = requestSeq != _currentRequestSeq;
            bool becameIneligible = (_isMono2D && !isMono2D) || (!_isPanorama && isPanorama) || (!_isLiveVideo && isLiveVideo);

            _isMono2D = isMono2D;
            _isPanorama = isPanorama;
            _isLiveVideo = isLiveVideo;

            if (seqChanged)
            {
                _currentRequestSeq = requestSeq;
                _lastGeometryRotDeg = -1;
                _lastGeometryW = -1;
                _lastGeometryH = -1;
                _wasSeeking = false;
                _awaitingPostSeekFrame = false;
                InvalidateDepth("request_changed");
            }
            else if (becameIneligible)
            {
                // Advance depthVersion, clear provider mailbox, and immediately zero out warp.
                InvalidateDepth("became_ineligible");
            }

            SyncYieldCompositionLayerFlag();
        }

        public void Tick(float deltaTime)
        {
            if (!_initialized || !isActiveAndEnabled) return;

            // Default-OFF fast path: zero allocations, zero GPU work, zero material writes.
            if (!_userEnabled)
            {
                if (_appliedStrength > 0f || (_hasPushedVisuals && (_pushedStrength > 0f || _pushedDebugView != 0)))
                {
                    _appliedStrength = 0f;
                    PushVisualsToScreen(0);
                }
                UpdateEffectiveActiveFlag(false);
                SyncYieldCompositionLayerFlag();
                return;
            }

            if (IsUnhealthy)
            {
                _forceRestageOnNextRetry = true;
                _lastEligibilityReason = "unhealthy";
                _hasValidDepthForCurrentRequest = false;
                _appliedStrength = 0f;
                UpdateEffectiveActiveFlag(false);
                PushVisualsToScreen(0);
                SyncYieldCompositionLayerFlag();
                return;
            }

            bool isTransitioning = screenController != null && screenController.IsTransitionActive;
            bool providerReady = _provider != null && _provider.IsHealthy;

            Depth3DEligibilityResult eval = Depth3DEligibility.Evaluate(
                userEnabled: _userEnabled,
                isMono2D: _isMono2D,
                isPanorama: _isPanorama,
                isLiveVideo: _isLiveVideo,
                isTransitioning: isTransitioning,
                providerReady: providerReady);

            _lastEligibilityReason = eval.Reason;
            bool shouldRun = eval.Active;
            UpdateEffectiveActiveFlag(shouldRun);
            SyncYieldCompositionLayerFlag();

            bool seekGatingSubmission = false;
            if (shouldRun)
            {
                seekGatingSubmission = HandleSeekGatingAndJumpDetection(deltaTime);

                // Always detect rotation/flipY/dimension changes BEFORE consuming outputs or skipping on _readbackInFlight.
                CheckGeometryChangedAndInvalidate();

                if (!EnsureGpuResources())
                {
                    _lastEligibilityReason = "unhealthy";
                    _hasValidDepthForCurrentRequest = false;
                    _appliedStrength = 0f;
                    UpdateEffectiveActiveFlag(false);
                    PushVisualsToScreen(0);
                    SyncYieldCompositionLayerFlag();
                    return;
                }

                if (!seekGatingSubmission)
                {
                    ConsumeCompletedDepthIfAvailable();
                    TrySubmitVideoFrameIfDue();
                }
            }

            // Immediately zero out on non-mono/panorama/live/unhealthy/seeking; smooth fade only on normal transitions.
            bool immediateClear = !_userEnabled || !_isMono2D || _isPanorama || _isLiveVideo || IsUnhealthy || seekGatingSubmission;
            if (immediateClear)
            {
                _appliedStrength = 0f;
            }
            else
            {
                float targetStrength = (shouldRun && _hasValidDepthForCurrentRequest) ? _strength : 0f;
                float step = Mathf.Max(0.001f, deltaTime) * StrengthFadeRate;
                _appliedStrength = Mathf.MoveTowards(_appliedStrength, targetStrength, step);
            }

            int activeDebugView = (shouldRun && !seekGatingSubmission && _hasValidDepthForCurrentRequest) ? (int)_debugView : 0;
            PushVisualsToScreen(activeDebugView);
        }

        private bool HandleSeekGatingAndJumpDetection(float deltaTime)
        {
            if (videoBackend == null)
            {
                _hasObservedVideoTime = false;
                _wasSeeking = false;
                _awaitingPostSeekFrame = false;
                return false;
            }

            if (videoBackend.IsSeeking)
            {
                if (!_wasSeeking || _hasValidDepthForCurrentRequest || _appliedStrength > 0f)
                {
                    _seekStartFrameIndex = videoBackend.LastRenderedFrameIndex;
                    InvalidateDepth("backend_seeking");
                }
                _wasSeeking = true;
                _awaitingPostSeekFrame = true;
                _hasObservedVideoTime = false;
                return true;
            }

            if (_wasSeeking)
            {
                _wasSeeking = false;
                _postSeekWaitStartTime = Time.unscaledTime;
            }

            if (_awaitingPostSeekFrame)
            {
                long curFrame = videoBackend.LastRenderedFrameIndex;
                bool frameAdvanced = curFrame >= 0 && curFrame != _seekStartFrameIndex;
                bool timedOut = (Time.unscaledTime - _postSeekWaitStartTime) >= SeekNewFrameTimeoutSeconds;
                if (!frameAdvanced && !timedOut)
                {
                    return true;
                }
                _awaitingPostSeekFrame = false;
            }

            if (!videoBackend.HasRenderedFrameForCurrentVideo)
            {
                _hasObservedVideoTime = false;
                return false;
            }

            double curTime = videoBackend.CurrentTimeSeconds;
            if (double.IsNaN(curTime) || double.IsInfinity(curTime))
            {
                return false;
            }

            if (_hasObservedVideoTime)
            {
                double dt = curTime - _lastObservedVideoTimeSec;
                double maxForward = Math.Max(0.05, deltaTime) + SeekJumpThresholdSeconds;
                if (dt < -SeekJumpThresholdSeconds || dt > maxForward)
                {
                    InvalidateDepth("seek_or_restart");
                }
            }

            _lastObservedVideoTimeSec = curTime;
            _hasObservedVideoTime = true;
            return false;
        }

        private void CheckGeometryChangedAndInvalidate()
        {
            if (videoBackend == null || screenController == null)
            {
                return;
            }
            RenderTexture videoTex = videoBackend.OutputTexture;
            if (videoTex == null || videoTex.width <= 0 || videoTex.height <= 0)
            {
                return;
            }

            int rotDeg = Mathf.RoundToInt(screenController.CurrentRotationDegrees);
            int normRot = ((rotDeg % 360) + 360) % 360;
            bool flipY = screenController.CurrentFlipY;
            int srcW = videoBackend.VideoWidth > 0 ? videoBackend.VideoWidth : videoTex.width;
            int srcH = videoBackend.VideoHeight > 0 ? videoBackend.VideoHeight : videoTex.height;

            if (_lastGeometryRotDeg >= 0 &&
                (_lastGeometryRotDeg != normRot || _lastGeometryFlipY != flipY || _lastGeometryW != srcW || _lastGeometryH != srcH))
            {
                InvalidateDepth("geometry_changed");
            }
            _lastGeometryRotDeg = normRot;
            _lastGeometryFlipY = flipY;
            _lastGeometryW = srcW;
            _lastGeometryH = srcH;
        }

        private void EnsureInitialized()
        {
            if (!_initialized)
            {
                Initialize();
            }
        }

        private void ClearTransientHealthErrors()
        {
            _androidStagingFailed = false;
            _gpuResourcesFailed = false;
            _consecutiveReadbackErrors = 0;
            _localFailureReason = string.Empty;
        }

        private void BeginOrRetryProviderInitialization(bool forceRestage)
        {
            if (!isActiveAndEnabled || !_userEnabled || _androidStagingStarted) return;
            if (!SystemInfo.supportsAsyncGPUReadback)
            {
                _readbackUnsupported = true;
                _localFailureReason = "SystemInfo.supportsAsyncGPUReadback is false";
                Debug.LogWarning("[PhotonDepth3D] " + _localFailureReason);
                return;
            }

            if (_provider == null)
            {
                _nativeProvider = new NativeMnnDepthProvider(InferWidth, InferHeight, NativeMnnDepthProvider.DefaultNumThreads);
                _provider = _nativeProvider;
                _ownsProvider = true;
            }

#if UNITY_ANDROID && !UNITY_EDITOR
            if (_nativeProvider != null && !_provider.IsReady && !_provider.IsInitializing)
            {
                _androidStagingStarted = true;
                _androidStagingFailed = false;
                _forceRestageOnNextRetry = false;
                StartCoroutine(StageAndroidModelAndStartProvider(_nativeProvider, forceRestage));
                return;
            }
#endif
            _forceRestageOnNextRetry = false;
            if (_provider.HasInitFailed || _provider.ConsecutiveErrors >= NativeMnnDepthProvider.MaxConsecutiveErrors)
            {
                _provider.RetryInitialize();
            }
            else
            {
                _provider.EnsureInitialized();
            }
            _provider.NotifyVideoChanged(_depthVersion);
        }

#if UNITY_ANDROID && !UNITY_EDITOR
        // NOTE: No catch blocks in this iterator method (C# CS1626 forbids yield return inside try/catch).
        // All file I/O exceptions are handled in non-iterator helper methods below.
        private IEnumerator StageAndroidModelAndStartProvider(NativeMnnDepthProvider nativeProvider, bool forceRestage)
        {
            const string relPath = "Depth3D/zipdepth_320x192.mnn";
            const string relShaPath = "Depth3D/zipdepth_320x192.mnn.sha256";
            string targetDir = Path.Combine(Application.persistentDataPath, "depth3d");
            string targetFile = Path.Combine(targetDir, "zipdepth_320x192.mnn");
            string tempFile = targetFile + ".tmp";
            string sidecarFile = targetFile + ".meta_info";
            bool stagedOk = false;
            string failureReason = string.Empty;

            try
            {
                // Fetch optional SHA-256 sidecar shipped alongside the MNN model in StreamingAssets.
                string expectedSha256 = string.Empty;
                string shaUri = Path.Combine(Application.streamingAssetsPath, relShaPath).Replace("\\", "/");
                using (var shaReq = UnityWebRequest.Get(shaUri))
                {
                    yield return shaReq.SendWebRequest();
                    if (this == null || !isActiveAndEnabled || !_userEnabled) yield break;
                    if (shaReq.result == UnityWebRequest.Result.Success && shaReq.downloadHandler != null)
                    {
                        expectedSha256 = ParseSha256Hex(shaReq.downloadHandler.text);
                    }
                }

                long expectedAssetSize = TryQueryAndroidAssetLength(relPath);
                bool canReuse = !forceRestage && TryVerifyAndroidCachedModel(
                    targetFile, sidecarFile, expectedAssetSize, expectedSha256);

                if (canReuse)
                {
                    stagedOk = true;
                }
                else if (TryPrepareAndroidStagingDirectory(targetDir, tempFile, out failureReason))
                {
                    string uri = Path.Combine(Application.streamingAssetsPath, relPath).Replace("\\", "/");
                    using (var req = UnityWebRequest.Get(uri))
                    {
                        req.downloadHandler = new DownloadHandlerFile(tempFile);
                        yield return req.SendWebRequest();
                        if (this == null || !isActiveAndEnabled || !_userEnabled) yield break;

                        if (req.result == UnityWebRequest.Result.Success)
                        {
                            stagedOk = TryCommitAndroidStagedModel(
                                tempFile,
                                targetFile,
                                sidecarFile,
                                expectedAssetSize,
                                expectedSha256,
                                out failureReason);
                        }
                        else
                        {
                            failureReason = "Failed to stage Android MNN model: " + (req.error ?? req.result.ToString());
                        }
                    }
                }
            }
            finally
            {
                CleanupTempFile(tempFile);
                _androidStagingStarted = false;
            }

            if (this == null || !isActiveAndEnabled || !_userEnabled) yield break;

            if (stagedOk && File.Exists(targetFile))
            {
                _androidStagingFailed = false;
                _localFailureReason = string.Empty;
                nativeProvider.SetPreparedModelPath(targetFile);
                if (nativeProvider.HasInitFailed || nativeProvider.ConsecutiveErrors >= NativeMnnDepthProvider.MaxConsecutiveErrors)
                {
                    nativeProvider.RetryInitialize();
                }
                else
                {
                    nativeProvider.EnsureInitialized();
                }
                nativeProvider.NotifyVideoChanged(_depthVersion);
            }
            else
            {
                _androidStagingFailed = true;
                _forceRestageOnNextRetry = true;
                _localFailureReason = string.IsNullOrEmpty(failureReason) ? "Android MNN model staging failed" : failureReason;
                Debug.LogWarning("[PhotonDepth3D] " + _localFailureReason);
                // Never pass an unverified/stale file to SetPreparedModelPath.
                nativeProvider.NotifyModelStagingFailed(_localFailureReason);
            }

            SyncYieldCompositionLayerFlag();
        }

        private static string ParseSha256Hex(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return string.Empty;
            string token = text.Trim().Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)[0];
            return token.Length == 64 ? token.ToLowerInvariant() : string.Empty;
        }

        private static string ComputeFileSha256Hex(string filePath)
        {
            using (var stream = File.OpenRead(filePath))
            using (var sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(stream);
                var chars = new char[hash.Length * 2];
                const string hex = "0123456789abcdef";
                for (int i = 0; i < hash.Length; i++)
                {
                    chars[i * 2] = hex[hash[i] >> 4];
                    chars[i * 2 + 1] = hex[hash[i] & 0x0F];
                }
                return new string(chars);
            }
        }

        private static bool TryVerifyAndroidCachedModel(
            string targetFile,
            string sidecarFile,
            long expectedAssetSize,
            string expectedSha256)
        {
            try
            {
                if (!File.Exists(targetFile) || !File.Exists(sidecarFile))
                {
                    return false;
                }
                long existingLen = new FileInfo(targetFile).Length;
                if (expectedAssetSize > 0 ? existingLen != expectedAssetSize : existingLen <= 1024 * 1024)
                {
                    return false;
                }

                string storedSidecar = File.ReadAllText(sidecarFile).Trim();
                string actualSha = ComputeFileSha256Hex(targetFile);
                if (!string.IsNullOrEmpty(expectedSha256) &&
                    !string.Equals(actualSha, expectedSha256, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }

                string expectedSidecar = existingLen + "|" + actualSha + "|" + Application.version;
                return string.Equals(storedSidecar, expectedSidecar, StringComparison.Ordinal);
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static bool TryPrepareAndroidStagingDirectory(string targetDir, string tempFile, out string failureReason)
        {
            failureReason = string.Empty;
            try
            {
                Directory.CreateDirectory(targetDir);
                CleanupTempFile(tempFile);
                return true;
            }
            catch (Exception ex)
            {
                failureReason = "Failed to prepare Android depth staging dir: " + ex.Message;
                return false;
            }
        }

        private static bool TryCommitAndroidStagedModel(
            string tempFile,
            string targetFile,
            string sidecarFile,
            long expectedAssetSize,
            string expectedSha256,
            out string failureReason)
        {
            failureReason = string.Empty;
            try
            {
                if (!File.Exists(tempFile))
                {
                    failureReason = "Staged MNN temp file missing after download";
                    return false;
                }

                long copiedLen = new FileInfo(tempFile).Length;
                bool sizeValid = expectedAssetSize > 0 ? (copiedLen == expectedAssetSize) : (copiedLen > 1024 * 1024);
                if (!sizeValid)
                {
                    failureReason = $"Staged MNN size invalid: copied={copiedLen}, expected={expectedAssetSize}";
                    return false;
                }

                string actualSha = ComputeFileSha256Hex(tempFile);
                if (!string.IsNullOrEmpty(expectedSha256) &&
                    !string.Equals(actualSha, expectedSha256, StringComparison.OrdinalIgnoreCase))
                {
                    failureReason = $"Staged MNN sha256 mismatch: actual={actualSha.Substring(0, 12)}, expected={expectedSha256.Substring(0, 12)}";
                    return false;
                }

                if (File.Exists(targetFile)) File.Delete(targetFile);
                File.Move(tempFile, targetFile);
                File.WriteAllText(sidecarFile, copiedLen + "|" + actualSha + "|" + Application.version);
                return true;
            }
            catch (Exception ex)
            {
                failureReason = "Failed to commit staged Android MNN model: " + ex.Message;
                return false;
            }
        }

        private static void CleanupTempFile(string tempPath)
        {
            try
            {
                if (!string.IsNullOrEmpty(tempPath) && File.Exists(tempPath))
                {
                    File.Delete(tempPath);
                }
            }
            catch (Exception)
            {
            }
        }

        private static long TryQueryAndroidAssetLength(string assetRelPath)
        {
            AndroidJavaObject afd = null;
            try
            {
                using (var unityPlayer = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                using (var activity = unityPlayer.GetStatic<AndroidJavaObject>("currentActivity"))
                using (var assets = activity.Call<AndroidJavaObject>("getAssets"))
                {
                    afd = assets.Call<AndroidJavaObject>("openFd", assetRelPath);
                    return afd != null ? afd.Call<long>("getLength") : -1L;
                }
            }
            catch (Exception)
            {
                return -1L;
            }
            finally
            {
                if (afd != null)
                {
                    try { afd.Call("close"); } catch (Exception) { }
                    afd.Dispose();
                }
            }
        }
#endif

        private bool EnsureGpuResources()
        {
            try
            {
                if (_preprocessRt == null)
                {
                    var rt = new RenderTexture(InferWidth, InferHeight, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB)
                    {
                        name = "Depth3DPreprocess_RT",
                        useMipMap = false,
                        autoGenerateMips = false,
                        wrapMode = TextureWrapMode.Clamp,
                        filterMode = FilterMode.Bilinear
                    };
                    if (!rt.Create())
                    {
                        DestroySafe(rt);
                        MarkGpuResourcesFailed("Failed to create Depth3DPreprocess_RT");
                        return false;
                    }
                    _preprocessRt = rt;
                }

                if (_preprocessMat == null)
                {
                    Shader sh = preprocessShader != null ? preprocessShader : Shader.Find("PhotonVR/SpatialDepthPreprocess");
                    if (sh == null || !sh.isSupported)
                    {
                        MarkGpuResourcesFailed("Shader PhotonVR/SpatialDepthPreprocess unavailable or unsupported");
                        return false;
                    }
                    _preprocessMat = new Material(sh) { name = "Depth3DPreprocess_Mat" };
                    ReadbackOrientationProbe.Begin(_preprocessMat);
                }

                if (_depthTex == null)
                {
                    var tex = new Texture2D(InferWidth, InferHeight, TextureFormat.R8, mipChain: false, linear: true)
                    {
                        name = "Depth3DNearMap_R8",
                        filterMode = FilterMode.Bilinear,
                        wrapMode = TextureWrapMode.Clamp
                    };
                    _uploadR8 = new byte[InferWidth * InferHeight];
                    for (int i = 0; i < _uploadR8.Length; i++)
                    {
                        _uploadR8[i] = 90;
                    }
                    tex.LoadRawTextureData(_uploadR8);
                    tex.Apply(updateMipmaps: false, makeNoLongerReadable: false);
                    _depthTex = tex;
                }

                return _preprocessRt != null && _preprocessMat != null && _depthTex != null;
            }
            catch (Exception ex)
            {
                MarkGpuResourcesFailed("GPU resource initialization exception: " + ex.Message);
                return false;
            }
        }

        private void MarkGpuResourcesFailed(string reason)
        {
            _gpuResourcesFailed = true;
            _localFailureReason = reason;
            Debug.LogWarning("[PhotonDepth3D] " + reason);
        }

        private void ConsumeCompletedDepthIfAvailable()
        {
            if (_provider == null || _depthTex == null || _uploadR8 == null)
            {
                return;
            }

            bool rotated;
            float inferMs;
            bool sceneCut;
            if (!_provider.TryConsumeLatest(_depthVersion, _uploadR8, out rotated, out inferMs, out sceneCut))
            {
                return;
            }

            _depthTex.LoadRawTextureData(_uploadR8);
            _depthTex.Apply(updateMipmaps: false, makeNoLongerReadable: false);
            _lastUploadedRotated = rotated;
            _lastDepthUploadTime = Time.unscaledTime;
            _lastSceneCut = sceneCut;
            _hasValidDepthForCurrentRequest = true;

            // Count only successfully uploaded frames, never stale results or idle ticks.
            float now = Time.unscaledTime;
            if (!_loggedFirstDepth)
            {
                _loggedFirstDepth = true;
                _nextDepthLogTime = now + 10f;
                Debug.Log($"[PhotonDepth3D] First depth ready: backend={BackendName} inferMs={inferMs:F2} rotated={rotated}");
                return;
            }
            // Exclude the cold first frame. Start with a mean, then smooth independently of logging windows.
            _timingSamples = Mathf.Min(_timingSamples + 1, InferWarmupSamples);
            _smoothedInferMs += (inferMs - _smoothedInferMs) / _timingSamples;
            _inferMsSum += inferMs;
            _inferSampleCount++;
            if (now >= _nextDepthLogTime)
            {
                Debug.Log($"[PhotonDepth3D] Steady: backend={BackendName} inferMs={_inferMsSum / _inferSampleCount:F2} samples={_inferSampleCount}");
                _nextDepthLogTime = now + 10f;
                _inferMsSum = 0f;
                _inferSampleCount = 0;
            }
        }

        private void TrySubmitVideoFrameIfDue()
        {
            if (_readbackInFlight || videoBackend == null || screenController == null || _preprocessRt == null || _preprocessMat == null)
            {
                return;
            }
            if (!videoBackend.CanSampleTexture || !videoBackend.HasRenderedFrameForCurrentVideo)
            {
                return;
            }

            RenderTexture videoTex = videoBackend.OutputTexture;
            if (videoTex == null || videoTex.width <= 0 || videoTex.height <= 0)
            {
                return;
            }

            long attemptId = videoBackend.LastAttemptRequestId;
            if (attemptId != _currentRequestSeq)
            {
                return;
            }

            double now = Time.unscaledTimeAsDouble;
            double interval = PortraitPriority ? 1f / 8f : TargetInferIntervalSeconds;
            if (now < _submitClock + interval)
            {
                return;
            }

            long frameIdx = videoBackend.LastRenderedFrameIndex;
            if (_hasValidDepthForCurrentRequest && frameIdx >= 0 && frameIdx == _lastSubmittedVideoFrame)
            {
                return;
            }

            int rotDeg = Mathf.RoundToInt(screenController.CurrentRotationDegrees);
            int normRot = ((rotDeg % 360) + 360) % 360;
            bool flipY = screenController.CurrentFlipY;
            int srcW = videoBackend.VideoWidth > 0 ? videoBackend.VideoWidth : videoTex.width;
            int srcH = videoBackend.VideoHeight > 0 ? videoBackend.VideoHeight : videoTex.height;
            bool swapDims = normRot == 90 || normRot == 270;
            int displayW = swapDims ? srcH : srcW;
            int displayH = swapDims ? srcW : srcH;
            bool rotatePortrait = Depth3DEligibility.ShouldRotatePortraitForInference(displayW, displayH);

            if (!ReadbackOrientationProbe.TryApply(_preprocessMat)) return;
            _preprocessMat.SetFloat(PropRotationDeg, normRot);
            _preprocessMat.SetFloat(PropFlipY, flipY ? 1f : 0f);
            _preprocessMat.SetFloat(PropRotatePortrait, rotatePortrait ? 1f : 0f);

            Graphics.Blit(videoTex, _preprocessRt, _preprocessMat);

            long capturedVersion = _depthVersion;
            bool capturedRotated = rotatePortrait;

            _readbackInFlight = true;
            _lastSubmittedVideoFrame = frameIdx;
            // Keep the inference cadence across 72/90 Hz render ticks. Drop missed slots after stalls.
            double due = _submitClock + interval;
            _submitClock = !PortraitPriority && now - due < interval * 0.5 ? due : now;

            try
            {
                AsyncGPUReadback.Request(_preprocessRt, 0, TextureFormat.RGBA32, request =>
                {
                    _readbackInFlight = false;
                    if (_destroyed || this == null)
                    {
                        ReleasePreprocessTarget();
                        return;
                    }
                    if (!isActiveAndEnabled || !_userEnabled || capturedVersion != _depthVersion) return;
                    if (request.hasError)
                    {
                        RecordReadbackFailure("AsyncGPUReadback failed");
                        return;
                    }

                    _consecutiveReadbackErrors = 0;
                    if (_provider == null || !_provider.IsHealthy)
                    {
                        return;
                    }

                    NativeArray<byte> data = request.GetData<byte>();
                    _provider.SubmitRgbaFrame(data, InferWidth, InferHeight, flipY: true, capturedVersion, capturedRotated);
                });
            }
            catch (Exception ex)
            {
                _readbackInFlight = false;
                RecordReadbackFailure("AsyncGPUReadback.Request exception: " + ex.Message);
            }
        }

        private void RecordReadbackFailure(string reason)
        {
            _consecutiveReadbackErrors++;
            _localFailureReason = reason + " (consecutive=" + _consecutiveReadbackErrors + ")";
            Debug.LogWarning("[PhotonDepth3D] " + _localFailureReason);
            if (_consecutiveReadbackErrors >= MaxConsecutiveReadbackErrors)
            {
                _hasValidDepthForCurrentRequest = false;
                _appliedStrength = 0f;
                PushVisualsToScreen(0);
                SyncYieldCompositionLayerFlag();
            }
        }

        private void PushVisualsToScreen(int activeDebugView)
        {
            if (screenController == null) return;

            if (_hasPushedVisuals &&
                ReferenceEquals(_pushedDepthTex, _depthTex) &&
                Mathf.Approximately(_pushedStrength, _appliedStrength) &&
                Mathf.Approximately(_pushedConvergence, _convergence) &&
                _pushedRotated == _lastUploadedRotated &&
                _pushedDebugView == activeDebugView)
            {
                return;
            }

            _hasPushedVisuals = true;
            _pushedDepthTex = _depthTex;
            _pushedStrength = _appliedStrength;
            _pushedConvergence = _convergence;
            _pushedRotated = _lastUploadedRotated;
            _pushedDebugView = activeDebugView;

            screenController.SetDepth3DVisuals(
                depthTex: _depthTex,
                strength: _appliedStrength,
                convergence: _convergence,
                rotated: _lastUploadedRotated,
                debugView: activeDebugView);
        }

        private void UpdateEffectiveActiveFlag(bool active)
        {
            if (_lastEffectivelyActive == active) return;
            _lastEffectivelyActive = active;
            EffectiveActiveChanged?.Invoke(active);
        }

        private void SyncYieldCompositionLayerFlag()
        {
            bool yieldLayer = ShouldYieldCompositionLayer;
            if (_lastYieldCompositionLayer == yieldLayer) return;
            _lastYieldCompositionLayer = yieldLayer;
            YieldCompositionLayerChanged?.Invoke(yieldLayer);
        }

        private static void DestroySafe(UnityEngine.Object obj)
        {
            if (obj == null) return;
            if (Application.isPlaying) Destroy(obj);
            else DestroyImmediate(obj);
        }

        private void ReleasePreprocessTarget()
        {
            if (_preprocessRt == null) return;
            _preprocessRt.Release();
            DestroySafe(_preprocessRt);
            _preprocessRt = null;
        }

        private void OnDestroy()
        {
            _destroyed = true;
            if (screenController != null && _hasPushedVisuals)
            {
                screenController.SetDepth3DVisuals(null, 0f, _convergence, false, 0);
            }

            if (_ownsProvider && _provider != null)
            {
                _provider.Dispose();
                _provider = null;
                _nativeProvider = null;
            }

            // The readback callback owns the target until the GPU has finished copying it.
            if (!_readbackInFlight) ReleasePreprocessTarget();
            DestroySafe(_preprocessMat);
            _preprocessMat = null;
            DestroySafe(_depthTex);
            _depthTex = null;
        }
    }
}
