namespace PhotonVR.Core
{
    public enum InputSwipeCommand
    {
        None = 0,
        NextVideo = 1,
        PreviousVideo = 2
    }

    /// <summary>
    /// Section 6 Input Conflict & Comfort Guard:
    /// - Priority: Modal/CommentScroll > SeekBar/WindowDrag > VideoSwipe.
    /// - Thumbstick must return inside recenter deadzone before next switch is accepted (1 tilt = 1 switch).
    /// - Hand tracking loss immediately cancels active grab and blocks catch-up swipe on recovery.
    /// </summary>
    public sealed class InputConflictResolver
    {
        public float TriggerThreshold { get; set; }
        public float RecenterDeadzone { get; set; }

        public bool IsModalOrCommentsFocused { get; set; }
        public bool IsDraggingSeekOrWindow { get; set; }
        public bool IsGrabActive { get; private set; }
        public bool IsWaitingForReleaseAfterModal { get; private set; }

        /// <summary>
        /// Priority guard: Modal/CommentScroll > SeekBar/WindowDrag/ActiveGrab/PostModalRelease > AirHandGesture.
        /// </summary>
        public bool IsHandGestureBlocked
        {
            get
            {
                return IsModalOrCommentsFocused
                    || IsDraggingSeekOrWindow
                    || IsGrabActive
                    || IsWaitingForReleaseAfterModal
                    || _suppressUntilHandRelease;
            }
        }

        public bool CanAcceptAirGesture(bool pointerHoveringUi, bool activeRayOrStickInteraction)
        {
            return !IsHandGestureBlocked && !pointerHoveringUi && !activeRayOrStickInteraction;
        }

        private bool _stickArmed = true;
        private bool _suppressUntilHandRelease = false;

        public InputConflictResolver(float triggerThreshold = 0.65f, float recenterDeadzone = 0.25f)
        {
            TriggerThreshold = triggerThreshold;
            RecenterDeadzone = recenterDeadzone;
        }

        public InputSwipeCommand EvaluateVerticalStick(float verticalAxis)
        {
            if (verticalAxis > -RecenterDeadzone && verticalAxis < RecenterDeadzone)
            {
                _stickArmed = true;
                return InputSwipeCommand.None;
            }

            if (IsModalOrCommentsFocused || IsDraggingSeekOrWindow || IsWaitingForReleaseAfterModal)
            {
                return InputSwipeCommand.None;
            }

            if (!_stickArmed)
            {
                return InputSwipeCommand.None;
            }

            if (verticalAxis >= TriggerThreshold)
            {
                _stickArmed = false;
                return InputSwipeCommand.PreviousVideo;
            }

            if (verticalAxis <= -TriggerThreshold)
            {
                _stickArmed = false;
                return InputSwipeCommand.NextVideo;
            }

            return InputSwipeCommand.None;
        }

        public bool TryBeginGrab(bool handTracked)
        {
            if (!handTracked || IsModalOrCommentsFocused || IsWaitingForReleaseAfterModal || _suppressUntilHandRelease)
            {
                return false;
            }
            IsGrabActive = true;
            IsDraggingSeekOrWindow = true;
            return true;
        }

        public void RequireInputReleaseBeforeResume()
        {
            IsWaitingForReleaseAfterModal = true;
            _stickArmed = false;
            if (IsGrabActive)
            {
                IsGrabActive = false;
                IsDraggingSeekOrWindow = false;
            }
        }

        public bool UpdatePostModalRelease(bool anyTriggerHeld, bool anyGripHeld, float rightStickY, float leftStickY)
        {
            if (!IsWaitingForReleaseAfterModal) return true;
            bool sticksNeutral =
                rightStickY > -RecenterDeadzone && rightStickY < RecenterDeadzone &&
                leftStickY > -RecenterDeadzone && leftStickY < RecenterDeadzone;
            if (!anyTriggerHeld && !anyGripHeld && sticksNeutral)
            {
                IsWaitingForReleaseAfterModal = false;
                _stickArmed = true;
                return true;
            }
            return false;
        }

        public void EndGrab()
        {
            IsGrabActive = false;
            IsDraggingSeekOrWindow = false;
            _suppressUntilHandRelease = false;
        }

        public void OnHandTrackingLost()
        {
            if (IsGrabActive)
            {
                IsGrabActive = false;
                IsDraggingSeekOrWindow = false;
            }
            _suppressUntilHandRelease = true;
        }

        public void OnHandPinchReleased()
        {
            _suppressUntilHandRelease = false;
        }
    }
}
