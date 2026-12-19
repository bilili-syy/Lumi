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
