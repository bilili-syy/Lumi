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

        private static float SquareWaveRange(float speed, float rate)
        {
            // The runtime samples at most 20 Hz. Measure complete cycles after warm-up.
            const float dt = .05f;
            RgbColor value = RgbColor.Black;
            float lo = 1f, hi = 0f;
            for (int i = 0; i < 200; i++)
            {
                var input = i % 20 < 10 ? new RgbColor(1f, 1f, 1f) : RgbColor.Black;
                float before = value.Luminance();
                value = AmbientColorSmoother.StepTemporalRgb(value, input, speed, dt, rate, .9f);
                float y = value.Luminance();
                if (rate > 0f) Assert.LessOrEqual(System.Math.Abs(y - before), rate * dt + .000001f);
                if (i < 100) continue;
                lo = System.Math.Min(lo, y);
                hi = System.Math.Max(hi, y);
            }
            return hi - lo;
        }

        [Test]
        public void VirtualGlow_OneHzBlackWhiteReducesPeakToPeakByHalf()
        {
            float oldRange = SquareWaveRange(11.1f, 0f);
            float near = SquareWaveRange(AmbientColorSmoother.VirtualNearSpeed, AmbientColorSmoother.VirtualMaxLumaRate);
            float far = SquareWaveRange(AmbientColorSmoother.VirtualFarSpeed, AmbientColorSmoother.VirtualMaxLumaRate);
            Assert.Greater(oldRange, .85f);
            Assert.LessOrEqual(near, oldRange * .5f);
            Assert.LessOrEqual(far, oldRange * .5f);
            System.Console.WriteLine("1Hz peak-to-peak old={0:F6} near={1:F6} far={2:F6} reduction={3:F2}%",
                oldRange, near, far, 100f * (1f - near / oldRange));
        }

        [Test]
        public void VirtualGlow_BlackToWhiteRiseTakesAtLeast250Ms()
        {
            var value = RgbColor.Black;
            int ten = -1, ninety = -1, absoluteTen = -1, absoluteNinety = -1;
            for (int i = 1; i <= 100; i++)
            {
                value = AmbientColorSmoother.StepTemporalRgb(value, new RgbColor(1f, 1f, 1f),
                    AmbientColorSmoother.VirtualNearSpeed, .05f, AmbientColorSmoother.VirtualMaxLumaRate, .9f);
                // Relative to the steady white output, which the material caps at 0.90.
                if (ten < 0 && value.Luminance() >= .09f - .000001f) ten = i;
                if (ninety < 0 && value.Luminance() >= .81f - .000001f) ninety = i;
                if (absoluteTen < 0 && value.Luminance() >= .10f) absoluteTen = i;
                if (value.Luminance() >= .90f - .000001f) { absoluteNinety = i; break; }
            }
            Assert.IsTrue(ten > 0 && ninety > ten);
            Assert.GreaterOrEqual((ninety - ten) * 50, 250);
            Assert.IsTrue(absoluteTen > 0 && absoluteNinety > absoluteTen);
            Assert.GreaterOrEqual((absoluteNinety - absoluteTen) * 50, 250);
            System.Console.WriteLine("Virtual near 10%-90% rise={0} ms, absolute Y 0.1-0.9={1} ms",
                (ninety - ten) * 50, (absoluteNinety - absoluteTen) * 50);
        }

        [Test]
        public void MrGlow_DisabledLimitMatchesLegacyEmaAndPeakClamp()
        {
            foreach (float k in new float[] { 16f, 12f, 5f })
            {
                RgbColor previous = RgbColor.Black;
                for (int i = 0; i < 100; i++)
                {
                    float dt = i % 2 == 0 ? .05f : .1f;
                    var input = i % 20 < 10 ? new RgbColor(1f, .75f, .2f) : RgbColor.Black;
                    float a = AmbientColorSmoother.ComputeAlpha(k, dt);
                    var expected = new RgbColor(previous.R + (input.R - previous.R) * a,
                        previous.G + (input.G - previous.G) * a, previous.B + (input.B - previous.B) * a);
                    if (expected.R > .9f)
                    {
                        float ratio = .9f / expected.R;
                        expected = new RgbColor(expected.R * ratio, expected.G * ratio, expected.B * ratio);
                    }
                    previous = AmbientColorSmoother.StepTemporalRgb(previous, input, k, dt, 0f, .9f);
                    Assert.AreEqual(expected.R, previous.R);
                    Assert.AreEqual(expected.G, previous.G);
                    Assert.AreEqual(expected.B, previous.B);
                }
            }
        }

        [Test]
        public void VirtualGlow_NearBlackAndSaturatedTransitionsStayFiniteAndBounded()
        {
            var white = new RgbColor(.9f, .9f, .9f);
            var dark = AmbientColorSmoother.StepTemporalRgb(white, RgbColor.Black, 500f, .05f, .6f, .9f);
            Assert.IsTrue(!float.IsNaN(dark.Luminance()) && !float.IsInfinity(dark.Luminance()));
            Assert.AreEqual(.87f, dark.Luminance(), .00001f);
            var blue = AmbientColorSmoother.StepTemporalRgb(white, new RgbColor(0f, 0f, 1f), 4f, .05f, .6f, .9f);
            Assert.AreEqual(.87f, blue.Luminance(), .00001f);
            Assert.LessOrEqual(blue.B, .900001f);
            Assert.Greater(blue.B, blue.R);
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
