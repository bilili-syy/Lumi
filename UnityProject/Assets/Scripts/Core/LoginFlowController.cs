using System;
using System.Threading;
using System.Threading.Tasks;

namespace PhotonVR.Core
{
    public enum LoginFlowState
    {
        Closed = 0,
        Connecting = 1,
        WaitingPhone = 2,
        LoggedIn = 3,
        Failed = 4
    }

    public enum LoginFailureKind
    {
        None = 0,
        ServiceUnavailable = 1,
        NetworkError = 2,
        Expired = 3
    }

    public sealed class LoginQrInitResult
    {
        public bool Ok;
        public string Token;
        public string QrBase64;
        public long ExpireTime;
        public string Error;
    }

    public sealed class LoginQrPollResult
    {
        public bool Ok;
        public string Status; // "waiting", "scanned", "confirmed", "expired", "error"
        public bool LoggedIn;
        public string Nickname;
        public string Error;
    }

    public interface ILoginFlowService
    {
        bool IsBridgeAvailable { get; }
        string GetCompanionUrl();
        bool CheckIsLoggedIn();
        Task<LoginQrInitResult> RequestOptionalQrAsync(CancellationToken ct);
        Task<LoginQrPollResult> PollOptionalQrAsync(string token, CancellationToken ct);
    }

    public sealed class LoginSessionSnapshot
    {
        public LoginFlowState State;
        public LoginFailureKind FailureKind;
        public long AttemptId;
        public int RetryCount;
        public string CompanionUrl;
        public bool IsCompanionPlainHttp;
        public string StatusText;
        public string DetailText;
        public bool HasOptionalQr;
        public string QrBase64;
        public string Nickname;
    }

    /// <summary>
    /// Pure C# login modal state machine (P0).
    /// - Separates companion-page status checks from optional QR requests.
    /// - Enforces real-time per-request timeouts (default 8s connect / 5s poll) and session expiry.
    /// - Monotonic AttemptId discards all late async callbacks after Close() or Retry().
    /// - Guarantees LoginSucceeded fires at most once per login session.
    /// </summary>
    public sealed class LoginFlowController
    {
        public bool EnableOptionalQr { get; set; }
        public double InitialConnectTimeoutSeconds { get; set; }
        public double PollTimeoutSeconds { get; set; }
        public double PollIntervalSeconds { get; set; }
        public double DefaultSessionExpireSeconds { get; set; }

        private readonly ILoginFlowService _service;
        private readonly Func<double> _clockSeconds;

        private long _attemptId;
        private int _retryCount;
        private bool _successFiredForAttempt;
        private double _attemptStartTime;
        private double _sessionExpireSeconds;
        private double _nextPollTime;
        private string _qrToken;
        private string _qrBase64;
        private string _companionUrl;
        private bool _isPlainHttp;
        private bool _qrScanned;

        private CancellationTokenSource _attemptCts;
        private Task<LoginQrInitResult> _activeInitTask;
        private double _initStartTime;
        private Task<LoginQrPollResult> _activePollTask;
        private double _pollStartTime;
        private int _consecutivePollFailures;

        public LoginSessionSnapshot Snapshot { get; private set; }
        public bool IsOpen { get { return Snapshot != null && Snapshot.State != LoginFlowState.Closed; } }

        public event Action<LoginSessionSnapshot> StateChanged;
        public event Action<string> LoginSucceeded;

        public LoginFlowController(ILoginFlowService service, Func<double> clockSeconds = null)
        {
            _service = service;
            _clockSeconds = clockSeconds ?? (() => DateTime.UtcNow.Ticks / (double)TimeSpan.TicksPerSecond);

            EnableOptionalQr = true;
            InitialConnectTimeoutSeconds = 8.0;
            PollTimeoutSeconds = 5.0;
            PollIntervalSeconds = 1.5;
            DefaultSessionExpireSeconds = 150.0;

            Snapshot = new LoginSessionSnapshot
            {
                State = LoginFlowState.Closed,
                FailureKind = LoginFailureKind.None,
                CompanionUrl = "",
                StatusText = "",
                DetailText = "",
                QrBase64 = "",
                Nickname = ""
            };
        }

        public void Open()
        {
            _retryCount = 0;
            StartAttempt(isRetry: false);
        }

        public void Retry()
        {
            _retryCount++;
            StartAttempt(isRetry: true);
        }

        public void Cancel()
        {
            Close();
        }

        public void Close()
        {
            InvalidateAttempt();
            Snapshot = new LoginSessionSnapshot
            {
                State = LoginFlowState.Closed,
                FailureKind = LoginFailureKind.None,
                AttemptId = _attemptId,
                RetryCount = _retryCount,
                CompanionUrl = "",
                IsCompanionPlainHttp = false,
                StatusText = "",
                DetailText = "",
                HasOptionalQr = false,
                QrBase64 = "",
                Nickname = ""
            };
            EmitState();
        }

        public void Tick()
        {
            if (!IsOpen) return;
            if (Snapshot.State == LoginFlowState.LoggedIn || Snapshot.State == LoginFlowState.Failed) return;

            double now = _clockSeconds();
            long seq = _attemptId;

            // 1. Companion login check runs independently of optional QR loading
            if (_service != null && _service.IsBridgeAvailable && _service.CheckIsLoggedIn())
            {
                CompleteSuccess(seq, "");
                return;
            }

            // A companion-only session has no QR lifetime. The phone owns the QR and its polling.
            if (!EnableOptionalQr)
            {
                string liveUrl = (_service.GetCompanionUrl() ?? "").Trim();
                if (string.IsNullOrEmpty(liveUrl))
                {
                    _companionUrl = "";
                    _isPlainHttp = false;
                    // A successful phone login can close the server between the two service calls.
                    if (_service.CheckIsLoggedIn())
                    {
                        CompleteSuccess(seq, "");
                        return;
                    }
                    FailAttempt(seq, LoginFailureKind.Expired, "连接已过期", "伴侣登录页已超时关闭，请点击「重试连接」");
                }
                else if (liveUrl != _companionUrl)
                {
                    _companionUrl = liveUrl;
                    _isPlainHttp = liveUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase);
                    UpdateSnapshot(LoginFlowState.WaitingPhone, LoginFailureKind.None, "等待手机完成登录", BuildCompanionHint());
                }
                return;
            }

            // 2. Check session expiry using real elapsed time
            double elapsed = now - _attemptStartTime;
            if (elapsed >= _sessionExpireSeconds)
            {
                FailAttempt(seq, LoginFailureKind.Expired, "连接已过期", "请点击「刷新连接」重新开始");
                return;
            }

            // 3. Process optional QR init task (non-blocking for companion flow)
            if (_activeInitTask != null)
            {
                if (_activeInitTask.IsCompleted)
                {
                    Task<LoginQrInitResult> done = _activeInitTask;
                    _activeInitTask = null;
                    HandleInitCompleted(seq, done, now);
                }
                else if (now - _initStartTime >= InitialConnectTimeoutSeconds)
                {
                    _activeInitTask = null;
                    if (!string.IsNullOrEmpty(_companionUrl))
                    {
                        // Companion URL is available; stay in WaitingPhone instead of blocking login!
                        UpdateSnapshot(
                            LoginFlowState.WaitingPhone,
                            LoginFailureKind.None,
                            "等待手机确认",
                            "二维码响应较慢，可直接在伴侣页完成登录");
                    }
                    else
                    {
                        FailAttempt(seq, LoginFailureKind.NetworkError, "连接超时", "未收到登录服务响应，请点击「刷新连接」");
                        return;
                    }
                }
            }

            // 4. Process optional QR poll task if active
            if (_activePollTask != null)
            {
                if (_activePollTask.IsCompleted)
                {
                    Task<LoginQrPollResult> donePoll = _activePollTask;
                    _activePollTask = null;
                    HandlePollCompleted(seq, donePoll);
                }
                else if (now - _pollStartTime >= PollTimeoutSeconds)
                {
                    _activePollTask = null;
                    _consecutivePollFailures++;
                    if (string.IsNullOrEmpty(_companionUrl) && _consecutivePollFailures >= 2)
                    {
                        FailAttempt(seq, LoginFailureKind.NetworkError, "网络异常", "状态轮询超时，请点击「刷新连接」");
                        return;
                    }
                }
            }

            // 5. Schedule next poll on real elapsed interval
            if (Snapshot.State == LoginFlowState.WaitingPhone
                && _activePollTask == null
                && !string.IsNullOrEmpty(_qrToken)
                && now >= _nextPollTime)
            {
                _nextPollTime = now + PollIntervalSeconds;
                _pollStartTime = now;
                try
                {
                    _activePollTask = _service.PollOptionalQrAsync(_qrToken, _attemptCts != null ? _attemptCts.Token : CancellationToken.None);
                }
                catch (Exception)
                {
                    _consecutivePollFailures++;
                    if (string.IsNullOrEmpty(_companionUrl) && _consecutivePollFailures >= 2)
                    {
                        FailAttempt(seq, LoginFailureKind.NetworkError, "网络异常", "轮询异常，请点击「刷新连接」");
                    }
                }
            }
        }

        private void StartAttempt(bool isRetry)
        {
            InvalidateAttempt();
            _attemptId++;
            _successFiredForAttempt = false;
            _attemptStartTime = _clockSeconds();
            _sessionExpireSeconds = DefaultSessionExpireSeconds;
            _nextPollTime = _attemptStartTime + PollIntervalSeconds;
            _qrToken = "";
            _qrBase64 = "";
            _qrScanned = false;
            _consecutivePollFailures = 0;
            _attemptCts = new CancellationTokenSource();

            if (_service == null || !_service.IsBridgeAvailable)
            {
                FailAttempt(_attemptId, LoginFailureKind.ServiceUnavailable, "服务不可用", "当前为离线构建或未启用登录桥接");
                return;
            }

            _companionUrl = (_service.GetCompanionUrl() ?? "").Trim();
            _isPlainHttp = _companionUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase);

            // Already logged in? Confirm immediately once.
            if (_service.CheckIsLoggedIn())
            {
                CompleteSuccess(_attemptId, "");
                return;
            }

            if (!EnableOptionalQr)
            {
                if (string.IsNullOrEmpty(_companionUrl))
                {
                    FailAttempt(_attemptId, LoginFailureKind.NetworkError, "伴侣页不可用", "无法启动伴侣登录页，请点击「重试连接」");
                    return;
                }
                UpdateSnapshot(LoginFlowState.WaitingPhone, LoginFailureKind.None, "等待手机完成登录", BuildCompanionHint());
                return;
            }

            // Move to Connecting first so UI always shows explicit step progress
            UpdateSnapshot(
                LoginFlowState.Connecting,
                LoginFailureKind.None,
                isRetry ? "正在刷新连接…" : "正在连接…",
                BuildCompanionHint());

            // Start optional QR init in parallel; companion flow never blocks on it
            _initStartTime = _clockSeconds();
            try
            {
                _activeInitTask = _service.RequestOptionalQrAsync(_attemptCts.Token);
            }
            catch (Exception)
            {
                _activeInitTask = null;
                if (!string.IsNullOrEmpty(_companionUrl))
                {
                    UpdateSnapshot(LoginFlowState.WaitingPhone, LoginFailureKind.None, "等待手机确认", BuildCompanionHint());
                }
                else
                {
                    FailAttempt(_attemptId, LoginFailureKind.NetworkError, "网络异常", "无法连接登录服务，请重试");
                }
            }

            // If companion URL is immediately ready and init task hasn't finished yet, transition to WaitingPhone once companion is confirmed reachable
            if (!string.IsNullOrEmpty(_companionUrl) && _activeInitTask != null && _activeInitTask.IsCompleted)
            {
                Task<LoginQrInitResult> immediate = _activeInitTask;
                _activeInitTask = null;
                HandleInitCompleted(_attemptId, immediate, _clockSeconds());
            }
            else if (!string.IsNullOrEmpty(_companionUrl))
            {
                UpdateSnapshot(LoginFlowState.WaitingPhone, LoginFailureKind.None, "等待手机确认", BuildCompanionHint());
            }
        }

        private void HandleInitCompleted(long seq, Task<LoginQrInitResult> task, double now)
        {
            if (seq != _attemptId || !IsOpen) return;

            if (task.IsCanceled || task.IsFaulted || task.Result == null)
            {
                if (!string.IsNullOrEmpty(_companionUrl))
                {
                    UpdateSnapshot(LoginFlowState.WaitingPhone, LoginFailureKind.None, "等待手机确认", BuildCompanionHint());
                }
                else
                {
                    FailAttempt(seq, LoginFailureKind.NetworkError, "网络异常", "获取登录会话失败，请点击「刷新连接」");
                }
                return;
            }

            LoginQrInitResult res = task.Result;
            if (res.Ok)
            {
                _qrToken = res.Token ?? "";
                _qrBase64 = res.QrBase64 ?? "";
                _sessionExpireSeconds = NormalizeExpireDurationSeconds(res.ExpireTime, now);
                _nextPollTime = now + PollIntervalSeconds;
                UpdateSnapshot(LoginFlowState.WaitingPhone, LoginFailureKind.None, "等待手机确认", BuildCompanionHint());
            }
            else
            {
                if (!string.IsNullOrEmpty(_companionUrl))
                {
                    UpdateSnapshot(LoginFlowState.WaitingPhone, LoginFailureKind.None, "等待手机确认", BuildCompanionHint());
                }
                else
                {
                    string msg = string.IsNullOrEmpty(res.Error) ? "登录服务返回错误，请重试" : res.Error;
                    FailAttempt(seq, LoginFailureKind.NetworkError, "网络异常", msg);
                }
            }
        }

        private void HandlePollCompleted(long seq, Task<LoginQrPollResult> task)
        {
            if (seq != _attemptId || !IsOpen) return;

            if (task.IsCanceled || task.IsFaulted || task.Result == null)
            {
                _consecutivePollFailures++;
                if (string.IsNullOrEmpty(_companionUrl) && _consecutivePollFailures >= 2)
                {
                    FailAttempt(seq, LoginFailureKind.NetworkError, "网络异常", "轮询失败，请点击「刷新连接」");
                }
                return;
            }

            LoginQrPollResult st = task.Result;
            if (!st.Ok)
            {
                _consecutivePollFailures++;
                if (string.IsNullOrEmpty(_companionUrl) && _consecutivePollFailures >= 2)
                {
                    FailAttempt(seq, LoginFailureKind.NetworkError, "网络异常", string.IsNullOrEmpty(st.Error) ? "状态查询失败" : st.Error);
                }
                return;
            }

            _consecutivePollFailures = 0;

            if (st.LoggedIn || string.Equals(st.Status, "confirmed", StringComparison.OrdinalIgnoreCase))
            {
                CompleteSuccess(seq, st.Nickname ?? "");
                return;
            }

            if (string.Equals(st.Status, "expired", StringComparison.OrdinalIgnoreCase))
            {
                FailAttempt(seq, LoginFailureKind.Expired, "连接已过期", "登录会话已超时，请点击「刷新连接」");
                return;
            }

            if (string.Equals(st.Status, "scanned", StringComparison.OrdinalIgnoreCase) && !_qrScanned)
            {
                _qrScanned = true;
                UpdateSnapshot(LoginFlowState.WaitingPhone, LoginFailureKind.None, "已扫码，等待手机确认", BuildCompanionHint());
            }
        }

        private double NormalizeExpireDurationSeconds(long rawExpire, double nowSeconds)
        {
            if (rawExpire <= 0) return DefaultSessionExpireSeconds;
            // Upstream may return either relative seconds (e.g. 180) OR epoch seconds (e.g. 1765000000) OR epoch ms
            if (rawExpire > 100000000000L)
            {
                double diff = (rawExpire / 1000.0) - nowSeconds;
                return diff >= 20.0 && diff <= 600.0 ? diff : DefaultSessionExpireSeconds;
            }
            if (rawExpire > 1000000000L)
            {
                double diff = rawExpire - nowSeconds;
                return diff >= 20.0 && diff <= 600.0 ? diff : DefaultSessionExpireSeconds;
            }
            return rawExpire >= 20 && rawExpire <= 600 ? rawExpire : DefaultSessionExpireSeconds;
        }

        private string BuildCompanionHint()
        {
            if (string.IsNullOrEmpty(_companionUrl))
            {
                return "正在准备伴侣地址，请确保头显已连接 Wi-Fi";
            }
            if (_isPlainHttp)
            {
                return "仅限可信局域网内使用（HTTP 明文连接，请勿在公共 Wi-Fi 输入敏感信息）";
            }
            return "请在同 Wi-Fi 下的手机或电脑浏览器中完成确认";
        }

        private void CompleteSuccess(long seq, string nickname)
        {
            if (seq != _attemptId || _successFiredForAttempt) return;
            _successFiredForAttempt = true;
            InvalidatePendingTasksOnly();

            UpdateSnapshot(
                LoginFlowState.LoggedIn,
                LoginFailureKind.None,
                string.IsNullOrEmpty(nickname) ? "已登录" : ("已登录 · " + nickname),
                "正在同步推荐内容…",
                nickname);

            if (LoginSucceeded != null)
            {
                LoginSucceeded(nickname ?? "");
            }
        }

        private void FailAttempt(long seq, LoginFailureKind kind, string statusText, string detailText)
        {
            if (seq != _attemptId) return;
            InvalidatePendingTasksOnly();
            _qrToken = "";
            _qrBase64 = "";

            UpdateSnapshot(LoginFlowState.Failed, kind, statusText, detailText);
        }

        private void UpdateSnapshot(LoginFlowState state, LoginFailureKind failureKind, string statusText, string detailText, string nickname = "")
        {
            Snapshot = new LoginSessionSnapshot
            {
                State = state,
                FailureKind = failureKind,
                AttemptId = _attemptId,
                RetryCount = _retryCount,
                CompanionUrl = _companionUrl ?? "",
                IsCompanionPlainHttp = _isPlainHttp,
                StatusText = statusText ?? "",
                DetailText = detailText ?? "",
                HasOptionalQr = !string.IsNullOrEmpty(_qrBase64),
                QrBase64 = _qrBase64 ?? "",
                Nickname = nickname ?? ""
            };
            EmitState();
        }

        private void EmitState()
        {
            if (StateChanged != null)
            {
                StateChanged(Snapshot);
            }
        }

        private void InvalidateAttempt()
        {
            _attemptId++;
            InvalidatePendingTasksOnly();
            _qrToken = "";
            _qrBase64 = "";
            _qrScanned = false;
            _successFiredForAttempt = false;
        }

        private void InvalidatePendingTasksOnly()
        {
            _activeInitTask = null;
            _activePollTask = null;
            if (_attemptCts != null)
            {
                try { _attemptCts.Cancel(); } catch { }
                try { _attemptCts.Dispose(); } catch { }
                _attemptCts = null;
            }
        }
    }
}
