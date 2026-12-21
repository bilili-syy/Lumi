using UnityEngine;
using UnityEngine.XR.OpenXR;
using UnityEngine.XR.OpenXR.Features;
#if UNITY_EDITOR
using UnityEditor;
using UnityEditor.XR.OpenXR.Features;
#endif

namespace PhotonVR.Rendering.LayerSettings
{
    /// <summary>
    /// Optional OpenXR Feature enabling XR_FB_composition_layer_settings on Meta Quest builds
    /// so video Quad/Cylinder layers can leverage hardware compositor SuperSampling & Sharpening.
    /// Zero dependency on Unity.XR.MetaOpenXR; compiles cleanly on Quest, PICO, and Editor.
    /// </summary>
#if UNITY_EDITOR
    [OpenXRFeature(
        UiName = FeatureName,
        Desc = "Requests optional XR_FB_composition_layer_settings for Quest hardware compositor SuperSampling and Sharpening on video layers.",
        Company = "PhotonVR",
        OpenxrExtensionStrings = ExtensionName,
        Version = "1.0.0",
        BuildTargetGroups = new[] { BuildTargetGroup.Android },
        FeatureId = FeatureId,
        Required = false
    )]
#endif
    public sealed class MetaCompositionLayerSettingsFeature : OpenXRFeature
    {
        public const string FeatureId = "com.photonvr.openxr.feature.meta-composition-layer-settings";
        public const string ExtensionName = "XR_FB_composition_layer_settings";
        internal const string FeatureName = "PhotonVR Meta Composition Layer Settings (SuperSampling / Sharpening)";

        public static bool IsExtensionActive { get; private set; }

        protected override bool OnInstanceCreate(ulong xrInstance)
        {
            IsExtensionActive = OpenXRRuntime.IsExtensionEnabled(ExtensionName);
            Debug.Log("[PhotonVideoLayer] XR_FB_composition_layer_settings active=" + IsExtensionActive);
            // Strictly optional: never fail XR initialization on runtimes without this extension.
            return true;
        }

        protected override void OnInstanceDestroy(ulong xrInstance)
        {
            IsExtensionActive = false;
        }
    }
}
