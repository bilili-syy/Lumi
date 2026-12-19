using System;
using System.Collections.Generic;
using NUnit.Framework;
using PhotonVR.Core;

namespace PhotonVR.Tests
{
    internal sealed class FakePlaybackBackend : IPlaybackBackend
    {
        public string BackendName { get { return "FakeBackend"; } }
        public PlaybackOutputType OutputType { get { return PlaybackOutputType.SampleableTexture; } }
        public bool CanSampleTexture { get { return true; } }

        public double CurrentTimeSeconds { get; private set; }
        public double DurationSeconds { get { return 10.0; } }
        public bool IsPlaying { get; private set; }

        public int StopAudioCount { get; private set; }
        public int PrepareCount { get; private set; }
        public long LastRequestId { get; private set; }
        public MediaItem LastPreparedItem { get; private set; }
        public bool AutoCompletePrepare { get; set; }

        public event Action<long> Prepared;
        public event Action<long> FirstFrameSubmitted;
        public event Action<long> FirstFrameDisplayed;
        public event Action<long, int, int, int, float> VideoGeometryReady;
        public event Action<long, PlaybackErrorKind, string> PlaybackFailed;
        public event Action<long> PlaybackCompleted;

        public FakePlaybackBackend()
        {
            AutoCompletePrepare = true;
        }

        public void Prepare(MediaItem item, long requestId)
        {
            PrepareCount++;
            LastPreparedItem = item;
            LastRequestId = requestId;
            if (AutoCompletePrepare)
            {
                EmitFullReady(requestId, item.Width, item.Height, item.RotationDegrees, item.PixelAspectRatio);
            }
        }

        public void EmitFullReady(long reqId, int w = 1080, int h = 1920, int rot = 0, float par = 1f)
        {
            if (VideoGeometryReady != null) VideoGeometryReady(reqId, w, h, rot, par);
            if (Prepared != null) Prepared(reqId);
            if (FirstFrameSubmitted != null) FirstFrameSubmitted(reqId);
            if (FirstFrameDisplayed != null) FirstFrameDisplayed(reqId);
        }

        public void EmitError(long reqId, PlaybackErrorKind kind, string msg)
        {
            if (PlaybackFailed != null) PlaybackFailed(reqId, kind, msg);
        }

        public void EmitCompleted(long reqId)
        {
            if (PlaybackCompleted != null) PlaybackCompleted(reqId);
        }

        public void Play() { IsPlaying = true; }
        public void Pause() { IsPlaying = false; }
        public void StopAudioImmediately() { IsPlaying = false; StopAudioCount++; }
        public void Seek(double seconds) { CurrentTimeSeconds = seconds; }
        public void SetMuted(bool muted) { }
        public void Release() { IsPlaying = false; }
    }

    [TestFixture]
    public sealed class PlaybackSessionTests
    {
        private static List<MediaItem> CreateSeedItems()
        {
            return new List<MediaItem>
            {
                new MediaItem { Id = "v1", Title = "01 Vertical", Uri = "sample_01.mp4", Width = 1080, Height = 1920 },
                new MediaItem { Id = "v2", Title = "02 Horizontal", Uri = "sample_02.mp4", Width = 1920, Height = 1080 },
                new MediaItem { Id = "v3", Title = "03 Square", Uri = "sample_03.mp4", Width = 1080, Height = 1080 }
            };
        }

        [Test]
        public void SequentialSwitches_100Times_CommitsCorrectItemAndClearsAmbientEachTime()
        {
            var backend = new FakePlaybackBackend();
            var session = new PlaybackSession(backend);
            var source = new DemoFeedMediaSource(CreateSeedItems()) { MaxPages = 1 };

            int clearCount = 0;
            session.ClearAmbientRequested += () => clearCount++;

            Assert.IsTrue(session.SetSourceAsync(source).GetAwaiter().GetResult());
            Assert.AreEqual(PlaybackState.Playing, session.State);
            Assert.AreEqual("demo_p0_i0", session.CommittedItem.Id);

            for (int i = 1; i <= 100; i++)
            {
                Assert.IsTrue(session.Next());
                string expectedId = "demo_p0_i" + (i % 3);
                Assert.AreEqual(expectedId, session.CommittedItem.Id, "Mismatch at switch #" + i);
                Assert.AreEqual(PlaybackState.Playing, session.State);
            }

            Assert.GreaterOrEqual(clearCount, 101);
            Assert.GreaterOrEqual(backend.StopAudioCount, 101);
            session.Dispose();
        }

        [Test]
        public void RapidBackAndForth_StaleLateCallbacksAndErrorsAreDiscarded()
        {
            var backend = new FakePlaybackBackend { AutoCompletePrepare = false };
            var session = new PlaybackSession(backend);
            var source = new DemoFeedMediaSource(CreateSeedItems()) { MaxPages = 1 };

            Assert.IsTrue(session.SetSourceAsync(source).GetAwaiter().GetResult());
            long firstReq = session.CurrentRequestSeq;
            backend.EmitFullReady(firstReq);
            Assert.AreEqual("demo_p0_i0", session.CommittedItem.Id);

            // Simulate 10 rapid back-and-forth switches where intermediate requests arrive late or fail
            var staleRequests = new List<long>();
            for (int round = 0; round < 10; round++)
            {
                session.Next();
                staleRequests.Add(session.CurrentRequestSeq);
                session.Previous();
                staleRequests.Add(session.CurrentRequestSeq);
            }

            session.Next(); // Final target: demo_p0_i1
            long finalReq = session.CurrentRequestSeq;

            // Inject late arrivals & errors from stale requests -> MUST be ignored
            foreach (long stale in staleRequests)
            {
                backend.EmitFullReady(stale, 640, 480);
                backend.EmitError(stale, PlaybackErrorKind.NetworkError, "stale error");
            }

            Assert.AreEqual(PlaybackState.Preparing, session.State);
            Assert.AreEqual("demo_p0_i0", session.CommittedItem.Id);

            // Now target first frame arrives
            backend.EmitFullReady(finalReq, 1920, 1080);
            Assert.AreEqual(PlaybackState.Playing, session.State);
            Assert.AreEqual("demo_p0_i1", session.CommittedItem.Id);
            session.Dispose();
        }

        [Test]
        public void FocusAndHeadsetUnmount_PausesAndOnlyAutoResumesIfPreviouslyPlaying()
        {
            var backend = new FakePlaybackBackend();
            var session = new PlaybackSession(backend);
            var source = new DemoFeedMediaSource(CreateSeedItems()) { MaxPages = 1 };

            session.SetSourceAsync(source).GetAwaiter().GetResult();
            Assert.AreEqual(PlaybackState.Playing, session.State);

            // 1. Unmount while playing -> pauses, resumes on remount
            session.SetHeadsetMounted(false);
            Assert.AreEqual(PlaybackState.Paused, session.State);
            Assert.IsFalse(backend.IsPlaying);

            session.SetHeadsetMounted(true);
            Assert.AreEqual(PlaybackState.Playing, session.State);
            Assert.IsTrue(backend.IsPlaying);

            // 2. User explicitly pauses -> unmount + remount MUST NOT unexpectedly auto-resume
            session.Pause(userInitiated: true);
            Assert.AreEqual(PlaybackState.Paused, session.State);

            session.SetHeadsetMounted(false);
            session.SetHeadsetMounted(true);
            Assert.AreEqual(PlaybackState.Paused, session.State);
            Assert.IsFalse(backend.IsPlaying);

            session.Dispose();
        }

        [Test]
        public void BoundedRetryAndErrorRecovery_NeverSpinsInfinitelyAndPreservesFallback()
        {
            var backend = new FakePlaybackBackend { AutoCompletePrepare = false };
            var session = new PlaybackSession(backend);
            var localFallback = new DemoFeedMediaSource(CreateSeedItems()) { MaxPages = 1 };
            var failingSource = new DemoFeedMediaSource(CreateSeedItems()) { MaxPages = 1 };

            session.SetLocalFallbackSource(localFallback);
            session.SetSourceAsync(failingSource).GetAwaiter().GetResult();

            // Trigger retryable timeouts up to MaxAutoRetries + 1
            for (int i = 0; i <= PlaybackSession.MaxAutoRetries; i++)
            {
                backend.EmitError(session.CurrentRequestSeq, PlaybackErrorKind.PrepareTimeout, "timeout");
            }

            Assert.AreEqual(PlaybackState.Error, session.State);
            Assert.IsNotNull(session.LastError);
            Assert.IsTrue(session.LastError.CanRetry);
            Assert.IsTrue(session.LastError.CanSkip);
            Assert.IsTrue(session.LastError.CanFallbackToLocal);

            // Fallback to local source recovers cleanly
            backend.AutoCompletePrepare = true;
            Assert.IsTrue(session.FallbackToLocalSourceAsync().GetAwaiter().GetResult());
            Assert.AreEqual(PlaybackState.Playing, session.State);
            session.Dispose();
        }

        [Test]
        public void DemoSourcePagination_DeduplicatesIdsAndHandlesEmptyOrFailedPages()
        {
            var backend = new FakePlaybackBackend();
            var session = new PlaybackSession(backend);
            var source = new DemoFeedMediaSource(CreateSeedItems())
            {
                MaxPages = 2,
                InjectDuplicateOnSecondPage = true
            };

            Assert.IsTrue(session.SetSourceAsync(source, 3).GetAwaiter().GetResult());
            Assert.AreEqual(3, session.QueueCount);

            // Advance near end to trigger page 2 prefetch (which contains 1 duplicate + 3 unique)
            session.Next();
            Assert.AreEqual(6, session.QueueCount, "Duplicate ID from page 2 must be filtered out");

            // Test empty source
            var emptySource = new DemoFeedMediaSource(CreateSeedItems()) { EmptyOnPageIndex = 0 };
            Assert.IsFalse(session.SetSourceAsync(emptySource).GetAwaiter().GetResult());
            Assert.AreEqual(PlaybackState.Error, session.State);
            Assert.AreEqual(PlaybackErrorKind.SourceEmpty, session.LastError.Kind);

            session.Dispose();
        }

        [Test]
        public void PlaybackCompleted_LoopsCurrentVideoAndIgnoresStaleCompletion()
        {
            var backend = new FakePlaybackBackend();
            var session = new PlaybackSession(backend);
            var source = new DemoFeedMediaSource(CreateSeedItems()) { MaxPages = 1 };

            session.SetSourceAsync(source).GetAwaiter().GetResult();
            session.Seek(5.5);
            Assert.AreEqual(5.5f, (float)backend.CurrentTimeSeconds, 0.01f);

            // Stale completion ID must be ignored
            backend.EmitCompleted(session.CurrentRequestSeq - 1);
            Assert.AreEqual(5.5f, (float)backend.CurrentTimeSeconds, 0.01f);

            // Active completion loops back to 0 and keeps playing
            backend.EmitCompleted(session.CurrentRequestSeq);
            Assert.AreEqual(0.0f, (float)backend.CurrentTimeSeconds, 0.01f);
            Assert.IsTrue(backend.IsPlaying);

            session.Dispose();
        }
    }
}
