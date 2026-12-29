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
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

public class PortraitMattingPocTests
{
    private static string OutputDir =>
        Path.GetFullPath(Path.Combine(Application.dataPath, "../../artifacts/poc-rvm/editor"));

    private static T Find<T>() where T : UnityEngine.Object =>
        UnityEngine.Object.FindFirstObjectByType<T>(FindObjectsInactive.Include);

    private static SpatialGlassButton FindButton(string key)
    {
        var button = GameObject.Find("Btn_" + key);
        Assert.IsNotNull(button, "Missing active button " + key);
        return button.GetComponent<SpatialGlassButton>();
    }

    private static Color32[] CaptureScreen(string fileName, float fov = 56f)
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
            if (fileName != null) File.WriteAllBytes(Path.Combine(OutputDir, fileName), tex.EncodeToPNG());
            return tex.GetPixels32();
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

    private static int Diff(Color32 a, Color32 b) =>
        Math.Abs(a.r-b.r) + Math.Abs(a.g-b.g) + Math.Abs(a.b-b.b);

    private static void VerifyScene(string label, SpatialScreenController screen, Texture matte, bool cropped)
    {
        // Render all three in one frame so the lounge, camera and video are identical.
        var material = screen.VideoScreenMaterial;
        var relief = material.GetTexture("_PortraitReliefTex");
        float diopters = material.GetFloat("_PortraitReliefDiopter");
        screen.SetPortraitMattingVisuals(null, 0f);
        var before = CaptureScreen(label + "_original.png");
        screen.SetPortraitMattingVisuals(matte, 1f, relief);
        material.SetFloat("_FadeAlpha", 0f);
        var room = CaptureScreen(null);
        material.SetFloat("_FadeAlpha", 1f);
        var after = CaptureScreen(label + "_matting.png");
        int visible = 0, transparent = 0, preserved = 0;
        for (int i = 0; i < room.Length; ++i)
        {
            if (Diff(before[i], room[i]) < 60) continue;
            ++visible;
            if (Diff(after[i], room[i]) <= 6) ++transparent;
            if (Diff(before[i], after[i]) <= 6) ++preserved;
        }
        Debug.Log($"[PortraitMattingPoc] {label} visible={visible} background={transparent} preserved={preserved}");
        Assert.Greater(visible, 10000);
        Assert.Greater(transparent, visible * (cropped ? 0.40 : 0.85));
        if (!cropped) return;
        Assert.Greater(preserved, visible * 0.10);

        // Keep the centre-eye uniform fixed while sampling two physical viewpoints 64 mm apart.
        // At each pose compare with a flat cutout, so camera motion alone cannot pass the test.
        Transform camera = Camera.main.transform;
        Vector3 center = camera.position;
        try
        {
            foreach (int side in new[] { -1, 1 })
            {
                camera.position = center + camera.right * (0.032f * side);
                material.SetFloat("_PortraitReliefDiopter", 0f);
                var flat = CaptureScreen(null);
                material.SetFloat("_PortraitReliefDiopter", diopters);
                var displaced = CaptureScreen(side < 0 ? "people_relief_left.png" : "people_relief_right.png");
                int changed = 0;
                for (int i = 0; i < flat.Length; ++i)
                    if (Diff(flat[i], displaced[i]) > 20) ++changed;
                Assert.Greater(changed, 100, "Relief must add parallax over a flat cutout");
            }
        }
        finally
        {
            camera.position = center;
            material.SetFloat("_PortraitReliefDiopter", diopters);
        }
    }

    [UnityTest]
    public IEnumerator LivePipelineAndRealPhotoComposition()
    {
        const string matteKey = PortraitMattingSettingsStore.PrefKeyEnabled;
        const string depthKey = Depth3DSettingsStore.PrefKeyEnabled;
        int mattePref = PlayerPrefs.GetInt(matteKey, -1), depthPref = PlayerPrefs.GetInt(depthKey, -1);
        var photo = new Texture2D(2, 2, TextureFormat.RGBA32, false);
        var people = new Texture2D(200, 260, TextureFormat.RGBA32, false);
        try
        {
            PlayerPrefs.SetInt(matteKey, 1); // A legacy opt-in must not start RVM from the player.
            PlayerPrefs.DeleteKey(depthKey);
            yield return SceneManager.LoadSceneAsync("MinimalPlayer");
            var player = Find<MinimalPlayerController>();
            var backend = Find<UnityVideoPlayerBackend>();
            var screen = Find<SpatialScreenController>();
            var ctrl = Find<VideoMattingController>();
            var hud = Find<SpatialHudVisibilityController>();
            var material = screen.VideoScreenMaterial;
            Assert.IsFalse(player.IsMattingEnabled);
            Assert.IsNull(ctrl.MatteTexture);
            Assert.IsFalse(ctrl.ShouldYieldCompositionLayer);
            Assert.AreEqual(0f, material.GetFloat("_MatteStrength"));
            double deadline = Time.realtimeSinceStartupAsDouble + 20;
            while (!backend.IsPlaying || !backend.HasRenderedFrameForCurrentVideo || screen.IsTransitionActive)
            {
                Assert.Less(Time.realtimeSinceStartupAsDouble, deadline, "Sample playback timeout");
                yield return null;
            }
            Find<EnvironmentModeController>().SelectUserScene(SpatialSceneId.WarmLounge, false);
            hud.NotifyExplicitActivity("matting_test");
            yield return null;
            FindButton("More").TriggerClick();
            yield return null;
            FindButton("Advanced").TriggerClick();
            yield return null;
            var matteButton = FindButton("Depth2D3D").transform.parent.Find("Btn_Matting");
            Assert.IsNotNull(matteButton);
            Assert.IsFalse(matteButton.gameObject.activeSelf);
            player.SetMattingEnabled(true);
            Assert.IsFalse(player.IsMattingEnabled);
            Assert.IsFalse(ctrl.IsUserEnabled);
            Assert.IsFalse(ctrl.IsProviderReady);
            Assert.IsNull(ctrl.MatteTexture);
            Assert.IsFalse(ctrl.ShouldYieldCompositionLayer);

            // Exercise the preserved component directly, independently of the player feature gate.
            ctrl.Configure(screen, backend);
            ctrl.BindDepthController(player.Depth3DController);
            ctrl.Initialize();
            Assert.IsTrue(ctrl.IsUserEnabled);
            ctrl.StartCoroutine(TickMatting(ctrl));
            FindButton("AdvancedBack").TriggerClick();
            FindButton("MoreBack").TriggerClick();
            hud.RequestManualHide("matting_test", false);
            yield return WaitForMatte(ctrl);
            Assert.IsTrue(ctrl.ShouldYieldCompositionLayer);
            Assert.AreEqual(0f, material.GetFloat("_Depth2D3DStrength"));
            Assert.AreEqual(1f, material.GetFloat("_MatteStrength"));
            // The first matte is consumed in Update. Allow LateUpdate to bind the grid and eye.
            yield return null;
            Assert.IsFalse(player.Depth3DController.IsProviderReady);
            Assert.IsNull(player.Depth3DController.DepthTexture);
            Assert.IsNotNull(ctrl.PortraitReliefTexture);
            Assert.AreEqual(64, ctrl.PortraitReliefTexture.width);
            Assert.AreEqual(64, ctrl.PortraitReliefTexture.height);
            Assert.AreEqual(TextureFormat.R8, ctrl.PortraitReliefTexture.format);
            Assert.AreSame(ctrl.PortraitReliefTexture, material.GetTexture("_PortraitReliefTex"));
            Assert.AreEqual(55 * 97, screen.ScreenQuadTransform.GetComponent<MeshFilter>().sharedMesh.vertexCount);
            Assert.AreSame(ctrl.MatteTexture, material.GetTexture("_MatteTex"));
            float protrusion = 2.26f - 1f / (1f / 2.26f + material.GetFloat("_PortraitReliefDiopter"));
            Assert.That(protrusion, Is.InRange(0.35f, 0.52f));
            long version = ctrl.MatteVersion;
            // Sample the seek gate before the decoder can complete between Updates.
            backend.Seek(backend.CurrentTimeSeconds > 0.85 ? 0.1 : backend.DurationSeconds * 0.75);
            if (backend.IsSeeking) ctrl.Tick(true, false, Time.unscaledDeltaTime);
            yield return null;
            deadline = Time.realtimeSinceStartupAsDouble + 10;
            while (backend.IsSeeking)
            {
                Assert.Less(Time.realtimeSinceStartupAsDouble, deadline);
                Assert.IsFalse(ctrl.HasValidMatteForCurrentRequest);
                yield return null;
            }
            Assert.Greater(ctrl.MatteVersion, version);
            yield return WaitForMatte(ctrl);
            backend.Pause();
            yield return new WaitForSecondsRealtime(0.4f);
            string path = Path.Combine(Application.dataPath, "../../artifacts/poc-2d3d/ZipDepth/assets/qualitative/car_show_rgb.jpg");
            Assert.IsTrue(photo.LoadImage(File.ReadAllBytes(path)));
            // The full photo cuts off the person at the left edge. Also test the two
            // complete subjects behind the car at portrait scale, without editing pixels.
            people.SetPixels(photo.GetPixels(180, photo.height - 494, 200, 260));
            people.Apply();
            screen.SetFlipY(false);
            foreach (var source in new[] {photo, people})
            {
                bool cropped = source == people;
                screen.SetVideoGeometry(source.width, source.height, 0, 1f);
                Graphics.Blit(source, backend.OutputTexture);
                if (backend.OutputTexture.useMipMap) backend.OutputTexture.GenerateMips();
                screen.SetVideoTexture(source);
                ctrl.InvalidateMatte("photo");
                Assert.AreEqual(0f, material.GetFloat("_MatteStrength"));
                yield return WaitForMatte(ctrl);
                yield return new WaitForSecondsRealtime(0.55f);
                screen.SetVideoTexture(source);
                var mask = ctrl.MatteTexture.GetRawTextureData<byte>();
                int foreground = 0;
                for (int i = 0; i < mask.Length; ++i) if (mask[i] > 230) ++foreground;
                Debug.Log($"[PortraitMattingPoc] crop={cropped} inferMs={ctrl.LastInferMs:F2} foreground={foreground}");
                Assert.Greater(foreground, cropped ? 9000 : 50);
                if (cropped)
                {
                    var relief = ctrl.PortraitReliefTexture.GetRawTextureData<byte>();
                    Assert.Greater(relief[(63 - 108 / 4) * 64 + 93 / 4], 50, "Torso relief missing");
                    Assert.AreEqual(0, relief[0]);
                    // Interior points in head, torso and lower legs of both subjects (top-down coordinates).
                    foreach (var point in new[] { new Vector2Int(91,59), new Vector2Int(93,108), new Vector2Int(81,192),
                                                 new Vector2Int(163,51), new Vector2Int(173,99), new Vector2Int(170,192) })
                        Assert.Greater(mask[(255-point.y)*256+point.x], 200, point.ToString());
                }
                VerifyScene(cropped ? "people" : "car_show", screen, ctrl.MatteTexture, cropped);
            }
            version = ctrl.MatteVersion;
            screen.SetFlipY(true);
            yield return null;
            Assert.Greater(ctrl.MatteVersion, version);
            Assert.IsFalse(ctrl.HasValidMatteForCurrentRequest);
            screen.SetFlipY(false);
            yield return WaitForMatte(ctrl);
            player.SetDepth3DEnabled(true);
            deadline = Time.realtimeSinceStartupAsDouble + 15;
            while (player.Depth3DController.AppliedStrength < 0.1f)
            {
                Assert.Less(Time.realtimeSinceStartupAsDouble, deadline, player.Depth3DController.LastError);
                yield return null;
            }
            Assert.AreEqual(1f, material.GetFloat("_MatteStrength"));
            player.Depth3DController.SetDebugView(Depth3DDebugView.SideBySidePreview);
            yield return null;
            CaptureScreen("people_stereo.png");
            ctrl.SetUserEnabled(false);
            Assert.IsFalse(ctrl.ShouldYieldCompositionLayer);
            Assert.IsNull(ctrl.MatteTexture);
            Assert.AreEqual(0f, material.GetFloat("_MatteStrength"));
            Assert.IsNull(ctrl.PortraitReliefTexture);
            Assert.AreEqual(0f, material.GetFloat("_PortraitReliefDiopter"));
            Assert.IsTrue(player.Depth3DController.ShouldYieldCompositionLayer);
            player.SetDepth3DEnabled(false);
            screen.SetVideoTexture(backend.OutputTexture);
        }
        finally
        {
            UnityEngine.Object.Destroy(people);
            UnityEngine.Object.Destroy(photo);
            if (mattePref < 0) PlayerPrefs.DeleteKey(matteKey); else PlayerPrefs.SetInt(matteKey, mattePref);
            if (depthPref < 0) PlayerPrefs.DeleteKey(depthKey); else PlayerPrefs.SetInt(depthKey, depthPref);
            PlayerPrefs.Save();
        }
    }

    private static IEnumerator TickMatting(VideoMattingController ctrl)
    {
        while (ctrl.IsUserEnabled)
        {
            ctrl.Tick(true, false, Time.unscaledDeltaTime);
            yield return null;
        }
    }

    private static IEnumerator WaitForMatte(VideoMattingController ctrl)
    {
        double deadline = Time.realtimeSinceStartupAsDouble + 15;
        while (!ctrl.HasValidMatteForCurrentRequest)
        {
            Assert.IsFalse(ctrl.IsUnhealthy, ctrl.LastError);
            Assert.Less(Time.realtimeSinceStartupAsDouble, deadline, "Matte timeout");
            yield return null;
        }
        Assert.Greater(ctrl.LastInferMs, 0f);
    }
}
#endif
