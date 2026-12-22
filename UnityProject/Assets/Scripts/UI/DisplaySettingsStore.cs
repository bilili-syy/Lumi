using PhotonVR.Core;
using PhotonVR.Rendering;
using PhotonVR.XR;
using UnityEngine;

namespace PhotonVR.UI
{
    public enum OnlineVideoQuality { Auto, Prefer4K, SaveData1080 }
    public enum EyeResolution { Standard, High, Ultra }

    public interface IDisplaySettingsStorage
    {
        bool HasKey(string key);
        int GetInt(string key, int defaultValue);
        void SetInt(string key, int value);
        void DeleteKey(string key);
        void Save();
    }

    public sealed class PlayerPrefsDisplaySettingsStorage : IDisplaySettingsStorage
    {
        public static readonly PlayerPrefsDisplaySettingsStorage Instance = new PlayerPrefsDisplaySettingsStorage();

        public bool HasKey(string key) => PlayerPrefs.HasKey(key);
        public int GetInt(string key, int defaultValue) => PlayerPrefs.GetInt(key, defaultValue);
        public void SetInt(string key, int value) => PlayerPrefs.SetInt(key, value);
        public void DeleteKey(string key) => PlayerPrefs.DeleteKey(key);
        public void Save() => PlayerPrefs.Save();
    }

    /// <summary>
    /// Persists user display preferences (refresh rate, video composition mode, and independent Phase C
    /// experimental Cylinder / Live Direct Surface toggles) using the existing photonvr.* PlayerPrefs pattern.
    /// Always defaults to safe Auto refresh rate, Compatible video mode, and experimental features OFF.
    /// </summary>
    public sealed class DisplaySettingsStore
    {
        public const string PrefKeyQuality = "photonvr.display.quality";
        public const string PrefKeyEnvBrightness = "photonvr.display.envBrightness";
        public const string PrefKeyEye = "photonvr.display.eyeResolution";
        public const string PrefKeyRefreshRate = "photonvr.display.refreshRate";
        public const string PrefKeyVideoDisplayMode = "photonvr.display.videoMode";
        public const string PrefKeyCylinderExperimental = "photonvr.display.cylinderExperimental";
        public const string PrefKeyLiveDirectSurface = "photonvr.display.liveDirectSurface";

        public const RefreshRatePreference DefaultRefreshRate = RefreshRatePreference.Auto;
        public const VideoDisplayMode DefaultVideoDisplayMode = VideoDisplayMode.Compatible;
        public const bool DefaultCylinderExperimental = false;
        public const bool DefaultLiveDirectSurface = false;

        private readonly IDisplaySettingsStorage _storage;

        public DisplaySettingsStore(IDisplaySettingsStorage storage = null)
        {
            _storage = storage ?? PlayerPrefsDisplaySettingsStorage.Instance;
        }

        public int LoadEnvBrightness()
        {
            return EnvironmentExposureState.ClampPercent(_storage.GetInt(PrefKeyEnvBrightness, EnvironmentExposureState.DefaultPercent));
        }

        public void SaveEnvBrightness(int percent)
        {
            _storage.SetInt(PrefKeyEnvBrightness, EnvironmentExposureState.ClampPercent(percent));
            _storage.Save();
        }

        public OnlineVideoQuality LoadQuality()
        {
            int raw = _storage.GetInt(PrefKeyQuality, 0);
            return raw >= 0 && raw <= 2 ? (OnlineVideoQuality)raw : OnlineVideoQuality.Auto;
        }

        public EyeResolution LoadEyeResolution(bool highResolutionDevice)
        {
            int raw = _storage.GetInt(PrefKeyEye, -1);
            return raw >= 0 && raw <= 2 ? (EyeResolution)raw : highResolutionDevice ? EyeResolution.High : EyeResolution.Standard;
        }

        public static float EyeScale(EyeResolution preference, bool at120Hz)
        {
            float scale = preference == EyeResolution.Ultra ? 1.25f : preference == EyeResolution.High ? 1.15f : 1f;
            return at120Hz ? Mathf.Min(1.10f, scale) : scale;
        }

        public void SaveQuality(OnlineVideoQuality quality)
        {
            _storage.SetInt(PrefKeyQuality, (int)quality);
            _storage.Save();
        }

        public void SaveEyeResolution(EyeResolution eye)
        {
            _storage.SetInt(PrefKeyEye, (int)eye);
            _storage.Save();
        }

        public RefreshRatePreference LoadRefreshRatePreference()
        {
            if (!_storage.HasKey(PrefKeyRefreshRate))
            {
                return DefaultRefreshRate;
            }
            int raw = _storage.GetInt(PrefKeyRefreshRate, (int)DefaultRefreshRate);
            return DisplayRefreshRateStatusFormatter.SanitizePreference(raw);
        }

        public void SaveRefreshRatePreference(RefreshRatePreference preference)
        {
            RefreshRatePreference sanitized = DisplayRefreshRateStatusFormatter.SanitizePreference((int)preference);
            _storage.SetInt(PrefKeyRefreshRate, (int)sanitized);
            _storage.Save();
        }

        public VideoDisplayMode LoadVideoDisplayMode()
        {
            if (!_storage.HasKey(PrefKeyVideoDisplayMode))
            {
                return DefaultVideoDisplayMode;
            }
            int raw = _storage.GetInt(PrefKeyVideoDisplayMode, (int)DefaultVideoDisplayMode);
            return VideoCompositionDisplayFormatter.SanitizeMode(raw);
        }

        public void SaveVideoDisplayMode(VideoDisplayMode mode)
        {
            VideoDisplayMode sanitized = VideoCompositionDisplayFormatter.SanitizeMode((int)mode);
            _storage.SetInt(PrefKeyVideoDisplayMode, (int)sanitized);
            _storage.Save();
        }

        public bool LoadCylinderExperimental()
        {
            if (!_storage.HasKey(PrefKeyCylinderExperimental))
            {
                return DefaultCylinderExperimental;
            }
            return _storage.GetInt(PrefKeyCylinderExperimental, 0) == 1;
        }

        public void SaveCylinderExperimental(bool enabled)
        {
            _storage.SetInt(PrefKeyCylinderExperimental, enabled ? 1 : 0);
            _storage.Save();
        }

        public bool LoadLiveDirectSurface()
        {
            if (!_storage.HasKey(PrefKeyLiveDirectSurface))
            {
                return DefaultLiveDirectSurface;
            }
            return _storage.GetInt(PrefKeyLiveDirectSurface, 0) == 1;
        }

        public void SaveLiveDirectSurface(bool enabled)
        {
            _storage.SetInt(PrefKeyLiveDirectSurface, enabled ? 1 : 0);
            _storage.Save();
        }

        public void ResetToDefaults()
        {
            _storage.DeleteKey(PrefKeyQuality);
            _storage.DeleteKey(PrefKeyEnvBrightness);
            _storage.DeleteKey(PrefKeyEye);
            _storage.SetInt(PrefKeyRefreshRate, (int)DefaultRefreshRate);
            _storage.SetInt(PrefKeyVideoDisplayMode, (int)DefaultVideoDisplayMode);
            _storage.SetInt(PrefKeyCylinderExperimental, DefaultCylinderExperimental ? 1 : 0);
            _storage.SetInt(PrefKeyLiveDirectSurface, DefaultLiveDirectSurface ? 1 : 0);
            _storage.Save();
        }
    }
}
