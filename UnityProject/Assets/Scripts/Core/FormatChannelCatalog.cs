using System;
using System.Collections.Generic;

namespace PhotonVR.Core
{
    public enum FormatChannelId
    {
        Vr180 = 0,
        Vr360 = 1,
        Stereo3D = 2,
        Flat2DLandscape = 3
    }

    public sealed class FormatChannelSpec
    {
        public readonly FormatChannelId Id;
        public readonly string Key;
        public readonly string Label;
        public readonly string[] Keywords;
        public readonly VideoProjectionMode HintProjection;
        public readonly VideoStereoLayout HintStereo;

        public FormatChannelSpec(
            FormatChannelId id,
            string key,
            string label,
            string[] keywords,
            VideoProjectionMode hintProjection,
            VideoStereoLayout hintStereo)
        {
            Id = id;
            Key = key ?? "";
            Label = label ?? "";
            Keywords = keywords != null ? (string[])keywords.Clone() : new string[0];
            HintProjection = hintProjection;
            HintStereo = hintStereo;
        }

        public bool HasFormatHint
        {
            get
            {
                return (HintProjection != VideoProjectionMode.Auto && HintProjection != VideoProjectionMode.Flat2D)
                    || (HintStereo != VideoStereoLayout.Auto && HintStereo != VideoStereoLayout.Mono);
            }
        }
    }

    public static class FormatChannelCatalog
    {
        public const double MinLandscapeAspectRatio = 1.15;

        private static readonly FormatChannelSpec[] Specs = new[]
        {
            new FormatChannelSpec(
                FormatChannelId.Vr180,
                "format:180",
                "180° 全景",
                new[] { "VR180", "180度全景", "180VR" },
                VideoProjectionMode.Equirect180,
                VideoStereoLayout.Mono),
            new FormatChannelSpec(
                FormatChannelId.Vr360,
                "format:360",
                "360° 全景",
                new[] { "VR360", "360度全景", "全景视频" },
                VideoProjectionMode.Equirect360,
                VideoStereoLayout.Mono),
            new FormatChannelSpec(
                FormatChannelId.Stereo3D,
                "format:3d",
                "3D 立体",
                new[] { "左右3D", "3D立体视频", "SBS 3D" },
                VideoProjectionMode.Flat2D,
                VideoStereoLayout.SideBySide),
            new FormatChannelSpec(
                FormatChannelId.Flat2DLandscape,
                "format:2d",
                "2D 横屏",
                new[] { "4K横屏", "横屏纪录片", "横屏风景" },
                VideoProjectionMode.Flat2D,
                VideoStereoLayout.Mono)
        };

        public static FormatChannelSpec[] GetAllSpecs()
        {
            var copy = new FormatChannelSpec[Specs.Length];
            Array.Copy(Specs, copy, Specs.Length);
            return copy;
        }

        public static FormatChannelSpec GetSpec(FormatChannelId channel)
        {
            int index = (int)channel;
            if (index < 0 || index >= Specs.Length) return null;
            return Specs[index];
        }

        public static bool TryParseKey(string key, out FormatChannelId channel)
        {
            if (!string.IsNullOrEmpty(key))
            {
                for (int i = 0; i < Specs.Length; i++)
                {
                    if (string.Equals(Specs[i].Key, key, StringComparison.OrdinalIgnoreCase))
                    {
                        channel = Specs[i].Id;
                        return true;
                    }
                }
            }
            channel = FormatChannelId.Vr180;
            return false;
        }

        public static bool IsFormatChannelKey(string key)
        {
            FormatChannelId ignored;
            return TryParseKey(key, out ignored);
        }

        public static bool IsPortraitIncompatibleWithPanorama(MediaItem item)
        {
            if (item == null || !item.SizeKnown || item.Width <= 0 || item.Height <= 0 ||
                item.HasManualFormat || item.DetectedFormat.HasMp4Metadata || item.FormatSource == FormatSource.Mp4Box)
                return false;
            return MediaFormatClassifier.FullFrameAspect(item) < .95;
        }

        private static bool IsPanoramaChannel(FormatChannelId channel)
        {
            return channel == FormatChannelId.Vr180 || channel == FormatChannelId.Vr360;
        }

        // Both discovery and the queue must rank the original result before applying a hint.
        public static bool MatchAndApplyChannelHint(MediaItem item, FormatChannelId channel)
        {
            bool matches = MatchesChannel(item, channel);
            if (IsPanoramaChannel(channel) && !matches)
            {
                // A title/tag may have already classified a portrait clip before it reached this channel.
                if (IsPortraitIncompatibleWithPanorama(item) && item.IsPanorama &&
                    (item.ChannelFormatHinted || item.FormatSource == FormatSource.Title || item.FormatSource == FormatSource.Hashtag))
                {
                    item.DetectedFormat.Projection = VideoProjectionMode.Flat2D;
                    item.ChannelFormatHinted = false;
                    item.FormatBadge = MediaFormatClassifier.Badge(item.DetectedFormat);
                    if (item.ResolvedStereo == VideoStereoLayout.Mono)
                    {
                        item.FormatConfidence = FormatConfidence.None;
                        item.FormatSource = FormatSource.None;
                    }
                }
                return false;
            }
            if (channel != FormatChannelId.Flat2DLandscape) ApplyChannelHint(item, channel);
            return matches;
        }

        public static bool MatchesChannel(MediaItem item, FormatChannelId channel)
        {
            if (item == null || item.IsLive) return false;
            if (IsPanoramaChannel(channel) && IsPortraitIncompatibleWithPanorama(item)) return false;
            switch (channel)
            {
                case FormatChannelId.Vr180:
                    return item.DetectedFormat.Projection == VideoProjectionMode.Equirect180
                        || SearchIntentParser.Matches(item, SearchIntent.VR180);

                case FormatChannelId.Vr360:
                    if (item.DetectedFormat.Projection == VideoProjectionMode.Equirect180) return false;
                    return item.DetectedFormat.Projection == VideoProjectionMode.Equirect360
                        || SearchIntentParser.Matches(item, SearchIntent.AnyPanorama);

                case FormatChannelId.Stereo3D:
                    return item.ResolvedStereo == VideoStereoLayout.SideBySide
                        || item.ResolvedStereo == VideoStereoLayout.TopBottom
                        || item.IsSpatialVideo;

                case FormatChannelId.Flat2DLandscape:
                    return !item.IsLive
                        && !item.IsPanorama
                        && item.ResolvedStereo == VideoStereoLayout.Mono
                        && item.SizeKnown
                        && item.Width > 0
                        && item.Height > 0
                        && (double)item.Width / item.Height >= MinLandscapeAspectRatio;

                default:
                    return false;
            }
        }

        public static bool ApplyChannelHint(MediaItem item, FormatChannelId channel)
        {
            if (item == null || item.IsLive) return false;
            if (IsPanoramaChannel(channel) && IsPortraitIncompatibleWithPanorama(item)) return false;
            if (item.HasManualFormat) return false;
            if (item.DetectedFormat.HasMp4Metadata || item.FormatSource == FormatSource.Mp4Box) return false;
            if (item.FormatConfidence == FormatConfidence.High) return false;
            if (channel == FormatChannelId.Flat2DLandscape) return false;

            FormatChannelSpec spec = GetSpec(channel);
            if (spec == null || !spec.HasFormatHint) return false;

            item.DetectedFormat = new VideoProjectionInfo
            {
                Projection = spec.HintProjection,
                Stereo = spec.HintStereo,
                SwapEyes = false,
                HasMp4Metadata = false
            };
            item.ChannelFormatHinted = true;
            return true;
        }
    }

    public sealed class FormatChannelCacheEntry
    {
        public readonly List<MediaItem> Items;
        public readonly string NextCursor;
        public readonly bool HasMore;
        public readonly int KeywordIndex;
        public readonly double CachedAtSeconds;

        public FormatChannelCacheEntry(
            IList<MediaItem> items,
            string nextCursor,
            bool hasMore,
            int keywordIndex,
            double cachedAtSeconds)
        {
            Items = CloneItems(items);
            NextCursor = nextCursor ?? "";
            HasMore = hasMore;
            KeywordIndex = keywordIndex;
            CachedAtSeconds = cachedAtSeconds;
        }

        internal FormatChannelCacheEntry Clone()
        {
            return new FormatChannelCacheEntry(Items, NextCursor, HasMore, KeywordIndex, CachedAtSeconds);
        }

        private static List<MediaItem> CloneItems(IList<MediaItem> source)
        {
            if (source == null || source.Count == 0) return new List<MediaItem>();
            var copy = new List<MediaItem>(source.Count);
            for (int i = 0; i < source.Count; i++)
            {
                if (source[i] != null) copy.Add(source[i]);
            }
            return copy;
        }
    }

    public sealed class FormatChannelCache
    {
        public const double DefaultTtlSeconds = 600.0;
        private static readonly DateTime UnixEpochUtc = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        private struct CacheKey : IEquatable<CacheKey>
        {
            public readonly long IdentityEpoch;
            public readonly FormatChannelId Channel;

            public CacheKey(long identityEpoch, FormatChannelId channel)
            {
                IdentityEpoch = identityEpoch;
                Channel = channel;
            }

            public bool Equals(CacheKey other)
            {
                return IdentityEpoch == other.IdentityEpoch && Channel == other.Channel;
            }

            public override bool Equals(object obj)
            {
                return obj is CacheKey && Equals((CacheKey)obj);
            }

            public override int GetHashCode()
            {
                unchecked
                {
                    return (IdentityEpoch.GetHashCode() * 397) ^ (int)Channel;
                }
            }
        }

        private readonly Dictionary<CacheKey, FormatChannelCacheEntry> _entries =
            new Dictionary<CacheKey, FormatChannelCacheEntry>();
        private readonly double _ttlSeconds;
        private readonly Func<double> _clock;

        public FormatChannelCache(double ttlSeconds = DefaultTtlSeconds, Func<double> clock = null)
        {
            _ttlSeconds = ttlSeconds > 0.0 ? ttlSeconds : 0.0;
            _clock = clock ?? DefaultNowSeconds;
        }

        public int Count
        {
            get { return _entries.Count; }
        }

        public bool TryGet(long identityEpoch, FormatChannelId channel, out FormatChannelCacheEntry entry)
        {
            return TryGet(identityEpoch, channel, _clock(), out entry);
        }

        public bool TryGet(long identityEpoch, FormatChannelId channel, double nowSeconds, out FormatChannelCacheEntry entry)
        {
            var key = new CacheKey(identityEpoch, channel);
            FormatChannelCacheEntry stored;
            if (!_entries.TryGetValue(key, out stored))
            {
                entry = null;
                return false;
            }
            if (_ttlSeconds <= 0.0 || nowSeconds < stored.CachedAtSeconds || (nowSeconds - stored.CachedAtSeconds) >= _ttlSeconds)
            {
                _entries.Remove(key);
                entry = null;
                return false;
            }
            entry = stored.Clone();
            return true;
        }

        public void Put(
            long identityEpoch,
            FormatChannelId channel,
            IList<MediaItem> items,
            string nextCursor,
            bool hasMore,
            int keywordIndex)
        {
            Put(identityEpoch, channel, items, nextCursor, hasMore, keywordIndex, _clock());
        }

        public void Put(
            long identityEpoch,
            FormatChannelId channel,
            IList<MediaItem> items,
            string nextCursor,
            bool hasMore,
            int keywordIndex,
            double nowSeconds)
        {
            var key = new CacheKey(identityEpoch, channel);
            _entries[key] = new FormatChannelCacheEntry(items, nextCursor, hasMore, keywordIndex, nowSeconds);
        }

        public void Clear()
        {
            _entries.Clear();
        }

        public void InvalidateForIdentity(long epoch)
        {
            if (_entries.Count == 0) return;
            var toRemove = new List<CacheKey>();
            foreach (KeyValuePair<CacheKey, FormatChannelCacheEntry> kv in _entries)
            {
                if (kv.Key.IdentityEpoch == epoch)
                {
                    toRemove.Add(kv.Key);
                }
            }
            for (int i = 0; i < toRemove.Count; i++)
            {
                _entries.Remove(toRemove[i]);
            }
        }

        private static double DefaultNowSeconds()
        {
            return (DateTime.UtcNow - UnixEpochUtc).TotalSeconds;
        }
    }
}
