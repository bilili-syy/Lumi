using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using PhotonVR.Core;

namespace PhotonVR.Tests
{
    internal sealed class FakeLoginFlowService : ILoginFlowService
    {
        public bool IsBridgeAvailable { get; set; }
        public string CompanionUrl { get; set; }
        public bool LoggedInFlag { get; set; }
        public Func<CancellationToken, Task<LoginQrInitResult>> OnInit { get; set; }
        public Func<string, CancellationToken, Task<LoginQrPollResult>> OnPoll { get; set; }
        public int InitCalls { get; private set; }
        public int PollCalls { get; private set; }

        public FakeLoginFlowService()
        {
            IsBridgeAvailable = true;
            CompanionUrl = "http://192.0.2.10:8899";
        }

        public Func<string> OnGetCompanionUrl { get; set; }
        public string GetCompanionUrl() { return OnGetCompanionUrl == null ? CompanionUrl : OnGetCompanionUrl(); }
        public bool CheckIsLoggedIn() { return LoggedInFlag; }

        public Task<LoginQrInitResult> RequestOptionalQrAsync(CancellationToken ct)
        {
            InitCalls++;
            if (OnInit != null) return OnInit(ct);
            return Task.FromResult(new LoginQrInitResult { Ok = true, Token = "tok_1", QrBase64 = "abc", ExpireTime = 120 });
        }

        public Task<LoginQrPollResult> PollOptionalQrAsync(string token, CancellationToken ct)
        {
            PollCalls++;
            if (OnPoll != null) return OnPoll(token, ct);
            return Task.FromResult(new LoginQrPollResult { Ok = true, Status = "waiting" });
        }
    }

    internal sealed class FakeModalPlaybackBackend : IPlaybackBackend
    {
        public string BackendName { get { return "FakeModal"; } }
        public PlaybackOutputType OutputType { get { return PlaybackOutputType.SampleableTexture; } }
        public bool CanSampleTexture { get { return true; } }
        public double CurrentTimeSeconds { get { return 5.0; } }
        public double DurationSeconds { get { return 60.0; } }
        public bool IsPlaying { get; private set; }
        public int PlayCount { get; private set; }
        public int PauseCount { get; private set; }

        public event Action<long> Prepared;
        public event Action<long> FirstFrameSubmitted;
        public event Action<long> FirstFrameDisplayed;
        public event Action<long, int, int, int, float> VideoGeometryReady;
        public event Action<long, PlaybackErrorKind, string> PlaybackFailed;
        public event Action<long> PlaybackCompleted;

        public void Prepare(MediaItem item, long requestSeq)
        {
            if (Prepared != null) Prepared(requestSeq);
            if (FirstFrameSubmitted != null) FirstFrameSubmitted(requestSeq);
            if (VideoGeometryReady != null) VideoGeometryReady(requestSeq, 1080, 1920, 0, 1f);
            if (FirstFrameDisplayed != null) FirstFrameDisplayed(requestSeq);
        }

        public void Play() { IsPlaying = true; PlayCount++; }
        public void Pause() { IsPlaying = false; PauseCount++; }
        public void StopAudioImmediately() { IsPlaying = false; }
        public void Seek(double seconds) { }
        public void SetMuted(bool muted) { }
        public void SetPlaybackSpeed(float speed) { }
        public void Release() { IsPlaying = false; }

        public void UnusedSuppressor()
        {
            if (PlaybackFailed != null) PlaybackFailed(0, PlaybackErrorKind.None, "");
            if (PlaybackCompleted != null) PlaybackCompleted(0);
        }
    }

    internal sealed class SingleItemSource : IMediaSource
    {
        public string SourceId { get { return "test"; } }
        public string DisplayName { get { return "Test"; } }
        public bool IsDemoSource { get { return false; } }
        public MediaSourceCapabilities Capabilities { get { return new MediaSourceCapabilities(); } }

        public void ResetPagination() { }

        public Task<MediaPageResult> LoadPageAsync(string cursor, int count, CancellationToken ct)
        {
            var res = new MediaPageResult();
            res.Items.Add(new MediaItem { Id = "v1", Title = "Clip 1", Uri = "file:///clip1.mp4", Width = 1080, Height = 1920 });
            return Task.FromResult(res);
        }
    }

    [TestFixture]
    public sealed class LoginFlowTests
    {
        [Test]
        public void LoginBridgeTimeout_CancelsOnceWithoutUnityContinuation()
        {
            using (var signal = new ManualResetEventSlim())
            {
                int cancels = 0;
                Action<string> late = null;
                var pending = BridgeCall.RunAsync<string>(cb => late = cb, value => value, (kind, msg) => kind,
                    CancellationToken.None, 100, () => { Interlocked.Increment(ref cancels); signal.Set(); },
                    cancelImmediately: true);
                Assert.IsTrue(signal.Wait(3000), "timeout waited for Unity to resume");
                late("stale");
                Assert.AreEqual(1, cancels);
                Assert.IsFalse(pending.IsFaulted);
            }
        }

        [Test]
        public void CompletedLoginCall_IgnoresLateCancellation()
        {
            using (var source = new CancellationTokenSource())
            {
                int cancels = 0;
                var result = BridgeCall.RunAsync<string>(cb => cb("done"), value => value, (kind, msg) => kind,
                    source.Token, 5000, () => cancels++, cancelImmediately: true);
                source.Cancel();
                Assert.AreEqual("done", result.Result);
                Assert.AreEqual(0, cancels);
            }
        }

        [Test]
        public void CompanionOnly_MissingUrlFailsWithoutHiddenQr()
        {
            double now = 10;
            var svc = new FakeLoginFlowService { CompanionUrl = "" };
            var flow = new LoginFlowController(svc, () => now) { EnableOptionalQr = false };
            flow.Open();
            Assert.AreEqual(LoginFlowState.Failed, flow.Snapshot.State);
            Assert.AreEqual(LoginFailureKind.NetworkError, flow.Snapshot.FailureKind);
            Assert.AreEqual("伴侣页不可用", flow.Snapshot.StatusText);
            Assert.AreEqual("无法启动伴侣登录页，请点击「重试连接」", flow.Snapshot.DetailText);
            now += 3;
            flow.Tick();
            Assert.AreEqual(0, svc.InitCalls);
            Assert.AreEqual(0, svc.PollCalls);
            svc.CompanionUrl = "http://192.0.2.10:8899";
            flow.Retry();
            Assert.AreEqual(LoginFlowState.WaitingPhone, flow.Snapshot.State);
            Assert.AreEqual(0, svc.InitCalls);
        }

        [Test]
        public void CompanionOnly_NeverRequestsOrPollsHiddenQrAndSurvivesQrExpiry()
        {
            double now = 10;
            var svc = new FakeLoginFlowService();
            var flow = new LoginFlowController(svc, () => now);
            Assert.IsTrue(flow.EnableOptionalQr);
            flow.EnableOptionalQr = false;
            flow.Open();
            Assert.AreEqual(LoginFlowState.WaitingPhone, flow.Snapshot.State);
            Assert.AreEqual(0, svc.InitCalls, "hidden QR initialization");
            now += 3;
            flow.Tick();
            now += 125;
            flow.Tick();
            Assert.AreEqual(0, svc.PollCalls);
            Assert.IsFalse(flow.Snapshot.HasOptionalQr);
            Assert.AreEqual(LoginFlowState.WaitingPhone, flow.Snapshot.State);
            svc.LoggedInFlag = true;
            now += 2;
            flow.Tick();
            Assert.AreEqual(LoginFlowState.LoggedIn, flow.Snapshot.State);
        }

        [Test]
        public void CompanionOnly_UsesLiveAddressUntilServerStops()
        {
            double now = 10;
            var svc = new FakeLoginFlowService();
            var flow = new LoginFlowController(svc, () => now) { EnableOptionalQr = false };
            flow.Open();
            now += 601;
            flow.Tick();
            Assert.AreEqual(LoginFlowState.WaitingPhone, flow.Snapshot.State);
            Assert.AreEqual(0, svc.InitCalls);
            Assert.AreEqual(0, svc.PollCalls);
            svc.CompanionUrl = "";
            flow.Tick();
            Assert.AreEqual(LoginFlowState.Failed, flow.Snapshot.State);
            Assert.AreEqual(LoginFailureKind.Expired, flow.Snapshot.FailureKind);
            Assert.AreEqual("连接已过期", flow.Snapshot.StatusText);
            Assert.AreEqual("伴侣登录页已超时关闭，请点击「重试连接」", flow.Snapshot.DetailText);
            Assert.AreEqual("", flow.Snapshot.CompanionUrl);
            Assert.IsFalse(flow.Snapshot.IsCompanionPlainHttp);
            Assert.AreEqual(0, svc.InitCalls);
            Assert.AreEqual(0, svc.PollCalls);
        }

        [Test]
        public void CompanionOnly_LoginDuringUrlLookupWinsOverExpiry()
        {
            var svc = new FakeLoginFlowService();
            var flow = new LoginFlowController(svc, () => 10) { EnableOptionalQr = false };
            int successes = 0;
            flow.LoginSucceeded += _ => successes++;
            flow.Open();
            svc.OnGetCompanionUrl = () =>
            {
                svc.LoggedInFlag = true;
                return "";
            };
            flow.Tick();
            Assert.AreEqual(LoginFlowState.LoggedIn, flow.Snapshot.State);
            Assert.AreEqual(LoginFailureKind.None, flow.Snapshot.FailureKind);
            flow.Tick();
            Assert.AreEqual(1, successes);
            Assert.AreEqual(0, svc.InitCalls);
            Assert.AreEqual(0, svc.PollCalls);
        }

        [Test]
        public void CompanionOnly_ReflectsRotatedAddress()
        {
            var svc = new FakeLoginFlowService();
            var flow = new LoginFlowController(svc, () => 10) { EnableOptionalQr = false };
            flow.Open();
            svc.CompanionUrl = " https://192.0.2.10/new/ ";
            flow.Tick();
            Assert.AreEqual("https://192.0.2.10/new/", flow.Snapshot.CompanionUrl);
            Assert.IsFalse(flow.Snapshot.IsCompanionPlainHttp);
            Assert.AreEqual(LoginFlowState.WaitingPhone, flow.Snapshot.State);
            Assert.AreEqual(0, svc.InitCalls);
            Assert.AreEqual(0, svc.PollCalls);
        }

        [Test]
        public void P0_WaitingAndCompanionSuccess_TransitionsCleanlyOnce()
        {
            double now = 100.0;
            var svc = new FakeLoginFlowService();
            var flow = new LoginFlowController(svc, () => now);
            int successCount = 0;
            flow.LoginSucceeded += _ => successCount++;

            flow.Open();
            Assert.AreEqual(LoginFlowState.WaitingPhone, flow.Snapshot.State);
            Assert.IsTrue(flow.Snapshot.IsCompanionPlainHttp);

            now += 2.0;
            flow.Tick();
            Assert.AreEqual(LoginFlowState.WaitingPhone, flow.Snapshot.State);
            Assert.AreEqual(0, successCount);

            // Phone completes login on LAN companion page
            svc.LoggedInFlag = true;
            now += 1.0;
            flow.Tick();
            Assert.AreEqual(LoginFlowState.LoggedIn, flow.Snapshot.State);
            Assert.AreEqual(1, successCount);
        }

        [Test]
        public void P0_NoResponseTimeout_DoesNotBlockCompanionAndFailsWhenNoCompanion()
        {
            double now = 10.0;
            var hungInit = new TaskCompletionSource<LoginQrInitResult>();
            var svc = new FakeLoginFlowService
            {
                CompanionUrl = "",
                OnInit = _ => hungInit.Task
            };
            var flow = new LoginFlowController(svc, () => now);

            flow.Open();
            Assert.AreEqual(LoginFlowState.Connecting, flow.Snapshot.State);

            now += 8.5; // Exceed 8s initial connect timeout
            flow.Tick();
            Assert.AreEqual(LoginFlowState.Failed, flow.Snapshot.State);
            Assert.AreEqual(LoginFailureKind.NetworkError, flow.Snapshot.FailureKind);

            // Now with companion URL present, hung QR init must NOT block companion login
            var hungInit2 = new TaskCompletionSource<LoginQrInitResult>();
            svc.CompanionUrl = "http://192.0.2.10:8899";
            svc.OnInit = _ => hungInit2.Task;
            flow.Retry();
            Assert.AreEqual(LoginFlowState.WaitingPhone, flow.Snapshot.State);
            now += 9.0;
            flow.Tick();
            Assert.AreEqual(LoginFlowState.WaitingPhone, flow.Snapshot.State);
            svc.LoggedInFlag = true;
            now += 1.0;
            flow.Tick();
            Assert.AreEqual(LoginFlowState.LoggedIn, flow.Snapshot.State);
        }

        [Test]
        public void P0_ExpiredSession_EntersFailedExpiredAndSupportsRetry()
        {
            double now = 50.0;
            var svc = new FakeLoginFlowService
            {
                OnPoll = (_, __) => Task.FromResult(new LoginQrPollResult { Ok = true, Status = "expired" })
            };
            var flow = new LoginFlowController(svc, () => now);

            flow.Open();
            now += 2.0;
            flow.Tick(); // Triggers poll
            flow.Tick(); // Processes completed expired poll
            Assert.AreEqual(LoginFlowState.Failed, flow.Snapshot.State);
            Assert.AreEqual(LoginFailureKind.Expired, flow.Snapshot.FailureKind);

            // Retry clears failure and starts a new attempt
            svc.OnPoll = (_, __) => Task.FromResult(new LoginQrPollResult { Ok = true, Status = "confirmed", LoggedIn = true, Nickname = "Alice" });
            long prevAttempt = flow.Snapshot.AttemptId;
            int successCount = 0;
            string loggedName = "";
            flow.LoginSucceeded += name => { successCount++; loggedName = name; };

            flow.Retry();
            Assert.IsTrue(flow.Snapshot.AttemptId > prevAttempt);
            Assert.AreEqual(1, flow.Snapshot.RetryCount);
            Assert.AreEqual(LoginFlowState.WaitingPhone, flow.Snapshot.State);

            now += 2.0;
            flow.Tick();
            flow.Tick();
            Assert.AreEqual(LoginFlowState.LoggedIn, flow.Snapshot.State);
            Assert.AreEqual(1, successCount);
            Assert.AreEqual("Alice", loggedName);
        }

        [Test]
        public void P0_LateResultAfterClose_StrictlyDiscarded()
        {
            double now = 200.0;
            var delayedPoll = new TaskCompletionSource<LoginQrPollResult>();
            var svc = new FakeLoginFlowService
            {
                OnPoll = (_, __) => delayedPoll.Task
            };
            var flow = new LoginFlowController(svc, () => now);
            int successCount = 0;
            flow.LoginSucceeded += _ => successCount++;

            flow.Open();
            now += 2.0;
            flow.Tick(); // Launches delayedPoll
            flow.Close();
            Assert.AreEqual(LoginFlowState.Closed, flow.Snapshot.State);

            // Late success arrives after modal closed
            delayedPoll.SetResult(new LoginQrPollResult { Ok = true, Status = "confirmed", LoggedIn = true, Nickname = "LateUser" });
            now += 1.0;
            flow.Tick();
            Assert.AreEqual(LoginFlowState.Closed, flow.Snapshot.State);
            Assert.AreEqual(0, successCount);
        }

        [Test]
        public void P0_DuplicateSuccessFromCompanionAndQr_FiresOnceOnly()
        {
            double now = 300.0;
            var svc = new FakeLoginFlowService
            {
                OnPoll = (_, __) => Task.FromResult(new LoginQrPollResult { Ok = true, Status = "confirmed", LoggedIn = true, Nickname = "Bob" })
            };
            var flow = new LoginFlowController(svc, () => now);
            int successCount = 0;
            flow.LoginSucceeded += _ => successCount++;

            flow.Open();
            svc.LoggedInFlag = true;
            now += 2.0;
            flow.Tick();
            now += 2.0;
            flow.Tick();
            Assert.AreEqual(LoginFlowState.LoggedIn, flow.Snapshot.State);
            Assert.AreEqual(1, successCount);
        }

        [Test]
        public void P0_PlaybackSessionModalPause_PreservesManualPauseIntent()
        {
            var backend = new FakeModalPlaybackBackend();
            var session = new PlaybackSession(backend);
            var ok = session.SetSourceAsync(new SingleItemSource()).GetAwaiter().GetResult();
            Assert.IsTrue(ok);
            Assert.AreEqual(PlaybackState.Playing, session.State);

            // Case 1: Was playing -> modal pauses -> closing modal resumes
            session.SetModalPaused(true);
            Assert.AreEqual(PlaybackState.Paused, session.State);
            session.SetModalPaused(false);
            Assert.AreEqual(PlaybackState.Playing, session.State);

            // Case 2: User manually paused -> modal opens & closes -> MUST stay paused
            session.Pause(userInitiated: true);
            Assert.AreEqual(PlaybackState.Paused, session.State);
            session.SetModalPaused(true);
            session.SetModalPaused(false);
            Assert.AreEqual(PlaybackState.Paused, session.State);
        }

        [Test]
        public void P0_InputConflictResolver_WaitsForReleaseAfterModalClose()
        {
            var resolver = new InputConflictResolver();
            resolver.RequireInputReleaseBeforeResume();
            Assert.IsTrue(resolver.IsWaitingForReleaseAfterModal);
            Assert.IsFalse(resolver.TryBeginGrab(true));
            Assert.AreEqual(InputSwipeCommand.None, resolver.EvaluateVerticalStick(-0.9f));

            // Still holding trigger -> stays suppressed
            Assert.IsFalse(resolver.UpdatePostModalRelease(anyTriggerHeld: true, anyGripHeld: false, rightStickY: 0f, leftStickY: 0f));
            Assert.IsTrue(resolver.IsWaitingForReleaseAfterModal);

            // Released & sticks centered -> re-armed cleanly
            Assert.IsTrue(resolver.UpdatePostModalRelease(anyTriggerHeld: false, anyGripHeld: false, rightStickY: 0f, leftStickY: 0f));
            Assert.IsFalse(resolver.IsWaitingForReleaseAfterModal);
            Assert.AreEqual(InputSwipeCommand.NextVideo, resolver.EvaluateVerticalStick(-0.9f));
        }
    }
}
