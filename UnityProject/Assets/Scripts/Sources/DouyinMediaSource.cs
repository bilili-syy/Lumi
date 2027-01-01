using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using PhotonVR.Core;
using UnityEngine;

namespace PhotonVR.Sources
{
    public enum DouyinChannel
    {
        Recommend = 0,
        Following = 1
    }

    [Serializable]
    public sealed class DouyinQrResponse
    {
        public bool ok;
        public string token;
        public string qrcodeUrl;
        public string qrcodeBase64;
        public long expireTime;
        public string error;
    }

    [Serializable]
    public sealed class DouyinQrStatusResponse
    {
        public bool ok;
        public string status;
        public bool loggedIn;
        public int errorCode;
        public bool riskBlocked;
        public string message;
        public bool verificationRequired;
        public bool mfaRequired;
        public string mfaMobile;
        public string[] verifyWays;
        public string outcome;
        public string nickname;
        public string error;
    }

    [Serializable]
    public sealed class DouyinSmsResponse
    {
        public bool ok;
        public bool loggedIn;
        public int errorCode;
        public bool riskBlocked;
        public bool verificationRequired;
        public bool mfaRequired;
        public string mfaMobile;
        public string[] verifyWays;
        public string outcome;
        public string nickname;
        public string message;
        public string error;
    }

    [Serializable]
    public sealed class DouyinAccountSummary
    {
        public bool loggedIn;
        public string nickname;
        public string identityHash;
    }

    /// <summary>
    /// Personal-use Douyin IMediaSource backed by AndroidPlugin/source-bridge (DouyinUnityBridge.java).
    /// Streams video through LocalStreamProxy (127.0.0.1) so Unity VideoPlayer (Path A) receives
    /// sampleable RenderTextures for Photon dynamic Ambilight + Rounded Screen + MR Color Passthrough.
    /// </summary>
    public sealed partial class DouyinMediaSource : IMediaSource, IPagedCommentCapability, IDanmakuCapability, IInteractionCapability
    {
        [Serializable]
        private sealed class FeedResponseDto
        {
            public bool ok;
            public string error;
            public bool hasMore;
            public string nextCursor;
            public AwemeDto[] items;
        }

        [Serializable]
        private sealed class AwemeDto
        {
            public string id;
            public string title;
            public string author;
            public string authorUid;
            public string authorAvatar;
            public string cover;
            public string authorSecUid;
            public string streamUrl;
            public int width;
            public int height;
            public bool isSpatialVideo;
            public string[] hashtags;
            public long durationMs;
            public long createTime;
            public long diggCount;
            public long commentCount;
            public bool userDigged;
            public bool userCollected;
        }

        [Serializable]
        private sealed class CommentResponseDto
        {
            public bool ok;
            public string error;
            public long total;
            public bool hasMore;
            public string nextCursor;
            public CommentDto[] items;
        }

        [Serializable]
        private sealed class CommentDto
        {
            public string cid;
            public string author;
            public string text;
            public long likeCount;
        }

        [Serializable]
        private sealed class DanmakuResponseDto
        {
            public bool ok;
            public DanmakuDto[] items;
        }

        [Serializable]
        private sealed class DanmakuDto
        {
            public string id;
            public long offsetMs;
            public string text;
        }

        [Serializable]
        private sealed class ResolveCacheResponseDto
        {
            public bool ok;
            public string id;
            public string localPath;
            public string error;
        }

        [Serializable]
        private sealed class ActionResponseDto
        {
            public bool ok;
            public bool liked;
            public bool collected;
            public string error;
        }

#if UNITY_ANDROID && !UNITY_EDITOR && ENABLE_PERSONAL_DOUYIN
        private sealed class JsonCallbackProxy : AndroidJavaProxy
        {
            private readonly Action<string> _onResult;

            public JsonCallbackProxy(Action<string> onResult)
                : base("com.photonvr.douyin.DouyinUnityBridge$JsonCallback")
            {
                _onResult = onResult;
            }

            public void onResult(string jsonPayload)
            {
                // Only complete the task here. BridgeCall decodes on the captured Unity context.
                _onResult(jsonPayload);
            }
        }

        private AndroidJavaObject _bridge;

        private Task<T> BridgeCallJsonAsync<T>(Action<JsonCallbackProxy> invoke, Func<string, T> decode,
            Func<string, string, T> failure, CancellationToken ct, int timeoutMs = BridgeCall.DefaultTimeoutMs,
            Action onCancel = null, bool cancelImmediately = false)
        {
            if (ct.IsCancellationRequested) return Task.FromCanceled<T>(ct);
            if (!EnsureInitialized()) return Task.FromResult(failure("bridge", "抖音桥接未初始化"));
            return BridgeCall.RunAsync<T>(complete => invoke(new JsonCallbackProxy(complete)), decode,
                failure, ct, timeoutMs, onCancel, cancelImmediately);
        }

        private Task<T> LoginCallJsonAsync<T>(Action<JsonCallbackProxy> invoke, Func<string, T> decode,
            Func<string, string, T> failure, CancellationToken ct)
        {
            JsonCallbackProxy owner = null;
            return BridgeCallJsonAsync(cb =>
            {
                owner = cb;
                invoke(cb);
            }, decode, failure, ct, BridgeCall.LoginTimeoutMs,
                onCancel: () => AndroidJNI.InvokeAttached(() => _bridge.Call("cancelLoginAttempt", owner)),
                cancelImmediately: true);
        }

        private static MediaPageResult FeedFailure(string kind, string message)
        {
            return new MediaPageResult { Error = PlaybackErrorKind.NetworkError, ErrorMessage = message };
        }

        private MediaPageResult DecodeFeed(string json, Action<string, AwemeDto> storeMetadata)
        {
            var dto = JsonUtility.FromJson<FeedResponseDto>(json);
            if (dto == null || !dto.ok)
                return FeedFailure("server", string.IsNullOrEmpty(dto?.error) ? "频道加载失败" : dto.error);
            var page = new MediaPageResult { HasMore = dto.hasMore, NextCursor = dto.nextCursor ?? "" };
            if (dto.items == null) return page;
            foreach (AwemeDto a in dto.items)
            {
                if (a == null || string.IsNullOrEmpty(a.id) || string.IsNullOrEmpty(a.streamUrl)) continue;
                if (storeMetadata != null) storeMetadata(a.id, a);
                page.Items.Add(ToMedia(a));
            }
            return page;
        }
#endif

        private const int MaxMetadataCacheEntries = 500;
        private readonly BoundedLruCache<string, AwemeDto> _metaById = new BoundedLruCache<string, AwemeDto>(MaxMetadataCacheEntries);

        public void GetToolbarInfo(string id, out long likes, out long comments, out string avatar)
        {
            likes = comments = 0;
            avatar = null;
            if (string.IsNullOrEmpty(id) || !_metaById.TryGet(id, out var item)) return;
            likes = item.diggCount;
            comments = item.commentCount;
            avatar = item.authorAvatar;
        }
        private readonly Dictionary<string, AwemeDto> _pendingCandidateMeta = new Dictionary<string, AwemeDto>();
        private DouyinChannel _channel;
        private bool _hasCachedLoginState;
        private bool _cachedLoggedIn;
        private string _cachedIdentityKey = "";
        internal string LegacyIdentityKey { get; private set; } = "";
#if UNITY_ANDROID && !UNITY_EDITOR && ENABLE_PERSONAL_DOUYIN
        [Serializable]
        private sealed class IdentitySummary
        {
            public bool loggedIn;
            public string identityHash;
            public string secUid;
        }
#endif
#if UNITY_EDITOR
        public string PreviewIdentityKey;
#endif
        public event Action AuthSessionExpired;
        public event Action<string> IdentityResolved;

        public string CurrentIdentityKey
        {
            get
            {
                if (!GetCachedLoggedIn()) return "guest";
#if UNITY_EDITOR
                if (!string.IsNullOrEmpty(PreviewIdentityKey)) return "u_" + SanitizeIdentityToken(PreviewIdentityKey);
#endif
                if (!string.IsNullOrEmpty(_cachedIdentityKey)) return _cachedIdentityKey;
#if UNITY_ANDROID && !UNITY_EDITOR && ENABLE_PERSONAL_DOUYIN
                try
                {
                    if (!EnsureInitialized()) return "";
                    var summary = JsonUtility.FromJson<IdentitySummary>(_bridge.Call<string>("getAccountSummaryJson", false));
                    if (summary == null || !summary.loggedIn || string.IsNullOrEmpty(summary.identityHash)) return "";
                    _cachedIdentityKey = "u_" + SanitizeIdentityToken(summary.identityHash);
                    // Never persist the raw secUid or associate a legacy key with a nickname-derived partition.
                    LegacyIdentityKey = ComputeLocalIdentityKey(summary.secUid) == _cachedIdentityKey
                        ? ComputeLegacyHash128IdentityKey(summary.secUid) : "";
                }
                catch (Exception ex) { Debug.LogWarning("[Douyin] Identity lookup failed: " + ex.GetType().Name); }
#endif
                return _cachedIdentityKey;
            }
        }

        private static string SanitizeIdentityToken(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "";
            var sb = new System.Text.StringBuilder(raw.Length);
            for (int i = 0; i < raw.Length && sb.Length < 24; i++)
            {
                char c = raw[i];
                if (char.IsLetterOrDigit(c) || c == '_' || c == '-') sb.Append(char.ToLowerInvariant(c));
            }
            return sb.ToString();
        }

        internal static string ComputeLocalIdentityKey(string secUid)
        {
            if (string.IsNullOrEmpty(secUid)) return "";
            using (var sha = System.Security.Cryptography.SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes("photonvr.id:sec:" + secUid));
                var key = new System.Text.StringBuilder("u_", 18);
                for (int i = 0; i < 8; i++) key.Append(hash[i].ToString("x2", System.Globalization.CultureInfo.InvariantCulture));
                return key.ToString();
            }
        }

        internal static string ComputeLegacyHash128IdentityKey(string secUid)
        {
            if (string.IsNullOrEmpty(secUid)) return "";
            Hash128 h = Hash128.Compute("photonvr.id:" + secUid);
            string hex = h.ToString();
            return "u_" + (hex.Length > 16 ? hex.Substring(0, 16) : hex);
        }

        internal void NotifyAuthExpired()
        {
            _hasCachedLoginState = true;
            _cachedLoggedIn = false;
            _cachedIdentityKey = LegacyIdentityKey = "";
            AuthSessionExpired?.Invoke();
        }

        internal void NotifyIdentityFromProfile(CreatorInfo selfProfile)
        {
            if (selfProfile == null || !selfProfile.self || string.IsNullOrEmpty(selfProfile.secUid)) return;
            string key = ComputeLocalIdentityKey(selfProfile.secUid);
            if (_cachedIdentityKey != key || string.IsNullOrEmpty(LegacyIdentityKey))
            {
                _cachedIdentityKey = key;
                LegacyIdentityKey = ComputeLegacyHash128IdentityKey(selfProfile.secUid);
                IdentityResolved?.Invoke(key);
            }
        }
#if UNITY_ANDROID && !UNITY_EDITOR && ENABLE_PERSONAL_DOUYIN
        private bool _firstPage = true;
#endif

        public string SourceId => IsCollection ? "douyin_" + _section : (_channel == DouyinChannel.Following ? "douyin_following" : "douyin_recommend");
        public string DisplayName => IsCollection ? "抖音列表" : (_channel == DouyinChannel.Following ? "抖音关注" : "抖音推荐");
        public bool IsDemoSource { get { return false; } }
        public MediaSourceCapabilities Capabilities { get; private set; }
        public DouyinChannel Channel { get { return _channel; } }

        public static bool IsNativeBridgeAvailable
        {
            get
            {
#if UNITY_ANDROID && !UNITY_EDITOR && ENABLE_PERSONAL_DOUYIN
                return true;
#else
                return false;
#endif
            }
        }

        public DouyinMediaSource(DouyinChannel channel = DouyinChannel.Recommend)
        {
            _channel = channel;
            Capabilities = new MediaSourceCapabilities
            {
                CanSampleTexture = true,
                CanPreload = true,
                SupportsSeek = true,
                SupportsComments = true,
                SupportsDanmaku = true,
                SupportsLike = true,
                IsDemoOnly = false,
                OutputType = PlaybackOutputType.SampleableTexture
            };
        }

        public void SetChannel(DouyinChannel channel)
        {
            _section = _value = null;
            _channel = channel;
            ResetPagination();
        }

        /// <summary>
        /// R2 + Q3: Commits a channel AFTER its first page was already fetched via FetchCandidateFirstPageAsync,
        /// merging staged candidate metadata and updating Java feed cursor atomically.
        /// </summary>
        public void CommitChannelAfterCandidateFetch(DouyinChannel channel, string nextCursor = "", IEnumerable<MediaItem> committedItems = null)
        {
            _section = _value = null;
            _channel = channel;
            foreach (var kv in _pendingCandidateMeta)
            {
                _metaById.Set(kv.Key, kv.Value);
            }
            _pendingCandidateMeta.Clear();
#if UNITY_ANDROID && !UNITY_EDITOR && ENABLE_PERSONAL_DOUYIN
            _firstPage = false;
            if (channel == DouyinChannel.Recommend && _bridge != null)
            {
                string seenCsv = "";
                if (committedItems != null)
                {
                    var sb = new System.Text.StringBuilder();
                    int count = 0;
                    foreach (var item in committedItems)
                    {
                        if (item == null || string.IsNullOrEmpty(item.Id)) continue;
                        if (sb.Length > 0) sb.Append(',');
                        sb.Append(item.Id);
                        if (++count >= 64) break;
                    }
                    seenCsv = sb.ToString();
                }
                if (seenCsv.Length > 0) _bridge.Call("commitCandidateFeedSession", nextCursor ?? "", seenCsv);
                else _bridge.Call("commitCandidateFeedSession", nextCursor ?? "");
            }
#endif
        }

        public void DiscardCandidateMetadata()
        {
            _pendingCandidateMeta.Clear();
        }

        public void InvalidateLoginCache()
        {
            _hasCachedLoginState = false;
            _cachedIdentityKey = LegacyIdentityKey = "";
        }

        public bool GetCachedLoggedIn(bool forceRefresh = false)
        {
            if (forceRefresh || !_hasCachedLoginState)
            {
                _cachedLoggedIn = IsLoggedIn();
                _hasCachedLoginState = true;
            }
            return _cachedLoggedIn;
        }

        /// <summary>
        /// R2 + Q3: Fetches a candidate channel's first page in complete isolation without mutating active _channel,
        /// _metaById, or Java seenFeedIds / feedRefreshIndex until committed.
        /// </summary>
        public Task<MediaPageResult> FetchCandidateFirstPageAsync(DouyinChannel candidateChannel, int count, CancellationToken ct)
        {
            if (ct.IsCancellationRequested) return Task.FromCanceled<MediaPageResult>(ct);
#if UNITY_ANDROID && !UNITY_EDITOR && ENABLE_PERSONAL_DOUYIN
            if (candidateChannel == DouyinChannel.Following && !GetCachedLoggedIn())
                return Task.FromResult(FeedFailure("login", "登录后可查看关注"));
            _pendingCandidateMeta.Clear();
            return BridgeCallJsonAsync(cb =>
            {
                if (candidateChannel == DouyinChannel.Following)
                    _bridge.Call("fetchFollowFeedIsolatedAsync", 0L, true, cb);
                else _bridge.Call("fetchFeedIsolatedAsync", count > 0 ? count : 10, true, true, cb);
            }, json => DecodeFeed(json, (id, a) => _pendingCandidateMeta[id] = a), FeedFailure, ct);
#else
            return Task.FromResult(new MediaPageResult
            {
                Error = PlaybackErrorKind.UnsupportedFormat,
                ErrorMessage = "当前环境不支持在线频道"
            });
#endif
        }

        public bool EnsureInitialized()
        {
#if UNITY_ANDROID && !UNITY_EDITOR && ENABLE_PERSONAL_DOUYIN
            if (_bridge != null) return true;
            try
            {
                // Make sure dispatcher exists on main thread before any background callbacks fire
                var _ = UnityMainThreadDispatcher.Instance;
                using (var unityPlayer = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                using (var activity = unityPlayer.GetStatic<AndroidJavaObject>("currentActivity"))
                using (var bridgeClass = new AndroidJavaClass("com.photonvr.douyin.DouyinUnityBridge"))
                {
                    _bridge = bridgeClass.CallStatic<AndroidJavaObject>("init", activity);
#if UNITY_ANDROID && !UNITY_EDITOR && ENABLE_PERSONAL_DOUYIN && DEVELOPMENT_BUILD
                    if (_bridge != null) _bridge.Call("setSearchSchemaProbeEnabled", true);
#endif
                }
                return _bridge != null;
            }
            catch (Exception ex)
            {
                Debug.LogError("[DouyinMediaSource] Failed initializing Android bridge: " + ex.Message);
                return false;
            }
#else
            return false;
#endif
        }

        public void StartLoginCompanion()
        {
#if UNITY_ANDROID && !UNITY_EDITOR && ENABLE_PERSONAL_DOUYIN
            if (EnsureInitialized())
            {
                _bridge.Call("startLoginCompanion");
            }
#endif
        }

        public void StopLoginCompanion()
        {
#if UNITY_ANDROID && !UNITY_EDITOR && ENABLE_PERSONAL_DOUYIN
            if (_bridge != null)
            {
                _bridge.Call("stopLoginCompanion");
            }
#endif
        }

        public bool IsLoginCompanionRunning()
        {
#if UNITY_ANDROID && !UNITY_EDITOR && ENABLE_PERSONAL_DOUYIN
            return _bridge != null && _bridge.Call<bool>("isLoginCompanionRunning");
#else
            return false;
#endif
        }

        public string GetLoginCompanionUrl()
        {
#if UNITY_ANDROID && !UNITY_EDITOR && ENABLE_PERSONAL_DOUYIN
            return EnsureInitialized() ? (_bridge.Call<string>("getLoginCompanionUrl") ?? "") : "";
#else
            return "";
#endif
        }

        public DouyinAccountSummary GetAccountSummary()
        {
#if UNITY_ANDROID && !UNITY_EDITOR && ENABLE_PERSONAL_DOUYIN
            try
            {
                string json = EnsureInitialized() ? _bridge.Call<string>("getAccountSummaryJson", false) : null;
                if (!string.IsNullOrEmpty(json))
                {
                    var parsed = JsonUtility.FromJson<DouyinAccountSummary>(json);
                    if (parsed != null) return parsed;
                }
            }
            catch (Exception ex) { Debug.LogWarning("[Douyin] Account summary failed: " + ex.GetType().Name); }
#endif
            return new DouyinAccountSummary { loggedIn = false, nickname = "" };
        }

        public Task<DouyinSmsResponse> SendSmsLoginCodeAsync(string mobileDigits, CancellationToken ct = default)
        {
#if UNITY_ANDROID && !UNITY_EDITOR && ENABLE_PERSONAL_DOUYIN
            return LoginCallJsonAsync(cb => _bridge.Call("sendSmsLoginCodeAsync", mobileDigits ?? "", cb),
                json => JsonUtility.FromJson<DouyinSmsResponse>(json) ?? new DouyinSmsResponse { message = "短信服务无响应" },
                (kind, msg) => new DouyinSmsResponse { message = msg, error = msg }, ct);
#else
            return Task.FromResult(new DouyinSmsResponse { message = "仅在 Quest/PICO 真机构建中可用" });
#endif
        }

        public Task<DouyinSmsResponse> SubmitSmsLoginAsync(string mobileDigits, string codeDigits, CancellationToken ct = default)
        {
#if UNITY_ANDROID && !UNITY_EDITOR && ENABLE_PERSONAL_DOUYIN
            return LoginCallJsonAsync(cb => _bridge.Call("submitSmsLoginAsync", mobileDigits ?? "", codeDigits ?? "", cb),
                json => JsonUtility.FromJson<DouyinSmsResponse>(json) ?? new DouyinSmsResponse { message = "登录服务无响应" },
                (kind, msg) => new DouyinSmsResponse { message = msg, error = msg }, ct);
#else
            return Task.FromResult(new DouyinSmsResponse { message = "仅在 Quest/PICO 真机构建中可用" });
#endif
        }

        public bool IsLoggedIn()
        {
#if UNITY_ANDROID && !UNITY_EDITOR && ENABLE_PERSONAL_DOUYIN
            try { return EnsureInitialized() && _bridge.Call<bool>("isLoggedIn"); }
            catch (Exception) { return false; }
#elif UNITY_EDITOR
            return PreviewRequest!=null;
#else
            return false;
#endif
        }

        public void Logout()
        {
            InvalidateLoginCache();
#if UNITY_ANDROID && !UNITY_EDITOR && ENABLE_PERSONAL_DOUYIN
            if (EnsureInitialized())
            {
                _bridge.Call("logout");
                _metaById.Clear();
            }
#endif
        }

        public void ResetPagination()
        {
#if UNITY_ANDROID && !UNITY_EDITOR && ENABLE_PERSONAL_DOUYIN
            _firstPage = true;
            if (!IsCollection && EnsureInitialized() && _channel == DouyinChannel.Recommend)
            {
                _bridge.Call("resetFeedSession");
            }
#endif
        }

        public Task<DouyinQrResponse> RequestQrCodeAsync(CancellationToken ct = default)
        {
#if UNITY_ANDROID && !UNITY_EDITOR && ENABLE_PERSONAL_DOUYIN
            return LoginCallJsonAsync(cb => _bridge.Call("requestQrCodeAsync", cb),
                json => JsonUtility.FromJson<DouyinQrResponse>(json) ?? new DouyinQrResponse { error = "二维码响应为空" },
                (kind, msg) => new DouyinQrResponse { error = msg }, ct);
#else
            return Task.FromResult(new DouyinQrResponse { error = "仅在 Quest/PICO 个人自用 Android 构建中可用" });
#endif
        }

        public Task<DouyinQrStatusResponse> PollQrStatusAsync(string token, CancellationToken ct = default)
        {
#if UNITY_ANDROID && !UNITY_EDITOR && ENABLE_PERSONAL_DOUYIN
            return LoginCallJsonAsync(cb => _bridge.Call("pollQrStatusAsync", token ?? "", "", "", cb),
                json => JsonUtility.FromJson<DouyinQrStatusResponse>(json) ?? new DouyinQrStatusResponse { error = "二维码状态为空" },
                (kind, msg) => new DouyinQrStatusResponse { error = msg }, ct);
#else
            return Task.FromResult(new DouyinQrStatusResponse { status = "unsupported" });
#endif
        }

        public Task<MediaPageResult> LoadPageAsync(string cursor, int count, CancellationToken cancellationToken)
        {
            if (IsCollection) return LoadCollectionPage(_section, _value, cursor, cancellationToken);
#if UNITY_ANDROID && !UNITY_EDITOR && ENABLE_PERSONAL_DOUYIN
            return BridgeCallJsonAsync(cb =>
            {
                if (_channel == DouyinChannel.Following)
                {
                    long.TryParse(cursor, out long cVal);
                    _bridge.Call("fetchFollowFeedAsync", cVal, cb);
                }
                else
                {
                    _bridge.Call("fetchFeedAsync", count > 0 ? count : 10, _firstPage, cb);
                    _firstPage = false;
                }
            }, json => DecodeFeed(json, (id, a) => _metaById.Set(id, a)), FeedFailure, cancellationToken);
#else
            return Task.FromResult(new MediaPageResult
            {
                Error = PlaybackErrorKind.UnsupportedFormat,
                ErrorMessage = "PC Editor 不直接运行 Android 抖音协议层，请在 Quest 3 / PICO 真机测试或切至本地样片。"
            });
#endif
        }

        public async Task<List<CommentEntry>> LoadCommentsAsync(string mediaId, string cursor, int count, CancellationToken ct)
        {
            CommentPageResult page = await LoadCommentsPageAsync(mediaId, cursor, count, ct);
            return page != null && page.Items != null ? page.Items : new List<CommentEntry>();
        }

        public Task<CommentPageResult> LoadCommentsPageAsync(string mediaId, string cursor, int count, CancellationToken ct)
        {
            if (ct.IsCancellationRequested) return Task.FromCanceled<CommentPageResult>(ct);
#if UNITY_ANDROID && !UNITY_EDITOR && ENABLE_PERSONAL_DOUYIN
            if (string.IsNullOrEmpty(mediaId))
                return Task.FromResult(new CommentPageResult { Ok = false, ErrorMessage = "评论服务暂不可用" });
            AwemeDto meta;
            _metaById.TryGet(mediaId, out meta);
            long curVal = 0;
            long.TryParse(cursor, out curVal);
            return BridgeCallJsonAsync(cb => _bridge.Call(
                "fetchCommentsAsync",
                mediaId,
                meta != null ? (meta.authorUid ?? "") : "",
                meta != null ? (meta.authorSecUid ?? "") : "",
                curVal,
                count > 0 ? count : 20,
                cb), json =>
                {
                    var dto = JsonUtility.FromJson<CommentResponseDto>(json);
                    if (dto == null || !dto.ok)
                    {
                        return new CommentPageResult
                        {
                            Ok = false,
                            ErrorMessage = dto != null && !string.IsNullOrEmpty(dto.error) ? dto.error : "评论加载失败，请重试"
                        };
                    }
                    var page = new CommentPageResult
                    {
                        Ok = true,
                        Total = dto.total > 0 ? dto.total : -1,
                        HasMore = dto.hasMore,
                        NextCursor = dto.nextCursor ?? ""
                    };
                    if (dto.items != null)
                    {
                        foreach (CommentDto c in dto.items)
                        {
                            if (c == null) continue;
                            page.Items.Add(new CommentEntry
                            {
                                CommentId = c.cid ?? "",
                                Author = c.author ?? "",
                                Text = c.text ?? "",
                                LikeCount = c.likeCount
                            });
                        }
                    }
                    return page;
                }, (kind, msg) => new CommentPageResult { Ok = false, ErrorMessage = msg }, ct);
#else
            return Task.FromResult(new CommentPageResult { Ok = true, Items = new List<CommentEntry>(), Total = 0, HasMore = false });
#endif
        }

        public Task<List<DanmakuItem>> LoadDanmakuAsync(string mediaId, double startSec, double endSec, CancellationToken ct)
        {
            if (ct.IsCancellationRequested) return Task.FromCanceled<List<DanmakuItem>>(ct);
#if UNITY_ANDROID && !UNITY_EDITOR && ENABLE_PERSONAL_DOUYIN
            if (string.IsNullOrEmpty(mediaId)) return Task.FromResult<List<DanmakuItem>>(null);
            AwemeDto meta;
            _metaById.TryGet(mediaId, out meta);
            long durMs = meta != null && meta.durationMs > 0 ? meta.durationMs : 60000L;
            return BridgeCallJsonAsync<List<DanmakuItem>>(cb => _bridge.Call(
                "fetchDanmakuAsync",
                mediaId,
                durMs,
                (long)(startSec * 1000.0),
                (long)(endSec * 1000.0),
                cb), json =>
                {
                    var dto = JsonUtility.FromJson<DanmakuResponseDto>(json);
                    if (dto == null || !dto.ok || dto.items == null) return null;
                    var list = new List<DanmakuItem>(dto.items.Length);
                    foreach (DanmakuDto d in dto.items)
                    {
                        if (d == null) continue;
                        list.Add(new DanmakuItem { Id = d.id, TimeSeconds = d.offsetMs / 1000.0, Text = d.text });
                    }
                    return list;
                }, (kind, msg) => null, ct);
#else
            return Task.FromResult(new List<DanmakuItem>());
#endif
        }

        public Task<bool> SetLikedAsync(string mediaId, bool liked, CancellationToken ct)
        {
            if (ct.IsCancellationRequested) return Task.FromCanceled<bool>(ct);
#if UNITY_ANDROID && !UNITY_EDITOR && ENABLE_PERSONAL_DOUYIN
            if (string.IsNullOrEmpty(mediaId)) return Task.FromResult(false);
            return BridgeCallJsonAsync(cb => _bridge.Call("setLikeAsync", mediaId, liked, cb), json =>
            {
                var dto = JsonUtility.FromJson<ActionResponseDto>(json);
                if (dto != null && dto.ok && _metaById.TryGet(mediaId, out var row) && row.userDigged != liked)
                {
                    row.diggCount = Math.Max(0L, row.diggCount + (liked ? 1 : -1));
                    row.userDigged = liked;
                }
                return dto != null && dto.ok;
            }, (kind, msg) => false, ct);
#else
            return Task.FromResult(false);
#endif
        }

        public void PrefetchVideo(string awemeId)
        {
#if UNITY_ANDROID && !UNITY_EDITOR && ENABLE_PERSONAL_DOUYIN
            if (EnsureInitialized() && !string.IsNullOrEmpty(awemeId))
            {
                _bridge.Call("prefetchVideoAsync", awemeId);
            }
#endif
        }

        public void CancelVideoPreload()
        {
#if UNITY_ANDROID && !UNITY_EDITOR && ENABLE_PERSONAL_DOUYIN
            _bridge?.Call("cancelVideoPreload");
#endif
        }

        public void SetActiveStreamId(string awemeId)
        {
#if UNITY_ANDROID && !UNITY_EDITOR && ENABLE_PERSONAL_DOUYIN
            if (_bridge != null)
            {
                _bridge.Call("setActiveStreamId", awemeId ?? "");
            }
#endif
        }

        public void CancelBackgroundPrefetches()
        {
#if UNITY_ANDROID && !UNITY_EDITOR && ENABLE_PERSONAL_DOUYIN
            if (_bridge != null)
            {
                _bridge.Call("cancelBackgroundPrefetches");
            }
#endif
        }

        public void CancelForegroundDownload(string awemeId)
        {
#if UNITY_ANDROID && !UNITY_EDITOR && ENABLE_PERSONAL_DOUYIN
            if (_bridge != null)
            {
                _bridge.Call("cancelForegroundDownload", awemeId ?? "");
            }
#endif
        }

        public void PinPlaybackIds(string currentId, string previousId)
        {
#if UNITY_ANDROID && !UNITY_EDITOR && ENABLE_PERSONAL_DOUYIN
            if (_bridge != null)
            {
                _bridge.Call("pinPlaybackIds", currentId ?? "", previousId ?? "");
            }
#endif
        }

        public Task<string> ResolveCachedFileAsync(string awemeId)
        {
            return ResolveCachedFileAsync(awemeId, CancellationToken.None);
        }

        public Task<string> ResolveCachedFileAsync(string awemeId, CancellationToken ct)
        {
            if (ct.IsCancellationRequested) return Task.FromCanceled<string>(ct);
#if UNITY_ANDROID && !UNITY_EDITOR && ENABLE_PERSONAL_DOUYIN
            if (string.IsNullOrEmpty(awemeId)) return Task.FromResult("");
            return BridgeCallJsonAsync(cb => _bridge.Call("resolveVideoFileAsync", awemeId, cb), json =>
            {
                var dto = JsonUtility.FromJson<ResolveCacheResponseDto>(json);
                return dto != null && dto.ok ? (dto.localPath ?? "") : "";
            }, (kind, msg) => "", ct, BridgeCall.DownloadTimeoutMs, () => CancelForegroundDownload(awemeId));
#else
            return Task.FromResult("");
#endif
        }

        public void ReportWatch(string mediaId, double progressSeconds)
        {
#if UNITY_ANDROID && !UNITY_EDITOR && ENABLE_PERSONAL_DOUYIN
            if (EnsureInitialized() && !string.IsNullOrEmpty(mediaId))
            {
                _bridge.Call("reportWatchAsync", mediaId, (long)(progressSeconds * 1000.0));
            }
#endif
        }
    }
}
