using System;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace PhotonVR.UI
{
    public static class SpatialTextExtensions
    {
        public static void SetCrispText(this Text label, string value, bool forceSync = false)
        {
            if (label == null) return;
            value = value ?? string.Empty;
            if (!string.Equals(label.text, value, StringComparison.Ordinal)) label.text = value;
            else if (!forceSync) return;
            label.GetComponent<SpatialCrispText>()?.Sync(forceSync);
        }
    }

    /// <summary>
    /// R14 Crisp SDF Text Renderer bridging existing UnityEngine.UI.Text slots to DynamicOS TextMeshPro SDF.
    /// - Keeps UnityEngine.UI.Text as the authoritative data model (text, color, fontSize, alignment, layout) so zero
    ///   existing scripts break and live Legacy-vs-SDF A/B diagnostics can switch in 1 frame.
    /// - Automatically matches URP renderQueue (3135 Toolbar / 3162 Modal / 3000 Danmaku) for PhotonFrostedGlassFeature.
    /// - Zero per-frame heap allocations when text properties are unchanged.
    /// </summary>
    [RequireComponent(typeof(Text))]
    public sealed class SpatialCrispText : MonoBehaviour
    {
        public static bool UseSdf = true;
        public static float GlobalScaleMultiplier = 1.0f;

        [SerializeField] private bool forceLegacy;
        [SerializeField] private bool useOutline;
        [SerializeField] private bool ignoreGlobalScale;

        private Text _source;
        private TextMeshProUGUI _tmp;
        private TMP_FontAsset _font;
        private string _lastText;
        private Color _lastColor;
        private int _lastFontSize = -1;
        private FontStyle _lastStyle;
        private TextAnchor _lastAlign;
        private HorizontalWrapMode _lastHWrap;
        private VerticalWrapMode _lastVWrap;
        private bool _lastBestFit;
        private int _lastMinSize;
        private int _lastMaxSize;
        private bool _lastActiveSdf;
        private float _lastScaleMult = -1f;
        private int _lastQueue = -1;
        private int _lastSubMeshCount = -1;

        public bool IsUsingSdf => !forceLegacy && UseSdf && _tmp != null && _font != null;

        public int RenderedCharacterCount
        {
            get
            {
                if (!IsUsingSdf) return _source != null ? _source.cachedTextGenerator.characterCount : 0;
                Sync(force: false);
                _tmp.ForceMeshUpdate();
                return _tmp.textInfo != null ? _tmp.textInfo.characterCount : 0;
            }
        }

        public void ConfigureDiagnostic(bool legacyOnly, bool outline = false, bool lockScale = false)
        {
            forceLegacy = legacyOnly;
            useOutline = outline;
            ignoreGlobalScale = lockScale;
            Sync(force: true);
        }

        private void Awake()
        {
            _source = GetComponent<Text>();
            if (_source != null)
            {
                SpatialFontUtility.ApplyChineseFont(_source);
            }
            EnsureTmpChild();
            Sync(force: true);
        }

        private void OnEnable()
        {
            if (_source == null) _source = GetComponent<Text>();
            EnsureTmpChild();
            Sync(force: true);
        }

        private void LateUpdate()
        {
            Sync(force: false);
        }

        public float GetPreferredWidth()
        {
            if (_source == null) _source = GetComponent<Text>();
            if (_source == null) return 0f;
            Sync(force: false);
            if (IsUsingSdf)
            {
                Vector2 sz = _tmp.GetPreferredValues(_source.text ?? string.Empty);
                return sz.x;
            }
            return _source.preferredWidth;
        }

        public float GetPreferredHeight(string text, float maxWidth)
        {
            if (_source == null) _source = GetComponent<Text>();
            if (_source == null) return 0f;
            Sync(force: false);
            if (IsUsingSdf)
            {
                Vector2 sz = _tmp.GetPreferredValues(text ?? string.Empty, Mathf.Max(1f, maxWidth), 0f);
                return sz.y;
            }
            var settings = _source.GetGenerationSettings(new Vector2(Mathf.Max(1f, maxWidth), 0f));
            return _source.cachedTextGeneratorForLayout.GetPreferredHeight(text ?? string.Empty, settings) / Mathf.Max(0.01f, _source.pixelsPerUnit);
        }

        private void EnsureTmpChild()
        {
            if (forceLegacy || _tmp != null) return;
            _font = SpatialFontUtility.GetChineseTmpFont();
            if (_font == null) return;

            Transform existing = transform.Find("CrispTMP");
            GameObject go;
            if (existing != null)
            {
                go = existing.gameObject;
                _tmp = go.GetComponent<TextMeshProUGUI>();
            }
            else
            {
                go = new GameObject("CrispTMP", typeof(RectTransform));
                go.layer = gameObject.layer;
                RectTransform rt = go.GetComponent<RectTransform>();
                rt.SetParent(transform, false);
                rt.anchorMin = Vector2.zero;
                rt.anchorMax = Vector2.one;
                rt.offsetMin = Vector2.zero;
                rt.offsetMax = Vector2.zero;
                rt.localScale = Vector3.one;
                _tmp = go.AddComponent<TextMeshProUGUI>();
            }
            if (_tmp != null)
            {
                _tmp.raycastTarget = false;
                _tmp.font = _font;
                _tmp.extraPadding = false;
                _tmp.parseCtrlCharacters = false;
                _tmp.isOrthographic = true;
                _tmp.margin = Vector4.zero;
            }
        }

        public void Sync(bool force)
        {
            if (_source == null) _source = GetComponent<Text>();
            if (_source == null) return;
            if (!forceLegacy && UseSdf && _tmp == null) EnsureTmpChild();

            bool wantSdf = !forceLegacy && UseSdf && _tmp != null && _font != null;
            float scaleMult = ignoreGlobalScale ? 1.0f : Mathf.Clamp(GlobalScaleMultiplier, 0.85f, 1.35f);
            int targetQueue = ResolveTargetRenderQueue();

            if (!wantSdf)
            {
                if (force || _lastActiveSdf || !Mathf.Approximately(_lastScaleMult, scaleMult))
                {
                    if (!_source.enabled) _source.enabled = true;
                    if (_tmp != null && _tmp.enabled) _tmp.enabled = false;
                    _lastActiveSdf = false;
                    _lastScaleMult = scaleMult;
                }
                return;
            }

            if (force || !_lastActiveSdf)
            {
                if (_source.enabled) _source.enabled = false;
                if (!_tmp.enabled) _tmp.enabled = true;
                if (_tmp.gameObject.layer != gameObject.layer) _tmp.gameObject.layer = gameObject.layer;
                _lastActiveSdf = true;
                force = true;
            }

            string txt = _source.text ?? string.Empty;
            Color col = _source.color;
            int fSize = _source.fontSize;
            FontStyle style = _source.fontStyle;
            TextAnchor align = _source.alignment;
            HorizontalWrapMode hWrap = _source.horizontalOverflow;
            VerticalWrapMode vWrap = _source.verticalOverflow;
            bool bestFit = _source.resizeTextForBestFit;
            int minSz = _source.resizeTextMinSize;
            int maxSz = _source.resizeTextMaxSize;

            if (force || !string.Equals(_lastText, txt, StringComparison.Ordinal))
            {
                _lastText = txt;
                _tmp.text = txt;
            }
            if (force || _lastColor != col)
            {
                _lastColor = col;
                _tmp.color = col;
            }
            if (force || _lastFontSize != fSize || !Mathf.Approximately(_lastScaleMult, scaleMult) ||
                _lastBestFit != bestFit || _lastMinSize != minSz || _lastMaxSize != maxSz)
            {
                _lastFontSize = fSize;
                _lastScaleMult = scaleMult;
                _lastBestFit = bestFit;
                _lastMinSize = minSz;
                _lastMaxSize = maxSz;
                // Slightly scale TMP point size (0.94x) to match Unity Legacy UI.Text cap-height/em-box metrics closely.
                const float MetricMatch = 0.94f;
                _tmp.enableAutoSizing = bestFit;
                if (bestFit)
                {
                    _tmp.fontSizeMin = Mathf.Max(8f, minSz * MetricMatch * scaleMult);
                    _tmp.fontSizeMax = Mathf.Max(_tmp.fontSizeMin, maxSz * MetricMatch * scaleMult);
                }
                _tmp.fontSize = Mathf.Max(8f, fSize * MetricMatch * scaleMult);
            }
            if (force || _lastStyle != style || _lastQueue != targetQueue)
            {
                _lastStyle = style;
                _lastQueue = targetQueue;
                bool bold = (style == FontStyle.Bold || style == FontStyle.BoldAndItalic);
                bool italic = (style == FontStyle.Italic || style == FontStyle.BoldAndItalic);
                _tmp.fontStyle = (bold ? FontStyles.Bold : FontStyles.Normal) | (italic ? FontStyles.Italic : FontStyles.Normal);
                Material sharedMat = SpatialFontUtility.GetSharedTmpMaterial(_font, targetQueue, bold, useOutline);
                if (sharedMat != null)
                {
                    _tmp.fontSharedMaterial = sharedMat;
                }
            }
            if (force || _lastAlign != align)
            {
                _lastAlign = align;
                _tmp.alignment = ConvertAlignment(align);
            }
            if (force || _lastHWrap != hWrap || _lastVWrap != vWrap)
            {
                _lastHWrap = hWrap;
                _lastVWrap = vWrap;
                _tmp.richText = _source.supportRichText;
                _tmp.textWrappingMode = hWrap == HorizontalWrapMode.Wrap
                    ? TextWrappingModes.Normal
                    : TextWrappingModes.NoWrap;
                _tmp.overflowMode = vWrap == VerticalWrapMode.Truncate
                    ? TextOverflowModes.Truncate
                    : TextOverflowModes.Overflow;
            }

            // Ensure any dynamically spawned TMP_SubMeshUI (multi-atlas fallback) inherits exact renderQueue & layer.
            int subCount = _tmp.transform.childCount;
            if (subCount != _lastSubMeshCount || force)
            {
                _lastSubMeshCount = subCount;
                for (int i = 0; i < subCount; i++)
                {
                    Transform child = _tmp.transform.GetChild(i);
                    child.gameObject.layer = gameObject.layer;
                    var sub = child.GetComponent<TMP_SubMeshUI>();
                    if (sub != null && sub.sharedMaterial != null && sub.sharedMaterial.renderQueue != targetQueue)
                    {
                        Material cloned = new Material(sub.sharedMaterial);
                        cloned.renderQueue = targetQueue;
                        sub.sharedMaterial = cloned;
                    }
                }
            }
        }

        private int ResolveTargetRenderQueue()
        {
            if (useOutline && gameObject.layer == 0) return UiLayer.Screen;
            if (_source != null && _source.material != null && _source.material != Canvas.GetDefaultCanvasMaterial())
            {
                return _source.material.renderQueue;
            }
            return gameObject.layer == 5 ? UiLayer.HudText : UiLayer.Screen;
        }

        private static TextAlignmentOptions ConvertAlignment(TextAnchor anchor)
        {
            switch (anchor)
            {
                case TextAnchor.UpperLeft: return TextAlignmentOptions.TopLeft;
                case TextAnchor.UpperCenter: return TextAlignmentOptions.Top;
                case TextAnchor.UpperRight: return TextAlignmentOptions.TopRight;
                case TextAnchor.MiddleLeft: return TextAlignmentOptions.MidlineLeft;
                case TextAnchor.MiddleCenter: return TextAlignmentOptions.Midline;
                case TextAnchor.MiddleRight: return TextAlignmentOptions.MidlineRight;
                case TextAnchor.LowerLeft: return TextAlignmentOptions.BottomLeft;
                case TextAnchor.LowerCenter: return TextAlignmentOptions.Bottom;
                case TextAnchor.LowerRight: return TextAlignmentOptions.BottomRight;
                default: return TextAlignmentOptions.Midline;
            }
        }
    }
}
