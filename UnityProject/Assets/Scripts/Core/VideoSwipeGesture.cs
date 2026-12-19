using System;

namespace PhotonVR.Core
{
    // Samples are expressed in screen heights, so the same gesture works on every screen size.
    public sealed class VideoSwipeGesture
    {
        private bool _vertical;
        private float _lastY, _speed;
        private double _time;
        public float Offset { get; private set; }
        public float Velocity { get; private set; }
        public bool IsTap { get; private set; }

        public void Begin(double time)
        {
            _time = time;
            _lastY = _speed = Offset = Velocity = 0;
            _vertical = false;
            IsTap = true;
        }

        public int Sample(float x, float y, double time)
        {
            float travel = Math.Abs(y);
            if (x*x + y*y >= .024f * .024f) IsTap = false;
            double dt = time - _time;
            if (dt > .1) _speed = 0;
            else if (dt > 0)
            {
                float instant = Math.Max(-5f, Math.Min(5f, (float)((y - _lastY) / dt)));
                if (instant * _speed < 0 && Math.Abs(instant) > .4f) _speed = 0;
                _speed += (instant - _speed) * (float)(1 - Math.Exp(-dt * 25));
            }
            _lastY = y;
            _time = time;
            // Once a vertical drag starts, small lateral wrist motion should not reset the preview.
            if (!_vertical && travel > .018f && travel > Math.Abs(x)*1.22f) _vertical = true;
            if (!_vertical) return 0;
            int direction = y > 0 ? 1 : -1;
            float distance = Math.Max(0, travel - .018f) * .86f;
            // Ease into the limit rather than stopping abruptly at 42%.
            float rubber = 1f / (1f + Math.Max(0, distance - .32f) * 10f);
            Offset = direction * (distance <= .32f ? distance : .42f - .1f * rubber);
            Velocity = distance > 0 ? _speed * .86f * rubber * rubber : 0f;
            if (travel < Math.Abs(x) * .85f) return 0;
            return travel >= .18f || (travel >= .068f && direction * _speed > 1.12f) ? direction : 0;
        }
    }
}
