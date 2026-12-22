using System;
using System.Collections.Generic;
using PhotonVR.Core;
using UnityEngine;

namespace PhotonVR.UI
{
    public sealed partial class MinimalPlayerController
    {
        [Serializable] private sealed class Notes { public List<DanmakuItem> entries = new List<DanmakuItem>(); }
        public const string DanmakuPrefs = "photonvr.danmaku.";
        [SerializeField] private DanmakuPanel danmakuPanel;
        [SerializeField] private SpatialGlassButton danmakuSettings;
        private DanmakuTimeline _timeline;
        private string _notesKey;
        private int _timelineVersion = -1;
        private bool _danmakuWanted;
        private readonly int[] _styles = {1,1,1};
        private static readonly string[] StyleKeys = {"size", "speed", "density"};
        public string NotesKey => _notesKey;

        public void WireDanmaku(DanmakuPanel panel, SpatialGlassButton settings)
        {
            danmakuPanel = panel;
            danmakuSettings = settings;
        }

        private void BindDanmaku()
        {
            if (danmakuLayer == null || danmakuPanel == null) return;
            _danmakuWanted = PlayerPrefs.GetInt(DanmakuPrefs + "enabled", 1) != 0;
            for (int i = 0; i < 3; i++) _styles[i] = Mathf.Clamp(PlayerPrefs.GetInt(DanmakuPrefs + StyleKeys[i], 1), 0, 2);
            danmakuLayer.SetStyle(_styles[0], _styles[1], _styles[2]);
            danmakuLayer.DanmakuEnabled = _danmakuWanted;
            danmakuSettings.Clicked += OpenDanmaku;
            danmakuPanel.Bind(CloseTools, ToggleDanmaku, SetDanmakuOption, SubmitNote, ClearNotes);
        }

        private void OpenDanmaku()
        {
            if (_manualImmersiveActive) { ShowToast("退出沉浸后可使用弹幕"); return; }
            ClearToast();
            ShowTools(danmakuPanel.gameObject);
            UpdateDanmakuPanel();
        }

        private void ToggleDanmaku()
        {
            if (danmakuLayer == null) return;
            if (_manualImmersiveActive) { ShowToast("沉浸观看时隐藏弹幕"); return; }
            _danmakuWanted = !_danmakuWanted;
            PlayerPrefs.SetInt(DanmakuPrefs + "enabled", _danmakuWanted ? 1 : 0);
            danmakuLayer.DanmakuEnabled = _danmakuWanted;
            ApplyFoveatedRenderingForHud(hudVisibility == null || !hudVisibility.IsHidden);
            if (_danmakuWanted) StartTimeline(); else ResetTimeline();
            if (!danmakuPanel.isActiveAndEnabled) ShowToast(_danmakuWanted ? "弹幕已开启" : "弹幕已关闭");
            RefreshHudState();
            UpdateDanmakuPanel();
        }

        private void SetDanmakuOption(int group, int index)
        {
            _styles[group] = index;
            PlayerPrefs.SetInt(DanmakuPrefs + StyleKeys[group], index);
            danmakuLayer.SetStyle(_styles[0], _styles[1], _styles[2]);
            UpdateDanmakuPanel();
        }

        private void ResetTimeline()
        {
            _timeline?.Dispose();
            _timeline = null;
            _timelineVersion = -1;
            _notesKey = null;
            if (danmakuLayer != null) danmakuLayer.ClearAll();
        }

        private void StartTimeline()
        {
            ResetTimeline();
            var item = _session?.CommittedItem;
            if (item == null || _session.PendingItem != item || !danmakuLayer.DanmakuEnabled) return;
            var source = _session.ActiveSource;
            if (source == null || string.IsNullOrEmpty(item.Id)) return;
            // The same video can appear in both the recommendation and following feeds.
            string library = source == _douyinSource ? "douyin" : source.SourceId;
            _notesKey = DanmakuPrefs + "notes." + Hash128.Compute(library + "\n" + item.Id);
            double duration = videoBackend.DurationSeconds > 0 ? videoBackend.DurationSeconds : item.DurationSeconds;
            _timeline = new DanmakuTimeline(source as IDanmakuCapability, item.Id, duration);
            if (!PlayerPrefs.HasKey(_notesKey)) return;
            try
            {
                var notes = JsonUtility.FromJson<Notes>(PlayerPrefs.GetString(_notesKey));
                if (notes?.entries != null)
                    foreach (var note in notes.entries)
                        if (note != null) _timeline.AddPersonal(note.Text, note.TimeSeconds);
            }
            catch (ArgumentException) { Debug.LogWarning("[Danmaku] Invalid local notes"); }
        }

        private bool SubmitNote(string text)
        {
            if (_timeline == null || _session.PendingItem != _session.CommittedItem || !_timeline.AddPersonal(text, videoBackend.CurrentTimeSeconds)) return false;
            var notes = new Notes { entries = new List<DanmakuItem>(_timeline.Personal) };
            PlayerPrefs.SetString(_notesKey, JsonUtility.ToJson(notes));
            PlayerPrefs.Save();
            CloseTools();
            return true;
        }

        private void ClearNotes()
        {
            if (_timeline == null) return;
            _timeline.RemovePersonal();
            PlayerPrefs.DeleteKey(_notesKey);
            PlayerPrefs.Save();
            UpdateDanmakuPanel();
        }

        private void TickDanmaku()
        {
            if (_timeline != null && !screenController.IsTransitionActive)
            {
                double position = videoBackend.CurrentTimeSeconds;
                _timeline.Tick(position, Time.realtimeSinceStartupAsDouble);
                if (_timelineVersion != _timeline.Version)
                {
                    _timelineVersion = _timeline.Version;
                    danmakuLayer.LoadItems(_timeline.Items);
                }
                danmakuLayer.Tick(position);
            }
            if (danmakuPanel != null && danmakuPanel.isActiveAndEnabled) UpdateDanmakuPanel();
        }

        private void UpdateDanmakuPanel()
        {
            if (danmakuPanel == null || !danmakuPanel.isActiveAndEnabled) return;
            string status = !_danmakuWanted ? "已关闭" : _timeline == null ? "等待视频" : !_timeline.Online ? "本机模式" :
                _timeline.Failed ? "弹幕加载失败，请稍后重试" : _timeline.Loading ? UiStrings.Loading :
                _timeline.Items.Count == _timeline.Personal.Count ? "当前时段暂无弹幕" : "同步播放中";
            danmakuPanel.Refresh(_danmakuWanted, _styles, status, _timeline != null, _timeline?.Personal.Count ?? 0);
        }
    }
}
