using System;

namespace PhotonVR.Core
{
    /// <summary>
    /// Pure C# posture-aware recenter & layout memory (Round 3 A2 + Detail #1):
    /// - Remembers user's last stable distance, scale, curvature, and pitch offset.
    /// - Supports seated and reclining postures by preserving natural gaze pitch (clamped [-20°, +45°]) with zero roll.
    /// - Separates temporary immersive framing from normal viewing layout so exiting immersive restores normal layout cleanly.
    /// </summary>
    public sealed class SpatialWindowLayoutMemory
    {
        public const float DefaultDistanceMeters = 2.5f;
        public const float MinDistanceMeters = 0.95f;
        public const float MaxDistanceMeters = 3.40f;
        public const float MinScale = 0.55f;
        public const float MaxScale = 1.85f;
        public const float MinPitchDeg = -20f;
        public const float MaxPitchDeg = 45f;

        public float NormalDistanceMeters { get; private set; }
        public float NormalScale { get; private set; }
        public bool NormalCurved { get; private set; }
        public bool IsImmersiveTemporary { get; private set; }

        public SpatialWindowLayoutMemory()
        {
            NormalDistanceMeters = DefaultDistanceMeters;
            NormalScale = 1.0f;
            NormalCurved = false;
            IsImmersiveTemporary = false;
        }

        public void RecordNormalDistance(float distanceMeters)
        {
            if (IsImmersiveTemporary) return;
            NormalDistanceMeters = Clamp(distanceMeters, MinDistanceMeters, MaxDistanceMeters);
        }

        public void RecordNormalScale(float scale)
        {
            if (IsImmersiveTemporary) return;
            NormalScale = Clamp(scale, MinScale, MaxScale);
        }

        public void RecordNormalCurved(bool curved)
        {
            if (IsImmersiveTemporary) return;
            NormalCurved = curved;
        }

        public void BeginTemporaryImmersive()
        {
            IsImmersiveTemporary = true;
        }

        public void EndTemporaryImmersive()
        {
            IsImmersiveTemporary = false;
        }

        public void ResetToDefault()
        {
            NormalDistanceMeters = DefaultDistanceMeters;
            NormalScale = 1.0f;
            NormalCurved = false;
        }

        /// <summary>
        /// Computes a comfortable zero-roll forward direction for seated/reclining recenter from a head gaze vector.
        /// Clamps pitch to [-20°, +45°] so lying on a couch/bed places the screen along natural gaze without neck strain
        /// or horizon roll tilt.
        /// </summary>
        public static void ComputePostureAwareForward(
            float gazeX, float gazeY, float gazeZ,
            out float outX, out float outY, out float outZ,
            out float clampedPitchDeg)
        {
            float lenSq = gazeX * gazeX + gazeY * gazeY + gazeZ * gazeZ;
            if (lenSq < 1e-6f)
            {
                outX = 0f;
                outY = 0f;
                outZ = 1f;
                clampedPitchDeg = 0f;
                return;
            }

            float invLen = (float)(1.0 / Math.Sqrt(lenSq));
            float nx = gazeX * invLen;
            float ny = gazeY * invLen;
            float nz = gazeZ * invLen;

            float horizLen = (float)Math.Sqrt(nx * nx + nz * nz);
            float hx;
            float hz;
            if (horizLen < 1e-4f)
            {
                hx = 0f;
                hz = 1f;
            }
            else
            {
                hx = nx / horizLen;
                hz = nz / horizLen;
            }

            float rawPitchRad = (float)Math.Atan2(ny, Math.Max(horizLen, 1e-4f));
            float rawPitchDeg = rawPitchRad * (float)(180.0 / Math.PI);
            clampedPitchDeg = Clamp(rawPitchDeg, MinPitchDeg, MaxPitchDeg);
            float clampedRad = clampedPitchDeg * (float)(Math.PI / 180.0);

            float cosP = (float)Math.Cos(clampedRad);
            float sinP = (float)Math.Sin(clampedRad);

            outX = hx * cosP;
            outY = sinP;
            outZ = hz * cosP;
        }

        private static float Clamp(float v, float min, float max)
        {
            if (v < min) return min;
            if (v > max) return max;
            return v;
        }
    }
}
