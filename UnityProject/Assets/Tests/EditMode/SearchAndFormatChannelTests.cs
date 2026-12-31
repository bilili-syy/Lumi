using System;
using System.Collections.Generic;
using NUnit.Framework;
using PhotonVR.Core;

namespace PhotonVR.Tests
{
    [TestFixture]
    public sealed class SearchAndFormatChannelTests
    {
        private static MediaItem ClassifiedClip(string title, params string[] tags)
        {
            var item = new MediaItem { Title = title, Hashtags = tags };
            MediaFormatClassifier.Classify(item);
            return item;
        }

        [Test]
        public void MediaItemDefaultsForLikeCreateTimeAndChannelHint()
        {
            var item = new MediaItem();
            Assert.AreEqual(0L, item.LikeCount);
            Assert.AreEqual(0L, item.CreateTimeUtcSeconds);
            Assert.IsFalse(item.ChannelFormatHinted);

            item.LikeCount = 123456L;
            item.CreateTimeUtcSeconds = 1700000000L;
            item.ChannelFormatHinted = true;
            Assert.AreEqual(123456L, item.LikeCount);
            Assert.AreEqual(1700000000L, item.CreateTimeUtcSeconds);
            Assert.IsTrue(item.ChannelFormatHinted);
        }

        [Test]
        public void RelativeTimeHandlesBoundariesAndClockSkew()
        {
            // 2026-06-15T12:00:00Z
            long now = (long)(new DateTime(2026, 6, 15, 12, 0, 0, DateTimeKind.Utc)
                - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;

            Assert.AreEqual("", UiFormat.RelativeTime(0L, now));
            Assert.AreEqual("", UiFormat.RelativeTime(-100L, now));
            Assert.AreEqual("", UiFormat.RelativeTime(long.MaxValue, now));

            // Clock skew (createTime > now or equal)
            Assert.AreEqual("刚刚", UiFormat.RelativeTime(now + 1L, now));
            Assert.AreEqual("刚刚", UiFormat.RelativeTime(now + 3600L, now));
            Assert.AreEqual("刚刚", UiFormat.RelativeTime(now, now));

            // Seconds -> Minutes boundary
            Assert.AreEqual("刚刚", UiFormat.RelativeTime(now - 59L, now));
            Assert.AreEqual("1分钟前", UiFormat.RelativeTime(now - 60L, now));
            Assert.AreEqual("59分钟前", UiFormat.RelativeTime(now - 3599L, now));

            // Minutes -> Hours boundary
            Assert.AreEqual("1小时前", UiFormat.RelativeTime(now - 3600L, now));
            Assert.AreEqual("23小时前", UiFormat.RelativeTime(now - 86399L, now));

            // Hours -> Days boundary
            Assert.AreEqual("1天前", UiFormat.RelativeTime(now - 86400L, now));
            Assert.AreEqual("29天前", UiFormat.RelativeTime(now - (30L * 86400L - 1L), now));

            // Days -> Months boundary
            Assert.AreEqual("1月前", UiFormat.RelativeTime(now - (30L * 86400L), now));
            Assert.AreEqual("11月前", UiFormat.RelativeTime(now - (330L * 86400L), now));
            Assert.AreEqual("12月前", UiFormat.RelativeTime(now - (365L * 86400L - 1L), now));

            // >= 365 days -> YYYY-MM
            Assert.AreEqual("2025-06", UiFormat.RelativeTime(now - (365L * 86400L), now));
            long oldTs = (long)(new DateTime(2023, 2, 5, 0, 0, 0, DateTimeKind.Utc)
                - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
            Assert.AreEqual("2023-02", UiFormat.RelativeTime(oldTs, now));
        }

        [Test]
        public void SearchFiltersCycleLabelsAndFilteredState()
        {
            Assert.AreEqual(0, (int)SearchSortType.Default);
            Assert.AreEqual(1, (int)SearchSortType.MostLiked);
            Assert.AreEqual(2, (int)SearchSortType.Latest);

            Assert.AreEqual(0, (int)SearchPublishTime.Any);
            Assert.AreEqual(1, (int)SearchPublishTime.Day);
            Assert.AreEqual(7, (int)SearchPublishTime.Week);
            Assert.AreEqual(182, (int)SearchPublishTime.HalfYear);

            Assert.AreEqual(SearchSortType.MostLiked, SearchFilters.NextSort(SearchSortType.Default));
            Assert.AreEqual(SearchSortType.Latest, SearchFilters.NextSort(SearchSortType.MostLiked));
            Assert.AreEqual(SearchSortType.Default, SearchFilters.NextSort(SearchSortType.Latest));
            Assert.AreEqual(SearchSortType.Default, SearchFilters.NextSort((SearchSortType)99));

            Assert.AreEqual(SearchPublishTime.Day, SearchFilters.NextPublishTime(SearchPublishTime.Any));
            Assert.AreEqual(SearchPublishTime.Week, SearchFilters.NextPublishTime(SearchPublishTime.Day));
            Assert.AreEqual(SearchPublishTime.HalfYear, SearchFilters.NextPublishTime(SearchPublishTime.Week));
            Assert.AreEqual(SearchPublishTime.Any, SearchFilters.NextPublishTime(SearchPublishTime.HalfYear));
            Assert.AreEqual(SearchPublishTime.Any, SearchFilters.NextPublishTime((SearchPublishTime)99));

            Assert.AreEqual("综合排序", SearchFilters.SortLabel(SearchSortType.Default));
            Assert.AreEqual("最多点赞", SearchFilters.SortLabel(SearchSortType.MostLiked));
            Assert.AreEqual("最新发布", SearchFilters.SortLabel(SearchSortType.Latest));

            Assert.AreEqual("全部时间", SearchFilters.PublishTimeLabel(SearchPublishTime.Any));
            Assert.AreEqual("一天内", SearchFilters.PublishTimeLabel(SearchPublishTime.Day));
            Assert.AreEqual("一周内", SearchFilters.PublishTimeLabel(SearchPublishTime.Week));
            Assert.AreEqual("半年内", SearchFilters.PublishTimeLabel(SearchPublishTime.HalfYear));

            Assert.IsFalse(SearchFilters.IsFiltered(SearchSortType.Default, SearchPublishTime.Any));
            Assert.IsTrue(SearchFilters.IsFiltered(SearchSortType.MostLiked, SearchPublishTime.Any));
            Assert.IsTrue(SearchFilters.IsFiltered(SearchSortType.Default, SearchPublishTime.Week));
            Assert.IsTrue(SearchFilters.IsFiltered(SearchSortType.Latest, SearchPublishTime.Day));
        }

        [Test]
        public void SearchPaginationHelperCapsExtraFetchesAtTwo()
        {
            Assert.AreEqual(8, SearchPaginationHelper.PageSize);
            Assert.AreEqual(2, SearchPaginationHelper.MaxExtraFetches);

            Assert.IsTrue(SearchPaginationHelper.ShouldAutoFetchMore(0, true, 0));
            Assert.IsTrue(SearchPaginationHelper.ShouldAutoFetchMore(7, true, 0));
            Assert.IsTrue(SearchPaginationHelper.ShouldAutoFetchMore(7, true, 1));

            // Hit cap of 2 extra fetches
            Assert.IsFalse(SearchPaginationHelper.ShouldAutoFetchMore(7, true, 2));
            Assert.IsFalse(SearchPaginationHelper.ShouldAutoFetchMore(0, true, 3));

            // Enough visible items already
            Assert.IsFalse(SearchPaginationHelper.ShouldAutoFetchMore(8, true, 0));
            Assert.IsFalse(SearchPaginationHelper.ShouldAutoFetchMore(12, true, 0));

            // No more pages available
            Assert.IsFalse(SearchPaginationHelper.ShouldAutoFetchMore(3, false, 0));
        }

        [Test]
        public void FormatChannelSpecsHaveExpectedKeysLabelsKeywordsAndHints()
        {
            FormatChannelSpec[] specs = FormatChannelCatalog.GetAllSpecs();
            Assert.AreEqual(4, specs.Length);

            var s180 = FormatChannelCatalog.GetSpec(FormatChannelId.Vr180);
            Assert.AreEqual("format:180", s180.Key);
            Assert.AreEqual("180° 全景", s180.Label);
            Assert.GreaterOrEqual(s180.Keywords.Length, 2);
            Assert.LessOrEqual(s180.Keywords.Length, 3);
            Assert.AreEqual(VideoProjectionMode.Equirect180, s180.HintProjection);
            Assert.AreEqual(VideoStereoLayout.Mono, s180.HintStereo);
            Assert.IsTrue(s180.HasFormatHint);

            var s360 = FormatChannelCatalog.GetSpec(FormatChannelId.Vr360);
            Assert.AreEqual("format:360", s360.Key);
            Assert.AreEqual("360° 全景", s360.Label);
            Assert.GreaterOrEqual(s360.Keywords.Length, 2);
            Assert.LessOrEqual(s360.Keywords.Length, 3);
            Assert.AreEqual(VideoProjectionMode.Equirect360, s360.HintProjection);
            Assert.AreEqual(VideoStereoLayout.Mono, s360.HintStereo);
            Assert.IsTrue(s360.HasFormatHint);

            var s3d = FormatChannelCatalog.GetSpec(FormatChannelId.Stereo3D);
            Assert.AreEqual("format:3d", s3d.Key);
            Assert.AreEqual("3D 立体", s3d.Label);
            Assert.GreaterOrEqual(s3d.Keywords.Length, 2);
            Assert.LessOrEqual(s3d.Keywords.Length, 3);
            Assert.AreEqual(VideoProjectionMode.Flat2D, s3d.HintProjection);
            Assert.AreEqual(VideoStereoLayout.SideBySide, s3d.HintStereo);
            Assert.IsTrue(s3d.HasFormatHint);

            var s2d = FormatChannelCatalog.GetSpec(FormatChannelId.Flat2DLandscape);
            Assert.AreEqual("format:2d", s2d.Key);
            Assert.AreEqual("2D 横屏", s2d.Label);
            Assert.GreaterOrEqual(s2d.Keywords.Length, 2);
            Assert.LessOrEqual(s2d.Keywords.Length, 3);
            Assert.AreEqual(VideoProjectionMode.Flat2D, s2d.HintProjection);
            Assert.AreEqual(VideoStereoLayout.Mono, s2d.HintStereo);
            Assert.IsFalse(s2d.HasFormatHint);

            FormatChannelId parsed;
            Assert.IsTrue(FormatChannelCatalog.TryParseKey("format:180", out parsed));
            Assert.AreEqual(FormatChannelId.Vr180, parsed);
            Assert.IsTrue(FormatChannelCatalog.TryParseKey("format:360", out parsed));
            Assert.AreEqual(FormatChannelId.Vr360, parsed);
            Assert.IsTrue(FormatChannelCatalog.TryParseKey("format:3d", out parsed));
            Assert.AreEqual(FormatChannelId.Stereo3D, parsed);
            Assert.IsTrue(FormatChannelCatalog.TryParseKey("format:2d", out parsed));
            Assert.AreEqual(FormatChannelId.Flat2DLandscape, parsed);
            Assert.IsFalse(FormatChannelCatalog.TryParseKey("discover", out parsed));
            Assert.IsFalse(FormatChannelCatalog.IsFormatChannelKey(""));
            Assert.IsTrue(FormatChannelCatalog.IsFormatChannelKey("format:3d"));
        }

        [Test]
        public void MatchesChannelVr180Vr360AndStereo3D()
        {
            var vr180 = ClassifiedClip("冰岛VR180旅行");
            Assert.IsTrue(FormatChannelCatalog.MatchesChannel(vr180, FormatChannelId.Vr180));
            Assert.IsFalse(FormatChannelCatalog.MatchesChannel(vr180, FormatChannelId.Vr360));
            Assert.IsFalse(FormatChannelCatalog.MatchesChannel(vr180, FormatChannelId.Stereo3D));

            var vr360 = ClassifiedClip("360度全景航拍");
            Assert.IsFalse(FormatChannelCatalog.MatchesChannel(vr360, FormatChannelId.Vr180));
            Assert.IsTrue(FormatChannelCatalog.MatchesChannel(vr360, FormatChannelId.Vr360));

            // Medium AnyPanorama matches Vr360 (excluding 180)
            var panoHint = ClassifiedClip("全景漫游古城");
            Assert.AreEqual(FormatConfidence.Medium, panoHint.FormatConfidence);
            Assert.IsFalse(FormatChannelCatalog.MatchesChannel(panoHint, FormatChannelId.Vr180));
            Assert.IsTrue(FormatChannelCatalog.MatchesChannel(panoHint, FormatChannelId.Vr360));

            // MP4 box 180/360 matches even without classifier confidence
            var mp4Vr180 = new MediaItem
            {
                DetectedFormat = new VideoProjectionInfo { Projection = VideoProjectionMode.Equirect180, HasMp4Metadata = true },
                FormatSource = FormatSource.Mp4Box
            };
            Assert.IsTrue(FormatChannelCatalog.MatchesChannel(mp4Vr180, FormatChannelId.Vr180));
            Assert.IsFalse(FormatChannelCatalog.MatchesChannel(mp4Vr180, FormatChannelId.Vr360));

            // Stereo3D matches SBS, TB, and IsSpatialVideo
            var sbs = ClassifiedClip("震撼左右3D风景");
            var tb = ClassifiedClip("演示", "TB");
            var spatial = new MediaItem { IsSpatialVideo = true };
            MediaFormatClassifier.Classify(spatial);
            Assert.IsTrue(FormatChannelCatalog.MatchesChannel(sbs, FormatChannelId.Stereo3D));
            Assert.IsTrue(FormatChannelCatalog.MatchesChannel(tb, FormatChannelId.Stereo3D));
            Assert.IsTrue(FormatChannelCatalog.MatchesChannel(spatial, FormatChannelId.Stereo3D));
            Assert.IsFalse(FormatChannelCatalog.MatchesChannel(spatial, FormatChannelId.Vr360));

            // Live items and nulls never match
            var live = new MediaItem { IsLive = true, IsSpatialVideo = true, Width = 1920, Height = 1080, SizeKnown = true };
            Assert.IsFalse(FormatChannelCatalog.MatchesChannel(live, FormatChannelId.Stereo3D));
            Assert.IsFalse(FormatChannelCatalog.MatchesChannel(live, FormatChannelId.Flat2DLandscape));
            Assert.IsFalse(FormatChannelCatalog.MatchesChannel(null, FormatChannelId.Vr180));
        }

        [Test]
        public void MatchesChannelFlat2DLandscapeRequiresKnownLandscapeNonVrNonStereo()
        {
            var landscape169 = new MediaItem { Width = 1920, Height = 1080, SizeKnown = true };
            Assert.IsTrue(FormatChannelCatalog.MatchesChannel(landscape169, FormatChannelId.Flat2DLandscape));

            // Exact threshold 1.15 passes; just below fails
            var atThreshold = new MediaItem { Width = 1150, Height = 1000, SizeKnown = true };
            var belowThreshold = new MediaItem { Width = 1149, Height = 1000, SizeKnown = true };
            Assert.IsTrue(FormatChannelCatalog.MatchesChannel(atThreshold, FormatChannelId.Flat2DLandscape));
            Assert.IsFalse(FormatChannelCatalog.MatchesChannel(belowThreshold, FormatChannelId.Flat2DLandscape));

            // Portrait and square rejected
            var portrait = new MediaItem { Width = 1080, Height = 1920, SizeKnown = true };
            var square = new MediaItem { Width = 1080, Height = 1080, SizeKnown = true };
            Assert.IsFalse(FormatChannelCatalog.MatchesChannel(portrait, FormatChannelId.Flat2DLandscape));
            Assert.IsFalse(FormatChannelCatalog.MatchesChannel(square, FormatChannelId.Flat2DLandscape));

            // Unknown size or non-positive dimensions rejected
            var unknownSize = new MediaItem { Width = 1920, Height = 1080, SizeKnown = false };
            var zeroHeight = new MediaItem { Width = 1920, Height = 0, SizeKnown = true };
            var zeroWidth = new MediaItem { Width = 0, Height = 1080, SizeKnown = true };
            Assert.IsFalse(FormatChannelCatalog.MatchesChannel(unknownSize, FormatChannelId.Flat2DLandscape));
            Assert.IsFalse(FormatChannelCatalog.MatchesChannel(zeroHeight, FormatChannelId.Flat2DLandscape));
            Assert.IsFalse(FormatChannelCatalog.MatchesChannel(zeroWidth, FormatChannelId.Flat2DLandscape));

            // Panorama and Stereo3D excluded from Flat2DLandscape even if wide
            var wideVr360 = ClassifiedClip("360度全景航拍");
            wideVr360.Width = 3840;
            wideVr360.Height = 1920;
            wideVr360.SizeKnown = true;
            Assert.IsFalse(FormatChannelCatalog.MatchesChannel(wideVr360, FormatChannelId.Flat2DLandscape));

            var wideSbs = ClassifiedClip("左右3D电影");
            wideSbs.Width = 3840;
            wideSbs.Height = 1080;
            wideSbs.SizeKnown = true;
            Assert.IsFalse(FormatChannelCatalog.MatchesChannel(wideSbs, FormatChannelId.Flat2DLandscape));
        }

        [Test]
        public void PanoramaChannelPreservesFlatFallbackAndRejectsPortraitEvenWithTitleHints()
        {
            foreach (var channel in new[] { FormatChannelId.Vr180, FormatChannelId.Vr360 })
            {
                var flat = ClassifiedClip("普通横屏旅行记录");
                flat.SizeKnown = true;
                flat.Width = 1920;
                flat.Height = 1080;
                Assert.IsFalse(FormatChannelCatalog.MatchAndApplyChannelHint(flat, channel));
                Assert.IsFalse(flat.ChannelFormatHinted || flat.IsPanorama);

                var portrait = ClassifiedClip("全景漫游");
                portrait.SizeKnown = true;
                portrait.Width = 1080;
                portrait.Height = 1920;
                Assert.IsTrue(FormatChannelCatalog.IsPortraitIncompatibleWithPanorama(portrait));
                Assert.IsFalse(FormatChannelCatalog.ApplyChannelHint(portrait, channel));
                Assert.IsFalse(FormatChannelCatalog.MatchAndApplyChannelHint(portrait, channel));
                Assert.IsFalse(portrait.ChannelFormatHinted || portrait.IsPanorama);

                var tagged = ClassifiedClip(channel == FormatChannelId.Vr180 ? "VR180" : "VR360");
                tagged.SizeKnown = true;
                tagged.Width = 720;
                tagged.Height = 1280;
                Assert.IsFalse(FormatChannelCatalog.MatchAndApplyChannelHint(tagged, channel));
                Assert.IsFalse(tagged.IsPanorama);
                tagged.ApplyFormatOverride(new VideoProjectionInfo { Projection = VideoProjectionMode.Equirect180 });
                FormatChannelCatalog.MatchAndApplyChannelHint(tagged, channel);
                Assert.IsTrue(tagged.IsPanorama);
            }
        }

        [Test]
        public void PanoramaUsesRotatedFullFrameAndProtectsExplicitMetadata()
        {
            var item = new MediaItem { SizeKnown = true, Width = 1080, Height = 1920 };
            foreach (int rotation in new[] { 90, 270, -90 })
            {
                item.RotationDegrees = rotation;
                Assert.IsFalse(FormatChannelCatalog.IsPortraitIncompatibleWithPanorama(item));
            }
            item.PixelAspectRatio = 2f;
            Assert.IsTrue(FormatChannelCatalog.IsPortraitIncompatibleWithPanorama(item));
            item.RotationDegrees = 0;
            item.DetectedFormat.Stereo = VideoStereoLayout.SideBySide;
            Assert.IsFalse(FormatChannelCatalog.IsPortraitIncompatibleWithPanorama(item));
            item.PixelAspectRatio = .01f;
            item.DetectedFormat.Stereo = VideoStereoLayout.TopBottom;
            Assert.IsTrue(FormatChannelCatalog.IsPortraitIncompatibleWithPanorama(item));
            item.DetectedFormat.Projection = VideoProjectionMode.Equirect360;
            item.ChannelFormatHinted = true;
            item.DetectedFormat.HasMp4Metadata = true;
            Assert.IsFalse(FormatChannelCatalog.IsPortraitIncompatibleWithPanorama(item));
            Assert.IsTrue(FormatChannelCatalog.MatchesChannel(item, FormatChannelId.Vr360));
            Assert.IsFalse(MediaFormatClassifier.UpgradeWithGeometry(item));
            item.DetectedFormat.HasMp4Metadata = false;
            item.FormatSource = FormatSource.Mp4Box;
            Assert.IsFalse(FormatChannelCatalog.IsPortraitIncompatibleWithPanorama(item));
            Assert.IsFalse(MediaFormatClassifier.UpgradeWithGeometry(item));
            item.ApplyFormatOverride(new VideoProjectionInfo { Projection = VideoProjectionMode.Equirect180 });
            Assert.IsFalse(FormatChannelCatalog.IsPortraitIncompatibleWithPanorama(item));
            Assert.IsFalse(MediaFormatClassifier.UpgradeWithGeometry(item));
            Assert.AreEqual(VideoProjectionMode.Equirect180, item.ResolvedProjection);
        }

        [Test]
        public void PanoramaHintsAllowSquareAndUnknownGeometryWhenMatched()
        {
            var item = ClassifiedClip("全景漫游");
            item.Width = 94;
            item.Height = 100;
            Assert.IsFalse(FormatChannelCatalog.IsPortraitIncompatibleWithPanorama(item));
            item.SizeKnown = true;
            Assert.IsTrue(FormatChannelCatalog.IsPortraitIncompatibleWithPanorama(item));
            item.Width = 95;
            Assert.IsFalse(FormatChannelCatalog.IsPortraitIncompatibleWithPanorama(item));
            item.Width = 100;
            Assert.IsTrue(FormatChannelCatalog.MatchAndApplyChannelHint(item, FormatChannelId.Vr360));
            Assert.IsTrue(item.ChannelFormatHinted && item.IsPanorama);
        }

        [Test]
        public void ApplyChannelHintAppliesTentativelyAndNeverOverwritesManualHighOrMp4Box()
        {
            // Ordinary unclassified clip gets hinted for 180/360/3D, NOT for 2D
            var plain180 = new MediaItem { Title = "旅行记录" };
            Assert.IsTrue(FormatChannelCatalog.ApplyChannelHint(plain180, FormatChannelId.Vr180));
            Assert.IsTrue(plain180.ChannelFormatHinted);
            Assert.AreEqual(VideoProjectionMode.Equirect180, plain180.ResolvedProjection);
            Assert.AreEqual(VideoStereoLayout.Mono, plain180.ResolvedStereo);

            var plain360 = ClassifiedClip("全景漫游");
            Assert.AreEqual(FormatConfidence.Medium, plain360.FormatConfidence);
            Assert.IsTrue(FormatChannelCatalog.ApplyChannelHint(plain360, FormatChannelId.Vr360));
            Assert.IsTrue(plain360.ChannelFormatHinted);
            Assert.AreEqual(VideoProjectionMode.Equirect360, plain360.ResolvedProjection);

            var plain3d = new MediaItem { Title = "立体演示" };
            Assert.IsTrue(FormatChannelCatalog.ApplyChannelHint(plain3d, FormatChannelId.Stereo3D));
            Assert.IsTrue(plain3d.ChannelFormatHinted);
            Assert.AreEqual(VideoProjectionMode.Flat2D, plain3d.ResolvedProjection);
            Assert.AreEqual(VideoStereoLayout.SideBySide, plain3d.ResolvedStereo);

            var plain2d = new MediaItem { Title = "普通横屏" };
            Assert.IsFalse(FormatChannelCatalog.ApplyChannelHint(plain2d, FormatChannelId.Flat2DLandscape));
            Assert.IsFalse(plain2d.ChannelFormatHinted);

            // Manual override ("不是此格式") is never overwritten
            plain180.ApplyFormatOverride(new VideoProjectionInfo
            {
                Projection = VideoProjectionMode.Flat2D,
                Stereo = VideoStereoLayout.Mono
            });
            plain180.ChannelFormatHinted = false;
            Assert.IsFalse(FormatChannelCatalog.ApplyChannelHint(plain180, FormatChannelId.Vr360));
            Assert.AreEqual(VideoProjectionMode.Flat2D, plain180.ResolvedProjection);
            Assert.IsFalse(plain180.ChannelFormatHinted);

            // High confidence clip is never overwritten
            var highClip = ClassifiedClip("冰岛VR180旅行");
            Assert.AreEqual(FormatConfidence.High, highClip.FormatConfidence);
            Assert.IsFalse(FormatChannelCatalog.ApplyChannelHint(highClip, FormatChannelId.Vr360));
            Assert.AreEqual(VideoProjectionMode.Equirect180, highClip.ResolvedProjection);
            Assert.IsFalse(highClip.ChannelFormatHinted);

            // Mp4Box source or HasMp4Metadata is never overwritten
            var mp4SourceClip = new MediaItem
            {
                DetectedFormat = new VideoProjectionInfo { Projection = VideoProjectionMode.Equirect360, Stereo = VideoStereoLayout.TopBottom },
                FormatSource = FormatSource.Mp4Box
            };
            Assert.IsFalse(FormatChannelCatalog.ApplyChannelHint(mp4SourceClip, FormatChannelId.Vr180));
            Assert.AreEqual(VideoProjectionMode.Equirect360, mp4SourceClip.ResolvedProjection);
            Assert.AreEqual(VideoStereoLayout.TopBottom, mp4SourceClip.ResolvedStereo);
            Assert.IsFalse(mp4SourceClip.ChannelFormatHinted);

            var mp4MetaClip = new MediaItem
            {
                DetectedFormat = new VideoProjectionInfo { Projection = VideoProjectionMode.Flat2D, Stereo = VideoStereoLayout.Mono, HasMp4Metadata = true }
            };
            Assert.IsFalse(FormatChannelCatalog.ApplyChannelHint(mp4MetaClip, FormatChannelId.Stereo3D));
            Assert.AreEqual(VideoStereoLayout.Mono, mp4MetaClip.ResolvedStereo);
            Assert.IsFalse(mp4MetaClip.ChannelFormatHinted);
        }

        [Test]
        public void FormatChannelCacheHandlesTtlCloningAndIdentityEpochIsolation()
        {
            double now = 1000.0;
            var cache = new FormatChannelCache(600.0, () => now);
            var itemA = new MediaItem { Id = "a", Title = "VR180 A" };
            var itemB = new MediaItem { Id = "b", Title = "VR180 B" };
            var sourceList = new List<MediaItem> { itemA, itemB };

            cache.Put(1L, FormatChannelId.Vr180, sourceList, "cursor_1", true, 1);

            // Mutating caller list after Put must not mutate cache
            sourceList.Clear();

            FormatChannelCacheEntry hit;
            Assert.IsTrue(cache.TryGet(1L, FormatChannelId.Vr180, out hit));
            Assert.IsNotNull(hit);
            Assert.AreEqual(2, hit.Items.Count);
            Assert.AreEqual("a", hit.Items[0].Id);
            Assert.AreEqual("cursor_1", hit.NextCursor);
            Assert.IsTrue(hit.HasMore);
            Assert.AreEqual(1, hit.KeywordIndex);

            // Mutating returned list must not mutate cache
            hit.Items.Clear();
            FormatChannelCacheEntry hit2;
            Assert.IsTrue(cache.TryGet(1L, FormatChannelId.Vr180, out hit2));
            Assert.AreEqual(2, hit2.Items.Count);

            // Identity epoch isolation
            FormatChannelCacheEntry missEpoch;
            Assert.IsFalse(cache.TryGet(2L, FormatChannelId.Vr180, out missEpoch));
            Assert.IsTrue(missEpoch == null);

            cache.Put(2L, FormatChannelId.Vr180, new List<MediaItem> { itemB }, "cursor_2", false, 2);
            cache.Put(1L, FormatChannelId.Vr360, new List<MediaItem> { itemA }, "cursor_360", true, 0);
            Assert.AreEqual(3, cache.Count);

            // Invalidate only epoch 1; epoch 2 must survive
            cache.InvalidateForIdentity(1L);
            Assert.AreEqual(1, cache.Count);
            Assert.IsFalse(cache.TryGet(1L, FormatChannelId.Vr180, out hit));
            Assert.IsFalse(cache.TryGet(1L, FormatChannelId.Vr360, out hit));
            Assert.IsTrue(cache.TryGet(2L, FormatChannelId.Vr180, out hit));
            Assert.AreEqual("cursor_2", hit.NextCursor);
            Assert.IsFalse(hit.HasMore);
            Assert.AreEqual(2, hit.KeywordIndex);

            // Still valid just before TTL (599.9s)
            now = 1599.9;
            Assert.IsTrue(cache.TryGet(2L, FormatChannelId.Vr180, out hit));

            // Expired at exact TTL (600.0s)
            now = 1600.0;
            Assert.IsFalse(cache.TryGet(2L, FormatChannelId.Vr180, out hit));
            Assert.AreEqual(0, cache.Count);

            // Clear removes all entries
            cache.Put(3L, FormatChannelId.Stereo3D, new List<MediaItem> { itemA }, "c3", true, 0);
            Assert.AreEqual(1, cache.Count);
            cache.Clear();
            Assert.AreEqual(0, cache.Count);
            Assert.IsFalse(cache.TryGet(3L, FormatChannelId.Stereo3D, out hit));
        }
    }
}
