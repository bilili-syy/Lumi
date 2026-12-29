using PhotonVR.Core;
using PhotonVR.Rendering.Depth3D;
using UnityEngine;

namespace PhotonVR.UI
{
    public sealed partial class MinimalPlayerController
    {
        [Header("2D-to-3D Depth")]
        [SerializeField] private VideoDepth3DController depth3DController;
        [SerializeField] private SpatialGlassButton btnDepth2D3D;
        [SerializeField] private SpatialGlassButton btnDepth3DStrength;
        [SerializeField] private SpatialGlassButton btnDepth3DConvergence;

        private bool _depth3DBound;

        public VideoDepth3DController Depth3DController => depth3DController;
        public bool IsDepth3DEnabled => depth3DController != null && depth3DController.IsUserEnabled;
        public bool IsDepth3DActive => depth3DController != null && depth3DController.IsEffectivelyActive;

        public void WireDepth3D(VideoDepth3DController ctrl, SpatialGlassButton toggleButton)
        {
            WireDepth3D(ctrl, toggleButton, null);
        }

        public void WireDepth3D(VideoDepth3DController ctrl, SpatialGlassButton toggleButton,
            SpatialGlassButton strengthButton)
        {
            WireDepth3D(ctrl, toggleButton, strengthButton, null);
        }

        public void WireDepth3D(VideoDepth3DController ctrl, SpatialGlassButton toggleButton,
            SpatialGlassButton strengthButton, SpatialGlassButton convergenceButton)
        {
            btnDepth3DConvergence = convergenceButton;
            depth3DController = ctrl;
            btnDepth2D3D = toggleButton;
            btnDepth3DStrength = strengthButton;
        }

        private void InitializeDepth3D()
        {
            if (depth3DController == null && screenController != null)
            {
                depth3DController = screenController.GetComponent<VideoDepth3DController>();
                if (depth3DController == null)
                {
                    depth3DController = screenController.gameObject.AddComponent<VideoDepth3DController>();
                }
            }

            if (depth3DController != null)
            {
                depth3DController.Configure(screenController, videoBackend);
                depth3DController.Initialize();
                depth3DController.EffectiveActiveChanged -= OnDepth3DEffectiveActiveChanged;
                depth3DController.EffectiveActiveChanged += OnDepth3DEffectiveActiveChanged;
                depth3DController.YieldCompositionLayerChanged -= OnDepth3DYieldCompositionLayerChanged;
                depth3DController.YieldCompositionLayerChanged += OnDepth3DYieldCompositionLayerChanged;
            }

            if (btnDepth2D3D != null && !_depth3DBound)
            {
                _depth3DBound = true;
                btnDepth2D3D.Clicked += ToggleDepth3DEnabled;
                if (btnDepth3DStrength != null) btnDepth3DStrength.Clicked += CycleDepth3DStrength;
                if (btnDepth3DConvergence != null) btnDepth3DConvergence.Clicked += CycleDepth3DConvergence;
            }

            RefreshDepth3DButton();
            SyncDepth3DCompositionFallback();
        }

        private void TickDepth3D()
        {
            if (depth3DController == null) return;

            MediaItem item = _session != null ? (_session.CommittedItem ?? _session.PendingItem) : null;
            bool isPanorama = InPanorama || (item != null && item.IsPanorama);
            bool isPackedStereo = item != null &&
                (item.ResolvedStereo == VideoStereoLayout.SideBySide || item.ResolvedStereo == VideoStereoLayout.TopBottom);
            bool isMono2D = !isPanorama && !isPackedStereo;
            bool isLive = IsPlayingLive || (item != null && item.IsLive);
            long reqSeq = videoBackend != null ? videoBackend.LastAttemptRequestId : -1;

            depth3DController.NotifyVideoContext(reqSeq, isMono2D, isPanorama, isLive);
            depth3DController.Tick(Time.unscaledDeltaTime);
        }

        public void SetDepth3DEnabled(bool enabled, bool showToast = false)
        {
            if (depth3DController == null) return;
            depth3DController.SetUserEnabled(enabled);
            RefreshDepth3DButton();
            SyncDepth3DCompositionFallback();

            if (showToast)
            {
                if (enabled)
                {
                    if (depth3DController.IsUnhealthy)
                    {
                        ShowToast("2D转3D 初始化失败：" + depth3DController.LastError);
                    }
                    else
                    {
                        string backend = depth3DController.BackendName;
                        float ms = depth3DController.LastInferMs;
                        string detail = depth3DController.IsProviderReady
                            ? (ms > 0.01f ? $"{backend} {ms:F1}ms" : backend)
                            : "初始化中";
                        ShowToast("已开启 2D转3D（" + detail + "）");
                    }
                }
                else
                {
                    ShowToast("已关闭 2D转3D");
                }
            }
        }

        private void ToggleDepth3DEnabled()
        {
            WakeHud("depth3d_toggle");
            SetDepth3DEnabled(!IsDepth3DEnabled, showToast: true);
        }

        private void CycleDepth3DStrength()
        {
            if (!IsDepth3DEnabled) return;
            WakeHud("depth3d_strength");
            depth3DController.SetStrength(Depth3DSettingsStore.NextStrengthPreset(depth3DController.Strength));
            RefreshDepth3DButton();
            ShowToast("3D强度：" + Depth3DSettingsStore.FormatStrengthLabel(depth3DController.Strength));
        }

        private void CycleDepth3DConvergence()
        {
            if (!IsDepth3DEnabled) return;
            WakeHud("depth3d_convergence");
            depth3DController.SetConvergence(Depth3DSettingsStore.NextConvergencePreset(depth3DController.Convergence));
            RefreshDepth3DButton();
            ShowToast("3D位置：" + Depth3DSettingsStore.FormatConvergenceLabel(depth3DController.Convergence));
        }

#if UNITY_EDITOR || DEVELOPMENT_BUILD
        public Depth3DDebugView CycleDepth3DDebugView(bool showToast = false)
        {
            if (depth3DController == null) return Depth3DDebugView.Stereo;
            Depth3DDebugView next = depth3DController.CycleDebugView();
            RefreshDepth3DButton();
            if (showToast)
            {
                string label = next == Depth3DDebugView.DepthMap
                    ? "深度热力图"
                    : (next == Depth3DDebugView.SideBySidePreview ? "左右眼预览" : "VR双目立体");
                ShowToast("2D转3D 视图：" + label);
            }
            return next;
        }

        private bool PollDepth3DKeyboardInput()
        {
            // Uses F11 / Shift+F11 to avoid colliding with F6/F7/F8 (hand gesture sim),
            // F9 (visual diagnostic panel), and F10 (RunUpdatePrototype).
            if (!Input.GetKeyDown(KeyCode.F11))
            {
                return false;
            }
            bool shift = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
            if (shift)
            {
                WakeHud("depth3d_debug_view");
                CycleDepth3DDebugView(showToast: true);
            }
            else
            {
                ToggleDepth3DEnabled();
            }
            return true;
        }

#endif
        private void RefreshDepth3DButton()
        {
            if (btnDepth2D3D == null) return;
            bool enabled = IsDepth3DEnabled;
            btnDepth2D3D.IsActive = enabled && (depth3DController == null || !depth3DController.IsUnhealthy);
            btnDepth2D3D.SetLabel(enabled ? "2D转3D：开" : "2D转3D：关");

            bool rowsChanged = btnDepth3DStrength != null && btnDepth3DStrength.gameObject.activeSelf != enabled;
            if (btnDepth3DStrength != null)
            {
                btnDepth3DStrength.gameObject.SetActive(enabled);
                if (enabled) btnDepth3DStrength.SetLabel("3D强度：" + Depth3DSettingsStore.FormatStrengthLabel(depth3DController.Strength));
            }
            if (btnDepth3DConvergence != null)
            {
                rowsChanged |= btnDepth3DConvergence.gameObject.activeSelf != enabled;
                btnDepth3DConvergence.gameObject.SetActive(enabled);
                if (enabled) btnDepth3DConvergence.SetLabel("3D位置：" + Depth3DSettingsStore.FormatConvergenceLabel(depth3DController.Convergence));
            }
            // Recompute both row positions and the anchored panel drop while the menu stays open.
            if (rowsChanged && advancedMenuRoot != null && _openTools == advancedMenuRoot)
                ShowTools(advancedMenuRoot);
        }

        private void OnDepth3DEffectiveActiveChanged(bool active)
        {
            SyncDepth3DCompositionFallback();
            RefreshDepth3DButton();
        }

        private void OnDepth3DYieldCompositionLayerChanged(bool yieldLayer)
        {
            SyncDepth3DCompositionFallback();
            RefreshDepth3DButton();
        }

        private bool ShouldForceVideoEffectsMesh()
        {
            return (depth3DController != null && depth3DController.ShouldYieldCompositionLayer) ||
                   (PortraitMattingFeatureEnabled && mattingController != null && mattingController.ShouldYieldCompositionLayer);
        }

        private void SyncDepth3DCompositionFallback()
        {
            if (videoCompositionController == null) return;
            MediaItem item = _session != null ? _session.CommittedItem : null;
            bool packed = item != null &&
                (item.ResolvedStereo == VideoStereoLayout.SideBySide || item.ResolvedStereo == VideoStereoLayout.TopBottom);
            videoCompositionController.SetProjectionContext(InPanorama, packed || ShouldForceVideoEffectsMesh());
        }

        private void DisposeDepth3D()
        {
            if (depth3DController != null)
            {
                depth3DController.EffectiveActiveChanged -= OnDepth3DEffectiveActiveChanged;
                depth3DController.YieldCompositionLayerChanged -= OnDepth3DYieldCompositionLayerChanged;
            }
            if (_depth3DBound)
            {
                if (btnDepth2D3D != null) btnDepth2D3D.Clicked -= ToggleDepth3DEnabled;
                if (btnDepth3DStrength != null) btnDepth3DStrength.Clicked -= CycleDepth3DStrength;
                if (btnDepth3DConvergence != null) btnDepth3DConvergence.Clicked -= CycleDepth3DConvergence;
                _depth3DBound = false;
            }
        }
    }
}
