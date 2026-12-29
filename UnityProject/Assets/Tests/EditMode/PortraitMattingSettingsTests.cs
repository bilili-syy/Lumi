using System;
using NUnit.Framework;
using PhotonVR.Core;

namespace PhotonVR.Tests
{
    [TestFixture]
    public sealed class PortraitMattingSettingsTests
    {
        private sealed class Storage : IDepth3DSettingsStorage
        {
            public int Saves;
            private int? _value;
            public bool HasKey(string key) { return key == "photonvr.matting.enabled" && _value.HasValue; }
            public int GetInt(string key, int fallback) { return HasKey(key) ? _value.Value : fallback; }
            public void SetInt(string key, int value) { Assert.AreEqual("photonvr.matting.enabled", key); _value = value; }
            public void Save() { Saves++; }
            public float GetFloat(string key, float fallback) { throw new NotSupportedException(); }
            public void SetFloat(string key, float value) { throw new NotSupportedException(); }
            public void DeleteKey(string key) { throw new NotSupportedException(); }
        }

        [Test]
        public void OffByDefaultAndIndependentOfDepth()
        {
            var storage = new Storage();
            var store = new PortraitMattingSettingsStore(storage);
            Assert.IsFalse(store.LoadEnabled());
            Assert.AreEqual(0, storage.Saves);
            store.SaveEnabled(true);
            Assert.IsTrue(new PortraitMattingSettingsStore(storage).LoadEnabled());
            Assert.IsFalse(storage.HasKey(Depth3DSettingsStore.PrefKeyEnabled));
            store.SaveEnabled(false);
            Assert.IsFalse(store.LoadEnabled());
            Assert.AreEqual(2, storage.Saves);
        }

        [Test]
        public void FlatMonoIncludesTextureLiveAndRejectsEachBlocker()
        {
            Assert.IsTrue(PortraitMattingEligibility.Evaluate(true, true, false, false, false, true).Active);
            Assert.IsFalse(PortraitMattingEligibility.Evaluate(false, true, false, false, false, true).Active);
            Assert.IsFalse(PortraitMattingEligibility.Evaluate(true, false, false, false, false, true).Active);
            Assert.IsFalse(PortraitMattingEligibility.Evaluate(true, true, true, false, false, true).Active);
            Assert.IsFalse(PortraitMattingEligibility.Evaluate(true, true, false, true, false, true).Active);
            Assert.IsFalse(PortraitMattingEligibility.Evaluate(true, true, false, false, true, true).Active);
            Assert.IsFalse(PortraitMattingEligibility.Evaluate(true, true, false, false, false, false).Active);
        }
    }
}
