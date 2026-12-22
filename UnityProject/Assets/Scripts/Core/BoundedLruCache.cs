using System;
using System.Collections.Generic;

namespace PhotonVR.Core
{
    /// <summary>
    /// Static helpers companion for <see cref="BoundedLruCache{TKey, TValue}"/>.
    /// Pure C# 5.0 with zero UnityEngine dependencies.
    /// </summary>
    public static class BoundedLruCache
    {
        /// <summary>
        /// Estimates GPU memory bytes for an RGBA32 texture (4 bytes/pixel, ~1/3 extra with mipmaps).
        /// </summary>
        public static long EstimateTextureBytes(int width, int height, bool hasMipmaps)
        {
            if (width <= 0 || height <= 0)
            {
                return 0L;
            }

            long baseBytes = (long)width * (long)height * 4L;
            return hasMipmaps ? baseBytes + (baseBytes / 3L) : baseBytes;
        }
    }

    /// <summary>
    /// O(1) bounded Least-Recently-Used cache supporting entry-count and optional byte-budget caps.
    /// Pure C# 5.0 with zero UnityEngine dependencies.
    /// </summary>
    public sealed class BoundedLruCache<TKey, TValue>
    {
        private sealed class Entry
        {
            public TKey Key;
            public TValue Value;
            public long Bytes;
        }

        private readonly int _maxEntries;
        private readonly long _maxBytes;
        private readonly Action<TKey, TValue> _onEvicted;
        private readonly Dictionary<TKey, LinkedListNode<Entry>> _map;
        private readonly LinkedList<Entry> _lru;
        private long _totalBytes;

        public BoundedLruCache(
            int maxEntries,
            long maxBytes = 0,
            Action<TKey, TValue> onEvicted = null,
            IEqualityComparer<TKey> comparer = null)
        {
            if (maxEntries <= 0)
            {
                throw new ArgumentOutOfRangeException("maxEntries", "maxEntries must be greater than zero.");
            }
            if (maxBytes < 0)
            {
                throw new ArgumentOutOfRangeException("maxBytes", "maxBytes must be non-negative.");
            }

            _maxEntries = maxEntries;
            _maxBytes = maxBytes;
            _onEvicted = onEvicted;
            _map = new Dictionary<TKey, LinkedListNode<Entry>>(comparer ?? EqualityComparer<TKey>.Default);
            _lru = new LinkedList<Entry>();
        }

        public int MaxEntries { get { return _maxEntries; } }
        public long MaxBytes { get { return _maxBytes; } }
        public int Count { get { return _map.Count; } }
        public long TotalBytes { get { return _totalBytes; } }

        public static long EstimateTextureBytes(int width, int height, bool hasMipmaps)
        {
            return BoundedLruCache.EstimateTextureBytes(width, height, hasMipmaps);
        }

        public void Set(TKey key, TValue value, long bytes = 0)
        {
            if (ReferenceEquals(key, null))
            {
                throw new ArgumentNullException("key");
            }
            if (bytes < 0)
            {
                bytes = 0;
            }

            LinkedListNode<Entry> node;
            if (_map.TryGetValue(key, out node))
            {
                _totalBytes = _totalBytes - node.Value.Bytes + bytes;
                node.Value.Value = value;
                node.Value.Bytes = bytes;
                if (node != _lru.First)
                {
                    _lru.Remove(node);
                    _lru.AddFirst(node);
                }
            }
            else
            {
                var entry = new Entry
                {
                    Key = key,
                    Value = value,
                    Bytes = bytes
                };
                node = new LinkedListNode<Entry>(entry);
                _lru.AddFirst(node);
                _map[key] = node;
                _totalBytes += bytes;
            }

            TrimToBudget();
        }

        public bool TryGet(TKey key, out TValue value)
        {
            if (ReferenceEquals(key, null))
            {
                value = default(TValue);
                return false;
            }

            LinkedListNode<Entry> node;
            if (_map.TryGetValue(key, out node))
            {
                if (node != _lru.First)
                {
                    _lru.Remove(node);
                    _lru.AddFirst(node);
                }
                value = node.Value.Value;
                return true;
            }

            value = default(TValue);
            return false;
        }

        public bool TryPeek(TKey key, out TValue value)
        {
            if (ReferenceEquals(key, null))
            {
                value = default(TValue);
                return false;
            }

            LinkedListNode<Entry> node;
            if (_map.TryGetValue(key, out node))
            {
                value = node.Value.Value;
                return true;
            }

            value = default(TValue);
            return false;
        }

        public bool Remove(TKey key)
        {
            if (ReferenceEquals(key, null))
            {
                return false;
            }

            LinkedListNode<Entry> node;
            if (!_map.TryGetValue(key, out node))
            {
                return false;
            }

            _map.Remove(key);
            _lru.Remove(node);
            _totalBytes -= node.Value.Bytes;
            if (_totalBytes < 0)
            {
                _totalBytes = 0;
            }
            return true;
        }

        public void Clear()
        {
            _map.Clear();
            _lru.Clear();
            _totalBytes = 0;
        }

        private void TrimToBudget()
        {
            while (_lru.Count > 0 &&
                (_map.Count > _maxEntries || (_maxBytes > 0 && _totalBytes > _maxBytes && _lru.Count > 1)))
            {
                LinkedListNode<Entry> tail = _lru.Last;
                if (tail == null)
                {
                    break;
                }

                Entry evicted = tail.Value;
                _lru.RemoveLast();
                _map.Remove(evicted.Key);
                _totalBytes -= evicted.Bytes;
                if (_totalBytes < 0)
                {
                    _totalBytes = 0;
                }

                if (_onEvicted != null)
                {
                    _onEvicted(evicted.Key, evicted.Value);
                }
            }
        }
    }
}
