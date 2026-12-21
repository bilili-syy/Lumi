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
            private readonly Transform tile;
            private readonly BoxCollider hit;
            private readonly Text caption, detail, badge;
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
                image=root.Find("Cover").GetComponent<DiscoveryImage>();
            }
            public void Draw(int slot,float top,float height,string title,string author,string mark,bool selected,Texture2D local,string url,bool round)
            {
                Button.gameObject.SetActive(true);
                Button.IsActive=selected;
                Button.transform.localPosition=new Vector3((slot%4-1.5f)*.413f,top-height*.5f,-.018f);
                tile.localScale=new Vector3(.393f,height,1);
                Button.SetAspectRatio(.393f/Mathf.Max(.1f,height));
                hit.size=new Vector3(.390f,height,.025f);
                float content=height-.122f;
                image.transform.localScale=new Vector3(round ? content : .369f,content,1);
                image.transform.localPosition=new Vector3(0,.051f,-.017f);
                image.Show(local,url,slot,round);
                caption.transform.parent.localPosition=new Vector3(0,-height*.5f+.076f,-.024f);
                detail.transform.parent.localPosition=new Vector3(0,-height*.5f+.032f,-.024f);
                badge.transform.parent.localPosition=new Vector3(.1225f,-height*.5f+.032f,-.024f);
                caption.text=Short(title,11);
                detail.text=Short(author,string.IsNullOrEmpty(mark) ? 11 : 7);
                badge.text=mark;
                badge.color=selected ? Color.white : new Color(.76f,.91f,1f,.95f);
            }
        }
        private void ShowButton(string key,bool visible,string text=null,bool selected=false,bool enabled=true)
        {
            var b=buttons[key];
            b.gameObject.SetActive(visible);
            if (!visible) return;
            if(text!=null) b.SetLabel(text);
            b.Interactable=enabled;
            b.IsActive=selected;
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
        private void DrawCell(int slot)
        {
            int index=start+slot;
            if(index>=Count || Restricted) { cells[slot].Button.gameObject.SetActive(false); return; }
            bool tallHome = (Home && section != "categories") || Live;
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
                cells[slot].Draw(slot,top,h,p.name,string.IsNullOrEmpty(p.handle) ? "查看主页" : "@"+p.handle,"作品 ›",false,null,p.avatar,true);
                return;
            }
            var item=page.Items[index];
            bool playing=owner.Playback.CommittedItem?.Id==item.Id;
            if (item.IsLive)
            {
                string liveBadge = playing ? "直播中" : (item.ViewerCount > 0 ? "LIVE · " + CountText(item.ViewerCount) : "LIVE");
                Texture2D liveLocal = string.IsNullOrEmpty(item.CoverUrl) ? LocalCover(item) : null;
                string liveCoverUrl = !string.IsNullOrEmpty(item.CoverUrl) ? item.CoverUrl : null;
                string liveCaption = liveLocal == null ? item.Title : item.Title.Split('（')[0];
                cells[slot].Draw(slot, top, h, liveCaption, item.Author, liveBadge, playing, liveLocal, liveCoverUrl, false);
                return;
            }
            double time=IsHistory ? owner.ResumeAt(item.Id) : item.DurationSeconds;
            string stamp=playing ? "播放中" : time>0 ? $"{(int)time/60:00}:{(int)time%60:00}" : "";
            var local=LocalCover(item);
            string caption=local==null ? item.Title : item.Title.Split('（')[0];
            cells[slot].Draw(slot,top,h,caption,item.Author,stamp,playing,local,owner.Online?.Cover(item.Id),false);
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
            labels["Stats"].text=stats ? $"作品 {CountText(person.posts)}     关注 {CountText(person.following)}     粉丝 {CountText(person.followers)}     获赞 {CountText(person.likes)}" : "";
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
                    ShowButton("Section"+i,Home || Me,(Home ? HomeLabels : MeLabels)[i],section==(Home ? HomeKeys : MeKeys)[i]);
                }
            }
            string queryPrompt = IsLiveSearchMode
                ? (Editing ? "输入主播名或房间号…" : "输入主播名、关键词或房间号")
                : (Editing ? "输入关键词…" : "输入标题、作者或关键词");
            ShowButton("Query", Search, term.Length == 0 ? queryPrompt : Short(term, 31), Editing);
            ShowButton("SearchSubmit", Search, "搜索", true, !string.IsNullOrWhiteSpace(term));
            string scopeLabel = searchScope == SearchScope.LiveRoom ? "范围 · 抖音直播"
                : searchScope == SearchScope.OnlineVideo ? "范围 · 全站视频"
                : "范围 · 当前队列";
            ShowButton("SearchScope", Search, scopeLabel, false, CanSwitchSearchScope);
            keywords.Clear();
            if(section=="categories") keywords.AddRange(Categories);
            else if(Search)
            {
                if(showingHot) keywords.AddRange(hot);
                else keywords.AddRange(Suggest(term,owner.SearchHistory,hot,owner.Playback.CopyQueueSnapshot()));
            }
            for(int i=0;i<6;i++) ShowButton("Keyword"+i,i<keywords.Count,i<keywords.Count ? Short(keywords[i],9) : "");
            for(int i=0;i<8;i++) DrawCell(i);
            bool noContent = Count == 0;
            bool preSubmitRemoteEmpty = noContent && Search &&
                ((section == "filter" && searchScope == SearchScope.OnlineVideo) ||
                 (section == "liveFilter" && searchScope == SearchScope.LiveRoom)) &&
                !string.IsNullOrWhiteSpace(term);
            bool idleLiveSearchPrompt = noContent && Search && section == "liveFilter" && string.IsNullOrWhiteSpace(term);
            string empty = Restricted ? "登录后可查看" :
                error ?? (preSubmitRemoteEmpty ? (searchScope == SearchScope.LiveRoom ? "点击「搜索」查找抖音直播（支持直接输入房间号）" : "当前队列无匹配，点击「搜索」查找抖音全站") :
                idleLiveSearchPrompt ? "输入主播名、关键词或房间号，点击「搜索」" :
                Live && section == "liveFollowing" ? "暂无关注的主播开播" :
                Live ? "暂无正在直播的房间" :
                IsHistory ? "暂无观看记录" : People ? "暂无用户" :
                Search && section == "liveSearch" ? "未找到相关直播间，可尝试直接输入房间号" :
                Search && section == "search" ? "未找到相关视频" :
                Search ? "当前队列没有匹配的视频" : "暂无可播放的视频");
            labels["Empty"].text = noContent ? (busy ? (section == "liveSearch" ? "正在搜索直播间…" : section == "search" ? "正在搜索抖音全站…" : "正在加载…") : empty) : "";
            ShowButton("RetryBrowse", !busy && noContent && !preSubmitRemoteEmpty && !idleLiveSearchPrompt && (Restricted || error != null || page.HasMore), Restricted ? "登录抖音" : page.HasMore ? "下一页" : "重试", false, !Restricted || owner.Online != null);
            bool multiPage = !noContent && (start > 0 || Count > 8 || page.HasMore);
            ShowButton("QueuePrev", multiPage, null, false, !busy && start > 0);
            ShowButton("QueueNext", multiPage, null, false, !busy && (start + 8 < Count || page.HasMore));
            ShowButton("BrowseBack",!Home);
            bool showNewSearch = Search && !AutoOption && !showingHot && term.Length > 0;
            bool showClearSearch = Search && !AutoOption && !showingHot && term.Length == 0 && owner.SearchHistory.Count > 0;
            ShowButton("BrowseExtra", AutoOption || IsHistory || showNewSearch || showClearSearch,
                AutoOption ? (continuous ? "连续播放 开" : "连续播放 关") :
                showNewSearch ? "清空重搜" :
                confirming ? "确认清空" : Search ? "清空搜索" : "清空本机", AutoOption && continuous);
            string summary = (Live || section == "liveSearch" || section == "liveFilter") ? "直播间"
                : Search && section == "filter" ? "当前队列"
                : IsHistory ? "本机记录" : People ? "用户" : "视频";
            string hint = Search && showingHot ? (hotPending ? "热搜加载中" : hot.Count == 0 ? "热搜暂不可用" : "抖音热搜") : null;
            labels["Page"].text = Short(busy ? (section == "liveSearch" ? "正在搜索直播间…" : section == "search" ? "正在搜索…" : "正在加载…") : feedback ?? hint ?? (noContent ? "" :
                error ?? $"{summary}  {Count}    ·    {1 + start / 8} / {(Count + 7) / 8}{(page.HasMore ? "+" : "")}"), 26);
        }
        private static string CountText(long n) => n>=100000000 ? (n/100000000d).ToString("0.#")+"亿" : n>=10000 ? (n/10000d).ToString("0.#")+"万" : n.ToString();
    }
}
