using NUnit.Framework;
using PhotonVR.Core;

namespace PhotonVR.Tests
{
    [TestFixture]
    public sealed class EnvironmentCatalogTests
    {
        [Test]
        public void DefaultVirtualScene_IsDuskLake_AndMrEdgeRemainsUntouched()
        {
            // R16: legacy scenes stay in the catalog (stable saved IDs) but are hidden from the picker.
            Assert.AreEqual(SpatialSceneId.DuskLake, SpatialEnvironmentCatalog.DefaultVirtualScene);
            Assert.IsTrue(SpatialEnvironmentCatalog.GetSpec(SpatialSceneId.DuskLake).IsDefaultVirtual);
            Assert.IsFalse(SpatialEnvironmentCatalog.GetSpec(SpatialSceneId.WarmLounge).IsDefaultVirtual);
            Assert.AreEqual(6, SpatialEnvironmentCatalog.Count);
            Assert.IsTrue(SpatialEnvironmentCatalog.IsLegacyHidden(SpatialSceneId.WarmLounge));
            Assert.IsFalse(SpatialEnvironmentCatalog.IsLegacyHidden(SpatialSceneId.Mars));
            Assert.AreEqual(SpatialSceneId.DuskLake, SpatialEnvironmentCatalog.RestoreScene((int)SpatialSceneId.DuskLake));
            Assert.AreEqual(SpatialSceneId.DuskLake, SpatialEnvironmentCatalog.RestoreScene((int)SpatialSceneId.WarmLounge));
            Assert.AreEqual(SpatialSceneId.DuskLake, SpatialEnvironmentCatalog.RestoreScene((int)SpatialSceneId.MoonlitClouds));
            Assert.AreEqual(SpatialSceneId.HomeTheater, SpatialEnvironmentCatalog.RestoreScene(6));
            Assert.IsTrue(SpatialEnvironmentCatalog.GetSpec(SpatialSceneId.HomeTheater).IsVirtual);
            var mars = new SpatialEnvironmentState(SpatialSceneId.Mars);
            Assert.AreEqual(SpatialSceneId.PassthroughMR, mars.SetTemporaryPassthroughPeek(true));
            Assert.AreEqual(SpatialSceneId.Mars, mars.SetTemporaryPassthroughPeek(false));
            for (int i = 0; i < SpatialEnvironmentCatalog.Count; i++)
                Assert.AreEqual(i == 4 ? SpatialSceneId.Mars : i == 5 ? SpatialSceneId.HomeTheater : (SpatialSceneId)i, SpatialEnvironmentCatalog.GetSpecByIndex(i).Id);
            Assert.AreEqual(SpatialSceneId.DuskLake, SpatialEnvironmentCatalog.RestoreScene(4));
            Assert.AreEqual(SpatialSceneId.Mars, SpatialEnvironmentCatalog.RestoreScene(5));

            var mr = SpatialEnvironmentCatalog.ResolveEdgeProfile(SpatialSceneId.PassthroughMR, DarkEdgeCalibrationOverride.AutoSceneDefault);
            Assert.AreEqual(0.016f, mr.FeatherWidth, 0.0001f);
            Assert.AreEqual(0.72f, mr.NearIntensity, 0.001f);
            Assert.AreEqual(0.36f, mr.FarIntensity, 0.001f);
            Assert.AreEqual(0.020f, mr.NearHalfWidth, 0.001f);
            Assert.AreEqual(0.058f, mr.FarHalfWidth, 0.001f);

            // Virtual scenes must have tighter, calmer glow than legacy DarkTheater
            var legacy = SpatialEnvironmentCatalog.ResolveEdgeProfile(SpatialSceneId.MoonlitClouds, DarkEdgeCalibrationOverride.LegacyControl);
            var moon = SpatialEnvironmentCatalog.ResolveEdgeProfile(SpatialSceneId.MoonlitClouds, DarkEdgeCalibrationOverride.AutoSceneDefault);
            Assert.Less(moon.NearIntensity, legacy.NearIntensity);
            Assert.Less(moon.FarIntensity, legacy.FarIntensity);
            Assert.Less(moon.FarHalfWidth, legacy.FarHalfWidth);
        }

        [Test]
        public void QuickToggle_ImmersiveEnterExit_AndTempPeek_PreservePreferences()
        {
            var st = new SpatialEnvironmentState(SpatialSceneId.PassthroughMR, SpatialEnvironmentCatalog.DefaultVirtualScene);

            Assert.AreEqual(SpatialSceneId.DuskLake, st.TogglePassthroughAndLastVirtual());
            Assert.AreEqual(SpatialSceneId.DuskLake, st.LastVirtualScene);
            Assert.AreEqual(SpatialSceneId.Mars, st.SelectUserScene(SpatialSceneId.Mars));
            Assert.AreEqual(SpatialSceneId.Mars, st.LastVirtualScene);

            // User picks DuskLake -> becomes LastVirtualScene
            Assert.AreEqual(SpatialSceneId.DuskLake, st.SelectUserScene(SpatialSceneId.DuskLake));
            Assert.AreEqual(SpatialSceneId.DuskLake, st.LastVirtualScene);

            // Temporary passthrough peek must NOT overwrite LastVirtualScene or PreferredScene
            Assert.AreEqual(SpatialSceneId.PassthroughMR, st.SetTemporaryPassthroughPeek(true));
            Assert.AreEqual(SpatialSceneId.DuskLake, st.LastVirtualScene);
            Assert.AreEqual(SpatialSceneId.DuskLake, st.PreferredScene);
            Assert.AreEqual(SpatialSceneId.DuskLake, st.SetTemporaryPassthroughPeek(false));

            // Switch to MR, enter manual immersive -> uses LastVirtualScene (DuskLake), exit restores MR!
            Assert.AreEqual(SpatialSceneId.PassthroughMR, st.TogglePassthroughAndLastVirtual());
            Assert.AreEqual(SpatialSceneId.DuskLake, st.EnterManualImmersive());
            Assert.AreEqual(SpatialSceneId.PassthroughMR, st.ExitManualImmersive());

            // Already in MoonlitClouds -> manual immersive keeps MoonlitClouds!
            st.SelectUserScene(SpatialSceneId.MoonlitClouds);
            Assert.AreEqual(SpatialSceneId.MoonlitClouds, st.EnterManualImmersive());
            Assert.AreEqual(SpatialSceneId.MoonlitClouds, st.ExitManualImmersive());
        }
    }
}
