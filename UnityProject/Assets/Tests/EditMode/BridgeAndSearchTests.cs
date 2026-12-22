using System;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using PhotonVR.Core;

namespace PhotonVR.Tests
{
    [TestFixture]
    public sealed class BridgeAndSearchTests
    {
        [Test]
        public void LoginFlagOrKindOffersLoginAndQueue()
        {
            var state = new VideoSearchState();
            state.Apply(true, null, 0, 1f);
            Assert.IsTrue(state.LoginRequired);
            Assert.IsTrue(state.ShowSwitchToQueue);
            Assert.AreEqual("请先登录抖音后再搜索", state.Message(1f, null));
            state.Apply(false, "login", 0, 2f);
            Assert.IsTrue(state.LoginRequired);
            Assert.IsTrue(state.ShowSwitchToQueue);
            Assert.IsFalse(state.Risk);
        }

        [Test]
        public void RiskCountsDownOnceAndEnablesSubmitAtZero()
        {
            var state = new VideoSearchState();
            state.Apply(false, "risk", 3, 10f);
            Assert.IsTrue(state.ShowSwitchToQueue);
            Assert.IsFalse(state.CanSubmit(10f));
            Assert.AreEqual(3, state.RemainingSeconds(10.99f));
            Assert.AreEqual(2, state.RemainingSeconds(11f));
            Assert.AreEqual("搜索触发抖音安全验证，请 2 秒后再试",
                state.Message(11f, "搜索触发抖音安全验证，请 3 秒后再试，或切换至「当前队列」"));
            Assert.IsFalse(state.CanSubmit(12.99f));
            Assert.AreEqual(0, state.RemainingSeconds(13f));
            Assert.IsTrue(state.CanSubmit(13f));
            Assert.AreEqual("冷却已结束，可以重新搜索", state.Message(13f, null));
            state.Apply(false, "risk", 0, 15f);
            Assert.IsTrue(state.CanSubmit(15f));
            Assert.AreEqual("搜索触发抖音安全验证，请稍后再试", state.Message(15f, null));
        }

        [Test]
        public void IdentityResetClearsCooldownAndOnlyRiskKindBlocks()
        {
            var state = new VideoSearchState();
            state.Apply(false, "risk", 180, 1f);
            state.Reset();
            Assert.IsTrue(state.CanSubmit(2f));
            Assert.IsFalse(state.ShowSwitchToQueue);
            state.Apply(false, "server", 60, 3f);
            Assert.IsFalse(state.Risk);
            Assert.IsTrue(state.CanSubmit(3f));
            Assert.AreEqual("验证响应失败", state.Message(3f, "验证响应失败"));
        }

        [Test]
        public void TimeoutReturnsFailureAndIgnoresLateCallback()
        {
            Action<string> late = null;
            int canceled = 0, decoded = 0;
            var task = Task.Run(() => BridgeCall.RunAsync<string>(cb => late = cb,
                json => { decoded++; return json; }, (kind, msg) => kind, CancellationToken.None, 30,
                () => canceled++));
            Assert.IsTrue(task.Wait(2000));
            Assert.AreEqual("timeout", task.Result);
            late("ignored");
            Assert.AreEqual(0, decoded);
            Assert.AreEqual(1, canceled);
        }

        [Test]
        public void ExternalCancellationPropagatesEvenIfCleanupThrows()
        {
            using (var source = new CancellationTokenSource())
            {
                bool cleaned = false;
                var task = Task.Run(() => BridgeCall.RunAsync<string>(cb => source.Cancel(),
                    json => json, (kind, msg) => kind, source.Token, 5000,
                    () => { cleaned = true; throw new InvalidOperationException(); }));
                try { task.GetAwaiter().GetResult(); }
                catch (OperationCanceledException) { }
                Assert.IsTrue(task.IsCanceled);
                Assert.IsTrue(cleaned);
            }
        }

        [Test]
        public void InvokeAndDecodeExceptionsReturnDistinctFailures()
        {
            var invoke = BridgeCall.RunAsync<string>(cb => { throw new InvalidOperationException(); },
                json => json, (kind, msg) => kind, CancellationToken.None, 5000);
            Assert.AreEqual("bridge", invoke.Result);
            var parse = BridgeCall.RunAsync<string>(cb => cb("bad"),
                json => { throw new ArgumentException(); }, (kind, msg) => kind, CancellationToken.None, 5000);
            Assert.AreEqual("parse", parse.Result);
        }
    }
}
