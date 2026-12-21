using System;
using UnityEngine;

namespace PhotonVR.Rendering
{
    /// <summary>
    /// Test-seam abstraction over Unity.XR.CompositionLayers + OpenXRLayerProvider
    /// supporting Phase B Planar Quad (LocalTexture), Phase C-1 Cylinder (XR_KHR_composition_layer_cylinder),
    /// and Phase C-2 AndroidSurface direct output (XR_KHR_android_surface_swapchain).
    /// </summary>
    public interface IVideoCompositionLayerBackend : IDisposable
    {
        bool IsSupportedOnPlatform { get; }
        bool IsXrSessionRunning { get; }
        bool IsProviderStarted { get; }
        bool IsCylinderSupported { get; }
        bool IsAndroidSurfaceSupported { get; }
        bool SuperSamplingActive { get; }
        bool SharpeningActive { get; }
        bool IsComponentEnabled { get; }
        bool IsHeadsetDisplayed { get; }
        VideoLayerShape CurrentShape { get; }
        VideoLayerSourceKind CurrentSourceKind { get; }
        int CurrentOrder { get; }
        int DetectedPassthroughOrder { get; }
        Texture BoundTexture { get; }
        Vector2 ConfiguredAndroidSurfaceResolution { get; }

        event Action SessionLost;
        event Action SessionRestored;

        bool TryEnsureCreated(VideoLayerShape shape, VideoLayerSourceKind sourceKind, Vector2 androidSurfaceResolution, out string failureReason);
        bool TryConfigureOrderAndBlend(bool isVirtualEnvironment, out int assignedOrder, out int passthroughOrder, out string failureReason);
        void SetQuadPoseAndSize(Vector3 worldPosition, Quaternion worldRotation, Vector2 sizeMeters);
        void SetCylinderGeometry(in VideoCylinderParams cylinderParams);
        void SetTexture(Texture texture);
        bool TryAcquireAndroidSurface(out IntPtr surfaceHandle);
        void SetEnabled(bool enabled);
        void UnbindTexture();
        void DestroyLayerHost();
        void InvalidateSession();
    }

    /// <summary>
    /// Test-seam abstraction over the intermediate RenderTexture shader blit pass
    /// (orientation, flipY, 5-tap CAS, brightness, rounded corners, Photon feathering, premultiplied alpha).
    /// </summary>
    public interface IVideoIntermediateBlitPass : IDisposable
    {
        RenderTexture OutputTexture { get; }
        int OutputWidth { get; }
        int OutputHeight { get; }
        long TotalBlitCount { get; }
        float LastBlitMs { get; }

        bool TryBlit(Texture source, in VideoVisualParams visualParams, out string failureReason);
        void ClearOutput();
    }

    /// <summary>
    /// Test-seam abstraction over the compatible SpatialScreenController mesh renderer
    /// (normal SpatialVideoScreen, hidden for MR underlay, or punch-through mask for Virtual Env underlay).
    /// Strictly leaves BoxCollider, raycasts, gestures, and UI anchors untouched.
    /// </summary>
    public interface IVideoSurfacePresenter
    {
        void SetCompatibleMesh();
        void SetHiddenForUnderlay();
        bool TrySetPunchThroughMask(in VideoVisualParams visualParams, out string failureReason);
        void RestoreOriginal();
    }

    /// <summary>
    /// Isolated driver hook implemented by PhotonVR.Rendering.LayerSettings (unsafe native struct assembly)
    /// to attach Meta XR_FB_composition_layer_settings (hardware SuperSampling & Sharpening) onto video layers
    /// while keeping PhotonVR.Runtime free of unsafe code and MetaOpenXR dependencies.
    /// </summary>
    public interface IVideoCompositionLayerSettingsDriver
    {
        bool IsExtensionEnabled { get; }
        bool TryAttachAndConfigure(
            GameObject layerHost,
            bool enableSuperSampling,
            bool qualitySuperSampling,
            bool enableSharpening,
            bool qualitySharpening,
            out bool superSamplingActive,
            out bool sharpeningActive);
        void Detach(GameObject layerHost);
    }

    public static class VideoCompositionLayerSettingsBridge
    {
        private static IVideoCompositionLayerSettingsDriver _driver;
        public static IVideoCompositionLayerSettingsDriver Driver => _driver;

        public static void RegisterDriver(IVideoCompositionLayerSettingsDriver driver)
        {
            _driver = driver;
        }
    }
}
