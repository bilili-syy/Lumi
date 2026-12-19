using System;

namespace PhotonVR.Core
{
    public enum SpatialSceneId
    {
        PassthroughMR = 0,
        WarmLounge = 1,
        DuskLake = 2,
        MoonlitClouds = 3,
        // ID 4 was retired after R7. Keep saved scene IDs stable.
        Mars = 5,
        HomeTheater = 6
    }

    public enum DarkEdgeCalibrationOverride
    {
        AutoSceneDefault = 0,
        LegacyControl = 1,     // Original DarkTheater: near=0.86, far=0.56, nearHw=0.020, farHw=0.076, feather=0.016
        TightGlowKeepFeather = 2, // Tightened outer glow, keep 1.6% feather
        TightGlowFeather12 = 3,   // Tightened outer glow + 1.2% feather
        TightGlowFeather08 = 4    // Tightened outer glow + 0.8% feather
    }

    public sealed class SpatialEdgeProfile
    {
        public float FeatherWidth;
        public float NearIntensity;
        public float FarIntensity;
        public float NearHalfWidth;
        public float FarHalfWidth;
        public float SoftModeScale;

        public SpatialEdgeProfile Clone()
        {
            return new SpatialEdgeProfile
            {
                FeatherWidth = FeatherWidth,
                NearIntensity = NearIntensity,
                FarIntensity = FarIntensity,
                NearHalfWidth = NearHalfWidth,
                FarHalfWidth = FarHalfWidth,
                SoftModeScale = SoftModeScale
            };
        }
    }

    public sealed class SpatialSceneSpec
    {
        public SpatialSceneId Id;
        public string DisplayName;
        public string Subtitle;
        public bool IsVirtual;
        public bool IsDefaultVirtual;
        public float ClearR;
        public float ClearG;
        public float ClearB;
        public SpatialEdgeProfile StandardEdge;
    }

    /// <summary>
    /// Pure C# catalog of Quest 3 spatial viewing scenes & calibrated edge glow/feather profiles
    /// (docs/quest3-environments.md).
    /// - Preserves MR Passthrough edge parameters 100% untouched.
    /// - Selects WarmLounge ("暖灯静室") as first-time default virtual environment for long-session eye comfort.
    /// - Provides deterministic dark-scene edge calibration presets for exact same-frame A/B/C comparison.
    /// </summary>
    public static class SpatialEnvironmentCatalog
    {
        /// <summary>R16: 暮光木屋 / 湖畔栈台 / 月照雪岭 are kept in the build but hidden from the picker. Set true to restore them.</summary>
        public const bool ShowLegacyScenes = false;
        public const SpatialSceneId DefaultVirtualScene = ShowLegacyScenes ? SpatialSceneId.WarmLounge : SpatialSceneId.Mars;

        public static bool IsLegacyHidden(SpatialSceneId id)
        {
            return !ShowLegacyScenes &&
                (id == SpatialSceneId.WarmLounge || id == SpatialSceneId.MoonlitClouds); // R17: 湖畔栈台 is back
        }

        private static readonly SpatialSceneSpec[] Specs =
        {
            new SpatialSceneSpec
            {
                Id = SpatialSceneId.PassthroughMR,
                DisplayName = "真实透视",
                Subtitle = "现实空间自由观影",
                IsVirtual = false,
                IsDefaultVirtual = false,
                ClearR = 0f, ClearG = 0f, ClearB = 0f,
                StandardEdge = new SpatialEdgeProfile
                {
                    // Existing MR parameters: preserved 100% unchanged
                    FeatherWidth = 0.016f,
                    NearIntensity = 0.72f,
                    FarIntensity = 0.36f,
                    NearHalfWidth = 0.020f,
                    FarHalfWidth = 0.058f,
                    SoftModeScale = 0.62f
                }
            },
            new SpatialSceneSpec
            {
                Id = SpatialSceneId.WarmLounge,
                DisplayName = "暮光木屋",
                Subtitle = "暖光与山谷",
                IsVirtual = true,
                IsDefaultVirtual = true,
                ClearR = 0.042f, ClearG = 0.036f, ClearB = 0.038f,
                StandardEdge = new SpatialEdgeProfile
                {
                    FeatherWidth = 0.011f,
                    NearIntensity = 0.58f,
                    FarIntensity = 0.23f,
                    NearHalfWidth = 0.016f,
                    FarHalfWidth = 0.040f,
                    SoftModeScale = 0.62f
                }
            },
            new SpatialSceneSpec
            {
                Id = SpatialSceneId.DuskLake,
                DisplayName = "湖畔栈台",
                Subtitle = "静水与远岸",
                IsVirtual = true,
                IsDefaultVirtual = false,
                ClearR = 0.032f, ClearG = 0.044f, ClearB = 0.068f,
                StandardEdge = new SpatialEdgeProfile
                {
                    FeatherWidth = 0.011f,
                    NearIntensity = 0.56f,
                    FarIntensity = 0.22f,
                    NearHalfWidth = 0.015f,
                    FarHalfWidth = 0.038f,
                    SoftModeScale = 0.62f
                }
            },
            new SpatialSceneSpec
            {
                Id = SpatialSceneId.MoonlitClouds,
                DisplayName = "月照雪岭",
                Subtitle = "月光与林线",
                IsVirtual = true,
                IsDefaultVirtual = false,
                ClearR = 0.018f, ClearG = 0.028f, ClearB = 0.052f,
                StandardEdge = new SpatialEdgeProfile
                {
                    FeatherWidth = 0.010f,
                    NearIntensity = 0.52f,
                    FarIntensity = 0.19f,
                    NearHalfWidth = 0.015f,
                    FarHalfWidth = 0.036f,
                    SoftModeScale = 0.62f
                }
            },
            new SpatialSceneSpec
            {
                Id = SpatialSceneId.Mars,
                DisplayName = "火星 · 杰泽罗",
                Subtitle = "毅力号实拍全景",
                IsVirtual = true,
                ClearR = .33f, ClearG = .15f, ClearB = .086f,
                StandardEdge = new SpatialEdgeProfile
                {
                    FeatherWidth = .009f, NearIntensity = .43f, FarIntensity = .15f,
                    NearHalfWidth = .013f, FarHalfWidth = .033f, SoftModeScale = .6f
                }
            },
            new SpatialSceneSpec
            {
                // R17: indoor living room; the video docks into the wall-mounted TV.
                Id = SpatialSceneId.HomeTheater,
                DisplayName = "家庭影院",
                Subtitle = "墙上固定巨幕",
                IsVirtual = true,
                ClearR = 0.030f, ClearG = 0.028f, ClearB = 0.030f,
                StandardEdge = new SpatialEdgeProfile
                {
                    FeatherWidth = .010f, NearIntensity = .45f, FarIntensity = .16f,
                    NearHalfWidth = .013f, FarHalfWidth = .033f, SoftModeScale = .6f
                }
            }
        };

        public static int Count { get { return Specs.Length; } }

        public static SpatialSceneId RestoreScene(int value)
        {
            SpatialSceneId id = value == 4 ? DefaultVirtualScene : (SpatialSceneId)value;
            return IsLegacyHidden(id) ? DefaultVirtualScene : id;
        }

        public static SpatialSceneSpec GetSpec(SpatialSceneId id)
        {
            for (int i = 0; i < Specs.Length; i++)
            {
                if (Specs[i].Id == id) return Specs[i];
            }
            return Specs[0];
        }

        public static SpatialSceneSpec GetSpecByIndex(int index)
        {
            if (index < 0 || index >= Specs.Length) return Specs[0];
            return Specs[index];
        }

        public static SpatialEdgeProfile ResolveEdgeProfile(SpatialSceneId sceneId, DarkEdgeCalibrationOverride calibOverride)
        {
            SpatialSceneSpec spec = GetSpec(sceneId);
            if (!spec.IsVirtual || calibOverride == DarkEdgeCalibrationOverride.AutoSceneDefault)
            {
                return spec.StandardEdge.Clone();
            }

            switch (calibOverride)
            {
                case DarkEdgeCalibrationOverride.LegacyControl:
                    return new SpatialEdgeProfile
                    {
                        FeatherWidth = 0.016f,
                        NearIntensity = 0.86f,
                        FarIntensity = 0.56f,
                        NearHalfWidth = 0.020f,
                        FarHalfWidth = 0.076f,
                        SoftModeScale = 0.62f
                    };
                case DarkEdgeCalibrationOverride.TightGlowKeepFeather:
                    return new SpatialEdgeProfile
                    {
                        FeatherWidth = 0.016f,
                        NearIntensity = 0.54f,
                        FarIntensity = 0.20f,
                        NearHalfWidth = 0.015f,
                        FarHalfWidth = 0.038f,
                        SoftModeScale = 0.62f
                    };
                case DarkEdgeCalibrationOverride.TightGlowFeather12:
                    return new SpatialEdgeProfile
                    {
                        FeatherWidth = 0.012f,
                        NearIntensity = 0.54f,
                        FarIntensity = 0.20f,
                        NearHalfWidth = 0.015f,
                        FarHalfWidth = 0.038f,
                        SoftModeScale = 0.62f
                    };
                case DarkEdgeCalibrationOverride.TightGlowFeather08:
                    return new SpatialEdgeProfile
                    {
                        FeatherWidth = 0.008f,
                        NearIntensity = 0.54f,
                        FarIntensity = 0.20f,
                        NearHalfWidth = 0.015f,
                        FarHalfWidth = 0.038f,
                        SoftModeScale = 0.62f
                    };
                default:
                    return spec.StandardEdge.Clone();
            }
        }
    }

    /// <summary>
    /// Pure C# state & preference manager for active scene, last-used virtual scene,
    /// immersive entry/exit restoration, and temporary passthrough peek isolation.
    /// </summary>
    public sealed class SpatialEnvironmentState
    {
        public SpatialSceneId ActiveScene { get; private set; }
        public SpatialSceneId PreferredScene { get; private set; }
        public SpatialSceneId LastVirtualScene { get; private set; }
        public bool IsTemporaryPeekActive { get; private set; }
        public bool IsImmersiveSessionActive { get; private set; }

        private SpatialSceneId _sceneBeforeImmersive = SpatialSceneId.PassthroughMR;
        private SpatialSceneId _sceneBeforePeek = SpatialSceneId.PassthroughMR;

        public SpatialEnvironmentState(
            SpatialSceneId initialScene = SpatialSceneId.PassthroughMR,
            SpatialSceneId initialLastVirtual = SpatialEnvironmentCatalog.DefaultVirtualScene)
        {
            LastVirtualScene = IsVirtual(initialLastVirtual)
                ? initialLastVirtual
                : SpatialEnvironmentCatalog.DefaultVirtualScene;
            ActiveScene = initialScene;
            PreferredScene = initialScene;
            if (IsVirtual(initialScene))
            {
                LastVirtualScene = initialScene;
            }
        }

        public static bool IsVirtual(SpatialSceneId id)
        {
            return id != SpatialSceneId.PassthroughMR;
        }

        /// <summary>
        /// Explicit user scene selection (from Scene Picker or A/M toggle). Updates persisted preference.
        /// </summary>
        public SpatialSceneId SelectUserScene(SpatialSceneId requested)
        {
            IsTemporaryPeekActive = false;
            ActiveScene = requested;
            PreferredScene = requested;
            if (IsVirtual(requested))
            {
                LastVirtualScene = requested;
            }
            return ActiveScene;
        }

        /// <summary>
        /// Quick A-button / M-key toggle between MR Passthrough and LastVirtualScene (default WarmLounge).
        /// </summary>
        public SpatialSceneId TogglePassthroughAndLastVirtual()
        {
            if (ActiveScene == SpatialSceneId.PassthroughMR)
            {
                return SelectUserScene(LastVirtualScene);
            }
            return SelectUserScene(SpatialSceneId.PassthroughMR);
        }

        /// <summary>
        /// Enters manual immersive mode: uses LastVirtualScene when coming from MR; keeps current virtual scene when already virtual.
        /// Does NOT overwrite PreferredScene when exiting later.
        /// </summary>
        public SpatialSceneId EnterManualImmersive()
        {
            if (IsImmersiveSessionActive) return ActiveScene;
            IsImmersiveSessionActive = true;
            _sceneBeforeImmersive = ActiveScene;
            if (ActiveScene == SpatialSceneId.PassthroughMR)
            {
                ActiveScene = LastVirtualScene;
            }
            return ActiveScene;
        }

        public SpatialSceneId ExitManualImmersive()
        {
            if (!IsImmersiveSessionActive) return ActiveScene;
            IsImmersiveSessionActive = false;
            ActiveScene = _sceneBeforeImmersive;
            return ActiveScene;
        }

        /// <summary>
        /// Temporary passthrough peek (e.g. checking phone SMS during login): NEVER overwrites PreferredScene or LastVirtualScene!
        /// </summary>
        public SpatialSceneId SetTemporaryPassthroughPeek(bool enablePeek)
        {
            if (enablePeek)
            {
                if (!IsTemporaryPeekActive)
                {
                    _sceneBeforePeek = ActiveScene;
                    IsTemporaryPeekActive = true;
                }
                ActiveScene = SpatialSceneId.PassthroughMR;
                return ActiveScene;
            }

            if (IsTemporaryPeekActive)
            {
                IsTemporaryPeekActive = false;
                ActiveScene = _sceneBeforePeek;
            }
            return ActiveScene;
        }

        /// <summary>
        /// Called when a requested scene fails to activate (e.g. passthrough unavailable):
        /// falls back cleanly to LastVirtualScene without losing user's virtual preference.
        /// </summary>
        public SpatialSceneId ApplyUnavailableFallback()
        {
            ActiveScene = LastVirtualScene;
            return ActiveScene;
        }
    }
}
