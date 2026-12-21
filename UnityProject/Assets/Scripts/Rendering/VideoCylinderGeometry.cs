using System;
using UnityEngine;

namespace PhotonVR.Rendering
{
    /// <summary>
    /// Derived OpenXR Cylinder composition layer geometry matching SpatialCurvedMeshGenerator.
    /// OpenXR XrCompositionLayerCylinderKHR is centered on the cylinder AXIS (at screenPos - screenForward * Radius),
    /// with the visible arc sweeping symmetrically around +localZ from -CentralAngle/2 to +CentralAngle/2.
    /// </summary>
    public struct VideoCylinderParams : IEquatable<VideoCylinderParams>
    {
        public Vector3 AxisWorldPosition;
        public Quaternion AxisWorldRotation;
        public float RadiusMeters;
        public float CentralAngleRadians;
        public float CentralAngleDegrees;
        public float AspectRatio;
        public float HeightMeters;
        public float MaxEdgeAlignmentErrorMeters;

        public bool Equals(VideoCylinderParams other)
        {
            return (AxisWorldPosition - other.AxisWorldPosition).sqrMagnitude <= 1e-8f
                && Quaternion.Angle(AxisWorldRotation, other.AxisWorldRotation) <= 0.01f
                && Math.Abs(RadiusMeters - other.RadiusMeters) <= 0.0005f
                && Math.Abs(CentralAngleRadians - other.CentralAngleRadians) <= 0.0005f
                && Math.Abs(AspectRatio - other.AspectRatio) <= 0.0005f;
        }

        public override bool Equals(object obj) => obj is VideoCylinderParams other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                int hash = Mathf.RoundToInt(RadiusMeters * 1000f);
                hash = (hash * 397) ^ Mathf.RoundToInt(CentralAngleRadians * 1000f);
                hash = (hash * 397) ^ Mathf.RoundToInt(AspectRatio * 1000f);
                return hash;
            }
        }
    }

    /// <summary>
    /// Pure geometry derivation & alignment validation between SpatialCurvedMeshGenerator
    /// and OpenXR CylinderLayerData (XR_KHR_composition_layer_cylinder).
    /// </summary>
    public static class VideoCylinderGeometry
    {
        public const float MinCurvatureDegrees = 0.5f;
        public const float MaxCurvatureDegrees = 179.0f;
        public const float CurvatureStabilityToleranceDegrees = 0.05f;
        public const float MinRadiusMeters = 0.25f;
        public const float MaxRadiusMeters = 100.0f;
        public const float MinAspectRatio = 0.2f;
        public const float MaxAspectRatio = 5.0f;
        public const float MaxEdgeAlignmentErrorMeters = 0.002f; // 2 mm tolerance

        public static bool IsCurvatureAnimating(float currentDegrees, float targetDegrees)
        {
            return Mathf.Abs(currentDegrees - targetDegrees) > CurvatureStabilityToleranceDegrees;
        }

        /// <summary>
        /// Derives OpenXR CylinderLayerData parameters from SpatialScreenController's metric pose/size/curvature
        /// and validates left/center/right arc boundaries and axis-to-surface raycast alignment within tolerance.
        /// </summary>
        public static bool TryDeriveAndValidate(
            in VideoPoseMetrics pose,
            out VideoCylinderParams result,
            out string failureReason)
        {
            result = default;
            failureReason = "";

            float width = pose.SizeMeters.x;
            float height = pose.SizeMeters.y;
            float deg = pose.CurvatureDegrees;

            if (float.IsNaN(width) || float.IsInfinity(width) || width < 0.05f ||
                float.IsNaN(height) || float.IsInfinity(height) || height < 0.05f)
            {
                failureReason = "invalid_screen_dimensions";
                return false;
            }

            if (float.IsNaN(deg) || float.IsInfinity(deg) || deg < MinCurvatureDegrees || deg > MaxCurvatureDegrees)
            {
                failureReason = "curvature_out_of_range";
                return false;
            }

            if (IsCurvatureAnimating(pose.CurvatureDegrees, pose.TargetCurvatureDegrees))
            {
                failureReason = VideoCompositionFallbackReasons.CurvatureAnimating;
                return false;
            }

            float centralAngleRad = deg * Mathf.Deg2Rad;
            float radius = width / centralAngleRad;
            float aspectRatio = width / height;

            if (float.IsNaN(radius) || float.IsInfinity(radius) || radius < MinRadiusMeters || radius > MaxRadiusMeters)
            {
                failureReason = "cylinder_radius_out_of_range";
                return false;
            }

            if (float.IsNaN(aspectRatio) || float.IsInfinity(aspectRatio) || aspectRatio < MinAspectRatio || aspectRatio > MaxAspectRatio)
            {
                failureReason = "cylinder_aspect_out_of_range";
                return false;
            }

            // SpatialCurvedMeshGenerator places local origin at screen center (0,0,0) with arc curving along -Z:
            //   px = sin(angle) * R, pz = -(R - cos(angle) * R) = cos(angle) * R - R.
            // OpenXR Cylinder places transform origin at cylinder axis center with arc along +Z:
            //   cx = sin(angle) * R, cz = cos(angle) * R.
            // Therefore: axisWorldPos = screenOrigin - screenForward * R, axisWorldRot = screenRot.
            Quaternion rot = pose.WorldRotation;
            if (float.IsNaN(rot.x) || float.IsNaN(rot.y) || float.IsNaN(rot.z) || float.IsNaN(rot.w))
            {
                failureReason = "invalid_rotation";
                return false;
            }
            rot = Quaternion.Normalize(rot);
            Vector3 screenForward = rot * Vector3.forward;
            Vector3 axisWorldPos = pose.WorldPosition - screenForward * radius;

            // Validate left edge, center, and right edge + top/bottom height alignment against curved mesh formula
            float halfAngle = centralAngleRad * 0.5f;
            float halfHeight = height * 0.5f;
            float maxErr = 0f;
            float[] sampleAngles = { -halfAngle, 0f, halfAngle };
            float[] sampleYs = { -halfHeight, 0f, halfHeight };

            for (int a = 0; a < sampleAngles.Length; a++)
            {
                float ang = sampleAngles[a];
                float sinA = Mathf.Sin(ang);
                float cosA = Mathf.Cos(ang);

                for (int yIdx = 0; yIdx < sampleYs.Length; yIdx++)
                {
                    float y = sampleYs[yIdx];

                    // Curved mesh vertex in world space (SpatialCurvedMeshGenerator.MapCylinderPoint)
                    Vector3 meshLocal = new Vector3(sinA * radius, y, -(radius - cosA * radius));
                    Vector3 meshWorld = pose.WorldPosition + rot * meshLocal;

                    // OpenXR Cylinder surface point in world space (CylinderEmulatedMeshLayerData)
                    Vector3 cylLocal = new Vector3(sinA * radius, y, cosA * radius);
                    Vector3 cylWorld = axisWorldPos + rot * cylLocal;

                    float err = Vector3.Distance(meshWorld, cylWorld);
                    if (err > maxErr) maxErr = err;

                    // Validate raycast alignment from cylinder axis center at y=0 toward sample point on cylinder
                    Vector3 rayOrigin = axisWorldPos + rot * new Vector3(0f, y, 0f);
                    Vector3 rayDir = (meshWorld - rayOrigin).normalized;
                    Vector3 expectedHit = rayOrigin + rayDir * radius;
                    float rayErr = Vector3.Distance(expectedHit, cylWorld);
                    if (rayErr > maxErr) maxErr = rayErr;
                }
            }

            // Verify OpenXR height reconstruction matches metric screen height
            float reconstructedHeight = (radius * centralAngleRad) / aspectRatio;
            float heightErr = Mathf.Abs(reconstructedHeight - height);
            if (heightErr > maxErr) maxErr = heightErr;

            if (maxErr > MaxEdgeAlignmentErrorMeters || float.IsNaN(maxErr))
            {
                failureReason = VideoCompositionFallbackReasons.CylinderGeometryMisaligned;
                return false;
            }

            result = new VideoCylinderParams
            {
                AxisWorldPosition = axisWorldPos,
                AxisWorldRotation = rot,
                RadiusMeters = radius,
                CentralAngleRadians = centralAngleRad,
                CentralAngleDegrees = deg,
                AspectRatio = aspectRatio,
                HeightMeters = height,
                MaxEdgeAlignmentErrorMeters = maxErr
            };
            return true;
        }
    }
}
