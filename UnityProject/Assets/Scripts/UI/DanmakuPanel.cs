using System;
using PhotonVR.Core;
using UnityEngine;
using UnityEngine.UI;

namespace PhotonVR.UI
{
    public sealed class DanmakuPanel : MonoBehaviour
    {
        [SerializeField] private SpatialGlassButton toggle, close, input, save, clear;
        [SerializeField] private SpatialGlassButton[] options;
        [SerializeField] private Text status;
        private TouchScreenKeyboard _keyboard;
        private int _keyboardDismissedFrame = -1;
        private string _draft = "";
        private Func<string,bool> _submit;
        private float _clearUntil;
        private int _count = -1;
        public bool Editing { get; private set; }

        public void Configure(SpatialGlassButton enabledButton, SpatialGlassButton dismiss, SpatialGlassButton[] styles,
            SpatialGlassButton field, SpatialGlassButton confirm, SpatialGlassButton remove, Text caption)
        {
            toggle = enabledButton; close = dismiss; options = styles;
            input = field; save = confirm; clear = remove; status = caption;
        }

        public void Bind(Action dismiss, Action changeEnabled, Action<int,int> changeStyle, Func<string,bool> submit, Action remove)
        {
            foreach (var label in GetComponentsInChildren<Text>(true)) SpatialFontUtility.ApplyChineseFont(label);
            _submit = submit;
            close.Clicked += dismiss;
            toggle.Clicked += () => { EndEdit(); changeEnabled(); };
            for (int i = 0; i < options.Length; i++)
            {
                int index = i;
                options[i].Clicked += () => changeStyle(index / 3, index % 3);
            }
            input.Clicked += BeginEdit;
            save.Clicked += () => Submit();
            clear.Clicked += () => {
                if (_clearUntil > Time.unscaledTime) { _clearUntil = 0; remove(); }
                else { _clearUntil = Time.unscaledTime + 3f; clear.SetLabel("确认清空"); }
            };
        }

        public void Refresh(bool show, int[] styles, string state, bool canWrite, int count)
        {
            if (status.text != state) status.text = state;
            toggle.IsActive = show;
            toggle.SetLabel(show ? "已开启" : "已关闭");
            for (int i = 0; i < options.Length; i++) options[i].IsActive = styles[i/3] == i%3;
            input.Interactable = canWrite;
            save.Interactable = canWrite && !string.IsNullOrWhiteSpace(_draft);
            clear.Interactable = count > 0;
            if (_count != count || (_clearUntil > 0 && Time.unscaledTime > _clearUntil))
            {
                _count = count;
                _clearUntil = 0;
                clear.SetLabel($"清空本片 · {count}");
            }
        }

        public void SetDraft(string text)
        {
            if (text == null) text = "";
            _draft = text.Replace('\n',' ').Replace('\r',' ');
            if (_draft.Length > 32) _draft = DanmakuTimeline.Clean(_draft);
            input.SetLabel(_draft.Length == 0 ? (Editing ? "正在输入…" : "写一条弹幕，仅本机可见") : _draft);
            save.Interactable = input.Interactable && !string.IsNullOrWhiteSpace(_draft);
        }

        private void BeginEdit()
        {
            if (Editing) return;
            Editing = true;
            if (TouchScreenKeyboard.isSupported)
                _keyboard = TouchScreenKeyboard.Open(_draft, TouchScreenKeyboardType.Default, false, false, false, false, "本机弹幕", 32);
            SetDraft(_draft);
        }

        public bool HandleBack()
        {
            // The OS keyboard can dismiss itself earlier in this same frame.
            if (!Editing) return _keyboardDismissedFrame == Time.frameCount;
            if (_keyboard != null && _keyboard.status == TouchScreenKeyboard.Status.Visible)
                SetDraft(_keyboard.text ?? _draft);
            EndEdit();
            return true;
        }

        private void EndEdit()
        {
            if (_keyboard != null) _keyboard.active = false;
            _keyboard = null;
            Editing = false;
            SetDraft(_draft);
        }

        private void OnDisable()
        {
            _count = -1;
            _clearUntil = 0;
            _draft = "";
            EndEdit();
        }

        private void Submit()
        {
            EndEdit();
            if (_submit != null && _submit(_draft)) _draft = "";
        }

        private void Update()
        {
            if (!Editing) return;
            if (_keyboard != null)
            {
                var state = _keyboard.status;
                if ((state == TouchScreenKeyboard.Status.Visible || state == TouchScreenKeyboard.Status.Done) && _draft != _keyboard.text)
                    SetDraft(_keyboard.text ?? _draft);
                if (state != TouchScreenKeyboard.Status.Visible)
                {
                    _keyboardDismissedFrame = Time.frameCount;
                    EndEdit();
                }
                return;
            }
            foreach (char c in Input.inputString)
            {
                if (c == '\r' || c == '\n') { Submit(); break; }
                if (c == '\b' && _draft.Length > 0)
                {
                    int n = _draft.Length;
                    SetDraft(_draft.Substring(0,n - (n > 1 && char.IsSurrogatePair(_draft,n-2) ? 2 : 1)));
                }
                else if (!char.IsControl(c)) SetDraft(_draft + c);
            }
        }
    }
}
