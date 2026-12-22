using System;
using PhotonVR.Core;
using UnityEngine;
using UnityEngine.UI;
using static PhotonVR.Core.DiscoveryCatalog;

namespace PhotonVR.UI
{
    public sealed partial class PlayerQueuePanel
    {
        private sealed class Cell
        {
            public readonly SpatialGlassButton Button;
            public string FullTitle { get; private set; }
            public bool IsTruncated { get; private set; }
            public float Height { get; private set; }
            private readonly Transform tile;
            private readonly BoxCollider hit;
            private readonly Text caption, detail, badge, formatBadge;
            private readonly DiscoveryImage image;
            public Cell(SpatialGlassButton button)
            {
                Button=button;
                hit=button.GetComponent<BoxCollider>();
                var root=button.transform.Find("VisualRoot");
                tile=root.Find("Tile");
                caption=root.Find("Caption/Text").GetComponent<Text>();
                detail=root.Find("Detail/Text").GetComponent<Text>();
                badge=root.Find("Badge/Text").GetComponent<Text>();
                formatBadge=root.Find("FormatBadge/Text")?.GetComponent<Text>();
                image=root.Find("Cover").GetComponent<DiscoveryImage>();
                // Ensure both rebuilt and un-rebuilt legacy scenes get 2-line captions without overlap.
                caption.fontSize = UiType.WorldSize(UiType.Body);
                caption.horizontalOverflow = HorizontalWrapMode.Wrap;
                caption.verticalOverflow = VerticalWrapMode.Truncate;
                caption.alignment = TextAnchor.UpperLeft;
                caption.lineSpacing = 1.05f;
                var capCanvas = caption.transform.parent.GetComponent<RectTransform>();
                if (capCanvas != null) capCanvas.sizeDelta = new Vector2(385f, 72f) * UiType.Oversample;
                detail.fontSize = UiType.WorldSize(UiType.Caption);
                detail.horizontalOverflow = HorizontalWrapMode.Wrap;
                detail.verticalOverflow = VerticalWrapMode.Truncate;
                var detCanvas = detail.transform.parent.GetComponent<RectTransform>();
                if (detCanvas != null) detCanvas.sizeDelta = new Vector2(385f, UiType.Caption * 1.5f) * UiType.Oversample;
                badge.fontSize = UiType.WorldSize(UiType.Caption);
                badge.verticalOverflow = VerticalWrapMode.Truncate;
            }
            public void DrawSkeleton(int slot, float top, float height)
            {
                Height = height;
                FullTitle = "";
                IsTruncated = false;
                Button.gameObject.SetActive(true);
                Button.IsActive = false;
                Button.Interactable = false;
                Button.transform.localPosition = new Vector3((slot % 4 - 1.5f) * .413f, top - height * .5f, -.018f);
                tile.localScale = new Vector3(.393f, height, 1);
                Button.SetAspectRatio(.393f / Mathf.Max(.1f, height));
                hit.size = new Vector3(.390f, height, .025f);
                float content = Mathf.Max(.070f, height - .136f);
                float coverY = height * .5f - .010f - content * .5f;
                image.transform.localScale = new Vector3(.369f, content, 1);
                image.transform.localPosition = new Vector3(0, coverY, -.017f);
                image.Show(null, null, slot, false);
                if (formatBadge != null) formatBadge.transform.parent.gameObject.SetActive(false);
                caption.transform.parent.localPosition = new Vector3(0, -height * .5f + .082f, -.024f);
                detail.transform.parent.localPosition = new Vector3(0, -height * .5f + .024f, -.024f);
                badge.transform.parent.localPosition = new Vector3(.1225f, -height * .5f + .024f, -.024f);
                caption.color = UiColor.TextDisabled;
                detail.color = UiColor.TextDisabled;
                badge.color = UiColor.TextDisabled;
                caption.SetCrispText("正在获取结果…");
                detail.SetCrispText("");
                badge.SetCrispText("");
            }
            public void Draw(int slot,float top,float height,string title,string detailText,string mark,bool selected,Texture2D local,string url,bool round,string format=null)
            {
                Height = height;
                string cleanFull = string.IsNullOrEmpty(title) ? "" : title.Replace('\r', ' ').Replace('\n', ' ').Trim();
                string clippedCaption = Short(cleanFull, 22);
                FullTitle = cleanFull;
                IsTruncated = !string.IsNullOrEmpty(cleanFull) && clippedCaption != cleanFull;
                Button.gameObject.SetActive(true);
                Button.Interactable = true;
                Button.IsActive=selected;
                Button.transform.localPosition=new Vector3((slot%4-1.5f)*.413f,top-height*.5f,-.018f);
                tile.localScale=new Vector3(.393f,height,1);
                Button.SetAspectRatio(.393f/Mathf.Max(.1f,height));
                hit.size=new Vector3(.390f,height,.025f);
                float content=Mathf.Max(.070f, height - .136f);
                float coverY = height * .5f - .010f - content * .5f;
                image.transform.localScale=new Vector3(round ? content : .369f,content,1);
                image.transform.localPosition=new Vector3(0,coverY,-.017f);
                image.Show(local,url,slot,round);
                if (formatBadge != null)
                {
                    var canvas = formatBadge.transform.parent;
                    canvas.gameObject.SetActive(!string.IsNullOrEmpty(format));
                    canvas.localPosition = new Vector3(-.094f, coverY + content * .5f - .028f, -.026f);
                    formatBadge.SetCrispText(format ?? "");
                }
                caption.transform.parent.localPosition=new Vector3(0,-height*.5f+.082f,-.024f);
                detail.transform.parent.localPosition=new Vector3(0,-height*.5f+.024f,-.024f);
                badge.transform.parent.localPosition=new Vector3(.1225f,-height*.5f+.024f,-.024f);
                float rightReserve = string.IsNullOrEmpty(mark) ? 8f : Mathf.Clamp(mark.Length * 16f + 16f, 64f, 152f);
                detail.rectTransform.offsetMax = new Vector2(-rightReserve, -2f) * UiType.Oversample;
                caption.color = UiColor.TextPrimary;
                detail.color = UiColor.TextSecondary;
                caption.SetCrispText(clippedCaption);
                detail.SetCrispText(detailText ?? "");
                badge.color=selected ? UiColor.TextPrimary : UiColor.TextSecondary;
                badge.SetCrispText(mark ?? "");
            }
        }
        private void ShowButton(string key,bool visible,string text=null,bool selected=false,bool enabled=true)
        {
            if (!buttons.TryGetValue(key, out var b) || b == null) return;
            b.gameObject.SetActive(visible);
            if (!visible) return;
            if(text!=null) b.SetLabel(text);
            b.Interactable=enabled;
            b.IsActive=selected;
        }
        private static int EstimateDisplayUnits(string text)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            int units = 0;
            for (int i = 0; i < text.Length; i++) units += text[i] > 127 ? 2 : 1;
            return units;
        }
        private static string BuildVideoDetail(MediaItem item, long nowUtc, string mark)
        {
            string author = item != null ? (item.Author ?? "") : "";
            string likes = item != null && item.LikeCount > 0 ? UiFormat.Count(item.LikeCount) + "赞" : "";
            string rel = item != null ? UiFormat.RelativeTime(item.CreateTimeUtcSeconds, nowUtc) : "";
            int badgeUnits = string.IsNullOrEmpty(mark) ? 0 : EstimateDisplayUnits(mark) + 2;
            int budgetUnits = Math.Max(10, 30 - badgeUnits);
            if (likes.Length == 0 && rel.Length == 0)
            {
                int authorLimit = Math.Max(4, budgetUnits / 2);
                return Short(author, authorLimit);
            }
            string suffix = "";
            if (likes.Length > 0 && rel.Length > 0)
            {
                string both = likes + UiStrings.Sep + rel;
                suffix = EstimateDisplayUnits(both) + 9 <= budgetUnits ? both : likes;
            }
            else
            {
                suffix = likes.Length > 0 ? likes : rel;
            }
            if (string.IsNullOrWhiteSpace(author)) return suffix;
            int sepUnits = EstimateDisplayUnits(UiStrings.Sep);
            int remainingForAuthor = budgetUnits - EstimateDisplayUnits(suffix) - sepUnits;
            if (remainingForAuthor < 6)
            {
                if (likes.Length > 0 && rel.Length > 0 && suffix.Contains(UiStrings.Sep))
                {
                    suffix = likes;
                    remainingForAuthor = budgetUnits - EstimateDisplayUnits(suffix) - sepUnits;
                }
            }
            if (remainingForAuthor < 4) return Short(author, Math.Max(4, budgetUnits / 2));
            return Short(author, Math.Max(3, remainingForAuthor / 2)) + UiStrings.Sep + suffix;
        }
        private Texture2D LocalCover(MediaItem item)
        {
            if (item == null || localCovers == null) return null;
            foreach(var cover in localCovers)
            {
                if (cover == null) continue;
                if (item.Id == "sample_" + cover.name + ".mp4") return cover;
                if (item.IsLive && string.IsNullOrEmpty(item.CoverUrl) && !string.IsNullOrEmpty(item.Uri) &&
                    item.Uri.EndsWith(cover.name + ".mp4", StringComparison.OrdinalIgnoreCase)) return cover;
            }
            return null;
        }
        private float Aspect(int index)
        {
            if (People || index>=Count) return 1;
            var item=page.Items[index];
            var image=LocalCover(item);
            return image!=null ? (float)image.width/image.height : item.GetDisplayAspectRatio();
        }
        private void DrawCell(int slot, long nowUtc)
        {
            if (busy && Count == 0 && IsRemoteSearchOrChannel)
            {
                if (slot < 4) cells[slot].DrawSkeleton(slot, .222f, .240f);
                else cells[slot].Button.gameObject.SetActive(false);
                return;
            }
            int index=start+slot;
            if(index>=Count || Restricted) { cells[slot].Button.gameObject.SetActive(false); return; }
            bool tallHome = (Home && !IsFormatTab) || Live;
            float top = tallHome ? .316f : .222f;
            float h;
            bool single = Count - start <= 4;
            if (People)
            {
                const float peopleRowHeight = .311f;
                if (!single && slot >= 4) top -= peopleRowHeight + .018f;
                h = single ? .342f : peopleRowHeight;
            }
            else if (single)
            {
                // Uniform gallery row height keeps mixed portrait/landscape/square covers cleanly aligned.
                h = tallHome ? .555f : .505f;
            }
            else
            {
                float first = TopHeight(Aspect(start + slot % 4), Aspect(start + slot % 4 + 4));
                if (tallHome) first += .04f;
                if (slot >= 4) { top -= first + .017f; h = top + .418f; }
                else h = first;
            }
            if(People)
            {
                var p=people[index];
                string personHandle = string.IsNullOrEmpty(p.handle) ? "查看主页" : "@" + p.handle;
                cells[slot].Draw(slot,top,h,p.name,Short(personHandle, 11),"作品 ›",false,null,p.avatar,true);
                return;
            }
            var item=page.Items[index];
            bool playing=owner.Playback.CommittedItem?.Id==item.Id;
            if (item.IsLive)
            {
                string liveBadge = playing ? UiStrings.LiveNow : UiFormat.LiveViewers(item.ViewerCount);
                Texture2D liveLocal = string.IsNullOrEmpty(item.CoverUrl) ? LocalCover(item) : null;
                string liveCoverUrl = !string.IsNullOrEmpty(item.CoverUrl) ? item.CoverUrl : null;
                string liveCaption = liveLocal == null ? item.Title : item.Title.Split('（')[0];
                int liveAuthorLimit = liveBadge.Length > 8 ? 5 : 9;
                cells[slot].Draw(slot, top, h, liveCaption, Short(item.Author, liveAuthorLimit), liveBadge, playing, liveLocal, liveCoverUrl, false);
                return;
            }
            double time=IsHistory ? owner.ResumeAt(item.Id) : item.DurationSeconds;
            string stamp = playing ? "播放中" : time > 0 ? UiFormat.Duration(time) : "";
            var local=LocalCover(item);
            string caption=local==null ? item.Title : item.Title.Split('（')[0];
            string detailText = BuildVideoDetail(item, nowUtc, stamp);
            cells[slot].Draw(slot,top,h,caption,detailText,stamp,playing,local,owner.Online?.Cover(item.Id),false,item.FormatBadge);
        }
        private void Render()
        {
            if(!isActiveAndEnabled || owner==null) return;
            bool author=View=="author";
            bool confirming=confirmUntil>Time.unscaledTime;
            labels["Heading"].text = Home ? "发现视频"
                : Live ? "正在直播"
                : Search ? (section == "liveSearch" ? "直播搜索结果" : IsLiveSearchMode ? "搜索直播" : section == "search" ? "搜索结果" : "搜索视频")
                : Me ? "个人中心" : "作者主页";
            ShowButton("BrowseHome",true,null,Home);
            if (buttons.ContainsKey("BrowseLive")) ShowButton("BrowseLive",true,null,Live);
            ShowButton("BrowseSearch",true,null,Search);
            ShowButton("BrowseMe",true,null,Me);
            string action=Home && section == "local" ? (owner.ImportingVideo ? "取消导入" : "导入本地视频") : Home ? "快捷控制" : Live ? "刷新直播" : Me ? (owner.Online==null ? "返回主页" : owner.SignedIn ? "账号管理" : "登录抖音") :
                Search ? (showingHot ? "搜索历史" : "热门搜索") : followingBusy ? "处理中…" : !owner.SignedIn ? "登录关注" :
                person!=null && person.followed ? (confirming ? "确认取关" : "取消关注") : "+ 关注";
            ShowButton("BrowseAction",author ? CanFollow : !Search || owner.Online!=null,action,CanFollow && !person.followed,!followingBusy || !author);
            bool identity=Me || author;
            portrait.gameObject.SetActive(identity);
            labels["Identity"].text=identity ? Short(person?.name ?? (owner.SignedIn ? "我的抖音" : "本机访客"),14) : "";
            labels["Bio"].text=identity ? Short(!string.IsNullOrEmpty(person?.handle) ? "抖音号  "+person.handle :
                person?.bio ?? (Me ? "观看进度保存在这台设备上" : owner.PlayingOnline ? "同作者视频" : "本地视频"),25) : "";
            bool stats=identity && person!=null && (Me || profileReady) && !string.IsNullOrEmpty(person.secUid);
            labels["Stats"].SetCrispText(stats ? $"作品 {UiFormat.Count(person.posts)}     关注 {UiFormat.Count(person.following)}     粉丝 {UiFormat.Count(person.followers)}     获赞 {UiFormat.Count(person.likes)}" : "");
            if(identity) portrait.Show(null,person?.avatar,0,true);
            labels["AuthorBio"].text=author && !string.IsNullOrEmpty(person?.handle) ? Short(person.bio,49) : "";
            for(int i=0;i<7;i++)
            {
                var b=buttons["Section"+i];
                if (Live)
                {
                    bool showLiveSec = i < LiveKeys.Length;
                    b.transform.localPosition = new Vector3((i - 3) * .23533f, .390f, -.016f);
                    ShowButton("Section"+i, showLiveSec, showLiveSec ? LiveLabels[i] : null, showLiveSec && section == LiveKeys[i]);
                }
                else
                {
                    b.transform.localPosition=new Vector3((i-3)*.23533f,Me ? .286f : .390f,-.016f);
                    bool selectedTab = Home && i == 6 ? IsFormatTab : section == (Home ? HomeKeys : MeKeys)[i];
                    ShowButton("Section"+i,Home || Me,(Home ? HomeLabels : MeLabels)[i],selectedTab);
                }
            }
            RenderSearchControls();
            long nowUtc = (long)(DateTime.UtcNow - UnixEpochUtc).TotalSeconds;
            for(int i=0;i<8;i++) DrawCell(i, nowUtc);
            RenderFooter();
        }

        private bool ShowNewSearch => Search && (Editing || !AutoOption) && !showingHot && (term.Length > 0 || IsRemoteSearchSection);

        private void RenderSearchControls()
        {
            string queryPrompt = IsLiveSearchMode
                ? (Editing ? "输入主播名或房间号…" : "输入主播名、关键词或房间号")
                : (Editing ? "输入关键词…" : "输入标题、作者或关键词");
            ShowButton("Query", Search, term.Length == 0 ? queryPrompt : Short(term, 31), Editing);
            _renderedCooldownSec = (IsVideoSearch || IsFormatChannelSection) ? _videoSearch.RemainingSeconds(Time.unscaledTime) : 0;
            bool cooling = _renderedCooldownSec > 0;
            ShowButton("SearchSubmit", Search, cooling ? _renderedCooldownSec + "秒后可搜" : "搜索", true,
                !cooling && !string.IsNullOrWhiteSpace(term));
            bool hasScopeSegments = buttons.ContainsKey("ScopeOnline") && buttons.ContainsKey("ScopeLive") && buttons.ContainsKey("ScopeQueue");
            if (hasScopeSegments)
            {
                ShowButton("ScopeOnline", Search, "全站", searchScope == SearchScope.OnlineVideo, HasOnlineVideo);
                ShowButton("ScopeLive", Search, "直播", searchScope == SearchScope.LiveRoom, HasLiveSearch);
                ShowButton("ScopeQueue", Search, "队列", searchScope == SearchScope.CurrentQueue, true);
                ShowButton("SearchScope", false);
            }
            else
            {
                string scopeLabel = searchScope == SearchScope.LiveRoom ? "范围 · 抖音直播"
                    : searchScope == SearchScope.OnlineVideo ? "范围 · 全站视频"
                    : "范围 · 当前队列";
                ShowButton("SearchScope", Search, scopeLabel, false, CanSwitchSearchScope);
            }
            bool hasFilterButtons = buttons.ContainsKey("SearchSort") && buttons.ContainsKey("SearchTime");
            bool showFilters = hasFilterButtons && IsVideoSearch;
            ShowButton("SearchSort", showFilters, SearchFilters.SortLabel(searchSort), searchSort != SearchSortType.Default, !busy);
            ShowButton("SearchTime", showFilters, SearchFilters.PublishTimeLabel(searchPublishTime), searchPublishTime != SearchPublishTime.Any, !busy);
            keywords.Clear();
            FormatChannelSpec[] formatSpecs = null;
            if (IsFormatTab)
            {
                formatSpecs = FormatChannelCatalog.GetAllSpecs();
                for (int i = 0; i < formatSpecs.Length; i++) keywords.Add(formatSpecs[i].Label);
            }
            else if (Search)
            {
                if(showingHot) keywords.AddRange(hot);
                else keywords.AddRange(Suggest(term,owner.SearchHistory,hot,owner.Playback.CopyQueueSnapshot()));
            }
            int maxKeywords = showFilters ? 4 : 6;
            for (int i = 0; i < 6; i++)
            {
                bool visible = i < maxKeywords && i < keywords.Count;
                bool selected = formatSpecs != null && visible && i < formatSpecs.Length && formatSpecs[i].Id == activeFormatChannel;
                ShowButton("Keyword" + i, visible, visible ? Short(keywords[i], 9) : "", selected);
            }
            bool showClearSearch = Search && !AutoOption && !showingHot && term.Length == 0 && owner.SearchHistory.Count > 0;
            ShowButton("BrowseExtra", AutoOption || IsHistory || ShowNewSearch || showClearSearch,
                ShowNewSearch ? "清空重搜" : AutoOption ? (continuous ? "连续播放 开" : "连续播放 关") :
                confirmUntil > Time.unscaledTime ? "确认清空" : Search ? "清空搜索" : "清空本机", !ShowNewSearch && AutoOption && continuous);
        }

        private string BuildLoadingText()
        {
            string baseText = section == "liveSearch" ? UiStrings.SearchingLive
                : section == "search" ? UiStrings.SearchingOnline
                : FormatChannelCatalog.TryParseKey(section, out var ch)
                    ? ("正在加载" + (FormatChannelCatalog.GetSpec(ch)?.Label ?? "空间视频") + "…")
                    : UiStrings.Loading;
            if (IsRemoteSearchOrChannel && busyElapsedSec > 0)
            {
                return baseText + " " + busyElapsedSec + " 秒";
            }
            return baseText;
        }

        private void RenderFooter()
        {
            bool cooling = _renderedCooldownSec > 0;
            bool noContent = Count == 0;
            bool preSubmitRemoteEmpty = noContent && Search &&
                ((section == "filter" && searchScope == SearchScope.OnlineVideo) ||
                 (section == "liveFilter" && searchScope == SearchScope.LiveRoom)) &&
                !string.IsNullOrWhiteSpace(term);
            bool idleLiveSearchPrompt = noContent && Search && section == "liveFilter" && string.IsNullOrWhiteSpace(term);
            bool videoIssue = ((IsVideoSearch && (section == "search" || cooling)) || IsFormatChannelSection) && _videoSearch.ShowSwitchToQueue;
            bool canceledSearch = feedback == "已取消搜索" && IsRemoteSearchOrChannel;
            string displayError = videoIssue ? _videoSearch.Message(Time.unscaledTime, error) : error;
            string empty = Restricted ? "登录后可查看" :
                IsFormatChannelSection && _formatChannelNeedsLogin ? "请先登录抖音后浏览空间视频" :
                displayError ?? (canceledSearch ? "已取消搜索" :
                Editing && !TouchScreenKeyboard.isSupported ? KeyboardUnsupportedNotice :
                preSubmitRemoteEmpty ? (searchScope == SearchScope.LiveRoom ? "点击「搜索」查找抖音直播（支持直接输入房间号）" : "当前队列无匹配，点击「搜索」查找抖音全站") :
                idleLiveSearchPrompt ? "输入主播名、关键词或房间号，点击「搜索」" :
                IsFormatChannelSection ? "暂无符合该格式的视频" :
                Live && section == "liveFollowing" ? "暂无关注的主播开播" :
                Live ? "暂无正在直播的房间" :
                IsHistory ? "暂无观看记录" : People ? "暂无用户" :
                Search && section == "liveSearch" ? "未找到相关直播间，可尝试直接输入房间号" :
                Search && section == "search" ? "未找到相关视频" :
                Search ? "当前队列没有匹配的视频" : "暂无可播放的视频");
            string loadingText = BuildLoadingText();
            labels["Empty"].SetCrispText(noContent ? (busy ? loadingText : empty) : "");
            bool showCancelSearch = busy && noContent && IsRemoteSearchOrChannel;
            bool login = Restricted || SearchLoginRequired;
            // A login response on a later page must leave the existing tiles usable.
            bool footerLogin = !busy && !noContent && SearchLoginRequired;
            bool showRetry = showCancelSearch || footerLogin || (!busy && noContent && !idleLiveSearchPrompt &&
                (login || videoIssue || canceledSearch || (!preSubmitRemoteEmpty && (error != null || page.HasMore))));
            bool hasSwitch = buttons.TryGetValue("SwitchToQueue", out var queueButton);
            bool showSwitch = !showCancelSearch && hasSwitch && showRetry && videoIssue && Search;
            float rowY = footerLogin ? -.492f : -.196f;
            buttons["RetryBrowse"].transform.localPosition = new Vector3(showSwitch ? -.158f : 0f, rowY, -.016f);
            string retryLabel = showCancelSearch ? "取消搜索" : login ? "登录抖音" : page.HasMore ? "下一页" : UiStrings.Retry;
            bool retryEnabled = showCancelSearch ? true : login ? owner.Online != null : !cooling;
            ShowButton("RetryBrowse", showRetry, retryLabel, false, retryEnabled);
            if (hasSwitch)
            {
                queueButton.transform.localPosition = new Vector3(.158f, rowY, -.016f);
                ShowButton("SwitchToQueue", showSwitch, "切到当前队列");
            }
            bool multiPage = !noContent && (start > 0 || Count > 8 || page.HasMore);
            ShowButton("QueuePrev", multiPage, null, false, !busy && start > 0);
            ShowButton("QueueNext", multiPage, null, false, !busy && (start + 8 < Count || (page.HasMore && !cooling && !footerLogin)));
            ShowButton("BrowseBack",!Home);
            string summary = (Live || section == "liveSearch" || section == "liveFilter") ? "直播间"
                : IsFormatChannelSection ? (FormatChannelCatalog.GetSpec(activeFormatChannel)?.Label ?? "空间视频")
                : Search && section == "filter" ? "当前队列"
                : IsHistory ? "本机记录" : People ? "用户" : "视频";
            string hint = Search && showingHot ? (hotPending ? "热搜加载中" : hot.Count == 0 ? "热搜暂不可用" : "抖音热搜") : null;
            if (section == "search" && !noContent)
            {
                var intent = SearchIntentParser.Parse(value);
                if (intent != SearchIntent.None)
                {
                    int matched = 0;
                    for (int i = start; i < Count && i < start + cells.Length; i++)
                        if (SearchIntentParser.Matches(page.Items[i], intent)) matched++;
                    summary = (matched > 0 ? $"本页识别 {matched} 条" : "本页无格式标记") + UiStrings.Sep + summary;
                }
            }
            labels["Page"].SetCrispText(footerLogin ? "" : Short(busy ? loadingText : feedback ?? hint ?? (noContent ? "" :
                displayError ?? $"{summary} {Count}{UiStrings.Sep}{1 + start / 8} / {(Count + 7) / 8}{(page.HasMore ? "+" : "")}"), 26));
        }
    }
}
