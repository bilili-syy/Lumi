using System;
using PhotonVR.Core;
using UnityEngine;

namespace PhotonVR.Rendering
{
    /// <summary>
    /// Smoothly adapts floating screen geometry (fixed center!) across 9:16, 16:9, 1:1, and rotated videos,
    /// synchronizing both SpatialVideoScreen and the behind-screen AmbientEdgeGlow backdrop quad.
    /// </summary>
    public sealed class SpatialScreenController : MonoBehaviour
    {
        private static readonly int PropMainTex = Shader.PropertyToID("_MainTex");
        private static readonly int PropAspectRatio = Shader.PropertyToID("_AspectRatio");
        private static readonly int PropCornerRadius = Shader.PropertyToID("_CornerRadius");
        private static readonly int PropFeatherWidth = Shader.PropertyToID("_FeatherWidth");
        private static readonly int PropMarginNorm = Shader.PropertyToID("_MarginNorm");
        private static readonly int PropRotationDeg = Shader.PropertyToID("_RotationDeg");
        private static readonly int PropFlipY = Shader.PropertyToID("_FlipY");
        private static readonly int PropFadeAlpha = Shader.PropertyToID("_FadeAlpha");
        private static readonly int PropBrightness = Shader.PropertyToID("_Brightness");
        private static readonly int PropSharpness = Shader.PropertyToID("_Sharpness");
        private static readonly int PropEdgeSoftness = Shader.PropertyToID("_EdgeSoftness");
        private static readonly int PropTintColor = Shader.PropertyToID("_TintColor");
        private static readonly int PropSpinnerAlpha = Shader.PropertyToID("_SpinnerAlpha");
        private static readonly int PropDepthTex = Shader.PropertyToID("_DepthTex");
        private static readonly int PropMatteTex = Shader.PropertyToID("_MatteTex");
        private static readonly int PropReliefTex = Shader.PropertyToID("_PortraitReliefTex");
        private static readonly int PropReliefDiopter = Shader.PropertyToID("_PortraitReliefDiopter");
        private static readonly int PropReliefMeters = Shader.PropertyToID("_PortraitReliefMeters");
        private static readonly int PropMaxRecess = Shader.PropertyToID("_DepthMaxRecessMeters");
        private static readonly int PropEyeLocal = Shader.PropertyToID("_DepthEyeLocalPos");
        private static readonly int PropMatteStrength = Shader.PropertyToID("_MatteStrength");
        private static readonly int PropDepth2D3DStrength = Shader.PropertyToID("_Depth2D3DStrength");
        private static readonly int PropDepthConvergence = Shader.PropertyToID("_DepthConvergence");
        private static readonly int PropDepthRotated = Shader.PropertyToID("_DepthRotated");
        private static readonly int PropDepthDebugView = Shader.PropertyToID("_DepthDebugView");

        [Header("Scene References")]
        [SerializeField] private Transform screenQuadTransform;
        [SerializeField] private Transform glowQuadTransform;
        [SerializeField] private Material videoScreenMaterial;
        [SerializeField] private Material ambientGlowMaterial;
        [SerializeField] private SpatialCurvedMeshGenerator screenCurveMesh;
        [SerializeField] private SpatialCurvedMeshGenerator glowCurveMesh;
        [SerializeField] private Transform snapshotQuadTransform;
        [SerializeField] private Material snapshotScreenMaterial;
        [SerializeField] private SpatialCurvedMeshGenerator snapshotCurveMesh;
        [SerializeField] private GameObject subtleLoadingRoot;
        [SerializeField] private Transform loadingCardTransform;
        [SerializeField] private Material loadingCardMaterial;
        [SerializeField] private SpatialCurvedMeshGenerator loadingCardCurveMesh;

        [Header("Dynamic Aspect-Aware HUD Anchors")]
        [SerializeField] private Transform topBarTransform;
        [SerializeField] private Transform leftBarTransform;
        [SerializeField] private Transform bottomDockTransform;
        [SerializeField] private Transform[] cornerHandleTransforms; // TL, TR, BL, BR
        [SerializeField] private PhotonVR.UI.SpatialDanmakuLayer danmakuLayer;

        [Header("Layout Parameters")]
        [SerializeField] private float referenceHeightMeters = 1.35f;
        [SerializeField] private float maxWidthMeters = 2.40f;
        [SerializeField] private float unifiedCornerRadiusNorm = 0.042f;
        [SerializeField] private float edgeFeatherWidthNorm = 0.042f; // R16: Photon default, picture-height units
        [SerializeField] private float glowMarginShortNorm = 0.24f;
        [SerializeField] private float resizeLerpSpeed = 10.0f;
        [SerializeField] private float theaterCurvatureDegrees = 26.0f;

        private float _currentAspect = 9f / 16f;
        private float _targetAspect = 9f / 16f;
        private float _currentRotDeg = 0f;
        private float _currentFlipY = 0f;
        private float _currentBrightness = 1.0f;
        private float _currentFadeAlpha = 1.0f;
        private float _currentCurvature = 0f;
        private float _targetCurvature = 0f;
        private float _userScaleMultiplier = 1.0f;
        private bool _isDragging;
        private bool _layoutDirty;
        private Renderer _screenQuadRenderer;
        private Vector3 _lastNotifiedWorldPos;
        private Quaternion _lastNotifiedWorldRot = Quaternion.identity;
        private bool _hasNotifiedPose;

        public event Action<bool> SwipePreviewChanged;
        public event Action LayoutUpdated;
        private readonly SpatialWindowLayoutMemory _layoutMemory = new SpatialWindowLayoutMemory();
        private readonly VideoTransitionState _transition = new VideoTransitionState();
        private RenderTexture _snapshotRt;
        private bool _hasPreCapturedSnapshot;
        private int _preCapturedDirection;
        private const int MaxSnapshotDim = 1080;

        public bool ReducedMotion
        {
            get { return _transition.ReducedMotion; }
            set { _transition.ReducedMotion = value; }
        }
        public bool IsTransitionActive { get { return _transition.Phase != VideoTransitionPhase.Idle; } }
        public bool IsSubtleLoadingVisible => subtleLoadingRoot != null && subtleLoadingRoot.activeSelf;
        public bool CanAcceptVideoSwipe
        {
            get
            {
                if (_transition.Phase == VideoTransitionPhase.Idle) return true;
                if (_transition.Phase != VideoTransitionPhase.WaitingForFirstFrame) return false;
                if (_transition.AnimProgress >= 0.85f) return true;
                return (_transition.Direction == 0 || _transition.ReducedMotion)
                    && _transition.WaitElapsedSeconds >= VideoTransitionState.ImmediateSwipeDurationSeconds * 0.85f;
            }
        }

        private const string PrefKeyNormalDist = "photonvr.layout.normalDist";
        private const string PrefKeyNormalScale = "photonvr.layout.normalScale";
        private const string PrefKeyNormalCurved = "photonvr.layout.normalCurved";

        public bool IsCurvedEnabled { get { return _targetCurvature > 1f; } }
        public float UserScaleMultiplier { get { return _userScaleMultiplier; } }
        public float CurrentAspect { get { return _currentAspect; } }
        public bool IsSwipePreviewActive { get { return _swipePreview; } }
        public Transform ScreenQuadTransform { get { return screenQuadTransform; } }
        public Material VideoScreenMaterial { get { return videoScreenMaterial; } }
        internal Material AmbientGlowMaterial => ambientGlowMaterial;
        public float CurrentCurvatureDegrees { get { return _currentCurvature; } }
        public float TargetCurvatureDegrees { get { return _targetCurvature; } }
        public float CurrentRotationDegrees { get { return _currentRotDeg; } }
        public bool CurrentFlipY { get { return _currentFlipY > 0.5f; } }
        public float CurrentBrightness { get { return _currentBrightness; } }
        public float CurrentCornerRadiusNorm { get { return unifiedCornerRadiusNorm; } }
        public float CurrentEdgeSoftness
        {
            get
            {
                return videoScreenMaterial != null && videoScreenMaterial.HasProperty(PropEdgeSoftness)
                    ? videoScreenMaterial.GetFloat(PropEdgeSoftness)
                    : 0.0018f;
            }
        }
        public float CurrentSharpness
        {
            get
            {
                return videoScreenMaterial != null && videoScreenMaterial.HasProperty(PropSharpness)
                    ? videoScreenMaterial.GetFloat(PropSharpness)
                    : 0.38f;
            }
        }
        public float CurrentFadeAlpha { get { return _currentFadeAlpha; } }

        /// <summary>
        /// Phase B hook: swaps ONLY the screen mesh renderer visibility/material while keeping
        /// the BoxCollider, raycast hits, swipe gestures, and HUD anchors untouched.
        /// </summary>
        public void SetScreenSurfacePresentation(bool rendererEnabled, Material overrideMaterial = null)
        {
            Renderer r = GetScreenQuadRenderer();
            if (r == null) return;
            Material targetMat = overrideMaterial != null ? overrideMaterial : videoScreenMaterial;
            if (targetMat != null && r.sharedMaterial != targetMat)
            {
                r.sharedMaterial = targetMat;
            }
            if (r.enabled != rendererEnabled)
            {
                r.enabled = rendererEnabled;
            }
        }

        /// <summary>
        /// Immediately restores the original SpatialVideoScreen material and enables the mesh renderer.
        /// </summary>
        public void RestoreDefaultScreenSurfacePresentation()
        {
            SetScreenSurfacePresentation(rendererEnabled: true, overrideMaterial: null);
        }

        private Renderer GetScreenQuadRenderer()
        {
            if (_screenQuadRenderer == null && screenQuadTransform != null)
            {
                _screenQuadRenderer = screenQuadTransform.GetComponent<Renderer>();
            }
            return _screenQuadRenderer;
        }

        private void NotifyLayoutUpdated()
        {
            _lastNotifiedWorldPos = transform.position;
            _lastNotifiedWorldRot = transform.rotation;
            _hasNotifiedPose = true;
            if (LayoutUpdated != null) LayoutUpdated();
        }

        private void SetSwipePreviewInternal(bool active)
        {
            if (_swipePreview == active) return;
            _swipePreview = active;
            if (SwipePreviewChanged != null) SwipePreviewChanged(active);
        }

        /// <summary>R18: the screen's current size in meters (for panels docked beside it).</summary>
        public Vector2 CurrentWorldSize
        {
            get
            {
                GetBaseSizeAtScaleOne(out float bw, out float bh);
                return new Vector2(bw, bh) * _userScaleMultiplier;
            }
        }
        public float EdgeFeatherWidth { get { return edgeFeatherWidthNorm; } }
        public SpatialWindowLayoutMemory LayoutMemory { get { return _layoutMemory; } }

        public void SetEdgeFeatherWidth(float shortEdgeFraction)
        {
            edgeFeatherWidthNorm = Mathf.Clamp(shortEdgeFraction, 0f, 0.12f);
            ApplyScaleImmediate(_currentAspect);
        }

        public bool IsDragging
        {
            get { return _isDragging; }
            set { _isDragging = value; }
        }

        public void Configure(
            Transform screenQuad,
            Transform glowQuad,
            Material screenMat,
            Material glowMat,
            SpatialCurvedMeshGenerator screenCurve = null,
            SpatialCurvedMeshGenerator glowCurve = null)
        {
            screenQuadTransform = screenQuad;
            _screenQuadRenderer = screenQuadTransform != null ? screenQuadTransform.GetComponent<Renderer>() : null;
            glowQuadTransform = glowQuad;
            videoScreenMaterial = screenMat;
            ambientGlowMaterial = glowMat;
            screenCurveMesh = screenCurve;
            glowCurveMesh = glowCurve;
            if (glowCurveMesh != null)
            {
                glowCurveMesh.SetHollowGlowRingMode(true);
            }
            ApplyScaleImmediate(_currentAspect);
        }

        public void ConfigureHudAnchors(
            Transform topBar,
            Transform leftBar,
            Transform bottomDock,
            Transform[] cornerHandles = null,
            PhotonVR.UI.SpatialDanmakuLayer danmaku = null)
        {
            topBarTransform = topBar;
            leftBarTransform = leftBar;
            bottomDockTransform = bottomDock;
            cornerHandleTransforms = cornerHandles;
            if (danmaku != null) danmakuLayer = danmaku;
            if (glowCurveMesh != null)
            {
                glowCurveMesh.SetHollowGlowRingMode(true);
            }
            ApplyScaleImmediate(_currentAspect);
        }

        private void Awake()
        {
            // Runtime fades, textures and scene calibration must never be serialized into
            // the shared material assets when exiting Editor Play Mode.
            if (screenQuadTransform != null)
            {
                _screenQuadRenderer = screenQuadTransform.GetComponent<Renderer>();
                if (_screenQuadRenderer != null) videoScreenMaterial = _screenQuadRenderer.material;
            }
            if (snapshotQuadTransform != null) snapshotScreenMaterial = snapshotQuadTransform.GetComponent<Renderer>().material;
            if (loadingCardTransform != null) loadingCardMaterial = loadingCardTransform.GetComponent<Renderer>().material;
            if (subtleLoadingRoot != null)
            {
                var loaderText = subtleLoadingRoot.GetComponentInChildren<UnityEngine.UI.Text>(true);
                if (loaderText != null) PhotonVR.UI.SpatialFontUtility.ApplyChineseFont(loaderText);
            }
            if (glowQuadTransform != null) ambientGlowMaterial = glowQuadTransform.GetComponent<Renderer>().material;
            _transition.ImmediateCardSwipe = true;
            LoadPersistedNormalLayout();
            if (glowCurveMesh != null)
            {
                glowCurveMesh.SetHollowGlowRingMode(true);
            }
            ApplyScaleImmediate(_currentAspect);
        }

        private void LoadPersistedNormalLayout()
        {
            if (PlayerPrefs.HasKey(PrefKeyNormalDist))
            {
                _layoutMemory.RecordNormalDistance(PlayerPrefs.GetFloat(PrefKeyNormalDist, SpatialWindowLayoutMemory.DefaultDistanceMeters));
            }
            if (PlayerPrefs.HasKey(PrefKeyNormalScale))
            {
                float savedScale = PlayerPrefs.GetFloat(PrefKeyNormalScale, 1.0f);
                _layoutMemory.RecordNormalScale(savedScale);
                _userScaleMultiplier = _layoutMemory.NormalScale;
            }
            if (PlayerPrefs.HasKey(PrefKeyNormalCurved))
            {
                bool savedCurved = PlayerPrefs.GetInt(PrefKeyNormalCurved, 0) == 1;
                _layoutMemory.RecordNormalCurved(savedCurved);
                _targetCurvature = savedCurved ? theaterCurvatureDegrees : 0f;
                _currentCurvature = _targetCurvature;
            }
        }

        private void SavePersistedNormalLayout()
        {
            if (_layoutMemory.IsImmersiveTemporary) return;
            PlayerPrefs.SetFloat(PrefKeyNormalDist, _layoutMemory.NormalDistanceMeters);
            PlayerPrefs.SetFloat(PrefKeyNormalScale, _layoutMemory.NormalScale);
            PlayerPrefs.SetInt(PrefKeyNormalCurved, _layoutMemory.NormalCurved ? 1 : 0);
            PlayerPrefs.Save();
        }

        public void SetProjectionCurve(bool? curved)
        {
            _targetCurvature = (curved ?? _layoutMemory.NormalCurved) && !IsDocked ? theaterCurvatureDegrees : 0f;
        }

        public void SetCurvedEnabled(bool curved)
        {
            _targetCurvature = curved ? theaterCurvatureDegrees : 0f;
            _layoutMemory.RecordNormalCurved(curved);
            SavePersistedNormalLayout();
            NotifyLayoutUpdated();
        }

        public bool ToggleCurved()
        {
            SetCurvedEnabled(!IsCurvedEnabled);
            return IsCurvedEnabled;
        }

        // ---- R17: docking into a scene's wall mount (家庭影院) ----
        private Transform _dockAnchor;
        private float _dockMaxW, _dockMaxH;
        private Vector3 _undockPos;
        private Quaternion _undockRot = Quaternion.identity;
        private float _undockScale = 1f;
        private float _undockCurvature;
        public bool IsDocked { get { return _dockAnchor != null; } }

        public void DockTo(Transform anchor, float maxWidth, float maxHeight)
        {
            if (anchor == null) { Undock(); return; }
            if (_dockAnchor == null)
            {
                _undockPos = transform.position;
                _undockRot = transform.rotation;
                _undockScale = _userScaleMultiplier;
                _undockCurvature = _targetCurvature;
            }
            _dockAnchor = anchor;
            _dockMaxW = Mathf.Max(0.2f, maxWidth);
            _dockMaxH = Mathf.Max(0.2f, maxHeight);
            _targetCurvature = 0f;
            SnapToDock();
            Debug.Log("[PhotonR17] Docked to " + anchor.name + " max=" + _dockMaxW.ToString("F2") + "x" + _dockMaxH.ToString("F2"));
        }

        public void Undock()
        {
            if (_dockAnchor == null) return;
            _dockAnchor = null;
            _targetCurvature = _undockCurvature;
            transform.SetPositionAndRotation(_undockPos, _undockRot);
            _userScaleMultiplier = Mathf.Clamp(_undockScale, SpatialWindowLayoutMemory.MinScale, SpatialWindowLayoutMemory.MaxScale);
            ApplyScaleImmediate(_currentAspect);
            Debug.Log("[PhotonR17] Undocked");
        }

        private float DockFitScale()
        {
            GetBaseSizeAtScaleOne(out float bw, out float bh);
            return Mathf.Min(_dockMaxW / Mathf.Max(bw, 0.01f), _dockMaxH / Mathf.Max(bh, 0.01f));
        }

        private void SnapToDock()
        {
            if (_dockAnchor == null) return;
            transform.SetPositionAndRotation(_dockAnchor.position, _dockAnchor.rotation);
            _userScaleMultiplier = DockFitScale();
            ApplyScaleImmediate(_currentAspect);
        }

        private void MaintainDock()
        {
            if (_dockAnchor == null) return;
            if ((transform.position - _dockAnchor.position).sqrMagnitude > 1e-8f || Quaternion.Angle(transform.rotation, _dockAnchor.rotation) > 0.01f)
                transform.SetPositionAndRotation(_dockAnchor.position, _dockAnchor.rotation);
            float fit = DockFitScale();
            if (Mathf.Abs(fit - _userScaleMultiplier) > 0.0005f)
            {
                _userScaleMultiplier = fit;
                _layoutDirty = true;
            }
        }

        public void AdjustUserScale(float delta)
        {
            SetUserScale(_userScaleMultiplier + delta);
        }

        public void SetVideoTexture(Texture tex)
        {
            if (videoScreenMaterial != null && tex != null)
            {
                videoScreenMaterial.SetTexture(PropMainTex, tex);
            }
        }

        private bool _portraitMatteVisible;

        private bool _depthVisible, _debugPreview, _denseActive;
        public bool Is3DDisplacementActive => !PanoramaActive && _layout < VideoStereoLayout.SideBySide &&
            !_debugPreview && (_portraitMatteVisible || _depthVisible);

        public void SetPortraitMattingVisuals(Texture matteTex, float strength, Texture reliefTex = null, float reliefMeters = 0f)
        {
            if (videoScreenMaterial == null || !videoScreenMaterial.HasProperty(PropMatteStrength)) return;
            videoScreenMaterial.SetTexture(PropMatteTex, matteTex != null ? matteTex : Texture2D.whiteTexture);
            videoScreenMaterial.SetFloat(PropMatteStrength, matteTex != null ? Mathf.Clamp01(strength) : 0f);
            // The hollow ambilight ring would otherwise outline the discarded video rectangle.
            _portraitMatteVisible = matteTex != null && strength > 0.001f;
            bool hasRelief = _portraitMatteVisible && reliefTex != null;
            videoScreenMaterial.SetTexture(PropReliefTex, hasRelief ? reliefTex : Texture2D.blackTexture);
            // At 2.26 m the full-height dome projects 48 cm forward, independent of ZipDepth.
            videoScreenMaterial.SetFloat(PropReliefDiopter, hasRelief ? 0.12f * Mathf.Clamp01(strength) : 0f);
            videoScreenMaterial.SetFloat(PropReliefMeters, hasRelief ? Mathf.Clamp(reliefMeters, 0f, 0.52f) : 0f);
            if (glowQuadTransform != null) glowQuadTransform.gameObject.SetActive(!PanoramaActive && !_portraitMatteVisible);
        }

        public void SetDepth3DVisuals(Texture depthTex, float strength, float convergence, bool rotated, int debugView)
        {
            if (videoScreenMaterial == null) return;
            _depthVisible = depthTex != null && strength > 0.0005f;
            _debugPreview = debugView > 0;
            if (videoScreenMaterial.HasProperty(PropDepthTex))
            {
                videoScreenMaterial.SetTexture(PropDepthTex, depthTex != null ? depthTex : Texture2D.grayTexture);
            }
            if (videoScreenMaterial.HasProperty(PropDepth2D3DStrength))
            {
                videoScreenMaterial.SetFloat(PropDepth2D3DStrength, Mathf.Clamp(strength, 0f, 1.5f));
            }
            if (videoScreenMaterial.HasProperty(PropDepthConvergence))
            {
                videoScreenMaterial.SetFloat(PropDepthConvergence, Mathf.Clamp01(convergence));
            }
            if (videoScreenMaterial.HasProperty(PropDepthRotated))
            {
                videoScreenMaterial.SetFloat(PropDepthRotated, rotated ? 1f : 0f);
            }
            if (videoScreenMaterial.HasProperty(PropDepthDebugView))
            {
                videoScreenMaterial.SetFloat(PropDepthDebugView, Mathf.Clamp(debugView, 0, 2));
            }
        }

        public void ConfigureTransitionLayer(
            Transform snapshotQuad,
            Material snapshotMat,
            SpatialCurvedMeshGenerator snapshotCurve,
            GameObject loadingRoot,
            Transform loadingCard = null,
            Material loadingCardMat = null,
            SpatialCurvedMeshGenerator loadingCardCurve = null)
        {
            snapshotQuadTransform = snapshotQuad;
            snapshotScreenMaterial = snapshotMat;
            snapshotCurveMesh = snapshotCurve;
            subtleLoadingRoot = loadingRoot;
            loadingCardTransform = loadingCard;
            loadingCardMaterial = loadingCardMat;
            loadingCardCurveMesh = loadingCardCurve;
            _transition.ImmediateCardSwipe = true;
            if (snapshotQuadTransform != null) snapshotQuadTransform.gameObject.SetActive(false);
            if (subtleLoadingRoot != null) subtleLoadingRoot.SetActive(false);
            if (loadingCardTransform != null) loadingCardTransform.gameObject.SetActive(false);
        }

        private RenderTexture _spareSnapshot;
        private static readonly int PropTransitionVisibility = Shader.PropertyToID("_TransitionVisibility");
        private float _outgoingHeight;
        private float _incomingHeight;
        private float _directionKickOffset;
        private float _directionKickVelocity;
        private bool _swipePreview;
        private float _handoverFraction, _handoverSpeed, _previewSpeed;

        public void PreviewSwipe(float fraction, float velocity = 0f)
        {
            if (!CanAcceptVideoSwipe || ReducedMotion) return;
            SetSwipePreviewInternal(true);
            _previewSpeed = velocity;
            GetCurrentSizeMeters(out _, out float height);
            _directionKickVelocity = 0;
            _directionKickOffset = fraction * height;
            Vector3 offset = Vector3.up * _directionKickOffset;
            SetLiveOffset(offset);
        }

        private void SetLiveOffset(Vector3 offset)
        {
            if (screenQuadTransform != null) screenQuadTransform.localPosition = offset;
            if (glowQuadTransform != null) glowQuadTransform.localPosition = offset;
            if (danmakuLayer != null) danmakuLayer.transform.localPosition = offset;
            if (loadingCardTransform != null && loadingCardTransform.gameObject.activeSelf)
            {
                Vector3 p = loadingCardTransform.localPosition;
                float baseY = _transition.Phase != VideoTransitionPhase.Idle ? _transition.IncomingOffsetFrac * _incomingHeight : 0f;
                loadingCardTransform.localPosition = new Vector3(offset.x, baseY + offset.y, p.z);
            }
        }

        public void EndSwipePreview() => SetSwipePreviewInternal(false);
        private float _hudDistanceScale = 1.25f;

        public void SetBrightness(float value)
        {
            value = Mathf.Clamp(value, .15f, 1.5f);
            _currentBrightness = value;
            if (videoScreenMaterial != null) videoScreenMaterial.SetFloat(PropBrightness, value);
            if (snapshotScreenMaterial != null) snapshotScreenMaterial.SetFloat(PropBrightness, value);
            NotifyLayoutUpdated();
        }

        /// <summary>
        /// Round 4 Q2: Provides 1-frame tactile vertical direction impulse upon swipe acceptance
        /// without pushing the screen away during download/prepare wait.
        /// </summary>
        public void TriggerImmediateDirectionKick(int direction)
        {
            if (_swipePreview || ReducedMotion || direction == 0) return;
            _directionKickOffset = Mathf.Clamp(direction, -1, 1) * 0.036f;
            _directionKickVelocity = 0f;
        }

        /// <summary>
        /// Round 4 Q4: Gently scales Top/Bottom HUD chrome with viewing distance (0.95m..3.40m)
        /// so angular readability remains crisp at far distances without crowding video at close range.
        /// </summary>
        public void UpdateHudDistanceScale(Transform viewer)
        {
            if (viewer == null || topBarTransform == null || bottomDockTransform == null) return;
            float dist = Vector3.Distance(viewer.position, transform.position);
            // UIParent uses a scale of 1.25 at a viewing distance of 2.5 metres.
            float targetScale = Mathf.Clamp(dist * .5f, .5f, 1.7f);
            if (Mathf.Abs(targetScale - _hudDistanceScale) > 0.015f)
            {
                _hudDistanceScale = targetScale;
                GetCurrentSizeMeters(out float width, out float height);
                PlacePlayerBars(width*.5f, height*.5f);
            }
        }

        /// <summary>
        /// Round 3 Stage D + Round 4 Q1.4: Captures last visible video frame directly on GPU (zero CPU ReadPixels, capped <=1080p)
        /// BEFORE VideoPlayer stops or swaps textures, preserving outgoing clip's own aspect/rotation/feather!
        /// On rapid multi-swipes where the intermediate target never rendered, preserves the existing valid snapshot!
        /// </summary>
        public void CaptureOutgoingGpuSnapshot(Texture liveVideoTexture, bool hasRenderedFrame, int direction)
        {
            _preCapturedDirection = direction;
            GetCurrentSizeMeters(out _, out _outgoingHeight);
            _handoverFraction = _swipePreview ? Mathf.Clamp01(direction * _directionKickOffset / Mathf.Max(.1f,_outgoingHeight)) : 0f;
            _handoverSpeed = _swipePreview ? direction * _previewSpeed : 0f;
            SetSwipePreviewInternal(false);
            _directionKickOffset = _directionKickVelocity = 0f;
            _incomingHeight = _outgoingHeight;
            if (!hasRenderedFrame || liveVideoTexture == null || snapshotQuadTransform == null || snapshotScreenMaterial == null)
            {
                // In ImmediateCardSwipe mode (Douyin-style), once the old video has swiped away to the loading card,
                // never resurrect the stale already-exited snapshot on rapid A->B->C swipes!
                if (!_transition.ImmediateCardSwipe && _transition.HasSnapshot && _snapshotRt != null && snapshotQuadTransform != null && snapshotQuadTransform.gameObject.activeSelf)
                {
                    _hasPreCapturedSnapshot = true;
                }
                else
                {
                    _hasPreCapturedSnapshot = false;
                }
                return;
            }
            _hasPreCapturedSnapshot = false;

            int srcW = Mathf.Max(16, liveVideoTexture.width);
            int srcH = Mathf.Max(16, liveVideoTexture.height);
            int maxDim = Mathf.Max(srcW, srcH);
            int dstW = srcW;
            int dstH = srcH;
            if (maxDim > MaxSnapshotDim)
            {
                float scale = (float)MaxSnapshotDim / maxDim;
                dstW = Mathf.Max(16, Mathf.RoundToInt(srcW * scale));
                dstH = Mathf.Max(16, Mathf.RoundToInt(srcH * scale));
            }

            // Keep the last two sizes hot for portrait/landscape alternation.
            if (_spareSnapshot != null && _spareSnapshot.width == dstW && _spareSnapshot.height == dstH)
                (_snapshotRt, _spareSnapshot) = (_spareSnapshot, _snapshotRt);
            if (_snapshotRt == null || _snapshotRt.width != dstW || _snapshotRt.height != dstH)
            {
                if (_spareSnapshot != null) Destroy(_spareSnapshot);
                _spareSnapshot = _snapshotRt;
                _snapshotRt = new RenderTexture(dstW, dstH, 0, RenderTextureFormat.ARGB32)
                {
                    name = "VideoTransitionSnapshot_RT",
                    wrapMode = TextureWrapMode.Clamp,
                    filterMode = FilterMode.Bilinear,
                    useMipMap = false,
                    autoGenerateMips = false
                };
                _snapshotRt.Create();
            }

            Graphics.Blit(liveVideoTexture, _snapshotRt);
            GetCurrentSizeMeters(out float outW, out float outH);

            if (snapshotCurveMesh != null)
            {
                snapshotCurveMesh.UpdateMetricScreen(outW, outH, _currentCurvature);
            }
            snapshotScreenMaterial.SetTexture(PropMainTex, _snapshotRt);
            snapshotScreenMaterial.SetFloat(PropAspectRatio, _currentAspect);
            snapshotScreenMaterial.SetFloat("_StereoLayout", (float)_layout);
            snapshotScreenMaterial.SetFloat("_SwapEyes", videoScreenMaterial.GetFloat("_SwapEyes"));
            snapshotScreenMaterial.SetFloat(PropCornerRadius, unifiedCornerRadiusNorm);
            snapshotScreenMaterial.SetFloat(PropFeatherWidth, edgeFeatherWidthNorm);
            snapshotScreenMaterial.SetFloat(PropRotationDeg, _currentRotDeg);
            snapshotScreenMaterial.SetFloat(PropFlipY, _currentFlipY);
            snapshotScreenMaterial.SetFloat(PropFadeAlpha, 1f);

            snapshotQuadTransform.localScale = Vector3.one;
            snapshotQuadTransform.localPosition = new Vector3(0f, 0f, 0.002f);
            snapshotQuadTransform.gameObject.SetActive(!PanoramaActive);
            _hasPreCapturedSnapshot = true;
        }

        public void BeginSwitchTransition(long requestId, Texture liveFallbackTex, bool hasRenderedFrame)
        {
            if (!_hasPreCapturedSnapshot && hasRenderedFrame && liveFallbackTex != null)
            {
                CaptureOutgoingGpuSnapshot(liveFallbackTex, true, _preCapturedDirection);
            }
            bool snapped = _hasPreCapturedSnapshot;
            _hasPreCapturedSnapshot = false;

            _transition.BeginSwitch(requestId, _preCapturedDirection, snapped);
            _transition.ContinueDrag(_handoverFraction, _handoverSpeed);
            _handoverFraction = _handoverSpeed = 0f;
            _currentFadeAlpha = 0f;
            if (videoScreenMaterial != null)
            {
                videoScreenMaterial.SetFloat(PropFadeAlpha, 0f);
            }
            ApplyTransitionVisuals();
        }

        public bool NotifyTransitionFirstFrameReady(long requestId)
        {
            if (!_transition.NotifyTargetFirstFrameReady(requestId))
            {
                return false;
            }
            SetSwipePreviewInternal(false);
            _directionKickOffset = 0f;
            _directionKickVelocity = 0f;
            // Snap live quad to exact incoming aspect BEFORE fading in so there is zero texture stretch!
            _currentAspect = _targetAspect;
            GetCurrentSizeMeters(out _, out _incomingHeight);
            ApplyScaleImmediate(_currentAspect);
            ApplyTransitionVisuals();
            Debug.Log("[PhotonR3] TransitionReveal reqId=" + requestId + " dir=" + _transition.Direction + " reducedMotion=" + _transition.ReducedMotion + " hadSnapshot=" + _transition.HasSnapshot);
            return true;
        }

        public void CancelTransitionToLive()
        {
            _hasPreCapturedSnapshot = false;
            SetSwipePreviewInternal(false);
            _directionKickOffset = 0f;
            _directionKickVelocity = 0f;
            _transition.CancelToLive();
            ApplyTransitionVisuals();
        }

        private void ApplyTransitionVisuals()
        {
            bool active = _transition.Phase != VideoTransitionPhase.Idle;
            float dragY = (_transition.Phase == VideoTransitionPhase.WaitingForFirstFrame && (_swipePreview || _directionKickOffset != 0f))
                ? _directionKickOffset
                : 0f;

            float yIn = (active ? _transition.IncomingOffsetFrac * _incomingHeight : 0f) + dragY;
            if (danmakuLayer != null && !active) danmakuLayer.transform.localPosition = Vector3.zero;
            float zIn = active ? _transition.IncomingDepthOffsetMeters : 0f;
            float sIn = active ? _transition.IncomingScale : 1f;

            _currentFadeAlpha = active ? _transition.IncomingAlpha : 1f;
            if (videoScreenMaterial != null)
            {
                videoScreenMaterial.SetFloat(PropFadeAlpha, _currentFadeAlpha);
            }
            if (screenQuadTransform != null)
            {
                screenQuadTransform.localPosition = new Vector3(0f, yIn, zIn);
                screenQuadTransform.localScale = Vector3.one * sIn;
            }
            if (glowQuadTransform != null)
            {
                bool swipe = active && _transition.Direction != 0 && !ReducedMotion;
                bool outgoing = active && _transition.Phase == VideoTransitionPhase.WaitingForFirstFrame && _transition.HasSnapshot;
                if (ambientGlowMaterial != null)
                {
                    float visibility = !swipe ? 1f : outgoing ? _transition.OutgoingAlpha : _transition.IncomingAlpha;
                    ambientGlowMaterial.SetFloat(PropTransitionVisibility, visibility);
                }
                if (outgoing)
                {
                    float yOut = _transition.OutgoingOffsetFrac * _outgoingHeight;
                    float zOut = _transition.OutgoingDepthOffsetMeters + 0.004f;
                    glowQuadTransform.localPosition = new Vector3(0f, yOut, zOut);
                    glowQuadTransform.localScale = Vector3.one * _transition.OutgoingScale;
                }
                else if (active)
                {
                    // Glide in lockstep with incoming card
                    glowQuadTransform.localPosition = new Vector3(0f, yIn, zIn + 0.002f);
                    glowQuadTransform.localScale = Vector3.one * sIn;
                }
                else
                {
                    glowQuadTransform.localPosition = Vector3.zero;
                    glowQuadTransform.localScale = Vector3.one;
                }
            }
            if (snapshotQuadTransform != null)
            {
                bool showSnap = active && _transition.HasSnapshot && _transition.OutgoingAlpha > 0.005f;
                snapshotQuadTransform.gameObject.SetActive(showSnap && !PanoramaActive);
                if (showSnap)
                {
                    float yOut = _transition.OutgoingOffsetFrac * _outgoingHeight;
                    float zOut = 0.003f + _transition.OutgoingDepthOffsetMeters;
                    snapshotQuadTransform.localPosition = new Vector3(0f, yOut, zOut);
                    snapshotQuadTransform.localScale = Vector3.one * _transition.OutgoingScale;
                    if (snapshotScreenMaterial != null)
                    {
                        snapshotScreenMaterial.SetFloat(PropFadeAlpha, _transition.OutgoingAlpha);
                    }
                }
            }
            if (loadingCardTransform != null)
            {
                float phAlpha = active ? _transition.IncomingPlaceholderAlpha : 0f;
                bool showPh = phAlpha > 0.008f;
                loadingCardTransform.gameObject.SetActive(showPh && !PanoramaActive);
                if (showPh)
                {
                    loadingCardTransform.localPosition = new Vector3(0f, yIn, zIn + 0.0015f);
                    loadingCardTransform.localScale = Vector3.one * sIn;
                    if (loadingCardMaterial != null)
                    {
                        loadingCardMaterial.SetColor(PropTintColor, new Color(0.060f, 0.066f, 0.078f, 0.92f * phAlpha));
                        loadingCardMaterial.SetFloat(PropSpinnerAlpha, _transition.ShouldShowSubtleLoader ? 1f : 0f);
                    }
                }
            }
            if (subtleLoadingRoot != null)
            {
                bool showLoader = false; // R17: the spinner is drawn inside the loading card
                subtleLoadingRoot.SetActive(showLoader);
                if (showLoader)
                {
                    subtleLoadingRoot.transform.localPosition = new Vector3(0f, yIn, zIn - 0.022f);
                    subtleLoadingRoot.transform.localScale = Vector3.one * sIn;
                }
            }
        }

        private static void DestroySafe(UnityEngine.Object obj)
        {
            if (obj == null) return;
            if (Application.isPlaying) Destroy(obj);
            else DestroyImmediate(obj);
        }

        private void ReleaseSnapshotRt()
        {
            if (_snapshotRt != null)
            {
                _snapshotRt.Release();
                DestroySafe(_snapshotRt);
                _snapshotRt = null;
            }
        }

        private void OnDestroy()
        {
            RestoreDefaultScreenSurfacePresentation();
            ReleaseSnapshotRt();
            DestroySafe(_spareSnapshot);
            DestroySafe(videoScreenMaterial);
            DestroySafe(snapshotScreenMaterial);
            DestroySafe(loadingCardMaterial);
            DestroySafe(ambientGlowMaterial);
        }

        private int _encodedWidth, _encodedHeight;
        private float _pixelAspect;
        private VideoStereoLayout _layout;
        public bool PanoramaActive { get; private set; }

        public void SetProjection(bool panorama, VideoStereoLayout layout, bool swapEyes)
        {
            PanoramaActive = panorama;
            _layout = layout;
            if (screenQuadTransform != null) screenQuadTransform.gameObject.SetActive(!panorama);
            if (glowQuadTransform != null) glowQuadTransform.gameObject.SetActive(!panorama && !_portraitMatteVisible);
            if (panorama)
            {
                if (snapshotQuadTransform != null) snapshotQuadTransform.gameObject.SetActive(false);
                if (loadingCardTransform != null) loadingCardTransform.gameObject.SetActive(false);
            }
            if (videoScreenMaterial != null)
            {
                videoScreenMaterial.SetFloat("_StereoLayout", (float)layout);
                videoScreenMaterial.SetFloat("_SwapEyes", swapEyes ? 1 : 0);
            }
            SetVideoGeometry(_encodedWidth, _encodedHeight, (int)_currentRotDeg, _pixelAspect);
            ApplyScaleImmediate(_currentAspect);
        }

        public void SetVideoGeometry(int width, int height, int rotationDeg, float pixelAspect)
        {
            if (width <= 0 || height <= 0) return;
            float par = pixelAspect > 0.01f ? pixelAspect : 1.0f;
            int normRot = ((rotationDeg % 360) + 360) % 360;
            bool swap = normRot == 90 || normRot == 270;
            _encodedWidth = width; _encodedHeight = height; _pixelAspect = par;
            float eyeWidth = width * par * (_layout == VideoStereoLayout.SideBySide ? .5f : 1f);
            float eyeHeight = height * (_layout == VideoStereoLayout.TopBottom ? .5f : 1f);
            float effW = swap ? eyeHeight : eyeWidth;
            float effH = swap ? eyeWidth : eyeHeight;
            _targetAspect = Mathf.Clamp(effW / Mathf.Max(effH, 0.01f), 0.35f, 2.8f);
            _currentRotDeg = normRot;

            if (videoScreenMaterial != null)
            {
                videoScreenMaterial.SetFloat(PropRotationDeg, normRot);
            }
            NotifyLayoutUpdated();
        }

        public void SetFlipY(bool flipY)
        {
            _currentFlipY = flipY ? 1.0f : 0.0f;
            if (videoScreenMaterial != null)
            {
                videoScreenMaterial.SetFloat(PropFlipY, _currentFlipY);
            }
            NotifyLayoutUpdated();
        }

        public void GetBaseSizeAtScaleOne(out float baseW, out float baseH)
        {
            baseH = referenceHeightMeters;
            baseW = baseH * _currentAspect;
            if (baseW > maxWidthMeters)
            {
                baseW = maxWidthMeters;
                baseH = baseW / Mathf.Max(_currentAspect, 0.1f);
            }
        }

        public void GetCurrentSizeMeters(out float width, out float height)
        {
            GetBaseSizeAtScaleOne(out float bw, out float bh);
            width = bw * _userScaleMultiplier;
            height = bh * _userScaleMultiplier;
        }

        public void SetUserScale(float multiplier, bool savePrefs = true)
        {
            if (_dockAnchor != null) return; // R17: docked screens keep the wall size
            float clamped = Mathf.Clamp(multiplier, SpatialWindowLayoutMemory.MinScale, SpatialWindowLayoutMemory.MaxScale);
            if (Mathf.Abs(clamped - _userScaleMultiplier) < 0.0005f)
            {
                if (savePrefs) SavePersistedNormalLayout();
                return;
            }
            _userScaleMultiplier = clamped;
            _layoutMemory.RecordNormalScale(_userScaleMultiplier);
            if (savePrefs) SavePersistedNormalLayout();
            _layoutDirty = true;
            if (!_isDragging)
            {
                ApplyScaleImmediate(_currentAspect);
                _layoutDirty = false;
            }
        }

        public void CommitInteractiveLayout(Transform headTransform)
        {
            if (_layoutDirty)
            {
                ApplyScaleImmediate(_currentAspect);
                _layoutDirty = false;
            }
            _layoutMemory.RecordNormalScale(_userScaleMultiplier);
            if (headTransform != null)
            {
                float dist = Vector3.Distance(headTransform.position, transform.position);
                _layoutMemory.RecordNormalDistance(dist);
            }
            SavePersistedNormalLayout();
        }

        public void RecordCurrentDistanceFromHead(Transform headTransform)
        {
            if (headTransform == null) return;
            float dist = Vector3.Distance(headTransform.position, transform.position);
            _layoutMemory.RecordNormalDistance(dist);
            SavePersistedNormalLayout();
        }

        public void ResetToDefaultLayout(Transform headTransform)
        {
            if (_dockAnchor != null) { SnapToDock(); return; }
            _layoutMemory.EndTemporaryImmersive();
            _layoutMemory.ResetToDefault();
            _userScaleMultiplier = _layoutMemory.NormalScale;
            _targetCurvature = 0f;
            SavePersistedNormalLayout();
            ApplyScaleImmediate(_currentAspect);
            if (headTransform != null)
            {
                RecenterInFrontOf(headTransform, _layoutMemory.NormalDistanceMeters);
            }
        }

        public void RecenterInFrontOf(Transform headTransform, float distanceMeters = -1f)
        {
            if (_dockAnchor != null) { SnapToDock(); return; }
            if (headTransform == null) return;
            float useDist = distanceMeters > 0.2f ? distanceMeters : _layoutMemory.NormalDistanceMeters;
            useDist = Mathf.Clamp(useDist, SpatialWindowLayoutMemory.MinDistanceMeters, SpatialWindowLayoutMemory.MaxDistanceMeters);

            // Round 3 A2 + Detail #1: Seated & reclining posture-aware recenter (clamped pitch [-20°, +45°], zero roll!)
            Vector3 gaze = headTransform.forward;
            float fx, fy, fz, pitchDeg;
            SpatialWindowLayoutMemory.ComputePostureAwareForward(gaze.x, gaze.y, gaze.z, out fx, out fy, out fz, out pitchDeg);
            Vector3 postureForward = new Vector3(fx, fy, fz).normalized;

            transform.position = headTransform.position + postureForward * useDist;
            transform.rotation = Quaternion.LookRotation(postureForward, Vector3.up);
            NotifyLayoutUpdated();
            Debug.Log("[PhotonR3] PostureRecenter dist=" + useDist.ToString("F2") + " pitchDeg=" + pitchDeg.ToString("F1") + " scale=" + _userScaleMultiplier.ToString("F2"));
        }

        public void EnterImmersiveFraming(Transform headTransform, float distanceMeters = 2.24f)
        {
            if (_dockAnchor != null) { SnapToDock(); return; }
            if (headTransform == null) return;
            _layoutMemory.BeginTemporaryImmersive();

            // Prevent downward button-click pitch (looking down at Bottom More Menu!) from slamming the cinema screen
            // into the floor/sofa: keep the existing screen's horizontal direction if already within +-45 deg of the viewer,
            // otherwise align horizontally (pitch = 0 deg, or gentle upward pitch only if reclining > +12 deg).
            Vector3 headFlat = new Vector3(headTransform.forward.x, 0f, headTransform.forward.z);
            if (headFlat.sqrMagnitude < 0.001f) headFlat = Vector3.forward;
            headFlat.Normalize();

            Vector3 curToScreen = transform.position - headTransform.position;
            Vector3 curFlat = new Vector3(curToScreen.x, 0f, curToScreen.z);
            Vector3 targetFlat = (curFlat.sqrMagnitude > 0.04f && Vector3.Angle(headFlat, curFlat.normalized) <= 45f)
                ? curFlat.normalized
                : headFlat;

            float headPitchDeg = Mathf.Asin(Mathf.Clamp(headTransform.forward.y, -1f, 1f)) * Mathf.Rad2Deg;
            float cinemaPitchDeg = headPitchDeg > 12f ? Mathf.Clamp(headPitchDeg, 0f, 38f) : 0f;
            Quaternion yawRot = Quaternion.LookRotation(targetFlat, Vector3.up);
            Vector3 cinemaForward = (yawRot * Quaternion.Euler(-cinemaPitchDeg, 0f, 0f)) * Vector3.forward;

            float useDist = Mathf.Clamp(distanceMeters, 2.05f, 2.65f);
            transform.position = headTransform.position + cinemaForward * useDist;
            transform.rotation = Quaternion.LookRotation(cinemaForward, Vector3.up);

            // Compute proportional comfortable cinema scale within safe Quest 3 binocular FOV (~58 deg horizontal / ~46 deg vertical)
            float safeMaxW = 2f * useDist * Mathf.Tan(28f * Mathf.Deg2Rad);
            float safeMaxH = 2f * useDist * Mathf.Tan(22f * Mathf.Deg2Rad);
            float baseH = referenceHeightMeters;
            float baseW = Mathf.Min(baseH * _currentAspect, maxWidthMeters);
            baseH = baseW / Mathf.Max(_currentAspect, 0.1f);
            float fitScale = Mathf.Min(safeMaxW / Mathf.Max(baseW, 0.1f), safeMaxH / Mathf.Max(baseH, 0.1f));
            _userScaleMultiplier = Mathf.Clamp(fitScale, 1.10f, 1.38f);
            ApplyScaleImmediate(_currentAspect);
            Debug.Log("[PhotonR3] EnterImmersiveFraming dist=" + useDist.ToString("F2") + " pitchDeg=" + cinemaPitchDeg.ToString("F1") + " scale=" + _userScaleMultiplier.ToString("F2"));
        }

        public void RestoreTransformAndScale(Vector3 worldPos, Quaternion worldRot, float scaleMultiplier)
        {
            _layoutMemory.EndTemporaryImmersive();
            transform.position = worldPos;
            transform.rotation = worldRot;
            _userScaleMultiplier = Mathf.Clamp(scaleMultiplier, SpatialWindowLayoutMemory.MinScale, SpatialWindowLayoutMemory.MaxScale);
            ApplyScaleImmediate(_currentAspect);
        }

        private void UpdateDisplacement()
        {
            bool active = Is3DDisplacementActive;
            if (_denseActive != active)
            {
                screenCurveMesh?.SetDenseReliefMode(active);
                _denseActive = active;
            }
            if (!active || videoScreenMaterial == null || screenQuadTransform == null) return;
            Camera camera = Camera.main;
            Vector3 eye = camera != null ? screenQuadTransform.InverseTransformPoint(camera.transform.position)
                : new Vector3(0f, 0f, -2f);
            eye.z = Mathf.Min(-0.45f, eye.z);
            videoScreenMaterial.SetVector(PropEyeLocal, eye);
            // The home-theater display sits just 15 mm in front of the glass.
            videoScreenMaterial.SetFloat(PropMaxRecess, IsDocked ? 0.008f : SpatialCurvedMeshGenerator.MaxRecessMeters);
        }

        private void LateUpdate()
        {
            PhotonFeatherState.Tick(Time.unscaledDeltaTime);
            if (_dockAnchor != null) MaintainDock();
            if (_depthVisible || _portraitMatteVisible || _denseActive) UpdateDisplacement();
            // A slow native decode tick should not consume the entire visual transition.
            float motionDt = Mathf.Min(Time.unscaledDeltaTime, 1f / 40f);
            if (!_swipePreview && _directionKickOffset != 0f)
            {
                _directionKickOffset = Mathf.SmoothDamp(_directionKickOffset, 0f, ref _directionKickVelocity, 0.08f, 2.0f, Time.unscaledDeltaTime);
                if (Mathf.Abs(_directionKickOffset) <= 0.0004f) _directionKickOffset = 0f;
                if (_transition.Phase == VideoTransitionPhase.Idle && screenQuadTransform != null)
                {
                    SetLiveOffset(Vector3.up * _directionKickOffset);
                }
            }

            if (_isDragging)
            {
                // Stage C: Coalesce continuous corner/two-hand scale mesh updates to AT MOST ONCE per frame!
                if (_layoutDirty)
                {
                    ApplyScaleImmediate(_currentAspect);
                    _layoutDirty = false;
                }
                if (_transition.Phase != VideoTransitionPhase.Idle)
                {
                    _transition.Tick(motionDt);
                    ApplyTransitionVisuals();
                }
                if (!_hasNotifiedPose ||
                    (transform.position - _lastNotifiedWorldPos).sqrMagnitude > 1e-8f ||
                    Quaternion.Angle(transform.rotation, _lastNotifiedWorldRot) > 0.01f)
                {
                    NotifyLayoutUpdated();
                }
                return;
            }

            bool dirty = _layoutDirty;
            // Do not morph aspect prematurely while waiting for the next clip's first frame;
            // NotifyTransitionFirstFrameReady snaps aspect cleanly at the exact reveal moment!
            if (_transition.Phase != VideoTransitionPhase.WaitingForFirstFrame && Mathf.Abs(_currentAspect - _targetAspect) > 0.001f)
            {
                float t = 1f - Mathf.Exp(-resizeLerpSpeed * Time.unscaledDeltaTime);
                _currentAspect = Mathf.Lerp(_currentAspect, _targetAspect, t);
                dirty = true;
            }

            if (Mathf.Abs(_currentCurvature - _targetCurvature) > 0.05f)
            {
                float t = 1f - Mathf.Exp(-8f * Time.unscaledDeltaTime);
                _currentCurvature = Mathf.Lerp(_currentCurvature, _targetCurvature, t);
                dirty = true;
            }

            if (dirty)
            {
                ApplyScaleImmediate(_currentAspect);
                _layoutDirty = false;
            }

            if (_transition.Phase != VideoTransitionPhase.Idle)
            {
                _transition.Tick(motionDt);
                ApplyTransitionVisuals();
            }

            if (!_hasNotifiedPose ||
                (transform.position - _lastNotifiedWorldPos).sqrMagnitude > 1e-8f ||
                Quaternion.Angle(transform.rotation, _lastNotifiedWorldRot) > 0.01f)
            {
                NotifyLayoutUpdated();
            }
        }

        private void PlacePlayerBars(float halfWidth, float halfHeight)
        {
            if (PanoramaActive) { halfWidth = .66f; halfHeight = .38f; }
            float scale = PanoramaActive ? 1f : _hudDistanceScale;
            if (topBarTransform != null)
            {
                topBarTransform.localScale = Vector3.one * scale;
                topBarTransform.localPosition = new Vector3(0, halfHeight + .081f * scale, -.004f);
            }
            if (leftBarTransform != null)
            {
                leftBarTransform.localScale = Vector3.one * scale;
                leftBarTransform.localPosition = new Vector3(-halfWidth - .14f * scale, 0, -.004f);
            }
            if (bottomDockTransform != null)
            {
                bottomDockTransform.localScale = Vector3.one * scale;
                bottomDockTransform.localPosition = new Vector3(0, -halfHeight - .06f * scale, -.004f);
            }
        }

        private void ApplyScaleImmediate(float aspect)
        {
            GetCurrentSizeMeters(out float w, out float h);

            // R4: BOTH video screen AND hollow glow ring are built in exact local meters (scale = 1, Z = 0)
            // using the IDENTICAL cylindrical radius R = w / radTotal -> 0.0mm curved depth offset!
            if (screenQuadTransform != null)
            {
                screenQuadTransform.localScale = Vector3.one;
                screenQuadTransform.localPosition = Vector3.zero;
                BoxCollider bc = screenQuadTransform.GetComponent<BoxCollider>();
                if (bc != null)
                {
                    bc.size = new Vector3(w, h, 0.03f);
                }
            }
            if (screenCurveMesh != null)
            {
                screenCurveMesh.UpdateMetricScreen(w, h, _currentCurvature);
            }

            if (glowQuadTransform != null)
            {
                glowQuadTransform.localScale = Vector3.one;
                glowQuadTransform.localPosition = Vector3.zero;
            }
            if (glowCurveMesh != null)
            {
                glowCurveMesh.UpdatePerimeterRing(w, h, glowMarginShortNorm, _currentCurvature, edgeFeatherWidthNorm);
            }
            if (loadingCardCurveMesh != null)
            {
                loadingCardCurveMesh.UpdateMetricScreen(w, h, _currentCurvature);
            }
            if (loadingCardMaterial != null)
            {
                loadingCardMaterial.SetFloat(PropAspectRatio, aspect);
                loadingCardMaterial.SetFloat(PropCornerRadius, unifiedCornerRadiusNorm);
            }
            if (danmakuLayer != null)
            {
                danmakuLayer.ConfigureViewport(w, h, _currentCurvature);
            }
            if (_swipePreview) SetLiveOffset(Vector3.up * _directionKickOffset);

            if (videoScreenMaterial != null)
            {
                videoScreenMaterial.SetFloat(PropAspectRatio, aspect);
                videoScreenMaterial.SetFloat(PropCornerRadius, unifiedCornerRadiusNorm);
                videoScreenMaterial.SetFloat(PropFeatherWidth, edgeFeatherWidthNorm);
            }
            if (ambientGlowMaterial != null)
            {
                ambientGlowMaterial.SetFloat(PropAspectRatio, aspect);
                ambientGlowMaterial.SetFloat(PropCornerRadius, unifiedCornerRadiusNorm);
                ambientGlowMaterial.SetFloat(PropFeatherWidth, Mathf.Max(edgeFeatherWidthNorm, 0.075f)); // R18: glow starts under the Photon feather
                ambientGlowMaterial.SetFloat(PropMarginNorm, glowMarginShortNorm);
            }

            // Reposition spatial HUD chrome smoothly outside the live video edges (zero overlap on 16:9 / 1:1 / 9:16!)
            float halfW = w * 0.5f;
            float halfH = h * 0.5f;
            PlacePlayerBars(halfW, halfH);

            // Stage C: Position 4 subtle corner handles cleanly at live video corners (matching curved Z if curved!)
            if (cornerHandleTransforms != null && cornerHandleTransforms.Length == 4)
            {
                float pad = 0.022f;
                float cx = halfW + pad;
                float cy = halfH + pad;
                float radTotal = _currentCurvature * Mathf.Deg2Rad;
                float cornerZ = -0.002f;
                float cornerX = cx;
                if (radTotal >= 0.002f)
                {
                    float cylR = w / radTotal;
                    float ang = cx / cylR;
                    cornerX = Mathf.Sin(ang) * cylR;
                    cornerZ -= cylR - Mathf.Cos(ang) * cylR;
                }
                if (cornerHandleTransforms[0] != null) cornerHandleTransforms[0].localPosition = new Vector3(-cornerX, cy, cornerZ);  // TopLeft
                if (cornerHandleTransforms[1] != null) cornerHandleTransforms[1].localPosition = new Vector3(cornerX, cy, cornerZ);   // TopRight
                if (cornerHandleTransforms[2] != null) cornerHandleTransforms[2].localPosition = new Vector3(-cornerX, -cy, cornerZ); // BottomLeft
                if (cornerHandleTransforms[3] != null) cornerHandleTransforms[3].localPosition = new Vector3(cornerX, -cy, cornerZ);  // BottomRight
            }

            NotifyLayoutUpdated();
        }
    }
}
