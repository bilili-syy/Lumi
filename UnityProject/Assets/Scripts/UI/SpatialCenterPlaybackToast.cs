using UnityEngine;

namespace PhotonVR.UI
{
    [RequireComponent(typeof(MeshRenderer))]
    public sealed class SpatialCenterPlaybackToast : MonoBehaviour
    {
        private static readonly int StateId = Shader.PropertyToID("_BadgeState");
        private MaterialPropertyBlock _block;
        private Renderer _renderer;
        private float _start, _diameter;
        private bool _paused;
        public bool IsVisible => gameObject.activeInHierarchy;

        public void Show(bool paused, float screenHeight)
        {
            if (_renderer == null) _renderer = GetComponent<MeshRenderer>();
            if (_block == null) _block = new MaterialPropertyBlock();
            _paused = paused;
            _diameter = Mathf.Clamp(screenHeight * .17f, .08f, .32f);
            _start = Time.unscaledTime;
            gameObject.SetActive(true);
            Update();
        }

        private void Update()
        {
            float t = (Time.unscaledTime - _start) / .55f;
            if (t >= 1f)
            {
                gameObject.SetActive(false);
                return;
            }
            float scale = Mathf.SmoothStep(.85f, 1.05f, t * 2.2f);
            transform.localScale = Vector3.one * (_diameter * scale);
            float alpha = 1f - Mathf.SmoothStep(0f, 1f, (t - .34f) / .66f);
            _block.SetVector(StateId, new Vector4(_paused ? 1f : 0f, alpha, 0f, 0f));
            _renderer.SetPropertyBlock(_block);
        }
    }
}
