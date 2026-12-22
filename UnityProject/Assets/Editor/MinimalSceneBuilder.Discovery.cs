using Ui = PhotonVR.Editor.SpatialUiFactory;
using PhotonVR.UI;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;

namespace PhotonVR.Editor
{
    public static partial class MinimalSceneBuilder
    {
        private static Texture2D[] LoadLocalCovers()
        {
            var ids = AssetDatabase.FindAssets("t:Texture2D",new[]{"Assets/Textures/Library"});
            return System.Array.ConvertAll(ids,id =>
            {
                string path = AssetDatabase.GUIDToAssetPath(id);
                var importer = AssetImporter.GetAtPath(path) as TextureImporter;
                if (importer != null && (importer.npotScale != TextureImporterNPOTScale.None ||
                    importer.wrapMode != TextureWrapMode.Clamp || !importer.mipmapEnabled ||
                    importer.filterMode != FilterMode.Trilinear || importer.anisoLevel != 8 ||
                    importer.textureCompression != TextureImporterCompression.Uncompressed))
                {
                    importer.npotScale = TextureImporterNPOTScale.None;
                    importer.wrapMode = TextureWrapMode.Clamp;
                    importer.mipmapEnabled = true;
                    importer.filterMode = FilterMode.Trilinear;
                    importer.anisoLevel = 8;
                    importer.textureCompression = TextureImporterCompression.Uncompressed;
                    importer.SaveAndReimport();
                }
                return AssetDatabase.LoadAssetAtPath<Texture2D>(path);
            });
        }

        private static void BuildDiscoveryControls(GameObject root)
        {
            var badgeMaterial = CreateOrLoadUiTextMaterial("Mat_ModalText.mat", UiLayer.ModalText);
            var cover = CreateOrLoadMaterial("Mat_DiscoveryCover.mat", "PhotonVR/PlayerChrome");
            cover.renderQueue=UiLayer.ModalControl + 2;
            cover.SetFloat("_IconId", -3);
            EditorUtility.SetDirty(cover);
            var controls = Ui.Panel("Mat_DiscoveryControl.mat", 2, UiPanelStyle.Control, UiRadius.Pill, 0, false, UiLayer.Modal + 3);
            // R18: video tiles use the scene-picker tile glass with their own aspect (no stretched corners).
            var tileMat = Ui.Panel("Mat_DiscoveryTile.mat", .393f/.3f, UiPanelStyle.Tile, UiRadius.Card, .004f, false, UiLayer.Modal + 3);
            void Picture(Transform parent,string id,float x,float y,float w,float h)
            {
                var pic=CreateCleanQuad(id,parent,new Vector3(x,y,-.017f),new Vector3(w,h,1),cover);
                Object.DestroyImmediate(pic.GetComponent<Collider>());
                pic.AddComponent<DiscoveryImage>();
            }
            var form = new Ui.Form(root.transform, controls, -.016f, stationary: false, truncate: true);
            // Symmetric inner grid [-0.816, +0.816] (span 1.632m).
            form.Button("BrowseHome", "主页", -.750f, .492f, .132f, .074f, UiType.Subtitle);
            form.Button("BrowseLive", "直播", -.606f, .492f, .132f, .074f, UiType.Subtitle);
            form.Button("BrowseSearch", "搜索", -.462f, .492f, .132f, .074f, UiType.Subtitle);
            form.Button("BrowseMe", "我的", -.318f, .492f, .132f, .074f, UiType.Subtitle);
            Ui.Text(root.transform, "Heading", new Vector3(.10f, .492f, -.024f), new Vector2(480, UiType.Title * 1.65f),
                "", UiType.Title, TextAnchor.MiddleCenter, color: UiColor.TextPrimary, overflow: true).fontStyle=FontStyle.Bold;
            form.Button("BrowseAction", "快捷控制", .576f, .492f, .248f, .074f, UiType.Subtitle);
            form.CloseButton("QueueClose", .766f, .492f);
            form.Button("Query", "输入关键词", -.306f, .390f, 1.020f, .074f, UiType.Subtitle);
            form.Button("SearchSubmit", "搜索", .328f, .390f, .220f, .074f, UiType.Body);
            form.Button("ScopeOnline", "全站", .510f, .390f, .116f, .074f, UiType.Body);
            form.Button("ScopeLive", "直播", .634f, .390f, .116f, .074f, UiType.Body);
            form.Button("ScopeQueue", "队列", .758f, .390f, .116f, .074f, UiType.Body);
            for(int i=0;i<7;i++) form.Button("Section"+i, "", (i-3)*.23533f, .390f, .220f, .072f, UiType.Body);
            for(int i=0;i<6;i++) form.Button("Keyword"+i, "", (i-2.5f)*.2748f, .292f, .258f, .068f, UiType.Body);
            form.Button("SearchSort", "综合排序", 1.5f * .2748f, .292f, .258f, .068f, UiType.Body);
            form.Button("SearchTime", "全部时间", 2.5f * .2748f, .292f, .258f, .068f, UiType.Body);
            Picture(root.transform,"ProfileImage",-.762f,.392f,.108f,.108f);
            Ui.Text(root.transform, "Identity", new Vector3(-.386f, .414f, -.024f), new Vector2(600, UiType.Subtitle * 1.65f),
                "", UiType.Subtitle, TextAnchor.MiddleLeft, color: UiColor.TextPrimary, overflow: true);
            Ui.Text(root.transform, "Bio", new Vector3(-.386f, .368f, -.024f), new Vector2(600, UiType.Body * 1.65f),
                "", UiType.Body, TextAnchor.MiddleLeft, color: UiColor.TextSecondary, overflow: true);
            Ui.Text(root.transform, "Stats", new Vector3(.386f, .392f, -.024f), new Vector2(860, UiType.Body * 1.65f),
                "", UiType.Body, TextAnchor.MiddleRight, color: UiColor.TextPrimary, overflow: true);
            Ui.Text(root.transform, "AuthorBio", new Vector3(0f, .288f, -.024f), new Vector2(1632, UiType.Body * 1.65f),
                "", UiType.Body, TextAnchor.MiddleLeft, color: UiColor.TextSecondary, overflow: true);
            for(int i=0;i<8;i++)
            {
                var row = Ui.Button(root.transform, "Btn_QueueItem" + i, "", new Vector3(0, 0, -.018f),
                    new Vector2(.393f, .3f), tileMat, UiButtonStyle.Tile, hit: new Vector2(.390f, .3f));
                var visual = row.transform.Find("VisualRoot");
                // Cover spans [-0.1845, +0.1845]; 385px canvas with 8mm inset aligns text edges identically to cover edges.
                Picture(visual,"Cover",0,.058f,.369f,.164f);
                var format = Ui.Text(visual, "FormatBadge", new Vector3(-.094f, .112f, -.026f), new Vector2(164, 40),
                    "", UiType.Caption, TextAnchor.MiddleCenter, FontStyle.Bold, UiColor.TextPrimary, overflow: true);
                var plate = format.transform.parent.gameObject.AddComponent<Image>();
                plate.material = badgeMaterial;
                plate.color = UiColor.SurfaceBanner;
                plate.raycastTarget = false;
                plate.gameObject.SetActive(false);
                var cap = Ui.Text(visual, "Caption", new Vector3(0, -.068f, -.024f), new Vector2(385, 72f),
                    "", UiType.Body, TextAnchor.UpperLeft, color: UiColor.TextPrimary, overflow: false);
                cap.verticalOverflow = VerticalWrapMode.Truncate;
                cap.lineSpacing = 1.05f;
                var det = Ui.Text(visual, "Detail", new Vector3(0, -.126f, -.024f), new Vector2(385, UiType.Caption * 1.5f),
                    "", UiType.Caption, TextAnchor.MiddleLeft, color: UiColor.TextSecondary, overflow: false);
                det.verticalOverflow = VerticalWrapMode.Truncate;
                var bdg = Ui.Text(visual, "Badge", new Vector3(.1225f, -.126f, -.024f), new Vector2(140, UiType.Caption * 1.5f),
                    "", UiType.Caption, TextAnchor.MiddleRight, color: UiColor.TextPrimary, overflow: true);
                bdg.verticalOverflow = VerticalWrapMode.Truncate;
            }
            var tipMat = Ui.Panel("Mat_DiscoveryTooltip.mat", .76f / .124f, UiPanelStyle.Banner, UiRadius.Card, .003f, false, UiLayer.ModalText + 2);
            var tipRoot = new GameObject("FullTitleTooltip");
            tipRoot.transform.SetParent(root.transform, false);
            tipRoot.transform.localPosition = new Vector3(0f, 0f, -.042f);
            var tipBg = CreateCleanQuad("TooltipPlate", tipRoot.transform, Vector3.zero, new Vector3(.76f, .124f, 1f), tipMat);
            Object.DestroyImmediate(tipBg.GetComponent<Collider>());
            var tipText = Ui.Text(tipRoot.transform, "FullTitleTooltipText", new Vector3(0f, 0f, -.004f), new Vector2(736f, 112f),
                "", UiType.Body, TextAnchor.MiddleLeft, color: UiColor.TextPrimary, overflow: false);
            tipText.verticalOverflow = VerticalWrapMode.Truncate;
            tipRoot.SetActive(false);
            Ui.Text(root.transform, "Empty", new Vector3(0, -.07f, -.024f), new Vector2(1540, UiType.Title * 1.65f),
                "", UiType.Title, TextAnchor.MiddleCenter, color: UiColor.TextSecondary, overflow: true);
            form.Button("RetryBrowse", "重试", 0, -.196f, .29f, .074f, UiType.Subtitle);
            form.Button("SwitchToQueue", "切到当前队列", .158f, -.196f, .29f, .074f, UiType.Subtitle);
            form.Button("QueuePrev", "上一页", -.706f, -.492f, .220f, .074f, UiType.Subtitle);
            form.Button("QueueNext", "下一页", .706f, -.492f, .220f, .074f, UiType.Subtitle);
            form.Button("BrowseBack", "返回", -.494f, -.492f, .172f, .074f, UiType.Subtitle);
            form.Button("BrowseExtra", "清空记录", .464f, -.492f, .232f, .074f, UiType.Body);
            Ui.Text(root.transform, "Page", new Vector3(0, -.492f, -.024f), new Vector2(720, UiType.Body * 1.65f),
                "", UiType.Body, TextAnchor.MiddleCenter, color: UiColor.TextSecondary, overflow: true);
        }
    }
}
