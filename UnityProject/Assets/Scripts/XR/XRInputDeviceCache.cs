using System.Collections.Generic;
using UnityEngine;
using UnityEngine.XR;

namespace PhotonVR.XR
{
    /// <summary>
    /// Zero-allocation event-driven cache for UnityEngine.XR.InputDevices.GetDevicesAtXRNode.
    /// Unity's native GetDevicesAtXRNode allocates ~40 B per call even when reusing a List buffer;
    /// refreshing only on device connection/config events (or when a cached device becomes invalid)
    /// eliminates steady-state per-frame XR polling GC.
    /// </summary>
    public static class XRInputDeviceCache
    {
        private const int NodeCapacity = 9; // XRNode enum values 0..8 (LeftEye..TrackingReference)
        private const float EmptyNodeProbeIntervalSeconds = 1.0f;
        private static readonly List<InputDevice>[] NodeDevices = CreateBuckets();
        private static readonly float[] NextEmptyProbeTime = new float[NodeCapacity];
        private static int _dirtyMask = (1 << NodeCapacity) - 1;
        private static bool _subscribed;

        private static List<InputDevice>[] CreateBuckets()
        {
            var buckets = new List<InputDevice>[NodeCapacity];
            for (int i = 0; i < NodeCapacity; i++)
            {
                buckets[i] = new List<InputDevice>(2);
            }
            return buckets;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStaticState()
        {
            if (_subscribed)
            {
                InputDevices.deviceConnected -= OnDeviceChanged;
                InputDevices.deviceDisconnected -= OnDeviceChanged;
                InputDevices.deviceConfigChanged -= OnDeviceChanged;
                _subscribed = false;
            }
            for (int i = 0; i < NodeCapacity; i++)
            {
                NodeDevices[i].Clear();
                NextEmptyProbeTime[i] = 0f;
            }
            _dirtyMask = (1 << NodeCapacity) - 1;
        }

#if !UNITY_EDITOR && !DEVELOPMENT_BUILD
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void DisableReleaseLogStackTraces()
        {
            Application.SetStackTraceLogType(LogType.Log, StackTraceLogType.None);
        }
#endif

        public static void Invalidate()
        {
            _dirtyMask = (1 << NodeCapacity) - 1;
            for (int i = 0; i < NodeCapacity; i++)
            {
                NextEmptyProbeTime[i] = 0f;
            }
        }

        public static IReadOnlyList<InputDevice> GetDevices(XRNode node)
        {
            EnsureSubscribed();
            int idx = (int)node;
            if ((uint)idx >= NodeCapacity)
            {
                var fallback = new List<InputDevice>(2);
                InputDevices.GetDevicesAtXRNode(node, fallback);
                return fallback;
            }

            List<InputDevice> list = NodeDevices[idx];
            int bit = 1 << idx;
            bool needsRefresh = (_dirtyMask & bit) != 0;
            if (!needsRefresh)
            {
                if (list.Count == 0)
                {
                    // Bounded 1 Hz rediscovery on active XR runtimes in case a provider exposes a node
                    // after startup/resume without firing an extra deviceConnected event.
                    if (XRSettings.isDeviceActive && Time.realtimeSinceStartup >= NextEmptyProbeTime[idx])
                    {
                        needsRefresh = true;
                    }
                }
                else
                {
                    for (int i = 0; i < list.Count; i++)
                    {
                        if (!list[i].isValid)
                        {
                            needsRefresh = true;
                            break;
                        }
                    }
                }
            }

            if (needsRefresh)
            {
                list.Clear();
                InputDevices.GetDevicesAtXRNode(node, list);
                _dirtyMask &= ~bit;
                NextEmptyProbeTime[idx] = list.Count == 0
                    ? Time.realtimeSinceStartup + EmptyNodeProbeIntervalSeconds
                    : 0f;
            }

            return list;
        }

        private static void EnsureSubscribed()
        {
            if (_subscribed) return;
            _subscribed = true;
            InputDevices.deviceConnected += OnDeviceChanged;
            InputDevices.deviceDisconnected += OnDeviceChanged;
            InputDevices.deviceConfigChanged += OnDeviceChanged;
        }

        private static void OnDeviceChanged(InputDevice _)
        {
            _dirtyMask = (1 << NodeCapacity) - 1;
        }
    }
}
