using System;
using Unity.XR.CompositionLayers;
using Unity.XR.CompositionLayers.Extensions;
using Unity.XR.CompositionLayers.Layers;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.UI;
using UnityEngine.XR;

namespace PhotonVR.UI
{
    /// <summary>
    /// R14 Single-Variable Visual Clarity Diagnostic Lab & OpenXR Quad Composition Layer Prototype.
    /// - Toggle via More -> 清晰度诊断 or keyboard F9.
    /// - Allows isolating one variable at a time on real Quest 3 hardware:
    ///     1. Backdrop: Frosted (0) / Tint (1) / Solid Dark (2)
    ///     2. Text Renderer: TMP SDF vs Legacy UI.Text
    ///     3. Text Scale: 1.0x / +15% / +25%
    ///     4. Eye Resolution Scale: 1.0x / 1.15x / 1.25x (single entry via XRSettings.eyeTextureResolutionScale)
    ///     5. OpenXR Quad Composition Layer prototype (side-by-side eye-buffer vs native compositor quad)
    /// - Displays live eyeRT, FOV, center PPD, and projected eye pixels per text size.
    /// </summary>
    public sealed class SpatialVisualDiagnosticPanel : MonoBehaviour
    {
        [SerializeField] private Text metricsLabel;
        [SerializeField] private Text legacySampleLabel;
        [SerializeField] private Text sdfSampleLabel;
        [SerializeField] private MeshRenderer eyeBufferChartRenderer;
        [SerializeField] private MeshRenderer compFallbackChartRenderer;
        [SerializeField] private GameObject compositionQuadHost;
        [SerializeField] private SpatialGlassButton btnBackdrop;
        [SerializeField] private SpatialGlassButton btnTextMode;
        [SerializeField] private SpatialGlassButton btnTextScale;
        [SerializeField] private SpatialGlassButton btnEyeScale;
        [SerializeField] private SpatialGlassButton btnCompLayer;
        [SerializeField] private SpatialGlassButton btnReset;
        [SerializeField] private SpatialGlassButton btnClose;

        private MinimalPlayerController _owner;
        private Func<int> _getBackdropMode;
        private Action<int> _setBackdropMode;
        private Action _onClose;
        private Func<string> _getXrDiag;
        private Func<string> _getRefreshDiag;
        private Func<string> _getVideoCompDiag;
        private Func<string> _getLiveDirectDiag;

        private Texture2D _chartTexture;
        private Material _eyeChartMat;
        private Material _compFallbackMat;
        private CompositionLayer _compLayer;
        private TexturesExtension _compTexExt;

        private int _textScaleIndex;
        private int _eyeScaleIndex;
        private bool _compLayerEnabled;
        private float _nextMetricsTime;
        private bool _bound;

        private static readonly float[] TextScaleOptions = { 1.0f, 1.15f, 1.25f };
        private static readonly float[] EyeScaleOptions = { 1.0f, 1.15f, 1.25f };

        public bool CompositionLayerActive => _compLayerEnabled && isActiveAndEnabled;

        public void Configure(
            Text metrics,
            Text legacySample,
            Text sdfSample,
            MeshRenderer eyeChart,
            MeshRenderer compFallbackChart,
            GameObject compHost,
            SpatialGlassButton backdropBtn,
            SpatialGlassButton textModeBtn,
            SpatialGlassButton textScaleBtn,
            SpatialGlassButton eyeScaleBtn,
            SpatialGlassButton compLayerBtn,
            SpatialGlassButton resetBtn,
            SpatialGlassButton closeBtn)
        {
            metricsLabel = metrics;
            legacySampleLabel = legacySample;
            sdfSampleLabel = sdfSample;
            eyeBufferChartRenderer = eyeChart;
            compFallbackChartRenderer = compFallbackChart;
            compositionQuadHost = compHost;
            btnBackdrop = backdropBtn;
            btnTextMode = textModeBtn;
            btnTextScale = textScaleBtn;
            btnEyeScale = eyeScaleBtn;
            btnCompLayer = compLayerBtn;
            btnReset = resetBtn;
            btnClose = closeBtn;
        }

        public void Bind(
            MinimalPlayerController owner,
            Func<int> getBackdropMode,
            Action<int> setBackdropMode,
            Action onClose,
            Func<string> getXrDiag,
            Func<string> getRefreshDiag = null,
            Func<string> getVideoCompDiag = null,
            Func<string> getLiveDirectDiag = null)
        {
            _owner = owner;
            _getBackdropMode = getBackdropMode;
            _setBackdropMode = setBackdropMode;
            _onClose = onClose;
            _getXrDiag = getXrDiag;
            _getRefreshDiag = getRefreshDiag;
            _getVideoCompDiag = getVideoCompDiag;
            _getLiveDirectDiag = getLiveDirectDiag;

            if (_bound) return;
            _bound = true;

            if (btnBackdrop != null) btnBackdrop.Clicked += CycleBackdrop;
            if (btnTextMode != null) btnTextMode.Clicked += ToggleTextMode;
            if (btnTextScale != null) btnTextScale.Clicked += CycleTextScale;
            if (btnEyeScale != null) btnEyeScale.Clicked += CycleEyeScale;
            if (btnCompLayer != null) btnCompLayer.Clicked += ToggleCompositionLayer;
            if (btnReset != null) btnReset.Clicked += ResetDefaults;
            if (btnClose != null) btnClose.Clicked += () => _onClose?.Invoke();
        }

        private void Awake()
        {
            EnsureChartTexture();
            ConfigureSampleRows();
        }

        private void OnEnable()
        {
            EnsureChartTexture();
            ConfigureSampleRows();
            ApplyCompositionLayerState();
            RefreshButtons();
            RefreshMetrics(logToConsole: true);
        }

        private void OnDisable()
        {
            if (_compLayer != null) _compLayer.enabled = false;
            if (compositionQuadHost != null) compositionQuadHost.SetActive(false);
        }

        private void OnDestroy()
        {
            if (_eyeChartMat != null) Destroy(_eyeChartMat);
            if (_compFallbackMat != null) Destroy(_compFallbackMat);
            if (_chartTexture != null) Destroy(_chartTexture);
        }

        private void Update()
        {
            if (Time.unscaledTime >= _nextMetricsTime)
            {
                _nextMetricsTime = Time.unscaledTime + 0.5f;
                RefreshMetrics(logToConsole: false);
            }
        }

        private void ConfigureSampleRows()
        {
            if (legacySampleLabel != null)
            {
                var crisp = legacySampleLabel.GetComponent<SpatialCrispText>();
                if (crisp != null) crisp.ConfigureDiagnostic(legacyOnly: true, outline: false, lockScale: true);
            }
            if (sdfSampleLabel != null)
            {
                var crisp = sdfSampleLabel.GetComponent<SpatialCrispText>();
                if (crisp != null) crisp.ConfigureDiagnostic(legacyOnly: false, outline: false, lockScale: false);
            }
        }

        private void CycleBackdrop()
        {
            int next = ((_getBackdropMode != null ? _getBackdropMode() : 0) + 1) % 3;
            _setBackdropMode?.Invoke(next);
            RefreshButtons();
            RefreshMetrics(logToConsole: true);
        }

        private void ToggleTextMode()
        {
            SpatialCrispText.UseSdf = !SpatialCrispText.UseSdf;
            RefreshButtons();
            RefreshMetrics(logToConsole: true);
        }

        private void CycleTextScale()
        {
            _textScaleIndex = (_textScaleIndex + 1) % TextScaleOptions.Length;
            SpatialCrispText.GlobalScaleMultiplier = TextScaleOptions[_textScaleIndex];
            RefreshButtons();
            RefreshMetrics(logToConsole: true);
        }

        private void CycleEyeScale()
        {
            _eyeScaleIndex = (_eyeScaleIndex + 1) % EyeScaleOptions.Length;
            _owner?.SelectEyeResolution((EyeResolution)_eyeScaleIndex);
            RefreshButtons();
            RefreshMetrics(logToConsole: true);
        }

        private void ToggleCompositionLayer()
        {
            _compLayerEnabled = !_compLayerEnabled;
            ApplyCompositionLayerState();
            RefreshButtons();
            RefreshMetrics(logToConsole: true);
        }

        public void ResetDefaults()
        {
            _setBackdropMode?.Invoke(0);
            SpatialCrispText.UseSdf = true;
            _textScaleIndex = 0;
            SpatialCrispText.GlobalScaleMultiplier = 1.0f;
            _eyeScaleIndex = 0;
            _owner?.SelectEyeResolution(EyeResolution.Standard);
            _compLayerEnabled = false;
            ApplyCompositionLayerState();
            RefreshButtons();
            RefreshMetrics(logToConsole: true);
        }

        internal static bool HasEyeProjection(Camera cam)
        {
            if (!XRSettings.isDeviceActive || XRSettings.eyeTextureWidth <= 0 || XRSettings.eyeTextureHeight <= 0 ||
                cam == null || !cam.stereoEnabled) return false;
            Matrix4x4 p = cam.GetStereoProjectionMatrix(Camera.StereoscopicEye.Left);
            return p.m00 > 0f && p.m11 > 0f && p.m32 != 0f;
        }

        public static float ProjectionFov(float focal, float offset) => Mathf.Rad2Deg *
            (Mathf.Atan((1f + offset) / focal) + Mathf.Atan((1f - offset) / focal));

        private void ApplyCompositionLayerState()
        {
            bool active = _compLayerEnabled && isActiveAndEnabled;
            if (compositionQuadHost != null)
            {
                if (active && _compLayer == null)
                {
                    _compLayer = compositionQuadHost.GetComponent<CompositionLayer>();
                    if (_compLayer == null) _compLayer = compositionQuadHost.AddComponent<CompositionLayer>();
                    _compLayer.Order = 2;
                    _compLayer.ChangeLayerDataType(new QuadLayerData
                    {
                        Size = new Vector2(0.76f, 0.25f),
                        ApplyTransformScale = true
                    });
                    _compTexExt = compositionQuadHost.GetComponent<TexturesExtension>();
                    if (_compTexExt == null) _compTexExt = compositionQuadHost.AddComponent<TexturesExtension>();
                    _compTexExt.TargetEye = TexturesExtension.TargetEyeEnum.Both;
                    _compTexExt.sourceTexture = TexturesExtension.SourceTextureEnum.LocalTexture;
                    _compTexExt.LeftTexture = _chartTexture;
                    _compTexExt.RightTexture = _chartTexture;
                }
                compositionQuadHost.SetActive(active);
                if (_compLayer != null) _compLayer.enabled = active;
            }
            // In Editor (no OpenXR compositor), keep fallback mesh visible so screenshots still show both slots cleanly.
            if (compFallbackChartRenderer != null)
            {
                bool showFallback = !active || !XRSettings.isDeviceActive;
                compFallbackChartRenderer.enabled = showFallback;
            }
        }

        private void RefreshButtons()
        {
            int backdrop = _getBackdropMode != null ? _getBackdropMode() : 0;
            string backdropName = backdrop == 0 ? "背景：磨砂" : backdrop == 1 ? "背景：染色" : "背景：深色实底";
            if (btnBackdrop != null) { btnBackdrop.SetLabel(backdropName); btnBackdrop.IsActive = backdrop != 0; }
            if (btnTextMode != null) { btnTextMode.SetLabel(SpatialCrispText.UseSdf ? "文字：TMP SDF" : "文字：旧版位图"); btnTextMode.IsActive = SpatialCrispText.UseSdf; }
            if (btnTextScale != null) { btnTextScale.SetLabel($"字号：{TextScaleOptions[_textScaleIndex]:0.##}×"); btnTextScale.IsActive = _textScaleIndex != 0; }
            if (_owner != null) _eyeScaleIndex = (int)_owner.EyePreference;
            if (btnEyeScale != null) { btnEyeScale.SetLabel($"每眼倍率：{EyeScaleOptions[_eyeScaleIndex]:0.0#}×"); btnEyeScale.IsActive = _eyeScaleIndex != 0; }
            if (btnCompLayer != null) { btnCompLayer.SetLabel(_compLayerEnabled ? "合成层：OpenXR Quad" : "合成层：关闭（EyeBuf）"); btnCompLayer.IsActive = _compLayerEnabled; }
        }

        public string BuildMetricsReport()
        {
            Camera cam = Camera.main;
            if (!HasEyeProjection(cam))
                return AppendPlaybackDiagnostics("EyeRT / FOV / PPD：等待 XR 眼缓冲与投影矩阵  diagQuad=" + (_compLayerEnabled ? "ON" : "OFF"));
            int eyeW = XRSettings.eyeTextureWidth, eyeH = XRSettings.eyeTextureHeight;
            float eyeScale = XRSettings.eyeTextureResolutionScale;
            float urpScale = 1.0f;
            int msaa = 1;
            if (GraphicsSettings.currentRenderPipeline is UniversalRenderPipelineAsset urp)
            {
                urpScale = urp.renderScale;
                msaa = urp.msaaSampleCount;
            }
            Matrix4x4 projection = cam.GetStereoProjectionMatrix(Camera.StereoscopicEye.Left);
            float hFov = ProjectionFov(projection.m00, projection.m02);
            float vFov = ProjectionFov(projection.m11, projection.m12);
            float dist = 2.5f;
            float uiScale = 1.22f;
            if (_owner != null && cam != null && _owner.transform != null)
            {
                var screen = FindFirstObjectByType<PhotonVR.Rendering.SpatialScreenController>();
                if (screen != null)
                {
                    dist = Mathf.Max(0.4f, Vector3.Distance(cam.transform.position, screen.transform.position));
                    uiScale = Mathf.Clamp(dist / 2.0f, 0.70f, 1.55f);
                }
            }

            // Derivative at the optical axis in rendered pixels/degree. The runtime size already includes eye scale.
            float centerPpd = .5f * eyeH * projection.m11 * Mathf.Deg2Rad;
            float horizontalPpd = .5f * eyeW * projection.m00 * Mathf.Deg2Rad;

            float ProjectedPx(float fontPt)
            {
                // QueuePanel world size: fontPt * 0.001m * uiScale * 0.94 (browser scale)
                float meters = fontPt * 0.001f * uiScale * 0.94f * SpatialCrispText.GlobalScaleMultiplier;
                float deg = 2f * Mathf.Atan2(meters * 0.5f, dist) * Mathf.Rad2Deg;
                return deg * centerPpd;
            }

            int backdrop = _getBackdropMode != null ? _getBackdropMode() : 0;
            string bgName = backdrop == 0 ? "Frosted" : backdrop == 1 ? "Tint" : "SolidDark";
            string xrInfo = _getXrDiag != null ? _getXrDiag() : "none";
            string report =
                $"EyeRT={eyeW}×{eyeH}  eyeScale={eyeScale:F2}  urpScale={urpScale:F2}  MSAA={msaa}x  hFOV={hFov:F1}° vFOV={vFov:F1}°  中心PPD（L）={horizontalPpd:F1}×{centerPpd:F1}  dist={dist:F2}m\n" +
                $"Projected(Queue): {UiType.Caption}pt={ProjectedPx(UiType.Caption):F1}px  {UiType.Body}pt={ProjectedPx(UiType.Body):F1}px  {UiType.Subtitle}pt={ProjectedPx(UiType.Subtitle):F1}px  {UiType.Title}pt={ProjectedPx(UiType.Title):F1}px\n" +
                $"Mode: bg={bgName}  text={(SpatialCrispText.UseSdf ? "TMP-SDF" : "Legacy")}({SpatialFontUtility.ResolvedTmpFontName})  scale={SpatialCrispText.GlobalScaleMultiplier:0.##}×  diagQuad={(_compLayerEnabled ? "ON" : "OFF")}  [{xrInfo}]";
            return AppendPlaybackDiagnostics(report);
        }

        private string AppendPlaybackDiagnostics(string report)
        {
            string refreshInfo = _getRefreshDiag != null ? _getRefreshDiag() : null;
            string videoCompInfo = _getVideoCompDiag != null ? _getVideoCompDiag() : null;
            string liveDirectInfo = _getLiveDirectDiag != null ? _getLiveDirectDiag() : null;
            if (!string.IsNullOrEmpty(refreshInfo) || !string.IsNullOrEmpty(videoCompInfo))
            {
                report += "\n" + (refreshInfo ?? "Refresh=n/a") + "  |  " + (videoCompInfo ?? "VideoLayer=n/a");
            }
            if (!string.IsNullOrEmpty(liveDirectInfo))
            {
                report += "\n" + liveDirectInfo;
            }
            return report;
        }

        private void RefreshMetrics(bool logToConsole)
        {
            string report = BuildMetricsReport();
            if (metricsLabel != null) metricsLabel.text = report;
            if (logToConsole)
            {
                Debug.Log("[PhotonR14] " + report.Replace('\n', ' '));
            }
        }

        private void EnsureChartTexture()
        {
            if (_chartTexture != null) return;
            const int w = 1536;
            const int h = 512;
            _chartTexture = new Texture2D(w, h, TextureFormat.RGBA32, mipChain: true, linear: false);
            _chartTexture.name = "PhotonR14_ClarityChart";
            var pixels = new Color32[w * h];
            Color32 bg = UiColor.TextOnPrimary;
            Color32 white = UiColor.TextPrimary;
            Color32 marker = UiColor.Accent;
            Color32 grid = UiColor.WithAlpha(UiColor.SurfaceModal, 1f);
            Color32 border = UiColor.WithAlpha(UiColor.TextSecondary, 1f);

            for (int i = 0; i < pixels.Length; i++) pixels[i] = bg;

            // Crisp outer 3px frame
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    if (x < 3 || x >= w - 3 || y < 3 || y >= h - 3)
                    {
                        pixels[y * w + x] = border;
                    }
                }
            }

            // Section 1 (left 0..511): Vertical & Horizontal 1px, 2px, 4px, 8px line-pair resolution gratings
            int[] periods = { 2, 4, 8, 16 }; // 1px, 2px, 4px, 8px stripes
            for (int b = 0; b < 4; b++)
            {
                int p = periods[b];
                int half = p / 2;
                int x0 = 24 + b * 118;
                int x1 = x0 + 98;
                // Top band: vertical stripes
                for (int y = 276; y < 476; y++)
                    for (int x = x0; x < x1; x++)
                        if (((x - x0) % p) < half) pixels[y * w + x] = white;
                // Bottom band: horizontal stripes
                for (int y = 36; y < 236; y++)
                    for (int x = x0; x < x1; x++)
                        if (((y - 36) % p) < half) pixels[y * w + x] = white;
            }

            // Section 2 (center 512..1023): Concentric optical centering bullseye + crosshair + diagonal hairlines
            int cx = 768;
            int cy = 256;
            for (int y = 28; y < h - 28; y++)
            {
                for (int x = 540; x < 996; x++)
                {
                    int dx = x - cx;
                    int dy = y - cy;
                    float r = Mathf.Sqrt(dx * dx + dy * dy);
                    bool ring = Mathf.Abs(r - 40f) < 1.3f || Mathf.Abs(r - 96f) < 1.4f ||
                                Mathf.Abs(r - 156f) < 1.5f || Mathf.Abs(r - 210f) < 1.8f;
                    bool axis = Mathf.Abs(dx) <= 1 || Mathf.Abs(dy) <= 1;
                    bool diag = Mathf.Abs(Mathf.Abs(dx) - Mathf.Abs(dy)) <= 1 && r <= 210f;
                    if (ring) pixels[y * w + x] = white;
                    else if (axis) pixels[y * w + x] = marker;
                    else if (diag) pixels[y * w + x] = grid;
                }
            }

            // Section 3 (right 1024..1535): Grayscale contrast steps & crisp fine checkerboard (2px & 4px)
            for (int step = 0; step < 8; step++)
            {
                byte v = (byte)(24 + step * 32);
                Color32 c = new Color32(v, v, v, 255);
                int x0 = 1044 + step * 58;
                for (int y = 276; y < 476; y++)
                    for (int x = x0; x < x0 + 54; x++)
                        pixels[y * w + x] = c;
            }
            for (int y = 36; y < 236; y++)
            {
                for (int x = 1044; x < 1268; x++)
                    if ((((x - 1044) >> 1) + ((y - 36) >> 1)) % 2 == 0) pixels[y * w + x] = white;
                for (int x = 1284; x < 1508; x++)
                    if ((((x - 1284) >> 2) + ((y - 36) >> 2)) % 2 == 0) pixels[y * w + x] = white;
            }

            _chartTexture.SetPixels32(pixels);
            _chartTexture.wrapMode = TextureWrapMode.Clamp;
            _chartTexture.filterMode = FilterMode.Trilinear;
            _chartTexture.anisoLevel = 8;
            _chartTexture.Apply(updateMipmaps: true, makeNoLongerReadable: true);

            if (eyeBufferChartRenderer != null && eyeBufferChartRenderer.sharedMaterial != null)
            {
                _eyeChartMat = new Material(eyeBufferChartRenderer.sharedMaterial) { renderQueue = UiLayer.ModalControl + 4 };
                _eyeChartMat.SetTexture("_BaseMap", _chartTexture);
                _eyeChartMat.SetColor("_BaseColor", Color.white);
                eyeBufferChartRenderer.sharedMaterial = _eyeChartMat;
            }
            if (compFallbackChartRenderer != null && compFallbackChartRenderer.sharedMaterial != null)
            {
                _compFallbackMat = new Material(compFallbackChartRenderer.sharedMaterial) { renderQueue = UiLayer.ModalControl + 4 };
                _compFallbackMat.SetTexture("_BaseMap", _chartTexture);
                _compFallbackMat.SetColor("_BaseColor", Color.white);
                compFallbackChartRenderer.sharedMaterial = _compFallbackMat;
            }
        }
    }
}
