using PhotonVR.Core;
using PhotonVR.XR;
using UnityEngine;

namespace PhotonVR.UI
{
    public sealed partial class MinimalPlayerController
    {
        [Header("XR Hand Gesture Control")]
        [SerializeField] private XRHandGestureInputSource handGestureInput;
        [SerializeField] private SpatialGlassButton btnHandGesture;

        private HandGestureSettingsStore _gestureSettingsStore;
        private bool _handGestureEnabled = HandGestureSettingsStore.DefaultEnabled;
        private bool _handGestureBound;
        private bool _keepHudHiddenForGesture;

        public XRHandGestureInputSource HandGestureInput => handGestureInput;
        public bool IsHandGestureEnabled => _handGestureEnabled;

        public void WireHandGesture(XRHandGestureInputSource inputSource, SpatialGlassButton toggleButton)
        {
            handGestureInput = inputSource;
            btnHandGesture = toggleButton;
        }

        private void InitializeHandGesture()
        {
            _gestureSettingsStore ??= new HandGestureSettingsStore();
            _handGestureEnabled = _gestureSettingsStore.LoadEnabled();

            if (handGestureInput != null)
            {
                handGestureInput.ExternallyDriven = true;
                handGestureInput.Configure(mainCamera, _inputResolver, rayInteractor, ShouldSuppressHandGestures);
                handGestureInput.GestureEnabled = _handGestureEnabled;
                handGestureInput.GestureRecognized -= OnHandGestureRecognized;
                handGestureInput.GestureRecognized += OnHandGestureRecognized;
            }

            if (btnHandGesture != null && !_handGestureBound)
            {
                _handGestureBound = true;
                btnHandGesture.Clicked += ToggleHandGestureEnabled;
            }

            RefreshHandGestureButton();
        }

        private void TickHandGesture()
        {
            if (handGestureInput != null && handGestureInput.isActiveAndEnabled)
            {
                handGestureInput.Tick(Time.unscaledTimeAsDouble);
            }
        }

        private void NotifyExternalGestureSuppression(float suppressSeconds = 0.35f)
        {
            if (handGestureInput != null)
            {
                handGestureInput.NotifyExternalInputActivity(suppressSeconds);
            }
        }

        private bool ShouldSuppressHandGestures()
        {
            return _session == null
                || IsModalOpen
                || _openTools != null
                || InPanorama
                || (screenController != null && !screenController.CanAcceptVideoSwipe);
        }

        public void SetHandGestureEnabled(bool enabled, bool showToast = false)
        {
            _handGestureEnabled = enabled;
            _gestureSettingsStore ??= new HandGestureSettingsStore();
            _gestureSettingsStore.SaveEnabled(enabled);

            if (handGestureInput != null)
            {
                handGestureInput.GestureEnabled = enabled;
            }

            RefreshHandGestureButton();
            if (showToast)
            {
                ShowToast(enabled ? "已开启手势：上/下挥手切播 · 亮掌悬停暂停 · 捏合点击" : "已关闭手势控制");
            }
        }

        private void ToggleHandGestureEnabled()
        {
            WakeHud("gesture_toggle");
            SetHandGestureEnabled(!_handGestureEnabled, showToast: true);
        }

        private void RefreshHandGestureButton()
        {
            if (btnHandGesture == null) return;
            btnHandGesture.IsActive = _handGestureEnabled;
            btnHandGesture.SetLabel(_handGestureEnabled ? "手势控制：开" : "手势控制：关");
        }

        private void OnHandGestureRecognized(HandGestureCommand command, HandSide side)
        {
            if (!_handGestureEnabled || ShouldSuppressHandGestures()) return;
            if (_inputResolver != null && _inputResolver.IsHandGestureBlocked) return;

            _keepHudHiddenForGesture = hudVisibility != null && hudVisibility.IsHiddenOrFadingOut;
            switch (command)
            {
                case HandGestureCommand.NextVideo:
                    if (TriggerNextVideo() && !_keepHudHiddenForGesture)
                    {
                        ShowToast("手势：下一条", FeedbackPriority.Info, 1.4f);
                    }
                    break;

                case HandGestureCommand.PreviousVideo:
                    if (TriggerPreviousVideo() && !_keepHudHiddenForGesture)
                    {
                        ShowToast("手势：上一条", FeedbackPriority.Info, 1.4f);
                    }
                    break;

                case HandGestureCommand.TogglePlayPause:
                    HandleHandGestureTogglePlayPause();
                    break;
            }
        }

        private void HandleHandGestureTogglePlayPause()
        {
            if (_session == null) return;
            PlaybackState state = _session.State;
            bool pausing = state == PlaybackState.Playing;
            if (!pausing && state != PlaybackState.Paused && state != PlaybackState.Prepared && state != PlaybackState.FirstFrameSubmitted)
            {
                return;
            }

            _session.TogglePlayPause();
            if (_session.State != (pausing ? PlaybackState.Paused : PlaybackState.Playing))
            {
                return;
            }

            if (!_keepHudHiddenForGesture) WakeHud(pausing ? "gesture_pause" : "gesture_play");
            if (playbackToast != null && screenController != null)
            {
                screenController.GetCurrentSizeMeters(out _, out float height);
                playbackToast.Show(pausing, height);
            }
            RefreshHudState(forceSync: true);
        }

        private void DisposeHandGesture()
        {
            if (handGestureInput != null)
            {
                handGestureInput.GestureRecognized -= OnHandGestureRecognized;
                handGestureInput.SetExternalSuppressCheck(null);
                handGestureInput.ExternallyDriven = false;
            }
            if (btnHandGesture != null && _handGestureBound)
            {
                btnHandGesture.Clicked -= ToggleHandGestureEnabled;
                _handGestureBound = false;
            }
        }
    }
}
