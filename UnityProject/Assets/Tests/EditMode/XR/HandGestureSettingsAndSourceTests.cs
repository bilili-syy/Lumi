using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using PhotonVR.Core;
using PhotonVR.UI;
using PhotonVR.XR;
using UnityEngine;

namespace PhotonVR.Tests.XR
{
    [TestFixture]
    public sealed class HandGestureSettingsAndSourceTests
    {
        private sealed class InMemoryGestureSettingsStorage : IHandGestureSettingsStorage
        {
            private readonly Dictionary<string, int> _data = new Dictionary<string, int>();
            public int SaveCount { get; private set; }

            public bool HasKey(string key) => _data.ContainsKey(key);
            public int GetInt(string key, int defaultValue) => _data.TryGetValue(key, out int v) ? v : defaultValue;
            public void SetInt(string key, int value) => _data[key] = value;
            public void DeleteKey(string key) => _data.Remove(key);
            public void Save() => SaveCount++;
        }

        [Test]
        public void SettingsStore_DefaultsTrueAndPersistsSaveLoadReset()
        {
            var storage = new InMemoryGestureSettingsStorage();
            var store = new HandGestureSettingsStore(storage);

            Assert.AreEqual("photonvr.gesture.enabled", HandGestureSettingsStore.PrefKeyGestureEnabled);
            Assert.IsTrue(store.LoadEnabled());

            store.SaveEnabled(false);
            Assert.IsFalse(store.LoadEnabled());
            Assert.AreEqual(0, storage.GetInt(HandGestureSettingsStore.PrefKeyGestureEnabled, 1));
            Assert.AreEqual(1, storage.SaveCount);

            store.SaveEnabled(true);
            Assert.IsTrue(store.LoadEnabled());
            Assert.AreEqual(1, storage.GetInt(HandGestureSettingsStore.PrefKeyGestureEnabled, 0));

            store.SaveEnabled(false);
            store.ResetToDefault();
            Assert.IsTrue(store.LoadEnabled());
        }

        [Test]
        public void XRHandGestureInputSource_SimulateGestureHonorsEnableAndConflictGuards()
        {
            var go = new GameObject("TestHandGestureSource");
            try
            {
                var source = go.AddComponent<XRHandGestureInputSource>();
                var resolver = new InputConflictResolver();
                bool externalSuppressed = false;
                source.Configure(null, resolver, null, () => externalSuppressed);

                var received = new List<HandGestureCommand>();
                source.GestureRecognized += (cmd, side) => received.Add(cmd);

                // 1. Enabled and unsuppressed -> simulates NextVideo cleanly
                Assert.IsTrue(source.SimulateGesture(HandGestureCommand.NextVideo, HandSide.Right));
                Assert.AreEqual(1, received.Count);
                Assert.AreEqual(HandGestureCommand.NextVideo, received[0]);
                Assert.AreEqual(HandGestureCommand.NextVideo, source.LastCommand);

                // 2. Disabled toggle -> blocked
                source.ResetRecognizer();
                source.GestureEnabled = false;
                Assert.IsFalse(source.SimulateGesture(HandGestureCommand.PreviousVideo, HandSide.Right));
                Assert.AreEqual(1, received.Count);

                // 3. Re-enabled, but Modal open in InputConflictResolver -> blocked
                source.GestureEnabled = true;
                resolver.IsModalOrCommentsFocused = true;
                Assert.IsFalse(source.SimulateGesture(HandGestureCommand.TogglePlayPause, HandSide.Right));
                Assert.AreEqual(1, received.Count);

                // 4. External UI guard (e.g. tools open / panorama) -> blocked
                resolver.IsModalOrCommentsFocused = false;
                externalSuppressed = true;
                Assert.IsFalse(source.SimulateGesture(HandGestureCommand.TogglePlayPause, HandSide.Left));
                Assert.AreEqual(1, received.Count);

                // 5. Cleared guards -> TogglePlayPause fires
                externalSuppressed = false;
                Assert.IsTrue(source.SimulateGesture(HandGestureCommand.TogglePlayPause, HandSide.Left));
                Assert.AreEqual(2, received.Count);
                Assert.AreEqual(HandGestureCommand.TogglePlayPause, received[1]);
                Assert.AreEqual(HandSide.Left, source.LastCommandSide);
            }
            finally
            {
                Object.DestroyImmediate(go);
            }
        }

        [Test]
        public void XRHandGestureInputSource_SingleHandTrackingLossDoesNotLockOtherHandOrGrab()
        {
            var go = new GameObject("TestHandTrackingLossIsolation");
            try
            {
                var source = go.AddComponent<XRHandGestureInputSource>();
                var resolver = new InputConflictResolver();
                source.Configure(null, resolver, null, null);

                var received = new List<HandGestureCommand>();
                source.GestureRecognized += (cmd, side) => received.Add(cmd);

                // Left hand tracked then immediately lost
                var leftTracked = new HandPoseFrame
                {
                    Side = HandSide.Left,
                    TimestampSeconds = 1.00,
                    IsTracked = true,
                    HeadLocalPalmPosition = new HandVec3(-0.22f, 0f, 0.42f),
                    HeadLocalPalmNormal = new HandVec3(0f, 0f, 1f),
                    HeadLocalFingerDirection = new HandVec3(0f, 1f, 0f),
                    IndexExtended = true,
                    MiddleExtended = true,
                    RingExtended = true,
                    LittleExtended = true
                };
                source.InjectSimulatedFrame(in leftTracked);

                var leftLost = new HandPoseFrame
                {
                    Side = HandSide.Left,
                    TimestampSeconds = 1.03,
                    IsTracked = false
                };
                source.InjectSimulatedFrame(in leftLost);

                // Global resolver MUST NOT be locked by single-hand gesture tracking loss
                Assert.IsFalse(resolver.IsHandGestureBlocked);
                Assert.IsTrue(resolver.TryBeginGrab(handTracked: true));
                resolver.EndGrab();

                // Right hand open-palm upward flick still triggers NextVideo normally
                Assert.IsTrue(source.SimulateGesture(HandGestureCommand.NextVideo, HandSide.Right));
                Assert.AreEqual(1, received.Count);
                Assert.AreEqual(HandGestureCommand.NextVideo, received[0]);
            }
            finally
            {
                Object.DestroyImmediate(go);
            }
        }

        [Test]
        public void XRHandGestureInputSource_DisabledToggleDoesNotMutateActiveGrab()
        {
            var go = new GameObject("TestDisabledNoMutation");
            try
            {
                var source = go.AddComponent<XRHandGestureInputSource>();
                var resolver = new InputConflictResolver();
                source.Configure(null, resolver, null, null);

                // Simulate active controller/window grab
                Assert.IsTrue(resolver.TryBeginGrab(handTracked: true));
                Assert.IsTrue(resolver.IsGrabActive);
                Assert.IsTrue(resolver.IsDraggingSeekOrWindow);

                // Disable hand gesture and tick + inject lost tracking frame
                source.GestureEnabled = false;
                source.Tick(2.0);
                var lost = new HandPoseFrame { Side = HandSide.Left, TimestampSeconds = 2.02, IsTracked = false };
                Assert.AreEqual(HandGestureCommand.None, source.InjectSimulatedFrame(in lost));

                // Active grab and dragging state must remain untouched
                Assert.IsTrue(resolver.IsGrabActive);
                Assert.IsTrue(resolver.IsDraggingSeekOrWindow);
            }
            finally
            {
                Object.DestroyImmediate(go);
            }
        }

        [Test]
        public void SwipeSurvivesBriefHover_ButDwellAndPressSuppressImmediatelyAtThreshold()
        {
            var go = new GameObject("GestureHover");
            try
            {
                var ray = go.AddComponent<SpatialRayInteractor>();
                var seek = go.AddComponent<SpatialSeekBar>();
                var source = go.AddComponent<XRHandGestureInputSource>();
                source.Configure(null, new InputConflictResolver(), ray);
                var hovered = typeof(SpatialRayInteractor).GetField("_hoveredSeek", BindingFlags.Instance | BindingFlags.NonPublic);
                bool next = false;
                for (int i = 0; i < 10; i++)
                {
                    hovered.SetValue(ray, i >= 2 && i < 7 ? seek : null);
                    var frame = new HandPoseFrame
                    {
                        Side = HandSide.Right, TimestampSeconds = 10 + i * .025, IsTracked = true,
                        HeadLocalPalmPosition = new HandVec3(.22f, -.11f + .22f * i / 9, .42f),
                        HeadLocalPalmNormal = new HandVec3(0f, .25f, .96f),
                        HeadLocalFingerDirection = new HandVec3(0f, .92f, .39f),
                        IndexExtended = true, MiddleExtended = true, RingExtended = true, LittleExtended = true,
                        IndexPinchDistanceMeters = .09f
                    };
                    next |= source.InjectSimulatedFrame(in frame) == HandGestureCommand.NextVideo;
                    Assert.IsFalse(source.IsCurrentlySuppressed);
                }
                Assert.IsTrue(next);
                hovered.SetValue(ray, seek);
                source.Tick(11);
                source.Tick(11.159);
                Assert.IsFalse(source.IsCurrentlySuppressed);
                source.Tick(11.160);
                Assert.IsTrue(source.IsCurrentlySuppressed);
                hovered.SetValue(ray, null);
                source.Tick(11.17);
                Assert.IsFalse(source.IsCurrentlySuppressed);
                typeof(SpatialRayInteractor).GetProperty("IsAnyTriggerHeld").SetValue(ray, true);
                source.Tick(11.18);
                Assert.IsTrue(source.IsCurrentlySuppressed);
            }
            finally { Object.DestroyImmediate(go); }
        }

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
        public void XRHandGestureInputSource_DuplicateAndRegressedTimestampsDoNotFabricateHighVelocity()
        {
            var go = new GameObject("TestTimestampNoSyntheticOffset");
            try
            {
                var source = go.AddComponent<XRHandGestureInputSource>();
                source.ExternallyDriven = true;
                var received = new List<HandGestureCommand>();
                source.GestureRecognized += (cmd, side) => received.Add(cmd);

                // Feed slow partial upward motion from t=5.00 to t=5.10 (below displacement threshold)
                for (int i = 0; i <= 4; i++)
                {
                    var f = new HandPoseFrame
                    {
                        Side = HandSide.Right,
                        TimestampSeconds = 5.00 + i * 0.025,
                        IsTracked = true,
                        HeadLocalPalmPosition = new HandVec3(0.20f, -0.10f + i * 0.015f, 0.42f),
                        HeadLocalPalmNormal = new HandVec3(0f, 0f, 1f),
                        HeadLocalFingerDirection = new HandVec3(0f, 1f, 0f),
                        IndexExtended = true,
                        MiddleExtended = true,
                        RingExtended = true,
                        LittleExtended = true
                    };
                    Assert.AreEqual(HandGestureCommand.None, source.InjectSimulatedFrame(in f));
                }

                // Tick with duplicate and regressed timestamps must not mutate timeline or trigger
                source.Tick(5.10);
                source.Tick(5.10);
                source.Tick(1.00);

                // Duplicate timestamp with huge Y jump (would synthesize 220 m/s if +0.001 were fabricated!)
                var dupJumpRight = new HandPoseFrame
                {
                    Side = HandSide.Right,
                    TimestampSeconds = 5.10,
                    IsTracked = true,
                    HeadLocalPalmPosition = new HandVec3(0.20f, 0.18f, 0.42f),
                    HeadLocalPalmNormal = new HandVec3(0f, 0f, 1f),
                    HeadLocalFingerDirection = new HandVec3(0f, 1f, 0f),
                    IndexExtended = true,
                    MiddleExtended = true,
                    RingExtended = true,
                    LittleExtended = true
                };
                var untrackedLeft = new HandPoseFrame
                {
                    Side = HandSide.Left,
                    TimestampSeconds = 5.10,
                    IsTracked = false
                };
                Assert.AreEqual(HandGestureCommand.None, source.InjectSimulatedFramePair(in untrackedLeft, in dupJumpRight, out _));

                // Regressed timestamp with huge Y jump must also be ignored cleanly
                var regressedRight = dupJumpRight;
                regressedRight.TimestampSeconds = 1.00;
                var regressedLeft = untrackedLeft;
                regressedLeft.TimestampSeconds = 1.00;
                Assert.AreEqual(HandGestureCommand.None, source.InjectSimulatedFramePair(in regressedLeft, in regressedRight, out _));

                Assert.AreEqual(0, received.Count);
            }
            finally
            {
                Object.DestroyImmediate(go);
            }
        }
    }
}
