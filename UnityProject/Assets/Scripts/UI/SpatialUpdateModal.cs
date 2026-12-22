using System;
using System.Text;
using PhotonVR.Core;
using UnityEngine;
using UnityEngine.UI;

namespace PhotonVR.UI
{
    public sealed class SpatialUpdateModal : MonoBehaviour
    {
        public const float Width = .88f, Height = .62f;
        [SerializeField] private GameObject root;
        [SerializeField] private Text title, versions, notes, status;
        [SerializeField] private RectTransform fill;
        [SerializeField] private SpatialGlassButton close, primary, secondary;
        public Transform ModalRootTransform => root.transform;
        public bool IsOpen => root != null && root.activeSelf;

        public void Configure(GameObject panel, Text heading, Text comparison, Text changes, Text message,
            RectTransform meter, SpatialGlassButton dismiss, SpatialGlassButton main, SpatialGlassButton alternate)
        {
            root = panel; title = heading; versions = comparison; notes = changes; status = message;
            fill = meter; close = dismiss; primary = main; secondary = alternate;
        }

        public void Bind(Action dismiss, Action main, Action alternate)
        {
            close.Clicked += dismiss;
            primary.Clicked += main;
            secondary.Clicked += alternate;
        }

        public void Show(Camera eye, AppUpdateSnapshot snapshot)
        {
            ModalPlacement.PlaceInFrontOfEye(eye, root, ModalPlacement.Facing.Login, 1.35f, Width, Height, 2f, out _, out _);
            root.SetActive(true);
            Render(snapshot);
        }

        public void Hide() => root.SetActive(false);

        // Limit lines even for long unbroken strings. Ui.Text disables rich text.
        private static string Plain(string value, int columns, int rows)
        {
            if (string.IsNullOrEmpty(value)) return "";
            var output = new StringBuilder();
            int column = 0, row = 1;
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                if (c == '\r' && i + 1 < value.Length && value[i+1] == '\n') continue;
                bool newline = c == '\n' || c == '\r' || c == '\u2028' || c == '\u2029';
                if (column == columns || newline)
                {
                    if (++row > rows) { output.Append('…'); break; }
                    output.Append('\n'); column = 0;
                    if (newline) continue;
                }
                output.Append(char.IsControl(c) ? ' ' : c);
                if (char.IsSurrogatePair(value, i)) output.Append(value[++i]);
                column++;
            }
            return output.ToString();
        }

        internal static string VersionLabel(string value) => Plain(value, 10, 1);

        public void Render(AppUpdateSnapshot s)
        {
            if (!IsOpen) return;
            bool available = s.LatestVersionCode > 0 && s.State != AppUpdateState.UpToDate;
            title.SetCrispText(s.IsForced ? "需要更新" : available ? "发现新版本" : "应用更新");
            string comparison = "当前 v" + VersionLabel(s.LocalVersionName);
            if (available) comparison += " → 最新 v" + VersionLabel(s.LatestVersionName) + UiStrings.Sep + (s.PackageSizeBytes / 1048576d).ToString("F1") + " MB";
            versions.SetCrispText(comparison);
            notes.SetCrispText(available ? Plain(s.Notes, 28, 5) : "");
            close.gameObject.SetActive(s.CanClose);
            string action = "重新检查", alternate = "稍后", message = "";
            float fraction = s.TotalBytes > 0 ? (float)((double)s.DownloadedBytes / s.TotalBytes) : 0;
            fill.parent.gameObject.SetActive(s.HasActiveDownload);
            fill.anchorMax = new Vector2(Mathf.Clamp01(fraction), 1);
            switch (s.State)
            {
                case AppUpdateState.Checking: message = "正在检查更新…"; action = "检查中"; break;
                case AppUpdateState.UpToDate: message = "已是最新版本"; break;
                case AppUpdateState.ForcedUpdate:
                case AppUpdateState.UpdateAvailable:
                    message = s.IsForced ? "当前版本需要更新后才能继续使用" : "更新将保留本机数据";
                    action = "立即更新"; alternate = "忽略此版本"; break;
                case AppUpdateState.Downloading:
                    message = $"正在下载  {fraction:P0}  ·  {s.SpeedBytesPerSec / 1048576d:F1} MB/s";
                    action = "取消下载"; break;
                case AppUpdateState.NeedPermission:
                    message = string.IsNullOrEmpty(s.ErrorMessage) ? "请允许此应用安装未知应用，授权后返回" : s.ErrorMessage;
                    action = "前往授权"; alternate = "已授权，继续安装"; break;
                case AppUpdateState.ReadyToInstall: message = "安装包已校验，可继续安装"; action = "立即安装"; break;
                case AppUpdateState.Installing: message = "请在系统窗口确认安装"; action = "等待确认"; break;
                case AppUpdateState.Error:
                    message = s.ErrorMessage;
                    if (available) action = s.HasPackage ? "立即安装" : "重试下载";
                    break;
            }
            status.color = s.State == AppUpdateState.Error ? UiColor.Danger : UiColor.TextPrimary;
            status.SetCrispText(message);
            primary.SetLabel(action);
            primary.Interactable = s.State != AppUpdateState.Checking && s.State != AppUpdateState.Installing;
            secondary.SetLabel(s.IsForced ? "退出应用" : alternate);
        }
    }
}
