using NUnit.Framework;
using PhotonVR.Core;

namespace PhotonVR.Tests
{
    [TestFixture]
    public sealed class AdvancedMenuLayoutTests
    {
        [Test]
        public void ReleaseBackImmediatelyFollowsReset()
        {
            var release = new AdvancedMenuLayout(6);
            Assert.AreEqual(.56f, release.Height, .00001f);
            Assert.AreEqual(-.12f, release.RowY(4), .00001f);
            Assert.AreEqual(-.20f, release.RowY(5), .00001f);
        }

        [Test]
        public void DebugKeepsHeaderAnchorAndDiagnosticRow()
        {
            var debug = new AdvancedMenuLayout(7);
            Assert.AreEqual(.64f, debug.Height, .00001f);
            Assert.AreEqual(.405f, debug.Drop, .00001f);
            Assert.AreEqual(-.16f, debug.RowY(5), .00001f);
            Assert.AreEqual(-.24f, debug.RowY(6), .00001f);
        }

        [Test]
        public void AdditionalRowsGrowDownwardWithSymmetricPadding()
        {
            for (int count = 1; count <= 10; ++count)
            {
                var menu = new AdvancedMenuLayout(count);
                Assert.AreEqual(.085f, menu.Drop - menu.Height * .5f, .00001f);
                Assert.AreEqual(menu.RowY(0), -menu.RowY(count - 1), .00001f);
                Assert.AreEqual(.08f, menu.Height * .5f - menu.RowY(0), .00001f);
                for (int i = 1; i < count; ++i)
                    Assert.AreEqual(.08f, menu.RowY(i - 1) - menu.RowY(i), .00001f);
            }
        }
    }
}
