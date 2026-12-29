using NUnit.Framework;
using Rules = PhotonVR.Core.SpatialHandVisualRules;

namespace PhotonVR.Tests
{
    [TestFixture]
    public sealed class SpatialHandVisualTests
    {
        [Test]
        public void BonesFormFiveDistinctChainsOfFour()
        {
            Assert.AreEqual(26, Rules.JointCount);
            Assert.AreEqual(20, Rules.BoneCount);
            var used = new bool[Rules.JointCount];
            int previous = -1;
            for (int bone = 0; bone < Rules.BoneCount; ++bone)
            {
                int start, end;
                Rules.GetBone(bone, out start, out end);
                Assert.IsTrue(start >= 0 && start < Rules.JointCount && end > start && end < Rules.JointCount);
                if (bone % 4 == 0)
                {
                    Assert.IsFalse(used[start]);
                    used[start] = true;
                }
                else Assert.AreEqual(previous, start);
                Assert.IsFalse(used[end]);
                used[end] = true;
                previous = end;
                if (bone % 4 == 3) Assert.AreEqual(5 * (bone / 4 + 1), end);
            }
            for (int i = 0; i < used.Length; ++i) Assert.AreEqual(i != 1, used[i]); // palm is the fan centre
        }

        [Test]
        public void PinchIsSmoothAndOnlyBrightInsideThreshold()
        {
            Assert.AreEqual(0f, Rules.PinchGlow(.045f));
            Assert.AreEqual(.5f, Rules.PinchGlow(.0385f), .0001f);
            Assert.AreEqual(1f, Rules.PinchGlow(.032f));
            Assert.AreEqual(1f, Rules.PinchGlow(.01f));
            Assert.AreEqual(0f, Rules.PinchGlow(float.NaN));
            Assert.AreEqual(0f, Rules.PinchGlow(-1f));
            for (int i = 32; i < 45; ++i)
                Assert.Greater(Rules.PinchGlow(i / 1000f), Rules.PinchGlow((i + 1) / 1000f));
        }

        [Test]
        public void EitherControllerOrLostTrackingSuppressesImmediately()
        {
            for (int flags = 0; flags < 16; ++flags)
            {
                bool actual = Rules.CanShow((flags & 1) != 0, (flags & 2) != 0,
                    (flags & 4) != 0, (flags & 8) != 0);
                Assert.AreEqual(flags == 3, actual);
            }
        }
    }
}
