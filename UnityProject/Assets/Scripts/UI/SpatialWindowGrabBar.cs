using UnityEngine;

namespace PhotonVR.UI
{
    /// <summary>
    /// Signature visionOS / Photon bottom drag handle bar:
    /// Lets the user grab and freely reposition the entire world-locked floating screen in 3D space.
    /// Supports pushing/pulling depth smoothly with thumbstick while dragging.
    /// </summary>
    [RequireComponent(typeof(BoxCollider))]
    public sealed class SpatialWindowGrabBar : MonoBehaviour
    {
        [SerializeField] private Transform targetWindowRoot;
        [SerializeField] private MeshRenderer barRenderer;

        private Material _instanceMat;
        private bool _dragging;
        private bool _hovered;
        private float _dragDistance;
        private Vector3 _dragOffset;
        private Vector3 _baseScale;

        public bool IsDragging { get { return _dragging; } }

        public void Configure(Transform windowRoot, MeshRenderer rendererComp)
        {
            targetWindowRoot = windowRoot;
            barRenderer = rendererComp;
            _baseScale = transform.localScale;
        }

        private void Awake()
        {
            _baseScale = transform.localScale;
            EnsureMat();
            UpdateVisual();
        }

        private void EnsureMat()
        {
            if (_instanceMat != null || barRenderer == null) return;
            _instanceMat = new Material(barRenderer.sharedMaterial);
            barRenderer.sharedMaterial = _instanceMat;
        }

        public void SetHovered(bool hovered)
        {
            if (_hovered == hovered) return;
            _hovered = hovered;
            UpdateVisual();
        }

        public void BeginDrag(Ray pointerRay, float hitDistance)
        {
            if (targetWindowRoot == null) return;
            var docked = targetWindowRoot.GetComponentInChildren<PhotonVR.Rendering.SpatialScreenController>();
            if (docked != null && docked.IsDocked) return; // R17: wall-mounted screen stays put
            _dragging = true;
            _dragDistance = Mathf.Clamp(hitDistance, 0.9f, 5.5f);
            Vector3 grabPoint = pointerRay.GetPoint(_dragDistance);
            _dragOffset = targetWindowRoot.position - grabPoint;
            UpdateVisual();
        }

        public void AdjustDragDistance(float deltaMeters)
        {
            if (!_dragging) return;
            _dragDistance = Mathf.Clamp(_dragDistance + deltaMeters, 0.9f, 5.5f);
        }

        public void UpdateDrag(Ray pointerRay, Transform headTransform)
        {
            if (!_dragging || targetWindowRoot == null) return;
            Vector3 nextPos = pointerRay.GetPoint(_dragDistance) + _dragOffset;
            targetWindowRoot.position = Vector3.Lerp(targetWindowRoot.position, nextPos, 1f - Mathf.Exp(-18f * Time.unscaledDeltaTime));

            if (headTransform != null)
            {
                Vector3 toWindow = targetWindowRoot.position - headTransform.position;
                toWindow.y *= 0.28f; // Gentle ergonomic facing while keeping horizon upright
                if (toWindow.sqrMagnitude > 0.01f)
                {
                    Quaternion targetRot = Quaternion.LookRotation(toWindow.normalized, Vector3.up);
                    targetWindowRoot.rotation = Quaternion.Slerp(targetWindowRoot.rotation, targetRot, 1f - Mathf.Exp(-14f * Time.unscaledDeltaTime));
                }
            }
        }

        public void EndDrag()
        {
            _dragging = false;
            UpdateVisual();
        }

        private void UpdateVisual()
        {
            EnsureMat();
            if (_instanceMat != null)
            {
                Color c = _dragging
                    ? UiColor.PrimaryHover
                    : (_hovered ? UiColor.TextPrimary : UiColor.WithAlpha(UiColor.TextPrimary, 13f/255f));
                if (_instanceMat.HasProperty("_TintColor"))
                {
                    _instanceMat.SetColor("_TintColor", c);
                }
                else
                {
                    _instanceMat.color = c;
                }
            }
            if (_baseScale.sqrMagnitude > 0.0001f)
            {
                float sx = _dragging ? 1.12f : (_hovered ? 1.07f : 1.0f);
                float sy = _dragging ? 1.25f : (_hovered ? 1.15f : 1.0f);
                transform.localScale = new Vector3(_baseScale.x * sx, _baseScale.y * sy, _baseScale.z);
            }
        }

        private void OnDestroy()
        {
            if (_instanceMat != null)
            {
                Destroy(_instanceMat);
                _instanceMat = null;
            }
        }
    }
}
