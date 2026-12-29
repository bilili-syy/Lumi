using System;

namespace PhotonVR.Core
{
    public sealed class PortraitMattingSettingsStore
    {
        public const string PrefKeyEnabled = "photonvr.matting.enabled";
        public const bool DefaultEnabled = false;
        private readonly IDepth3DSettingsStorage _storage;

        public PortraitMattingSettingsStore(IDepth3DSettingsStorage storage)
        {
            if (storage == null) throw new ArgumentNullException("storage");
            _storage = storage;
        }

        public bool LoadEnabled() { return _storage.GetInt(PrefKeyEnabled, 0) == 1; }
        public void SaveEnabled(bool enabled)
        {
            _storage.SetInt(PrefKeyEnabled, enabled ? 1 : 0);
            _storage.Save();
        }
    }

    public static class PortraitMattingEligibility
    {
        public static Depth3DEligibilityResult Evaluate(bool userEnabled, bool isMono2D, bool isPanorama,
            bool isLiveDirectSurface, bool isTransitioning, bool providerReady)
        {
            if (!userEnabled) return new Depth3DEligibilityResult(false, "disabled");
            if (isPanorama) return new Depth3DEligibilityResult(false, "panorama");
            if (!isMono2D) return new Depth3DEligibilityResult(false, "native_3d");
            if (isLiveDirectSurface) return new Depth3DEligibilityResult(false, "live_direct_surface");
            if (isTransitioning) return new Depth3DEligibilityResult(false, "transitioning");
            if (!providerReady) return new Depth3DEligibilityResult(false, "provider_not_ready");
            return new Depth3DEligibilityResult(true, "active");
        }
    }
}
