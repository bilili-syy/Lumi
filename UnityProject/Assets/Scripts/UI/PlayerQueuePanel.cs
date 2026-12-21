using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using PhotonVR.Core;
using PhotonVR.Sources;
using UnityEngine;
using UnityEngine.UI;
using static PhotonVR.Core.DiscoveryCatalog;

namespace PhotonVR.UI
{
    public sealed partial class PlayerQueuePanel : MonoBehaviour
    {
        private enum SearchScope
        {
            OnlineVideo = 0,
            LiveRoom = 1,
            CurrentQueue = 2
        }

        [SerializeField] private Texture2D[] localCovers;
        private static readonly string[] HomeLabels = {"推荐","关注","本地","播放队列","最近看过","继续观看","分类"};
        private static readonly string[] HomeKeys = {"recommend","followFeed","local","current","recent","resume","categories"};
        private static readonly string[] LiveLabels = {"推荐直播","关注直播","搜索直播"};
        private static readonly string[] LiveKeys = {"liveRecommend","liveFollowing","liveSearchEntry"};
        private static readonly string[] MeLabels = {"作品","喜欢","收藏","关注","粉丝","观看历史","本机记录"};
        private static readonly string[] MeKeys = {"mine","liked","saved","following","followers","history","recent"};
        private static readonly string[] Categories = {"美食","旅行","音乐","影视","运动","科技"};
        private readonly Dictionary<string,SpatialGlassButton> buttons = new Dictionary<string,SpatialGlassButton>();
        private readonly Dictionary<string,Text> labels = new Dictionary<string,Text>();
        private readonly List<CreatorInfo> people = new List<CreatorInfo>();
        private readonly List<string> keywords = new List<string>();
        private readonly List<string> hot = new List<string>();
        private readonly Cell[] cells = new Cell[8];
        private MediaPageResult page = new MediaPageResult();
        private MinimalPlayerController owner;
        private CreatorInfo person, previousPerson;
        private MediaPageResult previousPage;
        private readonly List<CreatorInfo> previousPeople=new List<CreatorInfo>();
        private DiscoveryImage portrait;
        private string section, value, term = "", error, priorTab, priorView, feedback;
        private int start, previousStart;
        private bool busy, online, followingBusy, hotPending, continuous = true, showingHot, selfLoaded;
        private SearchScope searchScope = SearchScope.OnlineVideo;
        private bool _preferLiveSearchOnce;
        private long _boundIdentityEpoch = -1;
        // R15: Preserved search session state within the SAME identity epoch so closing & reopening Search resumes cleanly.
        private bool _hasSavedSearch;
        private long _savedSearchEpoch = -1;
        private string _savedSearchTerm = "";
        private SearchScope _savedSearchScope = SearchScope.OnlineVideo;
        private string _savedSearchSection = "filter";
        private MediaPageResult _savedSearchPage;
        private int _savedSearchStart;
        private bool _savedSearchOnline;
        private bool _savedSearchContinuous = true;
        private float confirmUntil, entranceProgress = 1f;
        private CancellationTokenSource pending, lifetime;
        private TouchScreenKeyboard keyboard;
        public string View { get; private set; }
        public bool Editing { get; private set; }
        public float EntranceScale => entranceProgress >= 1f || SpatialGlassButton.ReducedMotion
            ? 1f
            : Mathf.Lerp(0.94f, 1f, 1f - (1f - entranceProgress) * (1f - entranceProgress) * (1f - entranceProgress));
        private bool Search => View == "search";
        private bool Home => View == "home";
        private bool Live => View == "live";
        private bool Me => View == "me";
        private bool People => section == "following" || section == "followers";
        private int Count => People ? people.Count : page.Items.Count;
        private bool profileReady;
        private bool NeedLogin => section == "followFeed" || (section == "liveFollowing" && !(owner != null && owner.LiveSource != null && owner.LiveSource.IsMockMode)) || (Me && section != "recent");
        private bool Restricted => NeedLogin && !owner.SignedIn;
        private bool CanFollow => profileReady && View == "author" && person != null && !person.self && !string.IsNullOrEmpty(person.secUid);
        private bool IsHistory => section == "recent" || section == "resume";
        private bool HasOnlineVideo => owner != null && owner.Online != null;
        private bool HasLiveSearch => owner != null && owner.LiveSource != null && owner.LiveSource.IsAvailable;
        private bool CanSwitchSearchScope => HasOnlineVideo || HasLiveSearch;
        private bool IsLiveSearchMode => Search && searchScope == SearchScope.LiveRoom;
        private bool IsRemoteSearchSection => section == "search" || section == "liveSearch";
        public void Configure(Texture2D[] covers) => localCovers = covers;

        private SearchScope DefaultSearchScope(bool preferLive = false)
        {
            if (preferLive && HasLiveSearch) return SearchScope.LiveRoom;
            if (HasOnlineVideo) return SearchScope.OnlineVideo;
            if (HasLiveSearch) return SearchScope.LiveRoom;
            return SearchScope.CurrentQueue;
        }

        private SearchScope NormalizeSearchScope(SearchScope scope)
        {
            if (scope == SearchScope.OnlineVideo && !HasOnlineVideo)
                return HasLiveSearch ? SearchScope.LiveRoom : SearchScope.CurrentQueue;
            if (scope == SearchScope.LiveRoom && !HasLiveSearch)
                return HasOnlineVideo ? SearchScope.OnlineVideo : SearchScope.CurrentQueue;
            return scope;
        }

        private SearchScope NextSearchScope(SearchScope current)
        {
            for (int step = 1; step <= 3; step++)
            {
                var candidate = (SearchScope)(((int)current + step) % 3);
                if (candidate == SearchScope.OnlineVideo && !HasOnlineVideo) continue;
                if (candidate == SearchScope.LiveRoom && !HasLiveSearch) continue;
                return candidate;
            }
            return SearchScope.CurrentQueue;
        }

        private void NavigateToLiveSearch()
        {
            bool reuseSavedLive = _hasSavedSearch && owner != null && _savedSearchEpoch == owner.IdentityEpoch &&
                                  _savedSearchScope == SearchScope.LiveRoom;
            if (!reuseSavedLive)
            {
                _hasSavedSearch = false;
                _savedSearchPage = null;
            }
            _preferLiveSearchOnce = true;
            Navigate("search");
        }

        private void Awake()
        {
            foreach (var button in GetComponentsInChildren<SpatialGlassButton>(true)) buttons.Add(button.name.Substring(4),button);
            foreach (var text in GetComponentsInChildren<Text>(true))
            {
                SpatialFontUtility.ApplyChineseFont(text);
                labels[text.transform.parent.name] = text;
            }
            portrait = transform.Find("ProfileImage").GetComponent<DiscoveryImage>();
            for (int i=0;i<cells.Length;i++)
            {
                int slot=i;
                cells[i]=new Cell(buttons["QueueItem"+i]);
                cells[i].Button.Clicked += () => Choose(slot);
            }
            for (int i=0;i<7;i++)
            {
                int slot=i;
                buttons["Section"+i].Clicked += () =>
                {
                    if (Live)
                    {
                        if (slot < LiveKeys.Length)
                        {
                            if (LiveKeys[slot] == "liveSearchEntry") NavigateToLiveSearch();
                            else Load(LiveKeys[slot]);
                        }
                    }
                    else
                    {
                        Load((Home ? HomeKeys : MeKeys)[slot]);
                    }
                };
            }
            for (int i=0;i<6;i++)
            {
                int slot=i;
                buttons["Keyword"+i].Clicked += () => { if(slot<keywords.Count) Submit(keywords[slot]); };
            }
            buttons["BrowseHome"].Clicked += () => Navigate("home");
            if (buttons.TryGetValue("BrowseLive", out var liveTabButton)) liveTabButton.Clicked += () => Navigate("live");
            buttons["BrowseSearch"].Clicked += () => {
                if (Live && !(_hasSavedSearch && owner != null && _savedSearchEpoch == owner.IdentityEpoch))
                    _preferLiveSearchOnce = true;
                Navigate("search");
            };
            buttons["BrowseMe"].Clicked += () => Navigate("me");
            buttons["BrowseAction"].Clicked += Action;
            buttons["BrowseBack"].Clicked += Back;
            buttons["BrowseExtra"].Clicked += Extra;
            buttons["Query"].Clicked += BeginEdit;
            buttons["SearchSubmit"].Clicked += () => Submit(term);
            buttons["SearchScope"].Clicked += () => {
                EndEdit();
                searchScope = NextSearchScope(searchScope);
                if (!string.IsNullOrWhiteSpace(term))
                {
                    if (searchScope == SearchScope.OnlineVideo) Load("search", term);
                    else if (searchScope == SearchScope.LiveRoom) Load("liveSearch", term);
                    else Filter(term);
                }
                else
                {
                    if (searchScope == SearchScope.LiveRoom) ResetLiveSearchPrompt("");
                    else Filter("");
                }
            };
            buttons["QueueClose"].Clicked += () => owner.ExitLibrary();
            buttons["QueueNext"].Clicked += () => Turn(1);
            buttons["QueuePrev"].Clicked += () => Turn(-1);
            buttons["RetryBrowse"].Clicked += () => {
                if (Restricted && owner.Online != null) owner.ManageAccount();
                else if (page.HasMore) Turn(1);
                else Load(section,value);
            };
        }

        public void ResetSessionStateForIdentityChange()
        {
            EndEdit();
            CancelPage();
            _hasSavedSearch = false;
            _savedSearchEpoch = -1;
            _savedSearchTerm = "";
            _savedSearchScope = SearchScope.OnlineVideo;
            _savedSearchPage = null;
            _savedSearchStart = 0;
            _savedSearchSection = "filter";
            _preferLiveSearchOnce = false;
            term = "";
            person = null;
            previousPerson = null;
            previousPage = null;
            previousPeople.Clear();
            page = new MediaPageResult();
            people.Clear();
            keywords.Clear();
            selfLoaded = false;
            profileReady = false;
            error = feedback = null;
            if (isActiveAndEnabled && owner != null)
            {
                _boundIdentityEpoch = owner.IdentityEpoch;
                Navigate(View ?? "home");
            }
        }

        private void CaptureSearchSnapshot()
        {
            if (!Search || owner == null) return;
            _hasSavedSearch = true;
            _savedSearchEpoch = owner.IdentityEpoch;
            _savedSearchTerm = term ?? "";
            _savedSearchScope = searchScope;
            _savedSearchSection = section ?? (searchScope == SearchScope.LiveRoom ? "liveFilter" : "filter");
            _savedSearchStart = start;
            _savedSearchOnline = online;
            _savedSearchContinuous = continuous;
            _savedSearchPage = new MediaPageResult
            {
                Items = new List<MediaItem>(page.Items),
                HasMore = page.HasMore,
                NextCursor = page.NextCursor
            };
        }

        public void Show(MinimalPlayerController controller,string view)
        {
            owner = controller;
            owner.SyncIdentityContext();
            if (_boundIdentityEpoch != owner.IdentityEpoch)
            {
                _boundIdentityEpoch = owner.IdentityEpoch;
                _hasSavedSearch = false;
                _savedSearchPage = null;
                term = "";
                continuous = true;
            }
            searchScope = DefaultSearchScope();
            priorView = null;
            selfLoaded = false;
            entranceProgress = SpatialGlassButton.ReducedMotion ? 1f : 0f;
            lifetime?.Cancel(); lifetime?.Dispose();
            lifetime = new CancellationTokenSource();
            Navigate(view);
        }
        private void Navigate(string view)
        {
            if (Search && view != "search") CaptureSearchSnapshot();
            EndEdit();
            View = view;
            person = null;
            selfLoaded = false;
            priorView = null;
            previousPage=null; previousPerson=null; previousPeople.Clear();
            showingHot = false;
            owner?.SyncRailActive(View);
            if (Home) Load(owner.PlayingSelection ? "current" : owner.PlayingOnline ?
                (owner.Online.Channel == DouyinChannel.Following ? "followFeed" : "recommend") : "local");
            else if (Live) Load(owner.LiveSource != null && owner.IsPlayingLive && owner.LiveSource.Mode == LiveFeedMode.Following ? "liveFollowing" : "liveRecommend");
            else if (Me) Load(owner.SignedIn ? "mine" : "recent");
            else if (Search)
            {
                bool preferLive = _preferLiveSearchOnce;
                _preferLiveSearchOnce = false;
                bool canRestoreSaved = _hasSavedSearch && owner != null && _savedSearchEpoch == owner.IdentityEpoch &&
                                       (!preferLive || _savedSearchScope == SearchScope.LiveRoom);
                if (canRestoreSaved)
                {
                    term = _savedSearchTerm;
                    searchScope = NormalizeSearchScope(_savedSearchScope);
                    section = _savedSearchSection;
                    value = IsRemoteSearchSection ? term : "";
                    start = _savedSearchStart;
                    online = _savedSearchOnline;
                    continuous = _savedSearchContinuous;
                    error = feedback = null;
                    if (IsRemoteSearchSection && _savedSearchPage != null)
                    {
                        page = new MediaPageResult
                        {
                            Items = new List<MediaItem>(_savedSearchPage.Items),
                            HasMore = _savedSearchPage.HasMore,
                            NextCursor = _savedSearchPage.NextCursor
                        };
                        Render();
                    }
                    else if (searchScope == SearchScope.LiveRoom)
                    {
                        ResetLiveSearchPrompt(term);
                    }
                    else
                    {
                        Filter(term);
                    }
                    LoadHot();
                }
                else
                {
                    term = "";
                    searchScope = DefaultSearchScope(preferLive);
                    if (searchScope == SearchScope.LiveRoom) ResetLiveSearchPrompt("");
                    else Filter("");
                    LoadHot();
                }
            }
            else
            {
                var item=owner.Playback.CommittedItem;
                Author(new CreatorInfo { name=item?.Author, secUid=owner.PlayingOnline && item!=null ? owner.Online.AuthorId(item.Id) : null });
            }
        }
        private void Author(CreatorInfo info)
        {
            if (View != "author") { priorView=View; priorTab=section; previousStart=start; }
            View="author";
            profileReady=false;
            person=info;
            owner?.SyncRailActive(View);
            if (!string.IsNullOrEmpty(info.secUid)) Load("posts",info.secUid);
            else Load("sameAuthor",info.name ?? "");
        }
        public void Back()
        {
            if (Editing) { EndEdit(); Render(); return; }
            if (View == "author" && priorView != null)
            {
                CancelPage();
                View=priorView; priorView=null; person=previousPerson;
                selfLoaded = View == "me" && person != null && !string.IsNullOrEmpty(person.secUid);
                section=priorTab; value=""; start=previousStart;
                page=previousPage; previousPage=null; previousPerson=null;
                people.Clear(); people.AddRange(previousPeople); previousPeople.Clear();
                error=feedback=null; confirmUntil=0;
                owner?.SyncRailActive(View);
                Render();
            }
            else if (Search && IsRemoteSearchSection)
            {
                if (searchScope == SearchScope.LiveRoom) ResetLiveSearchPrompt(term);
                else Filter(term);
            }
            else if (Search && term.Length > 0)
            {
                if (searchScope == SearchScope.LiveRoom) ResetLiveSearchPrompt("");
                else Filter("");
            }
            else if (!Home) Navigate("home");
            else owner.ExitLibrary();
        }
        private void OnDisable()
        {
            if (Search) CaptureSearchSnapshot();
            EndEdit();
            CancelPage();
            lifetime?.Cancel(); lifetime?.Dispose(); lifetime=null;
            page=new MediaPageResult(); people.Clear(); person=null; followingBusy=hotPending=selfLoaded=false;
            entranceProgress=1f;
            hot.Clear(); keywords.Clear();
            previousPage=null; previousPerson=null; previousPeople.Clear();
        }
        private void CancelPage()
        {
            pending?.Cancel(); pending?.Dispose(); pending=null;
            busy=false;
        }
        private async void LoadHot()
        {
            if (owner.Online == null || hot.Count>0 || hotPending) return;
            var ct=lifetime.Token;
            hotPending=true;
            try
            {
                var response=await owner.Online.BrowseAsync("hot","","",ct);
                if (ct.IsCancellationRequested) return;
                if (response.Words!=null) hot.AddRange(response.Words);
                hotPending=false;
                if (Search) Render();
            }
            catch (OperationCanceledException) { }
        }
        private async void Load(string key,string argument="",int first=0,bool append=false)
        {
            CancelPage();
            pending=new CancellationTokenSource();
            var ct=pending.Token;
            long capturedEpoch = owner != null ? owner.IdentityEpoch : -1;
            EndEdit();
            section=key; value=argument; confirmUntil=0; feedback=error=null;
            if (!append) { start=0; page=new MediaPageResult(); people.Clear(); }
            int previousCount=Count;
            busy=true;
            Render();
            try
            {
                if (Me && owner.SignedIn && !selfLoaded)
                {
                    var profile=await owner.Online.BrowseAsync("self","","",ct);
                    ct.ThrowIfCancellationRequested();
                    if (owner.IdentityEpoch != capturedEpoch) return;
                    if (profile.Profile != null)
                    {
                        person = profile.Profile;
                        selfLoaded = !string.IsNullOrEmpty(profile.Profile.secUid);
                    }
                    else
                    {
                        person = new CreatorInfo { name = profile.AuthExpired ? "登录已失效" : "资料暂不可用", self = true };
                    }
                    Render();
                }
                if (Restricted) return;
                if (key=="posts" && !append)
                {
                    var author=await owner.Online.BrowseAsync("author",argument,"",ct);
                    ct.ThrowIfCancellationRequested();
                    if (owner.IdentityEpoch != capturedEpoch) return;
                    profileReady=author.Profile!=null && author.Profile.secUid==argument;
                    if (profileReady) person=author.Profile;
                    Render();
                }
                if (key == "liveRecommend" || key == "liveFollowing")
                {
                    if (owner.LiveSource == null || !owner.LiveSource.IsAvailable)
                    {
                        error = "请在头显个人版中使用在线直播";
                        return;
                    }
                    online = true;
                    LiveFeedMode mode = key == "liveFollowing" ? LiveFeedMode.Following : LiveFeedMode.Recommend;
                    string cursor = append ? page.NextCursor : "";
                    var liveResult = await owner.LiveSource.FetchRoomsPageAsync(mode, cursor, 12, ct);
                    ct.ThrowIfCancellationRequested();
                    if (owner.IdentityEpoch != capturedEpoch) return;
                    if (liveResult == null) { error = "直播加载失败，请重试"; return; }
                    if (liveResult.Error != PlaybackErrorKind.None)
                    {
                        error = string.IsNullOrEmpty(liveResult.ErrorMessage) ? "直播加载失败，请重试" : liveResult.ErrorMessage;
                        return;
                    }
                    var ids = new HashSet<string>();
                    foreach (var existing in page.Items) ids.Add(existing.Id);
                    page.Items.AddRange(MediaSourceHelpers.Deduplicate(liveResult.Items, ids));
                    page.NextCursor = liveResult.NextCursor ?? "";
                    page.HasMore = liveResult.HasMore && (cursor != page.NextCursor || mode == LiveFeedMode.Recommend);
                }
                else if (key == "liveSearch")
                {
                    if (owner.LiveSource == null || !owner.LiveSource.IsAvailable)
                    {
                        error = "请在头显个人版中使用在线直播搜索";
                        return;
                    }
                    online = true;
                    string cursor = append ? page.NextCursor : "";
                    var liveResult = await owner.LiveSource.SearchRoomsAsync(argument, cursor, 12, ct);
                    ct.ThrowIfCancellationRequested();
                    if (owner.IdentityEpoch != capturedEpoch) return;
                    if (liveResult == null) { error = "直播搜索失败，请重试或直接输入直播间号"; return; }
                    if (liveResult.Error != PlaybackErrorKind.None)
                    {
                        error = FormatLiveSearchError(liveResult.ErrorMessage);
                        return;
                    }
                    var ids = new HashSet<string>();
                    foreach (var existing in page.Items) ids.Add(existing.Id);
                    page.Items.AddRange(MediaSourceHelpers.Deduplicate(liveResult.Items, ids));
                    page.NextCursor = liveResult.NextCursor ?? "";
                    page.HasMore = liveResult.HasMore && !string.IsNullOrEmpty(page.NextCursor) && cursor != page.NextCursor;
                }
                else if (key=="local" || key=="sameAuthor" || IsHistory)
                {
                    online=key=="sameAuthor" && owner.PlayingOnline;
                    var items=online ? owner.Playback.CopyQueueSnapshot() : IsHistory ? await owner.RecentItems(key=="resume",ct) : await owner.LocalItems(ct);
                    ct.ThrowIfCancellationRequested();
                    if (owner.IdentityEpoch != capturedEpoch) return;
                    page.Items=key=="sameAuthor" ? DiscoveryCatalog.Filter(items,argument,true) : items;
                }
                else if (key=="current" || key=="categories" || (key=="recommend" || key=="followFeed") && owner.PlayingOnline &&
                    !owner.Online.IsCollection && (key=="recommend") == (owner.Online.Channel==DouyinChannel.Recommend))
                {
                    online=owner.PlayingOnline;
                    if (append && Count==owner.Playback.QueueCount) await owner.Playback.LoadNextPageAsync();
                    ct.ThrowIfCancellationRequested();
                    if (owner.IdentityEpoch != capturedEpoch) return;
                    page.Items=owner.Playback.CopyQueueSnapshot();
                    page.HasMore=owner.Playback.HasMorePages;
                    page.NextCursor=owner.Playback.NextCursor;
                }
                else if (owner.Online == null) error="请在头显个人版中使用在线频道";
                else
                {
                    online=true;
                    string cursor=append ? page.NextCursor : "";
                    var result=await owner.Online.BrowseAsync(key,argument,cursor,ct);
                    ct.ThrowIfCancellationRequested();
                    if (owner.IdentityEpoch != capturedEpoch) return;
                    if (!string.IsNullOrEmpty(result.Error))
                    {
                        error = key == "search" && IsRiskControlError(result.Error)
                            ? result.Error + "\n可点「范围」切换至「当前队列」或「抖音直播」（支持房间号直达）"
                            : result.Error;
                        return;
                    }
                    if (People)
                    {
                        var ids=new HashSet<string>();
                        foreach(var p in people) ids.Add(p.secUid);
                        if (result.People!=null) foreach(var p in result.People)
                            if(p!=null && !string.IsNullOrEmpty(p.secUid) && ids.Add(p.secUid)) people.Add(p);
                    }
                    else
                    {
                        var ids=new HashSet<string>();
                        foreach(var item in page.Items) ids.Add(item.Id);
                        page.Items.AddRange(MediaSourceHelpers.Deduplicate(result.Videos.Items,ids));
                    }
                    page.NextCursor=result.Videos.NextCursor;
                    page.HasMore=result.Videos.HasMore && (cursor!=page.NextCursor || key=="recommend");
                }
                start=first < Count ? first : Mathf.Max(0,(Count-1)/8*8);
                if (append && previousCount >= Count) feedback="本页没有新内容";
                if (!append && first==0 && (key=="current" || key=="recommend" || key=="followFeed" || key=="local" || key=="liveRecommend" || key=="liveFollowing"))
                {
                    int current=MinimalPlayerController.FindItemIndex(page.Items, owner.Playback.CommittedItem);
                    if(current>=0) start=current/8*8;
                }
                if (Search) CaptureSearchSnapshot();
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { if (!ct.IsCancellationRequested) { error="内容加载失败，请重试"; Debug.LogWarning("[Library] "+ex.GetType().Name); } }
            finally
            {
                if (!ct.IsCancellationRequested && (owner == null || owner.IdentityEpoch == capturedEpoch))
                {
                    if (append && error!=null && first<Count) start=first;
                    busy=false;
                    Render();
                }
            }
        }
        public void Turn(int direction)
        {
            if (busy || Editing) return;
            int next=start+direction*8;
            if (direction>0 && page.HasMore && next+8>Count)
            {
                // A remote batch may contain only part of the final row.
                Load(section,value,Math.Min(next,Count/8*8),true);
            }
            else if (next>=0 && next<Count) { start=next; feedback=null; if (Search) CaptureSearchSnapshot(); Render(); }
        }
        private async void Choose(int slot)
        {
            int index=start+slot;
            if (busy || index>=Count) return;
            if (People)
            {
                previousPerson=person;
                previousPeople.Clear(); previousPeople.AddRange(people);
                previousPage=page;
                Author(people[index]);
                return;
            }
            var item=page.Items[index];
            if (item != null && item.IsLive)
            {
                if (owner.LiveSource == null) { feedback = "当前构建暂不支持直播"; Render(); return; }
                LiveFeedMode liveMode = section == "liveFollowing" ? LiveFeedMode.Following : LiveFeedMode.Recommend;
                bool activeSameLiveQueue = owner.Playback != null &&
                                           owner.Playback.ActiveSource == owner.LiveSource &&
                                           (section == "liveFilter" || owner.LiveSource.Mode == liveMode);
                if (activeSameLiveQueue)
                {
                    int at = MinimalPlayerController.FindItemIndex(owner.Playback.CopyQueueSnapshot(), item);
                    if (at >= 0)
                    {
                        owner.ExitLibrary();
                        if (at != owner.Playback.CurrentIndex) owner.Playback.SelectIndex(at);
                        return;
                    }
                }
                if (item.NeedsStreamResolve)
                {
                    CancelPage();
                    pending = new CancellationTokenSource();
                    var ct = pending.Token;
                    long capturedEpoch = owner.IdentityEpoch;
                    busy = true;
                    feedback = "正在进入直播间…";
                    Render();
                    try
                    {
                        MediaItem resolved = await owner.LiveSource.ResolveLiveRoomAsync(item.LiveWebRid, ct);
                        if (ct.IsCancellationRequested || owner.IdentityEpoch != capturedEpoch) return;
                        if (resolved == null || string.IsNullOrEmpty(resolved.Uri))
                        {
                            feedback = "主播已下播或暂不可观看";
                            return;
                        }
                        page.Items[index] = resolved;
                        owner.PlaySelectedLive(liveMode, page, index);
                    }
                    catch (OperationCanceledException) { }
                    catch (Exception ex)
                    {
                        if (!ct.IsCancellationRequested)
                        {
                            feedback = "进入直播间失败，请重试";
                            Debug.LogWarning("[Library] LiveResolve " + ex.GetType().Name);
                        }
                    }
                    finally
                    {
                        if (!ct.IsCancellationRequested && (owner == null || owner.IdentityEpoch == capturedEpoch))
                        {
                            busy = false;
                            Render();
                        }
                    }
                    return;
                }
                owner.PlaySelectedLive(liveMode, page, index);
                return;
            }
            if (IsHistory && string.IsNullOrEmpty(item.Uri))
            {
                if (owner.Online == null) { feedback="该视频暂不可用"; Render(); return; }
                CancelPage();
                pending=new CancellationTokenSource();
                var ct=pending.Token;
                busy=true; feedback=null; Render();
                try
                {
                    var detail=await owner.Online.BrowseAsync("detail",item.Id,"",ct);
                    if (ct.IsCancellationRequested) return;
                    if (detail.Videos.Items.Count==0) { feedback=string.IsNullOrEmpty(detail.Error) ? "该视频暂不可用" : detail.Error; return; }
                    owner.PlaySelected("detail",item.Id,detail.Videos,0,true,false);
                }
                catch (OperationCanceledException) { }
                catch (Exception ex) { if (!ct.IsCancellationRequested) { feedback="该视频暂不可用"; Debug.LogWarning("[Library] "+ex.GetType().Name); } }
                finally { if (!ct.IsCancellationRequested) { busy=false; Render(); } }
                return;
            }
            if (IsHistory) { var one=new MediaPageResult(); one.Items.Add(item); owner.PlaySelected("recent","",one,0,false,false); return; }
            bool useActive = section=="current" || section=="categories" || section=="filter" && term.Length==0 ||
                !owner.PlayingSelection && (section=="recommend" || section=="followFeed" || section=="local") && MinimalPlayerController.FindItemIndex(owner.Playback.CopyQueueSnapshot(), item) >= 0;
            bool auto = AutoOption && continuous;
            owner.PlaySelected(useActive ? "current" : section,value,page,index,online,auto);
        }
        private bool AutoOption => Count > 0 && !People && !IsHistory && section != "liveSearch" && section != "liveFilter" && (View=="author" || section=="search" || section=="filter" && term.Length>0 || Me);
        private static bool IsRiskControlError(string msg) =>
            !string.IsNullOrEmpty(msg) && (msg.Contains("安全验证") || msg.Contains("风控") || msg.Contains("验证"));

        private static string FormatLiveSearchError(string msg)
        {
            if (string.IsNullOrEmpty(msg)) return "直播搜索失败，请重试或直接输入直播间号";
            if (IsRiskControlError(msg) && !msg.Contains("房间号"))
                return msg + "\n可直接输入直播间号进入";
            return msg;
        }

        private async void Action()
        {
            if (Home && section == "local") { owner.ToggleVideoImport(); return; }
            if (Home) { owner.QuickControls(); return; }
            if (Live) { Load(section); return; }
            if (Me) { if(owner.Online!=null) owner.ManageAccount(); else Navigate("home"); return; }
            if (Search)
            {
                EndEdit();
                showingHot=!showingHot;
                if (showingHot) { LoadHot(); Render(); }
                else if (searchScope == SearchScope.LiveRoom) ResetLiveSearchPrompt("");
                else Filter("");
                return;
            }
            if (!CanFollow || followingBusy) return;
            if (!owner.SignedIn) { owner.ManageAccount(); return; }
            if (person.followed && !Confirm()) return;
            var target=person;
            var ct=lifetime.Token;
            followingBusy=true; Render();
            try
            {
                var result=await owner.Online.FollowAsync(target,!target.followed,ct);
                if (ct.IsCancellationRequested) return;
                if (string.IsNullOrEmpty(result.Error))
                {
                    target.followed=!target.followed;
                    target.followers=Math.Max(0,target.followers+(target.followed ? 1 : -1));
                    if (person==target && previousPerson!=null) previousPerson.following=Math.Max(0,previousPerson.following+(target.followed ? 1 : -1));
                    if (person==target && !target.followed && priorTab=="following")
                    {
                        previousPeople.RemoveAll(p=>p.secUid==target.secUid);
                        previousStart=Mathf.Min(previousStart,Mathf.Max(0,(previousPeople.Count-1)/8*8));
                    }
                }
                if (person==target) feedback=string.IsNullOrEmpty(result.Error) ? (target.followed ? "已关注" : "已取消关注") : result.Error;
            }
            catch(OperationCanceledException) { }
            finally { if(!ct.IsCancellationRequested) { followingBusy=false; Render(); } }
        }
        private bool Confirm()
        {
            if(Time.unscaledTime<confirmUntil) { confirmUntil=0; return true; }
            confirmUntil=Time.unscaledTime+3;
            Render(); return false;
        }
        private void Extra()
        {
            if (AutoOption) { continuous=!continuous; if (Search) CaptureSearchSnapshot(); Render(); return; }
            if (Search && term.Length > 0 && !showingHot)
            {
                _hasSavedSearch = false;
                _savedSearchPage = null;
                if (searchScope == SearchScope.LiveRoom) ResetLiveSearchPrompt("");
                else Filter("");
                return;
            }
            if (!Confirm()) return;
            if (Search) { owner.ClearSearch(); Render(); }
            else if (IsHistory) { owner.ClearRecents(); Load(section); }
        }
        private void BeginEdit()
        {
            if (Editing) { EndEdit(); Render(); return; }
            Editing=true;
            showingHot=false;
            string placeholder = IsLiveSearchMode ? "输入主播名、关键词或房间号" : "输入标题、作者或关键词";
            if (TouchScreenKeyboard.isSupported) keyboard=TouchScreenKeyboard.Open(term,TouchScreenKeyboardType.Default,false,false,false,false,placeholder,64);
            Render();
        }
        private void EndEdit()
        {
            if (keyboard!=null) keyboard.active=false;
            keyboard=null; Editing=false;
        }
        private static string ClampSearchTerm(string input)
        {
            string s = input ?? "";
            if (s.Length > 64) s = s.Substring(0, char.IsHighSurrogate(s[63]) ? 63 : 64);
            return s;
        }
        private void ResetLiveSearchPrompt(string input)
        {
            CancelPage();
            term = ClampSearchTerm(input);
            section = "liveFilter";
            value = "";
            online = true;
            feedback = error = null;
            confirmUntil = 0;
            start = 0;
            var liveInQueue = new List<MediaItem>();
            if (owner?.Playback != null)
            {
                foreach (var item in owner.Playback.CopyQueueSnapshot())
                {
                    if (item != null && item.IsLive) liveInQueue.Add(item);
                }
            }
            page = new MediaPageResult { Items = liveInQueue.Count > 0 ? DiscoveryCatalog.Filter(liveInQueue, term) : liveInQueue };
            if (Search) CaptureSearchSnapshot();
            Render();
        }
        private void ApplySearchTyping(string input)
        {
            if (IsLiveSearchMode) ResetLiveSearchPrompt(input);
            else Filter(input);
        }
        public void Filter(string input)
        {
            CancelPage();
            term=ClampSearchTerm(input);
            section="filter"; value=""; online=owner.PlayingOnline;
            feedback=error=null; confirmUntil=0; start=0;
            page=new MediaPageResult { Items=DiscoveryCatalog.Filter(owner.Playback.CopyQueueSnapshot(),term) };
            if (Search) CaptureSearchSnapshot();
            Render();
        }
        private void Submit(string query)
        {
            EndEdit();
            term=(query ?? "").Trim();
            showingHot=false;
            if (term.Length==0)
            {
                if (IsLiveSearchMode) ResetLiveSearchPrompt("");
                else Filter("");
                return;
            }
            owner.RememberSearch(term);
            if (!Search)
            {
                View="search";
                searchScope=DefaultSearchScope(preferLive: false);
                owner?.SyncRailActive(View);
                LoadHot();
            }
            searchScope = NormalizeSearchScope(searchScope);
            if (searchScope == SearchScope.OnlineVideo) Load("search", term);
            else if (searchScope == SearchScope.LiveRoom) Load("liveSearch", term);
            else Filter(term);
        }
        internal void ImportChanged(bool reload)
        {
            if (!isActiveAndEnabled || !Home || section != "local") return;
            if (reload) Load("local"); else Render();
        }

        private void Update()
        {
            if (entranceProgress < 1f)
            {
                entranceProgress = SpatialGlassButton.ReducedMotion ? 1f : Mathf.Min(1f, entranceProgress + Time.unscaledDeltaTime / 0.13f);
            }
            if (confirmUntil>0 && Time.unscaledTime>=confirmUntil) { confirmUntil=0; Render(); }
            if (!Editing) return;
            if (keyboard!=null)
            {
                var status=keyboard.status;
                if (status==TouchScreenKeyboard.Status.Done)
                {
                    string kText = (keyboard.text ?? term ?? "").Trim();
                    if (kText.Length > 0) Submit(kText);
                    else { EndEdit(); ApplySearchTyping(""); }
                }
                else if (status!=TouchScreenKeyboard.Status.Visible) { EndEdit(); Render(); }
                else if (term!=keyboard.text) ApplySearchTyping(keyboard.text);
                return;
            }
            foreach (char c in Input.inputString)
            {
                if (c=='\r'||c=='\n') { Submit(term); break; }
                if (c=='\b' && term.Length>0) ApplySearchTyping(term.Substring(0,term.Length-(term.Length>1 && char.IsSurrogatePair(term,term.Length-2) ? 2 : 1)));
                else if (!char.IsControl(c) && term.Length<64) ApplySearchTyping(term+c);
            }
        }
    }
}
