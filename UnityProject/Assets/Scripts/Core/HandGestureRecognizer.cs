using System;

namespace PhotonVR.Core
{
    /// <summary>
    /// Pure C# zero-GC state machine for head-relative XR hand gestures:
    /// 1. Air Flick Up (open palm) -> NextVideo
    /// 2. Air Flick Down (open palm) -> PreviousVideo
    /// 3. Palm Stop Hold (open palm facing forward, fingers up, steady) -> TogglePlayPause
    /// Includes shared global cooldown, per-hand recoil suppression, cross-hand shared palm-hold latch,
    /// symmetric dual-hand frame evaluation, timestamp regression guards, and clean state reset.
    /// </summary>
    public sealed class HandGestureRecognizer
    {
        private const int TrajectoryCapacity = 64;

        private struct TrajectorySample
        {
            public double Timestamp;
            public HandVec3 Position;
            public float VelocityY;
        }

        private struct PreparedHandStep
        {
            public bool ReadyToEvaluate;
            public bool HadLongGap;
            public float Dt;
            public float InstSpeed;
            public float InstVy;
            public bool IsContinuous;
            public bool PoseOk;
        }

        private sealed class HandState
        {
            public readonly TrajectorySample[] Buffer = new TrajectorySample[TrajectoryCapacity];
            public int Head;
            public int Count;

            public bool HasPrevSample;
            public double PrevTimestamp;
            public HandVec3 PrevPosition;
            public double LastTrackedTimestamp;
            public bool LastFrameWasOpenPalm;

            // Recoil suppression after a flick (+1 after Up, -1 after Down, 0 idle)
            public int RecoilSuppressedDirection;
            public double RecoilStartedTimestamp = double.NegativeInfinity;
            public float RecoilStillAccumSeconds;

            // Palm Stop Hold per-hand tracking
            public float PalmHoldAccumSeconds;
            public bool PrevPalmHoldReady;
            public bool LastFramePalmPoseOk;

            public void ClearTrajectory()
            {
                Head = 0;
                Count = 0;
            }

            public void PushSample(double timestamp, HandVec3 position, float velocityY)
            {
                if (Count < TrajectoryCapacity)
                {
                    int writeIdx = (Head + Count) % TrajectoryCapacity;
                    Buffer[writeIdx].Timestamp = timestamp;
                    Buffer[writeIdx].Position = position;
                    Buffer[writeIdx].VelocityY = velocityY;
                    Count++;
                }
                else
                {
                    Buffer[Head].Timestamp = timestamp;
                    Buffer[Head].Position = position;
                    Buffer[Head].VelocityY = velocityY;
                    Head = (Head + 1) % TrajectoryCapacity;
                }
            }

            public TrajectorySample GetAt(int logicalIndex)
            {
                return Buffer[(Head + logicalIndex) % TrajectoryCapacity];
            }

            public void PruneOlderThan(double minTimestamp)
            {
                while (Count > 0 && Buffer[Head].Timestamp < minTimestamp)
                {
                    Head = (Head + 1) % TrajectoryCapacity;
                    Count--;
                }
            }

            public void ResetMotionAndHold()
            {
                ClearTrajectory();
                HasPrevSample = false;
                LastFrameWasOpenPalm = false;
                PalmHoldAccumSeconds = 0f;
                PrevPalmHoldReady = false;
                LastFramePalmPoseOk = false;
                RecoilStillAccumSeconds = 0f;
            }

            public void ResetAll()
            {
                ResetMotionAndHold();
                PrevTimestamp = 0.0;
                PrevPosition = HandVec3.Zero;
                LastTrackedTimestamp = 0.0;
                RecoilSuppressedDirection = 0;
                RecoilStartedTimestamp = double.NegativeInfinity;
            }
        }

        public HandGestureConfig Config { get; private set; }

        private readonly HandState _left = new HandState();
        private readonly HandState _right = new HandState();
        private double _globalCooldownUntil = double.NegativeInfinity;
        private double _lastObservedTimestamp = double.NegativeInfinity;

        // Cross-hand shared latch for Palm Stop Hold (prevents dual-hand sequential toggle)
        private bool _palmHoldGlobalLatched;
        private float _palmHoldGlobalReleaseAccum;
        private double _lastGlobalReleaseTimestamp = double.NegativeInfinity;

        public HandGestureRecognizer(HandGestureConfig config = null)
        {
            Config = config ?? new HandGestureConfig();
        }

        public double GlobalCooldownUntil
        {
            get { return _globalCooldownUntil; }
        }

        public bool IsPalmHoldLatched
        {
            get { return _palmHoldGlobalLatched; }
        }

        public bool IsHandInRecoilSuppression(HandSide side)
        {
            return GetHandState(side).RecoilSuppressedDirection != 0;
        }

        public bool IsHandPalmHoldLatched(HandSide side)
        {
            return _palmHoldGlobalLatched;
        }

        public void Reset()
        {
            _left.ResetAll();
            _right.ResetAll();
            _globalCooldownUntil = double.NegativeInfinity;
            _lastObservedTimestamp = double.NegativeInfinity;
            _palmHoldGlobalLatched = false;
            ClearGlobalReleaseProgress();
        }

        public void ResetHand(HandSide side)
        {
            GetHandState(side).ResetAll();
        }

        /// <summary>
        /// Atomic dual-hand frame evaluation: prepares both hands' latest poses first so cross-hand
        /// Palm Stop Hold release checks are 100% symmetric between left and right hands on boundary frames.
        /// </summary>
        public HandGestureCommand EvaluateFramePair(
            HandPoseFrame leftFrame,
            HandPoseFrame rightFrame,
            bool isSuppressed,
            out HandSide triggeredSide)
        {
            triggeredSide = HandSide.Left;
            leftFrame.Side = HandSide.Left;
            rightFrame.Side = HandSide.Right;

            // Atomic dual-hand timestamp regression check BEFORE preparing either hand,
            // so left and right hands always reset and sample symmetrically on the regression frame.
            if (IsTimestampRegressed(_left, leftFrame.TimestampSeconds)
                || IsTimestampRegressed(_right, rightFrame.TimestampSeconds))
            {
                HandleTimestampRegression();
            }

            PreparedHandStep leftStep = PrepareHandFrame(_left, leftFrame, isSuppressed, skipRegressionCheck: true);
            PreparedHandStep rightStep = PrepareHandFrame(_right, rightFrame, isSuppressed, skipRegressionCheck: true);

            double pairTimestamp = leftFrame.TimestampSeconds >= rightFrame.TimestampSeconds
                ? leftFrame.TimestampSeconds
                : rightFrame.TimestampSeconds;
            if (double.IsNegativeInfinity(_lastObservedTimestamp) || pairTimestamp > _lastObservedTimestamp)
            {
                _lastObservedTimestamp = pairTimestamp;
            }

            if (isSuppressed)
            {
                return HandGestureCommand.None;
            }

            if (leftStep.HadLongGap || rightStep.HadLongGap)
            {
                // Long gap already cleared prior release progress; if both palms are released now,
                // start a fresh release anchor at this frame with zero elapsed time.
                if (_palmHoldGlobalLatched && !_left.LastFramePalmPoseOk && !_right.LastFramePalmPoseOk)
                {
                    _lastGlobalReleaseTimestamp = pairTimestamp;
                }
            }
            else
            {
                UpdateGlobalPalmHoldRelease(pairTimestamp);
            }

            // 1. Update per-hand recoil suppression
            if (leftStep.ReadyToEvaluate)
            {
                UpdateRecoilSuppression(_left, leftFrame.TimestampSeconds, leftStep.Dt, leftStep.InstSpeed, leftStep.IsContinuous);
            }
            if (rightStep.ReadyToEvaluate)
            {
                UpdateRecoilSuppression(_right, rightFrame.TimestampSeconds, rightStep.Dt, rightStep.InstSpeed, rightStep.IsContinuous);
            }

            // 2. Evaluate Palm Stop Hold symmetrically using already-resolved global latch state
            if (leftStep.ReadyToEvaluate)
            {
                HandGestureCommand leftHold = EvaluatePalmHoldCore(_left, leftFrame.TimestampSeconds, leftStep.Dt, leftStep.InstSpeed, leftStep.IsContinuous, leftStep.PoseOk);
                if (leftHold != HandGestureCommand.None)
                {
                    triggeredSide = HandSide.Left;
                    return leftHold;
                }
            }
            if (rightStep.ReadyToEvaluate)
            {
                HandGestureCommand rightHold = EvaluatePalmHoldCore(_right, rightFrame.TimestampSeconds, rightStep.Dt, rightStep.InstSpeed, rightStep.IsContinuous, rightStep.PoseOk);
                if (rightHold != HandGestureCommand.None)
                {
                    triggeredSide = HandSide.Right;
                    return rightHold;
                }
            }

            // 3. Evaluate Air Flick Up / Down
            if (leftStep.ReadyToEvaluate)
            {
                HandGestureCommand leftFlick = EvaluateAirFlick(_left, leftFrame, leftFrame.TimestampSeconds, leftStep.InstVy, leftStep.IsContinuous);
                if (leftFlick != HandGestureCommand.None)
                {
                    triggeredSide = HandSide.Left;
                    return leftFlick;
                }
            }
            if (rightStep.ReadyToEvaluate)
            {
                HandGestureCommand rightFlick = EvaluateAirFlick(_right, rightFrame, rightFrame.TimestampSeconds, rightStep.InstVy, rightStep.IsContinuous);
                if (rightFlick != HandGestureCommand.None)
                {
                    triggeredSide = HandSide.Right;
                    return rightFlick;
                }
            }

            return HandGestureCommand.None;
        }

        public HandGestureCommand EvaluateFrame(HandPoseFrame frame, bool isSuppressed)
        {
            HandState state = GetHandState(frame.Side);
            double t = frame.TimestampSeconds;

            PreparedHandStep step = PrepareHandFrame(state, frame, isSuppressed);
            if (isSuppressed)
            {
                return HandGestureCommand.None;
            }

            if (step.HadLongGap)
            {
                if (_palmHoldGlobalLatched && !_left.LastFramePalmPoseOk && !_right.LastFramePalmPoseOk)
                {
                    _lastGlobalReleaseTimestamp = t;
                }
                return HandGestureCommand.None;
            }

            UpdateGlobalPalmHoldRelease(t);

            if (!step.ReadyToEvaluate)
            {
                return HandGestureCommand.None;
            }

            // 1. Update Recoil Suppression for this hand
            UpdateRecoilSuppression(state, t, step.Dt, step.InstSpeed, step.IsContinuous);

            // 2. Evaluate Palm Stop Hold (TogglePlayPause)
            HandGestureCommand holdCmd = EvaluatePalmHoldCore(state, t, step.Dt, step.InstSpeed, step.IsContinuous, step.PoseOk);
            if (holdCmd != HandGestureCommand.None)
            {
                return holdCmd;
            }

            // 3. Evaluate Air Flick Up / Down (NextVideo / PreviousVideo)
            return EvaluateAirFlick(state, frame, t, step.InstVy, step.IsContinuous);
        }

        private bool IsTimestampRegressed(HandState state, double t)
        {
            return (!double.IsNegativeInfinity(_lastObservedTimestamp) && t < _lastObservedTimestamp - 1e-5)
                || (state.HasPrevSample && t < state.PrevTimestamp - 1e-5)
                || (!state.HasPrevSample && state.LastTrackedTimestamp > 0.0 && t < state.LastTrackedTimestamp - 1e-5);
        }

        private PreparedHandStep PrepareHandFrame(HandState state, HandPoseFrame frame, bool isSuppressed, bool skipRegressionCheck = false)
        {
            var step = new PreparedHandStep();
            double t = frame.TimestampSeconds;

            if (!skipRegressionCheck)
            {
                // Guard timestamp regression globally and per-hand even when untracked/suppressed
                if (IsTimestampRegressed(state, t))
                {
                    HandleTimestampRegression();
                    return step;
                }
                if (double.IsNegativeInfinity(_lastObservedTimestamp) || t > _lastObservedTimestamp)
                {
                    _lastObservedTimestamp = t;
                }
            }

            if (isSuppressed)
            {
                state.ResetMotionAndHold();
                ClearGlobalReleaseProgress();
                return step;
            }

            if (!frame.IsTracked)
            {
                state.ResetMotionAndHold();
                if (state.RecoilSuppressedDirection != 0 && t >= state.RecoilStartedTimestamp + Config.RecoilMaxSuppressionSeconds)
                {
                    state.RecoilSuppressedDirection = 0;
                    state.RecoilStillAccumSeconds = 0f;
                }
                return step;
            }

            // Compute frame delta & instantaneous velocity with duplicate / gap protection
            if (state.HasPrevSample)
            {
                double rawDt = t - state.PrevTimestamp;
                if (rawDt <= 1e-5)
                {
                    // Duplicate timestamp: ignore without polluting velocity or trajectory
                    return step;
                }

                if (rawDt > Config.MaxFrameGapSeconds)
                {
                    // Long tracking/frame gap: restart cleanly without synthesizing fake velocity
                    // or prematurely clearing recoil suppression before stillness / absolute safety cap.
                    state.ClearTrajectory();
                    state.PalmHoldAccumSeconds = 0f;
                    state.PrevPalmHoldReady = false;
                    state.RecoilStillAccumSeconds = 0f;
                    ClearGlobalReleaseProgress();

                    if (state.RecoilSuppressedDirection != 0 && t >= state.RecoilStartedTimestamp + Config.RecoilMaxSuppressionSeconds)
                    {
                        state.RecoilSuppressedDirection = 0;
                    }

                    state.PrevTimestamp = t;
                    state.PrevPosition = frame.HeadLocalPalmPosition;
                    state.LastTrackedTimestamp = t;
                    state.LastFramePalmPoseOk = IsPalmHoldPoseSatisfied(frame);

                    bool openPalm = frame.IsOpenPalmForFlick(Config.PinchDistanceThresholdMeters);
                    state.LastFrameWasOpenPalm = openPalm;
                    if (state.RecoilSuppressedDirection == 0 && openPalm)
                    {
                        state.PushSample(t, frame.HeadLocalPalmPosition, 0f);
                    }

                    step.HadLongGap = true;
                    step.PoseOk = state.LastFramePalmPoseOk;
                    return step;
                }

                float dt = (float)rawDt;
                HandVec3 delta = frame.HeadLocalPalmPosition - state.PrevPosition;
                float invDt = 1f / dt;
                step.Dt = dt;
                step.InstVy = delta.Y * invDt;
                step.InstSpeed = delta.Magnitude * invDt;
                step.IsContinuous = true;
            }

            state.PrevTimestamp = t;
            state.PrevPosition = frame.HeadLocalPalmPosition;
            state.HasPrevSample = true;
            state.LastTrackedTimestamp = t;

            step.PoseOk = IsPalmHoldPoseSatisfied(frame);
            state.LastFramePalmPoseOk = step.PoseOk;
            step.ReadyToEvaluate = true;
            return step;
        }

        private void HandleTimestampRegression()
        {
            _left.ResetAll();
            _right.ResetAll();
            _globalCooldownUntil = double.NegativeInfinity;
            _lastObservedTimestamp = double.NegativeInfinity;
            ClearGlobalReleaseProgress();
        }

        private void ClearGlobalReleaseProgress()
        {
            _palmHoldGlobalReleaseAccum = 0f;
            _lastGlobalReleaseTimestamp = double.NegativeInfinity;
        }

        private void UpdateGlobalPalmHoldRelease(double t)
        {
            if (!_palmHoldGlobalLatched)
            {
                ClearGlobalReleaseProgress();
                return;
            }

            if (_left.LastFramePalmPoseOk || _right.LastFramePalmPoseOk)
            {
                ClearGlobalReleaseProgress();
                return;
            }

            if (!double.IsNegativeInfinity(_lastGlobalReleaseTimestamp))
            {
                double releaseDt = t - _lastGlobalReleaseTimestamp;
                if (releaseDt < -1e-5 || releaseDt > Config.MaxFrameGapSeconds)
                {
                    _palmHoldGlobalReleaseAccum = 0f;
                }
                else if (releaseDt > 1e-5)
                {
                    _palmHoldGlobalReleaseAccum += (float)releaseDt;
                }
            }

            _lastGlobalReleaseTimestamp = t;

            if (_palmHoldGlobalReleaseAccum >= Config.PalmHoldReleaseDurationSeconds)
            {
                _palmHoldGlobalLatched = false;
                ClearGlobalReleaseProgress();
            }
        }

        private void UpdateRecoilSuppression(HandState state, double t, float dt, float instSpeed, bool isContinuousFrame)
        {
            if (state.RecoilSuppressedDirection == 0)
            {
                return;
            }

            if (isContinuousFrame)
            {
                if (instSpeed <= Config.RecoilStillSpeedThreshold)
                {
                    state.RecoilStillAccumSeconds += dt;
                }
                else
                {
                    state.RecoilStillAccumSeconds = 0f;
                }
            }

            bool cooldownElapsed = t >= _globalCooldownUntil;
            bool settled = state.RecoilStillAccumSeconds >= Config.RecoilStillHoldSeconds;
            bool safetyTimedOut = t >= state.RecoilStartedTimestamp + Config.RecoilMaxSuppressionSeconds
                && instSpeed <= Config.FlickMinPeakVelocityY * 0.5f;

            if (cooldownElapsed && (settled || safetyTimedOut))
            {
                state.RecoilSuppressedDirection = 0;
                state.RecoilStillAccumSeconds = 0f;
                state.ClearTrajectory();
            }
        }

        private bool IsPalmHoldPoseSatisfied(HandPoseFrame frame)
        {
            if (!frame.IsOpenPalmForHold(Config.PinchDistanceThresholdMeters))
            {
                return false;
            }

            HandVec3 palmNorm = frame.HeadLocalPalmNormal.Normalized();
            HandVec3 fingerDir = frame.HeadLocalFingerDirection.Normalized();
            if (palmNorm.SqrMagnitude < 0.5f || fingerDir.SqrMagnitude < 0.5f)
            {
                return false;
            }

            float forwardDot = HandVec3.Dot(palmNorm, HandVec3.Forward);
            float upDot = HandVec3.Dot(fingerDir, HandVec3.Up);
            return forwardDot >= Config.PalmHoldMinForwardDot && upDot >= Config.PalmHoldMinUpDot;
        }

        private HandGestureCommand EvaluatePalmHoldCore(
            HandState state,
            double t,
            float dt,
            float instSpeed,
            bool isContinuousFrame,
            bool poseOk)
        {
            if (_palmHoldGlobalLatched)
            {
                state.PalmHoldAccumSeconds = 0f;
                state.PrevPalmHoldReady = false;
                return HandGestureCommand.None;
            }

            bool inCooldown = t < _globalCooldownUntil;
            bool readyThisFrame = !inCooldown && poseOk && instSpeed <= Config.PalmHoldMaxSpeed;

            if (readyThisFrame)
            {
                // Accumulate ONLY across consecutive valid hold frames (never count pre-entry dt).
                if (state.PrevPalmHoldReady && isContinuousFrame)
                {
                    state.PalmHoldAccumSeconds += dt;
                }
                state.PrevPalmHoldReady = true;

                if (state.PalmHoldAccumSeconds >= Config.PalmHoldDurationSeconds)
                {
                    _palmHoldGlobalLatched = true;
                    ClearGlobalReleaseProgress();
                    _globalCooldownUntil = t + Config.PalmHoldCooldownSeconds;
                    ClearPendingAcrossBothHands();
                    return HandGestureCommand.TogglePlayPause;
                }
            }
            else
            {
                state.PalmHoldAccumSeconds = 0f;
                state.PrevPalmHoldReady = false;
            }

            return HandGestureCommand.None;
        }

        private HandGestureCommand EvaluateAirFlick(
            HandState state,
            HandPoseFrame frame,
            double t,
            float instVy,
            bool isContinuousFrame)
        {
            bool openPalm = frame.IsOpenPalmForFlick(Config.PinchDistanceThresholdMeters);
            if (!openPalm)
            {
                state.LastFrameWasOpenPalm = false;
                state.ClearTrajectory();
                return HandGestureCommand.None;
            }

            if (t < _globalCooldownUntil || state.RecoilSuppressedDirection != 0)
            {
                state.LastFrameWasOpenPalm = true;
                state.ClearTrajectory();
                return HandGestureCommand.None;
            }

            // Do not attribute velocity computed from a prior non-open-palm frame to this open-palm start frame.
            float sampleVy = (isContinuousFrame && state.LastFrameWasOpenPalm) ? instVy : 0f;
            state.LastFrameWasOpenPalm = true;

            state.PushSample(t, frame.HeadLocalPalmPosition, sampleVy);
            state.PruneOlderThan(t - Config.FlickMaxWindowSeconds);

            if (state.Count < 2)
            {
                return HandGestureCommand.None;
            }

            HandVec3 currPos = frame.HeadLocalPalmPosition;

            // Scan backward over candidate start indices i.
            // runningPeak* holds ONLY velocities strictly inside (i .. newest], excluding start sample's pre-window velocity.
            float runningPeakPosVy = 0f;
            float runningPeakNegVy = 0f;

            for (int i = state.Count - 1; i >= 0; i--)
            {
                TrajectorySample sample = state.GetAt(i);
                double window = t - sample.Timestamp;

                if (window > Config.FlickMaxWindowSeconds)
                {
                    break;
                }

                if (window >= Config.FlickMinWindowSeconds)
                {
                    float dx = currPos.X - sample.Position.X;
                    float dy = currPos.Y - sample.Position.Y;
                    float dz = currPos.Z - sample.Position.Z;
                    float horiz = (float)Math.Sqrt(dx * dx + dz * dz);
                    float absDy = Math.Abs(dy);

                    if (absDy >= Config.FlickMinDisplacementY && absDy >= Config.FlickVerticalDominanceRatio * horiz)
                    {
                        if (dy > 0f && runningPeakPosVy >= Config.FlickMinPeakVelocityY)
                        {
                            CommitFlick(state, t, +1);
                            return HandGestureCommand.NextVideo;
                        }

                        if (dy < 0f && runningPeakNegVy >= Config.FlickMinPeakVelocityY)
                        {
                            CommitFlick(state, t, -1);
                            return HandGestureCommand.PreviousVideo;
                        }
                    }
                }

                // Include sample i's velocity for earlier candidate start indices (< i)
                if (sample.VelocityY > runningPeakPosVy) runningPeakPosVy = sample.VelocityY;
                if (-sample.VelocityY > runningPeakNegVy) runningPeakNegVy = -sample.VelocityY;
            }

            return HandGestureCommand.None;
        }

        private void CommitFlick(HandState state, double t, int direction)
        {
            _globalCooldownUntil = t + Config.FlickCooldownSeconds;
            state.RecoilSuppressedDirection = direction;
            state.RecoilStartedTimestamp = t;
            state.RecoilStillAccumSeconds = 0f;
            ClearPendingAcrossBothHands();
        }

        private void ClearPendingAcrossBothHands()
        {
            _left.ClearTrajectory();
            _right.ClearTrajectory();
            _left.PalmHoldAccumSeconds = 0f;
            _right.PalmHoldAccumSeconds = 0f;
            _left.PrevPalmHoldReady = false;
            _right.PrevPalmHoldReady = false;
        }

        private HandState GetHandState(HandSide side)
        {
            return side == HandSide.Left ? _left : _right;
        }
    }
}
