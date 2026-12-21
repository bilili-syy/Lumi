using System.Runtime.InteropServices;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.XR.CompositionLayers;
using UnityEngine;
using UnityEngine.XR.OpenXR;

namespace PhotonVR.Rendering.LayerSettings
{
    /// <summary>
    /// CompositionLayerExtension chaining XrCompositionLayerSettingsFB onto Quad / Cylinder layers
    /// via OpenXRLayerUtility.GetExtensionsChain (ExtensionTarget.Layer) when XR_FB_composition_layer_settings
    /// is enabled by the OpenXR runtime.
    /// </summary>
    [ExecuteAlways]
    [DisallowMultipleComponent]
    public sealed class MetaCompositionLayerSettingsExtension : CompositionLayerExtension
    {
        public const uint XR_TYPE_COMPOSITION_LAYER_SETTINGS_FB = 1000167000u;

        public const ulong XR_COMPOSITION_LAYER_SETTINGS_NORMAL_SUPER_SAMPLING_BIT_FB = 0x00000001UL;
        public const ulong XR_COMPOSITION_LAYER_SETTINGS_QUALITY_SUPER_SAMPLING_BIT_FB = 0x00000002UL;
        public const ulong XR_COMPOSITION_LAYER_SETTINGS_NORMAL_SHARPENING_BIT_FB = 0x00000004UL;
        public const ulong XR_COMPOSITION_LAYER_SETTINGS_QUALITY_SHARPENING_BIT_FB = 0x00000008UL;

        public override ExtensionTarget Target => ExtensionTarget.Layer;

        [SerializeField] private bool m_EnableSuperSampling = true;
        [SerializeField] private bool m_QualitySuperSampling = true;
        [SerializeField] private bool m_EnableSharpening = true;
        [SerializeField] private bool m_QualitySharpening = false;

        private NativeArray<XrCompositionLayerSettingsFB> m_NativeArray;

        public bool EnableSuperSampling
        {
            get => m_EnableSuperSampling;
            set => m_EnableSuperSampling = UpdateValue(m_EnableSuperSampling, value);
        }

        public bool QualitySuperSampling
        {
            get => m_QualitySuperSampling;
            set => m_QualitySuperSampling = UpdateValue(m_QualitySuperSampling, value);
        }

        public bool EnableSharpening
        {
            get => m_EnableSharpening;
            set => m_EnableSharpening = UpdateValue(m_EnableSharpening, value);
        }

        public bool QualitySharpening
        {
            get => m_QualitySharpening;
            set => m_QualitySharpening = UpdateValue(m_QualitySharpening, value);
        }

        public ulong ComputeLayerFlags()
        {
            ulong flags = 0UL;
            if (m_EnableSuperSampling)
            {
                flags |= m_QualitySuperSampling
                    ? XR_COMPOSITION_LAYER_SETTINGS_QUALITY_SUPER_SAMPLING_BIT_FB
                    : XR_COMPOSITION_LAYER_SETTINGS_NORMAL_SUPER_SAMPLING_BIT_FB;
            }
            if (m_EnableSharpening)
            {
                flags |= m_QualitySharpening
                    ? XR_COMPOSITION_LAYER_SETTINGS_QUALITY_SHARPENING_BIT_FB
                    : XR_COMPOSITION_LAYER_SETTINGS_NORMAL_SHARPENING_BIT_FB;
            }
            return flags;
        }

        public static bool IsRuntimeExtensionEnabled()
        {
            try
            {
                return OpenXRRuntime.IsExtensionEnabled(MetaCompositionLayerSettingsFeature.ExtensionName);
            }
            catch
            {
                return false;
            }
        }

        public override unsafe void* GetNativeStructPtr()
        {
            if (!IsRuntimeExtensionEnabled())
            {
                return null;
            }

            ulong flags = ComputeLayerFlags();
            if (flags == 0UL)
            {
                return null;
            }

            if (!m_NativeArray.IsCreated)
            {
                m_NativeArray = new NativeArray<XrCompositionLayerSettingsFB>(1, Allocator.Persistent);
            }

            m_NativeArray[0] = new XrCompositionLayerSettingsFB
            {
                type = XR_TYPE_COMPOSITION_LAYER_SETTINGS_FB,
                next = null,
                layerFlags = flags
            };
            return m_NativeArray.GetUnsafePtr();
        }

        public override void OnDestroy()
        {
            base.OnDestroy();
            if (m_NativeArray.IsCreated)
            {
                m_NativeArray.Dispose();
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        public unsafe struct XrCompositionLayerSettingsFB
        {
            public uint type;
            public void* next;
            public ulong layerFlags;
        }
    }

    internal sealed class MetaCompositionLayerSettingsDriver : IVideoCompositionLayerSettingsDriver
    {
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void Register()
        {
            VideoCompositionLayerSettingsBridge.RegisterDriver(new MetaCompositionLayerSettingsDriver());
        }

        public bool IsExtensionEnabled => MetaCompositionLayerSettingsExtension.IsRuntimeExtensionEnabled();

        public bool TryAttachAndConfigure(
            GameObject layerHost,
            bool enableSuperSampling,
            bool qualitySuperSampling,
            bool enableSharpening,
            bool qualitySharpening,
            out bool superSamplingActive,
            out bool sharpeningActive)
        {
            superSamplingActive = false;
            sharpeningActive = false;
            if (layerHost == null || !IsExtensionEnabled)
            {
                return false;
            }

            var ext = layerHost.GetComponent<MetaCompositionLayerSettingsExtension>();
            if (ext == null)
            {
                ext = layerHost.AddComponent<MetaCompositionLayerSettingsExtension>();
            }
            if (ext == null)
            {
                return false;
            }

            ext.EnableSuperSampling = enableSuperSampling;
            ext.QualitySuperSampling = qualitySuperSampling;
            ext.EnableSharpening = enableSharpening;
            ext.QualitySharpening = qualitySharpening;
            ext.enabled = enableSuperSampling || enableSharpening;

            superSamplingActive = ext.enabled && enableSuperSampling;
            sharpeningActive = ext.enabled && enableSharpening;
            return ext.enabled;
        }

        public void Detach(GameObject layerHost)
        {
            if (layerHost == null) return;
            var ext = layerHost.GetComponent<MetaCompositionLayerSettingsExtension>();
            if (ext != null)
            {
                ext.enabled = false;
            }
        }
    }
}
