using NUnit.Framework;
using PhotonVR.Core;

namespace PhotonVR.Tests
{
    [TestFixture]
    public sealed class UiStackTests
    {
        [Test]
        public void BackClosesInReverseOrderAndEmptyBackIsSafe()
        {
            var stack = new UiStack();
            string closed = "";
            stack.Push(new UiPanelEntry("a", null, false, true, () => closed += "a"));
            stack.Push(new UiPanelEntry("b", null, false, true, () => closed += "b"));
            Assert.AreEqual(2, stack.Count);
            Assert.IsTrue(stack.Back());
            Assert.AreEqual("b", closed);
            Assert.AreEqual("a", stack.Top.Id);
            Assert.IsTrue(stack.Back());
            Assert.AreEqual("ba", closed);
            Assert.IsFalse(stack.Back());
            Assert.IsTrue(stack.Top == null);
        }

        [Test]
        public void InternalBackConsumesOnePressBeforeClose()
        {
            var stack = new UiStack();
            int closes = 0, backs = 0;
            stack.Push(new UiPanelEntry("display", "tools", false, true, () => closes++, () => ++backs == 1));
            Assert.IsTrue(stack.Back());
            Assert.IsTrue(stack.Contains("display"));
            Assert.AreEqual(0, closes);
            Assert.IsTrue(stack.Back());
            Assert.AreEqual(1, closes);
            Assert.AreEqual(0, stack.Count);
        }

        [Test]
        public void ExclusiveReplacementAndReentrantCloseNotifyOnce()
        {
            var stack = new UiStack();
            int closes = 0, changes = 0;
            stack.Changed += () => changes++;
            var old = new UiPanelEntry("comments", "modal", false, true,
                () => { closes++; stack.Remove("comments"); });
            stack.Push(old);
            stack.Push(old);
            stack.Push(new UiPanelEntry("login", "modal", true, false, () => stack.Remove("login")));
            Assert.AreEqual(1, closes);
            Assert.AreEqual(1, stack.Count);
            Assert.AreEqual(2, changes);
            Assert.IsFalse(stack.Contains("comments"));
            Assert.IsTrue(stack.AnyPausesPlayback);
            stack.Clear();
            stack.Clear();
            Assert.AreEqual(3, changes);
            Assert.IsFalse(stack.AnyPausesPlayback);
        }

        [Test]
        public void ExternalRemoveRestoresTopAndOutsidePolicyWithoutClosingAgain()
        {
            var stack = new UiStack();
            int closes = 0;
            stack.Push(new UiPanelEntry("more", "tools", false, true, () => closes++));
            stack.Push(new UiPanelEntry("login", "modal", true, false, () => closes++));
            Assert.IsTrue(stack.AnyPausesPlayback);
            Assert.IsFalse(stack.Top.DismissOnOutsideClick);
            Assert.IsTrue(stack.Remove("login"));
            Assert.IsFalse(stack.Remove("login"));
            Assert.AreEqual("more", stack.Top.Id);
            Assert.IsTrue(stack.Top.DismissOnOutsideClick);
            Assert.IsFalse(stack.AnyPausesPlayback);
            Assert.AreEqual(0, closes);
        }

        [Test]
        public void BackCallbackThatReplacesPanelKeepsNewTop()
        {
            var stack = new UiStack();
            int closes = 0;
            var more = new UiPanelEntry("more", "tools", false, true, () => closes++);
            stack.Push(new UiPanelEntry("advanced", "tools", false, true, () => closes++,
                () => { stack.Push(more); return false; }));
            stack.Back();
            Assert.AreEqual(more, stack.Top);
            Assert.AreEqual(1, closes);
        }

        [Test]
        public void LoginProtectionCoversDigitsRequestsCooldownAndCompanionUntilTerminal()
        {
            var snap = new PhoneLoginSnapshot { Step = PhoneLoginStep.PhoneEntry };
            Assert.IsFalse(snap.RequiresCloseConfirmation(LoginFlowState.Closed));
            snap.PhoneLength = 1;
            Assert.IsTrue(snap.RequiresCloseConfirmation(LoginFlowState.Closed));
            snap.PhoneLength = 0;
            snap.CodeLength = 1;
            Assert.IsTrue(snap.RequiresCloseConfirmation(LoginFlowState.Closed));
            snap.CodeLength = 0;
            snap.ResendCooldownSeconds = 10;
            Assert.IsTrue(snap.RequiresCloseConfirmation(LoginFlowState.Closed));
            snap.ResendCooldownSeconds = 0;
            snap.Step = PhoneLoginStep.SendingCode;
            Assert.IsTrue(snap.RequiresCloseConfirmation(LoginFlowState.Closed));
            snap.Step = PhoneLoginStep.Submitting;
            Assert.IsTrue(snap.RequiresCloseConfirmation(LoginFlowState.Closed));
            snap.Step = PhoneLoginStep.CompanionMode;
            Assert.IsTrue(snap.RequiresCloseConfirmation(LoginFlowState.WaitingPhone));
            Assert.IsFalse(snap.RequiresCloseConfirmation(LoginFlowState.Failed));
            snap.Step = PhoneLoginStep.AccountSummary;
            snap.PhoneLength = 11;
            Assert.IsFalse(snap.RequiresCloseConfirmation(LoginFlowState.Closed));
        }

        [Test]
        public void EmptyInputClosesImmediatelyAndClearsPendingConfirmation()
        {
            var confirm = new CloseConfirmation();
            Assert.IsTrue(confirm.Request(false, 0));
            Assert.IsFalse(confirm.Request(true, 1));
            Assert.IsTrue(confirm.Request(false, 2));
            Assert.IsFalse(confirm.IsPending(2));
        }

        [Test]
        public void UnfinishedInputRequiresSecondPressWithinThreeSeconds()
        {
            var confirm = new CloseConfirmation();
            Assert.IsFalse(confirm.Request(true, 10));
            Assert.IsTrue(confirm.IsPending(12.99));
            Assert.IsTrue(confirm.Request(true, 12.99));
            Assert.IsFalse(confirm.IsPending(13));
            Assert.IsFalse(confirm.Request(true, 14));
            Assert.IsFalse(confirm.IsPending(17));
            Assert.IsFalse(confirm.Request(true, 17.1));
            confirm.Reset();
            Assert.IsFalse(confirm.Request(true, 17.2));
        }
    }
}
