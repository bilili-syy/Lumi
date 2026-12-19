using System;

namespace PhotonVR.Core
{
    public enum WindowCornerKind
    {
        TopLeft = 0,     // (-1, +1)
        TopRight = 1,    // (+1, +1)
        BottomLeft = 2,  // (-1, -1)
        BottomRight = 3  // (+1, -1)
    }

    /// <summary>
    /// Pure C# Round 3 Stage C direct spatial manipulation math:
    /// - 4-corner proportional drag scaling with opposite corner strictly anchored in 3D space.
    /// - Two-hand pinch/grip scaling (ratio of hand separation) + center translation + zero-jump handoff.
    /// - Clamped strictly to [MinScale, MaxScale] = [0.55, 1.85].
    /// </summary>
    public static class SpatialManipulationMath
    {
        public const float MinScale = 0.55f;
        public const float MaxScale = 1.85f;
        public const float MinTwoHandDistanceMeters = 0.08f;

        public static void GetCornerSigns(WindowCornerKind corner, out float sx, out float sy)
        {
            switch (corner)
            {
                case WindowCornerKind.TopLeft: sx = -1f; sy = 1f; break;
                case WindowCornerKind.TopRight: sx = 1f; sy = 1f; break;
                case WindowCornerKind.BottomLeft: sx = -1f; sy = -1f; break;
                default: sx = 1f; sy = -1f; break;
            }
        }

        /// <summary>
        /// Given the opposite corner anchored at local (0,0) and the dragged corner projected onto the window plane
        /// at offset (dx, dy) from that opposite corner along (windowRight, windowUp), computes the new proportional
        /// user scale multiplier and the resulting signed center offset (centerDx, centerDy) from the opposite corner.
        /// </summary>
        public static void ComputeCornerDragResize(
            WindowCornerKind draggedCorner,
            float baseWidthAtScaleOne,
            float baseHeightAtScaleOne,
            float dragOffsetFromOppositeX,
            float dragOffsetFromOppositeY,
            out float newScale,
            out float newCenterOffsetFromOppositeX,
            out float newCenterOffsetFromOppositeY)
        {
            float sx, sy;
            GetCornerSigns(draggedCorner, out sx, out sy);

            float safeBaseW = Math.Max(0.1f, baseWidthAtScaleOne);
            float safeBaseH = Math.Max(0.1f, baseHeightAtScaleOne);

            // Project drag vector onto the outward diagonal direction of this corner
            float signedSpanX = dragOffsetFromOppositeX * sx;
            float signedSpanY = dragOffsetFromOppositeY * sy;

            float diagLenSq = safeBaseW * safeBaseW + safeBaseH * safeBaseH;
            float projectedScale = (signedSpanX * safeBaseW + signedSpanY * safeBaseH) / Math.Max(diagLenSq, 1e-5f);
            newScale = Clamp(projectedScale, MinScale, MaxScale);

            float newW = safeBaseW * newScale;
            float newH = safeBaseH * newScale;

            // Opposite corner stays pinned; center lies at half-width/half-height toward dragged corner
            newCenterOffsetFromOppositeX = sx * (newW * 0.5f);
            newCenterOffsetFromOppositeY = sy * (newH * 0.5f);
        }

        /// <summary>
        /// Computes two-hand grip proportional scale from initial vs current distance between the two hands.
        /// </summary>
        public static float ComputeTwoHandScale(float startScale, float startHandDistance, float currentHandDistance)
        {
            float safeStart = Math.Max(MinTwoHandDistanceMeters, startHandDistance);
            float safeCurr = Math.Max(MinTwoHandDistanceMeters, currentHandDistance);
            return Clamp(startScale * (safeCurr / safeStart), MinScale, MaxScale);
        }

        private static float Clamp(float v, float min, float max)
        {
            if (v < min) return min;
            if (v > max) return max;
            return v;
        }
    }
}
