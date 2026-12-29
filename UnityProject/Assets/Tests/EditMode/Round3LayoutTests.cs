using NUnit.Framework;
using PhotonVR.Core;
using System;

namespace PhotonVR.Tests
{
    [TestFixture]
    public sealed class Round3LayoutTests
    {
        [Test]
        public void SystemRecenter_Stationary90HzBurstOnlyRepeatsAfterOneSecond()
        {
            var gate = new SystemRecenterGate();
            int applied = 0;
            for (int frame = 0; frame < 180; ++frame)
            {
                gate.Notify(frame, true);
                gate.Notify(frame, true);
                if (gate.TryConsume(frame / 90.0, frame, true, 0f, 1.6f, 0f, 0f)) ++applied;
                if (frame < 91) Assert.AreEqual(frame == 0 ? 0 : 1, applied);
            }
            Assert.AreEqual(2, applied);
        }

        [Test]
        public void SystemRecenter_ContinuousNoiseDoesNotPostponePositionOrYawJump()
        {
            var gate = new SystemRecenterGate();
            gate.Notify(0, true);
            Assert.IsTrue(gate.TryConsume(0.0, 1, true, 0f, 0f, 0f, 179f));
            for (int frame = 2; frame <= 60; ++frame)
            {
                gate.Notify(frame, true);
                float x = frame < 30 ? 0.01f : 0.03f;
                float yaw = frame < 55 ? -179f : -175f;
                bool applied = gate.TryConsume(frame / 90.0, frame, true, x, 0f, 0f, yaw);
                Assert.AreEqual(frame == 30 || frame == 55, applied);
            }
        }

        [Test]
        public void SystemRecenter_PreservesSingleJumpDuringCooldownAndResetsOnFocusLoss()
        {
            var gate = new SystemRecenterGate();
            gate.Notify(0, true);
            Assert.IsFalse(gate.TryConsume(0.0, 0, true, 0f, 0f, 0f, 0f));
            Assert.IsTrue(gate.TryConsume(0.01, 1, true, 0f, 0f, 0f, 0f));
            gate.Notify(2, true);
            Assert.IsFalse(gate.TryConsume(0.20, 18, true, 0f, 0f, 0f, 3f));
            Assert.IsTrue(gate.TryConsume(0.26, 24, true, 0f, 0f, 0f, 3f));
            Assert.IsFalse(gate.TryConsume(0.26, 24, true, 0f, 0f, 0f, 3f));
            gate.Notify(25, true);
            Assert.IsFalse(gate.TryConsume(0.30, 27, false, 0f, 0f, 0f, 3f));
            gate.Notify(28, false);
            Assert.IsFalse(gate.TryConsume(0.33, 30, true, 0f, 0f, 0f, 3f));
            gate.Notify(31, true);
            Assert.IsTrue(gate.TryConsume(0.36, 32, true, 0f, 0f, 0f, 3f));
        }

        [Test]
        public void PostureAwareRecenter_ClampsPitchAndPreservesDirection()
        {
            float fx, fy, fz, pitch;
            // Looking up 60 degrees while lying on bed -> clamped to +45 degrees, unit length
            SpatialWindowLayoutMemory.ComputePostureAwareForward(0f, (float)Math.Sin(60.0 * Math.PI / 180.0), (float)Math.Cos(60.0 * Math.PI / 180.0), out fx, out fy, out fz, out pitch);
            Assert.AreEqual(45f, pitch, 0.2f);
            float len = (float)Math.Sqrt(fx * fx + fy * fy + fz * fz);
            Assert.AreEqual(1f, len, 0.01f);

            // Looking down 40 degrees -> clamped to -20 degrees
            SpatialWindowLayoutMemory.ComputePostureAwareForward(0f, -(float)Math.Sin(40.0 * Math.PI / 180.0), (float)Math.Cos(40.0 * Math.PI / 180.0), out fx, out fy, out fz, out pitch);
            Assert.AreEqual(-20f, pitch, 0.2f);

            // Comfortable 18 degrees reclining angle -> preserved exactly
            SpatialWindowLayoutMemory.ComputePostureAwareForward(0f, (float)Math.Sin(18.0 * Math.PI / 180.0), (float)Math.Cos(18.0 * Math.PI / 180.0), out fx, out fy, out fz, out pitch);
            Assert.AreEqual(18f, pitch, 0.2f);
        }

        [Test]
        public void LayoutMemory_SeparatesTemporaryImmersiveFromNormalPreferences()
        {
            var mem = new SpatialWindowLayoutMemory();
            mem.RecordNormalDistance(1.65f);
            mem.RecordNormalScale(1.25f);
            mem.RecordNormalCurved(true);

            mem.BeginTemporaryImmersive();
            mem.RecordNormalDistance(2.05f);
            mem.RecordNormalScale(1.50f);
            mem.RecordNormalCurved(false);
            mem.EndTemporaryImmersive();

            Assert.AreEqual(1.65f, mem.NormalDistanceMeters, 0.001f);
            Assert.AreEqual(1.25f, mem.NormalScale, 0.001f);
            Assert.IsTrue(mem.NormalCurved);
        }
    }
}
