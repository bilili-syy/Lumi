using PhotonVR.Core;
using PhotonVR.Rendering.Depth3D;
using UnityEngine;

namespace PhotonVR.UI
{
    public sealed partial class MinimalPlayerController
    {
        public const bool PortraitMattingFeatureEnabled = false;
        private static bool MattingAvailable => PortraitMattingFeatureEnabled;

        [SerializeField] private VideoMattingController mattingController;
        [SerializeField] private SpatialGlassButton btnMatting;
        public bool IsMattingEnabled => PortraitMattingFeatureEnabled && mattingController != null && mattingController.IsUserEnabled;

        public void WireMatting(VideoMattingController controller, SpatialGlassButton button)
        {
            mattingController = controller;
            btnMatting = button;
        }

        private void InitializeMatting()
        {
            if (btnMatting != null) btnMatting.gameObject.SetActive(PortraitMattingFeatureEnabled);
            if (!MattingAvailable)
            {
                // SetUserEnabled would initialize RVM first if an old preference is still on.
                if (screenController != null) screenController.SetPortraitMattingVisuals(null, 0f);
                return;
            }
            if (mattingController == null && screenController != null)
            {
                mattingController = screenController.GetComponent<VideoMattingController>();
                if (mattingController == null) mattingController = screenController.gameObject.AddComponent<VideoMattingController>();
            }
            if (mattingController == null) return;
            mattingController.Configure(screenController, videoBackend);
            mattingController.BindDepthController(depth3DController);
            mattingController.Initialize();
            mattingController.YieldCompositionLayerChanged += OnMattingYieldChanged;
            if (btnMatting != null) btnMatting.Clicked += ToggleMatting;
            RefreshMattingButton();
        }

        private void TickMatting()
        {
            if (!MattingAvailable || !IsMattingEnabled) return;
            MediaItem item = _session?.CommittedItem ?? _session?.PendingItem;
            bool panoramic = InPanorama || (item != null && item.IsPanorama);
            bool packed = item != null && (item.ResolvedStereo == VideoStereoLayout.SideBySide ||
                                            item.ResolvedStereo == VideoStereoLayout.TopBottom);
            mattingController.Tick(!panoramic && !packed, panoramic, Time.unscaledDeltaTime);
        }

        private void ToggleMatting()
        {
            WakeHud("matting_toggle");
            SetMattingEnabled(!IsMattingEnabled, true);
        }

        public void SetMattingEnabled(bool enabled, bool showToast = false)
        {
            if (!MattingAvailable || mattingController == null) return;
            mattingController.SetUserEnabled(enabled);
            RefreshMattingButton();
            SyncDepth3DCompositionFallback();
            if (showToast) ShowToast(enabled ? "已开启 AI 人物透视（背景透明）" : "已关闭 AI 人物透视");
        }

        private void RefreshMattingButton()
        {
            if (btnMatting == null) return;
            btnMatting.IsActive = IsMattingEnabled && !mattingController.IsUnhealthy;
            btnMatting.SetLabel(IsMattingEnabled ? "AI人物透视：开（实验）" : "AI人物透视：关（实验）");
        }

        private void OnMattingYieldChanged(bool yieldLayer)
        {
            SyncDepth3DCompositionFallback();
            RefreshMattingButton();
        }

        private void DisposeMatting()
        {
            if (mattingController != null) mattingController.YieldCompositionLayerChanged -= OnMattingYieldChanged;
            if (btnMatting != null) btnMatting.Clicked -= ToggleMatting;
        }
    }
}
