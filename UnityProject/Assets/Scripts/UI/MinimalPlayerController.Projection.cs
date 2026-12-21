using PhotonVR.Core;
using PhotonVR.Rendering;
using UnityEngine;

namespace PhotonVR.UI
{
    public sealed partial class MinimalPlayerController
    {
        [SerializeField] private SpatialPanoramaDomeController panorama;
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
                case 6: item.ResetProjection(); break;
            }
            ApplyProjection(item);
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
            videoCompositionController?.SetProjectionContext(spherical, packed);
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
