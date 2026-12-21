using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using NUnit.Framework;
using PhotonVR.Rendering;
using PhotonVR.Rendering.LayerSettings;
using UnityEngine;

namespace PhotonVR.Tests.Rendering
{
    [TestFixture]
    public sealed class VideoCompositionLayerTests
    {
        private sealed class FakeCompositionLayerBackend : IVideoCompositionLayerBackend
        {
            public bool IsSupportedOnPlatform { get; set; } = true;
            public bool IsXrSessionRunning { get; set; } = true;
            public bool IsProviderStarted { get; set; } = true;
            public bool IsCylinderSupported { get; set; } = true;
            public bool IsAndroidSurfaceSupported { get; set; } = true;
            public bool SuperSamplingEnabled { get; set; } = true;
            public bool SharpeningEnabled { get; set; } = true;
            public bool SuperSamplingActive => IsComponentEnabled && SuperSamplingEnabled;
            public bool SharpeningActive => IsComponentEnabled && SharpeningEnabled;
            public bool IsComponentEnabled { get; private set; }
            public bool ForceHeadsetDisplayed { get; set; } = true;
            public bool IsHeadsetDisplayed
            {
                get
                {
                    if (!IsComponentEnabled || !IsSupportedOnPlatform || !IsXrSessionRunning || !IsProviderStarted || !ForceHeadsetDisplayed)
                    {
                        return false;
                    }
                    return CurrentSourceKind == VideoLayerSourceKind.AndroidSurface
                        ? AcquiredSurfaceHandle != IntPtr.Zero
                        : BoundTexture != null;
                }
            }

            public VideoLayerShape CurrentShape { get; private set; } = VideoLayerShape.Quad;
            public VideoLayerSourceKind CurrentSourceKind { get; private set; } = VideoLayerSourceKind.LocalTexture;
            public int CurrentOrder { get; private set; } = -1;
            public int DetectedPassthroughOrder { get; set; } = -2;
            public Texture BoundTexture { get; private set; }
            public Vector2 ConfiguredAndroidSurfaceResolution { get; private set; }

            public bool FailCreate { get; set; }
            public string CreateFailReason { get; set; } = "mock_create_error";
            public bool FailOrderConfig { get; set; }
            public string OrderFailReason { get; set; } = VideoCompositionFallbackReasons.LayerOrderBehindPassthrough;
            public int AssignedOrderOnSuccess { get; set; } = -1;

            public IntPtr NextAndroidSurfaceHandle { get; set; } = new IntPtr(0x12345);
            public int SurfaceReadyOnPollAttempt { get; set; } = 1;
            public IntPtr AcquiredSurfaceHandle { get; private set; }
            public int AcquireSurfacePollCount { get; private set; }

            public int EnsureCreatedCallCount { get; private set; }
            public int ConfigureOrderCallCount { get; private set; }
            public int UnbindCount { get; private set; }
            public int DestroyHostCount { get; private set; }
            public int InvalidateCount { get; private set; }
            public bool Disposed { get; private set; }
            public Vector3 LastPosition { get; private set; }
            public Quaternion LastRotation { get; private set; }
            public Vector2 LastSizeMeters { get; private set; }
            public VideoCylinderParams LastCylinderParams { get; private set; }
            public List<string> TraceLog { get; } = new List<string>();

            public event Action SessionLost;
            public event Action SessionRestored;

            public bool TryEnsureCreated(
                VideoLayerShape shape,
                VideoLayerSourceKind sourceKind,
                Vector2 androidSurfaceResolution,
                out string failureReason)
            {
                EnsureCreatedCallCount++;
                if (FailCreate)
                {
                    failureReason = CreateFailReason;
                    return false;
                }
                if (CurrentShape != shape || CurrentSourceKind != sourceKind ||
                    (sourceKind == VideoLayerSourceKind.AndroidSurface && ConfiguredAndroidSurfaceResolution != androidSurfaceResolution))
                {
                    AcquiredSurfaceHandle = IntPtr.Zero;
                    AcquireSurfacePollCount = 0;
                }
                CurrentShape = shape;
                CurrentSourceKind = sourceKind;
                ConfiguredAndroidSurfaceResolution = sourceKind == VideoLayerSourceKind.AndroidSurface ? androidSurfaceResolution : Vector2.zero;
                failureReason = "";
                return true;
            }

            public bool TryConfigureOrderAndBlend(bool isVirtualEnvironment, out int assignedOrder, out int passthroughOrder, out string failureReason)
            {
                ConfigureOrderCallCount++;
                passthroughOrder = DetectedPassthroughOrder;
                if (FailOrderConfig)
                {
                    assignedOrder = 0;
                    failureReason = OrderFailReason;
                    return false;
                }
                assignedOrder = AssignedOrderOnSuccess;
                CurrentOrder = assignedOrder;
                failureReason = "";
                return true;
            }

            public void SetQuadPoseAndSize(Vector3 worldPosition, Quaternion worldRotation, Vector2 sizeMeters)
            {
                LastPosition = worldPosition;
                LastRotation = worldRotation;
                LastSizeMeters = sizeMeters;
            }

            public void SetCylinderGeometry(in VideoCylinderParams cylinderParams)
            {
                LastCylinderParams = cylinderParams;
                LastPosition = cylinderParams.AxisWorldPosition;
                LastRotation = cylinderParams.AxisWorldRotation;
            }

            public void SetTexture(Texture texture)
            {
                BoundTexture = texture;
            }

            public bool TryAcquireAndroidSurface(out IntPtr surfaceHandle)
            {
                AcquireSurfacePollCount++;
                TraceLog.Add("poll_surface:" + AcquireSurfacePollCount);
                if (NextAndroidSurfaceHandle != IntPtr.Zero && AcquireSurfacePollCount >= SurfaceReadyOnPollAttempt)
                {
                    AcquiredSurfaceHandle = NextAndroidSurfaceHandle;
                    surfaceHandle = AcquiredSurfaceHandle;
                    return true;
                }
                surfaceHandle = IntPtr.Zero;
                return false;
            }

            public void SetEnabled(bool enabled)
            {
                if (IsComponentEnabled != enabled)
                {
                    TraceLog.Add(enabled ? "layer_enable" : "layer_disable");
                }
                IsComponentEnabled = enabled;
                if (!enabled && CurrentSourceKind == VideoLayerSourceKind.AndroidSurface)
                {
                    AcquiredSurfaceHandle = IntPtr.Zero;
                }
            }

            public void UnbindTexture()
            {
                UnbindCount++;
                BoundTexture = null;
                AcquiredSurfaceHandle = IntPtr.Zero;
            }

            public void DestroyLayerHost()
            {
                DestroyHostCount++;
                TraceLog.Add("destroy_host");
                IsComponentEnabled = false;
                BoundTexture = null;
                AcquiredSurfaceHandle = IntPtr.Zero;
                ConfiguredAndroidSurfaceResolution = Vector2.zero;
            }

            public void InvalidateSession()
            {
                InvalidateCount++;
                IsComponentEnabled = false;
                BoundTexture = null;
                AcquiredSurfaceHandle = IntPtr.Zero;
            }

            public void RaiseSessionLost()
            {
                IsProviderStarted = false;
                SessionLost?.Invoke();
            }

            public void RaiseSessionRestored()
            {
                IsProviderStarted = true;
                SessionRestored?.Invoke();
            }

            public void Dispose()
            {
                Disposed = true;
                IsComponentEnabled = false;
                BoundTexture = null;
                AcquiredSurfaceHandle = IntPtr.Zero;
            }
        }

        private sealed class FakeBlitPass : IVideoIntermediateBlitPass
        {
            private RenderTexture _rt;
            public RenderTexture OutputTexture => _rt;
            public int OutputWidth => _rt != null ? _rt.width : 0;
            public int OutputHeight => _rt != null ? _rt.height : 0;
            public long TotalBlitCount { get; private set; }
            public float LastBlitMs { get; private set; } = 0.25f;
            public bool FailBlit { get; set; }
            public VideoVisualParams LastParams { get; private set; }
            public Texture LastSource { get; private set; }
            public bool Disposed { get; private set; }

            public bool TryBlit(Texture source, in VideoVisualParams visualParams, out string failureReason)
            {
                if (FailBlit)
                {
                    failureReason = "mock_blit_fail";
                    return false;
                }
                VideoIntermediateBlitPass.ComputeOrientedDimensions(source.width, source.height, visualParams.RotationDeg, out int w, out int h);
                if (_rt == null || _rt.width != w || _rt.height != h)
                {
                    ReleaseRt();
                    _rt = new RenderTexture(w, h, 0, RenderTextureFormat.ARGB32);
                }
                LastSource = source;
                LastParams = visualParams;
                TotalBlitCount++;
                failureReason = "";
                return true;
            }

            public void ClearOutput() { }

            public void Dispose()
            {
                Disposed = true;
                ReleaseRt();
            }

            private void ReleaseRt()
            {
                if (_rt != null)
                {
                    UnityEngine.Object.DestroyImmediate(_rt);
                    _rt = null;
                }
            }
        }

        private sealed class FakeSurfacePresenter : IVideoSurfacePresenter
        {
            public enum SurfaceState { OriginalCompatible, HiddenForUnderlay, PunchThroughMask }
            public SurfaceState State { get; private set; } = SurfaceState.OriginalCompatible;
            public int RestoreOriginalCallCount { get; private set; }
            public bool FailPunchThrough { get; set; }
            public VideoVisualParams LastPunchParams { get; private set; }

            public void SetCompatibleMesh()
            {
                State = SurfaceState.OriginalCompatible;
            }

            public void SetHiddenForUnderlay()
            {
                State = SurfaceState.HiddenForUnderlay;
            }

            public bool TrySetPunchThroughMask(in VideoVisualParams visualParams, out string failureReason)
            {
                if (FailPunchThrough)
                {
                    failureReason = "missing_punch_shader";
                    return false;
                }
                LastPunchParams = visualParams;
                State = SurfaceState.PunchThroughMask;
                failureReason = "";
                return true;
            }

            public void RestoreOriginal()
            {
                RestoreOriginalCallCount++;
                State = SurfaceState.OriginalCompatible;
            }
        }

        private readonly List<UnityEngine.Object> _createdUnityObjects = new List<UnityEngine.Object>();

        private RenderTexture CreateDummyRt(int w, int h, string name = "DummyVideoRT")
        {
            var rt = new RenderTexture(w, h, 0, RenderTextureFormat.ARGB32) { name = name };
            _createdUnityObjects.Add(rt);
            return rt;
        }

        private static VideoPoseMetrics DefaultPose(float curvatureDeg = 0f, float targetCurvatureDeg = 0f)
        {
            return new VideoPoseMetrics
            {
                WorldPosition = new Vector3(0f, 1.5f, 2.2f),
                WorldRotation = Quaternion.identity,
                SizeMeters = new Vector2(0.76f, 1.35f),
                CurvatureDegrees = curvatureDeg,
                TargetCurvatureDegrees = targetCurvatureDeg
            };
        }

        [TearDown]
        public void TearDown()
        {
            for (int i = 0; i < _createdUnityObjects.Count; i++)
            {
                if (_createdUnityObjects[i] != null)
                {
                    UnityEngine.Object.DestroyImmediate(_createdUnityObjects[i]);
                }
            }
            _createdUnityObjects.Clear();
        }

        [Test]
        public void DefaultMode_IsCompatible_ZeroBlits_ZeroLayerCreation()
        {
            var backend = new FakeCompositionLayerBackend();
            var blit = new FakeBlitPass();
            var presenter = new FakeSurfacePresenter();
            using var sm = new VideoCompositionStateMachine(backend, blit, presenter);

            var rt = CreateDummyRt(1080, 1920);
            sm.NotifySwitchStarted(1, isLive: false);
            sm.NotifyRenderTextureChanged(rt);
            sm.NotifyFirstFrameReady(1, rt);
            sm.EvaluateAndSync(DefaultPose(), VideoVisualParams.CreateDefault());

            Assert.AreEqual(VideoDisplayMode.Compatible, sm.RequestedMode);
            Assert.IsFalse(sm.CylinderExperimentalEnabled);
            Assert.IsFalse(sm.LiveDirectSurfaceEnabled);
            Assert.IsFalse(sm.IsLayerActive);
            Assert.AreEqual(0, backend.EnsureCreatedCallCount);
            Assert.AreEqual(0, blit.TotalBlitCount);
            Assert.AreEqual(FakeSurfacePresenter.SurfaceState.OriginalCompatible, presenter.State);
            Assert.IsTrue(sm.CurrentSnapshot.FirstFrameArrived);
            Assert.IsFalse(sm.CurrentSnapshot.ComponentEnabled);
            Assert.IsFalse(sm.CurrentSnapshot.HeadsetDisplayed);
        }

        [Test]
        public void LayerCreationFailure_RestoresOriginalImmediately_LogsOnce_NoPerFrameRetry()
        {
            var backend = new FakeCompositionLayerBackend { FailCreate = true, CreateFailReason = "swapchain_denied" };
            var blit = new FakeBlitPass();
            var presenter = new FakeSurfacePresenter();
            var logs = new List<string>();
            using var sm = new VideoCompositionStateMachine(backend, blit, presenter, logs.Add);

            var rt = CreateDummyRt(1080, 1920);
            sm.SetDisplayMode(VideoDisplayMode.CompositionLayerExperimental);
            sm.NotifySwitchStarted(1, isLive: false);
            sm.NotifyRenderTextureChanged(rt);
            sm.NotifyFirstFrameReady(1, rt);

            for (int i = 0; i < 10; i++)
            {
                sm.EvaluateAndSync(DefaultPose(), VideoVisualParams.CreateDefault());
            }

            Assert.AreEqual(1, backend.EnsureCreatedCallCount, "Must NOT retry layer creation every frame after failure");
            Assert.AreEqual(1, logs.Count, "Failure reason must be logged once, not spammed per frame");
            Assert.IsFalse(sm.IsLayerActive);
            Assert.IsTrue(sm.LayerCreationFailed);
            Assert.AreEqual(FakeSurfacePresenter.SurfaceState.OriginalCompatible, presenter.State);
            Assert.IsTrue(sm.FallbackReason.StartsWith(VideoCompositionFallbackReasons.LayerCreationFailedPrefix, StringComparison.Ordinal));

            sm.ResetToDefault();
            Assert.AreEqual(VideoDisplayMode.Compatible, sm.RequestedMode);
            Assert.IsFalse(sm.LayerCreationFailed);
            backend.FailCreate = false;
            sm.SetDisplayMode(VideoDisplayMode.CompositionLayerExperimental);
            sm.EvaluateAndSync(DefaultPose(), VideoVisualParams.CreateDefault());
            Assert.IsTrue(sm.IsLayerActive);
            Assert.AreEqual(2, backend.EnsureCreatedCallCount);
        }

        [Test]
        public void LayerOrderConflict_BehindPassthroughOrAboveScene_FallsBackWithExplicitReason()
        {
            var backend = new FakeCompositionLayerBackend
            {
                FailOrderConfig = true,
                OrderFailReason = VideoCompositionFallbackReasons.LayerOrderBehindPassthrough
            };
            var blit = new FakeBlitPass();
            var presenter = new FakeSurfacePresenter();
            var logs = new List<string>();
            using var sm = new VideoCompositionStateMachine(backend, blit, presenter, logs.Add);

            var rt = CreateDummyRt(1080, 1920);
            sm.SetDisplayMode(VideoDisplayMode.CompositionLayerExperimental);
            sm.NotifySwitchStarted(1, isLive: false);
            sm.NotifyFirstFrameReady(1, rt);
            sm.EvaluateAndSync(DefaultPose(), VideoVisualParams.CreateDefault());

            Assert.IsFalse(sm.IsLayerActive);
            Assert.AreEqual(VideoCompositionFallbackReasons.LayerOrderBehindPassthrough, sm.FallbackReason);
            Assert.AreEqual(FakeSurfacePresenter.SurfaceState.OriginalCompatible, presenter.State);
            Assert.AreEqual(1, logs.Count);

            for (int i = 0; i < 8; i++)
            {
                sm.EvaluateAndSync(DefaultPose(), VideoVisualParams.CreateDefault());
            }
            Assert.AreEqual(9, backend.ConfigureOrderCallCount, "MR order failures must recover without a scene change");
            Assert.AreEqual(1, logs.Count);

            backend.FailOrderConfig = false;
            var ctx = VideoCompositionContext.CreateDefault();
            ctx.IsVirtualEnvironment = true;
            sm.UpdateContext(ctx);
            sm.EvaluateAndSync(DefaultPose(), VideoVisualParams.CreateDefault());
            Assert.AreEqual(10, backend.ConfigureOrderCallCount);
            Assert.IsTrue(sm.IsLayerActive);
            sm.EvaluateAndSync(DefaultPose(), VideoVisualParams.CreateDefault());
            Assert.AreEqual(10, backend.ConfigureOrderCallCount, "Virtual scene configuration stays cached");
        }

        [Test]
        public void VirtualToMr_LateConflictingPassthrough_RequiresVerifiedOrderEveryFrame()
        {
            var backend = new FakeCompositionLayerBackend { DetectedPassthroughOrder = 0 };
            var presenter = new FakeSurfacePresenter();
            using var sm = new VideoCompositionStateMachine(backend, new FakeBlitPass(), presenter, _ => { });
            var ctx = VideoCompositionContext.CreateDefault();
            ctx.IsVirtualEnvironment = true;
            sm.UpdateContext(ctx);
            sm.SetDisplayMode(VideoDisplayMode.CompositionLayerExperimental);
            sm.NotifySwitchStarted(1, false);
            sm.NotifyFirstFrameReady(1, CreateDummyRt(64, 64));
            var pose = DefaultPose();
            var visual = VideoVisualParams.CreateDefault();
            sm.EvaluateAndSync(pose, visual);
            Assert.AreEqual(FakeSurfacePresenter.SurfaceState.PunchThroughMask, presenter.State);
            ctx.IsVirtualEnvironment = false;
            sm.UpdateContext(ctx);
            Assert.AreEqual(FakeSurfacePresenter.SurfaceState.OriginalCompatible, presenter.State);
            // Even if the provider claims success, absence or an equal order is unsafe.
            for (int frame = 0; frame <= 2; frame++)
            {
                backend.DetectedPassthroughOrder = frame < 2 ? 0 : -1;
                sm.EvaluateAndSync(pose, visual);
                Assert.IsFalse(sm.IsLayerActive);
                Assert.IsFalse(backend.IsComponentEnabled);
                Assert.AreEqual(FakeSurfacePresenter.SurfaceState.OriginalCompatible, presenter.State);
                Assert.AreEqual(frame < 2 ? VideoCompositionFallbackReasons.PassthroughPending :
                    VideoCompositionFallbackReasons.LayerOrderBehindPassthrough, sm.FallbackReason);
            }
            foreach (int order in new[] {-2, 0, -3, -1, -2})
            {
                backend.DetectedPassthroughOrder = order;
                sm.EvaluateAndSync(pose, visual);
                Assert.AreEqual(order < -1, sm.IsLayerActive);
                Assert.AreEqual(order < -1 ? FakeSurfacePresenter.SurfaceState.HiddenForUnderlay :
                    FakeSurfacePresenter.SurfaceState.OriginalCompatible, presenter.State);
            }
            backend.AssignedOrderOnSuccess = 0;
            sm.EvaluateAndSync(pose, visual);
            Assert.IsFalse(sm.IsLayerActive);
            Assert.AreEqual(VideoCompositionFallbackReasons.LayerOrderAboveScene, sm.FallbackReason);
        }

        [Test]
        public void LiveDirect_MissingMrOrder_DoesNotAcquireOrHide_AndLossInvalidatesOnce()
        {
            var backend = new FakeCompositionLayerBackend { IsAndroidSurfaceSupported = true, DetectedPassthroughOrder = 0 };
            var presenter = new FakeSurfacePresenter();
            using var sm = new VideoCompositionStateMachine(backend, new FakeBlitPass(), presenter, _ => { });
            var ctx = VideoCompositionContext.CreateDefault();
            ctx.IsLivePlayback = true;
            sm.UpdateContext(ctx);
            sm.SetDisplayMode(VideoDisplayMode.CompositionLayerExperimental);
            sm.SetLiveDirectSurfaceEnabled(true);
            sm.NotifySwitchStarted(1, true);
            sm.NotifyLiveGeometry(1, 720, 1280);
            int invalidations = 0;
            sm.AndroidSurfaceInvalidating += _ => invalidations++;
            void Tick() => sm.EvaluateAndSync(DefaultPose(), VideoVisualParams.CreateDefault(), .1f);
            Tick(); Tick();
            Assert.Zero(backend.AcquireSurfacePollCount);
            Assert.AreEqual(FakeSurfacePresenter.SurfaceState.OriginalCompatible, presenter.State);
            backend.DetectedPassthroughOrder = -2;
            Tick(); Tick();
            sm.NotifyLiveDirectFirstFrameReady(1, sm.ActiveAndroidSurfaceGeneration);
            Tick();
            Assert.IsTrue(sm.IsLayerActive);
            backend.DetectedPassthroughOrder = 0;
            Tick(); Tick();
            Assert.AreEqual(1, invalidations);
            Assert.IsFalse(sm.IsLayerActive);
            Assert.AreEqual(FakeSurfacePresenter.SurfaceState.OriginalCompatible, presenter.State);
        }

        [Test]
        public void TexturePoolReuse_HoldsLayerOffUntilCurrentRequestFirstFrameArrives_AndUnbindsOnTextureChange()
        {
            var backend = new FakeCompositionLayerBackend();
            var blit = new FakeBlitPass();
            var presenter = new FakeSurfacePresenter();
            using var sm = new VideoCompositionStateMachine(backend, blit, presenter);

            var pooledRt = CreateDummyRt(1080, 1920, "PooledRT_1080x1920");
            sm.SetDisplayMode(VideoDisplayMode.CompositionLayerExperimental);
            sm.NotifySwitchStarted(10, isLive: false);
            sm.NotifyRenderTextureChanged(pooledRt);
            sm.NotifyFirstFrameReady(10, pooledRt);
            sm.EvaluateAndSync(DefaultPose(), VideoVisualParams.CreateDefault());
            Assert.IsTrue(sm.IsLayerActive);
            Assert.IsNotNull(backend.BoundTexture);

            sm.NotifySwitchStarted(11, isLive: false);
            Assert.IsFalse(sm.IsLayerActive);
            Assert.AreEqual(FakeSurfacePresenter.SurfaceState.OriginalCompatible, presenter.State);

            sm.EvaluateAndSync(DefaultPose(), VideoVisualParams.CreateDefault());
            Assert.IsFalse(sm.IsLayerActive);
            Assert.AreEqual(VideoCompositionFallbackReasons.WaitingFirstFrame, sm.FallbackReason);
            Assert.IsFalse(sm.CurrentSnapshot.FirstFrameArrived);

            sm.NotifyFirstFrameReady(11, pooledRt);
            sm.EvaluateAndSync(DefaultPose(), VideoVisualParams.CreateDefault());
            Assert.IsTrue(sm.IsLayerActive);
            Assert.AreEqual(11, sm.CurrentSnapshot.ActiveRequestId);

            int unbindBefore = backend.UnbindCount;
            var landscapeRt = CreateDummyRt(1920, 1080, "PooledRT_1920x1080");
            sm.NotifyRenderTextureChanged(landscapeRt);
            Assert.Greater(backend.UnbindCount, unbindBefore);
            Assert.IsNull(backend.BoundTexture);
            Assert.AreEqual(FakeSurfacePresenter.SurfaceState.OriginalCompatible, presenter.State);
        }

        [Test]
        public void StaleLateFirstFrame_FromSupersededRequest_IsRejected()
        {
            var backend = new FakeCompositionLayerBackend();
            var blit = new FakeBlitPass();
            var presenter = new FakeSurfacePresenter();
            using var sm = new VideoCompositionStateMachine(backend, blit, presenter);

            var rt = CreateDummyRt(1080, 1920);
            sm.SetDisplayMode(VideoDisplayMode.CompositionLayerExperimental);
            sm.NotifySwitchStarted(100, isLive: false);
            sm.NotifyRenderTextureChanged(rt);
            sm.NotifySwitchStarted(101, isLive: false);

            sm.NotifyFirstFrameReady(100, rt);
            sm.EvaluateAndSync(DefaultPose(), VideoVisualParams.CreateDefault());

            Assert.IsFalse(sm.IsLayerActive);
            Assert.IsFalse(sm.CurrentSnapshot.FirstFrameArrived);
            Assert.IsFalse(sm.CurrentSnapshot.ComponentEnabled);
            Assert.IsFalse(sm.CurrentSnapshot.HeadsetDisplayed);
            Assert.AreEqual(VideoCompositionFallbackReasons.WaitingFirstFrame, sm.FallbackReason);

            sm.NotifyFirstFrameReady(101, rt);
            sm.EvaluateAndSync(DefaultPose(), VideoVisualParams.CreateDefault());
            Assert.IsTrue(sm.IsLayerActive);
            Assert.IsTrue(sm.CurrentSnapshot.FirstFrameArrived);
            Assert.IsTrue(sm.CurrentSnapshot.ComponentEnabled);
            Assert.IsTrue(sm.CurrentSnapshot.HeadsetDisplayed);
        }

        [Test]
        public void SwipePreviewAndCancel_YieldsImmediatelyBeforeRelease_AndRestoresOnCancel()
        {
            var backend = new FakeCompositionLayerBackend();
            var blit = new FakeBlitPass();
            var presenter = new FakeSurfacePresenter();
            using var sm = new VideoCompositionStateMachine(backend, blit, presenter);

            var rt = CreateDummyRt(1080, 1920);
            sm.SetDisplayMode(VideoDisplayMode.CompositionLayerExperimental);
            sm.NotifySwitchStarted(1, isLive: false);
            sm.NotifyFirstFrameReady(1, rt);
            sm.EvaluateAndSync(DefaultPose(), VideoVisualParams.CreateDefault());
            Assert.IsTrue(sm.IsLayerActive);

            sm.NotifySwipePreviewChanged(true);
            Assert.IsFalse(sm.IsLayerActive, "Must yield immediately on swipe preview start before release");
            Assert.IsFalse(backend.IsComponentEnabled);
            Assert.AreEqual(FakeSurfacePresenter.SurfaceState.OriginalCompatible, presenter.State);
            Assert.AreEqual(VideoCompositionFallbackReasons.SwipePreviewActive, sm.FallbackReason);

            sm.NotifySwipePreviewChanged(false);
            sm.EvaluateAndSync(DefaultPose(), VideoVisualParams.CreateDefault());
            Assert.IsTrue(sm.IsLayerActive, "Must restore composition layer after preview cancel");
            Assert.AreEqual(VideoCompositionFallbackReasons.None, sm.FallbackReason);
        }

        [Test]
        public void SwitchTransition_WaitsForBothFirstFrameAndTransitionEnd_BeforeRestoringLayer()
        {
            var backend = new FakeCompositionLayerBackend();
            var blit = new FakeBlitPass();
            var presenter = new FakeSurfacePresenter();
            using var sm = new VideoCompositionStateMachine(backend, blit, presenter);

            var rt = CreateDummyRt(1080, 1920);
            sm.SetDisplayMode(VideoDisplayMode.CompositionLayerExperimental);
            sm.NotifySwitchStarted(1, isLive: false);
            sm.NotifyFirstFrameReady(1, rt);
            sm.EvaluateAndSync(DefaultPose(), VideoVisualParams.CreateDefault());
            Assert.IsTrue(sm.IsLayerActive);

            sm.NotifySwipePreviewChanged(true);
            var ctx = VideoCompositionContext.CreateDefault();
            ctx.IsSwipePreviewActive = false;
            ctx.IsTransitionActive = true;
            sm.UpdateContext(ctx);
            sm.NotifySwitchStarted(2, isLive: false);

            sm.NotifyFirstFrameReady(2, rt);
            sm.EvaluateAndSync(DefaultPose(), VideoVisualParams.CreateDefault());
            Assert.IsFalse(sm.IsLayerActive);
            Assert.AreEqual(VideoCompositionFallbackReasons.SwitchTransitionActive, sm.FallbackReason);

            ctx.IsTransitionActive = false;
            sm.UpdateContext(ctx);
            sm.EvaluateAndSync(DefaultPose(), VideoVisualParams.CreateDefault());
            Assert.IsTrue(sm.IsLayerActive);
            Assert.AreEqual(VideoCompositionFallbackReasons.None, sm.FallbackReason);
        }

        [Test]
        public void HudOcclusionVirtualEnvAndCurvedConflicts_FallBackBeforeStateAndRecordReasons()
        {
            var backend = new FakeCompositionLayerBackend();
            var blit = new FakeBlitPass();
            var presenter = new FakeSurfacePresenter();
            using var sm = new VideoCompositionStateMachine(backend, blit, presenter);

            var rt = CreateDummyRt(1080, 1920);
            sm.SetDisplayMode(VideoDisplayMode.CompositionLayerExperimental);
            sm.NotifySwitchStarted(1, isLive: false);
            sm.NotifyFirstFrameReady(1, rt);

            var ctx = VideoCompositionContext.CreateDefault();
            ctx.HudVisible = true;
            ctx.IsVirtualEnvironment = false;
            sm.UpdateContext(ctx);
            sm.EvaluateAndSync(DefaultPose(), VideoVisualParams.CreateDefault());
            Assert.IsTrue(sm.IsLayerActive);
            Assert.IsTrue(blit.LastParams.BakeAlphaMask);
            Assert.AreEqual(FakeSurfacePresenter.SurfaceState.HiddenForUnderlay, presenter.State);

            ctx.OverlayOrModalOpen = true;
            sm.UpdateContext(ctx);
            Assert.IsFalse(sm.IsLayerActive);
            Assert.AreEqual(VideoCompositionFallbackReasons.ModalOverlayConflict, sm.FallbackReason);
            Assert.AreEqual(FakeSurfacePresenter.SurfaceState.OriginalCompatible, presenter.State);

            ctx.OverlayOrModalOpen = false;
            ctx.HudVisible = false;
            ctx.IsVirtualEnvironment = true;
            sm.UpdateContext(ctx);
            sm.EvaluateAndSync(DefaultPose(), VideoVisualParams.CreateDefault());
            Assert.IsTrue(sm.IsLayerActive);
            Assert.IsFalse(blit.LastParams.BakeAlphaMask);
            Assert.IsTrue(sm.CurrentSnapshot.UsesPunchThrough);
            Assert.AreEqual(FakeSurfacePresenter.SurfaceState.PunchThroughMask, presenter.State);

            // Virtual Environment + non-modal HUD bars (outside screen rect) + TMP_SDF Danmaku (Blend One OneMinusSrcAlpha, Queue 3000 > PunchThrough 2950)
            // MUST stay active on OpenXR Quad with punch-through!
            ctx.HudVisible = true;
            ctx.DanmakuVisible = true;
            sm.UpdateContext(ctx);
            sm.EvaluateAndSync(DefaultPose(), VideoVisualParams.CreateDefault());
            Assert.IsTrue(sm.IsLayerActive, "Virtual Env + non-modal HUD + TMP_SDF Danmaku should stay active via punch-through");
            Assert.IsTrue(sm.CurrentSnapshot.UsesPunchThrough);
            Assert.AreEqual(FakeSurfacePresenter.SurfaceState.PunchThroughMask, presenter.State);

            // Virtual Environment + overlapping modal/overlay -> MUST still fall back for frosted glass protection!
            ctx.OverlayOrModalOpen = true;
            sm.UpdateContext(ctx);
            Assert.IsFalse(sm.IsLayerActive);
            Assert.AreEqual(VideoCompositionFallbackReasons.ModalOverlayConflict, sm.FallbackReason);

            ctx.OverlayOrModalOpen = false;
            ctx.HudVisible = false;
            ctx.DanmakuVisible = false;
            ctx.IsCurved = true;
            sm.UpdateContext(ctx);
            sm.EvaluateAndSync(DefaultPose(26f, 26f), VideoVisualParams.CreateDefault());
            Assert.IsFalse(sm.IsLayerActive);
            Assert.AreEqual(VideoCompositionFallbackReasons.CurvedScreenPlanarOnly, sm.FallbackReason);
        }

        [TestCase(true, false)]
        [TestCase(false, true)]
        [TestCase(true, true)]
        public void PanoramaAndStereoTemporarilyYieldUnderlay(bool panorama, bool stereo)
        {
            var backend = new FakeCompositionLayerBackend();
            using var sm = new VideoCompositionStateMachine(backend, new FakeBlitPass(), new FakeSurfacePresenter());
            sm.SetDisplayMode(VideoDisplayMode.CompositionLayerExperimental);
            sm.NotifySwitchStarted(1, isLive: false);
            sm.NotifyFirstFrameReady(1, CreateDummyRt(1920,1080));
            sm.EvaluateAndSync(DefaultPose(), VideoVisualParams.CreateDefault());
            Assert.IsTrue(sm.IsLayerActive);
            var ctx = VideoCompositionContext.CreateDefault();
            ctx.IsPanorama = panorama; ctx.IsStereoVideo = stereo;
            sm.UpdateContext(ctx);
            sm.EvaluateAndSync(DefaultPose(), VideoVisualParams.CreateDefault());
            Assert.AreEqual(VideoRenderPath.CompatibleMesh, sm.CurrentSnapshot.ActivePath);
            Assert.IsFalse(sm.CurrentSnapshot.LayerCreationFailed);
            Assert.AreEqual(panorama ? VideoCompositionFallbackReasons.Panorama : VideoCompositionFallbackReasons.StereoVideo, sm.CurrentSnapshot.FallbackReason);
            sm.UpdateContext(VideoCompositionContext.CreateDefault());
            sm.EvaluateAndSync(DefaultPose(), VideoVisualParams.CreateDefault());
            Assert.IsTrue(sm.IsLayerActive);
        }

        [Test]
        public void PauseRetainsFrame_SkipsRedundantBlits_StillUpdatesBrightnessAndFeatherWhilePaused()
        {
            var backend = new FakeCompositionLayerBackend();
            var blit = new FakeBlitPass();
            var presenter = new FakeSurfacePresenter();
            using var sm = new VideoCompositionStateMachine(backend, blit, presenter);

            var rt = CreateDummyRt(1080, 1920);
            sm.SetDisplayMode(VideoDisplayMode.CompositionLayerExperimental);
            sm.NotifySwitchStarted(1, isLive: false);
            sm.NotifyFirstFrameReady(1, rt);

            var visual = VideoVisualParams.CreateDefault();
            sm.EvaluateAndSync(DefaultPose(), visual);
            Assert.AreEqual(1, blit.TotalBlitCount);

            sm.NotifyPlaybackPaused(true);
            for (int i = 0; i < 5; i++)
            {
                sm.EvaluateAndSync(DefaultPose(), visual);
            }
            Assert.IsTrue(sm.IsLayerActive);
            Assert.AreEqual(1, blit.TotalBlitCount);
            Assert.AreEqual(5, sm.CurrentSnapshot.SkippedBlitCount);

            visual.Brightness = 0.75f;
            sm.EvaluateAndSync(DefaultPose(), visual);
            Assert.AreEqual(2, blit.TotalBlitCount);

            visual.PhotonImmersive = 0.5f;
            sm.EvaluateAndSync(DefaultPose(), visual);
            Assert.AreEqual(3, blit.TotalBlitCount);

            sm.NotifyPlaybackPaused(false);
            sm.NotifyNewVideoFrame(1, frameIndex: 42);
            sm.EvaluateAndSync(DefaultPose(), visual);
            Assert.AreEqual(4, blit.TotalBlitCount);

            sm.NotifyNewVideoFrame(1, frameIndex: 42);
            sm.EvaluateAndSync(DefaultPose(), visual);
            Assert.AreEqual(4, blit.TotalBlitCount);
        }

        [Test]
        public void SessionLossAppPauseUnbindAndDispose_CleansUpResourcesAndRestoresMesh()
        {
            var backend = new FakeCompositionLayerBackend();
            var blit = new FakeBlitPass();
            var presenter = new FakeSurfacePresenter();
            var sm = new VideoCompositionStateMachine(backend, blit, presenter);

            var rt = CreateDummyRt(1080, 1920);
            sm.SetDisplayMode(VideoDisplayMode.CompositionLayerExperimental);
            sm.NotifySwitchStarted(1, isLive: false);
            sm.NotifyFirstFrameReady(1, rt);
            sm.EvaluateAndSync(DefaultPose(), VideoVisualParams.CreateDefault());
            Assert.IsTrue(sm.IsLayerActive);

            sm.NotifyAppLifecycle(false);
            Assert.IsFalse(sm.IsLayerActive);
            Assert.IsFalse(backend.IsComponentEnabled);
            Assert.IsNull(backend.BoundTexture);
            Assert.AreEqual(FakeSurfacePresenter.SurfaceState.OriginalCompatible, presenter.State);

            int orderCallsBeforeResume = backend.ConfigureOrderCallCount;
            sm.NotifyAppLifecycle(true);
            sm.EvaluateAndSync(DefaultPose(), VideoVisualParams.CreateDefault());
            Assert.IsTrue(sm.IsLayerActive);
            Assert.Greater(backend.ConfigureOrderCallCount, orderCallsBeforeResume);

            backend.RaiseSessionLost();
            Assert.IsFalse(sm.IsLayerActive);
            Assert.IsNull(backend.BoundTexture);
            Assert.AreEqual(VideoCompositionFallbackReasons.XrSessionLost, sm.FallbackReason);

            long blitsBeforeRestore = blit.TotalBlitCount;
            backend.RaiseSessionRestored();
            sm.EvaluateAndSync(DefaultPose(), VideoVisualParams.CreateDefault());
            Assert.IsTrue(sm.IsLayerActive);
            Assert.Greater(blit.TotalBlitCount, blitsBeforeRestore);

            sm.UnbindBeforeTextureRelease();
            Assert.IsNull(backend.BoundTexture);
            Assert.IsFalse(sm.IsLayerActive);
            Assert.AreEqual(FakeSurfacePresenter.SurfaceState.OriginalCompatible, presenter.State);

            sm.Dispose();
            Assert.IsTrue(blit.Disposed);
            Assert.IsTrue(backend.Disposed);
            Assert.AreEqual(FakeSurfacePresenter.SurfaceState.OriginalCompatible, presenter.State);
        }

        [Test]
        public void SeparateTelemetryFlags_TrackComponentEnabledFirstFrameAndHeadsetDisplayedIndependently()
        {
            var backend = new FakeCompositionLayerBackend { ForceHeadsetDisplayed = false };
            var blit = new FakeBlitPass();
            var presenter = new FakeSurfacePresenter();
            using var sm = new VideoCompositionStateMachine(backend, blit, presenter);

            var rt = CreateDummyRt(1080, 1920);
            sm.SetDisplayMode(VideoDisplayMode.CompositionLayerExperimental);
            sm.NotifySwitchStarted(5, isLive: false);
            sm.NotifyFirstFrameReady(5, rt);
            sm.EvaluateAndSync(DefaultPose(), VideoVisualParams.CreateDefault());

            VideoCompositionSnapshot snap = sm.CurrentSnapshot;
            Assert.IsTrue(snap.ComponentEnabled);
            Assert.IsTrue(snap.FirstFrameArrived);
            Assert.IsFalse(snap.HeadsetDisplayed);

            backend.ForceHeadsetDisplayed = true;
            sm.EvaluateAndSync(DefaultPose(), VideoVisualParams.CreateDefault());
            snap = sm.CurrentSnapshot;
            Assert.IsTrue(snap.HeadsetDisplayed);
            StringAssert.Contains("comp=1 ff=1 hmd=1", VideoCompositionDisplayFormatter.FormatDiagnosticLine(snap));
        }

        [Test]
        public void SpatialScreenController_HooksPreserveColliderAndEmitSwipePreviewEvents()
        {
            var root = new GameObject("TestSpatialScreenRoot");
            var quad = new GameObject("VideoScreenQuad");
            quad.transform.SetParent(root.transform, false);
            var collider = quad.AddComponent<BoxCollider>();
            quad.AddComponent<MeshFilter>();
            var renderer = quad.AddComponent<MeshRenderer>();
            var defaultMat = new Material(Shader.Find("Sprites/Default"));
            var overrideMat = new Material(Shader.Find("Sprites/Default"));
            renderer.sharedMaterial = defaultMat;

            _createdUnityObjects.Add(root);
            _createdUnityObjects.Add(defaultMat);
            _createdUnityObjects.Add(overrideMat);

            var controller = root.AddComponent<SpatialScreenController>();
            controller.Configure(quad.transform, null, defaultMat, null);

            var previewEvents = new List<bool>();
            controller.SwipePreviewChanged += active => previewEvents.Add(active);

            controller.PreviewSwipe(0.15f, 0.5f);
            Assert.IsTrue(controller.IsSwipePreviewActive);
            Assert.AreEqual(1, previewEvents.Count);
            Assert.IsTrue(previewEvents[0]);

            controller.EndSwipePreview();
            Assert.IsFalse(controller.IsSwipePreviewActive);
            Assert.AreEqual(2, previewEvents.Count);
            Assert.IsFalse(previewEvents[1]);

            controller.SetScreenSurfacePresentation(rendererEnabled: false);
            Assert.IsFalse(renderer.enabled);
            Assert.IsTrue(collider.enabled);
            Assert.IsTrue(quad.activeSelf);

            controller.SetScreenSurfacePresentation(rendererEnabled: true, overrideMaterial: overrideMat);
            Assert.IsTrue(renderer.enabled);
            Assert.AreSame(overrideMat, renderer.sharedMaterial);

            controller.RestoreDefaultScreenSurfacePresentation();
            Assert.IsTrue(renderer.enabled);
            Assert.AreSame(defaultMat, renderer.sharedMaterial);
            Assert.IsTrue(collider.enabled);

            VideoIntermediateBlitPass.ComputeOrientedDimensions(1920, 1080, 90f, out int rotW, out int rotH);
            Assert.AreEqual(1080, rotW);
            Assert.AreEqual(1920, rotH);
            VideoIntermediateBlitPass.ComputeOrientedDimensions(1920, 1080, 180f, out int normW, out int normH);
            Assert.AreEqual(1920, normW);
            Assert.AreEqual(1080, normH);
        }

        // ==================== Phase C-1: Cylinder Composition Layer Tests ====================

        [Test]
        public void CylinderGeometry_DerivesExactRadiusAxisCenterAngleAspect_AndValidatesAlignment()
        {
            var landscapePose = new VideoPoseMetrics
            {
                WorldPosition = new Vector3(0.4f, 1.55f, 2.35f),
                WorldRotation = Quaternion.Euler(-12f, 25f, 0f),
                SizeMeters = new Vector2(2.40f, 1.35f),
                CurvatureDegrees = 26f,
                TargetCurvatureDegrees = 26f
            };

            Assert.IsTrue(VideoCylinderGeometry.TryDeriveAndValidate(in landscapePose, out VideoCylinderParams cyl, out string reason), reason);
            float expectedRad = 26f * Mathf.Deg2Rad;
            float expectedR = 2.40f / expectedRad;
            Assert.AreEqual(expectedRad, cyl.CentralAngleRadians, 0.0001f);
            Assert.AreEqual(expectedR, cyl.RadiusMeters, 0.0005f);
            Assert.AreEqual(2.40f / 1.35f, cyl.AspectRatio, 0.0005f);
            Assert.AreEqual(1.35f, (cyl.RadiusMeters * cyl.CentralAngleRadians) / cyl.AspectRatio, 0.0005f);
            Assert.Less(cyl.MaxEdgeAlignmentErrorMeters, 0.001f, "Cylinder must match curved mesh within 1 mm");

            Vector3 expectedAxis = landscapePose.WorldPosition - (landscapePose.WorldRotation * Vector3.forward) * expectedR;
            Assert.Less(Vector3.Distance(expectedAxis, cyl.AxisWorldPosition), 0.0005f);

            // Animating curvature MUST be rejected
            var animatingPose = landscapePose;
            animatingPose.CurvatureDegrees = 14f;
            animatingPose.TargetCurvatureDegrees = 26f;
            Assert.IsFalse(VideoCylinderGeometry.TryDeriveAndValidate(in animatingPose, out _, out string animReason));
            Assert.AreEqual(VideoCompositionFallbackReasons.CurvatureAnimating, animReason);

            // Invalid dimensions MUST be rejected
            var badSizePose = landscapePose;
            badSizePose.SizeMeters = new Vector2(0f, 1.35f);
            Assert.IsFalse(VideoCylinderGeometry.TryDeriveAndValidate(in badSizePose, out _, out _));
        }

        [Test]
        public void CylinderMode_HoldsDuringAnimation_ActivatesWhenStable_AndFallsBackWhenUnsupported()
        {
            var backend = new FakeCompositionLayerBackend { IsCylinderSupported = false };
            var blit = new FakeBlitPass();
            var presenter = new FakeSurfacePresenter();
            using var sm = new VideoCompositionStateMachine(backend, blit, presenter);

            var rt = CreateDummyRt(1920, 1080);
            sm.SetDisplayMode(VideoDisplayMode.CompositionLayerExperimental);
            sm.NotifySwitchStarted(1, isLive: false);
            sm.NotifyFirstFrameReady(1, rt);

            var ctx = VideoCompositionContext.CreateDefault();
            ctx.IsCurved = true;
            sm.UpdateContext(ctx);

            // 1. Default opt-in OFF -> curved_screen_planar_only
            sm.EvaluateAndSync(DefaultPose(26f, 26f), VideoVisualParams.CreateDefault());
            Assert.IsFalse(sm.IsLayerActive);
            Assert.AreEqual(VideoCompositionFallbackReasons.CurvedScreenPlanarOnly, sm.FallbackReason);

            // 2. Opt-in ON, but curvature still animating -> curvature_animating (stays on curved mesh!)
            sm.SetCylinderExperimentalEnabled(true);
            sm.EvaluateAndSync(DefaultPose(12f, 26f), VideoVisualParams.CreateDefault());
            Assert.IsFalse(sm.IsLayerActive);
            Assert.AreEqual(VideoCompositionFallbackReasons.CurvatureAnimating, sm.FallbackReason);
            Assert.AreEqual(FakeSurfacePresenter.SurfaceState.OriginalCompatible, presenter.State);

            // 3. Curvature settled, but XR_KHR_composition_layer_cylinder unsupported -> cylinder_extension_unsupported
            sm.EvaluateAndSync(DefaultPose(26f, 26f), VideoVisualParams.CreateDefault());
            Assert.IsFalse(sm.IsLayerActive);
            Assert.AreEqual(VideoCompositionFallbackReasons.CylinderExtensionUnsupported, sm.FallbackReason);

            // 4. Extension supported & curvature settled -> activates OpenXRCylinderUnderlay!
            backend.IsCylinderSupported = true;
            sm.EvaluateAndSync(DefaultPose(26f, 26f), VideoVisualParams.CreateDefault());
            Assert.IsTrue(sm.IsLayerActive);
            Assert.AreEqual(VideoLayerShape.Cylinder, backend.CurrentShape);
            Assert.AreEqual(VideoRenderPath.OpenXRCylinderUnderlay, sm.CurrentSnapshot.ActivePath);
            Assert.IsTrue(sm.CurrentSnapshot.IsCylinderActive);
            Assert.Greater(sm.CurrentSnapshot.CylinderRadiusMeters, 1.0f);
            Assert.AreEqual(26f, sm.CurrentSnapshot.CylinderCentralAngleDeg, 0.01f);
            StringAssert.Contains("OpenXRCyl", VideoCompositionDisplayFormatter.FormatDiagnosticLine(sm.CurrentSnapshot));

            // 5. ResetToDefault resets CylinderExperimentalEnabled back to false
            sm.ResetToDefault();
            Assert.IsFalse(sm.CylinderExperimentalEnabled);
            Assert.IsFalse(sm.IsLayerActive);
        }

        // ==================== Phase C-2: Live Direct AndroidSurface Tests ====================

        [Test]
        public void LiveDirectAndroidSurface_ThrottledPolling_GenerationGating_ZeroBlits_AndSyncUnbindBeforeDestroy()
        {
            var backend = new FakeCompositionLayerBackend
            {
                IsAndroidSurfaceSupported = true,
                NextAndroidSurfaceHandle = new IntPtr(0xABCD),
                SurfaceReadyOnPollAttempt = 2
            };
            var blit = new FakeBlitPass();
            var presenter = new FakeSurfacePresenter();
            using var sm = new VideoCompositionStateMachine(backend, blit, presenter);

            var readyEvents = new List<(IntPtr ptr, int gen, int w, int h)>();
            var invalidatingGens = new List<int>();
            sm.AndroidSurfaceReady += (ptr, gen, w, h) =>
            {
                readyEvents.Add((ptr, gen, w, h));
                backend.TraceLog.Add("event_surface_ready:" + gen);
            };
            sm.AndroidSurfaceInvalidating += gen =>
            {
                invalidatingGens.Add(gen);
                backend.TraceLog.Add("event_surface_invalidating:" + gen);
            };

            // 1. Live playback with LiveDirectSurfaceEnabled=false -> LocalTexture readback path tracked separately
            var liveRt = CreateDummyRt(720, 1280, "LiveReadbackRT");
            sm.SetDisplayMode(VideoDisplayMode.CompositionLayerExperimental);
            sm.NotifySwitchStarted(50, isLive: true);
            sm.NotifyLiveGeometry(50, 720, 1280);
            sm.NotifyFirstFrameReady(50, liveRt);
            sm.EvaluateAndSync(DefaultPose(), VideoVisualParams.CreateDefault(), 0.016f);

            Assert.IsTrue(sm.IsLayerActive);
            Assert.IsTrue(sm.CurrentSnapshot.IsLiveViaLocalTexture);
            Assert.IsFalse(sm.CurrentSnapshot.IsLiveDirectSurfaceActive);
            Assert.AreEqual(1, blit.TotalBlitCount);
            StringAssert.Contains("livePath=LocalTex(readback)", VideoCompositionDisplayFormatter.FormatDiagnosticLine(sm.CurrentSnapshot));

            // 2. Enable Live Direct AndroidSurface opt-in
            sm.SetLiveDirectSurfaceEnabled(true);
            long blitsBeforeDirect = blit.TotalBlitCount;

            // Tick 1: creates AndroidSurface layer and waits 1 frame before first poll (zero immediate error spam)
            sm.EvaluateAndSync(DefaultPose(), VideoVisualParams.CreateDefault(), 0.016f);
            Assert.AreEqual(VideoLayerSourceKind.AndroidSurface, backend.CurrentSourceKind);
            Assert.AreEqual(0, backend.AcquireSurfacePollCount, "Should wait initial frame before polling GetLayerAndroidSurfaceObject");
            Assert.AreEqual(FakeSurfacePresenter.SurfaceState.OriginalCompatible, presenter.State, "Compatible mesh stays visible during warmup");

            // Tick 2: poll attempt 1 returns null -> still waiting
            sm.EvaluateAndSync(DefaultPose(), VideoVisualParams.CreateDefault(), 0.016f);
            Assert.AreEqual(1, backend.AcquireSurfacePollCount);
            Assert.AreEqual(0, readyEvents.Count);

            // Tick 3 (within throttle window 0.02s < 0.08s): must NOT poll again yet!
            sm.EvaluateAndSync(DefaultPose(), VideoVisualParams.CreateDefault(), 0.02f);
            Assert.AreEqual(1, backend.AcquireSurfacePollCount, "Surface polling must be throttled");

            // Tick 4 (after throttle window): poll attempt 2 returns 0xABCD -> fires AndroidSurfaceReady(gen=1)
            sm.EvaluateAndSync(DefaultPose(), VideoVisualParams.CreateDefault(), 0.09f);
            Assert.AreEqual(2, backend.AcquireSurfacePollCount);
            Assert.AreEqual(1, readyEvents.Count);
            Assert.AreEqual(new IntPtr(0xABCD), readyEvents[0].ptr);
            Assert.AreEqual(1, readyEvents[0].gen);
            Assert.AreEqual(720, readyEvents[0].w);
            Assert.AreEqual(1280, readyEvents[0].h);
            Assert.IsFalse(sm.IsLiveDirectSurfaceActive, "Must wait for direct first frame before hiding mesh");

            // Stale generation & stale requestId first frames MUST be rejected!
            sm.NotifyLiveDirectFirstFrameReady(50, surfaceGeneration: 99);
            sm.NotifyLiveDirectFirstFrameReady(49, surfaceGeneration: 1);
            sm.EvaluateAndSync(DefaultPose(), VideoVisualParams.CreateDefault(), 0.016f);
            Assert.IsFalse(sm.IsLiveDirectSurfaceActive);

            // Matching first frame arrives -> activates OpenXRQuadAndroidSurface with ZERO intermediate blits!
            sm.NotifyLiveDirectSurfaceBound(50, surfaceGeneration: 1, bound: true);
            sm.NotifyLiveDirectFirstFrameReady(50, surfaceGeneration: 1);
            sm.EvaluateAndSync(DefaultPose(), VideoVisualParams.CreateDefault(), 0.016f);
            sm.EvaluateAndSync(DefaultPose(), VideoVisualParams.CreateDefault(), 0.016f);

            Assert.IsTrue(sm.IsLayerActive);
            Assert.IsTrue(sm.IsLiveDirectSurfaceActive);
            Assert.IsFalse(sm.CurrentSnapshot.IsLiveViaLocalTexture);
            Assert.AreEqual(VideoRenderPath.OpenXRQuadAndroidSurface, sm.CurrentSnapshot.ActivePath);
            Assert.AreEqual(blitsBeforeDirect, blit.TotalBlitCount, "Zero intermediate RT blits must run during direct AndroidSurface");
            Assert.AreEqual(FakeSurfacePresenter.SurfaceState.HiddenForUnderlay, presenter.State);
            StringAssert.Contains("livePath=AndroidSurface(gen=1)", VideoCompositionDisplayFormatter.FormatDiagnosticLine(sm.CurrentSnapshot));

            // 3. Quality switch (resolution 720x1280 -> 1080x1920) MUST fire AndroidSurfaceInvalidating(1) BEFORE destroy_host!
            backend.TraceLog.Clear();
            sm.NotifyLiveGeometry(50, 1080, 1920);
            Assert.AreEqual(1, invalidatingGens.Count);
            Assert.AreEqual(1, invalidatingGens[0]);
            int invIdx = backend.TraceLog.IndexOf("event_surface_invalidating:1");
            int destroyIdx = backend.TraceLog.IndexOf("destroy_host");
            Assert.GreaterOrEqual(invIdx, 0);
            Assert.Greater(destroyIdx, invIdx, "AndroidSurfaceInvalidating MUST fire synchronously BEFORE layer host destruction");
        }

        [Test]
        public void LiveDirectAndroidSurface_AcquireAndFirstFrameTimeout_FallBackCleanlyWithoutBreakingPlayback()
        {
            var backend = new FakeCompositionLayerBackend
            {
                IsAndroidSurfaceSupported = true,
                NextAndroidSurfaceHandle = IntPtr.Zero // never becomes ready
            };
            var blit = new FakeBlitPass();
            var presenter = new FakeSurfacePresenter();
            var logs = new List<string>();
            using var sm = new VideoCompositionStateMachine(backend, blit, presenter, logs.Add);
            sm.AndroidSurfaceAcquireTimeoutSeconds = 0.5f;
            sm.DirectFirstFrameTimeoutSeconds = 0.5f;

            var liveRt = CreateDummyRt(720, 1280, "LiveFallbackRT");
            sm.SetDisplayMode(VideoDisplayMode.CompositionLayerExperimental);
            sm.SetLiveDirectSurfaceEnabled(true);
            sm.NotifySwitchStarted(70, isLive: true);
            sm.NotifyLiveGeometry(70, 720, 1280);
            sm.NotifyFirstFrameReady(70, liveRt);

            // Advance past surface acquire timeout
            sm.EvaluateAndSync(DefaultPose(), VideoVisualParams.CreateDefault(), 0.2f);
            sm.EvaluateAndSync(DefaultPose(), VideoVisualParams.CreateDefault(), 0.4f);
            Assert.AreEqual(VideoCompositionFallbackReasons.LiveDirectSurfaceTimeout, sm.FallbackReason);
            Assert.IsFalse(sm.IsLiveDirectSurfaceActive);

            // Next tick falls back cleanly to LocalTexture Quad while preserving timeout diagnostic reason
            sm.EvaluateAndSync(DefaultPose(), VideoVisualParams.CreateDefault(), 0.016f);
            Assert.IsTrue(sm.IsLayerActive);
            Assert.IsTrue(sm.CurrentSnapshot.IsLiveViaLocalTexture);

            // Now test direct first-frame timeout on next room switch (req 71)
            backend.NextAndroidSurfaceHandle = new IntPtr(0xBEEF);
            backend.SurfaceReadyOnPollAttempt = 1;
            int invalidatingCount = 0;
            sm.AndroidSurfaceInvalidating += _ => invalidatingCount++;

            sm.NotifySwitchStarted(71, isLive: true);
            sm.NotifyLiveGeometry(71, 720, 1280);
            sm.EvaluateAndSync(DefaultPose(), VideoVisualParams.CreateDefault(), 0.016f); // delay frame
            sm.EvaluateAndSync(DefaultPose(), VideoVisualParams.CreateDefault(), 0.1f);   // acquires surface
            sm.NotifyLiveDirectSurfaceBound(71, sm.ActiveAndroidSurfaceGeneration, bound: true);

            // Never receives MEDIA_INFO_VIDEO_RENDERING_START -> exceeds 0.5s timeout
            sm.EvaluateAndSync(DefaultPose(), VideoVisualParams.CreateDefault(), 0.6f);
            Assert.AreEqual(1, invalidatingCount, "First-frame timeout must synchronously invalidate surface");
            Assert.AreEqual(VideoCompositionFallbackReasons.LiveDirectSurfaceFirstFrameTimeout, sm.FallbackReason);
            Assert.IsFalse(sm.IsLiveDirectSurfaceActive);
            Assert.AreEqual(FakeSurfacePresenter.SurfaceState.OriginalCompatible, presenter.State);
        }

        [Test]
        public void MetaLayerSettings_StructLayoutFlagsAndSnapshotTelemetry_Verified()
        {
            // Verify exact OpenXR XrCompositionLayerSettingsFB C ABI layout on 64-bit platforms
            int expectedPtrSize = IntPtr.Size;
            int expectedSize = expectedPtrSize == 8 ? 24 : 16;
            Assert.AreEqual(expectedSize, Marshal.SizeOf(typeof(MetaCompositionLayerSettingsExtension.XrCompositionLayerSettingsFB)));
            Assert.AreEqual(0, Marshal.OffsetOf(typeof(MetaCompositionLayerSettingsExtension.XrCompositionLayerSettingsFB), "type").ToInt32());
            Assert.AreEqual(expectedPtrSize, Marshal.OffsetOf(typeof(MetaCompositionLayerSettingsExtension.XrCompositionLayerSettingsFB), "next").ToInt32());
            Assert.AreEqual(expectedPtrSize * 2, Marshal.OffsetOf(typeof(MetaCompositionLayerSettingsExtension.XrCompositionLayerSettingsFB), "layerFlags").ToInt32());
            Assert.AreEqual(1000167000u, MetaCompositionLayerSettingsExtension.XR_TYPE_COMPOSITION_LAYER_SETTINGS_FB);

            // Verify default flags: QUALITY_SUPER_SAMPLING_BIT_FB (0x2) | NORMAL_SHARPENING_BIT_FB (0x4) == 0x6
            var go = new GameObject("TestMetaLayerSettingsExt");
            _createdUnityObjects.Add(go);
            go.SetActive(false);
            go.AddComponent<Unity.XR.CompositionLayers.CompositionLayer>();
            var ext = go.AddComponent<MetaCompositionLayerSettingsExtension>();
            Assert.AreEqual(0x00000006UL, ext.ComputeLayerFlags());

            ext.QualitySuperSampling = false;
            ext.QualitySharpening = true;
            Assert.AreEqual(0x00000009UL, ext.ComputeLayerFlags());

            // Verify snapshot and diagnostic line surface ss=1 shrp=1 when active
            var backend = new FakeCompositionLayerBackend { SuperSamplingEnabled = true, SharpeningEnabled = true };
            var blit = new FakeBlitPass();
            var presenter = new FakeSurfacePresenter();
            using var sm = new VideoCompositionStateMachine(backend, blit, presenter);
            var rt = CreateDummyRt(1920, 1080);
            sm.SetDisplayMode(VideoDisplayMode.CompositionLayerExperimental);
            sm.NotifySwitchStarted(1, isLive: false);
            sm.NotifyFirstFrameReady(1, rt);
            sm.EvaluateAndSync(DefaultPose(), VideoVisualParams.CreateDefault());

            VideoCompositionSnapshot snap = sm.CurrentSnapshot;
            Assert.IsTrue(snap.SuperSamplingActive);
            Assert.IsTrue(snap.SharpeningActive);
            StringAssert.Contains("ss=1 shrp=1", VideoCompositionDisplayFormatter.FormatDiagnosticLine(snap));
        }
    }
}
