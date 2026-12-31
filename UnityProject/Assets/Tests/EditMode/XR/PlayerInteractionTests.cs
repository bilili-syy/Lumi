using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using PhotonVR.Core;
using PhotonVR.Playback;
using PhotonVR.Rendering;
using PhotonVR.UI;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;
using UnityEngine.XR.Hands;

namespace PhotonVR.Tests.XR
{
    public sealed class PlayerInteractionTests
    {
        private const BindingFlags Instance = BindingFlags.NonPublic | BindingFlags.Instance;
        private const BindingFlags Static = BindingFlags.NonPublic | BindingFlags.Static;
        private GameObject _root;

        [SetUp] public void SetUp() => _root = new GameObject("PlayerInteractionTests");
        [TearDown] public void TearDown() => Object.DestroyImmediate(_root);

        [Test]
        public void BareRayClearsOnLossControllerHandoffAndFocusLoss()
        {
            var root = new GameObject("TestRay");
            var dot = new GameObject("TestReticle");
            try
            {
                var pointer = root.AddComponent<SpatialRayInteractor>();
                var line = root.GetComponent<LineRenderer>();
                const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
                var type = typeof(SpatialRayInteractor);
                type.GetField("_line", flags).SetValue(pointer, line);
                type.GetField("_reticleDot", flags).SetValue(pointer, dot);
                var sample = type.GetNestedType("HandSample", BindingFlags.NonPublic);
                object Hand(bool bare, UnityEngine.XR.XRNode side)
                {
                    object value = System.Activator.CreateInstance(sample);
                    sample.GetField("Valid").SetValue(value, true);
                    sample.GetField("Bare").SetValue(value, bare);
                    sample.GetField("Node").SetValue(value, side);
                    sample.GetField("Ray").SetValue(value, new Ray(Vector3.up * 100f, Vector3.up));
                    sample.GetField("TrigHeld").SetValue(value, bare);
                    return value;
                }
                var empty = System.Activator.CreateInstance(sample);
                var right = Hand(true, UnityEngine.XR.XRNode.RightHand);
                var left = Hand(false, UnityEngine.XR.XRNode.LeftHand);
                var process = type.GetMethod("ProcessHands", flags);
                process.Invoke(pointer, new[] { empty, right });
                Assert.IsTrue(pointer.IsUsingBareHandPointer && dot.activeSelf && line.enabled);
                process.Invoke(pointer, new[] { left, right });
                Assert.IsFalse(pointer.IsUsingBareHandPointer || dot.activeSelf);
                Assert.IsTrue(line.enabled, "The controller must still draw its own ray");
                process.Invoke(pointer, new[] { empty, right });
                Assert.IsTrue(dot.activeSelf);
                process.Invoke(pointer, new[] { empty, empty });
                Assert.IsFalse(pointer.IsUsingBareHandPointer || dot.activeSelf || line.enabled);
                sample.GetField("TrigHeld").SetValue(right, false);
                process.Invoke(pointer, new[] { empty, right });
                Assert.IsTrue(dot.activeSelf);
                type.GetMethod("OnApplicationFocus", flags).Invoke(pointer, new object[] { false });
                Assert.IsFalse(pointer.IsUsingBareHandPointer || dot.activeSelf || line.enabled);
            }
            finally
            {
                Object.DestroyImmediate(root);
                Object.DestroyImmediate(dot);
            }
        }

        [Test]
        public void SpatialRayInteractor_CleanupPathsResetInteractingAndHoverStates()
        {
            var interactorObj = new GameObject("TestRayInteractor");
            var seekObj = new GameObject("TestSeekBar");
            var grabObj = new GameObject("TestModalGrabBar");
            try
            {
                var interactor = interactorObj.AddComponent<SpatialRayInteractor>();
                var seekBar = seekObj.AddComponent<SpatialSeekBar>();
                var grabBar = grabObj.AddComponent<SpatialWindowGrabBar>();

                BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
                FieldInfo hoveredSeekField = typeof(SpatialRayInteractor).GetField("_hoveredSeek", flags);
                FieldInfo modalDragField = typeof(SpatialRayInteractor).GetField("_modalDragBar", flags);
                Assert.IsNotNull(hoveredSeekField);
                Assert.IsNotNull(modalDragField);

                // 1. OnHudFullyHidden clears _hoveredSeek
                hoveredSeekField.SetValue(interactor, seekBar);
                Assert.IsTrue(interactor.IsHoveringInteractiveUi);
                interactor.OnHudFullyHidden();
                Assert.IsFalse(interactor.IsHoveringInteractiveUi);

                // 2. ForceCancelActiveInteraction clears _modalDragBar and _hoveredSeek
                hoveredSeekField.SetValue(interactor, seekBar);
                modalDragField.SetValue(interactor, grabBar);
                Assert.IsTrue(interactor.IsHoveringInteractiveUi);
                Assert.IsTrue(interactor.IsInteracting);
                interactor.ForceCancelActiveInteraction();
                Assert.IsFalse(interactor.IsHoveringInteractiveUi);
                Assert.IsFalse(interactor.IsInteracting);

                // 3. SetExclusiveModalRoot clears _modalDragBar and _hoveredSeek
                hoveredSeekField.SetValue(interactor, seekBar);
                modalDragField.SetValue(interactor, grabBar);
                Assert.IsTrue(interactor.IsInteracting);
                interactor.SetExclusiveModalRoot(null, null);
                Assert.IsFalse(interactor.IsHoveringInteractiveUi);
                Assert.IsFalse(interactor.IsInteracting);

                // 4. Deactivated hovered target no longer reports IsHoveringInteractiveUi
                hoveredSeekField.SetValue(interactor, seekBar);
                Assert.IsTrue(interactor.IsHoveringInteractiveUi);
                seekObj.SetActive(false);
                Assert.IsFalse(interactor.IsHoveringInteractiveUi);

                // 5. Disabled Behaviour component (while GameObject active) no longer reports IsHoveringInteractiveUi
                seekObj.SetActive(true);
                seekBar.enabled = false;
                Assert.IsFalse(interactor.IsHoveringInteractiveUi);
                seekBar.enabled = true;
                Assert.IsTrue(interactor.IsHoveringInteractiveUi);

                // 6. No-device ProcessHands path (no XR devices, mainCamera == null) cancels active _modalDragBar
                modalDragField.SetValue(interactor, grabBar);
                Assert.IsTrue(interactor.IsInteracting);
                MethodInfo processHands = typeof(SpatialRayInteractor).GetMethod("ProcessHands", flags);
                Assert.IsNotNull(processHands);
                System.Type handSampleType = typeof(SpatialRayInteractor).GetNestedType("HandSample", flags);
                Assert.IsNotNull(handSampleType);
                object invalidSample = System.Activator.CreateInstance(handSampleType);
                processHands.Invoke(interactor, new[] { invalidSample, invalidSample });
                Assert.IsFalse(interactor.IsInteracting);
                Assert.IsFalse(interactor.IsHoveringInteractiveUi);
                Assert.IsNull(modalDragField.GetValue(interactor));
            }
            finally
            {
                Object.DestroyImmediate(interactorObj);
                Object.DestroyImmediate(seekObj);
                Object.DestroyImmediate(grabObj);
            }
        }

        [Test]
        public void HiddenHudShowsBarePointerButNotControllerAndConsumesWakePinch()
        {
            var pointer = _root.AddComponent<SpatialRayInteractor>();
            var hud = _root.AddComponent<SpatialHudVisibilityController>();
            pointer.Configure(null, null, new InputConflictResolver(), hudVisibility: hud);
            hud.Configure(new GameObject[0], pointer);
            var dot = new GameObject("Reticle");
            dot.transform.SetParent(_root.transform);
            var line = _root.GetComponent<LineRenderer>();
            var type = typeof(SpatialRayInteractor);
            type.GetField("_line", Instance).SetValue(pointer, line);
            type.GetField("_reticleDot", Instance).SetValue(pointer, dot);
            hud.RequestManualHide("test", false);
            hud.TickVisibility(false, .25f);
            Assert.IsTrue(hud.IsHidden);
            var hand = type.GetNestedType("HandSample", BindingFlags.NonPublic);
            object empty = System.Activator.CreateInstance(hand);
            object right = System.Activator.CreateInstance(hand);
            hand.GetField("Node").SetValue(right, UnityEngine.XR.XRNode.RightHand);
            hand.GetField("Valid").SetValue(right, true);
            hand.GetField("Ray").SetValue(right, new Ray(Vector3.zero, Vector3.forward));
            var process = type.GetMethod("ProcessHands", Instance);
            void Sample(bool bare)
            {
                hand.GetField("Bare").SetValue(right, bare);
                process.Invoke(pointer, new[] { empty, right });
            }
            Sample(true);
            Assert.IsTrue(line.enabled && dot.activeSelf && pointer.HasVisiblePointerVisuals && hud.IsHidden);
            Assert.AreEqual(2f, line.GetPosition(1).z, .001f);
            Sample(false);
            Assert.IsFalse(line.enabled || dot.activeSelf || pointer.HasVisiblePointerVisuals);
            hand.GetField("TrigHeld").SetValue(right, true);
            hand.GetField("TrigDown").SetValue(right, true);
            Sample(true);
            Assert.IsTrue(hud.IsSwallowingWakeTrigger);
            Assert.IsFalse(pointer.IsDraggingActive);
        }

        [Test]
        public void HiddenBarePointerRecoversWhenLastFadeDeltaSkipsMaterialUpdate()
        {
            var pointer = _root.AddComponent<SpatialRayInteractor>();
            var hud = _root.AddComponent<SpatialHudVisibilityController>();
            pointer.Configure(null, null, new InputConflictResolver(), hudVisibility: hud);
            hud.Configure(new GameObject[0], pointer);
            var type = typeof(SpatialRayInteractor);
            var line = _root.GetComponent<LineRenderer>();
            var dot = new GameObject("Reticle");
            dot.transform.SetParent(_root.transform);
            var lineMat = new Material(Shader.Find("Universal Render Pipeline/Unlit"));
            var dotMat = new Material(lineMat);
            try
            {
                type.GetField("_line", Instance).SetValue(pointer, line);
                type.GetField("_reticleDot", Instance).SetValue(pointer, dot);
                type.GetField("_lineMat", Instance).SetValue(pointer, lineMat);
                type.GetField("_reticleMat", Instance).SetValue(pointer, dotMat);
                var hand = type.GetNestedType("HandSample", BindingFlags.NonPublic);
                var right = System.Activator.CreateInstance(hand);
                hand.GetField("Node").SetValue(right, UnityEngine.XR.XRNode.RightHand);
                hand.GetField("Valid").SetValue(right, true);
                hand.GetField("Bare").SetValue(right, true);
                hand.GetField("Ray").SetValue(right, new Ray(Vector3.zero, Vector3.forward));
                var process = type.GetMethod("ProcessHands", Instance);
                void Aim() => process.Invoke(pointer, new[] { System.Activator.CreateInstance(hand), right });
                Aim(); // Keep the same hand through the fade so device handoff cannot refresh alpha.
                hud.RequestManualHide("test", false);
                hud.TickVisibility(false, .16f * (1f - .0015f));
                Assert.AreEqual(.0015f, hud.CurrentAlpha, .00001f);
                hud.TickVisibility(false, .01f);
                Assert.IsTrue(hud.IsHidden);
                Assert.IsFalse(pointer.HasVisiblePointerVisuals);
                Assert.AreEqual(.0015f, (float)type.GetField("_pointerVisualAlpha", Instance).GetValue(pointer), .00001f);
                Aim();
                Assert.IsTrue(line.enabled && dot.activeSelf);
                Assert.GreaterOrEqual(lineMat.color.a, .44f);
                Assert.GreaterOrEqual(dotMat.color.a, .44f);
            }
            finally { Object.DestroyImmediate(lineMat); Object.DestroyImmediate(dotMat); }
        }

        [Test]
        public void AddedMetaAimWithoutTrackedSubsystemBypassesCooldownAndRejectsStalePose()
        {
            var pointer = _root.AddComponent<SpatialRayInteractor>();
            var type = typeof(SpatialRayInteractor);
            var stateType = type.GetNestedType("HandState", BindingFlags.NonPublic);
            var state = System.Activator.CreateInstance(stateType);
            stateType.GetField("Bare").SetValue(state, true);
            stateType.GetField("Trigger").SetValue(state, true);
            stateType.GetField("FilteredRay").SetValue(state, new Ray(Vector3.one, Vector3.forward));
            stateType.GetField("LastAimValidTime").SetValue(state, Time.unscaledTime);
            var probe = type.GetField("_nextHandProbe", Instance);
            probe.SetValue(pointer, float.PositiveInfinity);
            var previous = MetaAimHand.right;
            var aim = MetaAimHand.CreateHand(UnityEngine.XR.InputDeviceCharacteristics.Right);
            try
            {
                MetaAimHand.right = aim;
                aim.UpdateHand(true, MetaAimFlags.Computed | MetaAimFlags.Valid, Pose.identity, .9f, 0, 0, 0);
                InputSystem.Update();
                Assert.IsTrue(aim.added && aim.isTracked.isPressed);
                object[] args = { UnityEngine.XR.XRNode.RightHand, null, state, null, null };
                Assert.IsFalse((bool)type.GetMethod("TrySampleBareHand", Instance).Invoke(pointer, args));
                Assert.Less((float)probe.GetValue(pointer), float.PositiveInfinity);
                Assert.AreEqual(Vector3.zero, ((Ray)stateType.GetField("FilteredRay").GetValue(args[2])).direction);
                Assert.AreEqual(-10f, stateType.GetField("LastAimValidTime").GetValue(args[2]));
                Assert.AreEqual(false, args[4]);
            }
            finally
            {
                InputSystem.RemoveDevice(aim);
                MetaAimHand.right = previous;
            }
        }

        [Test]
        public void IdleLossAllowsFirstPinchAndOnlyControllerInputCountsAsDriving()
        {
            var pointer = _root.AddComponent<SpatialRayInteractor>();
            var type = typeof(SpatialRayInteractor);
            var hand = type.GetNestedType("HandSample", BindingFlags.NonPublic);
            var empty = System.Activator.CreateInstance(hand);
            var right = System.Activator.CreateInstance(hand);
            hand.GetField("Node").SetValue(right, UnityEngine.XR.XRNode.RightHand);
            hand.GetField("Valid").SetValue(right, true);
            hand.GetField("Bare").SetValue(right, true);
            hand.GetField("Ray").SetValue(right, new Ray(Vector3.up * 100f, Vector3.up));
            var process = type.GetMethod("ProcessHands", Instance);
            void Sample(object sample) => process.Invoke(pointer, new[] { empty, sample });
            Sample(right);
            Sample(empty);
            hand.GetField("TrigHeld").SetValue(right, true);
            hand.GetField("TrigDown").SetValue(right, true);
            Sample(right);
            Assert.IsTrue(pointer.IsAnyTriggerHeld);
            Assert.IsFalse(pointer.IsControllerActivelyDriving);
            Sample(empty);
            Sample(empty);
            Sample(right);
            Assert.IsFalse(pointer.IsAnyTriggerHeld, "Tracking lost during pinch must wait for release");
            hand.GetField("TrigDown").SetValue(right, false);
            hand.GetField("TrigHeld").SetValue(right, false);
            Sample(right);
            hand.GetField("Bare").SetValue(right, false);
            hand.GetField("StickY").SetValue(right, .8f);
            Sample(right);
            Assert.IsTrue(pointer.IsControllerActivelyDriving);
        }

        [Test]
        public void LossRetainsBareReleaseThresholdsAndClearsCachedAim()
        {
            var type = typeof(SpatialRayInteractor).GetNestedType("HandState", BindingFlags.NonPublic);
            var state = System.Activator.CreateInstance(type);
            type.GetField("Bare").SetValue(state, true);
            type.GetField("Trigger").SetValue(state, true);
            type.GetField("FilteredRay").SetValue(state, new Ray(Vector3.one, Vector3.forward));
            type.GetField("LastAimValidTime").SetValue(state, 10f);
            type.GetMethod("ResetAfterLoss").Invoke(state, null);
            Assert.IsTrue((bool)type.GetField("WaitForRelease").GetValue(state));
            Assert.AreEqual(Vector3.zero, ((Ray)type.GetField("FilteredRay").GetValue(state)).direction);
            Assert.AreEqual(-10f, type.GetField("LastAimValidTime").GetValue(state));
            bool AimPinch(float strength)
            {
                var args = new object[] { true, new Ray(Vector3.one, Vector3.forward), strength, 11f, null, null };
                Assert.IsTrue((bool)type.GetMethod("TryAim").Invoke(state, args));
                return (bool)args[5];
            }
            bool GapPinch(float gap) => (bool)type.GetMethod("IsPinchingByGap").Invoke(state, new object[] { gap });
            Assert.IsTrue(AimPinch(.60f) && AimPinch(.42f) && GapPinch(.040f));
            Assert.IsFalse(AimPinch(.419f) || GapPinch(.041f));
            type.GetField("WaitForRelease").SetValue(state, false);
            Assert.IsFalse(AimPinch(.60f) || GapPinch(.030f));
            Assert.IsTrue(AimPinch(.72f) && GapPinch(.025f));
        }

        [Test]
        public void InvalidAimRetainsPinchOnlyDuringActiveCaptureAndDoesNotExtendGrace()
        {
            var type = typeof(SpatialRayInteractor).GetNestedType("HandState", BindingFlags.NonPublic);
            var state = System.Activator.CreateInstance(type);
            type.GetField("Bare").SetValue(state, true);
            var stable = new Ray(Vector3.one, Vector3.forward);
            var method = type.GetMethod("TryAim");
            var valid = new object[] { true, stable, .9f, 1f, null, null };
            Assert.IsTrue((bool)method.Invoke(state, valid));
            var lost = new object[] { false, default(Ray), 0f, 1.06f, null, null };
            Assert.IsFalse((bool)method.Invoke(state, lost));
            type.GetField("Trigger").SetValue(state, true);
            Assert.IsTrue((bool)method.Invoke(state, lost));
            Assert.AreEqual(stable, lost[4]);
            Assert.AreEqual(true, lost[5]);
            lost[3] = 1.121f;
            Assert.IsFalse((bool)method.Invoke(state, lost));
            valid[2] = .1f;
            valid[3] = 1.13f;
            Assert.IsTrue((bool)method.Invoke(state, valid));
            Assert.AreEqual(false, valid[5]);
        }

        [Test]
        public void PanoramaWakeIgnoresToastsAndDoesNotMoveVisibleControlsUnderThePointer()
        {
            var hud = _root.AddComponent<SpatialHudVisibilityController>();
            var pointer = _root.AddComponent<SpatialRayInteractor>();
            var player = _root.AddComponent<MinimalPlayerController>();
            var dome = _root.AddComponent<SpatialPanoramaDomeController>();
            var viewer = _root.AddComponent<Camera>();
            var anchor = new GameObject("PanoramaHUD").transform;
            anchor.SetParent(_root.transform);
            var type = typeof(MinimalPlayerController);
            var domeType = typeof(SpatialPanoramaDomeController);
            domeType.GetField("viewer", Instance).SetValue(dome, viewer);
            domeType.GetField("_anchor", Instance).SetValue(dome, anchor);
            domeType.GetProperty("Active").SetValue(dome, true);
            player.WirePanorama(dome);
            pointer.Panorama = dome;
            pointer.Configure(viewer, null, new InputConflictResolver(), hudVisibility: hud);
            type.GetField("hudVisibility", Instance).SetValue(player, hud);
            type.GetField("rayInteractor", Instance).SetValue(player, pointer);
            var wake = type.GetMethod("WakeHud", Instance);
            void Wake(string reason) => wake.Invoke(player, new object[] { reason });
            hud.VisibilityChanged += visible =>
            {
                if (visible) type.GetMethod("OnHudVisibilityChanged", Instance).Invoke(player, new object[] { true });
            };
            anchor.position = Vector3.back;
            hud.RequestManualHide("test", false);
            hud.TickVisibility(false, .25f);
            Wake("toast");
            hud.TickVisibility(false, .25f);
            Assert.AreEqual(Vector3.back, anchor.position);
            typeof(SpatialRayInteractor).GetProperty("IsAnyTriggerHeld").SetValue(pointer, true);
            Wake("action");
            Assert.AreEqual(Vector3.back, anchor.position);
            typeof(SpatialRayInteractor).GetProperty("IsAnyTriggerHeld").SetValue(pointer, false);
            var hover = typeof(SpatialRayInteractor).GetField("_hoveredSeek", Instance);
            hover.SetValue(pointer, _root.AddComponent<SpatialSeekBar>());
            Wake("action");
            Assert.AreEqual(Vector3.back, anchor.position);
            hover.SetValue(pointer, null);
            type.GetField("_openTools", Instance).SetValue(player, _root);
            Wake("action");
            Assert.AreEqual(Vector3.back, anchor.position);
            type.GetField("_openTools", Instance).SetValue(player, null);
            foreach (bool fullyHidden in new[] { false, true })
            {
                for (int guard = 0; guard < 3; guard++)
                {
                    Assert.IsTrue(hud.RequestManualHide("test", false));
                    if (fullyHidden) hud.TickVisibility(false, .25f);
                    Assert.AreEqual(fullyHidden, hud.IsHidden);
                    Assert.IsTrue(hud.IsHiddenOrFadingOut);
                    var trigger = typeof(SpatialRayInteractor).GetProperty("IsAnyTriggerHeld");
                    trigger.SetValue(pointer, guard == 0);
                    hover.SetValue(pointer, guard == 1 ? _root.GetComponent<SpatialSeekBar>() : null);
                    type.GetField("_openTools", Instance).SetValue(player, guard == 2 ? _root : null);
                    Wake("pinch");
                    hud.TickVisibility(false, .25f);
                    Assert.AreEqual(Vector3.back, anchor.position, $"hidden={fullyHidden} guard={guard}");
                    trigger.SetValue(pointer, false);
                    hover.SetValue(pointer, null);
                    type.GetField("_openTools", Instance).SetValue(player, null);
                }
            }
            Wake("action");
            Assert.Greater(anchor.position.z, 1f);
            anchor.position = Vector3.forward;
            hud.RequestManualHide("test", false);
            Wake("key_h");
            Assert.Greater(anchor.position.z, 1f, "An explicit wake during fade must re-anchor even inside the view");
            domeType.GetField("_anchor", Instance).SetValue(dome, null);
        }

        [Test]
        public void ScrollAccumulatesAndClamps_DragOverridesPendingMotion()
        {
            var drawer = _root.AddComponent<SpatialCommentDrawer>();
            var type = typeof(SpatialCommentDrawer);
            ((List<CommentEntry>)type.GetField("_comments", Instance).GetValue(drawer)).Add(new CommentEntry());
            type.GetField("_maxScrollPx", Instance).SetValue(drawer, 300f);
            var target = type.GetField("_targetScrollPx", Instance);
            drawer.Scroll(1);
            Assert.AreEqual(180f, target.GetValue(drawer));
            drawer.Scroll(1);
            Assert.AreEqual(300f, target.GetValue(drawer));
            Assert.Zero(drawer.ScrollOffsetPx);
            var damp = type.GetMethod("DampScroll", Static);
            float Tick(float current, float goal, float dt) => (float)damp.Invoke(null, new object[] { current, goal, 300f, dt });
            float first = Tick(0, 500, .02f);
            Assert.That(first, Is.GreaterThan(0f).And.LessThan(300f));
            Assert.AreEqual(Tick(0, 300, .04f), Tick(first, 300, .02f), .001f);
            Assert.AreEqual(300f, Tick(first, 500, 1f));
            Assert.Zero(Tick(first, -1f, 1f));
            drawer.ScrollPixels(35);
            Assert.AreEqual(35f, drawer.ScrollOffsetPx);
            Assert.AreEqual(35f, target.GetValue(drawer));
            drawer.ScrollPixels(-100);
            Assert.Zero(drawer.ScrollOffsetPx);
            Assert.AreEqual(0f, target.GetValue(drawer));
        }

        [Test]
        public void StickUsesEntirePreferredVectorOrOtherHandOutsideDeadzone()
        {
            var merge = typeof(MinimalPlayerController).GetMethod("MergeSticks", Static);
            Vector2 Pick(Vector2 right, Vector2 left, bool preferLeft) =>
                (Vector2)merge.Invoke(null, new object[] { right, left, preferLeft });
            Assert.AreEqual(Vector2.left, Pick(Vector2.up, Vector2.left, true));
            Assert.AreEqual(Vector2.up, Pick(Vector2.up, Vector2.left, false));
            Assert.AreEqual(Vector2.left, Pick(Vector2.up * .1f, Vector2.left, false));
            Assert.AreEqual(Vector2.up, Pick(Vector2.up, Vector2.left * .1f, true));
            Assert.AreEqual(Vector2.zero, Pick(Vector2.zero, Vector2.up * .1f, true));
        }

        [TestCase(.62f, 0f, 1f, 0)]
        [TestCase(.75f, .5f, 1f, 0)]
        [TestCase(-.8f, .65f, 1f, 0)]
        [TestCase(-.8f, .3f, .99f, 0)]
        [TestCase(-.8f, .3f, 1f, -5)]
        [TestCase(.9f, -.3f, 1f, 5)]
        public void SeekRequiresDominantHorizontalAxisAndElapsedCooldown(float x, float y, float now, int expected)
        {
            var step = typeof(MinimalPlayerController).GetMethod("StickSeekStep", Static);
            Assert.AreEqual(expected, step.Invoke(null, new object[] { new Vector2(x, y), now, 1f }));
        }

        [Test]
        public void OnlineCooldownKeepsSectionAndScopeWithoutFilteringQueue()
        {
            var panel = _root.AddComponent<PlayerQueuePanel>();
            var type = typeof(PlayerQueuePanel);
            type.GetProperty("View").SetValue(panel, "search");
            type.GetField("section", Instance).SetValue(panel, "search");
            var search = (VideoSearchState)type.GetField("_videoSearch", Instance).GetValue(panel);
            search.Apply(false, "risk", 30, Time.unscaledTime);
            type.GetMethod("Submit", Instance).Invoke(panel, new object[] { "海边" });
            Assert.AreEqual(SearchScope.OnlineVideo, type.GetField("searchScope", Instance).GetValue(panel));
            Assert.AreEqual("search", type.GetField("section", Instance).GetValue(panel));
            Assert.AreEqual("海边", type.GetField("term", Instance).GetValue(panel));
            Assert.AreEqual("搜索过快，请稍后再试", type.GetField("feedback", Instance).GetValue(panel));
        }

        [Test]
        public void PlaybackSpeedClampsAndLiveDoesNotOverwriteVodPreference()
        {
            var backend = _root.AddComponent<UnityVideoPlayerBackend>();
            var type = typeof(UnityVideoPlayerBackend);
            var item = type.GetField("_activeItem", Instance);
            float Speed() => (float)type.GetProperty("PlaybackSpeed", Instance).GetValue(backend);
            Assert.AreEqual(1f, Speed());
            backend.SetPlaybackSpeed(.1f);
            Assert.AreEqual(.75f, Speed());
            backend.SetPlaybackSpeed(4f);
            Assert.AreEqual(2f, Speed());
            backend.SetPlaybackSpeed(1.25f);
            item.SetValue(backend, new MediaItem { IsLive = true });
            backend.SetPlaybackSpeed(1.5f);
            Assert.AreEqual(1f, Speed());
            item.SetValue(backend, new MediaItem());
            Assert.AreEqual(1.25f, Speed());
        }

        [Test]
        public void DanmakuLayer_PausedSdfToLegacyToggleUpdatesOutlineWidthAndResumesCleanly()
        {
            bool prevUseSdf = SpatialCrispText.UseSdf;
            try
            {
                SpatialCrispText.UseSdf = true;
                var layer = _root.AddComponent<SpatialDanmakuLayer>();
                layer.ConfigureViewport(1.6f, 0.9f, 0f);
                var items = new List<DanmakuItem>
                {
                    new DanmakuItem { Id = "1", TimeSeconds = 0.2, Text = "测试暂停切换描边与宽度" },
                    new DanmakuItem { Id = "2", TimeSeconds = 0.5, Text = "第二条弹幕内容较长用来检验重新测量" },
                    new DanmakuItem { Id = "3", TimeSeconds = 1.4, Text = "恢复播放后复用的新弹幕" }
                };
                layer.LoadItems(items);
                layer.Tick(1.0);
                Assert.AreEqual(2, layer.ActiveBulletCount, "Expected two active bullets at t=1.0");

                var layerType = typeof(SpatialDanmakuLayer);
                var activeList = (IList)layerType.GetField("_active", Instance).GetValue(layer);
                var tails = (float[])layerType.GetField("_tails", Instance).GetValue(layer);
                var lateUpdateMethod = layerType.GetMethod("LateUpdate", Instance);
                object firstBullet = activeList[0];
                var bulletType = firstBullet.GetType();
                var rectField = bulletType.GetField("Rect");
                var widthField = bulletType.GetField("Width");
                var laneField = bulletType.GetField("Lane");
                var outlineField = bulletType.GetField("Outline");
                var labelField = bulletType.GetField("Label");
                var crispField = bulletType.GetField("Crisp");

                bool sdfAvailable = typeof(SpatialFontUtility)
                    .GetMethod("GetChineseTmpFont", BindingFlags.Public | BindingFlags.Static)
                    .Invoke(null, null) != null;
                if (sdfAvailable)
                {
                    Assert.IsTrue(((SpatialCrispText)crispField.GetValue(firstBullet)).IsUsingSdf,
                        "Initial bullet should use SDF when CJK TMP font is available");
                    Assert.IsNull(outlineField.GetValue(firstBullet), "SDF bullet should not create legacy Outline");
                }

                var firstRect = (RectTransform)rectField.GetValue(firstBullet);
                float pausedX = firstRect.anchoredPosition.x;

                // Pause at same timestamp (t=1.0), change typography size AND toggle SDF -> Legacy, then invoke LateUpdate.
                SpatialCrispText.UseSdf = false;
                layer.SetStyle(2, 1, 2); // Also verifies UpdateTypography() does not mask pending UseSdf change or leave stale fontSize
                lateUpdateMethod.Invoke(layer, null);

                int expectedFontSize = (int)layerType.GetField("_fontSize", Instance).GetValue(layer);
                for (int i = 0; i < activeList.Count; i++)
                {
                    object b = activeList[i];
                    var outline = (Outline)outlineField.GetValue(b);
                    Assert.IsNotNull(outline, "Paused bullet must lazily create Outline when switching to Legacy mode");
                    Assert.IsTrue(outline.enabled, "Outline must be enabled in Legacy mode");
                    Assert.Greater(outline.effectDistance.x, 0f);
                    var rect = (RectTransform)rectField.GetValue(b);
                    float w = (float)widthField.GetValue(b);
                    int lane = (int)laneField.GetValue(b);
                    Assert.AreEqual(w, rect.sizeDelta.x, 0.01f, "Rect.sizeDelta.x must match re-measured Width");
                    Assert.GreaterOrEqual(tails[lane], rect.anchoredPosition.x + w - 0.01f, "Lane tail must reflect updated width");
                    var label = (Text)labelField.GetValue(b);
                    Assert.AreEqual(expectedFontSize, label.fontSize, "Active bullet fontSize must stay synced with _fontSize");
                    var crisp = (SpatialCrispText)crispField.GetValue(b);
                    Assert.IsFalse(crisp.IsUsingSdf);
                    Assert.AreEqual(label.preferredWidth + 12f * UiType.Oversample, w, 0.5f, "Width must reflect Legacy Text preferredWidth");
                }
                Assert.AreEqual(pausedX, firstRect.anchoredPosition.x, 0.001f, "Paused bullet must not jump when syncing font mode");

                // Resume playback in Legacy mode: bullets respawn/advance cleanly with Outline.
                layer.Tick(1.45);
                Assert.GreaterOrEqual(layer.ActiveBulletCount, 2);
                for (int i = 0; i < activeList.Count; i++)
                {
                    var outline = (Outline)outlineField.GetValue(activeList[i]);
                    Assert.IsNotNull(outline);
                    Assert.IsTrue(outline.enabled);
                }

                // Pause at t=1.45 again, toggle back to SDF, and invoke Tick(1.45) (same timestamp) to verify paused sync back.
                SpatialCrispText.UseSdf = true;
                layer.Tick(1.45);
                for (int i = 0; i < activeList.Count; i++)
                {
                    object b = activeList[i];
                    var crisp = (SpatialCrispText)crispField.GetValue(b);
                    var outline = (Outline)outlineField.GetValue(b);
                    if (sdfAvailable)
                    {
                        Assert.IsTrue(crisp.IsUsingSdf, "Bullet must return to SDF rendering");
                        Assert.IsNotNull(outline);
                        Assert.IsFalse(outline.enabled, "Legacy Outline must disable when returning to SDF");
                    }
                    var rect = (RectTransform)rectField.GetValue(b);
                    float w = (float)widthField.GetValue(b);
                    Assert.AreEqual(w, rect.sizeDelta.x, 0.01f);
                }
            }
            finally
            {
                SpatialCrispText.UseSdf = prevUseSdf;
            }
        }

        [Test]
        public void CommentDrawer_LiveChatAppendAndRollingEvictionPreservesPreallocatedCapacity()
        {
            var drawerObj = new GameObject("DrawerRoot", typeof(RectTransform));
            drawerObj.transform.SetParent(_root.transform, false);
            var viewportObj = new GameObject("Viewport", typeof(RectTransform));
            viewportObj.transform.SetParent(drawerObj.transform, false);
            var vpRect = viewportObj.GetComponent<RectTransform>();
            vpRect.sizeDelta = new Vector2(800f, 1000f);
            var bodyObj = new GameObject("BodyLabel", typeof(RectTransform));
            bodyObj.transform.SetParent(viewportObj.transform, false);
            var bodyText = bodyObj.AddComponent<Text>();

            var drawer = _root.AddComponent<SpatialCommentDrawer>();
            drawer.Configure(drawerObj, null, bodyText, null, null, null);
            drawer.OpenForLiveChat("LiveTest", 42, null, null);

            var drawerType = typeof(SpatialCommentDrawer);
            var commentsList = (List<CommentEntry>)drawerType.GetField("_comments", Instance).GetValue(drawer);
            int initialCommentsCapacity = commentsList.Capacity;
            Assert.GreaterOrEqual(initialCommentsCapacity, 201, "OpenForLiveChat must pre-reserve MaxLiveChatRows + 1 on _comments");
            object rowLayouts = drawerType.GetField("_rowLayouts", Instance).GetValue(drawer);
            var capacityProp = rowLayouts.GetType().GetProperty("Capacity");
            int initialCapacity = (int)capacityProp.GetValue(rowLayouts);
            Assert.GreaterOrEqual(initialCapacity, 200, "OpenForLiveChat must pre-reserve MaxLiveChatRows capacity");
            var expandedSet = (HashSet<int>)drawerType.GetField("_expandedIndices", Instance).GetValue(drawer);

            for (int i = 0; i < 200; i++)
            {
                drawer.AppendLiveMessage(new LiveChatMessage
                {
                    Author = "观众" + i,
                    Text = "第 " + i + " 条直播弹幕消息内容"
                });
                Assert.AreEqual(initialCommentsCapacity, commentsList.Capacity, "Appending live message #" + i + " must not reallocate _comments");
                Assert.AreEqual(initialCapacity, (int)capacityProp.GetValue(rowLayouts), "Appending live message #" + i + " must not reallocate _rowLayouts");
            }

            // Expand row 0 (will be evicted) and row 15 (should shift to 10 after 5 evictions).
            drawer.ToggleExpandComment(0);
            drawer.ToggleExpandComment(15);
            for (int i = 200; i < 205; i++)
            {
                drawer.AppendLiveMessage(new LiveChatMessage
                {
                    Author = "观众" + i,
                    Text = "第 " + i + " 条直播弹幕消息内容"
                });
                Assert.AreEqual(initialCommentsCapacity, commentsList.Capacity, "Rolling eviction #" + i + " must not reallocate _comments");
                Assert.AreEqual(initialCapacity, (int)capacityProp.GetValue(rowLayouts), "Rolling eviction #" + i + " must not reallocate _rowLayouts");
            }

            Assert.AreEqual(200, drawer.LoadedCount);
            Assert.IsFalse(expandedSet.Contains(0), "Evicted expanded index must be dropped");
            Assert.IsTrue(expandedSet.Contains(10), "Surviving expanded index must shift cleanly from 15 to 10");
            Assert.Greater(drawer.TotalContentPx, 0f);

            // Scroll across rows and verify active pool rows carry unique, in-range bindings with no stale active slots.
            drawer.ScrollPixels(-400f);
            drawer.ScrollPixels(180f);
            var rowPool = (IList)drawerType.GetField("_rowPool", Instance).GetValue(drawer);
            var seenBindings = new HashSet<int>();
            for (int p = 0; p < rowPool.Count; p++)
            {
                object rv = rowPool[p];
                var rvType = rv.GetType();
                var rootGo = (GameObject)rvType.GetField("Root").GetValue(rv);
                int boundIdx = (int)rvType.GetField("BoundCommentIndex").GetValue(rv);
                if (rootGo.activeSelf)
                {
                    Assert.GreaterOrEqual(boundIdx, 0);
                    Assert.Less(boundIdx, drawer.LoadedCount);
                    Assert.IsTrue(seenBindings.Add(boundIdx), "Duplicate active row binding for comment " + boundIdx);
                }
                else
                {
                    Assert.AreEqual(-1, boundIdx, "Inactive row slot must clear BoundCommentIndex");
                }
            }
            Assert.Greater(seenBindings.Count, 0, "Expected at least one active visible comment row");
            drawer.Close();
        }
    }
}
