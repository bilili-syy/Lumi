#if UNITY_EDITOR
using System;
using System.Collections;
using NUnit.Framework;
using PhotonVR.Core;
using PhotonVR.Playback;
using PhotonVR.Rendering;
using PhotonVR.UI;
using PhotonVR.XR;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using UnityEngine.UI;

/// <summary>
/// PlayMode integration tests for Quest 3 display settings UI/persistence, refresh rate & video composition
/// layer wiring, swipe-preview fallback/cancel, portrait/landscape switching, curved fallback, and destroy cleanup.
/// </summary>
public class DisplayCompositionPlayModeTests
{
    private int _savedRefreshPref;
    private bool _hadRefreshPref;
    private int _savedVideoModePref;
    private bool _hadVideoModePref;
    private int _savedCurvedPref;
    private bool _hadCurvedPref;
    private int _savedCylinderPref;
    private bool _hadCylinderPref;
    private int _savedLiveDirectPref;
    private bool _hadLiveDirectPref;

    [SetUp]
    public void SavePrefs()
    {
        _hadRefreshPref = PlayerPrefs.HasKey(DisplaySettingsStore.PrefKeyRefreshRate);
        _savedRefreshPref = PlayerPrefs.GetInt(DisplaySettingsStore.PrefKeyRefreshRate, (int)DisplaySettingsStore.DefaultRefreshRate);

        _hadVideoModePref = PlayerPrefs.HasKey(DisplaySettingsStore.PrefKeyVideoDisplayMode);
        _savedVideoModePref = PlayerPrefs.GetInt(DisplaySettingsStore.PrefKeyVideoDisplayMode, (int)DisplaySettingsStore.DefaultVideoDisplayMode);

        _hadCurvedPref = PlayerPrefs.HasKey("photonvr.layout.normalCurved");
        _savedCurvedPref = PlayerPrefs.GetInt("photonvr.layout.normalCurved", 0);

        _hadCylinderPref = PlayerPrefs.HasKey(DisplaySettingsStore.PrefKeyCylinderExperimental);
        _savedCylinderPref = PlayerPrefs.GetInt(DisplaySettingsStore.PrefKeyCylinderExperimental, 0);

        _hadLiveDirectPref = PlayerPrefs.HasKey(DisplaySettingsStore.PrefKeyLiveDirectSurface);
        _savedLiveDirectPref = PlayerPrefs.GetInt(DisplaySettingsStore.PrefKeyLiveDirectSurface, 0);

        PlayerPrefs.DeleteKey(DisplaySettingsStore.PrefKeyRefreshRate);
        PlayerPrefs.DeleteKey(DisplaySettingsStore.PrefKeyVideoDisplayMode);
        PlayerPrefs.DeleteKey(DisplaySettingsStore.PrefKeyCylinderExperimental);
        PlayerPrefs.DeleteKey(DisplaySettingsStore.PrefKeyLiveDirectSurface);
        PlayerPrefs.SetInt("photonvr.layout.normalCurved", 0);
        PlayerPrefs.Save();
    }

    [TearDown]
    public void RestorePrefs()
    {
        if (_hadRefreshPref) PlayerPrefs.SetInt(DisplaySettingsStore.PrefKeyRefreshRate, _savedRefreshPref);
        else PlayerPrefs.DeleteKey(DisplaySettingsStore.PrefKeyRefreshRate);

        if (_hadVideoModePref) PlayerPrefs.SetInt(DisplaySettingsStore.PrefKeyVideoDisplayMode, _savedVideoModePref);
        else PlayerPrefs.DeleteKey(DisplaySettingsStore.PrefKeyVideoDisplayMode);

        if (_hadCurvedPref) PlayerPrefs.SetInt("photonvr.layout.normalCurved", _savedCurvedPref);
        else PlayerPrefs.DeleteKey("photonvr.layout.normalCurved");

        if (_hadCylinderPref) PlayerPrefs.SetInt(DisplaySettingsStore.PrefKeyCylinderExperimental, _savedCylinderPref);
        else PlayerPrefs.DeleteKey(DisplaySettingsStore.PrefKeyCylinderExperimental);

        if (_hadLiveDirectPref) PlayerPrefs.SetInt(DisplaySettingsStore.PrefKeyLiveDirectSurface, _savedLiveDirectPref);
        else PlayerPrefs.DeleteKey(DisplaySettingsStore.PrefKeyLiveDirectSurface);

        PlayerPrefs.Save();
    }

    private static T Find<T>() where T : UnityEngine.Object => UnityEngine.Object.FindFirstObjectByType<T>(FindObjectsInactive.Include);

    private static SpatialGlassButton FindButton(string key)
    {
        var obj = GameObject.Find("Btn_" + key);
        Assert.IsNotNull(obj, "Missing button Btn_" + key);
        var btn = obj.GetComponent<SpatialGlassButton>();
        Assert.IsNotNull(btn, "Missing SpatialGlassButton on Btn_" + key);
        return btn;
    }

    private static void Click(string key)
    {
        FindButton(key).TriggerClick();
    }

    private static void CheckRay(string key)
    {
        Physics.SyncTransforms();
        var target = GameObject.Find("Btn_" + key);
        Assert.IsNotNull(target, "Missing Btn_" + key);
        var eye = Camera.main.transform.position;
        Assert.IsTrue(Physics.Raycast(eye, target.transform.position - eye, out var hit, 9f), "Raycast missed Btn_" + key);
        Assert.AreSame(target, hit.collider.gameObject, "Blocked control Btn_" + key + " by " + (hit.collider != null ? hit.collider.name : "null"));
    }

    private static IEnumerator WaitForPlaybackReady(UnityVideoPlayerBackend backend, SpatialScreenController screen, float timeoutSec = 15f)
    {
        double deadline = Time.realtimeSinceStartupAsDouble + timeoutSec;
        while (!backend.HasRenderedFrameForCurrentVideo || !backend.IsPlaying || screen.IsTransitionActive)
        {
            Assert.Less(Time.realtimeSinceStartupAsDouble, deadline, "Timed out waiting for initial video playback");
            yield return null;
        }
    }

    [UnityTest]
    public IEnumerator DisplaySettingsUiPersistenceAndDiagnostics()
    {
        yield return SceneManager.LoadSceneAsync("MinimalPlayer");
        var player = Find<MinimalPlayerController>();
        var backend = Find<UnityVideoPlayerBackend>();
        var screen = Find<SpatialScreenController>();
        var hud = Find<SpatialHudVisibilityController>();
        var diag = Find<SpatialVisualDiagnosticPanel>();
        Assert.IsNotNull(player);
        Assert.IsNotNull(backend);
        Assert.IsNotNull(screen);
        Assert.IsNotNull(player.DisplayPanel, "DisplaySettingsPanel should be wired");

        yield return null; // Allow MinimalPlayerController.Start() to initialize XR & display services
        yield return WaitForPlaybackReady(backend, screen);

        Assert.IsNotNull(player.RefreshRateController, "RefreshRateController should be initialized");
        Assert.IsNotNull(player.VideoCompositionController, "VideoCompositionController should be initialized");

        // Verify safe defaults on fresh launch
        Assert.AreEqual(RefreshRatePreference.Auto, player.RefreshRateController.Preference);
        Assert.AreEqual(VideoDisplayMode.Compatible, player.VideoCompositionController.RequestedMode);
        Assert.IsFalse(player.VideoCompositionController.IsLayerActive);

        // Open More -> Advanced -> Display
        hud.NotifyExplicitActivity("display_ui_test");
        yield return null;
        Click("More");
        yield return null;
        CheckRay("Advanced");
        Click("Advanced");
        yield return null;
        CheckRay("DisplaySettings");
        Click("DisplaySettings");
        yield return null;

        Assert.IsTrue(player.DisplayPanel.gameObject.activeInHierarchy, "DisplaySettingsPanel did not open");

        // Verify unobstructed rays and hit-target collider sizes on Display panel controls
        string[] panelButtons =
        {
            "DisplayRateAuto", "DisplayRate72", "DisplayRate90", "DisplayRate120",
            "DisplayVideoCompatible", "DisplayVideoComposition",
            "DisplayCylinderExperimental", "DisplayLiveDirectSurface",
            "DisplayReset", "DisplayBack", "DisplayClose"
        };
        foreach (string key in panelButtons)
        {
            CheckRay(key);
            var col = GameObject.Find("Btn_" + key).GetComponent<BoxCollider>();
            Assert.IsNotNull(col, "Missing collider on Btn_" + key);
            Assert.GreaterOrEqual(col.size.y, 0.075f, "Hit target too small vertically on Btn_" + key);
        }

        // Verify Chinese font applied on Display panel labels
        foreach (var label in player.DisplayPanel.GetComponentsInChildren<Text>(true))
        {
            Assert.IsNotNull(label.font, "Missing font on label " + label.name);
        }

        // Runtime availability check in Editor: Auto & Compatible always interactable; unlisted manual Hz disabled
        Assert.IsTrue(FindButton("DisplayRateAuto").Interactable, "Auto rate must always be interactable");
        Assert.IsFalse(FindButton("DisplayRate90").Interactable, "Unlisted 90 Hz should be disabled in Editor");
        Assert.IsFalse(FindButton("DisplayRate120").Interactable, "Unlisted 120 Hz should be disabled in Editor");
        Assert.IsTrue(FindButton("DisplayVideoCompatible").Interactable, "Compatible mode must always be reachable");
        StringAssert.Contains("刷新率", player.DisplayPanel.RefreshSummaryText);
        StringAssert.Contains("视频显示", player.DisplayPanel.VideoSummaryText);

        // Select experimental composition layer and verify persistence across reload
        Click("DisplayVideoComposition");
        yield return null;
        Assert.AreEqual(VideoDisplayMode.CompositionLayerExperimental, player.VideoCompositionController.RequestedMode);
        Assert.AreEqual((int)VideoDisplayMode.CompositionLayerExperimental, PlayerPrefs.GetInt(DisplaySettingsStore.PrefKeyVideoDisplayMode, -1));
        Assert.AreEqual(VideoCompositionFallbackReasons.ModalOverlayConflict, player.VideoCompositionController.CurrentSnapshot.FallbackReason);
        StringAssert.Contains("合成层（实验）", player.DisplayPanel.VideoSummaryText);
        StringAssert.Contains("关闭菜单后生效", player.DisplayPanel.StatusNoticeText);

        // Diagnostics panel should preserve chart quad and display refresh + video layer telemetry
        player.ToggleVisualDiagnosticPanel();
        yield return null;
        Assert.IsNotNull(diag);
        string report = diag.BuildMetricsReport();
        StringAssert.Contains("diagQuad=", report);
        StringAssert.Contains("Hz:", report);
        StringAssert.Contains("VideoLayer ", report);

        // Reload scene and verify persisted preference restores cleanly
        yield return SceneManager.LoadSceneAsync("MinimalPlayer");
        player = Find<MinimalPlayerController>();
        backend = Find<UnityVideoPlayerBackend>();
        screen = Find<SpatialScreenController>();
        hud = Find<SpatialHudVisibilityController>();
        yield return WaitForPlaybackReady(backend, screen);
        Assert.AreEqual(VideoDisplayMode.CompositionLayerExperimental, player.VideoCompositionController.RequestedMode);

        // Reset to default via UI and verify persistence & recovery to Compatible + Auto
        hud.NotifyExplicitActivity("display_reset_test");
        yield return null;
        Click("More");
        yield return null;
        Click("Advanced");
        yield return null;
        Click("DisplaySettings");
        yield return null;
        Click("DisplayReset");
        yield return null;

        Assert.AreEqual(RefreshRatePreference.Auto, player.RefreshRateController.Preference);
        Assert.AreEqual(VideoDisplayMode.Compatible, player.VideoCompositionController.RequestedMode);
        Assert.AreEqual((int)RefreshRatePreference.Auto, PlayerPrefs.GetInt(DisplaySettingsStore.PrefKeyRefreshRate, -1));
        Assert.AreEqual((int)VideoDisplayMode.Compatible, PlayerPrefs.GetInt(DisplaySettingsStore.PrefKeyVideoDisplayMode, -1));

        // Verify Back to Advanced and Close
        Click("DisplayBack");
        yield return null;
        Assert.IsFalse(player.DisplayPanel.gameObject.activeInHierarchy);
        Assert.IsNotNull(GameObject.Find("Btn_DisplaySettings"), "Advanced menu should be open after DisplayBack");
    }

    [UnityTest]
    public IEnumerator SwipePreviewFallbackAndCancelRecovery()
    {
        yield return SceneManager.LoadSceneAsync("MinimalPlayer");
        var player = Find<MinimalPlayerController>();
        var backend = Find<UnityVideoPlayerBackend>();
        var screen = Find<SpatialScreenController>();
        var videoComp = player.VideoCompositionController;

        yield return WaitForPlaybackReady(backend, screen);

        player.SelectVideoDisplayMode(VideoDisplayMode.CompositionLayerExperimental);
        yield return null;

        bool sawPreviewEventStart = false;
        bool sawPreviewEventEnd = false;
        Action<bool> handler = active =>
        {
            if (active) sawPreviewEventStart = true;
            else sawPreviewEventEnd = true;
        };
        screen.SwipePreviewChanged += handler;
        try
        {
            // Finger dragging on video BEFORE release: IsTransitionActive is still false!
            Assert.IsFalse(screen.IsTransitionActive);
            screen.PreviewSwipe(0.18f, 0.40f);
            yield return null;

            Assert.IsTrue(sawPreviewEventStart, "SwipePreviewChanged(true) must fire immediately on PreviewSwipe");
            Assert.IsTrue(screen.IsSwipePreviewActive, "IsSwipePreviewActive must be true during swipe preview");
            Assert.IsFalse(screen.IsTransitionActive, "IsTransitionActive is still false before finger release");
            Assert.IsFalse(videoComp.CurrentSnapshot.IsLayerActive, "Composition layer must yield immediately on swipe preview");
            Assert.AreEqual(
                VideoCompositionFallbackReasons.SwipePreviewActive,
                videoComp.CurrentSnapshot.FallbackReason,
                "Swipe preview must record explicit swipe_preview_active fallback reason before finger release");

            // Cancel swipe preview without committing switch
            screen.EndSwipePreview();
            yield return null;

            Assert.IsTrue(sawPreviewEventEnd, "SwipePreviewChanged(false) must fire on EndSwipePreview");
            Assert.IsFalse(screen.IsSwipePreviewActive);
            Assert.AreNotEqual(
                VideoCompositionFallbackReasons.SwipePreviewActive,
                videoComp.CurrentSnapshot.FallbackReason,
                "Swipe preview fallback should clear after cancel");

            // Commit switch transition and verify layer remains yielded during transition
            long syntheticReq = backend.LastAttemptRequestId + 1000;
            screen.CaptureOutgoingGpuSnapshot(backend.OutputTexture, backend.HasRenderedFrameForCurrentVideo, +1);
            screen.BeginSwitchTransition(syntheticReq, backend.OutputTexture, backend.HasRenderedFrameForCurrentVideo);
            videoComp.NotifySwitchStarted(syntheticReq, isLive: false);
            yield return null;

            Assert.IsTrue(screen.IsTransitionActive);
            Assert.IsFalse(videoComp.CurrentSnapshot.IsLayerActive, "Composition layer must remain yielded during switch transition");
            Assert.AreEqual(
                VideoCompositionFallbackReasons.SwitchTransitionActive,
                videoComp.CurrentSnapshot.FallbackReason,
                "Active switch transition must record switch_transition_active fallback reason");

            // Complete transition
            screen.NotifyTransitionFirstFrameReady(syntheticReq);
            videoComp.NotifyFirstFrameReady(syntheticReq, backend.OutputTexture);
            double deadline = Time.realtimeSinceStartupAsDouble + 5.0;
            while (screen.IsTransitionActive)
            {
                Assert.Less(Time.realtimeSinceStartupAsDouble, deadline, "Transition did not settle");
                yield return null;
            }
            Assert.IsTrue(videoComp.CurrentSnapshot.FirstFrameArrived, "FirstFrameArrived should be recorded for matching request");
        }
        finally
        {
            screen.SwipePreviewChanged -= handler;
        }
    }

    [UnityTest]
    public IEnumerator PortraitLandscapeSwitchMaintainsGeometryAndCompositionSync()
    {
        yield return SceneManager.LoadSceneAsync("MinimalPlayer");
        var player = Find<MinimalPlayerController>();
        var backend = Find<UnityVideoPlayerBackend>();
        var screen = Find<SpatialScreenController>();
        var videoComp = player.VideoCompositionController;

        yield return WaitForPlaybackReady(backend, screen);
        player.SelectVideoDisplayMode(VideoDisplayMode.CompositionLayerExperimental);
        yield return null;

        // Bundled sample 01 is portrait (9:16), sample 02 is landscape (16:9)
        float firstAspect = screen.CurrentAspect;
        screen.GetCurrentSizeMeters(out float firstW, out float firstH);
        Assert.Greater(firstW, 0.1f);
        Assert.Greater(firstH, 0.1f);

        // Switch to next sample and wait for geometry + first frame + transition completion
        long prevReq = backend.LastAttemptRequestId;
        player.NextVideo();
        double deadline = Time.realtimeSinceStartupAsDouble + 15.0;
        while (backend.LastAttemptRequestId == prevReq || !backend.HasRenderedFrameForCurrentVideo || screen.IsTransitionActive)
        {
            Assert.Less(Time.realtimeSinceStartupAsDouble, deadline, "Timed out switching to second sample");
            yield return null;
        }
        // Give aspect lerp a brief window to settle
        yield return new WaitForSecondsRealtime(0.5f);

        float secondAspect = screen.CurrentAspect;
        screen.GetCurrentSizeMeters(out float secondW, out float secondH);
        Assert.Greater(Mathf.Abs(secondAspect - firstAspect), 0.25f,
            $"Expected aspect change between portrait/landscape samples ({firstAspect:F2} -> {secondAspect:F2})");
        Assert.IsNotNull(backend.OutputTexture, "OutputTexture should remain valid for frosted glass & rendering");
        Assert.Greater(secondW, 0.1f);
        Assert.Greater(secondH, 0.1f);
        Assert.IsNotNull(videoComp.CurrentSnapshot);
    }

    [UnityTest]
    public IEnumerator CurvedScreenTriggersFallbackAndRecoversOnFlat()
    {
        yield return SceneManager.LoadSceneAsync("MinimalPlayer");
        var player = Find<MinimalPlayerController>();
        var backend = Find<UnityVideoPlayerBackend>();
        var screen = Find<SpatialScreenController>();
        var env = Find<EnvironmentModeController>();
        var videoComp = player.VideoCompositionController;

        yield return WaitForPlaybackReady(backend, screen);

        env.SelectUserScene(SpatialSceneId.PassthroughMR, persist: false);
        screen.SetCurvedEnabled(false);
        player.SelectVideoDisplayMode(VideoDisplayMode.CompositionLayerExperimental);
        yield return new WaitForSecondsRealtime(0.2f);

        // Enable curved screen -> must immediately fall back to compatible mesh
        screen.SetCurvedEnabled(true);
        yield return null;
        yield return null;

        Assert.IsTrue(screen.IsCurvedEnabled);
        Assert.IsFalse(videoComp.CurrentSnapshot.IsLayerActive, "Curved screen must fall back to compatible mesh");
        Assert.AreEqual(
            VideoCompositionFallbackReasons.CurvedScreenPlanarOnly,
            videoComp.CurrentSnapshot.FallbackReason,
            "Curved fallback must record explicit curved_screen_planar_only reason");

        // Disable curved screen -> wait for curvature lerp to return to flat
        screen.SetCurvedEnabled(false);
        double deadline = Time.realtimeSinceStartupAsDouble + 4.0;
        while (Mathf.Abs(screen.CurrentCurvatureDegrees) > 0.05f)
        {
            Assert.Less(Time.realtimeSinceStartupAsDouble, deadline, "Curvature did not settle back to flat");
            yield return null;
        }
        yield return null;

        Assert.IsFalse(screen.IsCurvedEnabled);
        Assert.AreNotEqual(
            VideoCompositionFallbackReasons.CurvedScreenPlanarOnly,
            videoComp.CurrentSnapshot.FallbackReason,
            "Curved fallback reason should clear once screen returns to flat");
    }

    [UnityTest]
    public IEnumerator ObjectDestroyCleansUpWithoutExceptions()
    {
        yield return SceneManager.LoadSceneAsync("MinimalPlayer");
        var player = Find<MinimalPlayerController>();
        var backend = Find<UnityVideoPlayerBackend>();
        var screen = Find<SpatialScreenController>();
        var videoComp = player.VideoCompositionController;
        var diag = Find<SpatialVisualDiagnosticPanel>();

        yield return WaitForPlaybackReady(backend, screen);

        player.SelectVideoDisplayMode(VideoDisplayMode.CompositionLayerExperimental);
        player.ToggleVisualDiagnosticPanel();
        yield return null;
        Click("Diag_CompLayer");
        yield return null;
        Assert.IsTrue(diag.CompositionLayerActive);

        // Destroy controller, composition layer controller, and diagnostic panel -> zero exceptions, clean unbind
        UnityEngine.Object.Destroy(player);
        UnityEngine.Object.Destroy(videoComp);
        UnityEngine.Object.Destroy(diag);
        yield return null;
        yield return null;

        Assert.IsTrue(player == null);
        Assert.IsTrue(videoComp == null);
        Assert.IsTrue(diag == null);
    }

    [UnityTest]
    public IEnumerator PhaseC_IndependentTogglesPersistenceAndFallbacks()
    {
        yield return SceneManager.LoadSceneAsync("MinimalPlayer");
        var player = Find<MinimalPlayerController>();
        var backend = Find<UnityVideoPlayerBackend>();
        var screen = Find<SpatialScreenController>();
        var hud = Find<SpatialHudVisibilityController>();
        var diag = Find<SpatialVisualDiagnosticPanel>();

        yield return null;
        yield return WaitForPlaybackReady(backend, screen);

        var videoComp = player.VideoCompositionController;
        Assert.IsFalse(videoComp.CylinderExperimentalEnabled, "Cylinder experimental must default OFF");
        Assert.IsFalse(videoComp.LiveDirectSurfaceEnabled, "Live direct surface must default OFF");
        Assert.IsFalse(backend.IsLiveDirectSurfaceActive, "Live direct surface must not be active by default");

        // Open Display settings and toggle Cylinder independently
        hud.NotifyExplicitActivity("phase_c_test");
        yield return null;
        Click("More");
        yield return null;
        Click("Advanced");
        yield return null;
        Click("DisplaySettings");
        yield return null;

        Click("DisplayVideoComposition");
        yield return null;
        Click("DisplayCylinderExperimental");
        yield return null;

        Assert.IsTrue(videoComp.CylinderExperimentalEnabled, "Cylinder toggle should turn ON independently");
        Assert.IsFalse(videoComp.LiveDirectSurfaceEnabled, "Live direct surface must remain OFF when only Cylinder toggled");
        Assert.AreEqual(1, PlayerPrefs.GetInt(DisplaySettingsStore.PrefKeyCylinderExperimental, 0));
        Assert.AreEqual(0, PlayerPrefs.GetInt(DisplaySettingsStore.PrefKeyLiveDirectSurface, 0));

        // Toggle Live Direct Surface independently
        Click("DisplayLiveDirectSurface");
        yield return null;
        Assert.IsTrue(videoComp.LiveDirectSurfaceEnabled, "Live direct surface toggle should turn ON independently");
        Assert.AreEqual(1, PlayerPrefs.GetInt(DisplaySettingsStore.PrefKeyLiveDirectSurface, 0));

        // Curved screen with Cylinder ON in Editor should fall back cleanly (never crash or activate without XR)
        screen.SetCurvedEnabled(true);
        yield return null;
        yield return null;
        Assert.IsFalse(videoComp.CurrentSnapshot.IsLayerActive, "Editor without XR cylinder extension must fall back to compatible mesh");
        Assert.IsFalse(string.IsNullOrEmpty(videoComp.CurrentSnapshot.FallbackReason));

        // Diagnostics includes Phase C Cylinder + Live Direct Surface telemetry while preserving diagQuad
        player.ToggleVisualDiagnosticPanel();
        yield return null;
        string report = diag.BuildMetricsReport();
        StringAssert.Contains("diagQuad=", report);
        StringAssert.Contains("cyl=", report);
        StringAssert.Contains("livePath=", report);

        // Reload scene and verify both Phase C toggles persist cleanly
        yield return SceneManager.LoadSceneAsync("MinimalPlayer");
        player = Find<MinimalPlayerController>();
        backend = Find<UnityVideoPlayerBackend>();
        screen = Find<SpatialScreenController>();
        hud = Find<SpatialHudVisibilityController>();
        yield return null;
        yield return WaitForPlaybackReady(backend, screen);

        Assert.IsTrue(player.VideoCompositionController.CylinderExperimentalEnabled, "Cylinder preference should persist across reload");
        Assert.IsTrue(player.VideoCompositionController.LiveDirectSurfaceEnabled, "Live direct preference should persist across reload");

        // Reset to defaults clears ALL 4 preferences back to safe defaults
        hud.NotifyExplicitActivity("phase_c_reset");
        yield return null;
        Click("More");
        yield return null;
        Click("Advanced");
        yield return null;
        Click("DisplaySettings");
        yield return null;
        Click("DisplayReset");
        yield return null;

        Assert.AreEqual(RefreshRatePreference.Auto, player.RefreshRateController.Preference);
        Assert.AreEqual(VideoDisplayMode.Compatible, player.VideoCompositionController.RequestedMode);
        Assert.IsFalse(player.VideoCompositionController.CylinderExperimentalEnabled);
        Assert.IsFalse(player.VideoCompositionController.LiveDirectSurfaceEnabled);
        Assert.AreEqual(0, PlayerPrefs.GetInt(DisplaySettingsStore.PrefKeyCylinderExperimental, -1));
        Assert.AreEqual(0, PlayerPrefs.GetInt(DisplaySettingsStore.PrefKeyLiveDirectSurface, -1));
    }
}
#endif
