using System;
using System.Collections.Generic;
using System.Globalization;

namespace PhotonVR.XR
{
    /// <summary>
    /// Configuration options for DisplayRefreshRateController (tolerances, timeouts, coalescing, verified Auto profiles).
    /// By default, VerifiedAuto90DeviceProfiles is empty so Auto keeps the system refresh rate until long real-device testing passes.
    /// </summary>
    public sealed class DisplayRefreshRateOptions
    {
        public float MatchToleranceHz = 0.5f;
        public float ReadbackToleranceHz = 0.5f;
        public float ReadbackTimeoutSeconds = 2.0f;
        public float PeriodicReadbackIntervalSeconds = 0.5f;
        public float RecoveryCoalesceWindowSeconds = 0.35f;
        public string DeviceProfileName = string.Empty;

        /// <summary>
        /// Explicitly verified device profile identifiers allowed to auto-prefer 90 Hz.
        /// Empty by default; 120 Hz is always manual-only and never auto-selected.
        /// </summary>
        public string[] VerifiedAuto90DeviceProfiles = Array.Empty<string>();
    }

    /// <summary>
    /// Deterministic state machine managing XR display refresh rate enumeration, request, readback confirmation,
    /// generation-based cancellation, failure recovery/fallback, Auto policy, and lifecycle event coalescing.
    /// </summary>
    public sealed class DisplayRefreshRateController
    {
        private static readonly RefreshRatePreference[] AllPreferences =
        {
            RefreshRatePreference.Auto,
            RefreshRatePreference.Hz72,
            RefreshRatePreference.Hz80,
            RefreshRatePreference.Hz90,
            RefreshRatePreference.Hz120
        };

        private readonly IDisplayRefreshRateDriver _driver;
        private readonly float _matchToleranceHz;
        private readonly float _readbackToleranceHz;
        private readonly float _readbackTimeoutSeconds;
        private readonly float _periodicReadbackIntervalSeconds;
        private readonly float _recoveryCoalesceWindowSeconds;
        private readonly string _deviceProfileName;
        private readonly HashSet<string> _verifiedAuto90Profiles;

        private RefreshRatePreference _preference = RefreshRatePreference.Auto;
        private int _autoNominal = 90, _candidateNominal;
        private long _candidateSource;
        private float _stableSeconds, _cooldownSeconds;
        private float? _requestedHz;
        private float? _actualHz;
        private float? _lastConfirmedHz;
        private float[] _supportedRates = Array.Empty<float>();
        private bool _isSessionReady;
        private bool _enumerationSucceeded;
        private RefreshRateRequestState _state = RefreshRateRequestState.WaitingForSession;
        private string _fallbackReason = "uninitialized";
        private string _statusMessage = string.Empty;

        private int _generation;
        private bool _initialized;

        // Pending request / readback verification state
        private bool _pendingRequest;
        private int _pendingGeneration;
        private float _pendingTargetHz;
        private float _pendingElapsedSec;
        private bool _pendingIsRecovery;
        private RefreshRateRequestState _recoveryTriggerState;

        // Periodic readback & session tracking
        private float _periodicReadbackTimer;
        private bool _hasObservedSession;
        private int _lastSessionToken;
        private bool _lastDriverSessionReady;

        // Foreground & recovery coalescing
        private bool _hasFocus = true;
        private bool _isPaused;
        private bool _isHeadsetMounted = true;
        private bool _recoveryPending;
        private bool _recoveryRetryUsedInEpisode;
        private float _elapsedSinceLastRecoverySec = float.PositiveInfinity;

        private RefreshRateSnapshot _snapshot;

        public event Action<RefreshRateSnapshot> StateChanged;

        public int RecoveryExecutionsCount { get; private set; }
        public int CoalescedRecoveryEventsCount { get; private set; }

        public RefreshRateSnapshot CurrentSnapshot { get { return _snapshot; } }
        public RefreshRatePreference Preference { get { return _preference; } }
        public float? RequestedHz { get { return _requestedHz; } }
        public float? ActualHz { get { return _actualHz; } }
        public float? LastConfirmedHz { get { return _lastConfirmedHz; } }
        public float[] SupportedRates { get { return (float[])_supportedRates.Clone(); } }
        public RefreshRateRequestState State { get { return _state; } }
        public string StatusMessage { get { return _statusMessage; } }
        public string FallbackReason { get { return _fallbackReason; } }
        public bool IsRequestInFlight { get { return _pendingRequest && _state == RefreshRateRequestState.Requesting; } }
        public bool IsSessionReady { get { return _isSessionReady; } }
        public int ActiveGeneration { get { return _generation; } }

        public bool IsAvailableOnPlatform
        {
            get
            {
                return _driver != null && _driver.IsControlSupported && _isSessionReady && _enumerationSucceeded && _supportedRates.Length > 0;
            }
        }

        public bool IsAutoPrefer90Verified
        {
            get
            {
                return !string.IsNullOrEmpty(_deviceProfileName) && _verifiedAuto90Profiles.Contains(_deviceProfileName);
            }
        }

        private bool IsForegroundActive
        {
            get { return _hasFocus && !_isPaused && _isHeadsetMounted; }
        }

        public DisplayRefreshRateController(IDisplayRefreshRateDriver driver, DisplayRefreshRateOptions options = null)
        {
            _driver = driver ?? new UnityXRDisplayReadOnlyDriver();
            DisplayRefreshRateOptions opts = options ?? new DisplayRefreshRateOptions();

            _matchToleranceHz = opts.MatchToleranceHz > 0f ? opts.MatchToleranceHz : 0.5f;
            _readbackToleranceHz = opts.ReadbackToleranceHz > 0f ? opts.ReadbackToleranceHz : 0.5f;
            _readbackTimeoutSeconds = opts.ReadbackTimeoutSeconds > 0f ? opts.ReadbackTimeoutSeconds : 2.0f;
            _periodicReadbackIntervalSeconds = opts.PeriodicReadbackIntervalSeconds > 0f ? opts.PeriodicReadbackIntervalSeconds : 0.5f;
            _recoveryCoalesceWindowSeconds = opts.RecoveryCoalesceWindowSeconds >= 0f ? opts.RecoveryCoalesceWindowSeconds : 0.35f;
            _deviceProfileName = opts.DeviceProfileName ?? string.Empty;

            _verifiedAuto90Profiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (opts.VerifiedAuto90DeviceProfiles != null)
            {
                for (int i = 0; i < opts.VerifiedAuto90DeviceProfiles.Length; i++)
                {
                    string profile = opts.VerifiedAuto90DeviceProfiles[i];
                    if (!string.IsNullOrWhiteSpace(profile))
                    {
                        _verifiedAuto90Profiles.Add(profile.Trim());
                    }
                }
            }

            _snapshot = BuildSnapshot();
        }

        public void Initialize(RefreshRatePreference initialPreference)
        {
            _initialized = true;
            _autoNominal = 90;
            _candidateNominal = 0;
            _stableSeconds = _cooldownSeconds = 0f;
            _preference = SanitizePreference(initialPreference);
            _generation++;
            CancelPendingRequest();
            _recoveryPending = false;
            _recoveryRetryUsedInEpisode = false;
            _elapsedSinceLastRecoverySec = float.PositiveInfinity;
            _periodicReadbackTimer = 0f;

            PollSessionAndBootstrap(allowApplyPreference: true, isLifecycleRecovery: false);
            PublishSnapshot(forceNotify: true);
        }

        public bool SetPreference(RefreshRatePreference preference)
        {
            RefreshRatePreference sanitized = SanitizePreference(preference);
            bool prefChanged = sanitized != _preference;

            if (!prefChanged && _initialized && !_pendingRequest && _state == RefreshRateRequestState.Confirmed)
            {
                if (TryResolveDesiredRate(sanitized, out float? desiredHz, out _, out _) &&
                    desiredHz.HasValue &&
                    _actualHz.HasValue &&
                    Math.Abs(_actualHz.Value - desiredHz.Value) <= _readbackToleranceHz)
                {
                    return false;
                }
            }

            _initialized = true;
            if (prefChanged)
            {
                _autoNominal = 90;
                _candidateNominal = 0;
                _stableSeconds = _cooldownSeconds = 0f;
            }
            _preference = sanitized;
            _generation++;
            CancelPendingRequest();

            if (!_driver.IsControlSupported)
            {
                UpdateSessionStateFromDriver(out _);
                ReadActualRateOnce();
                ApplyUnsupportedStateForCurrentPreference(_driver.UnsupportedReason);
                PublishSnapshot(forceNotify: true);
                return true;
            }

            UpdateSessionStateFromDriver(out _);
            if (!_isSessionReady)
            {
                _requestedHz = null;
                _state = RefreshRateRequestState.WaitingForSession;
                _fallbackReason = "xr_session_not_ready";
                _statusMessage = string.Empty;
                PublishSnapshot(forceNotify: true);
                return true;
            }

            if (!_enumerationSucceeded)
            {
                EnumerateSupportedRates();
            }

            ReadActualRateOnce();
            ApplyPreferenceNow(_generation, isLifecycleRecovery: false);
            PublishSnapshot(forceNotify: true);
            return true;
        }

        public void ResetToDefault()
        {
            _initialized = true;
            _preference = RefreshRatePreference.Auto;
            _autoNominal = 90;
            _candidateNominal = 0;
            _stableSeconds = _cooldownSeconds = 0f;
            _generation++;
            CancelPendingRequest();
            _statusMessage = string.Empty;

            UpdateSessionStateFromDriver(out _);
            if (_isSessionReady)
            {
                if (_driver.IsControlSupported && !_enumerationSucceeded)
                {
                    EnumerateSupportedRates();
                }
                ReadActualRateOnce();
                ApplyPreferenceNow(_generation, isLifecycleRecovery: false);
            }
            else if (!_driver.IsControlSupported)
            {
                _requestedHz = null;
                _actualHz = null;
                _state = RefreshRateRequestState.Unsupported;
                _fallbackReason = _driver.UnsupportedReason;
            }
            else
            {
                _requestedHz = null;
                _state = RefreshRateRequestState.WaitingForSession;
                _fallbackReason = "xr_session_not_ready";
            }

            PublishSnapshot(forceNotify: true);
        }

        public bool IsRateSupported(RefreshRatePreference option)
        {
            if (option == RefreshRatePreference.Auto)
            {
                return true;
            }

            if (!IsAvailableOnPlatform)
            {
                return false;
            }

            float nominal;
            if (!DisplayRefreshRateStatusFormatter.TryGetNominalHz(option, out nominal))
            {
                return false;
            }

            float matched;
            return TryMatchSupportedRate(nominal, out matched);
        }

        public RefreshRateOptionState GetOptionState(RefreshRatePreference option)
        {
            if (option == RefreshRatePreference.Auto)
            {
                float? autoMatched = null;
                if (IsAvailableOnPlatform && IsAutoPrefer90Verified && TryMatchSupportedRate(_autoNominal, out float m90))
                {
                    autoMatched = m90;
                }
                return new RefreshRateOptionState(RefreshRatePreference.Auto, true, false, autoMatched);
            }

            float nominal;
            if (!DisplayRefreshRateStatusFormatter.TryGetNominalHz(option, out nominal))
            {
                return new RefreshRateOptionState(option, false, true, null);
            }

            float matchedHz = 0f;
            bool supported = IsAvailableOnPlatform && TryMatchSupportedRate(nominal, out matchedHz);
            bool experimental = IsOptionExperimental(option);
            return new RefreshRateOptionState(option, supported, experimental, supported ? (float?)matchedHz : null);
        }

        public RefreshRateOptionState[] GetAllOptionStates()
        {
            var result = new RefreshRateOptionState[AllPreferences.Length];
            for (int i = 0; i < AllPreferences.Length; i++)
            {
                result[i] = GetOptionState(AllPreferences[i]);
            }
            return result;
        }

        public void NotifyAppFocusChanged(bool hasFocus)
        {
            if (_hasFocus == hasFocus)
            {
                if (hasFocus)
                {
                    ScheduleCoalescedRecovery();
                }
                return;
            }

            bool wasActive = IsForegroundActive;
            _hasFocus = hasFocus;
            HandleForegroundTransition(wasActive, IsForegroundActive);
        }

        public void NotifyAppPauseChanged(bool paused)
        {
            if (_isPaused == paused)
            {
                if (!paused)
                {
                    ScheduleCoalescedRecovery();
                }
                return;
            }

            bool wasActive = IsForegroundActive;
            _isPaused = paused;
            HandleForegroundTransition(wasActive, IsForegroundActive);
        }

        public void NotifyHeadsetMountedChanged(bool mounted)
        {
            if (_isHeadsetMounted == mounted)
            {
                if (mounted)
                {
                    ScheduleCoalescedRecovery();
                }
                return;
            }

            bool wasActive = IsForegroundActive;
            _isHeadsetMounted = mounted;
            HandleForegroundTransition(wasActive, IsForegroundActive);
        }

        public void NotifySessionRecreated()
        {
            if (_recoveryPending || _elapsedSinceLastRecoverySec < _recoveryCoalesceWindowSeconds)
            {
                CoalescedRecoveryEventsCount++;
                return;
            }

            CancelPendingRequest();
            _enumerationSucceeded = false;
            _recoveryRetryUsedInEpisode = false;
            _recoveryPending = true;
        }

        public void Tick(float unscaledDeltaTime)
        {
            if (!_initialized)
            {
                return;
            }

            float dt = unscaledDeltaTime > 0f && !float.IsNaN(unscaledDeltaTime) && !float.IsInfinity(unscaledDeltaTime)
                ? unscaledDeltaTime
                : 0f;

            if (!float.IsPositiveInfinity(_elapsedSinceLastRecoverySec))
            {
                _elapsedSinceLastRecoverySec += dt;
            }

            bool sessionChanged;
            bool becameReady = UpdateSessionStateFromDriver(out sessionChanged);

            if (!IsForegroundActive)
            {
                return;
            }

            if (!_isSessionReady)
            {
                if (_pendingRequest)
                {
                    CancelPendingRequest();
                }

                if (_driver.IsControlSupported && _state != RefreshRateRequestState.WaitingForSession)
                {
                    _requestedHz = null;
                    _actualHz = null;
                    _state = RefreshRateRequestState.WaitingForSession;
                    _fallbackReason = "xr_session_not_ready";
                    PublishSnapshot(forceNotify: true);
                }
                return;
            }

            if (sessionChanged)
            {
                if (_recoveryPending || _elapsedSinceLastRecoverySec < _recoveryCoalesceWindowSeconds)
                {
                    CoalescedRecoveryEventsCount++;
                }
                else
                {
                    CancelPendingRequest();
                    _enumerationSucceeded = false;
                    _recoveryRetryUsedInEpisode = false;
                    _recoveryPending = true;
                }
            }

            if (_recoveryPending)
            {
                ExecuteCoalescedRecovery();
                PublishSnapshot(forceNotify: false);
                return;
            }

            if (becameReady && !_enumerationSucceeded)
            {
                if (_driver.IsControlSupported)
                {
                    EnumerateSupportedRates();
                    ReadActualRateOnce();
                    RecordBaselineIfMatched();
                    ApplyPreferenceNow(_generation, isLifecycleRecovery: false);
                }
                else
                {
                    ReadActualRateOnce();
                    ApplyUnsupportedStateForCurrentPreference(_driver.UnsupportedReason);
                }
                PublishSnapshot(forceNotify: true);
                return;
            }

            if (_pendingRequest)
            {
                TickPendingReadback(dt);
                return;
            }

            _periodicReadbackTimer += dt;
            if (_periodicReadbackTimer >= _periodicReadbackIntervalSeconds)
            {
                _periodicReadbackTimer = 0f;
                float? prevActual = _actualHz;
                ReadActualRateOnce();
                if (!NullableFloatEquals(prevActual, _actualHz, 0.01f))
                {
                    PublishSnapshot(forceNotify: true);
                }
            }
        }

        /// <summary>
        /// Allows delayed/async readback verification keyed by request generation.
        /// Stale generations are strictly ignored so superseded clicks never overwrite newer preferences.
        /// </summary>
        public bool TryApplyReadbackForGeneration(int generation, float actualHz)
        {
            if (generation != _generation)
            {
                return false;
            }

            if (float.IsNaN(actualHz) || float.IsInfinity(actualHz) || actualHz <= 0f)
            {
                return false;
            }

            _actualHz = actualHz;

            if (_pendingRequest && _pendingGeneration == generation &&
                Math.Abs(actualHz - _pendingTargetHz) <= _readbackToleranceHz)
            {
                CompletePendingConfirmation();
            }

            PublishSnapshot(forceNotify: true);
            return true;
        }

        public void ForceRequeryActualRate()
        {
            UpdateSessionStateFromDriver(out _);
            ReadActualRateOnce();
            PublishSnapshot(forceNotify: true);
        }

        public string FormatDisplaySummary()
        {
            return DisplayRefreshRateStatusFormatter.FormatDisplaySummary(_snapshot);
        }

        public string FormatDiagnosticLine()
        {
            return DisplayRefreshRateStatusFormatter.FormatDiagnosticLine(_snapshot);
        }

        private void HandleForegroundTransition(bool wasActive, bool isActive)
        {
            if (!isActive)
            {
                CancelPendingRequest();
                _recoveryRetryUsedInEpisode = false;
                _elapsedSinceLastRecoverySec = float.PositiveInfinity;
                return;
            }

            if (!wasActive)
            {
                ScheduleCoalescedRecovery();
            }
        }

        private void ScheduleCoalescedRecovery()
        {
            if (_recoveryPending)
            {
                CoalescedRecoveryEventsCount++;
                return;
            }

            if (_elapsedSinceLastRecoverySec < _recoveryCoalesceWindowSeconds)
            {
                CoalescedRecoveryEventsCount++;
                return;
            }

            _recoveryPending = true;
        }

        private void ExecuteCoalescedRecovery()
        {
            _recoveryPending = false;
            _elapsedSinceLastRecoverySec = 0f;
            RecoveryExecutionsCount++;

            if (!_driver.IsControlSupported)
            {
                ReadActualRateOnce();
                ApplyUnsupportedStateForCurrentPreference(_driver.UnsupportedReason);
                PublishSnapshot(forceNotify: true);
                return;
            }

            CancelPendingRequest();
            EnumerateSupportedRates();
            ReadActualRateOnce();

            if (!_enumerationSucceeded)
            {
                ApplyUnsupportedStateForCurrentPreference(_fallbackReason);
                PublishSnapshot(forceNotify: true);
                return;
            }

            float? desiredHz;
            string resolveReason;
            string resolveMsg;
            if (!TryResolveDesiredRate(_preference, out desiredHz, out resolveReason, out resolveMsg))
            {
                _requestedHz = null;
                _state = RefreshRateRequestState.PreferenceUnsupported;
                _fallbackReason = resolveReason;
                _statusMessage = resolveMsg;
                PublishSnapshot(forceNotify: true);
                return;
            }

            if (!desiredHz.HasValue)
            {
                _requestedHz = null;
                _state = RefreshRateRequestState.Idle;
                _fallbackReason = resolveReason;
                _statusMessage = string.Empty;
                RecordBaselineIfMatched();
                PublishSnapshot(forceNotify: true);
                return;
            }

            if (_actualHz.HasValue && Math.Abs(_actualHz.Value - desiredHz.Value) <= _readbackToleranceHz)
            {
                _requestedHz = desiredHz.Value;
                _lastConfirmedHz = desiredHz.Value;
                _state = RefreshRateRequestState.Confirmed;
                _fallbackReason = "recovery_already_matched";
                _statusMessage = string.Empty;
                PublishSnapshot(forceNotify: true);
                return;
            }

            if (_recoveryRetryUsedInEpisode)
            {
                CoalescedRecoveryEventsCount++;
                PublishSnapshot(forceNotify: true);
                return;
            }

            _recoveryRetryUsedInEpisode = true;
            _generation++;
            IssueRequest(_generation, desiredHz.Value, isRecovery: false, triggerState: RefreshRateRequestState.Idle);
            PublishSnapshot(forceNotify: true);
        }

        private void PollSessionAndBootstrap(bool allowApplyPreference, bool isLifecycleRecovery)
        {
            UpdateSessionStateFromDriver(out _);

            if (!_driver.IsControlSupported)
            {
                ReadActualRateOnce();
                ApplyUnsupportedStateForCurrentPreference(_driver.UnsupportedReason);
                return;
            }

            if (!_isSessionReady)
            {
                _supportedRates = Array.Empty<float>();
                _enumerationSucceeded = false;
                _requestedHz = null;
                _actualHz = null;
                _state = RefreshRateRequestState.WaitingForSession;
                _fallbackReason = "xr_session_not_ready";
                _statusMessage = string.Empty;
                return;
            }

            EnumerateSupportedRates();
            ReadActualRateOnce();
            RecordBaselineIfMatched();

            if (allowApplyPreference)
            {
                ApplyPreferenceNow(_generation, isLifecycleRecovery);
            }
        }

        private void ApplyPreferenceNow(int generation, bool isLifecycleRecovery)
        {
            if (generation != _generation)
            {
                return;
            }

            if (!_driver.IsControlSupported)
            {
                ApplyUnsupportedStateForCurrentPreference(_driver.UnsupportedReason);
                return;
            }

            if (!_enumerationSucceeded)
            {
                ApplyUnsupportedStateForCurrentPreference(_fallbackReason);
                return;
            }

            float? desiredHz;
            string resolveReason;
            string resolveMessage;
            if (!TryResolveDesiredRate(_preference, out desiredHz, out resolveReason, out resolveMessage))
            {
                _requestedHz = null;
                _state = RefreshRateRequestState.PreferenceUnsupported;
                _fallbackReason = resolveReason;
                _statusMessage = resolveMessage;
                return;
            }

            if (!desiredHz.HasValue)
            {
                // Auto policy keeps system refresh rate without issuing any TryRequestDisplayRefreshRate call.
                _requestedHz = null;
                _state = RefreshRateRequestState.Idle;
                _fallbackReason = resolveReason;
                _statusMessage = string.Empty;
                return;
            }

            if (_actualHz.HasValue && Math.Abs(_actualHz.Value - desiredHz.Value) <= _readbackToleranceHz)
            {
                _requestedHz = desiredHz.Value;
                _lastConfirmedHz = desiredHz.Value;
                _state = RefreshRateRequestState.Confirmed;
                _fallbackReason = isLifecycleRecovery ? "recovery_already_matched" : resolveReason;
                _statusMessage = string.Empty;
                return;
            }

            IssueRequest(generation, desiredHz.Value, isRecovery: false, triggerState: RefreshRateRequestState.Idle);
        }

        private void IssueRequest(int generation, float exactTargetHz, bool isRecovery, RefreshRateRequestState triggerState)
        {
            if (generation != _generation)
            {
                return;
            }

            string requestReason;
            bool accepted = _driver.TryRequestRefreshRate(exactTargetHz, out requestReason);
            if (!accepted)
            {
                if (isRecovery)
                {
                    CancelPendingRequest();
                    _requestedHz = null;
                    _state = RefreshRateRequestState.FallbackToSystem;
                    _fallbackReason = "recovery_rejected_fallback_system";
                    _statusMessage = "刷新率恢复失败，已交还系统管理";
                    return;
                }

                HandleRequestFailure(RefreshRateRequestState.Rejected, exactTargetHz, generation, requestReason);
                return;
            }

            _pendingRequest = true;
            _pendingGeneration = generation;
            _pendingTargetHz = exactTargetHz;
            _pendingElapsedSec = 0f;
            _pendingIsRecovery = isRecovery;
            _recoveryTriggerState = triggerState;
            _requestedHz = exactTargetHz;
            _state = RefreshRateRequestState.Requesting;
            _fallbackReason = isRecovery ? "recovering_previous" : "request_in_flight";
            if (!isRecovery)
            {
                _statusMessage = string.Empty;
            }
        }

        private void TickPendingReadback(float dt)
        {
            if (!_pendingRequest || _pendingGeneration != _generation)
            {
                CancelPendingRequest();
                return;
            }

            _pendingElapsedSec += dt;
            float? prevActual = _actualHz;
            ReadActualRateOnce();

            if (_actualHz.HasValue && Math.Abs(_actualHz.Value - _pendingTargetHz) <= _readbackToleranceHz)
            {
                CompletePendingConfirmation();
                PublishSnapshot(forceNotify: true);
                return;
            }

            if (_pendingElapsedSec >= _readbackTimeoutSeconds)
            {
                float failedTarget = _pendingTargetHz;
                int gen = _pendingGeneration;
                bool wasRecovery = _pendingIsRecovery;
                CancelPendingRequest();

                if (wasRecovery)
                {
                    _requestedHz = null;
                    _state = RefreshRateRequestState.FallbackToSystem;
                    _fallbackReason = "recovery_timeout_fallback_system";
                    _statusMessage = "刷新率恢复超时，已交还系统管理";
                    PublishSnapshot(forceNotify: true);
                    return;
                }

                HandleRequestFailure(RefreshRateRequestState.TimedOut, failedTarget, gen, "readback_timeout");
                PublishSnapshot(forceNotify: true);
                return;
            }

            if (!NullableFloatEquals(prevActual, _actualHz, 0.01f))
            {
                PublishSnapshot(forceNotify: true);
            }
        }

        private void CompletePendingConfirmation()
        {
            bool wasRecovery = _pendingIsRecovery;
            RefreshRateRequestState trigger = _recoveryTriggerState;
            float confirmedTarget = _pendingTargetHz;
            CancelPendingRequest();

            _requestedHz = confirmedTarget;
            _lastConfirmedHz = confirmedTarget;

            if (!wasRecovery)
            {
                _state = RefreshRateRequestState.Confirmed;
                _fallbackReason = "confirmed";
                _statusMessage = string.Empty;
            }
            else if (trigger == RefreshRateRequestState.Rejected)
            {
                _state = RefreshRateRequestState.Rejected;
                _fallbackReason = "rejected_restored_previous";
                _statusMessage = "刷新率切换被拒绝，已恢复上一可用档位";
            }
            else
            {
                _state = RefreshRateRequestState.TimedOut;
                _fallbackReason = "timeout_restored_previous";
                _statusMessage = "刷新率切换超时，已恢复上一可用档位";
            }
        }

        private void HandleRequestFailure(
            RefreshRateRequestState failureState,
            float failedTargetHz,
            int generation,
            string driverReason)
        {
            if (generation != _generation)
            {
                return;
            }

            // Spec A.3: On reject or timeout, re-query actual & supported rates first.
            EnumerateSupportedRates();
            ReadActualRateOnce();

            // If a timeout happened just as the target rate actually settled on the final re-query, confirm it.
            if (failureState == RefreshRateRequestState.TimedOut &&
                _actualHz.HasValue &&
                Math.Abs(_actualHz.Value - failedTargetHz) <= _readbackToleranceHz)
            {
                _requestedHz = failedTargetHz;
                _lastConfirmedHz = failedTargetHz;
                _state = RefreshRateRequestState.Confirmed;
                _fallbackReason = "confirmed_on_requery";
                _statusMessage = string.Empty;
                return;
            }

            bool hasDistinctLastConfirmed =
                _lastConfirmedHz.HasValue &&
                Math.Abs(_lastConfirmedHz.Value - failedTargetHz) > _matchToleranceHz;

            if (hasDistinctLastConfirmed)
            {
                // If actual rate is already at last confirmed rate, no need to issue a restore request.
                if (_actualHz.HasValue && Math.Abs(_actualHz.Value - _lastConfirmedHz.Value) <= _readbackToleranceHz)
                {
                    _requestedHz = null;
                    _state = failureState;
                    _fallbackReason = failureState == RefreshRateRequestState.Rejected
                        ? "request_rejected_kept_previous"
                        : "readback_timeout_kept_previous";
                    _statusMessage = failureState == RefreshRateRequestState.Rejected
                        ? "刷新率切换被拒绝，保持当前档位"
                        : "刷新率切换超时，保持当前档位";
                    return;
                }

                // Restore last confirmed rate if it is still listed in the re-enumerated supported list.
                float matchedRestoreHz;
                if (_enumerationSucceeded && TryMatchSupportedRate(_lastConfirmedHz.Value, out matchedRestoreHz))
                {
                    IssueRequest(generation, matchedRestoreHz, isRecovery: true, triggerState: failureState);
                    return;
                }
            }

            // No usable previous confirmed rate -> hand back to system and notify user.
            _requestedHz = null;
            _state = RefreshRateRequestState.FallbackToSystem;
            _fallbackReason = failureState == RefreshRateRequestState.Rejected
                ? (string.IsNullOrEmpty(driverReason) ? "rejected_fallback_system" : "rejected_fallback_system:" + driverReason)
                : "timeout_fallback_system";
            _statusMessage = failureState == RefreshRateRequestState.Rejected
                ? "刷新率切换失败，已交还系统管理"
                : "刷新率切换超时，已交还系统管理";
        }

        // Only enumerated modes can be selected. NTSC rates share the corresponding integer cadence.
        public int MatchVideoRate(float fps, bool healthyFor120)
        {
            if (Math.Abs(fps - 24f) <= 0.6f && TryMatchSupportedRate(72f, out _)) return 72;
            if ((Math.Abs(fps - 25f) <= 0.4f || Math.Abs(fps - 50f) <= 1f) && TryMatchSupportedRate(100f, out _)) return 100;
            if (Math.Abs(fps - 60f) <= 1.5f && healthyFor120 && TryMatchSupportedRate(120f, out _)) return 120;
            if (TryMatchSupportedRate(90f, out _)) return 90;
            return TryMatchSupportedRate(72f, out _) ? 72 : 0;
        }

        public void ObserveVideo(long sourceId, float fps, bool healthyFor120, float deltaSeconds)
        {
            if (!_initialized || _preference != RefreshRatePreference.Auto || !IsAutoPrefer90Verified ||
                !_isSessionReady || !_enumerationSucceeded || !IsForegroundActive || _recoveryPending ||
                !(deltaSeconds > 0f) || deltaSeconds > 0.25f)
            {
                _stableSeconds = 0f;
                return;
            }
            _cooldownSeconds = Math.Max(0f, _cooldownSeconds - deltaSeconds);
            // Unknown cadence must not indefinitely retain a previous clip's 120 Hz mode.
            // Keep lower modes during buffering rather than repeatedly returning to 90 on short gaps.
            bool known = fps > 0f && fps <= 240f;
            if (!known && _autoNominal != 120) { _stableSeconds = 0f; return; }
            int target = MatchVideoRate(known ? fps : 0f, healthyFor120);
            if (_candidateSource != sourceId || _candidateNominal != target)
            {
                _candidateSource = sourceId;
                _candidateNominal = target;
                _stableSeconds = 0f;
            }
            if (target == 0 || target == _autoNominal) return;
            _stableSeconds += deltaSeconds;
            bool backOff = _autoNominal == 120 && !healthyFor120 && (!known || Math.Abs(fps - 60f) <= 1.5f);
            if (_stableSeconds < (!known ? 3f : backOff ? 1f : 2f) || (_cooldownSeconds > 0f && !backOff) || _pendingRequest) return;
            _autoNominal = target;
            _cooldownSeconds = backOff ? 15f : 5f;
            _stableSeconds = 0f;
            ApplyPreferenceNow(++_generation, isLifecycleRecovery: false);
            PublishSnapshot(forceNotify: true);
        }

        private bool TryResolveDesiredRate(
            RefreshRatePreference preference,
            out float? desiredExactHz,
            out string reason,
            out string userMessage)
        {
            if (preference == RefreshRatePreference.Auto)
            {
                if (IsAutoPrefer90Verified && (TryMatchSupportedRate(_autoNominal, out float matched) || TryMatchSupportedRate(90f, out matched)))
                {
                    desiredExactHz = matched;
                    reason = _autoNominal == 90 ? "auto_verified_90" : "auto_video_cadence";
                    userMessage = string.Empty;
                    return true;
                }

                desiredExactHz = null;
                reason = "auto_keep_system";
                userMessage = string.Empty;
                return true;
            }

            float nominal;
            if (!DisplayRefreshRateStatusFormatter.TryGetNominalHz(preference, out nominal))
            {
                desiredExactHz = null;
                reason = "invalid_preference";
                userMessage = string.Empty;
                return false;
            }

            float exactMatched;
            if (!TryMatchSupportedRate(nominal, out exactMatched))
            {
                desiredExactHz = null;
                reason = "manual_rate_unsupported";
                userMessage = string.Format(
                    CultureInfo.InvariantCulture,
                    "当前设备不支持 {0}，保持当前刷新率",
                    DisplayRefreshRateStatusFormatter.FormatPreferenceLabel(preference, includeExperimentalTag: false));
                return false;
            }

            desiredExactHz = exactMatched;
            reason = "manual_requested";
            userMessage = string.Empty;
            return true;
        }

        private bool TryMatchSupportedRate(float nominalHz, out float exactMatchedHz)
        {
            exactMatchedHz = 0f;
            if (_supportedRates == null || _supportedRates.Length == 0)
            {
                return false;
            }

            bool found = false;
            float bestDiff = float.MaxValue;
            float bestValue = 0f;

            for (int i = 0; i < _supportedRates.Length; i++)
            {
                float candidate = _supportedRates[i];
                if (float.IsNaN(candidate) || float.IsInfinity(candidate) || candidate <= 0f)
                {
                    continue;
                }

                float diff = Math.Abs(candidate - nominalHz);
                if (diff <= _matchToleranceHz && diff < bestDiff)
                {
                    bestDiff = diff;
                    bestValue = candidate;
                    found = true;
                }
            }

            if (found)
            {
                exactMatchedHz = bestValue;
            }

            return found;
        }

        private bool IsOptionExperimental(RefreshRatePreference option)
        {
            switch (option)
            {
                case RefreshRatePreference.Auto:
                case RefreshRatePreference.Hz72:
                case RefreshRatePreference.Hz80:
                    return false;
                case RefreshRatePreference.Hz90:
                    return !IsAutoPrefer90Verified;
                case RefreshRatePreference.Hz120:
                    return true; // Auto requires sustained headroom for 60 fps content.
                default:
                    return true;
            }
        }

        private bool UpdateSessionStateFromDriver(out bool sessionRecreated)
        {
            sessionRecreated = false;
            bool ready = false;
            int token = 0;

            if (_driver != null)
            {
                _driver.TryGetSessionState(out ready, out token);
            }

            bool becameReady = ready && !_lastDriverSessionReady;
            if (_hasObservedSession)
            {
                if (ready && token != _lastSessionToken && _lastDriverSessionReady)
                {
                    sessionRecreated = true;
                }
                else if (becameReady && _lastSessionToken != 0 && token != _lastSessionToken)
                {
                    sessionRecreated = true;
                }
            }

            if (!ready && _lastDriverSessionReady)
            {
                // XR session stopped: reset episode flag so next session bring-up gets a clean recovery.
                _recoveryRetryUsedInEpisode = false;
                _elapsedSinceLastRecoverySec = float.PositiveInfinity;
            }

            _hasObservedSession = true;
            _lastDriverSessionReady = ready;
            _lastSessionToken = token;
            _isSessionReady = ready;
            return becameReady;
        }

        private void EnumerateSupportedRates()
        {
            float[] raw;
            string reason;
            bool ok = _driver.TryGetSupportedRefreshRates(out raw, out reason);

            if (!ok || raw == null || raw.Length == 0)
            {
                _supportedRates = Array.Empty<float>();
                _enumerationSucceeded = false;
                _fallbackReason = string.IsNullOrEmpty(reason) ? "enumerate_failed" : reason;
                return;
            }

            var valid = new List<float>(raw.Length);
            for (int i = 0; i < raw.Length; i++)
            {
                float hz = raw[i];
                if (!float.IsNaN(hz) && !float.IsInfinity(hz) && hz > 0f)
                {
                    valid.Add(hz);
                }
            }

            if (valid.Count == 0)
            {
                _supportedRates = Array.Empty<float>();
                _enumerationSucceeded = false;
                _fallbackReason = "enumerate_no_valid_rates";
                return;
            }

            valid.Sort();
            _supportedRates = valid.ToArray();
            _enumerationSucceeded = true;
        }

        private void ReadActualRateOnce()
        {
            float measured;
            string reason;
            if (_driver != null &&
                _driver.TryGetActualRefreshRate(out measured, out reason) &&
                !float.IsNaN(measured) &&
                !float.IsInfinity(measured) &&
                measured > 0f)
            {
                _actualHz = measured;
            }
            else
            {
                _actualHz = null;
            }
        }

        private void RecordBaselineIfMatched()
        {
            if (_lastConfirmedHz.HasValue || !_actualHz.HasValue || !_enumerationSucceeded)
            {
                return;
            }

            float matched;
            if (TryMatchSupportedRate(_actualHz.Value, out matched))
            {
                _lastConfirmedHz = matched;
            }
        }

        private void ApplyUnsupportedStateForCurrentPreference(string reason)
        {
            _requestedHz = null;
            _fallbackReason = string.IsNullOrEmpty(reason) ? "enumerate_failed" : reason;

            if (_preference != RefreshRatePreference.Auto)
            {
                _state = RefreshRateRequestState.PreferenceUnsupported;
                _statusMessage = string.Format(
                    CultureInfo.InvariantCulture,
                    "当前设备不支持 {0}，已沿用系统设置",
                    DisplayRefreshRateStatusFormatter.FormatPreferenceLabel(_preference, includeExperimentalTag: false));
            }
            else
            {
                _state = RefreshRateRequestState.Unsupported;
                _statusMessage = _driver.IsControlSupported ? "无法读取设备刷新率列表，已沿用系统设置" : string.Empty;
            }
        }

        private void CancelPendingRequest()
        {
            _pendingRequest = false;
            _pendingGeneration = 0;
            _pendingTargetHz = 0f;
            _pendingElapsedSec = 0f;
            _pendingIsRecovery = false;
            _recoveryTriggerState = RefreshRateRequestState.Idle;
        }

        private void PublishSnapshot(bool forceNotify)
        {
            RefreshRateSnapshot next = BuildSnapshot();
            bool changed = forceNotify || HasSnapshotChanged(_snapshot, next);
            _snapshot = next;
            if (changed)
            {
                StateChanged?.Invoke(_snapshot);
            }
        }

        private RefreshRateSnapshot BuildSnapshot()
        {
            return new RefreshRateSnapshot(
                _preference,
                _requestedHz,
                _actualHz,
                _lastConfirmedHz,
                _supportedRates,
                _isSessionReady,
                IsAvailableOnPlatform,
                _enumerationSucceeded,
                IsRequestInFlight,
                _state,
                _generation,
                _fallbackReason,
                _statusMessage,
                _deviceProfileName,
                IsAutoPrefer90Verified);
        }

        private static bool HasSnapshotChanged(RefreshRateSnapshot a, RefreshRateSnapshot b)
        {
            if (a == null || b == null) return true;
            if (a.Preference != b.Preference) return true;
            if (!NullableFloatEquals(a.RequestedHz, b.RequestedHz, 0.001f)) return true;
            if (!NullableFloatEquals(a.ActualHz, b.ActualHz, 0.01f)) return true;
            if (!NullableFloatEquals(a.LastConfirmedHz, b.LastConfirmedHz, 0.001f)) return true;
            if (a.IsSessionReady != b.IsSessionReady) return true;
            if (a.IsAvailableOnPlatform != b.IsAvailableOnPlatform) return true;
            if (a.EnumerationSucceeded != b.EnumerationSucceeded) return true;
            if (a.IsRequestInFlight != b.IsRequestInFlight) return true;
            if (a.State != b.State) return true;
            if (a.ActiveGeneration != b.ActiveGeneration) return true;
            if (!string.Equals(a.FallbackReason, b.FallbackReason, StringComparison.Ordinal)) return true;
            if (!string.Equals(a.StatusMessage, b.StatusMessage, StringComparison.Ordinal)) return true;
            if (a.SupportedRates.Length != b.SupportedRates.Length) return true;
            for (int i = 0; i < a.SupportedRates.Length; i++)
            {
                if (Math.Abs(a.SupportedRates[i] - b.SupportedRates[i]) > 0.001f) return true;
            }
            return false;
        }

        private static bool NullableFloatEquals(float? a, float? b, float epsilon)
        {
            if (!a.HasValue && !b.HasValue) return true;
            if (a.HasValue != b.HasValue) return false;
            return Math.Abs(a.Value - b.Value) <= epsilon;
        }

        private static RefreshRatePreference SanitizePreference(RefreshRatePreference pref)
        {
            return DisplayRefreshRateStatusFormatter.SanitizePreference((int)pref);
        }
    }
}
