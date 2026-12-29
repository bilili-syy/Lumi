using System;

namespace PhotonVR.Core
{
    public enum Depth3DDebugView
    {
        Stereo = 0,
        DepthMap = 1,
        SideBySidePreview = 2
    }

    public interface IDepth3DSettingsStorage
    {
        bool HasKey(string key);
        int GetInt(string key, int defaultValue);
        void SetInt(string key, int value);
        float GetFloat(string key, float defaultValue);
        void SetFloat(string key, float value);
        void DeleteKey(string key);
        void Save();
    }

    public sealed class Depth3DSettingsStore
    {
        public const string PrefKeyEnabled = "photonvr.depth3d.enabled";
        public const string PrefKeyStrength = "photonvr.depth3d.strength";
        public const string PrefKeyConvergence = "photonvr.depth3d.convergenceV3";

        public const bool DefaultEnabled = false;
        public const float DefaultStrength = 0.50f;
        public const float MinStrength = 0.0f;
        public const float MaxStrength = 1.50f;
        public const float DefaultConvergence = 0.50f;
        public const float MinConvergence = 0.0f;
        public const float MaxConvergence = 0.85f;

        private readonly IDepth3DSettingsStorage _storage;

        public Depth3DSettingsStore(IDepth3DSettingsStorage storage)
        {
            if (storage == null) throw new ArgumentNullException("storage");
            _storage = storage;
        }

        public static float ClampStrength(float value)
        {
            if (float.IsNaN(value) || float.IsInfinity(value)) return DefaultStrength;
            if (value < MinStrength) return MinStrength;
            if (value > MaxStrength) return MaxStrength;
            return value;
        }

        private static readonly float[] StrengthPresets = { 0.35f, DefaultStrength, 0.80f, 1.10f };
        private static readonly string[] StrengthLabels = { "柔和", "适中", "增强", "强效" };

        // Existing continuous settings retain their value, but use the nearest preset for the menu.
        private static int NearestPresetIndex(float value, float[] presets)
        {
            for (int i = 0; i < presets.Length - 1; i++)
            {
                if (value < (presets[i] + presets[i + 1]) * 0.5f) return i;
            }
            return presets.Length - 1;
        }

        public static float NextStrengthPreset(float current)
        {
            return StrengthPresets[(NearestPresetIndex(ClampStrength(current), StrengthPresets) + 1) % StrengthPresets.Length];
        }

        public static string FormatStrengthLabel(float strength)
        {
            return StrengthLabels[NearestPresetIndex(ClampStrength(strength), StrengthPresets)];
        }

        public static float ClampConvergence(float value)
        {
            if (float.IsNaN(value) || float.IsInfinity(value)) return DefaultConvergence;
            if (value < MinConvergence) return MinConvergence;
            if (value > MaxConvergence) return MaxConvergence;
            return value;
        }

        private static readonly float[] ConvergencePresets = { 0.35f, DefaultConvergence, 0.68f };
        private static readonly string[] ConvergenceLabels = { "出屏", "均衡", "窗内" };

        public static float NextConvergencePreset(float current)
        {
            int index = NearestPresetIndex(ClampConvergence(current), ConvergencePresets);
            return ConvergencePresets[(index + 1) % ConvergencePresets.Length];
        }

        public static string FormatConvergenceLabel(float convergence)
        {
            return ConvergenceLabels[NearestPresetIndex(ClampConvergence(convergence), ConvergencePresets)];
        }

        public bool LoadEnabled()
        {
            if (!_storage.HasKey(PrefKeyEnabled))
            {
                return DefaultEnabled;
            }
            return _storage.GetInt(PrefKeyEnabled, DefaultEnabled ? 1 : 0) != 0;
        }

        public void SaveEnabled(bool enabled)
        {
            _storage.SetInt(PrefKeyEnabled, enabled ? 1 : 0);
            _storage.Save();
        }

        public float LoadStrength()
        {
            if (!_storage.HasKey(PrefKeyStrength))
            {
                return DefaultStrength;
            }
            return ClampStrength(_storage.GetFloat(PrefKeyStrength, DefaultStrength));
        }

        public void SaveStrength(float strength)
        {
            _storage.SetFloat(PrefKeyStrength, ClampStrength(strength));
            _storage.Save();
        }

        public float LoadConvergence()
        {
            if (!_storage.HasKey(PrefKeyConvergence))
            {
                return DefaultConvergence;
            }
            return ClampConvergence(_storage.GetFloat(PrefKeyConvergence, DefaultConvergence));
        }

        public void SaveConvergence(float convergence)
        {
            _storage.SetFloat(PrefKeyConvergence, ClampConvergence(convergence));
            _storage.Save();
        }

        public void ResetToDefaults()
        {
            _storage.SetInt(PrefKeyEnabled, DefaultEnabled ? 1 : 0);
            _storage.SetFloat(PrefKeyStrength, DefaultStrength);
            _storage.SetFloat(PrefKeyConvergence, DefaultConvergence);
            _storage.Save();
        }
    }

    public struct Depth3DEligibilityResult
    {
        public readonly bool Active;
        public readonly string Reason;

        public bool active { get { return Active; } }
        public string reason { get { return Reason; } }

        public Depth3DEligibilityResult(bool active, string reason)
        {
            Active = active;
            Reason = reason ?? string.Empty;
        }
    }

    public static class Depth3DEligibility
    {
        public static Depth3DEligibilityResult Evaluate(
            bool userEnabled,
            bool isMono2D,
            bool isPanorama,
            bool isLiveVideo,
            bool isTransitioning,
            bool providerReady)
        {
            if (!userEnabled)
            {
                return new Depth3DEligibilityResult(false, "disabled");
            }
            if (isPanorama)
            {
                return new Depth3DEligibilityResult(false, "panorama");
            }
            if (!isMono2D)
            {
                return new Depth3DEligibilityResult(false, "native_3d");
            }
            if (isLiveVideo)
            {
                return new Depth3DEligibilityResult(false, "live_video");
            }
            if (isTransitioning)
            {
                return new Depth3DEligibilityResult(false, "transitioning");
            }
            if (!providerReady)
            {
                return new Depth3DEligibilityResult(false, "provider_not_ready");
            }
            return new Depth3DEligibilityResult(true, "active");
        }

        public static bool ShouldRotatePortraitForInference(int videoWidth, int videoHeight)
        {
            // Keep portrait frames upright when feeding the monocular depth model so gravity/ground
            // priors stay vertical instead of turning into a false left-near / right-far gradient.
            return false;
        }
    }
}
