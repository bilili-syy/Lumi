using System;

namespace PhotonVR.Core
{
    public struct RgbColor
    {
        public float R;
        public float G;
        public float B;

        public static readonly RgbColor Black = new RgbColor(0f, 0f, 0f);

        public RgbColor(float r, float g, float b)
        {
            R = r;
            G = g;
            B = b;
        }

        public float Luminance()
        {
            return 0.2126f * R + 0.7152f * G + 0.0722f * B;
        }
    }

    /// <summary>
    /// Frame-rate-independent temporal smoothing for Ambient Edge Glow (Section 6).
    /// Formula: alpha = 1 - exp(-k * dt), with peak clamping and instant reset on video switch.
    /// </summary>
    public sealed class AmbientColorSmoother
    {
        public float SmoothSpeed { get; set; }
        public float MaxChannelPeak { get; set; }

        public RgbColor Left { get; private set; }
        public RgbColor Right { get; private set; }
        public RgbColor Top { get; private set; }
        public RgbColor Bottom { get; private set; }

        public AmbientColorSmoother(float smoothSpeed = 6.0f, float maxChannelPeak = 0.85f)
        {
            SmoothSpeed = smoothSpeed;
            MaxChannelPeak = maxChannelPeak;
            Reset();
        }

        public static float ComputeAlpha(float smoothSpeed, float deltaTime)
        {
            if (deltaTime <= 0f || smoothSpeed <= 0f)
            {
                return 0f;
            }
            double alpha = 1.0 - Math.Exp(-smoothSpeed * deltaTime);
            if (alpha < 0.0) return 0f;
            if (alpha > 1.0) return 1f;
            return (float)alpha;
        }

        public RgbColor ClampColor(RgbColor c)
        {
            float peak = MaxChannelPeak > 0f ? MaxChannelPeak : 1f;
            float r = c.R < 0f ? 0f : (c.R > peak ? peak : c.R);
            float g = c.G < 0f ? 0f : (c.G > peak ? peak : c.G);
            float b = c.B < 0f ? 0f : (c.B > peak ? peak : c.B);
            return new RgbColor(r, g, b);
        }

        public void Update(RgbColor targetLeft, RgbColor targetRight, RgbColor targetTop, RgbColor targetBottom, float deltaTime)
        {
            float a = ComputeAlpha(SmoothSpeed, deltaTime);
            if (a <= 0f)
            {
                return;
            }

            Left = Lerp(Left, ClampColor(targetLeft), a);
            Right = Lerp(Right, ClampColor(targetRight), a);
            Top = Lerp(Top, ClampColor(targetTop), a);
            Bottom = Lerp(Bottom, ClampColor(targetBottom), a);
        }

        public void Reset()
        {
            Left = RgbColor.Black;
            Right = RgbColor.Black;
            Top = RgbColor.Black;
            Bottom = RgbColor.Black;
        }

        private static RgbColor Lerp(RgbColor cur, RgbColor tgt, float t)
        {
            return new RgbColor(
                cur.R + (tgt.R - cur.R) * t,
                cur.G + (tgt.G - cur.G) * t,
                cur.B + (tgt.B - cur.B) * t
            );
        }
    }
}
