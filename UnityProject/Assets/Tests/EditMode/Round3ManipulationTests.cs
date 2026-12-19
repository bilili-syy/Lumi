using NUnit.Framework;
using PhotonVR.Core;

namespace PhotonVR.Tests
{
    [TestFixture]
    public sealed class Round3ManipulationTests
    {
        [Test]
        public void StageC_CornerDragResize_PinsOppositeCornerAndClampsScale()
        {
            float baseW = 1.60f;
            float baseH = 0.90f;

            // Drag TopRight corner outward to 1.5x exact diagonal -> scale 1.50, center shifted (+1.20, +0.675) from BottomLeft
            float scale, cx, cy;
            SpatialManipulationMath.ComputeCornerDragResize(
                WindowCornerKind.TopRight, baseW, baseH,
                baseW * 1.5f, baseH * 1.5f,
                out scale, out cx, out cy);
            Assert.AreEqual(1.50f, scale, 0.005f);
            Assert.AreEqual(baseW * 1.5f * 0.5f, cx, 0.005f);
            Assert.AreEqual(baseH * 1.5f * 0.5f, cy, 0.005f);

            // Drag BottomLeft inward past minimum -> clamps cleanly to MinScale 0.55
            SpatialManipulationMath.ComputeCornerDragResize(
                WindowCornerKind.BottomLeft, baseW, baseH,
                -baseW * 0.1f, -baseH * 0.1f,
                out scale, out cx, out cy);
            Assert.AreEqual(SpatialManipulationMath.MinScale, scale, 0.001f);

            // Drag TopLeft way outward -> clamps cleanly to MaxScale 1.85
            SpatialManipulationMath.ComputeCornerDragResize(
                WindowCornerKind.TopLeft, baseW, baseH,
                -baseW * 3.0f, baseH * 3.0f,
                out scale, out cx, out cy);
            Assert.AreEqual(SpatialManipulationMath.MaxScale, scale, 0.001f);
        }

        [Test]
        public void StageC_TwoHandScale_ProportionalAndClamped()
        {
            Assert.AreEqual(1.50f, SpatialManipulationMath.ComputeTwoHandScale(1.0f, 0.40f, 0.60f), 0.001f);
            Assert.AreEqual(0.55f, SpatialManipulationMath.ComputeTwoHandScale(1.0f, 0.80f, 0.10f), 0.001f);
            Assert.AreEqual(1.85f, SpatialManipulationMath.ComputeTwoHandScale(1.2f, 0.30f, 0.90f), 0.001f);
        }
    }
}
