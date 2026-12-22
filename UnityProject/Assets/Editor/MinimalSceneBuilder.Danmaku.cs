using Ui = PhotonVR.Editor.SpatialUiFactory;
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
                Ui.Panel("Mat_DanmakuPlate.mat", 1.04f/.72f, UiPanelStyle.Panel, UiRadius.Panel, .002f, true, UiLayer.Hud));
            Object.DestroyImmediate(bg.GetComponent<Collider>());
            bg.AddComponent<BoxCollider>().size = new Vector3(1,1,.01f);
            bg.AddComponent<SpatialHudPlate>();
            var form = new Ui.Form(root.transform, button, hitPadding: new Vector2(.006f, .013f));
            form.Label("Heading", "弹幕", -.38f, .275f, .15f, UiType.Title, UiColor.TextPrimary, height: .062f);
            var caption = form.Label("Status", "", -.09f, .275f, .41f, UiType.Body, UiColor.TextSecondary, height: .062f);
            var toggle = form.Button("DanmakuToggle", "已开启", .269f, .275f, .19f);
            var dismiss = form.CloseButton("DanmakuClose", .434f, .275f);
            var groups = new[]{"字号","速度","密度"};
            var choices = new[]{"小","标准","大","慢","标准","快","稀疏","标准","密集"};
            var keys = new[]{"Size","Speed","Density"};
            var tabs = new SpatialGlassButton[9];
            for (int i=0;i<3;i++)
            {
                float y = .152f - .101f * i;
                form.Label(keys[i], groups[i], -.38f, y, .15f, UiType.Body, UiColor.TextPrimary, height: .062f);
                for (int j=0;j<3;j++)
                    tabs[i*3+j] = form.Button("Danmaku"+keys[i]+j, choices[i*3+j], -.166f+j*.258f, y, .238f);
            }
            var entry = form.Button("DanmakuInput", "写一条弹幕，仅本机可见", -.104f, -.169f, .728f, fontSize: UiType.Caption);
            var text = entry.GetComponentInChildren<Text>();
            text.verticalOverflow = VerticalWrapMode.Truncate;
            var save = form.Button("DanmakuSave", "本机发送", .376f, -.169f, .19f, fontSize: UiType.Body);
            form.Label("Note", "按发送时的进度保存 · 最多 32 字", -.166f, -.276f, .576f, UiType.Caption, UiColor.TextSecondary, height: .062f);
            var clear = form.Button("DanmakuClear", "清空本片", .323f, -.276f, .297f, fontSize: UiType.Body);
            panel.Configure(toggle,dismiss,tabs,entry,save,clear,caption);
            root.SetActive(false);
            return panel;
        }
    }
}
