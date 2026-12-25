using NUnit.Framework;
using PhotonVR.Core;

namespace PhotonVR.Tests
{
    [TestFixture]
    public sealed class HandGestureRecognizerTests
    {
        private static HandPoseFrame MakeOpenPalmFrame(
            HandSide side,
            double t,
            float x,
            float y,
            float z,
            bool indexExt = true,
            bool middleExt = true,
            bool ringExt = true,
            bool littleExt = true,
            bool pinching = false,
            float pinchDist = 0.09f)
        {
            var f = new HandPoseFrame();
            f.Side = side;
            f.TimestampSeconds = t;
            f.IsTracked = true;
            f.HeadLocalPalmPosition = new HandVec3(x, y, z);
            f.HeadLocalPalmNormal = new HandVec3(0f, 0f, 1f);
            f.HeadLocalFingerDirection = new HandVec3(0f, 1f, 0f);
            f.IndexExtended = indexExt;
            f.MiddleExtended = middleExt;
            f.RingExtended = ringExt;
            f.LittleExtended = littleExt;
            f.IsIndexPinching = pinching;
            f.IndexPinchDistanceMeters = pinchDist;
            return f;
        }

        private static HandGestureCommand FeedLinearMotion(
            HandGestureRecognizer recognizer,
            HandSide side,
            double startTime,
            double duration,
            int steps,
            HandVec3 startPos,
            HandVec3 endPos,
            bool indexExt = true,
            bool middleExt = true,
            bool ringExt = true,
            bool littleExt = true,
            bool pinching = false,
            float pinchDist = 0.09f,
            bool suppressed = false)
        {
            HandGestureCommand fired = HandGestureCommand.None;
            for (int i = 0; i < steps; i++)
            {
                float alpha = steps > 1 ? (float)i / (steps - 1) : 1f;
                double t = startTime + duration * alpha;
                float x = startPos.X + (endPos.X - startPos.X) * alpha;
                float y = startPos.Y + (endPos.Y - startPos.Y) * alpha;
                float z = startPos.Z + (endPos.Z - startPos.Z) * alpha;
                HandPoseFrame frame = MakeOpenPalmFrame(side, t, x, y, z, indexExt, middleExt, ringExt, littleExt, pinching, pinchDist);
                HandGestureCommand cmd = recognizer.EvaluateFrame(frame, suppressed);
                if (cmd != HandGestureCommand.None && fired == HandGestureCommand.None)
                {
                    fired = cmd;
                }
            }
            return fired;
        }

        [Test]
        public void AirFlickUp_RightAndLeftHandTriggerNextVideo()
        {
            var recognizer = new HandGestureRecognizer();

            HandGestureCommand rightCmd = FeedLinearMotion(
                recognizer, HandSide.Right, 1.0, 0.20, 11,
                new HandVec3(0.20f, -0.10f, 0.42f),
                new HandVec3(0.21f, 0.12f, 0.42f));
            Assert.AreEqual(HandGestureCommand.NextVideo, rightCmd);

            // Wait past cooldown, then test left hand flick up
            HandGestureCommand leftCmd = FeedLinearMotion(
                recognizer, HandSide.Left, 2.5, 0.20, 11,
                new HandVec3(-0.20f, -0.10f, 0.42f),
                new HandVec3(-0.21f, 0.12f, 0.42f));
            Assert.AreEqual(HandGestureCommand.NextVideo, leftCmd);
        }

        [Test]
        public void AirFlickDown_TriggersPreviousVideo()
        {
            var recognizer = new HandGestureRecognizer();

            HandGestureCommand cmd = FeedLinearMotion(
                recognizer, HandSide.Right, 1.0, 0.20, 11,
                new HandVec3(0.20f, 0.12f, 0.42f),
                new HandVec3(0.20f, -0.10f, 0.42f));
            Assert.AreEqual(HandGestureCommand.PreviousVideo, cmd);
        }

        [Test]
        public void RecoilSuppression_ImmediateHandDropAfterUpFlickDoesNotTriggerPrevious()
        {
            var recognizer = new HandGestureRecognizer();

            // 1. Flick up -> NextVideo (triggers around t = 1.14..1.20)
            HandGestureCommand upCmd = FeedLinearMotion(
                recognizer, HandSide.Right, 1.0, 0.20, 11,
                new HandVec3(0.20f, -0.10f, 0.42f),
                new HandVec3(0.20f, 0.12f, 0.42f));
            Assert.AreEqual(HandGestureCommand.NextVideo, upCmd);
            Assert.IsTrue(recognizer.IsHandInRecoilSuppression(HandSide.Right));

            // 2. Immediate return drop continuing past the 0.65s cooldown without pausing
            HandGestureCommand dropCmd1 = FeedLinearMotion(
                recognizer, HandSide.Right, 1.24, 0.45, 19,
                new HandVec3(0.20f, 0.12f, 0.42f),
                new HandVec3(0.20f, -0.18f, 0.42f));
            Assert.AreEqual(HandGestureCommand.None, dropCmd1);

            // Continue fast downward recoil right after cooldown expires (still moving, never settled)
            HandGestureCommand dropCmd2 = FeedLinearMotion(
                recognizer, HandSide.Right, 1.71, 0.22, 10,
                new HandVec3(0.20f, -0.18f, 0.42f),
                new HandVec3(0.20f, -0.40f, 0.42f));
            Assert.AreEqual(HandGestureCommand.None, dropCmd2);

            // 3. Hand settles still for > 0.12s -> unlocks recoil suppression
            for (int i = 0; i < 8; i++)
            {
                HandPoseFrame still = MakeOpenPalmFrame(HandSide.Right, 1.96 + i * 0.025, 0.20f, 0.10f, 0.42f);
                // Keep hand steady at y = -0.40 -> first move slowly or hold at -0.40
                still.HeadLocalPalmPosition = new HandVec3(0.20f, -0.40f, 0.42f);
                Assert.AreEqual(HandGestureCommand.None, recognizer.EvaluateFrame(still, false));
            }
            Assert.IsFalse(recognizer.IsHandInRecoilSuppression(HandSide.Right));

            // 4. Now a deliberate downward flick triggers PreviousVideo
            HandGestureCommand realDown = FeedLinearMotion(
                recognizer, HandSide.Right, 2.20, 0.20, 11,
                new HandVec3(0.20f, -0.40f, 0.42f),
                new HandVec3(0.20f, -0.62f, 0.42f));
            Assert.AreEqual(HandGestureCommand.PreviousVideo, realDown);
        }

        [Test]
        public void HorizontalFistAndPinchFlicks_DoNotTrigger()
        {
            var recognizer = new HandGestureRecognizer();

            // Horizontal swipe (dx = 0.28m, dy = 0.04m)
            HandGestureCommand horiz = FeedLinearMotion(
                recognizer, HandSide.Right, 1.0, 0.20, 11,
                new HandVec3(-0.14f, 0.0f, 0.42f),
                new HandVec3(0.14f, 0.04f, 0.42f));
            Assert.AreEqual(HandGestureCommand.None, horiz);

            // Closed fist upward flick
            HandGestureCommand fist = FeedLinearMotion(
                recognizer, HandSide.Right, 2.0, 0.20, 11,
                new HandVec3(0.20f, -0.10f, 0.42f),
                new HandVec3(0.20f, 0.14f, 0.42f),
                indexExt: false, middleExt: false, ringExt: false, littleExt: false);
            Assert.AreEqual(HandGestureCommand.None, fist);

            // Pinching upward flick (bool flag)
            HandGestureCommand pinchFlag = FeedLinearMotion(
                recognizer, HandSide.Right, 3.0, 0.20, 11,
                new HandVec3(0.20f, -0.10f, 0.42f),
                new HandVec3(0.20f, 0.14f, 0.42f),
                pinching: true);
            Assert.AreEqual(HandGestureCommand.None, pinchFlag);

            // Pinching upward flick (distance below threshold)
            HandGestureCommand pinchDist = FeedLinearMotion(
                recognizer, HandSide.Right, 4.0, 0.20, 11,
                new HandVec3(0.20f, -0.10f, 0.42f),
                new HandVec3(0.20f, 0.14f, 0.42f),
                pinching: false, pinchDist: 0.020f);
            Assert.AreEqual(HandGestureCommand.None, pinchDist);
        }

        [Test]
        public void PalmStopHold_TriggersOnceAtDurationAndRequiresReleaseAndCooldown()
        {
            var recognizer = new HandGestureRecognizer();
            int triggerCount = 0;

            // Hold steady forward palm for 0.40s -> should NOT trigger yet (needs 0.45s)
            for (int i = 0; i <= 16; i++)
            {
                HandPoseFrame f = MakeOpenPalmFrame(HandSide.Right, 1.0 + i * 0.025, 0.20f, 0.0f, 0.42f);
                HandGestureCommand cmd = recognizer.EvaluateFrame(f, false);
                if (cmd == HandGestureCommand.TogglePlayPause) triggerCount++;
            }
            Assert.AreEqual(0, triggerCount);

            // Continue holding past 0.45s and all the way to 2.50s -> triggers exactly ONCE (latched)
            for (int i = 17; i <= 60; i++)
            {
                HandPoseFrame f = MakeOpenPalmFrame(HandSide.Right, 1.0 + i * 0.025, 0.20f, 0.0f, 0.42f);
                HandGestureCommand cmd = recognizer.EvaluateFrame(f, false);
                if (cmd == HandGestureCommand.TogglePlayPause) triggerCount++;
            }
            Assert.AreEqual(1, triggerCount);
            Assert.IsTrue(recognizer.IsHandPalmHoldLatched(HandSide.Right));

            // Brief release (0.15s < 0.25s) -> still latched, re-holding does NOT trigger
            for (int i = 1; i <= 6; i++)
            {
                HandPoseFrame fist = MakeOpenPalmFrame(HandSide.Right, 2.50 + i * 0.025, 0.20f, 0.0f, 0.42f, false, false, false, false);
                Assert.AreEqual(HandGestureCommand.None, recognizer.EvaluateFrame(fist, false));
            }
            Assert.IsTrue(recognizer.IsHandPalmHoldLatched(HandSide.Right));

            for (int i = 1; i <= 25; i++)
            {
                HandPoseFrame f = MakeOpenPalmFrame(HandSide.Right, 2.65 + i * 0.025, 0.20f, 0.0f, 0.42f);
                Assert.AreEqual(HandGestureCommand.None, recognizer.EvaluateFrame(f, false));
            }

            // Full release (>= 0.30s) -> unlatches
            for (int i = 1; i <= 14; i++)
            {
                HandPoseFrame fist = MakeOpenPalmFrame(HandSide.Right, 3.30 + i * 0.025, 0.20f, 0.0f, 0.42f, false, false, false, false);
                Assert.AreEqual(HandGestureCommand.None, recognizer.EvaluateFrame(fist, false));
            }
            Assert.IsFalse(recognizer.IsHandPalmHoldLatched(HandSide.Right));

            // Hold steady forward palm again (>= 0.45s, well past 0.80s cooldown) -> triggers second time
            for (int i = 1; i <= 24; i++)
            {
                HandPoseFrame f = MakeOpenPalmFrame(HandSide.Right, 3.70 + i * 0.025, 0.20f, 0.0f, 0.42f);
                if (recognizer.EvaluateFrame(f, false) == HandGestureCommand.TogglePlayPause)
                {
                    triggerCount++;
                }
            }
            Assert.AreEqual(2, triggerCount);
        }

        [Test]
        public void PalmStopHold_RejectsFastJitterAndWrongOrientation()
        {
            var recognizer = new HandGestureRecognizer();

            // Palm facing backward (dot = -1)
            for (int i = 0; i <= 30; i++)
            {
                HandPoseFrame f = MakeOpenPalmFrame(HandSide.Right, 1.0 + i * 0.025, 0.20f, 0.0f, 0.42f);
                f.HeadLocalPalmNormal = new HandVec3(0f, 0f, -1f);
                Assert.AreEqual(HandGestureCommand.None, recognizer.EvaluateFrame(f, false));
            }

            // Fingers pointing downward (dot = -1)
            for (int i = 0; i <= 30; i++)
            {
                HandPoseFrame f = MakeOpenPalmFrame(HandSide.Right, 2.0 + i * 0.025, 0.20f, 0.0f, 0.42f);
                f.HeadLocalFingerDirection = new HandVec3(0f, -1f, 0f);
                Assert.AreEqual(HandGestureCommand.None, recognizer.EvaluateFrame(f, false));
            }

            // Moving too fast (0.32 m/s > 0.18 m/s)
            for (int i = 0; i <= 30; i++)
            {
                float x = 0.20f + (i % 2 == 0 ? 0f : 0.008f); // 0.008m / 0.025s = 0.32 m/s
                HandPoseFrame f = MakeOpenPalmFrame(HandSide.Right, 3.0 + i * 0.025, x, 0.0f, 0.42f);
                Assert.AreEqual(HandGestureCommand.None, recognizer.EvaluateFrame(f, false));
            }
        }

        [Test]
        public void TrackingLossAndSuppression_ClearPendingStateWithoutRecoveryJumpTrigger()
        {
            var recognizer = new HandGestureRecognizer();

            // Build partial upward flick (below 0.14m threshold)
            Assert.AreEqual(HandGestureCommand.None, FeedLinearMotion(
                recognizer, HandSide.Right, 1.0, 0.10, 5,
                new HandVec3(0.20f, -0.10f, 0.42f),
                new HandVec3(0.20f, -0.02f, 0.42f)));

            // Tracking lost for one frame
            var lost = new HandPoseFrame { Side = HandSide.Right, TimestampSeconds = 1.12, IsTracked = false };
            Assert.AreEqual(HandGestureCommand.None, recognizer.EvaluateFrame(lost, false));

            // Tracking resumes much higher (teleport jump) -> MUST NOT synthesize fake flick!
            HandPoseFrame jumped = MakeOpenPalmFrame(HandSide.Right, 1.15, 0.20f, 0.25f, 0.42f);
            Assert.AreEqual(HandGestureCommand.None, recognizer.EvaluateFrame(jumped, false));

            // Suppression during palm hold clears accumulated hold time
            for (int i = 0; i < 14; i++) // 0.35s hold
            {
                HandPoseFrame f = MakeOpenPalmFrame(HandSide.Left, 2.0 + i * 0.025, -0.20f, 0.0f, 0.42f);
                Assert.AreEqual(HandGestureCommand.None, recognizer.EvaluateFrame(f, false));
            }
            // Suppressed frame clears hold accumulator
            Assert.AreEqual(HandGestureCommand.None, recognizer.EvaluateFrame(
                MakeOpenPalmFrame(HandSide.Left, 2.375, -0.20f, 0.0f, 0.42f), true));

            // Another 0.20s after unsuppressing should NOT trigger (must accumulate full 0.45s again)
            for (int i = 0; i < 8; i++)
            {
                HandPoseFrame f = MakeOpenPalmFrame(HandSide.Left, 2.40 + i * 0.025, -0.20f, 0.0f, 0.42f);
                Assert.AreEqual(HandGestureCommand.None, recognizer.EvaluateFrame(f, false));
            }
        }

        [Test]
        public void SimultaneousBothHandsFlick_GlobalCooldownFiresOnlyOnce()
        {
            var recognizer = new HandGestureRecognizer();
            int firedCount = 0;

            for (int i = 0; i < 11; i++)
            {
                float alpha = i / 10f;
                double t = 1.0 + 0.20 * alpha;
                float y = -0.10f + 0.24f * alpha;

                HandGestureCommand leftCmd = recognizer.EvaluateFrame(
                    MakeOpenPalmFrame(HandSide.Left, t, -0.20f, y, 0.42f), false);
                if (leftCmd != HandGestureCommand.None) firedCount++;

                HandGestureCommand rightCmd = recognizer.EvaluateFrame(
                    MakeOpenPalmFrame(HandSide.Right, t, 0.20f, y, 0.42f), false);
                if (rightCmd != HandGestureCommand.None) firedCount++;
            }

            Assert.AreEqual(1, firedCount);
        }

        [Test]
        public void InputConflictResolver_BlocksAirGesturesOnHigherPriorityStates()
        {
            var resolver = new InputConflictResolver();

            Assert.IsFalse(resolver.IsHandGestureBlocked);
            Assert.IsTrue(resolver.CanAcceptAirGesture(pointerHoveringUi: false, activeRayOrStickInteraction: false));

            // Hovering interactive UI or active ray/stick blocks air gestures
            Assert.IsFalse(resolver.CanAcceptAirGesture(pointerHoveringUi: true, activeRayOrStickInteraction: false));
            Assert.IsFalse(resolver.CanAcceptAirGesture(pointerHoveringUi: false, activeRayOrStickInteraction: true));

            // Modal / comments focus blocks air gestures
            resolver.IsModalOrCommentsFocused = true;
            Assert.IsTrue(resolver.IsHandGestureBlocked);
            Assert.IsFalse(resolver.CanAcceptAirGesture(false, false));
            resolver.IsModalOrCommentsFocused = false;
            Assert.IsTrue(resolver.CanAcceptAirGesture(false, false));

            // SeekBar / Window drag blocks air gestures
            resolver.IsDraggingSeekOrWindow = true;
            Assert.IsTrue(resolver.IsHandGestureBlocked);
            Assert.IsFalse(resolver.CanAcceptAirGesture(false, false));
            resolver.IsDraggingSeekOrWindow = false;

            // Active grab blocks air gestures
            Assert.IsTrue(resolver.TryBeginGrab(handTracked: true));
            Assert.IsTrue(resolver.IsHandGestureBlocked);
            resolver.EndGrab();
            Assert.IsFalse(resolver.IsHandGestureBlocked);

            // Post-modal release debounce blocks air gestures until sticks/triggers release
            resolver.RequireInputReleaseBeforeResume();
            Assert.IsTrue(resolver.IsHandGestureBlocked);
            Assert.IsFalse(resolver.CanAcceptAirGesture(false, false));
            Assert.IsTrue(resolver.UpdatePostModalRelease(false, false, 0f, 0f));
            Assert.IsFalse(resolver.IsHandGestureBlocked);

            // Hand tracking loss blocks until pinch released
            resolver.OnHandTrackingLost();
            Assert.IsTrue(resolver.IsHandGestureBlocked);
            resolver.OnHandPinchReleased();
            Assert.IsFalse(resolver.IsHandGestureBlocked);
        }

        [Test]
        public void PalmStopHold_DualHandContinuousHoldFiresOnlyOnceUntilBothRelease()
        {
            var recognizer = new HandGestureRecognizer();
            int triggerCount = 0;

            // Both hands hold steady forward palm continuously for 2.25s (well past 0.80s cooldown)
            for (int i = 0; i <= 90; i++)
            {
                double t = 1.0 + i * 0.025;
                if (recognizer.EvaluateFrame(MakeOpenPalmFrame(HandSide.Left, t, -0.20f, 0f, 0.42f), false) == HandGestureCommand.TogglePlayPause)
                    triggerCount++;
                if (recognizer.EvaluateFrame(MakeOpenPalmFrame(HandSide.Right, t, 0.20f, 0f, 0.42f), false) == HandGestureCommand.TogglePlayPause)
                    triggerCount++;
            }
            Assert.AreEqual(1, triggerCount);
            Assert.IsTrue(recognizer.IsPalmHoldLatched);

            // Drop ONLY left hand for 0.50s while right hand keeps holding -> remains latched
            for (int i = 1; i <= 20; i++)
            {
                double t = 3.25 + i * 0.025;
                Assert.AreEqual(HandGestureCommand.None, recognizer.EvaluateFrame(
                    MakeOpenPalmFrame(HandSide.Left, t, -0.20f, -0.25f, 0.42f, false, false, false, false), false));
                Assert.AreEqual(HandGestureCommand.None, recognizer.EvaluateFrame(
                    MakeOpenPalmFrame(HandSide.Right, t, 0.20f, 0f, 0.42f), false));
            }
            Assert.IsTrue(recognizer.IsPalmHoldLatched);

            // Drop BOTH hands for 0.30s -> unlatches
            for (int i = 1; i <= 13; i++)
            {
                double t = 3.75 + i * 0.025;
                Assert.AreEqual(HandGestureCommand.None, recognizer.EvaluateFrame(
                    MakeOpenPalmFrame(HandSide.Left, t, -0.20f, -0.25f, 0.42f, false, false, false, false), false));
                Assert.AreEqual(HandGestureCommand.None, recognizer.EvaluateFrame(
                    MakeOpenPalmFrame(HandSide.Right, t, 0.20f, -0.25f, 0.42f, false, false, false, false), false));
            }
            Assert.IsFalse(recognizer.IsPalmHoldLatched);

            // Raise right hand again for >= 0.45s -> triggers second time
            for (int i = 1; i <= 22; i++)
            {
                double t = 4.10 + i * 0.025;
                if (recognizer.EvaluateFrame(MakeOpenPalmFrame(HandSide.Right, t, 0.20f, 0f, 0.42f), false) == HandGestureCommand.TogglePlayPause)
                    triggerCount++;
            }
            Assert.AreEqual(2, triggerCount);
        }

        [Test]
        public void RecoilSuppression_LongFrameGapDuringRecoilDoesNotBypassStillnessUnlock()
        {
            var recognizer = new HandGestureRecognizer();

            // 1. Flick up -> NextVideo (triggers around t = 1.14..1.20, cooldown until ~1.85)
            HandGestureCommand upCmd = FeedLinearMotion(
                recognizer, HandSide.Right, 1.0, 0.20, 11,
                new HandVec3(0.20f, -0.10f, 0.42f),
                new HandVec3(0.20f, 0.12f, 0.42f));
            Assert.AreEqual(HandGestureCommand.NextVideo, upCmd);
            Assert.IsTrue(recognizer.IsHandInRecoilSuppression(HandSide.Right));

            // 2. Begin downward recoil until t = 1.65 (still inside cooldown)
            Assert.AreEqual(HandGestureCommand.None, FeedLinearMotion(
                recognizer, HandSide.Right, 1.25, 0.40, 17,
                new HandVec3(0.20f, 0.12f, 0.42f),
                new HandVec3(0.20f, -0.08f, 0.42f)));

            // 3. Insert a 0.27s frame gap (> MaxFrameGapSeconds = 0.25s) crossing cooldown end (t = 1.92 > 1.85)
            //    and immediately continue fast downward recoil -> MUST NOT trigger PreviousVideo!
            Assert.AreEqual(HandGestureCommand.None, FeedLinearMotion(
                recognizer, HandSide.Right, 1.92, 0.20, 11,
                new HandVec3(0.20f, -0.08f, 0.42f),
                new HandVec3(0.20f, -0.32f, 0.42f)));
            Assert.IsTrue(recognizer.IsHandInRecoilSuppression(HandSide.Right));

            // 4. Settle still for >= 0.08s -> unlocks recoil suppression
            for (int i = 1; i <= 6; i++)
            {
                HandPoseFrame still = MakeOpenPalmFrame(HandSide.Right, 2.12 + i * 0.025, 0.20f, -0.32f, 0.42f);
                Assert.AreEqual(HandGestureCommand.None, recognizer.EvaluateFrame(still, false));
            }
            Assert.IsFalse(recognizer.IsHandInRecoilSuppression(HandSide.Right));

            // 5. Deliberate downward flick now fires PreviousVideo
            HandGestureCommand downCmd = FeedLinearMotion(
                recognizer, HandSide.Right, 2.30, 0.20, 11,
                new HandVec3(0.20f, -0.32f, 0.42f),
                new HandVec3(0.20f, -0.54f, 0.42f));
            Assert.AreEqual(HandGestureCommand.PreviousVideo, downCmd);
        }

        [Test]
        public void AirFlick_FistMotionBeforeSlowOpenPalmDoesNotLeakPeakVelocity()
        {
            var recognizer = new HandGestureRecognizer();

            // 1. Fast upward motion with closed fist (~1.2 m/s)
            Assert.AreEqual(HandGestureCommand.None, FeedLinearMotion(
                recognizer, HandSide.Right, 1.00, 0.10, 5,
                new HandVec3(0.20f, -0.22f, 0.42f),
                new HandVec3(0.20f, -0.10f, 0.42f),
                indexExt: false, middleExt: false, ringExt: false, littleExt: false));

            // 2. Immediately open palm on next frame (1.125s, still moving fast across transition)
            //    and then continue upward at slow 0.40 m/s (< 0.55 m/s threshold) for 0.16m over 0.40s.
            //    Must NOT trigger NextVideo because open-palm segment never reaches 0.55 m/s.
            Assert.AreEqual(HandGestureCommand.None, recognizer.EvaluateFrame(
                MakeOpenPalmFrame(HandSide.Right, 1.125, 0.20f, -0.07f, 0.42f), false));

            for (int i = 1; i <= 16; i++)
            {
                double t = 1.125 + i * 0.025;
                float y = -0.07f + (0.40f * (float)(i * 0.025));
                Assert.AreEqual(HandGestureCommand.None, recognizer.EvaluateFrame(
                    MakeOpenPalmFrame(HandSide.Right, t, 0.20f, y, 0.42f), false));
            }
        }

        [Test]
        public void PalmStopHold_PreEntryGapAndSuppressedSplitReleaseDoNotPrematurelyTriggerOrUnlock()
        {
            var recognizer = new HandGestureRecognizer();

            // Non-palm pose at t = 1.00
            Assert.AreEqual(HandGestureCommand.None, recognizer.EvaluateFrame(
                MakeOpenPalmFrame(HandSide.Right, 1.00, 0.20f, 0f, 0.42f, false, false, false, false), false));

            // 0.24s later (< MaxFrameGapSeconds = 0.25s) becomes open palm for the FIRST time at t = 1.24,
            // then holds for only 0.30s (to t = 1.54). Must NOT count pre-entry 0.24s dt to trigger early!
            for (int i = 0; i <= 12; i++)
            {
                double t = 1.24 + i * 0.025;
                Assert.AreEqual(HandGestureCommand.None, recognizer.EvaluateFrame(
                    MakeOpenPalmFrame(HandSide.Right, t, 0.20f, 0f, 0.42f), false));
            }

            // Continue holding until real hold duration >= 0.45s (t = 1.69) -> triggers once
            int fired = 0;
            for (int i = 13; i <= 20; i++)
            {
                double t = 1.24 + i * 0.025;
                if (recognizer.EvaluateFrame(MakeOpenPalmFrame(HandSide.Right, t, 0.20f, 0f, 0.42f), false) == HandGestureCommand.TogglePlayPause)
                    fired++;
            }
            Assert.AreEqual(1, fired);
            Assert.IsTrue(recognizer.IsPalmHoldLatched);

            // First short release segment: 0.15s (< 0.25s)
            for (int i = 1; i <= 7; i++)
            {
                double t = 1.74 + i * 0.025;
                Assert.AreEqual(HandGestureCommand.None, recognizer.EvaluateFrame(
                    MakeOpenPalmFrame(HandSide.Right, t, 0.20f, 0f, 0.42f, false, false, false, false), false));
            }
            Assert.IsTrue(recognizer.IsPalmHoldLatched);

            // Suppressed frame clears release accumulation
            Assert.AreEqual(HandGestureCommand.None, recognizer.EvaluateFrame(
                MakeOpenPalmFrame(HandSide.Right, 1.94, 0.20f, 0f, 0.42f, false, false, false, false), true));

            // Second short release segment: 0.15s (< 0.25s) -> must NOT merge with first segment to unlock!
            for (int i = 1; i <= 7; i++)
            {
                double t = 1.96 + i * 0.025;
                Assert.AreEqual(HandGestureCommand.None, recognizer.EvaluateFrame(
                    MakeOpenPalmFrame(HandSide.Right, t, 0.20f, 0f, 0.42f, false, false, false, false), false));
            }
            Assert.IsTrue(recognizer.IsPalmHoldLatched);
        }

        [Test]
        public void TimestampRegression_ClearsOldTrajectoryWithoutStitching()
        {
            var recognizer = new HandGestureRecognizer();

            // Build partial upward motion from 5.00s to 5.10s (y: -0.10 -> -0.02)
            Assert.AreEqual(HandGestureCommand.None, FeedLinearMotion(
                recognizer, HandSide.Right, 5.00, 0.10, 5,
                new HandVec3(0.20f, -0.10f, 0.42f),
                new HandVec3(0.20f, -0.02f, 0.42f)));

            // Regressed timestamp 1.00s clears pending trajectory
            Assert.AreEqual(HandGestureCommand.None, recognizer.EvaluateFrame(
                MakeOpenPalmFrame(HandSide.Right, 1.00, 0.20f, -0.02f, 0.42f), false));

            // Next frame back at 5.12s with high Y must NOT stitch against pre-regression 5.00s sample
            Assert.AreEqual(HandGestureCommand.None, recognizer.EvaluateFrame(
                MakeOpenPalmFrame(HandSide.Right, 5.12, 0.20f, 0.18f, 0.42f), false));
        }

        [Test]
        public void EvaluateFramePair_PalmReleaseBoundaryIsSymmetricAcrossRefreshRates()
        {
            double[] rates = new double[] { 72.0, 90.0, 120.0 };
            for (int r = 0; r < rates.Length; r++)
            {
                double dt = 1.0 / rates[r];

                bool latchedWhenLeftRaisesAtBoundary = RunPalmBoundaryScenario(dt, raiseLeftAtBoundary: true, raiseRightAtBoundary: false);
                bool latchedWhenRightRaisesAtBoundary = RunPalmBoundaryScenario(dt, raiseLeftAtBoundary: false, raiseRightAtBoundary: true);
                bool latchedWhenBothStayReleased = RunPalmBoundaryScenario(dt, raiseLeftAtBoundary: false, raiseRightAtBoundary: false);

                Assert.IsTrue(latchedWhenLeftRaisesAtBoundary, "Left hand raising on release boundary should keep latch at " + rates[r] + "Hz");
                Assert.AreEqual(latchedWhenLeftRaisesAtBoundary, latchedWhenRightRaisesAtBoundary, "Left/Right release boundary must be symmetric at " + rates[r] + "Hz");
                Assert.IsFalse(latchedWhenBothStayReleased, "Both hands staying released on boundary frame should unlock at " + rates[r] + "Hz");
            }
        }

        private static bool RunPalmBoundaryScenario(double dt, bool raiseLeftAtBoundary, bool raiseRightAtBoundary)
        {
            var recognizer = new HandGestureRecognizer();
            double t = 1.0;
            HandSide side;

            // 1. Hold both palms until TogglePlayPause triggers and global latch engages
            bool triggered = false;
            for (int i = 0; i < 120; i++)
            {
                HandPoseFrame left = MakeOpenPalmFrame(HandSide.Left, t, -0.20f, 0f, 0.42f);
                HandPoseFrame right = MakeOpenPalmFrame(HandSide.Right, t, 0.20f, 0f, 0.42f);
                if (recognizer.EvaluateFramePair(left, right, false, out side) == HandGestureCommand.TogglePlayPause)
                {
                    triggered = true;
                    break;
                }
                t += dt;
            }
            Assert.IsTrue(triggered);
            Assert.IsTrue(recognizer.IsPalmHoldLatched);

            // 2. Drop both palms up to the exact frame immediately before 0.25s release completes
            double releaseStart = t + dt;
            t = releaseStart;
            int stepsToBoundary = (int)System.Math.Ceiling(recognizer.Config.PalmHoldReleaseDurationSeconds / dt);
            for (int step = 0; step < stepsToBoundary; step++)
            {
                HandPoseFrame leftDown = MakeOpenPalmFrame(HandSide.Left, t, -0.20f, -0.25f, 0.42f, false, false, false, false);
                HandPoseFrame rightDown = MakeOpenPalmFrame(HandSide.Right, t, 0.20f, -0.25f, 0.42f, false, false, false, false);
                recognizer.EvaluateFramePair(leftDown, rightDown, false, out side);
                Assert.IsTrue(recognizer.IsPalmHoldLatched);
                t += dt;
            }

            // 3. On the exact boundary frame (elapsed >= 0.25s), test left vs right vs neither re-raising palm
            HandPoseFrame boundaryLeft = raiseLeftAtBoundary
                ? MakeOpenPalmFrame(HandSide.Left, t, -0.20f, 0f, 0.42f)
                : MakeOpenPalmFrame(HandSide.Left, t, -0.20f, -0.25f, 0.42f, false, false, false, false);
            HandPoseFrame boundaryRight = raiseRightAtBoundary
                ? MakeOpenPalmFrame(HandSide.Right, t, 0.20f, 0f, 0.42f)
                : MakeOpenPalmFrame(HandSide.Right, t, 0.20f, -0.25f, 0.42f, false, false, false, false);

            recognizer.EvaluateFramePair(boundaryLeft, boundaryRight, false, out side);
            return recognizer.IsPalmHoldLatched;
        }

        [Test]
        public void TimestampRegression_FromLargeTimestampResetsGlobalCooldownAndRecoil()
        {
            // Case A: Same hand triggers at t=600s, timeline resets to t=1s -> same hand can trigger again
            var recSame = new HandGestureRecognizer();
            Assert.AreEqual(HandGestureCommand.NextVideo, FeedLinearMotion(
                recSame, HandSide.Right, 600.0, 0.20, 11,
                new HandVec3(0.20f, -0.10f, 0.42f),
                new HandVec3(0.20f, 0.12f, 0.42f)));
            Assert.IsTrue(recSame.IsHandInRecoilSuppression(HandSide.Right));

            // Timeline regresses to t = 1.0s
            Assert.AreEqual(HandGestureCommand.None, recSame.EvaluateFrame(
                MakeOpenPalmFrame(HandSide.Right, 1.00, 0.20f, -0.10f, 0.42f), false));
            Assert.IsFalse(recSame.IsHandInRecoilSuppression(HandSide.Right));

            // Subsequent valid flick on new timeline MUST fire (not blocked by old 600.65s cooldown)
            Assert.AreEqual(HandGestureCommand.NextVideo, FeedLinearMotion(
                recSame, HandSide.Right, 1.05, 0.20, 11,
                new HandVec3(0.20f, -0.10f, 0.42f),
                new HandVec3(0.20f, 0.12f, 0.42f)));

            // Case B: Right hand triggers at t=600s, timeline resets and OTHER hand (Left) flicks at t=1s
            var recOther = new HandGestureRecognizer();
            Assert.AreEqual(HandGestureCommand.NextVideo, FeedLinearMotion(
                recOther, HandSide.Right, 600.0, 0.20, 11,
                new HandVec3(0.20f, -0.10f, 0.42f),
                new HandVec3(0.20f, 0.12f, 0.42f)));

            Assert.AreEqual(HandGestureCommand.None, recOther.EvaluateFrame(
                MakeOpenPalmFrame(HandSide.Left, 1.00, -0.20f, -0.10f, 0.42f), false));
            Assert.AreEqual(HandGestureCommand.NextVideo, FeedLinearMotion(
                recOther, HandSide.Left, 1.05, 0.20, 11,
                new HandVec3(-0.20f, -0.10f, 0.42f),
                new HandVec3(-0.20f, 0.12f, 0.42f)));
        }

        [Test]
        public void EvaluateFramePair_RegressionFirstFramePalmLatchReleaseIsSymmetricAcrossRefreshRates()
        {
            double[] rates = new double[] { 72.0, 90.0, 120.0 };
            for (int r = 0; r < rates.Length; r++)
            {
                double dt = 1.0 / rates[r];

                bool leftBeforeBoundary, leftAtBoundary;
                RunRegressionFirstFrameScenario(dt, true, out leftBeforeBoundary, out leftAtBoundary);

                bool rightBeforeBoundary, rightAtBoundary;
                RunRegressionFirstFrameScenario(dt, false, out rightBeforeBoundary, out rightAtBoundary);

                Assert.IsTrue(leftBeforeBoundary, "Latch should hold before release boundary (left) at " + rates[r] + "Hz");
                Assert.AreEqual(leftBeforeBoundary, rightBeforeBoundary, "Pre-boundary latch must be symmetric at " + rates[r] + "Hz");
                Assert.IsFalse(leftAtBoundary, "Latch should unlock at release boundary (left) at " + rates[r] + "Hz");
                Assert.AreEqual(leftAtBoundary, rightAtBoundary, "Boundary unlock must be symmetric at " + rates[r] + "Hz");
            }
        }

        private static void RunRegressionFirstFrameScenario(
            double dt,
            bool keepLeftPalmOnRegression,
            out bool latchedBeforeBoundary,
            out bool latchedAtBoundary)
        {
            var recognizer = new HandGestureRecognizer();
            double t = 600.0;
            HandSide side;

            // 1. Engage global palm-hold latch around t = 600.5s
            bool triggered = false;
            for (int i = 0; i < 120; i++)
            {
                HandPoseFrame left = MakeOpenPalmFrame(HandSide.Left, t, -0.20f, 0f, 0.42f);
                HandPoseFrame right = MakeOpenPalmFrame(HandSide.Right, t, 0.20f, 0f, 0.42f);
                if (recognizer.EvaluateFramePair(left, right, false, out side) == HandGestureCommand.TogglePlayPause)
                {
                    triggered = true;
                    break;
                }
                t += dt;
            }
            Assert.IsTrue(triggered);
            Assert.IsTrue(recognizer.IsPalmHoldLatched);

            // 2. Large timestamp regression (600.5s -> 1.0s) where ONLY left or ONLY right holds palm on regression frame
            t = 1.0;
            HandPoseFrame regLeft = keepLeftPalmOnRegression
                ? MakeOpenPalmFrame(HandSide.Left, t, -0.20f, 0f, 0.42f)
                : MakeOpenPalmFrame(HandSide.Left, t, -0.20f, -0.25f, 0.42f, false, false, false, false);
            HandPoseFrame regRight = keepLeftPalmOnRegression
                ? MakeOpenPalmFrame(HandSide.Right, t, 0.20f, -0.25f, 0.42f, false, false, false, false)
                : MakeOpenPalmFrame(HandSide.Right, t, 0.20f, 0f, 0.42f);
            recognizer.EvaluateFramePair(regLeft, regRight, false, out side);
            Assert.IsTrue(recognizer.IsPalmHoldLatched);

            // 3. Drop both hands from t = 1.0 + dt onward and track latch right before & at the 0.25s boundary
            t += dt;
            int stepsToBoundary = (int)System.Math.Ceiling(recognizer.Config.PalmHoldReleaseDurationSeconds / dt);
            latchedBeforeBoundary = true;
            for (int step = 0; step < stepsToBoundary; step++)
            {
                HandPoseFrame leftDown = MakeOpenPalmFrame(HandSide.Left, t, -0.20f, -0.25f, 0.42f, false, false, false, false);
                HandPoseFrame rightDown = MakeOpenPalmFrame(HandSide.Right, t, 0.20f, -0.25f, 0.42f, false, false, false, false);
                recognizer.EvaluateFramePair(leftDown, rightDown, false, out side);
                latchedBeforeBoundary = recognizer.IsPalmHoldLatched;
                t += dt;
            }

            HandPoseFrame boundaryLeft = MakeOpenPalmFrame(HandSide.Left, t, -0.20f, -0.25f, 0.42f, false, false, false, false);
            HandPoseFrame boundaryRight = MakeOpenPalmFrame(HandSide.Right, t, 0.20f, -0.25f, 0.42f, false, false, false, false);
            recognizer.EvaluateFramePair(boundaryLeft, boundaryRight, false, out side);
            latchedAtBoundary = recognizer.IsPalmHoldLatched;
        }
    }
}
