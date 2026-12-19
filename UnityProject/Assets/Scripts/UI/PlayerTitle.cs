using UnityEngine;
using UnityEngine.UI;

namespace PhotonVR.UI
{
    // Move the text inside a fixed clipping rect. Only remeasure when the title changes.
    [RequireComponent(typeof(Text))]
    public sealed class PlayerTitle : MonoBehaviour
    {
        [SerializeField] private Text expanded;
        public void Configure(Text detail) => expanded = detail;
        private Text _text;
        private SpatialCrispText _crisp;
        private string _previous;
        private float _travel, _elapsed, _offset;
        private void Awake()
        {
            _text = GetComponent<Text>();
            _crisp = GetComponent<SpatialCrispText>();
        }
        private void OnEnable() => _previous = null;

        private void LateUpdate()
        {
            var rect = _text.rectTransform;
            if (_previous != _text.text)
            {
                _previous = _text.text;
                if (expanded != null) expanded.text = _previous;
                _elapsed = _offset = 0;
                float available = ((RectTransform)rect.parent).rect.width - 32;
                float measured = _crisp != null ? _crisp.GetPreferredWidth() : _text.preferredWidth;
                float width = Mathf.Max(available, measured + 4);
                rect.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, width);
                rect.anchoredPosition = new Vector2(16,0);
                _travel = width - available;
            }
            if (_travel <= 0) return;
            const float speed = 96;
            _elapsed = SpatialGlassButton.ReducedMotion ? 0 :
                Mathf.Repeat(_elapsed + Time.unscaledDeltaTime, _travel / speed + 3f);
            float offset = Mathf.Clamp((_elapsed-1.5f)*speed, 0, _travel);
            // Keep the clipped canvas static during the holds and when motion is disabled.
            if (offset == _offset) return;
            _offset = offset;
            rect.anchoredPosition = new Vector2(16-offset,0);
        }
    }
}
