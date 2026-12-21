using System;
using System.Collections.Generic;
using Unity.XR.CompositionLayers;
using Unity.XR.CompositionLayers.Extensions;
using Unity.XR.CompositionLayers.Layers;
using Unity.XR.CompositionLayers.Services;
using UnityEngine;
using UnityEngine.XR;
using UnityEngine.XR.OpenXR;
using UnityEngine.XR.OpenXR.CompositionLayers;

namespace PhotonVR.Rendering
{
    /// <summary>
    /// Concrete OpenXR Composition Layers 2.4.0 backend supporting:
    /// - Phase B Planar Quad (LocalTexture, TargetEye = Both, ApplyTransformScale = false, BlendType.Premultiply)
    /// - Phase C-1 Cylinder (XR_KHR_composition_layer_cylinder, CylinderLayerData, ApplyTransformScale = false)
    /// - Phase C-2 AndroidSurface direct output (XR_KHR_android_surface_swapchain, OpenXRLayerUtility.GetLayerAndroidSurfaceObject)
    /// Always enforces underlay ordering strictly ABOVE Meta Passthrough (Order <= -2) and BELOW Unity Scene (Order = 0).
    /// Recreates the lightweight host GameObject when (shape, sourceKind, AndroidSurface resolution) changes so
    /// OpenXRLayerProvider cleanly releases the old handler's swapchain without leaks.
    /// </summary>
    public sealed class OpenXRQuadLayerBackend : IVideoCompositionLayerBackend
    {
        public const string CylinderExtensionName = "XR_KHR_composition_layer_cylinder";
        public const string AndroidSurfaceExtensionName = "XR_KHR_android_surface_swapchain";

        private const int PreferredVideoOrder = -1;
        private const int PreferredPassthroughOrder = -2;

        private readonly Transform _parentHint;
        private readonly List<XRDisplaySubsystem> _displaySubsystems = new List<XRDisplaySubsystem>(2);

        private GameObject _hostObject;
        private CompositionLayer _layer;
        private QuadLayerData _quadData;
        private CylinderLayerData _cylinderData;
        private TexturesExtension _texExt;
        private VideoLayerShape _currentShape = VideoLayerShape.Quad;
        private VideoLayerSourceKind _currentSourceKind = VideoLayerSourceKind.LocalTexture;
        private Vector2 _configuredAndroidSurfaceRes = Vector2.zero;
        private IntPtr _cachedAndroidSurface = IntPtr.Zero;
        private bool _superSamplingActive;
        private bool _sharpeningActive;
        private bool _orderVerified;
        private bool _disposed;
        private bool _subscribedProvider;

        public event Action SessionLost;
        public event Action SessionRestored;

        public bool IsSupportedOnPlatform
        {
            get
            {
                if (_disposed) return false;
                return IsXrSessionRunning && IsProviderStarted;
            }
        }

        public bool IsXrSessionRunning
        {
            get
            {
                if (!XRSettings.isDeviceActive) return false;
                _displaySubsystems.Clear();
                SubsystemManager.GetSubsystems(_displaySubsystems);
                for (int i = 0; i < _displaySubsystems.Count; i++)
                {
                    if (_displaySubsystems[i] != null && _displaySubsystems[i].running)
                    {
                        return true;
                    }
                }
                return false;
            }
        }

        public bool IsProviderStarted
        {
            get
            {
                if (!OpenXRLayerProvider.isStarted) return false;
                CompositionLayerManager mgr = CompositionLayerManager.Instance;
                return mgr != null && mgr.LayerProvider != null;
            }
        }

        public bool IsCylinderSupported
        {
            get
            {
                if (!IsSupportedOnPlatform) return false;
                try
                {
                    return OpenXRRuntime.IsExtensionEnabled(CylinderExtensionName);
                }
                catch
                {
                    return false;
                }
            }
        }

        public bool IsAndroidSurfaceSupported
        {
            get
            {
                if (Application.platform != RuntimePlatform.Android) return false;
                if (!IsSupportedOnPlatform) return false;
                try
                {
                    return OpenXRRuntime.IsExtensionEnabled(AndroidSurfaceExtensionName);
                }
                catch
                {
                    return false;
                }
            }
        }

        public bool IsComponentEnabled
        {
            get { return _hostObject != null && _hostObject.activeInHierarchy && _layer != null && _layer.enabled; }
        }

        // The initial bake precedes enabling the layer. Use the actual extension attachment result.
        internal bool HasSuperSampling => _superSamplingActive;
        internal bool HasSharpening => _sharpeningActive;
        public bool SuperSamplingActive => IsComponentEnabled && HasSuperSampling;
        public bool SharpeningActive => IsComponentEnabled && HasSharpening;

        public bool IsHeadsetDisplayed
        {
            get
            {
                if (!IsComponentEnabled || !IsSupportedOnPlatform || !_orderVerified || _texExt == null)
                {
                    return false;
                }
                return _currentSourceKind == VideoLayerSourceKind.AndroidSurface
                    ? _cachedAndroidSurface != IntPtr.Zero
                    : _texExt.LeftTexture != null;
            }
        }

        public VideoLayerShape CurrentShape => _currentShape;
        public VideoLayerSourceKind CurrentSourceKind => _currentSourceKind;
        public int CurrentOrder => _layer != null ? _layer.Order : 0;
        public int DetectedPassthroughOrder { get; private set; }
        public Texture BoundTexture => _texExt != null ? _texExt.LeftTexture : null;
        public Vector2 ConfiguredAndroidSurfaceResolution => _configuredAndroidSurfaceRes;

        public OpenXRQuadLayerBackend(Transform parentHint = null)
        {
            _parentHint = parentHint;
            SubscribeProviderEvents();
        }

        public bool TryEnsureCreated(
            VideoLayerShape shape,
            VideoLayerSourceKind sourceKind,
            Vector2 androidSurfaceResolution,
            out string failureReason)
        {
            failureReason = "";
            if (_disposed)
            {
                failureReason = "backend_disposed";
                return false;
            }

            if (sourceKind == VideoLayerSourceKind.AndroidSurface)
            {
                if (androidSurfaceResolution.x < 16f || androidSurfaceResolution.y < 16f)
                {
                    failureReason = "invalid_android_surface_resolution";
                    return false;
                }
            }

            bool sameResolution = sourceKind != VideoLayerSourceKind.AndroidSurface
                || (Mathf.RoundToInt(_configuredAndroidSurfaceRes.x) == Mathf.RoundToInt(androidSurfaceResolution.x)
                    && Mathf.RoundToInt(_configuredAndroidSurfaceRes.y) == Mathf.RoundToInt(androidSurfaceResolution.y));

            if (_hostObject != null && _layer != null && _texExt != null &&
                _currentShape == shape && _currentSourceKind == sourceKind && sameResolution)
            {
                return true;
            }

            // Shape, source kind, or AndroidSurface swapchain dimensions changed:
            // tear down previous host cleanly so OpenXRLayerProvider releases the prior swapchain.
            DestroyLayerHost();

            try
            {
                string hostName = shape == VideoLayerShape.Cylinder
                    ? (sourceKind == VideoLayerSourceKind.AndroidSurface
                        ? "PhotonVideoCompositionCylinderSurfaceLayer"
                        : "PhotonVideoCompositionCylinderLayer")
                    : (sourceKind == VideoLayerSourceKind.AndroidSurface
                        ? "PhotonVideoCompositionQuadSurfaceLayer"
                        : "PhotonVideoCompositionQuadLayer");

                _hostObject = new GameObject(hostName);
                // Keep detached at world root with unit scale so parent transforms can NEVER distort pose/size.
                _hostObject.transform.localScale = Vector3.one;
                if (_parentHint != null)
                {
                    _hostObject.transform.SetPositionAndRotation(_parentHint.position, _parentHint.rotation);
                }
                _hostObject.SetActive(false);

                _layer = _hostObject.AddComponent<CompositionLayer>();
                if (_layer == null)
                {
                    DestroyLayerHost();
                    failureReason = "add_composition_layer_null";
                    return false;
                }

                if (shape == VideoLayerShape.Cylinder)
                {
                    _cylinderData = new CylinderLayerData
                    {
                        Radius = 2.0f,
                        CentralAngle = 26f * Mathf.Deg2Rad,
                        AspectRatio = 16f / 9f,
                        ApplyTransformScale = false,
                        BlendType = BlendType.Premultiply
                    };
                    _quadData = null;
                    _layer.ChangeLayerDataType(_cylinderData);
                }
                else
                {
                    _quadData = new QuadLayerData
                    {
                        Size = Vector2.one,
                        ApplyTransformScale = false,
                        BlendType = BlendType.Premultiply
                    };
                    _cylinderData = null;
                    _layer.ChangeLayerDataType(_quadData);
                }

                // Reserve a free slot first. Meta may already own -1 when this host is created.
                _layer.Order = CompositionLayerManager.GetFirstUnusedLayer(false);

                _texExt = _hostObject.AddComponent<TexturesExtension>();
                if (_texExt == null)
                {
                    DestroyLayerHost();
                    failureReason = "add_textures_extension_null";
                    return false;
                }

                _texExt.TargetEye = TexturesExtension.TargetEyeEnum.Both;
                _texExt.CropToAspect = false;
                _texExt.CustomRects = false;
                _texExt.LeftTexture = null;
                _texExt.RightTexture = null;

                if (sourceKind == VideoLayerSourceKind.AndroidSurface)
                {
                    _texExt.sourceTexture = TexturesExtension.SourceTextureEnum.AndroidSurface;
                    _texExt.Resolution = new Vector2(
                        Mathf.RoundToInt(androidSurfaceResolution.x),
                        Mathf.RoundToInt(androidSurfaceResolution.y));
                    _configuredAndroidSurfaceRes = _texExt.Resolution;
                }
                else
                {
                    _texExt.sourceTexture = TexturesExtension.SourceTextureEnum.LocalTexture;
                    _texExt.Resolution = Vector2.zero;
                    _configuredAndroidSurfaceRes = Vector2.zero;
                }

                _currentShape = shape;
                _currentSourceKind = sourceKind;
                _cachedAndroidSurface = IntPtr.Zero;
                _superSamplingActive = false;
                _sharpeningActive = false;

                // Attach optional Meta XR_FB_composition_layer_settings (Quality SuperSampling + Normal Sharpening)
                // when enabled by runtime. Safe no-op on Editor/PICO/unsupported runtimes.
                IVideoCompositionLayerSettingsDriver settingsDriver = VideoCompositionLayerSettingsBridge.Driver;
                if (settingsDriver != null && settingsDriver.IsExtensionEnabled)
                {
                    if (!settingsDriver.TryAttachAndConfigure(
                        _hostObject,
                        enableSuperSampling: true,
                        qualitySuperSampling: true,
                        enableSharpening: true,
                        qualitySharpening: false,
                        out _superSamplingActive,
                        out _sharpeningActive))
                    {
                        _superSamplingActive = _sharpeningActive = false;
                    }
                }

                _layer.enabled = false;
                return true;
            }
            catch (Exception ex)
            {
                DestroyLayerHost();
                failureReason = ex.GetType().Name + ":" + ex.Message;
                return false;
            }
        }

        public bool TryConfigureOrderAndBlend(
            bool isVirtualEnvironment,
            out int assignedOrder,
            out int passthroughOrder,
            out string failureReason)
        {
            assignedOrder = 0;
            passthroughOrder = DetectedPassthroughOrder = 0;
            failureReason = "";
            _orderVerified = false;

            if (_layer == null || _layer.LayerData == null)
            {
                failureReason = "layer_not_created";
                return false;
            }

            CompositionLayerManager mgr = CompositionLayerManager.Instance;
            if (mgr == null)
            {
                failureReason = "composition_layer_manager_null";
                return false;
            }

            // The disabled host must be registered for TrySwapLayers. Avoid re-registering
            // it or writing layer properties in the steady per-frame MR check.
            if (!CompositionLayerManager.TryGetLayerId(_layer, out _))
                mgr.CompositionLayerCreated(_layer);
            assignedOrder = _layer.Order;
            CompositionLayer pt = isVirtualEnvironment ? null : FindPassthroughLayer(mgr.CompositionLayers);
            if (!isVirtualEnvironment && pt == null)
            {
                failureReason = VideoCompositionFallbackReasons.PassthroughPending;
                return false;
            }

            if (assignedOrder >= 0 || !_layer.CanChangeOrderTo(assignedOrder))
            {
                int slot = FindUnusedNegativeOrder(_layer, PreferredVideoOrder);
                if (slot == 0 || !_layer.TryChangeLayerOrder(assignedOrder, slot))
                {
                    failureReason = VideoCompositionFallbackReasons.LayerOrderAboveScene;
                    return false;
                }
                assignedOrder = _layer.Order;
            }
            if (pt != null)
            {
                passthroughOrder = DetectedPassthroughOrder = pt.Order;
                if (pt.Order >= assignedOrder)
                {
                    // Never swap a positive overlay onto the video, or disturb unrelated layers.
                    if (pt.Order >= 0 || pt.Order == assignedOrder || !_layer.TrySwapLayers(pt))
                    {
                        int slot = FindUnusedNegativeOrder(pt, PreferredPassthroughOrder);
                        if (slot >= assignedOrder || !pt.TryChangeLayerOrder(pt.Order, slot))
                        {
                            failureReason = VideoCompositionFallbackReasons.LayerOrderBehindPassthrough;
                            return false;
                        }
                    }
                    assignedOrder = _layer.Order;
                    passthroughOrder = DetectedPassthroughOrder = pt.Order;
                }
                if (!pt.isActiveAndEnabled || passthroughOrder >= assignedOrder || !pt.CanChangeOrderTo(passthroughOrder))
                {
                    failureReason = VideoCompositionFallbackReasons.LayerOrderBehindPassthrough;
                    return false;
                }
            }
            if (assignedOrder >= 0 || !_layer.CanChangeOrderTo(assignedOrder))
            {
                failureReason = VideoCompositionFallbackReasons.LayerOrderAboveScene;
                return false;
            }

            // 3. In Virtual Environment mode, the Unity eye buffer (Order 0) MUST composite with Premultiply
            //    so our punch-through pass reveals the underlay video cleanly without dark fringes.
            if (isVirtualEnvironment)
            {
                CompositionLayer defaultLayer = FindDefaultSceneLayer(mgr);
                if (defaultLayer == null || defaultLayer.LayerData == null)
                {
                    failureReason = VideoCompositionFallbackReasons.VirtualEnvDefaultLayerBlendUnsupported;
                    return false;
                }
                defaultLayer.LayerData.BlendType = BlendType.Premultiply;
                if (defaultLayer.LayerData.BlendType != BlendType.Premultiply)
                {
                    failureReason = VideoCompositionFallbackReasons.VirtualEnvDefaultLayerBlendUnsupported;
                    return false;
                }
            }

            _orderVerified = true;
            return true;
        }

        public void SetQuadPoseAndSize(Vector3 worldPosition, Quaternion worldRotation, Vector2 sizeMeters)
        {
            if (_hostObject == null || _quadData == null) return;

            Transform t = _hostObject.transform;
            if ((t.position - worldPosition).sqrMagnitude > 1e-10f || Quaternion.Angle(t.rotation, worldRotation) > 0.001f)
            {
                t.SetPositionAndRotation(worldPosition, worldRotation);
            }
            if (t.localScale != Vector3.one)
            {
                t.localScale = Vector3.one;
            }

            Vector2 clamped = new Vector2(Mathf.Max(0.05f, sizeMeters.x), Mathf.Max(0.05f, sizeMeters.y));
            if ((_quadData.Size - clamped).sqrMagnitude > 1e-8f)
            {
                _quadData.Size = clamped;
            }
            if (_quadData.ApplyTransformScale)
            {
                _quadData.ApplyTransformScale = false;
            }
        }

        public void SetCylinderGeometry(in VideoCylinderParams cylinderParams)
        {
            if (_hostObject == null || _cylinderData == null) return;

            Transform t = _hostObject.transform;
            if ((t.position - cylinderParams.AxisWorldPosition).sqrMagnitude > 1e-10f ||
                Quaternion.Angle(t.rotation, cylinderParams.AxisWorldRotation) > 0.001f)
            {
                t.SetPositionAndRotation(cylinderParams.AxisWorldPosition, cylinderParams.AxisWorldRotation);
            }
            if (t.localScale != Vector3.one)
            {
                t.localScale = Vector3.one;
            }

            if (Mathf.Abs(_cylinderData.Radius - cylinderParams.RadiusMeters) > 0.0005f)
            {
                _cylinderData.Radius = cylinderParams.RadiusMeters;
            }
            if (Mathf.Abs(_cylinderData.CentralAngle - cylinderParams.CentralAngleRadians) > 0.0005f)
            {
                _cylinderData.CentralAngle = cylinderParams.CentralAngleRadians;
            }
            if (Mathf.Abs(_cylinderData.AspectRatio - cylinderParams.AspectRatio) > 0.0005f)
            {
                _cylinderData.AspectRatio = cylinderParams.AspectRatio;
            }
            if (_cylinderData.ApplyTransformScale)
            {
                _cylinderData.ApplyTransformScale = false;
            }
        }

        public void SetTexture(Texture texture)
        {
            if (_texExt == null || _currentSourceKind != VideoLayerSourceKind.LocalTexture) return;
            if (_texExt.LeftTexture == texture && _texExt.RightTexture == null &&
                _texExt.TargetEye == TexturesExtension.TargetEyeEnum.Both &&
                _texExt.sourceTexture == TexturesExtension.SourceTextureEnum.LocalTexture) return;
            _texExt.TargetEye = TexturesExtension.TargetEyeEnum.Both;
            _texExt.sourceTexture = TexturesExtension.SourceTextureEnum.LocalTexture;
            if (_texExt.LeftTexture != texture)
            {
                _texExt.LeftTexture = texture;
            }
            if (_texExt.RightTexture != null)
            {
                _texExt.RightTexture = null;
            }
        }

        public bool TryAcquireAndroidSurface(out IntPtr surfaceHandle)
        {
            surfaceHandle = IntPtr.Zero;
            if (_disposed || _layer == null || _texExt == null ||
                _currentSourceKind != VideoLayerSourceKind.AndroidSurface ||
                !IsComponentEnabled || !IsAndroidSurfaceSupported)
            {
                return false;
            }

            if (_cachedAndroidSurface != IntPtr.Zero)
            {
                surfaceHandle = _cachedAndroidSurface;
                return true;
            }

            if (!CompositionLayerManager.TryGetLayerId(_layer, out int layerId))
            {
                return false;
            }

            try
            {
                IntPtr ptr = OpenXRLayerUtility.GetLayerAndroidSurfaceObject(layerId);
                if (ptr != IntPtr.Zero)
                {
                    _cachedAndroidSurface = ptr;
                    surfaceHandle = ptr;
                    return true;
                }
            }
            catch
            {
                // Swapchain not yet created on graphics thread; caller throttles retries.
            }
            return false;
        }

        public void SetEnabled(bool enabled)
        {
            if (_hostObject == null || _layer == null) return;
            if (enabled)
            {
                if (!_hostObject.activeSelf) _hostObject.SetActive(true);
                if (!_layer.enabled) _layer.enabled = true;
            }
            else
            {
                if (_layer.enabled) _layer.enabled = false;
                if (_hostObject.activeSelf) _hostObject.SetActive(false);
                if (_currentSourceKind == VideoLayerSourceKind.AndroidSurface)
                {
                    _cachedAndroidSurface = IntPtr.Zero;
                }
            }
        }

        public void UnbindTexture()
        {
            _cachedAndroidSurface = IntPtr.Zero;
            if (_texExt == null) return;
            if (_texExt.LeftTexture != null) _texExt.LeftTexture = null;
            if (_texExt.RightTexture != null) _texExt.RightTexture = null;
        }

        public void DestroyLayerHost()
        {
            _cachedAndroidSurface = IntPtr.Zero;
            _superSamplingActive = false;
            _sharpeningActive = false;
            if (_hostObject != null)
            {
                VideoCompositionLayerSettingsBridge.Driver?.Detach(_hostObject);
                if (_layer != null)
                {
                    _layer.enabled = false;
                    CompositionLayerManager.Instance?.CompositionLayerDestroyed(_layer);
                }
                _hostObject.SetActive(false);
                if (Application.isPlaying) UnityEngine.Object.Destroy(_hostObject);
                else UnityEngine.Object.DestroyImmediate(_hostObject);
                _hostObject = null;
            }
            _layer = null;
            _quadData = null;
            _cylinderData = null;
            _texExt = null;
            _configuredAndroidSurfaceRes = Vector2.zero;
            _orderVerified = false;
        }

        public void InvalidateSession()
        {
            _orderVerified = false;
            _cachedAndroidSurface = IntPtr.Zero;
            SetEnabled(false);
            UnbindTexture();
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            UnsubscribeProviderEvents();
            InvalidateSession();
            DestroyLayerHost();
        }

        private void SubscribeProviderEvents()
        {
            if (_subscribedProvider) return;
            _subscribedProvider = true;
            OpenXRLayerProvider.Started += HandleProviderStarted;
            OpenXRLayerProvider.Stopped += HandleProviderStopped;
        }

        private void UnsubscribeProviderEvents()
        {
            if (!_subscribedProvider) return;
            _subscribedProvider = false;
            OpenXRLayerProvider.Started -= HandleProviderStarted;
            OpenXRLayerProvider.Stopped -= HandleProviderStopped;
        }

        private void HandleProviderStarted()
        {
            if (_disposed) return;
            SessionRestored?.Invoke();
        }

        private void HandleProviderStopped()
        {
            if (_disposed) return;
            InvalidateSession();
            SessionLost?.Invoke();
        }

        private static CompositionLayer FindPassthroughLayer(IReadOnlyCollection<CompositionLayer> layers)
        {
            // Composition Layers 2.4 exposes the dictionary keys as IReadOnlyCollection.
            // Use its struct enumerator to avoid boxing. Unknown providers and overlapping
            // old/new passthrough instances cannot prove the order, so keep the mesh.
            Type ptType = CompositionLayerManager.PassthroughLayerType;
            if (ptType == null || layers is not Dictionary<CompositionLayer, CompositionLayerManager.LayerInfo>.KeyCollection keys)
                return null;
            CompositionLayer found = null;
            foreach (var layer in keys)
            {
                if (layer == null || !layer.isActiveAndEnabled || layer.LayerData?.GetType() != ptType) continue;
                if (found != null) return null;
                found = layer;
            }
            return found;
        }

        private static CompositionLayer FindDefaultSceneLayer(CompositionLayerManager mgr)
        {
            if (mgr == null) return null;
            if (mgr.DefaultSceneCompositionLayer != null) return mgr.DefaultSceneCompositionLayer;
            IReadOnlyCollection<CompositionLayer> layers = mgr.CompositionLayers;
            if (layers == null) return null;
            foreach (CompositionLayer layer in layers)
            {
                if (layer != null && layer.LayerData is DefaultLayerData)
                {
                    return layer;
                }
            }
            return null;
        }

        private static int FindUnusedNegativeOrder(CompositionLayer targetLayer, int startOrder)
        {
            for (int cand = startOrder; cand >= -32; cand--)
            {
                if (targetLayer.CanChangeOrderTo(cand))
                {
                    return cand;
                }
            }
            return 0;
        }
    }
}
