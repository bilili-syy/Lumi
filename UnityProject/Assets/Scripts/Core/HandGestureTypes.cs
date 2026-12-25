using System;

namespace PhotonVR.Core
{
    public enum HandSide
    {
        Left = 0,
        Right = 1
    }

    public enum HandGestureCommand
    {
        None = 0,
        NextVideo = 1,
        PreviousVideo = 2,
        TogglePlayPause = 3
    }

    /// <summary>
    /// Pure C# 3D vector for engine-independent XR hand gesture math.
    /// </summary>
    public struct HandVec3
    {
        public float X;
        public float Y;
        public float Z;

        public static readonly HandVec3 Zero = new HandVec3(0f, 0f, 0f);
        public static readonly HandVec3 Up = new HandVec3(0f, 1f, 0f);
        public static readonly HandVec3 Forward = new HandVec3(0f, 0f, 1f);

        public HandVec3(float x, float y, float z)
        {
            X = x;
            Y = y;
            Z = z;
        }

        public float SqrMagnitude
        {
            get { return X * X + Y * Y + Z * Z; }
        }

        public float Magnitude
        {
            get { return (float)Math.Sqrt(X * X + Y * Y + Z * Z); }
        }

        public HandVec3 Normalized()
        {
            float mag = Magnitude;
            if (mag <= 1e-5f) return Zero;
            float inv = 1f / mag;
            return new HandVec3(X * inv, Y * inv, Z * inv);
        }

        public static float Dot(HandVec3 a, HandVec3 b)
        {
            return a.X * b.X + a.Y * b.Y + a.Z * b.Z;
        }

        public static float Distance(HandVec3 a, HandVec3 b)
        {
            float dx = a.X - b.X;
            float dy = a.Y - b.Y;
            float dz = a.Z - b.Z;
            return (float)Math.Sqrt(dx * dx + dy * dy + dz * dz);
        }

        public static HandVec3 operator +(HandVec3 a, HandVec3 b)
        {
            return new HandVec3(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
        }

        public static HandVec3 operator -(HandVec3 a, HandVec3 b)
        {
            return new HandVec3(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
        }

        public static HandVec3 operator *(HandVec3 v, float s)
        {
            return new HandVec3(v.X * s, v.Y * s, v.Z * s);
        }

        public static HandVec3 operator /(HandVec3 v, float s)
        {
            return new HandVec3(v.X / s, v.Y / s, v.Z / s);
        }
    }

    /// <summary>
    /// Single hand pose snapshot expressed in Head-local coordinate space:
    /// +X = head right, +Y = head up, +Z = head forward.
    /// </summary>
    public struct HandPoseFrame
    {
        public HandSide Side;
        public double TimestampSeconds;
        public bool IsTracked;
        public HandVec3 HeadLocalPalmPosition;
        public HandVec3 HeadLocalPalmNormal;
        public HandVec3 HeadLocalFingerDirection;
        public bool IndexExtended;
        public bool MiddleExtended;
        public bool RingExtended;
        public bool LittleExtended;
        public bool IsIndexPinching;

        /// <summary>
        /// Optional thumb-index tip distance in meters. Values > 0 are evaluated against
        /// HandGestureConfig.PinchDistanceThresholdMeters; 0 means unspecified.
        /// </summary>
        public float IndexPinchDistanceMeters;

        public bool IsPinching(float pinchThresholdMeters)
        {
            if (IsIndexPinching) return true;
            return IndexPinchDistanceMeters > 0f && IndexPinchDistanceMeters < pinchThresholdMeters;
        }

        public bool IsOpenPalmForFlick(float pinchThresholdMeters)
        {
            return IndexExtended && MiddleExtended && RingExtended && !IsPinching(pinchThresholdMeters);
        }

        public bool IsOpenPalmForHold(float pinchThresholdMeters)
        {
            return IndexExtended && MiddleExtended && RingExtended && LittleExtended && !IsPinching(pinchThresholdMeters);
        }
    }

    /// <summary>
    /// Tunable thresholds for head-relative XR hand gesture recognition.
    /// </summary>
    public sealed class HandGestureConfig
    {
        // Air Flick Up / Down (NextVideo / PreviousVideo)
        public float FlickMinWindowSeconds = 0.08f;
        public float FlickMaxWindowSeconds = 0.38f;
        public float FlickMinDisplacementY = 0.14f;
        public float FlickMinPeakVelocityY = 0.55f;
        public float FlickVerticalDominanceRatio = 1.6f;
        public float FlickCooldownSeconds = 0.65f;

        // Recoil Suppression (prevent return-drop after flick from firing opposite command)
        public float RecoilStillSpeedThreshold = 0.22f;
        public float RecoilStillHoldSeconds = 0.08f;
        public float RecoilMaxSuppressionSeconds = 1.80f;

        // Palm Stop Hold (TogglePlayPause)
        public float PalmHoldMinForwardDot = 0.55f;
        public float PalmHoldMinUpDot = 0.45f;
        public float PalmHoldMaxSpeed = 0.18f;
        public float PalmHoldDurationSeconds = 0.45f;
        public float PalmHoldReleaseDurationSeconds = 0.25f;
        public float PalmHoldCooldownSeconds = 0.80f;

        // Shared guards
        public float PinchDistanceThresholdMeters = 0.032f;
        public float MaxFrameGapSeconds = 0.25f;
    }
}
