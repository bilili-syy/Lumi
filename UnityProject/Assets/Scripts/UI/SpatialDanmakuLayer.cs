using System;
using System.Collections.Generic;
using PhotonVR.Core;
using UnityEngine;
using UnityEngine.UI;

namespace PhotonVR.UI
{
    // Coordinates are derived from the video clock in VOD mode, or wall clock in live mode.
    // A VOD seek only reconstructs the short interval in which a bullet could still be on screen.
    public sealed class SpatialDanmakuLayer : MonoBehaviour
    {
        private const float Oversample = UiType.Oversample;
        private const int MaxRealtimeQueue = 64;

        private sealed class Bullet
        {
            public Text Label;
            public SpatialCrispText Crisp;
            public RectTransform Rect;
            public double Start;
            public float Width;
            public int Lane;
            public bool Personal;
        }

        private struct RealtimeBullet
        {
            public string Text;
            public bool Personal;
        }

        private RectTransform _viewport;
        private readonly List<Bullet> _active = new List<Bullet>(20);
        private readonly Stack<Bullet> _pool = new Stack<Bullet>(20);
        private readonly Queue<RealtimeBullet> _realtimeQueue = new Queue<RealtimeBullet>(MaxRealtimeQueue);
        private readonly float[] _tails = new float[7];
        private IReadOnlyList<DanmakuItem> _items;
        private int _next, _baseSize = UiType.Title, _fontSize = UiType.WorldSize(UiType.Title), _lanes = 5;
        private float _speed = 1f;
        private double _last = -1;
        private double _lastWall = -1;
        private bool _enabled = true;
        private bool _liveMode;
        private float Width => _viewport.sizeDelta.x;
        private float Height => _viewport.sizeDelta.y;
        // Limit the character rate on wide windows. A line should not race past on a landscape clip.
        private float Velocity => Mathf.Clamp(Width / 4.6f, _fontSize * 4.5f, _fontSize * 8f) * _speed;
        private int LaneCount => Mathf.Clamp(Mathf.FloorToInt(.42f * Height / (_fontSize * 1.4f)), 1, _lanes);
        public int ActiveBulletCount => _active.Count;
        public int ScheduledCount => _items?.Count ?? 0;
        public bool IsLiveMode => _liveMode;
        public bool DanmakuEnabled
        {
            get => _enabled;
            set { if (_enabled != value) { _enabled = value; _realtimeQueue.Clear(); ResetPositions(); } }
        }

        private void Awake() => EnsureCanvas();

        private void EnsureCanvas()
        {
            if (_viewport != null) return;
            var go = new GameObject("DanmakuCanvas", typeof(RectTransform));
            _viewport = go.GetComponent<RectTransform>();
            _viewport.SetParent(transform, false);
            _viewport.localScale = Vector3.one * (.001f / Oversample);
            _viewport.sizeDelta = new Vector2(820 * Oversample, 1400 * Oversample);
            var canvas = go.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.WorldSpace;
            canvas.sortingOrder = 15;
            go.AddComponent<RectMask2D>().softness = new Vector2Int(36, 16);
        }

        public void ConfigureViewport(float width, float height, float curvatureDegrees)
        {
            EnsureCanvas();
            float arc = Mathf.Clamp(curvatureDegrees, 0, 90) * Mathf.Deg2Rad;
            float radius = arc > .002f ? width / arc : 0;
            float edge = radius * (1f - Mathf.Cos(arc * .5f));
            float chord = radius > 0 ? 2f * radius * Mathf.Sin(arc * .5f) : width;
            _viewport.localPosition = new Vector3(0, 0, -edge - .018f);
            var size = new Vector2(chord * 940 * Oversample, height * 920 * Oversample);
            if (Vector2.Distance(_viewport.sizeDelta, size) < 1f) return;
            _viewport.sizeDelta = size;
            UpdateTypography();
        }

        public void SetStyle(int size, int speed, int density)
        {
            _baseSize = size <= 0 ? UiType.Subtitle : size == 1 ? UiType.Title : UiType.Display;
            _speed = .75f + Mathf.Clamp(speed, 0, 2) * .25f;
            _lanes = 3 + 2 * Mathf.Clamp(density, 0, 2);
            UpdateTypography();
        }

        private void UpdateTypography()
        {
            float scale = _viewport == null ? 1f : Mathf.Clamp(Height / (1242f * Oversample), .85f, 1.25f);
            _fontSize = Mathf.RoundToInt(_baseSize * Oversample * scale);
            _last = -1;
        }

        public void LoadItems(IReadOnlyList<DanmakuItem> sorted)
        {
            if (_liveMode && sorted != null) return;
            _items = sorted;
            _realtimeQueue.Clear();
            ResetPositions();
        }

        public void ClearAll() => LoadItems(null);

        public void SetLiveMode(bool live)
        {
            if (_liveMode == live) return;
            _liveMode = live;
            _realtimeQueue.Clear();
            ResetPositions();
        }

        public void PushRealtime(string text, bool isPersonal = false)
        {
            if (!_enabled || !_liveMode) return;
            string clean = DanmakuTimeline.Clean(text);
            if (string.IsNullOrEmpty(clean)) return;
            while (_realtimeQueue.Count >= MaxRealtimeQueue) _realtimeQueue.Dequeue();
            _realtimeQueue.Enqueue(new RealtimeBullet { Text = clean, Personal = isPersonal });
        }

        private void ResetPositions()
        {
            for (int i = _active.Count - 1; i >= 0; --i) Recycle(i);
            _last = -1;
            _lastWall = -1;
            _next = 0;
        }

        public void Tick(double seconds)
        {
            if (_liveMode || !_enabled || _items == null || !(seconds >= 0) || double.IsInfinity(seconds) || seconds == _last) return;
            EnsureCanvas();
            if (_last < 0 || seconds < _last - .08 || seconds > _last + .6)
            {
                ResetPositions();
                double earliest = seconds - (Width + MaxLineWidth) / Velocity;
                int hi = _items.Count;
                while (_next < hi)
                {
                    int mid = (_next + hi) / 2;
                    if (_items[mid].TimeSeconds < earliest) _next = mid + 1;
                    else hi = mid;
                }
            }
            else if (seconds < _last) return;
            _last = seconds;
            AdvanceActive(seconds);
            while (_next < _items.Count && _items[_next].TimeSeconds <= seconds)
            {
                var item = _items[_next++];
                TrySpawnBullet(item.TimeSeconds, seconds, item.Text, item.IsPersonal);
            }
        }

        public void TickRealtime(double wallSeconds)
        {
            if (!_liveMode || !_enabled || !(wallSeconds >= 0) || double.IsInfinity(wallSeconds) || double.IsNaN(wallSeconds)) return;
            EnsureCanvas();
            if (_lastWall >= 0 && (wallSeconds < _lastWall - 0.1 || wallSeconds > _lastWall + 5.0))
            {
                ResetPositions();
            }
            _lastWall = wallSeconds;
            AdvanceActive(wallSeconds);
            while (_realtimeQueue.Count > 0)
            {
                var next = _realtimeQueue.Peek();
                if (!TrySpawnBullet(wallSeconds, wallSeconds, next.Text, next.Personal))
                {
                    break;
                }
                _realtimeQueue.Dequeue();
            }
        }

        private void AdvanceActive(double nowSeconds)
        {
            for (int i = 0; i < _tails.Length; i++) _tails[i] = float.NegativeInfinity;
            for (int i = _active.Count - 1; i >= 0; --i)
            {
                var b = _active[i];
                float x = Position(b.Start, nowSeconds);
                if (x + b.Width < -.5f * Width) { Recycle(i); continue; }
                Place(b, x);
            }
        }

        private bool TrySpawnBullet(double startSeconds, double nowSeconds, string text, bool isPersonal)
        {
            float x = Position(startSeconds, nowSeconds);
            if (x + MaxLineWidth < -.5f * Width) return true;
            int lane = 0;
            while (lane < LaneCount && _tails[lane] + 48 * Oversample > x) lane++;
            if (lane == LaneCount || _active.Count >= 20)
            {
                if (!isPersonal) return false;
                // Prioritize an explicit local submission over a saturated public lane.
                lane = LaneCount - 1;
                for (int i = _active.Count - 1; i >= 0; --i)
                    if (_active[i].Lane == lane || _active.Count >= 20) Recycle(i);
                _tails[lane] = float.NegativeInfinity;
            }
            var b = _pool.Count > 0 ? _pool.Pop() : Create();
            b.Start = startSeconds;
            b.Lane = lane;
            b.Personal = isPersonal;
            if (b.Label.fontSize != _fontSize)
            {
                b.Label.fontSize = _fontSize;
                float stroke = Mathf.Max(2.5f, _fontSize * .045f);
                b.Label.GetComponent<Outline>().effectDistance = new Vector2(stroke, -stroke);
            }
            b.Label.text = text;
            b.Label.color = b.Personal ? UiColor.Success : UiColor.TextPrimary;
            b.Crisp?.Sync(force: false);
            float measured = b.Crisp != null ? b.Crisp.GetPreferredWidth() : b.Label.preferredWidth;
            b.Width = measured + 12 * Oversample;
            if (x + b.Width < -.5f * Width) { _pool.Push(b); return true; }
            b.Rect.sizeDelta = new Vector2(b.Width, _fontSize * 1.4f);
            Place(b, x);
            b.Label.gameObject.SetActive(true);
            _active.Add(b);
            return true;
        }

        // The timeline admits at most 32 text elements per entry.
        private float MaxLineWidth => Mathf.Max(1800 * Oversample, 36 * _fontSize);
        private float Position(double start, double now) => Width * .5f - (float)(now - start) * Velocity;

        private void Place(Bullet b, float x)
        {
            float y = Height * .46f - _fontSize * (.8f + 1.4f * b.Lane);
            b.Rect.anchoredPosition = new Vector2(x,y);
            _tails[b.Lane] = Mathf.Max(_tails[b.Lane], x + b.Width);
        }

        private Bullet Create()
        {
            var go = new GameObject("DanmakuBullet", typeof(RectTransform));
            go.SetActive(false);
            var rect = go.GetComponent<RectTransform>();
            rect.SetParent(_viewport, false);
            rect.pivot = new Vector2(0,.5f);
            var label = go.AddComponent<Text>();
            label.font = SpatialFontUtility.GetChineseFont();
            label.alignment = TextAnchor.MiddleLeft;
            label.horizontalOverflow = HorizontalWrapMode.Overflow;
            label.verticalOverflow = VerticalWrapMode.Overflow;
            label.raycastTarget = false;
            label.supportRichText = false;
            var outline = go.AddComponent<Outline>();
            outline.effectColor = UiColor.Outline;
            outline.useGraphicAlpha = true;
            var crisp = go.AddComponent<SpatialCrispText>();
            crisp.ConfigureDiagnostic(legacyOnly: false, outline: true, lockScale: true);
            return new Bullet { Label = label, Crisp = crisp, Rect = rect };
        }

        private void Recycle(int index)
        {
            var b = _active[index];
            b.Label.gameObject.SetActive(false);
            _pool.Push(b);
            _active.RemoveAt(index);
        }
    }
}
