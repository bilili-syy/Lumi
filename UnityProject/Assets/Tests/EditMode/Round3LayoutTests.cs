using NUnit.Framework;
using PhotonVR.Core;
using System;

namespace PhotonVR.Tests
{
    [TestFixture]
    public sealed class Round3LayoutTests
    {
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
