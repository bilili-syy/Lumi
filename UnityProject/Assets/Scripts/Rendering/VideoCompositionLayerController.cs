using System;
using UnityEngine;

namespace PhotonVR.Rendering
{
    /// <summary>
    /// Phase B + Phase C MonoBehaviour component managing the independent OpenXR Quad / Cylinder
    /// video composition layer and Live Direct AndroidSurface handshake.
    /// Runs AFTER SpatialScreenController.LateUpdate (DefaultExecutionOrder = 50) so pose, orientation,
    /// aspect, metric size, curvature, and PhotonFeatherState are always sampled from a single source of truth.
    /// </summary>
    [DefaultExecutionOrder(50)]
    public sealed class VideoCompositionLayerController : MonoBehaviour
    {
        [Header("Scene References")]
        [SerializeField] private SpatialScreenController screenController;

        [Header("Bundled Shaders (Serialized to Prevent Android Shader Stripping)")]
        [SerializeField] private Shader compositionBlitShader;
        [SerializeField] private Shader punchThroughShader;

        private OpenXRQuadLayerBackend _backend;
        private VideoIntermediateBlitPass _blitPass;
        private SpatialScreenSurfacePresenter _presenter;
        private VideoCompositionStateMachine _stateMachine;
        private VideoCompositionContext _context = VideoCompositionContext.CreateDefault();
        private bool _initialized;
        private bool _subscribedScreen;
        private bool _cleanedUp;

        public event Action<VideoCompositionSnapshot> StateChanged;
        public event Action<IntPtr, int, int, int> AndroidSurfaceReady;
        public event Action<int> AndroidSurfaceInvalidating;

        public VideoDisplayMode Mode
        {
            get
            {
                EnsureInitialized();
                return _stateMachine.RequestedMode;
            }
        }

        public VideoDisplayMode RequestedMode => Mode;

        public bool CylinderExperimentalEnabled
        {
            get
            {
                EnsureInitialized();
                return _stateMachine.CylinderExperimentalEnabled;
            }
        }

        public bool LiveDirectSurfaceEnabled
        {
            get
            {
                EnsureInitialized();
                return _stateMachine.LiveDirectSurfaceEnabled;
            }
        }

        public VideoCompositionSnapshot CurrentSnapshot
        {
            get
            {
                EnsureInitialized();
                return _stateMachine.CurrentSnapshot;
            }
        }

        private VideoCompositionSnapshot Live { get { EnsureInitialized(); return _stateMachine.LiveSnapshot; } }
        public bool IsLayerActive => Live.IsLayerActive;
        public bool IsAvailableOnPlatform => Live.IsAvailableOnPlatform;
        public bool SuperSamplingActive => Live.SuperSamplingActive;
        public bool SharpeningActive => Live.SharpeningActive;
        public bool IsCylinderSupported => Live.IsCylinderSupported;
        public bool IsCylinderActive => Live.IsCylinderActive;
        public bool IsAndroidSurfaceSupported => Live.IsAndroidSurfaceSupported;
        public bool IsLiveDirectSurfaceActive => Live.IsLiveDirectSurfaceActive;
        public int ActiveAndroidSurfaceGeneration => Live.ActiveAndroidSurfaceGeneration;
        public bool ComponentEnabled => Live.ComponentEnabled;
        public bool FirstFrameArrived => Live.FirstFrameArrived;
        public bool HeadsetDisplayed => Live.HeadsetDisplayed;
        public string ActivePathLabel => Live.ActivePathLabel;
        public string FallbackReason => Live.FallbackReason;
        public string FallbackDisplayReason => Live.FallbackDisplayReason;
        public long BlitCount => Live.BlitCount;
        public long SkippedBlitCount => Live.SkippedBlitCount;
        public float LastBlitMs => Live.LastBlitMs;

        public void Configure(SpatialScreenController screen, Shader blitShader = null, Shader punchShader = null)
        {
            if (screen != null)
            {
                UnsubscribeScreenEvents();
                screenController = screen;
            }
            if (blitShader != null) compositionBlitShader = blitShader;
            if (punchShader != null) punchThroughShader = punchShader;

            if (_initialized)
            {
                _presenter?.SetScreenController(screenController);
                _blitPass?.SetShaderOverride(compositionBlitShader);
                _presenter?.SetPunchThroughShaderOverride(punchThroughShader);
                SubscribeScreenEvents();
            }
            else
            {
                EnsureInitialized();
            }
        }

        public void ConfigureShaders(Shader blitShader, Shader punchShader)
        {
            if (blitShader != null) compositionBlitShader = blitShader;
            if (punchShader != null) punchThroughShader = punchShader;
            if (_initialized)
            {
                _blitPass?.SetShaderOverride(compositionBlitShader);
                _presenter?.SetPunchThroughShaderOverride(punchThroughShader);
            }
        }

        public void SetDisplayMode(VideoDisplayMode mode)
        {
            EnsureInitialized();
            _stateMachine.SetDisplayMode(mode);
            if (mode == VideoDisplayMode.CompositionLayerExperimental)
            {
                SyncFromScreenController(0f);
            }
        }

        public void SetCylinderExperimentalEnabled(bool enabled)
        {
            EnsureInitialized();
            _stateMachine.SetCylinderExperimentalEnabled(enabled);
            SyncFromScreenController(0f);
        }

        public void SetLiveDirectSurfaceEnabled(bool enabled)
        {
            EnsureInitialized();
            _stateMachine.SetLiveDirectSurfaceEnabled(enabled);
            SyncFromScreenController(0f);
        }

        public void ResetToDefault()
        {
            EnsureInitialized();
            _stateMachine.ResetToDefault();
        }

        public void NotifySwitchStarted(long requestId, bool isLive)
        {
            EnsureInitialized();
            _context.IsLivePlayback = isLive;
            _stateMachine.NotifySwitchStarted(requestId, isLive);
        }

        public void NotifyLiveGeometry(long requestId, int width, int height)
        {
            EnsureInitialized();
            _stateMachine.NotifyLiveGeometry(requestId, width, height);
        }

        public void NotifyLiveDirectSurfaceBound(long requestId, int surfaceGeneration, bool bound)
        {
            EnsureInitialized();
            _stateMachine.NotifyLiveDirectSurfaceBound(requestId, surfaceGeneration, bound);
        }

        public void NotifyLiveDirectFirstFrameReady(long requestId, int surfaceGeneration)
        {
            EnsureInitialized();
            _stateMachine.NotifyLiveDirectFirstFrameReady(requestId, surfaceGeneration);
            SyncFromScreenController(0f);
        }

        public void NotifyLiveDirectSurfaceFailed(long requestId, int surfaceGeneration, string reason)
        {
            EnsureInitialized();
            _stateMachine.NotifyLiveDirectSurfaceFailed(requestId, surfaceGeneration, reason);
            SyncFromScreenController(0f);
        }

        public void NotifyRenderTextureChanged(RenderTexture rt)
        {
            EnsureInitialized();
            _stateMachine.NotifyRenderTextureChanged(rt);
        }

        public void NotifyFirstFrameReady(long requestId, RenderTexture rt)
        {
            EnsureInitialized();
            _stateMachine.NotifyFirstFrameReady(requestId, rt);
            SyncFromScreenController(0f);
        }

        public void NotifyNewVideoFrame(long requestId, long frameIndex)
        {
            EnsureInitialized();
            _stateMachine.NotifyNewVideoFrame(requestId, frameIndex);
        }

        public void NotifyPlaybackPaused(bool paused)
        {
            EnsureInitialized();
            _stateMachine.NotifyPlaybackPaused(paused);
        }

        public void NotifyPlaybackError(string reason = null)
        {
            EnsureInitialized();
            _stateMachine.NotifyPlaybackError(reason);
        }

        public void NotifySwipePreviewChanged(bool active)
        {
            EnsureInitialized();
            _context.IsSwipePreviewActive = active;
            _stateMachine.NotifySwipePreviewChanged(active);
        }

        public void NotifyAppLifecycle(bool active)
        {
            EnsureInitialized();
            _context.IsAppActive = active;
            _stateMachine.NotifyAppLifecycle(active);
        }

        public void NotifyVisualParamsChanged()
        {
            EnsureInitialized();
            _stateMachine.NotifyVisualParamsChanged();
        }

        public void SetProjectionContext(bool panorama, bool stereo)
        {
            EnsureInitialized();
            _context.IsPanorama = panorama;
            _context.IsStereoVideo = stereo;
            _stateMachine.UpdateContext(_context);
        }

        public void UpdateContext(
            bool hudVisible,
            bool overlayOrModalOpen,
            bool danmakuVisible,
            bool isVirtualEnvironment,
            bool isLivePlayback,
            bool isCurved)
        {
            EnsureInitialized();
            _context.HudVisible = hudVisible;
            _context.OverlayOrModalOpen = overlayOrModalOpen;
            _context.DanmakuVisible = danmakuVisible;
            if (_context.IsVirtualEnvironment != isVirtualEnvironment)
                Shader.SetGlobalFloat(UnderlayId, 0f);
            _context.IsVirtualEnvironment = isVirtualEnvironment;
            _context.IsLivePlayback = isLivePlayback;
            _context.IsCurved = isCurved || (screenController != null && (screenController.IsCurvedEnabled || screenController.CurrentCurvatureDegrees > 0.05f));
            _context.IsTransitionActive = screenController != null && screenController.IsTransitionActive;
            _context.IsSwipePreviewActive = screenController != null && screenController.IsSwipePreviewActive;
            _stateMachine.UpdateContext(_context);
        }

        public void UpdateContext(VideoCompositionContext context)
        {
            EnsureInitialized();
            _context = context;
            if (screenController != null)
            {
                _context.IsTransitionActive = _context.IsTransitionActive || screenController.IsTransitionActive;
                _context.IsSwipePreviewActive = _context.IsSwipePreviewActive || screenController.IsSwipePreviewActive;
                _context.IsCurved = _context.IsCurved || screenController.IsCurvedEnabled || screenController.CurrentCurvatureDegrees > 0.05f;
            }
            _stateMachine.UpdateContext(_context);
        }

        public void UnbindBeforeTextureRelease()
        {
            if (!_initialized || _cleanedUp) return;
            _stateMachine.UnbindBeforeTextureRelease();
        }

        public string FormatDisplaySummary()
        {
            return VideoCompositionDisplayFormatter.FormatDisplaySummary(CurrentSnapshot);
        }

        public string FormatDiagnosticLine()
        {
            return VideoCompositionDisplayFormatter.FormatDiagnosticLine(CurrentSnapshot);
        }

        public void Cleanup()
        {
            if (_cleanedUp) return;
            _cleanedUp = true;
            Shader.SetGlobalFloat(UnderlayId, 0f);
            UnsubscribeScreenEvents();
            if (_stateMachine != null)
            {
                _stateMachine.StateChanged -= HandleStateChanged;
                _stateMachine.AndroidSurfaceReady -= HandleAndroidSurfaceReady;
                _stateMachine.AndroidSurfaceInvalidating -= HandleAndroidSurfaceInvalidating;
                _stateMachine.Dispose();
                _stateMachine = null;
            }
            _presenter?.Dispose();
            _presenter = null;
            _blitPass = null;
            _backend = null;
            _initialized = false;
        }

        private void Awake()
        {
            if (screenController == null)
            {
                screenController = GetComponent<SpatialScreenController>();
            }
            EnsureInitialized();
        }

        private void LateUpdate()
        {
            if (_cleanedUp || !_initialized) return;
            SyncFromScreenController(Time.unscaledDeltaTime);
        }

        private void OnApplicationFocus(bool hasFocus)
        {
            if (!_initialized || _cleanedUp) return;
            NotifyAppLifecycle(hasFocus);
        }

        private void OnApplicationPause(bool pauseStatus)
        {
            if (!_initialized || _cleanedUp) return;
            NotifyAppLifecycle(!pauseStatus);
        }

        private void OnDisable()
        {
            if (!_initialized || _cleanedUp) return;
            _stateMachine.NotifyAppLifecycle(false);
        }

        private void OnEnable()
        {
            if (!_initialized || _cleanedUp) return;
            _stateMachine.NotifyAppLifecycle(true);
        }

        private void OnDestroy()
        {
            Cleanup();
        }

        private void EnsureInitialized()
        {
            if (_initialized) return;
            _cleanedUp = false;

            if (screenController == null)
            {
                screenController = GetComponent<SpatialScreenController>();
            }

            _backend = new OpenXRQuadLayerBackend(screenController != null ? screenController.transform : transform);
            _blitPass = new VideoIntermediateBlitPass(compositionBlitShader);
            _presenter = new SpatialScreenSurfacePresenter(screenController, punchThroughShader);
            _stateMachine = new VideoCompositionStateMachine(_backend, _blitPass, _presenter);
            _stateMachine.StateChanged += HandleStateChanged;
            _stateMachine.AndroidSurfaceReady += HandleAndroidSurfaceReady;
            _stateMachine.AndroidSurfaceInvalidating += HandleAndroidSurfaceInvalidating;
            _initialized = true;

            SubscribeScreenEvents();
        }

        private void SubscribeScreenEvents()
        {
            if (_subscribedScreen || screenController == null) return;
            _subscribedScreen = true;
            screenController.SwipePreviewChanged += HandleScreenSwipePreviewChanged;
            screenController.LayoutUpdated += HandleScreenLayoutUpdated;
        }

        private void UnsubscribeScreenEvents()
        {
            if (!_subscribedScreen || screenController == null) return;
            _subscribedScreen = false;
            screenController.SwipePreviewChanged -= HandleScreenSwipePreviewChanged;
            screenController.LayoutUpdated -= HandleScreenLayoutUpdated;
        }

        private void HandleScreenSwipePreviewChanged(bool active)
        {
            if (_cleanedUp || !_initialized) return;
            _context.IsSwipePreviewActive = active;
            _stateMachine.NotifySwipePreviewChanged(active);
        }

        private void HandleScreenLayoutUpdated()
        {
            if (_cleanedUp || !_initialized) return;
            SyncFromScreenController(0f);
        }

        private static readonly int UnderlayId = Shader.PropertyToID("_IsUnderlayVideo");

        private void HandleStateChanged(VideoCompositionSnapshot snapshot)
        {
            // The ring draws after the virtual punch-through mask and in front of MR underlays.
            Shader.SetGlobalFloat(UnderlayId, snapshot.IsLayerActive ? 1f : 0f);
            StateChanged?.Invoke(snapshot);
        }

        private void HandleAndroidSurfaceReady(IntPtr surfaceHandle, int surfaceGeneration, int width, int height)
        {
            AndroidSurfaceReady?.Invoke(surfaceHandle, surfaceGeneration, width, height);
        }

        private void HandleAndroidSurfaceInvalidating(int surfaceGeneration)
        {
            AndroidSurfaceInvalidating?.Invoke(surfaceGeneration);
        }

        private void SyncFromScreenController(float unscaledDeltaTime)
        {
            if (_cleanedUp || !_initialized || _stateMachine == null) return;

            VideoPoseMetrics pose;
            VideoVisualParams visual = VideoVisualParams.CreateDefault();

            if (screenController != null)
            {
                _context.IsTransitionActive = screenController.IsTransitionActive;
                _context.IsSwipePreviewActive = screenController.IsSwipePreviewActive;
                bool curved = screenController.IsCurvedEnabled || screenController.CurrentCurvatureDegrees > 0.05f;
                if (_context.IsCurved != curved)
                {
                    _context.IsCurved = curved;
                }
                _stateMachine.UpdateContext(_context);

                Transform poseSource = screenController.ScreenQuadTransform != null
                    ? screenController.ScreenQuadTransform
                    : screenController.transform;

                screenController.GetCurrentSizeMeters(out float widthMeters, out float heightMeters);
                pose = new VideoPoseMetrics
                {
                    WorldPosition = poseSource.position,
                    WorldRotation = poseSource.rotation,
                    SizeMeters = new Vector2(widthMeters, heightMeters),
                    CurvatureDegrees = screenController.CurrentCurvatureDegrees,
                    TargetCurvatureDegrees = screenController.TargetCurvatureDegrees
                };

                visual.AspectRatio = screenController.CurrentAspect;
                visual.CornerRadius = screenController.CurrentCornerRadiusNorm;
                visual.EdgeSoftness = screenController.CurrentEdgeSoftness;
                visual.FeatherWidth = screenController.EdgeFeatherWidth;
                visual.RotationDeg = screenController.CurrentRotationDegrees;
                visual.FlipY = screenController.CurrentFlipY ? 1.0f : 0.0f;
                visual.Brightness = screenController.CurrentBrightness;
                visual.FadeAlpha = screenController.CurrentFadeAlpha;
                visual.Sharpness = screenController.CurrentSharpness;
                visual.PhotonImmersive = PhotonFeatherState.Immersive;
                visual.PhotonFeatherSoftness = PhotonFeatherState.Softness;
            }
            else
            {
                pose = new VideoPoseMetrics
                {
                    WorldPosition = transform.position,
                    WorldRotation = transform.rotation,
                    SizeMeters = Vector2.one,
                    CurvatureDegrees = 0f,
                    TargetCurvatureDegrees = 0f
                };
            }

            _stateMachine.EvaluateAndSync(in pose, visual, unscaledDeltaTime);
        }
    }
}
