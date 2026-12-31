using System;
using UnityEngine;
using UnityEngine.UI;

namespace PhotonVR.UI
{
    /// <summary>
    /// P2 Photon / visionOS grouped interactive control button.
    /// - Collider stays on the stationary root and NEVER resizes during hover/press!
    /// - The plate and glyph move independently while labels and hit targets stay put.
    /// - Supports both grouped tab pills (soft inner highlight only when active/hovered) and crisp Vector SDF icons + hover tooltips.
    /// </summary>
    [RequireComponent(typeof(BoxCollider))]
    public sealed class SpatialGlassButton : MonoBehaviour
    {
        private static readonly int PropContact = Shader.PropertyToID("_GlassContact");
        private static readonly int PropTintColor = Shader.PropertyToID("_TintColor");
        private static readonly int PropRimColor = Shader.PropertyToID("_RimColor");
        private static readonly int PropAspectRatio = Shader.PropertyToID("_AspectRatio");
        private static readonly int PropCornerRadius = Shader.PropertyToID("_CornerRadius");
        private static readonly int PropBorderWidth = Shader.PropertyToID("_BorderWidth");
        private static readonly int PropUseBackdrop = Shader.PropertyToID("_UseBackdrop");
        private static readonly int PropPlayDome = Shader.PropertyToID("_PlayDome");

        private static readonly int PropIconColor = Shader.PropertyToID("_Color");
        private static readonly int PropIconId = Shader.PropertyToID("_IconId");
        private static readonly int PropIconFilled = Shader.PropertyToID("_Filled");

        [SerializeField] private Transform visualRoot;
        [SerializeField] private MeshRenderer glassRenderer;
        [SerializeField] private MeshRenderer iconRenderer;
        [SerializeField] private Text labelText;
        [SerializeField] private GameObject tooltipRoot;
        [SerializeField] private float pillAspectRatio = 2.2f;
        [SerializeField] private float pillCornerRadius = UiRadius.Pill;
        [SerializeField] private float borderWidthOverride = 0.0f;
        [SerializeField] private int renderQueueOverride = -1;
        [SerializeField] private Color normalTint = UiColor.ButtonNormal;
        [SerializeField] private Color hoverTint = UiColor.ButtonHover;
        [SerializeField] private Color activeTint = UiColor.ButtonActive;
        [SerializeField] private Color disabledTint = UiColor.ButtonDisabled;
        [SerializeField] private Color normalIconColor = UiColor.TextPrimary;
        [SerializeField] private Color activeIconColor = UiColor.Accent;
        [SerializeField] private bool toggleIconFillOnActive = true;
        [SerializeField] private int iconId = -1;
        [SerializeField] private bool keepTextStationary = false;
        [SerializeField] private bool suppressActiveBackground = false;

        [SerializeField] private bool playerStyle, railStyle;
        public void ConfigurePlayerStyle(bool rail)
        {
            playerStyle = true;
            railStyle = rail;
        }

        private Material _instanceMat;
        private Material _iconInstanceMat;
        private bool _canCullTransparentPlate;
        private Vector3 _baseVisualScale = Vector3.one;
        private Vector3 _glyphOrigin;
        private float _scaleFactor = 1f;
        private float _hoverLerp = 0f;
        private float _pressTimer = 0f;
        private Vector2 _contact = new Vector2(.5f, .5f);
        private Vector2 _targetContact = new Vector2(.5f, .5f);
        private float _dwell;
        private float _press;
        private bool _hovered;
        public static bool ReducedMotion { get; set; }
        private bool _active;
        private bool _interactable = true;
        [SerializeField] private Color disabledLabelColor = UiColor.TextDisabled;
        private Color _normalLabelColor;
        private bool _hasNormalLabelColor;

        public event Action Clicked;

        public bool IsHovered => _hovered;

        public bool IsActive
        {
            get { return _active; }
            set
            {
                if (_active == value) return;
                _active = value;
                UpdateVisuals();
            }
        }

        public bool Interactable
        {
            get { return _interactable; }
            set
            {
                if (_interactable == value) return;
                if (!value) CaptureLabelColor();
                _interactable = value;
                if (!value) ResetContact();
                if (labelText != null && _hasNormalLabelColor)
                    labelText.color = value ? _normalLabelColor : disabledLabelColor;
                UpdateVisuals();
            }
        }

        public void Configure(
            MeshRenderer rendererComp,
            Text textComp,
            string label,
            UiButtonStyle style = UiButtonStyle.Secondary,
            float aspectRatio = 2.2f,
            float cornerRadius = UiRadius.Pill,
            int renderQueue = -1,
            float borderWidth = 0.0f,
            Transform visualChild = null)
        {
            glassRenderer = rendererComp;
            var colors = SpatialUiTokens.Button(style);
            normalTint = colors.Normal;
            hoverTint = colors.Hover;
            activeTint = colors.Active;
            disabledTint = colors.Disabled;
            disabledLabelColor = colors.LabelDisabled;
            labelText = textComp;
            SetLabelColor(colors.LabelNormal);
            if (labelText != null && !_interactable) labelText.color = disabledLabelColor;
            visualRoot = visualChild != null ? visualChild : (rendererComp != null ? rendererComp.transform.parent : transform);
            pillAspectRatio = Mathf.Max(0.4f, aspectRatio);
            pillCornerRadius = Mathf.Clamp(cornerRadius, 0.08f, 0.49f);
            renderQueueOverride = renderQueue;
            borderWidthOverride = borderWidth;
            if (labelText != null) labelText.text = label;
            _baseVisualScale = visualRoot != null ? visualRoot.localScale : Vector3.one;
            EnsureMaterialInstance();
            UpdateVisuals();
        }

        public void ConfigureIcon(
            MeshRenderer iconComp,
            int vectorIconId,
            Color normalColor,
            Color activeColor,
            bool fillOnActive = true,
            GameObject hoverTooltip = null)
        {
            iconRenderer = iconComp;
            if (iconRenderer != null) _glyphOrigin = iconRenderer.transform.localPosition;
            iconId = vectorIconId;
            normalIconColor = normalColor;
            activeIconColor = activeColor;
            toggleIconFillOnActive = fillOnActive;
            tooltipRoot = hoverTooltip;
            if (tooltipRoot != null) tooltipRoot.SetActive(false);
            EnsureMaterialInstance();
            UpdateVisuals();
        }

        public void SetAspectRatio(float aspectRatio)
        {
            float clamped = Mathf.Max(0.25f, aspectRatio);
            if (Mathf.Approximately(pillAspectRatio, clamped)) return;
            pillAspectRatio = clamped;
            if (_instanceMat != null) _instanceMat.SetFloat(PropAspectRatio, pillAspectRatio);
        }

        public void SetIconId(int newIconId)
        {
            iconId = newIconId;
            EnsureMaterialInstance();
            if (_iconInstanceMat != null)
            {
                _iconInstanceMat.SetFloat(PropIconId, iconId);
            }
        }

        public void ConfigureTabBehavior(bool stationaryText, bool useExternalActivePill)
        {
            keepTextStationary = stationaryText;
            suppressActiveBackground = useExternalActivePill;
            UpdateVisuals();
        }

        public void SetLabel(string text)
        {
            labelText.SetCrispText(text);
        }

        private void CaptureLabelColor()
        {
            if (_hasNormalLabelColor || labelText == null) return;
            _normalLabelColor = labelText.color;
            _hasNormalLabelColor = true;
        }

        public void SetLabelColor(Color color)
        {
            _normalLabelColor = color;
            _hasNormalLabelColor = true;
            if (_interactable && labelText != null && labelText.color != color)
            {
                labelText.color = color;
            }
        }

        private void Awake()
        {
            if (visualRoot == null) visualRoot = transform;
            _baseVisualScale = visualRoot.localScale;
            if (iconRenderer != null) _glyphOrigin = iconRenderer.transform.localPosition;
            CaptureLabelColor();
            SpatialFontUtility.ApplyChineseFont(labelText);
            if (tooltipRoot != null)
            {
                foreach (Text t in tooltipRoot.GetComponentsInChildren<Text>(true))
                {
                    SpatialFontUtility.ApplyChineseFont(t);
                }
                tooltipRoot.SetActive(false);
            }
            EnsureMaterialInstance();
            UpdateVisuals();
        }

        private void Update()
        {
            if (!_hovered && _hoverLerp == 0f && _pressTimer == 0f && _press == 0f && _scaleFactor == 1f) return;
            float dt = Time.unscaledDeltaTime;
            if (_hovered && tooltipRoot != null && !tooltipRoot.activeSelf)
            {
                _dwell += dt;
                if (_dwell >= .32f) tooltipRoot.SetActive(true);
            }
            float previousPress = _press;
            _pressTimer = Mathf.Max(0f, _pressTimer - dt);
            _press = Mathf.MoveTowards(_press, _pressTimer > 0f ? 1f : 0f, dt / (_pressTimer > 0f ? .045f : .135f));
            float nextHover = Mathf.MoveTowards(_hoverLerp, _hovered ? 1f : 0f, dt / (playerStyle ? .15f : (_hovered ? .105f : .16f)));
            bool dirty = nextHover != _hoverLerp || previousPress != _press;
            _hoverLerp = nextHover;
            Vector2 target = ReducedMotion ? new Vector2(.5f, .5f) : _targetContact;
            if (_hovered && (_contact - target).sqrMagnitude > .000004f)
            {
                _contact = Vector2.Lerp(_contact, target, 1f - Mathf.Exp(-32f * dt));
                dirty = true;
            }
            float lift = ReducedMotion || keepTextStationary ? 0f : Mathf.SmoothStep(0f, 1f, _hoverLerp);
            float dip = ReducedMotion || keepTextStationary ? 0f : _press;
            float scale = 1f + (railStyle ? .1f : playerStyle ? 0f : .036f) * lift - .072f * dip;
            if (iconRenderer != null)
            {
                Vector3 position = _glyphOrigin + Vector3.forward * (.0010f * dip - .0012f * lift);
                if (!iconRenderer.transform.localPosition.Equals(position)) iconRenderer.transform.localPosition = position;
            }
            if (visualRoot != null && visualRoot != transform && _scaleFactor != scale)
            {
                _scaleFactor = scale;
                visualRoot.localScale = _baseVisualScale * scale;
            }
            if (dirty) ApplyTintColor();
        }

        private void EnsureMaterialInstance()
        {
            if (_instanceMat == null && glassRenderer != null && glassRenderer.sharedMaterial != null)
            {
                _instanceMat = new Material(glassRenderer.sharedMaterial);
                _instanceMat.SetFloat(PropAspectRatio, pillAspectRatio);
                _instanceMat.SetFloat(PropCornerRadius, pillCornerRadius);
                _instanceMat.SetFloat(PropBorderWidth, borderWidthOverride);
                if (renderQueueOverride > 0)
                {
                    _instanceMat.renderQueue = renderQueueOverride;
                }
                string shName = _instanceMat.shader != null ? _instanceMat.shader.name : string.Empty;
                bool isSpatialGlass = string.Equals(shName, "PhotonVR/SpatialGlass", StringComparison.Ordinal)
                    || string.Equals(shName, "PhotonVR/SpatialModalGlass", StringComparison.Ordinal);
                bool hasBackdrop = _instanceMat.HasProperty(PropUseBackdrop) && _instanceMat.GetFloat(PropUseBackdrop) >= 0.5f;
                bool hasPlayDome = _instanceMat.HasProperty(PropPlayDome) && _instanceMat.GetFloat(PropPlayDome) >= 0.5f;
                _canCullTransparentPlate = isSpatialGlass && !hasBackdrop && !hasPlayDome;
                glassRenderer.sharedMaterial = _instanceMat;
            }
            if (_iconInstanceMat == null && iconRenderer != null && iconRenderer.sharedMaterial != null)
            {
                _iconInstanceMat = new Material(iconRenderer.sharedMaterial);
                if (iconId >= 0) _iconInstanceMat.SetFloat(PropIconId, iconId);
                iconRenderer.sharedMaterial = _iconInstanceMat;
            }
        }

        public void SetContactPoint(Vector3 worldPoint)
        {
            if (!_interactable || glassRenderer == null || ReducedMotion) return;
            Vector3 p = glassRenderer.transform.InverseTransformPoint(worldPoint);
            _targetContact = new Vector2(Mathf.Clamp01(.5f + p.x), Mathf.Clamp01(.5f + p.y));
            if (_hoverLerp == 0f) _contact = _targetContact;
        }

        public void SetHovered(bool hovered)
        {
            hovered &= _interactable;
            if (_hovered == hovered) return;
            _hovered = hovered;
            _dwell = 0f;
            if (tooltipRoot != null) tooltipRoot.SetActive(false);
        }

        private void ResetContact()
        {
            SetHovered(false);
            _press = _pressTimer = _hoverLerp = 0f;
            _scaleFactor = 1f;
            if (iconRenderer != null) iconRenderer.transform.localPosition = _glyphOrigin;
            if (visualRoot != null && visualRoot != transform) visualRoot.localScale = _baseVisualScale;
            ApplyTintColor();
        }

        private void OnDisable() => ResetContact();

        public void TriggerClick()
        {
            if (!_interactable) return;
            _pressTimer = UiMotion.Press;
            if (Clicked != null) Clicked();
        }

        private void UpdateVisuals()
        {
            EnsureMaterialInstance();
            ApplyTintColor();
            if (_iconInstanceMat != null)
            {
                if (iconId >= 0) _iconInstanceMat.SetFloat(PropIconId, iconId);
                _iconInstanceMat.SetFloat(PropIconFilled, (_active && toggleIconFillOnActive) ? 1f : 0f);
                Color ic = _active ? activeIconColor : normalIconColor;
                if (!_interactable) ic = disabledLabelColor;
                _iconInstanceMat.SetColor(PropIconColor, ic);
            }
        }

        private void ApplyTintColor()
        {
            if (_instanceMat == null) return;
            bool showActiveFill = _active && !suppressActiveBackground;
            Color baseTint = showActiveFill ? activeTint : normalTint;
            Color targetTint = Color.Lerp(baseTint, hoverTint, showActiveFill ? (_hoverLerp * 0.35f) : _hoverLerp);
            if (playerStyle) targetTint = Color.Lerp(baseTint, hoverTint, _hoverLerp);
            if (!_interactable) targetTint = disabledTint;
            _instanceMat.SetColor(PropTintColor, targetTint);

            _instanceMat.SetVector(PropContact, new Vector4(_contact.x, _contact.y, playerStyle ? 0f : _hoverLerp, _press));
            float baseRim = showActiveFill ? .40f : .20f;
            float rimAlpha = borderWidthOverride > 0.0005f ? Mathf.Min(.72f, baseRim + .28f * _hoverLerp) : 0f;
            _instanceMat.SetColor(PropRimColor, UiColor.WithAlpha(UiColor.Rim, rimAlpha));

            if (_canCullTransparentPlate && glassRenderer != null)
            {
                bool plateVisible = rimAlpha > 0.0001f || targetTint.a > 0.0001f || _hoverLerp > 0.0001f || _press > 0.0001f;
                if (glassRenderer.enabled != plateVisible) glassRenderer.enabled = plateVisible;
            }
        }

        private void OnDestroy()
        {
            if (_instanceMat != null)
            {
                if (Application.isPlaying) Destroy(_instanceMat);
                else DestroyImmediate(_instanceMat);
                _instanceMat = null;
            }
            if (_iconInstanceMat != null)
            {
                if (Application.isPlaying) Destroy(_iconInstanceMat);
                else DestroyImmediate(_iconInstanceMat);
                _iconInstanceMat = null;
            }
        }
    }
}
