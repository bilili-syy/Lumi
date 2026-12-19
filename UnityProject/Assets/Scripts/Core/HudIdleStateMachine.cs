using System;

namespace PhotonVR.Core
{
    public enum HudFadeState
    {
        Visible = 0,
        FadingOut = 1,
        Hidden = 2,
        FadingIn = 3
    }

    /// <summary>
    /// Pure C# unified HUD visibility, 3.2s idle auto-hide, 180ms fade, and wake-click swallow controller (R1).
    /// - Static aiming, hand jitter, continuous ray hits, and stationary hover NEVER reset the idle timer.
    /// - Only explicit user actions (clicks, active drags, stick inputs, shortcuts, or wake triggers) reset idle.
    /// - First trigger press while hidden ONLY wakes the HUD and swallows the entire press-to-release cycle.
    /// </summary>
    public sealed class HudIdleStateMachine
    {
        public float IdleDelaySeconds { get; set; }
        public float FadeDurationSeconds { get; set; }

        private float _idleTimer;
        private float _alpha = 1f;
        private HudFadeState _state = HudFadeState.Visible;
        private bool _swallowingWakeTrigger;
        private bool _swallowingHideTrigger;
        private bool _manuallyHidden;
        private string _lastWakeReason = "init";

        public float Alpha { get { return _alpha; } }
        public HudFadeState State { get { return _state; } }
        public bool IsHidden { get { return _state == HudFadeState.Hidden; } }
        public bool IsVisuallyOrLogicallyHidden { get { return _state == HudFadeState.Hidden || _state == HudFadeState.FadingOut; } }
        public bool IsSwallowingWakeTrigger { get { return _swallowingWakeTrigger; } }
        public bool IsSwallowingHideTrigger { get { return _swallowingHideTrigger; } }
        public bool IsManuallyHidden { get { return _manuallyHidden; } }
        public float IdleTimer { get { return _idleTimer; } }
        public string LastWakeReason { get { return _lastWakeReason; } }

        public HudIdleStateMachine(float idleDelaySeconds = 3.2f, float fadeDurationSeconds = 0.16f)
        {
            IdleDelaySeconds = idleDelaySeconds;
            FadeDurationSeconds = fadeDurationSeconds;
        }

        /// <summary>
        /// Notify explicit user input (click, shortcut, drag start, stick swipe, or hover-target change).
        /// </summary>
        public void NotifyExplicitActivity(string reason = "input")
        {
            _idleTimer = 0f;
            _manuallyHidden = false;
            _lastWakeReason = reason ?? "input";
            if (_state == HudFadeState.Hidden || _state == HudFadeState.FadingOut)
            {
                _state = HudFadeState.FadingIn;
            }
        }

        /// <summary>
        /// Q1.2: Explicit manual hide (e.g. clicking blank space around video).
        /// Starts immediate fade-out on the current frame and swallows the current held trigger
        /// until BOTH hands release so the hide press can NEVER bounce back into a wake!
        /// Also sets _manuallyHidden so paused/preparing/retrying keepAwake cannot immediately pop HUD back up.
        /// </summary>
        public bool RequestManualHide(string reason = "blank_click", bool triggerCurrentlyHeld = true)
        {
            if (_state == HudFadeState.Hidden || _state == HudFadeState.FadingOut)
            {
                return false;
            }
            _idleTimer = 0f;
            _manuallyHidden = true;
            _lastWakeReason = reason ?? "blank_click";
            _state = HudFadeState.FadingOut;
            _swallowingHideTrigger = triggerCurrentlyHeld;
            return true;
        }

        /// <summary>
        /// Called BEFORE Physics.Raycast each frame.
        /// - While swallowing a manual-hide press, ignores held triggers until ALL triggers release.
        /// - If HUD is hidden (or fading out) and any trigger is newly pressed (after prior release),
        ///   wakes HUD and swallows the entire press-to-release cycle.
        /// Returns true if this frame's trigger input MUST be swallowed.
        /// </summary>
        public bool EvaluateWakeBeforeRaycast(bool anyTriggerJustPressed, bool anyTriggerHeld)
        {
            if (_swallowingHideTrigger)
            {
                if (!anyTriggerHeld)
                {
                    _swallowingHideTrigger = false;
                    return false;
                }
                return true;
            }

            if (_swallowingWakeTrigger)
            {
                if (!anyTriggerHeld)
                {
                    _swallowingWakeTrigger = false;
                    return false;
                }
                _idleTimer = 0f;
                return true;
            }

            if ((_state == HudFadeState.Hidden || _state == HudFadeState.FadingOut) && anyTriggerJustPressed)
            {
                _swallowingWakeTrigger = true;
                NotifyExplicitActivity("trigger_wake");
                return true;
            }

            return false;
        }

        /// <summary>
        /// Advance idle timer and smooth fade.
        /// - keepAwake prevents auto-hide while visible (e.g. paused, preparing, dragging).
        /// - forceWake overrides manual hide ONLY for mandatory UI (modals, actionable errors, active drag).
        /// </summary>
        public void Tick(float deltaTime, bool keepAwake)
        {
            Tick(deltaTime, keepAwake, forceWake: false);
        }

        public void Tick(float deltaTime, bool keepAwake, bool forceWake)
        {
            if (deltaTime < 0f) deltaTime = 0f;
            float fadeStep = FadeDurationSeconds > 0.001f ? (deltaTime / FadeDurationSeconds) : 1f;

            if (forceWake)
            {
                _manuallyHidden = false;
                _idleTimer = 0f;
                if (_state == HudFadeState.Hidden || _state == HudFadeState.FadingOut)
                {
                    _state = HudFadeState.FadingIn;
                }
            }
            else if (keepAwake && !_manuallyHidden)
            {
                _idleTimer = 0f;
                if (_state == HudFadeState.Hidden || _state == HudFadeState.FadingOut)
                {
                    _state = HudFadeState.FadingIn;
                }
            }

            switch (_state)
            {
                case HudFadeState.Visible:
                    _alpha = 1f;
                    if (!keepAwake)
                    {
                        _idleTimer += deltaTime;
                        if (_idleTimer >= IdleDelaySeconds)
                        {
                            _state = HudFadeState.FadingOut;
                        }
                    }
                    break;

                case HudFadeState.FadingOut:
                    _alpha = Math.Max(0f, _alpha - fadeStep);
                    if (_alpha <= 0.001f)
                    {
                        _alpha = 0f;
                        _state = HudFadeState.Hidden;
                    }
                    break;

                case HudFadeState.Hidden:
                    _alpha = 0f;
                    break;

                case HudFadeState.FadingIn:
                    _alpha = Math.Min(1f, _alpha + fadeStep);
                    if (_alpha >= 0.999f)
                    {
                        _alpha = 1f;
                        _state = HudFadeState.Visible;
                    }
                    break;
            }
        }
    }
}
