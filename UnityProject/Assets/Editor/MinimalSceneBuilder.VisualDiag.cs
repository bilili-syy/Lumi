using Ui = PhotonVR.Editor.SpatialUiFactory;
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
            var plateMat = Ui.Panel("Mat_VisualDiagPlate.mat", w / h, UiPanelStyle.Panel, UiRadius.Panel, 0.0045f, true, UiLayer.Modal - 4);
            plateMat.SetFloat("_UseModalBlur", 1f);
            plateMat.SetFloat("_TopDarken", 0.14f);
            EditorUtility.SetDirty(plateMat);

            var plate = CreateCleanQuad("VisualDiagPlate", root.transform, new Vector3(0f, 0f, 0.008f), new Vector3(w, h, 1f), plateMat);
            Object.DestroyImmediate(plate.GetComponent<Collider>());
            plate.AddComponent<BoxCollider>().size = new Vector3(1f, 1f, 0.02f);
            plate.AddComponent<SpatialHudPlate>();

            var btnMat = Ui.Panel("Mat_VisualDiagBtn.mat", 2.4f, UiPanelStyle.Control, UiRadius.Pill, 0f, false, UiLayer.Modal + 3);
            var form = new Ui.Form(root.transform, btnMat, -.014f, labelOffset: -.008f);

            // Header row [-0.796, +0.796]
            form.Label("DiagTitle", "R14 清晰度诊断实验室  ·  单变量 A/B 对照", -0.10f, 0.448f, 1.38f, UiType.Title, UiColor.TextPrimary, height: 0.068f, align: TextAnchor.MiddleLeft);
            var btnReset = form.Button("Diag_Reset", "恢复默认", 0.562f, 0.448f, 0.212f, 0.070f, UiType.Body);
            var btnClose = form.CloseButton("Diag_Close", 0.742f, 0.448f);

            // Live display & projection readout
            Text metrics = form.Label("DiagMetrics", "检测显示参数中…", 0f, 0.330f, 1.592f, UiType.Caption, UiColor.TextSecondary, height: 0.138f, align: TextAnchor.MiddleLeft);

            // Control row: 5 single-variable switches spanning [-0.796, +0.796] (5 * 0.306 + 4 * 0.0155 = 1.592)
            var btnBackdrop = form.Button("Diag_Backdrop", "背景：磨砂", -0.643f, 0.200f, 0.306f, 0.072f, UiType.Caption);
            var btnTextMode = form.Button("Diag_TextMode", "文字：TMP SDF", -0.3215f, 0.200f, 0.306f, 0.072f, UiType.Caption);
            var btnTextScale = form.Button("Diag_TextScale", "字号：1.0×", 0.000f, 0.200f, 0.306f, 0.072f, UiType.Caption);
            var btnEyeScale = form.Button("Diag_EyeScale", "每眼倍率：1.0×", 0.3215f, 0.200f, 0.306f, 0.072f, UiType.Caption);
            var btnCompLayer = form.Button("Diag_CompLayer", "合成层：关闭（EyeBuf）", 0.643f, 0.200f, 0.306f, 0.072f, UiType.Caption);

            // Fine CJK side-by-side comparison: Fixed Legacy Bitmap vs Live TMP SDF
            form.Label("LegacyCaption", "【旧版位图对照 Legacy UI.Text】", -0.404f, 0.112f, 0.784f, UiType.Caption, UiColor.TextSecondary, height: 0.044f);
            form.Label("SdfCaption", "【新版 SDF 对照 TextMeshPro SDF】", 0.404f, 0.112f, 0.784f, UiType.Caption, UiColor.TextSecondary, height: 0.044f);

            const string phrase = "搜索视频 · 继续观看 · 收藏 · 播放队列 · 推荐与关注 · 08：36\n火星 · 杰泽罗 · 月照雪岭 · 暮光木屋 · 湖畔栈台 · 真实透视";
            Text legacySample = form.Label("LegacySample", phrase, -0.412f, 0.022f, 0.760f, UiType.Caption, UiColor.TextPrimary, height: 0.125f);
            Text sdfSample = form.Label("SdfSample", phrase, 0.412f, 0.022f, 0.760f, UiType.Caption, UiColor.TextPrimary, height: 0.125f);

            // High-frequency resolution chart slots: Left = Eye Buffer, Right = OpenXR Quad Composition Layer target
            form.Label("EyeChartLabel", "Eye Buffer 标准眼缓冲采样（1536×512 线对与对准靶）", -0.404f, -0.092f, 0.76f, UiType.Caption, UiColor.TextSecondary, height: 0.044f, align: TextAnchor.MiddleCenter);
            form.Label("CompChartLabel", "OpenXR Quad 独立合成层对照位（开启合成层直通合成器）", 0.404f, -0.092f, 0.76f, UiType.Caption, UiColor.TextSecondary, height: 0.044f, align: TextAnchor.MiddleCenter);

            var chartMat = CreateOrLoadMaterial("Mat_VisualDiagChart.mat", "Universal Render Pipeline/Unlit");
            chartMat.renderQueue = UiLayer.ModalControl + 4;

            var eyeChart = CreateCleanQuad("EyeBufferChart", root.transform, new Vector3(-0.404f, -0.256f, -0.016f), new Vector3(0.76f, 0.25f, 1f), chartMat);
            Object.DestroyImmediate(eyeChart.GetComponent<Collider>());

            var compFallback = CreateCleanQuad("CompFallbackChart", root.transform, new Vector3(0.404f, -0.256f, -0.016f), new Vector3(0.76f, 0.25f, 1f), chartMat);
            Object.DestroyImmediate(compFallback.GetComponent<Collider>());

            var compHost = Child("OpenXRQuadLayerHost", root.transform, 0.404f, -0.256f, -0.020f);
            compHost.SetActive(false);

            form.Label("DiagHint", "提示：切换任意单一项观察清晰度差异，再切回默认。按 B 或点击 × 关闭并自动释放合成层。", 0f, -0.450f, 1.592f, UiType.Caption, UiColor.TextSecondary, height: 0.052f, align: TextAnchor.MiddleCenter);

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
