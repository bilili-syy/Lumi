using System;
using UnityEngine;

namespace PhotonVR.XR
{
    [Serializable]
    public sealed class PanelSpatialHandoffState
    {
        public long seq;
        public string origin;
        public string channel;
        public string mediaId;
        public int queueIndex;
        public long positionMs;
        public bool muted;
        public bool manualPaused;
    }

    /// <summary>
    /// Unity C# bridge to com.photonvr.panel.PanelSpatialHandoff (Round 3 Stage A1).
    /// Transfers ONLY non-sensitive playback state (channel, mediaId, queueIndex, positionMs, muted, manualPaused).
    /// Safe no-op in Unity Editor or non-Android platforms.
    /// </summary>
    public static class QuestPanelHandoffBridge
    {
        public static bool IsAvailable
        {
            get
            {
                // User requested direct Spatial Video Mode only (no 2D system panel UI)
                return false;
            }
        }

        public static bool TryConsumeFromPanel(out PanelSpatialHandoffState state)
        {
            state = null;
            if (!IsAvailable) return false;
#if UNITY_ANDROID && !UNITY_EDITOR && TARGET_META_QUEST
            try
            {
                using (var unityPlayer = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                using (var activity = unityPlayer.GetStatic<AndroidJavaObject>("currentActivity"))
                using (var handoff = new AndroidJavaClass("com.photonvr.panel.PanelSpatialHandoff"))
                {
                    if (activity == null) return false;
                    string json = handoff.CallStatic<string>("consumePendingJson", activity, "spatial");
                    if (string.IsNullOrEmpty(json)) return false;
                    state = JsonUtility.FromJson<PanelSpatialHandoffState>(json);
                    return state != null && state.seq > 0;
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[PhotonR3] QuestPanelHandoffBridge consume failed: " + ex.Message);
                return false;
            }
#else
            return false;
#endif
        }

        public static bool SaveAndReturnToSystemPanel(
            string channel,
            string mediaId,
            int queueIndex,
            double positionSeconds,
            bool muted,
            bool manualPaused)
        {
#if UNITY_ANDROID && !UNITY_EDITOR && TARGET_META_QUEST
            try
            {
                long posMs = Math.Max(0L, (long)(positionSeconds * 1000.0));
                using (var unityPlayer = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                using (var activity = unityPlayer.GetStatic<AndroidJavaObject>("currentActivity"))
                using (var handoff = new AndroidJavaClass("com.photonvr.panel.PanelSpatialHandoff"))
                {
                    if (activity == null) return false;
                    handoff.CallStatic(
                        "saveState",
                        activity,
                        "spatial",
                        channel ?? "recommend",
                        mediaId ?? "",
                        Math.Max(0, queueIndex),
                        posMs,
                        muted,
                        manualPaused);
                    return handoff.CallStatic<bool>("returnToSystemPanel", activity);
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[PhotonR3] QuestPanelHandoffBridge return failed: " + ex.Message);
                return false;
            }
#else
            Debug.Log("[PhotonR3] ReturnToSystemPanel requested (no-op outside Quest Android).");
            return false;
#endif
        }
    }
}
