#if UNITY_EDITOR
using System.Collections;
using System.IO;
using NUnit.Framework;
using PhotonVR.Playback;
using PhotonVR.Rendering;
using PhotonVR.UI;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

/// <summary>R18: captures home / comments / search / profile panels for the style pass.</summary>
public class R18CaptureTests
{
    static string Output => Path.GetFullPath(Path.Combine(Application.dataPath, "../../artifacts/round18", System.Environment.GetEnvironmentVariable("PHOTON_RUN") ?? "editor"));
    static T Find<T>() where T : Object => Object.FindFirstObjectByType<T>(FindObjectsInactive.Include);

    static bool TryClick(string name)
    {
        var obj = GameObject.Find("Btn_" + name);
        if (obj == null) { Debug.LogWarning("[R18] missing Btn_" + name); return false; }
        obj.GetComponent<SpatialGlassButton>().TriggerClick();
        return true;
    }

    static void Capture(string name, float fov = 67f)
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

    [UnityTest]
    public IEnumerator R18_PanelsForStylePass()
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
        hud.NotifyExplicitActivity("r18");
        yield return new WaitForSecondsRealtime(.5f);
        Capture("r18-player", 75f);
        string[][] flows = {
            new[] { "Home" }, new[] { "Comments" }, new[] { "Search" }, new[] { "Profile" }, new[] { "Danmaku" } };
        foreach (var f in flows)
        {
            hud.NotifyExplicitActivity("r18");
            yield return new WaitForSecondsRealtime(.3f);
            if (TryClick(f[0]))
            {
                yield return new WaitForSecondsRealtime(1.0f);
                Capture("r18-" + f[0].ToLowerInvariant(), 75f);
                // close whatever opened
                var cd = Find<SpatialCommentDrawer>(); if (cd != null && cd.IsOpen) cd.Close();
                TryClick("DanmakuClose");
                var q = Find<PlayerQueuePanel>();
                if (q != null && q.gameObject.activeInHierarchy) q.Back();
                yield return new WaitForSecondsRealtime(.6f);
            }
        }
        foreach (var b in Object.FindObjectsByType<SpatialGlassButton>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            if (b.name.StartsWith("Btn_")) Debug.Log("[R18BTN] " + b.name + " active=" + b.gameObject.activeInHierarchy + " path=" + b.transform.parent.name);
    }
}
#endif
