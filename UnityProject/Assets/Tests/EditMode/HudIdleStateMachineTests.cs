using NUnit.Framework;
using PhotonVR.Core;

namespace PhotonVR.Tests
{
    [TestFixture]
    public sealed class HudIdleStateMachineTests
    {
        [Test]
        public void R1_StaticAimingFor10Seconds_HidesWithin4SecondsAndNeverFlickers()
        {
            var hud = new HudIdleStateMachine(idleDelaySeconds: 3.2f, fadeDurationSeconds: 0.18f);

            // Simulate 10 seconds at 72fps with NO explicit activity (controller pointing still at video/button)
            float dt = 1f / 72f;
            float time = 0f;
            bool becameHidden = false;
            float hiddenAt = -1f;

            while (time < 10.0f)
            {
                hud.Tick(dt, keepAwake: false);
                time += dt;
                if (!becameHidden && hud.IsHidden)
                {
                    becameHidden = true;
                    hiddenAt = time;
                }
                if (becameHidden)
                {
                    // Must stay completely hidden for the remainder of 10s with zero flicker
                    Assert.AreEqual(HudFadeState.Hidden, hud.State);
                    Assert.AreEqual(0f, hud.Alpha, 0.0001f);
                }
            }

            Assert.IsTrue(becameHidden, "HUD should hide during 10s static aiming");
            Assert.Less(hiddenAt, 4.0f, "HUD should completely finish hiding within 4s (3.2s + 0.18s)");
            Assert.Greater(hiddenAt, 3.3f, "HUD should wait full 3.2s idle + 0.18s fade");
        }

        [Test]
        public void R1_WakeTriggerSwallowsEntirePressToReleaseCycle_ZeroMisClicks()
        {
            var hud = new HudIdleStateMachine(idleDelaySeconds: 3.2f, fadeDurationSeconds: 0.18f);

            // Hide HUD
            hud.Tick(3.5f, keepAwake: false);
            hud.Tick(0.25f, keepAwake: false);
            Assert.IsTrue(hud.IsHidden);

            // 5 consecutive cycles: press trigger while hidden & hold across seekbar -> must swallow every held frame -> release -> next click passes!
            for (int cycle = 0; cycle < 5; cycle++)
            {
                // First press wakes HUD and MUST be swallowed
                Assert.IsTrue(hud.EvaluateWakeBeforeRaycast(anyTriggerJustPressed: true, anyTriggerHeld: true));
                Assert.AreEqual("trigger_wake", hud.LastWakeReason);

                // Subsequent held frames (dragging across seekbar) MUST still be swallowed!
                for (int f = 0; f < 10; f++)
                {
                    hud.Tick(0.016f, keepAwake: false);
                    Assert.IsTrue(hud.EvaluateWakeBeforeRaycast(anyTriggerJustPressed: false, anyTriggerHeld: true));
                }

                // Release trigger -> stops swallowing
                Assert.IsFalse(hud.EvaluateWakeBeforeRaycast(anyTriggerJustPressed: false, anyTriggerHeld: false));

                // Next click while awake MUST pass through cleanly
                Assert.IsFalse(hud.EvaluateWakeBeforeRaycast(anyTriggerJustPressed: true, anyTriggerHeld: true));
                Assert.IsFalse(hud.EvaluateWakeBeforeRaycast(anyTriggerJustPressed: false, anyTriggerHeld: false));

                // Let fade-in finish, then let HUD hide again for next cycle
                hud.Tick(0.25f, keepAwake: false);
                hud.Tick(3.5f, keepAwake: false);
                hud.Tick(0.25f, keepAwake: false);
                Assert.IsTrue(hud.IsHidden);
            }
        }

        [Test]
        public void R1_KeepAwakeDuringPauseOrDrag_PreventsHiding()
        {
            var hud = new HudIdleStateMachine(idleDelaySeconds: 3.2f, fadeDurationSeconds: 0.18f);
            for (int i = 0; i < 300; i++)
            {
                hud.Tick(0.05f, keepAwake: true);
            }
            Assert.AreEqual(HudFadeState.Visible, hud.State);
            Assert.AreEqual(1f, hud.Alpha, 0.001f);
        }
    }
}
