using PhotonVR.Core;
using PhotonVR.UI;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;

namespace PhotonVR.Editor
{
    internal enum UiPanelStyle { Panel, Banner, Danger, Control, Track, Modal, Inset, ModalControl, Tile, Ring }

    internal static class SpatialUiFactory
    {
        internal static Text Text(Transform parent, string name, Vector3 position, Vector2 pixels, string content,
            int fontSize, TextAnchor alignment, FontStyle style = FontStyle.Normal, Color? color = null,
            bool overflow = false)
        {
            const int scale = UiType.Oversample;
            var canvas = new GameObject(name, typeof(RectTransform), typeof(Canvas));
            canvas.transform.SetParent(parent, false);
            canvas.transform.localPosition = position;
            canvas.transform.localScale = Vector3.one * (.001f / scale);
            canvas.GetComponent<Canvas>().renderMode = RenderMode.WorldSpace;
            canvas.GetComponent<RectTransform>().sizeDelta = pixels * scale;

            var text = new GameObject("Text", typeof(RectTransform)).AddComponent<Text>();
            var rect = text.rectTransform;
            rect.SetParent(canvas.transform, false);
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = new Vector2(8, 2) * scale;
            rect.offsetMax = -rect.offsetMin;
            text.supportRichText = false;
            text.raycastTarget = false;
            text.text = content;
            text.fontSize = UiType.WorldSize(fontSize);
            text.fontStyle = style;
            text.alignment = alignment;
            text.horizontalOverflow = overflow ? HorizontalWrapMode.Overflow : HorizontalWrapMode.Wrap;
            text.verticalOverflow = VerticalWrapMode.Overflow;
            text.color = color ?? UiColor.TextPrimary;
            SpatialFontUtility.ApplyChineseFont(text);
            text.gameObject.AddComponent<SpatialCrispText>();
            return text;
        }

        internal static RectTransform ProgressBar(Transform parent, string name, Vector3 position, Vector2 meters, Material material)
        {
            var track = new GameObject(name, typeof(RectTransform), typeof(Canvas), typeof(Image));
            track.transform.SetParent(parent, false);
            track.transform.localPosition = position;
            track.transform.localScale = Vector3.one * .001f;
            track.GetComponent<RectTransform>().sizeDelta = meters * 1000f;
            track.GetComponent<Canvas>().renderMode = RenderMode.WorldSpace;
            var bar = track.GetComponent<Image>();
            var fill = new GameObject("Fill", typeof(RectTransform), typeof(Image)).GetComponent<Image>();
            fill.transform.SetParent(track.transform, false);
            fill.rectTransform.anchorMin = Vector2.zero;
            fill.rectTransform.anchorMax = Vector2.one;
            fill.rectTransform.offsetMin = fill.rectTransform.offsetMax = Vector2.zero;
            bar.color = UiColor.Divider;
            fill.color = UiColor.TextPrimary;
            bar.material = fill.material = material;
            bar.raycastTarget = fill.raycastTarget = false;
            return fill.rectTransform;
        }

        internal static Material Panel(string fileName, float aspect, UiPanelStyle style, float radius,
            float border, bool backdrop, int layer = UiLayer.Hud, Color? tint = null)
        {
            bool modal = false;
            Color surface;
            switch (style)
            {
                case UiPanelStyle.Modal: modal = true; surface = UiColor.SurfaceModal; break;
                case UiPanelStyle.Inset:
                case UiPanelStyle.Tile: modal = true; surface = UiColor.SurfaceCard; break;
                case UiPanelStyle.ModalControl: modal = true; surface = UiColor.ButtonNormal; break;
                case UiPanelStyle.Ring: modal = true; surface = Color.clear; break;
                case UiPanelStyle.Control: surface = Color.clear; break;
                case UiPanelStyle.Track: surface = UiColor.ButtonHover; break;
                case UiPanelStyle.Danger: surface = UiColor.SurfaceDanger; break;
                case UiPanelStyle.Banner: surface = UiColor.SurfaceBanner; break;
                default: surface = UiColor.SurfacePanel; break;
            }
            var mat = MinimalSceneBuilder.CreateOrLoadMaterial(fileName, modal ? "PhotonVR/SpatialModalGlass" : "PhotonVR/SpatialGlass");
            mat.SetFloat("_AspectRatio", aspect);
            mat.SetFloat("_CornerRadius", radius);
            mat.SetColor("_TintColor", tint ?? surface);
            mat.SetColor("_RimColor", style == UiPanelStyle.Ring ? UiColor.Accent : UiColor.Rim);
            mat.SetFloat("_BorderWidth", border);
            mat.SetFloat("_UseBackdrop", backdrop ? 1f : 0f);
            if (!modal)
            {
                mat.SetFloat("_TopDarken", 0f);
                mat.SetFloat("_PlayDome", 0f);
                mat.SetFloat("_UseModalBlur", 0f);
            }
            mat.renderQueue = layer;
            EditorUtility.SetDirty(mat);
            return mat;
        }

        private static MeshRenderer Quad(Transform parent, string name, Vector3 position, Vector2 size, Material material)
        {
            var quad = MinimalSceneBuilder.CreateCleanQuad(name, parent, position, new Vector3(size.x, size.y, 1f), material);
            Object.DestroyImmediate(quad.GetComponent<Collider>());
            return quad.GetComponent<MeshRenderer>();
        }

        internal static SpatialGlassButton HitTarget(GameObject root, Vector2 hit, float depth)
        {
            var collider = root.AddComponent<BoxCollider>();
            collider.size = new Vector3(Mathf.Max(hit.x, UiHit.MinW), Mathf.Max(hit.y, UiHit.MinH), depth);
            return root.AddComponent<SpatialGlassButton>();
        }

        // Names are also used by the queue layout, pointer interaction and PlayMode tests.
        internal static SpatialGlassButton Button(Transform parent, string name, string label, Vector3 position,
            Vector2 size, Material material, UiButtonStyle style, int fontSize = UiType.Body,
            Vector2? hit = null, FontStyle fontStyle = FontStyle.Bold, bool modal = false, bool stationary = false)
        {
            var root = new GameObject(name);
            root.transform.SetParent(parent, false);
            root.transform.localPosition = position;
            bool queueTile = style == UiButtonStyle.Tile && !modal;
            var button = HitTarget(root, hit ?? size, queueTile ? .025f : .04f);
            var visual = new GameObject("VisualRoot").transform;
            visual.SetParent(root.transform, false);
            string plate = queueTile ? "Tile" : modal ? "ModalGlassQuad" : style == UiButtonStyle.Icon ? "IconHighlightQuad" : "HighlightQuad";
            var renderer = Quad(visual, plate, Vector3.zero, size, material);
            var text = queueTile || style == UiButtonStyle.Icon ? null : Text(visual, "LabelCanvas",
                new Vector3(0, 0, -.010f), size * 1000f, label, fontSize, TextAnchor.MiddleCenter, fontStyle);
            float radius = style == UiButtonStyle.Tile ? UiRadius.Card : style == UiButtonStyle.Secondary ? UiRadius.Control : UiRadius.Pill;
            button.Configure(renderer, text, label, style, size.x / size.y, radius,
                borderWidth: queueTile ? .003f : modal ? .012f : 0f, visualChild: visual);
            if (stationary) button.ConfigureTabBehavior(true, false);
            return button;
        }

        internal static SpatialGlassButton CloseButton(Transform parent, string name, Vector3 position, Material material,
            bool modal = false, Vector2? hit = null)
        {
            return Button(parent, name, UiStrings.Close, position, Vector2.one * .064f, material,
                UiButtonStyle.Close, UiType.Subtitle, hit, modal: modal, stationary: true);
        }

        internal static SpatialGlassButton Icon(Transform parent, string name, int id, string tip, Vector3 position,
            Vector2 size, Vector2 hit, float iconSize, Material plate, Material glyphs, Material tooltip,
            Vector3 tooltipOffset, bool fillOnActive, Color? activeColor = null)
        {
            var button = Button(parent, name, tip, position, size, plate, UiButtonStyle.Icon, hit: hit);
            if (glyphs.shader.name == "PhotonVR/SpatialVectorIcon") iconSize *= 1.22f;
            var icon = Quad(button.transform.Find("VisualRoot"), "VectorIconQuad", new Vector3(0, 0, -.0015f),
                Vector2.one * iconSize, glyphs);
            GameObject hint = null;
            if (tooltip != null && !string.IsNullOrEmpty(tip))
            {
                hint = new GameObject("HoverTooltip");
                hint.transform.SetParent(button.transform, false);
                hint.transform.localPosition = tooltipOffset;
                Quad(hint.transform, "TooltipBg", Vector3.zero, new Vector2(.145f, .058f), tooltip);
                Text(hint.transform, "TooltipLabel", new Vector3(0, 0, -.006f), new Vector2(140, 52),
                    tip, UiType.Caption, TextAnchor.MiddleCenter);
            }
            button.ConfigureIcon(icon, id, UiColor.TextPrimary, activeColor ?? UiColor.Accent, fillOnActive, hint);
            return button;
        }

        // Repeated rows share a parent, material and plane. All distances here are in metres.
        internal readonly struct Form
        {
            private readonly Transform parent;
            private readonly Material material;
            private readonly float z;
            private readonly Vector2 hitPadding;
            private readonly bool stationary, truncate;
            private readonly float labelOffset;

            internal Form(Transform parent, Material material, float z = -.008f, Vector2 hitPadding = default,
                bool stationary = true, bool truncate = false, float labelOffset = -.006f)
            {
                this.parent = parent;
                this.material = material;
                this.z = z;
                this.hitPadding = hitPadding;
                this.stationary = stationary;
                this.truncate = truncate;
                this.labelOffset = labelOffset;
            }

            internal SpatialGlassButton Button(string key, string label, float x, float y, float width,
                float height = UiHit.MinH, int fontSize = UiType.Body)
            {
                var size = new Vector2(width, height);
                var button = SpatialUiFactory.Button(parent, "Btn_" + key, label, new Vector3(x, y, z), size, material,
                    UiButtonStyle.Secondary, fontSize, size + hitPadding, FontStyle.Normal, stationary: stationary);
                if (truncate) button.GetComponentInChildren<Text>().verticalOverflow = VerticalWrapMode.Truncate;
                return button;
            }

            internal SpatialGlassButton CloseButton(string key, float x, float y)
            {
                return SpatialUiFactory.CloseButton(parent, "Btn_" + key, new Vector3(x, y, z), material);
            }

            internal Text Label(string name, string content, float x, float y, float width, int fontSize,
                Color color, FontStyle style = FontStyle.Normal, float height = .058f, TextAnchor align = TextAnchor.MiddleLeft)
            {
                return Text(parent, name, new Vector3(x, y, z + labelOffset), new Vector2(width, height) * 1000f,
                    content, fontSize, align, style, color);
            }
        }
    }
}
