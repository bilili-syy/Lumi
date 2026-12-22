using System;
using System.Collections.Generic;
using System.Text;

namespace PhotonVR.Core
{
    public sealed class FormatOverrideStore
    {
        private sealed class Entry
        {
            public string Id;
            public VideoProjectionMode Projection;
            public VideoStereoLayout Stereo;
            public bool SwapEyes;
        }

        // Oldest first, including across restarts. Only app IDs and format settings are persisted.
        private readonly List<Entry> _entries = new List<Entry>();
        private readonly int _limit;
        public int Count { get { return _entries.Count; } }

        public FormatOverrideStore(int maxEntries = 300)
        {
            _limit = maxEntries > 0 ? Math.Min(300, maxEntries) : 300;
        }

        public void Set(string id, VideoProjectionMode projection, VideoStereoLayout stereo, bool swapEyes)
        {
            if (string.IsNullOrWhiteSpace(id) || id.Contains("://") ||
                (uint)projection > (uint)VideoProjectionMode.Equirect360 || (uint)stereo > (uint)VideoStereoLayout.TopBottom) return;
            Remove(id);
            if (_entries.Count == _limit) _entries.RemoveAt(0);
            _entries.Add(new Entry { Id = id, Projection = projection, Stereo = stereo, SwapEyes = swapEyes });
        }

        public bool TryGet(string id, out VideoProjectionInfo format)
        {
            format = new VideoProjectionInfo();
            int index = _entries.FindLastIndex(e => e.Id == id);
            if (index < 0) return false;
            Entry entry = _entries[index];
            _entries.RemoveAt(index);
            _entries.Add(entry);
            format.Projection = entry.Projection;
            format.Stereo = entry.Stereo;
            format.SwapEyes = entry.SwapEyes;
            return true;
        }

        public bool Remove(string id) { return _entries.RemoveAll(e => e.Id == id) > 0; }

        public string ToJson()
        {
            var json = new StringBuilder("[");
            foreach (var entry in _entries)
            {
                if (json.Length > 1) json.Append(',');
                json.Append("{\"Id\":").Append(StrictJson.Quote(entry.Id))
                    .Append(",\"Projection\":").Append((int)entry.Projection)
                    .Append(",\"Stereo\":").Append((int)entry.Stereo)
                    .Append(",\"SwapEyes\":").Append(entry.SwapEyes ? "true}" : "false}");
            }
            return json.Append(']').ToString();
        }

        public void LoadJson(string json)
        {
            _entries.Clear();
            if (string.IsNullOrEmpty(json)) return;
            try
            {
                foreach (Dictionary<string, object> row in (List<object>)StrictJson.Parse(json))
                {
                    string id = (string)row["Id"];
                    long projection = StrictJson.Integer(row, "Projection", -1);
                    long stereo = StrictJson.Integer(row, "Stereo", -1);
                    if (string.IsNullOrWhiteSpace(id) || projection < 0 || projection > (int)VideoProjectionMode.Equirect360 ||
                        stereo < 0 || stereo > (int)VideoStereoLayout.TopBottom) throw new FormatException();
                    Set(id, (VideoProjectionMode)projection, (VideoStereoLayout)stereo, (bool)row["SwapEyes"]);
                }
            }
            catch (Exception) { _entries.Clear(); }
        }
    }
}
