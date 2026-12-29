using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using PhotonVR.Core;
using PhotonVR.Playback;
using PhotonVR.UI;
using UnityEngine;

namespace PhotonVR.Tests.XR
{
    public sealed class PlayerInteractionTests
    {
        private const BindingFlags Instance = BindingFlags.NonPublic | BindingFlags.Instance;
        private const BindingFlags Static = BindingFlags.NonPublic | BindingFlags.Static;
        private GameObject _root;

        [SetUp] public void SetUp() => _root = new GameObject("PlayerInteractionTests");
        [TearDown] public void TearDown() => Object.DestroyImmediate(_root);

        [Test]
        public void ScrollAccumulatesAndClamps_DragOverridesPendingMotion()
        {
            var drawer = _root.AddComponent<SpatialCommentDrawer>();
            var type = typeof(SpatialCommentDrawer);
            ((List<CommentEntry>)type.GetField("_comments", Instance).GetValue(drawer)).Add(new CommentEntry());
            type.GetField("_maxScrollPx", Instance).SetValue(drawer, 300f);
            var target = type.GetField("_targetScrollPx", Instance);
            drawer.Scroll(1);
            Assert.AreEqual(180f, target.GetValue(drawer));
            drawer.Scroll(1);
            Assert.AreEqual(300f, target.GetValue(drawer));
            Assert.Zero(drawer.ScrollOffsetPx);
            var damp = type.GetMethod("DampScroll", Static);
            float Tick(float current, float goal, float dt) => (float)damp.Invoke(null, new object[] { current, goal, 300f, dt });
            float first = Tick(0, 500, .02f);
            Assert.That(first, Is.GreaterThan(0f).And.LessThan(300f));
            Assert.AreEqual(Tick(0, 300, .04f), Tick(first, 300, .02f), .001f);
            Assert.AreEqual(300f, Tick(first, 500, 1f));
            Assert.Zero(Tick(first, -1f, 1f));
            drawer.ScrollPixels(35);
            Assert.AreEqual(35f, drawer.ScrollOffsetPx);
            Assert.AreEqual(35f, target.GetValue(drawer));
            drawer.ScrollPixels(-100);
            Assert.Zero(drawer.ScrollOffsetPx);
            Assert.AreEqual(0f, target.GetValue(drawer));
        }

        [Test]
        public void StickUsesEntirePreferredVectorOrOtherHandOutsideDeadzone()
        {
            var merge = typeof(MinimalPlayerController).GetMethod("MergeSticks", Static);
            Vector2 Pick(Vector2 right, Vector2 left, bool preferLeft) =>
                (Vector2)merge.Invoke(null, new object[] { right, left, preferLeft });
            Assert.AreEqual(Vector2.left, Pick(Vector2.up, Vector2.left, true));
            Assert.AreEqual(Vector2.up, Pick(Vector2.up, Vector2.left, false));
            Assert.AreEqual(Vector2.left, Pick(Vector2.up * .1f, Vector2.left, false));
            Assert.AreEqual(Vector2.up, Pick(Vector2.up, Vector2.left * .1f, true));
            Assert.AreEqual(Vector2.zero, Pick(Vector2.zero, Vector2.up * .1f, true));
        }

        [TestCase(.62f, 0f, 1f, 0)]
        [TestCase(.75f, .5f, 1f, 0)]
        [TestCase(-.8f, .65f, 1f, 0)]
        [TestCase(-.8f, .3f, .99f, 0)]
        [TestCase(-.8f, .3f, 1f, -5)]
        [TestCase(.9f, -.3f, 1f, 5)]
        public void SeekRequiresDominantHorizontalAxisAndElapsedCooldown(float x, float y, float now, int expected)
        {
            var step = typeof(MinimalPlayerController).GetMethod("StickSeekStep", Static);
            Assert.AreEqual(expected, step.Invoke(null, new object[] { new Vector2(x, y), now, 1f }));
        }

        [Test]
        public void OnlineCooldownKeepsSectionAndScopeWithoutFilteringQueue()
        {
            var panel = _root.AddComponent<PlayerQueuePanel>();
            var type = typeof(PlayerQueuePanel);
            type.GetProperty("View").SetValue(panel, "search");
            type.GetField("section", Instance).SetValue(panel, "search");
            var search = (VideoSearchState)type.GetField("_videoSearch", Instance).GetValue(panel);
            search.Apply(false, "risk", 30, Time.unscaledTime);
            type.GetMethod("Submit", Instance).Invoke(panel, new object[] { "海边" });
            Assert.AreEqual(SearchScope.OnlineVideo, type.GetField("searchScope", Instance).GetValue(panel));
            Assert.AreEqual("search", type.GetField("section", Instance).GetValue(panel));
            Assert.AreEqual("海边", type.GetField("term", Instance).GetValue(panel));
            Assert.AreEqual("搜索过快，请稍后再试", type.GetField("feedback", Instance).GetValue(panel));
        }

        [Test]
        public void PlaybackSpeedClampsAndLiveDoesNotOverwriteVodPreference()
        {
            var backend = _root.AddComponent<UnityVideoPlayerBackend>();
            var type = typeof(UnityVideoPlayerBackend);
            var item = type.GetField("_activeItem", Instance);
            float Speed() => (float)type.GetProperty("PlaybackSpeed", Instance).GetValue(backend);
            Assert.AreEqual(1f, Speed());
            backend.SetPlaybackSpeed(.1f);
            Assert.AreEqual(.75f, Speed());
            backend.SetPlaybackSpeed(4f);
            Assert.AreEqual(2f, Speed());
            backend.SetPlaybackSpeed(1.25f);
            item.SetValue(backend, new MediaItem { IsLive = true });
            backend.SetPlaybackSpeed(1.5f);
            Assert.AreEqual(1f, Speed());
            item.SetValue(backend, new MediaItem());
            Assert.AreEqual(1.25f, Speed());
        }
    }
}
