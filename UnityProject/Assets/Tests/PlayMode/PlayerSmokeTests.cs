#if UNITY_EDITOR
using System.Collections;
using System.IO;
using NUnit.Framework;
using PhotonVR.Core;
using PhotonVR.Playback;
using PhotonVR.Rendering;
using PhotonVR.Sources;
using PhotonVR.UI;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

public class PlayerSmokeTests
{
    static string Output => Path.GetFullPath(Path.Combine(Application.dataPath, "../../artifacts/round15", System.Environment.GetEnvironmentVariable("PHOTON_RUN") ?? "editor"));
    static T Find<T>() where T : Object => Object.FindFirstObjectByType<T>(FindObjectsInactive.Include);
    static void Click(string name)
    {
        var obj = GameObject.Find("Btn_" + name);
        Assert.IsNotNull(obj, name);
        obj.GetComponent<SpatialGlassButton>().TriggerClick();
    }
    static void QuickControls()
    {
        Click("Home");
        Click("BrowseAction");
    }
    static void CheckRay(string name)
    {
        Physics.SyncTransforms();
        var target = GameObject.Find("Btn_" + name);
        Assert.IsNotNull(target, name);
        var eye = Camera.main.transform.position;
        Assert.IsTrue(Physics.Raycast(eye, target.transform.position - eye, out var hit, 9f));
        Assert.AreSame(target, hit.collider.gameObject, "Blocked control " + name);
    }
    static void Capture(string name, float fov = 67f)
    {
        var cam = Camera.main;
        var rt = RenderTexture.GetTemporary(1920, 1440, 24);
        var tex = new Texture2D(rt.width, rt.height, TextureFormat.RGB24, false);
        var old = RenderTexture.active;
        var target = cam.targetTexture;
        var angle = cam.fieldOfView;
        try
        {
            cam.targetTexture = rt;
            cam.fieldOfView = fov;
            cam.Render();
            RenderTexture.active = rt;
            tex.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0);
            Directory.CreateDirectory(Output);
            File.WriteAllBytes(Path.Combine(Output, name + ".png"), tex.EncodeToPNG());
        }
        finally
        {
            cam.targetTexture = target;
            cam.fieldOfView = angle;
            RenderTexture.active = old;
            RenderTexture.ReleaseTemporary(rt);
            Object.Destroy(tex);
        }
    }

    static void CaptureView(string name, float yaw, float pitch)
    {
        var view = Camera.main.transform;
        var initial = view.rotation;
        try { view.rotation = initial * Quaternion.Euler(pitch,yaw,0); Capture(name,76); }
        finally { view.rotation = initial; }
    }

    [UnityTest]
    public IEnumerator DanmakuPlayback()
    {
        const string prefix = MinimalPlayerController.DanmakuPrefs;
        var keys = new[]{"enabled","size","speed","density"};
        var saved = System.Array.ConvertAll(keys, k => PlayerPrefs.GetInt(prefix+k, -1));
        string key = null, oldNotes = null;
        try
        {
            foreach (string k in keys) PlayerPrefs.SetInt(prefix+k,1);
            yield return SceneManager.LoadSceneAsync("MinimalPlayer");
            var player = Find<MinimalPlayerController>();
            var layer = Find<SpatialDanmakuLayer>();
            var backend = Find<UnityVideoPlayerBackend>();
            var screen = Find<SpatialScreenController>();
            var hud = Find<SpatialHudVisibilityController>();
            double deadline = Time.realtimeSinceStartupAsDouble + 14;
            while (player.NotesKey == null || !backend.IsPlaying || screen.IsTransitionActive)
            {
                Assert.Less(Time.realtimeSinceStartupAsDouble,deadline,"Missing committed timeline");
                yield return null;
            }
            key = player.NotesKey;
            if (PlayerPrefs.HasKey(key)) oldNotes = PlayerPrefs.GetString(key);
            PlayerPrefs.DeleteKey(key);
            Find<EnvironmentModeController>().SelectUserScene(SpatialSceneId.WarmLounge,false);
            yield return new WaitForSecondsRealtime(1.7f);
            hud.NotifyExplicitActivity("danmaku");
            Click("Danmaku");
            Assert.IsFalse(layer.DanmakuEnabled);
            Click("Danmaku");
            Click("More");
            CheckRay("DanmakuSettings");
            Click("DanmakuSettings");
            yield return new WaitForSecondsRealtime(.3f);
            foreach (string group in new[]{"Size","Speed","Density"})
            {
                for(int n=0;n<3;n++) CheckRay("Danmaku"+group+n);
                Click("Danmaku"+group+2);
                Assert.AreEqual(2,PlayerPrefs.GetInt(prefix+group.ToLowerInvariant()));
                Click("Danmaku"+group+1);
            }
            CheckRay("DanmakuToggle");
            CheckRay("DanmakuInput");
            CheckRay("DanmakuSave");
            Click("DanmakuToggle");
            Assert.IsFalse(GameObject.Find("Btn_DanmakuInput").GetComponent<SpatialGlassButton>().Interactable);
            Click("DanmakuToggle");
            Click("DanmakuInput");
            var panel = Find<DanmakuPanel>();
            panel.SetDraft("今天的天空真好看");
            yield return null;
            Capture("danmaku-settings", 43);
            long request = backend.LastAttemptRequestId;
            Click("DanmakuSave");
            StringAssert.Contains("今天的天空真好看",PlayerPrefs.GetString(key));
            Assert.IsFalse(panel.isActiveAndEnabled);
            yield return new WaitForSecondsRealtime(1.95f);
            Assert.AreEqual(1,layer.ActiveBulletCount);
            var label = layer.GetComponentInChildren<UnityEngine.UI.Text>();
            Assert.AreEqual("今天的天空真好看",label.text);
            Assert.IsFalse(label.supportRichText);
            Capture("danmaku", 52);
            Click("PlayPause");
            yield return new WaitForSecondsRealtime(.15f);
            var x = label.rectTransform.anchoredPosition.x;
            yield return new WaitForSecondsRealtime(.2f);
            Assert.AreEqual(x,label.rectTransform.anchoredPosition.x,.1f);
            Click("Danmaku");
            Assert.AreEqual(0,layer.ActiveBulletCount);
            Click("Danmaku");
            yield return null;
            Assert.AreEqual(1,layer.ActiveBulletCount);
            Assert.AreEqual(request,backend.LastAttemptRequestId);
            Click("PlayPause");
            QuickControls();
            Click("Next");
            Assert.AreEqual(0,layer.ScheduledCount);
            Assert.IsNull(GameObject.Find("ToastBannerRoot"));
            deadline = Time.realtimeSinceStartupAsDouble+10;
            while (player.NotesKey == null || screen.IsTransitionActive)
            {
                Assert.Less(Time.realtimeSinceStartupAsDouble,deadline);
                yield return null;
            }
            Assert.AreNotEqual(key,player.NotesKey);
            yield return null;
            Assert.AreEqual(0,GameObject.Find("Channels").transform.localPosition.x,.001f);
            CheckRay("Following");
            CheckRay("Mute");
            CheckRay("Dismiss");
            Capture("channels-wide",52);
            Click("Dismiss");
            layer.LoadItems(new[]{new DanmakuItem { TimeSeconds = 0, Text = "横屏弹幕也要看得清楚" }});
            layer.Tick(1);
            var wide = layer.GetComponentInChildren<UnityEngine.UI.Text>();
            float startX = wide.rectTransform.anchoredPosition.x;
            layer.Tick(2);
            Assert.AreEqual(8 * wide.fontSize,startX - wide.rectTransform.anchoredPosition.x,.01f);
            Canvas.ForceUpdateCanvases();
            Capture("danmaku-wide",52);
            layer.ClearAll();
            QuickControls();
            Click("Prev");
            while (player.NotesKey != key || screen.IsTransitionActive)
            {
                Assert.Less(Time.realtimeSinceStartupAsDouble,deadline);
                yield return null;
            }
            yield return null;
            Assert.AreEqual(1,layer.ScheduledCount);
            Click("Dismiss");
            Click("More"); Click("DanmakuSettings");
            CheckRay("DanmakuClear");
            Click("DanmakuClear");
            Assert.IsTrue(PlayerPrefs.HasKey(key));
            Click("DanmakuClear");
            Assert.IsFalse(PlayerPrefs.HasKey(key));
            yield return null;
            Assert.AreEqual(0,layer.ScheduledCount);
            Click("DanmakuClose");
            // Render a deterministic burst on the real surface without any online account.
            Click("PlayPause");
            yield return new WaitForSecondsRealtime(.2f);
            var burst = new System.Collections.Generic.List<DanmakuItem>();
            foreach (var line in new[]{"这一段好流畅", "光线很好看", "蓝色在右边", "听到声音了", "竖屏测试", "第六条", "第七条", "第八条"})
                burst.Add(new DanmakuItem { Text = line, TimeSeconds = .1 });
            layer.LoadItems(burst);
            layer.SetStyle(1,1,0);
            layer.Tick(2);
            Assert.AreEqual(3,layer.ActiveBulletCount);
            layer.SetStyle(1,1,1);
            layer.Tick(2.6);
            Assert.AreEqual(5,layer.ActiveBulletCount);
            Canvas.ForceUpdateCanvases();
            Capture("danmaku-lanes",52);
            layer.Tick(20);
            Assert.AreEqual(0,layer.ActiveBulletCount);
            layer.Tick(1);
            Assert.AreEqual(5,layer.ActiveBulletCount);
            layer.ClearAll();
        }
        finally
        {
            if (key != null)
            {
                if (oldNotes == null) PlayerPrefs.DeleteKey(key); else PlayerPrefs.SetString(key,oldNotes);
            }
            for(int i=0;i<keys.Length;i++)
                if(saved[i]<0) PlayerPrefs.DeleteKey(prefix+keys[i]); else PlayerPrefs.SetInt(prefix+keys[i],saved[i]);
            PlayerPrefs.Save();
        }
    }

    [Test]
    public void DiscoveryBridgePayloads()
    {
        var source=new DouyinMediaSource();
        var videos=source.DecodeBrowse(@"{""ok"":true,""hasMore"":true,""nextCursor"":""c2"",""items"":[
            {""id"":""demo"",""title"":""山海"",""author"":""作者"",""cover"":""cover"",""authorSecUid"":""abc"",""userDigged"":true,""durationMs"":32200,""streamUrl"":""local""},
            {""id"":""demo"",""streamUrl"":""dup""},{""id"":""invalid""}]}");
        Assert.AreEqual(1,videos.Videos.Items.Count);
        Assert.IsTrue(videos.Videos.HasMore);
        Assert.AreEqual("c2",videos.Videos.NextCursor);
        Assert.AreEqual(32.2,videos.Videos.Items[0].DurationSeconds,.001);
        Assert.AreEqual("abc",source.AuthorId("demo"));
        Assert.AreEqual("cover",source.Cover("demo"));
        Assert.IsTrue(source.IsLiked("demo"));
        var people=source.DecodeBrowse(@"{""ok"":true,""profile"":{""name"":""作者"",""followers"":4000000000,""followed"":true},""people"":[{""secUid"":""xyz""}],""words"":[""风景""]}");
        Assert.AreEqual(4000000000L,people.Profile.followers);
        Assert.IsTrue(people.Profile.followed);
        Assert.AreEqual("xyz",people.People[0].secUid);
        Assert.AreEqual("风景",people.Words[0]);
        Assert.IsNotEmpty(source.DecodeBrowse("malformed").Error);
        var expired = source.DecodeBrowse(@"{""ok"":false,""error"":""请重新登录"",""authExpired"":true}");
        Assert.AreEqual("请重新登录",expired.Error);
        Assert.IsTrue(expired.AuthExpired);
        source.SelectCollection("posts","abc");
        Assert.AreEqual("douyin_posts",source.SourceId);
        source.CommitChannelAfterCandidateFetch(DouyinChannel.Following);
        Assert.IsFalse(source.IsCollection);
        Assert.AreEqual("douyin_following",source.SourceId);
    }

#if UNITY_EDITOR
    [UnityTest]
    public IEnumerator DiscoverySimulatedAccount()
    {
        yield return SceneManager.LoadSceneAsync("MinimalPlayer");
        var controller=Find<MinimalPlayerController>();
        var backend=Find<UnityVideoPlayerBackend>();
        var panel=Find<PlayerQueuePanel>();
        double deadline=Time.realtimeSinceStartupAsDouble+12;
        while (!backend.IsPlaying || Find<SpatialScreenController>().IsTransitionActive) { Assert.Less(Time.realtimeSinceStartupAsDouble,deadline); yield return null; }
        Find<EnvironmentModeController>().SelectUserScene(SpatialSceneId.WarmLounge,false);
        yield return new WaitForSecondsRealtime(.3f);
        const System.Reflection.BindingFlags flags=System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance;
        var field=typeof(MinimalPlayerController).GetField("_douyinSource",flags);
        Assert.IsNull(field.GetValue(controller));
        var source=new DouyinMediaSource();
        var terms=(System.Collections.Generic.List<string>)typeof(MinimalPlayerController).GetProperty("SearchHistory",flags).GetValue(controller);
        var savedTerms=terms.ToArray();
        var session=(PlaybackSession)typeof(MinimalPlayerController).GetField("_session",flags).GetValue(controller);
        var videos=new BrowseResult();
        videos.Videos.Items=session.CopyQueueSnapshot();
        var account=new CreatorInfo {self=true,secUid="test",name="演示账号",handle="editor_demo",posts=4,following=9,followers=32500,likes=122000};
        var author=new CreatorInfo {secUid="user8",name="演示作者",handle="creator_demo",posts=4,following=27,followers=1624,likes=45000,followed=true,bio="这是离线界面测试，作品使用本地诊断样片。"};
        var users=new CreatorInfo[9];
        for(int n=0;n<9;n++) users[n]=new CreatorInfo {name="演示用户 "+(n+1),handle="demo_"+n,secUid="user"+n};
        int writes=0, selfCalls=0, detailCalls=0;
        var late=new System.Threading.Tasks.TaskCompletionSource<BrowseResult>();
        var seen=new System.Collections.Generic.HashSet<string>();
        source.PreviewRequest=(key,arg,cursor,ct)=>{
            seen.Add(key);
            if(key=="saved") return late.Task;
            var result=videos;
            if(key=="self") { selfCalls++; result = selfCalls == 1 ? new BrowseResult() : new BrowseResult{Profile=account}; }
            if(key=="author") result=new BrowseResult{Profile=author};
            if(key=="following" || key=="followers") result=new BrowseResult{People=users};
            if(key=="hot") result=new BrowseResult{Words=new[]{"演示热词"}};
            if(key=="detail") { detailCalls++; result=new BrowseResult{Videos=new MediaPageResult{Error=PlaybackErrorKind.NetworkError,ErrorMessage="视频已失效或不可见"}}; }
            if(key=="unfollow" || key=="follow") { writes++; result=new BrowseResult(); }
            return System.Threading.Tasks.Task.FromResult(result);
        };
        field.SetValue(controller,source);
        try
        {
            long request=backend.LastAttemptRequestId;
            Click("Profile");
            Assert.IsTrue(GameObject.Find("Btn_Profile").GetComponent<SpatialGlassButton>().IsActive);
            // First self profile failed transiently; switching tab retries self profile and recovers.
            Click("Section1");
            Assert.AreEqual(2, selfCalls);
            Click("Section0");
            yield return new WaitForSecondsRealtime(.16f);
            CheckRay("Section0"); CheckRay("QueueItem3");
            Capture("profile-demo",47);
            Click("Section1"); Click("Section2"); Click("Section5"); Click("Section4");
            float topRowH = GameObject.Find("Btn_QueueItem0").transform.Find("VisualRoot/Tile").localScale.y;
            float botRowH = GameObject.Find("Btn_QueueItem4").transform.Find("VisualRoot/Tile").localScale.y;
            Assert.AreEqual(topRowH, botRowH, .001f, "Two-row user cards should have equal height");
            Capture("followers-demo",47);
            for(int i=0;i<8;i++) CheckRay("QueueItem"+i);
            Click("Section3"); Click("QueueNext");
            Assert.IsNull(GameObject.Find("Btn_QueueItem1"));
            Click("QueueItem0");
            Assert.AreEqual("author",panel.View);
            CheckRay("BrowseAction"); CheckRay("QueueItem3");
            Capture("creator-demo",47);
            late.SetResult(new BrowseResult());
            yield return null;
            CheckRay("QueueItem3");
            Click("BrowseBack"); Assert.AreEqual("me",panel.View);
            Assert.IsNull(GameObject.Find("Btn_QueueItem1"));
            Click("QueueItem0"); Click("BrowseAction"); Assert.AreEqual(0,writes);
            Click("BrowseAction"); Assert.AreEqual(1,writes);
            Click("BrowseBack"); CheckRay("QueueItem7");
            Click("BrowseSearch");
            Assert.IsTrue(GameObject.Find("Btn_Search").GetComponent<SpatialGlassButton>().IsActive);
            Click("BrowseAction"); CheckRay("Keyword0"); Click("Keyword0");
            CheckRay("QueueItem3"); Click("QueueClose");
            Assert.IsFalse(GameObject.Find("Btn_Search").GetComponent<SpatialGlassButton>().IsActive);
            foreach(string key in new[]{"mine","liked","saved","history","following","followers","author","posts","hot","search","unfollow"}) Assert.IsTrue(seen.Contains(key),key);
            Assert.AreEqual(request,backend.LastAttemptRequestId);
            Assert.AreEqual(0, detailCalls);
        }
        finally
        {
            controller.SetMoreMenuOpen(false);
            field.SetValue(controller,null);
            terms.Clear(); terms.AddRange(savedTerms);
            typeof(MinimalPlayerController).GetField("_catalogDirty",flags).SetValue(controller,true);
            typeof(MinimalPlayerController).GetMethod("SaveCatalog",flags).Invoke(controller,null);
        }
    }
#endif

    [UnityTest]
    public IEnumerator DiscoveryNavigation()
    {
        string[] keys={"photonvr.discovery.guest","photonvr.resume.store.guest","photonvr.resume.enabled"};
        string oldCatalog=PlayerPrefs.GetString(keys[0],null),oldProgress=PlayerPrefs.GetString(keys[1],null);
        int enabled=PlayerPrefs.GetInt(keys[2],-1);
        PlayerPrefs.DeleteKey(keys[0]); PlayerPrefs.DeleteKey(keys[1]); PlayerPrefs.SetInt(keys[2],1);
        yield return SceneManager.LoadSceneAsync("MinimalPlayer");
        var backend=Find<UnityVideoPlayerBackend>();
        var screen=Find<SpatialScreenController>();
        var browser=Find<PlayerQueuePanel>();
        float original=screen.UserScaleMultiplier;
        try
        {
            double deadline=Time.realtimeSinceStartupAsDouble+14;
            while (!backend.IsPlaying || screen.IsTransitionActive) { Assert.Less(Time.realtimeSinceStartupAsDouble,deadline); yield return null; }
            Find<EnvironmentModeController>().SelectUserScene(SpatialSceneId.WarmLounge,false);
            long request=backend.LastAttemptRequestId;
            Click("Home");
            Assert.AreEqual("home",browser.View);
            Assert.IsTrue(GameObject.Find("Btn_Home").GetComponent<SpatialGlassButton>().IsActive);
            Assert.AreEqual(1f, GameObject.Find("QueuePlate").GetComponent<MeshRenderer>().sharedMaterial.GetFloat("_UseModalBlur"), .01f);
            float card0H = GameObject.Find("Btn_QueueItem0").transform.Find("VisualRoot/Tile").localScale.y;
            float card1H = GameObject.Find("Btn_QueueItem1").transform.Find("VisualRoot/Tile").localScale.y;
            Assert.AreEqual(card0H, card1H, .001f, "Single-row gallery cards should align uniformly");
            foreach(float scale in new[]{1f,SpatialWindowLayoutMemory.MinScale,SpatialWindowLayoutMemory.MaxScale})
            {
                screen.SetUserScale(scale,false);
                yield return new WaitForSecondsRealtime(.25f);
                foreach(string key in new[]{"BrowseHome","BrowseSearch","BrowseMe","BrowseAction","Section0","Section1","Section6","QueueClose","QueueItem0","QueueItem3"}) CheckRay(key);
                if(scale==1) Capture("home",47);
            }
            screen.SetUserScale(original,false);
            Click("Section6"); CheckRay("Keyword0"); CheckRay("Keyword3");
            Capture("topics",47);
            Click("Section1");
            Assert.IsNull(GameObject.Find("Btn_QueueItem0"));
            Assert.IsFalse(GameObject.Find("Btn_RetryBrowse").GetComponent<SpatialGlassButton>().Interactable);
            Click("BrowseMe");
            Assert.AreEqual("me",browser.View);
            CheckRay("QueueItem0");
            Capture("me",47);
            Click("Section3");
            Assert.IsNull(GameObject.Find("Btn_QueueItem0"));
            Click("BrowseSearch");
            Assert.AreEqual("search",browser.View);
            CheckRay("Query"); Click("Query"); Assert.IsTrue(browser.Editing);
            browser.Filter("基线"); Click("SearchSubmit");
            Assert.IsFalse(browser.Editing);
            CheckRay("QueueItem1"); Assert.IsNull(GameObject.Find("Btn_QueueItem2"));
            CheckRay("Keyword0"); CheckRay("BrowseExtra");
            Capture("search",47);
            StringAssert.Contains("基线",PlayerPrefs.GetString(keys[0]));
            StringAssert.DoesNotContain("file:",PlayerPrefs.GetString(keys[0]));
            Assert.AreEqual(request,backend.LastAttemptRequestId);
            Assert.IsTrue(backend.IsPlaying);
            Click("QueueItem1");
            Assert.IsFalse(browser.isActiveAndEnabled);
            deadline=Time.realtimeSinceStartupAsDouble+10;
            while (!backend.IsPlaying || screen.IsTransitionActive || backend.LastAttemptRequestId==request) { Assert.Less(Time.realtimeSinceStartupAsDouble,deadline); yield return null; }
            Assert.AreEqual(-1,Find<SpatialTabIndicator>().CommittedIndex);
            Click("Home"); CheckRay("QueueItem1"); Assert.IsNull(GameObject.Find("Btn_QueueItem2"));
            Click("Section2"); CheckRay("QueueItem3"); Click("QueueItem0");
            deadline=Time.realtimeSinceStartupAsDouble+10;
            while (screen.IsTransitionActive) { Assert.Less(Time.realtimeSinceStartupAsDouble,deadline); yield return null; }
            Assert.AreEqual(2,Find<SpatialTabIndicator>().CommittedIndex);
            GameObject.Find("Creator").GetComponent<SpatialGlassButton>().TriggerClick();
            Assert.AreEqual("author",browser.View);
            CheckRay("QueueItem3"); CheckRay("BrowseExtra");
            Assert.IsNull(GameObject.Find("Btn_BrowseAction"));
            Capture("author",47);
            Click("BrowseBack"); Assert.AreEqual("home",browser.View);
            Click("BrowseSearch");
            // R15 preserves previous search term within the same session; Back returns to clean Search home to clear history.
            Click("BrowseBack");
            Click("BrowseExtra"); CheckRay("Keyword0");
            Click("BrowseExtra"); Assert.IsNull(GameObject.Find("Btn_Keyword0"));
            Click("QueueClose");

            // A synthetic 12-item first batch with four additional local clips on the next request.
            var playback=(PlaybackSession)typeof(MinimalPlayerController).GetField("_session",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).GetValue(Find<MinimalPlayerController>());
            var demo=new DemoFeedMediaSource(playback.CopyQueueSnapshot()){MaxPages=4};
            var first=new MediaPageResult{HasMore=true,NextCursor="3"};
            for(int n=0;n<3;n++) first.Items.AddRange(demo.LoadPageAsync(n.ToString(),4,System.Threading.CancellationToken.None).Result.Items);
            Assert.IsTrue(playback.CommitPrefetchedSource(demo,first));
            yield return new WaitForSecondsRealtime(.65f);
            Click("Home"); Click("Section3");
            for (int i=0;i<8;i++) CheckRay("QueueItem"+i);
            CheckRay("QueueNext"); Click("QueueNext");
            Assert.AreEqual(16,playback.QueueCount);
            Assert.AreEqual(0,playback.CurrentIndex);
            for (int i=0;i<8;i++) CheckRay("QueueItem"+i);
            Capture("paging-demo",47);
            Click("QueueItem7");
            Assert.AreEqual(15,playback.CurrentIndex);
            yield return new WaitForSecondsRealtime(.65f);
            Click("Home"); Click("Section3");
            Assert.IsTrue(GameObject.Find("Btn_QueueItem7").GetComponent<SpatialGlassButton>().IsActive);
            Click("QueuePrev"); CheckRay("QueueItem0"); Click("QueueClose");
        }
        finally
        {
            screen.SetUserScale(original,false);
            if(oldCatalog==null) PlayerPrefs.DeleteKey(keys[0]); else PlayerPrefs.SetString(keys[0],oldCatalog);
            if(oldProgress==null) PlayerPrefs.DeleteKey(keys[1]); else PlayerPrefs.SetString(keys[1],oldProgress);
            if(enabled<0) PlayerPrefs.DeleteKey(keys[2]); else PlayerPrefs.SetInt(keys[2],enabled);
        }
    }

    [UnityTest]
    public IEnumerator ChannelLayoutWithLoginSlot()
    {
        yield return SceneManager.LoadSceneAsync("MinimalPlayer");
        var player = Find<MinimalPlayerController>();
        var screen = Find<SpatialScreenController>();
        var backend = Find<UnityVideoPlayerBackend>();
        var deadline = Time.realtimeSinceStartupAsDouble + 14;
        while (!backend.IsPlaying || screen.IsTransitionActive)
        {
            Assert.Less(Time.realtimeSinceStartupAsDouble,deadline);
            yield return null;
        }
        float original = screen.UserScaleMultiplier;
        try
        {
            Find<EnvironmentModeController>().SelectUserScene(SpatialSceneId.WarmLounge,false);
            QuickControls();
            var eye = Camera.main.transform;
            Assert.Less(Vector3.Angle(eye.forward, screen.transform.position - eye.position), 1f);
            // Exercise the Quest account slot without enabling the online bridge.
            player.ApplyTopBarAccountLayout(true);
            foreach (float scale in new[]{1f,SpatialWindowLayoutMemory.MinScale,SpatialWindowLayoutMemory.MaxScale})
            {
                screen.SetUserScale(scale,false);
                yield return new WaitForSecondsRealtime(.25f);
                foreach (var key in new[]{"Login","Local","Recommend","Following","Prev","Next","Mute","Dismiss","Home","Profile"}) CheckRay(key);
                if (scale==1f) Capture("channels-account",52);
            }
            player.ApplyTopBarAccountLayout(false);
            Assert.IsNull(GameObject.Find("Btn_Login"));
            CheckRay("Local");
        }
        finally { screen.SetUserScale(original,false); }
    }

    [UnityTest]
    public IEnumerator LocalPlaybackAndSwitches()
    {
        yield return SceneManager.LoadSceneAsync("MinimalPlayer");
        var backend = Find<UnityVideoPlayerBackend>();
        var screen = Find<SpatialScreenController>();
        var env = Find<EnvironmentModeController>();
        var hud = Find<SpatialHudVisibilityController>();
        yield return new WaitForSecondsRealtime(1.8f);
        env.SelectUserScene(SpatialSceneId.WarmLounge, false);
        hud.NotifyExplicitActivity("test");
        yield return new WaitForSecondsRealtime(0.65f);
        double deadline = Time.realtimeSinceStartupAsDouble + 10;
        while (!backend.HasRenderedFrameForCurrentVideo || backend.LastRenderedFrameIndex <= 0 || screen.IsTransitionActive)
        {
            Assert.Less(Time.realtimeSinceStartupAsDouble, deadline, "No moving video");
            yield return null;
        }
        hud.NotifyExplicitActivity("test");
        yield return new WaitForSecondsRealtime(0.25f);
        Capture("cabin");
        var header = screen.transform.Find("TopBar");
        var rail = screen.transform.Find("LeftBar");
        Assert.IsNull(screen.transform.Find("RightGlassInteractionBar"));
        Assert.IsNull(screen.transform.Find("BottomGlassControlDock"));
        Assert.AreEqual(1120f/68f, header.Find("TopPlate").localScale.x / header.Find("TopPlate").localScale.y, .0001f);
        Assert.AreEqual(240f/68f, rail.Find("RailPlate").localScale.y / rail.Find("RailPlate").localScale.x, .0001f);
        Assert.AreEqual(.0016f*(560-146f), header.Find("Btn_PlayPause").localPosition.x,.0001f);
        Assert.IsNull(header.Find("Btn_Immersive"), "TopBar helmet button should be moved to More menu in R15");
        foreach (string name in new[]{"Like","Comments","PlayPause","Brightness","More","Home","Search","Danmaku","Profile"}) CheckRay(name);
        Assert.IsNotEmpty(header.Find("CreatorName/Text").GetComponent<UnityEngine.UI.Text>().text);
        Assert.AreEqual(11f,header.Find("Creator/AvatarFallback").GetComponent<MeshRenderer>().sharedMaterial.GetFloat("_IconId"));
        var titleText = header.Find("TitleMask/Text").GetComponent<UnityEngine.UI.Text>();
        var titleCrisp = titleText.GetComponent<SpatialCrispText>();
        if (titleCrisp != null && titleCrisp.IsUsingSdf)
        {
            Assert.Greater(titleCrisp.RenderedCharacterCount, 0);
        }
        else
        {
            Assert.Greater(titleText.cachedTextGenerator.vertexCount, 4);
        }
        CheckRay("ReadTitle");
        var readTitle=GameObject.Find("Btn_ReadTitle").GetComponent<SpatialGlassButton>();
        readTitle.SetHovered(true);
        yield return new WaitForSecondsRealtime(.4f);
        var detail=readTitle.transform.Find("FullTitle");
        Assert.IsTrue(detail.gameObject.activeSelf);
        Assert.AreEqual(header.Find("TitleMask/Text").GetComponent<UnityEngine.UI.Text>().text,detail.GetComponentInChildren<UnityEngine.UI.Text>().text);
        Capture("title");
        readTitle.SetHovered(false);
        Assert.IsFalse(detail.gameObject.activeSelf);
        Click("Brightness");
        var light = GameObject.Find("BrightnessTrack").GetComponent<SpatialSeekBar>();
        yield return null;
        // A background in the later foreground pass hides the slider even when every ray hits it.
        var topPlate = header.Find("TopPlate").GetComponent<MeshRenderer>().sharedMaterial;
        var knob = light.transform.Find("Knob").GetComponent<MeshRenderer>().sharedMaterial;
        var mode = new UnityEngine.Rendering.ShaderTagId("LightMode");
        Assert.AreEqual(knob.shader.FindPassTagValue(0,mode), topPlate.shader.FindPassTagValue(0,mode));
        Assert.Less(topPlate.renderQueue,knob.renderQueue);
        Assert.IsNotNull(GameObject.Find("Btn_PlayPause"), "Brightness popover must keep TopBar controls intact");
        CheckRay("Brightness");
        CheckRay("BrightnessReset");
        var lightEye = Camera.main.transform.position;
        foreach (float x in new[] { -.5f, 0f, .5f })
        {
            Vector3 spot = light.transform.TransformPoint(new Vector3(x,0,0));
            Assert.IsTrue(Physics.Raycast(lightEye, spot - lightEye, out var lightHit, 9f));
            Assert.AreSame(light.gameObject, lightHit.collider.gameObject);
        }
        Capture("brightness");
        light.BeginScrubDrag(light.transform.position);
        light.CommitScrubDrag();
        Assert.AreEqual(.825f, screen.transform.Find("VideoScreenQuad").GetComponent<MeshRenderer>().sharedMaterial.GetFloat("_Brightness"),.001f);
        light.BeginScrubDrag(light.transform.TransformPoint(new Vector3(.85f/1.35f-.5f,0,0)));
        light.CommitScrubDrag();
        Click("Brightness");
        CheckRay("PlayPause");
        CheckRay("Brightness");
        Click("Search");
        yield return new WaitForSecondsRealtime(.2f);
        Capture("queue");
        CheckRay("QueueItem0");
        var browser=Find<PlayerQueuePanel>();
        browser.Filter("__missing_clip__");
        Assert.IsNull(GameObject.Find("Btn_QueueItem0"));
        browser.Filter("");
        CheckRay("QueueClose");
        Click("QueueClose");
        QuickControls();
        yield return new WaitForSecondsRealtime(.24f);
        Capture("channels");
        var tabs = Find<SpatialTabIndicator>();
        var channelLabel = GameObject.Find("ChannelPosition").GetComponentInChildren<UnityEngine.UI.Text>();
        Assert.AreEqual("1 / 4", channelLabel.text);
        Assert.Less(GameObject.Find("Channels").transform.localPosition.y,-.25f);
        Assert.AreEqual(0,GameObject.Find("Channels").transform.localPosition.x,.001f);
        CheckRay("Mute");
        CheckRay("Prev");
        CheckRay("Next");
        CheckRay("Dismiss");
        CheckRay("Recommend");
        CheckRay("Following");
        CheckRay("Local");
        var pointer = Find<SpatialRayInteractor>();
        bool oldMotion = SpatialGlassButton.ReducedMotion;
        bool oldPointer = pointer.enabled;
        pointer.enabled = false;
        var nextButton = GameObject.Find("Btn_Next").GetComponent<SpatialGlassButton>();
        var tabButton = GameObject.Find("Btn_Local").GetComponent<SpatialGlassButton>();
        var hoverIcon = GameObject.Find("Btn_Danmaku").GetComponent<SpatialGlassButton>();
        try
        {
            SpatialGlassButton.ReducedMotion = false;
            var collider = nextButton.GetComponent<BoxCollider>();
            var extent = collider.size;
            var root = nextButton.transform.Find("VisualRoot");
            var plate = root.Find("IconHighlightQuad");
            var glyph = root.Find("VectorIconQuad");
            float restZ = glyph.localPosition.z;
            var mat = plate.GetComponent<MeshRenderer>().sharedMaterial;
            nextButton.SetContactPoint(plate.TransformPoint(new Vector3(.26f,.14f,0)));
            nextButton.SetHovered(true);
            yield return new WaitForSecondsRealtime(.17f);
            var contact = mat.GetVector("_GlassContact");
            Assert.AreEqual(.76f, contact.x, .01f);
            Assert.AreEqual(.64f, contact.y, .01f);
            Assert.AreEqual(1f, contact.z);
            Assert.Greater(root.localScale.x, 1f);
            Assert.Less(glyph.localPosition.z, restZ);
            Assert.AreEqual(extent, collider.size);
            CheckRay("Next");
            var seek = GameObject.Find("SpatialSeekBar").GetComponent<SpatialSeekBar>();
            var thumb = seek.transform.Find("SeekThumb");
            float diameter = thumb.lossyScale.x;
            Assert.AreEqual(diameter, thumb.lossyScale.y, .0001f);
            seek.BeginScrubDrag(seek.transform.TransformPoint(new Vector3(.23f, 0f, 0f)));
            Assert.IsTrue(seek.IsScrubbing);
            Assert.AreEqual(.23f, thumb.localPosition.x, .001f);
            Assert.Greater(thumb.lossyScale.x, diameter);
            Assert.AreEqual(thumb.lossyScale.x, thumb.lossyScale.y, .0001f);
            yield return null;
            Capture("scrub");
            seek.CancelScrubDrag();
            Assert.AreEqual(diameter, thumb.lossyScale.x, .0001f);
            Capture("point");
            nextButton.SetHovered(false);
            hoverIcon.SetHovered(true);
            var tooltip = hoverIcon.transform.Find("HoverTooltip");
            Assert.IsFalse(tooltip.gameObject.activeSelf);
            yield return new WaitForSecondsRealtime(.4f);
            Assert.IsTrue(tooltip.gameObject.activeSelf);
            Assert.AreEqual(1.1f, hoverIcon.transform.Find("VisualRoot").localScale.x,.001f);
            hoverIcon.SetHovered(false);
            Assert.IsFalse(tooltip.gameObject.activeSelf);
            SpatialGlassButton.ReducedMotion = true;
            nextButton.SetHovered(true);
            yield return new WaitForSecondsRealtime(.17f);
            Assert.AreEqual(Vector3.one, root.localScale);
            Assert.AreEqual(restZ, glyph.localPosition.z);
            Assert.AreEqual(.5f, mat.GetVector("_GlassContact").x, .01f);
            nextButton.Interactable = false;
            Assert.AreEqual(0f, mat.GetVector("_GlassContact").z);
            nextButton.Interactable = true;
            SpatialGlassButton.ReducedMotion = false;
            tabButton.SetHovered(true);
            tabButton.TriggerClick();
            yield return new WaitForSecondsRealtime(.065f);
            var tabVisual = tabButton.transform.Find("VisualRoot");
            Assert.AreEqual(Vector3.one, tabVisual.localScale);
            Assert.Greater(tabVisual.Find("HighlightQuad").GetComponent<MeshRenderer>().sharedMaterial.GetVector("_GlassContact").w, 0f);
        }
        finally
        {
            tabButton.SetHovered(false);
            nextButton.SetHovered(false);
            nextButton.Interactable = true;
            hoverIcon.SetHovered(false);
            SpatialGlassButton.ReducedMotion = oldMotion;
            pointer.enabled = oldPointer;
        }
        var beforeTab = backend.LastAttemptRequestId;
        Click("Local");
        Click("Local");
        Assert.AreEqual(beforeTab, backend.LastAttemptRequestId);
        // Exercise the same indicator without a network login or fake online data.
        tabs.SetCandidateTarget(0, true);
        yield return new WaitForSecondsRealtime(.055f);
        tabs.SetCandidateTarget(1, true);
        Assert.AreEqual("1 / 4",channelLabel.text);
        yield return new WaitForSecondsRealtime(.36f);
        Assert.AreEqual("加载中…",channelLabel.text);
        Capture("candidate",50);
        tabs.RevertToCommitted();
        Assert.AreEqual("1 / 4",channelLabel.text);
        Assert.AreEqual(beforeTab,backend.LastAttemptRequestId);
        tabs.SetCandidateTarget(1, true);
        yield return new WaitForSecondsRealtime(.04f);
        tabs.SetCommittedChannel(1);
        yield return new WaitForSecondsRealtime(.19f);
        Assert.AreEqual(1,tabs.CommittedIndex);
        Assert.AreEqual(0f, tabs.transform.Find("TabSelectionPill").localPosition.x, .001f);
        tabs.SetCommittedChannel(2);
        yield return new WaitForSecondsRealtime(.2f);
        deadline = Time.realtimeSinceStartupAsDouble + 6;
        while (!backend.NextPrepared)
        {
            Assert.Less(Time.realtimeSinceStartupAsDouble, deadline, "Next local clip not prepared");
            yield return null;
        }
        Assert.AreEqual(0, backend.PreloadHits);
        var csv = new System.Text.StringBuilder("switch,click_ms,first_display_ms,max_frame_ms,frames,preload_hit\n");
        for (int i = 0; i < 8; i++)
        {
            hud.NotifyExplicitActivity("test");
            yield return null;
            int hits = backend.PreloadHits;
            var old = backend.LastAttemptRequestId;
            double start = Time.realtimeSinceStartupAsDouble;
            Click(i % 2 == 0 ? "Next" : "Prev");
            double click = (Time.realtimeSinceStartupAsDouble - start) * 1000;
            double first = -1, max = 0;
            int frames = 0;
            do
            {
                yield return null;
                frames++;
                max = System.Math.Max(max, Time.unscaledDeltaTime * 1000);
                double elapsed = Time.realtimeSinceStartupAsDouble - start;
                Assert.Less(elapsed, 10, "Switch stalled");
                if (first < 0 && backend.LastAttemptRequestId > old && backend.HasRenderedFrameForCurrentVideo) first = elapsed * 1000;
            } while (first < 0 || screen.IsTransitionActive);
            Assert.That(screen.CurrentAspect, Is.EqualTo(i % 2 == 0 ? 16f / 9 : 9f / 16).Within(0.01f));
            int hit = backend.PreloadHits - hits;
            if (i == 0) Assert.AreEqual(1, hit);
            if (i % 2 == 1) Assert.AreEqual(0, hit, "A previous clip must never pick up the next decoder");
            csv.AppendLine(System.FormattableString.Invariant($"{i},{click:F3},{first:F2},{max:F2},{frames},{hit}"));
        }
        File.WriteAllText(Path.Combine(Output, "switch.csv"), csv.ToString());
        Click("Dismiss");
        Click("More");
        yield return new WaitForSecondsRealtime(0.2f);
        Capture("controls");
        foreach (var key in new[]{"Scene","Ambilight","Curved","ResetLayout","Recenter","MoreBack"}) CheckRay(key);
        Click("Scene");
        yield return new WaitForSecondsRealtime(0.3f);
        Capture("picker", 50);
        var freePos = screen.transform.position;
        var freeRot = screen.transform.rotation;
        var freeScale = screen.UserScaleMultiplier;
        var curved = screen.IsCurvedEnabled;
        var original = backend.LastAttemptRequestId;
        Assert.IsNull(GameObject.Find("Btn_Scene_Concert"));
        CheckRay("Scene_Mars");
        const string activeKey = "photonvr.env.activeScene", lastKey = "photonvr.env.lastVirtual";
        int active = PlayerPrefs.GetInt(activeKey, -1), last = PlayerPrefs.GetInt(lastKey, -1);
        try
        {
            Click("Scene_Mars");
            Assert.AreEqual((int)SpatialSceneId.Mars, PlayerPrefs.GetInt(activeKey));
            Assert.AreEqual((int)SpatialSceneId.Mars, PlayerPrefs.GetInt(lastKey));
            Assert.IsTrue(GameObject.Find("SceneCheckBadge_Mars").activeInHierarchy);
        }
        finally
        {
            if (active < 0) PlayerPrefs.DeleteKey(activeKey); else PlayerPrefs.SetInt(activeKey,active);
            if (last < 0) PlayerPrefs.DeleteKey(lastKey); else PlayerPrefs.SetInt(lastKey,last);
            PlayerPrefs.Save();
        }
        Find<SpatialScenePickerModal>().Close();
        yield return new WaitForSecondsRealtime(.65f);
        Assert.IsTrue(backend.IsPlaying && backend.LastAttemptRequestId == original);
        Assert.IsTrue(GameObject.Find("Env_Mars").activeInHierarchy);
        Capture("mars-portrait", 79);
        deadline = Time.realtimeSinceStartupAsDouble + 6;
        while (!backend.NextPrepared)
        {
            Assert.Less(Time.realtimeSinceStartupAsDouble, deadline, "No standby on Mars");
            yield return null;
        }
        int marsHits = backend.PreloadHits;
        CheckRay("Home");
        CheckRay("PlayPause");
        CheckRay("Like");
        CheckRay("More");
        CheckRay("Danmaku");
        Physics.SyncTransforms();
        var eye = Camera.main.transform.position;
        var video = screen.transform.Find("VideoScreenQuad");
        Assert.IsTrue(Physics.Raycast(eye, video.position-eye, out var body, 9f));
        Assert.AreSame(video, body.transform);
        screen.GetCurrentSizeMeters(out _, out float height);
        Ray DragRay(float x, float y) => new Ray(eye, body.point-eye + screen.transform.TransformVector(new Vector3(x,y,0)*height));
        var hand = UnityEngine.XR.XRNode.RightHand;
        pointer.BeginVideoSwipe(body.point, hand);
        pointer.TrackVideoSwipe(DragRay(0,.05f), true);
        Assert.IsFalse(pointer.IsDraggingActive);
        Assert.AreEqual(original, backend.LastAttemptRequestId);
        yield return new WaitForSecondsRealtime(.45f);
        Assert.AreEqual(0f, video.localPosition.y, .001f);
        pointer.BeginVideoSwipe(body.point, hand);
        pointer.TrackVideoSwipe(DragRay(.35f,.21f), true);
        Assert.AreEqual(original, backend.LastAttemptRequestId);
        pointer.BeginVideoSwipe(body.point, hand);
        pointer.TrackVideoSwipe(DragRay(0,-.22f), false);
        Assert.Less(video.localPosition.y, 0f);
        Assert.AreEqual(video.localPosition,Find<SpatialDanmakuLayer>().transform.localPosition);
        pointer.ForceCancelActiveInteraction();
        Assert.AreEqual(original, backend.LastAttemptRequestId);
        pointer.BeginVideoSwipe(body.point, hand);
        pointer.TrackVideoSwipe(DragRay(0,.24f), false);
        float draggedY = video.localPosition.y;
        Assert.Greater(draggedY, height * .15f);
        pointer.TrackVideoSwipe(DragRay(0,.24f), true);
        Assert.IsFalse(pointer.IsDraggingActive);
        Assert.IsTrue(screen.IsTransitionActive);
        Assert.AreEqual(draggedY, screen.transform.Find("TransitionSnapshotQuad").localPosition.y, .001f);
        deadline = Time.realtimeSinceStartupAsDouble + 10;
        do
        {
            yield return null;
            Assert.Less(Time.realtimeSinceStartupAsDouble, deadline);
            Assert.AreEqual(freePos,screen.transform.position);
        } while (screen.IsTransitionActive);
        Assert.That(screen.CurrentAspect, Is.EqualTo(16f/9f).Within(.01f));
        Assert.AreEqual(marsHits + 1, backend.PreloadHits);
        Capture("landscape");
        var requestBeforeImmersive = backend.LastAttemptRequestId;
        Click("More");
        yield return null;
        CheckRay("Immersive");
        Click("Immersive");
        yield return new WaitForSecondsRealtime(.25f);
        Click("More");
        yield return null;
        CheckRay("Immersive");
        Click("Immersive");
        yield return new WaitForSecondsRealtime(.25f);
        Assert.AreEqual(requestBeforeImmersive,backend.LastAttemptRequestId);
        Assert.AreEqual(freePos,screen.transform.position);
        Assert.AreEqual(SpatialSceneId.Mars,env.CurrentScene);
        hud.RequestManualHide("test", false);
        yield return new WaitForSecondsRealtime(.4f);
        Capture("mars", 79);
        // Simulate a delayed decoder without touching the real backend or network.
        screen.CaptureOutgoingGpuSnapshot(backend.OutputTexture,true,1);
        screen.BeginSwitchTransition(90001,backend.OutputTexture,true);
        var loading = screen.transform.Find("LoadingPlaceholderCard");
        var pill = screen.transform.Find("SubtleLoadingPill");
        Assert.IsFalse(pill.gameObject.activeSelf);
        deadline = Time.realtimeSinceStartupAsDouble + 3;
        while (!pill.gameObject.activeInHierarchy)
        {
            Assert.Less(Time.realtimeSinceStartupAsDouble,deadline);
            yield return null;
        }
        Assert.IsTrue(loading.gameObject.activeInHierarchy);
        Assert.AreEqual(PhotonFrostedGlassFeature.HudLayerIndex,loading.gameObject.layer);
        Assert.AreEqual(PhotonFrostedGlassFeature.HudLayerIndex,pill.transform.Find("LoaderPillBg").gameObject.layer);
        yield return null;
        Capture("slow-frame",52);
        screen.CancelTransitionToLive();
        Assert.IsFalse(pill.gameObject.activeSelf || loading.gameObject.activeSelf);
        CaptureView("mars-station", 61, 8);
        CaptureView("mars-ground", -65, 35);
        CaptureView("mars-rear", 124, 5);
        hud.NotifyExplicitActivity("test");
        yield return new WaitForSecondsRealtime(.25f);
        Assert.IsTrue(Find<SpatialWindowGrabBar>().gameObject.activeInHierarchy);
        Click("More");
        Click("Recenter");
        env.SetTemporaryPassthroughPeek(true);
        env.SetTemporaryPassthroughPeek(false);
        Assert.AreEqual(SpatialSceneId.Mars, env.CurrentScene);
        env.SelectUserScene(SpatialSceneId.DuskLake, false);
        yield return new WaitForSecondsRealtime(.55f);
        Assert.AreEqual(freePos,screen.transform.position);
        Assert.AreEqual(freeRot,screen.transform.rotation);
        Assert.AreEqual(freeScale,screen.UserScaleMultiplier);
        Assert.AreEqual(curved, screen.IsCurvedEnabled);
        Assert.IsTrue(Find<SpatialWindowGrabBar>().gameObject.activeInHierarchy);
        Click("MoreBack");
        QuickControls();
        env.SetTemporaryPassthroughPeek(true);
        Assert.AreEqual(SpatialSceneId.PassthroughMR, env.CurrentScene);
        env.SetTemporaryPassthroughPeek(false);
        Assert.AreEqual(SpatialSceneId.DuskLake, env.CurrentScene);
        Click("Next");
        Click("Prev");
        Click("Prev");
        deadline = Time.realtimeSinceStartupAsDouble + 10;
        do
        {
            yield return null;
            Assert.Less(Time.realtimeSinceStartupAsDouble,deadline);
        } while (screen.IsTransitionActive);
        Assert.That(screen.CurrentAspect, Is.EqualTo(9f / 16).Within(.01f));
        Assert.IsTrue(backend.IsPlaying);

        // Same portrait -> landscape pair. Cancel an already prepared candidate for the
        // control runs so both paths get the same dwell and filesystem cache warmup.
        var pairs = new System.Text.StringBuilder("round,preload_hit,first_callback_ms\n");
        for (int i = 0; i < 10; ++i)
        {
            hud.NotifyExplicitActivity("paired");
            deadline = Time.realtimeSinceStartupAsDouble + 6;
            while (!backend.NextPrepared)
            {
                Assert.Less(Time.realtimeSinceStartupAsDouble, deadline, "standby prepare timeout");
                yield return null;
            }
            var players = backend.GetComponentsInChildren<UnityEngine.Video.VideoPlayer>();
            Assert.AreEqual(2, players.Length);
            Assert.AreNotEqual(players[0].isPlaying, players[1].isPlaying);
            var spare = players[0].isPlaying ? players[1] : players[0];
            Assert.IsTrue(spare.GetComponent<AudioSource>().mute);
            Assert.IsNull(spare.targetTexture);
            bool warm = i % 2 == 1;
            if (!warm) backend.CancelLocalPreload();
            yield return new WaitForSecondsRealtime(.12f);
            int hits = backend.PreloadHits;
            long request = backend.LastAttemptRequestId;
            double start = Time.realtimeSinceStartupAsDouble;
            Click("Next");
            do {
                yield return null;
                Assert.Less(Time.realtimeSinceStartupAsDouble, deadline);
            } while (backend.LastAttemptRequestId <= request || !backend.HasRenderedFrameForCurrentVideo);
            double ms = (Time.realtimeSinceStartupAsDouble - start) * 1000;
            Assert.AreEqual(warm ? 1 : 0, backend.PreloadHits - hits);
            pairs.AppendLine(System.FormattableString.Invariant($"{i},{backend.PreloadHits - hits},{ms:F2}"));
            while (screen.IsTransitionActive) { Assert.Less(Time.realtimeSinceStartupAsDouble, deadline); yield return null; }
            Assert.That(screen.CurrentAspect, Is.EqualTo(16f/9f).Within(.01f));
            Assert.IsTrue(backend.IsPlaying);
            Click("Prev");
            while (screen.IsTransitionActive) { Assert.Less(Time.realtimeSinceStartupAsDouble, deadline); yield return null; }
        }
        File.WriteAllText(Path.Combine(Output, "paired.csv"), pairs.ToString());
    }

    [UnityTest]
    public IEnumerator VisualClarityAndMarsSeamVerification()
    {
        yield return SceneManager.LoadSceneAsync("MinimalPlayer");
        var controller = Find<MinimalPlayerController>();
        var env = Find<EnvironmentModeController>();
        var hud = Find<SpatialHudVisibilityController>();
        var backend = Find<UnityVideoPlayerBackend>();
        var diag = Find<SpatialVisualDiagnosticPanel>();
        Assert.IsNotNull(diag, "Missing SpatialVisualDiagnosticPanel");
        double deadline = Time.realtimeSinceStartupAsDouble + 14;
        while (!backend.HasRenderedFrameForCurrentVideo)
        {
            Assert.Less(Time.realtimeSinceStartupAsDouble, deadline);
            yield return null;
        }
        yield return new WaitForSecondsRealtime(0.25f);
        hud.NotifyExplicitActivity("r14-visual");
        Canvas.ForceUpdateCanvases();

        // 1. Capture straight-on close-up of LeftBar so rendered icon-in-circle centering can be measured at pixel accuracy.
        var cam = Camera.main;
        var rail = GameObject.Find("LeftBar");
        Assert.IsNotNull(rail, "Missing LeftBar");
        Transform rig = cam.transform.parent != null ? cam.transform.parent : cam.transform;
        Vector3 savedPos = rig.position;
        Quaternion savedRot = rig.rotation;
        try
        {
            Vector3 railPos = rail.transform.position;
            Vector3 railForward = rail.transform.forward;
            // Position XR rig so Camera.main stands directly in front of LeftBar looking perpendicularly at its center.
            Vector3 camOffset = cam.transform.position - rig.position;
            rig.rotation = Quaternion.LookRotation(railForward, rail.transform.up);
            rig.position = railPos - railForward * 0.78f - camOffset;
            Capture("r14-rail-closeup", 38f);
        }
        finally
        {
            rig.position = savedPos;
            rig.rotation = savedRot;
        }
        yield return null;

        // 2. Switch to WarmLounge (real Kawase frosted glass) and capture Home Discovery Panel in TMP SDF vs Legacy Bitmap.
        env.SelectUserScene(SpatialSceneId.WarmLounge, false);
        yield return new WaitForSecondsRealtime(0.45f);
        SpatialCrispText.UseSdf = true;
        SpatialCrispText.GlobalScaleMultiplier = 1.0f;
        Click("Home");
        yield return new WaitForSecondsRealtime(0.25f);
        Canvas.ForceUpdateCanvases();
        Capture("r14-home-sdf", 54f);
        SpatialCrispText.UseSdf = false;
        yield return null;
        yield return null;
        Canvas.ForceUpdateCanvases();
        Capture("r14-home-legacy", 54f);
        SpatialCrispText.UseSdf = true;
        yield return null;
        Click("QueueClose");
        yield return null;

        // 3. Open R14/R15 Visual Diagnostic Lab via More -> Advanced -> VisualDiag, verify rays & modes, then reset & close.
        Click("More");
        yield return null;
        CheckRay("Immersive");
        CheckRay("Advanced");
        Capture("r15-more-clean", 54f);
        Click("Advanced");
        yield return null;
        CheckRay("VisualDiag");
        Click("VisualDiag");
        yield return null;
        Assert.IsTrue(diag.gameObject.activeInHierarchy, "VisualDiagPanel did not open");
        foreach (string key in new[] { "Diag_Backdrop", "Diag_TextMode", "Diag_TextScale", "Diag_EyeScale", "Diag_CompLayer", "Diag_Reset", "Diag_Close" })
        {
            CheckRay(key);
        }
        Canvas.ForceUpdateCanvases();
        Capture("r14-diag-sdf", 54f);

        Click("Diag_TextMode"); // switch to Legacy Bitmap
        yield return null;
        yield return null;
        Assert.IsFalse(SpatialCrispText.UseSdf);
        Canvas.ForceUpdateCanvases();
        Capture("r14-diag-legacy", 54f);

        Click("Diag_TextMode"); // back to TMP SDF
        Click("Diag_Backdrop"); // Tint
        Click("Diag_Backdrop"); // Solid Dark
        yield return null;
        yield return null;
        Canvas.ForceUpdateCanvases();
        Capture("r14-diag-solid", 54f);

        Click("Diag_CompLayer"); // exercise OpenXR Quad CompositionLayer activation path cleanly
        yield return null;
        Assert.IsTrue(diag.CompositionLayerActive);

        Click("Diag_Reset");
        yield return null;
        Assert.IsTrue(SpatialCrispText.UseSdf);
        Assert.IsFalse(diag.CompositionLayerActive);
        Click("Diag_Close");
        yield return null;
        Assert.IsFalse(diag.gameObject.activeInHierarchy);

        // 4. Switch to Mars and capture all R14 brief verification angles (120, 124, 128, 175, 179, 180, 181, 185 level + down-look).
        env.SelectUserScene(SpatialSceneId.Mars, false);
        yield return new WaitForSecondsRealtime(0.45f);
        Assert.AreEqual(SpatialSceneId.Mars, env.CurrentScene);
        int[] levelYaws = { 120, 124, 128, 175, 179, 180, 181, 185 };
        foreach (int yaw in levelYaws)
        {
            CaptureView($"r14-mars-yaw{yaw}", yaw, 0f);
        }
        foreach (int yaw in new[] { 124, 179, 180, 181 })
        {
            CaptureView($"r14-mars-down-yaw{yaw}", yaw, 22f);
        }
    }

    private sealed class R15PagedCommentFixture : IPagedCommentCapability
    {
        public string Mode = "wrap";
        public bool FailFirst;
        public int PageCalls;

        public System.Threading.Tasks.Task<System.Collections.Generic.List<CommentEntry>> LoadCommentsAsync(
            string id, string cursor, int count, System.Threading.CancellationToken ct) =>
            System.Threading.Tasks.Task.FromResult(BuildEntries(cursor, count));

        public System.Threading.Tasks.Task<CommentPageResult> LoadCommentsPageAsync(
            string id, string cursor, int count, System.Threading.CancellationToken ct)
        {
            PageCalls++;
            if (FailFirst && PageCalls == 1)
            {
                return System.Threading.Tasks.Task.FromResult(new CommentPageResult { Ok = false, ErrorMessage = "模拟网络超时" });
            }
            if (Mode == "empty")
            {
                return System.Threading.Tasks.Task.FromResult(new CommentPageResult { Ok = true, Items = new System.Collections.Generic.List<CommentEntry>(), Total = 0, HasMore = false });
            }
            if (Mode == "paged")
            {
                bool first = string.IsNullOrEmpty(cursor) || cursor == "0";
                var items = BuildEntries(first ? "0" : "24", first ? 24 : 6);
                return System.Threading.Tasks.Task.FromResult(new CommentPageResult
                {
                    Ok = true, Items = items, Total = 30, HasMore = first, NextCursor = first ? "24" : ""
                });
            }
            return System.Threading.Tasks.Task.FromResult(new CommentPageResult
            {
                Ok = true, Items = BuildEntries("0", count), Total = count, HasMore = false
            });
        }

        private System.Collections.Generic.List<CommentEntry> BuildEntries(string cursor, int count)
        {
            int startIdx = cursor == "24" ? 25 : 1;
            var list = new System.Collections.Generic.List<CommentEntry>();
            for (int i = 0; i < count; i++)
            {
                int n = startIdx + i;
                string body = Mode == "short" ? "好喜欢这个画面" :
                    Mode == "lines" ? "第一行\n第二行\n第三行" :
                    Mode == "long" ? "这是一条非常长的测试评论，包含表情😀🎉🚀以及多段细节说明，用于验证默认折叠显示并在点击展开全文后动态重新计算高度且不会溢出底部提示栏或卡片边界。\n第四行以外的内容\n更多详情\n结束段落\n最后一行。" :
                    Mode == "markup" ? "<b>喜欢</b> <color=red>纯文本</color> 😀🎉" :
                    "周末和朋友一起去了这里，沿着小路一直走就能看到湖边的落日。";
                list.Add(new CommentEntry { CommentId = "c_" + n, Author = "观众" + n, LikeCount = n * 5, Text = body });
            }
            return list;
        }
    }

    // Inject the post-sampling pinch edges into the same dispatcher as the headset.
    private static void Pinch(SpatialRayInteractor pointer, Ray ray, bool down, bool held)
    {
        const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
        var type = typeof(SpatialRayInteractor).GetNestedType("HandSample", flags);
        object right = System.Activator.CreateInstance(type);
        type.GetField("Node").SetValue(right, UnityEngine.XR.XRNode.RightHand);
        type.GetField("Valid").SetValue(right, true);
        type.GetField("Bare").SetValue(right, true);
        type.GetField("Ray").SetValue(right, ray);
        type.GetField("WorldPos").SetValue(right, ray.origin);
        type.GetField("TrigDown").SetValue(right, down);
        type.GetField("TrigHeld").SetValue(right, held);
        type.GetField("TrigUp").SetValue(right, !held);
        typeof(SpatialRayInteractor).GetMethod("ProcessHands", flags).Invoke(pointer,
            new[] { System.Activator.CreateInstance(type), right });
    }

    [UnityTest]
    public IEnumerator BareHandCommentDragAndKeyboardDismissal()
    {
        yield return SceneManager.LoadSceneAsync("MinimalPlayer");
        var backend = Find<UnityVideoPlayerBackend>();
        double deadline = Time.realtimeSinceStartupAsDouble + 14;
        while (!backend.HasRenderedFrameForCurrentVideo || Find<SpatialScreenController>().IsTransitionActive)
        {
            Assert.Less(Time.realtimeSinceStartupAsDouble, deadline);
            yield return null;
        }
        var pointer = Find<SpatialRayInteractor>();
        var panel = Find<PlayerQueuePanel>();
        var drawer = Find<SpatialCommentDrawer>();
        Find<SpatialHudVisibilityController>().NotifyExplicitActivity("test");
        Click("Search");
        Click("Query");
        Assert.IsTrue(panel.Editing);
        Vector3 eye = Camera.main.transform.position;
        var outside = new Ray(eye, Vector3.up);
        Pinch(pointer, outside, true, true);
        Pinch(pointer, outside, false, false);
        Assert.IsFalse(panel.Editing);
        Assert.IsTrue(panel.gameObject.activeInHierarchy);
        Pinch(pointer, outside, true, true);
        Pinch(pointer, outside, false, false);
        Assert.IsFalse(panel.gameObject.activeInHierarchy);
        yield return null;
        Click("Comments");
        drawer.LoadForMedia("drag", new R15PagedCommentFixture { Mode = "long" });
        yield return new WaitForSecondsRealtime(.2f);
        Canvas.ForceUpdateCanvases();
        Physics.SyncTransforms();
        var expand = GameObject.Find("Btn_ExpandRow_0").transform;
        var view = drawer.DrawerRootTransform.Find("CommentBodyCanvas");
        Assert.IsTrue(drawer.IsViewportCollider(view.GetComponent<Collider>()));
        float collapsed = drawer.TotalContentPx;
        var hit = new Ray(eye, expand.position - eye);
        var small = new Ray(eye, expand.position + view.up * .005f - eye);
        var drag = new Ray(eye, expand.position + view.up * .06f - eye);
        Pinch(pointer, hit, true, true);
        Assert.IsTrue(pointer.IsUsingBareHandPointer);
        Assert.IsTrue(pointer.GetComponent<LineRenderer>().enabled);
        Assert.IsNotNull(GameObject.Find("PhotonRayReticle"));
        Assert.AreEqual(collapsed, drawer.TotalContentPx, 1f);
        Pinch(pointer, small, false, true);
        Assert.Zero(drawer.ScrollOffsetPx);
        Pinch(pointer, drag, false, true);
        Pinch(pointer, drag, false, false);
        Assert.Greater(drawer.ScrollOffsetPx, 10f);
        Assert.AreEqual(collapsed, drawer.TotalContentPx, 1f);
        drawer.ScrollPixels(-drawer.MaxScrollPx);
        Physics.SyncTransforms();
        Pinch(pointer, hit, true, true);
        Pinch(pointer, hit, false, false);
        Assert.Greater(drawer.TotalContentPx, collapsed);
        drawer.Close();
    }

    [UnityTest]
    public IEnumerator R15_UxFixesAndIdentityIsolation()
    {
        yield return SceneManager.LoadSceneAsync("MinimalPlayer");
        var ctrl = Find<MinimalPlayerController>();
        var screen = Find<SpatialScreenController>();
        var hud = Find<SpatialHudVisibilityController>();
        var env = Find<EnvironmentModeController>();
        var backend = Find<UnityVideoPlayerBackend>();
        var drawer = Find<SpatialCommentDrawer>();
        var dm = Find<SpatialDanmakuLayer>();
        var panel = Find<PlayerQueuePanel>();

        double deadline = Time.realtimeSinceStartupAsDouble + 14;
        while (!backend.HasRenderedFrameForCurrentVideo)
        {
            Assert.Less(Time.realtimeSinceStartupAsDouble, deadline);
            yield return null;
        }
        env.SelectUserScene(SpatialSceneId.Mars, false);
        screen.SetUserScale(1.22f, false);
        screen.RecenterInFrontOf(Camera.main.transform, 2.60f);
        hud.NotifyExplicitActivity("r15-ux");
        yield return new WaitForSecondsRealtime(0.45f);

        // === 1. P1 Brightness Popover: Sun stationary, live preview during drag, exact cancel rollback, reset ===
        var sun = GameObject.Find("Btn_Brightness");
        Vector3 sunWorldBefore = sun.transform.position;
        Click("Brightness");
        yield return null;
        Assert.Less(Vector3.Distance(sunWorldBefore, sun.transform.position), 0.0005f, "Sun button moved when opening brightness popover");
        Physics.SyncTransforms();
        var eye = Camera.main.transform.position;
        Assert.IsTrue(Physics.Raycast(eye, sunWorldBefore - eye, out var sunHit, 9f));
        Assert.AreSame(sun, sunHit.collider.gameObject, "Clicking original Sun position should hit Btn_Brightness, not track");

        var lightTrack = GameObject.Find("BrightnessTrack").GetComponent<SpatialSeekBar>();
        var vidMat = screen.transform.Find("VideoScreenQuad").GetComponent<MeshRenderer>().sharedMaterial;
        var lightLabel = GameObject.Find("BrightnessValue/Text").GetComponent<UnityEngine.UI.Text>();
        Assert.AreEqual(1.0f, vidMat.GetFloat("_Brightness"), 0.005f);
        Assert.AreEqual("视频亮度 100%", lightLabel.text);
        Capture("r15-brightness-open", 54f);

        // Toggle off at exact original Sun position -> must NOT change brightness!
        Click("Brightness");
        yield return null;
        Assert.AreEqual(1.0f, vidMat.GetFloat("_Brightness"), 0.005f);

        // Reopen and verify live preview while dragging (before release!)
        Click("Brightness");
        yield return null;
        lightTrack.BeginScrubDrag(lightTrack.transform.TransformPoint(new Vector3(-0.4f, 0f, 0f)));
        Assert.AreEqual(0.15f + 0.10f * 1.35f, vidMat.GetFloat("_Brightness"), 0.015f, "Live brightness preview did not update on BeginScrubDrag");
        lightTrack.UpdateScrubFromWorldPoint(lightTrack.transform.TransformPoint(new Vector3(0.4f, 0.8f, 0f)));
        float expected90 = 0.15f + 0.90f * 1.35f;
        Assert.AreEqual(expected90, vidMat.GetFloat("_Brightness"), 0.015f, "Live brightness preview did not update during drag");
        Assert.AreEqual($"视频亮度 {Mathf.RoundToInt(expected90 * 100f)}%", lightLabel.text);
        Capture("r15-brightness-held90", 54f);
        lightTrack.CommitScrubDrag();
        yield return null;
        Assert.AreEqual(expected90, vidMat.GetFloat("_Brightness"), 0.015f);

        // Second drag to 20% then Cancel -> BOTH knob AND material brightness AND label MUST roll back to expected90!
        lightTrack.BeginScrubDrag(lightTrack.transform.TransformPoint(new Vector3(-0.3f, 0f, 0f)));
        Assert.AreEqual(0.15f + 0.20f * 1.35f, vidMat.GetFloat("_Brightness"), 0.015f);
        lightTrack.CancelScrubDrag();
        yield return null;
        Assert.AreEqual(expected90, vidMat.GetFloat("_Brightness"), 0.015f, "Canceled brightness drag did not roll back material gain");
        Assert.AreEqual($"视频亮度 {Mathf.RoundToInt(expected90 * 100f)}%", lightLabel.text);
        Assert.AreEqual(0.90f, lightTrack.transform.Find("Knob").localPosition.x + 0.5f, 0.015f, "Canceled brightness knob did not roll back");

        // One-click Reset to 100%
        Click("BrightnessReset");
        yield return null;
        Assert.AreEqual(1.0f, vidMat.GetFloat("_Brightness"), 0.005f);
        Assert.AreEqual("视频亮度 100%", lightLabel.text);
        Click("Brightness");
        yield return null;

        // === 2. P1 Comment Drawer: Clipped viewport, dynamic heights, end-scroll, expand/collapse, error/retry, pagination ===
        Click("Comments");
        yield return null;
        var root = drawer.DrawerRootTransform;
        var mask = root.Find("CommentBodyCanvas").GetComponent<UnityEngine.UI.RectMask2D>();
        Assert.IsNotNull(mask, "CommentBodyCanvas must have RectMask2D");
        var fixture = new R15PagedCommentFixture { Mode = "wrap" };

        foreach (string mode in new[] { "short", "wrap", "lines", "long", "markup", "empty" })
        {
            fixture.Mode = mode;
            drawer.LoadForMedia("r15_sim", fixture);
            yield return new WaitForSecondsRealtime(0.12f);
            Canvas.ForceUpdateCanvases();
            if (mode == "wrap") Capture("r15-comments-wrap", 56f);
            if (mode == "lines") Capture("r15-comments-lines", 56f);
            if (mode == "long")
            {
                float beforeExpand = drawer.TotalContentPx;
                drawer.ToggleExpandComment(0);
                yield return null;
                Assert.Greater(drawer.TotalContentPx, beforeExpand, "Expanding long comment should increase total height");
                drawer.ToggleExpandComment(0);
                yield return null;
                Assert.AreEqual(beforeExpand, drawer.TotalContentPx, 1f, "Collapsing long comment should restore height");
            }
            if (mode == "wrap" || mode == "lines")
            {
                drawer.Scroll(100);
                double scrollDeadline = Time.realtimeSinceStartupAsDouble + 2;
                while (drawer.MaxScrollPx - drawer.ScrollOffsetPx > 1f && Time.realtimeSinceStartupAsDouble < scrollDeadline)
                    yield return null;
                Canvas.ForceUpdateCanvases();
                Assert.AreEqual(drawer.MaxScrollPx, drawer.ScrollOffsetPx, 1f);
                bool foundLast = false;
                foreach (var t in root.Find("CommentBodyCanvas/CommentContent").GetComponentsInChildren<UnityEngine.UI.Text>(false))
                {
                    if (t.text.Contains("观众24")) { foundLast = true; break; }
                }
                Assert.IsTrue(foundLast, $"Last comment 观众24 not visible at bottom in mode={mode}");
                if (mode == "wrap") Capture("r15-comments-end", 56f);
            }
        }

        // Verify Error -> Retry -> Paged Load More
        fixture.Mode = "paged";
        fixture.FailFirst = true;
        fixture.PageCalls = 0;
        drawer.LoadForMedia("r15_paged", fixture);
        yield return new WaitForSecondsRealtime(0.1f);
        var actBtn = GameObject.Find("Btn_CommentAction");
        Assert.IsNotNull(actBtn, "Retry button should show on comment load failure");
        Click("CommentAction"); // retries and loads page 1 (24 of 30)
        yield return new WaitForSecondsRealtime(0.12f);
        Assert.AreEqual(24, drawer.LoadedCount);
        Assert.AreEqual(30, drawer.TotalCount);
        Assert.IsTrue(drawer.HasMoreComments);
        Click("CommentAction"); // loads page 2 (+6 -> 30 of 30)
        yield return new WaitForSecondsRealtime(0.12f);
        Assert.AreEqual(30, drawer.LoadedCount);
        Assert.IsFalse(drawer.HasMoreComments);
        drawer.Close();
        yield return null;

        // Immersive and playback speed live in More > Advanced.
        bool dmBefore = dm.DanmakuEnabled;
        float scaleBefore = screen.UserScaleMultiplier;
        Click("More");
        Click("Advanced");
        yield return null;
        CheckRay("PlaybackSpeed");
        var player = backend.GetComponent<UnityEngine.Video.VideoPlayer>();
        foreach (float rate in new[] { 1.25f, 1.5f, 2f, .75f, 1f })
        {
            Click("PlaybackSpeed");
            Assert.AreEqual(rate, player.playbackSpeed, .001f);
        }
        CheckRay("Immersive");
        Click("Immersive");
        yield return new WaitForSecondsRealtime(0.35f);
        Assert.IsFalse(dm.DanmakuEnabled);
        Assert.Greater(screen.UserScaleMultiplier, scaleBefore);
        Click("More");
        Click("Advanced");
        yield return null;
        Assert.AreEqual("退出沉浸", GameObject.Find("Btn_Immersive").GetComponentInChildren<UnityEngine.UI.Text>().text);
        Click("Immersive");
        yield return new WaitForSecondsRealtime(0.35f);
        Assert.AreEqual(dmBefore, dm.DanmakuEnabled);
        Assert.AreEqual(scaleBefore, screen.UserScaleMultiplier, 0.01f);

        // === 4. P1 Identity Isolation (A -> Expired -> Guest -> B -> A) + P2 Search Pre-Submit & Continuity ===
        var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
        var ctrlType = typeof(MinimalPlayerController);
        var douyinField = ctrlType.GetField("_douyinSource", flags);
        var session = (PlaybackSession)ctrlType.GetField("_session", flags).GetValue(ctrl);
        var src = new DouyinMediaSource();
        var mockItems = new System.Collections.Generic.List<MediaItem>();
        var baseClips = session.CopyQueueSnapshot();
        for (int i = 0; i < 12; i++)
        {
            var b = baseClips[i % baseClips.Count];
            mockItems.Add(new MediaItem { Id = "r15_s_" + i, Title = "模拟全站结果 " + (i + 1), Author = b.Author, Uri = b.Uri, Width = b.Width, Height = b.Height });
        }
        try
        {
            PlayerPrefs.DeleteKey("photonvr.discovery.u_sim_a");
            PlayerPrefs.DeleteKey("photonvr.discovery.u_sim_b");
            PlayerPrefs.DeleteKey("photonvr.resume.u_sim_a");
            PlayerPrefs.DeleteKey("photonvr.resume.u_sim_b");

            src.PreviewIdentityKey = "sim_a";
            src.PreviewRequest = (key, arg, cursor, ct) =>
            {
                var res = new BrowseResult();
                if (key == "search") res.Videos.Items = new System.Collections.Generic.List<MediaItem>(mockItems);
                return System.Threading.Tasks.Task.FromResult(res);
            };
            douyinField.SetValue(ctrl, src);
            ctrlType.GetMethod("LoadPersistedResumeStore", flags).Invoke(ctrl, null);

            Click("Search");
            yield return null;
            // Pre-submit global search empty message (must NOT say "没有匹配的视频"!)
            panel.Filter("模拟搜索甲");
            yield return null;
            Assert.IsTrue(GameObject.Find("Empty/Text").GetComponent<UnityEngine.UI.Text>().text.Contains("点击「搜索」查找抖音全站"));
            Assert.IsNull(GameObject.Find("Btn_QueuePrev"), "Pagination must hide on empty pre-submit");
            Capture("r15-search-presubmit", 52f);

            // Submit, go to page 2, close Search, reopen Search -> must preserve term, results, and page 2!
            Click("SearchSubmit");
            yield return new WaitForSecondsRealtime(0.15f);
            Click("QueueNext");
            yield return null;
            Assert.IsTrue(GameObject.Find("Page/Text").GetComponent<UnityEngine.UI.Text>().text.Contains("2 / 2"));
            Click("QueueClose");
            yield return null;
            Click("Search");
            yield return null;
            Assert.IsTrue(GameObject.Find("Page/Text").GetComponent<UnityEngine.UI.Text>().text.Contains("2 / 2"), "Reopening Search should preserve page 2");
            Click("QueueClose");
            yield return null;

            // Expire session -> Guest must see 0 terms from Identity A!
            src.PreviewRequest = null;
            src.PreviewIdentityKey = "";
            var expiredRes = src.DecodeBrowse("{\"ok\":false,\"authExpired\":true}");
            Assert.IsTrue(expiredRes.AuthExpired);
            yield return null;
            Click("Search");
            yield return null;
            Assert.IsFalse(src.GetCachedLoggedIn());
            Assert.AreEqual("photonvr.discovery.guest", ctrlType.GetField("_catalogKey", flags).GetValue(ctrl));
            Assert.AreNotEqual("模拟搜索甲", GameObject.Find("Btn_Keyword0")?.GetComponentInChildren<UnityEngine.UI.Text>(true)?.text);
            Click("QueueClose");
            yield return null;

            // Log in as Identity B -> must see 0 terms from A!
            src.PreviewIdentityKey = "sim_b";
            src.PreviewRequest = (key, arg, cursor, ct) => System.Threading.Tasks.Task.FromResult(new BrowseResult());
            src.InvalidateLoginCache();
            ctrlType.GetMethod("LoadPersistedResumeStore", flags).Invoke(ctrl, null);
            Click("Search");
            yield return null;
            Assert.AreEqual("photonvr.discovery.u_sim_b", ctrlType.GetField("_catalogKey", flags).GetValue(ctrl));
            Assert.AreNotEqual("模拟搜索甲", GameObject.Find("Btn_Keyword0")?.GetComponentInChildren<UnityEngine.UI.Text>(true)?.text);
            panel.Filter("模拟搜索乙");
            Click("SearchSubmit");
            yield return null;
            Click("QueueClose");
            yield return null;

            // Log back in as Identity A -> must see ONLY A's history ("模拟搜索甲"), NOT B's!
            src.PreviewIdentityKey = "sim_a";
            src.InvalidateLoginCache();
            ctrlType.GetMethod("LoadPersistedResumeStore", flags).Invoke(ctrl, null);
            Click("Search");
            yield return null;
            Assert.AreEqual("photonvr.discovery.u_sim_a", ctrlType.GetField("_catalogKey", flags).GetValue(ctrl));
            Assert.AreEqual("模拟搜索甲", GameObject.Find("Btn_Keyword0")?.GetComponentInChildren<UnityEngine.UI.Text>(true)?.text);
            Click("QueueClose");
        }
        finally
        {
            douyinField.SetValue(ctrl, null);
            ctrlType.GetMethod("LoadPersistedResumeStore", flags).Invoke(ctrl, null);
            PlayerPrefs.DeleteKey("photonvr.discovery.u_sim_a");
            PlayerPrefs.DeleteKey("photonvr.discovery.u_sim_b");
            PlayerPrefs.DeleteKey("photonvr.resume.u_sim_a");
            PlayerPrefs.DeleteKey("photonvr.resume.u_sim_b");
        }
    }
}
#endif
