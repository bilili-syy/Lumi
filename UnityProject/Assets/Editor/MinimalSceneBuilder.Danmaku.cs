using PhotonVR.UI;
using UnityEngine;
using UnityEngine.UI;

namespace PhotonVR.Editor
{
    public static partial class MinimalSceneBuilder
    {
        private static DanmakuPanel BuildDanmakuPanel(Transform parent, Material button)
        {
            var root = Child("DanmakuPanel",parent);
            var panel = root.AddComponent<DanmakuPanel>();
            var bg = CreateCleanQuad("DanmakuPlate",root.transform,new Vector3(0,0,.008f),new Vector3(1.04f,.72f,1),
                CreateGlassPanelMaterial("Mat_DanmakuPlate.mat",1.04f/.72f,.095f,new Color(.042f,.048f,.06f,.82f),.002f,true));
            Object.DestroyImmediate(bg.GetComponent<Collider>());
            bg.AddComponent<BoxCollider>().size = new Vector3(1,1,.01f);
            bg.AddComponent<SpatialHudPlate>();
            Text Label(string name,string text,float x,float y,float width,int size,Color tint) =>
                CreateWorldUiText(root.transform,name,new Vector3(x,y,-.014f),new Vector2(width*1000,62),text,size,TextAnchor.MiddleLeft,FontStyle.Normal,tint);
            SpatialGlassButton Button(string key,string label,float x,float y,float width,int size=28)
            {
                var b = CreateGroupedTabButton(root.transform,"Btn_"+key,label,new Vector3(x,y,-.008f),
                    new Vector2(width,.076f),new Vector2(width+.006f,.089f),button,
                    new Color(1,1,1,.085f),new Color(1,1,1,.29f),new Color(.62f,.89f,.87f,.36f),size,FontStyle.Normal);
                b.ConfigureTabBehavior(true,false);
                return b;
            }
            Label("Heading","弹幕",-.38f,.275f,.15f,36,TextPrimary);
            var caption = Label("Status","",-.09f,.275f,.41f,26,new Color(.73f,.82f,.84f,1));
            var toggle = Button("DanmakuToggle","已开启",.269f,.275f,.19f);
            var dismiss = Button("DanmakuClose","×",.434f,.275f,.076f,36);
            var groups = new[]{"字号","速度","密度"};
            var choices = new[]{"小","标准","大","慢","标准","快","稀疏","标准","密集"};
            var keys = new[]{"Size","Speed","Density"};
            var tabs = new SpatialGlassButton[9];
            for (int i=0;i<3;i++)
            {
                float y = .152f - .101f * i;
                Label(keys[i],groups[i],-.38f,y,.15f,29,TextPrimary);
                for (int j=0;j<3;j++)
                    tabs[i*3+j] = Button("Danmaku"+keys[i]+j,choices[i*3+j],-.166f+j*.258f,y,.238f);
            }
            var entry = Button("DanmakuInput","写一条弹幕，仅本机可见",-.104f,-.169f,.728f,26);
            var text = entry.GetComponentInChildren<Text>();
            text.supportRichText = false;
            text.verticalOverflow = VerticalWrapMode.Truncate;
            text.resizeTextForBestFit = true;
            text.resizeTextMinSize = 36;
            text.resizeTextMaxSize = 52;
            var save = Button("DanmakuSave","本机发送",.376f,-.169f,.19f,28);
            Label("Note","按发送时的进度保存 · 最多 32 字",-.166f,-.276f,.576f,25,new Color(.77f,.81f,.85f,1));
            var clear = Button("DanmakuClear","清空本片",.323f,-.276f,.297f,26);
            panel.Configure(toggle,dismiss,tabs,entry,save,clear,caption);
            root.SetActive(false);
            return panel;
        }
    }
}
