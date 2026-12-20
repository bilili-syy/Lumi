using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace PhotonVR.Core
{
    /// <summary>
    /// Unified media source contract (Section 5.2).
    /// Supports pagination, stable ID deduplication, cancellable loading, and explicit capability reporting.
    /// </summary>
    public interface IMediaSource
    {
        string SourceId { get; }
        string DisplayName { get; }
        bool IsDemoSource { get; }
        MediaSourceCapabilities Capabilities { get; }

        Task<MediaPageResult> LoadPageAsync(string cursor, int count, CancellationToken cancellationToken);
        void ResetPagination();
    }

    public sealed class CommentEntry
    {
        public string CommentId = "";
        public string Author = "";
        public string Text = "";
        public long LikeCount = 0;
    }

    [Serializable]
    public sealed class DanmakuItem
    {
        public string Id = "";
        public double TimeSeconds = 0.0;
        public bool IsPersonal;
        public string Text = "";
    }

    /// <summary>Optional capability for channels that permit comments.</summary>
    public sealed class CommentPageResult
    {
        public bool Ok = true;
        public List<CommentEntry> Items = new List<CommentEntry>();
        public long Total = -1;
        public string NextCursor = "";
        public bool HasMore;
        public string ErrorMessage = "";
    }

    public interface ICommentCapability
    {
        Task<List<CommentEntry>> LoadCommentsAsync(string mediaId, string cursor, int count, CancellationToken ct);
    }

    /// <summary>Optional paged comment capability surfacing total counts, cursor pagination, and explicit error states.</summary>
    public interface IPagedCommentCapability : ICommentCapability
    {
        Task<CommentPageResult> LoadCommentsPageAsync(string mediaId, string cursor, int count, CancellationToken ct);
    }

    /// <summary>Optional capability for channels that permit timed danmaku.</summary>
    public interface IDanmakuCapability
    {
        Task<List<DanmakuItem>> LoadDanmakuAsync(string mediaId, double startSec, double endSec, CancellationToken ct);
    }

    /// <summary>Optional capability for explicit user-triggered interactions (never automated).</summary>
    public interface IInteractionCapability
    {
        Task<bool> SetLikedAsync(string mediaId, bool liked, CancellationToken ct);
    }

    [Serializable]
    public sealed class LiveChatMessage
    {
        public string RoomId = "";
        public string Author = "";
        public string Text = "";
        public long TimestampMs = 0;
    }

    /// <summary>Optional capability for live streaming channels (realtime chat, room resolution, quality switching, search).</summary>
    public interface ILiveStreamCapability
    {
        event Action<LiveChatMessage> LiveChatReceived;
        void StartLiveChat(string roomId, string webRid);
        void StopLiveChat();
        Task<MediaItem> ResolveLiveRoomAsync(string webRid, CancellationToken ct);
        Task<MediaPageResult> SearchRoomsAsync(string keyword, string cursor, int count, CancellationToken ct);
        bool TrySwitchQuality(MediaItem item, string qualityKey, out string newUrl);
    }

    public static class LiveSearchHelpers
    {
        private const int MinWebRidDigits = 4;
        private const int MaxWebRidDigits = 22;
        private const string LiveDomainMarker = "live.douyin.com/";

        /// <summary>
        /// Extracts a numeric Douyin live room webRid from either a direct digit string (4..22 digits)
        /// or a URL/share text containing live.douyin.com/&lt;digits&gt;.
        /// </summary>
        public static bool TryExtractLiveWebRid(string input, out string webRid)
        {
            webRid = "";
            if (string.IsNullOrWhiteSpace(input))
            {
                return false;
            }

            string trimmed = input.Trim();
            if (trimmed.Length >= MinWebRidDigits && trimmed.Length <= MaxWebRidDigits && IsAllAsciiDigits(trimmed))
            {
                webRid = trimmed;
                return true;
            }

            int searchFrom = 0;
            while (searchFrom < trimmed.Length)
            {
                int idx = trimmed.IndexOf(LiveDomainMarker, searchFrom, StringComparison.OrdinalIgnoreCase);
                if (idx < 0)
                {
                    break;
                }

                int start = idx + LiveDomainMarker.Length;
                int pos = start;
                while (pos < trimmed.Length && IsAsciiDigit(trimmed[pos]))
                {
                    pos++;
                }

                int digitCount = pos - start;
                bool cleanBoundary = pos >= trimmed.Length ||
                                     (!char.IsLetterOrDigit(trimmed[pos]) && trimmed[pos] != '_');
                if (digitCount >= MinWebRidDigits && digitCount <= MaxWebRidDigits && cleanBoundary)
                {
                    webRid = trimmed.Substring(start, digitCount);
                    return true;
                }

                searchFrom = start;
            }

            return false;
        }

        /// <summary>
        /// Case-insensitive local room filter over title, author, webRid, and roomId with deduplication.
        /// </summary>
        public static List<MediaItem> FilterRoomsByKeyword(IEnumerable<MediaItem> rooms, string keyword, int maxCount = 0)
        {
            var matched = new List<MediaItem>();
            if (rooms == null || string.IsNullOrWhiteSpace(keyword))
            {
                return matched;
            }

            string q = keyword.Trim();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (MediaItem item in rooms)
            {
                if (item == null) continue;
                bool hit = ContainsIgnoreCase(item.Title, q) ||
                           ContainsIgnoreCase(item.Author, q) ||
                           ContainsIgnoreCase(item.LiveWebRid, q) ||
                           ContainsIgnoreCase(item.LiveRoomId, q);
                if (!hit) continue;

                string key = GetRoomDedupKey(item);
                if (!string.IsNullOrEmpty(key) && !seen.Add(key))
                {
                    continue;
                }

                matched.Add(item);
                if (maxCount > 0 && matched.Count >= maxCount)
                {
                    break;
                }
            }
            return matched;
        }

        private static string GetRoomDedupKey(MediaItem item)
        {
            if (item == null) return "";
            if (!string.IsNullOrEmpty(item.LiveRoomId)) return "r:" + item.LiveRoomId;
            if (!string.IsNullOrEmpty(item.LiveWebRid)) return "w:" + item.LiveWebRid;
            if (!string.IsNullOrEmpty(item.Id)) return "i:" + item.Id;
            return "";
        }

        private static bool ContainsIgnoreCase(string source, string value)
        {
            if (string.IsNullOrEmpty(source) || string.IsNullOrEmpty(value)) return false;
            return source.IndexOf(value, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool IsAsciiDigit(char c)
        {
            return c >= '0' && c <= '9';
        }

        private static bool IsAllAsciiDigits(string s)
        {
            if (string.IsNullOrEmpty(s)) return false;
            for (int i = 0; i < s.Length; i++)
            {
                if (!IsAsciiDigit(s[i])) return false;
            }
            return true;
        }
    }

    public static class MediaSourceHelpers
    {
        public static List<MediaItem> Deduplicate(IEnumerable<MediaItem> incoming, HashSet<string> seenIds)
        {
            var unique = new List<MediaItem>();
            if (incoming == null || seenIds == null)
            {
                return unique;
            }

            foreach (var item in incoming)
            {
                if (item == null || string.IsNullOrEmpty(item.Id))
                {
                    continue;
                }
                if (seenIds.Add(item.Id))
                {
                    unique.Add(item);
                }
            }
            return unique;
        }
    }
}
