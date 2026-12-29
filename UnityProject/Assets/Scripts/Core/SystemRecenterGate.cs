namespace PhotonVR.Core
{
    // Keep one request through the cooldown. Only an applied pose advances either time limit.
    public sealed class SystemRecenterGate
    {
        private const double QuietSeconds = 0.25;
        private const double RepeatSeconds = 1.0;
        private const float PositionThreshold = 0.03f;
        private const float YawThreshold = 3f;
        private double _lastApplied = double.NegativeInfinity;
        private float _x, _y, _z, _yawDegrees;
        private int _requestFrame, _latestFrame;
        public bool Pending { get; private set; }

        public void Notify(int frame, bool available)
        {
            if (!available)
            {
                Reset();
                return;
            }
            _latestFrame = frame;
            if (Pending) return;
            Pending = true;
            _requestFrame = frame;
        }

        public bool TryConsume(double now, int frame, bool available,
            float x, float y, float z, float yawDegrees)
        {
            if (!available)
            {
                Reset();
                return false;
            }
            if (!Pending || frame == _requestFrame || now < _lastApplied + QuietSeconds) return false;
            // A notification received this frame may only be reflected in the next head pose.
            Pending = _latestFrame == frame;
            _requestFrame = _latestFrame;

            // Square both sides in double precision so Mono and .NET agree at exactly 0.03f.
            double dx = (double)x - _x, dy = (double)y - _y, dz = (double)z - _z;
            float yawDelta = System.Math.Abs(yawDegrees - _yawDegrees) % 360f;
            yawDelta = System.Math.Min(yawDelta, 360f - yawDelta);
            if (now < _lastApplied + RepeatSeconds &&
                dx * dx + dy * dy + dz * dz < (double)PositionThreshold * PositionThreshold &&
                yawDelta < YawThreshold) return false;

            Pending = false;
            _lastApplied = now;
            _x = x;
            _y = y;
            _z = z;
            _yawDegrees = yawDegrees;
            return true;
        }

        public void Reset()
        {
            Pending = false;
            _lastApplied = double.NegativeInfinity;
        }
    }
}
