using UnityEngine;

namespace PhotonVR.UI
{
    public interface IHandGestureSettingsStorage
    {
        bool HasKey(string key);
        int GetInt(string key, int defaultValue);
        void SetInt(string key, int value);
        void DeleteKey(string key);
        void Save();
    }

    public sealed class PlayerPrefsHandGestureSettingsStorage : IHandGestureSettingsStorage
    {
        public static readonly PlayerPrefsHandGestureSettingsStorage Instance = new PlayerPrefsHandGestureSettingsStorage();

        public bool HasKey(string key) => PlayerPrefs.HasKey(key);
        public int GetInt(string key, int defaultValue) => PlayerPrefs.GetInt(key, defaultValue);
        public void SetInt(string key, int value) => PlayerPrefs.SetInt(key, value);
        public void DeleteKey(string key) => PlayerPrefs.DeleteKey(key);
        public void Save() => PlayerPrefs.Save();
    }

    /// <summary>
    /// Persists the XR hand gesture control toggle using the existing photonvr.* PlayerPrefs pattern.
    /// Defaults to enabled (true).
    /// </summary>
    public sealed class HandGestureSettingsStore
    {
        public const string PrefKeyGestureEnabled = "photonvr.gesture.enabled";
        public const bool DefaultEnabled = true;

        private readonly IHandGestureSettingsStorage _storage;

        public HandGestureSettingsStore(IHandGestureSettingsStorage storage = null)
        {
            _storage = storage ?? PlayerPrefsHandGestureSettingsStorage.Instance;
        }

        public bool LoadEnabled()
        {
            if (!_storage.HasKey(PrefKeyGestureEnabled))
            {
                return DefaultEnabled;
            }
            return _storage.GetInt(PrefKeyGestureEnabled, DefaultEnabled ? 1 : 0) != 0;
        }

        public void SaveEnabled(bool enabled)
        {
            _storage.SetInt(PrefKeyGestureEnabled, enabled ? 1 : 0);
            _storage.Save();
        }

        public void ResetToDefault()
        {
            _storage.SetInt(PrefKeyGestureEnabled, DefaultEnabled ? 1 : 0);
            _storage.Save();
        }
    }
}
