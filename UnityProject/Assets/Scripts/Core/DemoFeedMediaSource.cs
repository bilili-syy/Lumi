using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace PhotonVR.Core
{
    /// <summary>
    /// Explicitly tagged DEMO media source (Section 4 rule 3 & T3 fault-injection testing).
    /// NEVER impersonates live Douyin content and is hidden in Release builds.
    /// </summary>
    public sealed class DemoFeedMediaSource : IMediaSource
    {
        private readonly List<MediaItem> _seedTemplates;

        public string SourceId { get { return "demo_feed"; } }
        public string DisplayName { get { return "[演示] 本地样片模拟流"; } }
        public bool IsDemoSource { get { return true; } }
        public MediaSourceCapabilities Capabilities { get; private set; }

        // Test / T3 fault-injection hooks
        public int SimulatedDelayMs { get; set; }
        public int FailOnPageIndex { get; set; }
        public int EmptyOnPageIndex { get; set; }
        public bool InjectDuplicateOnSecondPage { get; set; }
        public int MaxPages { get; set; }

        public DemoFeedMediaSource(IEnumerable<MediaItem> seedTemplates)
        {
            _seedTemplates = new List<MediaItem>();
            if (seedTemplates != null)
            {
                _seedTemplates.AddRange(seedTemplates);
            }

            Capabilities = new MediaSourceCapabilities
            {
                CanSampleTexture = true,
                CanPreload = true,
                SupportsSeek = true,
                SupportsComments = false,
                SupportsDanmaku = false,
                SupportsLike = false,
                IsDemoOnly = true,
                OutputType = PlaybackOutputType.SampleableTexture
            };

            SimulatedDelayMs = 0;
            FailOnPageIndex = -1;
            EmptyOnPageIndex = -1;
            InjectDuplicateOnSecondPage = false;
            MaxPages = 3;
        }

        public void ResetPagination()
        {
            // Stateless cursor parsing
        }

        public async Task<MediaPageResult> LoadPageAsync(string cursor, int count, CancellationToken cancellationToken)
        {
            int pageIndex = 0;
            if (!string.IsNullOrEmpty(cursor))
            {
                int.TryParse(cursor, out pageIndex);
            }

            if (SimulatedDelayMs > 0)
            {
                await Task.Delay(SimulatedDelayMs, cancellationToken);
            }
            cancellationToken.ThrowIfCancellationRequested();

            var result = new MediaPageResult();

            if (FailOnPageIndex >= 0 && pageIndex == FailOnPageIndex)
            {
                result.Error = PlaybackErrorKind.NetworkError;
                result.ErrorMessage = "[演示] 注入的分页加载失败";
                return result;
            }

            if ((EmptyOnPageIndex >= 0 && pageIndex == EmptyOnPageIndex) || _seedTemplates.Count == 0 || pageIndex >= MaxPages)
            {
                result.HasMore = false;
                result.NextCursor = "";
                return result;
            }

            if (InjectDuplicateOnSecondPage && pageIndex == 1)
            {
                // Deliberately include an item ID from page 0 to test Session deduplication
                MediaItem dup = CloneAsDemo(_seedTemplates[0], "demo_p0_i0", "[演示] 重复项检测");
                result.Items.Add(dup);
            }

            int emitCount = count > 0 ? Math.Min(count, _seedTemplates.Count) : _seedTemplates.Count;
            for (int i = 0; i < emitCount; i++)
            {
                MediaItem tpl = _seedTemplates[i % _seedTemplates.Count];
                string id = "demo_p" + pageIndex + "_i" + i;
                string title = "[演示] P" + (pageIndex + 1) + "-" + (i + 1) + " " + tpl.Title;
                result.Items.Add(CloneAsDemo(tpl, id, title));
            }

            result.HasMore = pageIndex + 1 < MaxPages;
            result.NextCursor = result.HasMore ? (pageIndex + 1).ToString() : "";
            return result;
        }

        private MediaItem CloneAsDemo(MediaItem tpl, string id, string title)
        {
            return new MediaItem
            {
                Id = id,
                Title = title,
                Author = string.IsNullOrEmpty(tpl.Author) ? "演示样片" : tpl.Author,
                Uri = tpl.Uri,
                Width = tpl.Width,
                Height = tpl.Height,
                RotationDegrees = tpl.RotationDegrees,
                PixelAspectRatio = tpl.PixelAspectRatio,
                DurationSeconds = tpl.DurationSeconds,
                IsDemo = true,
                Capabilities = Capabilities.Clone()
            };
        }
    }
}
