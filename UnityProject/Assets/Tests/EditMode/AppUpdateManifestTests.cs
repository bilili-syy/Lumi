using NUnit.Framework;
using System;
using System.Threading;
using System.Threading.Tasks;
using PhotonVR.Core;

namespace PhotonVR.Tests
{
    [TestFixture]
    public class AppUpdateManifestTests
    {
        private static AppUpdateLocalContext Local()
        {
            return new AppUpdateLocalContext { Platform = "MetaQuest", Channel = "personal",
                PackageId = "com.photonvr.player.quest", VersionCode = 3, OsSdk = 32, DeviceBucket0To99 = 37 };
        }

        private static AppUpdateManifest Next()
        {
            return new AppUpdateManifest { schema = 1, platform = Local().Platform, channel = Local().Channel,
                packageId = Local().PackageId, versionCode = 4, size = 1234, minOsSdk = 32,
                sha256 = new string('a', 32) + new string('F', 32), url = "/api/download/update.apk" };
        }

        private static void Invalid(AppUpdateManifest m)
        {
            Assert.AreEqual(AppUpdateDecision.Invalid, AppUpdateEvaluator.Evaluate(Local(), m, true));
        }

        [Test]
        public void RejectsMissingOrMalformedMetadata()
        {
            Invalid(null);
            Assert.AreEqual(AppUpdateDecision.Invalid, AppUpdateEvaluator.Evaluate(null, Next(), false));
            var m = Next(); m.schema = 2; Invalid(m);
            m = Next(); m.versionCode = 0; Invalid(m);
            m = Next(); m.size = -1; Invalid(m);
            foreach (string hash in new[] { null, "", new string('1', 63), new string('g', 64), Next().sha256 + "\n" })
            {
                m = Next(); m.sha256 = hash; Invalid(m);
            }
        }

        [Test]
        public void RejectsCrossPackagePlatformAndChannelEvenWhenForced()
        {
            var m = Next(); m.force = true; m.packageId = "other"; Invalid(m);
            m = Next(); m.platform = "Pico"; Invalid(m);
            m = Next(); m.channel = "stable"; Invalid(m);
            var local = Local(); m = Next(); local.PackageId = m.packageId = null;
            Assert.AreEqual(AppUpdateDecision.Invalid, AppUpdateEvaluator.Evaluate(local, m, false));
        }

        [Test]
        public void AcceptsOnlyHttpsOrApiPaths()
        {
            var m = Next();
            Assert.AreEqual(AppUpdateDecision.Optional, AppUpdateEvaluator.Evaluate(Local(), m, false));
            m.url = "https://example.org/app.apk?rev=4"; m.size = 4000000000L;
            Assert.AreEqual(AppUpdateDecision.Optional, AppUpdateEvaluator.Evaluate(Local(), m, true));
            foreach (string url in new[] { null, "http://example.org/a", "https://", "//example.org", "/api/",
                "file:///a", "/app.apk", "/api/../other", "/api/%2e%2e/other", "https://user@example.org/a", "/api/a\n" })
            {
                m.url = url; Invalid(m);
            }
        }

        [Test]
        public void SdkAndVersionGatesPrecedeForce()
        {
            var m = Next(); m.force = true; m.minOsSdk = 33;
            Assert.AreEqual(AppUpdateDecision.UpToDate, AppUpdateEvaluator.Evaluate(Local(), m, true));
            m.minOsSdk = 32;
            foreach (long version in new long[] { 2, 3 })
            {
                m.versionCode = version;
                Assert.AreEqual(AppUpdateDecision.UpToDate, AppUpdateEvaluator.Evaluate(Local(), m, true));
            }
        }

        [Test]
        public void ForceAndMinimumBypassRolloutAndSkip()
        {
            var m = Next(); var local = Local(); local.SkippedVersionCode = 4; m.rollout = 1;
            m.force = true;
            Assert.AreEqual(AppUpdateDecision.Forced, AppUpdateEvaluator.Evaluate(local, m, false));
            m.force = false; m.minSupportedVersionCode = 4;
            Assert.AreEqual(AppUpdateDecision.Forced, AppUpdateEvaluator.Evaluate(local, m, false));
            m.minSupportedVersionCode = 3;
            Assert.AreEqual(AppUpdateDecision.UpToDate, AppUpdateEvaluator.Evaluate(local, m, true));
        }

        [Test]
        public void RolloutUsesExclusiveUpperBoundBeforeSkip()
        {
            var m = Next(); var local = Local(); m.rollout = 37; local.SkippedVersionCode = 4;
            Assert.AreEqual(AppUpdateDecision.UpToDate, AppUpdateEvaluator.Evaluate(local, m, false));
            foreach (int rollout in new[] { 0, 38, 99, 100 })
            {
                m.rollout = rollout;
                Assert.AreEqual(AppUpdateDecision.Optional, AppUpdateEvaluator.Evaluate(local, m, true));
            }
        }

        [Test]
        public void OnlyAutomaticChecksHonorExactSkippedVersion()
        {
            var m = Next(); var local = Local(); local.SkippedVersionCode = 4;
            Assert.AreEqual(AppUpdateDecision.Skipped, AppUpdateEvaluator.Evaluate(local, m, false));
            Assert.AreEqual(AppUpdateDecision.Optional, AppUpdateEvaluator.Evaluate(local, m, true));
            m.versionCode++;
            Assert.AreEqual(AppUpdateDecision.Optional, AppUpdateEvaluator.Evaluate(local, m, false));
        }

        private static string Row(string platform, string channel, bool forced)
        {
            return "{\"schema\":1,\"platform\":\"" + platform + "\",\"channel\":\"" + channel +
                "\",\"packageId\":\"com.photonvr.player." + platform + "\",\"versionCode\":4,\"versionName\":\"1.3\",\"size\":1234," +
                "\"sha256\":\"" + new string('a', 64) + "\",\"notes\":\"a\\r\\nb\\\"\\\\\\u4e2d\",\"extra\":[null,{},1.5]," +
                "\"url\":\"https://github.com/bilili-syy/Lumi/releases/download/v1.3/test.apk\",\"force\":" + (forced ? "true}" : "false}");
        }

        [Test]
        public void ParsesChannelsFlatAndEscapedNotes()
        {
            string multi = "{\"schema\":1,\"releases\":{\"quest:personal\":" + Row("quest","personal",false) +
                ",\"quest:stable\":" + Row("quest","stable",true) + ",\"pico:stable\":" + Row("pico","stable",false) + "}}";
            foreach (string key in new[] { "quest:personal", "quest:stable", "pico:stable" })
            {
                string[] parts = key.Split(':');
                var m = AppUpdateManifestParser.ParseForChannel(multi, parts[0], parts[1]);
                Assert.AreEqual(key, m.platform + ":" + m.channel);
                Assert.AreEqual("a\r\nb\"\\中", m.notes);
                Assert.AreEqual(key == "quest:stable", m.force);
            }
            Assert.IsTrue(AppUpdateManifestParser.ParseForChannel(multi, "pico", "personal") == null);
            var single = Row("quest", "personal", false);
            Assert.AreEqual(4L, AppUpdateManifestParser.ParseForChannel(single, "quest", "personal").versionCode);
            foreach (string bad in new[] { "[]", "null", "{", multi + "!", multi.TrimEnd('}'), single.Replace("false", "1"),
                single.Replace("1234", "\"1234\""), single.Replace("1234", "01234"), single.Replace("\\u4e2d", "\\uXYZ1"),
                single.Replace("1234", "1e6"), single.Replace("1234", "1234,\"size\":2") })
                Assert.IsTrue(AppUpdateManifestParser.ParseForChannel(bad, "quest", "personal") == null, bad);
        }

        [Test]
        public void SigningFingerprintMustMatchWhenPresent()
        {
            var local = Local(); var m = Next();
            local.ExpectedSigningCertSha256 = BuildChannelInfo.ExpectedSigningCertSha256;
            m.signingCertSha256 = local.ExpectedSigningCertSha256.ToUpperInvariant();
            Assert.AreEqual(AppUpdateDecision.Optional, AppUpdateEvaluator.Evaluate(local, m, true));
            m.signingCertSha256 = new string('0', 64);
            Assert.AreEqual(AppUpdateDecision.Invalid, AppUpdateEvaluator.Evaluate(local, m, true));
        }

        private sealed class Fake : IUpdateManifestFetcher, IUpdatePlatformBridge, IUpdatePreferences
        {
            public long LastCheckUtc { get; set; }
            public int ConsecutiveFailures { get; set; }
            public long SkippedVersionCode { get; set; }
            public int DeviceBucket { get; set; }
            public long Now = 100, Code = 3;
            public bool Fail, Forced, Permission;
            public int Checks, Cancels, Downloads, Installs, Settings;
            public string Name;
            public Action<long,long,long> Progress;
            public Action<string> Status;
            public TaskCompletionSource<string> Download, Install;
            public TaskCompletionSource<UpdateFetchResult> PendingCheck;
            public long GetLocalVersionCode() { return Code; }
            public string GetLocalSigningCertSha256() { return BuildChannelInfo.ExpectedSigningCertSha256; }
            public int GetOsSdk() { return 34; }
            public bool CanRequestInstalls() { return Permission; }
            public bool OpenUnknownSourcesSettings() { Settings++; return true; }
            public void Cleanup() { }
            public Task<UpdateFetchResult> FetchManifestAsync(string url, CancellationToken ct)
            {
                Checks++;
                if (PendingCheck != null) return PendingCheck.Task;
                return Task.FromResult(new UpdateFetchResult { Json = Fail ? null : Row(BuildChannelInfo.Platform, BuildChannelInfo.Channel, Forced) });
            }
            public Task<string> DownloadAsync(string url, string fileName, long size, string sha, Action<long,long,long> progress)
            {
                Downloads++; Name = fileName; Progress = progress; Download = new TaskCompletionSource<string>(); return Download.Task;
            }
            public void CancelDownload() { Cancels++; }
            public Task<string> InstallAsync(string path, string cert, Action<string> status)
            {
                Installs++; Status = status; Install = new TaskCompletionSource<string>(); return Install.Task;
            }
            public AppUpdateService Service() { return new AppUpdateService(this, this, this, "1.2", () => Now); }
        }

        [Test]
        public void AutomaticChecksBackOffAndManualBypassesSkip()
        {
            var f = new Fake { Fail = true }; var s = f.Service(); int toasts = 0;
            s.OptionalUpdate += x => toasts++;
            foreach (int delay in new[] { 3600, 21600, 86400 })
            {
                int before = f.Checks;
                s.CheckAsync(false).Wait();
                Assert.AreEqual(AppUpdateState.Idle, s.Snapshot.State);
                f.Now += delay - 1;
                s.CheckAsync(false).Wait();
                Assert.AreEqual(before + 1, f.Checks);
                f.Now++;
            }
            s.CheckAsync(true).Wait();
            Assert.AreEqual(AppUpdateState.Error, s.Snapshot.State);
            f.Fail = false; f.Now += 86400;
            s.CheckAsync(false).Wait();
            Assert.AreEqual(1, toasts);
            Assert.AreEqual(0, f.ConsecutiveFailures);
            s.SkipVersion();
            Assert.AreEqual(4L, f.SkippedVersionCode);
            f.Now += 86399; s.CheckAsync(false).Wait(); Assert.AreEqual(5, f.Checks);
            f.Now++; s.CheckAsync(false).Wait(); Assert.AreEqual(AppUpdateState.Idle, s.Snapshot.State);
            s.CheckAsync(true).Wait(); Assert.AreEqual(AppUpdateState.UpdateAvailable, s.Snapshot.State);
            Assert.AreEqual(1, toasts);
            f.Code = 4; s.CheckAsync(true).Wait(); Assert.AreEqual(AppUpdateState.UpToDate, s.Snapshot.State);
        }

        [Test]
        public void ManualClickJoinsPendingCheckWithManualFeedback()
        {
            foreach (bool fail in new[] { false, true })
            {
                var f = new Fake { SkippedVersionCode = 4, PendingCheck = new TaskCompletionSource<UpdateFetchResult>() };
                var s = f.Service(); int notices = 0;
                s.OptionalUpdate += x => notices++;
                var auto = s.CheckAsync(false);
                var manual = s.CheckAsync(true);
                Assert.AreEqual(1, f.Checks);
                Assert.AreEqual(AppUpdateState.Checking, s.Snapshot.State);
                f.PendingCheck.SetResult(new UpdateFetchResult { Json = fail ? null : Row(BuildChannelInfo.Platform, BuildChannelInfo.Channel, false) });
                Task.WaitAll(auto, manual);
                Assert.AreEqual(fail ? AppUpdateState.Error : AppUpdateState.UpdateAvailable, s.Snapshot.State);
                Assert.AreEqual(0, notices);
            }
        }

        [Test]
        public void ForcedDownloadCancelResumePermissionAndTerminalCallbacks()
        {
            var f = new Fake { Forced = true }; var s = f.Service(); int opened = 0;
            s.ForceRequired += x => opened++;
            s.CheckAsync(false).Wait(); Assert.AreEqual(1, opened);
            Assert.AreEqual(AppUpdateState.ForcedUpdate, s.Snapshot.State);
            Assert.IsFalse(s.Snapshot.CanClose);
            var first = s.DownloadAsync();
            Assert.IsFalse(s.Snapshot.CanClose);
            f.Progress(300,1234,4000); f.Progress(200,1234,0); f.Progress(2000,1234,1); f.Progress(600,1,1); f.Progress(600,1234,-1);
            Assert.AreEqual(300L, s.Snapshot.DownloadedBytes); Assert.AreEqual(4000L, s.Snapshot.SpeedBytesPerSec);
            string filename = f.Name; var old = f.Download;
            s.CancelDownload(); Assert.AreEqual(1, f.Cancels);
            Assert.AreEqual(AppUpdateState.ForcedUpdate, s.Snapshot.State);
            var next = s.DownloadAsync(); Assert.AreEqual(filename, f.Name);
            old.SetResult("late"); first.Wait(); Assert.IsTrue(s.Snapshot.HasActiveDownload);
            f.Download.SetResult("verified"); next.Wait();
            Assert.AreEqual(AppUpdateState.NeedPermission, s.Snapshot.State); Assert.IsFalse(s.Snapshot.CanClose);
            s.OpenSettings().Wait(); Assert.AreEqual(1, f.Settings);
            f.Permission = true;
            var retry = s.InstallAsync(); f.Status("pending"); Assert.AreEqual(AppUpdateState.Installing, s.Snapshot.State);
            f.Install.SetResult("canceled"); retry.Wait(); Assert.AreEqual(AppUpdateState.ReadyToInstall, s.Snapshot.State);
            retry = s.InstallAsync(); f.Install.SetResult("failed"); retry.Wait();
            Assert.AreEqual(AppUpdateState.Error, s.Snapshot.State); Assert.IsFalse(s.Snapshot.CanClose);
            Assert.IsTrue(s.Snapshot.ErrorMessage.Length > 0);
            s.SkipVersion(); s.CheckAsync(true).Wait(); Assert.AreEqual(0L, f.SkippedVersionCode); Assert.AreEqual(1, f.Checks);
            retry = s.InstallAsync(); f.Install.SetResult("success"); retry.Wait();
            Assert.AreEqual(AppUpdateState.UpToDate, s.Snapshot.State); Assert.AreEqual(2, f.Downloads);
        }

        [Test]
        public void OptionalCancellationAndDirectInstall()
        {
            var f = new Fake { Permission = true }; var s = f.Service();
            s.CheckAsync(true).Wait(); var task = s.DownloadAsync();
            Assert.IsTrue(s.Snapshot.CanClose);
            s.CancelDownload(); f.Download.SetCanceled(); task.Wait();
            Assert.AreEqual(AppUpdateState.UpdateAvailable, s.Snapshot.State);
            task = s.DownloadAsync(); f.Download.SetResult("verified");
            Assert.AreEqual(1, f.Installs);
            f.Install.SetResult("canceled"); task.Wait(); Assert.AreEqual(AppUpdateState.ReadyToInstall, s.Snapshot.State);
        }

        [Test]
        public void CheckPolicyBacksOffAndManualBypassesThrottle()
        {
            int[] seconds = { 86400, 3600, 21600, 86400, 86400 };
            for (int n = 0; n < seconds.Length; n++)
            {
                Assert.IsFalse(AppUpdateCheckPolicy.ShouldCheck(99 + seconds[n], 100, n, false));
                Assert.IsTrue(AppUpdateCheckPolicy.ShouldCheck(100 + seconds[n], 100, n, false));
                Assert.IsTrue(AppUpdateCheckPolicy.ShouldCheck(100, 100, n, true));
            }
            Assert.IsTrue(AppUpdateCheckPolicy.ShouldCheck(1, 0, 0, false));
            Assert.IsTrue(AppUpdateCheckPolicy.ShouldCheck(50, 100, 1, false));
        }
    }
}
