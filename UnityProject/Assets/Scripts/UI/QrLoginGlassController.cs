using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using PhotonVR.Core;
using PhotonVR.Rendering;
using PhotonVR.Sources;
using PhotonVR.XR;
using UnityEngine;
using UnityEngine.UI;

namespace PhotonVR.UI
{
    /// <summary>
    /// Round 3 Stage B Independent World-Space Phone Number + Optional Companion Login Modal Controller.
    /// - Default: 1-step-per-screen in-headset phone number login with shared 3-column big numeric keypad
    ///   (1..9, 清空 / 0 / 退格, >= 3.0 deg vertical / 7.8 deg horizontal hit targets at 1.30m).
    /// - Secondary "其他方式" starts LAN companion server lazily on-demand and stops it immediately on exit/close/success.
    /// - Supports already-logged-in Account Summary + Logout view.
    /// - Supports temporary MR Passthrough peek ("透视看手机") while in Dark Theater without moving the modal card,
    ///   restoring Dark Theater cleanly on toggle-off or close.
    /// - Strict privacy: ZERO logging of phone numbers, OTP codes, keystroke order, tokens, or raw error payloads;
    ///   clears all sensitive inputs on close, focus loss, unmount, or success.
    /// </summary>
    public sealed class QrLoginGlassController : MonoBehaviour
    {
        private sealed class DouyinPhoneServiceAdapter : IPhoneLoginService
        {
            private readonly DouyinMediaSource _source;

            public DouyinPhoneServiceAdapter(DouyinMediaSource source)
            {
                _source = source;
            }

            public bool IsBridgeAvailable { get { return _source != null && DouyinMediaSource.IsNativeBridgeAvailable; } }
            public bool CheckIsLoggedIn() { return _source != null && _source.IsLoggedIn(); }
            public string GetAccountNickname()
            {
                if (_source == null) return "";
                DouyinAccountSummary summary = _source.GetAccountSummary();
                return summary != null ? (summary.nickname ?? "") : "";
            }
            public void Logout() { if (_source != null) _source.Logout(); }
            public void StartCompanionServer() { if (_source != null) _source.StartLoginCompanion(); }
            public void StopCompanionServer() { if (_source != null) _source.StopLoginCompanion(); }

            public async Task<SmsLoginResult> SendSmsCodeAsync(string mobileDigits, CancellationToken ct)
            {
                if (_source == null)
                {
                    return new SmsLoginResult { Ok = false, SafeMessage = "当前构建未启用登录桥接" };
                }
                DouyinSmsResponse resp = await _source.SendSmsLoginCodeAsync(mobileDigits);
                if (ct.IsCancellationRequested || resp == null)
                {
                    return new SmsLoginResult { Ok = false, SafeMessage = "发送已取消或无响应" };
                }
                return new SmsLoginResult
                {
                    Ok = resp.ok,
                    LoggedIn = resp.loggedIn,
                    RiskBlocked = resp.riskBlocked,
                    ErrorCode = resp.errorCode,
                    Nickname = resp.nickname ?? "",
                    SafeMessage = SanitizeUserMessage(resp.message, resp.error, "发送验证码失败，请稍后重试")
                };
            }

            public async Task<SmsLoginResult> SubmitSmsLoginAsync(string mobileDigits, string codeDigits, CancellationToken ct)
            {
                if (_source == null)
                {
                    return new SmsLoginResult { Ok = false, SafeMessage = "当前构建未启用登录桥接" };
                }
                DouyinSmsResponse resp = await _source.SubmitSmsLoginAsync(mobileDigits, codeDigits);
                if (ct.IsCancellationRequested || resp == null)
                {
                    return new SmsLoginResult { Ok = false, SafeMessage = "登录已取消或无响应" };
                }
                return new SmsLoginResult
                {
                    Ok = resp.ok,
                    LoggedIn = resp.loggedIn,
                    RiskBlocked = resp.riskBlocked,
                    ErrorCode = resp.errorCode,
                    Nickname = resp.nickname ?? "",
                    SafeMessage = SanitizeUserMessage(resp.message, resp.error, "验证码有误或已过期，请重新输入")
                };
            }

            private static string SanitizeUserMessage(string msg, string err, string fallback)
            {
                string chosen = !string.IsNullOrWhiteSpace(msg) ? msg : err;
                if (string.IsNullOrWhiteSpace(chosen)) return fallback;
                if (chosen.Length > 48 || chosen.IndexOf("http", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return fallback;
                }
                return chosen.Trim();
            }
        }

        private sealed class DouyinCompanionServiceAdapter : ILoginFlowService
        {
            private readonly DouyinMediaSource _source;
            public DouyinCompanionServiceAdapter(DouyinMediaSource source) { _source = source; }
            public bool IsBridgeAvailable { get { return _source != null && DouyinMediaSource.IsNativeBridgeAvailable; } }
            public string GetCompanionUrl() { return _source != null ? _source.GetLoginCompanionUrl() : ""; }
            public bool CheckIsLoggedIn() { return _source != null && _source.IsLoggedIn(); }

            public async Task<LoginQrInitResult> RequestOptionalQrAsync(CancellationToken ct)
            {
                if (_source == null) return new LoginQrInitResult { Ok = false, Error = "未启用桥接" };
                DouyinQrResponse r = await _source.RequestQrCodeAsync();
                if (ct.IsCancellationRequested || r == null) return new LoginQrInitResult { Ok = false, Error = "已取消" };
                return new LoginQrInitResult { Ok = r.ok, Token = r.token ?? "", QrBase64 = r.qrcodeBase64 ?? "", ExpireTime = r.expireTime, Error = r.error ?? "" };
            }

            public async Task<LoginQrPollResult> PollOptionalQrAsync(string token, CancellationToken ct)
            {
                if (_source == null) return new LoginQrPollResult { Ok = false, Error = "未启用桥接" };
                DouyinQrStatusResponse st = await _source.PollQrStatusAsync(token);
                if (ct.IsCancellationRequested || st == null) return new LoginQrPollResult { Ok = false, Error = "已取消" };
                return new LoginQrPollResult { Ok = st.ok, Status = st.status ?? "", LoggedIn = st.loggedIn, Nickname = st.nickname ?? "", Error = st.error ?? "" };
            }
        }

        private const float ModalDistanceMeters = 1.30f;
        private const float ModalPitchDownDegrees = 2.0f;
        private const float ModalWidthMeters = 0.68f;
        private const float ModalHeightMeters = 0.78f;
        private const int ModalTextRenderQueue = 3162;

        [Header("Independent Modal References")]
        [SerializeField] private GameObject modalRoot;
        [SerializeField] private Text titleLabel;
        [SerializeField] private Text subtitleLabel;
        [SerializeField] private Text inputDisplayLabel;
        [SerializeField] private Text statusDotLabel;
        [SerializeField] private Text statusLabel;
        [SerializeField] private Text companionInfoLabel;
        [SerializeField] private Text footerLabel;
        [SerializeField] private GameObject keypadContainer;
        [SerializeField] private SpatialGlassButton[] keypadButtons; // 12 slots: 1..9, 清空, 0, 退格
        [SerializeField] private SpatialGlassButton btnClose;
        [SerializeField] private SpatialGlassButton btnPeekPassthrough;
        [SerializeField] private SpatialGlassButton btnPrimaryAction;
        [SerializeField] private SpatialGlassButton btnSecondaryLeft;
        [SerializeField] private SpatialGlassButton btnSecondaryRight;

        private Camera _mainCamera;
        private Transform _videoScreenRoot;
        private EnvironmentModeController _environmentController;
        private AmbientLightSampler _ambientSampler;
        private DouyinMediaSource _activeSource;

        private PhoneLoginFlowController _phoneFlow;
        private LoginFlowController _companionFlow;
        private Action<string> _onLoginSuccess;
        private Action _onClosed;
        private Action _onLoggedOut;
        private bool _pendingOpenAfterTracking;
        private bool _closingForSuccess;
        private bool _openedFromDarkTheater;
        private bool _tempPassthroughPeekActive;
        private Material _modalTextMat;

        private readonly List<KeyValuePair<Renderer, bool>> _hiddenScreenRenderers = new List<KeyValuePair<Renderer, bool>>();
        private readonly List<KeyValuePair<Canvas, bool>> _hiddenScreenCanvases = new List<KeyValuePair<Canvas, bool>>();

        public bool IsOpen { get { return (modalRoot != null && modalRoot.activeSelf) || _pendingOpenAfterTracking; } }
        public Transform ModalRootTransform { get { return modalRoot != null ? modalRoot.transform : null; } }

        public void ConfigureStageB(
            GameObject root,
            Text title,
            Text subtitle,
            Text inputDisplay,
            Text statusDot,
            Text status,
            Text companionInfo,
            Text footer,
            GameObject keypadRoot,
            SpatialGlassButton[] keyButtons,
            SpatialGlassButton closeButton,
            SpatialGlassButton peekButton,
            SpatialGlassButton primaryButton,
            SpatialGlassButton secondaryLeftButton,
            SpatialGlassButton secondaryRightButton)
        {
            modalRoot = root;
            titleLabel = title;
            subtitleLabel = subtitle;
            inputDisplayLabel = inputDisplay;
            statusDotLabel = statusDot;
            statusLabel = status;
            companionInfoLabel = companionInfo;
            footerLabel = footer;
            keypadContainer = keypadRoot;
            keypadButtons = keyButtons;
            btnClose = closeButton;
            btnPeekPassthrough = peekButton;
            btnPrimaryAction = primaryButton;
            btnSecondaryLeft = secondaryLeftButton;
            btnSecondaryRight = secondaryRightButton;

            if (modalRoot != null) modalRoot.SetActive(false);
        }

        public void BindSceneContext(
            Camera mainCam,
            Transform videoScreenRoot,
            EnvironmentModeController envCtrl = null,
            AmbientLightSampler ambient = null)
        {
            _mainCamera = mainCam;
            _videoScreenRoot = videoScreenRoot;
            _environmentController = envCtrl;
            _ambientSampler = ambient;
        }

        private void Awake()
        {
            ApplyModalTextStyle(titleLabel, new Color(0.953f, 0.965f, 0.980f, 1f));
            ApplyModalTextStyle(subtitleLabel, new Color(0.69f, 0.74f, 0.80f, 0.96f));
            ApplyModalTextStyle(inputDisplayLabel, new Color(0.96f, 0.98f, 1.0f, 1f));
            ApplyModalTextStyle(statusDotLabel, new Color(0.32f, 0.86f, 0.74f, 1f));
            ApplyModalTextStyle(statusLabel, new Color(0.92f, 0.95f, 0.98f, 0.98f));
            ApplyModalTextStyle(companionInfoLabel, new Color(0.76f, 0.81f, 0.87f, 0.95f));
            ApplyModalTextStyle(footerLabel, new Color(0.68f, 0.73f, 0.80f, 0.85f));

            if (btnClose != null)
            {
                ApplyButtonTextMaterial(btnClose, new Color(0.94f, 0.96f, 0.98f, 1f));
                btnClose.Clicked += HandleCloseRequested;
            }
            if (btnPeekPassthrough != null)
            {
                ApplyButtonTextMaterial(btnPeekPassthrough, new Color(0.92f, 0.95f, 0.98f, 1f));
                btnPeekPassthrough.Clicked += HandleTogglePassthroughPeek;
            }
            if (btnPrimaryAction != null)
            {
                ApplyButtonTextMaterial(btnPrimaryAction, new Color(0.08f, 0.11f, 0.15f, 1f));
                btnPrimaryAction.Clicked += HandlePrimaryActionClicked;
            }
            if (btnSecondaryLeft != null)
            {
                ApplyButtonTextMaterial(btnSecondaryLeft, new Color(0.94f, 0.96f, 0.98f, 1f));
                btnSecondaryLeft.Clicked += HandleSecondaryLeftClicked;
            }
            if (btnSecondaryRight != null)
            {
                ApplyButtonTextMaterial(btnSecondaryRight, new Color(0.94f, 0.96f, 0.98f, 1f));
                btnSecondaryRight.Clicked += HandleSecondaryRightClicked;
            }

            if (keypadButtons != null)
            {
                for (int i = 0; i < keypadButtons.Length; i++)
                {
                    SpatialGlassButton keyBtn = keypadButtons[i];
                    if (keyBtn == null) continue;
                    ApplyButtonTextMaterial(keyBtn, new Color(0.95f, 0.97f, 0.99f, 1f));
                    int slotIndex = i;
                    keyBtn.Clicked += () => HandleKeypadSlotPressed(slotIndex);
                }
            }

            if (modalRoot != null) modalRoot.SetActive(false);
        }

        public void Open(DouyinMediaSource source, Action<string> onLoginSuccess, Action onClosed, Action onLoggedOut = null)
        {
            _activeSource = source;
            _onLoginSuccess = onLoginSuccess;
            _onClosed = onClosed;
            _onLoggedOut = onLoggedOut;
            _closingForSuccess = false;
            _tempPassthroughPeekActive = false;
            _openedFromDarkTheater = _environmentController != null && _environmentController.CurrentMode == EnvironmentMode.DarkTheater;

            TeardownFlows();

            _phoneFlow = new PhoneLoginFlowController(new DouyinPhoneServiceAdapter(source), () => Time.realtimeSinceStartupAsDouble);
            _phoneFlow.StateChanged += OnPhoneFlowStateChanged;
            _phoneFlow.LoginSucceeded += OnAnyLoginSucceeded;
            _phoneFlow.LoggedOut += HandleLoggedOut;

            XRHeadPoseTracker tracker = _mainCamera != null ? _mainCamera.GetComponent<XRHeadPoseTracker>() : null;
            bool needWaitTracking = Application.platform == RuntimePlatform.Android && tracker != null && !tracker.HasValidPose;
            if (needWaitTracking)
            {
                _pendingOpenAfterTracking = true;
                return;
            }

            ShowCenteredAndStartFlow();
        }

        public void Close()
        {
            _pendingOpenAfterTracking = false;
            bool wasVisible = modalRoot != null && modalRoot.activeSelf;

            RestoreDarkTheaterIfPeeking();
            TeardownFlows();

            if (modalRoot != null) modalRoot.SetActive(false);
            RestoreHiddenScreenContent();

            if (wasVisible && !_closingForSuccess)
            {
                Debug.Log("[PhotonLoginModal] Closed reason=cancel");
            }
            Action cb = _onClosed;
            _onClosed = null;
            if (cb != null && !_closingForSuccess)
            {
                cb();
            }
        }

        public void OnFocusLostOrUnmounted()
        {
            if (_phoneFlow != null && _phoneFlow.IsOpen)
            {
                _phoneFlow.OnFocusLostOrUnmounted();
            }
        }

        public void OnHeadsetRemounted()
        {
            if (modalRoot != null && modalRoot.activeSelf)
            {
                RecenterModal();
            }
        }

        public void RecenterModal()
        {
            if (modalRoot == null || _mainCamera == null) return;
            RestoreHiddenScreenContent();
            PositionModalInFrontOfEye(out float relAngleDeg, out bool bothEyesInMargin);
            bool hidNear = HideNearOrIntersectingScreenIfNeeded();
            Debug.Log(string.Format(
                "[PhotonLoginModal] Recenter relAngleDeg={0:F2} distM={1:F2} bothEyesInMargin={2} nearScreenHidden={3}",
                relAngleDeg, ModalDistanceMeters, bothEyesInMargin, hidNear));
        }

        private void Update()
        {
            if (_pendingOpenAfterTracking)
            {
                XRHeadPoseTracker tracker = _mainCamera != null ? _mainCamera.GetComponent<XRHeadPoseTracker>() : null;
                if (tracker == null || tracker.HasValidPose)
                {
                    _pendingOpenAfterTracking = false;
                    ShowCenteredAndStartFlow();
                }
                return;
            }

            if (modalRoot == null || !modalRoot.activeSelf) return;

            if (_phoneFlow != null) _phoneFlow.Tick();
            if (_companionFlow != null && _companionFlow.IsOpen) _companionFlow.Tick();

            PollKeyboardDigitsForTesting();
        }

        private void PollKeyboardDigitsForTesting()
        {
            if (_phoneFlow == null || !_phoneFlow.IsOpen) return;
            PhoneLoginStep step = _phoneFlow.Snapshot != null ? _phoneFlow.Snapshot.Step : PhoneLoginStep.Closed;
            if (step != PhoneLoginStep.PhoneEntry && step != PhoneLoginStep.CodeEntry) return;

            for (int d = 0; d <= 9; d++)
            {
                if (Input.GetKeyDown(KeyCode.Alpha0 + d) || Input.GetKeyDown(KeyCode.Keypad0 + d))
                {
                    _phoneFlow.AppendDigit((char)('0' + d));
                }
            }
            if (Input.GetKeyDown(KeyCode.Backspace)) _phoneFlow.Backspace();
            else if (Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter)) _phoneFlow.TriggerPrimaryAction();
        }

        private void ShowCenteredAndStartFlow()
        {
            if (modalRoot == null || _phoneFlow == null) return;

            PositionModalInFrontOfEye(out float relAngleDeg, out bool bothEyesInMargin);
            bool hidNear = HideNearOrIntersectingScreenIfNeeded();

            modalRoot.SetActive(true);
            UpdatePeekButtonVisibility();
            _phoneFlow.Open();

            bool companionRunning = _activeSource != null && _activeSource.IsLoginCompanionRunning();
            Debug.Log(string.Format(
                "[PhotonLoginModal] Open stage=B relAngleDeg={0:F2} distM={1:F2} bothEyesInMargin={2} nearScreenHidden={3} companionRunning={4}",
                relAngleDeg, ModalDistanceMeters, bothEyesInMargin, hidNear, companionRunning));
        }

        private void HandleKeypadSlotPressed(int slotIndex)
        {
            // Strict privacy: NEVER log which digit or slot was pressed!
            if (_phoneFlow == null) return;
            if (slotIndex >= 0 && slotIndex <= 8)
            {
                _phoneFlow.AppendDigit((char)('1' + slotIndex));
            }
            else if (slotIndex == 9)
            {
                _phoneFlow.ClearCurrentInput();
            }
            else if (slotIndex == 10)
            {
                _phoneFlow.AppendDigit('0');
            }
            else if (slotIndex == 11)
            {
                _phoneFlow.Backspace();
            }
        }

        private void HandlePrimaryActionClicked()
        {
            if (_phoneFlow == null || _phoneFlow.Snapshot == null) return;
            PhoneLoginStep step = _phoneFlow.Snapshot.Step;
            if (step == PhoneLoginStep.CompanionMode)
            {
                if (_companionFlow != null) _companionFlow.Retry();
                return;
            }
            _phoneFlow.TriggerPrimaryAction();
        }

        private void HandleSecondaryLeftClicked()
        {
            if (_phoneFlow == null || _phoneFlow.Snapshot == null) return;
            PhoneLoginStep step = _phoneFlow.Snapshot.Step;
            switch (step)
            {
                case PhoneLoginStep.PhoneEntry:
                    StartCompanionMode();
                    break;
                case PhoneLoginStep.CodeEntry:
                    _phoneFlow.BackToPhoneEntry();
                    break;
                case PhoneLoginStep.CompanionMode:
                    StopCompanionFlowOnly();
                    _phoneFlow.ExitCompanionModeToPhone();
                    break;
                case PhoneLoginStep.AccountSummary:
                    Close();
                    break;
            }
        }

        private void HandleSecondaryRightClicked()
        {
            if (_phoneFlow == null || _phoneFlow.Snapshot == null) return;
            PhoneLoginStep step = _phoneFlow.Snapshot.Step;
            if (step == PhoneLoginStep.CodeEntry)
            {
                _phoneFlow.RequestResendCode();
            }
            else
            {
                Close();
            }
        }

        private void HandleCloseRequested()
        {
            Close();
        }

        private void HandleTogglePassthroughPeek()
        {
            if (!_openedFromDarkTheater || _environmentController == null) return;
            _tempPassthroughPeekActive = !_tempPassthroughPeekActive;
            _environmentController.SetTemporaryPassthroughPeek(_tempPassthroughPeekActive);
            UpdatePeekButtonVisibility();
            Debug.Log("[PhotonLoginModal] PassthroughPeek active=" + _tempPassthroughPeekActive);
        }

        private void RestoreDarkTheaterIfPeeking()
        {
            if (_tempPassthroughPeekActive && _openedFromDarkTheater && _environmentController != null)
            {
                _tempPassthroughPeekActive = false;
                _environmentController.SetTemporaryPassthroughPeek(false);
            }
        }

        private void UpdatePeekButtonVisibility()
        {
            if (btnPeekPassthrough == null) return;
            bool show = _openedFromDarkTheater && _environmentController != null;
            btnPeekPassthrough.gameObject.SetActive(show);
            if (show)
            {
                btnPeekPassthrough.IsActive = _tempPassthroughPeekActive;
                btnPeekPassthrough.SetLabel(_tempPassthroughPeekActive ? "回影院" : "透视看手机");
            }
        }

        private void StartCompanionMode()
        {
            if (_phoneFlow == null) return;
            _phoneFlow.EnterCompanionMode();
            StopCompanionFlowOnly();

            _companionFlow = new LoginFlowController(new DouyinCompanionServiceAdapter(_activeSource), () => Time.realtimeSinceStartupAsDouble);
            _companionFlow.StateChanged += OnCompanionStateChanged;
            _companionFlow.LoginSucceeded += OnAnyLoginSucceeded;
            _companionFlow.Open();
            Debug.Log("[PhotonLoginModal] Mode=Companion startedOnDemand=true");
        }

        private void StopCompanionFlowOnly()
        {
            if (_companionFlow != null)
            {
                _companionFlow.StateChanged -= OnCompanionStateChanged;
                _companionFlow.LoginSucceeded -= OnAnyLoginSucceeded;
                _companionFlow.Close();
                _companionFlow = null;
            }
            if (_activeSource != null)
            {
                _activeSource.StopLoginCompanion();
            }
        }

        private void TeardownFlows()
        {
            StopCompanionFlowOnly();
            if (_phoneFlow != null)
            {
                _phoneFlow.StateChanged -= OnPhoneFlowStateChanged;
                _phoneFlow.LoginSucceeded -= OnAnyLoginSucceeded;
                _phoneFlow.LoggedOut -= HandleLoggedOut;
                _phoneFlow.Close();
                _phoneFlow = null;
            }
        }

        private void HandleLoggedOut()
        {
            if (_onLoggedOut != null) _onLoggedOut();
        }

        private void OnPhoneFlowStateChanged(PhoneLoginSnapshot snap)
        {
            if (snap == null || snap.Step == PhoneLoginStep.Closed) return;
            if (snap.Step == PhoneLoginStep.CompanionMode) return; // Companion flow renders its own status

            if (titleLabel != null) titleLabel.text = snap.TitleText;
            if (subtitleLabel != null) subtitleLabel.text = snap.SubtitleText;
            if (inputDisplayLabel != null) inputDisplayLabel.text = snap.FormattedInputDisplay;
            if (statusLabel != null) statusLabel.text = snap.StatusText;

            bool showKeypad = snap.Step == PhoneLoginStep.PhoneEntry || snap.Step == PhoneLoginStep.CodeEntry;
            if (keypadContainer != null) keypadContainer.SetActive(showKeypad);
            if (companionInfoLabel != null)
            {
                bool showAccountNote = snap.Step == PhoneLoginStep.AccountSummary || snap.Step == PhoneLoginStep.SendingCode || snap.Step == PhoneLoginStep.Submitting;
                companionInfoLabel.gameObject.SetActive(showAccountNote);
                if (snap.Step == PhoneLoginStep.AccountSummary)
                {
                    companionInfoLabel.text = "当前账号已授权本机观看抖音推荐、关注、评论与弹幕。\n如需切换账号，请点击下方「退出登录」。";
                }
                else if (snap.Step == PhoneLoginStep.SendingCode)
                {
                    companionInfoLabel.text = "正在请求短信验证码，请留意手机短信…";
                }
                else if (snap.Step == PhoneLoginStep.Submitting)
                {
                    companionInfoLabel.text = "正在验证登录信息，请稍候…";
                }
            }

            if (statusDotLabel != null)
            {
                if (snap.IsError) statusDotLabel.color = new Color(1.0f, 0.506f, 0.439f, 1f);
                else if (snap.Step == PhoneLoginStep.LoggedIn || snap.Step == PhoneLoginStep.AccountSummary) statusDotLabel.color = new Color(0.28f, 0.88f, 0.48f, 1f);
                else if (snap.Step == PhoneLoginStep.SendingCode || snap.Step == PhoneLoginStep.Submitting) statusDotLabel.color = new Color(0.98f, 0.76f, 0.30f, 1f);
                else statusDotLabel.color = new Color(0.32f, 0.86f, 0.74f, 1f);
            }

            if (btnPrimaryAction != null)
            {
                btnPrimaryAction.SetLabel(snap.PrimaryActionLabel);
                btnPrimaryAction.IsActive = snap.PrimaryActionEnabled;
            }

            if (btnSecondaryLeft != null)
            {
                btnSecondaryLeft.gameObject.SetActive(snap.Step != PhoneLoginStep.SendingCode && snap.Step != PhoneLoginStep.Submitting && snap.Step != PhoneLoginStep.LoggedIn);
                if (snap.Step == PhoneLoginStep.PhoneEntry) btnSecondaryLeft.SetLabel("其他方式");
                else if (snap.Step == PhoneLoginStep.CodeEntry) btnSecondaryLeft.SetLabel("更换手机号");
                else if (snap.Step == PhoneLoginStep.AccountSummary) btnSecondaryLeft.SetLabel("关闭");
            }

            if (btnSecondaryRight != null)
            {
                btnSecondaryRight.gameObject.SetActive(snap.Step != PhoneLoginStep.AccountSummary && snap.Step != PhoneLoginStep.LoggedIn);
                if (snap.Step == PhoneLoginStep.CodeEntry)
                {
                    btnSecondaryRight.SetLabel(snap.ResendCooldownSeconds > 0
                        ? "重新发送 (" + snap.ResendCooldownSeconds + "s)"
                        : "重新发送");
                }
                else
                {
                    btnSecondaryRight.SetLabel("取消");
                }
            }
        }

        private void OnCompanionStateChanged(LoginSessionSnapshot snap)
        {
            if (snap == null || snap.State == LoginFlowState.Closed) return;

            if (titleLabel != null) titleLabel.text = "其他方式登录";
            if (subtitleLabel != null) subtitleLabel.text = "同一 Wi-Fi 下用手机或电脑浏览器打开";
            if (keypadContainer != null) keypadContainer.SetActive(false);

            if (inputDisplayLabel != null)
            {
                inputDisplayLabel.text = !string.IsNullOrEmpty(snap.CompanionUrl)
                    ? snap.CompanionUrl
                    : "正在启动局域网伴侣页…";
            }
            if (statusLabel != null) statusLabel.text = snap.StatusText;
            if (companionInfoLabel != null)
            {
                companionInfoLabel.gameObject.SetActive(true);
                companionInfoLabel.text = "在伴侣页支持手机短信或扫码完成验证。\n仅限可信局域网使用，退出本页后服务自动停止。";
            }
            if (statusDotLabel != null)
            {
                statusDotLabel.color = snap.State == LoginFlowState.Failed
                    ? new Color(1.0f, 0.506f, 0.439f, 1f)
                    : (snap.State == LoginFlowState.LoggedIn ? new Color(0.28f, 0.88f, 0.48f, 1f) : new Color(0.32f, 0.86f, 0.74f, 1f));
            }
            if (btnPrimaryAction != null) btnPrimaryAction.SetLabel(snap.State == LoginFlowState.Failed ? "重试连接" : "刷新连接");
            if (btnSecondaryLeft != null)
            {
                btnSecondaryLeft.gameObject.SetActive(true);
                btnSecondaryLeft.SetLabel("手机号登录");
            }
            if (btnSecondaryRight != null)
            {
                btnSecondaryRight.gameObject.SetActive(true);
                btnSecondaryRight.SetLabel("取消");
            }
        }

        private void OnAnyLoginSucceeded(string nickname)
        {
            if (_closingForSuccess) return;
            _closingForSuccess = true;
            Debug.Log("[PhotonLoginModal] State=LoggedIn success=true");
            StartCoroutine(FinishSuccessAfterFeedback(nickname));
        }

        private System.Collections.IEnumerator FinishSuccessAfterFeedback(string nickname)
        {
            yield return new WaitForSecondsRealtime(0.75f);

            Action<string> successCb = _onLoginSuccess;
            _onLoginSuccess = null;

            RestoreDarkTheaterIfPeeking();
            TeardownFlows();
            if (modalRoot != null) modalRoot.SetActive(false);
            RestoreHiddenScreenContent();
            _closingForSuccess = false;

            if (successCb != null)
            {
                successCb(nickname ?? "");
            }
        }

        private void PositionModalInFrontOfEye(out float relAngleDeg, out bool bothEyesInMargin)
        {
            relAngleDeg = 0f;
            bothEyesInMargin = true;
            if (_mainCamera == null || modalRoot == null) return;

            Vector3 eyePos = _mainCamera.transform.position;
            Vector3 gazeForward = _mainCamera.transform.forward;
            if (gazeForward.sqrMagnitude < 0.0001f) gazeForward = Vector3.forward;
            gazeForward.Normalize();

            Vector3 flatForward = Vector3.ProjectOnPlane(gazeForward, Vector3.up);
            if (flatForward.sqrMagnitude < 0.001f) flatForward = Vector3.forward;
            flatForward.Normalize();

            float gazePitchDeg = Mathf.Asin(Mathf.Clamp(gazeForward.y, -0.85f, 0.85f)) * Mathf.Rad2Deg;
            float clampedPitchDeg = Mathf.Clamp(gazePitchDeg, -30f, 35f);
            Quaternion eyeNoRoll = Quaternion.LookRotation(flatForward, Vector3.up) * Quaternion.Euler(-clampedPitchDeg, 0f, 0f);
            Quaternion targetDirRot = eyeNoRoll * Quaternion.Euler(ModalPitchDownDegrees, 0f, 0f);
            Vector3 targetDir = (targetDirRot * Vector3.forward).normalized;

            Vector3 modalPos = eyePos + targetDir * ModalDistanceMeters;
            modalRoot.transform.position = modalPos;
            modalRoot.transform.rotation = Quaternion.LookRotation(targetDir, Vector3.up);
            modalRoot.transform.localScale = Vector3.one;

            relAngleDeg = Vector3.Angle(gazeForward, (modalPos - eyePos).normalized);
            bothEyesInMargin = CheckCornersInStereoMargin();
        }

        private bool CheckCornersInStereoMargin()
        {
            if (_mainCamera == null || modalRoot == null) return true;
            float hw = ModalWidthMeters * 0.5f;
            float hh = ModalHeightMeters * 0.5f;
            Vector3[] localCorners =
            {
                new Vector3(-hw, -hh, 0f),
                new Vector3(hw, -hh, 0f),
                new Vector3(-hw, hh, 0f),
                new Vector3(hw, hh, 0f)
            };

            if (_mainCamera.stereoEnabled)
            {
                Camera.StereoscopicEye[] eyes = { Camera.StereoscopicEye.Left, Camera.StereoscopicEye.Right };
                for (int e = 0; e < eyes.Length; e++)
                {
                    Matrix4x4 vp = _mainCamera.GetStereoProjectionMatrix(eyes[e]) * _mainCamera.GetStereoViewMatrix(eyes[e]);
                    for (int i = 0; i < localCorners.Length; i++)
                    {
                        Vector3 wp = modalRoot.transform.TransformPoint(localCorners[i]);
                        Vector4 clip = vp * new Vector4(wp.x, wp.y, wp.z, 1f);
                        if (clip.w <= 0.01f) return false;
                        float nx = clip.x / clip.w;
                        float ny = clip.y / clip.w;
                        if (Mathf.Abs(nx) > 0.90f || Mathf.Abs(ny) > 0.90f) return false;
                    }
                }
                return true;
            }

            Vector3 eyePos = _mainCamera.transform.position;
            Vector3 fwd = _mainCamera.transform.forward;
            for (int i = 0; i < localCorners.Length; i++)
            {
                Vector3 wp = modalRoot.transform.TransformPoint(localCorners[i]);
                if (Vector3.Angle(fwd, (wp - eyePos).normalized) > 38f) return false;
            }
            return true;
        }

        private bool HideNearOrIntersectingScreenIfNeeded()
        {
            RestoreHiddenScreenContent();
            if (_videoScreenRoot == null || _mainCamera == null || modalRoot == null) return false;

            Vector3 eyePos = _mainCamera.transform.position;
            Vector3 modalPos = modalRoot.transform.position;
            Vector3 toModal = (modalPos - eyePos).normalized;

            Renderer[] renderers = _videoScreenRoot.GetComponentsInChildren<Renderer>(true);
            bool conflict = false;
            for (int i = 0; i < renderers.Length; i++)
            {
                Renderer r = renderers[i];
                if (r == null || !r.enabled) continue;
                Bounds b = r.bounds;
                if (Vector3.Distance(b.ClosestPoint(modalPos), modalPos) < 0.45f)
                {
                    conflict = true;
                    break;
                }
                float projDist = Vector3.Dot(b.ClosestPoint(eyePos) - eyePos, toModal);
                if (projDist > 0.05f && projDist < ModalDistanceMeters + 0.20f)
                {
                    conflict = true;
                    break;
                }
            }

            if (!conflict) return false;

            for (int i = 0; i < renderers.Length; i++)
            {
                Renderer r = renderers[i];
                if (r == null) continue;
                _hiddenScreenRenderers.Add(new KeyValuePair<Renderer, bool>(r, r.enabled));
                r.enabled = false;
            }
            Canvas[] canvases = _videoScreenRoot.GetComponentsInChildren<Canvas>(true);
            for (int i = 0; i < canvases.Length; i++)
            {
                Canvas c = canvases[i];
                if (c == null) continue;
                _hiddenScreenCanvases.Add(new KeyValuePair<Canvas, bool>(c, c.enabled));
                c.enabled = false;
            }
            return true;
        }

        private void RestoreHiddenScreenContent()
        {
            for (int i = 0; i < _hiddenScreenRenderers.Count; i++)
            {
                if (_hiddenScreenRenderers[i].Key != null) _hiddenScreenRenderers[i].Key.enabled = _hiddenScreenRenderers[i].Value;
            }
            _hiddenScreenRenderers.Clear();

            for (int i = 0; i < _hiddenScreenCanvases.Count; i++)
            {
                if (_hiddenScreenCanvases[i].Key != null) _hiddenScreenCanvases[i].Key.enabled = _hiddenScreenCanvases[i].Value;
            }
            _hiddenScreenCanvases.Clear();
        }

        private void ApplyModalTextStyle(Text txt, Color color)
        {
            if (txt == null) return;
            SpatialFontUtility.ApplyChineseFont(txt);
            txt.color = color;
            EnsureModalTextMaterial();
            if (_modalTextMat != null) txt.material = _modalTextMat;
        }

        private void ApplyButtonTextMaterial(SpatialGlassButton btn, Color color)
        {
            if (btn == null) return;
            Text txt = btn.GetComponentInChildren<Text>(true);
            ApplyModalTextStyle(txt, color);
        }

        private void EnsureModalTextMaterial()
        {
            if (_modalTextMat != null) return;
            Material baseMat = Canvas.GetDefaultCanvasMaterial();
            if (baseMat != null)
            {
                _modalTextMat = new Material(baseMat);
                _modalTextMat.renderQueue = ModalTextRenderQueue;
            }
        }

        private void OnDestroy()
        {
            if (btnClose != null) btnClose.Clicked -= HandleCloseRequested;
            if (btnPeekPassthrough != null) btnPeekPassthrough.Clicked -= HandleTogglePassthroughPeek;
            if (btnPrimaryAction != null) btnPrimaryAction.Clicked -= HandlePrimaryActionClicked;
            if (btnSecondaryLeft != null) btnSecondaryLeft.Clicked -= HandleSecondaryLeftClicked;
            if (btnSecondaryRight != null) btnSecondaryRight.Clicked -= HandleSecondaryRightClicked;
            RestoreDarkTheaterIfPeeking();
            TeardownFlows();
            RestoreHiddenScreenContent();
            if (_modalTextMat != null)
            {
                Destroy(_modalTextMat);
                _modalTextMat = null;
            }
        }
    }
}
