using System;
using System.Diagnostics;
using UnityEngine;

namespace PhotonVR.Rendering
{
    /// <summary>
    /// GPU-only intermediate RenderTexture bake pass for OpenXR Quad Composition Layer.
    /// - Reuses SpatialVideoScreen.shader visual logic (rotation, flipY, 5-tap CAS sharpness,
    ///   brightness, rounded corners, Photon feathering) with premultiplied alpha (MR) or
    ///   unfeathered opaque RGB (Virtual Env punch-through).
    /// - Zero CPU readback, zero resolution downscaling, Linear/sRGB-exact RenderTexture format,
    ///   and a full mip chain only with a provider that writes every swapchain mip.
    /// - Invoked ONLY when a new video frame arrives or visual parameters change.
    /// </summary>
    public sealed class VideoIntermediateBlitPass : IVideoIntermediateBlitPass
    {
        public const string ShaderName = "PhotonVR/SpatialVideoCompositionBlit";
        // Stock 1.18 writes only mip zero via Graphics.Blit. Never expose uninitialized levels.
        public static readonly bool SupportsMipSubmission = typeof(UnityEngine.XR.OpenXR.OpenXRSettings).Assembly
            .GetType("UnityEngine.XR.OpenXR.CompositionLayers.PhotonVideoSwapchain") != null;

        private static readonly int PropAspectRatio = Shader.PropertyToID("_AspectRatio");
        private static readonly int PropCornerRadius = Shader.PropertyToID("_CornerRadius");
        private static readonly int PropEdgeSoftness = Shader.PropertyToID("_EdgeSoftness");
        private static readonly int PropFeatherWidth = Shader.PropertyToID("_FeatherWidth");
        private static readonly int PropRotationDeg = Shader.PropertyToID("_RotationDeg");
        private static readonly int PropFlipY = Shader.PropertyToID("_FlipY");
        private static readonly int PropBrightness = Shader.PropertyToID("_Brightness");
        private static readonly int PropFadeAlpha = Shader.PropertyToID("_FadeAlpha");
        private static readonly int PropSharpness = Shader.PropertyToID("_Sharpness");
        private static readonly int PropBakeAlphaMask = Shader.PropertyToID("_BakeAlphaMask");

        private Shader _shader;
        private Material _material;
        private RenderTexture _outputRt;
        private bool _disposed;

        public RenderTexture OutputTexture => _outputRt;
        public int OutputWidth => _outputRt != null ? _outputRt.width : 0;
        public int OutputHeight => _outputRt != null ? _outputRt.height : 0;
        public long TotalBlitCount { get; private set; }
        public float LastBlitMs { get; private set; }

        public VideoIntermediateBlitPass(Shader shaderOverride = null)
        {
            _shader = shaderOverride;
        }

        public void SetShaderOverride(Shader shaderOverride)
        {
            if (shaderOverride != null && _shader != shaderOverride)
            {
                _shader = shaderOverride;
                DestroyMaterial();
            }
        }

        public bool TryBlit(Texture source, in VideoVisualParams visualParams, out string failureReason)
        {
            failureReason = "";
            if (_disposed)
            {
                failureReason = "disposed";
                return false;
            }
            if (source == null || source.width <= 0 || source.height <= 0)
            {
                failureReason = "invalid_source_texture";
                return false;
            }

            if (!EnsureMaterial(out failureReason))
            {
                return false;
            }

            ComputeOrientedDimensions(source.width, source.height, visualParams.RotationDeg, out int dstW, out int dstH);
            if (!EnsureOutputTexture(dstW, dstH, visualParams.UseMipChain && SupportsMipSubmission, out failureReason))
            {
                return false;
            }

            long t0 = Stopwatch.GetTimestamp();
            try
            {
                _material.SetFloat(PropAspectRatio, Mathf.Max(visualParams.AspectRatio, 0.1f));
                _material.SetFloat(PropCornerRadius, visualParams.CornerRadius);
                _material.SetFloat(PropEdgeSoftness, visualParams.EdgeSoftness);
                _material.SetFloat(PropFeatherWidth, visualParams.FeatherWidth);
                _material.SetFloat(PropRotationDeg, visualParams.RotationDeg);
                _material.SetFloat(PropFlipY, visualParams.FlipY);
                _material.SetFloat(PropBrightness, visualParams.Brightness);
                _material.SetFloat(PropFadeAlpha, visualParams.FadeAlpha);
                _material.SetFloat(PropSharpness, visualParams.Sharpness);
                _material.SetFloat(PropBakeAlphaMask, visualParams.BakeAlphaMask ? 1.0f : 0.0f);

                Graphics.Blit(source, _outputRt, _material, 0);
                MarkWritten();
            }
            catch (Exception ex)
            {
                failureReason = "graphics_blit_exception:" + ex.GetType().Name;
                return false;
            }

            long elapsedTicks = Stopwatch.GetTimestamp() - t0;
            LastBlitMs = (float)(elapsedTicks * 1000.0 / Stopwatch.Frequency);
            TotalBlitCount++;
            return true;
        }

        public void ClearOutput()
        {
            if (_outputRt == null || !_outputRt.IsCreated()) return;
            RenderTexture prev = RenderTexture.active;
            RenderTexture.active = _outputRt;
            GL.Clear(false, true, Color.clear);
            RenderTexture.active = prev;
            MarkWritten();
        }

        private void MarkWritten()
        {
            if (_outputRt.useMipMap) _outputRt.GenerateMips();
            _outputRt.IncrementUpdateCount();
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            ReleaseOutputTexture();
            DestroyMaterial();
        }

        public static void ComputeOrientedDimensions(int srcWidth, int srcHeight, float rotationDeg, out int outWidth, out int outHeight)
        {
            int w = Mathf.Max(16, srcWidth);
            int h = Mathf.Max(16, srcHeight);
            float r = ((rotationDeg % 360f) + 360f) % 360f;
            bool swap = (r > 45f && r <= 135f) || (r > 225f && r <= 315f);
            outWidth = swap ? h : w;
            outHeight = swap ? w : h;
        }

        private bool EnsureMaterial(out string failureReason)
        {
            failureReason = "";
            if (_material != null) return true;

            if (_shader == null)
            {
                _shader = Shader.Find(ShaderName);
            }
            if (_shader == null)
            {
                failureReason = "missing_blit_shader";
                return false;
            }

            _material = new Material(_shader)
            {
                name = "VideoCompositionBlit_RuntimeMat",
                hideFlags = HideFlags.HideAndDontSave
            };
            return true;
        }

        private bool EnsureOutputTexture(int width, int height, bool mipChain, out string failureReason)
        {
            failureReason = "";
            if (_outputRt != null && _outputRt.width == width && _outputRt.height == height && _outputRt.useMipMap == mipChain)
            {
                if (!_outputRt.IsCreated()) _outputRt.Create();
                return _outputRt.IsCreated();
            }

            ReleaseOutputTexture();

            // RenderTextureReadWrite.Default matches project color space (sRGB in Linear space),
            // preserving exact gamma when OpenXRLayerUtility blits into sRGB swapchains.
            _outputRt = new RenderTexture(width, height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Default)
            {
                name = "VideoCompositionBaked_RT_" + width + "x" + height,
                wrapMode = TextureWrapMode.Clamp,
                filterMode = mipChain ? FilterMode.Trilinear : FilterMode.Bilinear,
                useMipMap = mipChain,
                autoGenerateMips = false,
                anisoLevel = 1
            };
            if (!_outputRt.Create())
            {
                ReleaseOutputTexture();
                failureReason = "intermediate_rt_create_failed";
                return false;
            }

            ClearOutput();
            return true;
        }

        private void ReleaseOutputTexture()
        {
            if (_outputRt != null)
            {
                _outputRt.Release();
                if (Application.isPlaying) UnityEngine.Object.Destroy(_outputRt);
                else UnityEngine.Object.DestroyImmediate(_outputRt);
                _outputRt = null;
            }
        }

        private void DestroyMaterial()
        {
            if (_material != null)
            {
                if (Application.isPlaying) UnityEngine.Object.Destroy(_material);
                else UnityEngine.Object.DestroyImmediate(_material);
                _material = null;
            }
        }
    }
}
