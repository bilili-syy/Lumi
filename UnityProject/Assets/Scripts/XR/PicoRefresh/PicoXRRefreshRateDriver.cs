using System;
using System.Runtime.InteropServices;
using Unity.Collections;
using Unity.XR.OpenXR.Features.PICOSupport;
using UnityEngine;
using UnityEngine.XR.OpenXR.CompositionLayers;

namespace PhotonVR.XR
{
    public sealed class PicoXRRefreshRateDriver : IDisplayRefreshRateDriver
    {
        private readonly UnityXRDisplayReadOnlyDriver _display = new UnityXRDisplayReadOnlyDriver();
        private float[] _rates = Array.Empty<float>();
        private int _session;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void Register() => PicoRefreshRateBridge.RegisterDriver(new PicoXRRefreshRateDriver());

        public string DriverName => "PICO_OpenXR_DisplayRefreshRate";
        public bool IsControlSupported => DisplayRefreshRateFeature.isExtensionEnable;
        public string UnsupportedReason => IsControlSupported ? "" : "pico_display_refresh_extension_unavailable";

        public bool TryGetSessionState(out bool ready, out int token)
        {
            bool ok = _display.TryGetSessionState(out ready, out token);
            if (!ready || token != _session) _rates = Array.Empty<float>();
            _session = token;
            return ok;
        }

        public bool TryGetSupportedRefreshRates(out float[] supportedRatesHz, out string reason)
        {
            supportedRatesHz = _rates = Array.Empty<float>();
            reason = "pico_enumeration_failed";
            NativeArray<float> rates = default;
            try
            {
                if (!IsControlSupported || !DisplayRefreshRateFeature.TryGetSupportedDisplayRefreshRates(Allocator.Temp, out rates)
                    || !rates.IsCreated || rates.Length == 0) return false;
                supportedRatesHz = _rates = rates.ToArray();
                reason = "";
                return true;
            }
            catch (Exception e) { reason = e.GetType().Name; return false; }
            finally { if (rates.IsCreated) rates.Dispose(); }
        }

        // SDK 1.4.1's enum overload maps unknown values to 0. Use the same float entry point
        // as the SDK for other exact enumerated rates, including 80, 100 and fractional rates.
        [DllImport("openxr_pico", EntryPoint = "PICO_xrRequestDisplayRefreshRateFB", CallingConvention = CallingConvention.Cdecl)]
        private static extern bool RequestExact(ulong session, float hz);

        public bool TryRequestRefreshRate(float exactEnumeratedHz, out string reason)
        {
            reason = "pico_rate_not_enumerated";
            if (!IsControlSupported || !(exactEnumeratedHz > 0f) || Array.IndexOf(_rates, exactEnumeratedHz) < 0) return false;
            try
            {
                ulong session = OpenXRLayerUtility.GetXRSession();
                if (session == 0) { reason = "xr_session_not_ready"; return false; }
                bool ok = exactEnumeratedHz == 72f || exactEnumeratedHz == 90f || exactEnumeratedHz == 120f
                    ? DisplayRefreshRateFeature.SetDisplayRefreshRate((SystemDisplayFrequency)(int)exactEnumeratedHz)
                    : RequestExact(session, exactEnumeratedHz);
                reason = ok ? "" : "pico_request_rejected";
                return ok;
            }
            catch (Exception e) { reason = e.GetType().Name; return false; }
        }

        public bool TryGetActualRefreshRate(out float actualHz, out string reason)
        {
            actualHz = 0f;
            try
            {
                if (IsControlSupported && DisplayRefreshRateFeature.GetDisplayRefreshRate(ref actualHz) &&
                    actualHz > 0f && !float.IsInfinity(actualHz)) { reason = ""; return true; }
            }
            catch (Exception) { /* A running Unity subsystem can still report actual Hz. */ }
            return _display.TryGetActualRefreshRate(out actualHz, out reason);
        }
    }
}
