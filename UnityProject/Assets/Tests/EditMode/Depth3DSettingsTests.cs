using System.Collections.Generic;
using NUnit.Framework;
using PhotonVR.Core;

namespace PhotonVR.Tests
{
    [TestFixture]
    public sealed class Depth3DSettingsTests
    {
        private sealed class MemoryDepth3DStorage : IDepth3DSettingsStorage
        {
            private readonly Dictionary<string, int> _ints = new Dictionary<string, int>();
            private readonly Dictionary<string, float> _floats = new Dictionary<string, float>();
            public int SaveCount { get; private set; }

            public bool HasKey(string key)
            {
                return _ints.ContainsKey(key) || _floats.ContainsKey(key);
            }

            public int GetInt(string key, int defaultValue)
            {
                int val;
                return _ints.TryGetValue(key, out val) ? val : defaultValue;
            }

            public void SetInt(string key, int value)
            {
                _ints[key] = value;
            }

            public float GetFloat(string key, float defaultValue)
            {
                float val;
                return _floats.TryGetValue(key, out val) ? val : defaultValue;
            }

            public void SetFloat(string key, float value)
            {
                _floats[key] = value;
            }

            public void DeleteKey(string key)
            {
                _ints.Remove(key);
                _floats.Remove(key);
            }

            public void Save()
            {
                SaveCount++;
            }
        }

        [Test]
        public void DefaultsAreSafeAndDisabled()
        {
            var storage = new MemoryDepth3DStorage();
            var store = new Depth3DSettingsStore(storage);

            Assert.IsFalse(store.LoadEnabled());
            Assert.AreEqual(0.50f, store.LoadStrength(), 0.0001f);
            Assert.AreEqual(0.50f, store.LoadConvergence(), 0.0001f);
        }

        [Test]
        public void PersistenceAndClampingWork()
        {
            var storage = new MemoryDepth3DStorage();
            var store = new Depth3DSettingsStore(storage);

            store.SaveEnabled(true);
            Assert.IsTrue(store.LoadEnabled());

            store.SaveStrength(-0.4f);
            Assert.AreEqual(0.0f, store.LoadStrength(), 0.0001f);

            store.SaveStrength(4.2f);
            Assert.AreEqual(1.50f, store.LoadStrength(), 0.0001f);

            store.SaveStrength(float.NaN);
            Assert.AreEqual(0.50f, store.LoadStrength(), 0.0001f);

            store.SaveConvergence(-1.0f);
            Assert.AreEqual(0.0f, store.LoadConvergence(), 0.0001f);

            store.SaveConvergence(0.99f);
            Assert.AreEqual(0.85f, store.LoadConvergence(), 0.0001f);

            store.SaveConvergence(float.PositiveInfinity);
            Assert.AreEqual(0.50f, store.LoadConvergence(), 0.0001f);

            storage.SetFloat(Depth3DSettingsStore.PrefKeyStrength, 99f);
            Assert.AreEqual(1.50f, store.LoadStrength(), 0.0001f);

            storage.SetFloat(Depth3DSettingsStore.PrefKeyConvergence, 2.0f);
            Assert.AreEqual(0.85f, store.LoadConvergence(), 0.0001f);

            store.ResetToDefaults();
            Assert.IsFalse(store.LoadEnabled());
            Assert.AreEqual(0.50f, store.LoadStrength(), 0.0001f);
            Assert.AreEqual(0.50f, store.LoadConvergence(), 0.0001f);
            Assert.GreaterOrEqual(storage.SaveCount, 8);
        }

        [Test]
        public void LegacyConvergenceIsIgnoredAndV3Persists()
        {
            var storage = new MemoryDepth3DStorage();
            storage.SetFloat("photonvr.depth3d.convergence", 0.35f);
            storage.SetFloat("photonvr.depth3d.convergenceV2", 0.72f);
            var store = new Depth3DSettingsStore(storage);
            Assert.AreEqual(0.50f, store.LoadConvergence());
            store.SaveConvergence(0.68f);
            Assert.AreEqual(0.68f, storage.GetFloat("photonvr.depth3d.convergenceV3", 0f));
            Assert.AreEqual(0.68f, new Depth3DSettingsStore(storage).LoadConvergence());
        }

        [Test]
        public void StrengthPresetsCycleAndPersistWithMatchingLabels()
        {
            var store = new Depth3DSettingsStore(new MemoryDepth3DStorage());
            float[] expected = { 0.80f, 1.10f, 0.35f, 0.50f };
            string[] labels = { "增强", "强效", "柔和", "适中" };
            for (int i = 0; i < expected.Length; i++)
            {
                store.SaveStrength(Depth3DSettingsStore.NextStrengthPreset(store.LoadStrength()));
                Assert.AreEqual(expected[i], store.LoadStrength());
                Assert.AreEqual(labels[i], Depth3DSettingsStore.FormatStrengthLabel(store.LoadStrength()));
            }
            Assert.AreEqual("适中", Depth3DSettingsStore.FormatStrengthLabel(float.NaN));
            Assert.AreEqual(1.10f, Depth3DSettingsStore.NextStrengthPreset(0.75f));
        }

        [Test]
        public void ConvergencePresetsCycleAndPersistWithMatchingLabels()
        {
            var store = new Depth3DSettingsStore(new MemoryDepth3DStorage());
            float[] expected = { 0.68f, 0.35f, 0.50f };
            string[] labels = { "窗内", "出屏", "均衡" };
            for (int i = 0; i < expected.Length; i++)
            {
                store.SaveConvergence(Depth3DSettingsStore.NextConvergencePreset(store.LoadConvergence()));
                Assert.AreEqual(expected[i], store.LoadConvergence());
                Assert.AreEqual(labels[i], Depth3DSettingsStore.FormatConvergenceLabel(store.LoadConvergence()));
            }
            Assert.AreEqual("均衡", Depth3DSettingsStore.FormatConvergenceLabel(float.NaN));
            Assert.AreEqual("出屏", Depth3DSettingsStore.FormatConvergenceLabel(0.41f));
            Assert.AreEqual("窗内", Depth3DSettingsStore.FormatConvergenceLabel(0.60f));
            Assert.AreEqual(0.35f, Depth3DSettingsStore.NextConvergencePreset(0.75f));
        }

        [Test]
        public void EligibilityEnforcesAllPhase0Guardrails()
        {
            Depth3DEligibilityResult ok = Depth3DEligibility.Evaluate(true, true, false, false, false, true);
            Assert.IsTrue(ok.Active);
            Assert.AreEqual("active", ok.Reason);

            Depth3DEligibilityResult disabled = Depth3DEligibility.Evaluate(false, true, false, false, false, true);
            Assert.IsFalse(disabled.Active);
            Assert.AreEqual("disabled", disabled.Reason);

            Depth3DEligibilityResult pano = Depth3DEligibility.Evaluate(true, true, true, false, false, true);
            Assert.IsFalse(pano.Active);
            Assert.AreEqual("panorama", pano.Reason);

            Depth3DEligibilityResult native3d = Depth3DEligibility.Evaluate(true, false, false, false, false, true);
            Assert.IsFalse(native3d.Active);
            Assert.AreEqual("native_3d", native3d.Reason);

            Depth3DEligibilityResult live = Depth3DEligibility.Evaluate(true, true, false, true, false, true);
            Assert.IsFalse(live.Active);
            Assert.AreEqual("live_video", live.Reason);

            Depth3DEligibilityResult switching = Depth3DEligibility.Evaluate(true, true, false, false, true, true);
            Assert.IsFalse(switching.Active);
            Assert.AreEqual("transitioning", switching.Reason);

            Depth3DEligibilityResult loading = Depth3DEligibility.Evaluate(true, true, false, false, false, false);
            Assert.IsFalse(loading.Active);
            Assert.AreEqual("provider_not_ready", loading.Reason);
        }

        [Test]
        public void PortraitRotationDetectionMatchesAspect()
        {
            // Upright inference avoids rotating monocular ground/gravity priors sideways.
            Assert.IsFalse(Depth3DEligibility.ShouldRotatePortraitForInference(1080, 1920));
            Assert.IsFalse(Depth3DEligibility.ShouldRotatePortraitForInference(1920, 1080));
            Assert.IsFalse(Depth3DEligibility.ShouldRotatePortraitForInference(1080, 1080));
            Assert.IsFalse(Depth3DEligibility.ShouldRotatePortraitForInference(0, 1920));
            Assert.IsFalse(Depth3DEligibility.ShouldRotatePortraitForInference(-100, 1920));
        }
    }
}
