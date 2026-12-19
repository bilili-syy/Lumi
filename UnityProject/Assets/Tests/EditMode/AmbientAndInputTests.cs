using NUnit.Framework;
using PhotonVR.Core;

namespace PhotonVR.Tests
{
    [TestFixture]
    public sealed class AmbientAndInputTests
    {
        [Test]
        public void AmbientSmoother_ExponentialFormulaClampingAndBlackDecay()
        {
            var smoother = new AmbientColorSmoother(smoothSpeed: 6.0f, maxChannelPeak: 0.85f);

            // Frame-rate independence check: two 1/60s steps match one 1/30s step closely
            var sA = new AmbientColorSmoother(6.0f, 0.85f);
            var sB = new AmbientColorSmoother(6.0f, 0.85f);
            var leftRed = new RgbColor(1.0f, 0f, 0f);
            var rightBlue = new RgbColor(0f, 0f, 1.0f);

            sA.Update(leftRed, rightBlue, RgbColor.Black, RgbColor.Black, 1f / 30f);
            sB.Update(leftRed, rightBlue, RgbColor.Black, RgbColor.Black, 1f / 60f);
            sB.Update(leftRed, rightBlue, RgbColor.Black, RgbColor.Black, 1f / 60f);

            Assert.AreEqual(sA.Left.R, sB.Left.R, 0.001f);
            Assert.AreEqual(sA.Right.B, sB.Right.B, 0.001f);

            // Peak clamping: even after long white flash, never exceeds 0.85
            for (int i = 0; i < 120; i++)
            {
                smoother.Update(new RgbColor(1f, 1f, 1f), new RgbColor(1f, 1f, 1f), new RgbColor(1f, 1f, 1f), new RgbColor(1f, 1f, 1f), 1f / 30f);
            }
            Assert.LessOrEqual(smoother.Left.R, 0.851f);

            // Blackout decay: decays smoothly toward 0
            for (int i = 0; i < 60; i++)
            {
                smoother.Update(RgbColor.Black, RgbColor.Black, RgbColor.Black, RgbColor.Black, 1f / 30f);
            }
            Assert.Less(smoother.Left.Luminance(), 0.01f);

            // Instant reset clears stale colors on switch
            smoother.Update(leftRed, rightBlue, RgbColor.Black, RgbColor.Black, 0.5f);
            Assert.Greater(smoother.Left.R, 0.4f);
            smoother.Reset();
            Assert.AreEqual(0f, smoother.Left.R);
            Assert.AreEqual(0f, smoother.Right.B);
        }

        [Test]
        public void MediaItemAspectRatio_RespectsRotationMetadata()
        {
            var rot90 = new MediaItem { Width = 1920, Height = 1080, RotationDegrees = 90, PixelAspectRatio = 1f };
            Assert.AreEqual(1080f / 1920f, rot90.GetDisplayAspectRatio(), 0.001f);

            var vertical = new MediaItem { Width = 1080, Height = 1920, RotationDegrees = 0, PixelAspectRatio = 1f };
            Assert.AreEqual(9f / 16f, vertical.GetDisplayAspectRatio(), 0.001f);

            var square = new MediaItem { Width = 1080, Height = 1080, RotationDegrees = 0, PixelAspectRatio = 1f };
            Assert.AreEqual(1.0f, square.GetDisplayAspectRatio(), 0.001f);
        }

        [Test]
        public void InputConflictResolver_PriorityRecenterAndHandTrackingLoss()
        {
            var resolver = new InputConflictResolver();

            // 1 tilt = 1 switch; must recenter before firing again
            Assert.AreEqual(InputSwipeCommand.NextVideo, resolver.EvaluateVerticalStick(-0.85f));
            Assert.AreEqual(InputSwipeCommand.None, resolver.EvaluateVerticalStick(-0.90f));
            Assert.AreEqual(InputSwipeCommand.None, resolver.EvaluateVerticalStick(0.0f)); // Recenter
            Assert.AreEqual(InputSwipeCommand.PreviousVideo, resolver.EvaluateVerticalStick(0.85f));
            Assert.AreEqual(InputSwipeCommand.None, resolver.EvaluateVerticalStick(0.0f));

            // Comment drawer / modal blocks video swipe
            resolver.IsModalOrCommentsFocused = true;
            Assert.AreEqual(InputSwipeCommand.None, resolver.EvaluateVerticalStick(-0.9f));
            resolver.IsModalOrCommentsFocused = false;

            // Hand tracking loss releases grab immediately and blocks re-grab until pinch released
            Assert.IsTrue(resolver.TryBeginGrab(handTracked: true));
            Assert.IsTrue(resolver.IsGrabActive);
            resolver.OnHandTrackingLost();
            Assert.IsFalse(resolver.IsGrabActive);
            Assert.IsFalse(resolver.TryBeginGrab(handTracked: true));
            resolver.OnHandPinchReleased();
            Assert.IsTrue(resolver.TryBeginGrab(handTracked: true));
        }

        [Test]
        public void PlaybackResumeStore_RecordsMidClipClearsNearEndAndEvictsLRU()
        {
            var store = new PlaybackResumeStore(maxEntries: 2);

            // Short clips (<20s) are not stored
            store.RecordProgress("short1", 8.0, 15.0);
            Assert.AreEqual(0.0f, (float)store.GetResumePosition("short1"), 0.01f);

            // Mid-clip position is saved and returned
            store.RecordProgress("long1", 42.5, 120.0);
            Assert.AreEqual(42.5f, (float)store.GetResumePosition("long1"), 0.01f);

            // Near-end (>=95%) clears resume point
            store.RecordProgress("long1", 115.0, 120.0);
            Assert.AreEqual(0.0f, (float)store.GetResumePosition("long1"), 0.01f);

            // LRU eviction at capacity = 2
            store.RecordProgress("a", 15.0, 100.0);
            store.RecordProgress("b", 25.0, 100.0);
            Assert.AreEqual(15.0f, (float)store.GetResumePosition("a"), 0.01f); // refreshes "a"
            store.RecordProgress("c", 35.0, 100.0); // evicts "b"
            Assert.AreEqual(2, store.Count);
            Assert.AreEqual(0.0f, (float)store.GetResumePosition("b"), 0.01f);
            Assert.AreEqual(15.0f, (float)store.GetResumePosition("a"), 0.01f);
            Assert.AreEqual(35.0f, (float)store.GetResumePosition("c"), 0.01f);
        }
    }
}
