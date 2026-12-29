using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using PhotonVR.Core;

namespace PhotonVR.Tests
{
    internal sealed class CountingPlaybackBackend : IPlaybackBackend
    {
        public string BackendName { get { return "CountingFake"; } }
        public PlaybackOutputType OutputType { get { return PlaybackOutputType.SampleableTexture; } }
        public bool CanSampleTexture { get { return true; } }
        public double CurrentTimeSeconds { get; set; }
        public double DurationSeconds { get { return 60.0; } }
        public bool IsPlaying { get; private set; }

        public int PrepareCalls { get; private set; }
        public int PlayCalls { get; private set; }
        public int PauseCalls { get; private set; }
        public int StopAudioCalls { get; private set; }
        public bool AutoCompletePrepare { get; set; }

        public event Action<long> Prepared;
        public event Action<long> FirstFrameSubmitted;
        public event Action<long> FirstFrameDisplayed;
        public event Action<long, int, int, int, float> VideoGeometryReady;
        public event Action<long, PlaybackErrorKind, string> PlaybackFailed;
        public event Action<long> PlaybackCompleted;

        public CountingPlaybackBackend()
        {
            AutoCompletePrepare = true;
            CurrentTimeSeconds = 12.5;
        }

        public void Prepare(MediaItem item, long requestSeq)
        {
            PrepareCalls++;
            if (AutoCompletePrepare)
            {
                if (Prepared != null) Prepared(requestSeq);
                if (FirstFrameSubmitted != null) FirstFrameSubmitted(requestSeq);
                if (VideoGeometryReady != null) VideoGeometryReady(requestSeq, 1080, 1920, 0, 1f);
                if (FirstFrameDisplayed != null) FirstFrameDisplayed(requestSeq);
            }
        }

        public void Play() { PlayCalls++; }
        public void Pause() { PauseCalls++; }
        public void StopAudioImmediately() { StopAudioCalls++; }
        public void Seek(double seconds) { CurrentTimeSeconds = seconds; }
        public void SetMuted(bool muted) { }
        public void SetPlaybackSpeed(float speed) { }
        public void Release() { }

        public void Complete(long request) { PlaybackCompleted(request); }

        public void SuppressUnused()
        {
            if (PlaybackFailed != null) PlaybackFailed(0, PlaybackErrorKind.None, "");
            if (PlaybackCompleted != null) PlaybackCompleted(0);
        }
    }

    internal sealed class ControlledAsyncSource : IMediaSource
    {
        public string SourceId { get; set; }
        public string DisplayName { get; set; }
        public bool IsDemoSource { get { return false; } }
        public MediaSourceCapabilities Capabilities { get { return new MediaSourceCapabilities(); } }
        public int LoadPageCalls { get; private set; }
        public int ResetPaginationCalls { get; private set; }
        public Func<string, int, CancellationToken, Task<MediaPageResult>> OnLoadPage { get; set; }

        public ControlledAsyncSource(string id)
        {
            SourceId = id;
            DisplayName = id;
        }

        public void ResetPagination() { ResetPaginationCalls++; }

        public Task<MediaPageResult> LoadPageAsync(string cursor, int count, CancellationToken ct)
        {
            LoadPageCalls++;
            if (OnLoadPage != null) return OnLoadPage(cursor, count, ct);
            var page = new MediaPageResult { HasMore = true, NextCursor = "c1" };
            page.Items.Add(new MediaItem { Id = SourceId + "_1", Title = SourceId + " #1", Uri = "file:///1.mp4", Width = 1080, Height = 1920 });
            page.Items.Add(new MediaItem { Id = SourceId + "_2", Title = SourceId + " #2", Uri = "file:///2.mp4", Width = 1080, Height = 1920 });
            return Task.FromResult(page);
        }
    }

    [TestFixture]
    public sealed class R2ChannelSwitchTests
    {
        [Test]
        public void R2_UnauthenticatedFollowingThenRecommend_10Rounds_ZeroInterruptions()
        {
            var backend = new CountingPlaybackBackend();
            var session = new PlaybackSession(backend);
            var src = new ControlledAsyncSource("douyin");
            int clearAmbientCount = 0;
            session.ClearAmbientRequested += () => clearAmbientCount++;

            bool ok = session.SetSourceAsync(src, 10).GetAwaiter().GetResult();
            Assert.IsTrue(ok);
            Assert.AreEqual(PlaybackState.Playing, session.State);
            Assert.AreEqual("douyin_1", session.CommittedItem.Id);

            // Snapshot baseline counts right after initial Recommend started playing
            int baseStops = backend.StopAudioCalls;
            int basePrepares = backend.PrepareCalls;
            int baseLoads = src.LoadPageCalls;
            int baseResets = src.ResetPaginationCalls;
            int baseClears = clearAmbientCount;

            var guard = new ChannelSwitchGuard();
            string activeChannel = "recommend";
            int toastCount = 0;
            string lastToast = "";

            // 10 consecutive rounds of: click Following (unauthenticated) -> click Recommend
            for (int r = 0; r < 10; r++)
            {
                var rFollow = guard.RequestChannelSwitchAsync(
                    targetKey: "following",
                    currentActiveKey: activeChannel,
                    currentHasValidSession: session.ActiveSource == src && session.State != PlaybackState.Error && session.QueueCount > 0,
                    requiresLogin: true,
                    isBridgeAvailable: true,
                    isLoggedIn: false,
                    forceExplicitReload: false,
                    fetchCandidateFirstPage: ct => src.LoadPageAsync("0", 10, ct),
                    commitCandidatePage: page => session.CommitPrefetchedSource(src, page),
                    showToast: msg => { toastCount++; lastToast = msg; }).GetAwaiter().GetResult();

                Assert.AreEqual(ChannelSwitchOutcome.BlockedNeedLogin, rFollow);
                Assert.AreEqual("登录后可查看关注", lastToast);

                var rRec = guard.RequestChannelSwitchAsync(
                    targetKey: "recommend",
                    currentActiveKey: activeChannel,
                    currentHasValidSession: session.ActiveSource == src && session.State != PlaybackState.Error && session.QueueCount > 0,
                    requiresLogin: false,
                    isBridgeAvailable: true,
                    isLoggedIn: false,
                    forceExplicitReload: false,
                    fetchCandidateFirstPage: ct => src.LoadPageAsync("0", 10, ct),
                    commitCandidatePage: page => session.CommitPrefetchedSource(src, page),
                    showToast: msg => { toastCount++; lastToast = msg; }).GetAwaiter().GetResult();

                Assert.AreEqual(ChannelSwitchOutcome.NoOpAlreadyActive, rRec);
            }

            // ZERO added stops, clears, loads, pagination resets, prepares, or errors!
            Assert.AreEqual(baseStops, backend.StopAudioCalls);
            Assert.AreEqual(basePrepares, backend.PrepareCalls);
            Assert.AreEqual(baseLoads, src.LoadPageCalls);
            Assert.AreEqual(baseResets, src.ResetPaginationCalls);
            Assert.AreEqual(baseClears, clearAmbientCount);
            Assert.AreEqual(PlaybackState.Playing, session.State);
            Assert.AreEqual("douyin_1", session.CommittedItem.Id);
            Assert.IsTrue(session.LastError == null);
            Assert.AreEqual(10, toastCount);
        }

        [Test]
        public void R2_LateCanceledOldSetSource_NeverClobbersNewPlayingSessionWithSourceEmpty()
        {
            var backend = new CountingPlaybackBackend();
            var session = new PlaybackSession(backend);

            var slowTcs = new TaskCompletionSource<MediaPageResult>();
            var slowSource = new ControlledAsyncSource("slow_follow")
            {
                OnLoadPage = (c, n, ct) =>
                {
                    ct.Register(() => slowTcs.TrySetCanceled());
                    return slowTcs.Task;
                }
            };
            var fastRecSource = new ControlledAsyncSource("fast_rec");

            // Start slow Follow switch (does not complete yet)
            Task<bool> oldSwitchTask = session.SetSourceAsync(slowSource, 10);

            // Immediately switch to fast Recommend -> succeeds and plays
            bool recOk = session.SetSourceAsync(fastRecSource, 10).GetAwaiter().GetResult();
            Assert.IsTrue(recOk);
            Assert.AreEqual(PlaybackState.Playing, session.State);
            Assert.AreEqual("fast_rec_1", session.CommittedItem.Id);

            // Now await the canceled old SetSourceAsync task -> MUST NOT overwrite Playing with Error/SourceEmpty!
            bool oldOk = oldSwitchTask.GetAwaiter().GetResult();
            Assert.IsFalse(oldOk);
            Assert.AreEqual(PlaybackState.Playing, session.State);
            Assert.AreEqual("fast_rec_1", session.CommittedItem.Id);
            Assert.IsTrue(session.LastError == null);
        }

        [Test]
        public void BlockedFollowingCancelsUnfinishedRecommendation()
        {
            var guard = new ChannelSwitchGuard();
            int commits = 0;
            var late = new TaskCompletionSource<MediaPageResult>();
            var pending = guard.RequestChannelSwitchAsync("recommend", "local", true, false, true, false, false,
                ct => late.Task, page => commits++, null);
            Assert.IsTrue(guard.HasPendingCandidate);
            var blocked = guard.RequestChannelSwitchAsync("following", "local", true, true, true, false, false,
                ct => late.Task, page => commits++, null);
            Assert.AreEqual(ChannelSwitchOutcome.BlockedNeedLogin, blocked.GetAwaiter().GetResult());
            Assert.IsFalse(guard.HasPendingCandidate);
            var result = new MediaPageResult();
            result.Items.Add(new MediaItem { Id = "late" });
            late.SetResult(result);
            Assert.AreEqual(ChannelSwitchOutcome.CandidateCanceled, pending.GetAwaiter().GetResult());
            Assert.AreEqual(0, commits);
        }

        [Test]
        public void R2_LoggedInCandidateFailureAndReturnToRecommend_PreservesActivePlayback()
        {
            var backend = new CountingPlaybackBackend();
            var session = new PlaybackSession(backend);
            var src = new ControlledAsyncSource("douyin");
            session.SetSourceAsync(src, 10).GetAwaiter().GetResult();

            int baseStops = backend.StopAudioCalls;
            int basePrepares = backend.PrepareCalls;

            var guard = new ChannelSwitchGuard();
            string activeChannel = "recommend";

            // Candidate returns empty / expired -> current playback stays untouched!
            var emptyOutcome = guard.RequestChannelSwitchAsync(
                targetKey: "following",
                currentActiveKey: activeChannel,
                currentHasValidSession: true,
                requiresLogin: true,
                isBridgeAvailable: true,
                isLoggedIn: true,
                forceExplicitReload: false,
                fetchCandidateFirstPage: _ => Task.FromResult(new MediaPageResult { Error = PlaybackErrorKind.NetworkError, ErrorMessage = "登录已过期" }),
                commitCandidatePage: page => session.CommitPrefetchedSource(src, page),
                showToast: _ => { }).GetAwaiter().GetResult();

            Assert.AreEqual(ChannelSwitchOutcome.CandidateFailedPreservedCurrent, emptyOutcome);
            Assert.AreEqual(baseStops, backend.StopAudioCalls);
            Assert.AreEqual(basePrepares, backend.PrepareCalls);
            Assert.AreEqual(PlaybackState.Playing, session.State);

            // In-flight candidate gets canceled cleanly if user clicks Recommend before candidate returns!
            var pendingFollow = new TaskCompletionSource<MediaPageResult>();
            var pendingTask = guard.RequestChannelSwitchAsync(
                targetKey: "following",
                currentActiveKey: activeChannel,
                currentHasValidSession: true,
                requiresLogin: true,
                isBridgeAvailable: true,
                isLoggedIn: true,
                forceExplicitReload: false,
                fetchCandidateFirstPage: ct =>
                {
                    ct.Register(() => pendingFollow.TrySetCanceled());
                    return pendingFollow.Task;
                },
                commitCandidatePage: page => session.CommitPrefetchedSource(src, page),
                showToast: _ => { });

            Assert.IsTrue(guard.HasPendingCandidate);
            var backRec = guard.RequestChannelSwitchAsync(
                targetKey: "recommend",
                currentActiveKey: activeChannel,
                currentHasValidSession: true,
                requiresLogin: false,
                isBridgeAvailable: true,
                isLoggedIn: true,
                forceExplicitReload: false,
                fetchCandidateFirstPage: _ => src.LoadPageAsync("0", 10, CancellationToken.None),
                commitCandidatePage: page => session.CommitPrefetchedSource(src, page),
                showToast: _ => { }).GetAwaiter().GetResult();

            Assert.AreEqual(ChannelSwitchOutcome.NoOpAlreadyActive, backRec);
            Assert.AreEqual(ChannelSwitchOutcome.CandidateCanceled, pendingTask.GetAwaiter().GetResult());
            Assert.AreEqual(baseStops, backend.StopAudioCalls);
            Assert.AreEqual(basePrepares, backend.PrepareCalls);
            Assert.AreEqual(PlaybackState.Playing, session.State);
        }

        [Test]
        public void R2_SameSourcePrefetchDuringNextSwitch_IsNotDiscardedByRequestSeq()
        {
            var backend = new CountingPlaybackBackend();
            var session = new PlaybackSession(backend);
            var page2Tcs = new TaskCompletionSource<MediaPageResult>();
            int callNum = 0;

            var src = new ControlledAsyncSource("rec")
            {
                OnLoadPage = (cursor, count, ct) =>
                {
                    callNum++;
                    if (callNum == 1)
                    {
                        var p1 = new MediaPageResult { HasMore = true, NextCursor = "p2" };
                        p1.Items.Add(new MediaItem { Id = "a1", Title = "1", Uri = "file:///1.mp4" });
                        p1.Items.Add(new MediaItem { Id = "a2", Title = "2", Uri = "file:///2.mp4" });
                        p1.Items.Add(new MediaItem { Id = "a3", Title = "3", Uri = "file:///3.mp4" });
                        return Task.FromResult(p1);
                    }
                    return page2Tcs.Task;
                }
            };

            session.SetSourceAsync(src, 3).GetAwaiter().GetResult();
            Assert.AreEqual(3, session.QueueCount);

            // Advance to index 1 -> triggers same-source pagination prefetch (callNum == 2)
            session.Next();
            Assert.AreEqual(2, callNum);

            // Switch to index 2 while page 2 is still in flight -> increments _requestSeq!
            session.Next();

            // Page 2 completes -> MUST be appended (NOT discarded by _requestSeq!)
            var p2 = new MediaPageResult { HasMore = false, NextCursor = "" };
            p2.Items.Add(new MediaItem { Id = "a4", Title = "4", Uri = "file:///4.mp4" });
            page2Tcs.SetResult(p2);

            Assert.AreEqual(4, session.QueueCount);
        }
    }
}
