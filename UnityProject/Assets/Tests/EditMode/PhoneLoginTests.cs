using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using PhotonVR.Core;

namespace PhotonVR.Tests
{
    [TestFixture]
    public sealed class PhoneLoginTests
    {
        private sealed class FakePhoneLoginService : IPhoneLoginService
        {
            public bool IsBridgeAvailable { get; set; }
            public bool LoggedIn { get; set; }
            public string Nickname { get; set; }
            public int SendCalls;

            public FakePhoneLoginService()
            {
                IsBridgeAvailable = true;
                LoggedIn = false;
                Nickname = "测试用户";
            }
            public int SubmitCalls;
            public int CompanionStarts;
            public int CompanionStops;
            public int LogoutCalls;
            public TaskCompletionSource<SmsLoginResult> PendingSendTcs;
            public TaskCompletionSource<SmsLoginResult> PendingSubmitTcs;

            public bool CheckIsLoggedIn() { return LoggedIn; }
            public string GetAccountNickname() { return Nickname; }
            public void Logout() { LogoutCalls++; LoggedIn = false; }
            public void StartCompanionServer() { CompanionStarts++; }
            public void StopCompanionServer() { CompanionStops++; }

            public Task<SmsLoginResult> SendSmsCodeAsync(string mobileDigits, CancellationToken ct)
            {
                SendCalls++;
                PendingSendTcs = new TaskCompletionSource<SmsLoginResult>();
                return PendingSendTcs.Task;
            }

            public Task<SmsLoginResult> SubmitSmsLoginAsync(string mobileDigits, string codeDigits, CancellationToken ct)
            {
                SubmitCalls++;
                PendingSubmitTcs = new TaskCompletionSource<SmsLoginResult>();
                return PendingSubmitTcs.Task;
            }
        }

        [Test]
        public void StageB_PhoneStepByStep_NoAutoSubmit_SingleSuccess_AndClearsSensitiveInput()
        {
            double now = 100.0;
            var svc = new FakePhoneLoginService();
            var ctrl = new PhoneLoginFlowController(svc, () => now);
            int successCount = 0;
            ctrl.LoginSucceeded += _ => successCount++;

            ctrl.Open();
            Assert.AreEqual(PhoneLoginStep.PhoneEntry, ctrl.Snapshot.Step);
            Assert.IsFalse(ctrl.Snapshot.PrimaryActionEnabled);
            Assert.AreEqual(0, svc.CompanionStarts, "Companion must NOT auto-start on Open");

            foreach (char c in "13800138000") ctrl.AppendDigit(c);
            Assert.IsTrue(ctrl.Snapshot.PrimaryActionEnabled);
            Assert.AreEqual(0, svc.SendCalls, "Must NOT auto-send SMS");

            ctrl.TriggerPrimaryAction();
            Assert.AreEqual(PhoneLoginStep.SendingCode, ctrl.Snapshot.Step);
            Assert.AreEqual(1, svc.SendCalls);

            svc.PendingSendTcs.SetResult(new SmsLoginResult { Ok = true });
            ctrl.Tick();
            Assert.AreEqual(PhoneLoginStep.CodeEntry, ctrl.Snapshot.Step);
            Assert.AreEqual("138****8000", ctrl.Snapshot.MaskedPhoneDisplay);
            Assert.AreEqual(60, ctrl.Snapshot.ResendCooldownSeconds);
            Assert.IsFalse(ctrl.Snapshot.CanResend);

            foreach (char c in "123456") ctrl.AppendDigit(c);
            Assert.AreEqual(0, svc.SubmitCalls, "Must NOT auto-submit when 6th digit entered");
            Assert.IsTrue(ctrl.Snapshot.PrimaryActionEnabled);

            ctrl.TriggerPrimaryAction();
            Assert.AreEqual(PhoneLoginStep.Submitting, ctrl.Snapshot.Step);
            Assert.AreEqual(1, svc.SubmitCalls);

            svc.PendingSubmitTcs.SetResult(new SmsLoginResult { Ok = true, LoggedIn = true, Nickname = "XR影迷" });
            ctrl.Tick();
            Assert.AreEqual(PhoneLoginStep.LoggedIn, ctrl.Snapshot.Step);
            Assert.AreEqual(1, successCount);
            Assert.AreEqual(0, ctrl.Snapshot.PhoneLength, "Phone buffer must be cleared on success");
            Assert.AreEqual(0, ctrl.Snapshot.CodeLength, "OTP buffer must be cleared on success");
        }

        [Test]
        public void StageB_BackToPhoneEntry_InvalidatesOldChallengeAndClearsCode()
        {
            double now = 10.0;
            var svc = new FakePhoneLoginService();
            var ctrl = new PhoneLoginFlowController(svc, () => now);
            ctrl.Open();
            foreach (char c in "13900139000") ctrl.AppendDigit(c);
            ctrl.TriggerPrimaryAction();
            svc.PendingSendTcs.SetResult(new SmsLoginResult { Ok = true });
            ctrl.Tick();
            long ch1 = ctrl.Snapshot.ChallengeId;

            foreach (char c in "6543") ctrl.AppendDigit(c);
            ctrl.BackToPhoneEntry();
            Assert.AreEqual(PhoneLoginStep.PhoneEntry, ctrl.Snapshot.Step);
            Assert.AreEqual(0, ctrl.Snapshot.CodeLength);
            Assert.IsTrue(ctrl.Snapshot.ChallengeId > ch1);
        }

        [Test]
        public void StageB_FocusLossAndCompanionOnDemand_RespectsPrivacy()
        {
            double now = 50.0;
            var svc = new FakePhoneLoginService();
            var ctrl = new PhoneLoginFlowController(svc, () => now);
            ctrl.Open();
            foreach (char c in "13712345678") ctrl.AppendDigit(c);
            ctrl.OnFocusLostOrUnmounted();
            Assert.AreEqual(0, ctrl.Snapshot.PhoneLength, "Focus loss must clear phone digits");

            ctrl.EnterCompanionMode();
            Assert.AreEqual(PhoneLoginStep.CompanionMode, ctrl.Snapshot.Step);
            Assert.AreEqual(1, svc.CompanionStarts);

            ctrl.Close();
            Assert.AreEqual(PhoneLoginStep.Closed, ctrl.Snapshot.Step);
            Assert.IsTrue(svc.CompanionStops >= 2, "Companion server must stop on Close");
        }

        [Test]
        public void StageB_AlreadyLoggedIn_ShowsAccountSummaryAndLogout()
        {
            var svc = new FakePhoneLoginService { LoggedIn = true, Nickname = "已登录测试" };
            var ctrl = new PhoneLoginFlowController(svc);
            ctrl.Open();
            Assert.AreEqual(PhoneLoginStep.AccountSummary, ctrl.Snapshot.Step);
            ctrl.TriggerPrimaryAction(); // Logout
            Assert.AreEqual(1, svc.LogoutCalls);
            Assert.AreEqual(PhoneLoginStep.PhoneEntry, ctrl.Snapshot.Step);
        }
    }
}
