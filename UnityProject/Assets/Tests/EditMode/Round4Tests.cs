using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using PhotonVR.Core;

namespace PhotonVR.Tests
{
    [TestFixture]
    public sealed class Round4Tests
    {
        private sealed class EmptySecondPageSource : IMediaSource
        {
            private int _calls;
            public string SourceId { get { return "online_empty_tail"; } }
            public string DisplayName { get { return "OnlineEmptyTail"; } }
            public bool IsDemoSource { get { return false; } }
            public MediaSourceCapabilities Capabilities { get { return new MediaSourceCapabilities(); } }

            public void ResetPagination() { _calls = 0; }

            public Task<MediaPageResult> LoadPageAsync(string cursor, int count, CancellationToken ct)
            {
                _calls++;
                var page = new MediaPageResult();
                if (_calls == 1)
                {
                    page.Items.Add(new MediaItem { Id = "item_1", Uri = "file:///1.mp4", Width = 1080, Height = 1920 });
                    page.Items.Add(new MediaItem { Id = "item_2", Uri = "file:///2.mp4", Width = 1920, Height = 1080 });
                    page.HasMore = true;
                    page.NextCursor = "p2";
                }
                else
                {
                    // Return duplicate-only page on second call
                    page.Items.Add(new MediaItem { Id = "item_1", Uri = "file:///1.mp4", Width = 1080, Height = 1920 });
                    page.HasMore = true;
                    page.NextCursor = "p3";
                }
                return Task.FromResult(page);
            }
        }

        private sealed class StagedGeoBackend : IPlaybackBackend
        {
            public string BackendName { get { return "StagedGeoFake"; } }
            public PlaybackOutputType OutputType { get { return PlaybackOutputType.SampleableTexture; } }
            public bool CanSampleTexture { get { return true; } }
            public double CurrentTimeSeconds { get { return 0.0; } }
            public double DurationSeconds { get { return 15.0; } }
            public bool IsPlaying { get; private set; }
            public long LastRequestId { get; private set; }
            public bool AutoCompletePrepare = true;

            public event System.Action<long> Prepared;
            public event System.Action<long> FirstFrameSubmitted;
            public event System.Action<long> FirstFrameDisplayed;
            public event System.Action<long, int, int, int, float> VideoGeometryReady;
            // This geometry-only fake never emits failure or completion notifications.
            public event System.Action<long, PlaybackErrorKind, string> PlaybackFailed { add { } remove { } }
            public event System.Action<long> PlaybackCompleted { add { } remove { } }

            public void Prepare(MediaItem item, long requestId)
            {
                LastRequestId = requestId;
                if (AutoCompletePrepare) EmitFullReady(requestId, item.Width, item.Height);
            }
            public void EmitGeometryOnly(long reqId, int w, int h, int rotation = 0, float pixelAspect = 1f)
            {
                if (VideoGeometryReady != null) VideoGeometryReady(reqId, w, h, rotation, pixelAspect);
            }
            public void EmitFullReady(long reqId, int w = 1080, int h = 1920)
            {
                if (VideoGeometryReady != null) VideoGeometryReady(reqId, w, h, 0, 1.0f);
                if (Prepared != null) Prepared(reqId);
                if (FirstFrameSubmitted != null) FirstFrameSubmitted(reqId);
                if (FirstFrameDisplayed != null) FirstFrameDisplayed(reqId);
            }
            public void Play() { IsPlaying = true; }
            public void Pause() { IsPlaying = false; }
            public void StopAudioImmediately() { IsPlaying = false; }
            public void Seek(double seconds) { }
            public void SetMuted(bool muted) { }
            public void SetPlaybackSpeed(float speed) { }
            public void Release() { IsPlaying = false; }
        }

        [Test]
        public void Q0_Telemetry_ComputesExactCeilP95_AndContainsZeroSensitiveData()
        {
            var tel = new PlaybackTelemetry(64, enabled: true);
            for (int i = 1; i <= 20; i++)
            {
                tel.Record(TelemetryStage.FeedbackVisible, i, i, explicitDeltaMs: i * 2.0);
            }
            LatencyStats st = tel.GetInputToFeedbackStats();
            Assert.AreEqual(20, st.Count);
            // ceil(0.95 * 20) = 19th item -> 38.0ms
            Assert.AreEqual(38.0f, (float)st.P95Ms, 0.01f);
            Assert.AreEqual(40.0f, (float)st.MaxMs, 0.01f);

            string summary = tel.BuildAnonymousSummary();
            Assert.IsTrue(summary.Contains("[PhotonQ0]"));
            Assert.IsFalse(summary.Contains("http"));
            Assert.IsFalse(summary.Contains("douyin"));

            // Disabled telemetry records nothing
            tel.Enabled = false;
            int before = tel.RecordedEventCount;
            tel.Record(TelemetryStage.InputAccepted, 999);
            Assert.AreEqual(before, tel.RecordedEventCount);
        }

        [Test]
        public void PortraitDecoderGeometryKeepsStereoChannelHint()
        {
            var backend = new StagedGeoBackend { AutoCompletePrepare = false };
            using (var session = new PlaybackSession(backend))
            {
                Assert.IsTrue(session.SetSourceAsync(new EmptySecondPageSource(), 2).GetAwaiter().GetResult());
                var item = session.PendingItem;
                Assert.IsFalse(item.SizeKnown);
                Assert.IsTrue(FormatChannelCatalog.ApplyChannelHint(item, FormatChannelId.Stereo3D));
                backend.EmitFullReady(backend.LastRequestId, 720, 1280);
                Assert.IsTrue(session.CommittedItem.SizeKnown && session.CommittedItem.ChannelFormatHinted);
                Assert.AreEqual(VideoProjectionMode.Flat2D, session.CommittedItem.ResolvedProjection);
                Assert.AreEqual(VideoStereoLayout.SideBySide, session.CommittedItem.ResolvedStereo);
            }
        }

        [Test]
        public void DecoderGeometryRevokesOnlyIncompatibleWeakPanoramaHints()
        {
            var backend = new StagedGeoBackend { AutoCompletePrepare = false };
            using (var session = new PlaybackSession(backend))
            {
                Assert.IsTrue(session.SetSourceAsync(new EmptySecondPageSource(), 2).GetAwaiter().GetResult());
                var item = session.PendingItem;
                Assert.IsFalse(item.SizeKnown);
                item.Title = "全景漫游";
                MediaFormatClassifier.Classify(item);
                Assert.IsTrue(FormatChannelCatalog.MatchAndApplyChannelHint(item, FormatChannelId.Vr360));
                Assert.IsTrue(item.ChannelFormatHinted && item.IsPanorama);
                long request = backend.LastRequestId;
                backend.EmitGeometryOnly(request - 1, 720, 1280);
                Assert.IsFalse(item.SizeKnown);
                backend.EmitGeometryOnly(request, 720, 1280, 90);
                Assert.IsTrue(item.SizeKnown && item.ChannelFormatHinted && item.IsPanorama);
                backend.EmitGeometryOnly(request, 720, 1280, 0, 2f);
                Assert.IsTrue(item.ChannelFormatHinted && item.IsPanorama);
                backend.EmitFullReady(request, 720, 1280);
                Assert.IsFalse(session.CommittedItem.ChannelFormatHinted);
                Assert.AreEqual(VideoProjectionMode.Flat2D, session.CommittedItem.ResolvedProjection);
                Assert.AreEqual(VideoStereoLayout.Mono, session.CommittedItem.ResolvedStereo);
                Assert.AreEqual("", session.CommittedItem.FormatBadge);
            }
        }

        [Test]
        public void FormatUpgradeUsesOnlyCurrentPositiveGeometry()
        {
            var backend = new StagedGeoBackend();
            using (var session = new PlaybackSession(backend))
            {
                Assert.IsTrue(session.SetSourceAsync(new EmptySecondPageSource(), 2).GetAwaiter().GetResult());
                backend.AutoCompletePrepare = false;
                Assert.IsTrue(session.Next());
                var item = session.PendingItem;
                item.Title = "全景旅行";
                MediaFormatClassifier.Classify(item);
                long request = backend.LastRequestId;
                backend.EmitGeometryOnly(request - 1, 3840, 1920);
                backend.EmitGeometryOnly(request, 3840, 0);
                Assert.IsFalse(item.SizeKnown);
                Assert.IsFalse(item.IsPanorama);
                backend.EmitFullReady(request, 3840, 1920);
                Assert.IsTrue(item.SizeKnown);
                Assert.IsTrue(session.CommittedItem.IsPanorama);
            }
        }

        [Test]
        public void Q1_BeforeSwitchHandover_AndEventOrder_AndStagedGeometryCommit()
        {
            var backend = new StagedGeoBackend();
            var source = new EmptySecondPageSource();
            using (var session = new PlaybackSession(backend))
            {
                Assert.IsTrue(session.SetSourceAsync(source, 2).GetAwaiter().GetResult());
                Assert.AreEqual("item_1", session.CommittedItem.Id);

                var order = new List<string>();
                int handoverCount = 0;
                int geoCommitCount = 0;

                session.BeforeSwitchHandover += (item, dir) => { handoverCount++; order.Add("handover"); };
                session.SwitchStarted += (item, seq) => order.Add("switch_started");
                session.ClearAmbientRequested += () => order.Add("clear_ambient");
                session.GeometryCommitted += (w, h, r, par) => { geoCommitCount++; order.Add("geometry"); };
                session.FirstFrameReady += (item, seq) => order.Add("first_frame");

                backend.AutoCompletePrepare = false;
                Assert.IsTrue(session.Next());
                Assert.AreEqual(1, handoverCount);
                Assert.AreEqual("handover", order[0]);
                Assert.AreEqual("switch_started", order[1]);
                Assert.AreEqual("clear_ambient", order[2]);

                // Geometry arrives before first frame -> must be STAGED, not prematurely committed!
                long req = backend.LastRequestId;
                backend.EmitGeometryOnly(req, 1920, 1080);
                Assert.AreEqual(0, geoCommitCount, "Geometry must wait for first displayable frame");

                backend.EmitFullReady(req, 1920, 1080);
                Assert.AreEqual(1, geoCommitCount, "Geometry commits atomically with first frame");
                Assert.AreEqual("item_2", session.CommittedItem.Id);

                // At tail with duplicate-only next page -> must NOT fire BeforeSwitchHandover or wrap back to item_1!
                int handoversBeforeTail = handoverCount;
                Assert.IsFalse(session.Next());
                Assert.AreEqual(handoversBeforeTail, handoverCount, "Page-tail wait must not snapshot or handover");
                Assert.AreEqual("item_2", session.CommittedItem.Id, "Duplicate/empty online page must retain current video");
            }
        }

        [Test]
        public void Q1_ManualBlankHide_SwallowsHold_StaysHiddenWhilePaused_AndWakesCleanlyOnNextPress()
        {
            var hud = new HudIdleStateMachine(idleDelaySeconds: 3.2f, fadeDurationSeconds: 0.16f);
            Assert.AreEqual(HudFadeState.Visible, hud.State);

            // Click blank space -> starts immediate fade-out and swallows held trigger
            Assert.IsTrue(hud.RequestManualHide("blank_space_click", triggerCurrentlyHeld: true));
            Assert.AreEqual(HudFadeState.FadingOut, hud.State);
            Assert.IsTrue(hud.IsManuallyHidden);

            // Continuing to hold the same trigger MUST NOT bounce back to wake!
            Assert.IsTrue(hud.EvaluateWakeBeforeRaycast(anyTriggerJustPressed: false, anyTriggerHeld: true));
            Assert.AreEqual(HudFadeState.FadingOut, hud.State);

            // Release trigger, finish 160ms fade -> fully Hidden
            Assert.IsFalse(hud.EvaluateWakeBeforeRaycast(anyTriggerJustPressed: false, anyTriggerHeld: false));
            hud.Tick(0.20f, keepAwake: true, forceWake: false);
            Assert.IsTrue(hud.IsHidden);

            // Even while paused (keepAwake=true, forceWake=false), manual hide MUST stay hidden!
            for (int i = 0; i < 60; i++)
            {
                hud.Tick(0.05f, keepAwake: true, forceWake: false);
                Assert.IsTrue(hud.IsHidden, "Paused state must NOT override user manual blank-click hide");
            }

            // Next fresh press wakes HUD and swallows entire press-to-release cycle
            Assert.IsTrue(hud.EvaluateWakeBeforeRaycast(anyTriggerJustPressed: true, anyTriggerHeld: true));
            Assert.IsFalse(hud.IsManuallyHidden);
            Assert.AreEqual(HudFadeState.FadingIn, hud.State);
            Assert.IsTrue(hud.EvaluateWakeBeforeRaycast(anyTriggerJustPressed: false, anyTriggerHeld: true));
            Assert.IsFalse(hud.EvaluateWakeBeforeRaycast(anyTriggerJustPressed: false, anyTriggerHeld: false));

            // Manual hide again, then forceWake=true (e.g. serious error or modal) MUST wake HUD
            hud.Tick(0.25f, keepAwake: false, forceWake: false);
            Assert.IsTrue(hud.RequestManualHide("blank_space_click", triggerCurrentlyHeld: false));
            hud.Tick(0.25f, keepAwake: true, forceWake: false);
            Assert.IsTrue(hud.IsHidden);
            hud.Tick(0.05f, keepAwake: true, forceWake: true);
            Assert.AreEqual(HudFadeState.FadingIn, hud.State);
        }

        [Test]
        public void Q3_CommitPrefetchedSource_SupportsInitialIndexResume()
        {
            var backend = new FakePlaybackBackend();
            var source = new EmptySecondPageSource();
            using (var session = new PlaybackSession(backend))
            {
                var page = new MediaPageResult { HasMore = true, NextCursor = "p2" };
                page.Items.Add(new MediaItem { Id = "a", Uri = "file:///a.mp4" });
                page.Items.Add(new MediaItem { Id = "b", Uri = "file:///b.mp4" });
                page.Items.Add(new MediaItem { Id = "c", Uri = "file:///c.mp4" });

                Assert.IsTrue(session.CommitPrefetchedSource(source, page, initialIndex: 2));
                Assert.AreEqual(2, session.CurrentIndex);
                Assert.AreEqual("c", session.CommittedItem.Id);
            }
        }
    }
}
