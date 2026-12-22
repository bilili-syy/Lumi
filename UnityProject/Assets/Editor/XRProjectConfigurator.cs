using System;
using System.IO;
using UnityEditor;
using UnityEditor.XR.Management;
using UnityEditor.XR.Management.Metadata;
using UnityEditor.XR.OpenXR.Features;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.XR.ARFoundation;
using UnityEngine.XR.Management;
using UnityEngine.XR.OpenXR;
using UnityEngine.XR.OpenXR.Features;
using UnityEngine.XR.OpenXR.Features.Extensions.PerformanceSettings;

namespace PhotonVR.Editor
{
    /// <summary>
    /// Automatically configures URP Mobile VR pipeline (HDR Off, MSAA 4x, Linear ColorSpace)
    /// and Android OpenXR + Meta Quest / PICO features so APKs boot directly into true VR/MR.
    /// </summary>
    public static class XRProjectConfigurator
    {
        private const string SettingsDir = "Assets/Settings";
        private const string UrpAssetPath = "Assets/Settings/PhotonURPAsset.asset";
        private const string UrpRendererPath = "Assets/Settings/PhotonURPRenderer.asset";

        public static void EnsureUrpPipelineConfigured()
        {
            if (!AssetDatabase.IsValidFolder(SettingsDir))
            {
                AssetDatabase.CreateFolder("Assets", "Settings");
            }

            UniversalRendererData rendererData = AssetDatabase.LoadAssetAtPath<UniversalRendererData>(UrpRendererPath);
            if (rendererData == null)
            {
                rendererData = ScriptableObject.CreateInstance<UniversalRendererData>();
                AssetDatabase.CreateAsset(rendererData, UrpRendererPath);
            }

            // CRITICAL for Meta Quest 3 / PICO AR Foundation Passthrough: attach ARBackgroundRendererFeature to URP renderer
            bool hasArBgFeature = false;
            bool hasGlassFeature = false;
            foreach (var rf in rendererData.rendererFeatures)
            {
                if (rf is ARBackgroundRendererFeature)
                {
                    hasArBgFeature = true;
                    rf.SetActive(true);
                }
                else if (rf is PhotonVR.Rendering.PhotonFrostedGlassFeature)
                {
                    hasGlassFeature = true;
                    rf.SetActive(true);
                }
            }
            if (!hasArBgFeature)
            {
                var arBgFeature = ScriptableObject.CreateInstance<ARBackgroundRendererFeature>();
                arBgFeature.name = "ARBackgroundRendererFeature";
                AssetDatabase.AddObjectToAsset(arBgFeature, rendererData);
                rendererData.rendererFeatures.Add(arBgFeature);
                Debug.Log("[XRProjectConfigurator] Added ARBackgroundRendererFeature to PhotonURPRenderer for MR Passthrough.");
            }
            if (!hasGlassFeature)
            {
                var glassFeature = ScriptableObject.CreateInstance<PhotonVR.Rendering.PhotonFrostedGlassFeature>();
                glassFeature.name = "PhotonFrostedGlassFeature";
                AssetDatabase.AddObjectToAsset(glassFeature, rendererData);
                rendererData.rendererFeatures.Add(glassFeature);
                Debug.Log("[XRProjectConfigurator] Added PhotonFrostedGlassFeature to PhotonURPRenderer for URP 17.3 local frosted glass.");
            }

            // Round 5 V1: Exclude Layer 5 ("UI") from main URP opaque & transparent passes so PhotonFrostedGlassFeature
            // captures a 100% clean Layer 0 backdrop (Environments + Video + Ambilight) BEFORE drawing HUD Glass & Text!
            LayerMask nonHudMask = ~(1 << PhotonVR.Rendering.PhotonFrostedGlassFeature.HudLayerIndex);
            rendererData.opaqueLayerMask = nonHudMask;
            rendererData.transparentLayerMask = nonHudMask;
            rendererData.SetDirty();
            EditorUtility.SetDirty(rendererData);

            UniversalRenderPipelineAsset urpAsset = AssetDatabase.LoadAssetAtPath<UniversalRenderPipelineAsset>(UrpAssetPath);
            if (urpAsset == null)
            {
                urpAsset = UniversalRenderPipelineAsset.Create(rendererData);
                AssetDatabase.CreateAsset(urpAsset, UrpAssetPath);
            }

            // Mobile VR / MR Passthrough optimal defaults (HDR off, MSAA 4x, no wasted depth/opaque passes)
            urpAsset.supportsHDR = false;
            urpAsset.msaaSampleCount = 4;
            urpAsset.renderScale = 1.0f;
            urpAsset.supportsCameraDepthTexture = false;
            urpAsset.supportsCameraOpaqueTexture = false;
            EditorUtility.SetDirty(urpAsset);

            GraphicsSettings.defaultRenderPipeline = urpAsset;
            QualitySettings.renderPipeline = urpAsset;

            PlayerSettings.colorSpace = ColorSpace.Linear;
            PlayerSettings.companyName = "PhotonVR";
            PlayerSettings.productName = "流光 Lumi";
            // 流光 Lumi 品牌：关掉 Unity 启动 logo，由 LumiIntro 在头显里播启动动画；应用图标来自 Assets/Branding
            PlayerSettings.SplashScreen.show = false;
            PlayerSettings.SplashScreen.showUnityLogo = false;
            var lumiIcon = AssetDatabase.LoadAssetAtPath<Texture2D>("Assets/Branding/LumiIcon.png");
            if (lumiIcon != null)
            {
                PlayerSettings.SetIcons(UnityEditor.Build.NamedBuildTarget.Unknown, new[] { lumiIcon }, IconKind.Any);
                PlayerSettings.SetIcons(UnityEditor.Build.NamedBuildTarget.Android, new[] { lumiIcon }, IconKind.Any);
            }
            if (string.IsNullOrEmpty(PlayerSettings.bundleVersion) || PlayerSettings.bundleVersion == "0.1")
            {
                PlayerSettings.bundleVersion = "0.2.0";
            }

            AssetDatabase.SaveAssets();
            Debug.Log("[XRProjectConfigurator] URP Mobile VR pipeline configured (Linear, HDR=Off, MSAA=4x).");
        }

        public static void ConfigureAndroidOpenXR(XRBuildTool.XRTargetPlatform platform)
        {
            EnsureUrpPipelineConfigured();

            // 1. Ensure XRGeneralSettingsPerBuildTarget & assign OpenXRLoader for Android
#pragma warning disable 0618
            string xrSettingsKey = XRGeneralSettings.k_SettingsKey;
#pragma warning restore 0618
            XRGeneralSettingsPerBuildTarget buildTargetSettings = null;
            EditorBuildSettings.TryGetConfigObject(xrSettingsKey, out buildTargetSettings);
            if (buildTargetSettings == null)
            {
                buildTargetSettings = ScriptableObject.CreateInstance<XRGeneralSettingsPerBuildTarget>();
                string xrDir = "Assets/XR";
                if (!AssetDatabase.IsValidFolder(xrDir)) AssetDatabase.CreateFolder("Assets", "XR");
                AssetDatabase.CreateAsset(buildTargetSettings, xrDir + "/XRGeneralSettingsPerBuildTarget.asset");
                EditorBuildSettings.AddConfigObject(xrSettingsKey, buildTargetSettings, true);
            }

            XRGeneralSettings androidGeneral = buildTargetSettings.SettingsForBuildTarget(BuildTargetGroup.Android);
            if (androidGeneral == null)
            {
                androidGeneral = ScriptableObject.CreateInstance<XRGeneralSettings>();
                androidGeneral.name = "Android XR General Settings";
                AssetDatabase.AddObjectToAsset(androidGeneral, buildTargetSettings);
                buildTargetSettings.SetSettingsForBuildTarget(BuildTargetGroup.Android, androidGeneral);
            }

            if (androidGeneral.Manager == null)
            {
                var mgr = ScriptableObject.CreateInstance<XRManagerSettings>();
                mgr.name = "Android XR Manager Settings";
                AssetDatabase.AddObjectToAsset(mgr, androidGeneral);
                androidGeneral.Manager = mgr;
            }
            androidGeneral.InitManagerOnStart = true;

            XRPackageMetadataStore.AssignLoader(
                androidGeneral.Manager,
                typeof(OpenXRLoader).FullName,
                BuildTargetGroup.Android);

            EditorUtility.SetDirty(androidGeneral.Manager);
            EditorUtility.SetDirty(androidGeneral);
            EditorUtility.SetDirty(buildTargetSettings);

            // 2. Configure OpenXR Settings (Single-Pass Instanced + Platform Features)
            FeatureHelpers.RefreshFeatures(BuildTargetGroup.Android);
            OpenXRSettings oxr = OpenXRSettings.GetSettingsForBuildTargetGroup(BuildTargetGroup.Android);
            if (oxr != null)
            {
                oxr.renderMode = OpenXRSettings.RenderMode.SinglePassInstanced;
                oxr.depthSubmissionMode = OpenXRSettings.DepthSubmissionMode.Depth16Bit;

                OpenXRFeature[] features = oxr.GetFeatures<OpenXRFeature>();
                int enabledCount = 0;
                foreach (OpenXRFeature f in features)
                {
                    if (f == null) continue;
                    string typeName = f.GetType().Name;
                    bool shouldEnable = f is XrPerformanceSettingsFeature;

                    bool isMetaLayerSettings = string.Equals(typeName, "MetaCompositionLayerSettingsFeature", StringComparison.Ordinal);

                    if (typeName.IndexOf("HandTracking", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        typeName.IndexOf("Foveated", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        (!isMetaLayerSettings && typeName.IndexOf("CompositionLayer", StringComparison.OrdinalIgnoreCase) >= 0))
                    {
                        shouldEnable = true;
                    }

                    if (platform == XRBuildTool.XRTargetPlatform.MetaQuest)
                    {
                        if (typeName == "MetaQuestFeature")
                        {
                            var so = new SerializedObject(f);
                            var keyboard = so.FindProperty("enableSystemKeyboard");
                            if (keyboard != null)
                            {
                                keyboard.boolValue = true;
                                so.ApplyModifiedPropertiesWithoutUndo();
                            }
                            else Debug.LogWarning("[XRProjectConfigurator] MetaQuestFeature.enableSystemKeyboard missing");
                        }

                        bool isOptionalSensor =
                            typeName.IndexOf("Eye", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            typeName.IndexOf("Face", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            typeName.IndexOf("Body", StringComparison.OrdinalIgnoreCase) >= 0;

                        if (isOptionalSensor)
                        {
                            f.enabled = false;
                            EditorUtility.SetDirty(f);
                            continue;
                        }

                        if (isMetaLayerSettings ||
                            typeName.IndexOf("MetaQuest", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            typeName.IndexOf("MetaOpenXR", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            typeName.IndexOf("OculusTouch", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            typeName.IndexOf("ARCamera", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            typeName.IndexOf("ARSession", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            typeName.IndexOf("Passthrough", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            typeName.IndexOf("DisplayUtilities", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            typeName.IndexOf("BoundaryVisibility", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            (typeName.IndexOf("Meta", StringComparison.OrdinalIgnoreCase) >= 0 &&
                             (typeName.IndexOf("Camera", StringComparison.OrdinalIgnoreCase) >= 0 ||
                              typeName.IndexOf("Session", StringComparison.OrdinalIgnoreCase) >= 0)))
                        {
                            shouldEnable = true;
                        }
                        if (typeName.IndexOf("BoundaryVisibility", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            // Round 3 A2: NEVER auto-suppress globally at XR init; control dynamically with Passthrough vs Dark Theater!
                            var so = new SerializedObject(f);
                            var suppressProp = so.FindProperty("m_SuppressVisibility");
                            if (suppressProp != null)
                            {
                                suppressProp.boolValue = false;
                                so.ApplyModifiedPropertiesWithoutUndo();
                            }
                        }
                    }
                    else if (platform == XRBuildTool.XRTargetPlatform.Pico)
                    {
                        // SDK 1.4.1 requires OpenXRExtensions for every OpenXRFeatureBase feature.
                        // These features lack the PICO prefix and the package isn't present in Quest builds.
                        bool picoExtension = f.GetType().Namespace == "Unity.XR.OpenXR.Features.PICOSupport" &&
                            (typeName == "OpenXRExtensions" || typeName == "PassthroughFeature" || typeName == "DisplayRefreshRateFeature");
                        if (picoExtension || typeName.IndexOf("PICO", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            typeName == "FoveationFeature")
                        {
                            shouldEnable = true;
                        }
                    }

                    if (shouldEnable)
                    {
                        f.enabled = true;
                        EditorUtility.SetDirty(f);
                        enabledCount++;
                        Debug.Log("[XRProjectConfigurator] Enabled OpenXR Feature: " + typeName);
                    }
                }
                EditorUtility.SetDirty(oxr);
                Debug.Log("[XRProjectConfigurator] Android OpenXR configured (" + platform + ", enabled " + enabledCount + " features).");
            }

            AssetDatabase.SaveAssets();
        }
    }
}
