using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using UnityEngine;
using UnityEngine.XR;

namespace PhotonVR.XR
{
    /// <summary>
    /// User-selected display refresh rate preference.
    /// Integer backing values are stable for PlayerPrefs persistence (default: Auto = 0).
    /// </summary>
    public enum RefreshRatePreference
    {
        Auto = 0,
        Hz72 = 72,
        Hz80 = 80,
        Hz90 = 90,
        Hz120 = 120
    }

    /// <summary>
    /// Lifecycle and verification state of the display refresh rate controller.
    /// </summary>
    public enum RefreshRateRequestState
    {
        Idle = 0,
        WaitingForSession = 1,
        Unsupported = 2,
        Requesting = 3,
        Confirmed = 4,
        Rejected = 5,
        TimedOut = 6,
        FallbackToSystem = 7,
        PreferenceUnsupported = 8
    }

    /// <summary>
    /// Availability and metadata for a single refresh rate option in the Display settings menu.
    /// </summary>
    public readonly struct RefreshRateOptionState
    {
        public readonly RefreshRatePreference Option;
        public readonly bool IsSupported;
        public readonly bool IsExperimental;
        public readonly float? MatchedHardwareHz;

        public RefreshRateOptionState(
            RefreshRatePreference option,
            bool isSupported,
            bool isExperimental,
            float? matchedHardwareHz)
        {
            Option = option;
            IsSupported = isSupported;
            IsExperimental = isExperimental;
            MatchedHardwareHz = matchedHardwareHz;
        }
    }

    /// <summary>
    /// Immutable point-in-time snapshot separating user preference, requested rate, and actual readback rate.
    /// ActualHz is null ("未知") whenever the runtime cannot be read or is not running.
    /// </summary>
    public sealed class RefreshRateSnapshot
    {
        public RefreshRatePreference Preference { get; }
        public float? RequestedHz { get; }
        public float? ActualHz { get; }
        public float? LastConfirmedHz { get; }
        public float[] SupportedRates { get; }
        public bool IsSessionReady { get; }
        public bool IsAvailableOnPlatform { get; }
        public bool EnumerationSucceeded { get; }
        public bool IsRequestInFlight { get; }
        public RefreshRateRequestState State { get; }
        public int ActiveGeneration { get; }
        public string FallbackReason { get; }
        public string StatusMessage { get; }
        public string DeviceProfileName { get; }
        public bool IsAutoPrefer90Verified { get; }

        public RefreshRateSnapshot(
            RefreshRatePreference preference,
            float? requestedHz,
            float? actualHz,
            float? lastConfirmedHz,
            float[] supportedRates,
            bool isSessionReady,
            bool isAvailableOnPlatform,
            bool enumerationSucceeded,
            bool isRequestInFlight,
            RefreshRateRequestState state,
            int activeGeneration,
            string fallbackReason,
            string statusMessage,
            string deviceProfileName,
            bool isAutoPrefer90Verified)
        {
            Preference = preference;
            RequestedHz = requestedHz;
            ActualHz = actualHz;
            LastConfirmedHz = lastConfirmedHz;
            SupportedRates = supportedRates != null ? (float[])supportedRates.Clone() : Array.Empty<float>();
            IsSessionReady = isSessionReady;
            IsAvailableOnPlatform = isAvailableOnPlatform;
            EnumerationSucceeded = enumerationSucceeded;
            IsRequestInFlight = isRequestInFlight;
            State = state;
            ActiveGeneration = activeGeneration;
            FallbackReason = fallbackReason ?? string.Empty;
            StatusMessage = statusMessage ?? string.Empty;
            DeviceProfileName = deviceProfileName ?? string.Empty;
            IsAutoPrefer90Verified = isAutoPrefer90Verified;
        }
    }

    /// <summary>
    /// Isolated hardware refresh-rate driver contract.
    /// Meta Quest implementation lives ONLY in PhotonVR.XR.MetaQuest and registers via QuestRefreshRateBridge.
    /// </summary>
    public interface IDisplayRefreshRateDriver
    {
        string DriverName { get; }
        bool IsControlSupported { get; }
        string UnsupportedReason { get; }

        /// <summary>
        /// Checks whether XR session and XRDisplaySubsystem are currently running and returns a monotonic
        /// sessionToken that increments whenever a new XRDisplaySubsystem instance or restart is observed.
        /// </summary>
        bool TryGetSessionState(out bool isSessionReady, out int sessionToken);

        /// <summary>
        /// Enumerates hardware-supported refresh rates. Implementations MUST dispose any temporary NativeArray in finally.
        /// </summary>
        bool TryGetSupportedRefreshRates(out float[] supportedRatesHz, out string reason);

        /// <summary>
        /// Requests a display refresh rate using an exact float value previously returned by TryGetSupportedRefreshRates.
        /// </summary>
        bool TryRequestRefreshRate(float exactEnumeratedHz, out string reason);

        /// <summary>
        /// Reads back the actual current display refresh rate from XRDisplaySubsystem.TryGetDisplayRefreshRate.
        /// Must return false when unreadable rather than fabricating a default rate.
        /// </summary>
        bool TryGetActualRefreshRate(out float actualHz, out string reason);
    }

    /// <summary>
    /// Static registration bridge mirroring QuestBoundaryBridge so PhotonVR.Runtime has zero dependency on Meta OpenXR.
    /// </summary>
    public static class QuestRefreshRateBridge
    {
        private static IDisplayRefreshRateDriver _driver;
        public static IDisplayRefreshRateDriver Driver { get { return _driver; } }

        public static void RegisterDriver(IDisplayRefreshRateDriver driver)
        {
            _driver = driver;
        }
    }

    public static class PicoRefreshRateBridge
    {
        public static IDisplayRefreshRateDriver Driver { get; private set; }
        public static void RegisterDriver(IDisplayRefreshRateDriver driver) => Driver = driver;
    }

    /// <summary>
    /// Compile-safe fallback for Editor preview or absent vendor features.
    /// Never fakes 72 Hz as a measured rate; reads XRDisplaySubsystem.TryGetDisplayRefreshRate only if a real subsystem is running.
    /// </summary>
    public sealed class UnityXRDisplayReadOnlyDriver : IDisplayRefreshRateDriver
    {
        private readonly string _driverName;
        private readonly string _unsupportedReason;
        private readonly List<XRDisplaySubsystem> _subsystems = new List<XRDisplaySubsystem>(2);
        private XRDisplaySubsystem _lastSubsystem;
        private bool _lastRunning;
        private int _sessionToken;

        public string DriverName { get { return _driverName; } }
        public bool IsControlSupported { get { return false; } }
        public string UnsupportedReason { get { return _unsupportedReason; } }

        public UnityXRDisplayReadOnlyDriver(string driverName = "UnityXRReadOnly", string unsupportedReason = "platform_refresh_rate_control_unsupported")
        {
            _driverName = string.IsNullOrEmpty(driverName) ? "UnityXRReadOnly" : driverName;
            _unsupportedReason = string.IsNullOrEmpty(unsupportedReason) ? "platform_refresh_rate_control_unsupported" : unsupportedReason;
        }

        public bool TryGetSessionState(out bool isSessionReady, out int sessionToken)
        {
            XRDisplaySubsystem running = FindRunningDisplaySubsystem();
            isSessionReady = running != null && running.running;

            if (isSessionReady)
            {
                if (!ReferenceEquals(running, _lastSubsystem) || !_lastRunning)
                {
                    _lastSubsystem = running;
                    _lastRunning = true;
                    _sessionToken++;
                }
            }
            else
            {
                _lastRunning = false;
            }

            sessionToken = _sessionToken;
            return true;
        }

        public bool TryGetSupportedRefreshRates(out float[] supportedRatesHz, out string reason)
        {
            supportedRatesHz = Array.Empty<float>();
            reason = _unsupportedReason;
            return false;
        }

        public bool TryRequestRefreshRate(float exactEnumeratedHz, out string reason)
        {
            reason = _unsupportedReason;
            return false;
        }

        public bool TryGetActualRefreshRate(out float actualHz, out string reason)
        {
            actualHz = 0f;
            XRDisplaySubsystem running = FindRunningDisplaySubsystem();
            if (running == null || !running.running)
            {
                reason = "xr_display_not_running";
                return false;
            }

            float measured;
            if (!running.TryGetDisplayRefreshRate(out measured) ||
                float.IsNaN(measured) ||
                float.IsInfinity(measured) ||
                measured <= 0f)
            {
                reason = "readback_unavailable";
                return false;
            }

            actualHz = measured;
            reason = "ok";
            return true;
        }

        private XRDisplaySubsystem FindRunningDisplaySubsystem()
        {
            _subsystems.Clear();
            SubsystemManager.GetSubsystems(_subsystems);
            for (int i = 0; i < _subsystems.Count; i++)
            {
                XRDisplaySubsystem sub = _subsystems[i];
                if (sub != null && sub.running)
                {
                    return sub;
                }
            }
            return null;
        }
    }

    /// <summary>
    /// Formatting and sanitization helpers for UI display menus and diagnostic telemetry.
    /// </summary>
    public static class DisplayRefreshRateStatusFormatter
    {
        public static RefreshRatePreference SanitizePreference(int storedValue)
        {
            switch (storedValue)
            {
                case (int)RefreshRatePreference.Hz72:
                    return RefreshRatePreference.Hz72;
                case (int)RefreshRatePreference.Hz80:
                    return RefreshRatePreference.Hz80;
                case (int)RefreshRatePreference.Hz90:
                    return RefreshRatePreference.Hz90;
                case (int)RefreshRatePreference.Hz120:
                    return RefreshRatePreference.Hz120;
                default:
                    return RefreshRatePreference.Auto;
            }
        }

        public static bool TryGetNominalHz(RefreshRatePreference preference, out float nominalHz)
        {
            switch (preference)
            {
                case RefreshRatePreference.Hz72:
                    nominalHz = 72f;
                    return true;
                case RefreshRatePreference.Hz80:
                    nominalHz = 80f;
                    return true;
                case RefreshRatePreference.Hz90:
                    nominalHz = 90f;
                    return true;
                case RefreshRatePreference.Hz120:
                    nominalHz = 120f;
                    return true;
                default:
                    nominalHz = 0f;
                    return false;
            }
        }

        public static string FormatPreferenceLabel(RefreshRatePreference preference, bool includeExperimentalTag = false)
        {
            switch (preference)
            {
                case RefreshRatePreference.Hz72:
                    return "72 Hz";
                case RefreshRatePreference.Hz80:
                    return "80 Hz";
                case RefreshRatePreference.Hz90:
                    return includeExperimentalTag ? "90 Hz（实验）" : "90 Hz";
                case RefreshRatePreference.Hz120:
                    return includeExperimentalTag ? "120 Hz（实验）" : "120 Hz";
                default:
                    return "自动";
            }
        }

        public static string FormatActualRateLabel(float? actualHz)
        {
            if (!actualHz.HasValue || float.IsNaN(actualHz.Value) || float.IsInfinity(actualHz.Value) || actualHz.Value <= 0f)
            {
                return "未知";
            }

            float value = actualHz.Value;
            float rounded = (float)Math.Round(value);
            if (Math.Abs(value - rounded) < 0.05f)
            {
                return string.Format(CultureInfo.InvariantCulture, "{0} Hz", (int)rounded);
            }

            return string.Format(CultureInfo.InvariantCulture, "{0:F1} Hz", value);
        }

        public static string FormatDisplaySummary(RefreshRateSnapshot snapshot)
        {
            if (snapshot == null)
            {
                return "刷新率  自动 · 当前 未知";
            }

            string prefLabel = FormatPreferenceLabel(snapshot.Preference, includeExperimentalTag: false);
            string actualLabel = FormatActualRateLabel(snapshot.ActualHz);
            return string.Format(CultureInfo.InvariantCulture, "刷新率  {0} · 当前 {1}", prefLabel, actualLabel);
        }

        public static string FormatDiagnosticLine(RefreshRateSnapshot snapshot)
        {
            if (snapshot == null)
            {
                return "Hz: uninitialized";
            }

            string reqStr = snapshot.RequestedHz.HasValue
                ? snapshot.RequestedHz.Value.ToString("F1", CultureInfo.InvariantCulture)
                : "none";
            string actualStr = snapshot.ActualHz.HasValue
                ? snapshot.ActualHz.Value.ToString("F1", CultureInfo.InvariantCulture)
                : "unknown";
            string supportedStr = FormatRateArray(snapshot.SupportedRates);

            return string.Format(
                CultureInfo.InvariantCulture,
                "Hz: pref={0} req={1} actual={2} state={3} avail={4} gen={5} supported=[{6}] reason={7}",
                snapshot.Preference,
                reqStr,
                actualStr,
                snapshot.State,
                snapshot.IsAvailableOnPlatform ? "True" : "False",
                snapshot.ActiveGeneration,
                supportedStr,
                string.IsNullOrEmpty(snapshot.FallbackReason) ? "none" : snapshot.FallbackReason);
        }

        private static string FormatRateArray(float[] rates)
        {
            if (rates == null || rates.Length == 0)
            {
                return string.Empty;
            }

            var sb = new StringBuilder(rates.Length * 6);
            for (int i = 0; i < rates.Length; i++)
            {
                if (i > 0) sb.Append(',');
                float v = rates[i];
                float r = (float)Math.Round(v);
                if (Math.Abs(v - r) < 0.05f)
                {
                    sb.Append(((int)r).ToString(CultureInfo.InvariantCulture));
                }
                else
                {
                    sb.Append(v.ToString("F1", CultureInfo.InvariantCulture));
                }
            }
            return sb.ToString();
        }
    }
}
