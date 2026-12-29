using PhotonVR.Core;
using UnityEngine;

namespace PhotonVR.UI
{
    /// <summary>
    /// Round 3 Stage C subtle L-bracket corner resize handle matching docs/quest3-window-preview.png.
    /// - Strictly invisible (alpha = 0) at rest so Round 2 video edge feathering stays 100% pure!
    /// - Fades in cleanly ONLY on corner hover/proximity, active resize, or initial onboarding hint.
    /// </summary>
    [RequireComponent(typeof(BoxCollider))]
    public sealed class SpatialCornerHandle : MonoBehaviour
    {
        [SerializeField] private WindowCornerKind cornerKind;
        [SerializeField] private MeshRenderer[] armRenderers;

        private Material _matInstance;
        private float _currentAlpha;
        private float _targetAlpha;
        private bool _hovered;
        private bool _dragging;

        public WindowCornerKind CornerKind { get { return cornerKind; } }
        public bool IsHovered { get { return _hovered; } }
        public bool IsDragging { get { return _dragging; } }

        public void Configure(WindowCornerKind kind, MeshRenderer[] arms)
        {
            cornerKind = kind;
            armRenderers = arms;
        }

        private void Awake()
        {
            if (armRenderers != null && armRenderers.Length > 0 && armRenderers[0] != null)
            {
                _matInstance = new Material(armRenderers[0].sharedMaterial);
                for (int i = 0; i < armRenderers.Length; i++)
                {
                    if (armRenderers[i] != null) armRenderers[i].sharedMaterial = _matInstance;
                }
            }
            ApplyAlpha(0f);
        }

        public void SetInteractionState(bool hovered, bool dragging, bool groupHintVisible)
        {
            _hovered = hovered;
            _dragging = dragging;
            if (dragging) _targetAlpha = 1.0f;
            else if (hovered) _targetAlpha = 0.92f;
            else if (groupHintVisible) _targetAlpha = 0.55f;
            else _targetAlpha = 0.0f;
        }

        private void Update()
        {
            if (Mathf.Abs(_currentAlpha - _targetAlpha) > 0.004f)
            {
                float speed = _targetAlpha > _currentAlpha ? 14f : 9f;
                _currentAlpha = Mathf.Lerp(_currentAlpha, _targetAlpha, 1f - Mathf.Exp(-speed * Time.unscaledDeltaTime));
                if (Mathf.Abs(_currentAlpha - _targetAlpha) <= 0.005f) _currentAlpha = _targetAlpha;
                ApplyAlpha(_currentAlpha);
            }
        }

        private void ApplyAlpha(float a)
        {
            _currentAlpha = a;
            bool vis = a > 0.01f;
            if (armRenderers != null)
            {
                for (int i = 0; i < armRenderers.Length; i++)
                {
                    if (armRenderers[i] != null) armRenderers[i].enabled = vis;
                }
            }
            if (_matInstance != null)
            {
                Color c = _dragging
                    ? UiColor.WithAlpha(UiColor.PrimaryHover, a)
                    : UiColor.WithAlpha(UiColor.TextPrimary, a);
                if (_matInstance.HasProperty("_TintColor")) _matInstance.SetColor("_TintColor", c);
                else _matInstance.color = c;
            }
        }

        private void OnDisable()
        {
            SetInteractionState(false, false, false);
            ApplyAlpha(0f);
        }

        private void OnDestroy()
        {
            if (_matInstance != null)
            {
                Destroy(_matInstance);
                _matInstance = null;
            }
        }
    }
}
