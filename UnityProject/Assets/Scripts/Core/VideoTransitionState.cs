using System;

namespace PhotonVR.Core
{
    public enum VideoTransitionPhase
    {
        Idle = 0,
        WaitingForFirstFrame = 1,
        Animating = 2
    }

    /// <summary>
    /// Pure C# video switch transition state machine.
    /// - Strictly isolates monotonic RequestId so rapid reverse switches never flash old frames or jump back.
    /// - Legacy mode (ImmediateCardSwipe = false, default for existing unit tests): holds outgoing snapshot until
    ///   first frame arrives, shows subtle loader after 300ms, then runs 240ms smooth directional glide + cross-fade.
    /// - Real Douyin Spatial Swipe mode (ImmediateCardSwipe = true, active in SpatialScreenController):
    ///   Slide both cards on a common track. Decoder readiness controls opacity independently of motion.
    /// </summary>
    public sealed class VideoTransitionState
    {
        public const float NormalDurationSeconds = 0.24f;
        public const float ReducedMotionDurationSeconds = 0.09f;
        public const float SubtleLoaderDelaySeconds = 0.30f;
        public const float SlideFractionOfHeight = 0.18f;
        public const float WaitGlideFractionOfHeight = 0.055f;

        // Real Douyin-style immediate card swipe tuning
        public const float ImmediateSwipeDurationSeconds = 0.28f;
        public const float ImmediateRevealDurationSeconds = 0.16f;
        public const float ImmediateSwipeSlideFraction = 1.025f;

        private float _waitExitOffsetFrac;
        private float _waitExitScale = 1f;
        private float _waitExitAlpha = 1f;
        private float _waitExitDepthMeters;

        private float _swipeProgress;
        private float _dragStart;
        private float _launchSlope;
        private float _travelDuration;
        private float _revealProgress;
        private bool _targetReady;
        private float _placeholderAlphaAtReveal;
        private float _initialPlaceholderAlpha;

        public VideoTransitionPhase Phase { get; private set; }
        public long ActiveRequestId { get; private set; }
        public int Direction { get; private set; } // +1 = Next (slide up), -1 = Previous (slide down), 0 = Fade only
        public bool ReducedMotion { get; set; }
        public bool ImmediateCardSwipe { get; set; }
        public bool HasSnapshot { get; private set; }
        public float WaitElapsedSeconds { get; private set; }
        public float AnimProgress { get; private set; } // 0..1
        public float SwipeProgress { get { return _swipeProgress; } }

        public float OutgoingAlpha { get; private set; }
        public float IncomingAlpha { get; private set; }
        public float IncomingPlaceholderAlpha { get; private set; }
        public float OutgoingOffsetFrac { get; private set; }
        public float IncomingOffsetFrac { get; private set; }
        public float OutgoingScale { get; private set; }
        public float IncomingScale { get; private set; }
        public float OutgoingDepthOffsetMeters { get; private set; }
        public float IncomingDepthOffsetMeters { get; private set; }

        public bool ShouldShowSubtleLoader
        {
            get
            {
                if (Phase != VideoTransitionPhase.WaitingForFirstFrame) return false;
                if (ImmediateCardSwipe && !ReducedMotion && Direction != 0)
                {
                    return WaitElapsedSeconds >= SubtleLoaderDelaySeconds;
                }
                return WaitElapsedSeconds >= SubtleLoaderDelaySeconds;
            }
        }

        public VideoTransitionState()
        {
            Phase = VideoTransitionPhase.Idle;
            OutgoingAlpha = 0f;
            IncomingAlpha = 1f;
            IncomingPlaceholderAlpha = 0f;
            OutgoingScale = 1f;
            IncomingScale = 1f;
        }

        public void BeginSwitch(long requestId, int direction, bool capturedSnapshot)
        {
            float prevPlaceholderAlpha = Phase != VideoTransitionPhase.Idle ? IncomingPlaceholderAlpha : 0f;
            bool preservePlaceholder = ImmediateCardSwipe && !capturedSnapshot && prevPlaceholderAlpha > 0.1f;

            ActiveRequestId = requestId;
            Direction = Math.Max(-1, Math.Min(1, direction));
            HasSnapshot = capturedSnapshot;
            WaitElapsedSeconds = 0f;
            AnimProgress = 0f;
            _swipeProgress = _dragStart = 0f;
            _launchSlope = .75f;
            _travelDuration = ImmediateSwipeDurationSeconds;
            _revealProgress = 0f;
            _targetReady = false;
            _placeholderAlphaAtReveal = 0f;
            _initialPlaceholderAlpha = preservePlaceholder ? Math.Max(0f, Math.Min(1f, prevPlaceholderAlpha)) : 0f;
            Phase = VideoTransitionPhase.WaitingForFirstFrame;

            _waitExitOffsetFrac = 0f;
            _waitExitScale = 1f;
            _waitExitAlpha = capturedSnapshot ? 1f : 0f;
            _waitExitDepthMeters = 0f;

            OutgoingAlpha = _waitExitAlpha;
            IncomingAlpha = 0f;
            IncomingPlaceholderAlpha = _initialPlaceholderAlpha;
            OutgoingOffsetFrac = 0f;
            IncomingOffsetFrac = (ImmediateCardSwipe && !ReducedMotion && Direction != 0)
                ? (-Direction * ImmediateSwipeSlideFraction)
                : 0f;
            OutgoingScale = 1f;
            IncomingScale = (ImmediateCardSwipe && !ReducedMotion && Direction != 0) ? 0.94f : 1f;
            OutgoingDepthOffsetMeters = 0f;
            IncomingDepthOffsetMeters = (ImmediateCardSwipe && !ReducedMotion && Direction != 0) ? 0.06f : 0f;
        }

        public bool NotifyTargetFirstFrameReady(long requestId)
        {
            if (Phase != VideoTransitionPhase.WaitingForFirstFrame || requestId != ActiveRequestId)
            {
                return false; // Strictly discard stale or mismatched frames!
            }
            _targetReady = true;
            _revealProgress = 0f;
            _placeholderAlphaAtReveal = IncomingPlaceholderAlpha;

            _waitExitOffsetFrac = OutgoingOffsetFrac;
            _waitExitScale = OutgoingScale;
            _waitExitAlpha = OutgoingAlpha;
            _waitExitDepthMeters = OutgoingDepthOffsetMeters;

            Phase = VideoTransitionPhase.Animating;
            AnimProgress = 0f;
            if (ImmediateCardSwipe && !ReducedMotion && Direction != 0)
            {
                UpdateImmediateSwipeOutputs();
            }
            else
            {
                UpdateAnimationOutputs();
            }
            return true;
        }

        public void Tick(float deltaTime)
        {
            float dt = Math.Max(0f, deltaTime);
            if (Phase == VideoTransitionPhase.Idle) return;

            if (ImmediateCardSwipe && !ReducedMotion && Direction != 0)
            {
                TickImmediateSwipe(dt);
                return;
            }

            if (Phase == VideoTransitionPhase.WaitingForFirstFrame)
            {
                WaitElapsedSeconds += dt;
                UpdateWaitingGlide();
                return;
            }

            if (Phase == VideoTransitionPhase.Animating)
            {
                float dur = ReducedMotion ? ReducedMotionDurationSeconds : NormalDurationSeconds;
                AnimProgress += dt / Math.Max(0.02f, dur);
                if (AnimProgress >= 1f)
                {
                    FinishToIdle();
                    return;
                }
                UpdateAnimationOutputs();
            }
        }

        public void CancelToLive()
        {
            FinishToIdle();
        }

        private void FinishToIdle()
        {
            Phase = VideoTransitionPhase.Idle;
            HasSnapshot = false;
            _targetReady = true;
            WaitElapsedSeconds = 0f;
            AnimProgress = 1f;
            _swipeProgress = 1f;
            _revealProgress = 1f;
            _initialPlaceholderAlpha = 0f;
            _placeholderAlphaAtReveal = 0f;
            OutgoingAlpha = 0f;
            IncomingAlpha = 1f;
            IncomingPlaceholderAlpha = 0f;
            OutgoingOffsetFrac = 0f;
            IncomingOffsetFrac = 0f;
            OutgoingScale = 1f;
            IncomingScale = 1f;
            OutgoingDepthOffsetMeters = 0f;
            IncomingDepthOffsetMeters = 0f;
        }

        public void ContinueDrag(float heightFraction, float releaseSpeed = 0f)
        {
            if (heightFraction <= 0 || !ImmediateCardSwipe || ReducedMotion || Direction == 0 ||
                Phase != VideoTransitionPhase.WaitingForFirstFrame) return;
            _dragStart = Math.Min(.42f, heightFraction) / ImmediateSwipeSlideFraction;
            // Velocity is expressed in displayed screen heights per second, along the switch direction.
            float speed = Math.Max(0f, Math.Min(4.3f, releaseSpeed));
            _travelDuration = Math.Max(.165f, ImmediateSwipeDurationSeconds * (1f - _dragStart * .55f) - .014f * speed);
            _launchSlope = speed * _travelDuration / (ImmediateSwipeSlideFraction * (1f - _dragStart));
            UpdateImmediateSwipeOutputs();
        }

        private void TickImmediateSwipe(float dt)
        {
            if (!_targetReady)
            {
                WaitElapsedSeconds += dt;
            }
            else
            {
                _revealProgress = Math.Min(1f, _revealProgress + dt / ImmediateRevealDurationSeconds);
            }

            _swipeProgress = Math.Min(1f, _swipeProgress + dt / _travelDuration);
            AnimProgress = _targetReady ? Math.Min(_swipeProgress, _revealProgress) : _swipeProgress;

            if (_targetReady && _swipeProgress >= 1f && _revealProgress >= 1f)
            {
                FinishToIdle();
                return;
            }
            UpdateImmediateSwipeOutputs();
        }

        private void UpdateImmediateSwipeOutputs()
        {
            float p = Math.Max(0f, Math.Min(1f, _swipeProgress));
            // Hermite interpolation matches the hand velocity at release and comes to rest on landing.
            float ease = p * (_launchSlope + p * (3f - 2f * _launchSlope + (_launchSlope - 2f) * p));
            float slideEased = _dragStart + (1f-_dragStart)*ease;

            // Outgoing card glides cleanly off-screen and dissolves away immediately (zero frozen wait!)
            OutgoingOffsetFrac = Direction * ImmediateSwipeSlideFraction * slideEased;
            OutgoingScale = 1f - 0.045f * ease;
            OutgoingDepthOffsetMeters = 0.07f * ease;
            OutgoingAlpha = HasSnapshot ? 1f - ease * ease : 0f;

            // Incoming slot (video or sleek frosted loading card) glides smoothly in from opposite direction
            IncomingOffsetFrac = -Direction * ImmediateSwipeSlideFraction * (1f - slideEased);
            IncomingScale = 0.94f + 0.06f * slideEased;
            IncomingDepthOffsetMeters = 0.06f * (1f - slideEased);

            if (!_targetReady)
            {
                IncomingAlpha = 0f;
                // Smoothly fade in the frosted dark placeholder card as it slides into view
                // Avoid a dark flash on preloaded clips. Slow decoders still get a landing surface.
                float phT = Math.Max(0f, Math.Min(1f, (WaitElapsedSeconds - .085f) / .155f));
                float ph = phT * phT * (3f - 2f * phT);
                IncomingPlaceholderAlpha = _initialPlaceholderAlpha + (1f - _initialPlaceholderAlpha) * ph;
            }
            else
            {
                float r = Math.Max(0f, Math.Min(1f, _revealProgress));
                float invR = 1f - r;
                float revealEased = 1f - invR * invR * invR;
                IncomingAlpha = revealEased;
                IncomingPlaceholderAlpha = _placeholderAlphaAtReveal * (1f - revealEased);
            }
        }

        private void UpdateWaitingGlide()
        {
            if (ImmediateCardSwipe && (ReducedMotion || Direction == 0))
            {
                float phT = Math.Max(0f, Math.Min(1f, (WaitElapsedSeconds - 0.085f) / 0.155f));
                float ph = phT * phT * (3f - 2f * phT);
                IncomingPlaceholderAlpha = _initialPlaceholderAlpha + (1f - _initialPlaceholderAlpha) * ph;
                OutgoingAlpha = HasSnapshot ? (1f - 0.75f * ph) : 0f;
                OutgoingOffsetFrac = 0f;
                IncomingOffsetFrac = 0f;
                OutgoingScale = 1f;
                IncomingScale = 1f;
                OutgoingDepthOffsetMeters = 0f;
                IncomingDepthOffsetMeters = 0f;
                _swipeProgress = Math.Min(1f, WaitElapsedSeconds / ImmediateSwipeDurationSeconds);
                return;
            }

            if (!HasSnapshot)
            {
                OutgoingAlpha = 0f;
                return;
            }
            if (ReducedMotion || Direction == 0)
            {
                OutgoingAlpha = 1f;
                OutgoingOffsetFrac = 0f;
                OutgoingScale = 1f;
                OutgoingDepthOffsetMeters = 0f;
                return;
            }

            float g = 1f - (float)Math.Exp(-10.5 * WaitElapsedSeconds);
            OutgoingOffsetFrac = Direction * WaitGlideFractionOfHeight * g;
            OutgoingScale = 1f - 0.032f * g;
            OutgoingDepthOffsetMeters = 0.032f * g;
            OutgoingAlpha = 1f - 0.12f * g;
        }

        private void UpdateAnimationOutputs()
        {
            float t = Math.Max(0f, Math.Min(1f, AnimProgress));
            float inv = 1f - t;
            float alphaEased = 1f - inv * inv * inv;
            float motionEased = 1f - inv * inv * inv * inv;

            OutgoingAlpha = HasSnapshot ? (_waitExitAlpha * (1f - alphaEased)) : 0f;
            IncomingAlpha = alphaEased;
            IncomingPlaceholderAlpha = _placeholderAlphaAtReveal * (1f - alphaEased);

            if (ReducedMotion || Direction == 0)
            {
                OutgoingOffsetFrac = 0f;
                IncomingOffsetFrac = 0f;
                OutgoingScale = 1f;
                IncomingScale = 1f;
                OutgoingDepthOffsetMeters = 0f;
                IncomingDepthOffsetMeters = 0f;
                return;
            }

            float targetOutOffset = Direction * (SlideFractionOfHeight + WaitGlideFractionOfHeight);
            OutgoingOffsetFrac = _waitExitOffsetFrac + (targetOutOffset - _waitExitOffsetFrac) * motionEased;
            IncomingOffsetFrac = -Direction * SlideFractionOfHeight * (1f - motionEased);

            OutgoingScale = _waitExitScale + (0.91f - _waitExitScale) * motionEased;
            IncomingScale = 0.94f + 0.06f * motionEased;

            OutgoingDepthOffsetMeters = _waitExitDepthMeters + (0.095f - _waitExitDepthMeters) * motionEased;
            IncomingDepthOffsetMeters = 0.055f * (1f - motionEased);
        }
    }
}
