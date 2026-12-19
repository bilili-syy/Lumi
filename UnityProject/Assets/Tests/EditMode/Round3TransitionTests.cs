using NUnit.Framework;
using PhotonVR.Core;

namespace PhotonVR.Tests
{
    [TestFixture]
    public sealed class Round3TransitionTests
    {
        [Test]
        public void StageD_VideoTransition_IgnoresStaleFramesAndShowsSubtleLoaderOnlyAfter300ms()
        {
            var tr = new VideoTransitionState();
            tr.BeginSwitch(requestId: 10, direction: 1, capturedSnapshot: true);

            Assert.AreEqual(VideoTransitionPhase.WaitingForFirstFrame, tr.Phase);
            Assert.AreEqual(1f, tr.OutgoingAlpha, 0.001f);
            Assert.AreEqual(0f, tr.IncomingAlpha, 0.001f);
            Assert.IsFalse(tr.ShouldShowSubtleLoader);

            tr.Tick(0.20f);
            Assert.IsFalse(tr.ShouldShowSubtleLoader, "Loader must NOT appear before 300ms");

            tr.Tick(0.15f);
            Assert.IsTrue(tr.ShouldShowSubtleLoader, "Subtle loader must appear after 300ms");

            // Stale frame from request 9 must be strictly rejected!
            Assert.IsFalse(tr.NotifyTargetFirstFrameReady(9));
            Assert.AreEqual(VideoTransitionPhase.WaitingForFirstFrame, tr.Phase);

            // Target request 10 arrives -> starts smooth 200ms transition
            Assert.IsTrue(tr.NotifyTargetFirstFrameReady(10));
            Assert.AreEqual(VideoTransitionPhase.Animating, tr.Phase);
            Assert.IsFalse(tr.ShouldShowSubtleLoader);

            tr.Tick(0.10f);
            Assert.Greater(tr.IncomingAlpha, 0.5f);
            Assert.Greater(tr.OutgoingOffsetFrac, 0f, "Next (+1) slides outgoing upward");
            Assert.Less(tr.IncomingOffsetFrac, 0f, "Next (+1) slides incoming from below");

            tr.Tick(0.15f);
            Assert.AreEqual(VideoTransitionPhase.Idle, tr.Phase);
            Assert.AreEqual(1f, tr.IncomingAlpha, 0.001f);
            Assert.AreEqual(0f, tr.OutgoingAlpha, 0.001f);
        }

        [Test]
        public void Swipe_SpacedCardsSmoothLaunchAndNoLoadingFlash()
        {
            var swipe = new VideoTransitionState { ImmediateCardSwipe = true };
            swipe.BeginSwitch(5, 1, true);
            swipe.Tick(1f / 72f);
            Assert.Greater(swipe.OutgoingOffsetFrac, 0f);
            Assert.Less(swipe.OutgoingOffsetFrac, .06f);
            for (int i = 0; i < 19; i++)
            {
                float before = swipe.OutgoingOffsetFrac;
                swipe.Tick(1f / 72f);
                Assert.Greater(swipe.OutgoingOffsetFrac, before);
                Assert.Greater(swipe.OutgoingOffsetFrac - swipe.IncomingOffsetFrac, 1f);
                Assert.IsFalse(swipe.ShouldShowSubtleLoader);
            }
            swipe.Tick(.04f);
            Assert.IsTrue(swipe.ShouldShowSubtleLoader);
            swipe.BeginSwitch(6, -1, false);
            Assert.IsFalse(swipe.NotifyTargetFirstFrameReady(5));
            Assert.IsTrue(swipe.NotifyTargetFirstFrameReady(6));
            swipe.Tick(.32f);
            Assert.AreEqual(VideoTransitionPhase.Idle, swipe.Phase);
            Assert.AreEqual(1f, swipe.IncomingAlpha, .0001f);
        }

        [Test]
        public void Swipe_GestureRejectsSidewaysAndStaleFlicks()
        {
            var gesture = new VideoSwipeGesture();
            gesture.Begin(0);
            Assert.AreEqual(0, gesture.Sample(.3f,.2f,.05));
            Assert.IsFalse(gesture.IsTap);
            Assert.AreEqual(0f, gesture.Offset);
            gesture.Begin(1);
            Assert.AreEqual(1, gesture.Sample(0,.09f,1.03));
            Assert.AreEqual(0, gesture.Sample(0,.09f,1.2));
            Assert.AreEqual(0f, gesture.Velocity);
            Assert.AreEqual(0,gesture.Sample(.15f,.1f,1.23));
            Assert.Greater(gesture.Offset, .05f);
            Assert.AreEqual(-1,gesture.Sample(0,-.1f,1.26));
            Assert.Less(gesture.Velocity,0f);
            gesture.Sample(0,-.6f,1.3);
            float before = gesture.Offset;
            gesture.Sample(0,-1f,1.34);
            Assert.Less(gesture.Offset,before);
            Assert.Greater(gesture.Offset,-.42f);
        }

        [Test]
        public void Swipe_ReleaseSpeedIsContinuousAndBoundedAtDifferentFrameRates()
        {
            foreach (int fps in new[]{30,72,90,120})
            foreach (float speed in new[]{0f,1.5f,4.3f})
            {
                var state = new VideoTransitionState { ImmediateCardSwipe = true };
                state.BeginSwitch(7,1,true);
                state.ContinueDrag(.28f,speed);
                state.Tick(.0001f);
                Assert.AreEqual(speed,(state.OutgoingOffsetFrac-.28f)/.0001f,.015f);
                state.Tick(.07f);
                Assert.AreEqual(0f,state.IncomingPlaceholderAlpha);
                for (int i=0;i<fps/2;i++)
                {
                    float last = state.OutgoingOffsetFrac;
                    state.Tick(1f/fps);
                    Assert.IsTrue(state.OutgoingOffsetFrac >= last-.00001f);
                    Assert.IsTrue(state.OutgoingOffsetFrac <= VideoTransitionState.ImmediateSwipeSlideFraction+.00001f);
                }
                Assert.AreEqual(1f,state.IncomingPlaceholderAlpha,.001f);
                Assert.IsTrue(state.ShouldShowSubtleLoader);
            }
        }

        [Test]
        public void Swipe_ContinuesAtReleaseAndClearsOffsetOnNextRequest()
        {
            var swipe = new VideoTransitionState { ImmediateCardSwipe = true };
            swipe.BeginSwitch(1, -1, true);
            swipe.ContinueDrag(.23f);
            Assert.AreEqual(-.23f, swipe.OutgoingOffsetFrac, .0001f);
            Assert.AreEqual(1f, swipe.OutgoingAlpha, .0001f);
            swipe.Tick(1f / 72f);
            Assert.Less(swipe.OutgoingOffsetFrac, -.23f);
            swipe.BeginSwitch(2, 1, true);
            Assert.AreEqual(0f, swipe.OutgoingOffsetFrac, .0001f);
            swipe.ReducedMotion = true;
            swipe.ContinueDrag(.2f);
            Assert.AreEqual(0f, swipe.OutgoingOffsetFrac, .0001f);
        }

        [Test]
        public void StageD_ReducedMotion_UsesPure90msFadeWithZeroSlide()
        {
            var tr = new VideoTransitionState { ReducedMotion = true };
            tr.BeginSwitch(requestId: 3, direction: -1, capturedSnapshot: true);
            Assert.IsTrue(tr.NotifyTargetFirstFrameReady(3));
            tr.Tick(0.045f);
            Assert.AreEqual(0f, tr.OutgoingOffsetFrac, 0.0001f);
            Assert.AreEqual(0f, tr.IncomingOffsetFrac, 0.0001f);
            tr.Tick(0.05f);
            Assert.AreEqual(VideoTransitionPhase.Idle, tr.Phase);
        }

        [Test]
        public void StageD_ResumeStore_PersistsMediaIdsOnlyAndRejectsRawUrls()
        {
            var store = new PlaybackResumeStore(20);
            store.RecordProgress("sample_01", 12.5, 40.0);
            store.RecordProgress("https://secret.example/video.mp4", 15.0, 50.0);
            string compact = store.SerializeCompact();
            Assert.IsFalse(compact.Contains("https://"), "Raw URLs must never be persisted");

            var restored = new PlaybackResumeStore(20);
            restored.LoadCompact(compact);
            Assert.AreEqual(12.5f, (float)restored.GetResumePosition("sample_01"), 0.05f);
            Assert.AreEqual(0.0f, (float)restored.GetResumePosition("https://secret.example/video.mp4"), 0.01f);
        }
    }
}
