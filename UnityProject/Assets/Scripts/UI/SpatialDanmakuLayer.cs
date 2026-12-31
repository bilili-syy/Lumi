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
        private const int MaxWidthCacheEntries = 256;
        private static readonly Vector2 ParkedPosition = new Vector2(-100000f, 100000f);

        private sealed class Bullet
        {
            public Text Label;
            public Outline Outline;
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
        private readonly Dictionary<string, float> _widthCache = new Dictionary<string, float>(128, StringComparer.Ordinal);
        private int _widthCacheFontSize = -1;
        private bool _widthCacheUseSdf;
        private bool _lastAppliedUseSdf = true;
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
            set
            {
                if (_enabled != value)
                {
                    _enabled = value;
                    _realtimeQueue.Clear();
                    ResetPositions();
                    if (_viewport != null) _viewport.gameObject.SetActive(_enabled);
                }
            }
        }

        private void Awake()
        {
            _lastAppliedUseSdf = SpatialCrispText.UseSdf;
            EnsureCanvas();
        }

        private void LateUpdate()
        {
            SyncActiveFontModeIfNeeded();
        }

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
            go.SetActive(_enabled);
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
            _widthCache.Clear();
            _widthCacheFontSize = _fontSize;
            _widthCacheUseSdf = _lastAppliedUseSdf;
            _last = -1;
            SyncActiveFontModeIfNeeded();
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
            SyncActiveFontModeIfNeeded();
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
            SyncActiveFontModeIfNeeded();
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

        public void SyncActiveFontModeIfNeeded()
        {
            bool currentUseSdf = SpatialCrispText.UseSdf;
            if (_lastAppliedUseSdf == currentUseSdf) return;
            _lastAppliedUseSdf = currentUseSdf;
            _widthCache.Clear();
            _widthCacheFontSize = _fontSize;
            _widthCacheUseSdf = currentUseSdf;

            if (_active.Count == 0) return;

            for (int i = 0; i < _tails.Length; i++) _tails[i] = float.NegativeInfinity;
            for (int i = 0; i < _active.Count; i++)
            {
                var b = _active[i];
                if (b.Label.fontSize != _fontSize) b.Label.fontSize = _fontSize;
                b.Crisp?.Sync(force: false);
                EnsureLegacyOutline(b, forceDistance: true);
                float measured = MeasureAndCacheWidth(b, b.Label.text ?? string.Empty);
                b.Width = measured + 12 * Oversample;
                b.Rect.sizeDelta = new Vector2(b.Width, _fontSize * 1.4f);
                if ((uint)b.Lane < (uint)_tails.Length)
                {
                    _tails[b.Lane] = Mathf.Max(_tails[b.Lane], b.Rect.anchoredPosition.x + b.Width);
                }
            }
        }

        private void AdvanceActive(double nowSeconds)
        {
            SyncActiveFontModeIfNeeded();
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
            SyncActiveFontModeIfNeeded();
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
            if (_widthCacheFontSize != _fontSize || _widthCacheUseSdf != _lastAppliedUseSdf)
            {
                _widthCache.Clear();
                _widthCacheFontSize = _fontSize;
                _widthCacheUseSdf = _lastAppliedUseSdf;
            }

            bool hasCachedWidth = _widthCache.TryGetValue(text, out float cachedMeasured);
            if (hasCachedWidth && x + cachedMeasured + 12 * Oversample < -.5f * Width) return true;

            var b = _pool.Count > 0 ? _pool.Pop() : Create();
            b.Start = startSeconds;
            b.Lane = lane;
            b.Personal = isPersonal;
            bool fontSizeChanged = b.Label.fontSize != _fontSize;
            if (fontSizeChanged)
            {
                b.Label.fontSize = _fontSize;
            }
            b.Label.text = text;
            b.Label.color = b.Personal ? UiColor.Success : UiColor.TextPrimary;
            b.Crisp?.Sync(force: false);
            EnsureLegacyOutline(b, fontSizeChanged);
            float measured = hasCachedWidth ? cachedMeasured : MeasureAndCacheWidth(b, text);
            b.Width = measured + 12 * Oversample;
            if (x + b.Width < -.5f * Width)
            {
                ParkBullet(b);
                _pool.Push(b);
                return true;
            }
            b.Rect.sizeDelta = new Vector2(b.Width, _fontSize * 1.4f);
            Place(b, x);
            _active.Add(b);
            return true;
        }

        private float MeasureAndCacheWidth(Bullet b, string text)
        {
            if (_widthCache.TryGetValue(text, out float cached)) return cached;
            float measured = b.Crisp != null ? b.Crisp.GetPreferredWidth() : b.Label.preferredWidth;
            if (_widthCache.Count >= MaxWidthCacheEntries) _widthCache.Clear();
            _widthCache[text] = measured;
            return measured;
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
            var rect = go.GetComponent<RectTransform>();
            rect.SetParent(_viewport, false);
            rect.pivot = new Vector2(0,.5f);
            rect.anchoredPosition = ParkedPosition;
            var label = go.AddComponent<Text>();
            label.font = SpatialFontUtility.GetChineseFont();
            label.alignment = TextAnchor.MiddleLeft;
            label.horizontalOverflow = HorizontalWrapMode.Overflow;
            label.verticalOverflow = VerticalWrapMode.Overflow;
            label.raycastTarget = false;
            label.supportRichText = false;
            var crisp = go.AddComponent<SpatialCrispText>();
            crisp.ConfigureDiagnostic(legacyOnly: false, outline: true, lockScale: true);
            var bullet = new Bullet { Label = label, Crisp = crisp, Rect = rect };
            EnsureLegacyOutline(bullet, forceDistance: true);
            return bullet;
        }

        private void EnsureLegacyOutline(Bullet b, bool forceDistance = false)
        {
            bool usingSdf = b.Crisp != null && b.Crisp.IsUsingSdf;
            if (usingSdf)
            {
                if (b.Outline != null && b.Outline.enabled) b.Outline.enabled = false;
                return;
            }
            bool created = false;
            if (b.Outline == null)
            {
                b.Outline = b.Label.GetComponent<Outline>() ?? b.Label.gameObject.AddComponent<Outline>();
                b.Outline.effectColor = UiColor.Outline;
                b.Outline.useGraphicAlpha = true;
                created = true;
            }
            if (!b.Outline.enabled) b.Outline.enabled = true;
            if (created || forceDistance)
            {
                float stroke = Mathf.Max(2.5f, _fontSize * .045f);
                b.Outline.effectDistance = new Vector2(stroke, -stroke);
            }
        }

        private static void ParkBullet(Bullet b)
        {
            b.Rect.anchoredPosition = ParkedPosition;
            if (!string.IsNullOrEmpty(b.Label.text))
            {
                b.Label.text = string.Empty;
                b.Crisp?.Sync(force: false);
            }
        }

        private void Recycle(int index)
        {
            var b = _active[index];
            ParkBullet(b);
            _pool.Push(b);
            _active.RemoveAt(index);
        }
    }
}
