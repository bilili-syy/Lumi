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
            public long durationMs;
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
                UnityMainThreadDispatcher.Instance.Enqueue(() =>
                {
                    if (_onResult != null) _onResult(jsonPayload ?? "{}");
                });
            }
        }

        private AndroidJavaObject _bridge;
#endif

        private readonly Dictionary<string, AwemeDto> _metaById = new Dictionary<string, AwemeDto>();

        public void GetToolbarInfo(string id, out long likes, out long comments, out string avatar)
        {
            likes = comments = 0;
            avatar = null;
            if (string.IsNullOrEmpty(id) || !_metaById.TryGetValue(id, out var item)) return;
            likes = item.diggCount;
            comments = item.commentCount;
            avatar = item.authorAvatar;
        }
        private readonly Dictionary<string, AwemeDto> _pendingCandidateMeta = new Dictionary<string, AwemeDto>();
        private DouyinChannel _channel;
        private bool _hasCachedLoginState;
        private bool _cachedLoggedIn;
        private string _cachedIdentityKey = "";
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
                DouyinAccountSummary summary = GetAccountSummary();
                if (summary != null && summary.loggedIn && !string.IsNullOrEmpty(summary.identityHash))
                {
                    _cachedIdentityKey = "u_" + SanitizeIdentityToken(summary.identityHash);
                    return _cachedIdentityKey;
                }
                return "";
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
            Hash128 h = Hash128.Compute("photonvr.id:" + secUid);
            string hex = h.ToString();
            return "u_" + (hex.Length > 16 ? hex.Substring(0, 16) : hex);
        }

        internal void NotifyAuthExpired()
        {
            _hasCachedLoginState = true;
            _cachedLoggedIn = false;
            _cachedIdentityKey = "";
            AuthSessionExpired?.Invoke();
        }

        internal void NotifyIdentityFromProfile(CreatorInfo selfProfile)
        {
            if (selfProfile == null || !selfProfile.self || string.IsNullOrEmpty(selfProfile.secUid)) return;
            string key = ComputeLocalIdentityKey(selfProfile.secUid);
            if (!string.IsNullOrEmpty(key) && _cachedIdentityKey != key)
            {
                _cachedIdentityKey = key;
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
                _metaById[kv.Key] = kv.Value;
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
            _cachedIdentityKey = "";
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
            var tcs = new TaskCompletionSource<MediaPageResult>();
#if UNITY_ANDROID && !UNITY_EDITOR && ENABLE_PERSONAL_DOUYIN
            if (!EnsureInitialized())
            {
                tcs.SetResult(new MediaPageResult
                {
                    Error = PlaybackErrorKind.Unknown,
                    ErrorMessage = "抖音桥接未初始化"
                });
                return tcs.Task;
            }
            if (candidateChannel == DouyinChannel.Following && !GetCachedLoggedIn())
            {
                tcs.SetResult(new MediaPageResult
                {
                    Error = PlaybackErrorKind.NetworkError,
                    ErrorMessage = "登录后可查看关注"
                });
                return tcs.Task;
            }

            _pendingCandidateMeta.Clear();
            Action<string> handleCandidateJson = json =>
            {
                if (ct.IsCancellationRequested)
                {
                    tcs.TrySetCanceled();
                    return;
                }
                var dto = JsonUtility.FromJson<FeedResponseDto>(json);
                var page = new MediaPageResult();
                if (dto == null || !dto.ok)
                {
                    page.Error = PlaybackErrorKind.NetworkError;
                    page.ErrorMessage = dto != null && !string.IsNullOrEmpty(dto.error) ? dto.error : "频道加载失败";
                    tcs.TrySetResult(page);
                    return;
                }
                if (dto.items != null)
                {
                    foreach (AwemeDto a in dto.items)
                    {
                        if (a == null || string.IsNullOrEmpty(a.id) || string.IsNullOrEmpty(a.streamUrl)) continue;
                        _pendingCandidateMeta[a.id] = a;
                        page.Items.Add(ToMedia(a));
                    }
                }
                page.HasMore = dto.hasMore;
                page.NextCursor = dto.nextCursor ?? "";
                tcs.TrySetResult(page);
            };

            if (candidateChannel == DouyinChannel.Following)
            {
                _bridge.Call("fetchFollowFeedIsolatedAsync", 0L, true, new JsonCallbackProxy(handleCandidateJson));
            }
            else
            {
                _bridge.Call("fetchFeedIsolatedAsync", count > 0 ? count : 10, true, true, new JsonCallbackProxy(handleCandidateJson));
            }
#else
            tcs.SetResult(new MediaPageResult
            {
                Error = PlaybackErrorKind.UnsupportedFormat,
                ErrorMessage = "当前环境不支持在线频道"
            });
#endif
            return tcs.Task;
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
            if (EnsureInitialized())
            {
                string json = _bridge.Call<string>("getAccountSummaryJson");
                if (!string.IsNullOrEmpty(json))
                {
                    var parsed = JsonUtility.FromJson<DouyinAccountSummary>(json);
                    if (parsed != null) return parsed;
                }
            }
#endif
            return new DouyinAccountSummary { loggedIn = false, nickname = "" };
        }

        public Task<DouyinSmsResponse> SendSmsLoginCodeAsync(string mobileDigits)
        {
            var tcs = new TaskCompletionSource<DouyinSmsResponse>();
#if UNITY_ANDROID && !UNITY_EDITOR && ENABLE_PERSONAL_DOUYIN
            if (!EnsureInitialized())
            {
                tcs.SetResult(new DouyinSmsResponse { ok = false, message = "登录桥接未初始化" });
                return tcs.Task;
            }
            _bridge.Call("sendSmsLoginCodeAsync", mobileDigits ?? "", new JsonCallbackProxy(json =>
            {
                var resp = JsonUtility.FromJson<DouyinSmsResponse>(json);
                tcs.TrySetResult(resp ?? new DouyinSmsResponse { ok = false, message = "短信服务无响应" });
            }));
#else
            tcs.SetResult(new DouyinSmsResponse { ok = false, message = "仅在 Quest/PICO 真机构建中可用" });
#endif
            return tcs.Task;
        }

        public Task<DouyinSmsResponse> SubmitSmsLoginAsync(string mobileDigits, string codeDigits)
        {
            var tcs = new TaskCompletionSource<DouyinSmsResponse>();
#if UNITY_ANDROID && !UNITY_EDITOR && ENABLE_PERSONAL_DOUYIN
            if (!EnsureInitialized())
            {
                tcs.SetResult(new DouyinSmsResponse { ok = false, message = "登录桥接未初始化" });
                return tcs.Task;
            }
            _bridge.Call("submitSmsLoginAsync", mobileDigits ?? "", codeDigits ?? "", new JsonCallbackProxy(json =>
            {
                var resp = JsonUtility.FromJson<DouyinSmsResponse>(json);
                tcs.TrySetResult(resp ?? new DouyinSmsResponse { ok = false, message = "登录服务无响应" });
            }));
#else
            tcs.SetResult(new DouyinSmsResponse { ok = false, message = "仅在 Quest/PICO 真机构建中可用" });
#endif
            return tcs.Task;
        }

        public bool IsLoggedIn()
        {
#if UNITY_ANDROID && !UNITY_EDITOR && ENABLE_PERSONAL_DOUYIN
            return EnsureInitialized() && _bridge.Call<bool>("isLoggedIn");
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

        public Task<DouyinQrResponse> RequestQrCodeAsync()
        {
            var tcs = new TaskCompletionSource<DouyinQrResponse>();
#if UNITY_ANDROID && !UNITY_EDITOR && ENABLE_PERSONAL_DOUYIN
            if (!EnsureInitialized())
            {
                tcs.SetResult(new DouyinQrResponse { ok = false, error = "Android 抖音桥接未初始化" });
                return tcs.Task;
            }
            _bridge.Call("requestQrCodeAsync", new JsonCallbackProxy(json =>
            {
                var resp = JsonUtility.FromJson<DouyinQrResponse>(json);
                tcs.TrySetResult(resp ?? new DouyinQrResponse { ok = false, error = "二维码响应为空" });
            }));
#else
            tcs.SetResult(new DouyinQrResponse { ok = false, error = "仅在 Quest/PICO 个人自用 Android 构建中可用" });
#endif
            return tcs.Task;
        }

        public Task<DouyinQrStatusResponse> PollQrStatusAsync(string token)
        {
            var tcs = new TaskCompletionSource<DouyinQrStatusResponse>();
#if UNITY_ANDROID && !UNITY_EDITOR && ENABLE_PERSONAL_DOUYIN
            if (!EnsureInitialized())
            {
                tcs.SetResult(new DouyinQrStatusResponse { ok = false, error = "桥接未初始化" });
                return tcs.Task;
            }
            _bridge.Call("pollQrStatusAsync", token ?? "", "", "", new JsonCallbackProxy(json =>
            {
                var resp = JsonUtility.FromJson<DouyinQrStatusResponse>(json);
                tcs.TrySetResult(resp ?? new DouyinQrStatusResponse { ok = false });
            }));
#else
            tcs.SetResult(new DouyinQrStatusResponse { ok = false, status = "unsupported" });
#endif
            return tcs.Task;
        }

        public Task<MediaPageResult> LoadPageAsync(string cursor, int count, CancellationToken cancellationToken)
        {
            if (IsCollection) return LoadCollectionPage(_section, _value, cursor, cancellationToken);
            var tcs = new TaskCompletionSource<MediaPageResult>();
#if UNITY_ANDROID && !UNITY_EDITOR && ENABLE_PERSONAL_DOUYIN
            if (!EnsureInitialized())
            {
                tcs.SetResult(new MediaPageResult
                {
                    Error = PlaybackErrorKind.Unknown,
                    ErrorMessage = "抖音桥接初始化失败，请切换本地源。"
                });
                return tcs.Task;
            }

            Action<string> handleFeedJson = json =>
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    tcs.TrySetCanceled();
                    return;
                }
                var dto = JsonUtility.FromJson<FeedResponseDto>(json);
                var page = new MediaPageResult();
                if (dto == null || !dto.ok)
                {
                    page.Error = PlaybackErrorKind.NetworkError;
                    page.ErrorMessage = dto != null && !string.IsNullOrEmpty(dto.error) ? dto.error : "抖音推荐流拉取失败";
                    tcs.TrySetResult(page);
                    return;
                }

                if (dto.items != null)
                {
                    foreach (AwemeDto a in dto.items)
                    {
                        if (a == null || string.IsNullOrEmpty(a.id) || string.IsNullOrEmpty(a.streamUrl)) continue;
                        _metaById[a.id] = a;
                        page.Items.Add(ToMedia(a));
                    }
                }
                page.HasMore = dto.hasMore;
                page.NextCursor = dto.nextCursor ?? "";
                tcs.TrySetResult(page);
            };

            if (_channel == DouyinChannel.Following)
            {
                long cVal = 0;
                long.TryParse(cursor, out cVal);
                _bridge.Call("fetchFollowFeedAsync", cVal, new JsonCallbackProxy(handleFeedJson));
            }
            else
            {
                bool first = _firstPage;
                _firstPage = false;
                _bridge.Call("fetchFeedAsync", count > 0 ? count : 10, first, new JsonCallbackProxy(handleFeedJson));
            }
#else
            tcs.SetResult(new MediaPageResult
            {
                Error = PlaybackErrorKind.UnsupportedFormat,
                ErrorMessage = "PC Editor 不直接运行 Android 抖音协议层，请在 Quest 3 / PICO 真机测试或切至本地样片。"
            });
#endif
            return tcs.Task;
        }

        public async Task<List<CommentEntry>> LoadCommentsAsync(string mediaId, string cursor, int count, CancellationToken ct)
        {
            CommentPageResult page = await LoadCommentsPageAsync(mediaId, cursor, count, ct);
            return page != null && page.Items != null ? page.Items : new List<CommentEntry>();
        }

        public Task<CommentPageResult> LoadCommentsPageAsync(string mediaId, string cursor, int count, CancellationToken ct)
        {
            var tcs = new TaskCompletionSource<CommentPageResult>();
#if UNITY_ANDROID && !UNITY_EDITOR && ENABLE_PERSONAL_DOUYIN
            if (!EnsureInitialized() || string.IsNullOrEmpty(mediaId))
            {
                tcs.SetResult(new CommentPageResult { Ok = false, ErrorMessage = "评论服务暂不可用" });
                return tcs.Task;
            }
            AwemeDto meta;
            _metaById.TryGetValue(mediaId, out meta);
            long curVal = 0;
            long.TryParse(cursor, out curVal);
            _bridge.Call(
                "fetchCommentsAsync",
                mediaId,
                meta != null ? (meta.authorUid ?? "") : "",
                meta != null ? (meta.authorSecUid ?? "") : "",
                curVal,
                count > 0 ? count : 20,
                new JsonCallbackProxy(json =>
                {
                    if (ct.IsCancellationRequested) { tcs.TrySetCanceled(); return; }
                    CommentResponseDto dto;
                    try { dto = JsonUtility.FromJson<CommentResponseDto>(json); }
                    catch (ArgumentException)
                    {
                        tcs.TrySetResult(new CommentPageResult { Ok = false, ErrorMessage = "评论响应格式异常" });
                        return;
                    }
                    if (dto == null || !dto.ok)
                    {
                        tcs.TrySetResult(new CommentPageResult
                        {
                            Ok = false,
                            ErrorMessage = dto != null && !string.IsNullOrEmpty(dto.error) ? dto.error : "评论加载失败，请重试"
                        });
                        return;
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
                    tcs.TrySetResult(page);
                }));
#else
            tcs.SetResult(new CommentPageResult { Ok = true, Items = new List<CommentEntry>(), Total = 0, HasMore = false });
#endif
            return tcs.Task;
        }

        public Task<List<DanmakuItem>> LoadDanmakuAsync(string mediaId, double startSec, double endSec, CancellationToken ct)
        {
            if (ct.IsCancellationRequested) return Task.FromCanceled<List<DanmakuItem>>(ct);
            var tcs = new TaskCompletionSource<List<DanmakuItem>>();
#if UNITY_ANDROID && !UNITY_EDITOR && ENABLE_PERSONAL_DOUYIN
            if (!EnsureInitialized() || string.IsNullOrEmpty(mediaId))
            {
                tcs.SetResult(null);
                return tcs.Task;
            }
            AwemeDto meta;
            _metaById.TryGetValue(mediaId, out meta);
            long durMs = meta != null && meta.durationMs > 0 ? meta.durationMs : 60000L;
            _bridge.Call(
                "fetchDanmakuAsync",
                mediaId,
                durMs,
                (long)(startSec * 1000.0),
                (long)(endSec * 1000.0),
                new JsonCallbackProxy(json =>
                {
                    if (ct.IsCancellationRequested) { tcs.TrySetCanceled(); return; }
                    DanmakuResponseDto dto;
                    try { dto = JsonUtility.FromJson<DanmakuResponseDto>(json); }
                    catch (ArgumentException) { tcs.TrySetResult(null); return; }
                    if (dto == null || !dto.ok || dto.items == null) { tcs.TrySetResult(null); return; }
                    var list = new List<DanmakuItem>(dto.items.Length);
                    foreach (DanmakuDto d in dto.items)
                    {
                        if (d == null) continue;
                        list.Add(new DanmakuItem { Id = d.id, TimeSeconds = d.offsetMs / 1000.0, Text = d.text });
                    }
                    tcs.TrySetResult(list);
                }));
#else
            tcs.SetResult(new List<DanmakuItem>());
#endif
            return tcs.Task;
        }

        public Task<bool> SetLikedAsync(string mediaId, bool liked, CancellationToken ct)
        {
            var tcs = new TaskCompletionSource<bool>();
#if UNITY_ANDROID && !UNITY_EDITOR && ENABLE_PERSONAL_DOUYIN
            if (!EnsureInitialized() || string.IsNullOrEmpty(mediaId))
            {
                tcs.SetResult(false);
                return tcs.Task;
            }
            _bridge.Call("setLikeAsync", mediaId, liked, new JsonCallbackProxy(json =>
            {
                var dto = JsonUtility.FromJson<ActionResponseDto>(json);
                if (dto != null && dto.ok && _metaById.TryGetValue(mediaId, out var row) && row.userDigged != liked)
                {
                    row.diggCount = Math.Max(0L, row.diggCount + (liked ? 1 : -1));
                    row.userDigged = liked;
                }
                tcs.TrySetResult(dto != null && dto.ok);
            }));
#else
            tcs.SetResult(false);
#endif
            return tcs.Task;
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
            var tcs = new TaskCompletionSource<string>();
#if UNITY_ANDROID && !UNITY_EDITOR && ENABLE_PERSONAL_DOUYIN
            if (!EnsureInitialized() || string.IsNullOrEmpty(awemeId))
            {
                tcs.SetResult("");
                return tcs.Task;
            }
            if (ct.IsCancellationRequested)
            {
                tcs.TrySetCanceled();
                return tcs.Task;
            }
            CancellationTokenRegistration reg = ct.Register(() =>
            {
                CancelForegroundDownload(awemeId);
                tcs.TrySetCanceled();
            });
            _bridge.Call("resolveVideoFileAsync", awemeId, new JsonCallbackProxy(json =>
            {
                try { reg.Dispose(); } catch { }
                if (ct.IsCancellationRequested)
                {
                    tcs.TrySetCanceled();
                    return;
                }
                var dto = JsonUtility.FromJson<ResolveCacheResponseDto>(json);
                tcs.TrySetResult(dto != null && dto.ok ? (dto.localPath ?? "") : "");
            }));
#else
            tcs.SetResult("");
#endif
            return tcs.Task;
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
