using System;
using PhotonVR.Core;
using PhotonVR.Rendering;
using PhotonVR.XR;
using UnityEngine;
using UnityEngine.XR;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace PhotonVR.UI
{
    /// <summary>
    /// Display settings, Quest 3 refresh rate service wiring, planar/cylinder video composition layer lifecycle,
    /// and Phase C live AndroidSurface direct-output handshake for MinimalPlayerController.
    /// </summary>
    public sealed partial class MinimalPlayerController
    {
        [Header("Display Settings & Composition Layer")]
        [SerializeField] private DisplaySettingsPanel displaySettingsPanel;
        [SerializeField] private SpatialGlassButton btnDisplaySettings;
        [SerializeField] private VideoCompositionLayerController videoCompositionController;

        private DisplaySettingsStore _displaySettingsStore;
        private OnlineVideoQuality _quality;
        private EyeResolution _eyeResolution;
        private bool _eyeCapped, _reportedEyeMetrics;
        private float _appliedEyeScale;
        private UniversalRenderPipelineAsset _eyePipeline;
        private bool _eyeScaleMismatch;
        public EyeResolution EyePreference => _eyeResolution;

        private void LoadQualitySettings()
        {
            _quality = _displaySettingsStore.LoadQuality();
            _eyeResolution = _displaySettingsStore.LoadEyeResolution(_refreshRateController != null && _refreshRateController.IsAutoPrefer90Verified);
            ApplyOnlineQuality();
            ApplyEyeScale();
        }

        private void ApplyOnlineQuality()
        {
#if UNITY_ANDROID && !UNITY_EDITOR && ENABLE_PERSONAL_DOUYIN
            using var bridge = new AndroidJavaClass("com.photonvr.douyin.DouyinUnityBridge");
            bridge.CallStatic("setVideoQuality", _quality == OnlineVideoQuality.Prefer4K ? "4k" :
                _quality == OnlineVideoQuality.SaveData1080 ? "1080p" : "auto");
#endif
        }

        private void CycleOnlineQuality()
        {
            _quality = (OnlineVideoQuality)(((int)_quality + 1) % 3);
            _displaySettingsStore.SaveQuality(_quality);
            ApplyOnlineQuality();
            RefreshDisplaySettingsPanel();
        }

        public void SelectEyeResolution(EyeResolution value)
        {
            _eyeResolution = value;
            _displaySettingsStore.SaveEyeResolution(value);
            ApplyEyeScale();
            RefreshDisplaySettingsPanel();
        }

        private void ApplyEyeScale()
        {
            var rates = _refreshRateController;
            _eyeCapped = rates != null && ((rates.ActualHz ?? rates.LastConfirmedHz) >= 119f ||
                (rates.IsRequestInFlight && rates.RequestedHz >= 119f));
            if (!XRSettings.isDeviceActive)
            {
                _appliedEyeScale = 0f;
                return;
            }
            SyncEyeScale(DisplaySettingsStore.EyeScale(_eyeResolution, _eyeCapped));
        }

        private void SyncEyeScale(float desired)
        {
            // URP 17 reapplies the active asset's scale to XRSystem every frame.
            var pipeline = QualitySettings.renderPipeline as UniversalRenderPipelineAsset;
            if (pipeline == null) pipeline = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
            bool changed = pipeline != _eyePipeline || _appliedEyeScale != desired;
            if (pipeline != _eyePipeline)
            {
                RestoreEyeScale();
                _eyePipeline = pipeline;
            }
            bool urpMismatch = pipeline != null && !Mathf.Approximately(pipeline.renderScale, desired);
            bool xrMismatch = !Mathf.Approximately(XRSettings.eyeTextureResolutionScale, desired);
            if (urpMismatch) pipeline.renderScale = desired;
            if (xrMismatch) XRSettings.eyeTextureResolutionScale = desired;
            bool mismatch = urpMismatch || xrMismatch;
            if (changed || (mismatch && !_eyeScaleMismatch))
            {
                float urpScale = pipeline != null ? pipeline.renderScale : 0f;
                Debug.Log($"[PhotonXR] EyeScale applied={desired:F2} urpScale={urpScale:F2} xrScale={XRSettings.eyeTextureResolutionScale:F2}");
            }
            _eyeScaleMismatch = mismatch;
            _appliedEyeScale = desired;
        }

        private void RestoreEyeScale()
        {
            if (_eyePipeline != null && _eyePipeline.renderScale != 1f) _eyePipeline.renderScale = 1f;
            _eyePipeline = null;
            _appliedEyeScale = 0f;
            _eyeScaleMismatch = false;
        }
        private DisplayRefreshRateController _refreshRateController;
        private bool _displayEventsBound;
        private bool _swipePreviewSubscribed;
        private bool _liveDirectEventsSubscribed;
        private long _currentDisplayRequestId = -1;
        private int _activeLiveSurfaceGeneration;
        private int _liveDirectFirstFrameNotifiedGen;

        public DisplayRefreshRateController RefreshRateController => _refreshRateController;
        public VideoCompositionLayerController VideoCompositionController => videoCompositionController;
        public DisplaySettingsPanel DisplayPanel => displaySettingsPanel;
        public void NextVideo() => TriggerNextVideo();

        public void WireDisplaySettings(
            DisplaySettingsPanel panel,
            SpatialGlassButton triggerButton,
            VideoCompositionLayerController compositionController = null)
        {
            displaySettingsPanel = panel;
            btnDisplaySettings = triggerButton;
            if (compositionController != null)
            {
                videoCompositionController = compositionController;
            }
        }

        private void InitializeDisplaySystems()
        {
            _displaySettingsStore = new DisplaySettingsStore();
            environmentController?.SetEnvBrightness(_displaySettingsStore.LoadEnvBrightness());

            RefreshRatePreference savedRate = _displaySettingsStore.LoadRefreshRatePreference();
            VideoDisplayMode savedVideoMode = _displaySettingsStore.LoadVideoDisplayMode();
            bool savedCylinder = _displaySettingsStore.LoadCylinderExperimental();
            bool savedLiveDirect = _displaySettingsStore.LoadLiveDirectSurface();

            _refreshRateController = _xrAdapter != null ? _xrAdapter.RefreshRateController : null;
            if (_refreshRateController != null)
            {
                _refreshRateController.StateChanged -= OnRefreshRateStateChanged;
                _refreshRateController.StateChanged += OnRefreshRateStateChanged;
                _refreshRateController.Initialize(savedRate);
            }

            LoadQualitySettings();
            if (videoCompositionController == null && screenController != null)
            {
                videoCompositionController = screenController.GetComponent<VideoCompositionLayerController>();
                if (videoCompositionController == null)
                {
                    videoCompositionController = screenController.gameObject.AddComponent<VideoCompositionLayerController>();
                }
            }

            if (videoCompositionController != null)
            {
                videoCompositionController.Configure(screenController);
                videoCompositionController.StateChanged -= OnVideoCompositionStateChanged;
                videoCompositionController.StateChanged += OnVideoCompositionStateChanged;
                videoCompositionController.AndroidSurfaceReady -= OnCompositionAndroidSurfaceReady;
                videoCompositionController.AndroidSurfaceReady += OnCompositionAndroidSurfaceReady;
                videoCompositionController.AndroidSurfaceInvalidating -= OnCompositionAndroidSurfaceInvalidating;
                videoCompositionController.AndroidSurfaceInvalidating += OnCompositionAndroidSurfaceInvalidating;
                videoCompositionController.SetCylinderExperimentalEnabled(savedCylinder);
                videoCompositionController.SetLiveDirectSurfaceEnabled(savedLiveDirect);
                videoCompositionController.SetDisplayMode(savedVideoMode);
            }

            if (videoBackend != null && !_liveDirectEventsSubscribed)
            {
                _liveDirectEventsSubscribed = true;
                videoBackend.LiveDirectFirstFrameReady += OnLiveDirectFirstFrameReady;
                videoBackend.LiveDirectSurfaceFallbackRequested += OnLiveDirectSurfaceFallbackRequested;
            }

            if (screenController != null && !_swipePreviewSubscribed)
            {
                _swipePreviewSubscribed = true;
                screenController.SwipePreviewChanged += OnScreenSwipePreviewChanged;
            }

            SyncVideoCompositionContext();
            RefreshDisplaySettingsPanel();
        }

        private void BindDisplaySettingsButtons()
        {
            if (_displayEventsBound) return;
            _displayEventsBound = true;

            if (btnDisplaySettings != null && displaySettingsPanel != null)
            {
                btnDisplaySettings.Clicked += OpenDisplaySettings;
            }

            if (displaySettingsPanel != null)
            {
                displaySettingsPanel.BindProjection(ChangeProjection);
                displaySettingsPanel.Bind(
                    onSelectRefreshRate: SelectRefreshRatePreference,
                    onSelectVideoMode: SelectVideoDisplayMode,
                    onResetDefaults: ResetDisplaySettingsToDefaults,
                    onBackToAdvanced: () =>
                    {
                        if (advancedMenuRoot != null) ShowTools(advancedMenuRoot);
                        else CloseTools();
                    },
                    onClose: CloseTools,
                    onToggleCylinder: ToggleCylinderExperimental,
                    onToggleLiveDirect: ToggleLiveDirectSurface,
                    onQuality: CycleOnlineQuality,
                    onEye: () => SelectEyeResolution((EyeResolution)(((int)_eyeResolution + 1) % 3)));
            }
        }

        public void OpenDisplaySettings()
        {
            if (displaySettingsPanel == null) return;
            ClearToast();
            ShowTools(displaySettingsPanel.gameObject);
            RefreshDisplaySettingsPanel();
        }

        public void SelectRefreshRatePreference(RefreshRatePreference preference)
        {
            WakeHud("display_refresh_rate");
            RefreshRatePreference sanitized = DisplayRefreshRateStatusFormatter.SanitizePreference((int)preference);
            _displaySettingsStore ??= new DisplaySettingsStore();
            _displaySettingsStore.SaveRefreshRatePreference(sanitized);

            if (_refreshRateController != null)
            {
                _refreshRateController.SetPreference(sanitized);
            }

            RefreshDisplaySettingsPanel();
        }

        public void SelectVideoDisplayMode(VideoDisplayMode mode)
        {
            WakeHud("display_video_mode");
            VideoDisplayMode sanitized = VideoCompositionDisplayFormatter.SanitizeMode((int)mode);
            _displaySettingsStore ??= new DisplaySettingsStore();
            _displaySettingsStore.SaveVideoDisplayMode(sanitized);

            if (sanitized == VideoDisplayMode.Compatible)
            {
                UnbindActiveLiveDirectSurface("compatible_selected");
            }

            if (videoCompositionController != null)
            {
                videoCompositionController.SetDisplayMode(sanitized);
                SyncVideoCompositionContext();
            }

            RefreshDisplaySettingsPanel();
        }

        public void SetCylinderExperimentalEnabled(bool enabled)
        {
            WakeHud("display_cylinder_toggle");
            _displaySettingsStore ??= new DisplaySettingsStore();
            _displaySettingsStore.SaveCylinderExperimental(enabled);

            if (videoCompositionController != null)
            {
                videoCompositionController.SetCylinderExperimentalEnabled(enabled);
                SyncVideoCompositionContext();
            }

            RefreshDisplaySettingsPanel();
        }

        public void ToggleCylinderExperimental()
        {
            bool next = videoCompositionController == null || !videoCompositionController.CylinderExperimentalEnabled;
            SetCylinderExperimentalEnabled(next);
        }

        public void SetLiveDirectSurfaceEnabled(bool enabled)
        {
            WakeHud("display_live_direct_toggle");
            _displaySettingsStore ??= new DisplaySettingsStore();
            _displaySettingsStore.SaveLiveDirectSurface(enabled);

            if (!enabled)
            {
                UnbindActiveLiveDirectSurface("live_direct_disabled");
            }

            if (videoCompositionController != null)
            {
                videoCompositionController.SetLiveDirectSurfaceEnabled(enabled);
                SyncVideoCompositionContext();
            }

            RefreshDisplaySettingsPanel();
        }

        public void ToggleLiveDirectSurface()
        {
            bool next = videoCompositionController == null || !videoCompositionController.LiveDirectSurfaceEnabled;
            SetLiveDirectSurfaceEnabled(next);
        }

        public void ResetDisplaySettingsToDefaults()
        {
            WakeHud("display_reset");
            _displaySettingsStore ??= new DisplaySettingsStore();
            _displaySettingsStore.ResetToDefaults();
            environmentController?.ResetEnvBrightness();
            RefreshLightPanel();
            ChangeProjection(6);
            LoadQualitySettings();

            UnbindActiveLiveDirectSurface("reset_defaults");

            if (_refreshRateController != null)
            {
                _refreshRateController.ResetToDefault();
            }

            if (videoCompositionController != null)
            {
                videoCompositionController.ResetToDefault();
                SyncVideoCompositionContext();
            }

            RefreshDisplaySettingsPanel();
            ShowToast("已恢复默认显示设置");
        }

        private void RefreshDisplaySettingsPanel()
        {
            if (displaySettingsPanel == null || !displaySettingsPanel.isActiveAndEnabled) return;
            RefreshRateSnapshot rateSnap = _refreshRateController != null ? _refreshRateController.CurrentSnapshot : null;
            RefreshRateOptionState[] rateOptions = _refreshRateController != null ? _refreshRateController.GetAllOptionStates() : null;
            VideoCompositionSnapshot videoSnap = videoCompositionController != null ? videoCompositionController.CurrentSnapshot : null;
            displaySettingsPanel.Refresh(rateSnap, rateOptions, videoSnap);
            displaySettingsPanel.RefreshQuality(_quality, _eyeResolution, _eyeCapped);
            RefreshProjectionPanel();
        }

        private readonly System.Collections.Generic.List<XRDisplaySubsystem> _rateDisplays = new System.Collections.Generic.List<XRDisplaySubsystem>(2);
        private XRDisplaySubsystem _rateDisplay;
        private float _healthElapsed;
        private int _healthFrames, _overBudgetFrames;
        private bool _healthyFor120;
        private long _healthSource = -1;

        private void ResetHeadroom()
        {
            _healthSource = _currentDisplayRequestId;
            _healthyFor120 = false;
            _healthElapsed = 0f;
            _healthFrames = _overBudgetFrames = 0;
        }

        private bool Has120Headroom(float dt)
        {
            if (_rateDisplay == null || !_rateDisplay.running)
            {
                ResetHeadroom();
                SubsystemManager.GetSubsystems(_rateDisplays);
                for (int i = 0; i < _rateDisplays.Count; ++i)
                    if (_rateDisplays[i].running) { _rateDisplay = _rateDisplays[i]; break; }
                if (_rateDisplay == null || !_rateDisplay.running) return false;
            }
            float hz = _refreshRateController.ActualHz ?? 0f;
            // App GPU time is in seconds. Require spare GPU time and stable CPU delivery at current Hz.
            if (!_rateDisplay.TryGetAppGPUTimeLastFrame(out float gpu) || !(gpu > 0f && gpu <= 0.0075f) ||
                hz <= 0f || dt * hz > 1.25f) ++_overBudgetFrames;
            ++_healthFrames;
            _healthElapsed += dt;
            if (_healthElapsed >= 1.5f)
            {
                _healthyFor120 = _healthFrames >= 90 && _overBudgetFrames * 20 <= _healthFrames;
                _healthFrames = _overBudgetFrames = 0;
                _healthElapsed = 0f;
            }
            return _healthyFor120;
        }

        private void TickDisplaySystems()
        {
            ApplyEyeScale();
            if (!_reportedEyeMetrics && visualDiagPanel != null && SpatialVisualDiagnosticPanel.HasEyeProjection(mainCamera))
            {
                _reportedEyeMetrics = true;
                Debug.Log("[PhotonXR] " + visualDiagPanel.BuildMetricsReport());
            }
            if (_refreshRateController != null)
            {
                float dt = Time.unscaledDeltaTime;
                _refreshRateController.Tick(dt);
                if (_refreshRateController.Preference == RefreshRatePreference.Auto && _refreshRateController.IsAutoPrefer90Verified)
                {
                    float fps = videoBackend != null && videoBackend.IsPlaying ? videoBackend.DetectedVideoFrameRate : 0f;
                    bool near60 = Mathf.Abs(fps - 60f) <= 1.5f;
                    if (!near60 || _healthSource != _currentDisplayRequestId || dt > 0.25f) ResetHeadroom();
                    _refreshRateController.ObserveVideo(_currentDisplayRequestId, fps, near60 && Has120Headroom(dt), dt);
                }
                else if (_healthFrames > 0 || _healthyFor120) ResetHeadroom();
            }

            if (videoBackend != null
                && videoCompositionController != null
                && videoBackend.IsLiveDirectSurfaceActive
                && videoBackend.HasLiveDirectFirstFrame
                && _activeLiveSurfaceGeneration > 0
                && _liveDirectFirstFrameNotifiedGen != _activeLiveSurfaceGeneration)
            {
                _liveDirectFirstFrameNotifiedGen = _activeLiveSurfaceGeneration;
                videoCompositionController.NotifyLiveDirectFirstFrameReady(_currentDisplayRequestId, _activeLiveSurfaceGeneration);
            }

            SyncVideoCompositionContext();
        }

        private void SyncVideoCompositionContext()
        {
            if (videoCompositionController == null) return;

            bool hudVisible = hudVisibility == null || !hudVisibility.IsHidden;
            bool modalOrOverlayOpen = _openTools != null
                || (qrLoginController != null && qrLoginController.IsOpen)
                || (commentDrawer != null && commentDrawer.IsOpen)
                || (scenePickerModal != null && scenePickerModal.IsOpen)
                || (toastBannerRoot != null && toastBannerRoot.activeSelf)
                || (errorBannerRoot != null && errorBannerRoot.activeSelf);
            bool danmakuVisible = danmakuLayer != null && danmakuLayer.DanmakuEnabled && !_manualImmersiveActive;
            bool isVirtualEnv = environmentController != null && environmentController.CurrentScene != SpatialSceneId.PassthroughMR;
            bool pendingLive = _session != null && _session.PendingItem != null && _session.PendingItem.IsLive;
            bool isLive = IsPlayingLive || pendingLive;
            bool isCurved = screenController != null
                && (screenController.IsCurvedEnabled || Mathf.Abs(screenController.CurrentCurvatureDegrees) > 0.05f);

            videoCompositionController.UpdateContext(
                hudVisible: hudVisible,
                overlayOrModalOpen: modalOrOverlayOpen,
                danmakuVisible: danmakuVisible,
                isVirtualEnvironment: isVirtualEnv,
                isLivePlayback: isLive,
                isCurved: isCurved);
        }

        private void OnCompositionAndroidSurfaceReady(IntPtr surfaceHandle, int surfaceGeneration, int width, int height)
        {
            bool liveContext = IsPlayingLive || (_session != null && _session.PendingItem != null && _session.PendingItem.IsLive);
            if (videoBackend == null || !liveContext || surfaceHandle == IntPtr.Zero)
            {
                videoCompositionController?.NotifyLiveDirectSurfaceBound(_currentDisplayRequestId, surfaceGeneration, false);
                return;
            }

            if (videoBackend.TryBindLiveDirectAndroidSurface(surfaceHandle, surfaceGeneration, _currentDisplayRequestId, out string failureReason))
            {
                _activeLiveSurfaceGeneration = surfaceGeneration;
                _liveDirectFirstFrameNotifiedGen = 0;
                videoCompositionController?.NotifyLiveDirectSurfaceBound(_currentDisplayRequestId, surfaceGeneration, true);
            }
            else
            {
                _activeLiveSurfaceGeneration = 0;
                _liveDirectFirstFrameNotifiedGen = 0;
                videoCompositionController?.NotifyLiveDirectSurfaceFailed(_currentDisplayRequestId, surfaceGeneration, failureReason);
            }
        }

        private void OnCompositionAndroidSurfaceInvalidating(int surfaceGeneration)
        {
            // Synchronous unbind BEFORE OpenXR disables/resizes/destroys the swapchain Surface.
            if (videoBackend != null)
            {
                videoBackend.UnbindLiveDirectAndroidSurfaceSync(surfaceGeneration, "layer_invalidating");
            }
            if (_activeLiveSurfaceGeneration == surfaceGeneration || surfaceGeneration <= 0)
            {
                _activeLiveSurfaceGeneration = 0;
                _liveDirectFirstFrameNotifiedGen = 0;
            }
        }

        private void OnLiveDirectFirstFrameReady(long requestId, int surfaceGeneration)
        {
            if (surfaceGeneration > 0)
            {
                _liveDirectFirstFrameNotifiedGen = surfaceGeneration;
            }
            videoCompositionController?.NotifyLiveDirectFirstFrameReady(requestId, surfaceGeneration);
            RefreshDisplaySettingsPanel();
        }

        private void OnLiveDirectSurfaceFallbackRequested(long requestId, int surfaceGeneration, string reason)
        {
            int gen = surfaceGeneration > 0 ? surfaceGeneration : _activeLiveSurfaceGeneration;
            _activeLiveSurfaceGeneration = 0;
            _liveDirectFirstFrameNotifiedGen = 0;
            videoCompositionController?.NotifyLiveDirectSurfaceFailed(requestId, gen, reason);
            RefreshDisplaySettingsPanel();
        }

        private void UnbindActiveLiveDirectSurface(string reason)
        {
            int gen = _activeLiveSurfaceGeneration;
            _activeLiveSurfaceGeneration = 0;
            _liveDirectFirstFrameNotifiedGen = 0;
            if (videoBackend != null && (videoBackend.IsLiveDirectSurfaceActive || gen > 0))
            {
                videoBackend.UnbindLiveDirectAndroidSurfaceSync(gen, reason);
            }
        }

        private void OnScreenSwipePreviewChanged(bool active)
        {
            if (active)
            {
                UnbindActiveLiveDirectSurface("swipe_preview");
            }
            if (videoCompositionController != null)
            {
                videoCompositionController.NotifySwipePreviewChanged(active);
            }
        }

        private void NotifyDisplayBeforeSwitchHandover()
        {
            UnbindActiveLiveDirectSurface("switch_handover");
        }

        private void NotifyDisplaySwitchStarted(long reqId, bool isLive)
        {
            _currentDisplayRequestId = reqId;
            UnbindActiveLiveDirectSurface("switch_started");
            if (videoCompositionController != null)
            {
                videoCompositionController.NotifySwitchStarted(reqId, isLive);
            }
        }

        private void NotifyDisplayRenderTextureChanged(RenderTexture rt)
        {
            if (videoCompositionController != null)
            {
                videoCompositionController.NotifyRenderTextureChanged(rt);
            }
        }

        private void NotifyDisplayGeometryCommitted(int width, int height)
        {
            NotifyDisplayVisualParamsChanged();
            bool liveContext = IsPlayingLive || (_session != null && _session.PendingItem != null && _session.PendingItem.IsLive);
            if (liveContext && videoCompositionController != null && width > 0 && height > 0)
            {
                videoCompositionController.NotifyLiveGeometry(_currentDisplayRequestId, width, height);
            }
        }

        private void NotifyDisplayFirstFrameReady(long reqId, RenderTexture rt)
        {
            _currentDisplayRequestId = reqId;
            if (videoCompositionController != null)
            {
                videoCompositionController.NotifyFirstFrameReady(reqId, rt);
            }
        }

        private void NotifyDisplayNewVideoFrame(long reqId, long frameIndex)
        {
            if (videoCompositionController != null)
            {
                videoCompositionController.NotifyNewVideoFrame(reqId, frameIndex);
            }
        }

        private void NotifyDisplayPlaybackStateChanged(PlaybackState state)
        {
            if (videoCompositionController != null)
            {
                videoCompositionController.NotifyPlaybackPaused(state == PlaybackState.Paused);
            }
        }

        private void NotifyDisplayPlaybackError(string reason)
        {
            UnbindActiveLiveDirectSurface("playback_error");
            if (videoCompositionController != null)
            {
                videoCompositionController.NotifyPlaybackError(reason);
            }
        }

        private void NotifyDisplayVisualParamsChanged()
        {
            if (videoCompositionController != null)
            {
                videoCompositionController.NotifyVisualParamsChanged();
            }
        }

        private void NotifyDisplayAppFocusChanged(bool hasFocus)
        {
            if (!hasFocus)
            {
                UnbindActiveLiveDirectSurface("app_blur");
            }
            if (_refreshRateController != null)
            {
                _refreshRateController.NotifyAppFocusChanged(hasFocus);
            }
            if (videoCompositionController != null)
            {
                videoCompositionController.NotifyAppLifecycle(hasFocus);
            }
        }

        private void NotifyDisplayAppPauseChanged(bool paused)
        {
            if (paused)
            {
                UnbindActiveLiveDirectSurface("app_pause");
            }
            if (_refreshRateController != null)
            {
                _refreshRateController.NotifyAppPauseChanged(paused);
            }
            if (videoCompositionController != null)
            {
                videoCompositionController.NotifyAppLifecycle(!paused);
            }
        }

        private void NotifyDisplayHeadsetMounted(bool mounted)
        {
            if (!mounted)
            {
                UnbindActiveLiveDirectSurface("headset_unmounted");
            }
            if (_refreshRateController != null)
            {
                _refreshRateController.NotifyHeadsetMountedChanged(mounted);
            }
            if (videoCompositionController != null)
            {
                videoCompositionController.NotifyAppLifecycle(mounted);
            }
        }

        private void OnRefreshRateStateChanged(RefreshRateSnapshot snapshot)
        {
            if (!snapshot.IsSessionReady) _appliedEyeScale = 0f;
            ApplyEyeScale();
            RefreshDisplaySettingsPanel();
        }

        private void OnVideoCompositionStateChanged(VideoCompositionSnapshot snapshot)
        {
            RefreshDisplaySettingsPanel();
        }

        private string GetRefreshRateDiagnosticLine()
        {
            if (_refreshRateController == null) return "RefreshRate: unavailable";
            float fps = videoBackend != null ? videoBackend.DetectedVideoFrameRate : 0f;
            string measured = fps > 0f ? fps.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) : "未知";
            return _refreshRateController.FormatDiagnosticLine() + " videoFPS=" + measured + " headroom120=" + _healthyFor120;
        }

        private string GetVideoCompositionDiagnosticLine()
        {
            return videoCompositionController != null
                ? videoCompositionController.FormatDiagnosticLine()
                : "VideoLayer: unavailable";
        }

        private string GetLiveDirectDiagnosticLine()
        {
            return videoBackend != null
                ? videoBackend.FormatLiveDirectDiagnosticLine()
                : "";
        }

        private void DisposeDisplaySystems()
        {
            if (screenController != null && _swipePreviewSubscribed)
            {
                screenController.SwipePreviewChanged -= OnScreenSwipePreviewChanged;
                _swipePreviewSubscribed = false;
            }
            if (videoBackend != null && _liveDirectEventsSubscribed)
            {
                videoBackend.LiveDirectFirstFrameReady -= OnLiveDirectFirstFrameReady;
                videoBackend.LiveDirectSurfaceFallbackRequested -= OnLiveDirectSurfaceFallbackRequested;
                _liveDirectEventsSubscribed = false;
            }
            if (_refreshRateController != null)
            {
                _refreshRateController.StateChanged -= OnRefreshRateStateChanged;
            }
            UnbindActiveLiveDirectSurface("controller_dispose");
            if (videoCompositionController != null)
            {
                videoCompositionController.StateChanged -= OnVideoCompositionStateChanged;
                videoCompositionController.AndroidSurfaceReady -= OnCompositionAndroidSurfaceReady;
                videoCompositionController.AndroidSurfaceInvalidating -= OnCompositionAndroidSurfaceInvalidating;
                videoCompositionController.UnbindBeforeTextureRelease();
                videoCompositionController.Cleanup();
            }
        }
    }
}
