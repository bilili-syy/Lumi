using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using PhotonVR.Core;

namespace PhotonVR.Tests
{
    [TestFixture]
    public sealed class DanmakuTimelineTests
    {
        private sealed class Feed : IDanmakuCapability
        {
            public int Calls;
            public double From, To;
            public CancellationToken Token;
            public TaskCompletionSource<List<DanmakuItem>> Pending;
            public Task<List<DanmakuItem>> LoadDanmakuAsync(string id, double start, double end, CancellationToken token)
            {
                Calls++; From = start; To = end; Token = token;
                Pending = new TaskCompletionSource<List<DanmakuItem>>();
                return Pending.Task;
            }
            public void Send(params DanmakuItem[] rows) { Pending.SetResult(new List<DanmakuItem>(rows)); }
        }

        private static DanmakuItem Row(double at, string text) { return new DanmakuItem { TimeSeconds = at, Text = text }; }

        [Test] public void PrefetchBoundariesAndLastSegment()
        {
            var feed = new Feed();
            using (var t = new DanmakuTimeline(feed,"a",45))
            {
                t.Tick(0,0);
                Assert.AreEqual(32d,feed.To);
                feed.Send(Row(32,"next"),Row(31,"end"),Row(0,"start"),Row(0,"start"),null,Row(-1,"bad"));
                t.Tick(1,1);
                Assert.AreEqual(2,t.Items.Count);
                Assert.AreEqual("start",t.Items[0].Text);
                t.Tick(26,26);
                Assert.AreEqual(1,feed.Calls);
                t.Tick(28,28);
                Assert.AreEqual(32d,feed.From);
                Assert.AreEqual(45d,feed.To);
                feed.Send(Row(32,"next"));
                t.Tick(29,29);
                Assert.AreEqual(2,t.Items.Count);
                t.Tick(32,32);
                Assert.AreEqual(3,t.Items.Count);
                t.Tick(44,44);
                t.Tick(0,45);
                Assert.AreEqual(2,feed.Calls);
                Assert.AreEqual(2,t.Items.Count);
            }
        }

        [Test] public void SeekingCancelsAndDiscardsLatePage()
        {
            var feed = new Feed();
            var t = new DanmakuTimeline(feed,"a",160);
            t.Tick(2,0);
            var stale = feed.Pending;
            var token = feed.Token;
            t.Tick(105,1);
            Assert.IsTrue(token.IsCancellationRequested);
            Assert.AreEqual(96d,feed.From);
            stale.SetResult(new List<DanmakuItem> { Row(2,"stale") });
            feed.Send(Row(104,"current"));
            t.Tick(105,2);
            Assert.AreEqual(1,t.Items.Count);
            Assert.AreEqual("current",t.Items[0].Text);
            t.Tick(10,3);
            t.Dispose();
            Assert.IsTrue(feed.Token.IsCancellationRequested);
            feed.Send(Row(10,"too late"));
            t.Tick(10,4);
            Assert.AreEqual(0,t.Items.Count);
        }

        [Test] public void TimeoutBackoffAndEmptySuccessAreDistinct()
        {
            var feed = new Feed();
            using (var t = new DanmakuTimeline(feed,"a",15))
            {
                t.Tick(1,1);
                Assert.IsTrue(t.Loading);
                t.Tick(2,14);
                Assert.IsTrue(t.Failed);
                Assert.IsTrue(feed.Token.IsCancellationRequested);
                t.Tick(3,23);
                Assert.AreEqual(1,feed.Calls);
                t.Tick(4,30);
                feed.Send();
                t.Tick(5,31);
                Assert.IsFalse(t.Failed);
                Assert.IsFalse(t.Loading);
                Assert.AreEqual(2,feed.Calls);
            }
        }

        [Test] public void PersonalNotesAreBoundedAndIsolated()
        {
            using (var t = new DanmakuTimeline(null,"a",10))
            {
                t.Tick(0,0);
                Assert.IsFalse(t.AddPersonal(" \n ",0));
                for (int i=0;i<=DanmakuTimeline.MaxPersonal;i++) t.AddPersonal("我\n"+i,1);
                Assert.AreEqual(DanmakuTimeline.MaxPersonal,t.Items.Count);
                Assert.AreEqual("我 1",t.Personal[0].Text);
                Assert.IsTrue(t.Items[0].IsPersonal);
                t.RemovePersonal();
                Assert.AreEqual(0,t.Items.Count);
                Assert.AreEqual(new string('a',31)+"🌙",DanmakuTimeline.Clean(new string('a',31)+"🌙x"));
            }
        }
    }
}
