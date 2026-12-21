using System;
using PhotonVR.Rendering;
using PhotonVR.Core;
using PhotonVR.XR;
using UnityEngine;
using UnityEngine.UI;

namespace PhotonVR.UI
{
    /// <summary>
    /// "更多 -> 高级 -> 显示" sub-panel providing independent Refresh Rate (自动 / 72 / 80 / 90 / 120 Hz),
    /// Video Display (兼容 / 合成层（实验）), independent Phase C experimental Cylinder & Live Direct Surface
    /// toggles (both default OFF), and Reset to Default.
    /// Platform/rate availability is evaluated strictly at runtime.
    /// </summary>
    public sealed class DisplaySettingsPanel : MonoBehaviour
    {
        [SerializeField] private Text refreshSummaryLabel;
        [SerializeField] private Text videoSummaryLabel;
        [SerializeField] private Text statusNoticeLabel;
        [SerializeField] private SpatialGlassButton btnRateAuto;
        [SerializeField] private SpatialGlassButton btnRate72, btnRate80, btnQuality, btnEye;

        [SerializeField] private SpatialGlassButton projectionEntry, projection, stereo, swap, center, rear, autoFormat, returnDisplay;
        [SerializeField] private Text formatStatus;
        [SerializeField] private GameObject[] regularControls, projectionControls;
        private bool _formatPage;
        private static readonly string[] ProjectionNames = { "自动", "2D 平面", "2D 曲面", "180° 全景", "360° 全景" };
        private static readonly string[] StereoNames = { "自动", "单眼", "左右 SBS", "上下 TB" };

        public void ConfigureProjection(SpatialGlassButton entry, Text status, SpatialGlassButton mode, SpatialGlassButton layout,
            SpatialGlassButton eyes, SpatialGlassButton resetView, SpatialGlassButton mr, Text hint, SpatialGlassButton automatic,
            SpatialGlassButton back, Transform plate, SpatialGlassButton close)
        {
            projectionEntry = entry; formatStatus = status; projection = mode; stereo = layout; swap = eyes;
            center = resetView; rear = mr; autoFormat = automatic; returnDisplay = back;
            projectionControls = new[] { status.transform.parent.gameObject, mode.gameObject, layout.gameObject, eyes.gameObject,
                resetView.gameObject, mr.gameObject, hint.transform.parent.gameObject, automatic.gameObject, back.gameObject };
            var normal = new System.Collections.Generic.List<GameObject>();
            foreach (Transform child in transform)
                if (child != plate && child != close.transform && child != entry.transform && Array.IndexOf(projectionControls, child.gameObject) < 0)
                    normal.Add(child.gameObject);
            regularControls = normal.ToArray();
            ShowFormat(false);
        }

        private void ShowFormat(bool show)
        {
            _formatPage = show;
            projectionEntry.SetLabel(show ? "返回显示" : "投影与立体");
            foreach (var go in regularControls) go.SetActive(!show);
            foreach (var go in projectionControls) go.SetActive(show);
        }

        public void BindProjection(Action<int> change)
        {
            if (projectionEntry == null) return;
            projectionEntry.Clicked += () => { ShowFormat(!_formatPage); change(0); };
            projection.Clicked += () => change(1);
            stereo.Clicked += () => change(2);
            swap.Clicked += () => change(3);
            center.Clicked += () => change(4);
            rear.Clicked += () => change(5);
            autoFormat.Clicked += () => change(6);
            returnDisplay.Clicked += () => ShowFormat(false);
        }

        private void OnDisable() { if (_formatPage) ShowFormat(false); }

        public void RefreshProjection(MediaItem item, bool rearActive, bool fromMr)
        {
            if (!_formatPage) return;
            bool valid = item != null;
            formatStatus.text = !valid ? "等待视频" : (item.Projection == VideoProjectionMode.Auto && item.Stereo == VideoStereoLayout.Auto ? "自动识别 · " : "当前 · ")
                + ProjectionNames[(int)item.ResolvedProjection] + "  " + StereoNames[(int)item.ResolvedStereo];
            projection.SetLabel("投影模式   " + ProjectionNames[valid ? (int)item.Projection : 0] + "   ›");
            stereo.SetLabel("立体格式   " + StereoNames[valid ? (int)item.Stereo : 0] + "   ›");
            swap.SetLabel(valid && item.SwapEyes ? "交换左右眼：开" : "交换左右眼：关");
            swap.Interactable = valid && item.ResolvedStereo != VideoStereoLayout.Mono;
            center.Interactable = valid && item.IsPanorama;
            rear.gameObject.SetActive(valid && item.ResolvedProjection == VideoProjectionMode.Equirect180);
            rear.Interactable = fromMr;
            rear.SetLabel(!fromMr ? "后方透视仅限从 MR 进入" : rearActive ? "后方透视：开" : "后方透视：关");
        }

        public void ConfigureQuality(SpatialGlassButton quality, SpatialGlassButton eye, SpatialGlassButton rate80)
        {
            btnQuality = quality;
            btnEye = eye;
            btnRate80 = rate80;
        }

        public void RefreshQuality(OnlineVideoQuality quality, EyeResolution eye, bool capped)
        {
            if (btnQuality != null) btnQuality.SetLabel(quality == OnlineVideoQuality.Prefer4K ? "画质：4K优先" :
                quality == OnlineVideoQuality.SaveData1080 ? "画质：1080p省流" : "画质：自动");
            if (btnEye != null) btnEye.SetLabel(eye == EyeResolution.Standard ? "清晰度：标准 1.0×" :
                eye == EyeResolution.High ? (capped ? "清晰度：高清（限 1.10×）" : "清晰度：高清 1.15×") :
                (capped ? "清晰度：超清（限 1.10×）" : "清晰度：超清 1.25×"));
        }
        [SerializeField] private SpatialGlassButton btnRate90;
        [SerializeField] private SpatialGlassButton btnRate120;
        [SerializeField] private SpatialGlassButton btnVideoCompatible;
        [SerializeField] private SpatialGlassButton btnVideoComposition;
        [SerializeField] private SpatialGlassButton btnCylinderExperimental;
        [SerializeField] private SpatialGlassButton btnLiveDirectSurface;
        [SerializeField] private SpatialGlassButton btnReset;
        [SerializeField] private SpatialGlassButton btnBack;
        [SerializeField] private SpatialGlassButton btnClose;

        private Action<RefreshRatePreference> _onSelectRefreshRate;
        private Action<VideoDisplayMode> _onSelectVideoMode;
        private Action _onToggleCylinder;
        private Action _onToggleLiveDirect;
        private Action _onResetDefaults;
        private Action _onBackToAdvanced;
        private Action _onClose;
        private bool _bound;

        public string RefreshSummaryText => refreshSummaryLabel != null ? refreshSummaryLabel.text : "";
        public string VideoSummaryText => videoSummaryLabel != null ? videoSummaryLabel.text : "";
        public string StatusNoticeText => statusNoticeLabel != null ? statusNoticeLabel.text : "";

        public void Configure(
            Text refreshSummary,
            Text videoSummary,
            Text statusNotice,
            SpatialGlassButton rateAuto,
            SpatialGlassButton rate72,
            SpatialGlassButton rate90,
            SpatialGlassButton rate120,
            SpatialGlassButton videoCompatible,
            SpatialGlassButton videoComposition,
            SpatialGlassButton resetButton,
            SpatialGlassButton backButton,
            SpatialGlassButton closeButton,
            SpatialGlassButton cylinderExperimentalButton = null,
            SpatialGlassButton liveDirectSurfaceButton = null)
        {
            refreshSummaryLabel = refreshSummary;
            videoSummaryLabel = videoSummary;
            statusNoticeLabel = statusNotice;
            btnRateAuto = rateAuto;
            btnRate72 = rate72;
            btnRate90 = rate90;
            btnRate120 = rate120;
            btnVideoCompatible = videoCompatible;
            btnVideoComposition = videoComposition;
            btnCylinderExperimental = cylinderExperimentalButton;
            btnLiveDirectSurface = liveDirectSurfaceButton;
            btnReset = resetButton;
            btnBack = backButton;
            btnClose = closeButton;
        }

        public void Bind(
            Action<RefreshRatePreference> onSelectRefreshRate,
            Action<VideoDisplayMode> onSelectVideoMode,
            Action onResetDefaults,
            Action onBackToAdvanced,
            Action onClose,
            Action onToggleCylinder = null,
            Action onToggleLiveDirect = null,
            Action onQuality = null, Action onEye = null)
        {
            _onSelectRefreshRate = onSelectRefreshRate;
            _onSelectVideoMode = onSelectVideoMode;
            _onToggleCylinder = onToggleCylinder;
            _onToggleLiveDirect = onToggleLiveDirect;
            _onResetDefaults = onResetDefaults;
            _onBackToAdvanced = onBackToAdvanced;
            _onClose = onClose;

            if (_bound) return;
            _bound = true;

            foreach (var label in GetComponentsInChildren<Text>(true))
            {
                SpatialFontUtility.ApplyChineseFont(label);
            }

            if (btnQuality != null) btnQuality.Clicked += onQuality;
            if (btnEye != null) btnEye.Clicked += onEye;
            if (btnRate80 != null) btnRate80.Clicked += () => _onSelectRefreshRate?.Invoke(RefreshRatePreference.Hz80);
            if (btnRateAuto != null) btnRateAuto.Clicked += () => _onSelectRefreshRate?.Invoke(RefreshRatePreference.Auto);
            if (btnRate72 != null) btnRate72.Clicked += () => _onSelectRefreshRate?.Invoke(RefreshRatePreference.Hz72);
            if (btnRate90 != null) btnRate90.Clicked += () => _onSelectRefreshRate?.Invoke(RefreshRatePreference.Hz90);
            if (btnRate120 != null) btnRate120.Clicked += () => _onSelectRefreshRate?.Invoke(RefreshRatePreference.Hz120);
            if (btnVideoCompatible != null) btnVideoCompatible.Clicked += () => _onSelectVideoMode?.Invoke(VideoDisplayMode.Compatible);
            if (btnVideoComposition != null) btnVideoComposition.Clicked += () => _onSelectVideoMode?.Invoke(VideoDisplayMode.CompositionLayerExperimental);
            if (btnCylinderExperimental != null) btnCylinderExperimental.Clicked += () => _onToggleCylinder?.Invoke();
            if (btnLiveDirectSurface != null) btnLiveDirectSurface.Clicked += () => _onToggleLiveDirect?.Invoke();
            if (btnReset != null) btnReset.Clicked += () => _onResetDefaults?.Invoke();
            if (btnBack != null) btnBack.Clicked += () => _onBackToAdvanced?.Invoke();
            if (btnClose != null) btnClose.Clicked += () => _onClose?.Invoke();
        }

        public void Refresh(
            RefreshRateSnapshot refreshSnap,
            RefreshRateOptionState[] rateOptions,
            VideoCompositionSnapshot videoSnap)
        {
            RefreshRatePreference activePref = refreshSnap != null ? refreshSnap.Preference : RefreshRatePreference.Auto;
            string refreshSummary = refreshSnap != null
                ? DisplayRefreshRateStatusFormatter.FormatDisplaySummary(refreshSnap)
                : "刷新率  自动 · 当前 未知";
            SetText(refreshSummaryLabel, refreshSummary);

            ApplyRateButton(btnRateAuto, RefreshRatePreference.Auto, activePref, FindOption(rateOptions, RefreshRatePreference.Auto), alwaysInteractable: true);
            ApplyRateButton(btnRate72, RefreshRatePreference.Hz72, activePref, FindOption(rateOptions, RefreshRatePreference.Hz72), alwaysInteractable: false);
            ApplyRateButton(btnRate80, RefreshRatePreference.Hz80, activePref, FindOption(rateOptions, RefreshRatePreference.Hz80), alwaysInteractable: false);
            ApplyRateButton(btnRate90, RefreshRatePreference.Hz90, activePref, FindOption(rateOptions, RefreshRatePreference.Hz90), alwaysInteractable: false);
            ApplyRateButton(btnRate120, RefreshRatePreference.Hz120, activePref, FindOption(rateOptions, RefreshRatePreference.Hz120), alwaysInteractable: false);

            VideoDisplayMode requestedMode = videoSnap != null ? videoSnap.RequestedMode : VideoDisplayMode.Compatible;
            bool deferredByMenu = videoSnap != null
                && requestedMode == VideoDisplayMode.CompositionLayerExperimental
                && !videoSnap.IsLayerActive
                && string.Equals(videoSnap.FallbackReason, VideoCompositionFallbackReasons.ModalOverlayConflict, StringComparison.Ordinal);
            string videoSummary = deferredByMenu
                ? "视频显示  合成层（实验） · 关闭菜单后生效"
                : VideoCompositionDisplayFormatter.FormatDisplaySummary(videoSnap);
            SetText(videoSummaryLabel, videoSummary);

            if (btnVideoCompatible != null)
            {
                btnVideoCompatible.Interactable = true;
                btnVideoCompatible.IsActive = requestedMode == VideoDisplayMode.Compatible;
                btnVideoCompatible.SetLabel("兼容");
            }
            if (btnVideoComposition != null)
            {
                // Keep selectable at runtime so users can inspect fallback status and switch back to Compatible at any time.
                btnVideoComposition.Interactable = true;
                btnVideoComposition.IsActive = requestedMode == VideoDisplayMode.CompositionLayerExperimental;
                btnVideoComposition.SetLabel("合成层（实验）");
            }

            bool cylinderEnabled = videoSnap != null && videoSnap.CylinderExperimentalEnabled;
            if (btnCylinderExperimental != null)
            {
                btnCylinderExperimental.Interactable = true;
                btnCylinderExperimental.IsActive = cylinderEnabled;
                btnCylinderExperimental.SetLabel(cylinderEnabled ? "曲面合成层：开（实验）" : "曲面合成层：关");
            }

            bool liveDirectEnabled = videoSnap != null && videoSnap.LiveDirectSurfaceEnabled;
            if (btnLiveDirectSurface != null)
            {
                btnLiveDirectSurface.Interactable = true;
                btnLiveDirectSurface.IsActive = liveDirectEnabled;
                btnLiveDirectSurface.SetLabel(liveDirectEnabled ? "直播直出：开（实验）" : "直播直出：关");
            }

            SetText(statusNoticeLabel, BuildStatusNotice(refreshSnap, videoSnap));
        }

        private static RefreshRateOptionState? FindOption(RefreshRateOptionState[] options, RefreshRatePreference pref)
        {
            if (options == null) return null;
            for (int i = 0; i < options.Length; i++)
            {
                if (options[i].Option == pref) return options[i];
            }
            return null;
        }

        private static void ApplyRateButton(
            SpatialGlassButton button,
            RefreshRatePreference option,
            RefreshRatePreference activePref,
            RefreshRateOptionState? state,
            bool alwaysInteractable)
        {
            if (button == null) return;
            bool supported = alwaysInteractable || (state.HasValue && state.Value.IsSupported);
            bool experimental = state.HasValue && state.Value.IsExperimental;
            button.Interactable = supported;
            button.IsActive = activePref == option;
            button.SetLabel(FormatRateButtonLabel(option, experimental));
        }

        private static string FormatRateButtonLabel(RefreshRatePreference option, bool experimental)
        {
            switch (option)
            {
                case RefreshRatePreference.Hz72:
                    return "72 Hz";
                case RefreshRatePreference.Hz80:
                    return "80 Hz";
                case RefreshRatePreference.Hz90:
                    return experimental ? "90 Hz(实验)" : "90 Hz";
                case RefreshRatePreference.Hz120:
                    return experimental ? "120 Hz(实验)" : "120 Hz";
                default:
                    return "自动";
            }
        }

        private static string BuildStatusNotice(RefreshRateSnapshot refreshSnap, VideoCompositionSnapshot videoSnap)
        {
            string rateMsg = refreshSnap != null ? refreshSnap.StatusMessage : "";
            string videoMsg = "";
            if (videoSnap != null && videoSnap.RequestedMode == VideoDisplayMode.CompositionLayerExperimental)
            {
                if (videoSnap.IsLayerActive)
                {
                    if (videoSnap.IsLiveDirectSurfaceActive)
                    {
                        videoMsg = videoSnap.IsCylinderActive
                            ? "曲面直播 AndroidSurface 直出生效"
                            : "直播 AndroidSurface 直出生效";
                    }
                    else if (videoSnap.IsCylinderActive)
                    {
                        videoMsg = videoSnap.UsesPunchThrough
                            ? "曲面合成层生效（虚拟场景遮罩）"
                            : "曲面合成层生效（位于控件下方）";
                    }
                    else
                    {
                        videoMsg = videoSnap.UsesPunchThrough
                            ? "合成层生效（虚拟场景遮罩）"
                            : "合成层生效（位于控件下方）";
                    }
                }
                else if (string.Equals(videoSnap.FallbackReason, VideoCompositionFallbackReasons.ModalOverlayConflict, StringComparison.Ordinal))
                {
                    videoMsg = "已选合成层（关闭菜单后生效）";
                }
                else if (!string.IsNullOrEmpty(videoSnap.FallbackDisplayReason))
                {
                    videoMsg = "已回退兼容：" + videoSnap.FallbackDisplayReason;
                }
                else if (!string.IsNullOrEmpty(videoSnap.FallbackReason))
                {
                    videoMsg = "已回退兼容：" + videoSnap.FallbackReason;
                }
            }
            else if (videoSnap != null && (videoSnap.CylinderExperimentalEnabled || videoSnap.LiveDirectSurfaceEnabled))
            {
                videoMsg = "请先切换视频显示为“合成层（实验）”以启用实验项";
            }

            if (!string.IsNullOrEmpty(rateMsg) && !string.IsNullOrEmpty(videoMsg))
            {
                return rateMsg + " · " + videoMsg;
            }
            if (!string.IsNullOrEmpty(videoMsg)) return videoMsg;
            if (!string.IsNullOrEmpty(rateMsg)) return rateMsg;
            return "实验功能默认关闭 · 冲突或异常时自动回退兼容渲染";
        }

        private static void SetText(Text target, string value)
        {
            if (target == null) return;
            if (string.Equals(target.text, value, StringComparison.Ordinal)) return;
            target.text = value;
            target.GetComponent<SpatialCrispText>()?.Sync(force: false);
        }
    }
}
