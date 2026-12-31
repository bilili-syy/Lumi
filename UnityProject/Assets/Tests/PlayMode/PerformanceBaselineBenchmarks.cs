#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using PhotonVR.Core;
using PhotonVR.Playback;
using PhotonVR.Rendering;
using PhotonVR.UI;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.Profiling;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using UnityEngine.XR;
using Debug = UnityEngine.Debug;
using Object = UnityEngine.Object;

/// <summary>
/// Repeatable PlayMode Performance Baseline Benchmark Suite for PhotonDouyinXR.
/// Measures realistic end-to-end workloads in MinimalPlayer.unity using Unity ProfilerRecorder,
/// high-resolution Stopwatch wall-frame timing, and exact per-frame managed GC allocation tracking.
///
/// Run via:
///   python tools/run_perf_baseline.py --runs 5
/// </summary>
public sealed class PerformanceBaselineBenchmarks
{
    private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
    private const int RenderWidth = 1920;
    private const int RenderHeight = 1080;
    private const int RenderMsaa = 4;

    private sealed class BenchmarkCommentSource : IPagedCommentCapability
    {
        private readonly List<CommentEntry> _entries;

        public BenchmarkCommentSource(int count)
        {
            _entries = new List<CommentEntry>(count);
            string[] authors =
            {
                "星河漫游者", "空间影院评测", "Quest3玩家", "光影实验室", "极光摄影师",
                "VR沉浸控", "深空观察员", "帧率洁癖患者"
            };
            string[] bodies =
            {
                "这段画质和边缘氛围灯过渡太舒服了，曲面屏拉开以后沉浸感拉满。",
                "实测在暮光木屋场景下看竖屏短视频，文字清晰度比上一版提升非常明显，毛玻璃层次也很柔和。",
                "长评论测试：这是一条故意设计成多行折行的中文评论，用来模拟真实用户讨论画质、帧率、弹幕密度、环境亮度、空间音频以及手势交互体验时的文本排版与滚动布局开销。希望滚动的时候完全不掉帧！",
                "弹幕密度开中档刚刚好，不会遮挡主体画面。",
                "切换场景的时候视频没有黑屏中断，体验非常顺滑！"
            };

            for (int i = 0; i < count; i++)
            {
                _entries.Add(new CommentEntry
                {
                    CommentId = "bench_c_" + i.ToString(CultureInfo.InvariantCulture),
                    Author = authors[i % authors.Length] + "_" + (i + 1).ToString(CultureInfo.InvariantCulture),
                    Text = bodies[i % bodies.Length],
                    LikeCount = (i + 1) * 37
                });
            }
        }

        public Task<List<CommentEntry>> LoadCommentsAsync(string mediaId, string cursor, int count, CancellationToken ct)
        {
            return Task.FromResult(new List<CommentEntry>(_entries));
        }

        public Task<CommentPageResult> LoadCommentsPageAsync(string mediaId, string cursor, int count, CancellationToken ct)
        {
            return Task.FromResult(new CommentPageResult
            {
                Ok = true,
                Items = new List<CommentEntry>(_entries),
                Total = _entries.Count,
                NextCursor = "",
                HasMore = false,
                ErrorMessage = ""
            });
        }
    }

    private sealed class MetricEntry
    {
        public string Key;
        public string Unit;
        public double Value;
    }

    private sealed class WorkloadRecord
    {
        public string Name;
        public string Description;
        public int SampleCount;
        public readonly List<MetricEntry> Metrics = new List<MetricEntry>();

        public void Add(string key, double value, string unit)
        {
            Metrics.Add(new MetricEntry { Key = key, Value = value, Unit = unit });
        }
    }

    private sealed class RecorderSet : IDisposable
    {
        public ProfilerRecorder MainThread;
        public ProfilerRecorder RenderThread;
        public ProfilerRecorder GcAllocBytes;
        public ProfilerRecorder GcAllocCount;
        public ProfilerRecorder DrawCalls;
        public ProfilerRecorder SetPassCalls;
        public ProfilerRecorder Batches;
        public ProfilerRecorder Triangles;
        public ProfilerRecorder Vertices;
        public ProfilerRecorder TotalUsedMemory;
        public ProfilerRecorder GfxUsedMemory;
        public ProfilerRecorder GcUsedMemory;

        public RecorderSet()
        {
            MainThread = ProfilerRecorder.StartNew(ProfilerCategory.Internal, "Main Thread", 15);
            RenderThread = ProfilerRecorder.StartNew(ProfilerCategory.Internal, "Render Thread", 15);
            GcAllocBytes = ProfilerRecorder.StartNew(ProfilerCategory.Memory, "GC Allocated In Frame", 15);
            GcAllocCount = ProfilerRecorder.StartNew(ProfilerCategory.Memory, "GC Allocation In Frame Count", 15);
            DrawCalls = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Draw Calls Count", 15);
            SetPassCalls = ProfilerRecorder.StartNew(ProfilerCategory.Render, "SetPass Calls Count", 15);
            Batches = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Batches Count", 15);
            Triangles = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Triangles Count", 15);
            Vertices = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Vertices Count", 15);
            TotalUsedMemory = ProfilerRecorder.StartNew(ProfilerCategory.Memory, "System Used Memory", 15);
            GfxUsedMemory = ProfilerRecorder.StartNew(ProfilerCategory.Memory, "Gfx Used Memory", 15);
            GcUsedMemory = ProfilerRecorder.StartNew(ProfilerCategory.Memory, "GC Used Memory", 15);
        }

        public void Dispose()
        {
            MainThread.Dispose();
            RenderThread.Dispose();
            GcAllocBytes.Dispose();
            GcAllocCount.Dispose();
            DrawCalls.Dispose();
            SetPassCalls.Dispose();
            Batches.Dispose();
            Triangles.Dispose();
            Vertices.Dispose();
            TotalUsedMemory.Dispose();
            GfxUsedMemory.Dispose();
            GcUsedMemory.Dispose();
        }
    }

    private sealed class FrameWindowBuffers
    {
        public readonly double[] WallFrameMs;
        public readonly double[] MainThreadMs;
        public readonly double[] RenderThreadMs;
        public readonly double[] ProfilerGcBytes;
        public readonly double[] ProfilerGcCount;
        public readonly double[] DrawCalls;
        public readonly double[] SetPassCalls;
        public readonly double[] Batches;
        public readonly double[] Triangles;
        public readonly double[] Vertices;

        public FrameWindowBuffers(int capacity)
        {
            WallFrameMs = new double[capacity];
            MainThreadMs = new double[capacity];
            RenderThreadMs = new double[capacity];
            ProfilerGcBytes = new double[capacity];
            ProfilerGcCount = new double[capacity];
            DrawCalls = new double[capacity];
            SetPassCalls = new double[capacity];
            Batches = new double[capacity];
            Triangles = new double[capacity];
            Vertices = new double[capacity];
        }
    }

    private static T Find<T>() where T : Object => Object.FindFirstObjectByType<T>(FindObjectsInactive.Include);

    private static double Percentile(double[] values, int count, double p)
    {
        if (count <= 0) return 0.0;
        var sorted = new double[count];
        Array.Copy(values, sorted, count);
        Array.Sort(sorted);
        if (count == 1) return sorted[0];
        double pos = (count - 1) * p;
        int lo = (int)Math.Floor(pos);
        int hi = (int)Math.Ceiling(pos);
        if (lo == hi) return sorted[lo];
        return sorted[lo] + (sorted[hi] - sorted[lo]) * (pos - lo);
    }

    private static double MaxOf(double[] values, int count)
    {
        if (count <= 0) return 0.0;
        double m = values[0];
        for (int i = 1; i < count; i++)
        {
            if (values[i] > m) m = values[i];
        }
        return m;
    }

    private static IEnumerator SampleFrames(
        RecorderSet rec,
        FrameWindowBuffers buf,
        int warmupFrames,
        int measureFrames,
        Action<int> perFrameAction = null)
    {
        for (int i = 0; i < warmupFrames; i++)
        {
            perFrameAction?.Invoke(i);
            yield return null;
        }

        // Collect right before the measured window to reduce cross-workload GC noise.
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        yield return null;

        var sw = new Stopwatch();
        sw.Start();
        long prevTicks = sw.ElapsedTicks;
        double tickToMs = 1000.0 / Stopwatch.Frequency;

        for (int i = 0; i < measureFrames; i++)
        {
            perFrameAction?.Invoke(warmupFrames + i);
            yield return null;

            long nowTicks = sw.ElapsedTicks;

            buf.WallFrameMs[i] = (nowTicks - prevTicks) * tickToMs;
            buf.MainThreadMs[i] = rec.MainThread.Valid ? rec.MainThread.LastValue * 1e-6 : 0.0;
            buf.RenderThreadMs[i] = rec.RenderThread.Valid ? rec.RenderThread.LastValue * 1e-6 : 0.0;
            buf.ProfilerGcBytes[i] = rec.GcAllocBytes.Valid ? rec.GcAllocBytes.LastValue : 0.0;
            buf.ProfilerGcCount[i] = rec.GcAllocCount.Valid ? rec.GcAllocCount.LastValue : 0.0;
            buf.DrawCalls[i] = rec.DrawCalls.Valid ? rec.DrawCalls.LastValue : 0.0;
            buf.SetPassCalls[i] = rec.SetPassCalls.Valid ? rec.SetPassCalls.LastValue : 0.0;
            buf.Batches[i] = rec.Batches.Valid ? rec.Batches.LastValue : 0.0;
            buf.Triangles[i] = rec.Triangles.Valid ? rec.Triangles.LastValue : 0.0;
            buf.Vertices[i] = rec.Vertices.Valid ? rec.Vertices.LastValue : 0.0;

            prevTicks = nowTicks;
        }
    }

    private static void RecordFrameStats(WorkloadRecord wl, FrameWindowBuffers buf, int count, RecorderSet rec, string prefix = "")
    {
        wl.Add(prefix + "wall_frame_ms_median", Percentile(buf.WallFrameMs, count, 0.50), "ms");
        wl.Add(prefix + "wall_frame_ms_p95", Percentile(buf.WallFrameMs, count, 0.95), "ms");
        wl.Add(prefix + "wall_frame_ms_max", MaxOf(buf.WallFrameMs, count), "ms");
        wl.Add(prefix + "main_thread_ms_median", Percentile(buf.MainThreadMs, count, 0.50), "ms");
        wl.Add(prefix + "main_thread_ms_p95", Percentile(buf.MainThreadMs, count, 0.95), "ms");
        if (rec.RenderThread.Valid)
        {
            wl.Add(prefix + "render_thread_ms_median", Percentile(buf.RenderThreadMs, count, 0.50), "ms");
        }
        wl.Add(prefix + "gc_alloc_bytes_median", Percentile(buf.ProfilerGcBytes, count, 0.50), "B/frame");
        wl.Add(prefix + "gc_alloc_bytes_p95", Percentile(buf.ProfilerGcBytes, count, 0.95), "B/frame");
        wl.Add(prefix + "gc_alloc_bytes_max", MaxOf(buf.ProfilerGcBytes, count), "B/frame");
        wl.Add(prefix + "gc_alloc_count_median", Percentile(buf.ProfilerGcCount, count, 0.50), "allocs/frame");
        wl.Add(prefix + "draw_calls_median", Percentile(buf.DrawCalls, count, 0.50), "calls");
        wl.Add(prefix + "setpass_calls_median", Percentile(buf.SetPassCalls, count, 0.50), "calls");
        wl.Add(prefix + "batches_median", Percentile(buf.Batches, count, 0.50), "batches");
        wl.Add(prefix + "triangles_median", Percentile(buf.Triangles, count, 0.50), "tris");
        wl.Add(prefix + "vertices_median", Percentile(buf.Vertices, count, 0.50), "verts");

        if (string.IsNullOrEmpty(prefix))
        {
            double totalAllocMb = Profiler.GetTotalAllocatedMemoryLong() / (1024.0 * 1024.0);
            double systemUsedMb = rec.TotalUsedMemory.Valid ? rec.TotalUsedMemory.LastValue / (1024.0 * 1024.0) : 0.0;
            double gcUsedMb = rec.GcUsedMemory.Valid ? rec.GcUsedMemory.LastValue / (1024.0 * 1024.0) : (GC.GetTotalMemory(false) / (1024.0 * 1024.0));
            double gfxMb = rec.GfxUsedMemory.Valid ? rec.GfxUsedMemory.LastValue / (1024.0 * 1024.0) : 0.0;
            wl.Add("total_allocated_memory_mb", totalAllocMb, "MB");
            wl.Add("system_used_memory_mb", systemUsedMb, "MB");
            wl.Add("gc_used_memory_mb", gcUsedMb, "MB");
            wl.Add("gfx_used_memory_mb", gfxMb, "MB");
        }
    }

    private static Action<Ray> BuildModalRayDriver(SpatialRayInteractor pointer)
    {
        Type sampleType = typeof(SpatialRayInteractor).GetNestedType("HandSample", PrivateInstance);
        MethodInfo processMethod = typeof(SpatialRayInteractor).GetMethod("ProcessHands", PrivateInstance);
        if (sampleType == null || processMethod == null) return null;

        FieldInfo fNode = sampleType.GetField("Node");
        FieldInfo fValid = sampleType.GetField("Valid");
        FieldInfo fRay = sampleType.GetField("Ray");
        FieldInfo fWorldPos = sampleType.GetField("WorldPos");

        object emptyLeft = Activator.CreateInstance(sampleType);
        fNode.SetValue(emptyLeft, XRNode.LeftHand);
        fValid.SetValue(emptyLeft, false);

        object rightSample = Activator.CreateInstance(sampleType);
        fNode.SetValue(rightSample, XRNode.RightHand);
        fValid.SetValue(rightSample, true);

        object[] invokeArgs = { emptyLeft, rightSample };

        return ray =>
        {
            fRay.SetValue(rightSample, ray);
            fWorldPos.SetValue(rightSample, ray.origin);
            processMethod.Invoke(pointer, invokeArgs);
        };
    }

    [UnityTest]
    public IEnumerator RunFullPerformanceBaseline()
    {
        int prevVSync = QualitySettings.vSyncCount;
        int prevTargetFps = Application.targetFrameRate;
        bool prevRunInBackground = Application.runInBackground;

        const string activeEnvKey = "photonvr.env.activeScene";
        const string lastVirtualKey = "photonvr.env.lastVirtual";
        int savedActiveEnv = PlayerPrefs.GetInt(activeEnvKey, -1);
        int savedLastVirtual = PlayerPrefs.GetInt(lastVirtualKey, -1);

        QualitySettings.vSyncCount = 0;
        Application.targetFrameRate = -1;
        Application.runInBackground = true;

        RenderTexture benchRt = null;
        RenderTexture prevCamTarget = null;
        Camera mainCam = null;

        var workloads = new List<WorkloadRecord>();
        var buffers = new FrameWindowBuffers(240);

        using (var rec = new RecorderSet())
        {
            try
            {
                yield return SceneManager.LoadSceneAsync("MinimalPlayer");

                var player = Find<MinimalPlayerController>();
                var backend = Find<UnityVideoPlayerBackend>();
                var screen = Find<SpatialScreenController>();
                var env = Find<EnvironmentModeController>();
                var hud = Find<SpatialHudVisibilityController>();
                var ambient = Find<AmbientLightSampler>();
                var danmaku = Find<SpatialDanmakuLayer>();
                var comments = Find<SpatialCommentDrawer>();
                var pointer = Find<SpatialRayInteractor>();
                mainCam = Camera.main;

                Assert.IsNotNull(player, "MinimalPlayerController missing");
                Assert.IsNotNull(backend, "UnityVideoPlayerBackend missing");
                Assert.IsNotNull(screen, "SpatialScreenController missing");
                Assert.IsNotNull(env, "EnvironmentModeController missing");
                Assert.IsNotNull(hud, "SpatialHudVisibilityController missing");
                Assert.IsNotNull(mainCam, "Camera.main missing");

                // Bind a deterministic 1920x1080 4x MSAA RenderTexture so batchmode executes the full URP RenderGraph
                // including PhotonFrostedGlassFeature (which requires non-backbuffer target, matching XR eye buffers).
                benchRt = new RenderTexture(RenderWidth, RenderHeight, 24, RenderTextureFormat.ARGB32)
                {
                    name = "PerfBaseline_EyeRT",
                    antiAliasing = RenderMsaa,
                    useMipMap = false,
                    autoGenerateMips = false
                };
                benchRt.Create();
                prevCamTarget = mainCam.targetTexture;
                mainCam.targetTexture = benchRt;

                // Wait for first bundled local clip to render steadily.
                double deadline = Time.realtimeSinceStartupAsDouble + 30.0;
                while (!backend.IsPlaying || !backend.HasRenderedFrameForCurrentVideo || screen.IsTransitionActive)
                {
                    Assert.Less(Time.realtimeSinceStartupAsDouble, deadline, "Timed out waiting for initial local playback");
                    yield return null;
                }

                if (ambient != null) ambient.Mode = AmbientGlowMode.Standard;
                env.SelectUserScene(SpatialSceneId.WarmLounge, persist: false);
                yield return new WaitForSecondsRealtime(0.55f);

                // =========================================================================
                // Workload 1: SteadyPlayback_HudHidden (Pure Viewing in WarmLounge)
                // =========================================================================
                hud.RequestManualHide("perf_baseline_hidden", false);
                yield return new WaitForSecondsRealtime(0.45f);
                Assert.IsTrue(hud.IsHidden, "HUD should be hidden for Workload 1");

                var wl1 = new WorkloadRecord
                {
                    Name = "SteadyPlayback_HudHidden",
                    Description = "WarmLounge 3D scene, local 1080x1920 video playing, HUD hidden (FrostedGlass skipped), Ambilight Standard",
                    SampleCount = 240
                };
                yield return SampleFrames(rec, buffers, warmupFrames: 60, measureFrames: 240);
                RecordFrameStats(wl1, buffers, 240, rec);
                workloads.Add(wl1);

                // =========================================================================
                // Workload 2: SteadyPlayback_HudFrostedGlass (HUD Visible + 4-pass Kawase Blur)
                // =========================================================================
                hud.NotifyExplicitActivity("perf_baseline_hud");
                Shader.SetGlobalFloat("_PhotonGlassDebugMode", 0f);
                yield return new WaitForSecondsRealtime(0.35f);
                Assert.IsFalse(hud.IsHidden, "HUD should be visible for Workload 2");

                var wl2 = new WorkloadRecord
                {
                    Name = "SteadyPlayback_HudFrostedGlass",
                    Description = "WarmLounge 3D scene, HUD visible with 4-pass Kawase Frosted Glass + SeekBar + Ambilight Standard",
                    SampleCount = 240
                };
                yield return SampleFrames(rec, buffers, warmupFrames: 60, measureFrames: 240,
                    perFrameAction: frame =>
                    {
                        if ((frame & 31) == 0) hud.NotifyExplicitActivity("perf_baseline_keepalive");
                    });
                RecordFrameStats(wl2, buffers, 240, rec);
                workloads.Add(wl2);

                // =========================================================================
                // Workload 3: InteractiveUi_CommentsDanmakuRay
                // =========================================================================
                var wl3 = new WorkloadRecord
                {
                    Name = "InteractiveUi_CommentsDanmakuRay",
                    Description = "20 active scrolling danmaku + CommentDrawer (40 multi-line rows, userPlaced, scrolling) + modal raycast",
                    SampleCount = 240
                };

                bool prevDanmakuEnabled = danmaku != null && danmaku.DanmakuEnabled;
                if (danmaku != null)
                {
                    danmaku.DanmakuEnabled = true;
                    danmaku.SetStyle(1, 1, 2); // 7 lanes
                    var items = new List<DanmakuItem>(60);
                    string[] sampleBullets =
                    {
                        "这一段画质太清晰了！", "暮光木屋的氛围灯好好看", "XR 空间影院体验拉满",
                        "帧率非常稳，完全不晕", "毛玻璃质感很舒服", "声音空间感不错"
                    };
                    for (int i = 0; i < 60; i++)
                    {
                        items.Add(new DanmakuItem
                        {
                            Id = "b" + i.ToString(CultureInfo.InvariantCulture),
                            TimeSeconds = 0.05 + i * 0.14,
                            Text = sampleBullets[i % sampleBullets.Length]
                        });
                    }
                    danmaku.LoadItems(items);
                }

                Action<Ray> modalRayDriver = pointer != null ? BuildModalRayDriver(pointer) : null;
                Transform drawerRoot = null;
                if (comments != null)
                {
                    var mockComments = new BenchmarkCommentSource(40);
                    comments.OpenForMedia("bench_media", mockComments, null);
                    // Wait a few frames for async task continuation & layout stabilization.
                    for (int w = 0; w < 6; w++) yield return null;

                    // Exercise userPlaced FollowScreen path (real state after dragging the comment panel once).
                    FieldInfo userPlacedField = typeof(SpatialCommentDrawer).GetField("_userPlaced", PrivateInstance);
                    FieldInfo userLocalPosField = typeof(SpatialCommentDrawer).GetField("_userLocalPos", PrivateInstance);
                    if (userPlacedField != null && userLocalPosField != null)
                    {
                        userLocalPosField.SetValue(comments, new Vector3(0.62f, 0.02f, -0.18f));
                        userPlacedField.SetValue(comments, true);
                    }

                    drawerRoot = comments.DrawerRootTransform;
                    if (pointer != null && drawerRoot != null)
                    {
                        pointer.SetExclusiveModalRoot(drawerRoot, null);
                    }
                }

                double danmakuClock = 0.5;
                Vector3 camPos = mainCam.transform.position;
                yield return SampleFrames(rec, buffers, warmupFrames: 45, measureFrames: 240,
                    perFrameAction: frame =>
                    {
                        danmakuClock += 0.025;
                        if (danmakuClock > 8.5) danmakuClock = 0.5;
                        if (danmaku != null) danmaku.Tick(danmakuClock);

                        if (comments != null && comments.IsOpen)
                        {
                            float scrollDelta = ((frame / 60) % 2 == 0) ? 14f : -14f;
                            comments.ScrollPixels(scrollDelta);
                        }

                        if (modalRayDriver != null && drawerRoot != null)
                        {
                            Vector3 aim = drawerRoot.position + drawerRoot.up * (Mathf.Sin(frame * 0.08f) * 0.12f);
                            modalRayDriver(new Ray(camPos, (aim - camPos).normalized));
                        }
                    });
                RecordFrameStats(wl3, buffers, 240, rec);
                workloads.Add(wl3);

                // =========================================================================
                // Workload 3b: InteractiveUi_SingleClockNormal
                // Single-clock normal playback (video clock only via MinimalPlayerController.Update,
                // zero competing benchmark Tick / ResetPositions) + comment scrolling + modal raycast.
                // =========================================================================
                var wl3Normal = new WorkloadRecord
                {
                    Name = "InteractiveUi_SingleClockNormal",
                    Description = "Single-clock normal playback danmaku (video clock only, active scrolling bullets) + CommentDrawer scrolling + modal raycast",
                    SampleCount = 240
                };

                if (danmaku != null)
                {
                    double clipDuration = backend.DurationSeconds > 1.0 ? backend.DurationSeconds : 18.0;
                    double curTime = backend.CurrentTimeSeconds;
                    if (curTime > clipDuration - 2.5 || curTime < 0.1)
                    {
                        backend.Seek(0.5);
                        for (int w = 0; w < 6; w++) yield return null;
                    }

                    var normalItems = new List<DanmakuItem>();
                    string[] sampleBullets =
                    {
                        "这一段画质太清晰了！", "暮光木屋的氛围灯好好看", "XR 空间影院体验拉满",
                        "帧率非常稳，完全不晕", "毛玻璃质感很舒服", "声音空间感不错"
                    };
                    double spanEnd = Math.Max(clipDuration, 24.0);
                    int idx = 0;
                    for (double t = 0.05; t <= spanEnd; t += 0.08)
                    {
                        normalItems.Add(new DanmakuItem
                        {
                            Id = "nb" + idx.ToString(CultureInfo.InvariantCulture),
                            TimeSeconds = t,
                            Text = sampleBullets[idx % sampleBullets.Length]
                        });
                        idx++;
                    }
                    danmaku.DanmakuEnabled = true;
                    // Ensure MinimalPlayerController has an active timeline even if PlayerPrefs had danmaku disabled.
                    FieldInfo timelineField = typeof(MinimalPlayerController).GetField("_timeline", PrivateInstance);
                    if (timelineField != null && timelineField.GetValue(player) == null)
                    {
                        MethodInfo startTimelineMethod = typeof(MinimalPlayerController).GetMethod("StartTimeline", PrivateInstance);
                        startTimelineMethod?.Invoke(player, null);
                        yield return null;
                    }
                    danmaku.SetStyle(1, 1, 2); // 7 lanes
                    danmaku.LoadItems(normalItems);
                    // Wait until playback clock spawns active bullets before warmup begins.
                    double waitEnd = Time.realtimeSinceStartupAsDouble + 3.0;
                    while (danmaku.ActiveBulletCount == 0 && Time.realtimeSinceStartupAsDouble < waitEnd)
                    {
                        yield return null;
                    }
                }

                const int singleClockWarmup = 45;
                int activeBulletsMax = 0;
                long activeBulletsSum = 0;
                int activeBulletSamples = 0;
                yield return SampleFrames(rec, buffers, warmupFrames: singleClockWarmup, measureFrames: 240,
                    perFrameAction: frame =>
                    {
                        // Do NOT call danmaku.Tick here: MinimalPlayerController drives danmaku solely from videoBackend.CurrentTimeSeconds.
                        if (frame >= singleClockWarmup && danmaku != null)
                        {
                            int count = danmaku.ActiveBulletCount;
                            if (count > activeBulletsMax) activeBulletsMax = count;
                            activeBulletsSum += count;
                            activeBulletSamples++;
                        }

                        if (comments != null && comments.IsOpen)
                        {
                            float scrollDelta = ((frame / 60) % 2 == 0) ? 14f : -14f;
                            comments.ScrollPixels(scrollDelta);
                        }

                        if (modalRayDriver != null && drawerRoot != null)
                        {
                            Vector3 aim = drawerRoot.position + drawerRoot.up * (Mathf.Sin(frame * 0.08f) * 0.12f);
                            modalRayDriver(new Ray(camPos, (aim - camPos).normalized));
                        }
                    });
                Assert.Greater(activeBulletsMax, 0, "InteractiveUi_SingleClockNormal must have active scrolling danmaku bullets");
                RecordFrameStats(wl3Normal, buffers, 240, rec);
                wl3Normal.Add("active_danmaku_mean", activeBulletSamples > 0 ? (double)activeBulletsSum / activeBulletSamples : 0.0, "count");
                wl3Normal.Add("active_danmaku_max", activeBulletsMax, "count");
                workloads.Add(wl3Normal);

                // Clean up Workload 3 / 3b state cleanly before switching videos.
                if (pointer != null) pointer.SetExclusiveModalRoot(null, null);
                if (comments != null) comments.Close();
                if (danmaku != null)
                {
                    danmaku.ClearAll();
                    danmaku.DanmakuEnabled = prevDanmakuEnabled;
                }
                yield return null;

                // =========================================================================
                // Workload 4: RapidVideoSwitching (8 Alternating Next/Prev Switches)
                // =========================================================================
                hud.NotifyExplicitActivity("perf_baseline_switch");
                yield return new WaitForSecondsRealtime(0.25f);

                MethodInfo triggerPrevMethod = typeof(MinimalPlayerController).GetMethod("TriggerPreviousVideo", PrivateInstance);
                Assert.IsNotNull(triggerPrevMethod, "TriggerPreviousVideo missing");

                deadline = Time.realtimeSinceStartupAsDouble + 8.0;
                while (!backend.NextPrepared && Time.realtimeSinceStartupAsDouble < deadline)
                {
                    yield return null;
                }

                const int switchCount = 8;
                var firstDisplayMs = new double[switchCount];
                var transitionCompleteMs = new double[switchCount];
                var switchMaxFrameMs = new double[switchCount];
                var switchGcKb = new double[switchCount];
                int hitsBefore = backend.PreloadHits;
                int rtAllocBefore = backend.RenderTextureAllocationCount;
                int rtHitBefore = backend.RenderTexturePoolHitCount;

                var switchSw = new Stopwatch();
                double swTickToMs = 1000.0 / Stopwatch.Frequency;

                for (int s = 0; s < switchCount; s++)
                {
                    hud.NotifyExplicitActivity("perf_baseline_switch");
                    yield return null;

                    long oldReq = backend.LastAttemptRequestId;
                    long switchGcBytes = 0;
                    switchSw.Restart();
                    long prevTicks = switchSw.ElapsedTicks;

                    if (s % 2 == 0)
                    {
                        player.NextVideo();
                    }
                    else
                    {
                        triggerPrevMethod.Invoke(player, null);
                    }

                    double firstMs = -1.0;
                    double worstFrameMs = 0.0;
                    do
                    {
                        yield return null;
                        long nowTicks = switchSw.ElapsedTicks;
                        double frameMs = (nowTicks - prevTicks) * swTickToMs;
                        if (frameMs > worstFrameMs) worstFrameMs = frameMs;
                        prevTicks = nowTicks;
                        if (rec.GcAllocBytes.Valid) switchGcBytes += Math.Max(0L, rec.GcAllocBytes.LastValue);

                        double elapsedMs = nowTicks * swTickToMs;
                        Assert.Less(elapsedMs, 10000.0, "Video switch stalled in Workload 4");

                        if (firstMs < 0.0 && backend.LastAttemptRequestId > oldReq && backend.HasRenderedFrameForCurrentVideo)
                        {
                            firstMs = elapsedMs;
                        }
                    } while (firstMs < 0.0 || screen.IsTransitionActive);

                    firstDisplayMs[s] = firstMs;
                    transitionCompleteMs[s] = switchSw.ElapsedTicks * swTickToMs;
                    switchMaxFrameMs[s] = worstFrameMs;
                    switchGcKb[s] = switchGcBytes / 1024.0;
                }

                yield return null;

                var wl4 = new WorkloadRecord
                {
                    Name = "RapidVideoSwitching",
                    Description = "8 alternating Next/Prev local video switches (9:16 <-> 16:9, first switch preload-warmed)",
                    SampleCount = switchCount
                };
                wl4.Add("first_display_ms_median", Percentile(firstDisplayMs, switchCount, 0.50), "ms");
                wl4.Add("first_display_ms_p95", Percentile(firstDisplayMs, switchCount, 0.95), "ms");
                wl4.Add("first_display_ms_max", MaxOf(firstDisplayMs, switchCount), "ms");
                wl4.Add("transition_complete_ms_median", Percentile(transitionCompleteMs, switchCount, 0.50), "ms");
                wl4.Add("transition_complete_ms_max", MaxOf(transitionCompleteMs, switchCount), "ms");
                wl4.Add("switch_max_frame_ms_median", Percentile(switchMaxFrameMs, switchCount, 0.50), "ms");
                wl4.Add("switch_max_frame_ms_max", MaxOf(switchMaxFrameMs, switchCount), "ms");
                wl4.Add("switch_gc_alloc_kb_median", Percentile(switchGcKb, switchCount, 0.50), "KB/switch");
                wl4.Add("switch_gc_alloc_kb_max", MaxOf(switchGcKb, switchCount), "KB/switch");
                wl4.Add("preload_hits", backend.PreloadHits - hitsBefore, "count");
                wl4.Add("rt_alloc_delta", backend.RenderTextureAllocationCount - rtAllocBefore, "count");
                wl4.Add("rt_pool_hit_delta", backend.RenderTexturePoolHitCount - rtHitBefore, "count");
                workloads.Add(wl4);

                // =========================================================================
                // Workload 5: EnvironmentSwitchAndRenderBudget (All 5 Scenes)
                // =========================================================================
                hud.RequestManualHide("perf_baseline_env", false);
                yield return new WaitForSecondsRealtime(0.35f);

                SpatialSceneId[] scenes =
                {
                    SpatialSceneId.PassthroughMR,
                    SpatialSceneId.WarmLounge,
                    SpatialSceneId.DuskLake,
                    SpatialSceneId.MoonlitClouds,
                    SpatialSceneId.Mars
                };

                var wl5 = new WorkloadRecord
                {
                    Name = "EnvironmentSwitchAndRenderBudget",
                    Description = "Cross-fade switching and 90-frame steady render geometry/memory budget across all 5 environments",
                    SampleCount = scenes.Length * 90
                };

                double worstEnvSwitchFrameMs = 0.0;
                double peakTotalAllocMb = 0.0;
                double peakGfxMb = 0.0;

                foreach (SpatialSceneId sceneId in scenes)
                {
                    string prefix = sceneId.ToString().ToLowerInvariant() + "_";
                    switchSw.Restart();
                    long prevTicks = switchSw.ElapsedTicks;

                    env.SelectUserScene(sceneId, persist: false);

                    // Measure frames during the 0.38s cross-fade transition (~0.50s window).
                    double fadeEnd = Time.realtimeSinceStartupAsDouble + 0.50;
                    while (Time.realtimeSinceStartupAsDouble < fadeEnd)
                    {
                        yield return null;
                        long nowTicks = switchSw.ElapsedTicks;
                        double fms = (nowTicks - prevTicks) * swTickToMs;
                        if (fms > worstEnvSwitchFrameMs) worstEnvSwitchFrameMs = fms;
                        prevTicks = nowTicks;
                    }

                    yield return SampleFrames(rec, buffers, warmupFrames: 20, measureFrames: 90);
                    wl5.Add(prefix + "wall_frame_ms_median", Percentile(buffers.WallFrameMs, 90, 0.50), "ms");
                    wl5.Add(prefix + "main_thread_ms_median", Percentile(buffers.MainThreadMs, 90, 0.50), "ms");
                    wl5.Add(prefix + "draw_calls_median", Percentile(buffers.DrawCalls, 90, 0.50), "calls");
                    wl5.Add(prefix + "setpass_calls_median", Percentile(buffers.SetPassCalls, 90, 0.50), "calls");
                    wl5.Add(prefix + "triangles_median", Percentile(buffers.Triangles, 90, 0.50), "tris");
                    wl5.Add(prefix + "vertices_median", Percentile(buffers.Vertices, 90, 0.50), "verts");
                    wl5.Add(prefix + "gc_alloc_bytes_median", Percentile(buffers.ProfilerGcBytes, 90, 0.50), "B/frame");

                    double allocMb = Profiler.GetTotalAllocatedMemoryLong() / (1024.0 * 1024.0);
                    double gfxMb = rec.GfxUsedMemory.Valid ? rec.GfxUsedMemory.LastValue / (1024.0 * 1024.0) : 0.0;
                    if (allocMb > peakTotalAllocMb) peakTotalAllocMb = allocMb;
                    if (gfxMb > peakGfxMb) peakGfxMb = gfxMb;
                }

                wl5.Add("env_switch_max_frame_ms", worstEnvSwitchFrameMs, "ms");
                wl5.Add("peak_total_allocated_memory_mb", peakTotalAllocMb, "MB");
                wl5.Add("peak_gfx_used_memory_mb", peakGfxMb, "MB");
                workloads.Add(wl5);

                // Write structured JSON report.
                string outPath = Environment.GetEnvironmentVariable("PHOTON_PERF_OUT");
                if (string.IsNullOrEmpty(outPath))
                {
                    outPath = Path.GetFullPath(Path.Combine(Application.dataPath, "../../artifacts/perf-baseline/run_01.json"));
                }
                int runIndex = 1;
                int.TryParse(Environment.GetEnvironmentVariable("PHOTON_PERF_RUN_INDEX"), out runIndex);
                if (runIndex <= 0) runIndex = 1;

                Directory.CreateDirectory(Path.GetDirectoryName(outPath));
                string json = SerializeReportJson(runIndex, workloads);
                File.WriteAllText(outPath, json, new UTF8Encoding(false));
                Debug.Log("[PerfBaseline] Wrote report to " + outPath);
            }
            finally
            {
                if (mainCam != null) mainCam.targetTexture = prevCamTarget;
                if (benchRt != null)
                {
                    benchRt.Release();
                    Object.Destroy(benchRt);
                }

                QualitySettings.vSyncCount = prevVSync;
                Application.targetFrameRate = prevTargetFps;
                Application.runInBackground = prevRunInBackground;

                if (savedActiveEnv < 0) PlayerPrefs.DeleteKey(activeEnvKey);
                else PlayerPrefs.SetInt(activeEnvKey, savedActiveEnv);
                if (savedLastVirtual < 0) PlayerPrefs.DeleteKey(lastVirtualKey);
                else PlayerPrefs.SetInt(lastVirtualKey, savedLastVirtual);
                PlayerPrefs.Save();
            }
        }
    }

    private static string EscapeJson(string s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        return s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", "\\r").Replace("\n", "\\n");
    }

    private static string SerializeReportJson(int runIndex, List<WorkloadRecord> workloads)
    {
        var inv = CultureInfo.InvariantCulture;
        var sb = new StringBuilder(8192);
        sb.AppendLine("{");
        sb.AppendFormat(inv, "  \"runIndex\": {0},\n", runIndex);
        sb.AppendFormat(inv, "  \"utcTimestamp\": \"{0}\",\n", EscapeJson(DateTime.UtcNow.ToString("O", inv)));
        sb.AppendFormat(inv, "  \"unityVersion\": \"{0}\",\n", EscapeJson(Application.unityVersion));
        sb.AppendFormat(inv, "  \"graphicsDeviceName\": \"{0}\",\n", EscapeJson(SystemInfo.graphicsDeviceName));
        sb.AppendFormat(inv, "  \"graphicsDeviceType\": \"{0}\",\n", EscapeJson(SystemInfo.graphicsDeviceType.ToString()));
        sb.AppendFormat(inv, "  \"screenWidth\": {0},\n", RenderWidth);
        sb.AppendFormat(inv, "  \"screenHeight\": {0},\n", RenderHeight);
        sb.AppendFormat(inv, "  \"renderMsaa\": {0},\n", RenderMsaa);
        sb.AppendFormat(inv, "  \"vSyncCount\": {0},\n", QualitySettings.vSyncCount);
        sb.AppendFormat(inv, "  \"targetFrameRate\": {0},\n", Application.targetFrameRate);
        sb.AppendFormat(inv, "  \"isBatchMode\": {0},\n", Application.isBatchMode ? "true" : "false");
        sb.AppendLine("  \"workloads\": [");
        for (int w = 0; w < workloads.Count; w++)
        {
            WorkloadRecord wl = workloads[w];
            sb.AppendLine("    {");
            sb.AppendFormat(inv, "      \"name\": \"{0}\",\n", EscapeJson(wl.Name));
            sb.AppendFormat(inv, "      \"description\": \"{0}\",\n", EscapeJson(wl.Description));
            sb.AppendFormat(inv, "      \"sampleCount\": {0},\n", wl.SampleCount);
            sb.AppendLine("      \"metrics\": [");
            for (int m = 0; m < wl.Metrics.Count; m++)
            {
                MetricEntry me = wl.Metrics[m];
                double val = double.IsNaN(me.Value) || double.IsInfinity(me.Value) ? 0.0 : me.Value;
                sb.AppendFormat(inv, "        {{ \"key\": \"{0}\", \"unit\": \"{1}\", \"value\": {2:F4} }}{3}\n",
                    EscapeJson(me.Key), EscapeJson(me.Unit), val, m + 1 < wl.Metrics.Count ? "," : "");
            }
            sb.AppendLine("      ]");
            sb.AppendFormat(inv, "    }}{0}\n", w + 1 < workloads.Count ? "," : "");
        }
        sb.AppendLine("  ]");
        sb.AppendLine("}");
        return sb.ToString();
    }
}
#endif
