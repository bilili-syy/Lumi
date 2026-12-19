using UnityEngine;

namespace PhotonVR.Rendering
{
    /// <summary>
    /// R16: Photon-style video edge feather state shared by every SpatialVideoScreen material.
    /// - _PhotonImmersive (0..1) eases to 1 after the HUD auto-hides and back to 0 when it returns,
    ///   widening and softening the feather the way Photon's immersive mode does.
    /// - _PhotonFeatherSoftness (0..1) is the user's "边缘柔化" level (Photon slider, default 1).
    /// Values are shader globals so the live screen, snapshot and transition copies always agree.
    /// </summary>
    public static class PhotonFeatherState
    {
        private static readonly int PropImmersive = Shader.PropertyToID("_PhotonImmersive");
        private static readonly int PropSoftness = Shader.PropertyToID("_PhotonFeatherSoftness");
        private const float TransitionSeconds = 0.4f;

        private static float _target;
        private static float _linear;
        private static float _softness = 1f;
        private static bool _initialized;

        public static float Softness { get { return _softness; } }
        public static float Immersive { get { return Smooth(_linear); } }

        public static void SetImmersiveTarget(bool immersive)
        {
            _target = immersive ? 1f : 0f;
        }

        public static void SetSoftness(float softness)
        {
            _softness = Mathf.Clamp01(softness);
            Shader.SetGlobalFloat(PropSoftness, _softness);
        }

        public static void Tick(float unscaledDeltaTime)
        {
            if (!_initialized)
            {
                _initialized = true;
                _linear = _target;
                Shader.SetGlobalFloat(PropSoftness, _softness);
                Shader.SetGlobalFloat(PropImmersive, Smooth(_linear));
                return;
            }
            if (Mathf.Approximately(_linear, _target)) return;
            _linear = Mathf.MoveTowards(_linear, _target, Mathf.Max(unscaledDeltaTime, 0f) / TransitionSeconds);
            Shader.SetGlobalFloat(PropImmersive, Smooth(_linear));
        }

        private static float Smooth(float t)
        {
            t = Mathf.Clamp01(t);
            return t * t * (3f - 2f * t);
        }
    }
}
