using Ui = PhotonVR.Editor.SpatialUiFactory;
using PhotonVR.UI;
using UnityEngine;
using UnityEngine.UI;

namespace PhotonVR.Editor
{
    public static partial class MinimalSceneBuilder
    {
        private static SpatialUpdateModal BuildUpdateModal(GameObject systems, int layer, Material textMaterial, Material controls)
        {
            var root = new GameObject("UpdateModalRoot");
            var parent = root.transform;
            const float width = SpatialUpdateModal.Width, height = SpatialUpdateModal.Height;
            var panel = Ui.Panel("Mat_UpdateModal.mat", width / height, UiPanelStyle.Modal, UiRadius.Panel, .010f, true, UiLayer.Modal);
            var bg = CreateCleanQuad("UpdateBackdrop", parent, Vector3.zero, new Vector3(width, height, 1), panel);
            Object.DestroyImmediate(bg.GetComponent<Collider>());
            bg.AddComponent<BoxCollider>().size = new Vector3(1, 1, .008f);
            var title = Ui.Text(parent, "UpdateTitle", new Vector3(-.05f,.246f,-.012f), new Vector2(694,62),
                "应用更新", UiType.Title, TextAnchor.MiddleLeft, FontStyle.Bold, UiColor.TextPrimary);
            var close = Ui.CloseButton(parent, "Btn_UpdateClose", new Vector3(.369f,.245f,-.012f), controls, modal: true);
            var versions = Ui.Text(parent, "UpdateVersions", new Vector3(0,.18f,-.012f), new Vector2(794,48),
                "", UiType.Body, TextAnchor.MiddleLeft, color: UiColor.TextPrimary);
            var notes = Ui.Text(parent, "UpdateNotes", new Vector3(0,.047f,-.012f), new Vector2(794,188),
                "", UiType.Caption, TextAnchor.UpperLeft, color: UiColor.TextSecondary);
            var status = Ui.Text(parent, "UpdateStatus", new Vector3(0,-.094f,-.012f), new Vector2(794,54),
                "", UiType.Body, TextAnchor.MiddleLeft, color: UiColor.TextPrimary);
            var meter = Ui.ProgressBar(parent, "UpdateProgress", new Vector3(0,-.146f,-.012f), new Vector2(.778f,.010f), textMaterial);
            var primary = Ui.Button(parent, "Btn_UpdatePrimary", "立即更新", new Vector3(.199f,-.226f,-.014f),
                new Vector2(.38f,.084f), controls, UiButtonStyle.Primary, UiType.Body, modal: true);
            var secondary = Ui.Button(parent, "Btn_UpdateSecondary", "稍后", new Vector3(-.199f,-.226f,-.014f),
                new Vector2(.38f,.084f), controls, UiButtonStyle.Secondary, UiType.Body, modal: true);
            ApplyModalTextMaterial(root, textMaterial);
            SetLayerRecursive(root, layer);
            root.SetActive(false);
            var modal = systems.AddComponent<SpatialUpdateModal>();
            modal.Configure(root, title, versions, notes, status, meter, close, primary, secondary);
            return modal;
        }
    }
}
