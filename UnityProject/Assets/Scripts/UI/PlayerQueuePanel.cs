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
        private readonly SearchEditState keyboardState = new SearchEditState();

        private sealed class SavedSearchSnapshot
        {
            public long IdentityEpoch;
            public string Term;
            public string Value;
            public SearchScope Scope;
            public SearchSortType Sort;
            public SearchPublishTime PublishTime;
            public string Section;
            public MediaPageResult Page;
            public int Start;
            public bool Online;
            public bool Continuous;
        }

        [SerializeField] private Texture2D[] localCovers;
        private const string KeyboardUnsupportedNotice = "请点击下方热词或历史词，或连接外接键盘输入";
        private static readonly DateTime UnixEpochUtc = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        private static readonly string[] HomeLabels = {"推荐","关注","本地","播放队列","最近看过","继续观看","空间视频"};
        private static readonly string[] HomeKeys = {"recommend","followFeed","local","current","recent","resume","categories"};
        private static readonly string[] LiveLabels = {"推荐直播","关注直播","搜索直播"};
        private static readonly string[] LiveKeys = {"liveRecommend","liveFollowing","liveSearchEntry"};
        private static readonly string[] MeLabels = {"作品","喜欢","收藏","关注","粉丝","观看历史","本机记录"};
        private static readonly string[] MeKeys = {"mine","liked","saved","following","followers","history","recent"};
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
        private SearchSortType searchSort = SearchSortType.Default;
        private SearchPublishTime searchPublishTime = SearchPublishTime.Any;
        private readonly VideoSearchState _videoSearch = new VideoSearchState();
        private readonly FormatChannelCache _formatChannelCache = new FormatChannelCache();
        private FormatChannelId activeFormatChannel = FormatChannelId.Vr180;
        private bool _formatChannelNeedsLogin;
        private int _renderedCooldownSec;
        private float busyStartedAt;
        private int busyElapsedSec = -1;
        private GameObject fullTitleTooltip;
        private Text fullTitleTooltipLabel;
        private int hoveredCellSlot = -1;
        private float hoverStartedAt;
        private bool IsVideoSearch => Search && searchScope == SearchScope.OnlineVideo;
        private bool IsFormatTab => Home && (section == "categories" || FormatChannelCatalog.IsFormatChannelKey(section));
        private bool IsFormatChannelSection => FormatChannelCatalog.IsFormatChannelKey(section);
        private bool IsRemoteSearchOrChannel => section == "search" || section == "liveSearch" || IsFormatChannelSection;
        private bool SearchLoginRequired => (IsVideoSearch && section == "search" && _videoSearch.LoginRequired)
            || (IsFormatChannelSection && (_formatChannelNeedsLogin || _videoSearch.LoginRequired));
        private bool _preferLiveSearchOnce;
        private long _boundIdentityEpoch = -1;
        // R15: Preserved search session state within the SAME identity epoch so closing & reopening Search resumes cleanly.
        private SavedSearchSnapshot _savedSearch;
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
            bool reuseSavedLive = _savedSearch != null && owner != null &&
                                  _savedSearch.IdentityEpoch == owner.IdentityEpoch &&
                                  _savedSearch.Scope == SearchScope.LiveRoom;
            if (!reuseSavedLive) _savedSearch = null;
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
            var tipRoot = transform.Find("FullTitleTooltip");
            if (tipRoot != null)
            {
                fullTitleTooltip = tipRoot.gameObject;
                fullTitleTooltipLabel = tipRoot.GetComponentInChildren<Text>(true);
                if (fullTitleTooltipLabel != null) SpatialFontUtility.ApplyChineseFont(fullTitleTooltipLabel);
                fullTitleTooltip.SetActive(false);
            }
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
                buttons["Keyword"+i].Clicked += () =>
                {
                    if (IsFormatTab)
                    {
                        var specs = FormatChannelCatalog.GetAllSpecs();
                        if (slot < specs.Length) SelectFormatChannel(specs[slot].Id);
                    }
                    else if (slot < keywords.Count)
                    {
                        Submit(keywords[slot]);
                    }
                };
            }
            buttons["BrowseHome"].Clicked += () => Navigate("home");
            if (buttons.TryGetValue("BrowseLive", out var liveTabButton)) liveTabButton.Clicked += () => Navigate("live");
            buttons["BrowseSearch"].Clicked += () => {
                if (Live && !(_savedSearch != null && owner != null && _savedSearch.IdentityEpoch == owner.IdentityEpoch))
                    _preferLiveSearchOnce = true;
                Navigate("search");
            };
            buttons["BrowseMe"].Clicked += () => Navigate("me");
            buttons["BrowseAction"].Clicked += Action;
            buttons["BrowseBack"].Clicked += Back;
            buttons["BrowseExtra"].Clicked += Extra;
            buttons["Query"].Clicked += BeginEdit;
            buttons["SearchSubmit"].Clicked += () => Submit(term);
            if (buttons.TryGetValue("ScopeOnline", out var scopeOnline)) scopeOnline.Clicked += () => SelectSearchScope(SearchScope.OnlineVideo);
            if (buttons.TryGetValue("ScopeLive", out var scopeLive)) scopeLive.Clicked += () => SelectSearchScope(SearchScope.LiveRoom);
            if (buttons.TryGetValue("ScopeQueue", out var scopeQueue)) scopeQueue.Clicked += () => SelectSearchScope(SearchScope.CurrentQueue);
            if (buttons.TryGetValue("SearchScope", out var legacyScope)) legacyScope.Clicked += () => SelectSearchScope(NextSearchScope(searchScope));
            if (buttons.TryGetValue("SearchSort", out var sortBtn)) sortBtn.Clicked += CycleSearchSort;
            if (buttons.TryGetValue("SearchTime", out var timeBtn)) timeBtn.Clicked += CycleSearchPublishTime;
            buttons["QueueClose"].Clicked += () => owner.ExitLibrary();
            buttons["QueueNext"].Clicked += () => Turn(1);
            buttons["QueuePrev"].Clicked += () => Turn(-1);
            buttons["RetryBrowse"].Clicked += () => {
                if (busy && IsRemoteSearchOrChannel)
                {
                    CancelPage();
                    feedback = "已取消搜索";
                    Render();
                    return;
                }
                if (Restricted || SearchLoginRequired)
                {
                    if (owner.Online != null) owner.ManageAccount();
                }
                else if (page.HasMore) Turn(1);
                else if (IsFormatChannelSection && FormatChannelCatalog.TryParseKey(section, out var fc)) LoadFormatChannel(fc, forceRefresh: true);
                else if (IsVideoSearch) Submit(term);
                else Load(section,value);
            };
            if (buttons.TryGetValue("SwitchToQueue", out var switchToQueue))
                switchToQueue.Clicked += () => {
                    EndEdit();
                    showingHot = false;
                    searchScope = SearchScope.CurrentQueue;
                    Filter(term);
                };
        }

        private void SelectSearchScope(SearchScope target)
        {
            if (target == SearchScope.OnlineVideo && !HasOnlineVideo) return;
            if (target == SearchScope.LiveRoom && !HasLiveSearch) return;
            EndEdit();
            showingHot = false;
            searchScope = target;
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
        }

        private void CycleSearchSort()
        {
            if (!IsVideoSearch || busy) return;
            EndEdit();
            searchSort = SearchFilters.NextSort(searchSort);
            ReloadActiveVideoSearchOrRender();
        }

        private void CycleSearchPublishTime()
        {
            if (!IsVideoSearch || busy) return;
            EndEdit();
            searchPublishTime = SearchFilters.NextPublishTime(searchPublishTime);
            ReloadActiveVideoSearchOrRender();
        }

        private void ReloadActiveVideoSearchOrRender()
        {
            if (section == "search")
            {
                string activeQuery = !string.IsNullOrWhiteSpace(term) ? term.Trim() : value;
                if (!string.IsNullOrWhiteSpace(activeQuery) && _videoSearch.CanSubmit(Time.unscaledTime))
                {
                    Load("search", activeQuery);
                    return;
                }
            }
            if (Search) CaptureSearchSnapshot();
            Render();
        }

        private void SelectFormatChannel(FormatChannelId channelId)
        {
            activeFormatChannel = channelId;
            LoadFormatChannel(channelId);
        }

        private List<MediaItem> CollectLocalFormatChannelItems(FormatChannelId channelId)
        {
            var matched = new List<MediaItem>();
            if (owner?.Playback == null) return matched;
            var seen = new HashSet<string>();
            var snapshot = owner.Playback.CopyQueueSnapshot();
            for (int i = 0; i < snapshot.Count; i++)
            {
                var item = snapshot[i];
                if (item == null || string.IsNullOrEmpty(item.Id) || !seen.Add(item.Id)) continue;
                if (FormatChannelCatalog.MatchesChannel(item, channelId)) matched.Add(item);
            }
            return matched;
        }

        private void LoadFormatChannel(FormatChannelId channelId, int first = 0, bool append = false, bool forceRefresh = false)
        {
            var spec = FormatChannelCatalog.GetSpec(channelId);
            if (spec == null) return;
            activeFormatChannel = channelId;
            if (!owner.SignedIn || owner.Online == null)
            {
                CancelPage();
                EndEdit();
                HideFullTitleTooltip();
                section = spec.Key;
                value = spec.Keywords.Length > 0 ? spec.Keywords[0] : "";
                online = owner.PlayingOnline;
                _formatChannelNeedsLogin = true;
                error = null;
                feedback = "请先登录抖音后浏览空间视频";
                confirmUntil = 0;
                start = 0;
                page = new MediaPageResult { Items = CollectLocalFormatChannelItems(channelId) };
                Render();
                return;
            }
            _formatChannelNeedsLogin = false;
            if (!append && !forceRefresh && _formatChannelCache.TryGet(owner.IdentityEpoch, channelId, out var cached))
            {
                CancelPage();
                EndEdit();
                HideFullTitleTooltip();
                section = spec.Key;
                int kwIdx = cached.KeywordIndex >= 0 && cached.KeywordIndex < spec.Keywords.Length ? cached.KeywordIndex : 0;
                value = spec.Keywords.Length > 0 ? spec.Keywords[kwIdx] : "";
                online = true;
                error = feedback = null;
                confirmUntil = 0;
                start = 0;
                page = new MediaPageResult
                {
                    Items = new List<MediaItem>(cached.Items),
                    NextCursor = cached.NextCursor,
                    HasMore = cached.HasMore
                };
                Render();
                return;
            }
            string query = spec.Keywords.Length > 0 ? spec.Keywords[0] : spec.Label;
            Load(spec.Key, query, first, append);
        }

        private static List<MediaItem> ProcessFormatChannelBatch(List<MediaItem> batch, FormatChannelId channel)
        {
            var matched = new List<MediaItem>();
            var fallback = new List<MediaItem>();
            if (batch == null) return matched;
            for (int i = 0; i < batch.Count; i++)
            {
                var item = batch[i];
                if (item == null || item.IsLive) continue;
                bool isMatch = FormatChannelCatalog.MatchesChannel(item, channel);
                if (channel == FormatChannelId.Flat2DLandscape)
                {
                    if (isMatch) matched.Add(item);
                }
                else
                {
                    FormatChannelCatalog.ApplyChannelHint(item, channel);
                    if (isMatch) matched.Add(item);
                    else fallback.Add(item);
                }
            }
            if (fallback.Count > 0) matched.AddRange(fallback);
            return matched;
        }

        public void ResetSessionStateForIdentityChange()
        {
            EndEdit();
            CancelPage();
            HideFullTitleTooltip();
            _videoSearch.Reset();
            _formatChannelCache.Clear();
            _formatChannelNeedsLogin = false;
            searchSort = SearchSortType.Default;
            searchPublishTime = SearchPublishTime.Any;
            _savedSearch = null;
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
            _savedSearch = new SavedSearchSnapshot
            {
                IdentityEpoch = owner.IdentityEpoch,
                Term = term ?? "",
                Value = value ?? "",
                Scope = searchScope,
                Sort = searchSort,
                PublishTime = searchPublishTime,
                Section = section ?? (searchScope == SearchScope.LiveRoom ? "liveFilter" : "filter"),
                Start = start,
                Online = online,
                Continuous = continuous,
                Page = new MediaPageResult
                {
                    Items = new List<MediaItem>(page.Items),
                    HasMore = page.HasMore,
                    NextCursor = page.NextCursor
                }
            };
        }

        public void Show(MinimalPlayerController controller,string view)
        {
            owner = controller;
            owner.SyncIdentityContext();
            if (_boundIdentityEpoch != owner.IdentityEpoch)
            {
                _boundIdentityEpoch = owner.IdentityEpoch;
                _videoSearch.Reset();
                _formatChannelCache.Clear();
                _formatChannelNeedsLogin = false;
                searchSort = SearchSortType.Default;
                searchPublishTime = SearchPublishTime.Any;
                _savedSearch = null;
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
            HideFullTitleTooltip();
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
                var saved = _savedSearch;
                bool canRestoreSaved = saved != null && owner != null && saved.IdentityEpoch == owner.IdentityEpoch &&
                                       (!preferLive || saved.Scope == SearchScope.LiveRoom);
                if (canRestoreSaved)
                {
                    CancelPage();
                    term = saved.Term;
                    searchScope = NormalizeSearchScope(saved.Scope);
                    searchSort = saved.Sort;
                    searchPublishTime = saved.PublishTime;
                    section = saved.Section;
                    value = saved.Value;
                    start = saved.Start;
                    online = saved.Online;
                    continuous = saved.Continuous;
                    error = feedback = null;
                    if (searchScope == saved.Scope && searchScope != SearchScope.CurrentQueue && saved.Page != null)
                    {
                        page = new MediaPageResult
                        {
                            Items = new List<MediaItem>(saved.Page.Items),
                            HasMore = saved.Page.HasMore,
                            NextCursor = saved.Page.NextCursor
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
            HideFullTitleTooltip();
            lifetime?.Cancel(); lifetime?.Dispose(); lifetime=null;
            page=new MediaPageResult(); people.Clear(); person=null; followingBusy=hotPending=selfLoaded=false;
            entranceProgress=1f;
            hot.Clear(); keywords.Clear();
            previousPage=null; previousPerson=null; previousPeople.Clear();
        }
        private void CancelPage()
        {
            if (busy && (section == "search" || IsFormatChannelSection) && pending != null) owner?.Online?.CancelOnlineSearch();
            pending?.Cancel(); pending?.Dispose(); pending=null;
            busy=false;
            busyElapsedSec = -1;
        }
        private async void LoadHot()
        {
            if (owner == null || owner.Online == null || lifetime == null || hot.Count > 0 || hotPending) return;
            var currentLifetime = lifetime;
            CancellationToken ct = default;
            hotPending = true;
            try
            {
                ct = currentLifetime.Token;
                var response = await owner.Online.BrowseAsync("hot", "", "", ct);
                if (ct.IsCancellationRequested || lifetime != currentLifetime) return;
                if (response.Words != null) hot.AddRange(response.Words);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                if (!ct.IsCancellationRequested)
                    Debug.LogWarning("[Library] LoadHot " + ex.GetType().Name);
            }
            finally
            {
                if (lifetime == currentLifetime)
                {
                    hotPending = false;
                    if (!ct.IsCancellationRequested && Search && isActiveAndEnabled && owner != null)
                    {
                        RenderSearchControls();
                        RenderFooter();
                    }
                }
            }
        }
        private async void Load(string key,string argument="",int first=0,bool append=false)
        {
            try
            {
                if (owner == null) return;
                if (key == "categories")
                {
                    LoadFormatChannel(activeFormatChannel, first, append);
                    return;
                }
                FormatChannelId formatChannel;
                bool isFormatChannel = FormatChannelCatalog.TryParseKey(key, out formatChannel);
                // Scope changes, retries and pagination can also reach Load without going through Submit.
                if (key == "search" || isFormatChannel)
                {
                    if (!_videoSearch.CanSubmit(Time.unscaledTime))
                    {
                        if (key == "search")
                        {
                            ShowSearchCooldown();
                        }
                        else if (!append)
                        {
                            CancelPage();
                            EndEdit();
                            HideFullTitleTooltip();
                            section = key;
                            value = argument;
                            online = true;
                            error = feedback = null;
                            start = 0;
                            page = new MediaPageResult();
                            Render();
                        }
                        return;
                    }
                    _videoSearch.Reset();
                }
                CancelPage();
                HideFullTitleTooltip();
                pending=new CancellationTokenSource();
                var ct=pending.Token;
                long capturedEpoch = owner != null ? owner.IdentityEpoch : -1;
                EndEdit();
                section=key; value=argument; confirmUntil=0; feedback=error=null;
                if (!isFormatChannel) _formatChannelNeedsLogin = false;
                if (!append) { start=0; page=new MediaPageResult(); people.Clear(); }
                int previousCount=Count;
                busy=true;
                busyStartedAt = Time.unscaledTime;
                busyElapsedSec = 0;
                Render();
                try
                {
                    if (Me && owner.SignedIn && !selfLoaded)
                    {
                        var profile=await owner.Online.BrowseAsync("self","","",ct);
                        ct.ThrowIfCancellationRequested();
                        if (owner == null || owner.IdentityEpoch != capturedEpoch) return;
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
                        if (owner == null || owner.IdentityEpoch != capturedEpoch) return;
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
                        if (owner == null || owner.IdentityEpoch != capturedEpoch) return;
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
                        if (owner == null || owner.IdentityEpoch != capturedEpoch) return;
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
                        if (owner == null || owner.IdentityEpoch != capturedEpoch) return;
                        page.Items=key=="sameAuthor" ? DiscoveryCatalog.Filter(items,argument,true) : items;
                    }
                    else if (key=="current" || (key=="recommend" || key=="followFeed") && owner.PlayingOnline &&
                        !owner.Online.IsCollection && (key=="recommend") == (owner.Online.Channel==DouyinChannel.Recommend))
                    {
                        online=owner.PlayingOnline;
                        if (append && Count==owner.Playback.QueueCount) await owner.Playback.LoadNextPageAsync();
                        ct.ThrowIfCancellationRequested();
                        if (owner == null || owner.IdentityEpoch != capturedEpoch) return;
                        page.Items=owner.Playback.CopyQueueSnapshot();
                        page.HasMore=owner.Playback.HasMorePages;
                        page.NextCursor=owner.Playback.NextCursor;
                    }
                    else if (owner.Online == null) error="请在头显个人版中使用在线频道";
                    else if (key == "search" || isFormatChannel)
                    {
                        online = true;
                        _formatChannelNeedsLogin = false;
                        string cursor = append ? page.NextCursor : "";
                        SearchSortType activeSort = key == "search" ? searchSort : SearchSortType.Default;
                        SearchPublishTime activePublishTime = key == "search" ? searchPublishTime : SearchPublishTime.Any;
                        var ids = new HashSet<string>();
                        foreach (var existing in page.Items) ids.Add(existing.Id);
                        int pageBase = append ? first : 0;
                        int extraFetches = 0;
                        while (true)
                        {
                            var result = await owner.Online.SearchVideosAsync(argument, cursor, activeSort, activePublishTime, ct);
                            ct.ThrowIfCancellationRequested();
                            if (owner == null || owner.IdentityEpoch != capturedEpoch) return;
                            if (result.Canceled) return;
                            _videoSearch.Apply(result.LoginRequired, result.ErrorKind, result.CooldownSec, Time.unscaledTime);
                            if (_videoSearch.LoginRequired || _videoSearch.Risk)
                            {
                                if (isFormatChannel && _videoSearch.LoginRequired) _formatChannelNeedsLogin = true;
                                if (page.Items.Count == 0) return;
                                page.HasMore = false;
                                break;
                            }
                            if (!string.IsNullOrEmpty(result.Error))
                            {
                                if (page.Items.Count == 0) { error = result.Error; return; }
                                page.HasMore = false;
                                break;
                            }
                            var batch = MediaSourceHelpers.Deduplicate(result.Videos.Items, ids);
                            if (isFormatChannel)
                            {
                                batch = ProcessFormatChannelBatch(batch, formatChannel);
                            }
                            else
                            {
                                SearchIntentParser.Prioritize(batch, SearchIntentParser.Parse(argument));
                            }
                            page.Items.AddRange(batch);
                            string nextCursor = result.Videos.NextCursor ?? "";
                            bool cursorAdvanced = !string.IsNullOrEmpty(nextCursor) && nextCursor != cursor;
                            page.NextCursor = nextCursor;
                            page.HasMore = result.Videos.HasMore && cursorAdvanced;
                            int visibleCount = page.Items.Count - pageBase;
                            if (!SearchPaginationHelper.ShouldAutoFetchMore(visibleCount, page.HasMore, extraFetches)) break;
                            if (!_videoSearch.CanSubmit(Time.unscaledTime)) break;
                            extraFetches++;
                            cursor = nextCursor;
                        }
                        if (isFormatChannel && error == null && !_videoSearch.LoginRequired && !_videoSearch.Risk)
                        {
                            _formatChannelCache.Put(capturedEpoch, formatChannel, page.Items, page.NextCursor, page.HasMore, 0);
                        }
                    }
                    else
                    {
                        online=true;
                        string cursor=append ? page.NextCursor : "";
                        var result=await owner.Online.BrowseAsync(key,argument,cursor,ct);
                        ct.ThrowIfCancellationRequested();
                        if (owner == null || owner.IdentityEpoch != capturedEpoch) return;
                        if (result.Canceled) return;
                        if (!string.IsNullOrEmpty(result.Error))
                        {
                            error = result.Error;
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
                            var batch = MediaSourceHelpers.Deduplicate(result.Videos.Items,ids);
                            page.Items.AddRange(batch);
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
                        busyElapsedSec = -1;
                        Render();
                    }
                }
            }
            catch (Exception ex)
            {
                busy = false;
                busyElapsedSec = -1;
                Debug.LogWarning("[Library] Load " + ex.GetType().Name);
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
            else if (next>=0 && next<Count) { start=next; feedback=null; HideFullTitleTooltip(); if (Search) CaptureSearchSnapshot(); Render(); }
        }
        private async void Choose(int slot)
        {
            try
            {
                int index=start+slot;
                if (owner == null || busy || index < 0 || index>=Count) return;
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
                        long capturedEpoch = owner != null ? owner.IdentityEpoch : -1;
                        busy = true;
                        feedback = "正在进入直播间…";
                        Render();
                        try
                        {
                            MediaItem resolved = await owner.LiveSource.ResolveLiveRoomAsync(item.LiveWebRid, ct);
                            if (ct.IsCancellationRequested || owner == null || owner.IdentityEpoch != capturedEpoch) return;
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
                    long capturedEpoch = owner != null ? owner.IdentityEpoch : -1;
                    busy=true; feedback=null; Render();
                    try
                    {
                        var detail=await owner.Online.BrowseAsync("detail",item.Id,"",ct);
                        if (ct.IsCancellationRequested || owner == null || owner.IdentityEpoch != capturedEpoch) return;
                        if (detail.Videos.Items.Count==0) { feedback=string.IsNullOrEmpty(detail.Error) ? "该视频暂不可用" : detail.Error; return; }
                        owner.PlaySelected("detail",item.Id,detail.Videos,0,true,false);
                    }
                    catch (OperationCanceledException) { }
                    catch (Exception ex) { if (!ct.IsCancellationRequested) { feedback="该视频暂不可用"; Debug.LogWarning("[Library] "+ex.GetType().Name); } }
                    finally
                    {
                        if (!ct.IsCancellationRequested && (owner == null || owner.IdentityEpoch == capturedEpoch))
                        {
                            busy=false;
                            Render();
                        }
                    }
                    return;
                }
                if (IsHistory) { var one=new MediaPageResult(); one.Items.Add(item); owner.PlaySelected("recent","",one,0,false,false); return; }
                bool useActive = section=="current" || section=="categories" || section=="filter" && string.IsNullOrEmpty(value) ||
                    (IsFormatChannelSection && (!online || _formatChannelNeedsLogin) && MinimalPlayerController.FindItemIndex(owner.Playback.CopyQueueSnapshot(), item) >= 0) ||
                    !owner.PlayingSelection && (section=="recommend" || section=="followFeed" || section=="local") && MinimalPlayerController.FindItemIndex(owner.Playback.CopyQueueSnapshot(), item) >= 0;
                bool auto = AutoOption && continuous;
                if (!useActive && online && section == "search" && owner.Online != null)
                {
                    owner.Online.SetSearchFilters(searchSort, searchPublishTime);
                }
                owner.PlaySelected(useActive ? "current" : section,value,page,index,online,auto);
            }
            catch (Exception ex)
            {
                busy = false;
                Debug.LogWarning("[Library] Choose " + ex.GetType().Name);
            }
        }
        private bool AutoOption => Count > 0 && !People && !IsHistory && section != "liveSearch" && section != "liveFilter" && (View=="author" || section=="search" || IsFormatChannelSection || section=="filter" && !string.IsNullOrEmpty(value) || Me);
        private static bool IsLiveRiskControlError(string msg) =>
            !string.IsNullOrEmpty(msg) && (msg.Contains("安全验证") || msg.Contains("风控") || msg.Contains("验证"));

        private static string FormatLiveSearchError(string msg)
        {
            if (string.IsNullOrEmpty(msg)) return "直播搜索失败，请重试或直接输入直播间号";
            if (IsLiveRiskControlError(msg) && !msg.Contains("房间号"))
                return msg + "\n可直接输入直播间号进入";
            return msg;
        }

        private async void Action()
        {
            try
            {
                if (owner == null) return;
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
                if (!CanFollow || followingBusy || owner.Online == null || lifetime == null) return;
                if (!owner.SignedIn) { owner.ManageAccount(); return; }
                if (person.followed && !Confirm()) return;
                var target=person;
                var currentLifetime = lifetime;
                var ct=currentLifetime.Token;
                long capturedEpoch = owner.IdentityEpoch;
                followingBusy=true; Render();
                try
                {
                    var result=await owner.Online.FollowAsync(target,!target.followed,ct);
                    if (ct.IsCancellationRequested || owner == null || owner.IdentityEpoch != capturedEpoch) return;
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
                catch (Exception ex)
                {
                    if (!ct.IsCancellationRequested && owner != null && owner.IdentityEpoch == capturedEpoch)
                    {
                        if (person == target) feedback = "操作失败，请重试";
                        Debug.LogWarning("[Library] Follow " + ex.GetType().Name);
                    }
                }
                finally
                {
                    if (lifetime == currentLifetime)
                    {
                        followingBusy=false;
                        if (!ct.IsCancellationRequested && (owner == null || owner.IdentityEpoch == capturedEpoch)) Render();
                    }
                }
            }
            catch (Exception ex)
            {
                followingBusy = false;
                Debug.LogWarning("[Library] Action " + ex.GetType().Name);
            }
        }
        private bool Confirm()
        {
            if(Time.unscaledTime<confirmUntil) { confirmUntil=0; return true; }
            confirmUntil=Time.unscaledTime+3;
            Render(); return false;
        }
        private void Extra()
        {
            if (ShowNewSearch)
            {
                EndEdit();
                _savedSearch = null;
                if (searchScope == SearchScope.LiveRoom) ResetLiveSearchPrompt("");
                else Filter("");
                return;
            }
            if (AutoOption) { continuous=!continuous; if (Search) CaptureSearchSnapshot(); Render(); return; }
            if (!Confirm()) return;
            if (Search) { owner.ClearSearch(); Render(); }
            else if (IsHistory) { owner.ClearRecents(); Load(section); }
        }
        private void BeginEdit()
        {
            // A cached handle can report LostFocus long after the previous edit. Always open a fresh one.
            EndEdit();
            HideFullTitleTooltip();
            keyboardState.Begin(Time.unscaledTime);
            Editing=true;
            showingHot=false;
            string placeholder = IsLiveSearchMode ? "输入主播名、关键词或房间号" : "输入标题、作者或关键词";
            if (TouchScreenKeyboard.isSupported)
            {
                keyboard=TouchScreenKeyboard.Open(term,TouchScreenKeyboardType.Default,false,false,false,false,placeholder,64);
            }
            else
            {
                feedback = KeyboardUnsupportedNotice;
            }
            RenderSearchControls();
            RenderFooter();
        }
        internal void EndEdit(bool refresh = false)
        {
            var previous = keyboard;
            keyboard=null; Editing=false;
            if (previous != null) previous.active = false;
            if (feedback == KeyboardUnsupportedNotice) feedback = null;
            if (refresh) Render();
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
            HideFullTitleTooltip();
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
            if (SearchEditState.FilterWhileTyping(searchScope)) { Filter(input); return; }
            term = ClampSearchTerm(input);
            RenderSearchControls();
        }
        public void Filter(string input)
        {
            CancelPage();
            HideFullTitleTooltip();
            term=ClampSearchTerm(input);
            section="filter"; value=term; online=owner.PlayingOnline;
            feedback=error=null; confirmUntil=0; start=0;
            page=new MediaPageResult { Items=DiscoveryCatalog.Filter(owner.Playback.CopyQueueSnapshot(),term) };
            if (Search) CaptureSearchSnapshot();
            Render();
        }
        private const string SearchCooldownNotice = "搜索过快，请稍后再试";
        private void ShowSearchCooldown()
        {
            feedback = SearchCooldownNotice;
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
            if (IsVideoSearch && !_videoSearch.CanSubmit(Time.unscaledTime))
            {
                ShowSearchCooldown();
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

        private void HideFullTitleTooltip()
        {
            hoveredCellSlot = -1;
            hoverStartedAt = 0f;
            if (fullTitleTooltip != null && fullTitleTooltip.activeSelf) fullTitleTooltip.SetActive(false);
        }

        private void UpdateHoverTitleTooltip()
        {
            if (fullTitleTooltip == null || fullTitleTooltipLabel == null) return;
            if (busy || Editing)
            {
                HideFullTitleTooltip();
                return;
            }
            int activeSlot = -1;
            for (int i = 0; i < cells.Length; i++)
            {
                if (cells[i].Button.gameObject.activeSelf && cells[i].Button.Interactable && cells[i].Button.IsHovered)
                {
                    activeSlot = i;
                    break;
                }
            }
            if (activeSlot < 0 || !cells[activeSlot].IsTruncated)
            {
                HideFullTitleTooltip();
                return;
            }
            if (activeSlot != hoveredCellSlot)
            {
                hoveredCellSlot = activeSlot;
                hoverStartedAt = Time.unscaledTime;
                if (fullTitleTooltip.activeSelf) fullTitleTooltip.SetActive(false);
                return;
            }
            if (!fullTitleTooltip.activeSelf && Time.unscaledTime - hoverStartedAt > 0.5f)
            {
                var cell = cells[activeSlot];
                fullTitleTooltipLabel.SetCrispText(Short(cell.FullTitle, 64));
                Vector3 pos = cell.Button.transform.localPosition;
                float x = Mathf.Clamp(pos.x, -.43f, .43f);
                float y = Mathf.Clamp(pos.y - cell.Height * 0.5f + .155f, -.36f, .34f);
                fullTitleTooltip.transform.localPosition = new Vector3(x, y, -.042f);
                fullTitleTooltip.SetActive(true);
            }
        }

        private void Update()
        {
            if (entranceProgress < 1f)
            {
                entranceProgress = SpatialGlassButton.ReducedMotion ? 1f : Mathf.Min(1f, entranceProgress + Time.unscaledDeltaTime / 0.13f);
            }
            if (busy && IsRemoteSearchOrChannel)
            {
                int elapsed = Mathf.Max(0, Mathf.FloorToInt(Time.unscaledTime - busyStartedAt));
                if (elapsed != busyElapsedSec)
                {
                    busyElapsedSec = elapsed;
                    RenderFooter();
                }
            }
            if ((IsVideoSearch || IsFormatChannelSection) && _renderedCooldownSec != _videoSearch.RemainingSeconds(Time.unscaledTime))
            {
                if (feedback == SearchCooldownNotice && _videoSearch.CanSubmit(Time.unscaledTime)) feedback = null;
                RenderSearchControls();
                RenderFooter();
            }
            UpdateHoverTitleTooltip();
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
                else if (status==TouchScreenKeyboard.Status.Visible)
                {
                    keyboardState.MarkVisible();
                    string text = keyboard.text ?? "";
                    if (term != text) ApplySearchTyping(text);
                }
                else if ((status == TouchScreenKeyboard.Status.Canceled || status == TouchScreenKeyboard.Status.LostFocus)
                         && keyboardState.AcceptDismissal(Time.unscaledTime))
                {
                    EndEdit();
                    RenderSearchControls();
                }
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
