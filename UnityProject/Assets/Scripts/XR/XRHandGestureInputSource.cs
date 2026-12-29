using System;
using System.Collections.Generic;
using PhotonVR.Core;
using PhotonVR.UI;
using UnityEngine;
using UnityEngine.XR.Hands;

namespace PhotonVR.XR
{
    /// <summary>
    /// Polls Unity XR Hands (26 joints per hand, zero GC) when an XRHandSubsystem is active,
    /// transforms palm position/normal/finger direction into Head-local space, and feeds
    /// HandGestureRecognizer with coexistence suppression guards and Editor simulation hooks.
    /// Never mutates SpatialRayInteractor's grab/ray tracking-loss lock in InputConflictResolver.
    /// </summary>
    [DefaultExecutionOrder(20)]
    public sealed class XRHandGestureInputSource : MonoBehaviour
    {
        private const float SubsystemProbeIntervalSeconds = 0.50f;
        private const float PinchEnterDistanceMeters = 0.032f;
        private const float PinchExitDistanceMeters = 0.045f;

        [SerializeField] private Camera mainCamera;
        [SerializeField] private SpatialRayInteractor rayInteractor;
        [SerializeField] private bool gestureEnabled = true;

        private readonly HandGestureRecognizer _recognizer = new HandGestureRecognizer();
        private readonly List<XRHandSubsystem> _subsystemBuffer = new List<XRHandSubsystem>(2);
        private XRHandSubsystem _subsystem;
        private float _nextProbeTime;

        private InputConflictResolver _conflictResolver;
        private Func<bool> _externalSuppressCheck;
        private double _externalInputSuppressUntil;
        private double _hoverSince = double.NaN;
        private bool _hoverWasBare;

        private bool _prevLeftTracked;
        private bool _prevRightTracked;
        private bool _leftPinching;
        private bool _rightPinching;
        private double _lastEvaluatedTimestamp;

        public event Action<HandGestureCommand, HandSide> GestureRecognized;

        /// <summary>
        /// When true, the owning controller invokes Tick() explicitly after controller/ray polling
        /// to avoid same-frame Update execution order races. Defaults to false for standalone usage/tests.
        /// </summary>
        public bool ExternallyDriven { get; set; }

        public bool GestureEnabled
        {
            get => gestureEnabled;
            set
            {
                if (gestureEnabled == value) return;
                gestureEnabled = value;
                if (!gestureEnabled)
                {
                    _hoverSince = double.NaN;
                    _recognizer.Reset();
                    _prevLeftTracked = false;
                    _prevRightTracked = false;
                    _leftPinching = false;
                    _rightPinching = false;
                    IsCurrentlySuppressed = true;
                }
            }
        }

        public bool IsSubsystemRunning => _subsystem != null && _subsystem.running;
        public bool IsLeftHandTracked => _prevLeftTracked;
        public bool IsRightHandTracked => _prevRightTracked;
        public HandGestureCommand LastCommand { get; private set; }
        public HandSide LastCommandSide { get; private set; }
        public double LastCommandTime { get; private set; }
        public bool IsCurrentlySuppressed { get; private set; }

        public void Configure(
            Camera cam,
            InputConflictResolver resolver,
            SpatialRayInteractor interactor = null,
            Func<bool> externalSuppressCheck = null)
        {
            mainCamera = cam;
            _conflictResolver = resolver;
            if (interactor != null) rayInteractor = interactor;
            _externalSuppressCheck = externalSuppressCheck;
        }

        public void SetExternalSuppressCheck(Func<bool> externalSuppressCheck)
        {
            _externalSuppressCheck = externalSuppressCheck;
        }

        /// <summary>
        /// Notifies this source that a controller stick, ray swipe, or ray tap occurred on this frame,
        /// briefly suppressing air gestures to prevent same-frame double triggers.
        /// </summary>
        public void NotifyExternalInputActivity(float suppressSeconds = 0.35f)
        {
            if (suppressSeconds <= 0f) return;
            double until = Time.unscaledTimeAsDouble + suppressSeconds;
            if (until > _externalInputSuppressUntil)
            {
                _externalInputSuppressUntil = until;
            }
        }

        public void ResetRecognizer()
        {
            _recognizer.Reset();
        }

        private void OnDisable()
        {
            _hoverSince = double.NaN;
            _recognizer.Reset();
            _prevLeftTracked = false;
            _prevRightTracked = false;
            _leftPinching = false;
            _rightPinching = false;
        }

        private void Update()
        {
            if (ExternallyDriven) return;
            Tick(Time.unscaledTimeAsDouble);
        }

        public void Tick(double nowSeconds)
        {
            // Early exit when disabled: never touch InputConflictResolver or poll XRHandSubsystem.
            if (!gestureEnabled)
            {
                IsCurrentlySuppressed = true;
                return;
            }

            bool suppressed = ComputeIsSuppressed(nowSeconds);
            IsCurrentlySuppressed = suppressed;

#if UNITY_EDITOR
            PollEditorSimulationHotkeys();
#endif

            EnsureSubsystem();
            if (_subsystem == null || !_subsystem.running)
            {
                HandleNoSubsystem(suppressed);
                return;
            }

            // Pass raw nowSeconds directly to HandGestureRecognizer (no synthetic +0.001 offset)
            // so duplicate/regressed timestamps are handled natively without fabricating high velocity.
            HandPoseFrame leftFrame = BuildHandFrame(_subsystem.leftHand, HandSide.Left, nowSeconds, ref _prevLeftTracked, ref _leftPinching);
            HandPoseFrame rightFrame = BuildHandFrame(_subsystem.rightHand, HandSide.Right, nowSeconds, ref _prevRightTracked, ref _rightPinching);

            if (nowSeconds > _lastEvaluatedTimestamp)
            {
                _lastEvaluatedTimestamp = nowSeconds;
            }

            HandGestureCommand cmd = _recognizer.EvaluateFramePair(leftFrame, rightFrame, suppressed, out HandSide triggeredSide);
            if (cmd != HandGestureCommand.None)
            {
                EmitCommand(cmd, triggeredSide, nowSeconds);
            }
        }

        /// <summary>
        /// Feeds a simultaneous left/right frame pair through the exact same suppression and
        /// symmetric EvaluateFramePair pipeline used by live XR Hands polling.
        /// </summary>
        public HandGestureCommand InjectSimulatedFramePair(
            in HandPoseFrame leftFrame,
            in HandPoseFrame rightFrame,
            out HandSide triggeredSide)
        {
            triggeredSide = HandSide.Left;
            if (!gestureEnabled)
            {
                IsCurrentlySuppressed = true;
                return HandGestureCommand.None;
            }

            double maxTs = Math.Max(leftFrame.TimestampSeconds, rightFrame.TimestampSeconds);
            bool suppressed = ComputeIsSuppressed(maxTs);
            IsCurrentlySuppressed = suppressed;
            if (maxTs > _lastEvaluatedTimestamp)
            {
                _lastEvaluatedTimestamp = maxTs;
            }

            _prevLeftTracked = leftFrame.IsTracked;
            if (!leftFrame.IsTracked) _leftPinching = false;
            _prevRightTracked = rightFrame.IsTracked;
            if (!rightFrame.IsTracked) _rightPinching = false;

            HandGestureCommand cmd = _recognizer.EvaluateFramePair(leftFrame, rightFrame, suppressed, out triggeredSide);
            if (cmd != HandGestureCommand.None)
            {
                EmitCommand(cmd, triggeredSide, maxTs);
            }
            return cmd;
        }

        /// <summary>
        /// Feeds a single synthetic HandPoseFrame through the exact same suppression and recognition pipeline
        /// used by live XR Hands polling. Useful for Editor debugging and automated EditMode tests.
        /// </summary>
        public HandGestureCommand InjectSimulatedFrame(in HandPoseFrame frame)
        {
            if (!gestureEnabled)
            {
                IsCurrentlySuppressed = true;
                return HandGestureCommand.None;
            }

            bool suppressed = ComputeIsSuppressed(frame.TimestampSeconds);
            IsCurrentlySuppressed = suppressed;
            if (frame.TimestampSeconds > _lastEvaluatedTimestamp)
            {
                _lastEvaluatedTimestamp = frame.TimestampSeconds;
            }

            // Update local tracked flags only; never mutate InputConflictResolver grab lock.
            if (frame.Side == HandSide.Left)
            {
                _prevLeftTracked = frame.IsTracked;
                if (!frame.IsTracked) _leftPinching = false;
            }
            else
            {
                _prevRightTracked = frame.IsTracked;
                if (!frame.IsTracked) _rightPinching = false;
            }

            HandGestureCommand cmd = _recognizer.EvaluateFrame(frame, suppressed);
            if (cmd != HandGestureCommand.None)
            {
                EmitCommand(cmd, frame.Side, frame.TimestampSeconds);
            }
            return cmd;
        }

        /// <summary>
        /// Simulates a realistic multi-frame gesture sequence through InjectSimulatedFrame so all
        /// velocity, duration, cooldown, recoil, and UI suppression guards remain active.
        /// </summary>
        public bool SimulateGesture(HandGestureCommand command, HandSide side = HandSide.Right)
        {
            if (!gestureEnabled || command == HandGestureCommand.None) return false;

            double t0 = Math.Max(Time.unscaledTimeAsDouble, _lastEvaluatedTimestamp + 0.01);
            const double dt = 0.025;
            bool triggered = false;

            if (command == HandGestureCommand.NextVideo || command == HandGestureCommand.PreviousVideo)
            {
                float dir = command == HandGestureCommand.NextVideo ? 1f : -1f;
                const int steps = 10; // 0.225s total, 0.22m displacement (~0.98 m/s)
                for (int i = 0; i < steps; i++)
                {
                    float p = i / (float)(steps - 1);
                    float y = dir * (-0.11f + 0.22f * p);
                    var frame = new HandPoseFrame
                    {
                        Side = side,
                        TimestampSeconds = t0 + i * dt,
                        IsTracked = true,
                        HeadLocalPalmPosition = new HandVec3(side == HandSide.Right ? 0.22f : -0.22f, y, 0.42f),
                        HeadLocalPalmNormal = new HandVec3(0f, dir * 0.25f, 0.96f),
                        HeadLocalFingerDirection = new HandVec3(0f, 0.92f, 0.39f),
                        IndexExtended = true,
                        MiddleExtended = true,
                        RingExtended = true,
                        LittleExtended = true,
                        IsIndexPinching = false,
                        IndexPinchDistanceMeters = 0.09f
                    };
                    if (InjectSimulatedFrame(in frame) == command)
                    {
                        triggered = true;
                        break;
                    }
                }
                return triggered;
            }

            if (command == HandGestureCommand.TogglePlayPause)
            {
                const int holdSteps = 22; // First frame establishes entry, next 18+ frames accumulate >= 0.45s
                double lastT = t0;
                for (int i = 0; i < holdSteps; i++)
                {
                    lastT = t0 + i * dt;
                    var frame = new HandPoseFrame
                    {
                        Side = side,
                        TimestampSeconds = lastT,
                        IsTracked = true,
                        HeadLocalPalmPosition = new HandVec3(side == HandSide.Right ? 0.20f : -0.20f, -0.02f, 0.42f),
                        HeadLocalPalmNormal = new HandVec3(0f, 0f, 1f),
                        HeadLocalFingerDirection = new HandVec3(0f, 1f, 0f),
                        IndexExtended = true,
                        MiddleExtended = true,
                        RingExtended = true,
                        LittleExtended = true,
                        IsIndexPinching = false,
                        IndexPinchDistanceMeters = 0.09f
                    };
                    if (InjectSimulatedFrame(in frame) == HandGestureCommand.TogglePlayPause)
                    {
                        triggered = true;
                        break;
                    }
                }

                if (triggered)
                {
                    // Release palm posture for 0.30s (>= 0.25s after entry frame) so subsequent Editor F8 presses after cooldown can re-trigger.
                    const int releaseSteps = 13;
                    for (int i = 1; i <= releaseSteps; i++)
                    {
                        var releaseFrame = new HandPoseFrame
                        {
                            Side = side,
                            TimestampSeconds = lastT + i * dt,
                            IsTracked = true,
                            HeadLocalPalmPosition = new HandVec3(side == HandSide.Right ? 0.20f : -0.20f, -0.25f, 0.36f),
                            HeadLocalPalmNormal = new HandVec3(0f, -1f, 0f),
                            HeadLocalFingerDirection = new HandVec3(0f, 0f, 1f),
                            IndexExtended = false,
                            MiddleExtended = false,
                            RingExtended = false,
                            LittleExtended = false,
                            IsIndexPinching = false,
                            IndexPinchDistanceMeters = 0.09f
                        };
                        InjectSimulatedFrame(in releaseFrame);
                    }
                }
                return triggered;
            }

            return false;
        }

#if UNITY_EDITOR
        private void PollEditorSimulationHotkeys()
        {
            if (Input.GetKeyDown(KeyCode.F6))
            {
                SimulateGesture(HandGestureCommand.NextVideo, HandSide.Right);
            }
            else if (Input.GetKeyDown(KeyCode.F7))
            {
                SimulateGesture(HandGestureCommand.PreviousVideo, HandSide.Right);
            }
            else if (Input.GetKeyDown(KeyCode.F8))
            {
                SimulateGesture(HandGestureCommand.TogglePlayPause, HandSide.Right);
            }
        }
#endif

        private bool ComputeIsSuppressed(double nowSeconds)
        {
            bool hovering = rayInteractor != null && rayInteractor.IsHoveringInteractiveUi;
            bool bare = rayInteractor != null && rayInteractor.IsUsingBareHandPointer;
            if (!hovering) _hoverSince = double.NaN;
            else if (double.IsNaN(_hoverSince) || nowSeconds < _hoverSince || bare != _hoverWasBare)
                _hoverSince = nowSeconds;
            _hoverWasBare = bare;

            if (!gestureEnabled || nowSeconds < _externalInputSuppressUntil) return true;
            if (_externalSuppressCheck != null && _externalSuppressCheck()) return true;
            bool hoveringUi = hovering && nowSeconds >= _hoverSince + .16;
            bool activeRayOrStick = rayInteractor != null && (rayInteractor.IsInteracting || rayInteractor.IsControllerActivelyDriving);

            if (_conflictResolver != null)
            {
                return !_conflictResolver.CanAcceptAirGesture(hoveringUi, activeRayOrStick);
            }
            return hoveringUi || activeRayOrStick;
        }

        private void EnsureSubsystem()
        {
            if (_subsystem != null && _subsystem.running) return;
            float now = Time.unscaledTime;
            if (now < _nextProbeTime) return;
            _nextProbeTime = now + SubsystemProbeIntervalSeconds;

            _subsystem = null;
            _subsystemBuffer.Clear();
            SubsystemManager.GetSubsystems(_subsystemBuffer);
            for (int i = 0; i < _subsystemBuffer.Count; i++)
            {
                XRHandSubsystem candidate = _subsystemBuffer[i];
                if (candidate != null && candidate.running)
                {
                    _subsystem = candidate;
                    break;
                }
            }
        }

        private void HandleNoSubsystem(bool suppressed)
        {
            if (_prevLeftTracked || _prevRightTracked)
            {
                _prevLeftTracked = false;
                _prevRightTracked = false;
                _leftPinching = false;
                _rightPinching = false;
                _recognizer.Reset();
            }
            else if (suppressed)
            {
                _recognizer.Reset();
            }
        }

        private HandPoseFrame BuildHandFrame(
            XRHand hand,
            HandSide side,
            double timestamp,
            ref bool prevTracked,
            ref bool isPinching)
        {
            if (!hand.isTracked)
            {
                prevTracked = false;
                isPinching = false;
                return new HandPoseFrame
                {
                    Side = side,
                    TimestampSeconds = timestamp,
                    IsTracked = false
                };
            }

            if (!TryBuildHeadLocalFrame(hand, side, timestamp, ref isPinching, out HandPoseFrame frame))
            {
                prevTracked = false;
                return new HandPoseFrame
                {
                    Side = side,
                    TimestampSeconds = timestamp,
                    IsTracked = false
                };
            }

            prevTracked = true;
            return frame;
        }

        private bool TryBuildHeadLocalFrame(
            XRHand hand,
            HandSide side,
            double timestamp,
            ref bool wasPinching,
            out HandPoseFrame frame)
        {
            frame = default;

            Camera cam = mainCamera != null ? mainCamera : Camera.main;
            if (cam == null) return false;

            Pose palmPose;
            bool hasPalmPose = hand.GetJoint(XRHandJointID.Palm).TryGetPose(out palmPose);
            if (!hasPalmPose)
            {
                if (!hand.GetJoint(XRHandJointID.Wrist).TryGetPose(out palmPose))
                {
                    palmPose = hand.rootPose;
                }
            }

            Transform head = cam.transform;
            Transform trackingOrigin = head.parent;

            Vector3 worldPalmPos = trackingOrigin != null
                ? trackingOrigin.TransformPoint(palmPose.position)
                : palmPose.position;
            Quaternion worldPalmRot = trackingOrigin != null
                ? trackingOrigin.rotation * palmPose.rotation
                : palmPose.rotation;

            // Unity XR Hands convention (XRHandOrientationUtility):
            // Palm normal = rotation * (0, -1, 0), fingers extended direction = rotation * (0, 0, 1).
            Vector3 worldPalmNormal = worldPalmRot * Vector3.down;
            Vector3 worldFingerDir = worldPalmRot * Vector3.forward;

            Vector3 headLocalPos = head.InverseTransformPoint(worldPalmPos);
            Vector3 headLocalNormal = head.InverseTransformDirection(worldPalmNormal).normalized;
            Vector3 headLocalFingerDir = head.InverseTransformDirection(worldFingerDir).normalized;

            Vector3 palmOriginPos = palmPose.position;
            Vector3 palmOriginForward = (palmPose.rotation * Vector3.forward).normalized;

            bool indexExt = IsFingerExtended(hand, palmOriginPos, palmOriginForward,
                XRHandJointID.IndexProximal, XRHandJointID.IndexIntermediate, XRHandJointID.IndexDistal, XRHandJointID.IndexTip);
            bool middleExt = IsFingerExtended(hand, palmOriginPos, palmOriginForward,
                XRHandJointID.MiddleProximal, XRHandJointID.MiddleIntermediate, XRHandJointID.MiddleDistal, XRHandJointID.MiddleTip);
            bool ringExt = IsFingerExtended(hand, palmOriginPos, palmOriginForward,
                XRHandJointID.RingProximal, XRHandJointID.RingIntermediate, XRHandJointID.RingDistal, XRHandJointID.RingTip);
            bool littleExt = IsFingerExtended(hand, palmOriginPos, palmOriginForward,
                XRHandJointID.LittleProximal, XRHandJointID.LittleIntermediate, XRHandJointID.LittleDistal, XRHandJointID.LittleTip);

            float pinchDist = 0.10f;
            bool nowPinching = false;
            if (hand.GetJoint(XRHandJointID.ThumbTip).TryGetPose(out Pose thumbTipPose) &&
                hand.GetJoint(XRHandJointID.IndexTip).TryGetPose(out Pose indexTipPose))
            {
                pinchDist = Vector3.Distance(thumbTipPose.position, indexTipPose.position);
                float threshold = wasPinching ? PinchExitDistanceMeters : PinchEnterDistanceMeters;
                nowPinching = pinchDist < threshold;
            }

            wasPinching = nowPinching;

            frame = new HandPoseFrame
            {
                Side = side,
                TimestampSeconds = timestamp,
                IsTracked = true,
                HeadLocalPalmPosition = new HandVec3(headLocalPos.x, headLocalPos.y, headLocalPos.z),
                HeadLocalPalmNormal = new HandVec3(headLocalNormal.x, headLocalNormal.y, headLocalNormal.z),
                HeadLocalFingerDirection = new HandVec3(headLocalFingerDir.x, headLocalFingerDir.y, headLocalFingerDir.z),
                IndexExtended = indexExt,
                MiddleExtended = middleExt,
                RingExtended = ringExt,
                LittleExtended = littleExt,
                IsIndexPinching = nowPinching,
                IndexPinchDistanceMeters = pinchDist
            };
            return true;
        }

        private static bool IsFingerExtended(
            XRHand hand,
            Vector3 palmPos,
            Vector3 palmForward,
            XRHandJointID proximalId,
            XRHandJointID intermediateId,
            XRHandJointID distalId,
            XRHandJointID tipId)
        {
            if (!hand.GetJoint(proximalId).TryGetPose(out Pose proxPose) ||
                !hand.GetJoint(intermediateId).TryGetPose(out Pose interPose) ||
                !hand.GetJoint(distalId).TryGetPose(out Pose distPose) ||
                !hand.GetJoint(tipId).TryGetPose(out Pose tipPose))
            {
                return false;
            }

            Vector3 v1 = interPose.position - proxPose.position;
            Vector3 v2 = distPose.position - interPose.position;
            Vector3 v3 = tipPose.position - distPose.position;
            float m1 = v1.sqrMagnitude;
            float m2 = v2.sqrMagnitude;
            float m3 = v3.sqrMagnitude;
            if (m1 < 1e-6f || m2 < 1e-6f || m3 < 1e-6f) return false;

            v1 /= Mathf.Sqrt(m1);
            v2 /= Mathf.Sqrt(m2);
            v3 /= Mathf.Sqrt(m3);

            if (Vector3.Dot(v1, v2) < 0.55f || Vector3.Dot(v2, v3) < 0.45f)
            {
                return false;
            }

            Vector3 overall = tipPose.position - proxPose.position;
            float overallSqr = overall.sqrMagnitude;
            if (overallSqr < 1e-5f) return false;
            if (Vector3.Dot(overall / Mathf.Sqrt(overallSqr), palmForward) < 0.35f)
            {
                return false;
            }

            float tipDistSqr = (tipPose.position - palmPos).sqrMagnitude;
            float proxDistSqr = (proxPose.position - palmPos).sqrMagnitude;
            return tipDistSqr > proxDistSqr * 1.25f;
        }

        private void EmitCommand(HandGestureCommand command, HandSide side, double timestamp)
        {
            LastCommand = command;
            LastCommandSide = side;
            LastCommandTime = timestamp;
            GestureRecognized?.Invoke(command, side);
        }
    }
}
