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
        public bool AuthExpired;
        public string Error => Videos.ErrorMessage;
    }

    public sealed partial class DouyinMediaSource
    {
        [Serializable]
        private sealed class BrowseDto
        {
            public bool ok, hasMore, authExpired;
            public string error, nextCursor;
            public CreatorInfo profile;
            public CreatorInfo[] people;
            public string[] words;
            public AwemeDto[] items;
        }

#if UNITY_EDITOR
        public Func<string,string,string,CancellationToken,Task<BrowseResult>> PreviewRequest;
#endif
        private string _section, _value;
        public bool IsCollection => !string.IsNullOrEmpty(_section);
        public void SelectCollection(string section, string value)
        {
            _section = section;
            _value = value;
            DiscardCandidateMetadata();
        }

        public string Cover(string id) => _metaById.TryGetValue(id, out var a) ? a.cover : null;
        public bool IsLiked(string id) => _metaById.TryGetValue(id, out var a) && a.userDigged;
        public string AuthorId(string id) => _metaById.TryGetValue(id, out var a) ? a.authorSecUid : null;

        private static BrowseResult Failure(string error, bool authExpired = false) => new BrowseResult {
            AuthExpired = authExpired,
            Videos = new MediaPageResult { Error = PlaybackErrorKind.NetworkError,
                ErrorMessage = string.IsNullOrEmpty(error) ? "暂时无法获取内容" : error }
        };

        private async Task<MediaPageResult> LoadCollectionPage(string section, string value, string cursor, CancellationToken ct)
        {
            var response = await BrowseAsync(section, value, cursor, ct);
            return response.Videos;
        }

        public Task<BrowseResult> BrowseAsync(string section, string value, string cursor, CancellationToken ct) =>
            RequestAsync(section, value, cursor, null, false, ct);

        public Task<BrowseResult> FollowAsync(CreatorInfo person, bool follow, CancellationToken ct) =>
            RequestAsync(null, null, null, person, follow, ct);

        private async Task<BrowseResult> RequestAsync(string section, string value, string cursor, CreatorInfo person, bool follow, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
#if UNITY_EDITOR
            if (PreviewRequest!=null)
                return await PreviewRequest(person==null ? section : follow ? "follow" : "unfollow",person?.secUid ?? value,cursor,ct);
#endif
#if UNITY_ANDROID && !UNITY_EDITOR && ENABLE_PERSONAL_DOUYIN
            if (!EnsureInitialized()) return Failure("抖音服务暂不可用");
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                var tcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
                timeout.CancelAfter(18000);
                using (timeout.Token.Register(() => tcs.TrySetCanceled()))
                {
                    try
                    {
                        var cb = new JsonCallbackProxy(s => tcs.TrySetResult(s));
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
                        string json = await tcs.Task;
                        ct.ThrowIfCancellationRequested();
                        return DecodeBrowse(json);
                    }
                    catch (OperationCanceledException) { ct.ThrowIfCancellationRequested(); return Failure("请求超时，请重试"); }
                    catch (Exception) { return Failure("暂时无法获取内容"); }
                }
            }
#else
            await Task.CompletedTask;
            return Failure("在线内容需使用头显个人版");
#endif
        }

        public BrowseResult DecodeBrowse(string json)
        {
            BrowseDto dto;
            try { dto = JsonUtility.FromJson<BrowseDto>(json); }
            catch (ArgumentException) { return Failure("响应格式错误"); }
            if (dto == null || !dto.ok)
            {
                bool expired = dto != null && dto.authExpired;
                if (expired) NotifyAuthExpired();
                return Failure(dto?.error, expired);
            }
            if (dto.profile != null && dto.profile.self && !string.IsNullOrEmpty(dto.profile.secUid))
            {
                NotifyIdentityFromProfile(dto.profile);
            }
            var result = new BrowseResult { Profile = dto.profile, People = dto.people, Words = dto.words };
            var page = result.Videos;
            page.NextCursor = dto.nextCursor ?? "";
            page.HasMore = dto.hasMore && page.NextCursor.Length > 0;
            if (dto.items == null) return result;
            var seen = new System.Collections.Generic.HashSet<string>();
            foreach (var a in dto.items)
            {
                if (a == null || string.IsNullOrEmpty(a.id) || string.IsNullOrEmpty(a.streamUrl) || !seen.Add(a.id)) continue;
                _metaById[a.id] = a;
                page.Items.Add(ToMedia(a));
            }
            return result;
        }

        private MediaItem ToMedia(AwemeDto a) => new MediaItem {
            Id = a.id, Title = a.title ?? "", Author = a.author ?? "", Uri = a.streamUrl,
            Width = a.width > 0 ? a.width : 1080, Height = a.height > 0 ? a.height : 1920,
            DurationSeconds = a.durationMs / 1000.0, Capabilities = Capabilities.Clone()
        };
    }
}
