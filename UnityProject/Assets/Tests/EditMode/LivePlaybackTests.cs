using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using PhotonVR.Core;

namespace PhotonVR.Tests
{
    [TestFixture]
    public sealed class LivePlaybackTests
    {
        private sealed class StaticMediaSource : IMediaSource
        {
            private readonly List<MediaItem> _items;

            public string SourceId { get { return "test_live_source"; } }
            public string DisplayName { get { return "Test Live"; } }
            public bool IsDemoSource { get { return false; } }
            public MediaSourceCapabilities Capabilities { get; private set; }

            public StaticMediaSource(List<MediaItem> items)
            {
                _items = items;
                Capabilities = new MediaSourceCapabilities
                {
                    CanSampleTexture = true,
                    CanPreload = false,
                    SupportsSeek = false,
                    SupportsComments = true,
                    SupportsDanmaku = true
                };
            }

            public void ResetPagination() { }

            public Task<MediaPageResult> LoadPageAsync(string cursor, int count, CancellationToken cancellationToken)
            {
                var page = new MediaPageResult
                {
                    HasMore = false,
                    NextCursor = ""
                };
                if (string.IsNullOrEmpty(cursor))
                {
                    page.Items.AddRange(_items);
                }
                return Task.FromResult(page);
            }
        }

        private static MediaItem CreateLiveItem(string id, string uri, bool canPreloadCap = false)
        {
            return new MediaItem
            {
                Id = id,
                Title = "Live " + id,
                Author = "Streamer",
                Uri = uri,
                Width = 1080,
                Height = 1920,
                IsLive = true,
                LiveRoomId = "room_" + id,
                LiveWebRid = "rid_" + id,
                ViewerCount = 12345,
                ActiveQualityKey = "HD1",
                QualityOptions = new List<LiveQualityOption>
                {
                    new LiveQualityOption { Key = "FULL_HD1", Label = "蓝光", Url = "http://127.0.0.1:8080/live/" + id + "/FULL_HD1/index.m3u8" },
                    new LiveQualityOption { Key = "HD1", Label = "超清", Url = uri },
                    new LiveQualityOption { Key = "SD1", Label = "标清", Url = "http://127.0.0.1:8080/live/" + id + "/SD1/index.m3u8" }
                },
                Capabilities = new MediaSourceCapabilities
                {
                    CanSampleTexture = true,
                    CanPreload = canPreloadCap,
                    SupportsSeek = false,
                    SupportsComments = true,
                    SupportsDanmaku = true
                }
            };
        }

        [Test]
        public void MediaItem_LiveDefaults_AreSafeForVodItems()
        {
            var item = new MediaItem();
            Assert.IsFalse(item.IsLive);
            Assert.AreEqual("", item.LiveRoomId);
            Assert.AreEqual("", item.LiveWebRid);
            Assert.AreEqual("", item.CoverUrl);
            Assert.AreEqual("", item.AuthorAvatarUrl);
            Assert.AreEqual(0L, item.ViewerCount);
            Assert.IsFalse(item.NeedsStreamResolve);
            Assert.AreEqual("", item.ActiveQualityKey);
            Assert.IsNotNull(item.QualityOptions);
            Assert.AreEqual(0, item.QualityOptions.Count);
        }

        [Test]
        public void LiveChatBuffer_SanitizesText_FiltersBlank_AndIncrementsVersion()
        {
            var buffer = new LiveChatBuffer();
            Assert.AreEqual(0, buffer.Version);
            Assert.AreEqual(0, buffer.Messages.Count);

            // Null and blank inputs must be dropped without incrementing Version
            Assert.IsFalse(buffer.Push(null, 1.0));
            Assert.IsFalse(buffer.Push(new LiveChatMessage { RoomId = "r1", Author = "Alice", Text = "   \n\r\t  " }, 1.0));
            Assert.AreEqual(0, buffer.Version);
            Assert.AreEqual(0, buffer.Messages.Count);

            // Valid message with control whitespace & >32 chars gets sanitized via DanmakuTimeline.Clean
            string longText = "  你好\n世界\t" + new string('x', 40);
            Assert.IsTrue(buffer.Push(new LiveChatMessage { RoomId = "r1", Author = "张\n三 ", Text = longText, TimestampMs = 0 }, 2.5));
            Assert.AreEqual(1, buffer.Version);
            Assert.AreEqual(1, buffer.Messages.Count);
            Assert.AreEqual("张 三", buffer.Messages[0].Author);
            Assert.AreEqual(DanmakuTimeline.Clean(longText), buffer.Messages[0].Text);
            Assert.AreEqual(2500L, buffer.Messages[0].TimestampMs);

            LiveChatMessage dequeued;
            Assert.IsTrue(buffer.TryDequeueDanmaku(out dequeued));
            Assert.IsNotNull(dequeued);
            Assert.AreEqual(buffer.Messages[0].Text, dequeued.Text);
            Assert.IsFalse(buffer.TryDequeueDanmaku(out dequeued));
        }

        [Test]
        public void LiveChatBuffer_Enforces200RingCap_64DanmakuCap_AndClear()
        {
            var buffer = new LiveChatBuffer();
            int total = 250;
            for (int i = 0; i < total; i++)
            {
                Assert.IsTrue(buffer.Push(new LiveChatMessage
                {
                    RoomId = "r1",
                    Author = "User" + i,
                    Text = "msg_" + i,
                    TimestampMs = 1000 + i
                }, i));
            }

            Assert.AreEqual(total, buffer.Version);
            Assert.AreEqual(LiveChatBuffer.MaxMessages, buffer.Messages.Count);
            Assert.AreEqual("msg_50", buffer.Messages[0].Text, "Oldest messages past 200 must be evicted");
            Assert.AreEqual("msg_249", buffer.Messages[LiveChatBuffer.MaxMessages - 1].Text);

            // Pending danmaku queue must be capped at 64, keeping the most recent 64
            var dequeuedTexts = new List<string>();
            LiveChatMessage next;
            while (buffer.TryDequeueDanmaku(out next))
            {
                dequeuedTexts.Add(next.Text);
            }
            Assert.AreEqual(LiveChatBuffer.MaxPendingDanmaku, dequeuedTexts.Count);
            Assert.AreEqual("msg_" + (total - LiveChatBuffer.MaxPendingDanmaku), dequeuedTexts[0]);
            Assert.AreEqual("msg_" + (total - 1), dequeuedTexts[dequeuedTexts.Count - 1]);

            // Push one more then Clear -> empties both ring and queue, bumps Version
            Assert.IsTrue(buffer.Push(new LiveChatMessage { RoomId = "r1", Author = "A", Text = "after" }, 300));
            int versionBeforeClear = buffer.Version;
            buffer.Clear();
            Assert.AreEqual(0, buffer.Messages.Count);
            Assert.IsFalse(buffer.TryDequeueDanmaku(out next));
            Assert.AreEqual(versionBeforeClear + 1, buffer.Version);
        }

        [Test]
        public void PlaybackSession_LiveCompleted_RaisesStreamEndedInsteadOfSeekZero()
        {
            var backend = new FakePlaybackBackend();
            var session = new PlaybackSession(backend);
            var items = new List<MediaItem>
            {
                CreateLiveItem("live1", "http://127.0.0.1:8080/live/live1/HD1/index.m3u8"),
                CreateLiveItem("live2", "http://127.0.0.1:8080/live/live2/HD1/index.m3u8")
            };
            var source = new StaticMediaSource(items);
            var localFallback = new DemoFeedMediaSource(new List<MediaItem>
            {
                new MediaItem { Id = "vod1", Title = "Local", Uri = "local.mp4" }
            }) { MaxPages = 1 };

            session.SetLocalFallbackSource(localFallback);

            PlaybackErrorInfo reportedError = null;
            session.ErrorOccurred += err => reportedError = err;

            Assert.IsTrue(session.SetSourceAsync(source).GetAwaiter().GetResult());
            Assert.AreEqual(PlaybackState.Playing, session.State);
            Assert.IsTrue(session.CommittedItem.IsLive);

            // Simulate non-zero playback position on backend to verify Seek(0) is NOT called
            backend.Seek(42.0);
            long seqBeforeEnd = session.CurrentRequestSeq;
            backend.EmitCompleted(seqBeforeEnd);

            Assert.AreEqual(PlaybackState.Error, session.State);
            Assert.IsNotNull(reportedError);
            Assert.AreEqual(PlaybackErrorKind.StreamEnded, reportedError.Kind);
            Assert.IsTrue(reportedError.CanRetry);
            Assert.IsTrue(reportedError.CanSkip);
            Assert.IsTrue(reportedError.CanFallbackToLocal);
            Assert.AreEqual(42.0f, (float)backend.CurrentTimeSeconds, 0.01f, "Live EOF must not call Seek(0)");
            Assert.Greater((float)session.CurrentRequestSeq, (float)seqBeforeEnd, "Request seq must be retired on live EOF");

            session.Dispose();
        }

        [Test]
        public void PlaybackSession_LiveItems_SkipPreloadAndIgnoreSeek()
        {
            var backend = new FakePlaybackBackend();
            var session = new PlaybackSession(backend);

            // Even if CanPreload capability is mistakenly set true on a live item, live items must NEVER trigger preload
            var items = new List<MediaItem>
            {
                CreateLiveItem("live1", "http://127.0.0.1:8080/live/live1/HD1/index.m3u8", canPreloadCap: true),
                CreateLiveItem("live2", "http://127.0.0.1:8080/live/live2/HD1/index.m3u8", canPreloadCap: true)
            };
            var source = new StaticMediaSource(items);

            int preloadCount = 0;
            session.PreloadNextRequested += _ => preloadCount++;

            Assert.IsTrue(session.SetSourceAsync(source).GetAwaiter().GetResult());
            Assert.AreEqual(0, preloadCount, "Live items must skip next-item preload");

            // Seek on live item must be ignored
            session.Seek(15.0);
            Assert.AreEqual(0.0f, (float)backend.CurrentTimeSeconds, 0.01f);

            session.Dispose();
        }

        [Test]
        public void PlaybackSession_SwitchCurrentQuality_UpdatesUriAndRepreparesWithoutTearingDownQueue()
        {
            var backend = new FakePlaybackBackend { AutoCompletePrepare = false };
            var session = new PlaybackSession(backend);
            var items = new List<MediaItem>
            {
                CreateLiveItem("live1", "http://127.0.0.1:8080/live/live1/HD1/index.m3u8"),
                CreateLiveItem("live2", "http://127.0.0.1:8080/live/live2/HD1/index.m3u8")
            };
            var source = new StaticMediaSource(items);

            Assert.IsTrue(session.SetSourceAsync(source).GetAwaiter().GetResult());
            backend.EmitFullReady(session.CurrentRequestSeq);
            Assert.AreEqual(PlaybackState.Playing, session.State);
            Assert.AreEqual("HD1", session.CommittedItem.ActiveQualityKey);

            int switchStartedCount = 0;
            session.SwitchStarted += (it, seq) => switchStartedCount++;

            int stopCountBefore = backend.StopAudioCount;
            int prepareCountBefore = backend.PrepareCount;
            long reqBefore = session.CurrentRequestSeq;

            string newUrl = "http://127.0.0.1:8080/live/live1/FULL_HD1/index.m3u8";
            Assert.IsTrue(session.SwitchCurrentQuality("FULL_HD1", newUrl));

            Assert.AreEqual(PlaybackState.Preparing, session.State);
            Assert.AreEqual("FULL_HD1", session.CommittedItem.ActiveQualityKey);
            Assert.AreEqual(newUrl, session.CommittedItem.Uri);
            Assert.AreEqual(2, session.QueueCount, "Queue must remain intact across quality switch");
            Assert.AreEqual(0, session.CurrentIndex, "CurrentIndex must remain intact");
            Assert.AreEqual(0, switchStartedCount, "Quality switch must not tear down session/chat via SwitchStarted");
            Assert.AreEqual(stopCountBefore + 1, backend.StopAudioCount);
            Assert.AreEqual(prepareCountBefore + 1, backend.PrepareCount);
            Assert.AreEqual(reqBefore + 1, session.CurrentRequestSeq);
            Assert.AreEqual(newUrl, backend.LastPreparedItem.Uri);

            // Stale frame from old quality request must be ignored
            backend.EmitFullReady(reqBefore);
            Assert.AreEqual(PlaybackState.Preparing, session.State);

            // New quality first frame completes cleanly
            backend.EmitFullReady(session.CurrentRequestSeq);
            Assert.AreEqual(PlaybackState.Playing, session.State);
            Assert.AreEqual("FULL_HD1", session.CommittedItem.ActiveQualityKey);

            // Invalid inputs must return false without mutating state
            Assert.IsFalse(session.SwitchCurrentQuality("SD1", ""));
            Assert.IsFalse(session.SwitchCurrentQuality("SD1", null));

            // Non-live item must reject SwitchCurrentQuality
            var vodSource = new DemoFeedMediaSource(new List<MediaItem>
            {
                new MediaItem { Id = "v1", Title = "VOD", Uri = "vod.mp4" }
            }) { MaxPages = 1 };
            backend.AutoCompletePrepare = true;
            Assert.IsTrue(session.SetSourceAsync(vodSource).GetAwaiter().GetResult());
            Assert.IsFalse(session.SwitchCurrentQuality("HD1", "http://example.com/other.mp4"));

            session.Dispose();
        }

        [Test]
        public void LiveSearchHelpers_TryExtractLiveWebRid_ParsesDigitsAndDouyinLiveUrls()
        {
            string webRid;

            // Direct 4..22 digit room IDs (with surrounding whitespace)
            Assert.IsTrue(LiveSearchHelpers.TryExtractLiveWebRid("880101", out webRid));
            Assert.AreEqual("880101", webRid);

            Assert.IsTrue(LiveSearchHelpers.TryExtractLiveWebRid("  1234  ", out webRid));
            Assert.AreEqual("1234", webRid);

            Assert.IsTrue(LiveSearchHelpers.TryExtractLiveWebRid("1234567890123456789012", out webRid));
            Assert.AreEqual("1234567890123456789012", webRid);

            // Standard live.douyin.com URLs and share text
            Assert.IsTrue(LiveSearchHelpers.TryExtractLiveWebRid("https://live.douyin.com/80017709309", out webRid));
            Assert.AreEqual("80017709309", webRid);

            Assert.IsTrue(LiveSearchHelpers.TryExtractLiveWebRid("HTTP://LIVE.DOUYIN.COM/987654321?enter_from_merge=web_share", out webRid));
            Assert.AreEqual("987654321", webRid);

            Assert.IsTrue(LiveSearchHelpers.TryExtractLiveWebRid("快来看这个直播 live.douyin.com/456789/ 太精彩了", out webRid));
            Assert.AreEqual("456789", webRid);

            // Invalid inputs must be rejected cleanly
            Assert.IsFalse(LiveSearchHelpers.TryExtractLiveWebRid(null, out webRid));
            Assert.IsFalse(LiveSearchHelpers.TryExtractLiveWebRid("", out webRid));
            Assert.IsFalse(LiveSearchHelpers.TryExtractLiveWebRid("   ", out webRid));
            Assert.IsFalse(LiveSearchHelpers.TryExtractLiveWebRid("123", out webRid)); // <4 digits
            Assert.IsFalse(LiveSearchHelpers.TryExtractLiveWebRid("12345678901234567890123", out webRid)); // >22 digits
            Assert.IsFalse(LiveSearchHelpers.TryExtractLiveWebRid("880101abc", out webRid));
            Assert.IsFalse(LiveSearchHelpers.TryExtractLiveWebRid("吉他弹唱", out webRid));
            Assert.IsFalse(LiveSearchHelpers.TryExtractLiveWebRid("https://live.douyin.com/abc12345", out webRid));
            Assert.IsFalse(LiveSearchHelpers.TryExtractLiveWebRid("https://live.douyin.com/123", out webRid));
            Assert.IsFalse(LiveSearchHelpers.TryExtractLiveWebRid("https://live.douyin.com/12345abc", out webRid));
        }

        [Test]
        public void LiveSearchHelpers_FilterRoomsByKeyword_MatchesCaseInsensitiveAndDeduplicates()
        {
            var rooms = new List<MediaItem>
            {
                new MediaItem
                {
                    Id = "live_1",
                    LiveRoomId = "r100",
                    LiveWebRid = "880101",
                    Title = "XR Lab Demo Live",
                    Author = "SpatialStudio",
                    IsLive = true
                },
                new MediaItem
                {
                    Id = "live_1_dup",
                    LiveRoomId = "r100",
                    LiveWebRid = "880101",
                    Title = "XR Lab Demo Live (Duplicate)",
                    Author = "SpatialStudio",
                    IsLive = true
                },
                new MediaItem
                {
                    Id = "live_2",
                    LiveRoomId = "r200",
                    LiveWebRid = "880202",
                    Title = "手冲咖啡慢直播",
                    Author = "山谷咖啡馆",
                    IsLive = true
                },
                new MediaItem
                {
                    Id = "live_3",
                    LiveRoomId = "r300",
                    LiveWebRid = "880303",
                    Title = "深夜电台",
                    Author = "XR体验官",
                    IsLive = true
                }
            };

            // Case-insensitive title & author match with roomId deduplication
            List<MediaItem> xrMatches = LiveSearchHelpers.FilterRoomsByKeyword(rooms, "  xr ", 0);
            Assert.AreEqual(2, xrMatches.Count);
            Assert.AreEqual("r100", xrMatches[0].LiveRoomId);
            Assert.AreEqual("r300", xrMatches[1].LiveRoomId);

            // MaxCount cap respected
            List<MediaItem> capped = LiveSearchHelpers.FilterRoomsByKeyword(rooms, "xr", 1);
            Assert.AreEqual(1, capped.Count);
            Assert.AreEqual("r100", capped[0].LiveRoomId);

            // Chinese title/author match
            List<MediaItem> coffee = LiveSearchHelpers.FilterRoomsByKeyword(rooms, "咖啡", 0);
            Assert.AreEqual(1, coffee.Count);
            Assert.AreEqual("r200", coffee[0].LiveRoomId);

            // Blank keyword returns empty
            Assert.AreEqual(0, LiveSearchHelpers.FilterRoomsByKeyword(rooms, "   ", 0).Count);
            Assert.AreEqual(0, LiveSearchHelpers.FilterRoomsByKeyword(null, "xr", 0).Count);
        }

        [Test]
        public void PlaybackSession_CommitPrefetchedSource_ForwardsTransitionDirectionToHandoverAndStartsSwitch()
        {
            var backend = new FakePlaybackBackend { AutoCompletePrepare = false };
            var session = new PlaybackSession(backend);
            var items = new List<MediaItem>
            {
                CreateLiveItem("live1", "http://127.0.0.1:8080/live/live1/HD1/index.m3u8"),
                CreateLiveItem("live2", "http://127.0.0.1:8080/live/live2/HD1/index.m3u8")
            };
            var source = new StaticMediaSource(items);
            var page = new MediaPageResult { HasMore = true, NextCursor = "12" };
            page.Items.AddRange(items);

            MediaItem handoverItem = null;
            int handoverDir = -99;
            session.BeforeSwitchHandover += (it, dir) =>
            {
                handoverItem = it;
                handoverDir = dir;
            };

            MediaItem switchItem = null;
            long switchSeq = -1;
            session.SwitchStarted += (it, seq) =>
            {
                switchItem = it;
                switchSeq = seq;
            };

            Assert.IsTrue(session.CommitPrefetchedSource(source, page, initialIndex: 0, autoAdvance: false, transitionDirection: +1));
            Assert.IsNotNull(handoverItem);
            Assert.AreEqual("live1", handoverItem.Id);
            Assert.AreEqual(+1, handoverDir, "CommitPrefetchedSource must forward +1 transitionDirection to BeforeSwitchHandover");
            Assert.IsNotNull(switchItem);
            Assert.AreEqual("live1", switchItem.Id);
            Assert.AreEqual(session.CurrentSwitchSeq, switchSeq);
            Assert.AreEqual(PlaybackState.Preparing, session.State);
            Assert.AreEqual(1, backend.PrepareCount);

            backend.EmitFullReady(session.CurrentRequestSeq);
            Assert.AreEqual(PlaybackState.Playing, session.State);
            Assert.AreEqual("live1", session.CommittedItem.Id);

            // Default optional parameter remains 0 for backward compatibility
            Assert.IsTrue(session.CommitPrefetchedSource(source, page, initialIndex: 1));
            Assert.AreEqual("live2", handoverItem.Id);
            Assert.AreEqual(0, handoverDir);

            // Negative direction forwards -1 cleanly
            Assert.IsTrue(session.CommitPrefetchedSource(source, page, initialIndex: 0, autoAdvance: false, transitionDirection: -1));
            Assert.AreEqual(-1, handoverDir);

            session.Dispose();
        }

        [Test]
        public void VideoTransitionState_ImmediateSwipeDirectionZeroAndReducedMotion_ShowsLoadingCardWithZeroSlide()
        {
            var tr = new VideoTransitionState { ImmediateCardSwipe = true };
            tr.BeginSwitch(requestId: 10, direction: 0, capturedSnapshot: true);

            Assert.AreEqual(VideoTransitionPhase.WaitingForFirstFrame, tr.Phase);
            Assert.AreEqual(1f, tr.OutgoingAlpha, 0.001f);
            Assert.AreEqual(0f, tr.IncomingPlaceholderAlpha, 0.001f);
            Assert.AreEqual(0f, tr.OutgoingOffsetFrac, 0.0001f);
            Assert.AreEqual(0f, tr.IncomingOffsetFrac, 0.0001f);
            Assert.IsFalse(tr.ShouldShowSubtleLoader);

            // Before 85ms: no loading flash on fast switches
            tr.Tick(0.05f);
            Assert.AreEqual(0f, tr.IncomingPlaceholderAlpha, 0.001f);
            Assert.AreEqual(1f, tr.OutgoingAlpha, 0.001f);
            Assert.AreEqual(0f, tr.OutgoingOffsetFrac, 0.0001f);
            Assert.AreEqual(0f, tr.IncomingOffsetFrac, 0.0001f);

            // Mid-fade (0.15s): placeholder rises smoothly and outgoing gently dims with zero slide
            tr.Tick(0.10f);
            Assert.Greater(tr.IncomingPlaceholderAlpha, 0.1f);
            Assert.Less(tr.IncomingPlaceholderAlpha, 0.9f);
            Assert.Less(tr.OutgoingAlpha, 1f);
            Assert.Greater(tr.OutgoingAlpha, 0.25f);
            Assert.AreEqual(0f, tr.OutgoingOffsetFrac, 0.0001f);
            Assert.AreEqual(0f, tr.IncomingOffsetFrac, 0.0001f);

            // Past 0.24s (0.25s): placeholder fully visible, outgoing dimmed to 0.25, swipe progress ready
            tr.Tick(0.10f);
            Assert.AreEqual(1f, tr.IncomingPlaceholderAlpha, 0.001f);
            Assert.AreEqual(0.25f, tr.OutgoingAlpha, 0.01f);
            Assert.Greater(tr.SwipeProgress, 0.85f);
            Assert.AreEqual(0f, tr.OutgoingOffsetFrac, 0.0001f);
            Assert.AreEqual(0f, tr.IncomingOffsetFrac, 0.0001f);
            Assert.IsFalse(tr.ShouldShowSubtleLoader);

            // Past 0.30s (0.31s): inline spinner activates while still zero slide
            tr.Tick(0.06f);
            Assert.IsTrue(tr.ShouldShowSubtleLoader);
            Assert.AreEqual(1f, tr.IncomingPlaceholderAlpha, 0.001f);
            Assert.AreEqual(0f, tr.OutgoingOffsetFrac, 0.0001f);
            Assert.AreEqual(0f, tr.IncomingOffsetFrac, 0.0001f);

            // First frame arrives -> smooth fade out of placeholder with zero slide
            Assert.IsTrue(tr.NotifyTargetFirstFrameReady(10));
            Assert.AreEqual(VideoTransitionPhase.Animating, tr.Phase);
            Assert.AreEqual(1f, tr.IncomingPlaceholderAlpha, 0.001f);
            tr.Tick(0.12f);
            Assert.Greater(tr.IncomingAlpha, 0f);
            Assert.Greater(tr.IncomingPlaceholderAlpha, 0f);
            Assert.Less(tr.IncomingPlaceholderAlpha, 1f);
            Assert.AreEqual(0f, tr.OutgoingOffsetFrac, 0.0001f);
            Assert.AreEqual(0f, tr.IncomingOffsetFrac, 0.0001f);
            tr.Tick(0.20f);
            Assert.AreEqual(VideoTransitionPhase.Idle, tr.Phase);
            Assert.AreEqual(1f, tr.IncomingAlpha, 0.001f);
            Assert.AreEqual(0f, tr.IncomingPlaceholderAlpha, 0.001f);

            // ReducedMotion + ImmediateCardSwipe also shows loading card on slow load with zero slide & 90ms fade
            var rm = new VideoTransitionState { ImmediateCardSwipe = true, ReducedMotion = true };
            rm.BeginSwitch(requestId: 11, direction: +1, capturedSnapshot: true);
            rm.Tick(0.32f);
            Assert.AreEqual(1f, rm.IncomingPlaceholderAlpha, 0.001f);
            Assert.AreEqual(0.25f, rm.OutgoingAlpha, 0.01f);
            Assert.IsTrue(rm.ShouldShowSubtleLoader);
            Assert.AreEqual(0f, rm.OutgoingOffsetFrac, 0.0001f);
            Assert.AreEqual(0f, rm.IncomingOffsetFrac, 0.0001f);
            Assert.IsTrue(rm.NotifyTargetFirstFrameReady(11));
            rm.Tick(0.045f);
            Assert.AreEqual(0f, rm.OutgoingOffsetFrac, 0.0001f);
            Assert.AreEqual(0f, rm.IncomingOffsetFrac, 0.0001f);
            rm.Tick(0.05f);
            Assert.AreEqual(VideoTransitionPhase.Idle, rm.Phase);
        }

        [Test]
        public void VideoTransitionState_ImmediateSwipe_BeginSwitchFromVisibleLoadingCard_PreservesPlaceholderWithoutBlink()
        {
            var tr = new VideoTransitionState { ImmediateCardSwipe = true };
            tr.BeginSwitch(requestId: 1, direction: +1, capturedSnapshot: true);
            tr.Tick(0.35f);
            Assert.AreEqual(1f, tr.IncomingPlaceholderAlpha, 0.001f);
            Assert.IsTrue(tr.ShouldShowSubtleLoader);

            // Rapid switch to next room while still on loading card (no snapshot available)
            tr.BeginSwitch(requestId: 2, direction: +1, capturedSnapshot: false);
            Assert.AreEqual(1f, tr.IncomingPlaceholderAlpha, 0.001f, "Must preserve visible loading card immediately without blinking to 0");

            // Inside 0..85ms window: placeholder stays smoothly visible (zero black blink)
            tr.Tick(0.04f);
            Assert.AreEqual(1f, tr.IncomingPlaceholderAlpha, 0.001f);

            // Mid-fade continuity: switching when placeholder is partially faded (~0.3..0.8) preserves that alpha
            var trMid = new VideoTransitionState { ImmediateCardSwipe = true };
            trMid.BeginSwitch(requestId: 3, direction: +1, capturedSnapshot: true);
            trMid.Tick(0.16f);
            float midAlpha = trMid.IncomingPlaceholderAlpha;
            Assert.Greater(midAlpha, 0.1f);
            Assert.Less(midAlpha, 0.95f);

            trMid.BeginSwitch(requestId: 4, direction: +1, capturedSnapshot: false);
            Assert.AreEqual(midAlpha, trMid.IncomingPlaceholderAlpha, 0.001f);
            trMid.Tick(0.04f);
            Assert.AreEqual(midAlpha, trMid.IncomingPlaceholderAlpha, 0.001f);
            trMid.Tick(0.22f);
            Assert.AreEqual(1f, trMid.IncomingPlaceholderAlpha, 0.001f);

            Assert.IsTrue(trMid.NotifyTargetFirstFrameReady(4));
            trMid.Tick(0.32f);
            Assert.AreEqual(VideoTransitionPhase.Idle, trMid.Phase);
            Assert.AreEqual(1f, trMid.IncomingAlpha, 0.001f);
            Assert.AreEqual(0f, trMid.IncomingPlaceholderAlpha, 0.001f);
        }
    }
}
