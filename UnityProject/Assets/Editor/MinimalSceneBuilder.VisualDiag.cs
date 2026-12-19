using PhotonVR.UI;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;

namespace PhotonVR.Editor
{
    public static partial class MinimalSceneBuilder
    {
        private static SpatialVisualDiagnosticPanel BuildVisualDiagnosticPanel(Transform parent)
        {
            var root = Child("VisualDiagPanel", parent, 0f, 0f, -0.018f);
            const float w = 1.68f;
            const float h = 1.04f;
            var plateMat = CreateGlassPanelMaterial("Mat_VisualDiagPlate.mat", w / h, 0.062f, new Color(0.048f, 0.058f, 0.076f, 0.78f), 0.0045f, true, 3141);
            plateMat.SetFloat("_UseModalBlur", 1f);
            plateMat.SetFloat("_TopDarken", 0.14f);
            plateMat.SetColor("_RimColor", new Color(0.90f, 0.95f, 1f, 0.36f));
            EditorUtility.SetDirty(plateMat);

            var plate = CreateCleanQuad("VisualDiagPlate", root.transform, new Vector3(0f, 0f, 0.008f), new Vector3(w, h, 1f), plateMat);
            Object.DestroyImmediate(plate.GetComponent<Collider>());
            plate.AddComponent<BoxCollider>().size = new Vector3(1f, 1f, 0.02f);
            plate.AddComponent<SpatialHudPlate>();

            var btnMat = CreateGlassPanelMaterial("Mat_VisualDiagBtn.mat", 2.4f, 0.42f, Color.clear, 0f, false, 3148);
            Color normal = new Color(0.86f, 0.91f, 0.98f, 0.10f);
            Color hover = new Color(0.92f, 0.96f, 1f, 0.24f);
            Color active = new Color(0.62f, 0.89f, 0.94f, 0.34f);

            SpatialGlassButton Btn(string id, string label, float x, float y, float bw, float bh = 0.072f, int size = 27)
            {
                var b = CreateGroupedTabButton(root.transform, "Btn_Diag_" + id, label, new Vector3(x, y, -0.014f),
                    new Vector2(bw, bh), new Vector2(bw, bh), btnMat, normal, hover, active, size, FontStyle.Normal);
                b.ConfigureTabBehavior(true, false);
                return b;
            }

            Text Label(string id, string text, float x, float y, float lw, float lh, int size, Color color, TextAnchor align = TextAnchor.MiddleLeft)
            {
                var t = CreateWorldUiText(root.transform, id, new Vector3(x, y, -0.022f), new Vector2(lw * 1000f, lh * 1000f), text, size, align, FontStyle.Normal, color);
                t.supportRichText = false;
                t.raycastTarget = false;
                return t;
            }

            // Header row [-0.796, +0.796]
            Label("DiagTitle", "R14 清晰度诊断实验室  ·  单变量 A/B 对照", -0.10f, 0.448f, 1.38f, 0.068f, 34, Color.white, TextAnchor.MiddleLeft);
            var btnReset = Btn("Reset", "恢复默认", 0.562f, 0.448f, 0.212f, 0.070f, 26);
            var btnClose = Btn("Close", "×", 0.742f, 0.448f, 0.108f, 0.070f, 38);

            // Live display & projection readout
            Text metrics = Label("DiagMetrics", "检测显示参数中…", 0f, 0.330f, 1.592f, 0.138f, 24, new Color(0.76f, 0.91f, 1f, 0.98f), TextAnchor.MiddleLeft);

            // Control row: 5 single-variable switches spanning [-0.796, +0.796] (5 * 0.306 + 4 * 0.0155 = 1.592)
            var btnBackdrop = Btn("Backdrop", "背景: 磨砂", -0.643f, 0.200f, 0.306f, 0.072f, 25);
            var btnTextMode = Btn("TextMode", "文字: TMP SDF", -0.3215f, 0.200f, 0.306f, 0.072f, 25);
            var btnTextScale = Btn("TextScale", "字号: 1.0×", 0.000f, 0.200f, 0.306f, 0.072f, 25);
            var btnEyeScale = Btn("EyeScale", "每眼倍率: 1.0×", 0.3215f, 0.200f, 0.306f, 0.072f, 25);
            var btnCompLayer = Btn("CompLayer", "合成层: 关闭(EyeBuf)", 0.643f, 0.200f, 0.306f, 0.072f, 24);

            // Fine CJK side-by-side comparison: Fixed Legacy Bitmap vs Live TMP SDF
            Label("LegacyCaption", "【旧版位图对照 Legacy UI.Text】", -0.404f, 0.112f, 0.784f, 0.044f, 24, new Color(0.78f, 0.84f, 0.91f, 0.95f));
            Label("SdfCaption", "【新版 SDF 对照 TextMeshPro SDF】", 0.404f, 0.112f, 0.784f, 0.044f, 24, new Color(0.66f, 0.94f, 0.90f, 0.98f));

            const string phrase = "搜索视频 · 继续观看 · 收藏 · 播放队列 · 推荐与关注 · 08:36\n火星 · 杰泽罗 · 月照雪岭 · 暮光木屋 · 湖畔栈台 · 真实透视";
            Text legacySample = Label("LegacySample", phrase, -0.412f, 0.022f, 0.760f, 0.125f, 25, Color.white);
            Text sdfSample = Label("SdfSample", phrase, 0.412f, 0.022f, 0.760f, 0.125f, 25, Color.white);

            // High-frequency resolution chart slots: Left = Eye Buffer, Right = OpenXR Quad Composition Layer target
            Label("EyeChartLabel", "Eye Buffer 标准眼缓冲采样 (1536×512 线对与对准靶)", -0.404f, -0.092f, 0.76f, 0.044f, 23, new Color(0.78f, 0.84f, 0.91f, 0.95f), TextAnchor.MiddleCenter);
            Label("CompChartLabel", "OpenXR Quad 独立合成层对照位 (开启合成层直通合成器)", 0.404f, -0.092f, 0.76f, 0.044f, 23, new Color(0.66f, 0.94f, 0.90f, 0.98f), TextAnchor.MiddleCenter);

            var chartMat = CreateOrLoadMaterial("Mat_VisualDiagChart.mat", "Universal Render Pipeline/Unlit");
            chartMat.renderQueue = 3156;

            var eyeChart = CreateCleanQuad("EyeBufferChart", root.transform, new Vector3(-0.404f, -0.256f, -0.016f), new Vector3(0.76f, 0.25f, 1f), chartMat);
            Object.DestroyImmediate(eyeChart.GetComponent<Collider>());

            var compFallback = CreateCleanQuad("CompFallbackChart", root.transform, new Vector3(0.404f, -0.256f, -0.016f), new Vector3(0.76f, 0.25f, 1f), chartMat);
            Object.DestroyImmediate(compFallback.GetComponent<Collider>());

            var compHost = Child("OpenXRQuadLayerHost", root.transform, 0.404f, -0.256f, -0.020f);
            compHost.SetActive(false);

            Label("DiagHint", "提示：切换任意单一项观察清晰度差异，再切回默认。按 F9 或点击 × 关闭并自动释放合成层。", 0f, -0.450f, 1.592f, 0.052f, 24, new Color(0.75f, 0.82f, 0.89f, 0.92f), TextAnchor.MiddleCenter);

            var panel = root.AddComponent<SpatialVisualDiagnosticPanel>();
            panel.Configure(
                metrics, legacySample, sdfSample,
                eyeChart.GetComponent<MeshRenderer>(), compFallback.GetComponent<MeshRenderer>(), compHost,
                btnBackdrop, btnTextMode, btnTextScale, btnEyeScale, btnCompLayer, btnReset, btnClose);

            root.SetActive(false);
            return panel;
        }
    }
}
