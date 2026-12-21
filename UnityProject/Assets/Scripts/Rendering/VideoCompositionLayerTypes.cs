using System;
using UnityEngine;

namespace PhotonVR.Rendering
{
    /// <summary>
    /// User-selectable video display path (int-backed for PlayerPrefs persistence; default Compatible = 0).
    /// </summary>
    public enum VideoDisplayMode
    {
        Compatible = 0,
        CompositionLayerExperimental = 1
    }

    /// <summary>
    /// Actual runtime rendering path currently presenting the video frame.
    /// </summary>
    public enum VideoRenderPath
    {
        CompatibleMesh = 0,
        OpenXRQuadUnderlay = 1,
        OpenXRCylinderUnderlay = 2,
        OpenXRQuadAndroidSurface = 3,
        OpenXRCylinderAndroidSurface = 4
    }

    /// <summary>
    /// Active geometric shape for the OpenXR composition layer.
    /// </summary>
    public enum VideoLayerShape
    {
        Quad = 0,
        Cylinder = 1
    }

    /// <summary>
    /// Active texture source mode for the OpenXR composition layer.
    /// </summary>
    public enum VideoLayerSourceKind
    {
        LocalTexture = 0,
        AndroidSurface = 1
    }

    /// <summary>
    /// Scene, UI, and interaction context evaluated BEFORE enabling or maintaining the OpenXR layer.
    /// </summary>
    public struct VideoCompositionContext : IEquatable<VideoCompositionContext>
    {
        public bool HudVisible;
        public bool OverlayOrModalOpen;
        public bool DanmakuVisible;
        public bool IsVirtualEnvironment;
        public bool IsLivePlayback;
        public bool IsCurved;
        public bool IsTransitionActive;
        public bool IsSwipePreviewActive;
        public bool IsPanorama;
        public bool IsStereoVideo;
        public bool IsAppActive;

        public static VideoCompositionContext CreateDefault()
        {
            return new VideoCompositionContext
            {
                HudVisible = false,
                OverlayOrModalOpen = false,
                DanmakuVisible = false,
                IsVirtualEnvironment = false,
                IsLivePlayback = false,
                IsCurved = false,
                IsTransitionActive = false,
                IsSwipePreviewActive = false,
                IsAppActive = true
            };
        }

        public bool Equals(VideoCompositionContext other)
        {
            return HudVisible == other.HudVisible
                && OverlayOrModalOpen == other.OverlayOrModalOpen
                && DanmakuVisible == other.DanmakuVisible
                && IsVirtualEnvironment == other.IsVirtualEnvironment
                && IsLivePlayback == other.IsLivePlayback
                && IsCurved == other.IsCurved
                && IsTransitionActive == other.IsTransitionActive
                && IsPanorama == other.IsPanorama && IsStereoVideo == other.IsStereoVideo
                && IsSwipePreviewActive == other.IsSwipePreviewActive
                && IsAppActive == other.IsAppActive;
        }

        public override bool Equals(object obj)
        {
            return obj is VideoCompositionContext other && Equals(other);
        }

        public override int GetHashCode()
        {
            unchecked
            {
                int hash = HudVisible ? 1 : 0;
                hash = (hash * 397) ^ (OverlayOrModalOpen ? 1 : 0);
                hash = (hash * 397) ^ (DanmakuVisible ? 1 : 0);
                hash = (hash * 397) ^ (IsVirtualEnvironment ? 1 : 0);
                hash = (hash * 397) ^ (IsLivePlayback ? 1 : 0);
                hash = (hash * 397) ^ (IsCurved ? 1 : 0);
                hash = (hash * 397) ^ (IsTransitionActive ? 1 : 0);
                hash = (hash * 397) ^ (IsSwipePreviewActive ? 1 : 0);
                hash = (hash * 397) ^ (IsStereoVideo ? 1 : 0) ^ (IsPanorama ? 2 : 0);
                hash = (hash * 397) ^ (IsAppActive ? 1 : 0);
                return hash;
            }
        }
    }

    /// <summary>
    /// Snapshot of all shader parameters baked into the intermediate RenderTexture (or punch-through pass).
    /// Used for change-detection so GPU blits run ONLY when a new video frame arrives or visual parameters change.
    /// </summary>
    public struct VideoVisualParams : IEquatable<VideoVisualParams>
    {
        public float AspectRatio;
        public float CornerRadius;
        public float EdgeSoftness;
        public float FeatherWidth;
        public float RotationDeg;
        public float FlipY;
        public float Brightness;
        public float FadeAlpha;
        public float Sharpness;
        public float PhotonImmersive;
        public float PhotonFeatherSoftness;
        public bool BakeAlphaMask;
        public bool UseMipChain;

        public void ApplyLayerFilters(bool hardwareSharpening, bool hardwareSuperSampling)
        {
            if (hardwareSharpening) Sharpness = 0f;
            UseMipChain = !hardwareSuperSampling;
        }

        public static VideoVisualParams CreateDefault()
        {
            return new VideoVisualParams
            {
                AspectRatio = 9f / 16f,
                CornerRadius = 0.042f,
                EdgeSoftness = 0.0018f,
                FeatherWidth = 0.042f,
                RotationDeg = 0f,
                FlipY = 0f,
                Brightness = 1.0f,
                FadeAlpha = 1.0f,
                Sharpness = 0.38f,
                PhotonImmersive = 0f,
                PhotonFeatherSoftness = 1.0f,
                BakeAlphaMask = true
            };
        }

        public bool Equals(VideoVisualParams other)
        {
            const float eps = 0.0002f;
            return Math.Abs(AspectRatio - other.AspectRatio) <= eps
                && Math.Abs(CornerRadius - other.CornerRadius) <= eps
                && Math.Abs(EdgeSoftness - other.EdgeSoftness) <= eps
                && Math.Abs(FeatherWidth - other.FeatherWidth) <= eps
                && Math.Abs(RotationDeg - other.RotationDeg) <= 0.1f
                && Math.Abs(FlipY - other.FlipY) <= 0.1f
                && Math.Abs(Brightness - other.Brightness) <= eps
                && Math.Abs(FadeAlpha - other.FadeAlpha) <= eps
                && Math.Abs(Sharpness - other.Sharpness) <= eps
                && Math.Abs(PhotonImmersive - other.PhotonImmersive) <= eps
                && Math.Abs(PhotonFeatherSoftness - other.PhotonFeatherSoftness) <= eps
                && UseMipChain == other.UseMipChain && BakeAlphaMask == other.BakeAlphaMask;
        }

        public override bool Equals(object obj)
        {
            return obj is VideoVisualParams other && Equals(other);
        }

        public override int GetHashCode()
        {
            unchecked
            {
                int hash = Mathf.RoundToInt(AspectRatio * 1000f);
                hash = (hash * 397) ^ Mathf.RoundToInt(FeatherWidth * 10000f);
                hash = (hash * 397) ^ Mathf.RoundToInt(Brightness * 1000f);
                hash = (hash * 397) ^ Mathf.RoundToInt(PhotonImmersive * 1000f);
                hash = (hash * 397) ^ Mathf.RoundToInt(PhotonFeatherSoftness * 1000f);
                hash = (hash * 397) ^ (UseMipChain ? 1 : 0);
                hash = (hash * 397) ^ (BakeAlphaMask ? 1 : 0);
                return hash;
            }
        }
    }

    /// <summary>
    /// Single-source-of-truth metric pose/size/curvature snapshot sampled from SpatialScreenController.
    /// </summary>
    public struct VideoPoseMetrics
    {
        public Vector3 WorldPosition;
        public Quaternion WorldRotation;
        public Vector2 SizeMeters;
        public float CurvatureDegrees;
        public float TargetCurvatureDegrees;
    }

    /// <summary>
    /// Read-only diagnostic and UI snapshot for VideoCompositionLayerController.
    /// Separately tracks ComponentEnabled, FirstFrameArrived, HeadsetDisplayed, Cylinder state,
    /// and Live LocalTexture (readback) vs Live AndroidSurface (direct) output paths.
    /// </summary>
    public sealed class VideoCompositionSnapshot
    {
        public VideoDisplayMode RequestedMode;
        public VideoRenderPath ActivePath;
        public bool IsLayerActive;
        public bool IsAvailableOnPlatform;
        public bool ComponentEnabled;
        public bool FirstFrameArrived;
        public bool HeadsetDisplayed;
        public long ActiveRequestId;
        public int LayerOrder;
        public int PassthroughOrder;
        public int TextureWidth;
        public int TextureHeight;
        public bool UsesPunchThrough;
        public bool SuperSamplingActive;
        public bool SharpeningActive;
        public bool LayerCreationFailed;
        public bool IsLiveViaLocalTexture;

        // Phase C-1: Cylinder Composition Layer telemetry
        public bool CylinderExperimentalEnabled;
        public bool IsCylinderSupported;
        public bool IsCylinderActive;
        public float CylinderRadiusMeters;
        public float CylinderCentralAngleDeg;
        public float CylinderEdgeErrorMeters;

        // Phase C-2: Live Direct AndroidSurface telemetry
        public bool LiveDirectSurfaceEnabled;
        public bool IsAndroidSurfaceSupported;
        public bool IsLiveDirectSurfaceActive;
        public int ActiveAndroidSurfaceGeneration;
        public string LiveOutputPathLabel = "兼容";

        public string ActivePathLabel = "兼容";
        public string FallbackReason = "";
        public string FallbackDisplayReason = "";
        public long BlitCount;
        public long SkippedBlitCount;
        public float LastBlitMs;

        public VideoCompositionSnapshot Clone()
        {
            return (VideoCompositionSnapshot)MemberwiseClone();
        }
    }

    public static class VideoCompositionFallbackReasons
    {
        public const string Panorama = "panorama_mesh";
        public const string StereoVideo = "stereo_mesh";
        public const string None = "";
        public const string CompatibleModeSelected = "";
        public const string XrCompositorUnavailable = "xr_compositor_unavailable";
        public const string XrSessionLost = "xr_session_lost";
        public const string AppInactive = "app_inactive";
        public const string SwipePreviewActive = "swipe_preview_active";
        public const string SwitchTransitionActive = "switch_transition_active";
        public const string CurvedScreenPlanarOnly = "curved_screen_planar_only";
        public const string CurvedScreenCylinderDisabled = "curved_screen_cylinder_disabled";
        public const string CurvatureAnimating = "curvature_animating";
        public const string CylinderExtensionUnsupported = "cylinder_extension_unsupported";
        public const string CylinderGeometryMisaligned = "cylinder_geometry_misaligned";
        public const string ModalOverlayConflict = "modal_overlay_conflict";
        public const string VirtualEnvHudFrostedGlassConflict = "virtual_env_hud_frosted_glass_conflict";
        public const string VirtualEnvDanmakuOcclusionConflict = "virtual_env_danmaku_occlusion_conflict";
        public const string VirtualEnvDefaultLayerBlendUnsupported = "virtual_env_default_layer_blend_unsupported";
        public const string LayerOrderAboveScene = "layer_order_above_scene";
        public const string LayerOrderBehindPassthrough = "layer_order_behind_passthrough";
        public const string PassthroughPending = "passthrough_order_pending";
        public const string NoVideoTexture = "no_video_texture";
        public const string WaitingFirstFrame = "waiting_first_frame";
        public const string PlaybackError = "playback_error";
        public const string LiveDirectSurfaceDisabled = "live_direct_surface_disabled";
        public const string LiveDirectSurfaceUnsupported = "live_direct_surface_unsupported";
        public const string LiveDirectSurfaceWaiting = "live_direct_surface_waiting";
        public const string LiveDirectSurfaceTimeout = "live_direct_surface_timeout";
        public const string LiveDirectSurfaceFirstFrameTimeout = "live_direct_first_frame_timeout";
        public const string LiveDirectSurfaceFailedPrefix = "live_direct_surface_failed:";
        public const string LayerCreationFailedPrefix = "layer_creation_failed:";
        public const string BlitFailedPrefix = "blit_failed:";
        public const string PunchThroughFailedPrefix = "punch_through_failed:";
    }

    public static class VideoCompositionDisplayFormatter
    {
        public static VideoDisplayMode SanitizeMode(int storedValue)
        {
            return storedValue == (int)VideoDisplayMode.CompositionLayerExperimental
                ? VideoDisplayMode.CompositionLayerExperimental
                : VideoDisplayMode.Compatible;
        }

        public static string FormatModeLabel(VideoDisplayMode mode)
        {
            return mode == VideoDisplayMode.CompositionLayerExperimental
                ? "合成层（实验）"
                : "兼容";
        }

        public static string FormatFallbackDisplayReason(string reason)
        {
            if (string.IsNullOrEmpty(reason)) return "";
            if (reason == VideoCompositionFallbackReasons.XrCompositorUnavailable) return "当前环境无 OpenXR 合成层";
            if (reason == VideoCompositionFallbackReasons.XrSessionLost) return "XR 会话已重置";
            if (reason == VideoCompositionFallbackReasons.Panorama) return "全景视频使用球幕";
            if (reason == VideoCompositionFallbackReasons.StereoVideo) return "立体视频使用双眼网格";
            if (reason == VideoCompositionFallbackReasons.AppInactive) return "应用非前台";
            if (reason == VideoCompositionFallbackReasons.SwipePreviewActive) return "滑动切播预览";
            if (reason == VideoCompositionFallbackReasons.SwitchTransitionActive) return "切播过渡动画";
            if (reason == VideoCompositionFallbackReasons.CurvedScreenPlanarOnly) return "曲面屏暂用兼容渲染";
            if (reason == VideoCompositionFallbackReasons.CurvedScreenCylinderDisabled) return "曲面合成层未开启";
            if (reason == VideoCompositionFallbackReasons.CurvatureAnimating) return "曲率渐变中沿用网格";
            if (reason == VideoCompositionFallbackReasons.CylinderExtensionUnsupported) return "设备不支持曲面合成层扩展";
            if (reason == VideoCompositionFallbackReasons.CylinderGeometryMisaligned) return "曲面几何未对齐已回退";
            if (reason == VideoCompositionFallbackReasons.ModalOverlayConflict) return "弹窗覆盖遮挡保护";
            if (reason == VideoCompositionFallbackReasons.VirtualEnvHudFrostedGlassConflict) return "虚拟场景 HUD 磨砂保护";
            if (reason == VideoCompositionFallbackReasons.VirtualEnvDanmakuOcclusionConflict) return "虚拟场景弹幕遮挡保护";
            if (reason == VideoCompositionFallbackReasons.VirtualEnvDefaultLayerBlendUnsupported) return "虚拟场景遮罩混合不可用";
            if (reason == VideoCompositionFallbackReasons.PassthroughPending) return "等待透视层确认，使用视频网格";
            if (reason == VideoCompositionFallbackReasons.LayerOrderAboveScene) return "层序无法置于 UI 之下";
            if (reason == VideoCompositionFallbackReasons.LayerOrderBehindPassthrough) return "层序无法置于透视之上";
            if (reason == VideoCompositionFallbackReasons.NoVideoTexture) return "等待视频纹理";
            if (reason == VideoCompositionFallbackReasons.WaitingFirstFrame) return "等待当前视频首帧";
            if (reason == VideoCompositionFallbackReasons.PlaybackError) return "播放异常回退";
            if (reason == VideoCompositionFallbackReasons.LiveDirectSurfaceDisabled) return "直播直出未开启";
            if (reason == VideoCompositionFallbackReasons.LiveDirectSurfaceUnsupported) return "设备不支持直播 Surface 直出";
            if (reason == VideoCompositionFallbackReasons.LiveDirectSurfaceWaiting) return "等待直播 Surface 就绪";
            if (reason == VideoCompositionFallbackReasons.LiveDirectSurfaceTimeout) return "直播 Surface 获取超时已回退";
            if (reason == VideoCompositionFallbackReasons.LiveDirectSurfaceFirstFrameTimeout) return "直播直出首帧超时已回退";
            if (reason.StartsWith(VideoCompositionFallbackReasons.LiveDirectSurfaceFailedPrefix, StringComparison.Ordinal)) return "直播直出失败已回退";
            if (reason.StartsWith(VideoCompositionFallbackReasons.LayerCreationFailedPrefix, StringComparison.Ordinal)) return "合成层创建失败";
            if (reason.StartsWith(VideoCompositionFallbackReasons.BlitFailedPrefix, StringComparison.Ordinal)) return "合成层纹理处理失败";
            if (reason.StartsWith(VideoCompositionFallbackReasons.PunchThroughFailedPrefix, StringComparison.Ordinal)) return "虚拟场景遮罩失败";
            return reason;
        }

        public static string FormatDisplaySummary(VideoCompositionSnapshot snap)
        {
            if (snap == null) return "视频显示  兼容";
            if (snap.RequestedMode == VideoDisplayMode.Compatible)
            {
                return "视频显示  兼容";
            }
            if (snap.IsLayerActive)
            {
                if (snap.IsLiveDirectSurfaceActive)
                {
                    return snap.IsCylinderActive
                        ? "视频显示  合成层（实验） · 曲面直播直出"
                        : "视频显示  合成层（实验） · 直播直出";
                }
                if (snap.IsCylinderActive)
                {
                    return snap.UsesPunchThrough
                        ? "视频显示  合成层（实验） · 曲面虚拟遮罩"
                        : "视频显示  合成层（实验） · 曲面已生效";
                }
                return snap.UsesPunchThrough
                    ? "视频显示  合成层（实验） · 虚拟遮罩"
                    : "视频显示  合成层（实验） · 已生效";
            }
            string detail = !string.IsNullOrEmpty(snap.FallbackDisplayReason)
                ? snap.FallbackDisplayReason
                : FormatFallbackDisplayReason(snap.FallbackReason);
            return string.IsNullOrEmpty(detail)
                ? "视频显示  合成层（实验） · 兼容回退"
                : "视频显示  合成层（实验） · 回退(" + detail + ")";
        }

        public static string FormatDiagnosticLine(VideoCompositionSnapshot snap)
        {
            if (snap == null) return "VideoLayer=uninitialized";
            string fb = string.IsNullOrEmpty(snap.FallbackReason) ? "none" : snap.FallbackReason;
            string pathName;
            switch (snap.ActivePath)
            {
                case VideoRenderPath.OpenXRQuadUnderlay: pathName = "OpenXRQuad"; break;
                case VideoRenderPath.OpenXRCylinderUnderlay: pathName = "OpenXRCyl"; break;
                case VideoRenderPath.OpenXRQuadAndroidSurface: pathName = "OpenXRQuadSurface"; break;
                case VideoRenderPath.OpenXRCylinderAndroidSurface: pathName = "OpenXRCylSurface"; break;
                default: pathName = "Mesh"; break;
            }
            string livePath = snap.IsLiveDirectSurfaceActive
                ? "AndroidSurface(gen=" + snap.ActiveAndroidSurfaceGeneration + ")"
                : (snap.IsLiveViaLocalTexture ? "LocalTex(readback)" : "None");
            string cylInfo = snap.IsCylinderActive
                ? string.Format(" cyl=1(R={0:F2}m,ang={1:F1}deg,err={2:F2}mm)",
                    snap.CylinderRadiusMeters, snap.CylinderCentralAngleDeg, snap.CylinderEdgeErrorMeters * 1000f)
                : (snap.CylinderExperimentalEnabled ? " cyl=0(optIn=1)" : "");
            return string.Format(
                "VideoLayer req={0} path={1} avail={2} comp={3} ff={4} hmd={5} order={6} ptOrder={7} punch={8} ss={9} shrp={10} tex={11}x{12} blit={13}(skip={14},last={15:F2}ms){16} livePath={17} fb={18}",
                snap.RequestedMode == VideoDisplayMode.CompositionLayerExperimental ? "Comp" : "Compat",
                pathName,
                snap.IsAvailableOnPlatform ? 1 : 0,
                snap.ComponentEnabled ? 1 : 0,
                snap.FirstFrameArrived ? 1 : 0,
                snap.HeadsetDisplayed ? 1 : 0,
                snap.LayerOrder,
                snap.PassthroughOrder,
                snap.UsesPunchThrough ? 1 : 0,
                snap.SuperSamplingActive ? 1 : 0,
                snap.SharpeningActive ? 1 : 0,
                snap.TextureWidth,
                snap.TextureHeight,
                snap.BlitCount,
                snap.SkippedBlitCount,
                snap.LastBlitMs,
                cylInfo,
                livePath,
                fb);
        }
    }
}
