#if UNITY_EDITOR
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using PhotonVR.Core;
using PhotonVR.Playback;
using PhotonVR.Rendering;
using PhotonVR.UI;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

/// <summary>R19: style pass captures with real-looking comments, plus the browser inside the home theater.</summary>
public class R19CaptureTests
{
    static string Output => Path.GetFullPath(Path.Combine(Application.dataPath, "../../artifacts/round19", System.Environment.GetEnvironmentVariable("PHOTON_RUN") ?? "editor"));
    static T Find<T>() where T : Object => Object.FindFirstObjectByType<T>(FindObjectsInactive.Include);

    sealed class FakeComments : ICommentCapability
    {
        public Task<List<CommentEntry>> LoadCommentsAsync(string mediaId, string cursor, int count, CancellationToken ct)
        {
            var list = new List<CommentEntry>
            {
                new CommentEntry { CommentId="1", Author="小鹿乱撞", Text="这个画面也太治愈了吧，循环看了十遍", LikeCount=23000 },
                new CommentEntry { CommentId="2", Author="周末去爬山", Text="求BGM！", LikeCount=1800 },
                new CommentEntry { CommentId="3", Author="今天也要早睡", Text="第一次在VR里刷抖音，评论放在旁边真的方便，不挡视频，左右看一眼就能看到大家在说什么，体验比手机好太多了", LikeCount=956 },
                new CommentEntry { CommentId="4", Author="阿杰", Text="哈哈哈哈最后那个转身", LikeCount=120 },
                new CommentEntry { CommentId="5", Author="momo", Text="已三连", LikeCount=8 },
            };
            return Task.FromResult(list);
        }
    }

    static bool TryClick(string name)
    {
        var obj = GameObject.Find("Btn_" + name);
        if (obj == null) { Debug.LogWarning("[R19] missing Btn_" + name); return false; }
        obj.GetComponent<SpatialGlassButton>().TriggerClick();
        return true;
    }

    static void Capture(string name, float fov = 75f)
    {
        var cam = Camera.main;
        var rt = RenderTexture.GetTemporary(1920, 1440, 24);
        var tex = new Texture2D(rt.width, rt.height, TextureFormat.RGB24, false);
        var old = RenderTexture.active; var target = cam.targetTexture; var angle = cam.fieldOfView;
        try
        {
            cam.targetTexture = rt; cam.fieldOfView = fov; cam.Render();
            RenderTexture.active = rt;
            tex.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0);
            Directory.CreateDirectory(Output);
            File.WriteAllBytes(Path.Combine(Output, name + ".png"), tex.EncodeToPNG());
        }
        finally
        {
            cam.targetTexture = target; cam.fieldOfView = angle; RenderTexture.active = old;
            RenderTexture.ReleaseTemporary(rt); Object.Destroy(tex);
        }
    }

    static void CloseAll()
    {
        var cd = Find<SpatialCommentDrawer>(); if (cd != null && cd.IsOpen) cd.Close();
        var q = Find<PlayerQueuePanel>(); if (q != null && q.gameObject.activeInHierarchy) q.Back();
    }

    [UnityTest]
    public IEnumerator R19_StylePass()
    {
        yield return SceneManager.LoadSceneAsync("MinimalPlayer");
        var backend = Find<UnityVideoPlayerBackend>();
        var screen = Find<SpatialScreenController>();
        var hud = Find<SpatialHudVisibilityController>();
        double deadline = Time.realtimeSinceStartupAsDouble + 15;
        while (!backend.IsPlaying || screen.IsTransitionActive)
        {
            Assert.Less(Time.realtimeSinceStartupAsDouble, deadline, "Video did not start");
            yield return null;
        }
        hud.NotifyExplicitActivity("r19");
        yield return new WaitForSecondsRealtime(.5f);
        Capture("r19-player");

        var drawer = Find<SpatialCommentDrawer>();
        drawer.OpenForMedia("sample", new FakeComments(), null);
        yield return new WaitForSecondsRealtime(1.0f);
        Capture("r19-comments");
        Assert.IsNotNull(GameObject.Find("CommentGrabHandle"), "R19: comment card has a grab pill");
        drawer.Close();
        yield return new WaitForSecondsRealtime(.4f);

        foreach (var b in new[] { "Home", "Search", "Profile" })
        {
            hud.NotifyExplicitActivity("r19");
            yield return new WaitForSecondsRealtime(.3f);
            if (TryClick(b)) { yield return new WaitForSecondsRealtime(1.0f); Capture("r19-" + b.ToLowerInvariant()); }
            CloseAll();
            yield return new WaitForSecondsRealtime(.6f);
        }

        var env = Find<EnvironmentModeController>();
        env.SelectUserScene(SpatialSceneId.HomeTheater, false);
        yield return new WaitForSecondsRealtime(2.5f);
        hud.NotifyExplicitActivity("r19");
        yield return new WaitForSecondsRealtime(.5f);
        Capture("r19-theater-hud");
        if (TryClick("Search")) { yield return new WaitForSecondsRealtime(1.2f); Capture("r19-theater-search"); }
        CloseAll();
    }
}
#endif
