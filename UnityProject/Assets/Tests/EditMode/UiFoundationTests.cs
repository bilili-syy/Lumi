using System;
using System.Reflection;
using NUnit.Framework;
using PhotonVR.Core;

namespace PhotonVR.Tests
{
    [TestFixture]
    public sealed class UiFormatTests
    {
        [Test]
        public void CountClampsNegativesAndRoundsAtWanAndYi()
        {
            Assert.AreEqual("0", UiFormat.Count(-1));
            Assert.AreEqual("0", UiFormat.Count(0));
            Assert.AreEqual("9999", UiFormat.Count(9999));
            Assert.AreEqual("1.0万", UiFormat.Count(10000));
            Assert.AreEqual("1.3万", UiFormat.Count(12500));
            Assert.AreEqual("1.0亿", UiFormat.Count(100000000));
            Assert.AreEqual("1.5亿", UiFormat.Count(150000000));
        }

        [Test]
        public void DurationUsesHoursOnlyWhenNeeded()
        {
            Assert.AreEqual("00:00", UiFormat.Duration(0));
            Assert.AreEqual("00:00", UiFormat.Duration(double.NaN));
            Assert.AreEqual("01:05", UiFormat.Duration(65));
            Assert.AreEqual("59:59", UiFormat.Duration(3599.99));
            Assert.AreEqual("1:01:01", UiFormat.Duration(3661));
        }

        [Test]
        public void LiveViewersOmitsMissingCounts()
        {
            Assert.AreEqual("直播", UiFormat.LiveViewers(-1));
            Assert.AreEqual("直播", UiFormat.LiveViewers(0));
            Assert.AreEqual("直播 · 3.2万人", UiFormat.LiveViewers(32000));
        }

        [Test]
        public void SharedChineseStringsUseFullWidthPunctuationAndSingleSeparators()
        {
            int checkedCount = 0;
            foreach (FieldInfo field in typeof(UiStrings).GetFields(BindingFlags.Static | BindingFlags.Public))
            {
                if (!field.IsLiteral || field.FieldType != typeof(string)) continue;
                string text = (string)field.GetRawConstantValue();
                Assert.IsFalse(text.Contains("  ·") || text.Contains("·  "));
                foreach (char c in text)
                {
                    if (c < '\u4e00' || c > '\u9fff') continue;
                    Assert.IsFalse(text.Contains(":") || text.Contains("(") || text.Contains(")"));
                    checkedCount++;
                    break;
                }
            }
            Assert.Greater(checkedCount, 0);
            Assert.AreEqual(" · ", UiStrings.Sep);
            Assert.AreEqual("重新发送（60 秒）", UiStrings.Resend(60));
            Assert.AreEqual("重新发送", UiStrings.Resend(0));
        }
    }

    [TestFixture]
    public sealed class FeedbackQueueTests
    {
        [Test]
        public void InfoIgnoresBlankAndExpiresOnDeadline()
        {
            var queue = new FeedbackQueue();
            queue.Enqueue("  ", FeedbackPriority.Error, 3f, 0f);
            Assert.IsTrue(queue.Tick(0f) == null);
            queue.Enqueue("提示", FeedbackPriority.Info, 2f, 1f);
            Assert.AreEqual("提示", queue.Tick(1f).Message);
            Assert.AreEqual(FeedbackPriority.Info, queue.Tick(2.99f).Priority);
            Assert.IsTrue(queue.Tick(3f) == null);
        }

        [Test]
        public void CurrentDuplicateExtendsWithoutDowngradingOrReplaying()
        {
            var queue = new FeedbackQueue();
            queue.Enqueue("完成", FeedbackPriority.Success, 2f, 0f);
            queue.Enqueue("完成", FeedbackPriority.Info, 2f, 1f);
            Assert.AreEqual(FeedbackPriority.Success, queue.Tick(2.5f).Priority);
            Assert.IsTrue(queue.Tick(3f) == null);
        }

        [Test]
        public void ErrorImmediatelyPreemptsInfo()
        {
            var queue = new FeedbackQueue();
            queue.Enqueue("提示", FeedbackPriority.Info, 5f, 0f);
            queue.Enqueue("出错", FeedbackPriority.Error, 3f, .25f);
            Assert.AreEqual("出错", queue.Tick(.25f).Message);
            Assert.IsTrue(queue.Tick(3.25f) == null);
        }

        [Test]
        public void SuccessWaitsForMinimumVisibleTime()
        {
            var queue = new FeedbackQueue();
            queue.Enqueue("提示", FeedbackPriority.Info, 4f, 0f);
            queue.Enqueue("完成", FeedbackPriority.Success, .1f, 1f);
            Assert.AreEqual("提示", queue.Tick(1.59f).Message);
            Assert.AreEqual("完成", queue.Tick(1.6f).Message);
            Assert.AreEqual("完成", queue.Tick(3f).Message);
            Assert.IsTrue(queue.Tick(3.2f) == null);
        }

        [Test]
        public void PendingDuplicatesPromoteAndRetainLongestDuration()
        {
            var queue = new FeedbackQueue();
            queue.Enqueue("错误", FeedbackPriority.Error, 2f, 0f);
            queue.Enqueue("甲", FeedbackPriority.Info, 2f, 0f);
            queue.Enqueue("乙", FeedbackPriority.Info, 4f, 0f);
            queue.Enqueue("乙", FeedbackPriority.Success, 2f, 1f);
            queue.Enqueue("乙", FeedbackPriority.Info, 2f, 1f);
            Assert.AreEqual("乙", queue.Tick(2f).Message);
            Assert.AreEqual(FeedbackPriority.Success, queue.Tick(5f).Priority);
            Assert.AreEqual("甲", queue.Tick(6f).Message);
            Assert.IsTrue(queue.Tick(8f) == null);
        }

        [Test]
        public void BoundedQueueKeepsHighPriorityAndFifoPeers()
        {
            var queue = new FeedbackQueue();
            queue.Enqueue("错误", FeedbackPriority.Error, 2f, 0f);
            for (int i = 0; i < 10; i++) queue.Enqueue(i.ToString(), FeedbackPriority.Info, 2f, 0f);
            queue.Enqueue("完成", FeedbackPriority.Success, 2f, 1f);
            Assert.AreEqual("完成", queue.Tick(2f).Message);
            for (int i = 0; i < 5; i++) Assert.AreEqual(i.ToString(), queue.Tick(4f + i * 2f).Message);
            Assert.IsTrue(queue.Tick(14f) == null);
        }

        [Test]
        public void ClearRemovesCurrentAndPending()
        {
            var queue = new FeedbackQueue();
            queue.Enqueue("甲", FeedbackPriority.Success, 4f, 0f);
            queue.Enqueue("乙", FeedbackPriority.Info, 2f, 0f);
            queue.Clear();
            Assert.IsTrue(queue.Tick(1f) == null);
            Assert.IsTrue(queue.Tick(5f) == null);
        }
    }

    [TestFixture]
    public sealed class PlaybackFeedbackTests
    {
        [Test]
        public void BannerSelectsAtMostTwoPermittedActions()
        {
            var error = new PlaybackErrorInfo(PlaybackErrorKind.NetworkError, "", true, true, true);
            Assert.AreEqual(PlaybackFeedbackAction.Retry, PlaybackFeedback.ActionAt(error, false, 0));
            Assert.AreEqual(PlaybackFeedbackAction.FallbackLocal, PlaybackFeedback.ActionAt(error, false, 1));
            Assert.AreEqual(PlaybackFeedbackAction.None, PlaybackFeedback.ActionAt(error, false, 2));
            error.CanFallbackToLocal = false;
            Assert.AreEqual(PlaybackFeedbackAction.Skip, PlaybackFeedback.ActionAt(error, false, 1));
            error.CanRetry = false;
            Assert.AreEqual(PlaybackFeedbackAction.Skip, PlaybackFeedback.ActionAt(error, false, 0));
            Assert.AreEqual(PlaybackFeedbackAction.None, PlaybackFeedback.ActionAt(error, false, 1));
            Assert.AreEqual(PlaybackFeedbackAction.None, PlaybackFeedback.ActionAt(null, false, 0));
            Assert.AreEqual(PlaybackFeedbackAction.Retry, PlaybackFeedback.ActionAt(null, true, 0));
            Assert.AreEqual(PlaybackFeedbackAction.FallbackLocal, PlaybackFeedback.ActionAt(null, true, 1));
        }

        [Test]
        public void PageExceptionNeverExposesRawMessage()
        {
            const string raw = "simulated raw socket exception";
            var source = new ControlledAsyncSource("broken");
            source.OnLoadPage = (cursor, count, ct) => { throw new InvalidOperationException(raw); };
            var session = new PlaybackSession(new FakePlaybackBackend());
            Assert.IsFalse(session.SetSourceAsync(source).GetAwaiter().GetResult());
            Assert.IsNotNull(session.LastError);
            Assert.AreEqual("视频列表加载失败，请重试", session.LastError.Message);
            Assert.IsFalse(session.LastError.Message.Contains(raw));
            Assert.IsTrue(session.LastError.CanRetry);
            Assert.IsFalse(session.LastError.CanSkip);
        }
    }
}
