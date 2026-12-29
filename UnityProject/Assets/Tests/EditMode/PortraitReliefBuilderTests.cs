using System;
using NUnit.Framework;
using PhotonVR.Core;

namespace PhotonVR.Tests
{
    [TestFixture]
    public sealed class PortraitReliefBuilderTests
    {
        private const int N = PortraitReliefBuilder.Size;
        private readonly PortraitReliefBuilder _builder = new PortraitReliefBuilder();

        private static byte[] Solid()
        {
            var data = new byte[N * N];
            for (int i = 0; i < data.Length; ++i) data[i] = 255;
            return data;
        }

        [Test]
        public void DomeRisesInsideSilhouetteAndPreservesBottomUpRows()
        {
            var matte = new byte[256 * 256];
            for (int y = 16; y < 112; ++y)
            for (int x = 64; x < 192; ++x) matte[y * 256 + x] = 255;
            var result = new byte[N * N];
            _builder.BuildRelief64(matte, 256, 256, null, 0, 0, result);
            Assert.Greater(result[16 * N + 32], 245);
            Assert.Greater(result[16 * N + 32], result[16 * N + 17]);
            Assert.Greater(result[16 * N + 17], result[16 * N + 16]);
            Assert.AreEqual((byte)0, result[16 * N + 15]);
            Assert.AreEqual((byte)0, result[48 * N + 32]);
        }

        [Test]
        public void FullMaskFadesAtAllFourBorders()
        {
            var result = new byte[N * N];
            _builder.BuildRelief64(Solid(), N, N, null, 0, 0, result);
            for (int i = 0; i < N; ++i)
            {
                Assert.AreEqual((byte)0, result[i]);
                Assert.AreEqual((byte)0, result[N * (N - 1) + i]);
                Assert.AreEqual((byte)0, result[N * i]);
                Assert.AreEqual((byte)0, result[N * i + N - 1]);
            }
            Assert.AreEqual(128f, result[32 * N + 1], 1f);
            Assert.AreEqual((byte)255, result[32 * N + 2]);
        }

        [Test]
        public void ForegroundCliffIsLimitedAlongBothAxesAndMatchesRotatedPacking()
        {
            var matte = Solid();
            var depth = Solid();
            var packed = Solid();
            for (int y = 0; y < N; ++y)
            for (int x = 0; x < N; ++x)
            {
                byte sample = (byte)(x < 31 && y < 30 ? 0 : 255);
                depth[y * N + x] = sample;
                packed[x * N + N - 1 - y] = sample;
            }
            var result = new byte[N * N];
            var rotated = new byte[N * N];
            _builder.BuildRelief64(matte, N, N, depth, N, N, result);
            _builder.BuildRelief64(matte, N, N, packed, N, N, rotated, true);
            Assert.AreEqual(148f, result[14 * N + 14], 1f);
            Assert.Greater(result[40 * N + 40], 250);
            // 0.42 * 0.08 * 255 plus R8 rounding on the flat interior.
            for (int y = 3; y < N - 2; ++y)
            for (int x = 3; x < N - 2; ++x)
            {
                int i = y * N + x;
                Assert.AreEqual(result[i], rotated[i]);
                Assert.LessOrEqual(Math.Abs(result[i] - result[i - 1]), 9);
                Assert.LessOrEqual(Math.Abs(result[i] - result[i - N]), 9);
            }
        }

        [Test]
        public void EmptyMalformedAndMissingDepthAreSafeOnReuse()
        {
            var result = Solid();
            var empty = new byte[N * N];
            _builder.BuildRelief64(empty, N, N, Solid(), N, N, result);
            for (int i = 0; i < result.Length; ++i) Assert.AreEqual((byte)0, result[i]);
            _builder.BuildRelief64(Solid(), N, N, new byte[1], 320, 192, result);
            Assert.AreEqual((byte)255, result[32 * N + 32]);
            _builder.BuildRelief64(empty, int.MaxValue, 2, null, 0, 0, result);
            Assert.AreEqual((byte)0, result[32 * N + 32]);
            _builder.BuildRelief64(null, -1, 0, null, 0, 0, null);
            _builder.BuildRelief64(Solid(), N, N, null, 0, 0, new byte[1]);
        }
    }
}
