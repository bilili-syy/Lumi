using System;
using System.Collections.Generic;

namespace PhotonVR.Core
{
    public sealed class UiPanelEntry
    {
        public readonly string Id;
        public readonly string ExclusiveGroup;
        public readonly bool PausesPlayback;
        public readonly bool DismissOnOutsideClick;
        private readonly Func<bool> _handleBack;
        private readonly Action _close;

        public UiPanelEntry(string id, string exclusiveGroup, bool pausesPlayback, bool dismissOnOutsideClick,
            Action close, Func<bool> handleBack = null)
        {
            if (string.IsNullOrEmpty(id)) throw new ArgumentException("A panel needs an id", "id");
            if (close == null) throw new ArgumentNullException("close");
            Id = id;
            ExclusiveGroup = exclusiveGroup;
            PausesPlayback = pausesPlayback;
            DismissOnOutsideClick = dismissOnOutsideClick;
            _close = close;
            _handleBack = handleBack;
        }

        public bool HandleBack() { return _handleBack != null && _handleBack(); }
        public void Close() { _close(); }
    }

    public sealed class UiStack
    {
        private readonly List<UiPanelEntry> _panels = new List<UiPanelEntry>();
        public event Action Changed;
        public int Count { get { return _panels.Count; } }
        public UiPanelEntry Top { get { return Count == 0 ? null : _panels[Count - 1]; } }
        public bool AnyPausesPlayback
        {
            get
            {
                foreach (var panel in _panels) if (panel.PausesPlayback) return true;
                return false;
            }
        }

        private void NotifyChanged()
        {
            if (Changed != null) Changed();
        }

        public bool Contains(string id) { return _panels.Exists(p => p.Id == id); }

        public void Push(UiPanelEntry panel)
        {
            if (panel == null) throw new ArgumentNullException("panel");
            if (Top == panel) return;
            // Detach before Close. A panel's own close callback may call Remove synchronously.
            int same = _panels.FindIndex(p => p.Id == panel.Id);
            if (same >= 0)
            {
                if (_panels[same] == panel) _panels.RemoveAt(same);
                else CloseAt(same);
            }
            if (!string.IsNullOrEmpty(panel.ExclusiveGroup))
            {
                int old = _panels.FindIndex(p => p.ExclusiveGroup == panel.ExclusiveGroup);
                if (old >= 0) CloseAt(old);
            }
            _panels.Add(panel);
            NotifyChanged();
        }

        private void CloseAt(int index)
        {
            var panel = _panels[index];
            _panels.RemoveAt(index);
            panel.Close();
        }

        // A direct close (e.g. the panel's own ×) has already done its cleanup.
        public bool Remove(string id)
        {
            int index = _panels.FindIndex(p => p.Id == id);
            if (index < 0) return false;
            _panels.RemoveAt(index);
            NotifyChanged();
            return true;
        }

        public bool Back()
        {
            var panel = Top;
            if (panel == null) return false;
            if (!panel.HandleBack() && Top == panel)
            {
                CloseAt(Count - 1);
                NotifyChanged();
            }
            return true;
        }

        public void Clear()
        {
            if (Count == 0) return;
            while (Count > 0) CloseAt(Count - 1);
            NotifyChanged();
        }
    }

    public sealed class CloseConfirmation
    {
        private double _deadline;
        public bool IsPending(double now) { return _deadline > now; }
        public void Reset() { _deadline = 0; }

        public bool Request(bool hasUnfinishedInput, double now)
        {
            if (!hasUnfinishedInput || IsPending(now))
            {
                Reset();
                return true;
            }
            _deadline = now + 3.0;
            return false;
        }
    }
}
