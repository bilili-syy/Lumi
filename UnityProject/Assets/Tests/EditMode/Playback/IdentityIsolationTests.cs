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

        [TestCase("content://test/1", "HTTP 404", PlaybackErrorKind.FileCorrupted, "本地视频读取失败，请重新导入")]
        [TestCase("file:///video.mp4", "permission denied", PlaybackErrorKind.FileCorrupted, "本地视频读取失败，请重新导入")]
        [TestCase("/storage/video.mp4", "not found", PlaybackErrorKind.FileCorrupted, "本地视频读取失败，请重新导入")]
        [TestCase("https://media/test?format=mp4", "HTTP 404 not found", PlaybackErrorKind.NetworkError, UiStrings.PlaybackFailed)]
        [TestCase("http://media/test", "403 permission denied", PlaybackErrorKind.NetworkError, UiStrings.PlaybackFailed)]
        [TestCase("https://media/test", "codec network timeout", PlaybackErrorKind.NetworkError, UiStrings.PlaybackFailed)]
        [TestCase("https://media/test", "DNS name resolution failed", PlaybackErrorKind.NetworkError, UiStrings.PlaybackFailed)]
        [TestCase("https://media/test", "decoder init: HTTP 503", PlaybackErrorKind.NetworkError, UiStrings.PlaybackFailed)]
        [TestCase("https://media/test", "codec fail: socket timed out", PlaybackErrorKind.NetworkError, UiStrings.PlaybackFailed)]
        [TestCase("https://media/test", "no suitable decoder", PlaybackErrorKind.UnsupportedFormat, "该视频编码或分辨率暂不支持播放")]
        [TestCase("file:///video.mp4", "format profile level resolution", PlaybackErrorKind.FileCorrupted, UiStrings.PlaybackFailed)]
        [TestCase("https://media/test", "decoder profile not supported", PlaybackErrorKind.UnsupportedFormat, "该视频编码或分辨率暂不支持播放")]
        [TestCase("content://test/1", "decoder transient failure", PlaybackErrorKind.FileCorrupted, UiStrings.PlaybackFailed)]
        public void VideoErrorUsesResolvedSourceBeforeCancellation(string uri, string message, PlaybackErrorKind expected, string hint)
        {
            var host = new GameObject("VideoError");
            try
            {
                var backend = host.AddComponent<UnityVideoPlayerBackend>();
                var type = typeof(UnityVideoPlayerBackend);
                string bound = uri.StartsWith("content://", StringComparison.Ordinal) ? "http://127.0.0.1:8888/media/token/id" : uri;
                type.GetField("_resolvedPlayUri", HiddenInstance).SetValue(backend, uri);
                type.GetField("_boundTargetUrl", HiddenInstance).SetValue(backend, bound);
                type.GetField("_activeRequestId", HiddenInstance).SetValue(backend, 1L);
                PlaybackErrorKind kind = PlaybackErrorKind.None;
                string actual = null;
                backend.PlaybackFailed += (_, failure, text) => { kind = failure; actual = text; };
                UnityEngine.TestTools.LogAssert.Expect(LogType.Warning, "[UnityVideoPlayerBackend] VideoPlayer error: " + hint + " req=1");
                type.GetMethod("OnVideoError", HiddenInstance).Invoke(backend, new object[] { null, message + " " + bound });
                Assert.AreEqual(expected, kind);
                Assert.AreEqual(hint, actual);
            }
            finally { UnityEngine.Object.DestroyImmediate(host); }
        }

        [Test]
        public void UnknownDecoderSizeAllocatesFallbackWithoutReportingPortraitGeometry()
        {
            var host = new GameObject("UnknownVideoSize");
            var backend = host.AddComponent<UnityVideoPlayerBackend>();
            var source = host.GetComponent<UnityEngine.Video.VideoPlayer>();
            var type = typeof(UnityVideoPlayerBackend);
            try
            {
                source.source = UnityEngine.Video.VideoSource.Url;
                source.url = "file:///unknown.mp4";
                Assert.IsTrue(source.width == 0 || source.height == 0);
                type.GetField("_boundTargetUrl", HiddenInstance).SetValue(backend, source.url);
                type.GetField("_activeRequestId", HiddenInstance).SetValue(backend, 1L);
                type.GetField("_preparing", HiddenInstance).SetValue(backend, true);
                bool geometryReported = false, prepared = false;
                backend.VideoGeometryReady += (id, w, h, rotation, par) => geometryReported = true;
                backend.Prepared += id => prepared = true;
                type.GetMethod("OnVideoPrepared", HiddenInstance).Invoke(backend, new object[] { source });
                Assert.IsTrue(prepared);
                Assert.IsFalse(geometryReported);
                Assert.AreEqual(1080, source.targetTexture.width);
                Assert.AreEqual(1920, source.targetTexture.height);
            }
            finally
            {
                source.targetTexture = null;
                UnityEngine.Object.DestroyImmediate(backend.OutputTexture);
                UnityEngine.Object.DestroyImmediate(host);
            }
        }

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
