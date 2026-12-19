using System;
using UnityEngine;
#if HAS_META_OPENXR_BOUNDARY
using UnityEngine.XR.OpenXR;
using UnityEngine.XR.OpenXR.Features.Meta;
using UnityEngine.XR.OpenXR.NativeTypes;
#endif

namespace PhotonVR.XR.MetaQuest
{
    /// <summary>
    /// Isolated Meta Quest OpenXR Boundary Visibility driver (Round 3 Stage A2).
    /// Compiled ONLY when TARGET_META_QUEST is defined (zero references in PICO or Editor builds).
    /// Strictly respects Meta OpenXR runtime decisions: suppresses boundary ONLY when MR passthrough is active,
    /// and immediately restores VisibilityNotSuppressed before entering Dark Theater.
    /// </summary>
    public sealed class MetaQuestBoundaryDriver : IBoundaryVisibilityDriver
    {
        public event Action<BoundaryVisibilityState> StateChanged;

#if HAS_META_OPENXR_BOUNDARY
        private BoundaryVisibilityFeature _feature;
        private bool _subscribed;
#endif

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void RegisterDriver()
        {
            QuestBoundaryBridge.RegisterDriver(new MetaQuestBoundaryDriver());
        }

        public bool IsSupported
        {
            get
            {
#if HAS_META_OPENXR_BOUNDARY
                EnsureFeature();
                return _feature != null && _feature.enabled;
#else
                return false;
#endif
            }
        }

        public BoundaryVisibilityState CurrentState
        {
            get
            {
#if HAS_META_OPENXR_BOUNDARY
                EnsureFeature();
                if (_feature == null || !_feature.enabled) return BoundaryVisibilityState.Unsupported;
                return MapVisibility(_feature.currentVisibility);
#else
                return BoundaryVisibilityState.Unsupported;
#endif
            }
        }

        public bool TryRequestSuppressed(bool suppress, out string reason)
        {
#if HAS_META_OPENXR_BOUNDARY
            EnsureFeature();
            if (_feature == null)
            {
                reason = "feature_missing";
                return false;
            }
            if (!_feature.enabled)
            {
                reason = "extension_or_capability_disabled";
                return false;
            }

            XrBoundaryVisibility target = suppress
                ? XrBoundaryVisibility.VisibilitySuppressed
                : XrBoundaryVisibility.VisibilityNotSuppressed;

            XrResult result = _feature.TryRequestBoundaryVisibility(target);
            int code = (int)result;
            if (result == XrResult.Success)
            {
                reason = "XR_SUCCESS";
                return true;
            }
            if (code == BoundaryVisibilityFeature.XR_BOUNDARY_VISIBILITY_SUPPRESSION_NOT_ALLOWED_META)
            {
                reason = "XR_BOUNDARY_VISIBILITY_SUPPRESSION_NOT_ALLOWED_META";
                return false;
            }

            reason = "XrResult_" + result + "(" + code + ")";
            return false;
#else
            reason = "meta_openxr_not_compiled";
            return false;
#endif
        }

#if HAS_META_OPENXR_BOUNDARY
        private void EnsureFeature()
        {
            if (_feature == null && OpenXRSettings.Instance != null)
            {
                _feature = OpenXRSettings.Instance.GetFeature<BoundaryVisibilityFeature>();
            }
            if (_feature != null && !_subscribed)
            {
                _subscribed = true;
                _feature.boundaryVisibilityChanged += OnBoundaryVisibilityChanged;
            }
        }

        private void OnBoundaryVisibilityChanged(object sender, XrBoundaryVisibility visibility)
        {
            BoundaryVisibilityState mapped = MapVisibility(visibility);
            Debug.Log("[PhotonR3] BoundaryVisibility runtimeEvent=" + visibility + " mapped=" + mapped);
            StateChanged?.Invoke(mapped);
        }

        private static BoundaryVisibilityState MapVisibility(XrBoundaryVisibility visibility)
        {
            switch (visibility)
            {
                case XrBoundaryVisibility.VisibilitySuppressed:
                    return BoundaryVisibilityState.Suppressed;
                case XrBoundaryVisibility.VisibilityNotSuppressed:
                    return BoundaryVisibilityState.NotSuppressed;
                default:
                    return BoundaryVisibilityState.Unsupported;
            }
        }
#endif
    }
}
