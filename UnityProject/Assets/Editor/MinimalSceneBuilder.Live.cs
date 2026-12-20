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

            var badgeMat = CreateGlassPanelMaterial(
                "Mat_LiveStatusBadge.mat",
                badgeW / badgeH,
                0.48f,
                new Color(0.58f, 0.14f, 0.16f, 0.78f),
                0.006f,
                useBackdrop: false,
                renderQueue: 3118);
            var badgeBg = CreateCleanQuad(
                "LiveBadgePlate",
                root.transform,
                new Vector3(badgeCenterX, 0f, 0.002f),
                new Vector3(badgeW, badgeH, 1f),
                badgeMat);
            Object.DestroyImmediate(badgeBg.GetComponent<Collider>());

            Text statusLabel = CreateWorldUiText(
                root.transform,
                "LiveStatusLabel",
                new Vector3(badgeCenterX, 0f, -0.006f),
                new Vector2(210f, 44f),
                "LIVE · 直播中",
                22,
                TextAnchor.MiddleCenter,
                FontStyle.Bold,
                TextPrimary);
            statusLabel.supportRichText = false;
            statusLabel.horizontalOverflow = HorizontalWrapMode.Overflow;

            var qualityBarMat = CreateGlassPanelMaterial(
                "Mat_LiveQualityBarPlate.mat",
                barW / barH,
                0.48f,
                new Color(0.055f, 0.068f, 0.088f, 0.72f),
                0.006f,
                useBackdrop: false,
                renderQueue: 3116);
            var qualityBarBg = CreateCleanQuad(
                "LiveQualityBarPlate",
                root.transform,
                new Vector3(barCenterX, 0f, 0.003f),
                new Vector3(barW, barH, 1f),
                qualityBarMat);
            Object.DestroyImmediate(qualityBarBg.GetComponent<Collider>());

            var qualityTabMat = CreateGlassPanelMaterial(
                "Mat_LiveQualityTab.mat",
                tabW / tabH,
                0.46f,
                Color.clear,
                0.0f,
                useBackdrop: false,
                renderQueue: 3118);

            Color tabNormal = new Color(1f, 1f, 1f, 0f);
            Color tabHover = new Color(0.76f, 0.92f, 1f, 0.18f);
            Color tabActive = new Color(0.39f, 0.52f, 0.60f, 0.68f);
            string[] defaultTabLabels = { "原画", "蓝光", "超清", "高清", "标清" };
            var qualityTabs = new SpatialGlassButton[maxQualityTabs];

            for (int i = 0; i < maxQualityTabs; i++)
            {
                float tabX = barCenterX + (i - (maxQualityTabs - 1) * 0.5f) * tabPitch;
                var tab = CreateGroupedTabButton(
                    root.transform,
                    "Btn_LiveQualityTab" + i,
                    defaultTabLabels[i],
                    new Vector3(tabX, 0f, 0f),
                    new Vector2(tabW, tabH),
                    new Vector2(tabHitW, tabHitH),
                    qualityTabMat,
                    tabNormal,
                    tabHover,
                    tabActive,
                    fontSize: 22,
                    fontStyle: FontStyle.Bold);
                tab.ConfigureTabBehavior(stationaryText: true, useExternalActivePill: false);
                Text tabText = tab.GetComponentInChildren<Text>(true);
                if (tabText != null)
                {
                    tabText.supportRichText = false;
                    tabText.horizontalOverflow = HorizontalWrapMode.Overflow;
                }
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
