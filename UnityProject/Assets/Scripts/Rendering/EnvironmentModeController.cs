using System;
using System.Collections;
using System.Collections.Generic;
using PhotonVR.Core;
using PhotonVR.XR;
using UnityEngine;

namespace PhotonVR.Rendering
{
    /// <summary>
    /// Coordinates smooth 380ms cross-fade switching across MR Passthrough + 4 virtual viewing scenes, while strictly preserving:
    /// - Meta Quest BoundaryVisibilityFeature ordering (restore boundary BEFORE leaving MR; suppress AFTER MR active).
    /// - Persisted user scene & last-virtual-scene preference, untouched by temp phone peek or immersive exit.
    /// - Unified calibrated dark-scene edge glow & video feathering synced to AmbientLightSampler + SpatialScreenController.
    /// - Lightweight non-black fallback on missing resources (never black-flashing or interrupting video playback).
    /// </summary>
    public sealed class EnvironmentModeController : MonoBehaviour
    {
        private static readonly int PropUseBackdrop = Shader.PropertyToID("_UseBackdrop");
        private static readonly int PropEnvAlpha = Shader.PropertyToID("_EnvAlpha");
        private static readonly int PropEnvExposure = Shader.PropertyToID("_PhotonEnvExposure");
        private readonly EnvironmentExposureState _exposure = new EnvironmentExposureState();
        private static readonly int PropGlassBackdropAvailable = Shader.PropertyToID("_PhotonGlassBackdropAvailable");

        private const string PrefKeyActiveScene = "photonvr.env.activeScene";
        private const string PrefKeyLastVirtual = "photonvr.env.lastVirtual";
        private const float CrossFadeDurationSec = 0.38f;

        [SerializeField] private Camera mainCamera;
        [SerializeField] private GameObject warmLoungeRoot;
        [SerializeField] private GameObject duskLakeRoot;
        [SerializeField] private GameObject moonlitCloudsRoot;
        [SerializeField] private Material spatialGlassMaterial;
        [SerializeField] private Color fallbackNonBlackClearColor = new Color(0.055f, 0.052f, 0.058f, 1.0f);
        [SerializeField] private Color editorSimulatedMrClearColor = new Color(0.16f, 0.19f, 0.23f, 1.0f);

        private IXRPlatformAdapter _adapter;
        private SpatialEnvironmentState _state;
        private DarkEdgeCalibrationOverride _darkEdgeOverride = DarkEdgeCalibrationOverride.AutoSceneDefault;
        private Coroutine _boundaryRetryCoroutine;
        private Coroutine _crossFadeCoroutine;

        private readonly Dictionary<SpatialSceneId, GameObject> _sceneRoots = new Dictionary<SpatialSceneId, GameObject>();
        private readonly Dictionary<SpatialSceneId, List<Material>> _sceneMaterials = new Dictionary<SpatialSceneId, List<Material>>();
        private SpatialSceneId _renderedVirtualScene = SpatialEnvironmentCatalog.DefaultVirtualScene;
        private bool _hasRenderedVirtual;

        public event Action<SpatialSceneId, SpatialEdgeProfile> SceneOrEdgeChanged;

        public SpatialSceneId CurrentScene { get { return _state != null ? _state.ActiveScene : SpatialSceneId.PassthroughMR; } }
        public SpatialSceneId LastVirtualScene { get { return _state != null ? _state.LastVirtualScene : SpatialEnvironmentCatalog.DefaultVirtualScene; } }
        public EnvironmentMode CurrentMode { get { return CurrentScene == SpatialSceneId.PassthroughMR ? EnvironmentMode.PassthroughMR : EnvironmentMode.DarkTheater; } }
        public DarkEdgeCalibrationOverride DarkEdgeOverride { get { return _darkEdgeOverride; } }
        public string LastFallbackMessage { get; private set; }
        public string LastBoundaryReason { get; private set; }
        public BoundaryVisibilityState CurrentBoundaryState
        {
            get { return _adapter != null ? _adapter.CurrentBoundaryVisibility : BoundaryVisibilityState.Unsupported; }
        }

        public int EnvBrightnessPercent => _exposure.BrightnessPercent;
        public void SetEnvBrightness(int percent) => _exposure.SetBrightness(percent);
        public void PreviewEnvBrightness(int percent) => _exposure.PreviewBrightness(percent);
        public void CancelEnvBrightnessPreview() => _exposure.CancelPreview();
        public void ResetEnvBrightness() => _exposure.ResetBrightness();

        private void OnEnable()
        {
            // Initialize before any camera can draw, including the first frame before player setup.
            Shader.SetGlobalFloat(PropEnvExposure, CurrentMode == EnvironmentMode.PassthroughMR || PanoramaActive
                ? 1f : _exposure.EffectiveExposure);
        }

        // Called once per frame after HUD visibility and the panel stack have settled.
        public float TickExposure(bool playing, bool hudVisible, bool panelOpen)
        {
            float exposure = _exposure.Tick(Time.unscaledDeltaTime, playing, hudVisible, panelOpen,
                CurrentScene == SpatialSceneId.PassthroughMR, PanoramaActive);
            Shader.SetGlobalFloat(PropEnvExposure, exposure);
            return exposure;
        }

        public void ConfigureEnvironments(
            Camera cam,
            GameObject warmRoot,
            GameObject duskRoot,
            GameObject moonRoot,
            Material glassMat,
            IXRPlatformAdapter adapter, GameObject marsRoot = null, GameObject homeTheaterRoot = null)
        {
            mainCamera = cam;
            warmLoungeRoot = warmRoot;
            duskLakeRoot = duskRoot;
            moonlitCloudsRoot = moonRoot;
            spatialGlassMaterial = glassMat;
            _adapter = adapter;

            RegisterSceneRoot(SpatialSceneId.WarmLounge, warmLoungeRoot);
            RegisterSceneRoot(SpatialSceneId.DuskLake, duskLakeRoot);
            RegisterSceneRoot(SpatialSceneId.MoonlitClouds, moonlitCloudsRoot);
            RegisterSceneRoot(SpatialSceneId.Mars, marsRoot);
            RegisterSceneRoot(SpatialSceneId.HomeTheater, homeTheaterRoot);

            SpatialSceneId savedActive = SpatialEnvironmentCatalog.RestoreScene(PlayerPrefs.GetInt(PrefKeyActiveScene, (int)SpatialSceneId.PassthroughMR));
            SpatialSceneId savedLastVirtual = SpatialEnvironmentCatalog.RestoreScene(PlayerPrefs.GetInt(PrefKeyLastVirtual, (int)SpatialEnvironmentCatalog.DefaultVirtualScene));
            if (!Enum.IsDefined(typeof(SpatialSceneId), savedActive)) savedActive = SpatialSceneId.PassthroughMR;
            if (!Enum.IsDefined(typeof(SpatialSceneId), savedLastVirtual) || !SpatialEnvironmentState.IsVirtual(savedLastVirtual))
            {
                savedLastVirtual = SpatialEnvironmentCatalog.DefaultVirtualScene;
            }
            if (!HasValidSceneRoot(savedLastVirtual)) savedLastVirtual = SpatialEnvironmentCatalog.DefaultVirtualScene;
            if (SpatialEnvironmentState.IsVirtual(savedActive) && !HasValidSceneRoot(savedActive)) savedActive = savedLastVirtual;
            _state = new SpatialEnvironmentState(savedActive, savedLastVirtual);
            ApplySceneImmediate(_state.ActiveScene, "startup_restore");
        }

        // Backward-compatible overload for any existing callers
        public void Configure(Camera cam, GameObject theaterRoot, Material glassMat, IXRPlatformAdapter adapter)
        {
            ConfigureEnvironments(cam, theaterRoot, null, null, glassMat, adapter);
        }

        /// <summary>
        /// Aligns all virtual 3D environments around the user's current seated head position and horizontal yaw
        /// (strictly zero pitch/roll so floors, decks, and snow terrain remain level!) so the panoramic window/lake/valley
        /// always frames cleanly behind the screen and foreground sofas/walls never clip across the video.
        /// </summary>
        public void AlignEnvironmentsToViewer(Transform headTransform, Vector3 preferredForward)
        {
            if (headTransform == null) return;
            Vector3 flatFwd = new Vector3(preferredForward.x, 0f, preferredForward.z);
            if (flatFwd.sqrMagnitude < 0.001f)
            {
                flatFwd = new Vector3(headTransform.forward.x, 0f, headTransform.forward.z);
            }
            if (flatFwd.sqrMagnitude < 0.001f)
            {
                flatFwd = Vector3.forward;
            }
            flatFwd.Normalize();

            Vector3 hp = headTransform.position;
            Vector3 envPos = new Vector3(hp.x, hp.y - 1.35f, hp.z);
            Quaternion envRot = Quaternion.LookRotation(flatFwd, Vector3.up);

            foreach (var kv in _sceneRoots)
            {
                if (kv.Value != null)
                {
                    kv.Value.transform.SetPositionAndRotation(envPos, envRot);
                }
            }
            Debug.Log(string.Format("[PhotonEnv] AlignToViewer pos=({0:F2},{1:F2},{2:F2}) yaw={3:F1}",
                envPos.x, envPos.y, envPos.z, envRot.eulerAngles.y));
        }

        public SpatialSceneId SelectUserScene(SpatialSceneId requested, bool persist = true)
        {
            if (PanoramaActive) return CurrentScene;
            EnsureState();
            if (SpatialEnvironmentState.IsVirtual(requested) && !HasValidSceneRoot(requested))
            {
                // Keep existing environment cleanly if requested resource is unavailable (docs/quest3-environments.md)
                LastFallbackMessage = "场景资源不可用，已保持当前环境。";
                Debug.LogWarning("[PhotonEnv] Missing scene root for " + requested + ", keeping " + _state.ActiveScene);
                return _state.ActiveScene;
            }

            SpatialSceneId prev = _state.ActiveScene;
            _state.SelectUserScene(requested);
            if (persist) PersistPreferences();
            TransitionToScene(_state.ActiveScene, prev, "user_select");
            return _state.ActiveScene;
        }

        public EnvironmentMode SetMode(EnvironmentMode requested)
        {
            EnsureState();
            SpatialSceneId target = requested == EnvironmentMode.PassthroughMR
                ? SpatialSceneId.PassthroughMR
                : _state.LastVirtualScene;
            SelectUserScene(target, persist: true);
            return CurrentMode;
        }

        public EnvironmentMode ToggleMode()
        {
            if (PanoramaActive) return CurrentMode;
            EnsureState();
            SpatialSceneId prev = _state.ActiveScene;
            SpatialSceneId next = _state.TogglePassthroughAndLastVirtual();
            PersistPreferences();
            TransitionToScene(next, prev, "quick_toggle");
            return CurrentMode;
        }

        public SpatialSceneId EnterManualImmersiveScene()
        {
            if (PanoramaActive) return CurrentScene;
            EnsureState();
            SpatialSceneId prev = _state.ActiveScene;
            SpatialSceneId next = _state.EnterManualImmersive();
            TransitionToScene(next, prev, "enter_immersive");
            return _state.ActiveScene;
        }

        public SpatialSceneId ExitManualImmersiveScene()
        {
            if (PanoramaActive) return CurrentScene;
            EnsureState();
            SpatialSceneId prev = _state.ActiveScene;
            SpatialSceneId next = _state.ExitManualImmersive();
            TransitionToScene(next, prev, "exit_immersive");
            return _state.ActiveScene;
        }

        public SpatialSceneId SetTemporaryPassthroughPeek(bool enablePeek)
        {
            if (PanoramaActive) return CurrentScene;
            EnsureState();
            SpatialSceneId prev = _state.ActiveScene;
            SpatialSceneId next = _state.SetTemporaryPassthroughPeek(enablePeek);
            // Strictly NEVER persists temporary peek over user preference!
            TransitionToScene(next, prev, enablePeek ? "temp_peek_on" : "temp_peek_off");
            return _state.ActiveScene;
        }

        public void SetDarkEdgeCalibrationOverride(DarkEdgeCalibrationOverride ov)
        {
            _darkEdgeOverride = ov;
            SpatialEdgeProfile prof = GetCurrentEdgeProfile();
            Debug.Log(string.Format(
                "[PhotonEnv] EdgeCalib scene={0} override={1} feather={2:F3} near={3:F2} far={4:F2} nearHw={5:F3} farHw={6:F3}",
                CurrentScene, ov, prof.FeatherWidth, prof.NearIntensity, prof.FarIntensity, prof.NearHalfWidth, prof.FarHalfWidth));
            NotifySceneOrEdgeChanged();
        }

        public DarkEdgeCalibrationOverride CycleDarkEdgeCalibrationOverride()
        {
            int next = ((int)_darkEdgeOverride + 1) % 5;
            SetDarkEdgeCalibrationOverride((DarkEdgeCalibrationOverride)next);
            return _darkEdgeOverride;
        }

        /// <summary>R17: the wall mount of the active virtual scene, or null when it has none.</summary>
        public SpatialScreenDockAnchor GetActiveScreenDock()
        {
            GameObject root;
            if (_state == null || !_sceneRoots.TryGetValue(_state.ActiveScene, out root) || root == null) return null;
            return root.GetComponentInChildren<SpatialScreenDockAnchor>(true);
        }

        public SpatialEdgeProfile GetCurrentEdgeProfile()
        {
            return SpatialEnvironmentCatalog.ResolveEdgeProfile(CurrentScene, _darkEdgeOverride);
        }

        public bool PanoramaActive { get; private set; }
        public bool PanoramaRearMr { get; private set; }

        // A presentation override only. Do not mutate the scene, dock, or persisted preference.
        public void SetPanorama(VideoProjectionMode mode, bool rearMr)
        {
            bool active = mode == VideoProjectionMode.Equirect180 || mode == VideoProjectionMode.Equirect360;
            bool passthrough = mode == VideoProjectionMode.Equirect180 && rearMr && CurrentScene == SpatialSceneId.PassthroughMR;
            if (active == PanoramaActive && passthrough == PanoramaRearMr) return;
            PanoramaActive = active;
            PanoramaRearMr = false;
            if (!active) { ApplySceneImmediate(CurrentScene, "panorama_exit"); return; }
            StopCrossFade();
            DeactivateAllVirtualRoots();
            Shader.SetGlobalFloat(PropGlassBackdropAvailable, 0f);
            if (passthrough && _adapter != null && _adapter.Capabilities.PassthroughSupported &&
                (_adapter.IsPassthroughActive || _adapter.SetPassthroughEnabled(true)))
            {
                PanoramaRearMr = true;
                ScheduleBoundarySuppressionForMr();
            }
            else if (CurrentScene == SpatialSceneId.PassthroughMR || (_adapter != null && _adapter.IsPassthroughActive))
            {
                RestoreBoundaryNow("panorama_black");
                if (_adapter != null) _adapter.SetPassthroughEnabled(false);
            }
            if (mainCamera != null)
            {
                mainCamera.clearFlags = CameraClearFlags.SolidColor;
                mainCamera.backgroundColor = !PanoramaRearMr ? Color.black : _adapter.Capabilities.IsRealHeadset ? Color.clear : editorSimulatedMrClearColor;
            }
        }

        public void OnAppLifecycleChanged(bool active)
        {
            if (!active)
            {
                RestoreBoundaryNow("app_pause_or_blur");
            }
            else if ((!PanoramaActive || PanoramaRearMr) && CurrentScene == SpatialSceneId.PassthroughMR && _adapter != null && _adapter.IsPassthroughActive)
            {
                ScheduleBoundarySuppressionForMr();
            }
        }

        private void TransitionToScene(SpatialSceneId target, SpatialSceneId previous, string reason)
        {
            LastFallbackMessage = "";
            if (target == SpatialSceneId.PassthroughMR)
            {
                bool ok = _adapter != null && _adapter.Capabilities.PassthroughSupported && _adapter.SetPassthroughEnabled(true);
                if (!ok)
                {
                    LastFallbackMessage = "当前设备不支持透视，已自动回退到虚拟空间环境。";
                    SpatialSceneId fb = _state.ApplyUnavailableFallback();
                    ApplySceneImmediate(fb, "mr_unsupported_fallback");
                    return;
                }

                StopCrossFade();
                if (mainCamera != null)
                {
                    mainCamera.clearFlags = CameraClearFlags.SolidColor;
                    bool isReal = _adapter != null && _adapter.Capabilities.IsRealHeadset;
                    mainCamera.backgroundColor = isReal ? new Color(0f, 0f, 0f, 0f) : editorSimulatedMrClearColor;
                }
                DeactivateAllVirtualRoots();
                Shader.SetGlobalFloat(PropGlassBackdropAvailable, 0f);
                ScheduleBoundarySuppressionForMr();
                if (VerboseLogs) Debug.Log("[PhotonEnv] Switch reason=" + reason + " scene=PassthroughMR");
                NotifySceneOrEdgeChanged();
                return;
            }

            // Leaving MR -> Virtual: ALWAYS restore system boundary BEFORE turning off passthrough!
            if (previous == SpatialSceneId.PassthroughMR || (_adapter != null && _adapter.IsPassthroughActive))
            {
                RestoreBoundaryNow("enter_virtual_" + target);
                if (_adapter != null) _adapter.SetPassthroughEnabled(false);
            }

            Shader.SetGlobalFloat(PropGlassBackdropAvailable, 1f);

            if (!isActiveAndEnabled || previous == target)
            {
                ApplySceneImmediate(target, reason);
                return;
            }

            StopCrossFade();
            SpatialSceneId outgoing = (_hasRenderedVirtual && _renderedVirtualScene != target && HasValidSceneRoot(_renderedVirtualScene))
                ? _renderedVirtualScene
                : target;
            _crossFadeCoroutine = StartCoroutine(CrossFadeVirtualCoroutine(outgoing, target, previous == SpatialSceneId.PassthroughMR));
            if (VerboseLogs) Debug.Log("[PhotonEnv] Switch reason=" + reason + " prev=" + previous + " target=" + target + " lastVirtual=" + LastVirtualScene);
            NotifySceneOrEdgeChanged();
        }

        private void ApplySceneImmediate(SpatialSceneId target, string reason)
        {
            StopCrossFade();
            if (target == SpatialSceneId.PassthroughMR)
            {
                bool ok = _adapter != null && _adapter.Capabilities.PassthroughSupported && _adapter.SetPassthroughEnabled(true);
                if (!ok)
                {
                    target = _state.ApplyUnavailableFallback();
                }
                else
                {
                    if (mainCamera != null)
                    {
                        mainCamera.clearFlags = CameraClearFlags.SolidColor;
                        bool isReal = _adapter != null && _adapter.Capabilities.IsRealHeadset;
                        mainCamera.backgroundColor = isReal ? new Color(0f, 0f, 0f, 0f) : editorSimulatedMrClearColor;
                    }
                    DeactivateAllVirtualRoots();
                    Shader.SetGlobalFloat(PropGlassBackdropAvailable, 0f);
                    ScheduleBoundarySuppressionForMr();
                    if (VerboseLogs) Debug.Log("[PhotonEnv] Immediate reason=" + reason + " scene=PassthroughMR");
                    NotifySceneOrEdgeChanged();
                    return;
                }
            }

            RestoreBoundaryNow("immediate_virtual_" + target);
            if (_adapter != null) _adapter.SetPassthroughEnabled(false);
            DeactivateAllVirtualRoots();

            SpatialSceneSpec spec = SpatialEnvironmentCatalog.GetSpec(target);
            if (mainCamera != null)
            {
                mainCamera.clearFlags = CameraClearFlags.SolidColor;
                mainCamera.backgroundColor = HasValidSceneRoot(target)
                    ? new Color(spec.ClearR, spec.ClearG, spec.ClearB, 1f)
                    : fallbackNonBlackClearColor;
            }
            if (HasValidSceneRoot(target))
            {
                SetSceneRootActive(target, true);
                SetSceneMaterialsAlpha(target, 1f);
                _renderedVirtualScene = target;
                _hasRenderedVirtual = true;
            }
            Shader.SetGlobalFloat(PropGlassBackdropAvailable, 1f);
            if (VerboseLogs) Debug.Log("[PhotonEnv] Immediate reason=" + reason + " scene=" + target);
            NotifySceneOrEdgeChanged();
        }

        private IEnumerator CrossFadeVirtualCoroutine(SpatialSceneId outgoing, SpatialSceneId incoming, bool fromMr)
        {
            SpatialSceneSpec inSpec = SpatialEnvironmentCatalog.GetSpec(incoming);
            Color targetClear = HasValidSceneRoot(incoming)
                ? new Color(inSpec.ClearR, inSpec.ClearG, inSpec.ClearB, 1f)
                : fallbackNonBlackClearColor;
            Color startClear = mainCamera != null ? mainCamera.backgroundColor : fallbackNonBlackClearColor;
            if (fromMr) startClear = targetClear;

            bool hasOut = !fromMr && outgoing != incoming && HasValidSceneRoot(outgoing);
            bool hasIn = HasValidSceneRoot(incoming);

            // Disable any third scene cleanly
            foreach (var kv in _sceneRoots)
            {
                if (kv.Key != incoming && (!hasOut || kv.Key != outgoing) && kv.Value != null)
                {
                    kv.Value.SetActive(false);
                }
            }

            // Round 5: Clean opaque-safe 380ms two-phase dip-and-emerge transition (zero Z-fighting or double-darkening on opaque 3D geometry!)
            float halfDur = CrossFadeDurationSec * 0.5f;
            if (hasOut)
            {
                SetSceneRootActive(outgoing, true);
                float elapsedOut = 0f;
                while (elapsedOut < halfDur)
                {
                    elapsedOut += Time.unscaledDeltaTime;
                    float t = Mathf.Clamp01(elapsedOut / halfDur);
                    float smooth = t * t * (3f - 2f * t);
                    SetSceneMaterialsAlpha(outgoing, 1f - smooth);
                    if (mainCamera != null) mainCamera.backgroundColor = Color.Lerp(startClear, targetClear, smooth * 0.5f);
                    yield return null;
                }
                SetSceneMaterialsAlpha(outgoing, 0f);
                SetSceneRootActive(outgoing, false);
            }

            if (hasIn)
            {
                SetSceneRootActive(incoming, true);
                SetSceneMaterialsAlpha(incoming, 0.08f);
                float elapsedIn = 0f;
                float inDur = hasOut ? halfDur : CrossFadeDurationSec;
                while (elapsedIn < inDur)
                {
                    elapsedIn += Time.unscaledDeltaTime;
                    float t = Mathf.Clamp01(elapsedIn / inDur);
                    float smooth = t * t * (3f - 2f * t);
                    SetSceneMaterialsAlpha(incoming, smooth);
                    if (mainCamera != null) mainCamera.backgroundColor = Color.Lerp(startClear, targetClear, hasOut ? (0.5f + smooth * 0.5f) : smooth);
                    yield return null;
                }
                SetSceneMaterialsAlpha(incoming, 1f);
                _renderedVirtualScene = incoming;
                _hasRenderedVirtual = true;
            }

            if (mainCamera != null)
            {
                mainCamera.clearFlags = CameraClearFlags.SolidColor;
                mainCamera.backgroundColor = targetClear;
            }
            _crossFadeCoroutine = null;
        }

        private void RegisterSceneRoot(SpatialSceneId id, GameObject root)
        {
            if (root == null) return;
            _sceneRoots[id] = root;
            var mats = new List<Material>();
            // Share one runtime clone per unique sharedMaterial across the entire scene (zero per-slat material explosion!)
            var clonedByAsset = new Dictionary<Material, Material>();
            Renderer[] renderers = root.GetComponentsInChildren<Renderer>(true);
            for (int i = 0; i < renderers.Length; i++)
            {
                Renderer r = renderers[i];
                if (r == null) continue;
                Material[] shared = r.sharedMaterials;
                if (shared == null || shared.Length == 0) continue;
                bool changed = false;
                for (int m = 0; m < shared.Length; m++)
                {
                    Material src = shared[m];
                    if (src == null) continue;
                    Material inst;
                    if (!clonedByAsset.TryGetValue(src, out inst))
                    {
                        inst = new Material(src);
                        // Existing Mars imports predate the builder's 8x setting. Keep their .meta intact.
                        if (id == SpatialSceneId.Mars && inst.HasProperty("_Dust"))
                        {
                            Texture dust = inst.GetTexture("_Dust");
                            if (dust != null && dust.anisoLevel < 8) dust.anisoLevel = 8;
                        }
                        clonedByAsset[src] = inst;
                        mats.Add(inst);
                    }
                    shared[m] = inst;
                    changed = true;
                }
                if (changed) r.sharedMaterials = shared;
            }
            _sceneMaterials[id] = mats;
            root.SetActive(false);
        }

        private bool HasValidSceneRoot(SpatialSceneId id)
        {
            return _sceneRoots.TryGetValue(id, out GameObject go) && go != null;
        }

        private void SetSceneRootActive(SpatialSceneId id, bool active)
        {
            if (_sceneRoots.TryGetValue(id, out GameObject go) && go != null) go.SetActive(active);
        }

        private void SetSceneMaterialsAlpha(SpatialSceneId id, float alpha)
        {
            if (!_sceneMaterials.TryGetValue(id, out List<Material> mats)) return;
            for (int i = 0; i < mats.Count; i++)
            {
                if (mats[i] != null && mats[i].HasProperty(PropEnvAlpha))
                {
                    mats[i].SetFloat(PropEnvAlpha, alpha);
                }
            }
        }

        private void DeactivateAllVirtualRoots()
        {
            foreach (var kv in _sceneRoots)
            {
                if (kv.Value != null) kv.Value.SetActive(false);
            }
            _hasRenderedVirtual = false;
        }

        private void PersistPreferences()
        {
            if (_state == null) return;
            PlayerPrefs.SetInt(PrefKeyActiveScene, (int)_state.PreferredScene);
            PlayerPrefs.SetInt(PrefKeyLastVirtual, (int)_state.LastVirtualScene);
            PlayerPrefs.Save();
        }

        private void NotifySceneOrEdgeChanged()
        {
            if (SceneOrEdgeChanged != null)
            {
                SceneOrEdgeChanged(CurrentScene, GetCurrentEdgeProfile());
            }
        }

        private void EnsureState()
        {
            if (_state == null)
            {
                _state = new SpatialEnvironmentState(SpatialSceneId.PassthroughMR, SpatialEnvironmentCatalog.DefaultVirtualScene);
            }
        }

        public static bool VerboseLogs = false;

        private void ScheduleBoundarySuppressionForMr()
        {
            StopBoundaryRetry();
            if (_adapter == null) return;

            string reason;
            bool ok = _adapter.TrySetBoundarySuppressed(true, out reason);
            LastBoundaryReason = reason;
            if (VerboseLogs) Debug.Log("[PhotonR3] BoundaryVisibility request=Suppress ok=" + ok + " reason=" + reason + " current=" + _adapter.CurrentBoundaryVisibility);

            if (!ok && isActiveAndEnabled && _adapter.Capabilities.IsRealHeadset &&
                (reason == "XR_BOUNDARY_VISIBILITY_SUPPRESSION_NOT_ALLOWED_META" || reason == "passthrough_not_active"))
            {
                _boundaryRetryCoroutine = StartCoroutine(RetryBoundarySuppressionWhileMr());
            }
        }

        private IEnumerator RetryBoundarySuppressionWhileMr()
        {
            const int maxAttempts = 24;
            for (int attempt = 1; attempt <= maxAttempts; attempt++)
            {
                yield return new WaitForSecondsRealtime(0.25f);
                if (CurrentScene != SpatialSceneId.PassthroughMR || _adapter == null || !_adapter.IsPassthroughActive)
                {
                    _boundaryRetryCoroutine = null;
                    yield break;
                }
                string reason;
                bool ok = _adapter.TrySetBoundarySuppressed(true, out reason);
                LastBoundaryReason = reason;
                if (ok || attempt == maxAttempts)
                {
                    if (VerboseLogs) Debug.Log("[PhotonR3] BoundaryVisibility retry=" + attempt + " request=Suppress ok=" + ok + " reason=" + reason + " current=" + _adapter.CurrentBoundaryVisibility);
                    _boundaryRetryCoroutine = null;
                    yield break;
                }
            }
            _boundaryRetryCoroutine = null;
        }

        private void RestoreBoundaryNow(string triggerReason)
        {
            StopBoundaryRetry();
            if (_adapter == null) return;

            string reason;
            bool ok = _adapter.TrySetBoundarySuppressed(false, out reason);
            LastBoundaryReason = reason;
            if (VerboseLogs) Debug.Log("[PhotonR3] BoundaryVisibility request=NotSuppressed trigger=" + triggerReason + " ok=" + ok + " reason=" + reason + " current=" + _adapter.CurrentBoundaryVisibility);
        }

        private void StopBoundaryRetry()
        {
            if (_boundaryRetryCoroutine != null)
            {
                StopCoroutine(_boundaryRetryCoroutine);
                _boundaryRetryCoroutine = null;
            }
        }

        private void StopCrossFade()
        {
            if (_crossFadeCoroutine != null)
            {
                StopCoroutine(_crossFadeCoroutine);
                _crossFadeCoroutine = null;
            }
        }

        private void OnDisable()
        {
            StopBoundaryRetry();
            StopCrossFade();
        }

        private void OnDestroy()
        {
            foreach (var kv in _sceneMaterials)
            {
                for (int i = 0; i < kv.Value.Count; i++)
                {
                    if (kv.Value[i] != null) Destroy(kv.Value[i]);
                }
            }
            _sceneMaterials.Clear();
        }
    }
}
