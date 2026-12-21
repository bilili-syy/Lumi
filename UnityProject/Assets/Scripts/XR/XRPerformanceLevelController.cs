using UnityEngine;
using UnityEngine.XR.OpenXR;
using UnityEngine.XR.OpenXR.Features.Extensions.PerformanceSettings;

namespace PhotonVR.XR
{
    /// <summary>Applies XR_EXT_performance_settings hints to the current display session.</summary>
    internal sealed class XRPerformanceLevelController
    {
        // OpenXR recommends Boost for less than 30 seconds. Scene changes cannot extend a burst.
        private const float BoostSeconds = 15f;
        private const float BoostCooldownSeconds = 60f;
        private float _boostUntil;
        private float _nextBoost;
        private float _retryAt;
        private bool _was120Hz;
        private bool _wasVirtual;
        private PerformanceLevelHint? _cpu;
        private PerformanceLevelHint? _gpu;

        public void Tick(DisplayRefreshRateController rates, bool ready, bool virtualScene)
        {
            if (Application.platform != RuntimePlatform.Android) return;
            if (!ready || !OpenXRUtility.IsSessionFocused)
            {
                ResetSession();
                return;
            }

            // A rejected preference must not keep the device boosted. PICO reports actual Hz only.
            float hz = (rates.IsRequestInFlight ? rates.RequestedHz : rates.ActualHz)
                ?? rates.LastConfirmedHz ?? rates.RequestedHz ?? 0f;
            if (hz <= 0f) return;

            float now = Time.realtimeSinceStartup;
            bool highRefresh = hz >= 119f;
            if (highRefresh && (!_was120Hz || (virtualScene && !_wasVirtual)) && now >= _nextBoost)
            {
                _boostUntil = now + BoostSeconds;
                _nextBoost = now + BoostCooldownSeconds;
            }
            _was120Hz = highRefresh;
            _wasVirtual = virtualScene;
            if (!highRefresh) _boostUntil = 0f;

            const PerformanceLevelHint sustained = PerformanceLevelHint.SustainedHigh;
            bool boost = now < _boostUntil;
            PerformanceLevelHint cpu = boost && virtualScene ? PerformanceLevelHint.Boost : sustained;
            PerformanceLevelHint gpu = boost ? PerformanceLevelHint.Boost : sustained;
            if ((_cpu == cpu && _gpu == gpu) || now < _retryAt) return;

            // The feature is optional. Its API checks extension availability before the native call.
            bool cpuOk = Apply(PerformanceDomain.Cpu, cpu, ref _cpu);
            bool gpuOk = Apply(PerformanceDomain.Gpu, gpu, ref _gpu);
            if (!cpuOk || !gpuOk)
            {
                _boostUntil = 0f;
                _retryAt = now + 1f;
            }
        }

        private static bool Apply(PerformanceDomain domain, PerformanceLevelHint target, ref PerformanceLevelHint? applied)
        {
            if (applied == target) return true;
            if (!XrPerformanceSettingsFeature.SetPerformanceLevelHint(domain, target)) return false;
            applied = target;
            return true;
        }

        public void ResetSession()
        {
            _cpu = _gpu = null;
            _was120Hz = false;
            _boostUntil = _retryAt = 0f;
        }
    }
}
