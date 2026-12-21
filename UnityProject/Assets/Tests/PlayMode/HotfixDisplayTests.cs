#if UNITY_EDITOR
using System;
using System.Collections;
using System.Reflection;
using NUnit.Framework;
using PhotonVR.Core;
using PhotonVR.Playback;
using PhotonVR.Rendering;
using PhotonVR.UI;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;
using Unity.XR.CompositionLayers;
using Unity.XR.CompositionLayers.Layers;
using Unity.XR.CompositionLayers.Services;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

public class HotfixDisplayTests
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private const string IntensityKey = "photonvr.ambient.intensity", DimmingKey = "photonvr.mr.dimming";
    private float _savedIntensity, _savedDim;
    private MinimalPlayerController _player;
    private SpatialScreenController _screen;
    private AmbientLightSampler _light;
    private Renderer _wash, _glow;
    private static T Find<T>() where T : Object => Object.FindFirstObjectByType<T>(FindObjectsInactive.Include);
    private static T Read<T>(object owner, string name) => (T)owner.GetType().GetField(name, Private).GetValue(owner);
    private static Action Callback(object owner, string method) => (Action)Delegate.CreateDelegate(typeof(Action), owner, method);
    private static void Restore(string key, float value)
    {
        if (value < 0) PlayerPrefs.DeleteKey(key);
        else PlayerPrefs.SetFloat(key, value);
    }

    [UnitySetUp]
    public IEnumerator Load()
    {
        _savedIntensity = PlayerPrefs.GetFloat(IntensityKey, -1);
        _savedDim = PlayerPrefs.GetFloat(DimmingKey, -1);
        yield return SceneManager.LoadSceneAsync("MinimalPlayer");
        _player = Find<MinimalPlayerController>();
        _screen = Find<SpatialScreenController>();
        _light = Find<AmbientLightSampler>();
        var backend = Find<UnityVideoPlayerBackend>();
        double limit = Time.realtimeSinceStartupAsDouble + 35;
        while (!backend.IsPlaying || !backend.HasRenderedFrameForCurrentVideo || _screen.IsTransitionActive)
        {
            Assert.Less(Time.realtimeSinceStartupAsDouble, limit, "Local playback startup");
            yield return null;
        }
        Find<EnvironmentModeController>().SelectUserScene(SpatialSceneId.PassthroughMR, false);
        Find<SpatialHudVisibilityController>().NotifyExplicitActivity("hotfix_test");
        _wash = GameObject.Find("MrPassthroughDimmerDome").GetComponent<Renderer>();
        _glow = GameObject.Find("AmbientEdgeGlowQuad").GetComponent<Renderer>();
        _light.Mode = AmbientGlowMode.Standard;
        yield return null;
    }

    [TearDown]
    public void Cleanup()
    {
        Restore(IntensityKey, _savedIntensity);
        Restore(DimmingKey, _savedDim);
        if (_player != null) Callback(_player, "RestoreEyeScale")();
    }

    [UnityTest]
    public IEnumerator EyeScaleRepairsExternalResetAndRestoresOnDestroy()
    {
        var asset = (UniversalRenderPipelineAsset)GraphicsSettings.currentRenderPipeline;
        Assert.NotNull(asset);
        Assert.IsFalse(asset.supportsHDR);
        Assert.IsFalse(Camera.main.allowHDR);
        Assert.IsFalse(Camera.main.GetUniversalAdditionalCameraData().renderPostProcessing);
        Assert.AreEqual(4, asset.msaaSampleCount);
        // Exercise the exact post-XR-activation path without requiring a headset in Editor.
        var sync = (Action<float>)Delegate.CreateDelegate(typeof(Action<float>), _player, "SyncEyeScale");
        try
        {
            foreach (var scale in new[] {1f, 1.15f, 1.25f, DisplaySettingsStore.EyeScale(EyeResolution.Ultra, true)})
            {
                sync(scale);
                Assert.AreEqual(scale, asset.renderScale);
                asset.renderScale = 1f;
                sync(scale);
                Assert.AreEqual(scale, asset.renderScale, "cached target must not mask an external rollback");
            }
            Assert.AreEqual(1.10f, asset.renderScale);
            sync(1.25f);
            var ffr = Callback(_player, "ApplyFfrLevel");
            for (int i = 0; i < 32; ++i) { sync(1.25f); ffr(); }
            long start = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 1000; ++i) { sync(1.25f); ffr(); }
            long bytes = GC.GetAllocatedBytesForCurrentThread() - start;
            Debug.Log($"[HF1] 1000 steady SyncEyeScale + ApplyFfrLevel = {bytes} B");
            Assert.AreEqual(0, bytes);
            Object.Destroy(_player);
            yield return null;
            Assert.AreEqual(1f, asset.renderScale);
        }
        finally { asset.renderScale = 1f; }
    }

    // Exercise production input dispatch after device sampling, including press ownership.
    private static void Hand(SpatialRayInteractor pointer, Ray ray, bool down, bool held, bool grip = false)
    {
        var type = typeof(SpatialRayInteractor).GetNestedType("HandSample", BindingFlags.NonPublic);
        object right = Activator.CreateInstance(type);
        type.GetField("Node").SetValue(right, UnityEngine.XR.XRNode.RightHand);
        type.GetField("Valid").SetValue(right, true);
        type.GetField("Ray").SetValue(right, ray);
        type.GetField("WorldPos").SetValue(right, ray.origin);
        string button = grip ? "Grip" : "Trig";
        type.GetField(button + "Down").SetValue(right, down);
        type.GetField(button + "Held").SetValue(right, held);
        type.GetField(button + "Up").SetValue(right, !held);
        typeof(SpatialRayInteractor).GetMethod("ProcessHands", Private).Invoke(pointer,
            new[] { Activator.CreateInstance(type), right });
    }

    private void CheckWakeThenPause(bool panorama)
    {
        var pointer = Find<SpatialRayInteractor>();
        var hud = Find<SpatialHudVisibilityController>();
        var session = Read<PlaybackSession>(_player, "_session");
        var toast = Find<SpatialCenterPlaybackToast>();
        var eye = Camera.main.transform.position;
        var ray = new Ray(eye, panorama ? Camera.main.transform.forward : _screen.ScreenQuadTransform.position - eye);
        Physics.SyncTransforms();
        int taps = 0, previews = 0;
        pointer.VideoTapRequested += () => taps++;
        _screen.SwipePreviewChanged += _ => previews++;
        Assert.IsTrue(hud.IsHiddenOrFadingOut);
        Callback(_player, "OnVideoTap")();
        Assert.AreEqual(PlaybackState.Playing, session.State);
        Hand(pointer, ray, true, true);
        Assert.IsFalse(hud.IsHiddenOrFadingOut);
        Assert.IsTrue(hud.IsSwallowingWakeTrigger);
        Assert.IsFalse(pointer.IsVideoPressPending);
        Callback(_player, "OnVideoTap")();
        Hand(pointer, new Ray(eye, Vector3.up), false, true);
        Hand(pointer, ray, false, false);
        Assert.IsFalse(hud.IsSwallowingWakeTrigger);
        Assert.Zero(taps);
        Assert.AreEqual(PlaybackState.Playing, session.State);
        Assert.IsFalse(toast.IsVisible);
        Hand(pointer, ray, true, true);
        Assert.IsTrue(pointer.IsVideoPressPending);
        Hand(pointer, ray, false, false);
        Assert.AreEqual(1, taps);
        Assert.AreEqual(PlaybackState.Paused, session.State);
        Assert.IsTrue(toast.IsVisible);
        Assert.Zero(previews);
    }

    [UnityTest]
    public IEnumerator PanoramaFadingOut_FirstPressWakes_SecondPauses_ThirdResumes()
    {
        var session = Read<PlaybackSession>(_player, "_session");
        var item = session.CommittedItem;
        item.Projection = VideoProjectionMode.Equirect360;
        typeof(MinimalPlayerController).GetMethod("ApplyProjection", Private).Invoke(_player, new object[]{item});
        Assert.IsTrue(_screen.PanoramaActive);
        yield return null;
        var hud = Find<SpatialHudVisibilityController>();
        Assert.IsTrue(hud.RequestManualHide("test", false));
        CheckWakeThenPause(true);
        var pointer = Find<SpatialRayInteractor>();
        var ray = new Ray(Camera.main.transform.position, Camera.main.transform.forward);
        Hand(pointer, ray, true, true);
        Hand(pointer, ray, false, false);
        Assert.AreEqual(PlaybackState.Playing, session.State);
        Assert.IsTrue(Find<SpatialCenterPlaybackToast>().IsVisible);
        Assert.IsFalse(_screen.IsSwipePreviewActive);
    }

    [UnityTest]
    public IEnumerator MoreOutsidePressIsConsumed_BlankHides_GripStillGrabsHiddenScreen()
    {
        var pointer = Find<SpatialRayInteractor>();
        var hud = Find<SpatialHudVisibilityController>();
        var eye = Camera.main.transform.position;
        var ray = new Ray(eye, _screen.ScreenQuadTransform.position - eye);
        var menu = new GameObject("TestPopover");
        pointer.ConfigureMoreMenu(menu.transform, () => menu.SetActive(false));
        Physics.SyncTransforms();
        Hand(pointer, ray, true, true);
        Hand(pointer, ray, false, true);
        Hand(pointer, ray, false, false);
        Assert.IsFalse(menu.activeSelf);
        Object.Destroy(menu);
        Assert.IsFalse(hud.IsHiddenOrFadingOut);
        Assert.AreEqual(PlaybackState.Playing, Read<PlaybackSession>(_player, "_session").State);
        var blank = new Ray(eye, Vector3.up);
        Hand(pointer, blank, true, true);
        Hand(pointer, blank, false, false);
        yield return new WaitForSecondsRealtime(.38f);
        Assert.IsTrue(hud.IsHidden);
        Hand(pointer, ray, true, true, true);
        Assert.IsTrue(pointer.IsDraggingActive);
        Assert.IsFalse(pointer.IsVideoPressPending);
        Hand(pointer, ray, false, false, true);
        Assert.IsFalse(pointer.IsDraggingActive);
    }

    [UnityTest]
    public IEnumerator CompatibleVirtualToMr_RestoresScreenAndWashBeforeLateUpdate()
    {
        var env = Find<EnvironmentModeController>();
        var comp = _player.VideoCompositionController;
        comp.SetDisplayMode(VideoDisplayMode.Compatible);
        _light.AmbientIntensity = 1f;
        _light.PassthroughDimming = .85f;
        foreach (var scene in new[] {SpatialSceneId.HomeTheater, SpatialSceneId.Mars})
        {
            env.SelectUserScene(scene, false);
            yield return null;
            Assert.IsFalse(_wash.enabled);
            _screen.SetScreenSurfacePresentation(false, _wash.sharedMaterial);
            Shader.SetGlobalMatrix("_WorldToVideo", Matrix4x4.zero);
            Shader.SetGlobalVector("_ScreenSizeMeters", Vector4.zero);
            Shader.SetGlobalFloat("_IsUnderlayVideo", 1f);
            env.SelectUserScene(SpatialSceneId.PassthroughMR, false);
            var quad = _screen.ScreenQuadTransform;
            var renderer = quad.GetComponent<Renderer>();
            Assert.IsTrue(renderer.enabled && quad.gameObject.activeInHierarchy);
            Assert.AreSame(_screen.VideoScreenMaterial, renderer.sharedMaterial);
            Assert.Greater(renderer.sharedMaterial.renderQueue, _wash.sharedMaterial.renderQueue);
            Assert.IsTrue(_wash.enabled);
            Assert.IsFalse(_screen.IsDocked);
            Assert.Zero(Shader.GetGlobalFloat("_IsUnderlayVideo"));
            Assert.AreEqual(quad.worldToLocalMatrix, Shader.GetGlobalMatrix("_WorldToVideo"));
            _screen.GetCurrentSizeMeters(out _, out float height);
            Assert.AreEqual(height * .5f, Shader.GetGlobalVector("_ScreenSizeMeters").y, .0001f);
            yield return null;
            Assert.IsTrue(renderer.enabled);
            Assert.IsFalse(comp.IsLayerActive);
        }
    }

    [UnityTest]
    public IEnumerator OpenXrOrder_LateLayerSwapAndRemoval_AllocationFreeChecks()
    {
        var originalType = CompositionLayerManager.PassthroughLayerType;
        var ptType = Type.GetType("UnityEngine.XR.OpenXR.Features.Meta.PassthroughLayerData, Unity.XR.MetaOpenXR") ?? typeof(CylinderLayerData);
        // Desktop PlayMode has no XR loader to start the manager after a scene unload.
        bool startManager = CompositionLayerManager.Instance == null;
        const BindingFlags managerFlags = BindingFlags.NonPublic | BindingFlags.Static;
        if (startManager) typeof(CompositionLayerManager).GetMethod("StartCompositionLayerManager", managerFlags).Invoke(null, null);
        var backend = new OpenXRQuadLayerBackend();
        GameObject host = null;
        try
        {
            CompositionLayerManager.PassthroughLayerType = ptType;
            Assert.IsTrue(backend.TryEnsureCreated(VideoLayerShape.Quad, VideoLayerSourceKind.LocalTexture, Vector2.zero, out var err), err);
            void Measure(bool expected)
            {
                bool valid = true;
                for (int i = 0; i < 32; i++) backend.TryConfigureOrderAndBlend(false, out _, out _, out _);
                long start = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < 1000; i++)
                    valid &= backend.TryConfigureOrderAndBlend(false, out _, out _, out _) == expected;
                long bytes = GC.GetAllocatedBytesForCurrentThread() - start;
                Debug.Log($"[HF2] {ptType.Name} order verified={expected} x1000 = {bytes} B");
                Assert.IsTrue(valid);
                Assert.Zero(bytes);
            }
            for (int i = 0; i < 2; ++i)
            {
                Assert.IsFalse(backend.TryConfigureOrderAndBlend(false, out _, out _, out err));
                Assert.AreEqual(VideoCompositionFallbackReasons.PassthroughPending, err);
                yield return null;
            }
            Measure(false);
            var video = Read<CompositionLayer>(backend, "_layer");
            video.Order = -2;
            host = new GameObject("DelayedPassthrough");
            var pt = host.AddComponent<CompositionLayer>();
            pt.ChangeLayerDataType(CompositionLayerUtils.CreateLayerData(ptType));
            pt.Order = -1;
            Assert.AreEqual(-1, pt.Order);
            Assert.IsTrue(backend.TryConfigureOrderAndBlend(false, out int order, out int ptOrder, out err), err);
            Assert.AreEqual(video.Order, order);
            Assert.AreEqual(pt.Order, ptOrder);
            Assert.Less(ptOrder, order);
            Assert.Less(order, 0);
            Measure(true);
            Assert.IsTrue(video.TrySwapLayers(pt));
            Assert.IsTrue(backend.TryConfigureOrderAndBlend(false, out _, out _, out err), err);
            Assert.Less(pt.Order, video.Order);
            pt.enabled = false;
            Measure(false);
            pt.enabled = true;
            Measure(true);
            CompositionLayerManager.Instance.CompositionLayerDestroyed(pt);
            Measure(false);
        }
        finally
        {
            backend.Dispose();
            CompositionLayerManager.PassthroughLayerType = originalType;
            if (host != null) Object.Destroy(host);
            if (startManager) typeof(CompositionLayerManager).GetMethod("StopCompositionLayerManager", managerFlags).Invoke(null, null);
        }
    }

    [UnityTest]
    public IEnumerator PauseWakeKeepsLowFfrAndDefersResumeFlush()
    {
        var hud = Find<SpatialHudVisibilityController>();
        Assert.AreEqual(.25f, Read<float>(_player, "_appliedFfr"));
        Assert.IsTrue(hud.RequestManualHide("test", false));
        yield return new WaitForSecondsRealtime(.38f);
        Assert.IsTrue(hud.IsHidden);
        Assert.AreEqual(.25f, Read<float>(_player, "_appliedFfr"));
        CheckWakeThenPause(false);
        Assert.IsTrue(Read<bool>(_player, "_resumeStoreDirty"));
        yield return null;
        Assert.IsTrue(Read<bool>(_player, "_resumeStoreDirty"));
        Assert.AreEqual(.25f, Read<float>(_player, "_appliedFfr"));
        var cycle = Callback(_player, "CycleFoveationDiagnostic");
        foreach (float target in new[] {.5f,.25f,0f,.25f})
        {
            cycle();
            Assert.AreEqual(target, Read<float>(_player, "_appliedFfr"));
        }
        yield return new WaitForSecondsRealtime(2.7f);
        Assert.IsFalse(Read<bool>(_player, "_resumeStoreDirty"));
    }

    private static SpatialSeekBar Track(string key)
    {
        var track = GameObject.Find(key + "Track").GetComponent<SpatialSeekBar>();
        Assert.AreSame(track.transform.Find("Fill"), Read<Transform>(track, "fillTransform"));
        Assert.AreSame(track.transform.Find("Knob"), Read<Transform>(track, "thumbTransform"));
        Physics.SyncTransforms();
        var origin = Camera.main.transform.position;
        Assert.IsTrue(Physics.Raycast(origin, track.transform.position - origin, out var hit, 12));
        Assert.AreSame(track, hit.collider.GetComponent<SpatialSeekBar>(), key + " blocked by " + hit.collider.name);
        return track;
    }

    private static void Drag(SpatialSeekBar bar, float t)
    {
        bar.BeginScrubDrag(bar.transform.position);
        bar.UpdateScrubFromWorldPoint(bar.transform.TransformPoint(new Vector3(t - .5f, 0, 0)));
        Assert.AreEqual(t - .5f, bar.transform.Find("Knob").localPosition.x, .001f);
        Assert.AreEqual(Mathf.Max(.004f, t), bar.transform.Find("Fill").localScale.x, .001f);
    }

    [UnityTest]
    public IEnumerator IndependentLightTracksDriveRendererInstances()
    {
        GameObject.Find("Btn_Brightness").GetComponent<SpatialGlassButton>().TriggerClick();
        yield return null;
        var video = Track("Brightness"); var ambient = Track("Ambient"); var dim = Track("Dimming");
        Assert.AreSame(_glow.sharedMaterial, Read<Material>(_screen, "ambientGlowMaterial"));
        Assert.AreSame(_glow.sharedMaterial, Read<Material>(_light, "ambientGlowMaterial"));
        Assert.AreSame(_wash.sharedMaterial, Read<Material>(_light, "_washMaterial"));
        Drag(video, .2f); video.CommitScrubDrag();
        Assert.AreEqual(.42f, _screen.CurrentBrightness, .001f);
        Drag(ambient, .2f); ambient.CommitScrubDrag();
        float width = _glow.sharedMaterial.GetFloat("_FarHalfWidth");
        Drag(dim, 1f); dim.CommitScrubDrag();
        Assert.AreEqual(.85f, _wash.sharedMaterial.GetFloat("_Dimming"), .001f);
        yield return new WaitForSecondsRealtime(.40f);
        Drag(ambient, 1f);
        Assert.Greater(_glow.sharedMaterial.GetFloat("_FarHalfWidth"), width);
        Assert.AreEqual(1.5f, _wash.sharedMaterial.GetFloat("_AmbientIntensity"), .001f);
        Assert.AreEqual(.42f, _screen.CurrentBrightness, .001f);
        Assert.AreEqual(.85f, _light.PassthroughDimming, .001f);
        yield return new WaitForSecondsRealtime(.40f);
        ambient.CancelScrubDrag();
        Assert.AreEqual(.30f, _light.AmbientIntensity, .001f);
        Drag(dim, 0f); dim.CancelScrubDrag();
        Assert.AreEqual(.85f, _light.PassthroughDimming, .001f);
        GameObject.Find("Btn_BrightnessReset").GetComponent<SpatialGlassButton>().TriggerClick();
        Assert.AreEqual(1f, _screen.CurrentBrightness);
        Assert.AreEqual(1f, _light.AmbientIntensity);
        Assert.AreEqual(.25f, _light.PassthroughDimming);
        Find<EnvironmentModeController>().SelectUserScene(SpatialSceneId.Mars, false);
        Assert.IsFalse(dim.gameObject.activeSelf);
        Assert.IsFalse(_wash.enabled);
    }

    private static Color ReadCenter(Camera camera, Vector3 point)
    {
        camera.transform.LookAt(point);
        camera.Render();
        var request = AsyncGPUReadback.Request(camera.targetTexture, 0, TextureFormat.RGBA32);
        request.WaitForCompletion();
        Assert.IsFalse(request.hasError);
        return request.GetData<Color32>()[32 * 65 + 32];
    }

    [UnityTest]
    public IEnumerator MrWashAndGlowReadback()
    {
        Assert.IsNull(_wash.transform.parent);
        Assert.IsNull(_wash.GetComponent<Collider>());
        Assert.AreEqual(Vector3.one * 200f, _wash.GetComponent<MeshFilter>().sharedMesh.bounds.size);
        Assert.AreEqual(Vector3.one, _wash.transform.localScale);
        Assert.AreEqual(Camera.main.transform.position, _wash.transform.position);
        var late = Callback(_light, "LateUpdate");
        var center = Callback(_light, "LockWashCenter");
        var probe = new GameObject("LightReadback").AddComponent<Camera>();
        probe.enabled = false; probe.allowHDR = false;
        probe.clearFlags = CameraClearFlags.SolidColor; probe.backgroundColor = Color.clear;
        probe.transform.position = Camera.main.transform.position;
        probe.fieldOfView = 10;
        var target = RenderTexture.GetTemporary(65,65,24,RenderTextureFormat.ARGB32,RenderTextureReadWrite.Linear);
        probe.targetTexture = target;
        var input = new Texture2D(16,16,TextureFormat.RGBA32,false,true);
        var pixels = new Color[256];
        void Solid(Color color) { Array.Fill(pixels, color); input.SetPixels(pixels); input.Apply(); }
        int washLayer = _wash.gameObject.layer, glowLayer = _glow.gameObject.layer;
        float underlay = Shader.GetGlobalFloat("_IsUnderlayVideo");
        bool hud = PhotonFrostedGlassFeature.IsHudLayerVisible;
        try
        {
            _wash.gameObject.layer = 28;
            _glow.gameObject.layer = 29;
            probe.cullingMask = 1 << 28;
            Shader.SetGlobalFloat("_IsUnderlayVideo", 1);
            var quad = _screen.ScreenQuadTransform;
            _screen.GetCurrentSizeMeters(out float w, out float h);
            Vector3 side = quad.TransformPoint(.5f * w + .55f, 0, 0);
            Vector3 edge = quad.TransformPoint(.5f * w + .08f * Mathf.Min(w, h), 0, 0);
            _light.AmbientIntensity = 0f;
            _light.PassthroughDimming = .85f;
            late();
            Assert.Less(ReadCenter(probe, quad.position).a, .01f, "underlay must be unobscured");
            Color dark = ReadCenter(probe, side);
            Debug.Log($"[HF1] Dimming .85 sample {dark}");
            Assert.GreaterOrEqual(dark.a, .80f); Assert.AreEqual(.85f, dark.a, .015f);
            Assert.Less(dark.maxColorComponent, .01f);
            // A real Layer 5 draw at the probe's center must appear and disappear without
            // losing alpha on the surrounding MR attachment.
            var marker = GameObject.CreatePrimitive(PrimitiveType.Quad);
            var markerMaterial = new Material(Shader.Find("Universal Render Pipeline/Unlit"));
            try
            {
                marker.layer = PhotonFrostedGlassFeature.HudLayerIndex;
                marker.transform.SetPositionAndRotation(probe.transform.position + probe.transform.forward, probe.transform.rotation);
                marker.transform.localScale = Vector3.one * .04f;
                markerMaterial.renderQueue = 3120;
                marker.GetComponent<Renderer>().sharedMaterial = markerMaterial;
                probe.cullingMask |= PhotonFrostedGlassFeature.HudLayerMask;
                for (int i = 0; i < 6; ++i)
                {
                    bool visible = (i & 1) == 0;
                    PhotonFrostedGlassFeature.IsHudLayerVisible = visible;
                    Color middle = ReadCenter(probe, side);
                    Assert.AreEqual(visible ? 1f : dark.a, middle.a, .01f);
                    Assert.AreEqual(visible ? 1f : 0f, middle.r, .01f);
                    var read = AsyncGPUReadback.Request(target, 0, TextureFormat.RGBA32);
                    read.WaitForCompletion();
                    Assert.AreEqual(dark.a, read.GetData<Color32>()[8 * 65 + 8].a / 255f, .01f);
                }
                Debug.Log($"[HF1] {SystemInfo.graphicsDeviceType} 6 HUD transitions: corner alpha retained, UI pixel toggled");
            }
            finally
            {
                probe.cullingMask = 1 << 28;
                Object.Destroy(marker); Object.Destroy(markerMaterial);
            }
            _light.PassthroughDimming = 0f;
            Assert.Less(ReadCenter(probe, side).a, .01f);
            _light.AmbientIntensity = 1.5f;
            Solid(Color.red); _light.ResetAmbient(); _light.SampleFrame(input, forceImmediate:true);
            Color red = ReadCenter(probe, side);
            probe.cullingMask = 1 << 29;
            Color redEdge = ReadCenter(probe, edge);
            Solid(Color.blue);
            // Use the normal EMA with three 50 ms sample intervals, independent of test GPU stalls.
            var clock = typeof(AmbientLightSampler).GetField("_lastSampleRealtime", Private);
            for (int i = 0; i < 3; ++i)
            {
                clock.SetValue(_light, Time.realtimeSinceStartupAsDouble - .05);
                _light.SampleFrame(input);
            }
            Color blueEdge = ReadCenter(probe, edge);
            probe.cullingMask = 1 << 28;
            Color blue = ReadCenter(probe, side);
            Debug.Log($"[HF1] Wash red={red} blue={blue} edge red={redEdge} blue={blueEdge}");
            Assert.Greater(red.r - red.b, .20f); Assert.Greater(blue.b - blue.r, .20f);
            Assert.Greater(redEdge.r - redEdge.b, .10f); Assert.Greater(blueEdge.b - blueEdge.r, .10f);
            _light.AmbientIntensity = 0;
            probe.cullingMask = 1 << 29;
            Assert.Less(ReadCenter(probe, edge).a, .01f);
            _light.AmbientIntensity = 1f;
            for(int i=0; i<32; ++i) { late(); center(); }
            long start = GC.GetAllocatedBytesForCurrentThread();
            for(int i=0; i<1000; ++i) { late(); center(); }
            long bytes = GC.GetAllocatedBytesForCurrentThread() - start;
            Debug.Log($"[HF1] 1000 steady LateUpdate + LockWashCenter = {bytes} B");
            Assert.AreEqual(0, bytes);
        }
        finally
        {
            Shader.SetGlobalFloat("_IsUnderlayVideo", underlay);
            PhotonFrostedGlassFeature.IsHudLayerVisible = hud;
            _wash.gameObject.layer = washLayer; _glow.gameObject.layer = glowLayer;
            probe.targetTexture = null; RenderTexture.ReleaseTemporary(target);
            Object.Destroy(input); Object.Destroy(probe.gameObject);
        }
        yield return null;
    }
}
#endif
