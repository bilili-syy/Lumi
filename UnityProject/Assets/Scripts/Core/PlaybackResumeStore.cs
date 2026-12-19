using System;
using System.Collections.Generic;

namespace PhotonVR.Core
{
    /// <summary>
    /// Bounded LRU playback resume memory for local/long videos (M2).
    /// Pure C# (no UnityEngine dependency) so it is directly unit-tested.
    /// </summary>
    public sealed class PlaybackResumeStore
    {
        private sealed class Entry
        {
            public string MediaId;
            public double PositionSeconds;
            public double DurationSeconds;
            public long LastUpdatedTicks;
        }

        private readonly int _maxEntries;
        private readonly Dictionary<string, Entry> _entries = new Dictionary<string, Entry>();
        private long _tickCounter;

        public int Count { get { return _entries.Count; } }

        public PlaybackResumeStore(int maxEntries = 200)
        {
            _maxEntries = maxEntries > 0 ? maxEntries : 200;
        }

        /// <summary>
        /// Saves playback position if video is long enough (>= 20s) and position is meaningfully mid-clip.
        /// Clears saved position when playback reaches the end (>= 95%).
        /// </summary>
        public void RecordProgress(string mediaId, double positionSeconds, double durationSeconds)
        {
            if (string.IsNullOrEmpty(mediaId) || durationSeconds < 20.0)
            {
                return;
            }

            if (positionSeconds < 3.0 || positionSeconds >= durationSeconds * 0.95)
            {
                _entries.Remove(mediaId);
                return;
            }

            if (!_entries.ContainsKey(mediaId) && _entries.Count >= _maxEntries)
            {
                EvictOldest();
            }

            _entries[mediaId] = new Entry
            {
                MediaId = mediaId,
                PositionSeconds = positionSeconds,
                DurationSeconds = durationSeconds,
                LastUpdatedTicks = ++_tickCounter
            };
        }

        public double GetResumePosition(string mediaId)
        {
            Entry e;
            if (!string.IsNullOrEmpty(mediaId) && _entries.TryGetValue(mediaId, out e))
            {
                e.LastUpdatedTicks = ++_tickCounter;
                return e.PositionSeconds;
            }
            return 0.0;
        }

        public void Clear(string mediaId)
        {
            if (!string.IsNullOrEmpty(mediaId))
            {
                _entries.Remove(mediaId);
            }
        }

        public void ClearAll()
        {
            _entries.Clear();
        }

        /// <summary>
        /// Round 3 Detail #4: Compact persistent format storing ONLY app media IDs + numeric seconds (ZERO URLs/tokens).
        /// </summary>
        public string SerializeCompact()
        {
            var sb = new System.Text.StringBuilder();
            foreach (var kv in _entries)
            {
                Entry e = kv.Value;
                if (e == null || string.IsNullOrEmpty(e.MediaId)) continue;
                // Strictly refuse serializing any raw URLs
                if (e.MediaId.IndexOf("://", StringComparison.Ordinal) >= 0) continue;
                string safeId = e.MediaId.Replace("|", "").Replace("\n", "").Replace("\r", "");
                sb.Append(safeId).Append('|')
                  .Append(e.PositionSeconds.ToString("F2", System.Globalization.CultureInfo.InvariantCulture)).Append('|')
                  .Append(e.DurationSeconds.ToString("F2", System.Globalization.CultureInfo.InvariantCulture)).Append('\n');
            }
            return sb.ToString();
        }

        public void LoadCompact(string serialized)
        {
            _entries.Clear();
            if (string.IsNullOrEmpty(serialized)) return;
            string[] lines = serialized.Split(new[] { '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < lines.Length; i++)
            {
                string[] parts = lines[i].Split('|');
                if (parts.Length != 3) continue;
                string id = parts[0].Trim();
                if (string.IsNullOrEmpty(id) || id.IndexOf("://", StringComparison.Ordinal) >= 0) continue;
                double pos, dur;
                if (double.TryParse(parts[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out pos) &&
                    double.TryParse(parts[2], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out dur))
                {
                    RecordProgress(id, pos, dur);
                }
            }
        }

        private void EvictOldest()
        {
            string oldestKey = null;
            long oldestTick = long.MaxValue;
            foreach (var kv in _entries)
            {
                if (kv.Value.LastUpdatedTicks < oldestTick)
                {
                    oldestTick = kv.Value.LastUpdatedTicks;
                    oldestKey = kv.Key;
                }
            }
            if (oldestKey != null)
            {
                _entries.Remove(oldestKey);
            }
        }
    }
}
