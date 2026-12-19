using System.Collections.Generic;
using System.Threading;
using NUnit.Framework;
using PhotonVR.Core;

namespace PhotonVR.Tests
{
    [TestFixture]
    public sealed class DiscoveryTests
    {
        [Test]
        public void HistoryAndSuggestionsAreBoundedAndDeduplicated()
        {
            var terms = new List<string>();
            for (int n=0;n<16;n++) DiscoveryCatalog.Remember(terms,"topic"+n);
            DiscoveryCatalog.Remember(terms," TOPIC5 ");
            Assert.AreEqual(12,terms.Count);
            Assert.AreEqual("TOPIC5",terms[0]);
            var items = new[]{new MediaItem{Author="海",Title="海边"},new MediaItem{Author="海风",Title="sun"}};
            var result = DiscoveryCatalog.Suggest("海",terms,new[]{"海边","海边"},items);
            Assert.AreEqual(3,result.Count);
            Assert.AreEqual("海边",result[0]);
            Assert.AreEqual(1,DiscoveryCatalog.Filter(items,"海",true).Count);
            Assert.AreEqual(2,DiscoveryCatalog.Filter(items,"海").Count);
            Assert.AreEqual(1,DiscoveryCatalog.Filter(items,"SUN").Count);
            Assert.AreEqual("云🌙…",DiscoveryCatalog.Short("云🌙水面",3));
        }

        [Test]
        public void CardsStayWithinTwoRowBudget()
        {
            float portrait=DiscoveryCatalog.TopHeight(.56f,1.78f);
            float landscape=DiscoveryCatalog.TopHeight(1.78f,.56f);
            Assert.Greater(portrait,landscape);
            Assert.LessOrEqual(portrait,.335f);
            Assert.LessOrEqual(.215f,landscape);
        }

        [Test]
        public void PlaylistAdvancesWithoutWrappingAndResetsOnChannelChange()
        {
            var backend=new CountingPlaybackBackend();
            var session=new PlaybackSession(backend);
            var source=new ControlledAsyncSource("posts");
            var page=source.LoadPageAsync("",2,CancellationToken.None).Result;
            page.HasMore=false;
            Assert.IsTrue(session.CommitPrefetchedSource(source,page,0,true));
            long req=session.CurrentRequestSeq;
            backend.Complete(req);
            Assert.AreEqual(1,session.CurrentIndex);
            backend.Complete(req);
            backend.Complete(session.CurrentRequestSeq);
            Assert.AreEqual(1,session.CurrentIndex);
            Assert.AreEqual(2,backend.PrepareCalls);
            Assert.IsTrue(session.CommitPrefetchedSource(source,page));
            Assert.IsFalse(session.AutoAdvance);
            backend.Complete(session.CurrentRequestSeq);
            Assert.AreEqual(0,session.CurrentIndex);
            session.Dispose();
        }

        [Test]
        public void BrowseNextPageDoesNotMoveThePlayhead()
        {
            var source=new ControlledAsyncSource("results");
            var session=new PlaybackSession(new CountingPlaybackBackend());
            var page=new MediaPageResult{HasMore=true,NextCursor="more"};
            page.Items.Add(new MediaItem{Id="playing",Uri="file:///playing.mp4"});
            Assert.IsTrue(session.CommitPrefetchedSource(source,page));
            Assert.IsTrue(session.LoadNextPageAsync().Result);
            Assert.AreEqual(3,session.QueueCount);
            Assert.AreEqual("playing",session.CommittedItem.Id);
            Assert.IsFalse(session.IsWaitingForNextPage);
            session.Dispose();
        }

        [Test]
        public void SeekCancelsPendingPageTailAdvance()
        {
            var source=new ControlledAsyncSource("results");
            var gate=new System.Threading.Tasks.TaskCompletionSource<MediaPageResult>();
            source.OnLoadPage=(c,n,ct)=>gate.Task;
            var backend=new CountingPlaybackBackend();
            var session=new PlaybackSession(backend);
            var page=new MediaPageResult{HasMore=true,NextCursor="c1"};
            page.Items.Add(new MediaItem{Id="only",Uri="file:///only.mp4"});
            Assert.IsTrue(session.CommitPrefetchedSource(source,page,0,true));
            Assert.IsFalse(session.Next());
            Assert.IsTrue(session.IsWaitingForNextPage);
            session.Seek(1.5);
            Assert.IsFalse(session.IsWaitingForNextPage);
            var next=new MediaPageResult{HasMore=false,NextCursor=""};
            next.Items.Add(new MediaItem{Id="second",Uri="file:///second.mp4"});
            gate.SetResult(next);
            Assert.AreEqual(2,session.QueueCount);
            Assert.AreEqual(0,session.CurrentIndex);
            session.Dispose();
        }
    }
}
