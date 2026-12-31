using System;
using System.Collections.Generic;
using PhotonVR.Core;
using PhotonVR.Rendering;
using PhotonVR.XR;
using UnityEngine;
using UnityEngine.XR;
using UnityEngine.XR.Hands;

namespace PhotonVR.UI
{
    /// <summary>
    /// Round 3 Stage C Dual-Hand Independent XR Spatial Interactor:
    /// - Tracks Left & Right controllers independently (separate poses, rays, trigger/grip edges, target ownership).
    /// - Single-hand Grip on video or Trigger/Grip on grab pill -> grab-point-anchored move + thumbstick depth.
    /// - Single-hand Trigger/Grip on any of the 4 subtle corner handles -> opposite-corner-pinned proportional scale.
    /// - Two-hand Grip -> proportional two-hand scale + center move (zero roll) + zero-jump single-hand handoff.
    /// - Plane-projected SeekBar scrub drag (preview during drag, single Seek() commit on release).
    /// - Preserves Round 1 wake-before-raycast, exclusive modal focus, and zero white borders at rest!
    /// </summary>
    [DefaultExecutionOrder(-20)]
    [RequireComponent(typeof(LineRenderer))]
    public sealed class SpatialRayInteractor : MonoBehaviour
    {
        private enum InteractionMode
        {
            None = 0,
            SingleHandMove = 1,
            CornerResize = 2,
            TwoHandScale = 3,
            SeekScrub = 4,
            VideoSwipe = 5,
            Panorama = 6
        }

        private struct HandState
        {
            public bool Trigger, Grip, Bare, WaitForRelease;
            public Ray FilteredRay;
            public float LastAimValidTime;

            public void ResetAfterLoss()
            {
                WaitForRelease |= Trigger || Grip;
                Trigger = Grip = false;
                FilteredRay = default;
                LastAimValidTime = -10f;
                // Preserve Bare so a returning pinch stays on the release side of hysteresis.
            }

            private bool UseReleaseThreshold => Bare && (Trigger || WaitForRelease);
            public bool IsPinchingByGap(float gap) => UseReleaseThreshold ? gap <= .040f : gap < .026f;

            public bool TryAim(bool valid, Ray current, float strength, float now, out Ray ray, out bool pinch)
            {
                if (valid)
                {
                    ray = FilteredRay = current;
                    LastAimValidTime = now;
                    pinch = strength >= (UseReleaseThreshold ? .42f : .72f);
                    return true;
                }
                // Only a real capture may bridge invalid aim. Never synthesize a release from stale strength.
                if (Bare && Trigger && now - LastAimValidTime <= .12f && FilteredRay.direction != Vector3.zero)
                {
                    ray = FilteredRay;
                    pinch = true;
                    return true;
                }
                ray = default;
                pinch = false;
                return false;
            }
        }

        private struct HandSample
        {
            public XRNode Node;
            public bool Valid;
            public InputDevice Device;
            public bool Bare;
            public Vector3 WorldPos;
            public Ray Ray;
            public bool TrigDown;
            public bool TrigHeld;
            public bool TrigUp;
            public bool GripDown;
            public bool GripHeld;
            public bool GripUp;
            public float StickY;
        }

        private static readonly InputFeatureUsage<Vector3> UsagePointerPosition = new InputFeatureUsage<Vector3>("PointerPosition");
        private static readonly InputFeatureUsage<Quaternion> UsagePointerRotation = new InputFeatureUsage<Quaternion>("PointerRotation");

        [SerializeField] private Camera mainCamera;
        [SerializeField] private SpatialScreenController screenController;
        [SerializeField] private SpatialWindowGrabBar defaultGrabBar;
        [SerializeField] private SpatialCornerHandle[] cornerHandles;
        [SerializeField] private float maxRayDistance = 9.0f;

        private LineRenderer _line;
        private Material _lineMat;
        private GameObject _reticleDot;
        private Material _reticleMat;
        private InputConflictResolver _conflictResolver;
        private SpatialHudVisibilityController _hudVisibility;
        private Transform _exclusiveModalRoot;
        private Action _onModalOutsideClick;
        private Transform _moreMenuRoot;
        private Action _onCloseMoreMenu;
        internal Func<bool> ConsumeOutsidePress { get; set; }
        private bool _swallowExternalButtons = true;
        private bool _swallowingMoreCloseTrigger;
        private bool _waitReleaseAfterTrackingLoss;
        private bool _paused, _focusLost;

        public bool IsVideoPressPending => _mode == InteractionMode.Panorama || (_mode == InteractionMode.VideoSwipe && !_gesture.HasEnteredDragPreview);
        public SpatialPanoramaDomeController Panorama { get; set; }
        private bool InPanorama => Panorama != null && Panorama.Active;
        private Vector3 _panoramaStart, _panoramaLast;
        private bool _rotating;
        private double _panoramaDown;

        public bool BeginPanoramaPress(Ray ray, XRNode hand)
        {
            if (!InPanorama || !Panorama.Covers(ray.direction) || IsDraggingActive || ToolsOpen || IsModalOpen() || screenController.IsTransitionActive) return false;
            _mode = InteractionMode.Panorama;
            _ownerHand = hand;
            _panoramaStart = _panoramaLast = ray.direction;
            _panoramaDown = Time.unscaledTimeAsDouble;
            _rotating = false;
            return true;
        }

        public void TrackPanoramaPress(Ray ray, bool released)
        {
            if (_mode != InteractionMode.Panorama) return;
            if (!InPanorama || ToolsOpen || IsModalOpen() || screenController.IsTransitionActive) { ForceCancelActiveInteraction(); return; }
            if (!_rotating && (ray.direction - _panoramaStart).sqrMagnitude > VideoSwipeGesture.TapMaxRadius * VideoSwipeGesture.TapMaxRadius) _rotating = true;
            if (_rotating)
            {
                Vector2 before = SpatialPanoramaDomeController.DirectionAngles(_panoramaLast);
                Vector2 now = SpatialPanoramaDomeController.DirectionAngles(ray.direction);
                Panorama.Rotate(new Vector2(Mathf.DeltaAngle(before.x, now.x), now.y - before.y));
                _panoramaLast = ray.direction;
            }
            if (!released) return;
            _mode = InteractionMode.None;
            if (!_rotating && Time.unscaledTimeAsDouble - _panoramaDown <= VideoSwipeGesture.TapMaxDurationSeconds) VideoTapRequested?.Invoke();
        }
        private bool ToolsOpen => _moreMenuRoot != null && _moreMenuRoot.gameObject.activeInHierarchy;
        private bool CornersAllowed => !ToolsOpen && !IsModalOpen() &&
            (_hudVisibility == null || !_hudVisibility.IsHiddenOrFadingOut);
        private readonly RaycastHit[] _cornerOverlaps = new RaycastHit[16];
        private Collider _lastNamedCollider;
        private string _lastNamedColliderName;

        private SpatialGlassButton _hoveredButton;
        private SpatialWindowGrabBar _hoveredGrabBar;
        private SpatialCornerHandle _hoveredCorner;

        private InteractionMode _mode = InteractionMode.None;
        private XRNode _ownerHand = XRNode.RightHand;
        private bool _startedByGrip;
        private SpatialWindowGrabBar _activeGrabBar;
        private SpatialSeekBar _activeSeekBar, _hoveredSeek;

        private void HoverSeek(SpatialSeekBar target)
        {
            if (_hoveredSeek == target) return;
            if (_hoveredSeek != null) _hoveredSeek.SetHovered(false);
            _hoveredSeek = target;
            if (target != null) target.SetHovered(true);
        }
        private Plane _seekPlane;
        private Plane _swipePlane;
        private Vector3 _swipeAnchor;
        private float _swipeHeight;
        private readonly VideoSwipeGesture _gesture = new VideoSwipeGesture();
        public event Action<int> VideoSwipeRequested;
        public event Action VideoTapRequested;

        public void PulseVideoTap()
        {
            SendHaptic(InputDevices.GetDeviceAtXRNode(_ownerHand), UiHaptics.Click);
        }

        // Corner resize state (opposite corner pinned in 3D space)
        private SpatialCornerHandle _activeCorner;
        private Plane _cornerPlane;
        private Vector3 _anchoredOppositeWorld;
        private Vector3 _cornerPlaneRight;
        private Vector3 _cornerPlaneUp;
        private float _cornerBaseW;
        private float _cornerBaseH;

        // Two-hand scale state
        private float _twoHandStartDist;
        private float _twoHandStartScale;
        private Vector3 _twoHandWindowOffset;

        private const float HiddenBarePointerAlpha = .45f;
        private float _pointerVisualAlpha = 1f;


        private XRNode _pointerHand = XRNode.RightHand;
        private HandState _rightState, _leftState;
        private readonly List<XRHandSubsystem> _handSubsystems = new List<XRHandSubsystem>(2);
        private XRHandSubsystem _hands;
        private float _nextHandProbe;
        internal XRNode PointerHand => _pointerHand;
        public bool IsUsingBareHandPointer { get; private set; }
        public bool HasVisiblePointerVisuals => (_line != null && _line.enabled) || (_reticleDot != null && _reticleDot.activeSelf);
        // Unlike the activity timer, these exclude bare-hand pinches and include idle tracked controllers.
        internal bool LeftControllerTracked { get; private set; }
        internal bool RightControllerTracked { get; private set; }
        private readonly List<InputDevice> _rightDevices = new List<InputDevice>();
        private readonly List<InputDevice> _leftDevices = new List<InputDevice>();
        private float _lastControllerActivityTime = -10f;

        public bool IsAnyTriggerHeld { get; private set; }
        public bool IsAnyGripHeld { get; private set; }
        public bool IsSeekDragging { get { return _mode == InteractionMode.SeekScrub; } }
        public bool IsDraggingActive { get { return _mode != InteractionMode.None; } }
        public bool IsInteracting { get { return _mode != InteractionMode.None || IsActiveComponent(_modalDragBar) || IsAnyTriggerHeld || IsAnyGripHeld; } }
        public bool IsHoveringInteractiveUi
        {
            get
            {
                return IsActiveComponent(_hoveredButton)
                    || IsActiveComponent(_hoveredGrabBar)
                    || (IsActiveComponent(_hoveredCorner) && CornersAllowed)
                    || IsActiveComponent(_hoveredSeek);
            }
        }
        public bool IsControllerActivelyDriving { get { return Time.unscaledTime - _lastControllerActivityTime <= 0.65f; } }
        public string LastHitObjectName { get; private set; }

        private static bool IsActiveComponent(Component c)
        {
            if (c == null || !c.gameObject.activeInHierarchy) return false;
            if (c is Behaviour b && !b.enabled) return false;
            return true;
        }

        public void Configure(
            Camera cam,
            SpatialScreenController screen,
            InputConflictResolver resolver,
            SpatialWindowGrabBar grabBar = null,
            SpatialHudVisibilityController hudVisibility = null,
            SpatialCornerHandle[] corners = null)
        {
            mainCamera = cam;
            screenController = screen;
            _conflictResolver = resolver;
            if (grabBar != null) defaultGrabBar = grabBar;
            if (hudVisibility != null) _hudVisibility = hudVisibility;
            if (corners != null) cornerHandles = corners;
        }

        public void SetExclusiveModalRoot(Transform modalRoot, Action onOutsideClick = null)
        {
            EndCommentCapture();
            _exclusiveModalRoot = modalRoot;
            _onModalOutsideClick = onOutsideClick;
            if (_modalDragBar != null)
            {
                _modalDragBar.EndDrag();
                _modalDragBar = null;
                _modalDragByGrip = false;
            }
            HoverSeek(null);
            UpdateHoveredButton(null);
            UpdateHoveredGrabBar(null);
            _hoveredCorner = null;
            UpdateCornerHints(false);
        }

        public void ConfigureMoreMenu(Transform moreMenuRoot, Action onCloseMoreMenu, bool swallowExternalButtons = true)
        {
            _moreMenuRoot = moreMenuRoot;
            _onCloseMoreMenu = onCloseMoreMenu;
            _swallowExternalButtons = swallowExternalButtons;
        }

        public void OnHudStartingManualHide()
        {
            HoverSeek(null);
            UpdateHoveredButton(null);
            UpdateHoveredGrabBar(null);
            _hoveredCorner = null;
            UpdateCornerHints(false);
        }

        public void OnHudFullyHidden()
        {
            HoverSeek(null);
            UpdateHoveredButton(null);
            UpdateHoveredGrabBar(null);
            if (_mode != InteractionMode.CornerResize && _mode != InteractionMode.TwoHandScale)
            {
                _hoveredCorner = null;
                UpdateCornerHints(false);
            }
            HidePointerVisuals();
        }

        public void SetPointerVisualAlpha(float alpha)
        {
            // Apply the floor to the final material colors as well as the HUD fade multiplier.
            float minimum = IsUsingBareHandPointer && _hudVisibility != null && _hudVisibility.IsHidden
                ? HiddenBarePointerAlpha : 0f;
            _pointerVisualAlpha = Mathf.Max(minimum, Mathf.Clamp01(alpha));
            if (_lineMat != null)
            {
                _lineMat.color = UiColor.WithAlpha(UiColor.Pointer, Mathf.Max(minimum, UiColor.Pointer.a * _pointerVisualAlpha));
            }
            if (_reticleMat != null)
            {
                _reticleMat.color = UiColor.WithAlpha(UiColor.Reticle, Mathf.Max(minimum, UiColor.Reticle.a * _pointerVisualAlpha));
            }
            if (_pointerVisualAlpha <= 0.005f && !IsModalOpen())
            {
                HidePointerVisuals();
            }
        }

        public void ForceCancelActiveInteraction()
        {
            EndCommentCapture();
            if (_mode == InteractionMode.VideoSwipe && _gesture.HasEnteredDragPreview && screenController != null) screenController.EndSwipePreview();
            if (_activeGrabBar != null)
            {
                _activeGrabBar.EndDrag();
                _activeGrabBar = null;
            }
            if (_activeSeekBar != null)
            {
                _activeSeekBar.CancelScrubDrag();
                _activeSeekBar = null;
            }
            if (_modalDragBar != null)
            {
                _modalDragBar.EndDrag();
                _modalDragBar = null;
                _modalDragByGrip = false;
            }
            if (screenController != null)
            {
                screenController.IsDragging = false;
                if (_mode == InteractionMode.SingleHandMove || _mode == InteractionMode.CornerResize ||
                    _mode == InteractionMode.TwoHandScale)
                    screenController.CommitInteractiveLayout(mainCamera != null ? mainCamera.transform : null);
            }
            _activeCorner = null;
            _mode = InteractionMode.None;
            _startedByGrip = false;
            if (_conflictResolver != null)
            {
                _conflictResolver.EndGrab();
                _conflictResolver.IsDraggingSeekOrWindow = false;
            }
            HoverSeek(null);
            UpdateHoveredButton(null);
            UpdateHoveredGrabBar(null);
            _hoveredCorner = null;
            UpdateCornerHints(false);
        }

        private void Awake()
        {
            gameObject.layer = PhotonFrostedGlassFeature.HudLayerIndex;
            _comments = GetComponent<SpatialCommentDrawer>();
            _line = GetComponent<LineRenderer>();
            _line.positionCount = 2;
            _line.startWidth = 0.0022f;
            _line.endWidth = 0.0009f;
            _line.useWorldSpace = true;
            _line.enabled = false;

            Shader unlit = Shader.Find("Universal Render Pipeline/Unlit");
            if (unlit != null)
            {
                _lineMat = new Material(unlit);
                _lineMat.color = UiColor.Pointer;
                _lineMat.renderQueue = UiLayer.Pointer;
                _line.sharedMaterial = _lineMat;

                _reticleDot = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                _reticleDot.name = "PhotonRayReticle";
                _reticleDot.layer = PhotonFrostedGlassFeature.HudLayerIndex;
                Destroy(_reticleDot.GetComponent<Collider>());
                _reticleDot.transform.localScale = Vector3.one * 0.014f;
                _reticleMat = new Material(unlit);
                _reticleMat.color = UiColor.Reticle;
                _reticleMat.renderQueue = UiLayer.Reticle;
                _reticleDot.GetComponent<MeshRenderer>().sharedMaterial = _reticleMat;
                _reticleDot.SetActive(false);
            }
        }

        private bool IsModalOpen()
        {
            return _exclusiveModalRoot != null && _exclusiveModalRoot.gameObject.activeInHierarchy;
        }

        private void HidePointerVisuals()
        {
            if (_line != null) _line.enabled = false;
            if (_reticleDot != null) _reticleDot.SetActive(false);
        }

        private void OnApplicationFocus(bool focused)
        {
            _focusLost = !focused;
            if (_focusLost) SuspendPointer();
        }

        private void OnApplicationPause(bool paused)
        {
            _paused = paused;
            if (paused) SuspendPointer();
        }

        private void OnDisable() => SuspendPointer();

        private void SuspendPointer()
        {
            LeftControllerTracked = RightControllerTracked = false;
            _leftState = _rightState = default;
            _waitReleaseAfterTrackingLoss = true;
            ClearLostPointer();
        }

        private void ClearLostPointer()
        {
            IsUsingBareHandPointer = IsAnyTriggerHeld = IsAnyGripHeld = false;
            LastHitObjectName = string.Empty;
            HidePointerVisuals();
            if (IsDraggingActive) _conflictResolver?.OnHandTrackingLost();
            if (IsDraggingActive || _modalDragBar != null || _commentCapture != null)
                ForceCancelActiveInteraction();
            else
                OnHudStartingManualHide();
        }

        private void Update()
        {
            if (_paused || _focusLost || !Application.isFocused) return;
            HandSample right = SampleHand(XRNode.RightHand, _rightDevices, ref _rightState);
            HandSample left = SampleHand(XRNode.LeftHand, _leftDevices, ref _leftState);

            LeftControllerTracked = left.Valid && !left.Bare;
            RightControllerTracked = right.Valid && !right.Bare;
            ProcessHands(left, right);
        }

        private void ProcessHands(HandSample left, HandSample right)
        {
            // Match the hand skins: either tracked controller takes priority over both bare hands.
            if (left.Valid && !left.Bare && right.Bare) right = default;
            if (right.Valid && !right.Bare && left.Bare) left = default;
            bool hasXr = right.Valid || left.Valid;
            bool anyTrigDown = (right.Valid && right.TrigDown) || (left.Valid && left.TrigDown);
            bool anyTrigHeld = (right.Valid && right.TrigHeld) || (left.Valid && left.TrigHeld);
            bool anyGripHeld = (right.Valid && right.GripHeld) || (left.Valid && left.GripHeld);

            HandSample primary;
            HandSample previousOwner = _pointerHand == XRNode.LeftHand ? left : right;
            // Clear the old hit before any capture, wake or release guard can return early.
            if (IsUsingBareHandPointer && hasXr && (!previousOwner.Valid || !previousOwner.Bare))
                ClearLostPointer();
            else if (previousOwner.Valid && previousOwner.Bare && !IsUsingBareHandPointer &&
                     (IsDraggingActive || _modalDragBar != null || _commentCapture != null))
                ForceCancelActiveInteraction();
            if (hasXr)
            {
                // Q1.2: If tracking was lost while a trigger was held, wait for full release before accepting new clicks!
                if (_waitReleaseAfterTrackingLoss)
                {
                    if (!anyTrigHeld && !anyGripHeld)
                    {
                        _waitReleaseAfterTrackingLoss = false;
                    }
                    else
                    {
                        HidePointerVisuals();
                        return;
                    }
                }

                // When idle, allow whichever hand presses a button to become pointer hand (simultaneous press picks ONE deterministically); during drag, NEVER steal ownership!
                if (_mode == InteractionMode.None && _modalDragBar == null && _commentCapture == null)
                {
                    if (right.Valid && (right.TrigDown || right.GripDown)) _pointerHand = XRNode.RightHand;
                    else if (left.Valid && (left.TrigDown || left.GripDown)) _pointerHand = XRNode.LeftHand;
                    else if (!anyTrigHeld && !anyGripHeld && left.Valid && right.Valid && left.Bare != right.Bare)
                        _pointerHand = left.Bare ? XRNode.RightHand : XRNode.LeftHand;
                    if (_pointerHand == XRNode.RightHand && !right.Valid) _pointerHand = XRNode.LeftHand;
                    if (_pointerHand == XRNode.LeftHand && !left.Valid) _pointerHand = XRNode.RightHand;
                }
                primary = _pointerHand == XRNode.LeftHand ? left : right;
                bool barePointer = primary.Valid && primary.Bare;
                if (barePointer != IsUsingBareHandPointer)
                {
                    IsUsingBareHandPointer = barePointer;
                    if (_hudVisibility != null) SetPointerVisualAlpha(_hudVisibility.CurrentAlpha);
                }
            }
            else
            {
                if (IsUsingBareHandPointer || Application.platform == RuntimePlatform.Android || mainCamera == null)
                {
                    _waitReleaseAfterTrackingLoss |= IsAnyTriggerHeld || IsAnyGripHeld || IsDraggingActive;
                    ClearLostPointer();
                    return;
                }

                primary = new HandSample
                {
                    Node = XRNode.RightHand,
                    Valid = true,
                    WorldPos = mainCamera.transform.position,
                    Ray = mainCamera.ScreenPointToRay(Input.mousePosition),
                    TrigDown = Input.GetMouseButtonDown(0),
                    TrigHeld = Input.GetMouseButton(0),
                    TrigUp = Input.GetMouseButtonUp(0),
                    GripDown = Input.GetMouseButtonDown(1),
                    GripHeld = Input.GetMouseButton(1),
                    GripUp = Input.GetMouseButtonUp(1),
                    StickY = Input.mouseScrollDelta.y * 0.25f
                };
                anyTrigDown = primary.TrigDown;
                anyTrigHeld = primary.TrigHeld;
                anyGripHeld = primary.GripHeld;
                HidePointerVisuals();
            }

            IsAnyTriggerHeld = anyTrigHeld;
            IsAnyGripHeld = anyGripHeld;
            bool ControllerActive(HandSample hand) => hand.Valid && !hand.Bare &&
                (hand.TrigHeld || hand.GripHeld || Mathf.Abs(hand.StickY) > .20f || IsDraggingActive || _modalDragBar != null);
            if (ControllerActive(left) || ControllerActive(right))
            {
                _lastControllerActivityTime = Time.unscaledTime;
            }

            bool modalActive = IsModalOpen();
            if (modalActive || IsDraggingActive) HoverSeek(null);
            if (_mode == InteractionMode.CornerResize && !CornersAllowed) ForceCancelActiveInteraction();

            // 1. Exclusive Modal Input Path
            if (modalActive)
            {
                if (IsDraggingActive) ForceCancelActiveInteraction();
                UpdateCornerHints(false);
                ProcessModalInput(primary, hasXr);
                return;
            }

            // 2. Post-modal release debounce
            if (_conflictResolver != null && _conflictResolver.IsWaitingForReleaseAfterModal)
            {
                UpdateCornerHints(false);
                if (hasXr && _pointerVisualAlpha > 0.02f)
                {
                    DrawRay(primary.Ray, primary.Ray.GetPoint(0.9f), false);
                }
                else
                {
                    HidePointerVisuals();
                }
                return;
            }

            if (_mode == InteractionMode.Panorama)
            {
                if (!primary.Valid || primary.Node != _ownerHand || anyGripHeld || (!primary.TrigHeld && !primary.TrigUp)) ForceCancelActiveInteraction();
                else TrackPanoramaPress(primary.Ray, primary.TrigUp);
                return;
            }

            if (_mode == InteractionMode.VideoSwipe)
            {
                if (!primary.Valid || primary.Node != _ownerHand || primary.GripHeld || ToolsOpen || screenController == null || !screenController.CanAcceptVideoSwipe)
                    ForceCancelActiveInteraction();
                else if (primary.TrigHeld || primary.TrigUp)
                {
                    TrackVideoSwipe(primary.Ray, primary.TrigUp);
                    if (hasXr && _pointerVisualAlpha > .01f)
                        DrawRay(primary.Ray, primary.Ray.GetPoint(Vector3.Distance(primary.WorldPos, _swipeAnchor)), true);
                }
                else ForceCancelActiveInteraction();
                return;
            }

            // 3. Active Two-Hand Grip Scale (highest manipulation priority!)
            if (_mode == InteractionMode.TwoHandScale)
            {
                UpdateTwoHandScale(left, right, hasXr);
                return;
            }

            // 4. Active Single-Hand Move (can upgrade seamlessly to Two-Hand Scale when other hand presses Grip!)
            if (_mode == InteractionMode.SingleHandMove)
            {
                UpdateSingleHandMove(left, right, primary, hasXr);
                return;
            }

            // 5. Active 4-Corner Drag Resize (opposite corner strictly anchored in 3D space!)
            if (_mode == InteractionMode.CornerResize)
            {
                UpdateCornerResize(left, right, primary, hasXr);
                return;
            }

            // 6. Active Plane-Projected SeekBar Scrub Drag
            if (_mode == InteractionMode.SeekScrub)
            {
                UpdateSeekScrub(left, right, primary, hasXr);
                return;
            }

            // A held close/wake/hide press must never be recaptured by the video, even from the other hand.
            if (_swallowingMoreCloseTrigger)
            {
                if (anyTrigHeld) return;
                _swallowingMoreCloseTrigger = false;
            }
            bool moreOpen = ToolsOpen;

            // 7. A wake press owns the entire trigger cycle, including flat and panoramic video.
            // Grip-only manipulation can still reach the hidden screen.
            bool anyGripDown = (right.Valid && right.GripDown) || (left.Valid && left.GripDown);
            if (_hudVisibility != null)
            {
                bool wasHidden = _hudVisibility.IsHiddenOrFadingOut;
                bool swallowedByWake = _hudVisibility.EvaluateWakeBeforeRaycast(anyTrigDown, anyTrigHeld);
                if (swallowedByWake)
                {
                    // Trigger wakes bypass MinimalPlayerController.WakeHud. Anchor just once on the transition.
                    if (wasHidden && anyTrigDown && !_hudVisibility.IsHiddenOrFadingOut && InPanorama)
                        Panorama.AnchorHud();
                    if (anyTrigDown && hasXr) SendHaptic(primary.Device, UiHaptics.Subtle);
                    if (hasXr && _pointerVisualAlpha > 0.02f)
                    {
                        DrawRay(primary.Ray, primary.Ray.GetPoint(1.0f), false);
                    }
                    else
                    {
                        HidePointerVisuals();
                    }
                    UpdateCornerHints(false);
                    return;
                }

                if (_hudVisibility.IsHidden && !anyGripDown)
                {
                    LastHitObjectName = "";
                    HoverSeek(null);
                    UpdateHoveredButton(null);
                    UpdateHoveredGrabBar(null);
                    _hoveredCorner = null;
                    UpdateCornerHints(false);
                    if (hasXr && primary.Valid && primary.Bare)
                    {
                        // The final HUD fade delta may be too small to trigger another alpha update.
                        if (_pointerVisualAlpha < HiddenBarePointerAlpha) SetPointerVisualAlpha(HiddenBarePointerAlpha);
                        DrawRay(primary.Ray, HiddenPointerEnd(primary.Ray), false);
                    }
                    else
                        HidePointerVisuals();
                    return;
                }
            }

            // 8. Idle Raycast & Hover/Click/Grab/Corner/Blank-Hide Dispatch
            bool pointerAllowed = _hudVisibility == null || !_hudVisibility.IsHidden;
            bool didHit = TryRaycastControls(primary.Ray, out var hit, out var corner);
            if (moreOpen && primary.TrigDown && (!didHit || !hit.collider.transform.IsChildOf(_moreMenuRoot)) &&
                ConsumeOutsidePress?.Invoke() == true)
            {
                _swallowingMoreCloseTrigger = true;
                return;
            }
            if (!didHit) HoverSeek(null);
            if (didHit)
            {
                CacheHitName(hit.collider);
                var btn = hit.collider.GetComponentInParent<SpatialGlassButton>();
                var grabBar = hit.collider.GetComponentInParent<SpatialWindowGrabBar>();
                var seekBar = hit.collider.GetComponentInParent<SpatialSeekBar>();
                HoverSeek(seekBar);
                var hudPlate = hit.collider.GetComponentInParent<SpatialHudPlate>();
                bool hitInsideMore = moreOpen && hit.collider.transform.IsChildOf(_moreMenuRoot);
                bool hitVideoSurface = screenController != null && (hit.transform == screenController.ScreenQuadTransform ||
                    string.Equals(LastHitObjectName, "TransitionSnapshotQuad", StringComparison.Ordinal));
                bool interactive = (btn != null && btn.Interactable) || corner != null || grabBar != null || seekBar != null;

                if (hasXr && pointerAllowed && _pointerVisualAlpha > 0.01f)
                {
                    DrawRay(primary.Ray, hit.point, interactive);
                }
                else
                {
                    HidePointerVisuals();
                }

                bool disabledButton = btn != null && !btn.Interactable;
                if (disabledButton) btn = null;
                if (btn != null) btn.SetContactPoint(hit.point);
                bool hoverChanged = UpdateHoveredButton(btn);
                if (hoverChanged && btn != null)
                {
                    if (_hudVisibility != null && !_hudVisibility.IsHiddenOrFadingOut) _hudVisibility.NotifyExplicitActivity("hover_enter");
                    if (hasXr) SendHaptic(primary.Device, UiHaptics.Hover);
                }
                UpdateHoveredGrabBar(grabBar);

                bool cornerHoverChanged = _hoveredCorner != corner;
                _hoveredCorner = corner;
                if (cornerHoverChanged && corner != null && hasXr)
                {
                    SendHaptic(primary.Device, UiHaptics.Hover);
                }
                UpdateCornerHints(corner != null);

                if (disabledButton && primary.TrigDown) return;

                // Priority A: 4-Corner Drag Resize (Trigger or Grip on corner handle)
                if (corner != null && (primary.TrigDown || primary.GripDown))
                {
                    BeginCornerResize(corner, primary, primary.GripDown, hasXr);
                    return;
                }

                // Priority B: Grip anywhere on video/screen -> direct Single-Hand Window Move
                if (!InPanorama && primary.GripDown && defaultGrabBar != null && screenController != null)
                {
                    BeginSingleHandMove(defaultGrabBar, primary, hit.distance, startedByGrip: true, hasXr);
                    return;
                }

                // Priority C: Trigger on bottom grab pill -> Single-Hand Window Move
                if (grabBar != null && primary.TrigDown)
                {
                    BeginSingleHandMove(grabBar, primary, hit.distance, startedByGrip: false, hasXr);
                    return;
                }

                // Priority D: Button click (popover More consumes outside press; open tool panels allow 1-click switching!)
                if (btn != null && primary.TrigDown)
                {
                    if (moreOpen && !hitInsideMore && _swallowExternalButtons)
                    {
                        // Q1.2: Clicking outside open More popover closes More FIRST and consumes this press!
                        _swallowingMoreCloseTrigger = true;
                        if (_onCloseMoreMenu != null) _onCloseMoreMenu();
                        if (hasXr) SendHaptic(primary.Device, UiHaptics.Dismiss);
                        return;
                    }
                    if (_hudVisibility != null) _hudVisibility.NotifyExplicitActivity("button_click");
                    if (hasXr) SendHaptic(primary.Device, UiHaptics.Click);
                    btn.TriggerClick();
                    return;
                }

                // Priority E: Plane-Projected SeekBar Drag
                if (seekBar != null && primary.TrigDown)
                {
                    if (moreOpen && !hitInsideMore && _swallowExternalButtons)
                    {
                        _swallowingMoreCloseTrigger = true;
                        if (_onCloseMoreMenu != null) _onCloseMoreMenu();
                        return;
                    }
                    BeginSeekScrub(seekBar, hit.point, primary, hasXr);
                    return;
                }

                // Priority F: Trigger pressed on non-interactive surface while HUD is visible
                if (primary.TrigDown)
                {
                    // If More popover is open and click landed outside More -> close More and consume!
                    if (moreOpen && !hitInsideMore)
                    {
                        _swallowingMoreCloseTrigger = true;
                        if (_onCloseMoreMenu != null) _onCloseMoreMenu();
                        if (hasXr) SendHaptic(primary.Device, UiHaptics.Dismiss);
                        return;
                    }

                    // Clicking non-interactive HUD glass chrome (capsule gaps, dock plate, more plate) NEVER hides HUD!
                    if (hudPlate != null)
                    {
                        return;
                    }

                    if (!anyGripHeld && hit.transform.gameObject.layer != PhotonFrostedGlassFeature.HudLayerIndex && BeginPanoramaPress(primary.Ray, primary.Node)) return;
                    if (hitVideoSurface)
                    {
                        if (screenController.CanAcceptVideoSwipe) BeginVideoSwipe(hit.point, primary.Node);
                        return;
                    }
                    if (_hudVisibility != null && !_hudVisibility.IsHiddenOrFadingOut &&
                        _hudVisibility.RequestManualHide("backdrop_blank_click", anyTrigHeld) && hasXr)
                        SendHaptic(primary.Device, UiHaptics.Dismiss);
                }
            }
            else
            {
                LastHitObjectName = "";
                UpdateHoveredButton(null);
                UpdateHoveredGrabBar(null);
                _hoveredCorner = null;
                UpdateCornerHints(false);

                if (hasXr && pointerAllowed && _pointerVisualAlpha > 0.01f)
                {
                    DrawRay(primary.Ray, primary.Ray.GetPoint(1.1f), false);
                }
                else
                {
                    HidePointerVisuals();
                }

                // Q1.2: Valid ray miss (blank space around video!) with trigger press:
                // Close More first if open; otherwise immediately hide all HUD controls without waiting 3.2s!
                if (primary.TrigDown && primary.Valid)
                {
                    if (moreOpen)
                    {
                        _swallowingMoreCloseTrigger = true;
                        if (_onCloseMoreMenu != null) _onCloseMoreMenu();
                        if (hasXr) SendHaptic(primary.Device, UiHaptics.Dismiss);
                        return;
                    }
                    if (!anyGripHeld && BeginPanoramaPress(primary.Ray, primary.Node)) return;
                    if (_hudVisibility != null && !_hudVisibility.IsHiddenOrFadingOut)
                    {
                        if (_hudVisibility.RequestManualHide("blank_space_click", anyTrigHeld) && hasXr)
                        {
                            SendHaptic(primary.Device, UiHaptics.Dismiss);
                        }
                        return;
                    }
                }
            }

            if (primary.TrigUp && _conflictResolver != null && _mode == InteractionMode.None)
            {
                _conflictResolver.IsDraggingSeekOrWindow = false;
            }
        }

        private void CacheHitName(Collider target)
        {
            if (_lastNamedCollider != target)
            {
                _lastNamedCollider = target;
                _lastNamedColliderName = target.name;
            }
            LastHitObjectName = _lastNamedColliderName;
        }

        public void BeginVideoSwipe(Vector3 hit, XRNode hand)
        {
            if (InPanorama || screenController == null || !screenController.CanAcceptVideoSwipe || IsDraggingActive || ToolsOpen || IsModalOpen()) return;
            if (_conflictResolver != null && (_conflictResolver.IsModalOrCommentsFocused || _conflictResolver.IsWaitingForReleaseAfterModal)) return;
            _mode = InteractionMode.VideoSwipe;
            _ownerHand = hand;
            _swipeAnchor = hit;
            _swipePlane = new Plane(screenController.transform.forward, hit);
            screenController.GetCurrentSizeMeters(out _, out _swipeHeight);
            _gesture.Begin(Time.unscaledTimeAsDouble);
            if (_conflictResolver != null) _conflictResolver.IsDraggingSeekOrWindow = true;

        }

        public void TrackVideoSwipe(Ray ray, bool released)
        {
            if (_mode != InteractionMode.VideoSwipe) return;
            if (!_swipePlane.Raycast(ray, out float distance) || distance > maxRayDistance || screenController == null ||
                !screenController.CanAcceptVideoSwipe || ToolsOpen || IsModalOpen())
            {
                ForceCancelActiveInteraction();
                return;
            }
            Vector3 delta = screenController.transform.InverseTransformVector(ray.GetPoint(distance)-_swipeAnchor) / Mathf.Max(.1f,_swipeHeight);
            bool wasDragging = _gesture.HasEnteredDragPreview;
            int direction = _gesture.Sample(delta.x, delta.y, Time.unscaledTimeAsDouble);
            if (_gesture.HasEnteredDragPreview)
            {
                if (!wasDragging) _hudVisibility?.NotifyExplicitActivity("video_drag");
                screenController.PreviewSwipe(_gesture.Offset, _gesture.Velocity);
            }
            if (!released) return;
            _mode = InteractionMode.None;
            if (_conflictResolver != null) _conflictResolver.IsDraggingSeekOrWindow = false;
            if (_gesture.HasEnteredDragPreview)
            {
                if (direction != 0) VideoSwipeRequested?.Invoke(direction);
                screenController.EndSwipePreview();
            }
            else if (_gesture.IsTap) VideoTapRequested?.Invoke();
        }

        private void BeginSingleHandMove(SpatialWindowGrabBar bar, HandSample hand, float hitDist, bool startedByGrip, bool hasXr)
        {
            if (_conflictResolver != null && !_conflictResolver.TryBeginGrab(true)) return;
            if (_hudVisibility != null) _hudVisibility.NotifyExplicitActivity(startedByGrip ? "grip_drag" : "bar_drag");

            _mode = InteractionMode.SingleHandMove;
            _ownerHand = hand.Node;
            _pointerHand = hand.Node;
            _startedByGrip = startedByGrip;
            _activeGrabBar = bar;
            _activeGrabBar.BeginDrag(hand.Ray, hitDist);
            if (screenController != null) screenController.IsDragging = true;
            if (hasXr) SendHaptic(hand.Device, UiHaptics.Grab);
            UpdateCornerHints(false);
        }

        private void UpdateSingleHandMove(HandSample left, HandSample right, HandSample fallbackPrimary, bool hasXr)
        {
            HandSample owner = hasXr ? (_ownerHand == XRNode.LeftHand ? left : right) : fallbackPrimary;
            HandSample other = hasXr ? (_ownerHand == XRNode.LeftHand ? right : left) : default(HandSample);

            // Upgrade seamlessly to Two-Hand Scale when the other hand presses Grip while moving!
            if (hasXr && _startedByGrip && owner.Valid && owner.GripHeld && other.Valid && other.GripDown && screenController != null)
            {
                BeginTwoHandScale(left, right);
                return;
            }

            bool keep = owner.Valid && (_startedByGrip ? owner.GripHeld : owner.TrigHeld);
            if (keep && _activeGrabBar != null)
            {
                if (_hudVisibility != null) _hudVisibility.NotifyExplicitActivity("window_drag");
                if (Mathf.Abs(owner.StickY) > 0.15f)
                {
                    _activeGrabBar.AdjustDragDistance(owner.StickY * 1.6f * Time.unscaledDeltaTime);
                }
                _activeGrabBar.UpdateDrag(owner.Ray, mainCamera != null ? mainCamera.transform : null);
                if (hasXr) DrawRay(owner.Ray, owner.Ray.GetPoint(2.0f), false);
                return;
            }

            EndSingleHandMove();
        }

        private void EndSingleHandMove()
        {
            if (_activeGrabBar != null)
            {
                _activeGrabBar.EndDrag();
                _activeGrabBar = null;
            }
            _mode = InteractionMode.None;
            _startedByGrip = false;
            if (screenController != null)
            {
                screenController.IsDragging = false;
                screenController.CommitInteractiveLayout(mainCamera != null ? mainCamera.transform : null);
            }
            if (_conflictResolver != null) _conflictResolver.EndGrab();
            UpdateCornerHints(false);
        }

        private void BeginTwoHandScale(HandSample left, HandSample right)
        {
            if (screenController == null) return;
            if (_activeGrabBar != null)
            {
                _activeGrabBar.EndDrag();
                _activeGrabBar = null;
            }

            _mode = InteractionMode.TwoHandScale;
            screenController.IsDragging = true;
            _twoHandStartDist = Mathf.Max(SpatialManipulationMath.MinTwoHandDistanceMeters, Vector3.Distance(left.WorldPos, right.WorldPos));
            _twoHandStartScale = screenController.UserScaleMultiplier;
            Vector3 mid = 0.5f * (left.WorldPos + right.WorldPos);
            _twoHandWindowOffset = screenController.transform.position - mid;

            SendHaptic(left.Device, UiHaptics.Grab);
            SendHaptic(right.Device, UiHaptics.Grab);
            UpdateCornerHints(true);
            Debug.Log("[PhotonR3] TwoHandScale startDist=" + _twoHandStartDist.ToString("F3") + " startScale=" + _twoHandStartScale.ToString("F2"));
        }

        private void UpdateTwoHandScale(HandSample left, HandSample right, bool hasXr)
        {
            if (!hasXr || screenController == null)
            {
                EndTwoHandScale();
                return;
            }

            bool leftHeld = left.Valid && left.GripHeld;
            bool rightHeld = right.Valid && right.GripHeld;

            if (leftHeld && rightHeld)
            {
                if (_hudVisibility != null) _hudVisibility.NotifyExplicitActivity("two_hand_scale");
                float currDist = Vector3.Distance(left.WorldPos, right.WorldPos);
                float nextScale = SpatialManipulationMath.ComputeTwoHandScale(_twoHandStartScale, _twoHandStartDist, currDist);
                screenController.SetUserScale(nextScale, savePrefs: false);

                Vector3 currMid = 0.5f * (left.WorldPos + right.WorldPos);
                Vector3 targetPos = currMid + _twoHandWindowOffset;
                screenController.transform.position = Vector3.Lerp(
                    screenController.transform.position, targetPos, 1f - Mathf.Exp(-18f * Time.unscaledDeltaTime));

                if (mainCamera != null)
                {
                    Vector3 toWin = screenController.transform.position - mainCamera.transform.position;
                    toWin.y *= 0.28f;
                    if (toWin.sqrMagnitude > 0.01f)
                    {
                        Quaternion uprightRot = Quaternion.LookRotation(toWin.normalized, Vector3.up);
                        screenController.transform.rotation = Quaternion.Slerp(
                            screenController.transform.rotation, uprightRot, 1f - Mathf.Exp(-14f * Time.unscaledDeltaTime));
                    }
                }
                UpdateCornerHints(true);
                HidePointerVisuals();
                return;
            }

            // Seamless zero-jump handoff to remaining hand if one hand released while other still holds Grip!
            if ((leftHeld || rightHeld) && defaultGrabBar != null)
            {
                HandSample survivor = leftHeld ? left : right;
                float distToWindow = Mathf.Clamp(Vector3.Distance(survivor.Ray.origin, screenController.transform.position), 0.95f, 4.5f);
                _mode = InteractionMode.SingleHandMove;
                _ownerHand = survivor.Node;
                _pointerHand = survivor.Node;
                _startedByGrip = true;
                _activeGrabBar = defaultGrabBar;
                _activeGrabBar.BeginDrag(survivor.Ray, distToWindow);
                UpdateCornerHints(false);
                Debug.Log("[PhotonR3] TwoHandScale handoffToSingleHand=" + survivor.Node + " scale=" + screenController.UserScaleMultiplier.ToString("F2"));
                return;
            }

            EndTwoHandScale();
        }

        private void EndTwoHandScale()
        {
            _mode = InteractionMode.None;
            if (screenController != null)
            {
                screenController.IsDragging = false;
                screenController.CommitInteractiveLayout(mainCamera != null ? mainCamera.transform : null);
                Debug.Log("[PhotonR3] TwoHandScale ended scale=" + screenController.UserScaleMultiplier.ToString("F2") + " totalMeshes=" + SpatialCurvedMeshGenerator.TotalMeshesCreatedCount);
            }
            if (_conflictResolver != null) _conflictResolver.EndGrab();
            UpdateCornerHints(false);
        }

        private void BeginCornerResize(SpatialCornerHandle corner, HandSample hand, bool startedByGrip, bool hasXr)
        {
            if (screenController == null) return;
            if (_conflictResolver != null && !_conflictResolver.TryBeginGrab(true)) return;
            if (_hudVisibility != null) _hudVisibility.NotifyExplicitActivity("corner_resize");

            _mode = InteractionMode.CornerResize;
            _ownerHand = hand.Node;
            _pointerHand = hand.Node;
            _startedByGrip = startedByGrip;
            _activeCorner = corner;

            Transform win = screenController.transform;
            _cornerPlane = new Plane(win.forward, win.position);
            _cornerPlaneRight = win.right;
            _cornerPlaneUp = win.up;

            screenController.GetBaseSizeAtScaleOne(out _cornerBaseW, out _cornerBaseH);
            screenController.GetCurrentSizeMeters(out float curW, out float curH);
            SpatialManipulationMath.GetCornerSigns(corner.CornerKind, out float sx, out float sy);
            _anchoredOppositeWorld = win.position - _cornerPlaneRight * (sx * curW * 0.5f) - _cornerPlaneUp * (sy * curH * 0.5f);

            screenController.IsDragging = true;
            if (hasXr) SendHaptic(hand.Device, UiHaptics.Grab);
            UpdateCornerHints(true);
            Debug.Log("[PhotonR3] CornerResize begin corner=" + corner.CornerKind + " scale=" + screenController.UserScaleMultiplier.ToString("F2"));
        }

        private void UpdateCornerResize(HandSample left, HandSample right, HandSample fallbackPrimary, bool hasXr)
        {
            HandSample owner = hasXr ? (_ownerHand == XRNode.LeftHand ? left : right) : fallbackPrimary;
            bool keep = owner.Valid && (_startedByGrip ? owner.GripHeld : owner.TrigHeld);

            if (keep && _activeCorner != null && screenController != null)
            {
                if (_hudVisibility != null) _hudVisibility.NotifyExplicitActivity("corner_resize");
                if (_cornerPlane.Raycast(owner.Ray, out float enter) && enter > 0.1f && enter < 12f)
                {
                    Vector3 hitPt = owner.Ray.GetPoint(enter);
                    Vector3 delta = hitPt - _anchoredOppositeWorld;
                    float dx = Vector3.Dot(delta, _cornerPlaneRight);
                    float dy = Vector3.Dot(delta, _cornerPlaneUp);

                    SpatialManipulationMath.ComputeCornerDragResize(
                        _activeCorner.CornerKind,
                        _cornerBaseW,
                        _cornerBaseH,
                        dx,
                        dy,
                        out float nextScale,
                        out float cx,
                        out float cy);

                    screenController.SetUserScale(nextScale, savePrefs: false);
                    screenController.transform.position = _anchoredOppositeWorld + _cornerPlaneRight * cx + _cornerPlaneUp * cy;

                    if (hasXr) DrawRay(owner.Ray, hitPt, true);
                }
                UpdateCornerHints(true);
                return;
            }

            _activeCorner = null;
            _mode = InteractionMode.None;
            _startedByGrip = false;
            if (screenController != null)
            {
                screenController.IsDragging = false;
                screenController.CommitInteractiveLayout(mainCamera != null ? mainCamera.transform : null);
                Debug.Log("[PhotonR3] CornerResize ended scale=" + screenController.UserScaleMultiplier.ToString("F2") + " totalMeshes=" + SpatialCurvedMeshGenerator.TotalMeshesCreatedCount);
            }
            if (_conflictResolver != null) _conflictResolver.EndGrab();
            UpdateCornerHints(false);
        }

        private void BeginSeekScrub(SpatialSeekBar bar, Vector3 hitPoint, HandSample hand, bool hasXr)
        {
            if (_hudVisibility != null) _hudVisibility.NotifyExplicitActivity("seek_start");
            if (hasXr) SendHaptic(hand.Device, UiHaptics.Subtle);
            _mode = InteractionMode.SeekScrub;
            _ownerHand = hand.Node;
            _pointerHand = hand.Node;
            _activeSeekBar = bar;
            _seekPlane = new Plane(bar.transform.forward, bar.transform.position);
            if (_conflictResolver != null) _conflictResolver.IsDraggingSeekOrWindow = true;
            bar.BeginScrubDrag(hitPoint);
        }

        private void UpdateSeekScrub(HandSample left, HandSample right, HandSample fallbackPrimary, bool hasXr)
        {
            HandSample owner = hasXr ? (_ownerHand == XRNode.LeftHand ? left : right) : fallbackPrimary;
            if (owner.Valid && owner.TrigHeld && _activeSeekBar != null)
            {
                if (_hudVisibility != null) _hudVisibility.NotifyExplicitActivity("seek_drag");
                if (_seekPlane.Raycast(owner.Ray, out float enter) && enter > 0.1f && enter < 10f)
                {
                    Vector3 pt = owner.Ray.GetPoint(enter);
                    _activeSeekBar.UpdateScrubFromWorldPoint(pt);
                    if (hasXr) DrawRay(owner.Ray, pt, true);
                }
                return;
            }

            if (_activeSeekBar != null)
            {
                if (!owner.Valid)
                {
                    // Hand tracking lost during drag: cancel & roll back cleanly rather than committing a stray value!
                    _activeSeekBar.CancelScrubDrag();
                }
                else
                {
                    _activeSeekBar.CommitScrubDrag();
                }
                _activeSeekBar = null;
            }
            _mode = InteractionMode.None;
            if (_conflictResolver != null) _conflictResolver.IsDraggingSeekOrWindow = false;
        }

        // R20: a modal card (comments) can carry its own grab pill. Trigger on the pill, or grip anywhere on
        // the card, moves it; the modal input path otherwise never reached the window-move code.
        private SpatialWindowGrabBar _modalDragBar;
        private bool _modalDragByGrip;
        private SpatialCommentDrawer _comments;
        private RectTransform _commentCapture;
        private SpatialGlassButton _pressedCommentButton;
        private float _commentLastY;
        private bool _scrollingComment;

        private void EndCommentCapture()
        {
            _commentCapture = null;
            _pressedCommentButton = null;
            _scrollingComment = false;
        }

        private void TrackCommentPress(HandSample primary, bool hasXr)
        {
            var view = _commentCapture;
            Plane plane = new Plane(view.forward, view.position);
            if (!primary.Valid || !_comments.IsOpen || (!primary.TrigHeld && !primary.TrigUp) ||
                !plane.Raycast(primary.Ray, out float distance) || distance > maxRayDistance)
            {
                EndCommentCapture();
                return;
            }
            Vector3 point = primary.Ray.GetPoint(distance);
            if (hasXr) DrawRay(primary.Ray, point, true);
            float y = view.InverseTransformPoint(point).y;
            float delta = y - _commentLastY;
            if (!_scrollingComment && Mathf.Abs(delta * view.lossyScale.y) > .010f)
            {
                _scrollingComment = true;
                UpdateHoveredButton(null);
            }
            if (_scrollingComment)
            {
                _comments.ScrollPixels(delta);
                _commentLastY = y;
            }
            if (!primary.TrigUp) return;
            var button = _scrollingComment ? null : _pressedCommentButton;
            EndCommentCapture();
            if (button != null && button.Interactable && TryRaycastModalOnly(primary.Ray, _exclusiveModalRoot, out var hit)
                && hit.collider.GetComponentInParent<SpatialGlassButton>() == button)
            {
                if (hasXr) SendHaptic(primary.Device, UiHaptics.Click);
                button.TriggerClick();
            }
        }

        private void ProcessModalInput(HandSample primary, bool hasXr)
        {
            if (_lineMat != null) _lineMat.color = UiColor.Pointer;
            if (_reticleMat != null) _reticleMat.color = UiColor.Reticle;

            if (_commentCapture != null)
            {
                TrackCommentPress(primary, hasXr);
                return;
            }
            if (_modalDragBar != null)
            {
                bool keep = primary.Valid && (_modalDragByGrip ? primary.GripHeld : primary.TrigHeld);
                if (keep && _modalDragBar.isActiveAndEnabled)
                {
                    if (Mathf.Abs(primary.StickY) > 0.15f) _modalDragBar.AdjustDragDistance(primary.StickY * 1.6f * Time.unscaledDeltaTime);
                    _modalDragBar.UpdateDrag(primary.Ray, mainCamera != null ? mainCamera.transform : null);
                    if (hasXr) DrawRay(primary.Ray, primary.Ray.GetPoint(1.2f), false);
                    return;
                }
                _modalDragBar.EndDrag();
                _modalDragBar = null;
                if (hasXr) SendHaptic(primary.Device, UiHaptics.Subtle);
            }

            RaycastHit modalHit;
            if (TryRaycastModalOnly(primary.Ray, _exclusiveModalRoot, out modalHit))
            {
                CacheHitName(modalHit.collider);
                if (hasXr) DrawRay(primary.Ray, modalHit.point, true);

                var pill = modalHit.collider.GetComponentInParent<SpatialWindowGrabBar>();
                if (pill == null && primary.GripDown && _exclusiveModalRoot != null)
                    pill = _exclusiveModalRoot.GetComponentInChildren<SpatialWindowGrabBar>(false);
                UpdateHoveredGrabBar(pill != null && modalHit.collider.GetComponentInParent<SpatialWindowGrabBar>() != null ? pill : null);
                if (pill != null && (primary.TrigDown && modalHit.collider.GetComponentInParent<SpatialWindowGrabBar>() != null || primary.GripDown))
                {
                    _modalDragBar = pill;
                    _modalDragByGrip = primary.GripDown;
                    pill.BeginDrag(primary.Ray, modalHit.distance);
                    if (hasXr) SendHaptic(primary.Device, UiHaptics.Grab);
                    return;
                }

                var modalBtn = modalHit.collider.GetComponentInParent<SpatialGlassButton>();
                if (modalBtn != null && !modalBtn.Interactable) modalBtn = null;
                if (modalBtn != null) modalBtn.SetContactPoint(modalHit.point);
                bool hoverChanged = UpdateHoveredButton(modalBtn);
                if (hoverChanged && modalBtn != null && hasXr) SendHaptic(primary.Device, UiHaptics.Hover);

                // Defer row clicks until release so an expand button can also start a scroll.
                if (primary.TrigDown && _comments != null && _comments.IsViewportCollider(modalHit.collider))
                {
                    _commentCapture = _comments.Viewport;
                    _pressedCommentButton = modalBtn;
                    Plane plane = new Plane(_commentCapture.forward, _commentCapture.position);
                    plane.Raycast(primary.Ray, out float distance);
                    _commentLastY = _commentCapture.InverseTransformPoint(primary.Ray.GetPoint(distance)).y;
                    return;
                }
                if (modalBtn != null && primary.TrigDown)
                {
                    if (hasXr) SendHaptic(primary.Device, UiHaptics.Click);
                    modalBtn.TriggerClick();
                }
            }
            else
            {
                LastHitObjectName = "";
                UpdateHoveredButton(null);
                if (hasXr) DrawRay(primary.Ray, primary.Ray.GetPoint(1.35f), false);
                if (primary.TrigDown && _onModalOutsideClick != null)
                {
                    if (hasXr) SendHaptic(primary.Device, UiHaptics.Dismiss);
                    _onModalOutsideClick();
                }
            }
        }

        private bool TryRaycastControls(Ray ray, out RaycastHit hit, out SpatialCornerHandle corner)
        {
            corner = null;
            if (!Physics.Raycast(ray, out hit, maxRayDistance)) return false;
            if (!hit.collider.TryGetComponent(out SpatialCornerHandle handle)) return true;

            // Box faces can overlap even when the arc is behind the toolbar, especially on curved screens.
            // Prefer HUD controls over resize, and pass through suppressed handles to the actual surface.
            bool allowResize = CornersAllowed && handle.isActiveAndEnabled;
            int count = Physics.RaycastNonAlloc(ray, _cornerOverlaps, maxRayDistance);
            float nearest = float.PositiveInfinity;
            for (int i = 0; i < count; i++)
            {
                var candidate = _cornerOverlaps[i];
                if (candidate.distance >= nearest || candidate.collider.TryGetComponent<SpatialCornerHandle>(out _)) continue;
                if (allowResize && candidate.collider.gameObject.layer != PhotonFrostedGlassFeature.HudLayerIndex) continue;
                nearest = candidate.distance;
                hit = candidate;
            }
            if (nearest < float.PositiveInfinity) return true;
            if (!allowResize) return false;
            corner = handle;
            return true;
        }

        private void UpdateCornerHints(bool activeOrHoverGroup)
        {
            bool allowed = CornersAllowed;
            if (!allowed) _hoveredCorner = null;
            if (cornerHandles == null) return;
            bool showGroup = allowed && (activeOrHoverGroup || _mode == InteractionMode.CornerResize || _mode == InteractionMode.TwoHandScale);

            for (int i = 0; i < cornerHandles.Length; i++)
            {
                SpatialCornerHandle h = cornerHandles[i];
                if (h == null) continue;
                bool isDrag = allowed && (_activeCorner == h || _mode == InteractionMode.TwoHandScale);
                bool isHov = _hoveredCorner == h;
                h.SetInteractionState(isHov, isDrag, showGroup);
            }
        }

        private Vector3 HiddenPointerEnd(Ray ray)
        {
            if (InPanorama)
            {
                if (Panorama.TryGetSurfacePoint(ray, out Vector3 point)) return point;
            }
            else if (screenController != null && screenController.ScreenQuadTransform != null &&
                     screenController.ScreenQuadTransform.TryGetComponent<Collider>(out var screen) &&
                     screen.Raycast(ray, out var hit, maxRayDistance)) return hit.point;
            return ray.GetPoint(2f);
        }

        private void DrawRay(Ray ray, Vector3 endPoint, bool showReticleInteractive)
        {
            if (_line != null)
            {
                _line.SetPosition(0, ray.origin);
                _line.SetPosition(1, endPoint);
                _line.enabled = true;
            }
            if (showReticleInteractive || IsUsingBareHandPointer)
            {
                UpdateReticle(endPoint, ray, showReticleInteractive || IsAnyTriggerHeld);
            }
            else if (_reticleDot != null)
            {
                _reticleDot.SetActive(false);
            }
        }

        private HandSample SampleHand(XRNode node, List<InputDevice> buf, ref HandState state)
        {
            var sample = new HandSample { Node = node };
            Transform origin = mainCamera != null ? mainCamera.transform.parent : null;
            bool trigger, grip = false;
            if (TryGetHandDevice(node, buf, out var device, out var pose))
            {
                state.FilteredRay = default;
                state.LastAimValidTime = float.NegativeInfinity;
                sample.Device = device;
                sample.Ray = WorldRay(origin, pose.position, pose.rotation * Vector3.forward);
                trigger = IsTriggerPressed(device, state.Trigger && !state.Bare);
                grip = IsGripPressed(device, state.Grip);
                if (device.TryGetFeatureValue(CommonUsages.primary2DAxis, out Vector2 stick)) sample.StickY = stick.y;
            }
            else if (TrySampleBareHand(node, origin, ref state, out sample.Ray, out trigger))
            {
                sample.Bare = true;
            }
            else
            {
                state.ResetAfterLoss();
                return sample;
            }

            // A capture cannot be released by another device, even on the same side.
            if (state.Bare != sample.Bare)
            {
                state.WaitForRelease |= state.Trigger || state.Grip;
                state.Trigger = state.Grip = false;
                state.Bare = sample.Bare;
            }
            sample.Valid = true;
            sample.WorldPos = sample.Ray.origin;
            if (state.WaitForRelease)
            {
                state.WaitForRelease = trigger || grip;
                return sample;
            }
            sample.TrigDown = trigger && !state.Trigger;
            sample.TrigUp = !trigger && state.Trigger;
            sample.TrigHeld = state.Trigger = trigger;
            sample.GripDown = grip && !state.Grip;
            sample.GripUp = !grip && state.Grip;
            sample.GripHeld = state.Grip = grip;
            return sample;
        }

        private static Ray WorldRay(Transform origin, Vector3 position, Vector3 direction) => origin == null
            ? new Ray(position, direction) : new Ray(origin.TransformPoint(position), origin.TransformDirection(direction));

        private bool TrySampleBareHand(XRNode node, Transform origin, ref HandState state, out Ray ray, out bool pinch)
        {
            bool left = node == XRNode.LeftHand;
            ray = default;
            pinch = false;
            float now = Time.unscaledTime;
            var aim = left ? MetaAimHand.left : MetaAimHand.right;
            bool hasAim = aim != null && aim.added;
            if ((_hands == null || !_hands.running) && (hasAim || now >= _nextHandProbe))
            {
                _nextHandProbe = now + .5f;
                SubsystemManager.GetSubsystems(_handSubsystems);
                _hands = _handSubsystems.Find(s => s.running);
            }
            bool hasHands = _hands != null && _hands.running;
            XRHand hand = hasHands ? (left ? _hands.leftHand : _hands.rightHand) : default;
            // Aim is driven by XRHandSubsystem. Its last sample can outlive both tracking and the subsystem.
            if (!hasHands || !hand.isTracked)
            {
                state.ResetAfterLoss();
                return false;
            }

            if (hasAim)
            {
                MetaAimFlags flags = (MetaAimFlags)aim.aimFlags.ReadValue();
                if ((flags & MetaAimFlags.SystemGesture) != 0 || !aim.isTracked.isPressed ||
                    (flags & MetaAimFlags.Computed) == 0) return false;
                bool valid = (flags & MetaAimFlags.Valid) != 0;
                Ray current = valid ? WorldRay(origin, aim.devicePosition.ReadValue(), aim.deviceRotation.ReadValue() * Vector3.forward) : default;
                return state.TryAim(valid, current, valid ? aim.pinchStrengthIndex.ReadValue() : 0f, now, out ray, out pinch);
            }

            state.LastAimValidTime = float.NegativeInfinity;
            if (mainCamera == null || !hand.GetJoint(XRHandJointID.Wrist).TryGetPose(out Pose wrist) ||
                !hand.GetJoint(XRHandJointID.IndexTip).TryGetPose(out Pose tip) ||
                !hand.GetJoint(XRHandJointID.ThumbTip).TryGetPose(out Pose thumb)) return false;

            Vector3 palm = hand.GetJoint(XRHandJointID.Palm).TryGetPose(out Pose center)
                ? center.position : wrist.position;
            Vector3 anchor = Vector3.Lerp(wrist.position, palm, .75f);
            Transform head = mainCamera.transform;
            Vector3 shoulder = head.position + head.right * (left ? -.16f : .16f) - head.up * .18f;
            Vector3 start = origin != null ? origin.TransformPoint(anchor) : anchor;
            Vector3 direction = (start - shoulder).normalized;
            if (direction.sqrMagnitude < .5f) return false;
            float blend = state.FilteredRay.direction == Vector3.zero ? 1f : 1f - Mathf.Exp(-22f * Time.unscaledDeltaTime);
            ray = state.FilteredRay = new Ray(Vector3.Lerp(state.FilteredRay.origin, start, blend),
                Vector3.Lerp(state.FilteredRay.direction, direction, blend));
            float gap = Vector3.Distance(tip.position, thumb.position);
            pinch = state.IsPinchingByGap(gap);
            return true;
        }

        private void UpdateReticle(Vector3 hitPoint, Ray ray, bool interactive)
        {
            if (_reticleDot == null) return;
            _reticleDot.transform.position = hitPoint - ray.direction * 0.008f;
            float dist = mainCamera != null ? Vector3.Distance(mainCamera.transform.position, hitPoint) : 2.0f;
            float angularFactor = interactive ? 0.0105f : 0.0075f;
            float size = Mathf.Clamp(dist * angularFactor, 0.008f, 0.024f);
            _reticleDot.transform.localScale = Vector3.one * size;
            _reticleDot.SetActive(true);
        }

        private readonly RaycastHit[] _modalHitBuffer = new RaycastHit[32];

        private bool TryRaycastModalOnly(Ray ray, Transform modalRoot, out RaycastHit bestHit)
        {
            bestHit = default(RaycastHit);
            int hitCount = Physics.RaycastNonAlloc(ray, _modalHitBuffer, maxRayDistance);
            if (hitCount <= 0) return false;

            // If the fixed non-alloc buffer saturates, fall back to RaycastAll so no modal hit is silently dropped.
            RaycastHit[] hits = hitCount >= _modalHitBuffer.Length
                ? Physics.RaycastAll(ray, maxRayDistance)
                : _modalHitBuffer;
            int count = ReferenceEquals(hits, _modalHitBuffer) ? hitCount : (hits != null ? hits.Length : 0);

            float bestDist = float.MaxValue;
            bool found = false;
            for (int i = 0; i < count; i++)
            {
                RaycastHit candidate = hits[i];
                Collider col = candidate.collider;
                if (col == null || !col.transform.IsChildOf(modalRoot)) continue;
                bool body = _comments != null && _comments.IsViewportCollider(col);
                if (body && !_comments.Viewport.rect.Contains(_comments.Viewport.InverseTransformPoint(candidate.point))) continue;
                // The card's thick backdrop extends in front of the text canvas.
                bool button = col.GetComponentInParent<SpatialGlassButton>() != null;
                float bias = button ? (body ? -.04f : -.02f) : body ? -.02f : 0f;
                float score = candidate.distance + bias;
                if (score < bestDist)
                {
                    bestDist = score;
                    bestHit = candidate;
                    found = true;
                }
            }
            return found;
        }

        internal static bool IsTrackedController(InputDevice device) =>
            device.isValid && (device.characteristics & InputDeviceCharacteristics.Controller) != 0 &&
            (device.characteristics & InputDeviceCharacteristics.HandTracking) == 0 &&
            (!device.TryGetFeatureValue(CommonUsages.isTracked, out bool tracked) || tracked);

        internal static bool TryGetHandDevice(XRNode node, List<InputDevice> buf, out InputDevice dev, out Pose pose)
        {
            IReadOnlyList<InputDevice> devices = XRInputDeviceCache.GetDevices(node);
            for (int i = 0; i < devices.Count; i++)
            {
                InputDevice candidate = devices[i];
                if (!IsTrackedController(candidate)) continue;
                if (!candidate.TryGetFeatureValue(UsagePointerPosition, out Vector3 pos) ||
                    !candidate.TryGetFeatureValue(UsagePointerRotation, out Quaternion rot) || pos.sqrMagnitude < .0001f)
                {
                    if (!candidate.TryGetFeatureValue(CommonUsages.devicePosition, out pos) ||
                        !candidate.TryGetFeatureValue(CommonUsages.deviceRotation, out rot) || pos.sqrMagnitude < .0001f) continue;
                    rot *= Quaternion.Euler(32f, 0f, 0f);
                }
                dev = candidate;
                pose = new Pose(pos, rot);
                return true;
            }
            dev = default;
            pose = default;
            return false;
        }

        private static bool IsTriggerPressed(InputDevice dev, bool wasPressed)
        {
            if (dev.TryGetFeatureValue(CommonUsages.trigger, out float analog))
            {
                if (analog >= (wasPressed ? 0.35f : 0.55f)) return true;
            }
            if (dev.TryGetFeatureValue(CommonUsages.triggerButton, out bool btn) && btn) return true;
            return false;
        }

        private static bool IsGripPressed(InputDevice dev, bool wasPressed)
        {
            if (dev.TryGetFeatureValue(CommonUsages.grip, out float analog))
            {
                if (analog >= (wasPressed ? 0.35f : 0.55f)) return true;
            }
            if (dev.TryGetFeatureValue(CommonUsages.gripButton, out bool btn) && btn) return true;
            return false;
        }

        private static void SendHaptic(InputDevice dev, UiHapticPreset preset)
        {
            SendHaptic(dev, preset.Amplitude, preset.Duration);
        }

        private static void SendHaptic(InputDevice dev, float amplitude, float duration)
        {
            if (!dev.isValid) return;
            if (dev.TryGetHapticCapabilities(out HapticCapabilities caps) && caps.supportsImpulse)
            {
                dev.SendHapticImpulse(0u, amplitude, duration);
            }
        }

        private bool UpdateHoveredButton(SpatialGlassButton next)
        {
            if (_hoveredButton == next)
            {
                if (next != null) next.SetHovered(true);
                return false;
            }
            if (_hoveredButton != null) _hoveredButton.SetHovered(false);
            _hoveredButton = next;
            if (_hoveredButton != null) _hoveredButton.SetHovered(true);
            return true;
        }

        private void UpdateHoveredGrabBar(SpatialWindowGrabBar next)
        {
            if (_hoveredGrabBar == next) return;
            if (_hoveredGrabBar != null) _hoveredGrabBar.SetHovered(false);
            _hoveredGrabBar = next;
            if (_hoveredGrabBar != null) _hoveredGrabBar.SetHovered(true);
        }
    }
}
