using System;
using UnityEngine;
using UnityEngine.Rendering.Universal;
using UnityEngine.XR.ARFoundation;

namespace PhotonVR.XR
{
    public enum BoundaryVisibilityState
    {
        Unsupported = 0,
        NotSuppressed = 1,
        Suppressed = 2
    }

    /// <summary>
    /// Isolated driver hook implemented ONLY by Quest-specific assembly (PhotonVR.XR.MetaQuest).
    /// Keeps PICO and Editor builds 100% free of Unity.XR.MetaOpenXR references.
    /// </summary>
    public interface IBoundaryVisibilityDriver
    {
        bool IsSupported { get; }
        BoundaryVisibilityState CurrentState { get; }
        event Action<BoundaryVisibilityState> StateChanged;
        bool TryRequestSuppressed(bool suppress, out string reason);
    }

    public static class QuestBoundaryBridge
    {
        private static IBoundaryVisibilityDriver _driver;
        public static IBoundaryVisibilityDriver Driver { get { return _driver; } }

        public static void RegisterDriver(IBoundaryVisibilityDriver driver)
        {
            _driver = driver;
        }
    }

    [Serializable]
    public sealed class XRPlatformCapabilities
    {
        public string PlatformName = "Editor";
        public string DeviceModel = "";
        public string GraphicsApi = "";
        /// <summary>
        /// Measured display refresh rate in Hz, or 0 when not yet measured / unreadable.
        /// Never treat an unmeasured default as a real headset refresh rate.
        /// </summary>
        public float RefreshRateHz = 0f;
        public bool HasMeasuredRefreshRate = false;
        public bool RefreshRateControlSupported = false;
        public bool IsRealHeadset = false;
        public bool PassthroughSupported = false;
        public bool HandTrackingSupported = false;
        public bool FfrSupported = false;
        public bool BoundarySuppressionSupported = false;
    }

    public interface IXRPlatformAdapter
    {
        XRPlatformCapabilities Capabilities { get; }
        BoundaryVisibilityState CurrentBoundaryVisibility { get; }
        DisplayRefreshRateController RefreshRateController { get; }
        void Initialize(Camera mainCamera, ARCameraManager arCameraManager);
        bool SetPassthroughEnabled(bool enabled);
        bool IsPassthroughActive { get; }
        bool TrySetBoundarySuppressed(bool suppress, out string statusReason);
        void SetFoveatedRenderingLevel(float normalizedLevel);
        float GetActualFoveatedRenderingLevel();
        string GetDisplayDiagnostics();
    }

    /// <summary>
    /// Desktop Editor preview adapter: clearly marks IsRealHeadset = false so preview is never confused with real device verification.
    /// </summary>
    public sealed class EditorXRPlatformAdapter : IXRPlatformAdapter
    {
        private bool _passthroughActive;
        private readonly DisplayRefreshRateController _refreshRateController;
        public XRPlatformCapabilities Capabilities { get; private set; }
        public BoundaryVisibilityState CurrentBoundaryVisibility { get { return BoundaryVisibilityState.Unsupported; } }
        public DisplayRefreshRateController RefreshRateController { get { return _refreshRateController; } }
        public bool IsPassthroughActive { get { return _passthroughActive; } }

        public EditorXRPlatformAdapter()
        {
            Capabilities = new XRPlatformCapabilities
            {
                PlatformName = "UnityEditor_DesktopPreview",
                DeviceModel = SystemInfo.deviceModel,
                GraphicsApi = SystemInfo.graphicsDeviceType.ToString(),
                RefreshRateHz = 0f,
                HasMeasuredRefreshRate = false,
                RefreshRateControlSupported = false,
                IsRealHeadset = false,
                PassthroughSupported = true, // Simulated room backdrop in Editor only
                HandTrackingSupported = false,
                FfrSupported = false,
                BoundarySuppressionSupported = false
            };

            _refreshRateController = new DisplayRefreshRateController(
                new UnityXRDisplayReadOnlyDriver("EditorPreviewReadOnly", "editor_preview_unsupported"),
                new DisplayRefreshRateOptions { DeviceProfileName = SystemInfo.deviceModel });
            _refreshRateController.StateChanged += SyncCapabilitiesFromRefreshRate;
        }

        private void SyncCapabilitiesFromRefreshRate(RefreshRateSnapshot snapshot)
        {
            SyncCapabilities(Capabilities, snapshot);
        }

        internal static void SyncCapabilities(XRPlatformCapabilities capabilities, RefreshRateSnapshot snapshot)
        {
            if (capabilities == null || snapshot == null) return;
            capabilities.HasMeasuredRefreshRate = snapshot.ActualHz.HasValue;
            capabilities.RefreshRateHz = snapshot.ActualHz.HasValue ? snapshot.ActualHz.Value : 0f;
            capabilities.RefreshRateControlSupported = snapshot.IsAvailableOnPlatform;
        }

        public void Initialize(Camera mainCamera, ARCameraManager arCameraManager)
        {
            ConfigureSafeUrpCamera(mainCamera);
        }

        public bool SetPassthroughEnabled(bool enabled)
        {
            _passthroughActive = enabled;
            return true;
        }

        public bool TrySetBoundarySuppressed(bool suppress, out string statusReason)
        {
            statusReason = "editor_unsupported";
            return false;
        }

        public void SetFoveatedRenderingLevel(float normalizedLevel)
        {
            // No-op in Editor preview
        }

        public float GetActualFoveatedRenderingLevel() { return 0f; }
        public string GetDisplayDiagnostics()
        {
            string hz = _refreshRateController != null
                ? DisplayRefreshRateStatusFormatter.FormatActualRateLabel(_refreshRateController.ActualHz)
                : "未知";
            return "EditorPreview ffr=0.00 hz=" + hz;
        }

        internal static void ConfigureSafeUrpCamera(Camera mainCamera)
        {
            if (mainCamera == null) return;
            mainCamera.allowHDR = false;
            var urpData = mainCamera.GetUniversalAdditionalCameraData();
            if (urpData != null)
            {
                urpData.renderPostProcessing = false;
            }
        }
    }

    /// <summary>
    /// Meta Quest OpenXR adapter (Meta OpenXR 2.7.0 + AR Foundation 6.6.0 Camera Passthrough).
    /// Toggles BOTH ARCameraManager and ARCameraBackground so Meta compositor submits XrCompositionLayerPassthroughFB.
    /// </summary>
    public sealed class MetaQuestPlatformAdapter : IXRPlatformAdapter
    {
        private ARCameraManager _arCameraManager;
        private ARCameraBackground _arCameraBackground;
        private readonly DisplayRefreshRateController _refreshRateController;
        public XRPlatformCapabilities Capabilities { get; private set; }
        public DisplayRefreshRateController RefreshRateController { get { return _refreshRateController; } }

        public BoundaryVisibilityState CurrentBoundaryVisibility
        {
            get
            {
                IBoundaryVisibilityDriver driver = QuestBoundaryBridge.Driver;
                return driver != null ? driver.CurrentState : BoundaryVisibilityState.Unsupported;
            }
        }

        public bool IsPassthroughActive
        {
            get
            {
                return _arCameraManager != null && _arCameraManager.enabled &&
                       (_arCameraBackground == null || _arCameraBackground.enabled);
            }
        }

        public MetaQuestPlatformAdapter()
        {
            Capabilities = new XRPlatformCapabilities
            {
                PlatformName = "MetaQuest_OpenXR",
                DeviceModel = SystemInfo.deviceModel,
                GraphicsApi = SystemInfo.graphicsDeviceType.ToString(),
                RefreshRateHz = 0f,
                HasMeasuredRefreshRate = false,
                RefreshRateControlSupported = false,
                IsRealHeadset = Application.platform == RuntimePlatform.Android,
                PassthroughSupported = true,
                HandTrackingSupported = true,
                FfrSupported = true,
                BoundarySuppressionSupported = false
            };

            IDisplayRefreshRateDriver driver = QuestRefreshRateBridge.Driver
                ?? new UnityXRDisplayReadOnlyDriver("QuestReadOnlyFallback", "meta_refresh_rate_driver_not_registered");
            _refreshRateController = new DisplayRefreshRateController(
                driver,
                new DisplayRefreshRateOptions
                {
                    DeviceProfileName = SystemInfo.deviceModel,
                    VerifiedAuto90DeviceProfiles = new[] { "Quest 3", "Quest_3", "Meta Quest 3", "Oculus Quest 3", "eureka", "Quest 3S", "Meta Quest 3S", "Oculus Quest 3S", "panther" }
                });
            _refreshRateController.StateChanged += snapshot => EditorXRPlatformAdapter.SyncCapabilities(Capabilities, snapshot);
        }

        public void Initialize(Camera mainCamera, ARCameraManager arCameraManager)
        {
            _arCameraManager = arCameraManager;
            EditorXRPlatformAdapter.ConfigureSafeUrpCamera(mainCamera);
            if (mainCamera != null)
            {
                if (_arCameraManager == null) _arCameraManager = mainCamera.GetComponent<ARCameraManager>();
                _arCameraBackground = mainCamera.GetComponent<ARCameraBackground>();
            }
            Capabilities.PassthroughSupported = _arCameraManager != null;
            IBoundaryVisibilityDriver driver = QuestBoundaryBridge.Driver;
            Capabilities.BoundarySuppressionSupported = driver != null && driver.IsSupported;
        }

        public bool SetPassthroughEnabled(bool enabled)
        {
            if (_arCameraManager == null)
            {
                return false;
            }
            _arCameraManager.enabled = enabled;
            if (_arCameraBackground != null)
            {
                _arCameraBackground.enabled = enabled;
            }
            return true;
        }

        public bool TrySetBoundarySuppressed(bool suppress, out string statusReason)
        {
            IBoundaryVisibilityDriver driver = QuestBoundaryBridge.Driver;
            if (driver == null || !driver.IsSupported)
            {
                Capabilities.BoundarySuppressionSupported = false;
                statusReason = "driver_unsupported";
                return false;
            }
            Capabilities.BoundarySuppressionSupported = true;
            if (suppress && !IsPassthroughActive)
            {
                statusReason = "passthrough_not_active";
                return false;
            }
            return driver.TryRequestSuppressed(suppress, out statusReason);
        }

        public void SetFoveatedRenderingLevel(float normalizedLevel)
        {
            var displays = new System.Collections.Generic.List<UnityEngine.XR.XRDisplaySubsystem>();
            SubsystemManager.GetSubsystems(displays);
            foreach (var d in displays)
            {
                if (d.running)
                {
                    d.foveatedRenderingLevel = Mathf.Clamp01(normalizedLevel);
                }
            }
        }

        public float GetActualFoveatedRenderingLevel()
        {
            var displays = new System.Collections.Generic.List<UnityEngine.XR.XRDisplaySubsystem>();
            SubsystemManager.GetSubsystems(displays);
            foreach (var d in displays)
            {
                if (d.running) return d.foveatedRenderingLevel;
            }
            return -1f;
        }

        public string GetDisplayDiagnostics()
        {
            var displays = new System.Collections.Generic.List<UnityEngine.XR.XRDisplaySubsystem>();
            SubsystemManager.GetSubsystems(displays);
            foreach (var d in displays)
            {
                if (!d.running) continue;
                int passCount = d.GetRenderPassCount();
                int eyeW = 0, eyeH = 0;
                if (passCount > 0)
                {
                    UnityEngine.XR.XRDisplaySubsystem.XRRenderPass pass;
                    d.GetRenderPass(0, out pass);
                    eyeW = pass.renderTargetDesc.width;
                    eyeH = pass.renderTargetDesc.height;
                }
                string hzText = _refreshRateController != null && _refreshRateController.ActualHz.HasValue
                    ? _refreshRateController.ActualHz.Value.ToString("F1", System.Globalization.CultureInfo.InvariantCulture)
                    : "unknown";
                return string.Format("QuestOpenXR running=True ffr={0:F2} flags={1} eyeRT={2}x{3} passes={4} hz={5}",
                    d.foveatedRenderingLevel, d.foveatedRenderingFlags, eyeW, eyeH, passCount, hzText);
            }
            return "QuestOpenXR running=False";
        }
    }

    /// <summary>
    /// PICO OpenXR adapter (com.unity.xr.openxr.picoxr 1.4.1).
    /// Strictly enforces URP Post-Processing = OFF and HDR = OFF to prevent PICO passthrough black screen.
    /// </summary>
    public sealed class PicoXRPlatformAdapter : IXRPlatformAdapter
    {
        private ARCameraManager _arCameraManager;
        private ARCameraBackground _arCameraBackground;
        private readonly DisplayRefreshRateController _refreshRateController;
        public XRPlatformCapabilities Capabilities { get; private set; }
        public BoundaryVisibilityState CurrentBoundaryVisibility { get { return BoundaryVisibilityState.Unsupported; } }
        public DisplayRefreshRateController RefreshRateController { get { return _refreshRateController; } }
        public bool IsPassthroughActive
        {
            get
            {
                return _arCameraManager != null && _arCameraManager.enabled &&
                       (_arCameraBackground == null || _arCameraBackground.enabled);
            }
        }

        public PicoXRPlatformAdapter()
        {
            Capabilities = new XRPlatformCapabilities
            {
                PlatformName = "PICO_OpenXR",
                DeviceModel = SystemInfo.deviceModel,
                GraphicsApi = SystemInfo.graphicsDeviceType.ToString(),
                RefreshRateHz = 0f,
                HasMeasuredRefreshRate = false,
                RefreshRateControlSupported = false,
                IsRealHeadset = Application.platform == RuntimePlatform.Android,
                PassthroughSupported = true,
                HandTrackingSupported = true,
                FfrSupported = true,
                BoundarySuppressionSupported = false
            };

            _refreshRateController = new DisplayRefreshRateController(
                PicoRefreshRateBridge.Driver ?? new UnityXRDisplayReadOnlyDriver("PicoOpenXR", "pico_refresh_feature_missing"),
                new DisplayRefreshRateOptions
                {
                    DeviceProfileName = SystemInfo.deviceModel,
                    VerifiedAuto90DeviceProfiles = new[] { "PICO 4 Ultra", "PICO4 Ultra", "PICO 4 Ultra Enterprise", "PICO PICO 4 Ultra", "PICO_4_Ultra", "A9210", "PICO A9210" }
                });
            _refreshRateController.StateChanged += snapshot => EditorXRPlatformAdapter.SyncCapabilities(Capabilities, snapshot);
        }

        public void Initialize(Camera mainCamera, ARCameraManager arCameraManager)
        {
            _arCameraManager = arCameraManager;
            // Critical PICO rule: disable full-screen post-processing & HDR so VST passthrough renders cleanly
            EditorXRPlatformAdapter.ConfigureSafeUrpCamera(mainCamera);
            if (mainCamera != null)
            {
                if (_arCameraManager == null) _arCameraManager = mainCamera.GetComponent<ARCameraManager>();
                _arCameraBackground = mainCamera.GetComponent<ARCameraBackground>();
            }
            Capabilities.PassthroughSupported = _arCameraManager != null;
        }

        public bool SetPassthroughEnabled(bool enabled)
        {
            if (_arCameraManager == null)
            {
                return false;
            }
            _arCameraManager.enabled = enabled;
            if (_arCameraBackground != null)
            {
                _arCameraBackground.enabled = enabled;
            }
            return true;
        }

        public bool TrySetBoundarySuppressed(bool suppress, out string statusReason)
        {
            statusReason = "pico_unsupported";
            return false;
        }

        public void SetFoveatedRenderingLevel(float normalizedLevel)
        {
            var displays = new System.Collections.Generic.List<UnityEngine.XR.XRDisplaySubsystem>();
            SubsystemManager.GetSubsystems(displays);
            foreach (var d in displays)
            {
                if (d.running)
                {
                    d.foveatedRenderingLevel = Mathf.Clamp01(normalizedLevel);
                }
            }
        }

        public float GetActualFoveatedRenderingLevel()
        {
            var displays = new System.Collections.Generic.List<UnityEngine.XR.XRDisplaySubsystem>();
            SubsystemManager.GetSubsystems(displays);
            foreach (var d in displays)
            {
                if (d.running) return d.foveatedRenderingLevel;
            }
            return -1f;
        }

        public string GetDisplayDiagnostics()
        {
            var displays = new System.Collections.Generic.List<UnityEngine.XR.XRDisplaySubsystem>();
            SubsystemManager.GetSubsystems(displays);
            foreach (var d in displays)
            {
                if (d.running)
                {
                    string hzText = _refreshRateController != null && _refreshRateController.ActualHz.HasValue
                        ? _refreshRateController.ActualHz.Value.ToString("F1", System.Globalization.CultureInfo.InvariantCulture)
                        : "unknown";
                    return string.Format("PicoOpenXR running=True ffr={0:F2} hz={1}", d.foveatedRenderingLevel, hzText);
                }
            }
            return "PicoOpenXR running=False";
        }
    }

    public static class XRPlatformAdapterFactory
    {
        public static IXRPlatformAdapter Create()
        {
#if !UNITY_EDITOR && TARGET_META_QUEST
            return new MetaQuestPlatformAdapter();
#elif !UNITY_EDITOR && TARGET_PICO
            return new PicoXRPlatformAdapter();
#else
            return new EditorXRPlatformAdapter();
#endif
        }
    }
}
