using System;
using UnityEngine;

namespace PhotonVR.Rendering
{
    /// <summary>
    /// Concrete IVideoSurfacePresenter driving ONLY SpatialScreenController's mesh Renderer
    /// (compatible video shader vs hidden for MR underlay vs punch-through mask for Virtual Env underlay),
    /// while strictly preserving BoxCollider, raycasts, swipe gestures, and HUD anchors.
    /// </summary>
    public sealed class SpatialScreenSurfacePresenter : IVideoSurfacePresenter, IDisposable
    {
        public const string PunchThroughShaderName = "PhotonVR/SpatialVideoPunchThrough";

        private static readonly int PropAspectRatio = Shader.PropertyToID("_AspectRatio");
        private static readonly int PropCornerRadius = Shader.PropertyToID("_CornerRadius");
        private static readonly int PropEdgeSoftness = Shader.PropertyToID("_EdgeSoftness");
        private static readonly int PropFeatherWidth = Shader.PropertyToID("_FeatherWidth");
        private static readonly int PropFadeAlpha = Shader.PropertyToID("_FadeAlpha");

        private SpatialScreenController _screen;
        private Shader _punchShader;
        private Material _punchMaterial;
        private bool _disposed;

        public SpatialScreenSurfacePresenter(SpatialScreenController screen, Shader punchThroughShaderOverride = null)
        {
            _screen = screen;
            _punchShader = punchThroughShaderOverride;
        }

        public void SetScreenController(SpatialScreenController screen)
        {
            _screen = screen;
        }

        public void SetPunchThroughShaderOverride(Shader shaderOverride)
        {
            if (shaderOverride != null && _punchShader != shaderOverride)
            {
                _punchShader = shaderOverride;
                DestroyPunchMaterial();
            }
        }

        public void SetCompatibleMesh()
        {
            if (_screen != null)
            {
                _screen.RestoreDefaultScreenSurfacePresentation();
            }
        }

        public void SetHiddenForUnderlay()
        {
            if (_screen != null)
            {
                _screen.SetScreenSurfacePresentation(rendererEnabled: false, overrideMaterial: null);
            }
        }

        public bool TrySetPunchThroughMask(in VideoVisualParams visualParams, out string failureReason)
        {
            failureReason = "";
            if (_disposed)
            {
                failureReason = "disposed";
                return false;
            }
            if (_screen == null)
            {
                failureReason = "missing_screen_controller";
                return false;
            }
            if (!EnsurePunchMaterial(out failureReason))
            {
                return false;
            }

            _punchMaterial.SetFloat(PropAspectRatio, Mathf.Max(visualParams.AspectRatio, 0.1f));
            _punchMaterial.SetFloat(PropCornerRadius, visualParams.CornerRadius);
            _punchMaterial.SetFloat(PropEdgeSoftness, visualParams.EdgeSoftness);
            _punchMaterial.SetFloat(PropFeatherWidth, visualParams.FeatherWidth);
            _punchMaterial.SetFloat(PropFadeAlpha, visualParams.FadeAlpha);

            _screen.SetScreenSurfacePresentation(rendererEnabled: true, overrideMaterial: _punchMaterial);
            return true;
        }

        public void RestoreOriginal()
        {
            if (_screen != null)
            {
                _screen.RestoreDefaultScreenSurfacePresentation();
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            RestoreOriginal();
            DestroyPunchMaterial();
        }

        private bool EnsurePunchMaterial(out string failureReason)
        {
            failureReason = "";
            if (_punchMaterial != null) return true;
            if (_punchShader == null)
            {
                _punchShader = Shader.Find(PunchThroughShaderName);
            }
            if (_punchShader == null)
            {
                failureReason = "missing_punch_through_shader";
                return false;
            }
            _punchMaterial = new Material(_punchShader)
            {
                name = "VideoCompositionPunchThrough_RuntimeMat",
                hideFlags = HideFlags.HideAndDontSave
            };
            return true;
        }

        private void DestroyPunchMaterial()
        {
            if (_punchMaterial != null)
            {
                if (Application.isPlaying) UnityEngine.Object.Destroy(_punchMaterial);
                else UnityEngine.Object.DestroyImmediate(_punchMaterial);
                _punchMaterial = null;
            }
        }
    }
}
