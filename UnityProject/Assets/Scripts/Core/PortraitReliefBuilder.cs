using System;

namespace PhotonVR.Core
{
    /// <summary>Bottom-up display-space height field. Reuse one instance per matte stream.</summary>
    public sealed class PortraitReliefBuilder
    {
        public const int Size = 64;
        private const int Count = Size * Size;
        private const float Diagonal = 1.41421356f;
        private const float Step = 0.08f;
        private readonly float[] _alpha = new float[Count];
        private readonly float[] _dome = new float[Count];
        private readonly float[] _scratch = new float[Count];
        private readonly float[] _residual = new float[Count];
        private readonly byte[] _depth = new byte[Count];
        private readonly int[] _histogram = new int[256];

        public void BuildRelief64(byte[] matteR8, int matteW, int matteH, byte[] optionalDepthR8,
            int depthW, int depthH, byte[] outRelief64)
        {
            BuildRelief64(matteR8, matteW, matteH, optionalDepthR8, depthW, depthH, outRelief64, false);
        }

        public void BuildRelief64(byte[] matteR8, int matteW, int matteH, byte[] optionalDepthR8,
            int depthW, int depthH, byte[] outRelief64, bool depthRotated)
        {
            if (outRelief64 == null) return;
            if (outRelief64.Length < Count || !Valid(matteR8, matteW, matteH))
            {
                Array.Clear(outRelief64, 0, Math.Min(Count, outRelief64.Length));
                return;
            }

            Downsample(matteR8, matteW, matteH);
            Chamfer();
            Smooth();
            Smooth();
            bool detail = Valid(optionalDepthR8, depthW, depthH) &&
                BuildResidual(optionalDepthR8, depthW, depthH, depthRotated);
            for (int y = 0; y < Size; ++y)
            for (int x = 0; x < Size; ++x)
            {
                int i = y * Size + x;
                int edge = Math.Min(Math.Min(x, 63 - x), Math.Min(y, 63 - y));
                // smoothstep(0, 2, edge) at integer sample locations.
                float fade = edge >= 2 ? 1f : edge * 0.5f;
                float value = _dome[i] + (detail ? 0.42f * _residual[i] : 0f);
                outRelief64[i] = _alpha[i] < 0.35f ? (byte)0 :
                    (byte)(Math.Max(0f, Math.Min(1f, value)) * fade * 255f + 0.5f);
            }
        }

        private static bool Valid(byte[] data, int w, int h)
        {
            return data != null && w > 0 && h > 0 && (long)w * h <= data.Length;
        }

        private void Downsample(byte[] matte, int w, int h)
        {
            for (int y = 0; y < Size; ++y)
            {
                int y0 = (int)((long)y * h / Size);
                int y1 = Math.Max(y0 + 1, (int)((long)(y + 1) * h / Size));
                for (int x = 0; x < Size; ++x)
                {
                    int x0 = (int)((long)x * w / Size);
                    int x1 = Math.Max(x0 + 1, (int)((long)(x + 1) * w / Size));
                    long sum = 0;
                    for (int row = y0; row < y1; ++row)
                    for (int col = x0; col < x1; ++col) sum += matte[row * w + col];
                    _alpha[y * Size + x] = sum / (255f * (x1 - x0) * (y1 - y0));
                }
            }
        }

        private void Chamfer()
        {
            // Distances saturate at 8.5 cells. The frame itself fades separately.
            for (int i = 0; i < Count; ++i)
            {
                if (_alpha[i] < 0.35f) { _dome[i] = 0; continue; }
                int x = i % Size;
                float d = x > 0 ? Math.Min(8.5f, _dome[i - 1] + 1) : 8.5f;
                if (i >= Size)
                {
                    d = Math.Min(d, _dome[i - Size] + 1);
                    if (x > 0) d = Math.Min(d, _dome[i - Size - 1] + Diagonal);
                    if (x < 63) d = Math.Min(d, _dome[i - Size + 1] + Diagonal);
                }
                _dome[i] = d;
            }
            for (int i = Count - 1; i >= 0; --i)
            {
                float d = _dome[i];
                if (d == 0) continue;
                int x = i % Size;
                if (x < 63) d = Math.Min(d, _dome[i + 1] + 1);
                if (i < Count - Size)
                {
                    d = Math.Min(d, _dome[i + Size] + 1);
                    if (x > 0) d = Math.Min(d, _dome[i + Size - 1] + Diagonal);
                    if (x < 63) d = Math.Min(d, _dome[i + Size + 1] + Diagonal);
                }
                _dome[i] = d;
            }
            for (int i = 0; i < Count; ++i) _dome[i] = (float)Math.Sqrt(_dome[i] / 8.5f);
        }

        private void Smooth()
        {
            for (int i = 0; i < Count; ++i)
            {
                int x = i % Size;
                _scratch[i] = 0.25f * (_dome[x == 0 ? i : i - 1] + 2 * _dome[i] + _dome[x == 63 ? i : i + 1]);
            }
            for (int i = 0; i < Count; ++i)
                _dome[i] = 0.25f * (_scratch[i < Size ? i : i - Size] + 2 * _scratch[i] +
                    _scratch[i >= Count - Size ? i : i + Size]);
        }

        private bool BuildResidual(byte[] depth, int w, int h, bool rotated)
        {
            Array.Clear(_histogram, 0, _histogram.Length);
            int samples = 0;
            for (int i = 0; i < Count; ++i)
            {
                if (_alpha[i] <= 0.72f) continue;
                int x = i % Size, y = i / Size;
                // Same inverse portrait packing as PhotonDepthSampleNearRaw(u,v) -> (1-v,u).
                int dx = (int)(((rotated ? 63 - y : x) + 0.5) * w / Size);
                int dy = (int)(((rotated ? x : y) + 0.5) * h / Size);
                byte value = depth[dy * w + dx];
                _depth[i] = value;
                ++_histogram[value];
                ++samples;
            }
            if (samples == 0) return false;
            int span = Percentile(samples, 90) - Percentile(samples, 10);
            if (span == 0) return false;
            int median = Percentile(samples, 50);
            float scale = 2f / Math.Max(16, span);
            for (int i = 0; i < Count; ++i)
            {
                float r = _alpha[i] > 0.72f ? Math.Max(-1f, Math.Min(1f, (_depth[i] - median) * scale)) : 0f;
                _residual[i] = r;
                _scratch[i] = -r;
            }
            // Average lower and upper envelopes to avoid directional bias. Both obey the
            // four-neighbour slope bound, so their average also obeys it, even at cliffs.
            LimitSlope(_residual);
            LimitSlope(_scratch);
            for (int i = 0; i < Count; ++i) _residual[i] = (_residual[i] - _scratch[i]) * 0.5f;
            return true;
        }

        private int Percentile(int samples, int percent)
        {
            int rank = (samples - 1) * percent / 100;
            for (int i = 0; i < 256; ++i)
                if ((rank -= _histogram[i]) < 0) return i;
            return 255;
        }

        private static void LimitSlope(float[] field)
        {
            for (int i = 0; i < Count; ++i)
            {
                if (i % Size > 0) field[i] = Math.Min(field[i], field[i - 1] + Step);
                if (i >= Size) field[i] = Math.Min(field[i], field[i - Size] + Step);
            }
            for (int i = Count - 1; i >= 0; --i)
            {
                if (i % Size < 63) field[i] = Math.Min(field[i], field[i + 1] + Step);
                if (i < Count - Size) field[i] = Math.Min(field[i], field[i + Size] + Step);
            }
        }
    }
}
