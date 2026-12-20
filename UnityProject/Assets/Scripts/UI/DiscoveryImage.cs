using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Networking;

namespace PhotonVR.UI
{
    // Bounded LRU cover/avatar cache with at most two concurrent transfers and playback-priority gating.
    [RequireComponent(typeof(MeshRenderer))]
    public sealed class DiscoveryImage : MonoBehaviour
    {
        private const int MaxCachedTextures = 32;
        private const float MaxPlaybackDeferSeconds = 2.5f;
        private const float FadeDurationSeconds = 0.15f;

        private sealed class CacheEntry
        {
            public string Url;
            public Texture2D Texture;
            public int Refs;
            public bool Evicted;
            public LinkedListNode<string> Node;
        }

        private static readonly Dictionary<string, CacheEntry> Cache = new Dictionary<string, CacheEntry>(StringComparer.Ordinal);
        private static readonly LinkedList<string> Lru = new LinkedList<string>();
        private static int transfers;

        public static bool DeferDownloads { get; set; }
        public static int CachedCount => Cache.Count;

        public static void ClearCache()
        {
            foreach (var entry in Cache.Values)
            {
                entry.Evicted = true;
                if (entry.Refs <= 0 && entry.Texture != null)
                {
                    Destroy(entry.Texture);
                    entry.Texture = null;
                }
            }
            Cache.Clear();
            Lru.Clear();
        }

        private static CacheEntry TryAcquireCached(string url)
        {
            if (string.IsNullOrEmpty(url) || !Cache.TryGetValue(url, out var entry) || entry.Texture == null)
                return null;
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
            if (Cache.TryGetValue(url, out var existing) && existing.Texture != null)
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
            var node = Lru.AddFirst(url);
            var entry = new CacheEntry { Url = url, Texture = texture, Refs = 1, Node = node };
            Cache[url] = entry;
            while (Cache.Count > MaxCachedTextures && Lru.Last != null)
            {
                string oldestKey = Lru.Last.Value;
                Lru.RemoveLast();
                if (Cache.TryGetValue(oldestKey, out var victim))
                {
                    Cache.Remove(oldestKey);
                    victim.Node = null;
                    victim.Evicted = true;
                    if (victim.Refs <= 0 && victim.Texture != null)
                    {
                        Destroy(victim.Texture);
                        victim.Texture = null;
                    }
                }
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
            yield return new WaitForSecondsRealtime(.16f);
            float deferDeadline = Time.unscaledTime + MaxPlaybackDeferSeconds;
            while ((DeferDownloads && Time.unscaledTime < deferDeadline) || transfers >= 2) yield return null;
            var hit = TryAcquireCached(_url);
            if (hit != null)
            {
                _cached = hit;
                BeginFadeIn(hit.Texture);
                yield break;
            }
            _request = UnityWebRequest.Get(_url);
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
                    byte[] bytes = _request.downloadHandler?.data;
                    if (bytes != null && bytes.Length > 0)
                    {
                        var tex = new Texture2D(2, 2, TextureFormat.RGBA32, mipChain: true, linear: false);
                        if (SpatialImageDecoder.TryLoadImage(tex, bytes, 512))
                        {
                            tex.wrapMode = TextureWrapMode.Clamp;
                            tex.filterMode = FilterMode.Trilinear;
                            tex.anisoLevel = 8;
                            tex.Apply(updateMipmaps: true, makeNoLongerReadable: true);
                            _cached = StoreAndAcquire(_url, tex);
                            BeginFadeIn(_cached?.Texture);
                        }
                        else
                        {
                            Destroy(tex);
                        }
                    }
                }
            }
            finally { EndRequest(); }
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
            Color placeholder = Color.HSVToRGB(.575f + (_slot % 4) * .018f, .18f, .24f);
            Color tint = image != null ? new Color(1f, 1f, 1f, alpha) : placeholder;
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
