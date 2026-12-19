using System;
using System.Collections.Generic;
using System.Globalization;

namespace PhotonVR.Core
{
    public static class DiscoveryCatalog
    {
        public static void Remember(List<string> recent, string term)
        {
            if (string.IsNullOrWhiteSpace(term)) return;
            term = term.Trim();
            recent.RemoveAll(s => string.Equals(s, term, StringComparison.OrdinalIgnoreCase));
            recent.Insert(0, term);
            if (recent.Count > 12) recent.RemoveRange(12, recent.Count - 12);
        }

        public static string Short(string text, int limit)
        {
            if (string.IsNullOrEmpty(text)) return "";
            text = text.Replace('\r',' ').Replace('\n',' ').Trim();
            if (text.Length <= limit) return text;
            int[] starts = StringInfo.ParseCombiningCharacters(text);
            return starts.Length <= limit ? text : text.Substring(0, starts[limit-1]) + "…";
        }

        public static List<string> Suggest(string term, IEnumerable<string> recent, IEnumerable<string> hot, IEnumerable<MediaItem> items)
        {
            var result = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Action<string> add = s => {
                if (!string.IsNullOrWhiteSpace(s) && s.Length <= 64 && result.Count < 12 &&
                    s.IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0 && seen.Add(s)) result.Add(s);
            };
            foreach (string s in recent) add(s);
            foreach (string s in hot) add(s);
            if (term.Length > 0)
                foreach (var row in items) { add(row.Author); add(row.Title); if (result.Count == 12) break; }
            return result;
        }

        public static List<MediaItem> Filter(IEnumerable<MediaItem> items, string term, bool exactAuthor = false)
        {
            var result = new List<MediaItem>();
            foreach (var item in items)
            {
                if (exactAuthor ? string.Equals(item.Author,term,StringComparison.Ordinal) :
                    (item.Title ?? "").IndexOf(term,StringComparison.OrdinalIgnoreCase) >= 0 ||
                    (item.Author ?? "").IndexOf(term,StringComparison.OrdinalIgnoreCase) >= 0) result.Add(item);
            }
            return result;
        }

        // Four independent columns. Height budget accounts for the other card and both captions.
        public static float TopHeight(float topAspect, float lowerAspect)
        {
            float t = Math.Max(.5f,Math.Min(2f,topAspect));
            float b = Math.Max(.5f,Math.Min(2f,lowerAspect));
            return Math.Max(.215f, Math.Min(.335f, .55f * b / (t + b)));
        }
    }
}
