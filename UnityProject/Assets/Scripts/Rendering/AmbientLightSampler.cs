using PhotonVR.Core;
using UnityEngine;

namespace PhotonVR.Rendering
{
    public enum AmbientGlowMode
    {
        Off = 0,
        Soft = 1,
        Standard = 2
    }

    /// <summary>
    /// P1 GPU-only 4-Edge-Band Directional Ambient Sampler (64x4 near + 64x4 far) + 16x16 low-frequency glass RT:
    /// - Extracts 4 dedicated edge strips (64 samples x 4 inward taps covering 1%-5% of short side) respecting rotation/flip.
    /// - 1D along-edge smoothing keeps local color variations crisp (sunset orange stays near sunset, mountains stay dark).
    /// - Dual-speed temporal EMA using REAL elapsed time between consecutive video frames (Near ~90ms, Far ~200ms).
    /// - Supports Off / Soft / Standard modes + MR vs Theater automatic scatter calibration.
    /// - Disables glow renderer & clears history when Off; immediately samples current paused frame when re-enabled.
    /// </summary>
    [DefaultExecutionOrder(60)] // Read the final quad transform after screen layout and composition updates.
    public sealed class AmbientLightSampler : MonoBehaviour
    {
        private static readonly int PropPrevTex = Shader.PropertyToID("_PrevTex");
        private static readonly int PropTexelOffset = Shader.PropertyToID("_TexelOffset");
        private static readonly int PropBlendAlpha = Shader.PropertyToID("_BlendAlpha");
        private static readonly int PropMaxPeak = Shader.PropertyToID("_MaxPeak");
        private static readonly int PropMaxLumaDelta = Shader.PropertyToID("_MaxLumaDelta");
        private static readonly int PropAspectRatio = Shader.PropertyToID("_AspectRatio");
        private static readonly int PropRotationDeg = Shader.PropertyToID("_RotationDeg");
        private static readonly int PropFlipY = Shader.PropertyToID("_FlipY");

        private static readonly int PropNearEdgeTex = Shader.PropertyToID("_NearEdgeTex");
        private static readonly int PropFarEdgeTex = Shader.PropertyToID("_FarEdgeTex");
        private static readonly int PropNearIntensity = Shader.PropertyToID("_NearIntensity");
        private static readonly int PropFarIntensity = Shader.PropertyToID("_FarIntensity");
        private static readonly int PropNearHalfWidth = Shader.PropertyToID("_NearHalfWidth");
        private static readonly int PropFarHalfWidth = Shader.PropertyToID("_FarHalfWidth");

        private static readonly int PropGlobalAmbientTex = Shader.PropertyToID("_PhotonAmbientTex");
        private static readonly int PropGlobalAmbientStrength = Shader.PropertyToID("_PhotonAmbientStrength");

        private static readonly int PropMr = Shader.PropertyToID("_PhotonIsMR");
        private static readonly int PropDimming = Shader.PropertyToID("_Dimming");
        private static readonly int PropIntensity = Shader.PropertyToID("_AmbientIntensity");
        private static readonly int PropScreenMatrix = Shader.PropertyToID("_WorldToVideo");
        private static readonly int PropScreenSize = Shader.PropertyToID("_ScreenSizeMeters");
        private const string IntensityKey = "photonvr.ambient.intensity";
        private const string DimmingKey = "photonvr.mr.dimming";
        private float _intensity = 1f, _dimming = .25f;
        [SerializeField] private Renderer washDome;
        [SerializeField] private SpatialScreenController screen;
        [SerializeField] private Camera mainCamera;
        private Material _washMaterial;
        private Mesh _washMesh;
        private bool _lightLogPending;
        private double _nextLightLog;
        private string _lightSource;

        public float AmbientIntensity
        {
            get => _intensity;
            set
            {
                SetLightPreview(value, _dimming);
                PlayerPrefs.SetFloat(IntensityKey, _intensity);
            }
        }

        public float PassthroughDimming
        {
            get => _dimming;
            set
            {
                SetLightPreview(_intensity, value);
                PlayerPrefs.SetFloat(DimmingKey, _dimming);
            }
        }

        internal void SetLightPreview(float intensity, float dimming)
        {
            _intensity = Mathf.Clamp(intensity, 0f, 1.5f);
            _dimming = Mathf.Clamp(dimming, 0f, .85f);
            ApplyModeAndEnvironment();
        }

        public void ConfigureWash(Renderer dome, SpatialScreenController controller, Camera camera)
        {
            washDome = dome;
            screen = controller;
            mainCamera = camera;
        }

        internal void RequestLightLog(string source)
        {
            _lightLogPending = true;
            _lightSource = source;
        }

        public static bool VerboseLogs = false;

        private void ReportLighting()
        {
            double now = Time.unscaledTimeAsDouble;
            if (now < _nextLightLog) return;
            _nextLightLog = now + .35;
            _lightLogPending = false;
            if (!VerboseLogs) return;
            bool wash = washDome != null && washDome.enabled && washDome.gameObject.activeInHierarchy;
            bool glow = ambientGlowRenderer != null && ambientGlowRenderer.enabled && ambientGlowRenderer.gameObject.activeInHierarchy;
            Debug.Log($"[PhotonLight] intensity={_intensity:F2} dimming={_dimming:F2} isMr={_isMrMode} washEnabled={wash} glowEnabled={glow} mode={glowMode} source={_lightSource}");
        }

        [Header("P1 Edge-Band Parameters")]
        [SerializeField] private int edgeSamples = 64;
        [SerializeField] private float nearSpeedK = 11.1f; // ~90 ms response
        [SerializeField] private float farSpeedK = 5.0f;   // ~200 ms response
        [SerializeField] private float maxChannelPeak = 0.90f;
        [SerializeField] private AmbientGlowMode glowMode = AmbientGlowMode.Standard;

        [Header("Scene References")]
        [SerializeField] private Shader kawaseBlurShader;
        [SerializeField] private Material ambientGlowMaterial;
        [SerializeField] private Renderer ambientGlowRenderer;

        private Material _blurMaterial;

        // 64x4 4-edge-band RTs (Near + Far ping-pong pairs)
        private RenderTexture _rtEdgeRaw;
        private RenderTexture _rtEdgeNearBlur;
        private RenderTexture _rtEdgeFarTemp;
        private RenderTexture _rtEdgeFarBlur;
        private RenderTexture _rtNearA;
        private RenderTexture _rtNearB;
        private RenderTexture _rtFarA;
        private RenderTexture _rtFarB;
        private bool _nearLatestIsA = true;
        private bool _farLatestIsA = true;

        // Dedicated 16x16 low-frequency RT strictly for SpatialGlass panels
        private RenderTexture _rtGlassTempA;
        private RenderTexture _rtGlassTempB;
        private RenderTexture _rtGlassA;
        private RenderTexture _rtGlassB;
        private bool _glassLatestIsA = true;

        private bool _initialized;
        private bool _isMrMode = true;
        private bool _historyCleared = true;
        private bool _frozenForTransition = false;
        private SpatialEdgeProfile _activeEdgeProfile = SpatialEnvironmentCatalog.ResolveEdgeProfile(SpatialSceneId.PassthroughMR, DarkEdgeCalibrationOverride.AutoSceneDefault);
        private float _videoAspect = 9f / 16f;
        private float _rotationDeg = 0f;
        private float _flipY = 0f;
        private double _lastSampleRealtime = -1.0;
        /// <summary>Controls edge bands independently from the low-frequency room and UI tint.</summary>
        public static bool EdgeHaloEnabled = true; // R18: Photon-style ambient light is back, on top of the alpha feather
        private AmbientGlowMode _lastNonOffMode = AmbientGlowMode.Standard;

        public AmbientGlowMode Mode
        {
            get { return glowMode; }
            set { SetMode(value); }
        }

        public bool AmbientEnabled
        {
            get { return glowMode != AmbientGlowMode.Off; }
            set
            {
                if (value)
                {
                    SetMode(_lastNonOffMode == AmbientGlowMode.Off ? AmbientGlowMode.Standard : _lastNonOffMode);
                }
                else
                {
                    SetMode(AmbientGlowMode.Off);
                }
            }
        }

        public RenderTexture SmoothedNearBandTexture { get { return _nearLatestIsA ? _rtNearA : _rtNearB; } }
        public RenderTexture SmoothedFarBandTexture { get { return _farLatestIsA ? _rtFarA : _rtFarB; } }
        public RenderTexture SmoothedGlassAmbientTexture { get { return _glassLatestIsA ? _rtGlassA : _rtGlassB; } }

        public void Configure(Shader blurShader, Material glowMaterial, Renderer glowRenderer = null)
        {
            kawaseBlurShader = blurShader;
            ambientGlowMaterial = glowMaterial;
            if (glowRenderer != null) ambientGlowRenderer = glowRenderer;
            EnsureResources();
            ApplyModeAndEnvironment();
        }

        public void SetMode(AmbientGlowMode next)
        {
            if (next != AmbientGlowMode.Off) _lastNonOffMode = next;
            glowMode = next;
            PhotonFeatherState.SetSoftness(next == AmbientGlowMode.Off ? 0f : (next == AmbientGlowMode.Soft ? 0.5f : 1f));
            if (glowMode == AmbientGlowMode.Off)
            {
                ResetAmbient();
            }
            ApplyModeAndEnvironment();
        }

        public AmbientGlowMode CycleMode()
        {
            if (_intensity <= 0f)
            {
                AmbientIntensity = 1f;
                SetMode(AmbientGlowMode.Soft);
                return glowMode;
            }
            switch (glowMode)
            {
                case AmbientGlowMode.Off: SetMode(AmbientGlowMode.Soft); break;
                case AmbientGlowMode.Soft: SetMode(AmbientGlowMode.Standard); break;
                default: SetMode(AmbientGlowMode.Off); break;
            }
            return glowMode;
        }

        public string GetModeDisplayName()
        {
            if (_intensity <= 0f) return UiStrings.GlowOff;
            switch (glowMode)
            {
                case AmbientGlowMode.Off: return UiStrings.GlowOff;
                case AmbientGlowMode.Soft: return UiStrings.GlowSoft;
                default: return UiStrings.GlowStandard;
            }
        }

        public void SetEnvironmentIsMr(bool isMr)
        {
            _isMrMode = isMr;
            _activeEdgeProfile = SpatialEnvironmentCatalog.ResolveEdgeProfile(
                isMr ? SpatialSceneId.PassthroughMR : SpatialEnvironmentCatalog.DefaultVirtualScene,
                DarkEdgeCalibrationOverride.AutoSceneDefault);
            ApplyModeAndEnvironment();
        }

        /// <summary>
        /// Unified edge-profile entry point (docs/quest3-environments.md):
        /// Both MR and virtual dark scenes share one authoritative calibrated parameter source across mode/scene switches.
        /// Turning Ambilight OFF disables ONLY video edge glow while preserving virtual environment architectural lighting!
        /// </summary>
        public void SetSceneEdgeProfile(SpatialEdgeProfile profile, bool isMr)
        {
            _isMrMode = isMr;
            if (profile != null)
            {
                _activeEdgeProfile = profile.Clone();
            }
            ApplyModeAndEnvironment();
        }

        public void SetVideoTransform(float displayAspect, int rotationDeg, bool flipY)
        {
            _videoAspect = Mathf.Clamp(displayAspect, 0.35f, 2.8f);
            _rotationDeg = ((rotationDeg % 360) + 360) % 360;
            _flipY = flipY ? 1f : 0f;
        }

        public void SetFlipY(bool flipY)
        {
            _flipY = flipY ? 1f : 0f;
        }

        private void Awake()
        {
            _intensity = Mathf.Clamp(PlayerPrefs.GetFloat(IntensityKey, 1f), 0f, 1.5f);
            _dimming = Mathf.Clamp(PlayerPrefs.GetFloat(DimmingKey, .25f), 0f, .85f);
            if (washDome != null)
            {
                _washMaterial = washDome.material;
                if (mainCamera == null) mainCamera = Camera.main;
                var dome = washDome.transform;
                dome.SetParent(null, false);
                dome.localScale = Vector3.one;
                _washMesh = SpatialPanoramaDomeController.BuildSphere(false, inward: true);
                _washMesh.name = "MrAmbientWashInterior";
                _washMesh.bounds = new Bounds(Vector3.zero, Vector3.one * 200f);
                washDome.GetComponent<MeshFilter>().sharedMesh = _washMesh;
            }
            // Screen.Awake owns the material instance. Never ask the renderer for a second clone.
            if (screen != null && screen.AmbientGlowMaterial != null) ambientGlowMaterial = screen.AmbientGlowMaterial;
            else if (ambientGlowRenderer != null) ambientGlowMaterial = ambientGlowRenderer.material;
            EnsureResources();
            ApplyModeAndEnvironment();
        }

        private void EnsureResources()
        {
            if (_initialized) return;

            if (kawaseBlurShader == null)
            {
                kawaseBlurShader = Shader.Find("PhotonVR/AmbientKawaseBlur");
            }
            if (kawaseBlurShader == null)
            {
                Debug.LogWarning("[AmbientLightSampler] Missing shader PhotonVR/AmbientKawaseBlur");
                return;
            }

            _blurMaterial = new Material(kawaseBlurShader) { hideFlags = HideFlags.HideAndDontSave };
            int w = Mathf.Clamp(edgeSamples, 32, 64);

            _rtEdgeRaw = CreateRT("Ambient_EdgeRaw", w, 4);
            _rtEdgeNearBlur = CreateRT("Ambient_EdgeNearBlur", w, 4);
            _rtEdgeFarTemp = CreateRT("Ambient_EdgeFarTemp", w, 4);
            _rtEdgeFarBlur = CreateRT("Ambient_EdgeFarBlur", w, 4);
            _rtNearA = CreateRT("Ambient_NearA", w, 4);
            _rtNearB = CreateRT("Ambient_NearB", w, 4);
            _rtFarA = CreateRT("Ambient_FarA", w, 4);
            _rtFarB = CreateRT("Ambient_FarB", w, 4);

            _rtGlassTempA = CreateRT("Ambient_GlassTempA", 16, 16);
            _rtGlassTempB = CreateRT("Ambient_GlassTempB", 16, 16);
            _rtGlassA = CreateRT("Ambient_GlassA", 16, 16);
            _rtGlassB = CreateRT("Ambient_GlassB", 16, 16);

            ResetAmbient();
            _initialized = true;
        }

        /// <summary>
        /// Sample a video texture using real elapsed time since the previous sample.
        /// Pass forceImmediate=true when re-enabling glow on a paused frame or right after a video switch.
        /// </summary>
        public void SetFrozenForTransition(bool frozen)
        {
            _frozenForTransition = frozen;
        }

        public static bool TryGetSampleDelta(double now, ref double lastSample, bool force, out float delta)
        {
            double elapsed = now - lastSample;
            delta = 0f;
            if (!force && lastSample >= 0 && elapsed < 0.05 - 1e-6) return false;
            delta = force || lastSample < 0 ? .045f : Mathf.Clamp((float)elapsed, .004f, .25f);
            lastSample = now;
            return true;
        }

        public void SampleFrame(Texture videoTexture, float unusedFrameDeltaTime = 0f, bool forceImmediate = false)
        {
            if (videoTexture == null || _frozenForTransition || !AmbientEnabled || _intensity <= 0f)
            {
                return;
            }
            EnsureResources();
            if (!_initialized) return;

            if (!TryGetSampleDelta(Time.realtimeSinceStartupAsDouble, ref _lastSampleRealtime, forceImmediate, out float realDt)) return;
            float glassAlpha = forceImmediate ? 0.75f : (_historyCleared ? 0.45f : AmbientColorSmoother.ComputeAlpha(FarResponse, realDt));
            _blurMaterial.SetFloat(PropAspectRatio, _videoAspect);
            _blurMaterial.SetFloat(PropRotationDeg, _rotationDeg);
            _blurMaterial.SetFloat(PropFlipY, _flipY);
            if (EdgeHaloEnabled) SampleEdgeBands(videoTexture, forceImmediate, realDt);

            // Rotate/flip only the source, before the display-space blur and EMA.
            Graphics.Blit(videoTexture, _rtGlassTempA, _blurMaterial, 4);
            _blurMaterial.SetFloat(PropTexelOffset, 1.5f);
            Graphics.Blit(_rtGlassTempA, _rtGlassTempB, _blurMaterial, 0);
            RenderTexture glassNext = _glassLatestIsA ? _rtGlassB : _rtGlassA;
            _blurMaterial.SetTexture(PropPrevTex, SmoothedGlassAmbientTexture);
            _blurMaterial.SetFloat(PropBlendAlpha, glassAlpha);
            // Glass shares the temporal pass, but always keeps its original response and no rate limit.
            _blurMaterial.SetFloat(PropMaxLumaDelta, 0f);
            _blurMaterial.SetFloat(PropMaxPeak, 0.78f);
            Graphics.Blit(_rtGlassTempB, glassNext, _blurMaterial, 1);
            _glassLatestIsA = !_glassLatestIsA;
            _historyCleared = false;
            BindOutputs();
        }

        // At 15–20 Hz, three MR samples should replace most of a previous scene's color.
        private float FarResponse => _isMrMode ? Mathf.Max(farSpeedK, 12f) : farSpeedK;

        private void SampleEdgeBands(Texture videoTexture, bool forceImmediate, float realDt)
        {
            Graphics.Blit(videoTexture, _rtEdgeRaw, _blurMaterial, 2);

            // 2. Near band silky 2-pass 1D smooth (melts sharp bright/dark edge hotspots into even perimeter glow)
            _blurMaterial.SetFloat(PropTexelOffset, 2.2f);
            Graphics.Blit(_rtEdgeRaw, _rtEdgeFarTemp, _blurMaterial, 3);
            _blurMaterial.SetFloat(PropTexelOffset, 4.2f);
            Graphics.Blit(_rtEdgeFarTemp, _rtEdgeNearBlur, _blurMaterial, 3);

            // 3. Far band wide 2-pass 1D smooth (cloud-soft wrap-around scatter with zero cross-edge bleed)
            _blurMaterial.SetFloat(PropTexelOffset, 6.5f);
            Graphics.Blit(_rtEdgeNearBlur, _rtEdgeFarTemp, _blurMaterial, 3);
            _blurMaterial.SetFloat(PropTexelOffset, 11.5f);
            Graphics.Blit(_rtEdgeFarTemp, _rtEdgeFarBlur, _blurMaterial, 3);

            // Virtual edge timing is independent of the legacy speeds serialized in existing scenes.
            float nearK = _isMrMode ? Mathf.Max(nearSpeedK, 16f) : AmbientColorSmoother.VirtualNearSpeed;
            float farK = _isMrMode ? FarResponse : AmbientColorSmoother.VirtualFarSpeed;
            float nearAlpha = forceImmediate ? 0.85f : (_historyCleared ? 0.55f : AmbientColorSmoother.ComputeAlpha(nearK, realDt));
            float farAlpha = forceImmediate ? 0.75f : (_historyCleared ? 0.45f : AmbientColorSmoother.ComputeAlpha(farK, realDt));
            float maxDelta = _isMrMode || forceImmediate || _historyCleared ? 0f : AmbientColorSmoother.VirtualMaxLumaRate * realDt;
            _blurMaterial.SetFloat(PropMaxLumaDelta, maxDelta);

            RenderTexture nearPrev = SmoothedNearBandTexture;
            RenderTexture nearNext = _nearLatestIsA ? _rtNearB : _rtNearA;
            _blurMaterial.SetTexture(PropPrevTex, nearPrev);
            _blurMaterial.SetFloat(PropBlendAlpha, nearAlpha);
            _blurMaterial.SetFloat(PropMaxPeak, maxChannelPeak);
            Graphics.Blit(_rtEdgeNearBlur, nearNext, _blurMaterial, 1);
            _nearLatestIsA = !_nearLatestIsA;

            RenderTexture farPrev = SmoothedFarBandTexture;
            RenderTexture farNext = _farLatestIsA ? _rtFarB : _rtFarA;
            _blurMaterial.SetTexture(PropPrevTex, farPrev);
            _blurMaterial.SetFloat(PropBlendAlpha, farAlpha);
            _blurMaterial.SetFloat(PropMaxPeak, maxChannelPeak);
            Graphics.Blit(_rtEdgeFarBlur, farNext, _blurMaterial, 1);
            _farLatestIsA = !_farLatestIsA;
        }

        public void ResetAmbient()
        {
            _historyCleared = true;
            _lastSampleRealtime = -1.0;
            ClearRT(_rtNearA);
            ClearRT(_rtNearB);
            ClearRT(_rtFarA);
            ClearRT(_rtFarB);
            ClearRT(_rtGlassA);
            ClearRT(_rtGlassB);
            BindOutputs();
        }

        private void BindOutputs()
        {
            if (ambientGlowMaterial != null)
            {
                if (SmoothedNearBandTexture != null) ambientGlowMaterial.SetTexture(PropNearEdgeTex, SmoothedNearBandTexture);
                if (SmoothedFarBandTexture != null) ambientGlowMaterial.SetTexture(PropFarEdgeTex, SmoothedFarBandTexture);
            }
            if (SmoothedGlassAmbientTexture != null)
            {
                Shader.SetGlobalTexture(PropGlobalAmbientTex, SmoothedGlassAmbientTexture);
            }
        }

        public static Vector3 ResolveIntensities(SpatialEdgeProfile profile, AmbientGlowMode mode, float intensity)
        {
            float scale = mode == AmbientGlowMode.Off ? 0f : mode == AmbientGlowMode.Soft ? profile.SoftModeScale : 1f;
            float strength = scale * Mathf.Clamp(intensity, 0f, 1.5f);
            return new Vector3(profile.NearIntensity * strength, profile.FarIntensity * strength, strength);
        }

        private float _environmentExposure = 1f;

        public void SetEnvironmentExposure(float exposure)
        {
            if (_environmentExposure == exposure) return;
            _environmentExposure = exposure;
            ApplyEdgeIntensity(ResolveIntensities(_activeEdgeProfile, glowMode, _intensity));
        }

        private void ApplyEdgeIntensity(Vector3 light)
        {
            if (ambientGlowMaterial == null) return;
            // Scene shaders already scale their own bounce. Keep the MR wash and UI inputs untouched.
            float gain = _isMrMode || _panorama ? 1f : _environmentExposure;
            ambientGlowMaterial.SetFloat(PropNearIntensity, light.x * gain);
            ambientGlowMaterial.SetFloat(PropFarIntensity, light.y * gain);
        }

        private bool _panorama;
        public void SetPanorama(bool active)
        {
            if (_panorama == active) return;
            _panorama = active;
            ApplyModeAndEnvironment();
        }

        private void ApplyModeAndEnvironment()
        {
            SpatialEdgeProfile p = _activeEdgeProfile;
            Vector3 light = ResolveIntensities(p, glowMode, _intensity);
            if (ambientGlowRenderer != null) ambientGlowRenderer.enabled = !_panorama && EdgeHaloEnabled && light.z > 0f;
            if (ambientGlowMaterial != null)
            {
                ApplyEdgeIntensity(light);
                float widthScale = _isMrMode ? .88f + .8f * light.z : 1f;
                ambientGlowMaterial.SetFloat(PropNearHalfWidth, p.NearHalfWidth * widthScale);
                ambientGlowMaterial.SetFloat(PropFarHalfWidth, p.FarHalfWidth * widthScale);
            }
            Shader.SetGlobalFloat(PropMr, _isMrMode ? 1f : 0f);
            Shader.SetGlobalFloat(PropGlobalAmbientStrength, light.z);
            if (_washMaterial != null)
            {
                _washMaterial.SetFloat(PropDimming, _dimming);
                _washMaterial.SetFloat(PropIntensity, light.z);
                washDome.enabled = !_panorama && _isMrMode && (_dimming > 0f || light.z > 0f);
                if (washDome.enabled) RefreshWashGeometry();
            }
            RequestLightLog("state");
        }

        private void OnEnable() => Application.onBeforeRender += LockWashCenter;
        private void OnDisable() => Application.onBeforeRender -= LockWashCenter;

        private void LockWashCenter()
        {
            if (mainCamera != null && washDome != null && washDome.enabled)
                washDome.transform.position = mainCamera.transform.position;
        }

        private void LateUpdate()
        {
            if (_lightLogPending) ReportLighting();
            RefreshWashGeometry();
        }

        private void RefreshWashGeometry()
        {
            LockWashCenter();
            if (_washMaterial == null || washDome == null || !washDome.enabled || screen == null) return;
            Transform quad = screen.ScreenQuadTransform;
            if (quad == null) return;
            screen.GetCurrentSizeMeters(out float w, out float h);
            float arc = screen.CurrentCurvatureDegrees * Mathf.Deg2Rad;
            float radius = arc > .001f ? w / arc : 0f;
            float halfChord = radius > 0f ? radius * Mathf.Sin(arc * .5f) : w * .5f;
            Shader.SetGlobalMatrix(PropScreenMatrix, quad.worldToLocalMatrix);
            Shader.SetGlobalVector(PropScreenSize, new Vector4(halfChord, h * .5f, radius, 0f));
        }

        private static RenderTexture CreateRT(string name, int width, int height)
        {
            var rt = new RenderTexture(width, height, 0, RenderTextureFormat.ARGB32)
            {
                name = name,
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                useMipMap = false,
                autoGenerateMips = false
            };
            rt.Create();
            return rt;
        }

        private static void ClearRT(RenderTexture rt)
        {
            if (rt == null) return;
            RenderTexture prev = RenderTexture.active;
            RenderTexture.active = rt;
            GL.Clear(false, true, Color.black);
            RenderTexture.active = prev;
        }

        private void OnDestroy()
        {
            if (_washMesh != null) Destroy(_washMesh);
            if (_washMaterial != null) Destroy(_washMaterial);
            Shader.SetGlobalFloat(PropGlobalAmbientStrength, 0f);
            ReleaseRT(ref _rtEdgeRaw);
            ReleaseRT(ref _rtEdgeNearBlur);
            ReleaseRT(ref _rtEdgeFarTemp);
            ReleaseRT(ref _rtEdgeFarBlur);
            ReleaseRT(ref _rtNearA);
            ReleaseRT(ref _rtNearB);
            ReleaseRT(ref _rtFarA);
            ReleaseRT(ref _rtFarB);
            ReleaseRT(ref _rtGlassTempA);
            ReleaseRT(ref _rtGlassTempB);
            ReleaseRT(ref _rtGlassA);
            ReleaseRT(ref _rtGlassB);
            if (_blurMaterial != null)
            {
                Destroy(_blurMaterial);
                _blurMaterial = null;
            }
            _initialized = false;
        }

        private static void ReleaseRT(ref RenderTexture rt)
        {
            if (rt != null)
            {
                rt.Release();
                Destroy(rt);
                rt = null;
            }
        }
    }
}
