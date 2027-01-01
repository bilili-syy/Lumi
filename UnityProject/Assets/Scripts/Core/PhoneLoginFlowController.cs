using System;
using System.Threading;
using System.Threading.Tasks;

namespace PhotonVR.Core
{
    public enum PhoneLoginStep
    {
        Closed = 0,
        PhoneEntry = 1,
        SendingCode = 2,
        CodeEntry = 3,
        Submitting = 4,
        LoggedIn = 5,
        AccountSummary = 6,
        CompanionMode = 7
    }

    public sealed class SmsLoginResult
    {
        public bool Ok;
        public bool LoggedIn;
        public bool RiskBlocked;
        public string Outcome;
        public int ErrorCode;
        public string Nickname;
        public string SafeMessage;
    }

    public interface IPhoneLoginService
    {
        bool IsBridgeAvailable { get; }
        bool CheckIsLoggedIn();
        string GetAccountNickname();
        void Logout();
        void StartCompanionServer();
        void StopCompanionServer();
        Task<SmsLoginResult> SendSmsCodeAsync(string mobileDigits, CancellationToken ct);
        Task<SmsLoginResult> SubmitSmsLoginAsync(string mobileDigits, string codeDigits, CancellationToken ct);
    }

    public sealed class PhoneLoginSnapshot
    {
        public PhoneLoginStep Step;
        public long AttemptId;
        public long ChallengeId;
        public string FormattedInputDisplay;
        public string MaskedPhoneDisplay;
        public int PhoneLength;
        public int CodeLength;
        public bool PrimaryActionEnabled;
        public string PrimaryActionLabel;
        public string TitleText;
        public string SubtitleText;
        public string StatusText;
        public bool IsError;
        public bool RiskBlockedHint;
        public int ResendCooldownSeconds;
        public bool CanResend;
        public string AccountNickname;

        public bool RequiresCloseConfirmation(LoginFlowState companionState)
        {
            if (Step == PhoneLoginStep.Closed || Step == PhoneLoginStep.AccountSummary || Step == PhoneLoginStep.LoggedIn)
                return false;
            if (Step == PhoneLoginStep.CompanionMode)
                return companionState != LoginFlowState.Failed && companionState != LoginFlowState.LoggedIn;
            return PhoneLength > 0 || CodeLength > 0 || ResendCooldownSeconds > 0 ||
                Step == PhoneLoginStep.SendingCode || Step == PhoneLoginStep.Submitting;
        }
    }

    /// <summary>
    /// Pure C# Round 3 Stage B in-headset phone number login state machine.
    /// - Strict 1-step-per-screen flow: PhoneEntry -> SendingCode -> CodeEntry -> Submitting -> LoggedIn.
    /// - Monotonic AttemptId & ChallengeId discard all late async responses on close, back-to-edit, or retry.
    /// - Zero auto-resend and zero auto-submit (explicit user confirmation only).
    /// - Clears sensitive phone & OTP buffers immediately on Close, FocusLoss/Unmount, BackToPhoneEntry, or Success.
    /// - Companion server is strictly on-demand (started ONLY on EnterCompanionMode, stopped on exit/close/success).
    /// - Never exposes or logs raw phone numbers, OTPs, tokens, or raw error payloads.
    /// </summary>
    public sealed class PhoneLoginFlowController
    {
        public const int PhoneDigitLength = 11;
        public const int OtpDigitLength = 6;
        public const double DefaultResendCooldownSeconds = 60.0;
        public const double RequestTimeoutSeconds = 12.0;

        private readonly IPhoneLoginService _service;
        private readonly Func<double> _clockSeconds;

        private PhoneLoginStep _step = PhoneLoginStep.Closed;
        private long _attemptId;
        private long _challengeId;
        private bool _successFiredForAttempt;
        private string _phoneDigits = "";
        private string _codeDigits = "";
        private string _statusMessage = "";
        private bool _statusIsError;
        private bool _riskBlocked;
        private double _resendAvailableAt;
        private double _requestStartTime;
        private string _accountNickname = "";

        private CancellationTokenSource _requestCts;
        private Task<SmsLoginResult> _activeSendTask;
        private Task<SmsLoginResult> _activeSubmitTask;

        public PhoneLoginSnapshot Snapshot { get; private set; }
        public bool IsOpen { get { return _step != PhoneLoginStep.Closed; } }

        public event Action<PhoneLoginSnapshot> StateChanged;
        public event Action<string> LoginSucceeded;
        public event Action LoggedOut;

        public PhoneLoginFlowController(IPhoneLoginService service, Func<double> clockSeconds = null)
        {
            _service = service;
            _clockSeconds = clockSeconds ?? (() => DateTime.UtcNow.Ticks / (double)TimeSpan.TicksPerSecond);
            RebuildSnapshot();
        }

        public void Open()
        {
            CancelInFlightRequests();
            ClearSensitiveBuffers();
            _attemptId++;
            _challengeId++;
            _successFiredForAttempt = false;
            _statusMessage = "";
            _statusIsError = false;
            _riskBlocked = false;
            _resendAvailableAt = 0.0;

            if (_service != null)
            {
                _service.StopCompanionServer();
            }

            if (_service != null && _service.IsBridgeAvailable && _service.CheckIsLoggedIn())
            {
                _accountNickname = SanitizeNickname(_service.GetAccountNickname());
                _step = PhoneLoginStep.AccountSummary;
                _statusMessage = "当前已登录，可观看推荐与关注频道";
            }
            else if (_service == null || !_service.IsBridgeAvailable)
            {
                _step = PhoneLoginStep.PhoneEntry;
                _statusMessage = "当前构建未启用抖音登录桥接";
                _statusIsError = true;
            }
            else
            {
                _step = PhoneLoginStep.PhoneEntry;
                _statusMessage = "请输入 11 位大陆手机号";
            }

            EmitSnapshot();
        }

        public void Close()
        {
            CancelInFlightRequests();
            ClearSensitiveBuffers();
            _challengeId++;
            _statusMessage = "";
            _statusIsError = false;
            _riskBlocked = false;
            _step = PhoneLoginStep.Closed;
            if (_service != null)
            {
                _service.StopCompanionServer();
            }
            EmitSnapshot();
        }

        /// <summary>
        /// Called when headset unmounts or app loses focus while modal is open: clears sensitive OTP/phone inputs cleanly.
        /// </summary>
        public void OnFocusLostOrUnmounted()
        {
            if (!IsOpen) return;
            if (_step == PhoneLoginStep.PhoneEntry || _step == PhoneLoginStep.CodeEntry ||
                _step == PhoneLoginStep.SendingCode || _step == PhoneLoginStep.Submitting)
            {
                CancelInFlightRequests();
                ClearSensitiveBuffers();
                _challengeId++;
                _step = PhoneLoginStep.PhoneEntry;
                _statusMessage = "已重置输入以保护隐私，请重新输入";
                _statusIsError = false;
                _riskBlocked = false;
                EmitSnapshot();
            }
        }

        public void AppendDigit(char digit)
        {
            if (digit < '0' || digit > '9') return;
            if (_step == PhoneLoginStep.PhoneEntry)
            {
                if (_phoneDigits.Length >= PhoneDigitLength) return;
                _phoneDigits += digit;
                _statusIsError = false;
                _riskBlocked = false;
                _statusMessage = _phoneDigits.Length == PhoneDigitLength
                    ? "手机号格式就绪，点击「获取验证码」"
                    : "请输入 11 位大陆手机号";
                EmitSnapshot();
            }
            else if (_step == PhoneLoginStep.CodeEntry)
            {
                if (_codeDigits.Length >= OtpDigitLength) return;
                _codeDigits += digit;
                _statusIsError = false;
                _riskBlocked = false;
                _statusMessage = _codeDigits.Length == OtpDigitLength
                    ? "验证码已填满，请点击「确认登录」"
                    : "请输入短信中的 6 位数字验证码";
                // Strict rule: NEVER auto-submit! Wait for explicit PrimaryAction click.
                EmitSnapshot();
            }
        }

        public void Backspace()
        {
            if (_step == PhoneLoginStep.PhoneEntry && _phoneDigits.Length > 0)
            {
                _phoneDigits = _phoneDigits.Substring(0, _phoneDigits.Length - 1);
                _statusIsError = false;
                _riskBlocked = false;
                EmitSnapshot();
            }
            else if (_step == PhoneLoginStep.CodeEntry && _codeDigits.Length > 0)
            {
                _codeDigits = _codeDigits.Substring(0, _codeDigits.Length - 1);
                _statusIsError = false;
                _riskBlocked = false;
                EmitSnapshot();
            }
        }

        public void ClearCurrentInput()
        {
            if (_step == PhoneLoginStep.PhoneEntry)
            {
                _phoneDigits = "";
                _statusIsError = false;
                _riskBlocked = false;
                _statusMessage = "请输入 11 位大陆手机号";
                EmitSnapshot();
            }
            else if (_step == PhoneLoginStep.CodeEntry)
            {
                _codeDigits = "";
                _statusIsError = false;
                _riskBlocked = false;
                _statusMessage = "请输入短信中的 6 位数字验证码";
                EmitSnapshot();
            }
        }

        public void BackToPhoneEntry()
        {
            if (_step != PhoneLoginStep.CodeEntry && _step != PhoneLoginStep.Submitting && _step != PhoneLoginStep.SendingCode)
            {
                return;
            }
            CancelInFlightRequests();
            _challengeId++; // Invalidates any previous SMS challenge!
            _codeDigits = "";
            _statusIsError = false;
            _riskBlocked = false;
            _step = PhoneLoginStep.PhoneEntry;
            _statusMessage = "已返回修改手机号，原验证码已作废";
            EmitSnapshot();
        }

        public void EnterCompanionMode()
        {
            if (!IsOpen) return;
            CancelInFlightRequests();
            ClearSensitiveBuffers();
            _challengeId++;
            _statusIsError = false;
            _riskBlocked = false;
            _step = PhoneLoginStep.CompanionMode;
            if (_service != null)
            {
                _service.StartCompanionServer();
            }
            EmitSnapshot();
        }

        public void ExitCompanionModeToPhone()
        {
            if (_step != PhoneLoginStep.CompanionMode) return;
            if (_service != null)
            {
                _service.StopCompanionServer();
            }
            ClearSensitiveBuffers();
            _challengeId++;
            _step = PhoneLoginStep.PhoneEntry;
            _statusIsError = false;
            _riskBlocked = false;
            _statusMessage = "请输入 11 位大陆手机号";
            EmitSnapshot();
        }

        public void RequestLogout()
        {
            if (_step != PhoneLoginStep.AccountSummary) return;
            if (_service != null)
            {
                _service.Logout();
                _service.StopCompanionServer();
            }
            ClearSensitiveBuffers();
            _accountNickname = "";
            _challengeId++;
            _step = PhoneLoginStep.PhoneEntry;
            _statusIsError = false;
            _riskBlocked = false;
            _statusMessage = "已退出登录，可重新输入手机号登录";
            EmitSnapshot();
            if (LoggedOut != null) LoggedOut();
        }

        public void TriggerPrimaryAction()
        {
            if (_step == PhoneLoginStep.PhoneEntry)
            {
                RequestSendSmsCode();
            }
            else if (_step == PhoneLoginStep.CodeEntry)
            {
                RequestSubmitSmsLogin();
            }
            else if (_step == PhoneLoginStep.AccountSummary)
            {
                RequestLogout();
            }
        }

        public void RequestResendCode()
        {
            if (_step != PhoneLoginStep.CodeEntry) return;
            if (GetRemainingCooldownSeconds() > 0) return;
            if (!IsValidChinaMobile(_phoneDigits)) return;
            RequestSendSmsCode();
        }

        public void Tick()
        {
            if (!IsOpen) return;
            double now = _clockSeconds();

            if (_step == PhoneLoginStep.SendingCode && _activeSendTask != null)
            {
                if (_activeSendTask.IsCompleted)
                {
                    Task<SmsLoginResult> done = _activeSendTask;
                    _activeSendTask = null;
                    HandleSendCompleted(done, now);
                }
                else if (now - _requestStartTime >= RequestTimeoutSeconds)
                {
                    CancelInFlightRequests();
                    _step = string.IsNullOrEmpty(_phoneDigits) || _challengeId <= 1 ? PhoneLoginStep.PhoneEntry : PhoneLoginStep.PhoneEntry;
                    _statusIsError = true;
                    _statusMessage = "发送验证码超时，请检查网络后重试";
                    EmitSnapshot();
                }
                return;
            }

            if (_step == PhoneLoginStep.Submitting && _activeSubmitTask != null)
            {
                if (_activeSubmitTask.IsCompleted)
                {
                    Task<SmsLoginResult> done = _activeSubmitTask;
                    _activeSubmitTask = null;
                    HandleSubmitCompleted(done);
                }
                else if (now - _requestStartTime >= RequestTimeoutSeconds)
                {
                    CancelInFlightRequests();
                    _step = PhoneLoginStep.CodeEntry;
                    _statusIsError = true;
                    _statusMessage = "登录验证超时，请重试";
                    EmitSnapshot();
                }
                return;
            }

            if (_step == PhoneLoginStep.CodeEntry)
            {
                int rem = GetRemainingCooldownSeconds();
                if (Snapshot != null && rem != Snapshot.ResendCooldownSeconds)
                {
                    EmitSnapshot();
                }
            }
        }

        private void RequestSendSmsCode()
        {
            if (_service == null || !_service.IsBridgeAvailable)
            {
                _statusIsError = true;
                _statusMessage = "当前构建未启用抖音登录桥接";
                EmitSnapshot();
                return;
            }
            if (!IsValidChinaMobile(_phoneDigits))
            {
                _statusIsError = true;
                _statusMessage = "请输入正确的 11 位手机号（1 开头）";
                EmitSnapshot();
                return;
            }

            CancelInFlightRequests();
            _challengeId++;
            _codeDigits = "";
            _step = PhoneLoginStep.SendingCode;
            _statusIsError = false;
            _riskBlocked = false;
            _statusMessage = "正在发送短信验证码…";
            _requestStartTime = _clockSeconds();
            _requestCts = new CancellationTokenSource();

            try
            {
                _activeSendTask = _service.SendSmsCodeAsync(_phoneDigits, _requestCts.Token);
            }
            catch (Exception)
            {
                _activeSendTask = null;
                _step = PhoneLoginStep.PhoneEntry;
                _statusIsError = true;
                _statusMessage = "发送验证码失败，请稍后重试";
            }
            EmitSnapshot();
        }

        private void RequestSubmitSmsLogin()
        {
            if (_service == null || !_service.IsBridgeAvailable)
            {
                _statusIsError = true;
                _statusMessage = "登录桥接不可用";
                EmitSnapshot();
                return;
            }
            if (!IsValidChinaMobile(_phoneDigits) || _codeDigits.Length != OtpDigitLength)
            {
                _statusIsError = true;
                _statusMessage = "请输入完整的 6 位数字验证码";
                EmitSnapshot();
                return;
            }

            CancelInFlightRequests();
            _step = PhoneLoginStep.Submitting;
            _statusIsError = false;
            _riskBlocked = false;
            _statusMessage = "正在验证登录…";
            _requestStartTime = _clockSeconds();
            _requestCts = new CancellationTokenSource();

            try
            {
                _activeSubmitTask = _service.SubmitSmsLoginAsync(_phoneDigits, _codeDigits, _requestCts.Token);
            }
            catch (Exception)
            {
                _activeSubmitTask = null;
                _step = PhoneLoginStep.CodeEntry;
                _statusIsError = true;
                _statusMessage = "登录提交失败，请重试";
            }
            EmitSnapshot();
        }

        private const string RiskHint = "触发抖音安全验证（手机抖音不会弹窗），请点「其他方式」扫码登录";

        private static bool IsVerificationMessage(string text)
        {
            return !string.IsNullOrEmpty(text) && (text.Contains("前往抖音") || text.Contains("安全验证")
                || text.Contains("完成验证") || text.IndexOf("抖音APP", StringComparison.OrdinalIgnoreCase) >= 0);
        }

        public static string SanitizeUserMessage(string msg, string err, string fallback, bool riskBlocked, int errorCode)
        {
            if (riskBlocked || errorCode == 2046 || errorCode == 2032 || IsVerificationMessage(msg) || IsVerificationMessage(err))
                return RiskHint;
            string text = string.IsNullOrWhiteSpace(msg) ? err : msg;
            if (string.IsNullOrWhiteSpace(text) || text.Length > 48 || text.IndexOf("http", StringComparison.OrdinalIgnoreCase) >= 0)
                return fallback;
            return text.Trim();
        }

        private void SetSmsResult(SmsLoginResult result, string fallback)
        {
            if (result.Outcome == "rate_limited")
            {
                _riskBlocked = false;
                _statusMessage = "操作过于频繁，请稍后再试";
                return;
            }
            _statusMessage = SanitizeUserMessage(result.SafeMessage, null, fallback, result.RiskBlocked, result.ErrorCode);
            _riskBlocked = _statusMessage == RiskHint;
        }

        private void HandleSendCompleted(Task<SmsLoginResult> done, double now)
        {
            if (done.IsCanceled || done.IsFaulted || done.Result == null)
            {
                _step = PhoneLoginStep.PhoneEntry;
                _statusIsError = true;
                _statusMessage = "发送验证码失败，请检查网络或改用其他方式";
                EmitSnapshot();
                return;
            }

            SmsLoginResult res = done.Result;
            SetSmsResult(res, "发送验证码失败，请稍后重试");
            if (res.Ok && !_riskBlocked)
            {
                _step = PhoneLoginStep.CodeEntry;
                _codeDigits = "";
                _resendAvailableAt = now + DefaultResendCooldownSeconds;
                _statusIsError = false;
                _riskBlocked = false;
                _statusMessage = "验证码已发送，请查看手机短信";
                EmitSnapshot();
                return;
            }

            _step = PhoneLoginStep.PhoneEntry;
            _statusIsError = true;
            EmitSnapshot();
        }

        private void HandleSubmitCompleted(Task<SmsLoginResult> done)
        {
            if (done.IsCanceled || done.IsFaulted || done.Result == null)
            {
                _step = PhoneLoginStep.CodeEntry;
                _statusIsError = true;
                _statusMessage = "登录验证失败，请核对验证码后重试";
                EmitSnapshot();
                return;
            }

            SmsLoginResult res = done.Result;
            SetSmsResult(res, "验证码有误或已过期，请重新输入");
            if ((res.Ok || res.LoggedIn) && !_riskBlocked)
            {
                CompleteLoginSuccess(res.Nickname);
                return;
            }

            _step = PhoneLoginStep.CodeEntry;
            _codeDigits = ""; // Clear wrong code so user can re-enter cleanly
            _statusIsError = true;
            EmitSnapshot();
        }

        private void CompleteLoginSuccess(string nickname)
        {
            if (_successFiredForAttempt) return;
            _successFiredForAttempt = true;
            _accountNickname = SanitizeNickname(nickname);
            ClearSensitiveBuffers();
            if (_service != null)
            {
                _service.StopCompanionServer();
            }
            _step = PhoneLoginStep.LoggedIn;
            _statusIsError = false;
            _riskBlocked = false;
            _statusMessage = "登录成功，正在加载内容…";
            EmitSnapshot();

            if (LoginSucceeded != null)
            {
                LoginSucceeded(_accountNickname);
            }
        }

        public static bool IsValidChinaMobile(string digits)
        {
            if (string.IsNullOrEmpty(digits) || digits.Length != PhoneDigitLength) return false;
            if (digits[0] != '1') return false;
            for (int i = 0; i < digits.Length; i++)
            {
                if (digits[i] < '0' || digits[i] > '9') return false;
            }
            return true;
        }

        public static string FormatPhoneForDisplay(string digits)
        {
            if (string.IsNullOrEmpty(digits)) return "请输入手机号";
            if (digits.Length <= 3) return digits;
            if (digits.Length <= 7) return digits.Substring(0, 3) + " " + digits.Substring(3);
            return digits.Substring(0, 3) + " " + digits.Substring(3, 4) + " " + digits.Substring(7);
        }

        public static string MaskPhoneForDisplay(string digits)
        {
            if (string.IsNullOrEmpty(digits) || digits.Length < 7) return "***";
            return digits.Substring(0, 3) + "****" + digits.Substring(digits.Length - 4);
        }

        public static string FormatOtpSlots(string codeDigits)
        {
            string s = codeDigits ?? "";
            char[] buf = new char[OtpDigitLength * 2 - 1];
            for (int i = 0; i < OtpDigitLength; i++)
            {
                buf[i * 2] = i < s.Length ? s[i] : '•';
                if (i < OtpDigitLength - 1) buf[i * 2 + 1] = ' ';
            }
            return new string(buf);
        }

        private int GetRemainingCooldownSeconds()
        {
            double rem = _resendAvailableAt - _clockSeconds();
            if (rem <= 0.0) return 0;
            return (int)Math.Ceiling(rem);
        }

        private void ClearSensitiveBuffers()
        {
            _phoneDigits = "";
            _codeDigits = "";
        }

        private void CancelInFlightRequests()
        {
            _activeSendTask = null;
            _activeSubmitTask = null;
            if (_requestCts != null)
            {
                try { _requestCts.Cancel(); } catch (Exception) { }
                try { _requestCts.Dispose(); } catch (Exception) { }
                _requestCts = null;
            }
        }

        private static string SanitizeNickname(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "已登录抖音账号";
            string trimmed = raw.Trim();
            return trimmed.Length > 18 ? trimmed.Substring(0, 18) + "…" : trimmed;
        }

        private void EmitSnapshot()
        {
            RebuildSnapshot();
            if (StateChanged != null)
            {
                StateChanged(Snapshot);
            }
        }

        private void RebuildSnapshot()
        {
            int cooldown = GetRemainingCooldownSeconds();
            string title = "手机号登录";
            string subtitle = "在头显内直接输入手机号与短信验证码";
            string inputDisplay = FormatPhoneForDisplay(_phoneDigits);
            string primaryLabel = "获取验证码";
            bool primaryEnabled = false;

            switch (_step)
            {
                case PhoneLoginStep.PhoneEntry:
                    title = "手机号登录";
                    subtitle = "一步一步输入，无需摘头显";
                    inputDisplay = "+86  " + FormatPhoneForDisplay(_phoneDigits);
                    primaryLabel = "获取验证码";
                    primaryEnabled = _service != null && _service.IsBridgeAvailable && IsValidChinaMobile(_phoneDigits);
                    break;
                case PhoneLoginStep.SendingCode:
                    title = "正在发送验证码";
                    subtitle = "目标号码 " + MaskPhoneForDisplay(_phoneDigits);
                    inputDisplay = "+86  " + MaskPhoneForDisplay(_phoneDigits);
                    primaryLabel = "发送中…";
                    primaryEnabled = false;
                    break;
                case PhoneLoginStep.CodeEntry:
                    title = "输入短信验证码";
                    subtitle = "已发送至 " + MaskPhoneForDisplay(_phoneDigits);
                    inputDisplay = FormatOtpSlots(_codeDigits);
                    primaryLabel = "确认登录";
                    primaryEnabled = _codeDigits.Length == OtpDigitLength;
                    break;
                case PhoneLoginStep.Submitting:
                    title = "正在登录";
                    subtitle = "验证 " + MaskPhoneForDisplay(_phoneDigits);
                    inputDisplay = FormatOtpSlots(_codeDigits);
                    primaryLabel = "登录中…";
                    primaryEnabled = false;
                    break;
                case PhoneLoginStep.LoggedIn:
                    title = "登录成功";
                    subtitle = _accountNickname;
                    inputDisplay = "已完成登录";
                    primaryLabel = "加载中…";
                    primaryEnabled = false;
                    break;
                case PhoneLoginStep.AccountSummary:
                    title = "已登录账号";
                    subtitle = "可观看推荐与关注频道";
                    inputDisplay = string.IsNullOrEmpty(_accountNickname) ? "已登录抖音账号" : _accountNickname;
                    primaryLabel = "退出登录";
                    primaryEnabled = true;
                    break;
                case PhoneLoginStep.CompanionMode:
                    title = "其他方式登录";
                    subtitle = "用手机/电脑打开局域网伴侣页或扫码";
                    inputDisplay = "";
                    primaryLabel = "刷新连接";
                    primaryEnabled = true;
                    break;
            }

            Snapshot = new PhoneLoginSnapshot
            {
                Step = _step,
                AttemptId = _attemptId,
                ChallengeId = _challengeId,
                FormattedInputDisplay = inputDisplay,
                MaskedPhoneDisplay = MaskPhoneForDisplay(_phoneDigits),
                PhoneLength = _phoneDigits.Length,
                CodeLength = _codeDigits.Length,
                PrimaryActionEnabled = primaryEnabled,
                PrimaryActionLabel = primaryLabel,
                TitleText = title,
                SubtitleText = subtitle,
                StatusText = _statusMessage,
                IsError = _statusIsError,
                RiskBlockedHint = _riskBlocked,
                ResendCooldownSeconds = cooldown,
                CanResend = _step == PhoneLoginStep.CodeEntry && cooldown == 0,
                AccountNickname = _accountNickname
            };
        }
    }
}
