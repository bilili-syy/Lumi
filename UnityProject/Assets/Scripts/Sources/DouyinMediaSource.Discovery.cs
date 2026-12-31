using System;
using System.Threading;
using System.Threading.Tasks;
using PhotonVR.Core;
using UnityEngine;

namespace PhotonVR.Sources
{
    [Serializable]
    public sealed class CreatorInfo
    {
        public string name, handle, avatar, bio, uid, secUid;
        public long followers, following, posts, likes;
        public bool followed, self;
    }

    public sealed class BrowseResult
    {
        public MediaPageResult Videos = new MediaPageResult();
        public CreatorInfo Profile;
        public CreatorInfo[] People;
        public string[] Words;
        public bool AuthExpired, LoginRequired, Canceled;
        public string ErrorKind;
        public long CooldownSec;
        public string Error => Videos.ErrorMessage;
    }

    public sealed partial class DouyinMediaSource
    {
        [Serializable]
        private sealed class BrowseDto
        {
            public bool ok, hasMore, authExpired, loginRequired, canceled;
            public string error, nextCursor, errorKind;
            public long cooldownSec;
            public CreatorInfo profile;
            public CreatorInfo[] people;
            public string[] words;
            public AwemeDto[] items;
        }

#if UNITY_EDITOR
        public Func<string,string,string,CancellationToken,Task<BrowseResult>> PreviewRequest;
#endif
        private string _section, _value;
        private SearchSortType _searchSort = SearchSortType.Default;
        private SearchPublishTime _searchPublishTime = SearchPublishTime.Any;
        public bool IsCollection => !string.IsNullOrEmpty(_section);
        public void SelectCollection(string section, string value)
        {
            _section = section;
            _value = value;
            if (section != "search")
            {
                _searchSort = SearchSortType.Default;
                _searchPublishTime = SearchPublishTime.Any;
            }
            DiscardCandidateMetadata();
        }

        public void SetSearchFilters(SearchSortType sortType, SearchPublishTime publishTime)
        {
            _searchSort = sortType;
            _searchPublishTime = publishTime;
        }

        public string Cover(string id) => !string.IsNullOrEmpty(id) && _metaById.TryGet(id, out var a) ? a.cover : null;
        public bool IsLiked(string id) => !string.IsNullOrEmpty(id) && _metaById.TryGet(id, out var a) && a.userDigged;
        public string AuthorId(string id) => !string.IsNullOrEmpty(id) && _metaById.TryGet(id, out var a) ? a.authorSecUid : null;

        private static BrowseResult Failure(string error, string errorKind = null) => new BrowseResult {
            ErrorKind = errorKind,
            Videos = new MediaPageResult { Error = PlaybackErrorKind.NetworkError,
                ErrorMessage = string.IsNullOrEmpty(error) ? "暂时无法获取内容" : error }
        };

        private async Task<MediaPageResult> LoadCollectionPage(string section, string value, string cursor, CancellationToken ct)
        {
            BrowseResult response;
            FormatChannelId formatChannel;
            bool isFormatChannel = FormatChannelCatalog.TryParseKey(section, out formatChannel);
            if (section == "search")
                response = await SearchVideosAsync(value, cursor, _searchSort, _searchPublishTime, ct);
            else if (isFormatChannel)
                response = await SearchVideosAsync(value, cursor, SearchSortType.Default, SearchPublishTime.Any, ct);
            else
                response = await BrowseAsync(section, value, cursor, ct);
            // A superseded page is not the end of the playback queue.
            if (response.Canceled) throw new OperationCanceledException(ct);
            if (section == "search") SearchIntentParser.Prioritize(response.Videos.Items, SearchIntentParser.Parse(value));
            else if (isFormatChannel && response.Videos.Items != null)
            {
                if (formatChannel == FormatChannelId.Flat2DLandscape)
                {
                    response.Videos.Items.RemoveAll(item => !FormatChannelCatalog.MatchesChannel(item, formatChannel));
                }
                else
                {
                    for (int i = 0; i < response.Videos.Items.Count; i++)
                        FormatChannelCatalog.MatchAndApplyChannelHint(response.Videos.Items[i], formatChannel);
                }
            }
            return response.Videos;
        }

        public Task<BrowseResult> BrowseAsync(string section, string value, string cursor, CancellationToken ct) =>
            RequestAsync(section, value, cursor, null, false, ct);

        public async Task<BrowseResult> SearchVideosAsync(string keyword, string cursor, SearchSortType sortType, SearchPublishTime publishTime, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
#if UNITY_EDITOR
            if (PreviewRequest != null)
                return await PreviewRequest("search", keyword ?? "", cursor ?? "", ct);
#endif
#if UNITY_ANDROID && !UNITY_EDITOR && ENABLE_PERSONAL_DOUYIN
            return await BridgeCallJsonAsync<BrowseResult>(cb =>
                _bridge.Call("searchVideosAsync", keyword ?? "", cursor ?? "", (int)sortType, (int)publishTime, cb),
                DecodeBrowse,
                (kind, message) =>
                {
                    if (kind == "timeout") CancelOnlineSearch();
                    return Failure(message, kind);
                },
                ct,
                BridgeCall.DefaultTimeoutMs,
                CancelOnlineSearch);
#else
            await Task.CompletedTask;
            return Failure("在线内容需使用头显个人版");
#endif
        }

        public Task<BrowseResult> FollowAsync(CreatorInfo person, bool follow, CancellationToken ct) =>
            RequestAsync(null, null, null, person, follow, ct);

        public void CancelOnlineSearch()
        {
#if UNITY_ANDROID && !UNITY_EDITOR && ENABLE_PERSONAL_DOUYIN
            try { _bridge?.Call("cancelSearch"); }
            catch (Exception ex) { Debug.LogWarning("[Search] Cancel failed: " + ex.GetType().Name); }
#endif
        }

        private async Task<BrowseResult> RequestAsync(string section, string value, string cursor, CreatorInfo person, bool follow, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
#if UNITY_EDITOR
            if (PreviewRequest!=null)
                return await PreviewRequest(person==null ? section : follow ? "follow" : "unfollow",person?.secUid ?? value,cursor,ct);
#endif
#if UNITY_ANDROID && !UNITY_EDITOR && ENABLE_PERSONAL_DOUYIN
            return await BridgeCallJsonAsync<BrowseResult>(cb =>
            {
                if (person != null) _bridge.Call("setFollowAsync", person.secUid ?? "", person.uid ?? "", follow, cb);
                else if (section == "recommend")
                {
                    int.TryParse(cursor, out int refreshIndex);
                    _bridge.Call("fetchFeedPageAsync", 12, string.IsNullOrEmpty(cursor), true, Math.Max(1,refreshIndex), cb);
                }
                else if (section == "followFeed")
                {
                    long.TryParse(cursor, out long at);
                    _bridge.Call("fetchFollowFeedIsolatedAsync", at, true, cb);
                }
                else _bridge.Call("browseAsync", section, value ?? "", cursor ?? "", cb);
            }, DecodeBrowse, (kind, message) =>
            {
                if (kind == "timeout" && section == "search") CancelOnlineSearch();
                return Failure(message, kind);
            }, ct);
#else
            await Task.CompletedTask;
            return Failure("在线内容需使用头显个人版");
#endif
        }

        public BrowseResult DecodeBrowse(string json)
        {
            BrowseDto dto;
            try { dto = JsonUtility.FromJson<BrowseDto>(json); }
            catch (Exception) { return Failure("响应格式错误", "parse"); }
            if (dto == null) return Failure("响应格式错误", "parse");
            bool canceled = dto.canceled || dto.errorKind == "canceled";
            var result = dto.ok || canceled ? new BrowseResult() : Failure(dto.error);
            result.LoginRequired = dto.loginRequired;
            result.CooldownSec = dto.cooldownSec;
            result.ErrorKind = dto.errorKind;
            result.Canceled = canceled;
            if (canceled) return result;
            if (!dto.ok)
            {
                result.AuthExpired = dto.authExpired;
                if (result.AuthExpired) NotifyAuthExpired();
                return result;
            }
            if (dto.profile != null && dto.profile.self && !string.IsNullOrEmpty(dto.profile.secUid))
            {
                NotifyIdentityFromProfile(dto.profile);
            }
            result.Profile = dto.profile;
            result.People = dto.people;
            result.Words = dto.words;
            var page = result.Videos;
            page.NextCursor = dto.nextCursor ?? "";
            page.HasMore = dto.hasMore && page.NextCursor.Length > 0;
            if (dto.items == null) return result;
            var seen = new System.Collections.Generic.HashSet<string>();
            foreach (var a in dto.items)
            {
                if (a == null || string.IsNullOrEmpty(a.id) || string.IsNullOrEmpty(a.streamUrl) || !seen.Add(a.id)) continue;
                _metaById.Set(a.id, a);
                page.Items.Add(ToMedia(a));
            }
            return result;
        }

        private MediaItem ToMedia(AwemeDto a)
        {
            bool known = a.width > 0 && a.height > 0;
            var item = new MediaItem {
                Id = a.id, Title = a.title ?? "", Author = a.author ?? "", Uri = a.streamUrl,
                Width = known ? a.width : 1080, Height = known ? a.height : 1920, SizeKnown = known,
                IsSpatialVideo = a.isSpatialVideo, Hashtags = a.hashtags ?? Array.Empty<string>(),
                DurationSeconds = a.durationMs / 1000.0, LikeCount = a.diggCount,
                CreateTimeUtcSeconds = a.createTime, Capabilities = Capabilities.Clone()
            };
            MediaFormatClassifier.Classify(item);
            return item;
        }
    }
}
