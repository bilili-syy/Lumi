#if UNITY_EDITOR
using System;
using System.Collections;
using System.IO;
using NUnit.Framework;
using PhotonVR.Core;
using PhotonVR.Playback;
using PhotonVR.Rendering;
using PhotonVR.Rendering.Depth3D;
using PhotonVR.UI;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

public class Depth3DPocTests
{
    private static string OutputDir =>
        Path.GetFullPath(Path.Combine(Application.dataPath, "../../artifacts/poc-2d3d/editor"));

    private static T Find<T>() where T : UnityEngine.Object =>
        UnityEngine.Object.FindFirstObjectByType<T>(FindObjectsInactive.Include);

    private static SpatialGlassButton FindButton(string key)
    {
        var button = GameObject.Find("Btn_" + key);
        Assert.IsNotNull(button, "Missing active button " + key);
        return button.GetComponent<SpatialGlassButton>();
    }

    [Test]
    public void DisplacedSurfaceOccludesLaterTransparentDrawOnlyOnSolidPixels()
    {
        // A later black plane lies 10 cm in front of the undeformed white screen.
        // Only a working prepass AND a protruding surface can leave a white centre.
        var root = new GameObject("ReliefOcclusionTest");
        var white = new Material(Shader.Find("PhotonVR/SpatialVideoScreen"));
        var black = new Material(white.shader);
        var toast = new Material(Shader.Find("PhotonVR/CenterPlaybackToast"));
        var source = new Texture2D(16, 16, TextureFormat.RGBA32, false);
        var rt = RenderTexture.GetTemporary(64, 64, 24);
        var pixel = new Texture2D(1, 1, TextureFormat.RGB24, false);
        RenderTexture previous = RenderTexture.active;
        try
        {
            var camera = root.AddComponent<Camera>();
            camera.enabled = false;
            camera.cullingMask = 1 << 30;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = Color.black;
            camera.targetTexture = rt;
            camera.transform.position = new Vector3(0, 100, 0);
            var pixels = new Color32[256];
            for (int i = 0; i < pixels.Length; ++i) pixels[i] = new Color32(255, 255, 255, 255);
            source.SetPixels32(pixels);
            source.Apply();
            white.renderQueue = 3005; // Mat_SpatialVideoScreen
            white.mainTexture = source;
            black.mainTexture = Texture2D.blackTexture;
            black.renderQueue = white.renderQueue + 1;
            foreach (var material in new[] { white, black })
            {
                var plane = new GameObject("Test screen") { layer = 30 };
                plane.transform.SetParent(root.transform, false);
                plane.transform.localPosition = Vector3.forward * (material == white ? 2f : 1.9f);
                var generator = plane.AddComponent<SpatialCurvedMeshGenerator>();
                generator.SetDenseReliefMode(material == white);
                plane.AddComponent<MeshRenderer>().sharedMaterial = material;
            }
            float Center()
            {
                camera.Render();
                RenderTexture.active = rt;
                pixel.ReadPixels(new Rect(32, 32, 1, 1), 0, 0);
                return pixel.GetPixel(0, 0).r;
            }
            Assert.Less(Center(), 0.1f, "2D must not occlude the closer plane");
            white.SetTexture("_DepthTex", Texture2D.whiteTexture);
            white.SetFloat("_DepthConvergence", 0.5f);
            white.SetFloat("_Depth2D3DStrength", 1f);
            Assert.Greater(Center(), 0.85f, "Displaced depth must win ZTest");
            white.SetFloat("_Depth2D3DStrength", 0f);
            white.SetFloat("_MatteStrength", 1f);
            white.SetTexture("_PortraitReliefTex", Texture2D.whiteTexture);
            white.SetFloat("_PortraitReliefMeters", 0.2f);
            Assert.Greater(Center(), 0.85f, "Matte alone must displace and write depth");
            // The dark gap between the pause bars must remain visible behind 20 cm of relief.
            Assert.Greater(toast.renderQueue, white.renderQueue);
            var badge = GameObject.CreatePrimitive(PrimitiveType.Quad);
            badge.layer = 30;
            badge.transform.SetParent(root.transform, false);
            badge.transform.localPosition = Vector3.forward * (2f - .024f);
            var badgeRenderer = badge.GetComponent<MeshRenderer>();
            badgeRenderer.sharedMaterial = toast;
            var state = new MaterialPropertyBlock();
            state.SetVector("_BadgeState", new Vector4(1f, 1f, 0f, 0f));
            badgeRenderer.SetPropertyBlock(state);
            Assert.Less(Center(), 0.75f, "Playback toast must draw over displaced depth");
            badge.SetActive(false);
            white.SetTexture("_MatteTex", Texture2D.blackTexture);
            camera.backgroundColor = Color.white;
            Assert.Less(Center(), 0.1f, "Discarded matte pixels must not occlude the black plane");
            camera.targetTexture = null;
        }
        finally
        {
            RenderTexture.active = previous;
            RenderTexture.ReleaseTemporary(rt);
            foreach (var obj in new UnityEngine.Object[] { root, white, black, toast, source, pixel })
                UnityEngine.Object.Destroy(obj);
        }
    }

    private static void CaptureScreen(string fileName, float fov = 56f)
    {
        Camera cam = Camera.main;
        Assert.IsNotNull(cam, "Camera.main missing");

        RenderTexture rt = RenderTexture.GetTemporary(1280, 960, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
        var tex = new Texture2D(rt.width, rt.height, TextureFormat.RGB24, false);
        RenderTexture prevActive = RenderTexture.active;
        RenderTexture prevTarget = cam.targetTexture;
        float prevFov = cam.fieldOfView;
        try
        {
            cam.targetTexture = rt;
            cam.fieldOfView = fov;
            cam.Render();
            RenderTexture.active = rt;
            tex.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0);
            tex.Apply();
            Directory.CreateDirectory(OutputDir);
            File.WriteAllBytes(Path.Combine(OutputDir, fileName), tex.EncodeToPNG());
        }
        finally
        {
            cam.targetTexture = prevTarget;
            cam.fieldOfView = prevFov;
            RenderTexture.active = prevActive;
            RenderTexture.ReleaseTemporary(rt);
            UnityEngine.Object.Destroy(tex);
        }
    }

    private static void AssertDepthRangeValid(byte[] r8, string label)
    {
        Assert.IsNotNull(r8, label + ": R8 buffer null");
        Assert.AreEqual(NativeMnnDepthProvider.DefaultInputWidth * NativeMnnDepthProvider.DefaultInputHeight, r8.Length, label + ": unexpected R8 length");
        byte mn = 255;
        byte mx = 0;
        long sum = 0;
        for (int i = 0; i < r8.Length; i++)
        {
            byte v = r8[i];
            if (v < mn) mn = v;
            if (v > mx) mx = v;
            sum += v;
        }
        double mean = (double)sum / r8.Length;
        Debug.Log($"[Depth3DPocTests] {label}: R8 min={mn} max={mx} mean={mean:F1}");
        Assert.Greater(mx - mn, 40, $"{label}: depth map looks flat/all-gray (min={mn}, max={mx})");
    }

    [UnityTest]
    public IEnumerator PortraitAndLandscapeDepthInferenceAndCaptures()
    {
        bool hadEnabled = PlayerPrefs.HasKey(Depth3DSettingsStore.PrefKeyEnabled);
        int savedEnabled = PlayerPrefs.GetInt(Depth3DSettingsStore.PrefKeyEnabled, 0);
        bool hadStrength = PlayerPrefs.HasKey(Depth3DSettingsStore.PrefKeyStrength);
        float savedStrength = PlayerPrefs.GetFloat(Depth3DSettingsStore.PrefKeyStrength, Depth3DSettingsStore.DefaultStrength);
        bool hadConv = PlayerPrefs.HasKey(Depth3DSettingsStore.PrefKeyConvergence);
        float savedConv = PlayerPrefs.GetFloat(Depth3DSettingsStore.PrefKeyConvergence, Depth3DSettingsStore.DefaultConvergence);

        try
        {
            PlayerPrefs.DeleteKey(Depth3DSettingsStore.PrefKeyEnabled);
            PlayerPrefs.DeleteKey(Depth3DSettingsStore.PrefKeyStrength);
            PlayerPrefs.DeleteKey(Depth3DSettingsStore.PrefKeyConvergence);
            PlayerPrefs.Save();

            yield return SceneManager.LoadSceneAsync("MinimalPlayer");

            var player = Find<MinimalPlayerController>();
            var backend = Find<UnityVideoPlayerBackend>();
            var screen = Find<SpatialScreenController>();
            var depthCtrl = Find<VideoDepth3DController>();
            var hud = Find<SpatialHudVisibilityController>();
            var env = Find<EnvironmentModeController>();

            Assert.IsNotNull(player, "MinimalPlayerController missing");
            Assert.IsNotNull(backend, "UnityVideoPlayerBackend missing");
            Assert.IsNotNull(screen, "SpatialScreenController missing");
            Assert.IsNotNull(depthCtrl, "VideoDepth3DController missing");
            Assert.IsFalse(player.IsDepth3DEnabled, "Depth3D must default to OFF");
            Assert.IsNull(depthCtrl.DepthTexture, "Default-OFF must not preallocate GPU DepthTexture");
            Assert.IsFalse(depthCtrl.ShouldYieldCompositionLayer, "Default-OFF must not yield composition layer");

            // Wait for first sample (portrait 1080x1920) to start playing cleanly
            double deadline = Time.realtimeSinceStartupAsDouble + 15.0;
            while (!backend.IsPlaying || !backend.HasRenderedFrameForCurrentVideo || screen.IsTransitionActive)
            {
                Assert.Less(Time.realtimeSinceStartupAsDouble, deadline, "Timed out waiting for portrait sample playback");
                yield return null;
            }

            if (env != null) env.SelectUserScene(SpatialSceneId.WarmLounge, false);
            if (hud != null) hud.RequestManualHide("depth3d_test", false);
            yield return new WaitForSecondsRealtime(0.5f);

            Mesh screenMesh = screen.ScreenQuadTransform.GetComponent<MeshFilter>().sharedMesh;
            Assert.AreEqual(29 * 3, screenMesh.vertexCount);
            // Capture Portrait 2D original
            CaptureScreen("portrait_01_original_2d.png", 58f);

            // Enable 2D-to-3D and wait for real ONNX inference + smooth strength ramp
            long portraitSeq = backend.LastAttemptRequestId;
            player.SetDepth3DEnabled(true);
            Assert.IsTrue(player.IsDepth3DEnabled);

            deadline = Time.realtimeSinceStartupAsDouble + 20.0;
            while (!depthCtrl.IsProviderReady || !depthCtrl.HasValidDepthForCurrentRequest ||
                   depthCtrl.CompletedFrames <= 0 || depthCtrl.LastInferMs <= 0f ||
                   depthCtrl.AppliedStrength < 0.45f)
            {
                Assert.Less(Time.realtimeSinceStartupAsDouble, deadline,
                    $"Portrait depth inference timeout: ready={depthCtrl.IsProviderReady} err='{depthCtrl.LastError}' reason={depthCtrl.LastEligibilityReason}");
                yield return null;
            }

            Debug.Log($"[Depth3DPocTests] Portrait ready: backend={depthCtrl.BackendName} inferMs={depthCtrl.LastInferMs:F2} frames={depthCtrl.CompletedFrames} rotated={depthCtrl.IsDepthRotated}");
            Assert.IsTrue(depthCtrl.IsProviderReady);
            Assert.IsFalse(depthCtrl.IsUnhealthy);
            Assert.IsTrue(depthCtrl.ShouldYieldCompositionLayer);
            Assert.Greater(depthCtrl.LastInferMs, 0f);
            Assert.IsFalse(depthCtrl.IsDepthRotated, "Portrait upright inference keeps IsDepthRotated=false");
            AssertDepthRangeValid(depthCtrl.LatestDepthR8Copy, "PortraitSample");
            Assert.IsTrue(screen.Is3DDisplacementActive);
            Assert.AreEqual(55 * 97, screenMesh.vertexCount);
            Assert.AreEqual(1f / 54f, screenMesh.uv[1].x, 0.00001f);
            Assert.AreEqual(55, screenMesh.triangles[1]);
            Assert.Greater(screenMesh.GetSubMesh(0).bounds.extents.y, 0f);
            Assert.GreaterOrEqual(screenMesh.bounds.extents.z, 2.5f);
            Assert.LessOrEqual(screen.VideoScreenMaterial.GetVector("_DepthEyeLocalPos").z, -0.45f);

            long beforeDisable = depthCtrl.DepthVersion;
            bool yielded = true;
            void OnYield(bool value) => yielded = value;
            depthCtrl.YieldCompositionLayerChanged += OnYield;
            depthCtrl.enabled = false;
            Assert.IsFalse(yielded || depthCtrl.ShouldYieldCompositionLayer || depthCtrl.IsEffectivelyActive);
            Assert.IsTrue(depthCtrl.IsUserEnabled);
            Assert.Greater(depthCtrl.DepthVersion, beforeDisable);
            Assert.IsFalse(depthCtrl.HasValidDepthForCurrentRequest || screen.Is3DDisplacementActive);
            Assert.AreEqual(0f, screen.VideoScreenMaterial.GetFloat("_Depth2D3DStrength"));
            yield return null;
            Assert.AreEqual(29 * 3, screenMesh.vertexCount);
            depthCtrl.enabled = true;
            Assert.IsTrue(yielded && depthCtrl.ShouldYieldCompositionLayer);
            depthCtrl.YieldCompositionLayerChanged -= OnYield;
            Assert.IsFalse(depthCtrl.HasValidDepthForCurrentRequest);
            deadline = Time.realtimeSinceStartupAsDouble + 10.0;
            while (!depthCtrl.HasValidDepthForCurrentRequest || depthCtrl.AppliedStrength < 0.45f)
            {
                Assert.Less(Time.realtimeSinceStartupAsDouble, deadline, "Depth must recover after component re-enable");
                yield return null;
            }

            depthCtrl.SetDebugView(Depth3DDebugView.DepthMap);
            yield return null;
            yield return null;
            Assert.AreEqual(29 * 3, screenMesh.vertexCount);
            CaptureScreen("portrait_02_depth_heatmap.png", 58f);

            depthCtrl.SetDebugView(Depth3DDebugView.SideBySidePreview);
            yield return null;
            yield return null;
            CaptureScreen("portrait_03_sbs_preview.png", 58f);

            depthCtrl.SetDebugView(Depth3DDebugView.Stereo);
            yield return null;

            // Verify actual backend Seek gates stale submissions during IsSeeking and regenerates valid depth afterward.
            long versionBeforeSeek = depthCtrl.DepthVersion;
            // Avoid seeking to the current frame. Fast local decoders can finish between Updates.
            double seekTarget = backend.CurrentTimeSeconds > 0.85 ? 0.1 : backend.DurationSeconds * 0.75;
            backend.Seek(seekTarget);
            if (backend.IsSeeking) depthCtrl.Tick(Time.unscaledDeltaTime);
            yield return null;
            while (backend.IsSeeking)
            {
                Assert.IsFalse(depthCtrl.HasValidDepthForCurrentRequest, "Depth must remain invalidated while backend is seeking");
                Assert.AreEqual(0f, depthCtrl.AppliedStrength, 0.0001f, "AppliedStrength must remain 0 while seeking");
                yield return null;
            }
            Assert.Greater(depthCtrl.DepthVersion, versionBeforeSeek, "Backend Seek must advance DepthVersion");

            deadline = Time.realtimeSinceStartupAsDouble + 10.0;
            while (!depthCtrl.HasValidDepthForCurrentRequest || depthCtrl.AppliedStrength < 0.45f)
            {
                Assert.Less(Time.realtimeSinceStartupAsDouble, deadline, "Depth failed to regenerate after backend Seek");
                yield return null;
            }
            AssertDepthRangeValid(depthCtrl.LatestDepthR8Copy, "PortraitAfterBackendSeek");

            // Verify Seek / InvalidateDepth increments depthVersion, clears stale depth, and regenerates valid depth.
            long versionBeforeInvalidate = depthCtrl.DepthVersion;
            depthCtrl.InvalidateDepth("test_seek_invalidation");
            Assert.Greater(depthCtrl.DepthVersion, versionBeforeInvalidate, "InvalidateDepth must advance DepthVersion");
            Assert.IsFalse(depthCtrl.HasValidDepthForCurrentRequest, "InvalidateDepth must clear stale depth");
            Assert.AreEqual(0f, depthCtrl.AppliedStrength, 0.0001f, "InvalidateDepth must zero applied strength");

            deadline = Time.realtimeSinceStartupAsDouble + 10.0;
            while (!depthCtrl.HasValidDepthForCurrentRequest || depthCtrl.AppliedStrength < 0.45f)
            {
                Assert.Less(Time.realtimeSinceStartupAsDouble, deadline, "Depth failed to regenerate after InvalidateDepth");
                yield return null;
            }
            AssertDepthRangeValid(depthCtrl.LatestDepthR8Copy, "PortraitAfterInvalidate");

            // Switch to next sample (landscape 1920x1080) and verify requestSeq + depthVersion isolation
            long versionBeforeSwitch = depthCtrl.DepthVersion;
            player.NextVideo();
            yield return null;

            deadline = Time.realtimeSinceStartupAsDouble + 15.0;
            while (backend.LastAttemptRequestId == portraitSeq || !backend.IsPlaying ||
                   !backend.HasRenderedFrameForCurrentVideo || screen.IsTransitionActive)
            {
                Assert.Less(Time.realtimeSinceStartupAsDouble, deadline, "Timed out waiting for landscape sample switch");
                yield return null;
            }

            long landscapeSeq = backend.LastAttemptRequestId;
            Assert.AreNotEqual(portraitSeq, landscapeSeq, "Request sequence must advance on video switch");
            Assert.Greater(depthCtrl.DepthVersion, versionBeforeSwitch, "DepthVersion must advance on video switch");

            // Wait for fresh depth inference on the new landscape video
            deadline = Time.realtimeSinceStartupAsDouble + 15.0;
            while (!depthCtrl.HasValidDepthForCurrentRequest || depthCtrl.AppliedStrength < 0.45f)
            {
                Assert.Less(Time.realtimeSinceStartupAsDouble, deadline,
                    $"Landscape depth inference timeout: valid={depthCtrl.HasValidDepthForCurrentRequest}");
                yield return null;
            }

            Debug.Log($"[Depth3DPocTests] Landscape ready: backend={depthCtrl.BackendName} inferMs={depthCtrl.LastInferMs:F2} frames={depthCtrl.CompletedFrames} rotated={depthCtrl.IsDepthRotated}");
            Assert.IsFalse(depthCtrl.IsDepthRotated, "Landscape 1920x1080 video must set IsDepthRotated=false");
            AssertDepthRangeValid(depthCtrl.LatestDepthR8Copy, "LandscapeSample");
            Assert.AreSame(screenMesh, screen.ScreenQuadTransform.GetComponent<MeshFilter>().sharedMesh);
            Assert.AreEqual(97 * 55, screenMesh.vertexCount);
            Assert.AreEqual(1f / 96f, screenMesh.uv[1].x, 0.00001f);
            Assert.AreEqual(97, screenMesh.triangles[1]);

            // Capture Landscape 2D original by temporarily setting strength=0
            depthCtrl.SetDebugView(Depth3DDebugView.Stereo);
            depthCtrl.SetStrength(0f);
            deadline = Time.realtimeSinceStartupAsDouble + 3.0;
            while (depthCtrl.AppliedStrength > 0.001f && Time.realtimeSinceStartupAsDouble < deadline)
            {
                yield return null;
            }
            yield return null;
            CaptureScreen("landscape_01_original_2d.png", 58f);

            depthCtrl.SetStrength(Depth3DSettingsStore.DefaultStrength);
            deadline = Time.realtimeSinceStartupAsDouble + 3.0;
            while (depthCtrl.AppliedStrength < 0.45f && Time.realtimeSinceStartupAsDouble < deadline)
            {
                yield return null;
            }

            depthCtrl.SetDebugView(Depth3DDebugView.DepthMap);
            yield return null;
            yield return null;
            CaptureScreen("landscape_02_depth_heatmap.png", 58f);

            depthCtrl.SetDebugView(Depth3DDebugView.SideBySidePreview);
            yield return null;
            yield return null;
            CaptureScreen("landscape_03_sbs_preview.png", 58f);

            // Verify disabling 2D-to-3D immediately zeroes AppliedStrength (no lingering fade-out warp)
            // and immediately releases composition layer yield.
            long beforeToggle = depthCtrl.DepthVersion;
            player.SetDepth3DEnabled(false);
            Assert.Greater(depthCtrl.DepthVersion, beforeToggle);
            Assert.IsFalse(depthCtrl.HasValidDepthForCurrentRequest);
            Assert.IsFalse(player.IsDepth3DEnabled);
            Assert.AreEqual(0f, depthCtrl.AppliedStrength, 0.0001f, "Disabling Depth3D must immediately zero AppliedStrength");
            Assert.IsFalse(depthCtrl.ShouldYieldCompositionLayer, "Disabling Depth3D must immediately release composition layer");
            Assert.AreEqual(0f, screen.VideoScreenMaterial.GetFloat("_Depth2D3DStrength"), 0.0001f,
                "Shader _Depth2D3DStrength must immediately be 0 on disable");

            hud.NotifyExplicitActivity("depth3d_controls");
            yield return null;
            FindButton("More").TriggerClick();
            yield return null;
            FindButton("Advanced").TriggerClick();
            yield return null;
            var toggle = FindButton("Depth2D3D");
            var reset = FindButton("ResetLayout");
            float closedY = reset.transform.localPosition.y;
            Assert.IsNull(GameObject.Find("Btn_Depth3DStrength"));
            Assert.IsNull(GameObject.Find("Btn_Depth3DPosition"));
            Assert.IsNull(GameObject.Find("Btn_Matting"));
            Assert.IsNull(GameObject.Find("Btn_Depth3DDebug"));

            // Verify re-enabling cleanly restores healthy inference and valid depth output.
            toggle.TriggerClick();
            var strengthButton = FindButton("Depth3DStrength");
            var convergenceButton = FindButton("Depth3DPosition");
            Assert.IsNull(toggle.transform.parent.Find("Btn_Depth3DDebug"), "Remove the debug row even when inactive");
            Assert.Greater(toggle.transform.localPosition.y, strengthButton.transform.localPosition.y);
            Assert.Greater(strengthButton.transform.localPosition.y, convergenceButton.transform.localPosition.y);
            Assert.Greater(convergenceButton.transform.localPosition.y, reset.transform.localPosition.y);
            Assert.IsNull(GameObject.Find("Btn_Matting"));
            Assert.IsTrue(player.IsDepth3DEnabled);
            deadline = Time.realtimeSinceStartupAsDouble + 10.0;
            while (!depthCtrl.IsProviderReady || !depthCtrl.HasValidDepthForCurrentRequest || depthCtrl.AppliedStrength < 0.45f)
            {
                Assert.Less(Time.realtimeSinceStartupAsDouble, deadline,
                    $"Re-enable recovery timeout: unhealthy={depthCtrl.IsUnhealthy} err='{depthCtrl.LastError}'");
                yield return null;
            }
            Assert.IsFalse(depthCtrl.IsUnhealthy, "Re-enabled Depth3D must be healthy");
            Assert.IsTrue(depthCtrl.ShouldYieldCompositionLayer);
            AssertDepthRangeValid(depthCtrl.LatestDepthR8Copy, "LandscapeAfterReEnable");

            Assert.AreEqual(0.50f, screen.VideoScreenMaterial.GetFloat("_DepthConvergence"), 0.0001f);
            backend.Pause();
            yield return null;
            Assert.IsFalse(backend.IsPlaying);
            long pausedVersion = depthCtrl.DepthVersion;
            var pausedDepth = depthCtrl.DepthTexture;
            strengthButton.TriggerClick();
            Assert.AreEqual(0.80f, screen.VideoScreenMaterial.GetFloat("_Depth2D3DStrength"), 0.0001f);
            foreach (float value in new[] { 0.68f, 0.35f, 0.50f })
            {
                convergenceButton.TriggerClick();
                Assert.AreEqual(value, screen.VideoScreenMaterial.GetFloat("_DepthConvergence"), 0.0001f);
                Assert.AreEqual(value, PlayerPrefs.GetFloat(Depth3DSettingsStore.PrefKeyConvergence));
                yield return null;
                Assert.AreEqual(pausedVersion, depthCtrl.DepthVersion);
                Assert.IsTrue(depthCtrl.HasValidDepthForCurrentRequest);
                Assert.AreSame(pausedDepth, depthCtrl.DepthTexture);
            }
            Assert.AreEqual(0.80f, PlayerPrefs.GetFloat(Depth3DSettingsStore.PrefKeyStrength));
            Assert.AreEqual(Depth3DDebugView.Stereo, depthCtrl.DebugView);
            Assert.AreEqual(Depth3DDebugView.DepthMap, player.CycleDepth3DDebugView());
            yield return null;
            Assert.AreEqual(1f, screen.VideoScreenMaterial.GetFloat("_DepthDebugView"));
            Assert.AreEqual(Depth3DDebugView.SideBySidePreview, player.CycleDepth3DDebugView());
            player.CycleDepth3DDebugView();
            Assert.AreEqual(Depth3DDebugView.Stereo, depthCtrl.DebugView);
            yield return new WaitForSecondsRealtime(0.2f);
            Assert.AreEqual(0.80f, screen.VideoScreenMaterial.GetFloat("_Depth2D3DStrength"), 0.0001f);
            toggle.TriggerClick();
            Assert.AreEqual(0f, depthCtrl.AppliedStrength, 0.0001f);
            Assert.IsFalse(strengthButton.gameObject.activeSelf);
            Assert.IsFalse(convergenceButton.gameObject.activeSelf);
            Assert.IsNull(toggle.transform.parent.Find("Btn_Depth3DDebug"));
            Assert.AreEqual(closedY, reset.transform.localPosition.y, 0.0001f);
            FindButton("AdvancedBack").TriggerClick();
            FindButton("MoreBack").TriggerClick();
            hud.RequestManualHide("depth3d_test", false);
            yield return new WaitForSecondsRealtime(0.5f);

            // Real photo alignment verification + concurrent Dispose safety test
            string realPhotoPath = Path.GetFullPath(Path.Combine(
                Application.dataPath, "../../artifacts/poc-2d3d/ZipDepth/assets/qualitative/car_show_rgb.jpg"));
            if (File.Exists(realPhotoPath))
            {
                yield return CaptureRealPhotoAlignmentAndVerifySafeDispose(player, screen, depthCtrl, realPhotoPath);
            }
        }
        finally
        {
            RestorePrefInt(Depth3DSettingsStore.PrefKeyEnabled, hadEnabled, savedEnabled);
            RestorePrefFloat(Depth3DSettingsStore.PrefKeyStrength, hadStrength, savedStrength);
            RestorePrefFloat(Depth3DSettingsStore.PrefKeyConvergence, hadConv, savedConv);
            PlayerPrefs.Save();
        }
    }

    private static IEnumerator CaptureRealPhotoAlignmentAndVerifySafeDispose(
        MinimalPlayerController player,
        SpatialScreenController screen,
        VideoDepth3DController depthCtrl,
        string photoPath)
    {
        var photoTex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
        Assert.IsTrue(photoTex.LoadImage(File.ReadAllBytes(photoPath)), "Failed to decode real sample photo");

        depthCtrl.enabled = false;
        bool prevPlayerEnabled = player.enabled;
        player.enabled = false;

        RenderTexture preprocessRt = new RenderTexture(320, 192, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
        preprocessRt.Create();
        Material preMat = new Material(Shader.Find("PhotonVR/SpatialDepthPreprocess"));
        Texture2D depthTex = new Texture2D(320, 192, TextureFormat.R8, false, true)
        {
            filterMode = FilterMode.Bilinear,
            wrapMode = TextureWrapMode.Clamp
        };

        using (var provider = new NativeMnnDepthProvider(320, 192, 2))
        {
            try
            {
                provider.EnsureInitialized();
                provider.NotifyVideoChanged(999);
                double deadline = Time.realtimeSinceStartupAsDouble + 15.0;
                while (!provider.IsReady)
                {
                    Assert.Less(Time.realtimeSinceStartupAsDouble, deadline, "RealPhoto provider init timeout: " + provider.LastError);
                    yield return null;
                }

                preMat.SetFloat("_RotationDeg", 0f);
                preMat.SetFloat("_FlipY", 0f);
                preMat.SetFloat("_RotatePortrait", 0f);
                Graphics.Blit(photoTex, preprocessRt, preMat);

                bool done = false;
                NativeArray<byte> readData = default;
                AsyncGPUReadback.Request(preprocessRt, 0, TextureFormat.RGBA32, req =>
                {
                    if (!req.hasError)
                    {
                        readData = req.GetData<byte>();
                        provider.SubmitRgbaFrame(readData, 320, 192, flipY: true, depthVersion: 999, rotatedPortrait: false);
                    }
                    done = true;
                });

                while (!done) yield return null;

                var r8 = new byte[320 * 192];
                bool rotated = false;
                float inferMs = 0f;
                bool cut = false;
                deadline = Time.realtimeSinceStartupAsDouble + 10.0;
                while (!provider.TryConsumeLatest(999, r8, out rotated, out inferMs, out cut))
                {
                    Assert.Less(Time.realtimeSinceStartupAsDouble, deadline, "RealPhoto inference timeout");
                    yield return null;
                }

                Debug.Log($"[Depth3DPocTests] RealPhoto ({Path.GetFileName(photoPath)}): inferMs={inferMs:F2}");
                AssertDepthRangeValid(r8, "RealPhoto");

                depthTex.LoadRawTextureData(r8);
                depthTex.Apply(false, false);

                screen.SetVideoGeometry(photoTex.width, photoTex.height, 0, 1f);
                screen.SetVideoTexture(photoTex);

                screen.SetDepth3DVisuals(depthTex, 0f, Depth3DSettingsStore.DefaultConvergence, false, (int)Depth3DDebugView.Stereo);
                yield return null;
                CaptureScreen("realphoto_01_original_2d.png", 58f);

                screen.SetDepth3DVisuals(depthTex, Depth3DSettingsStore.DefaultStrength, Depth3DSettingsStore.DefaultConvergence, false, (int)Depth3DDebugView.DepthMap);
                yield return null;
                CaptureScreen("realphoto_02_depth_heatmap.png", 58f);

                screen.SetDepth3DVisuals(depthTex, Depth3DSettingsStore.DefaultStrength, Depth3DSettingsStore.DefaultConvergence, false, (int)Depth3DDebugView.SideBySidePreview);
                yield return null;
                CaptureScreen("realphoto_03_sbs_preview.png", 58f);

                // Exercise concurrent Dispose while a fresh frame is immediately submitted to the worker thread.
                using (var dummyRgba = new NativeArray<byte>(320 * 192 * 4, Allocator.Temp))
                {
                    provider.SubmitRgbaFrame(dummyRgba, 320, 192, flipY: true, depthVersion: 999, rotatedPortrait: false);
                }
                provider.Dispose();
                provider.Dispose(); // Idempotent second Dispose must also be safe.
                Assert.IsFalse(provider.IsReady);
            }
            finally
            {
                preprocessRt.Release();
                UnityEngine.Object.Destroy(preprocessRt);
                UnityEngine.Object.Destroy(preMat);
                UnityEngine.Object.Destroy(depthTex);
                UnityEngine.Object.Destroy(photoTex);
                player.enabled = prevPlayerEnabled;
                depthCtrl.enabled = true;
            }
        }
    }

    private static void RestorePrefInt(string key, bool existed, int value)
    {
        if (existed) PlayerPrefs.SetInt(key, value);
        else PlayerPrefs.DeleteKey(key);
    }

    private static void RestorePrefFloat(string key, bool existed, float value)
    {
        if (existed) PlayerPrefs.SetFloat(key, value);
        else PlayerPrefs.DeleteKey(key);
    }
}
#endif
