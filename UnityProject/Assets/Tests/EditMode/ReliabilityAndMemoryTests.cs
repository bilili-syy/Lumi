using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using PhotonVR.Core;

namespace PhotonVR.Tests
{
    [TestFixture]
    public sealed class ReliabilityAndMemoryTests
    {
        [Test]
        public void BoundedLruCache_EntryCapEvictsLeastRecentlyUsed()
        {
            var cache = new BoundedLruCache<string, int>(3);
            cache.Set("a", 1);
            cache.Set("b", 2);
            cache.Set("c", 3);
            Assert.AreEqual(3, cache.Count);

            cache.Set("d", 4);
            Assert.AreEqual(3, cache.Count);

            int val;
            Assert.IsFalse(cache.TryPeek("a", out val), "Oldest entry 'a' should be evicted");
            Assert.IsTrue(cache.TryPeek("b", out val) && val == 2);
            Assert.IsTrue(cache.TryPeek("c", out val) && val == 3);
            Assert.IsTrue(cache.TryPeek("d", out val) && val == 4);

            bool threwZeroEntries = false;
            try { new BoundedLruCache<string, int>(0); }
            catch (ArgumentOutOfRangeException) { threwZeroEntries = true; }
            Assert.IsTrue(threwZeroEntries, "maxEntries <= 0 must throw");

            bool threwNegBytes = false;
            try { new BoundedLruCache<string, int>(2, -1); }
            catch (ArgumentOutOfRangeException) { threwNegBytes = true; }
            Assert.IsTrue(threwNegBytes, "maxBytes < 0 must throw");
        }

        [Test]
        public void BoundedLruCache_TryGetRefreshesRecency_WhileTryPeekDoesNot()
        {
            var cache = new BoundedLruCache<string, string>(3);
            cache.Set("a", "A");
            cache.Set("b", "B");
            cache.Set("c", "C");

            string val;
            Assert.IsTrue(cache.TryPeek("a", out val) && val == "A");
            Assert.IsTrue(cache.TryGet("b", out val) && val == "B");

            // Order is now MRU -> LRU: b, c, a
            cache.Set("d", "D");
            Assert.IsFalse(cache.TryPeek("a", out val), "TryPeek must not refresh recency");
            Assert.IsTrue(cache.TryPeek("b", out val) && val == "B");
            Assert.IsTrue(cache.TryPeek("c", out val) && val == "C");

            // Next eviction must drop 'c', keeping 'b' because TryGet refreshed it
            cache.Set("e", "E");
            Assert.IsFalse(cache.TryPeek("c", out val), "TryGet should have kept 'b' newer than 'c'");
            Assert.IsTrue(cache.TryPeek("b", out val) && val == "B");
            Assert.IsTrue(cache.TryPeek("d", out val) && val == "D");
            Assert.IsTrue(cache.TryPeek("e", out val) && val == "E");
        }

        [Test]
        public void BoundedLruCache_ByteBudgetEvictsOldestUntilWithinLimit()
        {
            var cache = new BoundedLruCache<string, string>(10, 100);
            cache.Set("a", "A", 40);
            cache.Set("b", "B", 40);
            Assert.AreEqual(2, cache.Count);
            Assert.AreEqual(80L, cache.TotalBytes);

            cache.Set("c", "C", 40);
            Assert.AreEqual(2, cache.Count);
            Assert.AreEqual(80L, cache.TotalBytes);

            string val;
            Assert.IsFalse(cache.TryPeek("a", out val));
            Assert.IsTrue(cache.TryPeek("b", out val));
            Assert.IsTrue(cache.TryPeek("c", out val));

            cache.Set("d", "D", 70);
            Assert.AreEqual(1, cache.Count);
            Assert.AreEqual(70L, cache.TotalBytes);
            Assert.IsFalse(cache.TryPeek("b", out val));
            Assert.IsFalse(cache.TryPeek("c", out val));
            Assert.IsTrue(cache.TryPeek("d", out val) && val == "D");
        }

        [Test]
        public void BoundedLruCache_UpdateExistingKeyReplacesValueAndBytes()
        {
            var evicted = new List<string>();
            var cache = new BoundedLruCache<string, string>(5, 100, delegate(string k, string v)
            {
                evicted.Add(k + "=" + v);
            });

            cache.Set("a", "v1", 30);
            cache.Set("b", "v2", 40);
            Assert.AreEqual(70L, cache.TotalBytes);

            // Replacing 'a' adjusts TotalBytes and promotes 'a' to MRU ahead of 'b'
            cache.Set("a", "v1_mid", 50);
            Assert.AreEqual(2, cache.Count);
            Assert.AreEqual(90L, cache.TotalBytes);
            Assert.AreEqual(0, evicted.Count);

            string val;
            Assert.IsTrue(cache.TryPeek("a", out val) && val == "v1_mid");

            // Growing 'a' past budget evicts LRU 'b'
            cache.Set("a", "v1_big", 75);
            Assert.AreEqual(1, cache.Count);
            Assert.AreEqual(75L, cache.TotalBytes);
            Assert.AreEqual(1, evicted.Count);
            Assert.AreEqual("b=v2", evicted[0]);

            // Shrinking 'a' lowers TotalBytes accurately
            cache.Set("a", "v1_small", 15);
            Assert.AreEqual(1, cache.Count);
            Assert.AreEqual(15L, cache.TotalBytes);
            Assert.IsTrue(cache.TryPeek("a", out val) && val == "v1_small");
        }

        [Test]
        public void BoundedLruCache_OnEvictedRemoveAndClear()
        {
            var evicted = new List<string>();
            var cache = new BoundedLruCache<string, int>(2, 0, delegate(string k, int v)
            {
                evicted.Add(k + ":" + v);
            });

            cache.Set("k1", 10, 25);
            cache.Set("k2", 20, 35);
            cache.Set("k3", 30, 45);
            Assert.AreEqual(1, evicted.Count);
            Assert.AreEqual("k1:10", evicted[0]);
            Assert.AreEqual(2, cache.Count);
            Assert.AreEqual(80L, cache.TotalBytes);

            Assert.IsTrue(cache.Remove("k2"));
            Assert.IsFalse(cache.Remove("k2"));
            Assert.IsFalse(cache.Remove("missing"));
            Assert.AreEqual(1, cache.Count);
            Assert.AreEqual(45L, cache.TotalBytes);
            Assert.AreEqual(1, evicted.Count, "Explicit Remove must not invoke onEvicted");

            cache.Clear();
            Assert.AreEqual(0, cache.Count);
            Assert.AreEqual(0L, cache.TotalBytes);
            Assert.AreEqual(1, evicted.Count, "Clear must not invoke onEvicted");

            int val;
            Assert.IsFalse(cache.TryGet("k3", out val));
        }

        [Test]
        public void EstimateTextureBytes_ComputesRgba32AndMipmaps()
        {
            Assert.AreEqual(0L, BoundedLruCache.EstimateTextureBytes(0, 100, false));
            Assert.AreEqual(0L, BoundedLruCache.EstimateTextureBytes(-8, 64, true));
            Assert.AreEqual(384L * 384L * 4L, BoundedLruCache.EstimateTextureBytes(384, 384, false));

            long base1k = 1024L * 1024L * 4L;
            Assert.AreEqual(base1k, BoundedLruCache.EstimateTextureBytes(1024, 1024, false));
            Assert.AreEqual(base1k + (base1k / 3L), BoundedLruCache.EstimateTextureBytes(1024, 1024, true));
            Assert.AreEqual(256L * 256L * 4L, BoundedLruCache<string, int>.EstimateTextureBytes(256, 256, false));
        }

        [Test]
        public void MediaItemClone_IsIndependentFromOriginal()
        {
            var original = new MediaItem
            {
                Id = "aweme_42",
                Title = "Spatial Sample",
                Author = "Creator",
                Uri = "douyincache://aweme_42",
                Projection = VideoProjectionMode.Equirect180,
                Stereo = VideoStereoLayout.SideBySide,
                SwapEyes = true,
                DetectedFormat = new VideoProjectionInfo
                {
                    Projection = VideoProjectionMode.Equirect180,
                    Stereo = VideoStereoLayout.SideBySide,
                    SwapEyes = false,
                    HasMp4Metadata = true
                },
                SizeKnown = true,
                IsSpatialVideo = true,
                ChannelFormatHinted = true,
                Hashtags = new[] { "vr180", "3d" },
                FormatConfidence = FormatConfidence.High,
                FormatSource = FormatSource.SpatialMeta,
                FormatBadge = "VR180",
                Width = 3840,
                Height = 1920,
                RotationDegrees = 90,
                PixelAspectRatio = 1.0f,
                DurationSeconds = 45.5,
                IsLive = false,
                CoverUrl = "https://example.invalid/cover.jpg",
                AuthorAvatarUrl = "https://example.invalid/avatar.jpg",
                ViewerCount = 123,
                LikeCount = 456,
                CreateTimeUtcSeconds = 1700000000L,
                NeedsStreamResolve = false,
                ActiveQualityKey = "origin",
                QualityOptions = new List<LiveQualityOption>
                {
                    new LiveQualityOption { Key = "origin", Label = "原画", Url = "https://example.invalid/live.flv" }
                },
                Capabilities = new MediaSourceCapabilities
                {
                    CanSampleTexture = true,
                    CanPreload = true,
                    SupportsSeek = true,
                    SupportsLike = true
                }
            };

            MediaItem clone = original.Clone();
            Assert.IsNotNull(clone);
            Assert.IsFalse(ReferenceEquals(original, clone));
            Assert.IsFalse(ReferenceEquals(original.Capabilities, clone.Capabilities));
            Assert.IsFalse(ReferenceEquals(original.Hashtags, clone.Hashtags));
            Assert.IsFalse(ReferenceEquals(original.QualityOptions, clone.QualityOptions));

            Assert.AreEqual(original.Id, clone.Id);
            Assert.AreEqual(original.Uri, clone.Uri);
            Assert.AreEqual(original.Projection, clone.Projection);
            Assert.AreEqual(original.Stereo, clone.Stereo);
            Assert.AreEqual(original.SwapEyes, clone.SwapEyes);
            Assert.AreEqual(original.Width, clone.Width);
            Assert.AreEqual(original.Height, clone.Height);
            Assert.AreEqual(original.Hashtags.Length, clone.Hashtags.Length);
            Assert.AreEqual(original.QualityOptions.Count, clone.QualityOptions.Count);
            Assert.AreEqual(original.Capabilities.CanPreload, clone.Capabilities.CanPreload);

            // Mutate clone and verify original stays untouched
            clone.Uri = "/data/cache/evicted_42.mp4";
            clone.Projection = VideoProjectionMode.Flat2D;
            clone.Stereo = VideoStereoLayout.Mono;
            clone.SwapEyes = false;
            clone.Hashtags[0] = "mutated";
            clone.QualityOptions.Add(new LiveQualityOption { Key = "sd", Label = "标清", Url = "https://example.invalid/sd.flv" });
            clone.Capabilities.CanPreload = false;

            Assert.AreEqual("douyincache://aweme_42", original.Uri);
            Assert.AreEqual(VideoProjectionMode.Equirect180, original.Projection);
            Assert.AreEqual(VideoStereoLayout.SideBySide, original.Stereo);
            Assert.IsTrue(original.SwapEyes);
            Assert.AreEqual("vr180", original.Hashtags[0]);
            Assert.AreEqual(1, original.QualityOptions.Count);
            Assert.IsTrue(original.Capabilities.CanPreload);
        }

        [Test]
        public void TaskSafetyForget_ObservesFaultsAndIgnoresCancellation()
        {
            // Null and completed tasks must be safe no-ops
            int unexpectedCalls = 0;
            TaskSafety.Forget(null, delegate(Exception ex) { unexpectedCalls++; });
            TaskSafety.Forget(Task.FromResult(123), delegate(Exception ex) { unexpectedCalls++; });
            Assert.AreEqual(0, unexpectedCalls);

            // Already-faulted task invokes onError synchronously
            var alreadyFaulted = new TaskCompletionSource<int>();
            alreadyFaulted.SetException(new InvalidOperationException("immediate-boom"));
            Exception immediateError = null;
            TaskSafety.Forget(alreadyFaulted.Task, delegate(Exception ex) { immediateError = ex; });
            Assert.IsNotNull(immediateError);
            Assert.IsTrue(immediateError is InvalidOperationException);
            Assert.AreEqual("immediate-boom", immediateError.Message);

            // Async-faulted task invokes onError once it faults
            var deferredFault = new TaskCompletionSource<int>();
            var observedSignal = new ManualResetEventSlim(false);
            Exception deferredError = null;
            TaskSafety.Forget(deferredFault.Task, delegate(Exception ex)
            {
                deferredError = ex;
                observedSignal.Set();
            });
            deferredFault.SetException(new InvalidOperationException("deferred-boom"));
            Assert.IsTrue(observedSignal.Wait(2000), "Expected onError callback to observe deferred fault");
            Assert.IsNotNull(deferredError);
            Assert.AreEqual("deferred-boom", deferredError.Message);

            // Canceled task must NOT invoke onError
            int cancelCalls = 0;
            var canceledTcs = new TaskCompletionSource<int>();
            TaskSafety.Forget(canceledTcs.Task, delegate(Exception ex) { cancelCalls++; });
            canceledTcs.SetCanceled();

            // Task faulted strictly with OperationCanceledException must also be ignored
            var oceTcs = new TaskCompletionSource<int>();
            oceTcs.SetException(new OperationCanceledException("manual-cancel"));
            TaskSafety.Forget(oceTcs.Task, delegate(Exception ex) { cancelCalls++; });

            Assert.AreEqual(0, cancelCalls, "Cancellation must not trigger onError");

            // Callback throwing must not propagate out of Forget
            var throwingCallbackTcs = new TaskCompletionSource<int>();
            throwingCallbackTcs.SetException(new InvalidOperationException("fault"));
            TaskSafety.Forget(throwingCallbackTcs.Task, delegate(Exception ex)
            {
                throw new InvalidOperationException("callback-boom");
            });
        }
    }
}
