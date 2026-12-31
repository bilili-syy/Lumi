using System;
using System.Collections.Generic;
using System.Threading;
using PhotonVR.Core;
using PhotonVR.Playback;
using PhotonVR.Rendering;
using PhotonVR.Sources;
using PhotonVR.XR;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.XR;
using UnityEngine.XR.ARFoundation;

namespace PhotonVR.UI
{
    /// <summary>
    /// Full Photon XR Spatial Player Controller (M1 + M2 + M3 + Personal Quest 3 Douyin):
    /// - Drives PlaybackSession, PlaybackResumeStore, Path A VideoPlayer, GPU Ambilight, MR/Theater switch.
    /// - Wires interactive Photon Spatial Glass HUD (Top channel pills, Right interaction capsule & comment drawer,
    ///   Bottom seek bar, scale/recenter/mute controls, visionOS drag handle, QR/LAN companion login card, 3D danmaku).
    /// - Resolves all controller/hand/UI input conflicts via InputConflictResolver.
    /// </summary>
    public sealed partial class MinimalPlayerController : MonoBehaviour
    {
        [Header("Core References")]
        [SerializeField] private Camera mainCamera;
        [SerializeField] private UnityVideoPlayerBackend videoBackend;
        [SerializeField] private SpatialScreenController screenController;
        [SerializeField] private AmbientLightSampler ambientSampler;
        [SerializeField] private EnvironmentModeController environmentController;
        [SerializeField] private QrLoginGlassController qrLoginController;
        [SerializeField] private SpatialDanmakuLayer danmakuLayer;
        [SerializeField] private SpatialCommentDrawer commentDrawer;
        [SerializeField] private SpatialSeekBar seekBar;
        [SerializeField] private SpatialRayInteractor rayInteractor;
        [SerializeField] private SpatialWindowGrabBar windowGrabBar;
        [SerializeField] private Text statusLabel;

        [Header("Glass HUD Buttons")]
        [SerializeField] private SpatialGlassButton btnRecommend;
        [SerializeField] private SpatialGlassButton btnFollowing;
        [SerializeField] private SpatialGlassButton btnLocal;
        [SerializeField] private SpatialGlassButton btnLogin;
        [SerializeField] private SpatialGlassButton btnLike;
        [SerializeField] private SpatialGlassButton btnComments;
        [SerializeField] private SpatialGlassButton btnDanmaku;
        [SerializeField] private SpatialGlassButton btnEnvironment;
        [SerializeField] private SpatialGlassButton btnAmbilight;
        [SerializeField] private SpatialGlassButton btnCurved;
        [SerializeField] private SpatialGlassButton btnPrev;
        [SerializeField] private SpatialGlassButton btnPlayPause;
        [SerializeField] private SpatialGlassButton btnNext;
        [SerializeField] private SpatialGlassButton btnMute;
        [SerializeField] private SpatialGlassButton btnScaleDown;
        [SerializeField] private SpatialGlassButton btnScaleUp;
        [SerializeField] private SpatialGlassButton btnRecenter;
        [SerializeField] private SpatialGlassButton btnMore;
        [SerializeField] private SpatialGlassButton btnImmersive;
        [SerializeField] private SpatialGlassButton btnReturnPanel;
        [SerializeField] private SpatialGlassButton btnResetLayout;
        [SerializeField] private SpatialCornerHandle[] cornerHandles;

        [Header("Spatial Environments & Scene Picker")]
        [SerializeField] private SpatialScenePickerModal scenePickerModal;
        [SerializeField] private GameObject envWarmLoungeRoot;
        [SerializeField] private GameObject envDuskLakeRoot;
        [SerializeField] private GameObject envMoonlitCloudsRoot;
        [SerializeField] private GameObject marsRoot;
        [SerializeField] private GameObject homeTheaterRoot;

        [Header("P2 + R1 Grouped Popover & Unified Visibility")]
        [SerializeField] private GameObject moreMenuRoot;
        [SerializeField] private GameObject dockPlaybackContent;
        [SerializeField] private SpatialGlassButton btnMoreBack;
        [SerializeField] private Transform topGlassPlate;
        [SerializeField] private MeshRenderer topGlassPlateRenderer;
        [SerializeField] private GameObject errorBannerRoot;
        [SerializeField] private Text errorBannerLabel;
        [SerializeField] private SpatialGlassButton errorActionPrimary;
        [SerializeField] private SpatialGlassButton errorActionSecondary;
        [SerializeField] private GameObject toastBannerRoot;
        [SerializeField] private Text toastBannerLabel;
        [SerializeField] private Material primaryGlassMaterial;
        [SerializeField] private SpatialHudVisibilityController hudVisibility;

        [Header("Round 4 Q3 Sliding Top Tab Indicator")]
        [SerializeField] private SpatialTabIndicator tabIndicator;

        private int _activeSessionIdentityEpoch = -1;
        private sealed class ChannelQueueSnapshot
        {
            public int IdentityEpoch;
            public List<MediaItem> Items;
            public int Index;
            public string NextCursor;
            public bool HasMore;
        }

        private IXRPlatformAdapter _xrAdapter;
        private PlaybackSession _session;
        private PlaybackTelemetry _telemetry;
        private PlaybackResumeStore _resumeStore;
        private LocalSampleMediaSource _localSource;
        private DouyinMediaSource _douyinSource;
        private DemoFeedMediaSource _demoSource;
        private InputConflictResolver _inputResolver;
        private readonly UiStack _uiStack = new UiStack();
        private const string OverlayGroup = "playerOverlay";
        private const string LoginPanelId = "login", CommentPanelId = "comments", ScenePanelId = "scenes";
        private bool _loginReloadPending;
        private int _lastBackFrame = -1;
        private ChannelSwitchGuard _channelGuard;
        private readonly Dictionary<string, ChannelQueueSnapshot> _channelSnapshots = new Dictionary<string, ChannelQueueSnapshot>();
        private readonly FeedbackQueue _feedback = new FeedbackQueue(UiMotion.ToastMin);
        private int _r2SwitchStartCount = 0;
        private int _r2ClearAmbientCount = 0;
        private bool _resumeStoreDirty = false;
        private float _resumeDirtyElapsed = 0f;
        private bool _hudStateDirty = false;
        private long _lastSampledAttemptId = -1;
        private long _lastSampledFrameIndex = -1;
        private readonly XRPerformanceLevelController _performanceLevels = new XRPerformanceLevelController();
        private float _appliedFfr = -1f;
        private bool _displayWasReady;
        private int _ffrOverrideMode = 0; // 0=Auto (steady Low), 1=Fixed 0.5, 2=Fixed 0.25, 3=Fixed 0.0
        private int _glassDebugMode = 0;  // Round 5 V1: 0=TrueFrostedGlass, 1=TintOnly, 2=LegacyFlat
        private float _hudDistCheckTimer = 0f;
        private static readonly char[] TitleBreaks = { '\n', '\r' };
        private string _lastStatusText = "";
        private PlaybackFeedbackAction _primaryAction, _secondaryAction;

        private bool _flipYDiagnostic = false;
        private bool _currentLiked = false;
        private bool _likeInFlight = false;
        private bool _prevRightPrimary = false;
        private bool _prevRightSecondary = false;
        private bool _prevLeftPrimary = false;
        private bool _prevLeftSecondary = false;
        private bool _prevUserPresent = true;
        private bool _appPaused, _focusLost, _initialRecenterDue, _remountPending;
        private readonly SystemRecenterGate _systemRecenter = new SystemRecenterGate();
        private bool CanAutoRecenter => isActiveAndEnabled && _prevUserPresent && !_appPaused &&
            !_focusLost && Application.isFocused;
        private bool _postLoginFeedFailed = false;
        private bool _manualImmersiveActive = false;
        private EnvironmentMode _savedImmersiveEnv = EnvironmentMode.PassthroughMR;
        private Vector3 _savedImmersivePos;
        private Quaternion _savedImmersiveRot;
        private float _savedImmersiveScale = 1f;
        private bool _leftStickHoldTriggered = false;
        private float _commentScrollCooldown = 0f;
        private double _pendingHandoffSeekSec = -1.0;
        private string _pendingHandoffMediaId = "";
        private bool _resumePersistenceEnabled = true;
        private const string PrefKeyResumeEnabled = "photonvr.resume.enabled";
        private const string PrefKeyResumePrefix = "photonvr.resume.store.";
        private const string PrefKeyReducedMotion = "photonvr.motion.reduced";
        private readonly List<InputDevice> _rightHandDevices = new List<InputDevice>();
        private readonly List<InputDevice> _leftHandDevices = new List<InputDevice>();
        private readonly List<InputDevice> _headDevices = new List<InputDevice>();
        private readonly List<XRInputSubsystem> _inputSubsystems = new List<XRInputSubsystem>();

        public void WireReferences(
            Camera cam,
            UnityVideoPlayerBackend backend,
            SpatialScreenController screen,
            AmbientLightSampler ambient,
            EnvironmentModeController env,
            Text statusText,
            QrLoginGlassController qrCtrl = null,
            SpatialDanmakuLayer danmaku = null,
            SpatialCommentDrawer comments = null,
            SpatialSeekBar seek = null,
            SpatialRayInteractor ray = null,
            SpatialWindowGrabBar grabBar = null)
        {
            mainCamera = cam;
            videoBackend = backend;
            screenController = screen;
            ambientSampler = ambient;
            environmentController = env;
            statusLabel = statusText;
            qrLoginController = qrCtrl;
            danmakuLayer = danmaku;
            commentDrawer = comments;
            seekBar = seek;
            rayInteractor = ray;
            windowGrabBar = grabBar;
        }

        public void WireGlassButtons(
            SpatialGlassButton recommend,
            SpatialGlassButton following,
            SpatialGlassButton local,
            SpatialGlassButton login,
            SpatialGlassButton like,
            SpatialGlassButton comments,
            SpatialGlassButton danmaku,
            SpatialGlassButton env,
            SpatialGlassButton ambilight,
            SpatialGlassButton curved,
            SpatialGlassButton prev,
            SpatialGlassButton playPause,
            SpatialGlassButton next,
            SpatialGlassButton mute,
            SpatialGlassButton scaleDown,
            SpatialGlassButton scaleUp,
            SpatialGlassButton recenter)
        {
            btnRecommend = recommend;
            btnFollowing = following;
            btnLocal = local;
            btnLogin = login;
            btnLike = like;
            btnComments = comments;
            btnDanmaku = danmaku;
            btnEnvironment = env;
            btnAmbilight = ambilight;
            btnCurved = curved;
            btnPrev = prev;
            btnPlayPause = playPause;
            btnNext = next;
            btnMute = mute;
            btnScaleDown = scaleDown;
            btnScaleUp = scaleUp;
            btnRecenter = recenter;
        }

        public void WireP2Controls(
            SpatialGlassButton moreButton,
            SpatialGlassButton immersiveButton,
            GameObject moreRoot,
            GameObject errBanner,
            Text errLabel,
            Material dockGlass,
            SpatialHudVisibilityController visibilityCtrl,
            GameObject toastRoot = null,
            Text toastText = null,
            SpatialGlassButton returnPanelButton = null,
            SpatialGlassButton resetLayoutButton = null,
            SpatialCornerHandle[] corners = null)
        {
            btnMore = moreButton;
            btnImmersive = immersiveButton;
            btnReturnPanel = returnPanelButton;
            btnResetLayout = resetLayoutButton;
            cornerHandles = corners;
            moreMenuRoot = moreRoot;
            errorBannerRoot = errBanner;
            errorBannerLabel = errLabel;
            toastBannerRoot = toastRoot;
            toastBannerLabel = toastText;
            primaryGlassMaterial = dockGlass;
            hudVisibility = visibilityCtrl;
        }

        public void WireErrorBannerActions(SpatialGlassButton primary, SpatialGlassButton secondary)
        {
            errorActionPrimary = primary;
            errorActionSecondary = secondary;
        }

        public void WireRound4Controls(SpatialTabIndicator indicator)
        {
            tabIndicator = indicator;
        }

        public void WireRound5LayoutControls(
            GameObject dockPlayback,
            SpatialGlassButton moreBackButton,
            Transform topPlateTransform,
            MeshRenderer topPlateRenderer)
        {
            dockPlaybackContent = dockPlayback;
            btnMoreBack = moreBackButton;
            topGlassPlate = topPlateTransform;
            topGlassPlateRenderer = topPlateRenderer;
        }

        [SerializeField] private SpatialVisualDiagnosticPanel visualDiagPanel;
        [SerializeField] private SpatialGlassButton btnVisualDiag;
        [SerializeField] private GameObject advancedMenuRoot;
        [SerializeField] private SpatialGlassButton btnAdvanced;
        [SerializeField] private SpatialGlassButton btnAdvancedBack;

        public void WireVisualDiagnostic(
            SpatialVisualDiagnosticPanel panel,
            SpatialGlassButton triggerButton,
            GameObject advRoot = null,
            SpatialGlassButton advTrigger = null,
            SpatialGlassButton advBack = null)
        {
            visualDiagPanel = panel;
            btnVisualDiag = triggerButton;
            advancedMenuRoot = advRoot;
            btnAdvanced = advTrigger;
            btnAdvancedBack = advBack;
        }

        public void ToggleVisualDiagnosticPanel()
        {
            if (visualDiagPanel == null) return;
            ToggleTools(visualDiagPanel.gameObject);
        }

        [System.Diagnostics.Conditional("DEVELOPMENT_BUILD"), System.Diagnostics.Conditional("UNITY_EDITOR")]
        private static void LogDev(string message)
        {
            Debug.Log(message);
        }

        private void SetGlassDebugMode(int mode)
        {
            _glassDebugMode = ((mode % 3) + 3) % 3;
            Shader.SetGlobalFloat("_PhotonGlassDebugMode", _glassDebugMode);
            string label = _glassDebugMode == 0 ? "真实局部磨砂" : (_glassDebugMode == 1 ? "仅半透明染色" : "旧版不透明灰底");
            LogDev("[PhotonR5] GlassDebugMode=" + _glassDebugMode + " (" + label + ")");
        }

        public void SetMoreMenuOpen(bool open) => ShowTools(open ? moreMenuRoot : null);

        /// <summary>
        /// Round 5 Independent Review Fix #3: Dynamically tightens Top Bar to 0.68m centered 3-tab layout
        /// when native Douyin bridge is unavailable, or preserves 0.92m 4-tab layout when available.
        /// Syncs plate collider, shader _AspectRatio, and sliding indicator pill immediately.
        /// </summary>
        public void ApplyTopBarAccountLayout(bool showLoginSlot)
        {
            Transform topBarRoot = topGlassPlate != null ? topGlassPlate.parent : (btnLogin != null ? btnLogin.transform.parent : null);
            Transform topDiv = topBarRoot != null ? topBarRoot.Find("TopDivider") : null;
            Transform channelPlate = dockPlaybackContent != null ? dockPlaybackContent.transform.Find("ChannelPlate") : null;

            float plateWidth = showLoginSlot ? 1.14f : 0.92f;
            const float plateHeight = 0.104f;
            if (topGlassPlate != null)
            {
                topGlassPlate.localScale = new Vector3(plateWidth, plateHeight, 1f);
            }
            if (topGlassPlateRenderer != null && topGlassPlateRenderer.sharedMaterial != null)
            {
                Material matInst = topGlassPlateRenderer.material; // runtime instance so asset stays untouched
                matInst.SetFloat("_AspectRatio", plateWidth / plateHeight);
            }

            float dockWidth = showLoginSlot ? 1.22f : 1.00f;
            const float dockHeight = 0.15f;
            if (channelPlate != null)
            {
                channelPlate.localScale = new Vector3(dockWidth, dockHeight, 1f);
                var dockRenderer = channelPlate.GetComponent<MeshRenderer>();
                if (dockRenderer != null && dockRenderer.sharedMaterial != null)
                {
                    dockRenderer.material.SetFloat("_AspectRatio", dockWidth / dockHeight);
                }
            }

            if (showLoginSlot)
            {
                if (btnRecommend != null) SetLocalX(btnRecommend.transform, -0.465f);
                if (btnFollowing != null) SetLocalX(btnFollowing.transform, -0.283f);
                if (btnLive != null) SetLocalX(btnLive.transform, -0.101f);
                if (btnLocal != null) SetLocalX(btnLocal.transform, 0.081f);
                if (topDiv != null)
                {
                    SetLocalX(topDiv, 0.192f);
                    topDiv.gameObject.SetActive(true);
                }
                if (btnLogin != null)
                {
                    SetLocalX(btnLogin.transform, 0.315f);
                    btnLogin.gameObject.SetActive(true);
                }
                if (dismissChannels != null)
                {
                    SetLocalX(dismissChannels.transform, 0.478f);
                    dismissChannels.gameObject.SetActive(true);
                }
            }
            else
            {
                if (btnRecommend != null) SetLocalX(btnRecommend.transform, -0.335f);
                if (btnFollowing != null) SetLocalX(btnFollowing.transform, -0.153f);
                if (btnLive != null) SetLocalX(btnLive.transform, 0.029f);
                if (btnLocal != null) SetLocalX(btnLocal.transform, 0.211f);
                if (topDiv != null) topDiv.gameObject.SetActive(false);
                if (btnLogin != null) btnLogin.gameObject.SetActive(false);
                if (dismissChannels != null)
                {
                    SetLocalX(dismissChannels.transform, 0.374f);
                    dismissChannels.gameObject.SetActive(true);
                }
            }

            if (tabIndicator != null)
            {
                tabIndicator.RefreshLayoutImmediate();
            }
        }

        private static void SetLocalX(Transform t, float x)
        {
            Vector3 p = t.localPosition;
            t.localPosition = new Vector3(x, p.y, p.z);
        }

        public void WireEnvironmentSystem(
            SpatialScenePickerModal picker,
            GameObject warmRoot,
            GameObject duskRoot,
            GameObject moonRoot, GameObject jezeroRoot, GameObject homeRoot = null)
        {
            marsRoot = jezeroRoot;
            homeTheaterRoot = homeRoot;
            scenePickerModal = picker;
            envWarmLoungeRoot = warmRoot;
            envDuskLakeRoot = duskRoot;
            envMoonlitCloudsRoot = moonRoot;
        }

        private void Awake()
        {
            Screen.sleepTimeout = SleepTimeout.NeverSleep;
            _formatOverrides.LoadJson(PlayerPrefs.GetString(FormatOverridesKey, ""));
#if !UNITY_EDITOR && !DEVELOPMENT_BUILD
            // Scene wiring runs in the Editor. Apply the player build flag after deserialization.
            if (btnVisualDiag != null) btnVisualDiag.gameObject.SetActive(false);
#endif
        }

        private async void Start()
        {
            try
            {
                SpatialFontUtility.ApplyChineseFont(statusLabel);
                SpatialFontUtility.ApplyChineseFont(errorBannerLabel);
                SpatialFontUtility.ApplyChineseFont(toastBannerLabel);
                _telemetry = new PlaybackTelemetry(512, enabled: true);
                _inputResolver = new InputConflictResolver();
                _uiStack.Changed += SyncPanelFocus;
                _channelGuard = new ChannelSwitchGuard();
                _resumeStore = new PlaybackResumeStore(200);
                _resumePersistenceEnabled = PlayerPrefs.GetInt(PrefKeyResumeEnabled, 1) == 1;
                if (screenController != null)
                {
                    screenController.ReducedMotion = PlayerPrefs.GetInt(PrefKeyReducedMotion, 0) == 1;
                    SpatialGlassButton.ReducedMotion = screenController.ReducedMotion;
                }
                if (tabIndicator != null)
                {
                    tabIndicator.Telemetry = _telemetry;
                    tabIndicator.ReducedMotion = screenController != null && screenController.ReducedMotion;
                }
                _xrAdapter = XRPlatformAdapterFactory.Create();

                ARCameraManager arCam = mainCamera != null ? mainCamera.GetComponent<ARCameraManager>() : null;
                _xrAdapter.Initialize(mainCamera, arCam);
                InitializeDisplaySystems();
                if (videoCompositionController != null && videoBackend != null)
                {
                    videoCompositionController.StateChanged += OnVideoSamplingPathChanged;
                    OnVideoSamplingPathChanged(videoCompositionController.CurrentSnapshot);
                }
                ApplyFoveatedRenderingForHud(hudVisible: true);
                LogDev("[PhotonQ4] DisplayInit " + _xrAdapter.GetDisplayDiagnostics());

                if (rayInteractor != null)
                {
                    rayInteractor.Configure(mainCamera, screenController, _inputResolver, windowGrabBar, hudVisibility, cornerHandles);
                    rayInteractor.Panorama = panorama;
                    rayInteractor.VideoSwipeRequested += OnVideoSwipe;
                    rayInteractor.VideoTapRequested += OnVideoTap;

                }
                if (hudVisibility != null)
                {
                    hudVisibility.Telemetry = _telemetry;
                    hudVisibility.VisibilityChanged += OnHudVisibilityChanged;
                }

                if (qrLoginController != null)
                {
                    qrLoginController.BindSceneContext(
                        mainCamera,
                        screenController != null ? screenController.transform : null,
                        environmentController,
                        ambientSampler);
                }
                if (commentDrawer != null)
                {
                    commentDrawer.BindSceneContext(mainCamera);
                }
                if (scenePickerModal != null)
                {
                    scenePickerModal.BindSceneContext(mainCamera);
                }

                // Round 5: Dynamically tighten 3-tab Top Bar (0.68m centered) when native Douyin bridge is unavailable,
                // or keep 4-tab layout (0.92m) when personal Douyin native bridge is available (even when logged out!).
                ApplyTopBarAccountLayout(DouyinMediaSource.IsNativeBridgeAvailable);
                SetMoreMenuOpen(false);
                if (btnReturnPanel != null && !QuestPanelHandoffBridge.IsAvailable)
                {
                    btnReturnPanel.gameObject.SetActive(false);
                }

                if (environmentController != null)
                {
                    environmentController.SceneOrEdgeChanged += OnEnvironmentOrEdgeChanged;
                    environmentController.ConfigureEnvironments(
                        mainCamera,
                        envWarmLoungeRoot != null ? envWarmLoungeRoot : GameObject.Find("Env_WarmLounge"),
                        envDuskLakeRoot != null ? envDuskLakeRoot : GameObject.Find("Env_DuskLake"),
                        envMoonlitCloudsRoot != null ? envMoonlitCloudsRoot : GameObject.Find("Env_MoonlitClouds"),
                        primaryGlassMaterial,
                        _xrAdapter, marsRoot, homeTheaterRoot != null ? homeTheaterRoot : GameObject.Find("Env_HomeTheater"));
                }

                if (videoBackend != null)
                {
                    videoBackend.Telemetry = _telemetry;
                    videoBackend.RenderTextureChanged += OnRenderTextureChanged;
                }

                if (seekBar != null)
                {
                    seekBar.SeekRequested += sec =>
                    {
                        if (_session != null)
                        {
                            depth3DController?.InvalidateDepth("seekbar_seek");
                            mattingController?.InvalidateMatte("seek");
                            _session.Seek(sec);
                        }
                    };
                }

                BindGlassButtonEvents();
                if (mainCamera != null)
                {
                    Transform origin = mainCamera.transform.parent;
                    GameObject host = origin != null ? origin.gameObject : gameObject;
                    if (!host.TryGetComponent(out SpatialHandVisualController visuals))
                        visuals = host.AddComponent<SpatialHandVisualController>();
                    visuals.Configure(mainCamera, rayInteractor);
                }
                InitializeDepth3D();
                InitializeMatting();

                _session = new PlaybackSession(videoBackend);
                InitializeUpdates();
                _session.StateChanged += st =>
                {
                    // Defer serialization to Update's normal 2.5 s window, outside the HUD wake frame.
                    if (st == PlaybackState.LoadingSource) _activeSessionIdentityEpoch = _identityEpoch;
                    if (st == PlaybackState.Paused) SaveCurrentProgressInMemory();
                    NotifyDisplayPlaybackStateChanged(st);
                    _refreshPlaybackHud = true;
                };
                _session.BeforeSwitchHandover += OnBeforeSwitchHandover;
                _session.CommittedItemChanged += OnCommittedItemChanged;
                _session.SwitchStarted += OnSessionSwitchStarted;
                _session.FirstFrameReady += OnSessionFirstFrameReady;
                _session.GeometryCommitted += OnGeometryCommitted;
                _session.ClearAmbientRequested += OnClearAmbientRequested;
                _session.ErrorOccurred += OnSessionErrorOccurred;
                _session.RetryPrepareAttempted += (reqId, retryNum) =>
                {
                    if (_telemetry != null) _telemetry.Record(TelemetryStage.PrepareCalled, _session.CurrentSwitchSeq, reqId, -1.0, retryNum);
                };
                _session.PreloadNextRequested += nextItem =>
                {
                    _preloadCandidate = nextItem;
                    _lastVideoFrameTime = Time.unscaledTime;
                    _preloadAfter = _lastVideoFrameTime + .55f;
                };
                Application.lowMemory += OnLowMemory;

                _localSource = new LocalSampleMediaSource();
                _session.SetLocalFallbackSource(_localSource);

                // Recenter once HMD tracking pose settles so the floating screen starts right in front of your eyes
                SubscribeSystemRecenterEvent();
                StartCoroutine(RecenterAfterTrackingSettles());

                if (DouyinMediaSource.IsNativeBridgeAvailable)
                {
                    _douyinSource = new DouyinMediaSource(DouyinChannel.Recommend);
                    if (videoBackend != null)
                    {
                        videoBackend.CacheUriResolver = id => _douyinSource.ResolveCachedFileAsync(id);
                        videoBackend.CacheUriResolverWithCancel = (id, ct) => _douyinSource.ResolveCachedFileAsync(id, ct);
                        videoBackend.OnCancelForegroundCacheRequested = id => _douyinSource.CancelForegroundDownload(id);
                    }
                }
                InitializeLiveSystem();
                LoadPersistedResumeStore();

                // Round 3 Stage A1: Restore handoff from Quest 2D System Panel if present; otherwise boot normal default source
                PanelSpatialHandoffState panelHandoff;
                if (QuestPanelHandoffBridge.TryConsumeFromPanel(out panelHandoff))
                {
                    await ApplyPanelHandoffAsync(panelHandoff);
                    if (this == null || _session == null) return;
                }
                else if (_douyinSource != null)
                {
                    // LoadPageAsync bounds the first page. ResetPagination may also fail before it starts.
                    bool fallback;
                    try
                    {
                        bool ok = await _session.SetSourceAsync(_douyinSource, 10);
                        if (this == null || _session == null) return;
                        fallback = !ok && _session.State == PlaybackState.Error;
                    }
                    catch (Exception ex)
                    {
                        Debug.LogWarning("[Startup] Online source failed: " + ex.GetType().Name);
                        fallback = true;
                    }
                    if (fallback && this != null && _session != null && _session.ActiveSource == _douyinSource)
                    {
                        await _session.SetSourceAsync(_localSource);
                        if (this == null || _session == null) return;
                    }
                }
                else
                {
                    await _session.SetSourceAsync(_localSource);
                    if (this == null || _session == null) return;
                }

#if DEVELOPMENT_BUILD || UNITY_EDITOR
                var localPage = await _localSource.LoadPageAsync("", 10, CancellationToken.None);
                if (this == null) return;
                _demoSource = new DemoFeedMediaSource(localPage.Items);
#endif
                RefreshHudState();
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[Startup] Start failed: " + ex.GetType().Name);
                if (this != null && _session != null) RefreshHudState();
            }
        }

        private System.Collections.IEnumerator RecenterAfterTrackingSettles()
        {
            // Desktop preview has no tracked pose to wait for. Align before the first frame.
            if (_xrAdapter != null && !_xrAdapter.Capabilities.IsRealHeadset)
            {
                RecenterScreen();
                yield break;
            }
            XRHeadPoseTracker tracker = mainCamera != null ? mainCamera.GetComponent<XRHeadPoseTracker>() : null;
            float elapsed = 0f;
            while (elapsed < 1.2f && (tracker == null || !tracker.HasValidPose))
            {
                elapsed += Time.unscaledDeltaTime;
                yield return null;
            }
            yield return new WaitForSecondsRealtime(0.15f);
            // If launched on a desk, defer this one alignment until the headset is in use.
            _initialRecenterDue = true;
        }

        private void BindGlassButtonEvents()
        {
            BindPlayerBars();
            BindDanmaku();
            BindDisplaySettingsButtons();
            BindLiveButtons();
            if (btnRecommend != null) btnRecommend.Clicked += () => RequestDouyinChannel(DouyinChannel.Recommend, false);
            if (btnFollowing != null) btnFollowing.Clicked += () => RequestDouyinChannel(DouyinChannel.Following, false);
            if (btnLocal != null) btnLocal.Clicked += RequestLocalSource;
            if (errorActionPrimary != null) errorActionPrimary.Clicked += () => RunErrorAction(0, _primaryAction);
            if (errorActionSecondary != null) errorActionSecondary.Clicked += () => RunErrorAction(1, _secondaryAction);
            if (btnLogin != null) btnLogin.Clicked += () => { CloseTools(); ToggleQrLoginPanel(); };
            if (btnLike != null) btnLike.Clicked += OnLikeButtonClicked;
            if (btnComments != null) btnComments.Clicked += ToggleCommentDrawer;
            if (btnDanmaku != null) btnDanmaku.Clicked += OnDanmakuButtonClicked;
            if (btnEnvironment != null) btnEnvironment.Clicked += ToggleScenePickerModal;
            if (btnAmbilight != null) btnAmbilight.Clicked += CycleAmbilightMode;
            if (btnCurved != null) btnCurved.Clicked += ToggleCurvedScreen;
            if (btnPrev != null) btnPrev.Clicked += () => TriggerPreviousVideo();
            if (btnPlayPause != null) btnPlayPause.Clicked += () => { if (_session != null) _session.TogglePlayPause(); };
            if (btnNext != null) btnNext.Clicked += () => TriggerNextVideo();
            if (btnMute != null) btnMute.Clicked += ToggleMute;
            if (btnScaleDown != null) btnScaleDown.Clicked += () => { WakeHud(); if (screenController != null) screenController.AdjustUserScale(-0.14f); };
            if (btnScaleUp != null) btnScaleUp.Clicked += () => { WakeHud(); if (screenController != null) screenController.AdjustUserScale(0.14f); };
            if (btnRecenter != null) btnRecenter.Clicked += () => { WakeHud("recenter_btn"); RecenterScreen(); };
            if (btnMore != null) btnMore.Clicked += ToggleMoreMenu;
            if (btnMoreBack != null)
            {
                btnMoreBack.SetLabel(UiStrings.Back);
                btnMoreBack.Clicked += () => { WakeHud("more_back"); SetMoreMenuOpen(false); RefreshHudState(forceSync: true); };
            }
            if (btnReturnPanel != null) btnReturnPanel.Clicked += ReturnToSystemPanel;
            if (btnResetLayout != null) btnResetLayout.Clicked += () =>
            {
                WakeHud("reset_layout");
                SetMoreMenuOpen(false);
                if (screenController != null && mainCamera != null)
                {
                    screenController.ResetToDefaultLayout(mainCamera.transform);
                    if (environmentController != null)
                    {
                        environmentController.AlignEnvironmentsToViewer(mainCamera.transform, screenController.transform.forward);
                    }
                }
                RefreshHudState();
            };
        }

        private bool _refreshPlaybackHud;

        private void LateUpdate()
        {
            // Consume after Update has sampled headset presence and the latest tracked pose.
            if (_systemRecenter.Pending && TryConsumeSystemRecenter())
            {
                _remountPending = false;
                HandleSystemRecenter();
            }
            if (_remountPending && CanAutoRecenter && !_systemRecenter.Pending) RecenterAfterRemount();
            if (_initialRecenterDue && CanAutoRecenter && !_systemRecenter.Pending) RecenterScreen();
            if (_refreshPlaybackHud) RefreshHudState();
            if (dockPlaybackContent != null && _openTools == dockPlaybackContent && _session != null)
                UpdateChannelPanel();
            if (queuePanel != null && queuePanel.isActiveAndEnabled) UpdateBrowserScale(); else if (queuePanel != null) ResetBrowserPlacement();

            // Resolve after input, visibility fades and the toast timer, before URP queues the UI passes.
            bool hudVisible = hudVisibility == null || !hudVisibility.IsHidden;
            bool modalOpen = _openTools != null || IsModalOpen;
            if (environmentController != null)
            {
                float exposure = environmentController.TickExposure(_session?.State == PlaybackState.Playing,
                    hudVisible, modalOpen || _uiStack.Count > 0);
                ambientSampler?.SetEnvironmentExposure(exposure);
            }
            bool anyModalSurfaceOpen = modalOpen || (queuePanel != null && queuePanel.isActiveAndEnabled) || _uiStack.Count > 0;
            bool overlayVisible = anyModalSurfaceOpen || (screenController != null && screenController.IsSubtleLoadingVisible)
                || (toastBannerRoot != null && toastBannerRoot.activeSelf)
                || (errorBannerRoot != null && errorBannerRoot.activeSelf);
            bool hudLayerVisible = hudVisible || overlayVisible || (playbackToast != null && playbackToast.IsVisible);
            PhotonFrostedGlassFeature.IsHudLayerVisible = hudLayerVisible;
            PhotonFrostedGlassFeature.IsModalLayerVisible = anyModalSurfaceOpen;
            PhotonFrostedGlassFeature.IsPointerOnlyVisible = !hudLayerVisible && rayInteractor != null &&
                rayInteractor.IsUsingBareHandPointer && rayInteractor.HasVisiblePointerVisuals;
            if (hudVisibility != null) hudVisibility.UpdateGlassCaptureGlobal(overlayVisible);

            bool ready = _refreshRateController != null && _refreshRateController.IsSessionReady && _prevUserPresent;
            if (ready && !_displayWasReady)
            {
                _appliedFfr = -1f;
                _performanceLevels.ResetSession();
            }
            _displayWasReady = ready;
            ApplyFfrLevel();
            _performanceLevels.Tick(_refreshRateController, ready,
                environmentController != null && environmentController.CurrentScene != SpatialSceneId.PassthroughMR);
        }

        private MediaItem _preloadCandidate;
        private float _preloadAfter;
        private bool _preloadingOnline;
        private float _lastVideoFrameTime;

        private void OnLowMemory()
        {
            CancelPreload();
            videoBackend?.TrimIdleVideoTexturePools();
            DiscoveryImage.ClearCache();
        }

        private void CancelPreload()
        {
            _preloadCandidate = null;
            if (videoBackend != null) videoBackend.CancelLocalPreload();
            if (_preloadingOnline) _douyinSource?.CancelVideoPreload();
            _preloadingOnline = false;
        }

        private void TickPreload()
        {
            if (videoBackend == null || _session == null) return;
            float now = Time.unscaledTime;
            if (videoBackend.HasNewFrameSinceLastConsume) _lastVideoFrameTime = now;
            if (_preloadCandidate == null && !_preloadingOnline) return;
            if (_session.State != PlaybackState.Playing || !videoBackend.IsPlaying || now - _lastVideoFrameTime > .4f)
            {
                if (_preloadingOnline) CancelPreload();
                // The first render callback can precede decoder clock startup. Wait for
                // fresh, advancing frames instead of permanently losing this candidate.
                _preloadAfter = now + .55f;
                return;
            }
            if (_preloadCandidate == null || now < _preloadAfter || screenController != null && screenController.IsTransitionActive) return;
            var next = _preloadCandidate;
            _preloadCandidate = null;
            if (_session.PeekItemAt(_session.CurrentIndex + 1) != next) return;
            if (_session.ActiveSource == _localSource) videoBackend.PreloadLocal(next);
            else if (_douyinSource != null && _session.ActiveSource == _douyinSource)
            {
                _preloadingOnline = true;
                _douyinSource.PrefetchVideo(next.Id);
            }
        }

        private void Update()
        {
            if (_session != null)
            {
                var st = _session.State;
                DiscoveryImage.DeferDownloads = st == PlaybackState.LoadingSource || st == PlaybackState.Preparing || st == PlaybackState.Prepared;
            }
            TickPreload();
            TickHistory();
            PollHeadsetPresence();
            PollKeyboardInput();
            PollXRControllerInput();
            TickDepth3D();
            TickMatting();
            UpdateHudAutoHide();
            UpdateToastTimer();
            FlushDirtyResumeStoreIfNeeded(force: false);

            // Q2.2: Deduplicate Ambilight sampling per (attemptId, videoFrameIndex) so first frame is never sampled twice!
            if (videoBackend != null && videoBackend.CanSampleTexture)
            {
                if (videoBackend.ConsumeNewFrameFlag())
                {
                    long att = videoBackend.LastAttemptRequestId;
                    long fIdx = videoBackend.LastRenderedFrameIndex;
                    if (videoBackend.HasRenderedFrameForCurrentVideo && _currentDisplayRequestId > 0)
                    {
                        NotifyDisplayNewVideoFrame(_currentDisplayRequestId, fIdx);
                    }
                    if (ambientSampler != null && (att != _lastSampledAttemptId || fIdx != _lastSampledFrameIndex))
                    {
                        _lastSampledAttemptId = att;
                        _lastSampledFrameIndex = fIdx;
                        ambientSampler.SampleFrame(videoBackend.OutputTexture);
                    }
                }
            }
            TickDisplaySystems();

            // PiliPlus-VR on-demand HUD refresh: skip invisible SeekBar & distance-scale updates while HUD is hidden!
            bool hudIsHidden = hudVisibility != null && hudVisibility.IsHidden;
            if (!hudIsHidden)
            {
                if (!IsPlayingLive && seekBar != null && seekBar.gameObject.activeSelf && videoBackend != null)
                {
                    seekBar.UpdateProgress(videoBackend.CurrentTimeSeconds, videoBackend.DurationSeconds);
                }
                _hudDistCheckTimer += Time.unscaledDeltaTime;
                if (_hudDistCheckTimer >= 0.20f)
                {
                    _hudDistCheckTimer = 0f;
                    if (screenController != null && mainCamera != null)
                    {
                        screenController.UpdateHudDistanceScale(mainCamera.transform);
                    }
                }
            }

            if (IsPlayingLive)
            {
                TickLivePlayback();
                if (danmakuPanel != null && danmakuPanel.isActiveAndEnabled) UpdateDanmakuPanel();
            }
            else if (danmakuLayer != null && videoBackend != null && _session != null)
            {
                TickDanmaku();
            }
        }

        private void HandlePanelBack()
        {
            if (_lastBackFrame == Time.frameCount) return;
            _lastBackFrame = Time.frameCount;
            _uiStack.Back();
        }

        private void SyncPanelFocus()
        {
            var top = _uiStack.Top;
            bool focused = top != null;
            if (_inputResolver.IsModalOrCommentsFocused && !focused)
                _inputResolver.RequireInputReleaseBeforeResume();
            _inputResolver.IsModalOrCommentsFocused = focused;
            if (rayInteractor != null)
            {
                Transform root = null;
                if (top?.Id == UpdatePanelId) root = updateModal.ModalRootTransform;
                else if (top?.Id == LoginPanelId) root = qrLoginController.ModalRootTransform;
                else if (top?.Id == CommentPanelId) root = commentDrawer.DrawerRootTransform;
                else if (top?.Id == ScenePanelId) root = scenePickerModal.ModalRootTransform;
                rayInteractor.ForceCancelActiveInteraction();
                rayInteractor.SetExclusiveModalRoot(root, root != null && top.DismissOnOutsideClick ? (Action)top.Close : null);
            }
            if (!_loginReloadPending) _session?.SetModalPaused(_uiStack.AnyPausesPlayback);
        }

#if DEVELOPMENT_BUILD || UNITY_EDITOR
        private void UpdatePrototypeNotice(string message)
        {
            Debug.Log("[PhotonUpdateProto] " + message);
            ShowToast(message);
        }

        private void RunUpdatePrototype()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (_updatePrototypeCallback != null) { UpdatePrototypeNotice("正在等待安装结果"); return; }
            try
            {
                using (var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                using (var activity = player.GetStatic<AndroidJavaObject>("currentActivity"))
                using (var bridge = new AndroidJavaClass(UpdateBridgeClass))
                {
                    string path = bridge.CallStatic<string>("prototypePath", activity);
                    _updatePrototypeCallback = new InspectProxy(this, path);
                    UpdatePrototypeNotice("开始预检 prototype-update.apk");
                    bridge.CallStatic("inspectArchiveAsync", activity, path, _updatePrototypeCallback);
                }
            }
            catch (Exception ex) { PrototypeError(ex); }
#else
            UpdatePrototypeNotice("安装原型仅支持 Android 开发版");
#endif
        }

#if UNITY_ANDROID && !UNITY_EDITOR
        private AndroidJavaProxy _updatePrototypeCallback;

        [Serializable]
        private sealed class ArchiveResult
        {
            public bool ok = false;
            public string signingCertSha256 = "", errorKind = "", error = "";
            public long versionCode = 0;
        }

        private sealed class InspectProxy : AndroidJavaProxy
        {
            private readonly MinimalPlayerController _owner;
            private readonly string _path;
            private readonly UnityMainThreadDispatcher _dispatcher = UnityMainThreadDispatcher.Instance;
            public InspectProxy(MinimalPlayerController owner, string path) : base(UpdateBridgeClass + "$InspectCallback")
            { _owner = owner; _path = path; }
            [UnityEngine.Scripting.Preserve]
            public void onResult(string json)
            {
                _dispatcher.Enqueue(() => { if (_owner != null) _owner.OnArchiveChecked(_path, json); });
            }
        }

        private sealed class InstallProxy : AndroidJavaProxy
        {
            private readonly MinimalPlayerController _owner;
            private readonly UnityMainThreadDispatcher _dispatcher = UnityMainThreadDispatcher.Instance;
            public InstallProxy(MinimalPlayerController owner) : base(UpdateBridgeClass + "$InstallCallback") { _owner = owner; }
            [UnityEngine.Scripting.Preserve]
            public void onStatus(string state, int status, string message)
            {
                string result = state + " status=" + status + " " + message;
                Debug.Log("[PhotonUpdateProto] " + result);
                _dispatcher.Enqueue(() => {
                    if (_owner == null) return;
                    if (state != "pending") _owner._updatePrototypeCallback = null;
                    _owner.ShowToast(result);
                });
            }
        }

        private void PrototypeError(Exception ex)
        {
            _updatePrototypeCallback = null;
            UpdatePrototypeNotice("原型调用失败 " + ex.GetType().Name);
        }

        private void OnArchiveChecked(string path, string json)
        {
            _updatePrototypeCallback = null;
            try
            {
                var archive = JsonUtility.FromJson<ArchiveResult>(json);
                if (!archive.ok) { UpdatePrototypeNotice(archive.errorKind + " " + archive.error); return; }
                UpdatePrototypeNotice("预检通过 versionCode=" + archive.versionCode);
                using (var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                using (var activity = player.GetStatic<AndroidJavaObject>("currentActivity"))
                using (var bridge = new AndroidJavaClass(UpdateBridgeClass))
                {
                    if (!bridge.CallStatic<bool>("canRequestInstalls", activity))
                    {
                        bool opened = bridge.CallStatic<bool>("openUnknownSourcesSettings", activity);
                        UpdatePrototypeNotice(opened ? "settings 请授权后返回并再次按 F10" : "blocked 系统未提供安装授权页");
                        return;
                    }
                    _updatePrototypeCallback = new InstallProxy(this);
                    UpdatePrototypeNotice("提交 PackageInstaller.Session");
                    bridge.CallStatic("install", activity, path, archive.signingCertSha256, _updatePrototypeCallback);
                }
            }
            catch (Exception ex) { PrototypeError(ex); }
        }
#endif
#endif

        private void PollKeyboardInput()
        {
            if (Input.GetKeyDown(KeyCode.Escape)) { HandlePanelBack(); return; }
            if (UpdateOpen) return;
            if (queuePanel != null && queuePanel.isActiveAndEnabled)
            {
                if (Input.GetKeyDown(KeyCode.DownArrow)) queuePanel.Turn(1);
                else if (Input.GetKeyDown(KeyCode.UpArrow)) queuePanel.Turn(-1);
                return;
            }
            if (danmakuPanel != null && danmakuPanel.Editing) return;
            bool loginModalOpen = qrLoginController != null && qrLoginController.IsOpen;
            bool commentOpen = commentDrawer != null && commentDrawer.IsOpen;
            bool pickerOpen = scenePickerModal != null && scenePickerModal.IsOpen;
            if (Input.GetKeyDown(KeyCode.L))
            {
                ToggleQrLoginPanel();
                return;
            }
            if (Input.GetKeyDown(KeyCode.K))
            {
                ToggleCommentDrawer();
                return;
            }
            if (Input.GetKeyDown(KeyCode.E))
            {
                ToggleScenePickerModal();
                return;
            }
            if (loginModalOpen)
            {
                if (Input.GetKeyDown(KeyCode.R)) qrLoginController.RecenterModal();
                return;
            }
            if (pickerOpen)
            {
                if (Input.GetKeyDown(KeyCode.R)) scenePickerModal.RecenterPanel();
                return;
            }
            if (commentOpen)
            {
                if (Input.GetKeyDown(KeyCode.R)) commentDrawer.RecenterPanel();
                else if (Input.GetKeyDown(KeyCode.DownArrow)) commentDrawer.Scroll(2);
                else if (Input.GetKeyDown(KeyCode.UpArrow)) commentDrawer.Scroll(-2);
                return;
            }

            if (Input.GetKeyDown(KeyCode.DownArrow) || Input.GetKeyDown(KeyCode.S))
            {
                TriggerNextVideo();
            }
            else if (Input.GetKeyDown(KeyCode.UpArrow) || Input.GetKeyDown(KeyCode.W))
            {
                TriggerPreviousVideo();
            }
            else if (Input.GetKeyDown(KeyCode.Space))
            {
                _session.TogglePlayPause();
            }
            else if (Input.GetKeyDown(KeyCode.M)) ToggleEnvironment();
            else if (Input.GetKeyDown(KeyCode.G)) CycleAmbilightMode();
#if DEVELOPMENT_BUILD || UNITY_EDITOR
            else if (Input.GetKeyDown(KeyCode.Alpha1)) SetAmbilightMode(AmbientGlowMode.Off);
            else if (Input.GetKeyDown(KeyCode.Alpha2)) SetAmbilightMode(AmbientGlowMode.Soft);
            else if (Input.GetKeyDown(KeyCode.Alpha3)) SetAmbilightMode(AmbientGlowMode.Standard);
            else if (Input.GetKeyDown(KeyCode.Alpha4)) SetFeatherWidthDiagnostic(0.0f);
            else if (Input.GetKeyDown(KeyCode.Alpha5)) SetFeatherWidthDiagnostic(0.008f);
            else if (Input.GetKeyDown(KeyCode.Alpha6)) SetFeatherWidthDiagnostic(0.016f);
            else if (Input.GetKeyDown(KeyCode.Alpha7)) SetFeatherWidthDiagnostic(0.024f);
            else if (Input.GetKeyDown(KeyCode.Alpha8) && environmentController != null) environmentController.SelectUserScene(SpatialSceneId.WarmLounge);
            else if (Input.GetKeyDown(KeyCode.Alpha9) && environmentController != null) environmentController.SelectUserScene(SpatialSceneId.DuskLake);
            else if (Input.GetKeyDown(KeyCode.Alpha0) && environmentController != null) environmentController.SelectUserScene(SpatialSceneId.MoonlitClouds);
            else if (Input.GetKeyDown(KeyCode.J) && environmentController != null) environmentController.CycleDarkEdgeCalibrationOverride();
            else if (Input.GetKeyDown(KeyCode.X)) CycleFoveationDiagnostic();
            else if (Input.GetKeyDown(KeyCode.Z)) CycleGlassDebugMode();
            else if (Input.GetKeyDown(KeyCode.F9)) ToggleVisualDiagnosticPanel();
            else if (Input.GetKeyDown(KeyCode.F10)) RunUpdatePrototype();
            else if (Input.GetKeyDown(KeyCode.Q)) DumpQ0TelemetrySummary();
            else if (Input.GetKeyDown(KeyCode.F)) ToggleFlipYDiagnostic();
#endif
            else if (Input.GetKeyDown(KeyCode.V)) ToggleCurvedScreen();
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            else if (PollDepth3DKeyboardInput()) { }
#endif
#if UNITY_EDITOR
            else if (Input.GetKeyDown(KeyCode.F12)) ToggleMatting();
#endif
            else if (Input.GetKeyDown(KeyCode.O)) ToggleMoreMenu();
            else if (Input.GetKeyDown(KeyCode.Y)) OnDanmakuButtonClicked();
            else if (Input.GetKeyDown(KeyCode.I)) OpenDanmaku();
            else if (Input.GetKeyDown(KeyCode.H)) WakeHud("key_h");
            else if (Input.GetKeyDown(KeyCode.U)) RequestDouyinChannel(DouyinChannel.Following, false);
            else if (Input.GetKeyDown(KeyCode.T)) RequestDouyinChannel(DouyinChannel.Recommend, false);
            else if (Input.GetKeyDown(KeyCode.R)) RecenterScreen();
            else if (Input.GetKeyDown(KeyCode.Equals) || Input.GetKeyDown(KeyCode.KeypadPlus))
            {
                if (screenController != null)
                {
                    screenController.AdjustUserScale(0.15f);
                    LogDev("[PhotonR3] DevScale=" + screenController.UserScaleMultiplier.ToString("F2") + " totalMeshes=" + SpatialCurvedMeshGenerator.TotalMeshesCreatedCount);
                }
            }
            else if (Input.GetKeyDown(KeyCode.Minus) || Input.GetKeyDown(KeyCode.KeypadMinus))
            {
                if (screenController != null)
                {
                    screenController.AdjustUserScale(-0.15f);
                    LogDev("[PhotonR3] DevScale=" + screenController.UserScaleMultiplier.ToString("F2") + " totalMeshes=" + SpatialCurvedMeshGenerator.TotalMeshesCreatedCount);
                }
            }
            else if (Input.GetKeyDown(KeyCode.P)) ReturnToSystemPanel();
            else if (Input.GetKeyDown(KeyCode.N) && screenController != null)
            {
                screenController.ReducedMotion = !screenController.ReducedMotion;
                SpatialGlassButton.ReducedMotion = screenController.ReducedMotion;
                if (tabIndicator != null) tabIndicator.ReducedMotion = screenController.ReducedMotion;
                PlayerPrefs.SetInt(PrefKeyReducedMotion, screenController.ReducedMotion ? 1 : 0);
                PlayerPrefs.Save();
                LogDev("[PhotonR3] ReducedMotion=" + screenController.ReducedMotion);
            }
            else if (Input.GetKeyDown(KeyCode.C)) CycleSource();
#if DEVELOPMENT_BUILD || UNITY_EDITOR
            else if (Input.GetKeyDown(KeyCode.B))
            {
                _resumePersistenceEnabled = !_resumePersistenceEnabled;
                PlayerPrefs.SetInt(PrefKeyResumeEnabled, _resumePersistenceEnabled ? 1 : 0);
                if (!_resumePersistenceEnabled && _resumeStore != null)
                {
                    _resumeStore.ClearAll();
                    PlayerPrefs.DeleteKey(GetResumePrefKey());
                    _catalog.videos.Clear();
                    _catalogDirty=true;
                    SaveCatalog();
                }
                PlayerPrefs.Save();
                ShowToast(_resumePersistenceEnabled ? "已开启断点续播" : "已关闭并清空断点续播");
            }
            else if (Input.GetKeyDown(KeyCode.D) && _demoSource != null)
            {
                var nextSource = _session.ActiveSource == _localSource ? (IMediaSource)_demoSource : _localSource;
                var _ = _session.SetSourceAsync(nextSource);
            }
#endif
        }

        private float _nextStickSeek;

        private static InputDevice ReadController(XRNode node, List<InputDevice> devices, out Vector2 stick)
        {
            IReadOnlyList<InputDevice> cached = XRInputDeviceCache.GetDevices(node);
            stick = Vector2.zero;
            for (int i = 0; i < cached.Count; i++)
            {
                InputDevice device = cached[i];
                if (!SpatialRayInteractor.IsTrackedController(device)) continue;
                device.TryGetFeatureValue(CommonUsages.primary2DAxis, out stick);
                return device;
            }
            return default;
        }

        private static Vector2 MergeSticks(Vector2 right, Vector2 left, bool preferLeft)
        {
            Vector2 preferred = preferLeft ? left : right;
            Vector2 other = preferLeft ? right : left;
            if (preferred.sqrMagnitude > .04f) return preferred;
            return other.sqrMagnitude > .04f ? other : Vector2.zero;
        }

        private static int StickSeekStep(Vector2 stick, float now, float nextAllowed)
        {
            float horizontal = Mathf.Abs(stick.x);
            if (now < nextAllowed || horizontal <= .62f || horizontal <= Mathf.Abs(stick.y) * 1.5f) return 0;
            return stick.x > 0f ? 5 : -5;
        }

        private void HandlePlaybackStick(Vector2 stick)
        {
            if (rayInteractor != null && rayInteractor.IsInteracting) return;
            if (InPanorama)
            {
                if (stick != Vector2.zero)
                {
                    panorama.Rotate(stick * (32f * Time.unscaledDeltaTime));
                }
                return;
            }
            if (Mathf.Abs(stick.x) > Mathf.Abs(stick.y))
            {
                int step = StickSeekStep(stick, Time.unscaledTime, _nextStickSeek);
                if (step == 0 || _session?.CommittedItem == null || IsPlayingLive || videoBackend == null ||
                    _session.CommittedItem.Capabilities?.SupportsSeek == false ||
                    (_session.State != PlaybackState.Playing && _session.State != PlaybackState.Paused)) return;
                double duration = videoBackend.DurationSeconds;
                if (!(duration > 0)) return;
                double target = Math.Max(0, Math.Min(duration, videoBackend.CurrentTimeSeconds + step));
                _nextStickSeek = Time.unscaledTime + .35f;
                depth3DController?.InvalidateDepth("stick_seek");
                mattingController?.InvalidateMatte("seek");
                _session.Seek(target);
                ShowToast(UiFormat.Duration(target) + " / " + UiFormat.Duration(duration), FeedbackPriority.Info, .8f);
                return;
            }
            InputSwipeCommand cmd = _inputResolver.EvaluateVerticalStick(stick.y);
            if (cmd == InputSwipeCommand.NextVideo) TriggerNextVideo();
            else if (cmd == InputSwipeCommand.PreviousVideo) TriggerPreviousVideo();
        }

        private void PollXRControllerInput()
        {
            if (_commentScrollCooldown > 0f) _commentScrollCooldown -= Time.unscaledDeltaTime;

            bool loginModalOpen = qrLoginController != null && qrLoginController.IsOpen;
            bool commentOpen = commentDrawer != null && commentDrawer.IsOpen;
            bool pickerOpen = scenePickerModal != null && scenePickerModal.IsOpen;
            bool browsing = queuePanel != null && queuePanel.isActiveAndEnabled;
            bool anyModalOpen = _uiStack.Count > 0;

            InputDevice right = ReadController(XRNode.RightHand, _rightHandDevices, out Vector2 rightStick);
            InputDevice left = ReadController(XRNode.LeftHand, _leftHandDevices, out Vector2 leftStick);
            Vector2 activeStick = MergeSticks(rightStick, leftStick, rayInteractor != null && rayInteractor.PointerHand == XRNode.LeftHand);
            bool primary = false, secondary = false;
            if (right.isValid)
            {
                right.TryGetFeatureValue(CommonUsages.primaryButton, out primary);
                right.TryGetFeatureValue(CommonUsages.secondaryButton, out secondary);
            }
            bool primaryPressed = primary && !_prevRightPrimary;
            bool secondaryPressed = secondary && !_prevRightSecondary;
            _prevRightPrimary = primary;
            _prevRightSecondary = secondary;

            if (secondaryPressed) HandlePanelBack();
            else if ((browsing || commentOpen) && !loginModalOpen && !UpdateOpen)
            {
                if (Mathf.Abs(activeStick.y) > UiInput.StickThreshold && _commentScrollCooldown <= 0f &&
                    (rayInteractor == null || !rayInteractor.IsInteracting))
                {
                    int direction = activeStick.y < 0 ? 1 : -1;
                    if (browsing) queuePanel.Turn(direction);
                    else commentDrawer.Scroll(direction * 2);
                    _commentScrollCooldown = UiInput.StickRepeat;
                }
            }
            else if (!anyModalOpen && _openTools == null && !_inputResolver.IsWaitingForReleaseAfterModal)
            {
                HandlePlaybackStick(activeStick);
                if (primaryPressed) ToggleEnvironment();
            }

            if (!left.isValid)
            {
                _prevLeftPrimary = _prevLeftSecondary = _leftStickHoldTriggered = false;
            }
            else
            {
                bool xBtn = false;
                bool yBtn = false;
                left.TryGetFeatureValue(CommonUsages.primaryButton, out xBtn);
                left.TryGetFeatureValue(CommonUsages.secondaryButton, out yBtn);

                bool xPressed = xBtn && !_prevLeftPrimary;
                bool yPressed = yBtn && !_prevLeftSecondary;
                _prevLeftPrimary = xBtn;
                _prevLeftSecondary = yBtn;

                // X always toggles Login modal (closes comments mutually exclusively)
                if (xPressed)
                {
                    ToggleQrLoginPanel();
                }
                else if (!anyModalOpen && !_inputResolver.IsWaitingForReleaseAfterModal && yPressed)
                {
                    WakeHud();
                    CycleSource();
                }

                // R3 + P2 No-Aim Recenter: press Left Thumbstick Click -> prioritizes open Comment/Login card without moving video!
                bool leftStickClick = false;
                left.TryGetFeatureValue(CommonUsages.primary2DAxisClick, out leftStickClick);
                if (leftStickClick)
                {
                    if (!_leftStickHoldTriggered)
                    {
                        _leftStickHoldTriggered = true;
                        if (UpdateOpen) updateModal.Show(mainCamera, _updates.Snapshot);
                        else if (loginModalOpen) qrLoginController.RecenterModal();
                        else if (pickerOpen) scenePickerModal.RecenterPanel();
                        else if (commentOpen) commentDrawer.RecenterPanel();
                        else { WakeHud("left_stick_recenter"); RecenterScreen(); }
                    }
                }
                else
                {
                    _leftStickHoldTriggered = false;
                }
            }

            // After modal/comment closes, wait for trigger/grip release AND stick neutral before re-arming background controls
            if (_inputResolver.IsWaitingForReleaseAfterModal)
            {
                bool anyTrig = rayInteractor != null && rayInteractor.IsAnyTriggerHeld;
                bool anyGrip = rayInteractor != null && rayInteractor.IsAnyGripHeld;
                _inputResolver.UpdatePostModalRelease(anyTrig, anyGrip, rightStick.magnitude, leftStick.magnitude);
            }
        }

        private void PollHeadsetPresence()
        {
            if (_session == null || _xrAdapter == null || !_xrAdapter.Capabilities.IsRealHeadset) return;

            IReadOnlyList<InputDevice> headDevices = XRInputDeviceCache.GetDevices(XRNode.Head);
            if (headDevices.Count > 0 && headDevices[0].TryGetFeatureValue(CommonUsages.userPresence, out bool present))
            {
                if (present != _prevUserPresent)
                {
                    _prevUserPresent = present;
                    if (!present) _systemRecenter.Reset();
                    _session.SetHeadsetMounted(present);
                    NotifyDisplayHeadsetMounted(present);
                    if (!present && qrLoginController != null && qrLoginController.IsOpen)
                    {
                        qrLoginController.OnFocusLostOrUnmounted();
                    }
                    // Mount and focus callbacks can arrive in either order.
                    _remountPending = present;
                }
            }
        }

        private void RecenterAfterRemount()
        {
            _remountPending = false;
            if (qrLoginController != null && qrLoginController.IsOpen)
            {
                qrLoginController.OnHeadsetRemounted();
            }
            else if (commentDrawer != null && commentDrawer.IsOpen)
            {
                commentDrawer.RecenterPanel();
            }
            else if (screenController != null && mainCamera != null)
            {
                // If app launched while headset was resting on desk and screen is now outside FOV (>60 deg), bring it gently in front of eyes once!
                Vector3 toScreen = screenController.transform.position - mainCamera.transform.position;
                if (toScreen.sqrMagnitude < 0.01f || Vector3.Angle(mainCamera.transform.forward, toScreen) > 60f)
                {
                    RecenterScreen();
                }
            }
        }

        private void OnApplicationFocus(bool hasFocus)
        {
            _focusLost = !hasFocus;
            if (_focusLost) _systemRecenter.Reset();
            if (hasFocus)
            {
                XRInputDeviceCache.Invalidate();
                ResumeUpdateAuthorization();
            }
            if (!hasFocus)
            {
                CancelPreload();
                SaveCurrentProgress();
                if (qrLoginController != null && qrLoginController.IsOpen) qrLoginController.OnFocusLostOrUnmounted();
            }
            if (_session != null) _session.SetAppFocus(hasFocus);
            if (environmentController != null) environmentController.OnAppLifecycleChanged(hasFocus);
            NotifyDisplayAppFocusChanged(hasFocus);
            if (!hasFocus) _displayWasReady = false;
        }

        private async void OnApplicationPause(bool pauseStatus)
        {
            _appPaused = pauseStatus;
            if (_appPaused) _systemRecenter.Reset();
            try
            {
                if (pauseStatus)
                {
                    CancelPreload();
                    StopLiveChatSession(clearRoomFilter: false);
                    SaveCurrentProgress();
                }
                if (_session != null) _session.SetAppFocus(!pauseStatus);
                if (environmentController != null) environmentController.OnAppLifecycleChanged(!pauseStatus);
                NotifyDisplayAppPauseChanged(pauseStatus);
                if (pauseStatus) _displayWasReady = false;
                else XRInputDeviceCache.Invalidate();
                if (!pauseStatus && _session != null)
                {
                    PanelSpatialHandoffState panelHandoff;
                    if (QuestPanelHandoffBridge.TryConsumeFromPanel(out panelHandoff))
                    {
                        await ApplyPanelHandoffAsync(panelHandoff);
                    }
                    else if (IsPlayingLive)
                    {
                        StartLiveChatForItem(_session.CommittedItem);
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[Lifecycle] OnApplicationPause failed: " + ex.GetType().Name);
            }
        }

        private async System.Threading.Tasks.Task ApplyPanelHandoffAsync(PanelSpatialHandoffState handoff)
        {
            if (handoff == null || _session == null) return;
            _session.SetMuted(handoff.muted);
            _pendingHandoffSeekSec = handoff.positionMs > 400 ? handoff.positionMs / 1000.0 : -1.0;
            _pendingHandoffMediaId = handoff.mediaId ?? "";

            string ch = string.IsNullOrEmpty(handoff.channel) ? "recommend" : handoff.channel.ToLowerInvariant();
            bool wantLocal = ch == "local" || _douyinSource == null;
            if (!wantLocal)
            {
                DouyinChannel dch = ch == "following" ? DouyinChannel.Following : DouyinChannel.Recommend;
                _douyinSource.SetChannel(dch);
                bool ok = await _session.SetSourceWithInitialSelectionAsync(
                    _douyinSource, 10, handoff.mediaId, handoff.queueIndex, handoff.manualPaused);
                if (!ok)
                {
                    await _session.SetSourceWithInitialSelectionAsync(
                        _localSource, 10, handoff.mediaId, handoff.queueIndex, handoff.manualPaused);
                }
            }
            else
            {
                await _session.SetSourceWithInitialSelectionAsync(
                    _localSource, 10, handoff.mediaId, handoff.queueIndex, handoff.manualPaused);
            }
            LogDev("[PhotonR3] SpatialAppliedHandoff ch=" + ch + " idx=" + handoff.queueIndex + " posMs=" + handoff.positionMs + " muted=" + handoff.muted + " paused=" + handoff.manualPaused);
            RefreshHudState();
        }

        private void ReturnToSystemPanel()
        {
            if (!QuestPanelHandoffBridge.IsAvailable)
            {
                ShowToast("仅 Quest 系统窗口模式支持返回");
                return;
            }
            SetMoreMenuOpen(false);
            SaveCurrentProgress();

            string ch = "local";
            if (_session != null && _douyinSource != null && _session.ActiveSource == _douyinSource)
            {
                ch = _douyinSource.Channel == DouyinChannel.Following ? "following" : "recommend";
            }
            string mediaId = (_session != null && _session.CommittedItem != null) ? _session.CommittedItem.Id : "";
            int idx = _session != null ? Mathf.Max(0, _session.CurrentIndex) : 0;
            double posSec = videoBackend != null ? videoBackend.CurrentTimeSeconds : 0.0;
            bool muted = _session != null && _session.IsMuted;
            bool manualPaused = _session != null && !_session.UserIntendedPlay;

            // Stop audio/decoder and restore system boundary BEFORE returning to 2D panel!
            if (videoBackend != null) videoBackend.StopAudioImmediately();
            if (_session != null) _session.SetModalPaused(true);
            if (environmentController != null) environmentController.OnAppLifecycleChanged(false);
            NotifyDisplayAppPauseChanged(true);

            QuestPanelHandoffBridge.SaveAndReturnToSystemPanel(ch, mediaId, idx, posSec, muted, manualPaused);
        }

        [SerializeField] private SpatialCenterPlaybackToast playbackToast;
        public void WirePlaybackToast(SpatialCenterPlaybackToast toast) => playbackToast = toast;

        private void OnVideoTap()
        {
            if (hudVisibility != null && (hudVisibility.IsHiddenOrFadingOut || hudVisibility.IsSwallowingWakeTrigger)) return;
            if (_session == null || IsModalOpen || _openTools != null || screenController == null || !screenController.CanAcceptVideoSwipe) return;
            PlaybackState state = _session.State;
            bool pausing = state == PlaybackState.Playing;
            if (!pausing && state != PlaybackState.Paused && state != PlaybackState.Prepared && state != PlaybackState.FirstFrameSubmitted) return;
            _session.TogglePlayPause();
            if (_session.State != (pausing ? PlaybackState.Paused : PlaybackState.Playing)) return;
            if (pausing) WakeHud("video_tap_pause");
            rayInteractor?.PulseVideoTap();
            if (playbackToast != null)
            {
                screenController.GetCurrentSizeMeters(out _, out float height);
                playbackToast.Show(pausing, height);
            }
        }

        private void OnVideoSwipe(int direction)
        {
            if (direction > 0) TriggerNextVideo();
            else TriggerPreviousVideo();
        }

        private bool TriggerNextVideo()
        {
            if (_session == null) return false;
            long approxSeq = _session.CurrentSwitchSeq + 1;
            if (_telemetry != null) _telemetry.Record(TelemetryStage.InputAccepted, approxSeq);
            if (screenController != null)
            {
                screenController.TriggerImmediateDirectionKick(+1);
                if (_telemetry != null) _telemetry.Record(TelemetryStage.FeedbackVisible, approxSeq);
            }
            // Q1.4: Do NOT eagerly capture snapshot or freeze Ambilight here — OnBeforeSwitchHandover runs
            // ONLY if a concrete next item is actually ready to hand over (never on page-tail wait!).
            return _session.Next();
        }

        private bool TriggerPreviousVideo()
        {
            if (_session == null) return false;
            long approxSeq = _session.CurrentSwitchSeq + 1;
            if (_telemetry != null) _telemetry.Record(TelemetryStage.InputAccepted, approxSeq);
            if (screenController != null)
            {
                screenController.TriggerImmediateDirectionKick(-1);
                if (_telemetry != null) _telemetry.Record(TelemetryStage.FeedbackVisible, approxSeq);
            }
            return _session.Previous();
        }

        private void OnBeforeSwitchHandover(MediaItem targetItem, int direction)
        {
            // Q1.4: Single authoritative pre-switch handover hook (covers normal swipe, local, and channel switch!).
            _preloadCandidate = null;
            _preloadingOnline = false;
            SaveCurrentProgressInMemory();
            if (targetItem == null || !targetItem.IsLive)
            {
                StopLiveChatSession(clearRoomFilter: true);
                if (_douyinSource != null)
                {
                    _douyinSource.SetActiveStreamId(targetItem != null ? targetItem.Id : "");
                }
            }
            else
            {
                if (_douyinSource != null)
                {
                    _douyinSource.SetActiveStreamId("");
                }
                _liveSource?.SetActiveLiveRoomId(targetItem.LiveRoomId ?? "");
            }
            NotifyDisplayBeforeSwitchHandover();
            PrepareSwitchSnapshot(direction);
        }

        private void PrepareSwitchSnapshot(int direction)
        {
            if (screenController != null && videoBackend != null)
            {
                screenController.CaptureOutgoingGpuSnapshot(
                    videoBackend.OutputTexture,
                    videoBackend.HasRenderedFrameForCurrentVideo,
                    direction);
            }
            if (ambientSampler != null)
            {
                ambientSampler.SetFrozenForTransition(true);
            }
        }

        private void OnSessionSwitchStarted(MediaItem pendingItem, long reqId)
        {
            if (danmakuPanel != null && danmakuPanel.isActiveAndEnabled) CloseTools();
            _postLoginFeedFailed = false;
            ClearToast();
            RestoreFormat(pendingItem);
            bool pendingLive = pendingItem != null && pendingItem.IsLive;
            if (pendingLive)
            {
                if (_session.CommittedItem == null) _activeSessionIdentityEpoch = _identityEpoch;
                StopLiveChatSession(clearRoomFilter: false);
            }
            else
            {
                ResetTimeline();
            }
            mattingController?.InvalidateMatte("switch");
            _r2SwitchStartCount++;
            NotifyDisplaySwitchStarted(reqId, pendingLive);
            if (pendingItem != null && (pendingItem.IsPanorama || pendingItem.ResolvedStereo != VideoStereoLayout.Mono))
                videoCompositionController?.SetProjectionContext(pendingItem.IsPanorama, pendingItem.ResolvedStereo != VideoStereoLayout.Mono);
            if (screenController != null && videoBackend != null)
            {
                screenController.BeginSwitchTransition(
                    reqId,
                    videoBackend.OutputTexture,
                    videoBackend.HasRenderedFrameForCurrentVideo);
            }
            if (pendingLive)
            {
                RefreshHudState();
            }
        }

        private void OnSessionFirstFrameReady(MediaItem item, long reqId)
        {
            RestoreFormat(item);
            ApplyProjection(item);
            if (item != null && !item.HasManualFormat && item.FormatConfidence == FormatConfidence.Medium &&
                !string.IsNullOrEmpty(item.Id) && _formatHints.Add(item.Id))
                ShowToast(item.FormatBadge + "，可在「投影与立体」中切换");
            if (ambientSampler != null)
            {
                ambientSampler.SetFrozenForTransition(false);
                if (videoBackend != null && videoBackend.CanSampleTexture && videoBackend.OutputTexture != null)
                {
                    long att = videoBackend.LastAttemptRequestId;
                    long fIdx = videoBackend.LastRenderedFrameIndex;
                    if (att != _lastSampledAttemptId || fIdx != _lastSampledFrameIndex)
                    {
                        _lastSampledAttemptId = att;
                        _lastSampledFrameIndex = fIdx;
                        ambientSampler.SampleFrame(videoBackend.OutputTexture, forceImmediate: false);
                    }
                }
            }
            if (screenController != null)
            {
                screenController.NotifyTransitionFirstFrameReady(reqId);
            }
            NotifyDisplayFirstFrameReady(reqId, videoBackend != null ? videoBackend.OutputTexture : null);
        }

        private void OnSessionErrorOccurred(PlaybackErrorInfo err)
        {
            if (err != null && err.Kind == PlaybackErrorKind.StreamEnded)
            {
                StopLiveChatSession(clearRoomFilter: false);
            }
            if (_telemetry != null) _telemetry.Record(TelemetryStage.SwitchFailed, _session != null ? _session.CurrentSwitchSeq : 0);
            if (screenController != null) screenController.CancelTransitionToLive();
            NotifyDisplayPlaybackError(err != null ? err.Message : "playback_error");
            if (ambientSampler != null)
            {
                ambientSampler.SetFrozenForTransition(false);
                ambientSampler.ResetAmbient();
            }
            RefreshHudState(forceSync: true);
        }

        private string GetResumePrefKey()
        {
            if (string.IsNullOrEmpty(_identityPartition) || _identityPartition == "unconfirmed") return null;
            return PrefKeyResumePrefix + _identityPartition;
        }

        private void LoadPersistedResumeStore()
        {
            EnsureDouyinSourceEventsBound();
            SyncIdentityContext(forceReload: true);
        }

        private void ReloadResumeStoreForCurrentIdentity()
        {
            if (_resumeStore == null) return;
            _resumeStore.ClearAll();
            _resumeStoreDirty = false;
            if (!_resumePersistenceEnabled) return;
            string key = GetResumePrefKey();
            if (string.IsNullOrEmpty(key)) return;
            string saved = PlayerPrefs.GetString(key, "");
            if (!string.IsNullOrEmpty(saved))
            {
                _resumeStore.LoadCompact(saved);
            }
        }

        private void SaveCurrentProgressInMemory()
        {
            if (_activeSessionIdentityEpoch != _identityEpoch) return;
            if (!_resumePersistenceEnabled || _session == null || _session.CommittedItem == null || videoBackend == null || _resumeStore == null) return;
            if (_session.CommittedItem.IsLive || _session.CommittedItem==_skipHistoryItem) return;
            // Q2.2: Record ONLY when backend has rendered the committed item (never write 0s from an unrendered pending item!)
            if (!videoBackend.HasRenderedFrameForCurrentVideo) return;
            _resumeStore.RecordProgress(_session.CommittedItem.Id, videoBackend.CurrentTimeSeconds, videoBackend.DurationSeconds);
            _resumeStoreDirty = true;
            _resumeDirtyElapsed = 0f;
        }

        private void SaveCurrentProgress()
        {
            SaveCatalog();
            SaveCurrentProgressInMemory();
            FlushDirtyResumeStoreIfNeeded(force: true);
        }

        private void FlushDirtyResumeStoreIfNeeded(bool force)
        {
            if (!_resumeStoreDirty || !_resumePersistenceEnabled || _resumeStore == null) return;
            if (!force)
            {
                _resumeDirtyElapsed += Time.unscaledDeltaTime;
                if (_resumeDirtyElapsed < 2.5f) return;
            }
            _resumeStoreDirty = false;
            _resumeDirtyElapsed = 0f;
            string key = GetResumePrefKey();
            if (!string.IsNullOrEmpty(key))
            {
                PlayerPrefs.SetString(key, _resumeStore.SerializeCompact());
            }
        }

        private int GetChannelTabIndex(string key)
        {
            if (key == "collection") return -1;
            if (string.Equals(key, "following", StringComparison.Ordinal)) return 1;
            if (string.Equals(key, "live", StringComparison.Ordinal)) return 2;
            if (string.Equals(key, "local", StringComparison.Ordinal)) return 3;
            return 0;
        }

        private string GetActiveChannelKey()
        {
            if (_session != null && _liveSource != null && _session.ActiveSource == _liveSource)
            {
                return "live";
            }
            if (_session != null && _douyinSource != null && _session.ActiveSource == _douyinSource)
            {
                if (_douyinSource.IsCollection) return "collection";
                return _douyinSource.Channel == DouyinChannel.Following ? "following" : "recommend";
            }
            return _localSelection ? "collection" : "local";
        }

        // Stamp only a source replacement. A late first frame or another selection within
        // the old queue must never transfer ownership to the new identity.
        private void CommitChannelSource(IMediaSource source, MediaPageResult page, int index = 0, bool continuous = false)
        {
            int epoch = _identityEpoch;
            if (_session.CommitPrefetchedSource(source, page, index, continuous)) _activeSessionIdentityEpoch = epoch;
        }

        private void SaveActiveChannelSnapshot()
        {
            if (_activeSessionIdentityEpoch != _identityEpoch) return;
            if (_session == null || _session.QueueCount <= 0) return;
            string key = GetActiveChannelKey();
            if (key == "collection" || key == "live") return;
            _channelSnapshots[key] = new ChannelQueueSnapshot
            {
                IdentityEpoch = _activeSessionIdentityEpoch,
                Items = _session.CopyQueueSnapshot(),
                Index = Mathf.Max(0, _session.CurrentIndex),
                NextCursor = _session.NextCursor ?? "",
                HasMore = _session.HasMorePages
            };
        }

        private async void RequestDouyinChannel(DouyinChannel target, bool allowExplicitReload)
        {
            try
            {
                if (_douyinSource == null || _session == null || _channelGuard == null)
                {
                    ShowToast("当前构建未启用抖音频道");
                    return;
                }

                string targetKey = target == DouyinChannel.Following ? "following" : "recommend";
                int targetTabIdx = GetChannelTabIndex(targetKey);
                bool isDouyinActive = _session.ActiveSource == _douyinSource;
                string activeKey = GetActiveChannelKey();
                bool hasValidSession = _activeSessionIdentityEpoch == _identityEpoch && isDouyinActive && _session.State != PlaybackState.Error && _session.QueueCount > 0;
                bool requiresLogin = target == DouyinChannel.Following;
                if (!allowExplicitReload && _channelGuard.PendingCandidateKey == targetKey) return;
                if (!allowExplicitReload && hasValidSession && targetKey == activeKey)
                {
                    _channelGuard.CancelPendingCandidate();
                    if (tabIndicator != null) tabIndicator.SetCommittedChannel(targetTabIdx);
                    return;
                }
                bool loggedIn = _douyinSource.GetCachedLoggedIn(forceRefresh: requiresLogin);

                if (_telemetry != null) _telemetry.Record(TelemetryStage.TabClicked, targetTabIdx, 0, 0.0);

                // Q3: Auth failure -> zero indicator movement, zero playback interruption, single light toast!
                if (requiresLogin && !loggedIn)
                {
                    _channelGuard.CancelPendingCandidate();
                    _douyinSource.DiscardCandidateMetadata();
                    ShowToast("登录后可查看关注");
                    if (tabIndicator != null) tabIndicator.RevertToCommitted();
                    return;
                }

                // Q3: Instant 1-frame visual response on the sliding Tab indicator BEFORE any network wait!
                if (tabIndicator != null) tabIndicator.SetCandidateTarget(targetTabIdx, isLoading: true);

                // Q3: Check cached reusable channel snapshot first for instant resume!
                ChannelQueueSnapshot cachedSnap = null;
                if (!allowExplicitReload && _channelSnapshots.TryGetValue(targetKey, out cachedSnap) &&
                    cachedSnap != null && cachedSnap.IdentityEpoch == _identityEpoch && cachedSnap.Items != null && cachedSnap.Items.Count > 0)
                {
                    _channelGuard.CancelPendingCandidate();
                    SaveActiveChannelSnapshot();
                    _douyinSource.DiscardCandidateMetadata();
                    _douyinSource.CommitChannelAfterCandidateFetch(target, cachedSnap.NextCursor);
                    var snapPage = new MediaPageResult
                    {
                        HasMore = cachedSnap.HasMore,
                        NextCursor = cachedSnap.NextCursor
                    };
                    snapPage.Items.AddRange(cachedSnap.Items);
                    CommitChannelSource(_douyinSource, snapPage, cachedSnap.Index);
                    if (tabIndicator != null) tabIndicator.SetCommittedChannel(targetTabIdx, immediate: false);
                    RefreshHudState(forceSync: true);
                    return;
                }

                double tBefore = videoBackend != null ? videoBackend.CurrentTimeSeconds : 0.0;
                int swBefore = _r2SwitchStartCount;
                int clrBefore = _r2ClearAmbientCount;

                ChannelSwitchOutcome outcome = await _channelGuard.RequestChannelSwitchAsync(
                    targetKey: targetKey,
                    currentActiveKey: activeKey,
                    currentHasValidSession: hasValidSession,
                    requiresLogin: requiresLogin,
                    isBridgeAvailable: DouyinMediaSource.IsNativeBridgeAvailable,
                    isLoggedIn: loggedIn,
                    forceExplicitReload: allowExplicitReload,
                    fetchCandidateFirstPage: ct => _douyinSource.FetchCandidateFirstPageAsync(target, 10, ct),
                    commitCandidatePage: page =>
                    {
                        SaveActiveChannelSnapshot();
                        _douyinSource.CommitChannelAfterCandidateFetch(target, page.NextCursor);
                        CommitChannelSource(_douyinSource, page);
                        if (tabIndicator != null) tabIndicator.SetCommittedChannel(targetTabIdx, immediate: false);
                        RefreshHudState(forceSync: true);
                    },
                    showToast: ShowChannelError);

                if (this == null) return;
                if (outcome == ChannelSwitchOutcome.CandidateFailedPreservedCurrent ||
                    outcome == ChannelSwitchOutcome.BlockedNeedLogin ||
                    outcome == ChannelSwitchOutcome.BlockedServiceUnavailable)
                {
                    if (_douyinSource != null) _douyinSource.DiscardCandidateMetadata();
                    if (tabIndicator != null && !_channelGuard.HasPendingCandidate)
                    {
                        tabIndicator.RevertToCommitted();
                    }
                }

                if (_session == null || outcome == ChannelSwitchOutcome.CandidateCanceled) return;
                double tAfter = videoBackend != null ? videoBackend.CurrentTimeSeconds : 0.0;
                LogDev(string.Format(
                    "[PhotonR4] ChannelReq target={0} loggedIn={1} outcome={2} addedSwitch={3} addedClear={4} playTime={5:F2}->{6:F2} state={7}",
                    targetKey, loggedIn, outcome, _r2SwitchStartCount - swBefore, _r2ClearAmbientCount - clrBefore, tBefore, tAfter, _session.State));
                RefreshHudState();
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                Debug.LogWarning("[Channel] RequestDouyinChannel failed: " + ex.GetType().Name);
                if (this == null) return;
                if (_douyinSource != null) _douyinSource.DiscardCandidateMetadata();
                if (tabIndicator != null && (_channelGuard == null || !_channelGuard.HasPendingCandidate))
                {
                    tabIndicator.RevertToCommitted();
                }
                RefreshHudState();
            }
        }

        private async void RequestLocalSource()
        {
            try
            {
                if (_session == null || _localSource == null || _channelGuard == null) return;
                string activeKey = GetActiveChannelKey();
                int localTabIdx = GetChannelTabIndex("local");
                bool hasValidSession = _activeSessionIdentityEpoch == _identityEpoch && _session.State != PlaybackState.Error && _session.QueueCount > 0;
                bool alreadyLocal = !_localSelection && _session.ActiveSource == _localSource && hasValidSession;
                if (_telemetry != null) _telemetry.Record(TelemetryStage.TabClicked, localTabIdx, 0, 0.0);

                if (alreadyLocal)
                {
                    _channelGuard.CancelPendingCandidate();
                    if (tabIndicator != null) tabIndicator.SetCommittedChannel(localTabIdx, immediate: false);
                    return;
                }

                // Q3: Local source ALSO uses the unified candidate pipeline so current video keeps playing
                // while StreamingAssets samples finish copying/scanning!
                if (tabIndicator != null) tabIndicator.SetCandidateTarget(localTabIdx, isLoading: true);

                ChannelQueueSnapshot cachedSnap = null;
                if (_channelSnapshots.TryGetValue("local", out cachedSnap) &&
                    cachedSnap != null && cachedSnap.IdentityEpoch == _identityEpoch && cachedSnap.Items != null && cachedSnap.Items.Count > 0)
                {
                    _channelGuard.CancelPendingCandidate();
                    SaveActiveChannelSnapshot();
                    var snapPage = new MediaPageResult { HasMore = false, NextCursor = "" };
                    snapPage.Items.AddRange(cachedSnap.Items);
                    _localSelection = false;
                    CommitChannelSource(_localSource, snapPage, cachedSnap.Index);
                    if (tabIndicator != null) tabIndicator.SetCommittedChannel(localTabIdx, immediate: false);
                    RefreshHudState(forceSync: true);
                    return;
                }

                ChannelSwitchOutcome outcome = await _channelGuard.RequestChannelSwitchAsync(
                    targetKey: "local",
                    currentActiveKey: activeKey,
                    currentHasValidSession: hasValidSession,
                    requiresLogin: false,
                    isBridgeAvailable: true,
                    isLoggedIn: true,
                    forceExplicitReload: false,
                    fetchCandidateFirstPage: ct =>
                    {
                        _localSource.ResetPagination();
                        return _localSource.LoadPageAsync("", 10, ct);
                    },
                    commitCandidatePage: page =>
                    {
                        SaveActiveChannelSnapshot();
                        _localSelection = false;
                        CommitChannelSource(_localSource, page);
                        if (tabIndicator != null) tabIndicator.SetCommittedChannel(localTabIdx, immediate: false);
                        RefreshHudState(forceSync: true);
                    },
                    showToast: ShowChannelError);

                if (this == null) return;
                if (outcome == ChannelSwitchOutcome.CandidateFailedPreservedCurrent && tabIndicator != null && !_channelGuard.HasPendingCandidate)
                {
                    tabIndicator.RevertToCommitted();
                }
                RefreshHudState();
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                Debug.LogWarning("[Channel] RequestLocalSource failed: " + ex.GetType().Name);
                if (this == null) return;
                if (tabIndicator != null && (_channelGuard == null || !_channelGuard.HasPendingCandidate))
                {
                    tabIndicator.RevertToCommitted();
                }
                RefreshHudState();
            }
        }

        private void ShowChannelError(string message) => ShowToast(message, FeedbackPriority.Error);

        private void ShowToast(string message) => ShowToast(message, FeedbackPriority.Info);

        private void ShowToast(string message, FeedbackPriority priority, float durationSec = -1f)
        {
            if (toastBannerRoot == null || toastBannerLabel == null || string.IsNullOrWhiteSpace(message)) return;
            if (durationSec < 0f) durationSec = priority == FeedbackPriority.Error ? UiMotion.ToastError : UiMotion.ToastDefault;
            _feedback.Enqueue(message, priority, durationSec, Time.unscaledTime);
            WakeHud("toast");
            UpdateToastTimer();
        }

        private void ClearToast()
        {
            _feedback.Clear();
            if (toastBannerRoot != null && toastBannerRoot.activeSelf) toastBannerRoot.SetActive(false);
        }

        private void UpdateToastTimer()
        {
            if (toastBannerRoot == null || toastBannerLabel == null) return;
            FeedbackMessage current = _feedback.Tick(Time.unscaledTime);
            // Legacy scenes placed both overlays at the same height. Prefer the persistent error.
            bool overlap = errorActionPrimary == null && errorBannerRoot != null && errorBannerRoot.activeSelf;
            bool visible = current != null && !overlap;
            if (toastBannerRoot.activeSelf != visible) toastBannerRoot.SetActive(visible);
            if (visible) toastBannerLabel.SetCrispText(current.Message);
        }

        private void RefreshErrorBanner()
        {
            if (errorBannerRoot == null) return;
            var error = _session.LastError;
            bool visible = _postLoginFeedFailed || error != null;
            if (errorBannerRoot.activeSelf != visible) errorBannerRoot.SetActive(visible);
            if (!visible) return;
            string message = _postLoginFeedFailed ? UiStrings.PostLoginFailed : error.Message;
            if (_postLoginFeedFailed && errorActionPrimary == null) message += UiStrings.Sep + "请在频道中重新加载";
            errorBannerLabel.SetCrispText(string.IsNullOrWhiteSpace(message) ? UiStrings.PlaybackFailed : message);
            _primaryAction = PlaybackFeedback.ActionAt(error, _postLoginFeedFailed, 0);
            _secondaryAction = PlaybackFeedback.ActionAt(error, _postLoginFeedFailed, 1);
            SetErrorAction(errorActionPrimary, _primaryAction);
            SetErrorAction(errorActionSecondary, _secondaryAction);
            if (errorActionPrimary == null) UpdateToastTimer();
        }

        private static void SetErrorAction(SpatialGlassButton button, PlaybackFeedbackAction action)
        {
            if (button == null) return;
            bool show = action != PlaybackFeedbackAction.None;
            if (button.gameObject.activeSelf != show) button.gameObject.SetActive(show);
            if (show) button.SetLabel(action == PlaybackFeedbackAction.Retry ? UiStrings.Retry :
                action == PlaybackFeedbackAction.FallbackLocal ? UiStrings.FallbackLocal : UiStrings.Skip);
        }

        private void RunErrorAction(int index, PlaybackFeedbackAction action)
        {
            if (_session == null || action == PlaybackFeedbackAction.None ||
                action != PlaybackFeedback.ActionAt(_session.LastError, _postLoginFeedFailed, index)) return;
            WakeHud("error_action");
            switch (action)
            {
                case PlaybackFeedbackAction.Retry:
                    if (_postLoginFeedFailed) _ = ReloadDouyinAfterLoginAsync();
                    else _session.RetryCurrent();
                    break;
                case PlaybackFeedbackAction.FallbackLocal: RequestLocalSource(); break;
                case PlaybackFeedbackAction.Skip: TriggerNextVideo(); break;
            }
            RefreshHudState(forceSync: true);
        }

        private async void OnLikeButtonClicked()
        {
            // Section 4: Explicit user-triggered interaction only; revert UI on failure
            if (_likeInFlight || _douyinSource == null || _session == null || _session.CommittedItem == null) return;
            if (_session.ActiveSource != _douyinSource) return;

            if (!SignedIn) { ShowToast("登录后可点赞"); return; }
            _likeInFlight = true;
            bool previous = _currentLiked;
            bool target = !previous;
            _currentLiked = target;
            if (btnLike != null) btnLike.IsActive = target;

            var likedItem = _session.CommittedItem;
            bool ok = false;
            try
            {
                ok = await _douyinSource.SetLikedAsync(likedItem.Id, target, CancellationToken.None);
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[Like] SetLikedAsync failed: " + ex.GetType().Name);
                ok = false;
            }
            finally
            {
                _likeInFlight = false;
                if (this != null && !ok && _session != null && _session.CommittedItem == likedItem)
                {
                    _currentLiked = previous;
                    if (btnLike != null) btnLike.IsActive = previous;
                    ShowToast("点赞状态未更新，请稍后再试", FeedbackPriority.Error);
                }
            }
        }

        private void ToggleCommentDrawer()
        {
            if (UpdateOpen) return;
            if (commentDrawer == null) return;
            if (commentDrawer.IsOpen)
            {
                commentDrawer.Close();
                return;
            }

            WakeHud("open_comments");
            _uiStack.Push(new UiPanelEntry(CommentPanelId, OverlayGroup, false, true, commentDrawer.Close));

            if (IsPlayingLive)
            {
                MediaItem liveItem = _session.CommittedItem;
                commentDrawer.OpenForLiveChat(
                    liveItem.Title,
                    liveItem.ViewerCount,
                    _liveChatBuffer != null ? _liveChatBuffer.Messages : null,
                    OnCommentDrawerClosed);
            }
            else
            {
                string mediaId = (_session != null && _session.CommittedItem != null) ? _session.CommittedItem.Id : "";
                ICommentCapability cap = _session != null ? (_session.ActiveSource as ICommentCapability) : null;
                commentDrawer.OpenForMedia(mediaId, cap, OnCommentDrawerClosed);
            }

            RefreshHudState();
        }

        private void OnCommentDrawerClosed()
        {
            _uiStack.Remove(CommentPanelId);
            RefreshHudState();
        }

        private void ToggleScenePickerModal()
        {
            if (UpdateOpen) return;
            if (InPanorama) { ShowToast("全景模式下请在投影与立体中设置背景"); return; }
            if (scenePickerModal == null || environmentController == null) return;
            if (scenePickerModal.IsOpen)
            {
                scenePickerModal.Close();
                return;
            }

            WakeHud("open_scene_picker");
            _uiStack.Push(new UiPanelEntry(ScenePanelId, OverlayGroup, false, true, scenePickerModal.Close));

            scenePickerModal.Open(
                environmentController.CurrentScene,
                selectedScene =>
                {
                    if (selectedScene != SpatialSceneId.PassthroughMR && mainCamera != null && screenController != null)
                    {
                        environmentController.AlignEnvironmentsToViewer(mainCamera.transform, screenController.transform.forward);
                    }
                    environmentController.SelectUserScene(selectedScene, persist: true);
                },
                OnScenePickerClosed);

            RefreshHudState();
        }

        private void OnScenePickerClosed()
        {
            _uiStack.Remove(ScenePanelId);
            RefreshHudState();
        }

        private void OnEnvironmentOrEdgeChanged(SpatialSceneId sceneId, SpatialEdgeProfile edgeProfile)
        {
            bool isMr = sceneId == SpatialSceneId.PassthroughMR;
            // Docking emits synchronous layout callbacks. Resolve the new presentation
            // first, then publish the mask geometry from the final docked/undocked pose.
            SyncVideoCompositionContext();
            ApplyScreenDock();
            if (ambientSampler != null)
            {
                ambientSampler.SetSceneEdgeProfile(edgeProfile, isMr);
                RefreshLightPanel();
            }
            if (scenePickerModal != null && scenePickerModal.IsOpen)
            {
                scenePickerModal.SetActiveSceneHighlight(sceneId);
            }
            RefreshHudState();
        }

        // R17: scenes with a wall mount (家庭影院) pin the screen there; every other scene releases it.
        private void ApplyScreenDock()
        {
            if (screenController == null || environmentController == null) return;
            var dock = environmentController.GetActiveScreenDock();
            if (dock == null)
            {
                screenController.Undock();
                return;
            }
            if (!screenController.IsDocked && mainCamera != null)
            {
                Vector3 fwd = mainCamera.transform.forward;
                fwd.y = 0f;
                environmentController.AlignEnvironmentsToViewer(mainCamera.transform, fwd.sqrMagnitude > 0.001f ? fwd : screenController.transform.forward);
            }
            screenController.DockTo(dock.transform, dock.MaxWidth, dock.MaxHeight);
        }

        private void ToggleMoreMenu()
        {
            if (moreMenuRoot == null) return;
            WakeHud();
            bool next = !moreMenuRoot.activeSelf;
            SetMoreMenuOpen(next);
            RefreshHudState();
        }

        private void ToggleManualImmersiveMode()
        {
            if (InPanorama) { ShowToast("当前已在全景模式"); return; }
            if (!_manualImmersiveActive)
            {
                _manualImmersiveActive = true;
                _savedImmersiveEnv = environmentController != null ? environmentController.CurrentMode : EnvironmentMode.PassthroughMR;
                if (screenController != null)
                {
                    _savedImmersivePos = screenController.transform.position;
                    _savedImmersiveRot = screenController.transform.rotation;
                    _savedImmersiveScale = screenController.UserScaleMultiplier;
                }

                SetMoreMenuOpen(false);
                if (commentDrawer != null) commentDrawer.SetOpen(false);
                if (scenePickerModal != null && scenePickerModal.IsOpen) scenePickerModal.Close();
                if (danmakuLayer != null)
                {
                    danmakuLayer.DanmakuEnabled = false;
                    ResetTimeline();
                }
                if (environmentController != null)
                {
                    // docs/quest3-environments.md: enters LastVirtualScene (default WarmLounge) if in MR; keeps current virtual scene if already virtual!
                    environmentController.EnterManualImmersiveScene();
                }
                if (screenController != null && mainCamera != null)
                {
                    screenController.EnterImmersiveFraming(mainCamera.transform);
                    if (environmentController != null)
                    {
                        environmentController.AlignEnvironmentsToViewer(mainCamera.transform, screenController.transform.forward);
                    }
                }
                LogDev("[PhotonR1] ManualImmersive entered savedEnv=" + _savedImmersiveEnv + " savedScale=" + _savedImmersiveScale.ToString("F2"));
                ShowToast(screenController != null && screenController.IsDocked
                    ? "已进入沉浸模式，暂时隐藏弹幕"
                    : _savedImmersiveEnv == EnvironmentMode.PassthroughMR
                    ? "已进入沉浸：切入虚拟影院并隐藏弹幕"
                    : "已放大画面，暂时隐藏弹幕");
                ApplyFoveatedRenderingForHud(hudVisibility == null || !hudVisibility.IsHidden);
            }
            else
            {
                _manualImmersiveActive = false;
                SetMoreMenuOpen(false);
                if (environmentController != null)
                {
                    environmentController.ExitManualImmersiveScene();
                }
                if (screenController != null)
                {
                    screenController.RestoreTransformAndScale(_savedImmersivePos, _savedImmersiveRot, _savedImmersiveScale);
                    if (environmentController != null && mainCamera != null && environmentController.CurrentScene != SpatialSceneId.PassthroughMR)
                    {
                        environmentController.AlignEnvironmentsToViewer(mainCamera.transform, screenController.transform.forward);
                    }
                }
                if (danmakuLayer != null)
                {
                    danmakuLayer.DanmakuEnabled = _danmakuWanted;
                    if (IsPlayingLive) danmakuLayer.SetLiveMode(true);
                    else if (_danmakuWanted) StartTimeline();
                }
                WakeHud("exit_immersive");
                ApplyFoveatedRenderingForHud(true);
                ShowToast("已退出沉浸，恢复原布局");
                LogDev("[PhotonR1] ManualImmersive exited restoredEnv=" + _savedImmersiveEnv);
            }
            RefreshHudState();
        }

        private void WakeHud(string reason = "action")
        {
            if (hudVisibility != null)
            {
                bool wasHidden = hudVisibility.IsHiddenOrFadingOut;
                bool canReanchor = !(rayInteractor != null && (rayInteractor.IsInteracting || rayInteractor.IsHoveringInteractiveUi))
                    && _openTools == null && !IsModalOpen;
                if (InPanorama && !string.Equals(reason, "toast", StringComparison.Ordinal) && canReanchor &&
                    (wasHidden || panorama.HudOutsideView))
                    panorama.AnchorHud();
                hudVisibility.NotifyExplicitActivity(reason);
            }
        }

        private void OnHudVisibilityChanged(bool nowVisible)
        {
            if (nowVisible)
            {
                if (_hudStateDirty)
                {
                    RefreshHudState(forceSync: true);
                }
                if (!IsPlayingLive && seekBar != null && seekBar.gameObject.activeSelf && videoBackend != null)
                {
                    seekBar.UpdateProgress(videoBackend.CurrentTimeSeconds, videoBackend.DurationSeconds);
                }
                if (screenController != null && mainCamera != null)
                {
                    screenController.UpdateHudDistanceScale(mainCamera.transform);
                }
            }
            else
            {
                CloseTools();
            }
            ApplyFoveatedRenderingForHud(nowVisible);
        }

        private void ApplyFoveatedRenderingForHud(bool hudVisible)
        {
            PhotonVR.Rendering.PhotonFeatherState.SetImmersiveTarget(!hudVisible || _manualImmersiveActive);
            NotifyDisplayVisualParamsChanged();
            SyncVideoCompositionContext();
            ApplyFfrLevel();
        }

        private void ApplyFfrLevel()
        {
            if (_xrAdapter == null) return;
            float targetFfr;
            switch (_ffrOverrideMode)
            {
                case 1: targetFfr = 0.50f; break;
                case 2: targetFfr = 0.25f; break;
                case 3: targetFfr = 0.00f; break;
                default: targetFfr = 0.25f; break; // Keep Vulkan foveation stable across HUD and pause.
            }
            if (_appliedFfr == targetFfr) return;
            _xrAdapter.SetFoveatedRenderingLevel(targetFfr);
            _appliedFfr = targetFfr;
        }

        private void CycleGlassDebugMode()
        {
            SetGlassDebugMode(_glassDebugMode + 1);
            string label = _glassDebugMode == 0 ? "真实局部磨砂" : (_glassDebugMode == 1 ? "仅半透明染色" : "旧版不透明灰底");
            ShowToast("玻璃模式：" + label);
        }

        private void CycleFoveationDiagnostic()
        {
            _ffrOverrideMode = (_ffrOverrideMode + 1) % 4;
            ApplyFfrLevel();
            string diag = _xrAdapter != null ? _xrAdapter.GetDisplayDiagnostics() : "no_adapter";
            LogDev("[PhotonQ4] FfrMode=" + _ffrOverrideMode + " " + diag);
            ShowToast("外围降采样档位 " + _ffrOverrideMode);
        }

        private void DumpQ0TelemetrySummary()
        {
            if (_telemetry != null)
            {
                Debug.Log(_telemetry.BuildAnonymousSummary());
            }
            if (videoBackend != null)
            {
                Debug.Log("[PhotonQ2] RenderTexturePool allocs=" + videoBackend.RenderTextureAllocationCount + " poolHits=" + videoBackend.RenderTexturePoolHitCount);
            }
            if (_xrAdapter != null)
            {
                Debug.Log("[PhotonQ4] " + _xrAdapter.GetDisplayDiagnostics() + " font=" + SpatialFontUtility.ResolvedFontName);
            }
        }

        private bool IsModalOpen => UpdateOpen || (qrLoginController != null && qrLoginController.IsOpen)
            || (commentDrawer != null && commentDrawer.IsOpen)
            || (scenePickerModal != null && scenePickerModal.IsOpen);

        private void UpdateHudAutoHide()
        {
            if (hudVisibility == null) return;

            // Q1.2: Strictly separate "do not auto-hide when visible" (keepAwake) from "override manual blank-click hide" (forceWake)!
            // Manual blank-click hide MUST remain hidden while paused, preparing, or retrying; only modals, actionable errors, or active drag force wake!
            bool anyModalOpen = IsModalOpen;

            bool forceWake = (_session != null && _session.LastError != null)
                          || _postLoginFeedFailed
                          || anyModalOpen
                          || _openTools != null
                          || (rayInteractor != null && rayInteractor.IsDraggingActive && !rayInteractor.IsVideoPressPending);

            bool keepAwake = forceWake
                          || (toastBannerRoot != null && toastBannerRoot.activeSelf)
                          || _session == null
                          || _session.State != PlaybackState.Playing;

            hudVisibility.SetModalOverlayActive(anyModalOpen);
            hudVisibility.TickVisibility(keepAwake, forceWake, Time.unscaledDeltaTime);

            // Also cover older scenes without managed corners and non-modal tools (including brightness).
            bool allowCorners = !anyModalOpen && _openTools == null && !hudVisibility.IsHiddenOrFadingOut;
            if (cornerHandles == null) return;
            foreach (var corner in cornerHandles)
            {
                if (corner != null && corner.gameObject.activeSelf != allowCorners)
                    corner.gameObject.SetActive(allowCorners);
            }
        }

        private void ToggleEnvironment()
        {
            if (InPanorama) { ToggleRearMr(); return; }
            if (environmentController != null)
            {
                environmentController.ToggleMode();
                RefreshHudState();
            }
        }

        private void CycleAmbilightMode()
        {
            if (ambientSampler != null)
            {
                ambientSampler.CycleMode();
                RefreshLightPanel();
                if (ambientSampler.AmbientEnabled && videoBackend != null && videoBackend.CanSampleTexture && videoBackend.OutputTexture != null)
                {
                    ambientSampler.SampleFrame(videoBackend.OutputTexture, forceImmediate: true);
                }
                LogDev("[PhotonAmbilight] Mode=" + ambientSampler.Mode);
                NotifyDisplayVisualParamsChanged();
                RefreshHudState();
            }
        }

        private void SetAmbilightMode(AmbientGlowMode mode)
        {
            if (ambientSampler != null)
            {
                if (mode != AmbientGlowMode.Off && ambientSampler.AmbientIntensity <= 0f) ambientSampler.AmbientIntensity = 1f;
                ambientSampler.SetMode(mode);
                RefreshLightPanel();
                if (ambientSampler.AmbientEnabled && videoBackend != null && videoBackend.CanSampleTexture && videoBackend.OutputTexture != null)
                {
                    ambientSampler.SampleFrame(videoBackend.OutputTexture, forceImmediate: true);
                }
                LogDev("[PhotonAmbilight] Mode=" + ambientSampler.Mode);
                NotifyDisplayVisualParamsChanged();
                RefreshHudState();
            }
        }

        private void ToggleCurvedScreen()
        {
            if (InPanorama) return;
            if (_session?.CommittedItem != null && _session.CommittedItem.Projection != VideoProjectionMode.Auto)
            {
                _session.CommittedItem.Projection = screenController.IsCurvedEnabled ? VideoProjectionMode.Flat2D : VideoProjectionMode.Curved2D;
                ApplyProjection(_session.CommittedItem);
                return;
            }
            if (screenController != null)
            {
                screenController.ToggleCurved();
                LogDev("[PhotonR4] Curved=" + screenController.IsCurvedEnabled);
                SyncVideoCompositionContext();
                RefreshHudState();
            }
        }

        private void SetFeatherWidthDiagnostic(float shortEdgeFrac)
        {
            if (screenController != null)
            {
                screenController.SetEdgeFeatherWidth(shortEdgeFrac);
                NotifyDisplayVisualParamsChanged();
                LogDev("[PhotonR4] FeatherWidth=" + shortEdgeFrac.ToString("F4"));
            }
        }

        private void ToggleMute()
        {
            if (_session != null)
            {
                _session.SetMuted(!_session.IsMuted);
                RefreshHudState();
            }
        }

        public void RecenterScreen()
        {
            _initialRecenterDue = false;
            if (InPanorama) { panorama.Recenter(); return; }
            if (screenController != null && screenController.IsDocked && environmentController != null && mainCamera != null)
            {
                // Docked: bring the whole room (and its TV) back in front of the viewer.
                Vector3 fwd = mainCamera.transform.forward;
                fwd.y = 0f;
                environmentController.AlignEnvironmentsToViewer(mainCamera.transform, fwd.sqrMagnitude > 0.001f ? fwd : Vector3.forward);
                return;
            }
            if (screenController != null && mainCamera != null)
            {
                screenController.RecenterInFrontOf(mainCamera.transform);
                if (environmentController != null)
                {
                    environmentController.AlignEnvironmentsToViewer(mainCamera.transform, screenController.transform.forward);
                }
            }
        }

        private void ToggleFlipYDiagnostic()
        {
            _flipYDiagnostic = !_flipYDiagnostic;
            if (screenController != null) screenController.SetFlipY(_flipYDiagnostic);
            if (ambientSampler != null) ambientSampler.SetFlipY(_flipYDiagnostic);
            NotifyDisplayVisualParamsChanged();
            RefreshHudState();
        }

        private void ToggleQrLoginPanel()
        {
            if (UpdateOpen) return;
            if (qrLoginController == null) return;
            if (qrLoginController.IsOpen)
            {
                qrLoginController.RequestClose();
                return;
            }

            // If post-login feed failed previously, clicking login/reload retries feed instead of re-prompting login
            if (_postLoginFeedFailed && _douyinSource != null && _douyinSource.IsLoggedIn())
            {
                _postLoginFeedFailed = false;
                var _ = ReloadDouyinAfterLoginAsync();
                return;
            }

            WakeHud();
            _uiStack.Push(new UiPanelEntry(LoginPanelId, OverlayGroup, true, false, qrLoginController.Close,
                () => { qrLoginController.RequestClose(); return true; }));

            qrLoginController.Open(
                _douyinSource,
                onLoginSuccess: OnLoginModalSucceeded,
                onClosed: OnLoginModalClosedCancelled,
                onLoggedOut: () =>
                {
                    if (_douyinSource != null) _douyinSource.InvalidateLoginCache();
                    _skipHistoryItem = _session?.CommittedItem;
                    StopLiveChatSession(clearRoomFilter: true);
                    SyncIdentityContext(forceReload: true, isExplicitLogout: true);
                    bool playingLive = _liveSource != null && _session != null && _session.ActiveSource == _liveSource;
                    if (PlayingOnline || _localSelection || playingLive) RequestLocalSource();
                    RefreshHudState(forceSync: true);
                });

            RefreshHudState();
        }

        private void OnLoginModalClosedCancelled()
        {
            _uiStack.Remove(LoginPanelId);
            RefreshHudState();
        }

        private async void OnLoginModalSucceeded(string nickname)
        {
            // Release focus immediately but keep the old video paused until the new source takes over.
            _loginReloadPending = true;
            try
            {
                _uiStack.Remove(LoginPanelId);
                await ReloadDouyinAfterLoginAsync();
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[Login] ReloadDouyinAfterLoginAsync failed: " + ex.GetType().Name);
                if (this != null)
                {
                    _postLoginFeedFailed = true;
                    RefreshHudState(forceSync: true);
                }
            }
            finally
            {
                _loginReloadPending = false;
                _session?.SetModalPaused(_uiStack.AnyPausesPlayback);
            }
        }

        private async System.Threading.Tasks.Task ReloadDouyinAfterLoginAsync()
        {
            try
            {
                _postLoginFeedFailed = false;
                _channelGuard.CancelPendingCandidate();
                _localSelection = false;
                _channelSnapshots.Clear();
                if (_douyinSource != null) _douyinSource.InvalidateLoginCache();
                LoadPersistedResumeStore();
                if (_douyinSource != null && _session != null)
                {
                    _douyinSource.SetChannel(DouyinChannel.Recommend);
                    var session = _session;
                    bool loaded = await session.SetSourceAsync(_douyinSource, 10);
                    if (this == null || _session != session || session.ActiveSource != _douyinSource) return;
                    _postLoginFeedFailed = !loaded && session.State == PlaybackState.Error;
                    if (loaded && tabIndicator != null) tabIndicator.SetCommittedChannel(0, immediate: true);
                }
                RefreshHudState(forceSync: true);
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[Login] ReloadDouyinAfterLoginAsync failed: " + ex.GetType().Name);
                if (this != null)
                {
                    _postLoginFeedFailed = true;
                    RefreshHudState(forceSync: true);
                }
            }
        }

        private void CycleSource()
        {
            if (_session == null) return;
            if (_douyinSource == null || !DouyinMediaSource.IsNativeBridgeAvailable)
            {
                if (_liveSource != null && _liveSource.IsAvailable && _session.ActiveSource != _liveSource)
                {
                    RequestLiveChannel(LiveFeedMode.Recommend);
                }
                else
                {
                    RequestLocalSource();
                }
                return;
            }
            if (_session.ActiveSource == _localSource)
            {
                RequestDouyinChannel(DouyinChannel.Recommend, false);
            }
            else if (_session.ActiveSource == _douyinSource && _douyinSource.Channel == DouyinChannel.Recommend && _douyinSource.IsLoggedIn())
            {
                // R2: Only visit Following in cycle when logged in; unauthenticated skips straight to Live/Local!
                RequestDouyinChannel(DouyinChannel.Following, false);
            }
            else if (_session.ActiveSource == _douyinSource && _liveSource != null && _liveSource.IsAvailable)
            {
                RequestLiveChannel(LiveFeedMode.Recommend);
            }
            else
            {
                RequestLocalSource();
            }
        }

        private void OnVideoSamplingPathChanged(VideoCompositionSnapshot snapshot)
        {
            // Use the transition event. Reading CurrentSnapshot in the frame loop would clone it.
            if (videoBackend != null)
                videoBackend.SetUnderlaySampling(snapshot.IsLayerActive && !snapshot.IsLiveDirectSurfaceActive);
        }

        private void OnRenderTextureChanged(RenderTexture rt)
        {
            if (screenController != null) screenController.SetVideoTexture(rt);
            if (InPanorama) panorama.SetTexture(rt);
            NotifyDisplayRenderTextureChanged(rt);
        }

        private void OnGeometryCommitted(int w, int h, int rot, float par)
        {
            if (screenController != null) screenController.SetVideoGeometry(w, h, rot, par);
            NotifyDisplayGeometryCommitted(w, h);
            if (_session.State == PlaybackState.Playing && _session.CommittedItem?.FormatSource == FormatSource.Geometry && !InPanorama)
                ApplyProjection(_session.CommittedItem);
            if (ambientSampler != null && w > 0 && h > 0)
            {
                int normRot = ((rot % 360) + 360) % 360;
                bool swap = normRot == 90 || normRot == 270;
                float effPar = par > 0.01f ? par : 1f;
                float effW = swap ? h : w * effPar;
                float effH = swap ? w * effPar : h;
                ambientSampler.SetVideoTransform(effW / Mathf.Max(effH, 0.01f), normRot, _flipYDiagnostic);
            }
        }

        private void OnCommittedItemChanged(MediaItem item)
        {
            _skipHistoryItem=null;
            bool isLive = item != null && item.IsLive;
            RefreshPlaybackSpeed();
            if (!isLive) RecordVideo(item);
            _currentLiked = !isLive && PlayingOnline && item!=null && _douyinSource.IsLiked(item.Id);
            if (btnLike != null) btnLike.IsActive = _currentLiked;

            // Q2.1: Pin current & previous item against cache LRU eviction so instant reverse-swipe hits disk!
            if (!isLive && _douyinSource != null && _session != null && _session.ActiveSource == _douyinSource && item != null)
            {
                MediaItem prevItem = _session.CurrentIndex > 0 ? _session.PeekItemAt(_session.CurrentIndex - 1) : null;
                _douyinSource.PinPlaybackIds(item.Id, prevItem != null ? prevItem.Id : "");
            }

            if (tabIndicator != null && (_channelGuard == null || !_channelGuard.HasPendingCandidate))
            {
                tabIndicator.SetCommittedChannel(GetChannelTabIndex(GetActiveChannelKey()), immediate: false);
            }

            if (isLive)
            {
                if (!IsSameActiveLiveRoom(item)) ResetTimeline();
                StartLiveChatForItem(item);
                _refreshPlaybackHud = true;
                return;
            }

            StopLiveChatSession(clearRoomFilter: true);

            // Restore handoff seek position from 2D Panel first, otherwise mid-clip resume point (M2)
            if (item != null && _pendingHandoffSeekSec > 0.4 &&
                (string.IsNullOrEmpty(_pendingHandoffMediaId) || _pendingHandoffMediaId == item.Id))
            {
                double targetSeek = _pendingHandoffSeekSec;
                _pendingHandoffSeekSec = -1.0;
                _pendingHandoffMediaId = "";
                depth3DController?.InvalidateDepth("handoff_seek");
                mattingController?.InvalidateMatte("seek");
                _session.Seek(targetSeek);
            }
            else if (item != null && _resumePersistenceEnabled && _resumeStore != null)
            {
                double resumeSec = _resumeStore.GetResumePosition(item.Id);
                if (resumeSec >= 3.0)
                {
                    depth3DController?.InvalidateDepth("resume_seek");
                    mattingController?.InvalidateMatte("seek");
                    _session.Seek(resumeSec);
                }
            }

            if (commentDrawer != null)
            {
                if (commentDrawer.IsOpen && item != null)
                {
                    commentDrawer.LoadForMedia(item.Id, _session.ActiveSource as ICommentCapability);
                }
                else
                {
                    commentDrawer.Clear();
                }
            }

            _refreshPlaybackHud = true;

            if (danmakuLayer != null) StartTimeline();
        }

        private void OnClearAmbientRequested()
        {
            _r2ClearAmbientCount++;
            // Stage D: During smooth video switch transition, keep old ambient frozen instead of flashing black!
            bool smoothActive = screenController != null && screenController.IsTransitionActive;
            if (ambientSampler != null && !smoothActive)
            {
                ambientSampler.ResetAmbient();
            }
            if (!IsPlayingLive) ResetTimeline();
        }

        private MediaItem GetHudDisplayItem()
        {
            if (_session == null) return null;
            if (_session.State == PlaybackState.Preparing && _session.PendingItem != null && _session.PendingItem.IsLive)
            {
                return _session.PendingItem;
            }
            return _session.CommittedItem ?? _session.PendingItem;
        }

        private void RefreshHudState(bool forceSync = false)
        {
            if (_session == null) return;

            _refreshPlaybackHud = false;
            RefreshErrorBanner();
            bool hasError = _postLoginFeedFailed || _session.LastError != null;
            if (!forceSync && !hasError && hudVisibility != null && hudVisibility.IsHidden)
            {
                _hudStateDirty = true;
                return;
            }
            _hudStateDirty = false;

            bool isDouyin = PlayingOnline && !_douyinSource.IsCollection;
            if (btnRecommend != null) btnRecommend.IsActive = isDouyin && _douyinSource.Channel == DouyinChannel.Recommend;
            if (btnFollowing != null) btnFollowing.IsActive = isDouyin && _douyinSource.Channel == DouyinChannel.Following;
            if (btnLive != null) btnLive.IsActive = _liveSource != null && _session.ActiveSource == _liveSource;
            if (btnLocal != null) btnLocal.IsActive = !_localSelection && _session.ActiveSource == _localSource;
            RefreshLiveHudVisuals();
            if (btnComments != null) btnComments.IsActive = commentDrawer != null && commentDrawer.IsOpen;
            if (btnDanmaku != null) btnDanmaku.IsActive = danmakuLayer != null && danmakuLayer.DanmakuEnabled;
            if (btnEnvironment != null)
            {
                SpatialSceneId curScene = environmentController != null ? environmentController.CurrentScene : SpatialSceneId.PassthroughMR;
                btnEnvironment.IsActive = curScene != SpatialSceneId.PassthroughMR || (scenePickerModal != null && scenePickerModal.IsOpen);
                btnEnvironment.SetLabel(curScene == SpatialSceneId.Mars ? "场景 · 火星" : "场景 · " + SpatialEnvironmentCatalog.GetSpec(curScene).DisplayName);
            }
            if (btnAmbilight != null && ambientSampler != null)
            {
                btnAmbilight.IsActive = ambientSampler.AmbientEnabled && ambientSampler.AmbientIntensity > 0f;
                btnAmbilight.SetLabel(ambientSampler.GetModeDisplayName());
            }
            if (btnCurved != null) btnCurved.IsActive = screenController != null && screenController.IsCurvedEnabled;
            if (btnMute != null)
            {
                btnMute.IsActive = _session.IsMuted;
            }
            if (btnPlayPause != null)
            {
                // Atlas cells 6 and 5 are pause and play.
                btnPlayPause.SetIconId(_session.State == PlaybackState.Playing ? 6 : 5);
            }
            if (btnMore != null && moreMenuRoot != null)
            {
                btnMore.IsActive = moreMenuRoot.activeSelf
                    || (advancedMenuRoot != null && advancedMenuRoot.activeSelf)
                    || (displaySettingsPanel != null && displaySettingsPanel.gameObject.activeSelf);
            }
            if (btnImmersive != null)
            {
                btnImmersive.IsActive = _manualImmersiveActive;
                btnImmersive.SetLabel(_manualImmersiveActive ? "退出沉浸" : "沉浸观看");
            }
            RefreshDepth3DButton();

            if (btnLogin != null && DouyinMediaSource.IsNativeBridgeAvailable)
            {
                // Q3: Use cached login flag instead of hammering JNI on every HUD callback!
                bool logged = _douyinSource != null && _douyinSource.GetCachedLoggedIn();
                btnLogin.IsActive = logged || (qrLoginController != null && qrLoginController.IsOpen);
                btnLogin.SetLabel(_postLoginFeedFailed ? "重新加载" : (logged ? "已登录" : "登录"));
            }

            if (statusLabel == null) return;
            MediaItem displayItem = GetHudDisplayItem();
            UpdateMetadata(displayItem);
            string fullStatus = displayItem?.Title ?? UiStrings.Loading;
            if (fullStatus.IndexOfAny(TitleBreaks) >= 0) fullStatus = fullStatus.Replace('\n', ' ').Replace('\r', ' ');
            if (!string.Equals(_lastStatusText, fullStatus, StringComparison.Ordinal))
            {
                _lastStatusText = fullStatus;
                statusLabel.SetCrispText(fullStatus);
            }
        }

        private void SubscribeSystemRecenterEvent()
        {
            _inputSubsystems.Clear();
            SubsystemManager.GetSubsystems(_inputSubsystems);
            for (int i = 0; i < _inputSubsystems.Count; i++)
            {
                if (_inputSubsystems[i] != null)
                {
                    _inputSubsystems[i].trackingOriginUpdated -= OnSystemTrackingOriginUpdated;
                    _inputSubsystems[i].trackingOriginUpdated += OnSystemTrackingOriginUpdated;
                }
            }
        }

        private void UnsubscribeSystemRecenterEvent()
        {
            for (int i = 0; i < _inputSubsystems.Count; i++)
            {
                if (_inputSubsystems[i] != null)
                {
                    _inputSubsystems[i].trackingOriginUpdated -= OnSystemTrackingOriginUpdated;
                }
            }
            _inputSubsystems.Clear();
        }

        private void OnSystemTrackingOriginUpdated(XRInputSubsystem subsystem)
        {
            _systemRecenter.Notify(Time.frameCount, CanAutoRecenter);
        }

        private bool TryConsumeSystemRecenter()
        {
            if (mainCamera == null)
            {
                _systemRecenter.Reset();
                return false;
            }
            Transform head = mainCamera.transform;
            Vector3 position = head.position;
            Vector3 forward = head.forward;
            float yaw = Mathf.Atan2(forward.x, forward.z) * Mathf.Rad2Deg;
            return _systemRecenter.TryConsume(Time.unscaledTimeAsDouble, Time.frameCount, CanAutoRecenter,
                position.x, position.y, position.z, yaw);
        }

        private void HandleSystemRecenter()
        {
            if (qrLoginController != null && qrLoginController.IsOpen)
            {
                qrLoginController.RecenterModal();
            }
            else if (commentDrawer != null && commentDrawer.IsOpen)
            {
                commentDrawer.RecenterPanel();
            }
            else
            {
                WakeHud("system_recenter");
                RecenterScreen();
            }
        }

        private void OnDestroy()
        {
            _updates?.Dispose();
            _uiStack.Changed -= SyncPanelFocus;
            RestoreEyeScale();
            CancelImport();
            if (_boundDouyinSource != null)
            {
                _boundDouyinSource.AuthSessionExpired -= OnDouyinAuthSessionExpired;
                _boundDouyinSource.IdentityResolved -= OnDouyinIdentityResolved;
                _boundDouyinSource = null;
            }
            ResetTimeline();
            DisposeLiveSystem();
            if (rayInteractor != null)
            {
                rayInteractor.VideoSwipeRequested -= OnVideoSwipe;
                rayInteractor.VideoTapRequested -= OnVideoTap;
            }
            Application.lowMemory -= OnLowMemory;
            CancelPreload();
            DiscoveryImage.DeferDownloads = false;
            DiscoveryImage.ClearCache();
            UnsubscribeSystemRecenterEvent();
            _channelGuard?.CancelPendingCandidate();
            SaveCurrentProgress();
            if (hudVisibility != null) hudVisibility.VisibilityChanged -= OnHudVisibilityChanged;
            if (environmentController != null) environmentController.SceneOrEdgeChanged -= OnEnvironmentOrEdgeChanged;
            PhotonFrostedGlassFeature.IsHudLayerVisible = true;
            PhotonFrostedGlassFeature.IsModalLayerVisible = true;
            PhotonFrostedGlassFeature.IsPointerOnlyVisible = false;
            if (videoCompositionController != null) videoCompositionController.StateChanged -= OnVideoSamplingPathChanged;
            if (videoBackend != null) videoBackend.RenderTextureChanged -= OnRenderTextureChanged;
            DisposeDepth3D();
            DisposeMatting();
            DisposeDisplaySystems();
            if (_session != null)
            {
                _session.BeforeSwitchHandover -= OnBeforeSwitchHandover;
                _session.Dispose();
                _session = null;
            }
        }
    }
}
