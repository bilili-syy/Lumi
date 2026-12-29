using PhotonVR.Core;
using PhotonVR.Rendering;
using UnityEngine;

namespace PhotonVR.UI
{
    public sealed partial class MinimalPlayerController
    {
        [SerializeField] private SpatialPanoramaDomeController panorama;
        private const string FormatOverridesKey = "photonvr.format.overrides.v1";
        private readonly FormatOverrideStore _formatOverrides = new FormatOverrideStore();
        private readonly System.Collections.Generic.HashSet<string> _formatHints = new System.Collections.Generic.HashSet<string>();

        private void RestoreFormat(MediaItem item)
        {
            if (item == null || item.IsLive) return;
            if (_formatOverrides.TryGet(item.Id, out var format))
            {
                item.ApplyFormatOverride(format);
                item.ChannelFormatHinted = false;
            }
            else if (item.FormatSource == FormatSource.Manual)
            {
                // A cached queue can still hold the old override after a reset on another copy.
                item.ResetProjection();
                MediaFormatClassifier.UpgradeWithGeometry(item);
            }
        }

        private bool _rearMr;
        private bool InPanorama => panorama != null && panorama.Active;
        public void WirePanorama(SpatialPanoramaDomeController dome) => panorama = dome;

        private void RefreshProjectionPanel()
        {
            if (displaySettingsPanel != null && environmentController != null)
                displaySettingsPanel.RefreshProjection(_session?.CommittedItem, environmentController.PanoramaRearMr,
                    environmentController.CurrentScene == SpatialSceneId.PassthroughMR);
        }

        private void ChangeProjection(int action)
        {
            var item = _session?.CommittedItem;
            if (action == 0 || item == null) { RefreshProjectionPanel(); return; }
            if (_session.PendingItem != null && _session.PendingItem != item) { ShowToast("请等待视频切换完成"); return; }
            switch (action)
            {
                case 1: item.Projection = (VideoProjectionMode)(((int)item.Projection + 1) % 5); break;
                case 2:
                    item.Stereo = (VideoStereoLayout)(((int)item.Stereo + 1) % 4);
                    if (item.Stereo == VideoStereoLayout.Auto) item.SwapEyes = item.DetectedFormat.SwapEyes;
                    break;
                case 3: item.SwapEyes = !item.SwapEyes; break;
                case 4: RecenterScreen(); return;
                case 5: ToggleRearMr(); return;
                case 6:
                    _formatOverrides.Remove(item.Id);
                    item.ResetProjection();
                    MediaFormatClassifier.UpgradeWithGeometry(item);
                    break;
                case 7:
                    item.Projection = VideoProjectionMode.Flat2D;
                    item.Stereo = VideoStereoLayout.Mono;
                    item.SwapEyes = false;
                    item.ChannelFormatHinted = false;
                    break;
                default: return;
            }
            if (action != 6 && !item.IsLive)
            {
                _formatOverrides.Set(item.Id, item.Projection, item.Stereo, item.SwapEyes);
                RestoreFormat(item);
            }
            PlayerPrefs.SetString(FormatOverridesKey, _formatOverrides.ToJson());
            PlayerPrefs.Save();
            ApplyProjection(item);
            if (action == 7) ShowToast("已切回 2D 平面并记住设置");
        }

        private void ToggleRearMr()
        {
            if (_session?.CommittedItem?.ResolvedProjection != VideoProjectionMode.Equirect180 ||
                environmentController.CurrentScene != SpatialSceneId.PassthroughMR) return;
            _rearMr = !_rearMr;
            environmentController.SetPanorama(VideoProjectionMode.Equirect180, _rearMr);
            _rearMr = environmentController.PanoramaRearMr;
            RefreshProjectionPanel();
        }

        private void ApplyProjection(MediaItem item)
        {
            if (item == null || screenController == null) return;
            var mode = item.IsPanorama && panorama == null ? VideoProjectionMode.Flat2D : item.ResolvedProjection;
            bool spherical = item.IsPanorama && panorama != null;
            bool packed = item.ResolvedStereo == VideoStereoLayout.SideBySide || item.ResolvedStereo == VideoStereoLayout.TopBottom;
            if (spherical && _manualImmersiveActive) ToggleManualImmersiveMode();
            if (InPanorama != spherical) rayInteractor?.ForceCancelActiveInteraction();
            videoCompositionController?.SetProjectionContext(spherical, packed || ShouldForceVideoEffectsMesh());
            videoBackend?.SetPackedStereo(packed);
            ambientSampler?.SetPanorama(spherical);
            environmentController?.SetPanorama(mode, _rearMr);
            if (panorama != null) panorama.Present(mode, item.ResolvedStereo, item.SwapEyes, videoBackend?.OutputTexture);
            screenController.SetProjection(spherical, item.ResolvedStereo, item.SwapEyes);
            screenController.SetProjectionCurve(item.Projection == VideoProjectionMode.Auto ? (bool?)null : mode == VideoProjectionMode.Curved2D);
            RefreshProjectionPanel();
        }
    }
}
