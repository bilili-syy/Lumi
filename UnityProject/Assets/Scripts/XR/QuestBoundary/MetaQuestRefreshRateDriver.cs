using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.XR;
#if HAS_META_OPENXR_DISPLAY_UTILITIES
using Unity.Collections;
using UnityEngine.XR.OpenXR;
using UnityEngine.XR.OpenXR.Features.Meta;
#endif

namespace PhotonVR.XR.MetaQuest
{
    /// <summary>
    /// Isolated Meta Quest OpenXR Display Refresh Rate driver (Phase A).
    /// Compiled ONLY when TARGET_META_QUEST is defined (zero references in PICO or Editor builds).
    /// Wraps MetaOpenXRDisplaySubsystemExtensions (TryGetSupportedDisplayRefreshRates / TryRequestDisplayRefreshRate)
    /// and XRDisplaySubsystem.TryGetDisplayRefreshRate with strict NativeArray disposal in finally.
    /// </summary>
    public sealed class MetaQuestRefreshRateDriver : IDisplayRefreshRateDriver
    {
        private readonly List<XRDisplaySubsystem> _subsystems = new List<XRDisplaySubsystem>(2);
        private XRDisplaySubsystem _lastSubsystem;
        private bool _lastRunning;
        private int _sessionToken;

#if HAS_META_OPENXR_DISPLAY_UTILITIES
        private const string RefreshRateExtensionName = "XR_FB_display_refresh_rate";
        private DisplayUtilitiesFeature _feature;
#endif

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void RegisterDriver()
        {
            QuestRefreshRateBridge.RegisterDriver(new MetaQuestRefreshRateDriver());
        }

        public string DriverName
        {
            get { return "MetaQuestOpenXR_DisplayUtilities"; }
        }

        public bool IsControlSupported
        {
            get
            {
#if HAS_META_OPENXR_DISPLAY_UTILITIES
                EnsureFeature();
                if (_feature == null || !_feature.enabled)
                {
                    return false;
                }
                // OpenXRRuntime.IsExtensionEnabled returns false until the OpenXR session/display starts.
                // Allow WaitingForSession before subsystem.running, and enforce the extension once running.
                XRDisplaySubsystem running = FindRunningDisplaySubsystem();
                if (running == null || !running.running)
                {
                    return true;
                }
                return OpenXRRuntime.IsExtensionEnabled(RefreshRateExtensionName);
#else
                return false;
#endif
            }
        }

        public string UnsupportedReason
        {
            get
            {
#if HAS_META_OPENXR_DISPLAY_UTILITIES
                EnsureFeature();
                if (_feature == null) return "display_utilities_feature_missing";
                if (!_feature.enabled) return "display_utilities_feature_disabled";
                XRDisplaySubsystem running = FindRunningDisplaySubsystem();
                if (running == null || !running.running) return "xr_session_not_ready";
                if (!OpenXRRuntime.IsExtensionEnabled(RefreshRateExtensionName)) return "xr_fb_display_refresh_rate_disabled";
                return string.Empty;
#else
                return "meta_openxr_display_utilities_not_compiled";
#endif
            }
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

#if HAS_META_OPENXR_DISPLAY_UTILITIES
            XRDisplaySubsystem subsystem = FindRunningDisplaySubsystem();
            if (subsystem == null || !subsystem.running)
            {
                reason = "xr_session_not_ready";
                return false;
            }

            if (!IsControlSupported)
            {
                reason = UnsupportedReason;
                return false;
            }

            NativeArray<float> nativeRates = default;
            try
            {
                bool ok = subsystem.TryGetSupportedDisplayRefreshRates(Allocator.Temp, out nativeRates);
                if (!ok)
                {
                    reason = "enumerate_failed";
                    return false;
                }

                if (!nativeRates.IsCreated || nativeRates.Length == 0)
                {
                    reason = "enumerate_empty";
                    return false;
                }

                var valid = new List<float>(nativeRates.Length);
                for (int i = 0; i < nativeRates.Length; i++)
                {
                    float hz = nativeRates[i];
                    if (!float.IsNaN(hz) && !float.IsInfinity(hz) && hz > 0f)
                    {
                        valid.Add(hz);
                    }
                }

                if (valid.Count == 0)
                {
                    reason = "enumerate_no_valid_rates";
                    return false;
                }

                supportedRatesHz = valid.ToArray();
                reason = "ok";
                return true;
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[PhotonRefreshRate] TryGetSupportedDisplayRefreshRates exception: " + ex.Message);
                reason = "enumerate_exception";
                return false;
            }
            finally
            {
                if (nativeRates.IsCreated)
                {
                    nativeRates.Dispose();
                }
            }
#else
            reason = "meta_openxr_display_utilities_not_compiled";
            return false;
#endif
        }

        public bool TryRequestRefreshRate(float exactEnumeratedHz, out string reason)
        {
#if HAS_META_OPENXR_DISPLAY_UTILITIES
            if (float.IsNaN(exactEnumeratedHz) || float.IsInfinity(exactEnumeratedHz) || exactEnumeratedHz <= 0f)
            {
                reason = "invalid_rate";
                return false;
            }

            XRDisplaySubsystem subsystem = FindRunningDisplaySubsystem();
            if (subsystem == null || !subsystem.running)
            {
                reason = "xr_session_not_ready";
                return false;
            }

            if (!IsControlSupported)
            {
                reason = UnsupportedReason;
                return false;
            }

            try
            {
                bool ok = subsystem.TryRequestDisplayRefreshRate(exactEnumeratedHz);
                reason = ok ? "ok" : "runtime_rejected";
                return ok;
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[PhotonRefreshRate] TryRequestDisplayRefreshRate exception: " + ex.Message);
                reason = "request_exception";
                return false;
            }
#else
            reason = "meta_openxr_display_utilities_not_compiled";
            return false;
#endif
        }

        public bool TryGetActualRefreshRate(out float actualHz, out string reason)
        {
            actualHz = 0f;
            XRDisplaySubsystem subsystem = FindRunningDisplaySubsystem();
            if (subsystem == null || !subsystem.running)
            {
                reason = "xr_session_not_ready";
                return false;
            }

            float measured;
            if (!subsystem.TryGetDisplayRefreshRate(out measured) ||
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

#if HAS_META_OPENXR_DISPLAY_UTILITIES
        private void EnsureFeature()
        {
            if (_feature == null && OpenXRSettings.Instance != null)
            {
                _feature = OpenXRSettings.Instance.GetFeature<DisplayUtilitiesFeature>();
            }
        }
#endif
    }
}
