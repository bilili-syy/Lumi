#if UNITY_EDITOR
using System.Collections;
using System.IO;
using NUnit.Framework;
using PhotonVR.Core;
using PhotonVR.Playback;
using PhotonVR.Rendering;
using PhotonVR.UI;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

/// <summary>R16: captures the Photon-aligned feather, menus and picker for side-by-side review.</summary>
public class R16VisualTests
{
    static string Output => Path.GetFullPath(Path.Combine(Application.dataPath, "../../artifacts/round16", System.Environment.GetEnvironmentVariable("PHOTON_RUN") ?? "editor"));
    static T Find<T>() where T : Object => Object.FindFirstObjectByType<T>(FindObjectsInactive.Include);

    static void Click(string name)
    {
        var obj = GameObject.Find("Btn_" + name);
        Assert.IsNotNull(obj, name);
        obj.GetComponent<SpatialGlassButton>().TriggerClick();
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

    [UnityTest]
    public IEnumerator R16_PhotonFeatherMenusAndPicker()
    {
        yield return SceneManager.LoadSceneAsync("MinimalPlayer");
        var backend = Find<UnityVideoPlayerBackend>();
        var screen = Find<SpatialScreenController>();
        var hud = Find<SpatialHudVisibilityController>();
        var env = Find<EnvironmentModeController>();
        double deadline = Time.realtimeSinceStartupAsDouble + 15;
        while (!backend.IsPlaying || screen.IsTransitionActive)
        {
            Assert.Less(Time.realtimeSinceStartupAsDouble, deadline, "Video did not start");
            yield return null;
        }

        // Same cabin view as R15 so the feather can be compared against artifacts/round15/checked/cabin.png.
        env.SelectUserScene(SpatialSceneId.WarmLounge, false);
        yield return new WaitForSecondsRealtime(1.7f);
        hud.NotifyExplicitActivity("r16");
        yield return new WaitForSecondsRealtime(.6f);
        Assert.Less(PhotonFeatherState.Immersive, .05f, "HUD visible should keep the normal feather");
        Capture("r16-cabin-hud");

        deadline = Time.realtimeSinceStartupAsDouble + 15;
        while (!hud.IsHidden)
        {
            Assert.Less(Time.realtimeSinceStartupAsDouble, deadline, "HUD never auto-hid");
            yield return null;
        }
        yield return new WaitForSecondsRealtime(.7f);
        Assert.Greater(PhotonFeatherState.Immersive, .95f, "Hidden HUD should ease into the immersive feather");
        Capture("r16-cabin-immersive");

        env.SelectUserScene(SpatialSceneId.Mars, false);
        yield return new WaitForSecondsRealtime(1.7f);
        deadline = Time.realtimeSinceStartupAsDouble + 15;
        while (!hud.IsHidden)
        {
            Assert.Less(Time.realtimeSinceStartupAsDouble, deadline, "HUD never auto-hid (Mars)");
            yield return null;
        }
        yield return new WaitForSecondsRealtime(.7f);
        Capture("r16-mars-immersive");

        // R17: home theater docks the screen into the TV; the lake releases it again.
        env.SelectUserScene(SpatialSceneId.HomeTheater, false);
        yield return new WaitForSecondsRealtime(1.8f);
        Assert.IsTrue(screen.IsDocked, "Home theater should dock the screen");
        Capture("r17-home-theater", 75f);
        env.SelectUserScene(SpatialSceneId.DuskLake, false);
        yield return new WaitForSecondsRealtime(1.8f);
        Assert.IsFalse(screen.IsDocked, "Lake should release the dock");
        Capture("r17-lake");

        hud.NotifyExplicitActivity("r16");
        yield return new WaitForSecondsRealtime(.5f);
        Assert.IsTrue(GameObject.Find("Btn_Danmaku") != null, "R18: rail danmaku button is back");
        Click("More");
        yield return new WaitForSecondsRealtime(.4f);
        Capture("r16-more");
        Click("Advanced");
        yield return new WaitForSecondsRealtime(.4f);
        Capture("r16-advanced");
        Click("AdvancedBack");
        yield return new WaitForSecondsRealtime(.2f);
        Click("Scene");
        yield return new WaitForSecondsRealtime(.8f);
        Capture("r16-picker", 60f);
        Click("ScenePickerClose");
        yield return new WaitForSecondsRealtime(.3f);
        hud.NotifyExplicitActivity("r16");
        Click("Home");
        yield return new WaitForSecondsRealtime(.6f);
        Capture("r16-home");
        Click("BrowseAction");
        yield return new WaitForSecondsRealtime(.6f);
        Capture("r16-channels");

        // R17: loading placeholder (soft card + spinner)
        screen.BeginSwitchTransition(987654, null, false);
        yield return new WaitForSecondsRealtime(1.2f);
        Capture("r17-loading");
        screen.CancelTransitionToLive();
    }
}
#endif
