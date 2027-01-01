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
            public int BridgeCancels;
            public bool HoldBridgeSubmit;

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
                if (HoldBridgeSubmit)
                    return BridgeCall.RunAsync<SmsLoginResult>(cb => { }, json => new SmsLoginResult { LoggedIn = true },
                        (kind, msg) => new SmsLoginResult(), ct, BridgeCall.LoginTimeoutMs,
                        () => Interlocked.Increment(ref BridgeCancels), cancelImmediately: true);
                PendingSubmitTcs = new TaskCompletionSource<SmsLoginResult>();
                return PendingSubmitTcs.Task;
            }
        }

        [Test]
        public void SubmitTimeoutAndFocusLoss_CancelNativeRequestBeforeReturning()
        {
            foreach (bool timeout in new[] { true, false })
            {
                double now = 1;
                var service = new FakePhoneLoginService { HoldBridgeSubmit = true };
                var flow = new PhoneLoginFlowController(service, () => now);
                flow.Open();
                foreach (char c in "13800138000") flow.AppendDigit(c);
                flow.TriggerPrimaryAction();
                service.PendingSendTcs.SetResult(new SmsLoginResult { Ok = true });
                flow.Tick();
                foreach (char c in "123456") flow.AppendDigit(c);
                flow.TriggerPrimaryAction();
                Assert.AreEqual(PhoneLoginStep.Submitting, flow.Snapshot.Step);
                if (timeout) { now += PhoneLoginFlowController.RequestTimeoutSeconds; flow.Tick(); }
                else flow.OnFocusLostOrUnmounted();
                Assert.AreEqual(1, service.BridgeCancels);
                Assert.AreEqual(timeout ? PhoneLoginStep.CodeEntry : PhoneLoginStep.PhoneEntry, flow.Snapshot.Step);
                flow.Close();
                Assert.AreEqual(1, service.BridgeCancels);
            }
        }

        [Test]
        public void SendAndSubmit_RateLimitedNeverShowsSecurityChallenge()
        {
            foreach (bool submit in new[] { false, true })
            {
                var flow = FailSms(submit, new SmsLoginResult { Outcome = "rate_limited", ErrorCode = 429,
                    SafeMessage = "安全验证", RiskBlocked = true });
                Assert.AreEqual("操作过于频繁，请稍后再试", flow.Snapshot.StatusText);
                Assert.IsFalse(flow.Snapshot.RiskBlockedHint);
                Assert.IsTrue(flow.Snapshot.IsError);
            }
        }

        private const string RiskHint = "触发抖音安全验证（手机抖音不会弹窗），请点「其他方式」扫码登录";

        private static PhoneLoginFlowController FailSms(bool submit, SmsLoginResult failure)
        {
            var svc = new FakePhoneLoginService();
            var ctrl = new PhoneLoginFlowController(svc, () => 1.0);
            ctrl.Open();
            foreach (char c in "13800138000") ctrl.AppendDigit(c);
            ctrl.TriggerPrimaryAction();
            svc.PendingSendTcs.SetResult(submit ? new SmsLoginResult { Ok = true } : failure);
            ctrl.Tick();
            if (submit)
            {
                foreach (char c in "123456") ctrl.AppendDigit(c);
                ctrl.TriggerPrimaryAction();
                svc.PendingSubmitTcs.SetResult(failure);
                ctrl.Tick();
            }
            Assert.AreEqual(submit ? PhoneLoginStep.CodeEntry : PhoneLoginStep.PhoneEntry, ctrl.Snapshot.Step);
            Assert.AreEqual(0, ctrl.Snapshot.CodeLength);
            return ctrl;
        }

        [Test]
        public void SendAndSubmit_ChallengeCodesOfferCompanionWithoutRiskFlag()
        {
            foreach (bool submit in new[] { false, true })
            foreach (int code in new[] { 2046, 2032 })
            {
                var ctrl = FailSms(submit, new SmsLoginResult { ErrorCode = code });
                Assert.IsTrue(ctrl.Snapshot.RiskBlockedHint, "challenge " + code);
                Assert.AreEqual(RiskHint, ctrl.Snapshot.StatusText);
                ctrl.EnterCompanionMode();
                Assert.AreEqual(PhoneLoginStep.CompanionMode, ctrl.Snapshot.Step);
            }
        }

        [Test]
        public void SendAndSubmit_ReplaceMisleadingProviderText()
        {
            foreach (bool submit in new[] { true, false })
            foreach (string text in new[] { "为保障你的账号安全，请前往抖音APP完成验证后再进行登录", "抖音app", "安全验证", "完成验证", "前往抖音" })
            {
                var ctrl = FailSms(submit, new SmsLoginResult { SafeMessage = text });
                Assert.AreEqual(RiskHint, ctrl.Snapshot.StatusText);
                Assert.IsTrue(ctrl.Snapshot.RiskBlockedHint);
            }
        }

        [Test]
        public void OrdinaryErrors_FilterLinksAndLongTextWithoutForcingCompanion()
        {
            foreach (string text in new[] { "HTTP://example.invalid", new string('x', 49) })
            {
                var ctrl = FailSms(true, new SmsLoginResult { SafeMessage = text, ErrorCode = 7 });
                Assert.IsFalse(ctrl.Snapshot.RiskBlockedHint);
                Assert.AreEqual("验证码有误或已过期，请重新输入", ctrl.Snapshot.StatusText);
            }
            Assert.AreEqual(RiskHint, FailSms(false, new SmsLoginResult { RiskBlocked = true }).Snapshot.StatusText);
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
