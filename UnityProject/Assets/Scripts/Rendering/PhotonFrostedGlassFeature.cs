using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace PhotonVR.Rendering
{
    /// <summary>
    /// Round 5 V1 URP 17.3 RenderGraph True Local-Background Frosted Glass Renderer Feature.
    /// - Captures Layer 0 scene (3D Environments + Curved Video + Snapshot + Ambilight) AFTER Transparents,
    ///   strictly excluding Layer 5 (UI) from main URP opaque/transparent passes (zero double-draw, zero text blur).
    /// - Downsamples 1/4 per axis and runs 3 stereo-aware Kawase passes producing:
    ///     _PhotonGlassBlurTex      (toolbars: ~0.45-0.65 deg optical frost)
    ///     _PhotonGlassModalBlurTex (modals:   ~0.75-1.00 deg deep optical frost)
    /// - Skips capture & blur 100% when HUD is hidden and no modal is open (0 ms GPU cost during pure viewing).
    /// - Draws Layer 5 (UI) cleanly in painter's order:
    ///     Toolbar Glass -> Toolbar Crisp Foreground -> Modal Glass -> Modal Crisp Foreground & Pointer.
    /// </summary>
    public sealed class PhotonFrostedGlassFeature : ScriptableRendererFeature
    {
        public const int HudLayerIndex = 5; // Built-in Unity "UI" layer
        public const int HudLayerMask = 1 << HudLayerIndex;

        private static readonly int PropGlassCaptureEnabled = Shader.PropertyToID("_PhotonGlassCaptureEnabled");
        private static readonly int PropBackdropAvailable = Shader.PropertyToID("_PhotonGlassBackdropAvailable");
        private static readonly int PropGlassDebugMode = Shader.PropertyToID("_PhotonGlassDebugMode");
        private static readonly int PropBlurTex = Shader.PropertyToID("_PhotonGlassBlurTex");
        private static readonly int PropModalBlurTex = Shader.PropertyToID("_PhotonGlassModalBlurTex");
        private static readonly int PropBlurOffset = Shader.PropertyToID("_BlurOffset");
        private static readonly int PropBlurTexelSize = Shader.PropertyToID("_PhotonBlurTexelSize");
        private static readonly int PropGlassBlurScale = Shader.PropertyToID("_PhotonGlassBlurScale");
        private static readonly int PropBlitTexture = Shader.PropertyToID("_BlitTexture");
        private static readonly int PropBlitScaleBias = Shader.PropertyToID("_BlitScaleBias");

        [SerializeField] private Shader blurShader;
        private Material _blurMaterial;
        private FrostedGlassRenderPass _pass;

        public override void Create()
        {
            if (blurShader == null)
            {
                blurShader = Shader.Find("Hidden/PhotonVR/GlassBackdropBlur");
            }
            if (_blurMaterial == null && blurShader != null)
            {
                _blurMaterial = CoreUtils.CreateEngineMaterial(blurShader);
            }
            _pass = new FrostedGlassRenderPass(_blurMaterial)
            {
                renderPassEvent = RenderPassEvent.AfterRenderingTransparents
            };
        }

        public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData)
        {
            if (renderingData.cameraData.isPreviewCamera) return;
            if (_blurMaterial == null)
            {
                if (blurShader == null) blurShader = Shader.Find("Hidden/PhotonVR/GlassBackdropBlur");
                if (blurShader != null) _blurMaterial = CoreUtils.CreateEngineMaterial(blurShader);
            }
            if (_pass != null)
            {
                _pass.SetBlurMaterial(_blurMaterial);
                renderer.EnqueuePass(_pass);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (_blurMaterial != null)
            {
                CoreUtils.Destroy(_blurMaterial);
                _blurMaterial = null;
            }
        }

        private sealed class FrostedGlassRenderPass : ScriptableRenderPass
        {
            private static readonly ShaderTagId GlassTag = new ShaderTagId("PhotonFrostedGlass");
            private static readonly ShaderTagId[] ForegroundTags =
            {
                new ShaderTagId("SRPDefaultUnlit"),
                new ShaderTagId("UniversalForward"),
                new ShaderTagId("UniversalForwardOnly")
            };

            private Material _blurMat;
            private readonly MaterialPropertyBlock _mpb = new MaterialPropertyBlock();

            public FrostedGlassRenderPass(Material blurMat)
            {
                _blurMat = blurMat;
                profilingSampler = new ProfilingSampler("PhotonFrostedGlass");
            }

            public void SetBlurMaterial(Material blurMat)
            {
                _blurMat = blurMat;
            }

            private sealed class BlitPassData
            {
                public TextureHandle Source;
                public Material Mat;
                public int PassIndex;
                public float BlurOffset;
                public Vector4 TexelSize;
            }

            private sealed class DrawLayerPassData
            {
                public RendererListHandle RendererList;
                public bool HasBackdrop;
                public TextureHandle ToolbarBlur;
                public TextureHandle ModalBlur;
            }

            public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
            {
                var resourceData = frameData.Get<UniversalResourceData>();
                var cameraData = frameData.Get<UniversalCameraData>();
                var renderingData = frameData.Get<UniversalRenderingData>();
                var lightData = frameData.Get<UniversalLightData>();

                TextureHandle activeColor = resourceData.activeColorTexture;
                TextureHandle activeDepth = resourceData.activeDepthTexture;
                if (!activeColor.IsValid()) return;

                bool captureEnabled = Shader.GetGlobalFloat(PropGlassCaptureEnabled) > 0.5f;
                bool backdropAvailable = Shader.GetGlobalFloat(PropBackdropAvailable) > 0.5f;
                // Truly skip downsample & Kawase blur passes when Z debug toggle switches to TintOnly(1) or LegacyFlat(2)!
                bool debugRequestsBlur = Shader.GetGlobalFloat(PropGlassDebugMode) < 0.5f;
                float blurScale = Shader.GetGlobalFloat(PropGlassBlurScale);
                if (blurScale <= 0.01f) blurScale = 1.0f;

                TextureHandle toolbarBlur = TextureHandle.nullHandle;
                TextureHandle modalBlur = TextureHandle.nullHandle;
                bool hasBlur = false;

                // 1. Capture & 1/4-res Stereo Kawase Blur (SKIPPED 100% when HUD is hidden, MR active, or debug mode != 0!)
                if (captureEnabled && backdropAvailable && debugRequestsBlur && _blurMat != null)
                {
                    TextureDesc srcDesc = renderGraph.GetTextureDesc(activeColor);
                    int qW = Mathf.Max(64, srcDesc.width / 4);
                    int qH = Mathf.Max(64, srcDesc.height / 4);

                    var blurDesc = new TextureDesc(qW, qH)
                    {
                        colorFormat = srcDesc.colorFormat,
                        depthBufferBits = DepthBits.None,
                        msaaSamples = MSAASamples.None,
                        slices = srcDesc.slices,
                        dimension = srcDesc.dimension,
                        useMipMap = false,
                        autoGenerateMips = false,
                        filterMode = FilterMode.Bilinear,
                        wrapMode = TextureWrapMode.Clamp,
                        clearBuffer = false
                    };

                    blurDesc.name = "PhotonGlass_QuarterA";
                    TextureHandle quarterA = renderGraph.CreateTexture(blurDesc);

                    blurDesc.name = "PhotonGlass_QuarterB";
                    TextureHandle quarterB = renderGraph.CreateTexture(blurDesc);

                    blurDesc.name = "PhotonGlass_ToolbarBlur";
                    toolbarBlur = renderGraph.CreateTexture(blurDesc);

                    blurDesc.name = "PhotonGlass_ModalBlur";
                    modalBlur = renderGraph.CreateTexture(blurDesc);

                    Vector4 srcTexel = new Vector4(1f / Mathf.Max(1, srcDesc.width), 1f / Mathf.Max(1, srcDesc.height), srcDesc.width, srcDesc.height);
                    Vector4 qTexel = new Vector4(1f / qW, 1f / qH, qW, qH);

                    AddBlitPass(renderGraph, "PhotonGlass_Downsample", activeColor, quarterA, 0, 1.0f, srcTexel, 0);
                    AddBlitPass(renderGraph, "PhotonGlass_Kawase1", quarterA, quarterB, 1, 1.45f * blurScale, qTexel, 0);
                    AddBlitPass(renderGraph, "PhotonGlass_ToolbarBlur", quarterB, toolbarBlur, 1, 2.75f * blurScale, qTexel, PropBlurTex);
                    AddBlitPass(renderGraph, "PhotonGlass_ModalBlur", toolbarBlur, modalBlur, 1, 4.85f * blurScale, qTexel, PropModalBlurTex);
                    hasBlur = true;
                }

                // 2. Render Layer 5 (UI) in exact painter's order so Text/Icons NEVER blur and Modals cleanly cover Toolbars:
                //    (a) Toolbar Frosted Glass [2500..3139]
                //    (b) Toolbar Crisp Foreground (Icons, Text, SeekBar, GrabBar, Corners) [2500..3139]
                //    (c) Modal Frosted Glass [3140..3300]
                //    (d) Modal Crisp Foreground (Thumbnails, Modal Text, Pointer Ray & Reticle) [3140..3300]
                AddDrawPass(renderGraph, renderingData, cameraData, lightData, activeColor, activeDepth,
                    "PhotonGlass_ToolbarSurfaces", new[] { GlassTag }, new RenderQueueRange(2500, 3139),
                    hasBlur, toolbarBlur, modalBlur);

                AddDrawPass(renderGraph, renderingData, cameraData, lightData, activeColor, activeDepth,
                    "PhotonGlass_ToolbarForeground", ForegroundTags, new RenderQueueRange(2500, 3139),
                    false, TextureHandle.nullHandle, TextureHandle.nullHandle);

                AddDrawPass(renderGraph, renderingData, cameraData, lightData, activeColor, activeDepth,
                    "PhotonGlass_ModalSurfaces", new[] { GlassTag }, new RenderQueueRange(3140, 3300),
                    hasBlur, toolbarBlur, modalBlur);

                AddDrawPass(renderGraph, renderingData, cameraData, lightData, activeColor, activeDepth,
                    "PhotonGlass_ModalForeground", ForegroundTags, new RenderQueueRange(3140, 3300),
                    false, TextureHandle.nullHandle, TextureHandle.nullHandle);
            }

            private void AddBlitPass(
                RenderGraph renderGraph,
                string passName,
                TextureHandle source,
                TextureHandle destination,
                int shaderPass,
                float blurOffset,
                Vector4 texelSize,
                int globalTexturePropId)
            {
                using (var builder = renderGraph.AddRasterRenderPass<BlitPassData>(passName, out var data))
                {
                    data.Source = source;
                    data.Mat = _blurMat;
                    data.PassIndex = shaderPass;
                    data.BlurOffset = blurOffset;
                    data.TexelSize = texelSize;

                    builder.UseTexture(source, AccessFlags.Read);
                    builder.SetRenderAttachment(destination, 0, AccessFlags.Write);
                    if (globalTexturePropId != 0)
                    {
                        builder.SetGlobalTextureAfterPass(destination, globalTexturePropId);
                    }
                    builder.AllowPassCulling(false);

                    builder.SetRenderFunc((BlitPassData d, RasterGraphContext ctx) =>
                    {
                        RTHandle srcRt = d.Source;
                        _mpb.Clear();
                        _mpb.SetTexture(PropBlitTexture, srcRt);
                        _mpb.SetVector(PropBlitScaleBias, new Vector4(1f, 1f, 0f, 0f));
                        _mpb.SetFloat(PropBlurOffset, d.BlurOffset);
                        _mpb.SetVector(PropBlurTexelSize, d.TexelSize);
                        ctx.cmd.DrawProcedural(Matrix4x4.identity, d.Mat, d.PassIndex, MeshTopology.Triangles, 3, 1, _mpb);
                    });
                }
            }

            private void AddDrawPass(
                RenderGraph renderGraph,
                UniversalRenderingData renderingData,
                UniversalCameraData cameraData,
                UniversalLightData lightData,
                TextureHandle activeColor,
                TextureHandle activeDepth,
                string passName,
                ShaderTagId[] shaderTags,
                RenderQueueRange queueRange,
                bool bindBackdrop,
                TextureHandle toolbarBlur,
                TextureHandle modalBlur)
            {
                var filter = new FilteringSettings(queueRange, HudLayerMask);
                var drawSettings = RenderingUtils.CreateDrawingSettings(
                    shaderTags[0], renderingData, cameraData, lightData, SortingCriteria.CommonTransparent);
                for (int i = 1; i < shaderTags.Length; i++)
                {
                    drawSettings.SetShaderPassName(i, shaderTags[i]);
                }

                var rlParams = new RendererListParams(renderingData.cullResults, drawSettings, filter);
                RendererListHandle rlHandle = renderGraph.CreateRendererList(rlParams);

                using (var builder = renderGraph.AddRasterRenderPass<DrawLayerPassData>(passName, out var data))
                {
                    data.RendererList = rlHandle;
                    data.HasBackdrop = bindBackdrop;
                    data.ToolbarBlur = toolbarBlur;
                    data.ModalBlur = modalBlur;

                    builder.UseRendererList(rlHandle);
                    builder.SetRenderAttachment(activeColor, 0, AccessFlags.Write);
                    if (activeDepth.IsValid())
                    {
                        builder.SetRenderAttachmentDepth(activeDepth, AccessFlags.Read);
                    }
                    if (bindBackdrop && toolbarBlur.IsValid())
                    {
                        builder.UseTexture(toolbarBlur, AccessFlags.Read);
                    }
                    if (bindBackdrop && modalBlur.IsValid())
                    {
                        builder.UseTexture(modalBlur, AccessFlags.Read);
                    }

                    builder.SetRenderFunc((DrawLayerPassData d, RasterGraphContext ctx) =>
                    {
                        ctx.cmd.DrawRendererList(d.RendererList);
                    });
                }
            }
        }
    }
}
