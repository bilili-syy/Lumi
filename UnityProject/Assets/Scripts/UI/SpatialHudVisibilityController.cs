using PhotonVR.Core;
using UnityEngine;

namespace PhotonVR.UI
{
    /// <summary>
    /// R1 Unified Spatial HUD Auto-Hide, 180ms Fade, and Pointer/GrabBar Visibility Controller.
    /// - Single owner of HUD visibility (Top bar, Right bar, Bottom dock, Title, White GrabBar, Laser, Reticle).
    /// - Static aiming or stationary hover NEVER resets the 3.2s idle timer.
    /// - Smooth 180ms fade via global _PhotonHudFadeOut (3D glass & vector icons) + CanvasGroups (World-Space Text).
    /// - Disables HUD colliders & renderers at alpha=0 while keeping video, audio, and input polling active.
    /// </summary>
    public sealed class SpatialHudVisibilityController : MonoBehaviour
    {
        private static readonly int PropHudFadeOut = Shader.PropertyToID("_PhotonHudFadeOut");
        private static readonly int PropGlassCaptureEnabled = Shader.PropertyToID("_PhotonGlassCaptureEnabled");

        [SerializeField] private GameObject[] managedHudRoots;
        [SerializeField] private SpatialRayInteractor rayInteractor;

        private readonly HudIdleStateMachine _machine = new HudIdleStateMachine(3.2f, 0.16f);
        private CanvasGroup[] _canvasGroups;
        private bool _containersActive = true;
        private bool _suppressedByModal = false;
        private float _appliedAlpha = -1f;
        private bool _wasHidden;
        private float _lastActivityRealtime;

        public event System.Action<bool> VisibilityChanged;
        public PlaybackTelemetry Telemetry { get; set; }

        public bool IsHidden { get { return _machine.IsHidden; } }
        public bool IsHiddenOrFadingOut { get { return _machine.IsVisuallyOrLogicallyHidden; } }
        public bool IsManuallyHidden { get { return _machine.IsManuallyHidden; } }
        public bool IsSwallowingWakeTrigger { get { return _machine.IsSwallowingWakeTrigger || _machine.IsSwallowingHideTrigger; } }
        public float CurrentAlpha { get { return _machine.Alpha; } }

        public void Configure(GameObject[] hudRoots, SpatialRayInteractor interactor)
        {
            managedHudRoots = hudRoots;
            rayInteractor = interactor;
            EnsureCanvasGroups();
            ApplyAlphaImmediate(1f);
            _lastActivityRealtime = Time.realtimeSinceStartup;
        }

        /// <summary>
        /// Round 5 V1: Suppresses underlying toolbar HUD containers while an exclusive modal is open
        /// so underlying buttons/text never bleed through the frosted modal glass, while keeping glass blur active for the modal!
        /// </summary>
        public void SetModalOverlayActive(bool modalOpen)
        {
            if (_suppressedByModal == modalOpen) return;
            _suppressedByModal = modalOpen;
            SetContainersActive(!modalOpen && !_machine.IsHidden);
            UpdateGlassCaptureGlobal(modalOpen);
        }

        public void UpdateGlassCaptureGlobal(bool anyModalOrToastVisible)
        {
            bool needGlass = anyModalOrToastVisible || (!_machine.IsHidden && _machine.Alpha > 0.005f);
            Shader.SetGlobalFloat(PropGlassCaptureEnabled, needGlass ? 1f : 0f);
        }

        private void Awake()
        {
            Shader.SetGlobalFloat(PropHudFadeOut, 0f);
            Shader.SetGlobalFloat(PropGlassCaptureEnabled, 1f);
            EnsureCanvasGroups();
            _lastActivityRealtime = Time.realtimeSinceStartup;
        }

        public void NotifyExplicitActivity(string reason)
        {
            bool wasHidden = _machine.IsVisuallyOrLogicallyHidden;
            _lastActivityRealtime = Time.realtimeSinceStartup;
            _machine.NotifyExplicitActivity(reason);
            if (wasHidden)
            {
                SetContainersActive(true);
                if (VisibilityChanged != null) VisibilityChanged(true);
                if (Telemetry != null) Telemetry.Record(TelemetryStage.HudWake, 0, 0, 0.0);
                Debug.Log("[PhotonR4] HudWake reason=" + reason);
            }
        }

        /// <summary>
        /// Q1.2: Immediately begins 160ms fade-out of all HUD controls on the current frame when user clicks blank space.
        /// Never alters environment, playback state, video scale/position, Ambilight, or danmaku!
        /// </summary>
        public bool RequestManualHide(string reason, bool triggerCurrentlyHeld)
        {
            if (!_machine.RequestManualHide(reason, triggerCurrentlyHeld))
            {
                return false;
            }
            if (rayInteractor != null)
            {
                rayInteractor.OnHudStartingManualHide();
            }
            if (Telemetry != null) Telemetry.Record(TelemetryStage.HudManualHide, 0, 0, 0.0);
            Debug.Log("[PhotonR4] HudManualHide reason=" + reason);
            return true;
        }

        /// <summary>
        /// Evaluated BEFORE Physics.Raycast each frame.
        /// Any trigger press while hidden wakes HUD and swallows the entire press-to-release cycle.
        /// Any held trigger from a manual hide press is also swallowed until released so it never bounces back into wake!
        /// </summary>
        public bool EvaluateWakeBeforeRaycast(bool anyTriggerJustPressed, bool anyTriggerHeld)
        {
            bool wasHidden = _machine.IsVisuallyOrLogicallyHidden;
            bool wasSwallowingHide = _machine.IsSwallowingHideTrigger;
            bool swallowed = _machine.EvaluateWakeBeforeRaycast(anyTriggerJustPressed, anyTriggerHeld);
            if (swallowed && wasHidden && !wasSwallowingHide && anyTriggerJustPressed)
            {
                _lastActivityRealtime = Time.realtimeSinceStartup;
                SetContainersActive(true);
                if (VisibilityChanged != null) VisibilityChanged(true);
                if (Telemetry != null) Telemetry.Record(TelemetryStage.HudWake, 0, 0, 0.0);
                Debug.Log("[PhotonR4] HudWake reason=trigger_wake swallowed=true");
            }
            return swallowed;
        }

        public void TickVisibility(bool keepAwake, float deltaTime)
        {
            TickVisibility(keepAwake, forceWake: false, deltaTime: deltaTime);
        }

        public void TickVisibility(bool keepAwake, bool forceWake, float deltaTime)
        {
            if ((forceWake || (keepAwake && !_machine.IsManuallyHidden)) && _machine.IsVisuallyOrLogicallyHidden)
            {
                SetContainersActive(true);
                if (VisibilityChanged != null) VisibilityChanged(true);
            }

            _machine.Tick(deltaTime, keepAwake, forceWake);

            float alpha = _machine.Alpha;
            if (Mathf.Abs(alpha - _appliedAlpha) > 0.002f)
            {
                ApplyAlphaImmediate(alpha);
            }

            bool nowHidden = _machine.IsHidden;
            if (nowHidden && !_wasHidden)
            {
                _wasHidden = true;
                SetContainersActive(false);
                if (rayInteractor != null)
                {
                    rayInteractor.OnHudFullyHidden();
                }
                if (VisibilityChanged != null) VisibilityChanged(false);
                float elapsed = Time.realtimeSinceStartup - _lastActivityRealtime;
                Debug.Log(string.Format("[PhotonR4] HudHidden manual={0} elapsedFromLastInput={1:F2}s", _machine.IsManuallyHidden, elapsed));
            }
            else if (!nowHidden && _wasHidden)
            {
                _wasHidden = false;
                SetContainersActive(true);
                if (VisibilityChanged != null) VisibilityChanged(true);
            }
        }

        private void EnsureCanvasGroups()
        {
            if (managedHudRoots == null) return;
            _canvasGroups = new CanvasGroup[managedHudRoots.Length];
            for (int i = 0; i < managedHudRoots.Length; i++)
            {
                GameObject go = managedHudRoots[i];
                if (go == null) continue;
                CanvasGroup cg = go.GetComponent<CanvasGroup>();
                if (cg == null) cg = go.AddComponent<CanvasGroup>();
                _canvasGroups[i] = cg;
            }
        }

        private void ApplyAlphaImmediate(float alpha)
        {
            _appliedAlpha = alpha;
            Shader.SetGlobalFloat(PropHudFadeOut, 1f - Mathf.Clamp01(alpha));
            if (_canvasGroups != null)
            {
                for (int i = 0; i < _canvasGroups.Length; i++)
                {
                    if (_canvasGroups[i] != null)
                    {
                        _canvasGroups[i].alpha = alpha;
                    }
                }
            }
            if (rayInteractor != null)
            {
                rayInteractor.SetPointerVisualAlpha(alpha);
            }
        }

        private void SetContainersActive(bool active)
        {
            bool effective = active && !_suppressedByModal;
            if (_containersActive == effective) return;
            _containersActive = effective;
            if (managedHudRoots == null) return;
            for (int i = 0; i < managedHudRoots.Length; i++)
            {
                if (managedHudRoots[i] != null && managedHudRoots[i].activeSelf != effective)
                {
                    managedHudRoots[i].SetActive(effective);
                }
            }
        }

        private void OnDestroy()
        {
            Shader.SetGlobalFloat(PropHudFadeOut, 0f);
            Shader.SetGlobalFloat(PropGlassCaptureEnabled, 0f);
        }
    }
}
