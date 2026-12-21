using System;
using UnityEngine;

namespace PhotonVR.Rendering
{
    /// <summary>
    /// Deterministic Phase B + Phase C state machine governing:
    /// - Phase B: OpenXR Planar Quad (LocalTexture) with intermediate RT blit dirty tracking,
    ///   conflict/occlusion auto-fallback, swipe-preview immediate yield, texture pool reuse safety,
    ///   pause retention, and non-retrying failure recovery.
    /// - Phase C-1: Independent opt-in OpenXR Cylinder (XR_KHR_composition_layer_cylinder) with exact
    ///   geometry derivation/alignment verification and curvature-animation mesh hold.
    /// - Phase C-2: Independent opt-in Live Direct AndroidSurface (XR_KHR_android_surface_swapchain)
    ///   with throttled acquisition polling, generation-validated first-frame gating, timeout fallback,
    ///   and synchronous AndroidSurfaceInvalidating BEFORE layer disable/destroy.
    /// </summary>
    public sealed class VideoCompositionStateMachine : IDisposable
    {
        public const float DefaultAndroidSurfacePollIntervalSeconds = 0.08f;
        public const float DefaultAndroidSurfaceAcquireTimeoutSeconds = 3.0f;
        public const float DefaultDirectFirstFrameTimeoutSeconds = 4.5f;

        private readonly IVideoCompositionLayerBackend _backend;
        private readonly IVideoIntermediateBlitPass _blitPass;
        private readonly IVideoSurfacePresenter _presenter;
        private readonly Action<string> _logger;

        private VideoDisplayMode _requestedMode = VideoDisplayMode.Compatible;
        private VideoCompositionContext _context = VideoCompositionContext.CreateDefault();

        // Phase C independent opt-ins (both default OFF until real-device verified)
        private bool _cylinderExperimentalEnabled;
        private bool _liveDirectSurfaceEnabled;

        private long _activeRequestId = -1;
        private Texture _sourceTexture;
        private int _sourceWidth;
        private int _sourceHeight;
        private bool _firstFrameArrived;
        private bool _isPaused;
        private bool _playbackError;
        private bool _sessionLost;

        // Intermediate RT blit dirty tracking (LocalTexture path)
        private bool _hasNewVideoFramePending;
        private long _pendingFrameIndex = -1;
        private long _lastBlittedFrameIndex = -1;
        private bool _hasBlittedCurrentRequest;
        private bool _hasBlittedVisualParams;
        private VideoVisualParams _lastBlittedVisualParams;

        // Layer order & shape tracking
        private bool _orderConfigured;
        private bool _orderConfigFailed;
        private string _orderConfigFailureReason = "";
        private bool _lastOrderWasVirtualEnv;
        private VideoLayerShape _activeShape = VideoLayerShape.Quad;
        private VideoLayerSourceKind _activeSourceKind = VideoLayerSourceKind.LocalTexture;
        private VideoCylinderParams _activeCylinderParams;
        private bool _isLayerActive;
        private bool _usesPunchThrough;
        private int _layerOrder;
        private int _passthroughOrder;

        // Phase C-2: Live Direct AndroidSurface state
        private int _liveWidth;
        private int _liveHeight;
        private int _activeAndroidSurfaceGen;
        private IntPtr _acquiredAndroidSurface = IntPtr.Zero;
        private bool _directSurfaceWarmingUp;
        private bool _directSurfaceBound;
        private bool _directSurfaceFirstFrameArrived;
        private bool _directSurfaceFailedForRequest;
        private string _directSurfaceFailureReason = "";
        private float _surfaceAcquireElapsed;
        private float _surfacePollCooldown;
        private float _directFirstFrameElapsed;
        private bool _awaitingInitialSurfaceFrameDelay;

        private bool _layerCreationFailed;
        private string _latchedFailureReason = "";
        private string _lastLoggedFailureReason = "";
        private string _currentFallbackReason = "";
        private long _skippedBlitCount;
        private bool _disposed;

        private VideoCompositionSnapshot _snapshot = new VideoCompositionSnapshot();
        private VideoCompositionSnapshot _lastEmitted;
        internal VideoCompositionSnapshot LiveSnapshot => _snapshot;

        public event Action<VideoCompositionSnapshot> StateChanged;
        public event Action<IntPtr, int, int, int> AndroidSurfaceReady;
        public event Action<int> AndroidSurfaceInvalidating;

        public float AndroidSurfacePollIntervalSeconds { get; set; } = DefaultAndroidSurfacePollIntervalSeconds;
        public float AndroidSurfaceAcquireTimeoutSeconds { get; set; } = DefaultAndroidSurfaceAcquireTimeoutSeconds;
        public float DirectFirstFrameTimeoutSeconds { get; set; } = DefaultDirectFirstFrameTimeoutSeconds;

        public VideoDisplayMode RequestedMode => _requestedMode;
        public bool CylinderExperimentalEnabled => _cylinderExperimentalEnabled;
        public bool LiveDirectSurfaceEnabled => _liveDirectSurfaceEnabled;
        public bool IsPaused => _isPaused;
        public bool IsLayerActive => _isLayerActive;
        public bool IsLiveDirectSurfaceActive => _isLayerActive && _activeSourceKind == VideoLayerSourceKind.AndroidSurface && _directSurfaceFirstFrameArrived;
        public int ActiveAndroidSurfaceGeneration => _activeAndroidSurfaceGen;
        public bool LayerCreationFailed => _layerCreationFailed;
        public string FallbackReason => _currentFallbackReason;
        public VideoCompositionSnapshot CurrentSnapshot => _snapshot.Clone();

        public VideoCompositionStateMachine(
            IVideoCompositionLayerBackend backend,
            IVideoIntermediateBlitPass blitPass,
            IVideoSurfacePresenter presenter,
            Action<string> logger = null)
        {
            _backend = backend ?? throw new ArgumentNullException(nameof(backend));
            _blitPass = blitPass ?? throw new ArgumentNullException(nameof(blitPass));
            _presenter = presenter ?? throw new ArgumentNullException(nameof(presenter));
            _logger = logger;

            _backend.SessionLost += HandleSessionLost;
            _backend.SessionRestored += HandleSessionRestored;

            RebuildSnapshot(forceEmit: false);
        }

        public void SetDisplayMode(VideoDisplayMode mode)
        {
            if (_disposed) return;
            VideoDisplayMode sanitized = VideoCompositionDisplayFormatter.SanitizeMode((int)mode);
            bool changed = _requestedMode != sanitized;
            _requestedMode = sanitized;

            if (sanitized == VideoDisplayMode.Compatible)
            {
                _layerCreationFailed = false;
                _latchedFailureReason = "";
                _orderConfigFailed = false;
                _orderConfigFailureReason = "";
                _directSurfaceFailedForRequest = false;
                _directSurfaceFailureReason = "";
                _lastLoggedFailureReason = "";
                DeactivateToCompatible(VideoCompositionFallbackReasons.CompatibleModeSelected);
                return;
            }

            if (changed)
            {
                _layerCreationFailed = false;
                _latchedFailureReason = "";
                _orderConfigFailed = false;
                _orderConfigFailureReason = "";
                _directSurfaceFailedForRequest = false;
                _directSurfaceFailureReason = "";
                _lastLoggedFailureReason = "";
                _orderConfigured = false;
            }
            RebuildSnapshot(forceEmit: changed);
        }

        public void SetCylinderExperimentalEnabled(bool enabled)
        {
            if (_disposed) return;
            if (_cylinderExperimentalEnabled == enabled) return;
            _cylinderExperimentalEnabled = enabled;
            if (!enabled && _activeShape == VideoLayerShape.Cylinder)
            {
                DeactivateToCompatible(
                    _requestedMode == VideoDisplayMode.CompositionLayerExperimental
                        ? VideoCompositionFallbackReasons.CurvedScreenPlanarOnly
                        : VideoCompositionFallbackReasons.CompatibleModeSelected);
            }
            else
            {
                _orderConfigured = false;
                _orderConfigFailed = false;
                _orderConfigFailureReason = "";
                RebuildSnapshot(forceEmit: true);
            }
        }

        public void SetLiveDirectSurfaceEnabled(bool enabled)
        {
            if (_disposed) return;
            if (_liveDirectSurfaceEnabled == enabled) return;
            _liveDirectSurfaceEnabled = enabled;
            _directSurfaceFailedForRequest = false;
            _directSurfaceFailureReason = "";
            if (!enabled && (_directSurfaceWarmingUp || _acquiredAndroidSurface != IntPtr.Zero || _activeSourceKind == VideoLayerSourceKind.AndroidSurface))
            {
                InvalidateAndroidSurfaceIfActive(destroyHost: true);
                DeactivateToCompatible(
                    _requestedMode == VideoDisplayMode.CompositionLayerExperimental
                        ? VideoCompositionFallbackReasons.LiveDirectSurfaceDisabled
                        : VideoCompositionFallbackReasons.CompatibleModeSelected);
            }
            else
            {
                _orderConfigured = false;
                _orderConfigFailed = false;
                _orderConfigFailureReason = "";
                RebuildSnapshot(forceEmit: true);
            }
        }

        public void ResetToDefault()
        {
            if (_disposed) return;
            _layerCreationFailed = false;
            _latchedFailureReason = "";
            _orderConfigFailed = false;
            _orderConfigFailureReason = "";
            _directSurfaceFailedForRequest = false;
            _directSurfaceFailureReason = "";
            _lastLoggedFailureReason = "";
            _orderConfigured = false;
            _cylinderExperimentalEnabled = false;
            _liveDirectSurfaceEnabled = false;
            _requestedMode = VideoDisplayMode.Compatible;
            DeactivateToCompatible(VideoCompositionFallbackReasons.CompatibleModeSelected);
        }

        public void NotifySwitchStarted(long requestId, bool isLive)
        {
            if (_disposed) return;
            // Synchronously unbind live player BEFORE destroying/switching layer on room/item switch!
            InvalidateAndroidSurfaceIfActive(destroyHost: !isLive);

            _activeRequestId = requestId;
            _context.IsLivePlayback = isLive;
            _firstFrameArrived = false;
            _playbackError = false;
            _hasNewVideoFramePending = false;
            _pendingFrameIndex = -1;
            _lastBlittedFrameIndex = -1;
            _hasBlittedCurrentRequest = false;
            _hasBlittedVisualParams = false;
            _directSurfaceFailedForRequest = false;
            _directSurfaceFailureReason = "";
            if (!isLive)
            {
                _liveWidth = 0;
                _liveHeight = 0;
            }

            // Immediately yield to compatible mesh so pooled textures never show the previous video on Quad/Cylinder!
            DeactivateToCompatible(
                _requestedMode == VideoDisplayMode.CompositionLayerExperimental
                    ? VideoCompositionFallbackReasons.WaitingFirstFrame
                    : VideoCompositionFallbackReasons.CompatibleModeSelected);
        }

        public void NotifyLiveGeometry(long requestId, int width, int height)
        {
            if (_disposed) return;
            if (_activeRequestId > 0 && requestId > 0 && requestId != _activeRequestId)
            {
                return;
            }
            if (width < 16 || height < 16) return;

            bool dimsChanged = width != _liveWidth || height != _liveHeight;
            _liveWidth = width;
            _liveHeight = height;

            if (dimsChanged && (_directSurfaceWarmingUp || _acquiredAndroidSurface != IntPtr.Zero))
            {
                // Quality switch or stream dimension change: synchronously unbind player BEFORE recreating swapchain!
                InvalidateAndroidSurfaceIfActive(destroyHost: true);
                _orderConfigured = false;
                RebuildSnapshot(forceEmit: false);
            }
        }

        public void NotifyLiveDirectSurfaceBound(long requestId, int surfaceGeneration, bool bound)
        {
            if (_disposed) return;
            if (_activeRequestId > 0 && requestId > 0 && requestId != _activeRequestId) return;
            if (surfaceGeneration != _activeAndroidSurfaceGen || _acquiredAndroidSurface == IntPtr.Zero) return;

            _directSurfaceBound = bound;
            if (!bound)
            {
                _directSurfaceFirstFrameArrived = false;
                if (_isLayerActive && _activeSourceKind == VideoLayerSourceKind.AndroidSurface)
                {
                    _isLayerActive = false;
                    _usesPunchThrough = false;
                    _presenter.RestoreOriginal();
                }
            }
            else
            {
                _directFirstFrameElapsed = 0f;
            }
            RebuildSnapshot(forceEmit: false);
        }

        public void NotifyLiveDirectFirstFrameReady(long requestId, int surfaceGeneration)
        {
            if (_disposed) return;
            // Strictly reject stale/late callbacks from superseded request OR superseded surface generation!
            if (_activeRequestId > 0 && requestId > 0 && requestId != _activeRequestId) return;
            if (surfaceGeneration != _activeAndroidSurfaceGen || _acquiredAndroidSurface == IntPtr.Zero) return;

            _playbackError = false;
            _directSurfaceBound = true;
            _directSurfaceFirstFrameArrived = true;
            _firstFrameArrived = true;
            RebuildSnapshot(forceEmit: false);
        }

        public void NotifyLiveDirectSurfaceFailed(long requestId, int surfaceGeneration, string reason)
        {
            if (_disposed) return;
            if (_activeRequestId > 0 && requestId > 0 && requestId != _activeRequestId) return;
            if (surfaceGeneration > 0 && _activeAndroidSurfaceGen > 0 && surfaceGeneration != _activeAndroidSurfaceGen) return;

            string code = string.IsNullOrEmpty(reason)
                ? VideoCompositionFallbackReasons.LiveDirectSurfaceFailedPrefix + "unknown"
                : (reason.StartsWith("live_direct_", StringComparison.Ordinal)
                    ? reason
                    : VideoCompositionFallbackReasons.LiveDirectSurfaceFailedPrefix + reason);

            FailDirectSurfaceAndFallback(code);
        }

        public void NotifyRenderTextureChanged(Texture newTexture)
        {
            if (_disposed) return;
            int newW = newTexture != null ? newTexture.width : 0;
            int newH = newTexture != null ? newTexture.height : 0;
            bool sameInstance = ReferenceEquals(newTexture, _sourceTexture);
            bool sameDims = newW == _sourceWidth && newH == _sourceHeight;

            if (!sameInstance || !sameDims)
            {
                // Only tear down LocalTexture layer; do not disrupt active direct AndroidSurface!
                if (_activeSourceKind == VideoLayerSourceKind.LocalTexture && (_isLayerActive || _backend.BoundTexture != null))
                {
                    _backend.SetEnabled(false);
                    _backend.UnbindTexture();
                    _isLayerActive = false;
                    _usesPunchThrough = false;
                    _presenter.RestoreOriginal();
                }

                _sourceTexture = newTexture;
                _sourceWidth = newW;
                _sourceHeight = newH;
                _hasBlittedCurrentRequest = false;
                _hasBlittedVisualParams = false;
                _lastBlittedFrameIndex = -1;

                if (newTexture == null && !_directSurfaceFirstFrameArrived)
                {
                    _firstFrameArrived = false;
                    _currentFallbackReason = _requestedMode == VideoDisplayMode.CompositionLayerExperimental
                        ? VideoCompositionFallbackReasons.NoVideoTexture
                        : VideoCompositionFallbackReasons.CompatibleModeSelected;
                }

                RebuildSnapshot(forceEmit: false);
            }
        }

        public void NotifyFirstFrameReady(long requestId, Texture sourceTexture)
        {
            if (_disposed) return;

            // Strictly reject stale / late first-frame callbacks from superseded requests!
            if (_activeRequestId > 0 && requestId > 0 && requestId != _activeRequestId)
            {
                return;
            }
            if (_activeRequestId <= 0 && requestId > 0)
            {
                _activeRequestId = requestId;
            }

            if (sourceTexture != null)
            {
                int w = sourceTexture.width;
                int h = sourceTexture.height;
                if (!ReferenceEquals(sourceTexture, _sourceTexture) || w != _sourceWidth || h != _sourceHeight)
                {
                    _sourceTexture = sourceTexture;
                    _sourceWidth = w;
                    _sourceHeight = h;
                    _hasBlittedCurrentRequest = false;
                    _hasBlittedVisualParams = false;
                }
            }

            if (_sourceTexture == null || _sourceWidth <= 0 || _sourceHeight <= 0)
            {
                return;
            }

            _playbackError = false;
            _firstFrameArrived = true;
            _hasNewVideoFramePending = true;
            RebuildSnapshot(forceEmit: false);
        }

        public void NotifyNewVideoFrame(long requestId, long frameIndex)
        {
            if (_disposed) return;
            if (_activeRequestId > 0 && requestId > 0 && requestId != _activeRequestId)
            {
                return;
            }
            if (frameIndex >= 0 && frameIndex == _lastBlittedFrameIndex && _hasBlittedCurrentRequest)
            {
                return;
            }
            _pendingFrameIndex = frameIndex;
            _hasNewVideoFramePending = true;
        }

        public void NotifyPlaybackPaused(bool paused)
        {
            if (_disposed) return;
            _isPaused = paused;
            // Retain current frame on pause; never tear down or clear intermediate RT here.
        }

        public void NotifyPlaybackError(string reason = null)
        {
            if (_disposed) return;
            _playbackError = true;
            _firstFrameArrived = false;
            _hasBlittedCurrentRequest = false;
            DeactivateToCompatible(
                _requestedMode == VideoDisplayMode.CompositionLayerExperimental
                    ? VideoCompositionFallbackReasons.PlaybackError
                    : VideoCompositionFallbackReasons.CompatibleModeSelected);
        }

        public void NotifySwipePreviewChanged(bool active)
        {
            if (_disposed) return;
            if (_context.IsSwipePreviewActive == active) return;
            _context.IsSwipePreviewActive = active;
            if (active)
            {
                // Yield immediately on swipe preview start (BEFORE finger release / IsTransitionActive!)
                DeactivateToCompatible(
                    _requestedMode == VideoDisplayMode.CompositionLayerExperimental
                        ? VideoCompositionFallbackReasons.SwipePreviewActive
                        : VideoCompositionFallbackReasons.CompatibleModeSelected);
            }
            else
            {
                RebuildSnapshot(forceEmit: false);
            }
        }

        public void NotifyAppLifecycle(bool active)
        {
            if (_disposed) return;
            bool changed = _context.IsAppActive != active;
            _context.IsAppActive = active;
            if (!active)
            {
                _orderConfigured = false;
                _orderConfigFailed = false;
                _orderConfigFailureReason = "";
                InvalidateAndroidSurfaceIfActive(destroyHost: true);
                _backend.InvalidateSession();
                DeactivateToCompatible(
                    _requestedMode == VideoDisplayMode.CompositionLayerExperimental
                        ? VideoCompositionFallbackReasons.AppInactive
                        : VideoCompositionFallbackReasons.CompatibleModeSelected);
            }
            else if (changed)
            {
                _orderConfigured = false;
                _orderConfigFailed = false;
                _orderConfigFailureReason = "";
                _hasBlittedCurrentRequest = false;
                RebuildSnapshot(forceEmit: false);
            }
        }

        public void NotifyVisualParamsChanged()
        {
            if (_disposed) return;
            _hasBlittedVisualParams = false;
        }

        public void UpdateContext(VideoCompositionContext nextContext)
        {
            if (_disposed) return;
            bool envChanged = _context.IsVirtualEnvironment != nextContext.IsVirtualEnvironment;
            bool liveChanged = _context.IsLivePlayback != nextContext.IsLivePlayback;
            _context = nextContext;
            if (envChanged)
            {
                // Remove any old punch-through/hidden renderer before the new scene can render.
                _presenter.RestoreOriginal();
                _orderConfigured = false;
                _orderConfigFailed = false;
                _orderConfigFailureReason = "";
            }
            if (liveChanged && !_context.IsLivePlayback)
            {
                InvalidateAndroidSurfaceIfActive(destroyHost: true);
                _directSurfaceFailedForRequest = false;
                _directSurfaceFailureReason = "";
            }

            if (_requestedMode == VideoDisplayMode.CompositionLayerExperimental)
            {
                string immediateConflict = EvaluateImmediateConflictReason();
                if (!string.IsNullOrEmpty(immediateConflict))
                {
                    // Enter fallback BEFORE the conflicting scene/UI state renders!
                    DeactivateToCompatible(immediateConflict);
                }
            }
        }

        public void UnbindBeforeTextureRelease()
        {
            if (_disposed) return;
            InvalidateAndroidSurfaceIfActive(destroyHost: true);
            _sourceTexture = null;
            _sourceWidth = 0;
            _sourceHeight = 0;
            _firstFrameArrived = false;
            _hasBlittedCurrentRequest = false;
            _hasBlittedVisualParams = false;
            _backend.SetEnabled(false);
            _backend.UnbindTexture();
            _isLayerActive = false;
            _usesPunchThrough = false;
            _presenter.RestoreOriginal();
            _currentFallbackReason = _requestedMode == VideoDisplayMode.CompositionLayerExperimental
                ? VideoCompositionFallbackReasons.NoVideoTexture
                : VideoCompositionFallbackReasons.CompatibleModeSelected;
            RebuildSnapshot(forceEmit: false);
        }

        /// <summary>
        /// Main per-frame synchronization step called AFTER SpatialScreenController updates layout.
        /// Backward-compatible overload defaulting deltaTime to 0f.
        /// </summary>
        public void EvaluateAndSync(in VideoPoseMetrics pose, VideoVisualParams visualParams)
        {
            EvaluateAndSync(in pose, visualParams, 0f);
        }

        /// <summary>
        /// Main per-frame synchronization step with unscaledDeltaTime for AndroidSurface polling/timeouts.
        /// </summary>
        public void EvaluateAndSync(in VideoPoseMetrics pose, VideoVisualParams visualParams, float unscaledDeltaTime)
        {
            if (_disposed) return;
            float dt = Mathf.Max(0f, unscaledDeltaTime);

            if (_requestedMode != VideoDisplayMode.CompositionLayerExperimental)
            {
                if (_isLayerActive || _directSurfaceWarmingUp || !string.IsNullOrEmpty(_currentFallbackReason))
                {
                    DeactivateToCompatible(VideoCompositionFallbackReasons.CompatibleModeSelected);
                }
                else
                {
                    RebuildSnapshot(forceEmit: false);
                }
                return;
            }

            if (_layerCreationFailed)
            {
                // Never retry per frame after a layer creation/runtime failure!
                if (_isLayerActive || _directSurfaceWarmingUp)
                {
                    DeactivateToCompatible(_latchedFailureReason);
                }
                else
                {
                    _currentFallbackReason = _latchedFailureReason;
                    RebuildSnapshot(forceEmit: false);
                }
                return;
            }

            // 1. Evaluate scene/UI/interaction conflicts and target shape (Quad vs Cylinder)
            string blockingReason = EvaluateBaseEligibilityAndShape(in pose, out VideoLayerShape targetShape, out VideoCylinderParams cylinderParams);
            if (!string.IsNullOrEmpty(blockingReason))
            {
                DeactivateToCompatible(blockingReason);
                return;
            }

            // 2. Determine whether Live Direct AndroidSurface path should run
            bool wantsDirectSurface = _context.IsLivePlayback
                && _liveDirectSurfaceEnabled
                && !_directSurfaceFailedForRequest
                && _backend.IsAndroidSurfaceSupported
                && _liveWidth >= 16
                && _liveHeight >= 16;

            if (wantsDirectSurface)
            {
                EvaluateDirectAndroidSurfacePath(targetShape, in pose, in cylinderParams, visualParams, dt);
                return;
            }

            // Not using direct AndroidSurface -> ensure any stale direct surface is synchronously invalidated first
            if (_directSurfaceWarmingUp || _acquiredAndroidSurface != IntPtr.Zero || _activeSourceKind == VideoLayerSourceKind.AndroidSurface)
            {
                InvalidateAndroidSurfaceIfActive(destroyHost: true);
                _orderConfigured = false;
            }

            // 3. LocalTexture path (VOD + Live readback-to-LocalTexture fallback)
            EvaluateLocalTexturePath(targetShape, in pose, in cylinderParams, visualParams);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _backend.SessionLost -= HandleSessionLost;
            _backend.SessionRestored -= HandleSessionRestored;

            InvalidateAndroidSurfaceIfActive(destroyHost: true);
            _isLayerActive = false;
            _usesPunchThrough = false;
            _sourceTexture = null;
            _backend.SetEnabled(false);
            _backend.UnbindTexture();
            _presenter.RestoreOriginal();
            _blitPass.Dispose();
            _backend.Dispose();
        }

        private void EvaluateDirectAndroidSurfacePath(
            VideoLayerShape targetShape,
            in VideoPoseMetrics pose,
            in VideoCylinderParams cylinderParams,
            VideoVisualParams visualParams,
            float dt)
        {
            // Shape change while AndroidSurface is active requires synchronous unbind BEFORE host recreation!
            if ((_directSurfaceWarmingUp || _acquiredAndroidSurface != IntPtr.Zero) && _activeShape != targetShape)
            {
                InvalidateAndroidSurfaceIfActive(destroyHost: true);
                _orderConfigured = false;
            }

            Vector2 liveRes = new Vector2(_liveWidth, _liveHeight);
            bool needCreate = _backend.CurrentShape != targetShape
                || _backend.CurrentSourceKind != VideoLayerSourceKind.AndroidSurface
                || Mathf.RoundToInt(_backend.ConfiguredAndroidSurfaceResolution.x) != _liveWidth
                || Mathf.RoundToInt(_backend.ConfiguredAndroidSurfaceResolution.y) != _liveHeight
                || !_directSurfaceWarmingUp;

            if (!_backend.TryEnsureCreated(targetShape, VideoLayerSourceKind.AndroidSurface, liveRes, out string createFail))
            {
                FailDirectSurfaceAndFallback(VideoCompositionFallbackReasons.LiveDirectSurfaceFailedPrefix + createFail);
                return;
            }

            if (needCreate)
            {
                _orderConfigured = false;
                _directSurfaceWarmingUp = true;
                _awaitingInitialSurfaceFrameDelay = true;
                _surfaceAcquireElapsed = 0f;
                _surfacePollCooldown = 0f;
                _directFirstFrameElapsed = 0f;
            }

            if (!EnsureOrderAndBlendConfigured())
            {
                // Order conflict: synchronously unbind and fall back cleanly
                InvalidateAndroidSurfaceIfActive(destroyHost: false);
                DeactivateToCompatible(_orderConfigFailureReason);
                return;
            }

            _activeShape = targetShape;
            _activeSourceKind = VideoLayerSourceKind.AndroidSurface;
            _activeCylinderParams = cylinderParams;

            ApplyGeometryToBackend(targetShape, in pose, in cylinderParams);
            _backend.SetEnabled(true);

            if (!_context.IsVirtualEnvironment && (!_backend.IsComponentEnabled || _backend.CurrentOrder != _layerOrder))
            {
                DeactivateToCompatible(VideoCompositionFallbackReasons.PassthroughPending);
                return;
            }

            // Step A: Acquire OpenXR Android Surface handle (throttled polling, bounded timeout)
            if (_acquiredAndroidSurface == IntPtr.Zero)
            {
                _surfaceAcquireElapsed += dt;
                if (_surfaceAcquireElapsed >= AndroidSurfaceAcquireTimeoutSeconds)
                {
                    FailDirectSurfaceAndFallback(VideoCompositionFallbackReasons.LiveDirectSurfaceTimeout);
                    return;
                }

                // Wait 1 tick after initial layer enable so OpenXR graphics thread can create swapchain without error spam
                if (_awaitingInitialSurfaceFrameDelay)
                {
                    _awaitingInitialSurfaceFrameDelay = false;
                    _currentFallbackReason = VideoCompositionFallbackReasons.LiveDirectSurfaceWaiting;
                    _presenter.RestoreOriginal();
                    RebuildSnapshot(forceEmit: false);
                    return;
                }

                _surfacePollCooldown -= dt;
                if (_surfacePollCooldown <= 0f)
                {
                    _surfacePollCooldown = AndroidSurfacePollIntervalSeconds;
                    if (_backend.TryAcquireAndroidSurface(out IntPtr handle) && handle != IntPtr.Zero)
                    {
                        _activeAndroidSurfaceGen++;
                        _acquiredAndroidSurface = handle;
                        _directSurfaceBound = false;
                        _directSurfaceFirstFrameArrived = false;
                        _directFirstFrameElapsed = 0f;

                        // Notify live playback bridge to bind MediaPlayer on glHandler thread
                        AndroidSurfaceReady?.Invoke(handle, _activeAndroidSurfaceGen, _liveWidth, _liveHeight);
                        if (_directSurfaceFailedForRequest || _disposed || !_directSurfaceWarmingUp)
                        {
                            return;
                        }
                    }
                }

                if (_acquiredAndroidSurface == IntPtr.Zero)
                {
                    _currentFallbackReason = VideoCompositionFallbackReasons.LiveDirectSurfaceWaiting;
                    _presenter.RestoreOriginal();
                    RebuildSnapshot(forceEmit: false);
                    return;
                }
            }

            // Step B: Wait for MEDIA_INFO_VIDEO_RENDERING_START for this (requestId, surfaceGeneration)
            if (!_directSurfaceFirstFrameArrived)
            {
                _directFirstFrameElapsed += dt;
                if (_directFirstFrameElapsed >= DirectFirstFrameTimeoutSeconds)
                {
                    FailDirectSurfaceAndFallback(VideoCompositionFallbackReasons.LiveDirectSurfaceFirstFrameTimeout);
                    return;
                }
                _currentFallbackReason = VideoCompositionFallbackReasons.LiveDirectSurfaceWaiting;
                _presenter.RestoreOriginal();
                RebuildSnapshot(forceEmit: false);
                return;
            }

            // Step C: Direct AndroidSurface active and first frame rendered!
            // Zero intermediate RT blits run here!
            visualParams.BakeAlphaMask = false;
            if (_context.IsVirtualEnvironment)
            {
                if (!_presenter.TrySetPunchThroughMask(in visualParams, out string punchFail))
                {
                    FailDirectSurfaceAndFallback(VideoCompositionFallbackReasons.PunchThroughFailedPrefix + punchFail);
                    return;
                }
                _usesPunchThrough = true;
            }
            else
            {
                _presenter.SetHiddenForUnderlay();
                _usesPunchThrough = false;
            }

            _isLayerActive = true;
            _currentFallbackReason = VideoCompositionFallbackReasons.None;
            RebuildSnapshot(forceEmit: false);
        }

        private void EvaluateLocalTexturePath(
            VideoLayerShape targetShape,
            in VideoPoseMetrics pose,
            in VideoCylinderParams cylinderParams,
            VideoVisualParams visualParams)
        {
            if (_sourceTexture == null || _sourceWidth <= 0 || _sourceHeight <= 0)
            {
                string reason = !string.IsNullOrEmpty(_directSurfaceFailureReason)
                    ? _directSurfaceFailureReason
                    : VideoCompositionFallbackReasons.NoVideoTexture;
                DeactivateToCompatible(reason);
                return;
            }
            if (!_firstFrameArrived)
            {
                string reason = !string.IsNullOrEmpty(_directSurfaceFailureReason)
                    ? _directSurfaceFailureReason
                    : VideoCompositionFallbackReasons.WaitingFirstFrame;
                DeactivateToCompatible(reason);
                return;
            }

            bool shapeChanged = _backend.CurrentShape != targetShape || _backend.CurrentSourceKind != VideoLayerSourceKind.LocalTexture;
            if (!_backend.TryEnsureCreated(targetShape, VideoLayerSourceKind.LocalTexture, Vector2.zero, out string createFail))
            {
                LatchFailureAndFallback(VideoCompositionFallbackReasons.LayerCreationFailedPrefix + createFail);
                return;
            }
            if (shapeChanged)
            {
                _orderConfigured = false;
                _hasBlittedCurrentRequest = false;
            }

            if (!EnsureOrderAndBlendConfigured())
            {
                DeactivateToCompatible(_orderConfigFailureReason);
                return;
            }

            // MR Passthrough -> Quad/Cylinder texture carries premultiplied rounded/feathered alpha.
            // Virtual Env    -> Quad/Cylinder texture is opaque RGB (A=1), Eye Buffer punch-through applies exact feather.
            visualParams.BakeAlphaMask = !_context.IsVirtualEnvironment;
            if (_backend is OpenXRQuadLayerBackend layer)
                visualParams.ApplyLayerFilters(layer.HasSharpening, layer.HasSuperSampling);

            // Dirty-only intermediate RT blit: update ONLY on new video frame or visual param change
            // (still updates brightness / feathering animation while paused!).
            bool paramsChanged = !_hasBlittedVisualParams || !visualParams.Equals(_lastBlittedVisualParams);
            bool needsBlit = !_hasBlittedCurrentRequest || _hasNewVideoFramePending || paramsChanged;

            if (needsBlit)
            {
                if (!_blitPass.TryBlit(_sourceTexture, in visualParams, out string blitFail))
                {
                    LatchFailureAndFallback(VideoCompositionFallbackReasons.BlitFailedPrefix + blitFail);
                    return;
                }

                _hasBlittedCurrentRequest = true;
                _hasBlittedVisualParams = true;
                _lastBlittedVisualParams = visualParams;
                _hasNewVideoFramePending = false;
                if (_pendingFrameIndex >= 0)
                {
                    _lastBlittedFrameIndex = _pendingFrameIndex;
                }
            }
            else
            {
                _skippedBlitCount++;
            }

            RenderTexture bakedRt = _blitPass.OutputTexture;
            if (bakedRt == null)
            {
                LatchFailureAndFallback(VideoCompositionFallbackReasons.BlitFailedPrefix + "null_output_rt");
                return;
            }

            _activeShape = targetShape;
            _activeSourceKind = VideoLayerSourceKind.LocalTexture;
            _activeCylinderParams = cylinderParams;

            ApplyGeometryToBackend(targetShape, in pose, in cylinderParams);
            _backend.SetTexture(bakedRt);

            _backend.SetEnabled(true);
            if (!_context.IsVirtualEnvironment && (!_backend.IsComponentEnabled || _backend.CurrentOrder != _layerOrder))
            {
                DeactivateToCompatible(VideoCompositionFallbackReasons.PassthroughPending);
                return;
            }
            if (_context.IsVirtualEnvironment)
            {
                if (!_presenter.TrySetPunchThroughMask(in visualParams, out string punchFail))
                {
                    LatchFailureAndFallback(VideoCompositionFallbackReasons.PunchThroughFailedPrefix + punchFail);
                    return;
                }
                _usesPunchThrough = true;
            }
            else
            {
                _presenter.SetHiddenForUnderlay();
                _usesPunchThrough = false;
            }

            _isLayerActive = true;
            _currentFallbackReason = !string.IsNullOrEmpty(_directSurfaceFailureReason)
                ? _directSurfaceFailureReason
                : VideoCompositionFallbackReasons.None;
            RebuildSnapshot(forceEmit: false);
        }

        private bool EnsureOrderAndBlendConfigured()
        {
            // Only the virtual scene has a stable order. MR can gain, lose or replace
            // its passthrough layer at any time, including during Surface acquisition.
            bool virtualEnv = _context.IsVirtualEnvironment;
            if (virtualEnv && _lastOrderWasVirtualEnv && (_orderConfigured || _orderConfigFailed))
                return _orderConfigured;

            _lastOrderWasVirtualEnv = virtualEnv;
            bool ok = _backend.TryConfigureOrderAndBlend(virtualEnv, out _layerOrder,
                out _passthroughOrder, out string failure);
            if (ok && _layerOrder >= 0)
            {
                ok = false;
                failure = VideoCompositionFallbackReasons.LayerOrderAboveScene;
            }
            if (ok && !virtualEnv && _passthroughOrder >= _layerOrder)
            {
                ok = false;
                failure = _passthroughOrder == 0 ? VideoCompositionFallbackReasons.PassthroughPending
                    : VideoCompositionFallbackReasons.LayerOrderBehindPassthrough;
            }
            _orderConfigured = ok;
            _orderConfigFailed = !ok && virtualEnv;
            _orderConfigFailureReason = ok ? "" : failure;
            if (!ok && failure != VideoCompositionFallbackReasons.PassthroughPending)
                LogFailureOnce(failure);
            return ok;
        }

        private void ApplyGeometryToBackend(VideoLayerShape shape, in VideoPoseMetrics pose, in VideoCylinderParams cylinderParams)
        {
            if (shape == VideoLayerShape.Cylinder)
            {
                _backend.SetCylinderGeometry(in cylinderParams);
            }
            else
            {
                _backend.SetQuadPoseAndSize(pose.WorldPosition, pose.WorldRotation, pose.SizeMeters);
            }
        }

        private string EvaluateImmediateConflictReason()
        {
            if (!_context.IsAppActive) return VideoCompositionFallbackReasons.AppInactive;
            if (_sessionLost) return VideoCompositionFallbackReasons.XrSessionLost;
            if (_context.IsPanorama) return VideoCompositionFallbackReasons.Panorama;
            if (_context.IsStereoVideo) return VideoCompositionFallbackReasons.StereoVideo;
            if (_context.IsSwipePreviewActive) return VideoCompositionFallbackReasons.SwipePreviewActive;
            if (_context.IsTransitionActive) return VideoCompositionFallbackReasons.SwitchTransitionActive;
            if (_context.IsCurved && !_cylinderExperimentalEnabled) return VideoCompositionFallbackReasons.CurvedScreenPlanarOnly;
            if (_context.OverlayOrModalOpen) return VideoCompositionFallbackReasons.ModalOverlayConflict;
            // Note: Virtual Env (Mars/HomeTheater) + non-modal HUD bars (placed outside screen bounds)
            // + TMP_SDF Danmaku (Blend One OneMinusSrcAlpha, Queue 3000 > PunchThrough 2950) composite
            // cleanly over the OpenXR underlay via SpatialVideoPunchThrough without alpha-squaring.
            return VideoCompositionFallbackReasons.None;
        }

        private string EvaluateBaseEligibilityAndShape(
            in VideoPoseMetrics pose,
            out VideoLayerShape targetShape,
            out VideoCylinderParams cylinderParams)
        {
            targetShape = VideoLayerShape.Quad;
            cylinderParams = default;

            string conflict = EvaluateImmediateConflictReason();
            if (!string.IsNullOrEmpty(conflict)) return conflict;

            if (_playbackError) return VideoCompositionFallbackReasons.PlaybackError;
            if (!_backend.IsSupportedOnPlatform || !_backend.IsXrSessionRunning || !_backend.IsProviderStarted)
            {
                return VideoCompositionFallbackReasons.XrCompositorUnavailable;
            }

            // Phase C-1: Curved screen handling
            bool curvatureAnimating = VideoCylinderGeometry.IsCurvatureAnimating(pose.CurvatureDegrees, pose.TargetCurvatureDegrees);
            bool wantsCurved = _context.IsCurved || pose.CurvatureDegrees > 0.05f || pose.TargetCurvatureDegrees > 0.05f;

            if (wantsCurved)
            {
                if (!_cylinderExperimentalEnabled)
                {
                    return VideoCompositionFallbackReasons.CurvedScreenPlanarOnly;
                }
                if (curvatureAnimating)
                {
                    return VideoCompositionFallbackReasons.CurvatureAnimating;
                }
                if (pose.CurvatureDegrees > 0.05f)
                {
                    if (!_backend.IsCylinderSupported)
                    {
                        return VideoCompositionFallbackReasons.CylinderExtensionUnsupported;
                    }
                    if (!VideoCylinderGeometry.TryDeriveAndValidate(in pose, out cylinderParams, out string cylFail))
                    {
                        return string.IsNullOrEmpty(cylFail)
                            ? VideoCompositionFallbackReasons.CylinderGeometryMisaligned
                            : (cylFail == VideoCompositionFallbackReasons.CurvatureAnimating
                                ? cylFail
                                : VideoCompositionFallbackReasons.CylinderGeometryMisaligned);
                    }
                    targetShape = VideoLayerShape.Cylinder;
                }
            }

            return VideoCompositionFallbackReasons.None;
        }

        private void InvalidateAndroidSurfaceIfActive(bool destroyHost)
        {
            bool hadSurface = _acquiredAndroidSurface != IntPtr.Zero || _directSurfaceBound;
            int invalidatingGen = _activeAndroidSurfaceGen;

            // Restore compatible mesh BEFORE unbinding/destroying so video never goes missing
            if (_isLayerActive && _activeSourceKind == VideoLayerSourceKind.AndroidSurface)
            {
                _presenter.RestoreOriginal();
            }

            _acquiredAndroidSurface = IntPtr.Zero;
            _directSurfaceBound = false;
            _directSurfaceFirstFrameArrived = false;
            _directSurfaceWarmingUp = false;
            _surfaceAcquireElapsed = 0f;
            _surfacePollCooldown = 0f;
            _directFirstFrameElapsed = 0f;
            _awaitingInitialSurfaceFrameDelay = false;

            if (hadSurface)
            {
                // SYNCHRONOUS callback so MediaPlayer unbinds external Surface BEFORE layer disable/destroy!
                AndroidSurfaceInvalidating?.Invoke(invalidatingGen);
            }

            if (_activeSourceKind == VideoLayerSourceKind.AndroidSurface)
            {
                _isLayerActive = false;
                _usesPunchThrough = false;
                _backend.SetEnabled(false);
                if (destroyHost)
                {
                    _backend.DestroyLayerHost();
                    _activeSourceKind = VideoLayerSourceKind.LocalTexture;
                }
            }
        }

        private void FailDirectSurfaceAndFallback(string reason)
        {
            _directSurfaceFailedForRequest = true;
            _directSurfaceFailureReason = reason;
            LogFailureOnce(reason);

            InvalidateAndroidSurfaceIfActive(destroyHost: true);
            _orderConfigured = false;
            _currentFallbackReason = reason;
            _presenter.RestoreOriginal();
            RebuildSnapshot(forceEmit: true);
        }

        private void DeactivateToCompatible(string fallbackReason)
        {
            if (_directSurfaceWarmingUp || _acquiredAndroidSurface != IntPtr.Zero || _activeSourceKind == VideoLayerSourceKind.AndroidSurface)
            {
                InvalidateAndroidSurfaceIfActive(destroyHost: true);
            }

            bool wasActive = _isLayerActive;
            _isLayerActive = false;
            _usesPunchThrough = false;
            _currentFallbackReason = fallbackReason ?? "";

            // Always restore original compatible material & renderer BEFORE disabling layer
            _presenter.RestoreOriginal();
            _backend.SetEnabled(false);

            if (wasActive || _backend.IsComponentEnabled)
            {
                _backend.SetEnabled(false);
            }

            RebuildSnapshot(forceEmit: false);
        }

        private void LatchFailureAndFallback(string reason)
        {
            InvalidateAndroidSurfaceIfActive(destroyHost: true);
            _layerCreationFailed = true;
            _latchedFailureReason = reason;
            LogFailureOnce(reason);

            _backend.SetEnabled(false);
            _backend.UnbindTexture();
            _isLayerActive = false;
            _usesPunchThrough = false;
            _presenter.RestoreOriginal();
            _currentFallbackReason = reason;
            RebuildSnapshot(forceEmit: true);
        }

        private void LogFailureOnce(string reason)
        {
            if (string.IsNullOrEmpty(reason) || string.Equals(_lastLoggedFailureReason, reason, StringComparison.Ordinal))
            {
                return;
            }
            _lastLoggedFailureReason = reason;
            if (_logger != null)
            {
                _logger("[PhotonVideoLayer] Fallback to compatible mesh: " + reason);
            }
            else
            {
                Debug.LogWarning("[PhotonVideoLayer] Fallback to compatible mesh: " + reason);
            }
        }

        private void HandleSessionLost()
        {
            if (_disposed) return;
            _sessionLost = true;
            _orderConfigured = false;
            _hasBlittedCurrentRequest = false;
            InvalidateAndroidSurfaceIfActive(destroyHost: true);
            _backend.SetEnabled(false);
            _backend.UnbindTexture();
            DeactivateToCompatible(
                _requestedMode == VideoDisplayMode.CompositionLayerExperimental
                    ? VideoCompositionFallbackReasons.XrSessionLost
                    : VideoCompositionFallbackReasons.CompatibleModeSelected);
        }

        private void HandleSessionRestored()
        {
            if (_disposed) return;
            _sessionLost = false;
            _orderConfigured = false;
            _orderConfigFailed = false;
            _orderConfigFailureReason = "";
            _hasBlittedCurrentRequest = false;
            _directSurfaceFailedForRequest = false;
            _directSurfaceFailureReason = "";
            if (_layerCreationFailed)
            {
                _layerCreationFailed = false;
                _latchedFailureReason = "";
                _lastLoggedFailureReason = "";
            }
            RebuildSnapshot(forceEmit: true);
        }

        private void RebuildSnapshot(bool forceEmit)
        {
            bool avail = _backend.IsSupportedOnPlatform && _backend.IsXrSessionRunning && _backend.IsProviderStarted;
            bool compEnabled = _backend.IsComponentEnabled;
            bool isDirectSurfaceActive = _isLayerActive && _activeSourceKind == VideoLayerSourceKind.AndroidSurface && _directSurfaceFirstFrameArrived;
            bool isCylinderActive = _isLayerActive && _activeShape == VideoLayerShape.Cylinder;
            bool isLiveViaLocalTex = _isLayerActive && _context.IsLivePlayback && _activeSourceKind == VideoLayerSourceKind.LocalTexture;
            bool hmdDisplayed = _isLayerActive && _firstFrameArrived && _backend.IsHeadsetDisplayed;

            VideoRenderPath activePath;
            if (!_isLayerActive)
            {
                activePath = VideoRenderPath.CompatibleMesh;
            }
            else if (isDirectSurfaceActive)
            {
                activePath = isCylinderActive
                    ? VideoRenderPath.OpenXRCylinderAndroidSurface
                    : VideoRenderPath.OpenXRQuadAndroidSurface;
            }
            else
            {
                activePath = isCylinderActive
                    ? VideoRenderPath.OpenXRCylinderUnderlay
                    : VideoRenderPath.OpenXRQuadUnderlay;
            }

            string pathLabel;
            if (_requestedMode == VideoDisplayMode.Compatible)
            {
                pathLabel = "兼容";
            }
            else if (isDirectSurfaceActive)
            {
                pathLabel = isCylinderActive ? "曲面直播直出" : "直播直出";
            }
            else if (isCylinderActive)
            {
                pathLabel = _usesPunchThrough ? "曲面合成层(虚拟)" : "曲面合成层(MR)";
            }
            else if (_isLayerActive)
            {
                pathLabel = _usesPunchThrough ? "合成层(虚拟)" : "合成层(MR)";
            }
            else
            {
                pathLabel = "兼容(回退)";
            }

            string liveOutputLabel = isDirectSurfaceActive
                ? "直播AndroidSurface(直出)"
                : (isLiveViaLocalTex ? "直播LocalTex(读回)" : "兼容");

            int texW = isDirectSurfaceActive
                ? _liveWidth
                : (_blitPass.OutputWidth > 0 ? _blitPass.OutputWidth : _sourceWidth);
            int texH = isDirectSurfaceActive
                ? _liveHeight
                : (_blitPass.OutputHeight > 0 ? _blitPass.OutputHeight : _sourceHeight);

            // Keep counters and pose live without allocating a snapshot or boxing a string key per XR frame.
            var s = _snapshot;
            s.RequestedMode = _requestedMode;
            s.ActivePath = activePath;
            s.IsLayerActive = _isLayerActive;
            s.IsAvailableOnPlatform = avail;
            s.ComponentEnabled = compEnabled;
            s.FirstFrameArrived = _firstFrameArrived;
            s.HeadsetDisplayed = hmdDisplayed;
            s.ActiveRequestId = _activeRequestId;
            s.LayerOrder = _isLayerActive ? _layerOrder : _backend.CurrentOrder;
            s.PassthroughOrder = _backend.DetectedPassthroughOrder != 0 ? _backend.DetectedPassthroughOrder : _passthroughOrder;
            s.TextureWidth = texW;
            s.TextureHeight = texH;
            s.UsesPunchThrough = _usesPunchThrough;
            s.SuperSamplingActive = _isLayerActive && _backend.SuperSamplingActive;
            s.SharpeningActive = _isLayerActive && _backend.SharpeningActive;
            s.LayerCreationFailed = _layerCreationFailed;
            s.IsLiveViaLocalTexture = isLiveViaLocalTex;
            s.CylinderExperimentalEnabled = _cylinderExperimentalEnabled;
            s.IsCylinderSupported = _backend.IsCylinderSupported;
            s.IsCylinderActive = isCylinderActive;
            s.CylinderRadiusMeters = isCylinderActive ? _activeCylinderParams.RadiusMeters : 0f;
            s.CylinderCentralAngleDeg = isCylinderActive ? _activeCylinderParams.CentralAngleDegrees : 0f;
            s.CylinderEdgeErrorMeters = isCylinderActive ? _activeCylinderParams.MaxEdgeAlignmentErrorMeters : 0f;
            s.LiveDirectSurfaceEnabled = _liveDirectSurfaceEnabled;
            s.IsAndroidSurfaceSupported = _backend.IsAndroidSurfaceSupported;
            s.IsLiveDirectSurfaceActive = isDirectSurfaceActive;
            s.ActiveAndroidSurfaceGeneration = _activeAndroidSurfaceGen;
            s.LiveOutputPathLabel = liveOutputLabel;
            s.ActivePathLabel = pathLabel;
            s.FallbackReason = _currentFallbackReason;
            s.FallbackDisplayReason = VideoCompositionDisplayFormatter.FormatFallbackDisplayReason(_currentFallbackReason);
            s.BlitCount = _blitPass.TotalBlitCount;
            s.SkippedBlitCount = _skippedBlitCount;
            s.LastBlitMs = _blitPass.LastBlitMs;

            var p = _lastEmitted;
            if (forceEmit || p == null || s.RequestedMode != p.RequestedMode || s.ActivePath != p.ActivePath ||
                s.IsAvailableOnPlatform != p.IsAvailableOnPlatform || s.ComponentEnabled != p.ComponentEnabled ||
                s.FirstFrameArrived != p.FirstFrameArrived || s.HeadsetDisplayed != p.HeadsetDisplayed ||
                s.UsesPunchThrough != p.UsesPunchThrough || s.SuperSamplingActive != p.SuperSamplingActive ||
                s.SharpeningActive != p.SharpeningActive || s.LayerCreationFailed != p.LayerCreationFailed ||
                s.CylinderExperimentalEnabled != p.CylinderExperimentalEnabled || s.IsCylinderActive != p.IsCylinderActive ||
                s.LiveDirectSurfaceEnabled != p.LiveDirectSurfaceEnabled || s.IsLiveDirectSurfaceActive != p.IsLiveDirectSurfaceActive ||
                s.ActiveAndroidSurfaceGeneration != p.ActiveAndroidSurfaceGeneration || s.LayerOrder != p.LayerOrder ||
                s.PassthroughOrder != p.PassthroughOrder || s.TextureWidth != p.TextureWidth || s.TextureHeight != p.TextureHeight ||
                s.FallbackReason != p.FallbackReason)
            {
                _lastEmitted = s.Clone();
                StateChanged?.Invoke(s.Clone());
            }
        }
    }
}
