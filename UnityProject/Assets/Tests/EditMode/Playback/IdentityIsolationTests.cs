using System;
using System.Reflection;
using NUnit.Framework;
using PhotonVR.Core;
using PhotonVR.Playback;
using PhotonVR.Sources;
using PhotonVR.UI;
using UnityEngine;

namespace PhotonVR.Tests.Playback
{
    public sealed class IdentityIsolationTests
    {
        private const BindingFlags HiddenStatic = BindingFlags.Static | BindingFlags.NonPublic;
        private const BindingFlags HiddenInstance = BindingFlags.Instance | BindingFlags.NonPublic;

        private static string Key(string secUid, bool legacy = false)
        {
            var name = legacy ? "ComputeLegacyHash128IdentityKey" : "ComputeLocalIdentityKey";
            return (string)typeof(DouyinMediaSource).GetMethod(name, HiddenStatic).Invoke(null, new object[] { secUid });
        }

        [TestCase("MS4wLjABAAAA-test_42", "u_a20d939422922db1")]
        [TestCase("测试用户-🍀", "u_713e5a1302edd75d")]
        [TestCase("", "")]
        public void IdentityKeyMatchesJavaUtf8Digest(string secUid, string expected)
        {
            Assert.AreEqual(expected, Key(secUid));
        }

        [Test]
        public void LegacyMigrationPreservesNewerDataAndRemovesOldKey()
        {
            string prefix = "photonvr.test." + Guid.NewGuid().ToString("N") + ".";
            string oldKey = Key("test-user", true);
            string newKey = Key("test-user");
            var migrate = typeof(MinimalPlayerController).GetMethod("MigratePartitionKey", HiddenStatic);
            try
            {
                PlayerPrefs.SetString(prefix + oldKey, "legacy");
                object[] args = { prefix, oldKey, newKey };
                Assert.AreEqual(true, migrate.Invoke(null, args));
                Assert.AreEqual("legacy", PlayerPrefs.GetString(prefix + newKey));
                Assert.IsFalse(PlayerPrefs.HasKey(prefix + oldKey));
                Assert.AreEqual(false, migrate.Invoke(null, args));
                PlayerPrefs.SetString(prefix + oldKey, "stale");
                Assert.AreEqual(true, migrate.Invoke(null, args));
                Assert.AreEqual("legacy", PlayerPrefs.GetString(prefix + newKey));
                Assert.IsFalse(PlayerPrefs.HasKey(prefix + oldKey));
            }
            finally
            {
                PlayerPrefs.DeleteKey(prefix + oldKey);
                PlayerPrefs.DeleteKey(prefix + newKey);
            }
        }

        [Test]
        public void ReturningToGuestCannotSnapshotPreviousAccountsQueue()
        {
            var host = new GameObject("SnapshotTest");
            host.SetActive(false);
            var controller = host.AddComponent<MinimalPlayerController>();
            var source = new DouyinMediaSource { PreviewRequest = (section, value, cursor, ct) => null,
                PreviewIdentityKey = Guid.NewGuid().ToString("N").Substring(0, 16) };
            var type = typeof(MinimalPlayerController);
            var sync = type.GetMethod("SyncIdentityContext", HiddenInstance);
            var save = type.GetMethod("SaveActiveChannelSnapshot", HiddenInstance);
            var snapshots = (System.Collections.IDictionary)type.GetField("_channelSnapshots", HiddenInstance).GetValue(controller);
            try
            {
                using (var session = new PlaybackSession(host.AddComponent<UnityVideoPlayerBackend>()))
                {
                    type.GetField("_douyinSource", HiddenInstance).SetValue(controller, source);
                    type.GetField("_session", HiddenInstance).SetValue(controller, session);
                    sync.Invoke(controller, new object[] { false, false });
                    var page = new MediaPageResult();
                    page.Items.Add(new MediaItem { Id = "private", Uri = "file:///private.mp4" });
                    type.GetMethod("CommitChannelSource", HiddenInstance).Invoke(controller, new object[] { source, page, 0, false });
                    save.Invoke(controller, null);
                    Assert.IsTrue(snapshots.Contains("recommend"));
                    source.PreviewRequest = null;
                    source.InvalidateLoginCache();
                    sync.Invoke(controller, new object[] { false, false });
                    Assert.AreEqual(0, snapshots.Count);
                    // RequestLocalSource saves the previous queue before committing its local page.
                    save.Invoke(controller, null);
                    Assert.AreEqual(1, session.QueueCount);
                    Assert.AreEqual(0, snapshots.Count);
                }
            }
            finally { UnityEngine.Object.DestroyImmediate(host); }
        }

        [Test]
        public void AccountSwitchFlushesDirtyResumeToPreviousPartition()
        {
            var host = new GameObject("IdentityTest");
            host.SetActive(false);
            var controller = host.AddComponent<MinimalPlayerController>();
            var source = new DouyinMediaSource { PreviewRequest = (section, value, cursor, ct) => null };
            var store = new PlaybackResumeStore();
            var type = typeof(MinimalPlayerController);
            var sync = type.GetMethod("SyncIdentityContext", HiddenInstance);
            string first = Guid.NewGuid().ToString("N").Substring(0, 16);
            string second = Guid.NewGuid().ToString("N").Substring(0, 16);
            const string prefix = "photonvr.resume.store.u_";
            try
            {
                type.GetField("_douyinSource", HiddenInstance).SetValue(controller, source);
                type.GetField("_resumeStore", HiddenInstance).SetValue(controller, store);
                source.PreviewIdentityKey = first;
                sync.Invoke(controller, new object[] { false, false });
                store.RecordProgress("clip", 23, 90);
                type.GetField("_resumeStoreDirty", HiddenInstance).SetValue(controller, true);
                source.PreviewIdentityKey = second;
                sync.Invoke(controller, new object[] { false, false });
                Assert.AreEqual(0, store.Count);
                Assert.IsFalse(PlayerPrefs.HasKey(prefix + second));
                store.LoadCompact(PlayerPrefs.GetString(prefix + first));
                Assert.AreEqual(23d, store.GetResumePosition("clip"));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(host);
                PlayerPrefs.DeleteKey(prefix + first);
                PlayerPrefs.DeleteKey(prefix + second);
                PlayerPrefs.Save();
            }
        }
    }
}
