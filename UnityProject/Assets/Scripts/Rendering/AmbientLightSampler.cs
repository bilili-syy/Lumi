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
    public sealed class AmbientLightSampler : MonoBehaviour
    {
        private static readonly int PropPrevTex = Shader.PropertyToID("_PrevTex");
        private static readonly int PropTexelOffset = Shader.PropertyToID("_TexelOffset");
        private static readonly int PropBlendAlpha = Shader.PropertyToID("_BlendAlpha");
        private static readonly int PropMaxPeak = Shader.PropertyToID("_MaxPeak");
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
        private double _lastGlassRealtime = -1.0;
        /// <summary>R16: legacy coloured edge halo. Off to match Photon (alpha-only feather).</summary>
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
            // R16: the old coloured spill is gone; this setting is now Photon's edge softness level.
            switch (glowMode)
            {
                case AmbientGlowMode.Off: return "边缘:清晰";
                case AmbientGlowMode.Soft: return "边缘:柔和";
                default: return "边缘:自然";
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
            // Share the renderer instance owned by SpatialScreenController during playback.
            if (ambientGlowRenderer != null) ambientGlowMaterial = ambientGlowRenderer.material;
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

        public void SampleFrame(Texture videoTexture, float unusedFrameDeltaTime = 0f, bool forceImmediate = false)
        {
            if (videoTexture == null || _frozenForTransition)
            {
                return;
            }
            EnsureResources();
            if (!_initialized) return;

            // Real elapsed time between consecutive sampled video frames (fixes 30fps video in 90Hz XR under-accumulation!)
            double now = Time.realtimeSinceStartupAsDouble;
            float realDt;
            if (forceImmediate || _historyCleared || _lastSampleRealtime < 0.0)
            {
                realDt = 0.045f; // Controlled initial step on resume/first frame
            }
            else
            {
                double rawDt = now - _lastSampleRealtime;
                // Cap first step after pause recovery so glow eases smoothly without popping
                realDt = Mathf.Clamp((float)rawDt, 0.004f, 0.085f);
            }
            _lastSampleRealtime = now;

            // R16: no coloured edge halo any more. Only the 16x16 glass tint is refreshed, at most 10 Hz.
            if (!forceImmediate && !_historyCleared && now - _lastGlassRealtime < 0.1) return;
            _lastGlassRealtime = now;
            float glassAlpha = forceImmediate ? 0.75f : (_historyCleared ? 0.45f : AmbientColorSmoother.ComputeAlpha(farSpeedK, 0.1f));
            if (EdgeHaloEnabled)
            {
            // 1. Extract 4 directional edge bands (64x4, 4 inward taps spanning 1.2%-4.8% of short side)
            _blurMaterial.SetFloat(PropAspectRatio, _videoAspect);
            _blurMaterial.SetFloat(PropRotationDeg, _rotationDeg);
            _blurMaterial.SetFloat(PropFlipY, _flipY);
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

            // 4. Dual-speed temporal EMA smoothing
            float nearAlpha = forceImmediate ? 0.85f : (_historyCleared ? 0.55f : AmbientColorSmoother.ComputeAlpha(nearSpeedK, realDt));
            float farAlpha = forceImmediate ? 0.75f : (_historyCleared ? 0.45f : AmbientColorSmoother.ComputeAlpha(farSpeedK, realDt));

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

            // 5. Separate 16x16 low-frequency texture strictly for SpatialGlass panels
            Graphics.Blit(videoTexture, _rtGlassTempA);
            _blurMaterial.SetFloat(PropTexelOffset, 1.5f);
            Graphics.Blit(_rtGlassTempA, _rtGlassTempB, _blurMaterial, 0);
            RenderTexture glassPrev = SmoothedGlassAmbientTexture;
            RenderTexture glassNext = _glassLatestIsA ? _rtGlassB : _rtGlassA;
            _blurMaterial.SetTexture(PropPrevTex, glassPrev);
            _blurMaterial.SetFloat(PropBlendAlpha, glassAlpha);
            _blurMaterial.SetFloat(PropMaxPeak, 0.78f);
            Graphics.Blit(_rtGlassTempB, glassNext, _blurMaterial, 1);
            _glassLatestIsA = !_glassLatestIsA;

            _historyCleared = false;
            BindOutputs();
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

        private void ApplyModeAndEnvironment()
        {
            bool active = EdgeHaloEnabled && glowMode != AmbientGlowMode.Off;
            if (ambientGlowRenderer != null)
            {
                ambientGlowRenderer.enabled = active;
            }

            if (ambientGlowMaterial != null)
            {
                if (!active)
                {
                    ambientGlowMaterial.SetFloat(PropNearIntensity, 0f);
                    ambientGlowMaterial.SetFloat(PropFarIntensity, 0f);
                }
                else
                {
                    // Unified calibrated profile: MR stays unchanged (0.72 / 0.36 / 0.020 / 0.058),
                    // virtual dark scenes use restrained glow so dark backgrounds never bloom into a wide haze halo!
                    SpatialEdgeProfile p = _activeEdgeProfile ?? SpatialEnvironmentCatalog.ResolveEdgeProfile(
                        _isMrMode ? SpatialSceneId.PassthroughMR : SpatialEnvironmentCatalog.DefaultVirtualScene,
                        DarkEdgeCalibrationOverride.AutoSceneDefault);
                    // R18: Photon-like ambient light: a wider, softer spill of the picture's own edge colours
                    // that starts underneath the feathered edge. Scene profiles only scale its strength.
                    float modeScale = glowMode == AmbientGlowMode.Soft ? 0.7f : 1.0f;
                    float sceneScale = Mathf.Clamp(p.NearIntensity / 0.45f, 0.7f, 1.1f);
                    float nearInt = 0.34f * modeScale * sceneScale; // R19: user found R18 too strong
                    float farInt = 0.16f * modeScale * sceneScale;
                    float nearHw = 0.018f;
                    float farHw = 0.050f;

                    ambientGlowMaterial.SetFloat(PropNearIntensity, nearInt);
                    ambientGlowMaterial.SetFloat(PropFarIntensity, farInt);
                    ambientGlowMaterial.SetFloat(PropNearHalfWidth, nearHw);
                    ambientGlowMaterial.SetFloat(PropFarHalfWidth, farHw);
                }
            }

            // R16: glass panels keep their video-tinted frost regardless of the edge setting.
            Shader.SetGlobalFloat(PropGlobalAmbientStrength, 0.7f);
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
