using System.Collections.Generic;
using NUnit.Framework;
using PhotonVR.Core;

namespace PhotonVR.Tests
{
    [TestFixture]
    public class FormatClassifierTests
    {
        private static MediaItem Clip(string title, params string[] tags)
        {
            var item = new MediaItem { Title = title, Hashtags = tags };
            MediaFormatClassifier.Classify(item);
            return item;
        }

        [Test]
        public void ChineseAndTagAngles()
        {
            foreach (string title in new[] { "风景VR180旅行", "180VR演唱会", "180度全景", "全景180°" })
            {
                var clip = Clip(title);
                Assert.AreEqual(FormatConfidence.High, clip.FormatConfidence);
                Assert.AreEqual(VideoProjectionMode.Equirect180, clip.ResolvedProjection);
                Assert.AreEqual(VideoStereoLayout.Mono, clip.ResolvedStereo);
            }
            foreach (string tag in new[] { "旅行vr360风景", "360VR", "360°全景", "360度全景", "全景360" })
            {
                var clip = Clip("旅行", tag);
                Assert.AreEqual(FormatSource.Hashtag, clip.FormatSource);
                Assert.AreEqual(VideoProjectionMode.Equirect360, clip.ResolvedProjection);
            }
        }

        [Test]
        public void ExplicitStereoCombinesWithIndependentAngle()
        {
            foreach (string token in new[] { "SBS", "hsbs", "FSBS", "左右3D", "3D左右", "左右立体" })
            {
                var clip = Clip("中文" + token + "电影", "VR180");
                Assert.AreEqual(VideoStereoLayout.SideBySide, clip.ResolvedStereo);
                Assert.AreEqual("VR180 SBS", clip.FormatBadge);
            }
            foreach (string token in new[] { "TB", "ou", "htb", "FTB", "上下3D", "3D上下", "上下立体" })
            {
                var clip = Clip("VR360演出", token);
                Assert.AreEqual(VideoStereoLayout.TopBottom, clip.ResolvedStereo);
                Assert.AreEqual(VideoProjectionMode.Equirect360, clip.ResolvedProjection);
            }
        }

        [Test]
        public void OrdinaryTextDoesNotActivateFormatOrIntent()
        {
            foreach (string title in new[] { "身高180体重180斤", "360行", "360天", "360手机", "360P", "3D打印", "3D建模", "3D动画", "2D动画", "ABOUT", "YOUTUBE", "absbsx", "2TB", "SSD1TB", "VR1800", "1180VR" })
            {
                Assert.AreEqual(FormatConfidence.None, Clip(title).FormatConfidence, title);
                Assert.AreEqual(SearchIntent.None, SearchIntentParser.Parse(title), title);
            }
        }

        [Test]
        public void MediumIsOnlyASuggestion()
        {
            var item = Clip("全景漫游");
            Assert.AreEqual(FormatConfidence.Medium, item.FormatConfidence);
            Assert.AreEqual(VideoProjectionMode.Flat2D, item.ResolvedProjection);
            item = new MediaItem { IsSpatialVideo = true };
            MediaFormatClassifier.Classify(item);
            Assert.AreEqual(FormatConfidence.Medium, item.FormatConfidence);
            Assert.AreEqual(VideoStereoLayout.Mono, item.ResolvedStereo);
            Assert.IsFalse(item.IsPanorama);
            Assert.IsTrue(item.FormatBadge.Length > 0);
        }

        [Test]
        public void OnlyKnownGeometryCanSupportPanoramaAndNeverInfersStereo()
        {
            foreach (int w in new[] { 3840, 7680 })
            {
                var item = Clip("全景旅行");
                item.Width = w;
                item.Height = 1920;
                Assert.IsFalse(MediaFormatClassifier.UpgradeWithGeometry(item));
                item.SizeKnown = true;
                Assert.IsTrue(MediaFormatClassifier.UpgradeWithGeometry(item));
                Assert.AreEqual(FormatSource.Geometry, item.FormatSource);
                Assert.AreEqual(VideoProjectionMode.Equirect360, item.ResolvedProjection);
                Assert.AreEqual(VideoStereoLayout.Mono, item.ResolvedStereo);
                item.Width = 1080;
                Assert.IsFalse(MediaFormatClassifier.UpgradeWithGeometry(item));
                Assert.IsTrue(item.IsPanorama);
                var ordinary = new MediaItem { Width = w, Height = 1920, SizeKnown = true };
                MediaFormatClassifier.Classify(ordinary);
                Assert.IsFalse(ordinary.IsPanorama);
            }
        }

        [Test]
        public void RealStereoBoxWinsOverConflictingTitleAndGeometry()
        {
            byte[] box = { 0, 0, 0, 13, 115, 116, 51, 100, 0, 0, 0, 0, 1 }; // st3d, top-bottom
            var item = new MediaItem { Title = "全景SBS", Width = 3840, Height = 1920, SizeKnown = true };
            using (var stream = new System.IO.MemoryStream(box))
                item.DetectedFormat = VideoProjectionDetector.Detect("sample.mp4", stream);
            Assert.IsTrue(item.DetectedFormat.HasMp4Metadata);
            MediaFormatClassifier.Classify(item);
            Assert.IsFalse(MediaFormatClassifier.UpgradeWithGeometry(item));
            Assert.AreEqual(VideoStereoLayout.TopBottom, item.ResolvedStereo);
            Assert.IsFalse(item.IsPanorama);
        }

        [Test]
        public void ProtectMp4ManualAndHighThenRestoreDetection()
        {
            var clip = Clip("全景");
            clip.SizeKnown = true;
            clip.Width = 3840;
            clip.ApplyFormatOverride(new VideoProjectionInfo { Projection = VideoProjectionMode.Curved2D, SwapEyes = true });
            Assert.IsFalse(MediaFormatClassifier.UpgradeWithGeometry(clip));
            Assert.AreEqual(VideoProjectionMode.Curved2D, clip.ResolvedProjection);
            clip.ResetProjection();
            Assert.AreEqual(FormatSource.Title, clip.FormatSource);
            Assert.IsTrue(MediaFormatClassifier.UpgradeWithGeometry(clip));
            var box = Clip("全景");
            box.SizeKnown = true;
            box.Width = 3840;
            box.FormatSource = FormatSource.Mp4Box;
            Assert.IsFalse(MediaFormatClassifier.UpgradeWithGeometry(box));
            var high = Clip("VR180");
            high.SizeKnown = true;
            high.Width = 3840;
            Assert.IsFalse(MediaFormatClassifier.UpgradeWithGeometry(high));
            Assert.AreEqual(VideoProjectionMode.Equirect180, high.ResolvedProjection);
        }

        [Test]
        public void QueryIntentAndStableRanking()
        {
            Assert.AreEqual(SearchIntent.VR180, SearchIntentParser.Parse("风景VR180"));
            Assert.AreEqual(SearchIntent.VR360, SearchIntentParser.Parse("360度全景"));
            Assert.AreEqual(SearchIntent.Stereo3D, SearchIntentParser.Parse("左右3D"));
            Assert.AreEqual(SearchIntent.AnyPanorama, SearchIntentParser.Parse("全景"));
            var a = Clip("普通甲"); var b = Clip("全景"); var c = Clip("VR360");
            var d = Clip("普通乙"); var e = Clip("VR180"); var f = Clip("全景乙");
            var page = new List<MediaItem> { a, b, c, d, e, f };
            Assert.AreEqual(0, SearchIntentParser.Prioritize(page, SearchIntent.None));
            Assert.AreEqual(a, page[0]);
            Assert.AreEqual(4, SearchIntentParser.Prioritize(page, SearchIntent.AnyPanorama));
            var expected = new[] { c, e, b, f, a, d };
            Assert.AreEqual(expected.Length, page.Count);
            for (int i = 0; i < expected.Length; i++) Assert.AreEqual(expected[i], page[i]);
        }

        [Test]
        public void OverridesRoundTripKeepLruOrderAndRemove()
        {
            var store = new FormatOverrideStore(2);
            string id = "影\"片\\甲";
            store.Set(id, VideoProjectionMode.Equirect180, VideoStereoLayout.SideBySide, true);
            store.Set("b", VideoProjectionMode.Flat2D, VideoStereoLayout.Mono, false);
            VideoProjectionInfo result;
            Assert.IsTrue(store.TryGet(id, out result));
            var copy = new FormatOverrideStore(2);
            copy.LoadJson(store.ToJson());
            copy.Set("c", VideoProjectionMode.Flat2D, VideoStereoLayout.Mono, false);
            Assert.IsFalse(copy.TryGet("b", out result));
            Assert.IsTrue(copy.TryGet(id, out result));
            Assert.AreEqual(VideoProjectionMode.Equirect180, result.Projection);
            Assert.AreEqual(VideoStereoLayout.SideBySide, result.Stereo);
            Assert.IsTrue(result.SwapEyes);
            Assert.IsTrue(copy.Remove(id));
            Assert.IsFalse(copy.TryGet(id, out result));
            copy.LoadJson("broken");
            Assert.AreEqual(0, copy.Count);
        }

        [Test]
        public void OverridesBoundedAndExcludeUrls()
        {
            var store = new FormatOverrideStore();
            for (int i=0; i<301; i++) store.Set(i.ToString(), VideoProjectionMode.Auto, VideoStereoLayout.Mono, false);
            store.Set("https://private", VideoProjectionMode.Auto, VideoStereoLayout.Mono, false);
            Assert.AreEqual(300, store.Count);
            VideoProjectionInfo result;
            Assert.IsFalse(store.TryGet("0", out result));
            Assert.IsTrue(store.TryGet("1", out result));
        }

        [Test]
        public void FormatJsonEscapesLegacyFieldsAndRejectsPartialLoads()
        {
            var store = new FormatOverrideStore();
            string id = "行\n\r\t\b\f\0\\\"/🌙";
            store.Set(id, VideoProjectionMode.Curved2D, VideoStereoLayout.TopBottom, true);
            string json = store.ToJson();
            store.LoadJson(json);
            VideoProjectionInfo info;
            Assert.IsTrue(store.TryGet(id, out info));
            Assert.IsTrue(info.SwapEyes);
            Assert.AreEqual(VideoStereoLayout.TopBottom, info.Stereo);
            store.LoadJson("[{\"Stereo\":1,\"Id\":\"\\u4e2d\\/A\",\"SwapEyes\":false,\"Projection\":0}]");
            Assert.IsTrue(store.TryGet("中/A", out info));
            foreach (string malformed in new[] { "null", "{}", "[1]", "[{]", json + "x", json.TrimEnd(']') + ",{}]",
                json.Replace("true", "1"), json.Replace("\\u0000", "\\x"), json.Substring(0, json.Length - 1) })
            {
                store.LoadJson(json);
                store.LoadJson(malformed);
                Assert.AreEqual(0, store.Count);
            }
        }

        [Test]
        public void KeyboardReopenResetsVisibilityAndGrace()
        {
            var edit = new SearchEditState();
            edit.Begin(1);
            Assert.IsFalse(edit.AcceptDismissal(1.1f));
            edit.MarkVisible();
            Assert.IsTrue(edit.AcceptDismissal(1.2f));
            edit.Begin(2);
            Assert.IsFalse(edit.AcceptDismissal(2.01f));
            Assert.IsTrue(edit.AcceptDismissal(2.75f));
            Assert.IsFalse(SearchEditState.FilterWhileTyping(SearchScope.OnlineVideo));
            Assert.IsFalse(SearchEditState.FilterWhileTyping(SearchScope.LiveRoom));
            Assert.IsTrue(SearchEditState.FilterWhileTyping(SearchScope.CurrentQueue));
        }
    }
}
