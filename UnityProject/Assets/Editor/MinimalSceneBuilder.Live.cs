using Ui = PhotonVR.Editor.SpatialUiFactory;
using PhotonVR.UI;
using UnityEngine;
using UnityEngine.UI;

namespace PhotonVR.Editor
{
    public static partial class MinimalSceneBuilder
    {
        private sealed class LiveHudControls
        {
            public GameObject Root;
            public Transform BadgePlate;
            public Text StatusLabel;
            public Transform QualityBarPlate;
            public SpatialGlassButton[] QualityTabs;
            public SpatialGlassButton QualityButton;
        }

        private static LiveHudControls BuildLiveHudControls(Transform headerTransform)
        {
            // Sits cleanly centered beneath TopPlate where SpatialSeekBar is hidden during live playback.
            // Preserves all objects and coordinates verified by quest3_player_bars_check.py.
            var root = Child("LiveHudRoot", headerTransform, 0f, -0.088f, -0.012f);

            const int maxQualityTabs = 5;
            const float badgeW = 0.220f;
            const float badgeH = 0.048f;
            const float gap = 0.022f;
            const float tabW = 0.104f;
            const float tabH = 0.042f;
            const float tabHitW = 0.108f;
            const float tabHitH = 0.056f;
            const float tabPitch = 0.110f;
            const float barPad = 0.016f;
            const float barH = 0.052f;
            float barW = maxQualityTabs * tabPitch + barPad; // 0.566m default 5-tab capsule width
            float totalW = badgeW + gap + barW;              // 0.808m symmetrical total span
            float badgeCenterX = -totalW * 0.5f + badgeW * 0.5f;
            float barCenterX = totalW * 0.5f - barW * 0.5f;

            var badgeMat = Ui.Panel("Mat_LiveStatusBadge.mat", badgeW / badgeH, UiPanelStyle.Danger, UiRadius.Pill, 0.006f, false, UiLayer.Popover + 8);
            var badgeBg = CreateCleanQuad(
                "LiveBadgePlate",
                root.transform,
                new Vector3(badgeCenterX, 0f, 0.002f),
                new Vector3(badgeW, badgeH, 1f),
                badgeMat);
            Object.DestroyImmediate(badgeBg.GetComponent<Collider>());

            Text statusLabel = Ui.Text(
                root.transform,
                "LiveStatusLabel",
                new Vector3(badgeCenterX, 0f, -0.006f),
                new Vector2(220f, 44f),
                PhotonVR.Core.UiStrings.LiveNow, UiType.Caption,
                TextAnchor.MiddleCenter,
                FontStyle.Bold,
                UiColor.TextPrimary);
            statusLabel.horizontalOverflow = HorizontalWrapMode.Overflow;

            var qualityBarMat = Ui.Panel("Mat_LiveQualityBarPlate.mat", barW / barH, UiPanelStyle.Panel, UiRadius.Pill, 0.006f, false, UiLayer.Popover + 6);
            var qualityBarBg = CreateCleanQuad(
                "LiveQualityBarPlate",
                root.transform,
                new Vector3(barCenterX, 0f, 0.003f),
                new Vector3(barW, barH, 1f),
                qualityBarMat);
            Object.DestroyImmediate(qualityBarBg.GetComponent<Collider>());

            var qualityTabMat = Ui.Panel("Mat_LiveQualityTab.mat", tabW / tabH, UiPanelStyle.Control, UiRadius.Pill, 0.0f, false, UiLayer.Popover + 8);

            string[] defaultTabLabels = { "原画", "蓝光", "超清", "高清", "标清" };
            var qualityTabs = new SpatialGlassButton[maxQualityTabs];

            for (int i = 0; i < maxQualityTabs; i++)
            {
                float tabX = barCenterX + (i - (maxQualityTabs - 1) * 0.5f) * tabPitch;
                var tab = Ui.Button(root.transform, "Btn_LiveQualityTab" + i, defaultTabLabels[i], new Vector3(tabX, 0f, 0f),
                    new Vector2(tabW, tabH), qualityTabMat, UiButtonStyle.Tab, UiType.Caption, new Vector2(tabHitW, tabHitH));
                tab.ConfigureTabBehavior(stationaryText: true, useExternalActivePill: false);
                Text tabText = tab.GetComponentInChildren<Text>(true);
                if (tabText != null)
                    tabText.horizontalOverflow = HorizontalWrapMode.Overflow;
                qualityTabs[i] = tab;
            }

            root.SetActive(false);
            return new LiveHudControls
            {
                Root = root,
                BadgePlate = badgeBg.transform,
                StatusLabel = statusLabel,
                QualityBarPlate = qualityBarBg.transform,
                QualityTabs = qualityTabs,
                QualityButton = null
            };
        }
    }
}
