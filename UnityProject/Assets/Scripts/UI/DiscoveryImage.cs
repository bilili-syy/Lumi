using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Networking;

namespace PhotonVR.UI
{
    // Byte-capped (48 MiB) LRU cover/avatar cache with at most two concurrent transfers,
    // off-main-thread downscaling to <= 384px, and playback-priority gating.
    [RequireComponent(typeof(MeshRenderer))]
    public sealed class DiscoveryImage : MonoBehaviour
    {
        private const int MaxCoverDim = 384;
        private const long MaxCacheBytes = 48L * 1024 * 1024;
        private const int MaxCachedTextures = 160;
        private const float MaxPlaybackDeferSeconds = 2.5f;
        private const float FadeDurationSeconds = 0.15f;

        private sealed class CacheEntry
        {
            public string Url;
            public Texture2D Texture;
            public long Bytes;
            public int Refs;
            public bool Evicted;
            public LinkedListNode<string> Node;
        }

        private static readonly Dictionary<string, CacheEntry> Cache = new Dictionary<string, CacheEntry>(StringComparer.Ordinal);
        private static readonly LinkedList<string> Lru = new LinkedList<string>();
        private static long s_cachedBytes;
        private static int transfers;

        public static bool DeferDownloads { get; set; }
        public static int CachedCount => Cache.Count;
        public static long CachedBytes => s_cachedBytes;

        public static void ClearCache()
        {
            foreach (var entry in Cache.Values)
            {
                entry.Evicted = true;
                entry.Node = null;
                entry.Bytes = 0L;
                if (entry.Refs <= 0 && entry.Texture != null)
                {
                    Destroy(entry.Texture);
                    entry.Texture = null;
                }
            }
            Cache.Clear();
            Lru.Clear();
            s_cachedBytes = 0L;
        }

        private static long ComputeTextureBytes(Texture2D texture)
        {
            if (texture == null) return 0L;
            return (long)Mathf.Max(1, texture.width) * Mathf.Max(1, texture.height) * 4L;
        }

        private static void EvictEntry(CacheEntry victim)
        {
            if (victim == null || victim.Evicted) return;
            if (!string.IsNullOrEmpty(victim.Url))
            {
                Cache.Remove(victim.Url);
            }
            if (victim.Node != null)
            {
                if (victim.Node.List == Lru)
                {
                    Lru.Remove(victim.Node);
                }
                victim.Node = null;
            }
            if (victim.Bytes > 0L)
            {
                s_cachedBytes = Math.Max(0L, s_cachedBytes - victim.Bytes);
                victim.Bytes = 0L;
            }
            victim.Evicted = true;
            if (victim.Refs <= 0 && victim.Texture != null)
            {
                Destroy(victim.Texture);
                victim.Texture = null;
            }
        }

        private static CacheEntry FindOldestVictim(LinkedListNode<string> protectedNode)
        {
            // Prefer evicting the oldest unpinned (Refs <= 0) entry first.
            for (var node = Lru.Last; node != null; node = node.Previous)
            {
                if (node == protectedNode) continue;
                if (Cache.TryGetValue(node.Value, out var candidate) && candidate.Refs <= 0)
                {
                    return candidate;
                }
            }
            // Fall back to oldest LRU entry (destroyed on ReleaseCacheEntry when Refs drops to 0).
            for (var node = Lru.Last; node != null; node = node.Previous)
            {
                if (node == protectedNode) continue;
                if (Cache.TryGetValue(node.Value, out var candidate))
                {
                    return candidate;
                }
            }
            return null;
        }

        private static CacheEntry TryAcquireCached(string url)
        {
            if (string.IsNullOrEmpty(url) || !Cache.TryGetValue(url, out var entry))
                return null;
            if (entry.Texture == null)
            {
                EvictEntry(entry);
                return null;
            }
            if (entry.Node != null)
            {
                Lru.Remove(entry.Node);
                Lru.AddFirst(entry.Node);
            }
            entry.Refs++;
            return entry;
        }

        private static CacheEntry StoreAndAcquire(string url, Texture2D texture)
        {
            if (texture == null) return null;
            if (Cache.TryGetValue(url, out var existing))
            {
                if (existing.Texture != null)
                {
                    Destroy(texture);
                    if (existing.Node != null)
                    {
                        Lru.Remove(existing.Node);
                        Lru.AddFirst(existing.Node);
                    }
                    existing.Refs++;
                    return existing;
                }
                EvictEntry(existing);
            }

            long bytes = ComputeTextureBytes(texture);
            var node = Lru.AddFirst(url);
            var entry = new CacheEntry { Url = url, Texture = texture, Bytes = bytes, Refs = 1, Node = node };
            Cache[url] = entry;
            s_cachedBytes += bytes;

            while (s_cachedBytes > MaxCacheBytes || Cache.Count > MaxCachedTextures)
            {
                var victim = FindOldestVictim(node);
                if (victim == null) break;
                EvictEntry(victim);
            }
            return entry;
        }

        private static void ReleaseCacheEntry(CacheEntry entry)
        {
            if (entry == null) return;
            entry.Refs = Mathf.Max(0, entry.Refs - 1);
            if (entry.Evicted && entry.Refs <= 0 && entry.Texture != null)
            {
                Destroy(entry.Texture);
                entry.Texture = null;
            }
        }

        private UnityWebRequest _request;
        private CacheEntry _cached;
        private MaterialPropertyBlock _block;
        private MeshRenderer _target;
        private string _url;
        private bool _round;
        private int _slot;
        private int _loadGen;
        private float _fade = 1f;
        private Texture2D _painted;

        public void Show(Texture2D local, string remote, int slot, bool round)
        {
            if (_target == null) { _target = GetComponent<MeshRenderer>(); _block = new MaterialPropertyBlock(); }
            _round = round;
            _slot = slot;
            if (local == null && !string.IsNullOrEmpty(remote) && _url == remote)
            {
                Paint(_cached?.Texture, _fade);
                return;
            }
            Release();
            if (local != null)
            {
                _fade = 1f;
                Paint(local, 1f);
                return;
            }
            var hit = TryAcquireCached(remote);
            if (hit != null)
            {
                _url = remote;
                _cached = hit;
                _fade = 1f;
                Paint(hit.Texture, 1f);
                return;
            }
            _fade = 1f;
            Paint(null, 1f);
            if (!Uri.TryCreate(remote, UriKind.Absolute, out var uri) ||
                uri.Scheme != Uri.UriSchemeHttps || uri.IsLoopback || uri.HostNameType != UriHostNameType.Dns) return;
            _url = remote;
            if (isActiveAndEnabled) StartCoroutine(Download());
        }

        private IEnumerator Download()
        {
            int gen = _loadGen;
            string requestUrl = _url;
            yield return new WaitForSecondsRealtime(.16f);
            float deferDeadline = Time.unscaledTime + MaxPlaybackDeferSeconds;
            while ((DeferDownloads && Time.unscaledTime < deferDeadline) || transfers >= 2) yield return null;
            if (gen != _loadGen || _url != requestUrl || !isActiveAndEnabled) yield break;
            var hit = TryAcquireCached(requestUrl);
            if (hit != null)
            {
                _cached = hit;
                BeginFadeIn(hit.Texture);
                yield break;
            }
            byte[] downloadedBytes = null;
            _request = UnityWebRequest.Get(requestUrl);
            _request.downloadHandler = new DownloadHandlerBuffer();
            _request.timeout = 7;
            _request.redirectLimit = 2;
            _request.SetRequestHeader("Accept", "image/jpeg,image/png,image/webp,*/*;q=0.8");
            transfers++;
            try
            {
                var op = _request.SendWebRequest();
                while (!op.isDone)
                {
                    if (_request.downloadedBytes > 4194304) { _request.Abort(); yield break; }
                    yield return null;
                }
                if (_request.result == UnityWebRequest.Result.Success)
                {
                    downloadedBytes = _request.downloadHandler?.data;
                }
            }
            finally { EndRequest(); }

            if (downloadedBytes == null || downloadedBytes.Length == 0) yield break;
            if (gen != _loadGen || _url != requestUrl || !isActiveAndEnabled) yield break;

            bool decodeDone = false;
            byte[] readyBytes = null;
            SpatialImageDecoder.TryDownscaleOnBackgroundAsync(downloadedBytes, MaxCoverDim, data =>
            {
                readyBytes = data;
                decodeDone = true;
            });
            while (!decodeDone) yield return null;

            if (gen != _loadGen || _url != requestUrl || !isActiveAndEnabled) yield break;
            if (readyBytes == null || readyBytes.Length == 0) yield break;

            var hitAfterDecode = TryAcquireCached(requestUrl);
            if (hitAfterDecode != null)
            {
                _cached = hitAfterDecode;
                BeginFadeIn(hitAfterDecode.Texture);
                yield break;
            }

            var tex = new Texture2D(2, 2, TextureFormat.RGBA32, mipChain: false, linear: false);
            if (SpatialImageDecoder.TryLoadImage(tex, readyBytes, MaxCoverDim))
            {
                tex = SpatialImageDecoder.DownscaleTextureIfOversized(tex, MaxCoverDim);
                if (tex != null)
                {
                    tex.wrapMode = TextureWrapMode.Clamp;
                    tex.filterMode = FilterMode.Bilinear;
                    tex.anisoLevel = 4;
                    tex.Apply(updateMipmaps: false, makeNoLongerReadable: true);
                    _cached = StoreAndAcquire(requestUrl, tex);
                    BeginFadeIn(_cached?.Texture);
                }
            }
            else
            {
                Destroy(tex);
            }
        }

        private void BeginFadeIn(Texture2D image)
        {
            if (image == null) return;
            _fade = SpatialGlassButton.ReducedMotion ? 1f : 0.15f;
            Paint(image, _fade);
        }

        private void Update()
        {
            if (_fade >= 1f || _painted == null || _target == null) return;
            _fade = Mathf.Min(1f, _fade + Time.unscaledDeltaTime / FadeDurationSeconds);
            Paint(_painted, _fade);
        }

        private void Paint(Texture2D image, float alpha)
        {
            _painted = image;
            float aspect = transform.localScale.x / Mathf.Max(0.0001f, transform.localScale.y);
            float source = image == null ? aspect : (float)image.width / Mathf.Max(1, image.height);
            _block.SetFloat("_Filled", image == null ? 1f : 0f);
            _block.SetTexture("_MainTex", image != null ? image : Texture2D.whiteTexture);
            Color placeholder = Color.Lerp(UiColor.SurfacePanel, UiColor.SurfaceModal, (_slot % 4) / 3f);
            Color tint = image != null ? UiColor.WithAlpha(Color.white, alpha) : placeholder;
            _block.SetColor("_Color", tint);
            _block.SetVector("_Crop", new Vector4(Mathf.Min(1, aspect / source), Mathf.Min(1, source / aspect), aspect, _round ? .5f : .072f));
            _target.SetPropertyBlock(_block);
        }

        private void EndRequest()
        {
            if (_request == null) return;
            _request.Dispose();
            _request = null;
            transfers = Mathf.Max(0, transfers - 1);
        }

        private void Release()
        {
            _loadGen++;
            StopAllCoroutines();
            _request?.Abort();
            EndRequest();
            _url = null;
            _painted = null;
            _fade = 1f;
            ReleaseCacheEntry(_cached);
            _cached = null;
        }

        private void OnDisable() => Release();
        private void OnDestroy() => Release();
    }
}
