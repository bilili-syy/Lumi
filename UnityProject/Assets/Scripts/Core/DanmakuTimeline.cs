using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;

namespace PhotonVR.Core
{
    // A timeline belongs to one committed playback, including retries of the same ID.
    public sealed class DanmakuTimeline : IDisposable
    {
        public const int SegmentSeconds = 32;
        public const int MaxPersonal = 80;
        private const int MaxEntries = 512;
        private readonly IDanmakuCapability _source;
        private readonly string _id;
        private readonly double _duration;
        private readonly Dictionary<int, List<DanmakuItem>> _cache = new Dictionary<int, List<DanmakuItem>>();
        private readonly List<DanmakuItem> _personal = new List<DanmakuItem>();
        private readonly List<DanmakuItem> _visible = new List<DanmakuItem>();
        private readonly HashSet<string> _ids = new HashSet<string>(StringComparer.Ordinal);
        private int _segment = -1, _loading = -1, _failed = -1;
        private double _deadline, _retryAfter;
        private bool _disposed;
        private Task<List<DanmakuItem>> _task;
        private CancellationTokenSource _cancel;
        public IReadOnlyList<DanmakuItem> Items { get { return _visible; } }
        public IReadOnlyList<DanmakuItem> Personal { get { return _personal; } }
        public int Version { get; private set; }
        public bool Loading { get { return _loading >= 0 && _loading == _segment; } }
        public bool Failed { get { return _failed >= 0 && _failed == _segment; } }
        public bool Online { get { return _source != null; } }

        public DanmakuTimeline(IDanmakuCapability source, string mediaId, double duration)
        {
            _source = source;
            _id = mediaId;
            _duration = duration;
        }

        public static string Clean(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return "";
            text = text.Replace('\n', ' ').Replace('\r', ' ').Replace('\t', ' ').Trim();
            if (text.Length <= 32) return text;
            var starts = StringInfo.ParseCombiningCharacters(text);
            return starts.Length <= 32 ? text : text.Substring(0, starts[32]);
        }

        public bool AddPersonal(string text, double at)
        {
            text = Clean(text);
            if (_disposed || text.Length == 0 || !(at >= 0) || double.IsInfinity(at)) return false;
            if (_personal.Count >= MaxPersonal) _personal.RemoveAt(0);
            _personal.Add(new DanmakuItem { TimeSeconds = at, Text = text, IsPersonal = true });
            if (_segment >= 0) Rebuild();
            return true;
        }

        public void RemovePersonal()
        {
            _personal.Clear();
            Rebuild();
        }

        // Called on the player thread. Never await a transport completion in the playback path.
        public void Tick(double position, double now)
        {
            if (_disposed || !(position >= 0) || double.IsInfinity(position)) return;
            int segment = (int)(position / SegmentSeconds);
            if (segment != _segment)
            {
                _segment = segment;
                if (_loading >= 0 && _loading != segment) CancelPending();
                if (_cache.Count > 0)
                    foreach (int key in new List<int>(_cache.Keys))
                        if (key < segment - 1 || key > segment + 1) _cache.Remove(key);
                Rebuild();
            }
            if (_source == null) return;
            if (_task != null)
            {
                if (_task.IsCompleted) Complete(now);
                else if (now >= _deadline) Fail(now);
                else return;
            }
            int wanted = segment;
            if (_cache.ContainsKey(segment))
            {
                wanted++;
                double boundary = wanted * SegmentSeconds;
                if (position < boundary - 5 || (_duration > 0 && boundary >= _duration) || _cache.ContainsKey(wanted)) return;
            }
            if (_failed == wanted && now < _retryAfter) return;
            _loading = wanted;
            _cancel = new CancellationTokenSource();
            _deadline = now + 12;
            double start = wanted * SegmentSeconds;
            double end = start + SegmentSeconds;
            if (_duration > start) end = Math.Min(_duration, end);
            try
            {
                _task = _source.LoadDanmakuAsync(_id, start, end, _cancel.Token);
                if (_task.IsCompleted) Complete(now);
            }
            catch (Exception) { Fail(now); }
        }

        private void Complete(double now)
        {
            if (_task.Status != TaskStatus.RanToCompletion || _task.Result == null)
            {
                if (_task.IsFaulted) _task.Exception.Handle(error => true);
                Fail(now);
                return;
            }
            var entries = new List<DanmakuItem>();
            double start = _loading * SegmentSeconds;
            _ids.Clear();
            foreach (var row in _task.Result)
            {
                if (row == null || !(row.TimeSeconds >= start && row.TimeSeconds < start + SegmentSeconds)) continue;
                string text = Clean(row.Text);
                if (text.Length == 0) continue;
                string key = string.IsNullOrEmpty(row.Id) ? row.TimeSeconds.ToString("R", CultureInfo.InvariantCulture) + ":" + text : row.Id;
                if (!_ids.Add(key)) continue;
                entries.Add(new DanmakuItem { Id = row.Id, TimeSeconds = row.TimeSeconds, Text = text });
                if (entries.Count == MaxEntries) break;
            }
            _cache[_loading] = entries;
            bool current = _segment == _loading;
            _failed = -1;
            CancelPending();
            if (current) Rebuild();
        }

        private void Fail(double now)
        {
            _failed = _loading;
            _retryAfter = now + 15;
            CancelPending();
        }

        private void Rebuild()
        {
            _visible.Clear();
            _visible.AddRange(_personal);
            List<DanmakuItem> items;
            for (int i = _segment - 1; i <= _segment; i++)
                if (_cache.TryGetValue(i, out items)) _visible.AddRange(items);
            _visible.Sort((a,b) => {
                int time = a.TimeSeconds.CompareTo(b.TimeSeconds);
                return time != 0 ? time : b.IsPersonal.CompareTo(a.IsPersonal);
            });
            Version++;
        }

        private void CancelPending()
        {
            if (_cancel == null) return;
            if (_task != null && !_task.IsCompleted) _cancel.Cancel();
            _cancel.Dispose();
            _cancel = null;
            _task = null;
            _loading = -1;
        }

        public void Dispose()
        {
            _disposed = true;
            CancelPending();
        }
    }
}
