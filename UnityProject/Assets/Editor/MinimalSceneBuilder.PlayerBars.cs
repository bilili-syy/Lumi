using PhotonVR.UI;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;

namespace PhotonVR.Editor
{
    public static partial class MinimalSceneBuilder
    {
        private sealed class Bars
        {
            public GameObject Header, Rail;
            public SpatialGlassButton Like, Comments, Play, Brightness, BrightnessReset, More, Home, Search, Danmaku, Profile, Creator;
            public Text Author, Likes, Replies, Title, BrightnessLabel;
            public SpatialSeekBar LightSlider, AmbientSlider, DimmingSlider;
            public Text AmbientLabel, DimmingLabel;
        }

        private static GameObject Child(string name, Transform parent, float x=0, float y=0, float z=0)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = new Vector3(x,y,z);
            return go;
        }

        private static Material PlayerArt(string name, float alpha, int queue, bool backdrop=false)
        {
            string path = "Assets/Textures/Player/" + name + ".png";
            var importer = AssetImporter.GetAtPath(path) as TextureImporter;
            if (importer == null) throw new System.IO.FileNotFoundException(path);
            if (importer.npotScale != TextureImporterNPOTScale.None || importer.wrapMode != TextureWrapMode.Clamp ||
                importer.textureCompression != TextureImporterCompression.Uncompressed || !importer.alphaIsTransparency ||
                !importer.mipmapEnabled || importer.filterMode != FilterMode.Trilinear || importer.anisoLevel != 8)
            {
                importer.npotScale = TextureImporterNPOTScale.None;
                importer.wrapMode = TextureWrapMode.Clamp;
                importer.textureCompression = TextureImporterCompression.Uncompressed;
                importer.alphaIsTransparency = true;
                importer.mipmapEnabled = true;
                importer.filterMode = FilterMode.Trilinear;
                importer.anisoLevel = 8;
                importer.SaveAndReimport();
            }
            var mat = CreateOrLoadMaterial("Mat_Player" + name + ".mat", "PhotonVR/PlayerChrome");
            mat.SetTexture("_MainTex", AssetDatabase.LoadAssetAtPath<Texture2D>(path));
            mat.SetFloat("_Backdrop", backdrop ? 1 : 0);
            mat.SetColor("_Color", new Color(1,1,1,alpha));
            mat.renderQueue = queue;
            EditorUtility.SetDirty(mat);
            return mat;
        }

        private static Bars BuildPlayerBars(Transform screen, Material highlight, Material tooltip)
        {
            // Photon 3.1.20 level0. Values in the source canvas coordinate system, before UIParent scale.
            const float unit = .0016f;
            var bars = new Bars { Header=Child("TopBar",screen), Rail=Child("LeftBar",screen) };
            var glyphs = PlayerArt("Glyphs",1,3130);
            void Plate(Transform parent,string name,float w,float h)
            {
                var plate=CreateCleanQuad(name+"Plate",parent,new Vector3(0,0,.009f),
                    new Vector3(w*unit,h*unit,1),PlayerArt(name,76f/255,3100,true));
                Object.DestroyImmediate(plate.GetComponent<Collider>());
                plate.AddComponent<BoxCollider>().size=new Vector3(1,1,.012f);
                plate.AddComponent<SpatialHudPlate>();
            }
            Plate(bars.Header.transform,"Top",1120,68);
            Plate(bars.Rail.transform,"Rail",68,240); // R18: danmaku is back on the rail
            SpatialGlassButton Glyph(string name,int id,string tip,float pos,bool rail=false,float icon=33)
            {
                float diameter=(rail?44:42)*unit;
                var point=rail ? new Vector3(0,pos*unit,0) : new Vector3((560-pos)*unit,0,0);
                var normal=rail ? new Color(.545f,.541f,.541f,.2f) : new Color(.62f,.62f,.62f,.102f);
                var b=CreateGroupedIconButton(rail?bars.Rail.transform:bars.Header.transform,"Btn_"+name,id,tip,point,
                    Vector2.one*diameter,Vector2.one*diameter,icon*unit,highlight,glyphs,rail?tooltip:null,
                    new Vector3(-.137f,0,-.006f),normal,new Color(.55f,.55f,.55f,rail?1f:.55f),
                    new Color(.59f,.59f,.59f,.36f),Color.white,Color.white,true,.49f);
                b.ConfigurePlayerStyle(rail);
                return b;
            }
            bars.Home=Glyph("Home",9,"频道",84,true,22);
            bars.Search=Glyph("Search",10,"查找视频",28,true,22);
            bars.Danmaku=Glyph("Danmaku",2,"弹幕",-28,true,22);
            bars.Profile=Glyph("Profile",11,"个人",-84,true,22);
            bars.Like=Glyph("Like",0,"点赞",395);
            bars.Comments=Glyph("Comments",1,"评论",277);
            // R15: Removed TopBar helmet button (moved to More -> 沉浸观看) to give Play, Brightness & More clean spacing.
            bars.Play=Glyph("PlayPause",6,"播放",146f);
            bars.Brightness=Glyph("Brightness",13,"亮度",88f);
            bars.More=Glyph("More",8,"更多",30.8f,false,29);
            // R15: Independent brightness popover below right side of TopBar so Sun stays stationary and never mis-triggers!
            var strip = Child("LightSlider", bars.Header.transform, (560 - 208) * unit, -.256f, -.016f);
            const float popW = .58f, popH = .376f;
            var back = CreateCleanQuad("Plate", strip.transform, Vector3.zero, new Vector3(popW, popH, 1f),
                CreateGlassPanelMaterial("Mat_LightPanel.mat", popW / popH, .09f, new Color(.045f, .054f, .072f, .86f), .006f, true, 3110));
            Object.DestroyImmediate(back.GetComponent<Collider>());
            back.AddComponent<BoxCollider>().size = new Vector3(1, 1, .016f);
            back.AddComponent<SpatialHudPlate>();
            bars.BrightnessLabel = CreateWorldUiText(strip.transform, "BrightnessValue", new Vector3(-.088f, .154f, -.012f),
                new Vector2(340f, 44f), "视频亮度 100%", 25, TextAnchor.MiddleLeft, FontStyle.Normal, TextPrimary);
            bars.BrightnessLabel.supportRichText = false;
            var resetMat = CreateGlassPanelMaterial("Mat_LightResetBtn.mat", .156f / .042f, .44f, Color.clear, 0f, false, 3120);
            bars.BrightnessReset = CreateGroupedTabButton(strip.transform, "Btn_BrightnessReset", "恢复默认",
                new Vector3(.186f, .154f, -.010f), new Vector2(.156f, .042f), new Vector2(.164f, .052f),
                resetMat, new Color(1, 1, 1, .11f), new Color(1, 1, 1, .28f), new Color(1, 1, 1, .22f), 22, FontStyle.Normal);
            bars.BrightnessReset.ConfigureTabBehavior(true, false);
            const float trackW = .512f, trackH = .010f;
            var trackMat = CreateGlassPanelMaterial("Mat_LightTrack.mat", trackW / trackH, .49f, new Color(1, 1, 1, .20f), 0, false, 3120);
            var tickMat = CreateGlassPanelMaterial("Mat_LightTick.mat", .0035f / .020f, .49f, new Color(1, 1, 1, .52f), 0, false, 3121);
            var fillMat = CreateGlassPanelMaterial("Mat_LightFill.mat", trackW / trackH, .49f, new Color(.78f, .92f, 1f, .86f), 0, false, 3122);
            var knobMat = CreateGlassPanelMaterial("Mat_LightKnob.mat", 1, .49f, new Color(1, 1, 1, .98f), 0, false, 3124);
            SpatialSeekBar CreateTrack(string key, float y, float defaultFraction)
            {
                var track = CreateCleanQuad(key + "Track", strip.transform, new Vector3(0, y, -.012f), new Vector3(trackW, trackH, 1f), trackMat);
                Object.DestroyImmediate(track.GetComponent<Collider>());
                track.AddComponent<BoxCollider>().size = new Vector3(1.06f, 5.8f, .018f);
                var tick = CreateCleanQuad(key == "Brightness" ? "Tick100" : "DefaultTick", track.transform,
                    new Vector3(defaultFraction - .5f, 0, -.001f), new Vector3(.0035f / trackW, .020f / trackH, 1f), tickMat);
                Object.DestroyImmediate(tick.GetComponent<Collider>());
                var fill = CreateCleanQuad("Fill", track.transform, new Vector3(0, 0, -.002f), Vector3.one, fillMat);
                Object.DestroyImmediate(fill.GetComponent<Collider>());
                var knob = CreateCleanQuad("Knob", track.transform, new Vector3(0, 0, -.004f), Vector3.one, knobMat);
                Object.DestroyImmediate(knob.GetComponent<Collider>());
                var seek = track.AddComponent<SpatialSeekBar>();
                seek.Configure(fill.transform, null, null, knob.transform);
                return seek;
            }
            bars.LightSlider = CreateTrack("Brightness", .094f, .85f / 1.35f);
            SpatialSeekBar LightRow(string key, string label, float y, float defaultFraction, out Text valueLabel)
            {
                valueLabel = CreateWorldUiText(strip.transform, key + "Value", new Vector3(-.088f, y, -.012f),
                    new Vector2(340f, 44f), label, 25, TextAnchor.MiddleLeft, FontStyle.Normal, TextPrimary);
                valueLabel.supportRichText = false;
                return CreateTrack(key, y - .06f, defaultFraction);
            }
            bars.AmbientSlider = LightRow("Ambient", "环境光亮度 100%", .034f, 1f / 1.5f, out bars.AmbientLabel);
            bars.DimmingSlider = LightRow("Dimming", "透视环境暗度 25%", -.086f, .25f / .85f, out bars.DimmingLabel);
            strip.SetActive(false);
            Text Label(string name,float x,float width,int size,TextAnchor align)
            {
                var t=CreateWorldUiText(bars.Header.transform,name,new Vector3(x*unit,0,-.012f),new Vector2(width*1.6f+16,61),"",size,align);
                t.supportRichText=false;
                t.horizontalOverflow=HorizontalWrapMode.Overflow;
                t.verticalOverflow=VerticalWrapMode.Overflow;
                return t;
            }
            bars.Likes=Label("LikeCount",225,68,31,TextAnchor.MiddleCenter);
            bars.Replies=Label("CommentCount",340,66,31,TextAnchor.MiddleCenter);
            // With the back button hidden the view has a second pair of serialized creator/title offsets.
            const float creatorX=174.3f-560;
            var creator=Child("Creator",bars.Header.transform,creatorX*unit);
            creator.AddComponent<BoxCollider>().size=new Vector3(200.8f*unit,48*unit,.02f);
            var plate=CreateCleanQuad("AuthorPlate",creator.transform,Vector3.zero,new Vector3(200.8f*unit,48*unit,1),PlayerArt("Creator",64f/255,3103));
            Object.DestroyImmediate(plate.GetComponent<Collider>());
            bars.Creator=creator.AddComponent<SpatialGlassButton>();
            var avatar=CreateCleanQuad("AvatarFallback",creator.transform,new Vector3(-76*unit,0,-.009f),new Vector3(.045f,.045f,1),glyphs);
            Object.DestroyImmediate(avatar.GetComponent<Collider>());
            var fallback = CreateOrLoadMaterial("Mat_AuthorAvatar.mat", "PhotonVR/PlayerChrome");
            fallback.SetTexture("_MainTex",glyphs.GetTexture("_MainTex"));
            fallback.SetFloat("_IconId",11);
            fallback.renderQueue=3130;
            EditorUtility.SetDirty(fallback);
            avatar.GetComponent<MeshRenderer>().sharedMaterial=fallback;
            avatar.AddComponent<PlayerAvatar>();
            // The creator name and the title each have their own clipping window.
            void Marquee(Text text)
            {
                var rect = text.rectTransform;
                rect.parent.gameObject.AddComponent<RectMask2D>();
                rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0, .5f);
                rect.sizeDelta = new Vector2(816f, 118f);
                rect.anchoredPosition = new Vector2(16f,0);
                rect.gameObject.AddComponent<PlayerTitle>();
            }
            bars.Author=Label("CreatorName",creatorX+22.4875f*.8f,175*.8f,30,TextAnchor.MiddleCenter);
            Marquee(bars.Author);
            bars.Title=Label("TitleMask",404.3f-560,255,34,TextAnchor.MiddleLeft);
            Marquee(bars.Title);
            bars.Title.transform.parent.localPosition += Vector3.right*.012f;
            var titleHit = Child("Btn_ReadTitle",bars.Header.transform,bars.Title.transform.parent.localPosition.x,0,-.006f);
            titleHit.AddComponent<BoxCollider>().size = new Vector3(255*unit,40*unit,.016f);
            var readTitle = titleHit.AddComponent<SpatialGlassButton>();
            var detail = Child("FullTitle",titleHit.transform,.055f,-.19f,-.045f);
            var detailBg = CreateCleanQuad("FullTitlePlate",detail.transform,Vector3.zero,new Vector3(.86f,.213f,1),
                CreateGlassPanelMaterial("Mat_FullTitle.mat",.86f/.213f,.18f,new Color(.04f,.045f,.052f,.85f),.002f,true,3126));
            Object.DestroyImmediate(detailBg.GetComponent<Collider>());
            var full = CreateWorldUiText(detail.transform,"Caption",new Vector3(0,0,-.008f),new Vector2(810,185),"",33,TextAnchor.MiddleLeft);
            full.supportRichText = false;
            full.verticalOverflow = VerticalWrapMode.Truncate;
            full.resizeTextForBestFit = true;
            full.resizeTextMinSize = 48;
            full.resizeTextMaxSize = 66;
            readTitle.ConfigureIcon(null,-1,Color.white,Color.white,false,detail);
            bars.Title.GetComponent<PlayerTitle>().Configure(full);
            return bars;
        }

        private static PlayerQueuePanel BuildQueuePanel(Transform parent,Material surface)
        {
            var root=Child("QueuePanel",parent,0,0,-.015f);
            // R18: same frosted modal glass as the scene picker, a touch denser so the video never reads through.
            var panelMat=CreateModalGlassMaterial("Mat_QueuePanelModal.mat",1.72f/1.14f,.052f,new Color(.085f,.085f,.092f,.80f),.006f,3141,true); // R19: neutral frosted glass like the player chrome
            var plate=CreateCleanQuad("QueuePlate",root.transform,new Vector3(0,0,.008f),new Vector3(1.72f,1.14f,1),panelMat);
            Object.DestroyImmediate(plate.GetComponent<Collider>());
            plate.AddComponent<BoxCollider>().size=new Vector3(1,1,.018f);
            plate.AddComponent<SpatialHudPlate>();
            BuildDiscoveryControls(root, surface);
            var panel=root.AddComponent<PlayerQueuePanel>();
            panel.Configure(LoadLocalCovers());
            root.SetActive(false);
            return panel;
        }
    }
}
