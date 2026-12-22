using System;

namespace PhotonVR.Core
{
    /// <summary>Virtual scenery gain, independent of video brightness and passthrough dimming.</summary>
    public sealed class EnvironmentExposureState
    {
        public const int DefaultPercent = 70;
        public const int MinPercent = 20;
        public const int MaxPercent = 100;
        public const float DimFactor = 0.40f;
        public const float DimSeconds = 1.5f;
        public const float RestoreSeconds = 0.6f;

        private int _savedPercent = DefaultPercent;
        private int? _preview;
        private float _from = 1f;
        private float _target = 1f;
        private double _elapsed;
        private float _factor = 1f;
        private bool _bypass;

        public int BrightnessPercent { get { return _preview ?? _savedPercent; } }
        public float PlaybackDimFactor { get { return _factor; } }
        public float EffectiveExposure { get { return _bypass ? 1f : BrightnessPercent / 100f * _factor; } }

        public static int ClampPercent(int percent)
        {
            return Math.Max(MinPercent, Math.Min(MaxPercent, percent));
        }

        public void SetBrightness(int percent)
        {
            _savedPercent = ClampPercent(percent);
            _preview = null;
        }

        public void PreviewBrightness(int percent) { _preview = ClampPercent(percent); }
        public void CancelPreview() { _preview = null; }
        public void ResetBrightness() { SetBrightness(DefaultPercent); }

        public float Tick(float seconds, bool playing, bool hudVisible, bool panelOpen, bool isMr, bool panoramaActive)
        {
            _bypass = isMr || panoramaActive;
            if (_bypass)
            {
                _from = _target = _factor = 1f;
                _elapsed = 0;
                return 1f;
            }

            bool dim = playing && !hudVisible && !panelOpen && !_preview.HasValue;
            float target = dim ? DimFactor : 1f;
            if (target != _target)
            {
                // Reverse from the current frame, even if the previous fade never finished.
                _from = _factor;
                _target = target;
                _elapsed = 0;
            }
            if (_factor != target && seconds > 0f)
            {
                _elapsed += seconds;
                float t = (float)(_elapsed / (dim ? DimSeconds : RestoreSeconds));
                _factor = t >= 1f ? target : _from + (target - _from) * t * t * (3f - 2f * t);
            }
            return EffectiveExposure;
        }
    }
}
