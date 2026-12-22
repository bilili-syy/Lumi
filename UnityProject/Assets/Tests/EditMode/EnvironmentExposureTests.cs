using NUnit.Framework;
using PhotonVR.Core;

namespace PhotonVR.Tests
{
    [TestFixture]
    public sealed class EnvironmentExposureTests
    {
        private const float Tolerance = 0.00001f;

        [Test]
        public void BrightnessDefaultsClampsAndResets()
        {
            var state = new EnvironmentExposureState();
            Assert.AreEqual(70, state.BrightnessPercent);
            Assert.AreEqual(.7f, state.EffectiveExposure, Tolerance);
            state.SetBrightness(-5);
            Assert.AreEqual(20, state.BrightnessPercent);
            state.SetBrightness(150);
            Assert.AreEqual(100, state.BrightnessPercent);
            state.PreviewBrightness(40);
            state.ResetBrightness();
            Assert.AreEqual(70, state.BrightnessPercent);
        }

        [Test]
        public void HiddenPlaybackDimsSmoothlyOverNinetyFrames()
        {
            var state = new EnvironmentExposureState();
            for (int frame = 1; frame <= 90; frame++)
            {
                float previous = state.PlaybackDimFactor;
                float exposure = state.Tick(1f / 60f, true, false, false, false, false);
                Assert.LessOrEqual(state.PlaybackDimFactor, previous);
                Assert.Less(previous - state.PlaybackDimFactor, .011f);
                Assert.AreEqual(.7f * state.PlaybackDimFactor, exposure, Tolerance);
                if (frame == 45) Assert.AreEqual(.7f, state.PlaybackDimFactor, Tolerance);
            }
            Assert.AreEqual(.40f, state.PlaybackDimFactor, Tolerance);
            Assert.AreEqual(.28f, state.EffectiveExposure, Tolerance);
            state.SetBrightness(20);
            Assert.AreEqual(.08f, state.Tick(10f, true, false, false, false, false), Tolerance);
        }

        [Test]
        public void PauseHudPanelAndPreviewEachRestoreInPointSixSeconds()
        {
            for (int reason = 0; reason < 4; reason++)
            {
                var state = new EnvironmentExposureState();
                state.Tick(1.5f, true, false, false, false, false);
                if (reason == 3) state.PreviewBrightness(90);
                for (int frame = 1; frame <= 36; frame++)
                {
                    float previous = state.PlaybackDimFactor;
                    state.Tick(1f / 60f, reason != 0, reason == 1, reason == 2, false, false);
                    Assert.LessOrEqual(previous, state.PlaybackDimFactor);
                    Assert.Less(state.PlaybackDimFactor - previous, .026f);
                    if (frame == 18) Assert.AreEqual(.7f, state.PlaybackDimFactor, Tolerance);
                }
                Assert.AreEqual(1f, state.PlaybackDimFactor, Tolerance);
                Assert.AreEqual(reason == 3 ? .9f : .7f, state.EffectiveExposure, Tolerance);
            }
        }

        [Test]
        public void PreviewRollsBackOrCommitsWithoutOverwritingTheSavedValueEarly()
        {
            var state = new EnvironmentExposureState();
            state.SetBrightness(65);
            state.PreviewBrightness(120);
            Assert.AreEqual(1f, state.EffectiveExposure, Tolerance);
            state.PreviewBrightness(0);
            Assert.AreEqual(20, state.BrightnessPercent);
            state.CancelPreview();
            Assert.AreEqual(65, state.BrightnessPercent);
            state.PreviewBrightness(85);
            state.SetBrightness(85);
            state.CancelPreview();
            Assert.AreEqual(.34f, state.Tick(1.5f, true, false, false, false, false), Tolerance);
        }

        [Test]
        public void ReversingAnIncompleteFadeKeepsTheCurrentValue()
        {
            var state = new EnvironmentExposureState();
            float middle = state.Tick(.75f, true, false, false, false, false);
            Assert.AreEqual(middle, state.Tick(0f, true, true, false, false, false), Tolerance);
            float brighter = state.Tick(.15f, true, true, false, false, false);
            Assert.Greater(brighter, middle);
            Assert.AreEqual(brighter, state.Tick(0f, true, false, false, false, false), Tolerance);
            Assert.AreEqual(.28f, state.Tick(1.5f, true, false, false, false, false), Tolerance);
        }

        [Test]
        public void MrAndPanoramaBypassBothGainsAndPreservePreference()
        {
            var state = new EnvironmentExposureState();
            state.SetBrightness(45);
            for (int i = 0; i < 2; i++)
            {
                Assert.AreEqual(.18f, state.Tick(1.5f, true, false, false, false, false), Tolerance);
                Assert.AreEqual(1f, state.Tick(0f, true, false, false, i == 0, i == 1), Tolerance);
                Assert.AreEqual(1f, state.PlaybackDimFactor, Tolerance);
                Assert.AreEqual(.45f, state.Tick(0f, false, false, false, false, false), Tolerance);
            }
        }
    }
}
