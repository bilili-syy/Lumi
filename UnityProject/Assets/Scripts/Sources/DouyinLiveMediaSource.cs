using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using PhotonVR.Core;
using UnityEngine;

namespace PhotonVR.Sources
{
    public enum LiveFeedMode
    {
        Recommend = 0,
        Following = 1
    }

    /// <summary>
    /// Live streaming IMediaSource &amp; ILiveStreamCapability backed by DouyinUnityBridge on Android
    /// (guarded by UNITY_ANDROID &amp;&amp; !UNITY_EDITOR &amp;&amp; ENABLE_PERSONAL_DOUYIN) and a realistic
    /// local StreamingAssets mock live source in Unity Editor.
    /// Incoming JNI chat messages are enqueued into a thread-safe ConcurrentQueue and drained on
    /// Unity's main thread via Tick(double unscaledTime).
    /// </summary>
    public sealed class DouyinLiveMediaSource : IMediaSource, ILiveStreamCapability
    {
        private const int MaxDrainPerTick = 64;

#if UNITY_ANDROID && !UNITY_EDITOR && ENABLE_PERSONAL_DOUYIN
        private const int MaxQueuedIncomingChat = 256;
        private const int BridgeTimeoutMs = 18000;

#pragma warning disable 0649
        [Serializable]
        private sealed class LiveFeedResponseDto
        {
            public bool ok;
            public string error;
            public bool authExpired;
            public bool verificationRequired;
            public bool ended;
            public bool hasMore;
            public string nextCursor;
            public LiveRoomDto[] rooms;
        }

        [Serializable]
        private sealed class LiveRoomDto
        {
            public string roomId;
            public string webRid;
            public string title;
            public string author;
            public string authorUid;
            public string authorSecUid;
            public string avatar;
            public string cover;
            public long viewers;
            public bool needsResolve;
            public string defaultQuality;
            public string streamUrl;
            public LiveQualityDto[] qualities;
        }

        [Serializable]
        private sealed class LiveQualityDto
        {
            public string key;
            public string label;
            public string url;
        }
#pragma warning restore 0649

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

        private sealed class LiveChatCallbackProxy : AndroidJavaProxy
        {
            private readonly DouyinLiveMediaSource _owner;
            private readonly int _generation;

            public LiveChatCallbackProxy(DouyinLiveMediaSource owner, int generation)
                : base("com.photonvr.douyin.DouyinUnityBridge$JsonCallback")
            {
                _owner = owner;
                _generation = generation;
            }

            public void onResult(string jsonPayload)
            {
                if (_owner == null) return;
                _owner.EnqueueIncomingChatFromBackground(jsonPayload, _generation);
            }
        }

        private AndroidJavaObject _bridge;
        private bool _firstPage = true;
#endif

        private LiveFeedMode _mode;
        private readonly ConcurrentQueue<LiveChatMessage> _incomingChatQueue = new ConcurrentQueue<LiveChatMessage>();
        private readonly List<MediaItem> _cachedRooms = new List<MediaItem>();
        private const int MaxCachedRooms = 200;
        private int _chatGeneration;
        private bool _chatActive;
        private string _activeChatRoomId = "";

#if UNITY_EDITOR
        private readonly System.Random _mockRng = new System.Random();
        private double _nextMockChatAt = -1.0;
        private int _mockChatCursor;

        private sealed class MockRoomSpec
        {
            public string RoomId;
            public string WebRid;
            public string Title;
            public string Author;
            public long Viewers;
            public int SampleIndex;
            public bool Following;
        }

        private static readonly MockRoomSpec[] MockRecommendSpecs =
        {
            new MockRoomSpec { RoomId = "mock_live_1001", WebRid = "880101", Title = "深夜城市漫游 · 霓虹夜景实拍", Author = "光影夜行者", Viewers = 12840, SampleIndex = 0, Following = true },
            new MockRoomSpec { RoomId = "mock_live_1002", WebRid = "880102", Title = "全景横屏现场 · 吉他弹唱夜话", Author = "海风电台", Viewers = 45600, SampleIndex = 1, Following = true },
            new MockRoomSpec { RoomId = "mock_live_1003", WebRid = "880103", Title = "极客 XR 实验室 · 头显画质对比", Author = "空间计算研究所", Viewers = 8920, SampleIndex = 2, Following = false },
            new MockRoomSpec { RoomId = "mock_live_1004", WebRid = "880104", Title = "手冲咖啡慢直播 · 助眠白噪音", Author = "山谷咖啡馆", Viewers = 31200, SampleIndex = 0, Following = true },
            new MockRoomSpec { RoomId = "mock_live_1005", WebRid = "880105", Title = "星空延时观测 · 银河实时转播", Author = "天文望远镜小陈", Viewers = 19870, SampleIndex = 1, Following = false },
            new MockRoomSpec { RoomId = "mock_live_1006", WebRid = "880106", Title = "复古合成器现场 · 电子氛围音乐", Author = "波形漫游", Viewers = 5430, SampleIndex = 3, Following = false }
        };

        private static readonly MockRoomSpec[] MockFollowingSpecs =
        {
            new MockRoomSpec { RoomId = "mock_live_2001", WebRid = "880201", Title = "[关注] 深夜电台 · 听友点歌专场", Author = "光影夜行者", Viewers = 16420, SampleIndex = 0, Following = true },
            new MockRoomSpec { RoomId = "mock_live_2002", WebRid = "880202", Title = "[关注] 独立乐队排练室直击", Author = "海风电台", Viewers = 52300, SampleIndex = 1, Following = true },
            new MockRoomSpec { RoomId = "mock_live_2003", WebRid = "880203", Title = "[关注] 极简桌面改造 · 实时答疑", Author = "山谷咖啡馆", Viewers = 9750, SampleIndex = 2, Following = true },
            new MockRoomSpec { RoomId = "mock_live_2004", WebRid = "880204", Title = "[关注] 城市雨夜漫步 · 沉浸声景", Author = "雨声采集师", Viewers = 24180, SampleIndex = 0, Following = true },
            new MockRoomSpec { RoomId = "mock_live_2005", WebRid = "880205", Title = "[关注] 航拍海岸日落 · 4K 风景流", Author = "蓝鲸航拍", Viewers = 38900, SampleIndex = 1, Following = true },
            new MockRoomSpec { RoomId = "mock_live_2006", WebRid = "880206", Title = "[关注] 黑白胶片暗房冲印直播", Author = "银盐时光", Viewers = 6310, SampleIndex = 3, Following = true }
        };

        private static readonly string[] MockChatAuthors =
        {
            "星河漫步", "林间微风", "XR体验官", "阿杰", "晚风轻拂",
            "小橘子", "光影旅人", "咖啡不加糖", "晴空万里", "夜猫子一号",
            "画质党", "安静听歌"
        };

        private static readonly string[] MockChatLines =
        {
            "666666",
            "主播晚上好～",
            "VR 大屏看直播也太沉浸了！",
            "蓝光画质好清晰，一点都不卡",
            "这个环境溢光氛围绝了",
            "前排打卡！",
            "声音好治愈，挂着当背景音",
            "刚进直播间，今天播什么呀？",
            "关注了关注了，下次还来",
            "切到超清看了一下也很流畅",
            "画面细节拉满！",
            "支持主播，加油！"
        };
#endif

        public string SourceId { get { return _mode == LiveFeedMode.Following ? "douyin_live_following" : "douyin_live_recommend"; } }
        public string DisplayName { get { return _mode == LiveFeedMode.Following ? "关注直播" : "推荐直播"; } }
        public bool IsDemoSource { get { return IsMockMode; } }
        public MediaSourceCapabilities Capabilities { get; private set; }
        public LiveFeedMode Mode { get { return _mode; } }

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

        public bool IsMockMode
        {
            get
            {
#if UNITY_EDITOR
                return !IsNativeBridgeAvailable;
#else
                return false;
#endif
            }
        }

        public bool IsAvailable { get { return IsNativeBridgeAvailable || IsMockMode; } }

        public event Action<LiveChatMessage> LiveChatReceived;

        public DouyinLiveMediaSource(LiveFeedMode mode = LiveFeedMode.Recommend)
        {
            _mode = mode;
            Capabilities = new MediaSourceCapabilities
            {
                CanSampleTexture = true,
                CanPreload = false,
                SupportsSeek = false,
                SupportsComments = true,
                SupportsDanmaku = true,
                SupportsLike = false,
                IsDemoOnly = false,
                OutputType = PlaybackOutputType.SampleableTexture
            };
        }

        public void SetMode(LiveFeedMode mode, bool resetPagination = true)
        {
            _mode = mode;
            if (resetPagination)
            {
                ResetPagination();
            }
            else
            {
#if UNITY_ANDROID && !UNITY_EDITOR && ENABLE_PERSONAL_DOUYIN
                _firstPage = false;
#endif
            }
        }

        public void ResetPagination()
        {
#if UNITY_ANDROID && !UNITY_EDITOR && ENABLE_PERSONAL_DOUYIN
            _firstPage = true;
#endif
        }

        public Task<MediaPageResult> LoadPageAsync(string cursor, int count, CancellationToken cancellationToken)
        {
#if UNITY_ANDROID && !UNITY_EDITOR && ENABLE_PERSONAL_DOUYIN
            bool reset = _mode == LiveFeedMode.Recommend
                ? (_firstPage && string.IsNullOrEmpty(cursor))
                : string.IsNullOrEmpty(cursor);
            if (_mode == LiveFeedMode.Recommend)
            {
                _firstPage = false;
            }
            return FetchRoomsInternalAsync(_mode, cursor, count, reset, cancellationToken);
#else
            return FetchRoomsPageAsync(_mode, cursor, count, cancellationToken);
#endif
        }

        /// <summary>
        /// Isolated browse fetch for Discovery grid; does not mutate active playback mode or pagination state.
        /// </summary>
        public Task<MediaPageResult> FetchRoomsPageAsync(LiveFeedMode mode, string cursor, int count, CancellationToken ct)
        {
#if UNITY_ANDROID && !UNITY_EDITOR && ENABLE_PERSONAL_DOUYIN
            bool reset = string.IsNullOrEmpty(cursor);
            return FetchRoomsInternalAsync(mode, cursor, count, reset, ct);
#elif UNITY_EDITOR
            return Task.FromResult(BuildEditorMockPage(mode, cursor, count));
#else
            return Task.FromResult(new MediaPageResult
            {
                Error = PlaybackErrorKind.UnsupportedFormat,
                ErrorMessage = "当前构建未启用在线直播模块"
            });
#endif
        }

        public Task<MediaItem> ResolveLiveRoomAsync(string webRid, CancellationToken ct)
        {
            if (string.IsNullOrEmpty(webRid))
            {
                return Task.FromResult<MediaItem>(null);
            }
            if (ct.IsCancellationRequested)
            {
                var canceled = new TaskCompletionSource<MediaItem>();
                canceled.TrySetCanceled();
                return canceled.Task;
            }

#if UNITY_ANDROID && !UNITY_EDITOR && ENABLE_PERSONAL_DOUYIN
            return ResolveLiveRoomAndroidAsync(webRid, ct);
#elif UNITY_EDITOR
            MediaItem mockRoom = ResolveEditorMockRoom(webRid);
            if (mockRoom != null) CacheRoom(mockRoom);
            return Task.FromResult(mockRoom);
#else
            return Task.FromResult<MediaItem>(null);
#endif
        }

        /// <summary>
        /// Searches live rooms by direct numeric room ID / live.douyin.com/&lt;webRid&gt; URL
        /// or by keyword (with in-memory Recommend/Following room cache fallback on Android).
        /// </summary>
        public async Task<MediaPageResult> SearchRoomsAsync(string keyword, string cursor, int count, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();

            string trimmed = keyword != null ? keyword.Trim() : "";
            if (string.IsNullOrEmpty(trimmed))
            {
                return new MediaPageResult
                {
                    HasMore = false,
                    NextCursor = ""
                };
            }

            string webRid;
            if (LiveSearchHelpers.TryExtractLiveWebRid(trimmed, out webRid))
            {
                if (!string.IsNullOrEmpty(cursor))
                {
                    return new MediaPageResult
                    {
                        HasMore = false,
                        NextCursor = ""
                    };
                }

#if !(UNITY_ANDROID && !UNITY_EDITOR && ENABLE_PERSONAL_DOUYIN) && !UNITY_EDITOR
                await Task.CompletedTask;
                return new MediaPageResult
                {
                    HasMore = false,
                    NextCursor = "",
                    Error = PlaybackErrorKind.UnsupportedFormat,
                    ErrorMessage = "当前构建未启用在线直播模块"
                };
#else
                MediaItem directRoom = await ResolveLiveRoomAsync(webRid, ct);
                ct.ThrowIfCancellationRequested();
                if (directRoom != null)
                {
                    CacheRoom(directRoom);
                    var found = new MediaPageResult
                    {
                        HasMore = false,
                        NextCursor = ""
                    };
                    found.Items.Add(directRoom);
                    return found;
                }

                return new MediaPageResult
                {
                    HasMore = false,
                    NextCursor = "",
                    Error = PlaybackErrorKind.SourceEmpty,
                    ErrorMessage = "未找到该直播间或主播暂未开播"
                };
#endif
            }

#if UNITY_ANDROID && !UNITY_EDITOR && ENABLE_PERSONAL_DOUYIN
            return await SearchRoomsAndroidAsync(trimmed, cursor, count, ct);
#elif UNITY_EDITOR
            await Task.CompletedTask;
            return SearchEditorMockRooms(trimmed, cursor, count);
#else
            await Task.CompletedTask;
            return new MediaPageResult
            {
                HasMore = false,
                NextCursor = "",
                Error = PlaybackErrorKind.UnsupportedFormat,
                ErrorMessage = "当前构建未启用在线直播模块"
            };
#endif
        }

        private void CacheRooms(IEnumerable<MediaItem> rooms)
        {
            if (rooms == null) return;
            foreach (MediaItem room in rooms)
            {
                CacheRoom(room);
            }
        }

        private void CacheRoom(MediaItem room)
        {
            if (room == null || !room.IsLive) return;
            string key = !string.IsNullOrEmpty(room.LiveRoomId)
                ? "r:" + room.LiveRoomId
                : (!string.IsNullOrEmpty(room.LiveWebRid) ? "w:" + room.LiveWebRid : "i:" + room.Id);
            if (string.IsNullOrEmpty(key)) return;

            for (int i = 0; i < _cachedRooms.Count; i++)
            {
                MediaItem existing = _cachedRooms[i];
                if (existing == null) continue;
                string existingKey = !string.IsNullOrEmpty(existing.LiveRoomId)
                    ? "r:" + existing.LiveRoomId
                    : (!string.IsNullOrEmpty(existing.LiveWebRid) ? "w:" + existing.LiveWebRid : "i:" + existing.Id);
                if (string.Equals(existingKey, key, StringComparison.Ordinal))
                {
                    _cachedRooms[i] = room;
                    return;
                }
            }

            if (_cachedRooms.Count >= MaxCachedRooms)
            {
                _cachedRooms.RemoveAt(0);
            }
            _cachedRooms.Add(room);
        }

        public bool TrySwitchQuality(MediaItem item, string qualityKey, out string newUrl)
        {
            newUrl = "";
            if (item == null || !item.IsLive || string.IsNullOrEmpty(qualityKey))
            {
                return false;
            }

            if (item.QualityOptions != null)
            {
                for (int i = 0; i < item.QualityOptions.Count; i++)
                {
                    LiveQualityOption opt = item.QualityOptions[i];
                    if (opt != null &&
                        string.Equals(opt.Key, qualityKey, StringComparison.OrdinalIgnoreCase) &&
                        !string.IsNullOrEmpty(opt.Url))
                    {
                        newUrl = opt.Url;
                        return true;
                    }
                }
            }

#if UNITY_ANDROID && !UNITY_EDITOR && ENABLE_PERSONAL_DOUYIN
            if (EnsureInitialized() && !string.IsNullOrEmpty(item.LiveRoomId))
            {
                try
                {
                    string resolved = _bridge.Call<string>("resolveLiveStreamUrl", item.LiveRoomId, qualityKey);
                    if (!string.IsNullOrEmpty(resolved))
                    {
                        newUrl = resolved;
                        return true;
                    }
                }
                catch (Exception ex)
                {
                    Debug.LogWarning("[DouyinLiveMediaSource] resolveLiveStreamUrl failed: " + ex.Message);
                }
            }
#endif
            return false;
        }

        public void SetActiveLiveRoomId(string roomId)
        {
#if UNITY_ANDROID && !UNITY_EDITOR && ENABLE_PERSONAL_DOUYIN
            if (EnsureInitialized())
            {
                try
                {
                    _bridge.Call("setActiveLiveRoomId", roomId ?? "");
                }
                catch (Exception ex)
                {
                    Debug.LogWarning("[DouyinLiveMediaSource] setActiveLiveRoomId failed: " + ex.Message);
                }
            }
#endif
        }

        public void StartLiveChat(string roomId, string webRid)
        {
            int gen = Interlocked.Increment(ref _chatGeneration);
            DrainIncomingQueue();
            _chatActive = true;
            _activeChatRoomId = roomId ?? "";

#if UNITY_EDITOR
            _nextMockChatAt = -1.0;
#endif

#if UNITY_ANDROID && !UNITY_EDITOR && ENABLE_PERSONAL_DOUYIN
            if (EnsureInitialized() && (!string.IsNullOrEmpty(roomId) || !string.IsNullOrEmpty(webRid)))
            {
                try
                {
                    _bridge.Call("startLiveDanmaku", roomId ?? "", webRid ?? "", new LiveChatCallbackProxy(this, gen));
                }
                catch (Exception ex)
                {
                    Debug.LogWarning("[DouyinLiveMediaSource] startLiveDanmaku failed: " + ex.Message);
                }
            }
#else
            // Keep gen used cleanly across non-Android builds
            if (gen < 0) _chatActive = false;
#endif
        }

        public void StopLiveChat()
        {
            Interlocked.Increment(ref _chatGeneration);
            _chatActive = false;
            _activeChatRoomId = "";
            DrainIncomingQueue();

#if UNITY_EDITOR
            _nextMockChatAt = -1.0;
#endif

#if UNITY_ANDROID && !UNITY_EDITOR && ENABLE_PERSONAL_DOUYIN
            if (_bridge != null)
            {
                try
                {
                    _bridge.Call("stopLiveDanmaku");
                }
                catch (Exception ex)
                {
                    Debug.LogWarning("[DouyinLiveMediaSource] stopLiveDanmaku failed: " + ex.Message);
                }
            }
#endif
        }

        /// <summary>
        /// Drains queued JNI live chat messages on Unity's main thread (firing LiveChatReceived)
        /// and ticks Editor mock chat when IsMockMode is true.
        /// </summary>
        public void Tick(double unscaledTime)
        {
            int drained = 0;
            LiveChatMessage msg;
            while (drained < MaxDrainPerTick && _incomingChatQueue.TryDequeue(out msg))
            {
                drained++;
                if (!_chatActive || msg == null) continue;
                if (!string.IsNullOrEmpty(_activeChatRoomId) &&
                    !string.IsNullOrEmpty(msg.RoomId) &&
                    !string.Equals(msg.RoomId, _activeChatRoomId, StringComparison.Ordinal))
                {
                    continue;
                }
                Action<LiveChatMessage> handler = LiveChatReceived;
                if (handler != null) handler(msg);
            }

#if UNITY_EDITOR
            if (IsMockMode && _chatActive && !double.IsNaN(unscaledTime) && !double.IsInfinity(unscaledTime))
            {
                if (_nextMockChatAt < 0.0)
                {
                    _nextMockChatAt = unscaledTime + 0.8;
                }
                else if (unscaledTime >= _nextMockChatAt)
                {
                    string author = MockChatAuthors[_mockChatCursor % MockChatAuthors.Length];
                    string text = MockChatLines[(_mockChatCursor * 5 + _mockRng.Next(0, 3)) % MockChatLines.Length];
                    _mockChatCursor++;
                    _nextMockChatAt = unscaledTime + 1.5 + _mockRng.NextDouble() * 1.5;

                    var mockMsg = new LiveChatMessage
                    {
                        RoomId = _activeChatRoomId,
                        Author = author,
                        Text = text,
                        TimestampMs = (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds
                    };
                    Action<LiveChatMessage> handler = LiveChatReceived;
                    if (handler != null) handler(mockMsg);
                }
            }
#endif
        }

        /// <summary>
        /// Contract compatibility alias delegating to Tick(double unscaledTime).
        /// </summary>
        public void TickMockChat(double unscaledTime)
        {
            Tick(unscaledTime);
        }

        private void DrainIncomingQueue()
        {
            LiveChatMessage discarded;
            while (_incomingChatQueue.TryDequeue(out discarded)) { }
        }

#if UNITY_ANDROID && !UNITY_EDITOR && ENABLE_PERSONAL_DOUYIN
        private void EnqueueIncomingChatFromBackground(string jsonPayload, int generation)
        {
            if (Volatile.Read(ref _chatGeneration) != generation || string.IsNullOrEmpty(jsonPayload))
            {
                return;
            }

            LiveChatMessage msg;
            if (!TryParseLiveChatJson(jsonPayload, out msg) || msg == null || string.IsNullOrWhiteSpace(msg.Text))
            {
                return;
            }

            LiveChatMessage dropped;
            while (_incomingChatQueue.Count >= MaxQueuedIncomingChat)
            {
                _incomingChatQueue.TryDequeue(out dropped);
            }
            _incomingChatQueue.Enqueue(msg);
        }

        private bool EnsureInitialized()
        {
            if (_bridge != null) return true;
            try
            {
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
                Debug.LogError("[DouyinLiveMediaSource] Failed initializing Android bridge: " + ex.Message);
                return false;
            }
        }

        private async Task<MediaPageResult> FetchRoomsInternalAsync(
            LiveFeedMode mode,
            string cursor,
            int count,
            bool reset,
            CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (!EnsureInitialized())
            {
                return new MediaPageResult
                {
                    Error = PlaybackErrorKind.Unknown,
                    ErrorMessage = "抖音直播桥接未初始化"
                };
            }

            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                var tcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
                timeout.CancelAfter(BridgeTimeoutMs);
                using (timeout.Token.Register(() => tcs.TrySetCanceled()))
                {
                    try
                    {
                        var cb = new JsonCallbackProxy(payload => tcs.TrySetResult(payload));
                        int reqCount = count > 0 ? count : 12;
                        if (mode == LiveFeedMode.Following)
                        {
                            int offset = 0;
                            int.TryParse(cursor, out offset);
                            _bridge.Call("fetchFollowingLiveAsync", Math.Max(0, offset), reqCount, cb);
                        }
                        else
                        {
                            _bridge.Call("fetchLiveFeedAsync", reqCount, reset, cb);
                        }

                        string json = await tcs.Task;
                        ct.ThrowIfCancellationRequested();
                        return DecodeLiveFeedPage(json);
                    }
                    catch (OperationCanceledException)
                    {
                        ct.ThrowIfCancellationRequested();
                        return new MediaPageResult
                        {
                            Error = PlaybackErrorKind.NetworkError,
                            ErrorMessage = "直播列表请求超时，请重试"
                        };
                    }
                    catch (Exception ex)
                    {
                        return new MediaPageResult
                        {
                            Error = PlaybackErrorKind.NetworkError,
                            ErrorMessage = "直播列表拉取失败: " + ex.Message
                        };
                    }
                }
            }
        }

        private async Task<MediaItem> ResolveLiveRoomAndroidAsync(string webRid, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (!EnsureInitialized()) return null;

            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                var tcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
                timeout.CancelAfter(BridgeTimeoutMs);
                using (timeout.Token.Register(() => tcs.TrySetCanceled()))
                {
                    try
                    {
                        var cb = new JsonCallbackProxy(payload => tcs.TrySetResult(payload));
                        _bridge.Call("enterLiveRoomAsync", webRid, cb);
                        string json = await tcs.Task;
                        ct.ThrowIfCancellationRequested();

                        LiveFeedResponseDto dto;
                        try { dto = JsonUtility.FromJson<LiveFeedResponseDto>(json); }
                        catch (ArgumentException) { return null; }

                        if (dto == null || !dto.ok || dto.ended || dto.rooms == null || dto.rooms.Length == 0)
                        {
                            return null;
                        }
                        MediaItem resolved = ToLiveMediaItem(dto.rooms[0]);
                        if (resolved != null) CacheRoom(resolved);
                        return resolved;
                    }
                    catch (OperationCanceledException)
                    {
                        ct.ThrowIfCancellationRequested();
                        return null;
                    }
                    catch (Exception ex)
                    {
                        Debug.LogWarning("[DouyinLiveMediaSource] enterLiveRoomAsync failed: " + ex.Message);
                        return null;
                    }
                }
            }
        }

        private MediaPageResult DecodeLiveFeedPage(string json)
        {
            var page = new MediaPageResult();
            LiveFeedResponseDto dto;
            try
            {
                dto = JsonUtility.FromJson<LiveFeedResponseDto>(json);
            }
            catch (ArgumentException)
            {
                page.Error = PlaybackErrorKind.NetworkError;
                page.ErrorMessage = "直播数据格式异常";
                return page;
            }

            if (dto == null || !dto.ok)
            {
                bool authExpired = dto != null && dto.authExpired;
                page.Error = authExpired ? PlaybackErrorKind.AuthExpired : PlaybackErrorKind.NetworkError;
                page.ErrorMessage = dto != null && !string.IsNullOrEmpty(dto.error)
                    ? dto.error
                    : (authExpired ? "登录状态已过期，请重新登录" : "直播列表加载失败");
                return page;
            }

            if (dto.rooms != null)
            {
                for (int i = 0; i < dto.rooms.Length; i++)
                {
                    MediaItem item = ToLiveMediaItem(dto.rooms[i]);
                    if (item != null)
                    {
                        page.Items.Add(item);
                    }
                }
            }

            page.HasMore = dto.hasMore;
            page.NextCursor = dto.nextCursor ?? "";
            CacheRooms(page.Items);
            return page;
        }

        private async Task<MediaPageResult> SearchRoomsAndroidAsync(
            string keyword,
            string cursor,
            int count,
            CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            int reqCount = count > 0 ? count : 12;
            bool isFirstPage = string.IsNullOrEmpty(cursor);

            if (!EnsureInitialized())
            {
                MediaPageResult fallback = TryBuildCachedFallback(keyword, reqCount, isFirstPage);
                if (fallback != null) return fallback;
                return new MediaPageResult
                {
                    Error = PlaybackErrorKind.Unknown,
                    ErrorMessage = "抖音直播桥接未初始化"
                };
            }

            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                var tcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
                timeout.CancelAfter(BridgeTimeoutMs);
                using (timeout.Token.Register(() => tcs.TrySetCanceled()))
                {
                    try
                    {
                        var cb = new JsonCallbackProxy(payload => tcs.TrySetResult(payload));
                        int offset = 0;
                        int.TryParse(cursor, out offset);
                        _bridge.Call("searchLiveAsync", keyword, Math.Max(0, offset), reqCount, cb);

                        string json = await tcs.Task;
                        ct.ThrowIfCancellationRequested();
                        return DecodeLiveSearchPage(json, keyword, reqCount, isFirstPage);
                    }
                    catch (OperationCanceledException)
                    {
                        ct.ThrowIfCancellationRequested();
                        MediaPageResult fallback = TryBuildCachedFallback(keyword, reqCount, isFirstPage);
                        if (fallback != null) return fallback;
                        return new MediaPageResult
                        {
                            Error = PlaybackErrorKind.NetworkError,
                            ErrorMessage = "直播搜索请求超时，可直接输入直播间号进入"
                        };
                    }
                    catch (Exception ex)
                    {
                        MediaPageResult fallback = TryBuildCachedFallback(keyword, reqCount, isFirstPage);
                        if (fallback != null) return fallback;
                        return new MediaPageResult
                        {
                            Error = PlaybackErrorKind.NetworkError,
                            ErrorMessage = "直播搜索失败: " + ex.Message
                        };
                    }
                }
            }
        }

        private MediaPageResult DecodeLiveSearchPage(string json, string keyword, int reqCount, bool isFirstPage)
        {
            LiveFeedResponseDto dto;
            try
            {
                dto = JsonUtility.FromJson<LiveFeedResponseDto>(json);
            }
            catch (ArgumentException)
            {
                MediaPageResult fallback = TryBuildCachedFallback(keyword, reqCount, isFirstPage);
                if (fallback != null) return fallback;
                return new MediaPageResult
                {
                    Error = PlaybackErrorKind.NetworkError,
                    ErrorMessage = "直播搜索数据格式异常"
                };
            }

            if (dto != null && dto.authExpired)
            {
                return new MediaPageResult
                {
                    Error = PlaybackErrorKind.AuthExpired,
                    ErrorMessage = !string.IsNullOrEmpty(dto.error) ? dto.error : "登录状态已过期，请重新登录"
                };
            }

            if (dto != null && dto.ok)
            {
                var page = new MediaPageResult
                {
                    HasMore = dto.hasMore,
                    NextCursor = dto.nextCursor ?? ""
                };
                if (dto.rooms != null)
                {
                    for (int i = 0; i < dto.rooms.Length; i++)
                    {
                        MediaItem item = ToLiveMediaItem(dto.rooms[i]);
                        if (item != null)
                        {
                            page.Items.Add(item);
                        }
                    }
                }

                if (page.Items.Count > 0)
                {
                    CacheRooms(page.Items);
                    return page;
                }

                MediaPageResult fallbackOnEmpty = TryBuildCachedFallback(keyword, reqCount, isFirstPage);
                if (fallbackOnEmpty != null) return fallbackOnEmpty;

                if (!string.IsNullOrEmpty(dto.error))
                {
                    page.Error = PlaybackErrorKind.SourceEmpty;
                    page.ErrorMessage = dto.error;
                }
                return page;
            }

            MediaPageResult fallbackOnError = TryBuildCachedFallback(keyword, reqCount, isFirstPage);
            if (fallbackOnError != null) return fallbackOnError;

            if (dto != null && dto.verificationRequired)
            {
                return new MediaPageResult
                {
                    Error = PlaybackErrorKind.NetworkError,
                    ErrorMessage = !string.IsNullOrEmpty(dto.error)
                        ? dto.error
                        : "直播搜索触发平台安全验证，可直接输入直播间号进入"
                };
            }

            return new MediaPageResult
            {
                Error = PlaybackErrorKind.NetworkError,
                ErrorMessage = (dto != null && !string.IsNullOrEmpty(dto.error))
                    ? dto.error
                    : "直播搜索暂不可用，可直接输入直播间号进入"
            };
        }

        private MediaPageResult TryBuildCachedFallback(string keyword, int maxCount, bool isFirstPage)
        {
            if (!isFirstPage || _cachedRooms.Count == 0) return null;
            List<MediaItem> localMatches = LiveSearchHelpers.FilterRoomsByKeyword(_cachedRooms, keyword, maxCount);
            if (localMatches.Count == 0) return null;
            var page = new MediaPageResult
            {
                HasMore = false,
                NextCursor = ""
            };
            page.Items.AddRange(localMatches);
            return page;
        }

        private MediaItem ToLiveMediaItem(LiveRoomDto room)
        {
            if (room == null) return null;
            string roomId = room.roomId ?? "";
            string webRid = room.webRid ?? "";
            if (string.IsNullOrEmpty(roomId) && string.IsNullOrEmpty(webRid))
            {
                return null;
            }

            var qualities = new List<LiveQualityOption>();
            if (room.qualities != null)
            {
                for (int i = 0; i < room.qualities.Length; i++)
                {
                    LiveQualityDto q = room.qualities[i];
                    if (q == null || string.IsNullOrEmpty(q.key)) continue;
                    qualities.Add(new LiveQualityOption
                    {
                        Key = q.key,
                        Label = !string.IsNullOrEmpty(q.label) ? q.label : MapQualityLabel(q.key),
                        Url = q.url ?? ""
                    });
                }
            }

            string streamUrl = room.streamUrl ?? "";
            string activeQuality = room.defaultQuality ?? "";
            if (string.IsNullOrEmpty(streamUrl) && qualities.Count > 0)
            {
                for (int i = 0; i < qualities.Count; i++)
                {
                    if (!string.IsNullOrEmpty(qualities[i].Url))
                    {
                        streamUrl = qualities[i].Url;
                        if (string.IsNullOrEmpty(activeQuality))
                        {
                            activeQuality = qualities[i].Key;
                        }
                        break;
                    }
                }
            }
            if (string.IsNullOrEmpty(activeQuality) && qualities.Count > 0)
            {
                activeQuality = qualities[0].Key;
            }

            bool needsResolve = room.needsResolve || string.IsNullOrEmpty(streamUrl);

            return new MediaItem
            {
                Id = !string.IsNullOrEmpty(roomId) ? "live_" + roomId : "live_rid_" + webRid,
                Title = room.title ?? "",
                Author = room.author ?? "",
                Uri = streamUrl,
                Width = 1080,
                Height = 1920,
                RotationDegrees = 0,
                PixelAspectRatio = 1.0f,
                DurationSeconds = 0.0,
                IsDemo = false,
                IsLive = true,
                LiveRoomId = roomId,
                LiveWebRid = webRid,
                CoverUrl = room.cover ?? "",
                AuthorAvatarUrl = room.avatar ?? "",
                ViewerCount = room.viewers > 0 ? room.viewers : 0,
                NeedsStreamResolve = needsResolve,
                ActiveQualityKey = activeQuality,
                QualityOptions = qualities,
                Capabilities = Capabilities.Clone()
            };
        }

        private static string MapQualityLabel(string key)
        {
            if (string.IsNullOrEmpty(key)) return "";
            switch (key.ToUpperInvariant())
            {
                case "ORIGIN": return "原画";
                case "FULL_HD1":
                case "FULL_HD":
                case "UHD": return "蓝光";
                case "HD1":
                case "HD": return "超清";
                case "SD1":
                case "SD": return "高清";
                case "SD2":
                case "LD": return "标清";
                default: return key;
            }
        }

        /// <summary>
        /// Zero-UnityEngine flat JSON parser for live chat push messages from Java background threads:
        /// {"roomId":"...","nick":"...","text":"...","tsMs":1734650000000}
        /// </summary>
        private static bool TryParseLiveChatJson(string json, out LiveChatMessage msg)
        {
            msg = null;
            if (string.IsNullOrEmpty(json)) return false;

            string roomId = "";
            string nick = "";
            string text = "";
            long tsMs = 0;

            int i = 0;
            int len = json.Length;
            while (i < len)
            {
                if (json[i] != '"') { i++; continue; }
                string key = ReadJsonString(json, ref i);
                SkipWhitespace(json, ref i);
                if (i >= len || json[i] != ':') continue;
                i++; // skip ':'
                SkipWhitespace(json, ref i);
                if (i >= len) break;

                if (json[i] == '"')
                {
                    string val = ReadJsonString(json, ref i);
                    if (string.Equals(key, "roomId", StringComparison.Ordinal)) roomId = val;
                    else if (string.Equals(key, "nick", StringComparison.Ordinal)) nick = val;
                    else if (string.Equals(key, "text", StringComparison.Ordinal)) text = val;
                }
                else
                {
                    int start = i;
                    while (i < len && json[i] != ',' && json[i] != '}' && !char.IsWhiteSpace(json[i])) i++;
                    if (string.Equals(key, "tsMs", StringComparison.Ordinal))
                    {
                        string numToken = json.Substring(start, i - start);
                        long.TryParse(numToken, NumberStyles.Integer, CultureInfo.InvariantCulture, out tsMs);
                    }
                }
            }

            msg = new LiveChatMessage
            {
                RoomId = roomId ?? "",
                Author = nick ?? "",
                Text = text ?? "",
                TimestampMs = tsMs
            };
            return true;
        }

        private static void SkipWhitespace(string s, ref int i)
        {
            while (i < s.Length && char.IsWhiteSpace(s[i])) i++;
        }

        private static string ReadJsonString(string s, ref int i)
        {
            if (i >= s.Length || s[i] != '"') return "";
            i++; // skip opening quote
            var sb = new StringBuilder();
            while (i < s.Length)
            {
                char c = s[i++];
                if (c == '"') break;
                if (c == '\\' && i < s.Length)
                {
                    char esc = s[i++];
                    switch (esc)
                    {
                        case '"': sb.Append('"'); break;
                        case '\\': sb.Append('\\'); break;
                        case '/': sb.Append('/'); break;
                        case 'b': sb.Append('\b'); break;
                        case 'f': sb.Append('\f'); break;
                        case 'n': sb.Append('\n'); break;
                        case 'r': sb.Append('\r'); break;
                        case 't': sb.Append('\t'); break;
                        case 'u':
                            if (i + 4 <= s.Length)
                            {
                                string hex = s.Substring(i, 4);
                                ushort code;
                                if (ushort.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out code))
                                {
                                    sb.Append((char)code);
                                }
                                i += 4;
                            }
                            break;
                        default:
                            sb.Append(esc);
                            break;
                    }
                }
                else
                {
                    sb.Append(c);
                }
            }
            return sb.ToString();
        }
#endif

#if UNITY_EDITOR
        private MediaPageResult BuildEditorMockPage(LiveFeedMode mode, string cursor, int count)
        {
            var page = new MediaPageResult
            {
                HasMore = false,
                NextCursor = ""
            };
            if (!string.IsNullOrEmpty(cursor))
            {
                return page;
            }

            List<string> samplePaths = DiscoverEditorSamplePaths();
            MockRoomSpec[] specs = mode == LiveFeedMode.Following ? MockFollowingSpecs : MockRecommendSpecs;
            int limit = count > 0 ? Math.Min(count, specs.Length) : specs.Length;

            for (int i = 0; i < limit; i++)
            {
                page.Items.Add(BuildEditorMockRoomItem(specs[i], samplePaths));
            }
            CacheRooms(page.Items);
            return page;
        }

        private MediaPageResult SearchEditorMockRooms(string keyword, string cursor, int count)
        {
            var page = new MediaPageResult
            {
                HasMore = false,
                NextCursor = ""
            };
            if (!string.IsNullOrEmpty(cursor))
            {
                return page;
            }

            List<string> samplePaths = DiscoverEditorSamplePaths();
            var allMock = new List<MediaItem>(MockRecommendSpecs.Length + MockFollowingSpecs.Length);
            for (int i = 0; i < MockRecommendSpecs.Length; i++)
            {
                allMock.Add(BuildEditorMockRoomItem(MockRecommendSpecs[i], samplePaths));
            }
            for (int i = 0; i < MockFollowingSpecs.Length; i++)
            {
                allMock.Add(BuildEditorMockRoomItem(MockFollowingSpecs[i], samplePaths));
            }

            CacheRooms(allMock);
            List<MediaItem> matched = LiveSearchHelpers.FilterRoomsByKeyword(allMock, keyword, count > 0 ? count : 0);
            page.Items.AddRange(matched);
            return page;
        }

        private MediaItem ResolveEditorMockRoom(string webRid)
        {
            List<string> samplePaths = DiscoverEditorSamplePaths();
            for (int i = 0; i < MockRecommendSpecs.Length; i++)
            {
                if (string.Equals(MockRecommendSpecs[i].WebRid, webRid, StringComparison.Ordinal) ||
                    string.Equals(MockRecommendSpecs[i].RoomId, webRid, StringComparison.Ordinal))
                {
                    return BuildEditorMockRoomItem(MockRecommendSpecs[i], samplePaths);
                }
            }
            for (int i = 0; i < MockFollowingSpecs.Length; i++)
            {
                if (string.Equals(MockFollowingSpecs[i].WebRid, webRid, StringComparison.Ordinal) ||
                    string.Equals(MockFollowingSpecs[i].RoomId, webRid, StringComparison.Ordinal))
                {
                    return BuildEditorMockRoomItem(MockFollowingSpecs[i], samplePaths);
                }
            }
            return null;
        }

        private MediaItem BuildEditorMockRoomItem(MockRoomSpec spec, List<string> samplePaths)
        {
            string samplePath = samplePaths.Count > 0
                ? samplePaths[spec.SampleIndex % samplePaths.Count]
                : Path.Combine(Application.streamingAssetsPath, "Samples", "sample_01_vertical_1080x1920.mp4");

            int width = 1080;
            int height = 1920;
            string lower = samplePath.ToLowerInvariant();
            if (lower.Contains("horizontal") || lower.Contains("1920x1080"))
            {
                width = 1920;
                height = 1080;
            }
            else if (lower.Contains("square") || lower.Contains("1080x1080"))
            {
                width = 1080;
                height = 1080;
            }

            var qualities = new List<LiveQualityOption>
            {
                new LiveQualityOption { Key = "FULL_HD1", Label = "蓝光", Url = samplePath },
                new LiveQualityOption { Key = "HD1", Label = "超清", Url = samplePath },
                new LiveQualityOption { Key = "SD1", Label = "高清", Url = samplePath }
            };

            return new MediaItem
            {
                Id = "live_" + spec.RoomId,
                Title = spec.Title,
                Author = spec.Author,
                Uri = samplePath,
                Width = width,
                Height = height,
                RotationDegrees = 0,
                PixelAspectRatio = 1.0f,
                DurationSeconds = 0.0,
                IsDemo = false,
                IsLive = true,
                LiveRoomId = spec.RoomId,
                LiveWebRid = spec.WebRid,
                CoverUrl = "",
                AuthorAvatarUrl = "",
                ViewerCount = spec.Viewers,
                NeedsStreamResolve = false,
                ActiveQualityKey = "HD1",
                QualityOptions = qualities,
                Capabilities = Capabilities.Clone()
            };
        }

        private static List<string> DiscoverEditorSamplePaths()
        {
            var paths = new List<string>();
            try
            {
                string samplesDir = Path.Combine(Application.streamingAssetsPath, "Samples");
                if (Directory.Exists(samplesDir))
                {
                    string[] files = Directory.GetFiles(samplesDir, "*.mp4", SearchOption.TopDirectoryOnly);
                    Array.Sort(files, StringComparer.OrdinalIgnoreCase);
                    for (int i = 0; i < files.Length; i++)
                    {
                        if (File.Exists(files[i]))
                        {
                            paths.Add(files[i]);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[DouyinLiveMediaSource] Failed discovering StreamingAssets/Samples: " + ex.Message);
            }
            return paths;
        }
#endif
    }
}
