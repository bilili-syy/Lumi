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

        private static void BuildDiscoveryControls(GameObject root, Material surface)
        {
            var ink = new Color(.93f,.93f,.95f); // R19: neutral, like the player chrome
            var muted = new Color(.66f,.67f,.70f,.96f);
            var cover = CreateOrLoadMaterial("Mat_DiscoveryCover.mat", "PhotonVR/PlayerChrome");
            cover.renderQueue=3154;
            cover.SetFloat("_IconId", -3);
            EditorUtility.SetDirty(cover);
            var controls = CreateGlassPanelMaterial("Mat_DiscoveryControl.mat", 2,.45f,Color.clear,0,false,3148);
            // R18: video tiles use the scene-picker tile glass with their own aspect (no stretched corners).
            var tileMat = CreateModalGlassMaterial("Mat_DiscoveryTile.mat", .393f/.3f, .10f, new Color(0.11f, 0.11f, 0.12f, 0.50f), .004f, 3148, false);
            Text Copy(Transform parent, string id, float x, float y, int width, int size, Color color, TextAnchor align=TextAnchor.MiddleLeft)
            {
                Text label = CreateWorldUiText(parent,id,new Vector3(x,y,-.024f),new Vector2(width,size*1.65f),"",size,align,FontStyle.Normal,color);
                label.supportRichText=false;
                label.horizontalOverflow=HorizontalWrapMode.Overflow;
                label.raycastTarget=false;
                return label;
            }
            void Picture(Transform parent,string id,float x,float y,float w,float h)
            {
                var pic=CreateCleanQuad(id,parent,new Vector3(x,y,-.017f),new Vector3(w,h,1),cover);
                Object.DestroyImmediate(pic.GetComponent<Collider>());
                pic.AddComponent<DiscoveryImage>();
            }
            SpatialGlassButton Button(string id,string text,float x,float y,float w,float h=.074f,int size=30)
            {
                var b=CreateGroupedTabButton(root.transform,"Btn_"+id,text,new Vector3(x,y,-.016f),new Vector2(w,h),
                    new Vector2(w,h),controls,new Color(.62f,.62f,.62f,.10f),new Color(.70f,.70f,.70f,.30f),new Color(.95f,.95f,.95f,.30f),size,FontStyle.Normal);
                var label=b.GetComponentInChildren<Text>();
                label.supportRichText=false;
                label.verticalOverflow=VerticalWrapMode.Truncate;
                return b;
            }
            // Symmetric inner grid [-0.816, +0.816] (span 1.632m).
            Button("BrowseHome","主页",-.750f,.492f,.132f);
            Button("BrowseLive","直播",-.606f,.492f,.132f);
            Button("BrowseSearch","搜索",-.462f,.492f,.132f);
            Button("BrowseMe","我的",-.318f,.492f,.132f);
            Copy(root.transform,"Heading",.10f,.492f,480,38,Color.white,TextAnchor.MiddleCenter).fontStyle=FontStyle.Bold;
            Button("BrowseAction","快捷控制",.576f,.492f,.248f);
            Button("QueueClose","×",.766f,.492f,.100f,.076f,40);
            Button("Query","输入关键词",-.284f,.390f,1.064f);
            Button("SearchSubmit","搜索",.354f,.390f,.180f);
            Button("SearchScope","全站视频",.638f,.390f,.356f);
            for(int i=0;i<7;i++) Button("Section"+i,"",(i-3)*.23533f,.390f,.220f,.072f,28);
            for(int i=0;i<6;i++) Button("Keyword"+i,"",(i-2.5f)*.2748f,.292f,.258f,.068f,26);
            Picture(root.transform,"ProfileImage",-.762f,.392f,.108f,.108f);
            Copy(root.transform,"Identity",-.386f,.414f,600,33,Color.white);
            Copy(root.transform,"Bio",-.386f,.368f,600,27,muted);
            Copy(root.transform,"Stats",.386f,.392f,860,28,ink,TextAnchor.MiddleRight);
            Copy(root.transform,"AuthorBio",0f,.288f,1632,28,muted);
            for(int i=0;i<8;i++)
            {
                var row=Child("Btn_QueueItem"+i,root.transform,0,0,-.018f);
                row.AddComponent<BoxCollider>().size=new Vector3(.390f,.3f,.025f);
                var visual=Child("VisualRoot",row.transform);
                var bg=CreateCleanQuad("Tile",visual.transform,Vector3.zero,new Vector3(.393f,.3f,1),tileMat);
                Object.DestroyImmediate(bg.GetComponent<Collider>());
                var b=row.AddComponent<SpatialGlassButton>();
                b.Configure(bg.GetComponent<MeshRenderer>(),null,"",new Color(.95f,.95f,.95f,.22f),1.3f,.078f,
                    new Color(.62f,.62f,.62f,.07f),new Color(.80f,.80f,.80f,.20f),3148,.003f,visual.transform);
                // Cover spans [-0.1845, +0.1845]; 385px canvas with 8mm inset aligns text edges identically to cover edges.
                Picture(visual.transform,"Cover",0,.051f,.369f,.18f);
                Copy(visual.transform,"Caption",0,-.074f,385,33,Color.white);
                Copy(visual.transform,"Detail",0,-.118f,385,28,muted);
                Copy(visual.transform,"Badge",.1225f,-.118f,140,26,ink,TextAnchor.MiddleRight);
            }
            Copy(root.transform,"Empty",0,-.07f,1540,34,muted,TextAnchor.MiddleCenter);
            Button("RetryBrowse","重试",0,-.196f,.29f);
            Button("QueuePrev","上一页",-.706f,-.492f,.220f);
            Button("QueueNext","下一页",.706f,-.492f,.220f);
            Button("BrowseBack","返回",-.494f,-.492f,.172f);
            Button("BrowseExtra","清空记录",.464f,-.492f,.232f,.074f,27);
            Copy(root.transform,"Page",0,-.492f,720,27,muted,TextAnchor.MiddleCenter);
        }
    }
}
