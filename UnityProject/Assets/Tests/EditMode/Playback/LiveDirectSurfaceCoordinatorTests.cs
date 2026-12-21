using System;
using System.Collections.Generic;
using NUnit.Framework;
using PhotonVR.Playback;

namespace PhotonVR.Tests.Playback
{
    public sealed class LiveDirectSurfaceCoordinatorTests
    {
        private sealed class FakeLiveDirectSurfaceBridge : ILiveDirectSurfaceBridge
        {
            public bool FailNextBind;
            public string FailBindReason = "mock_bind_error";
            public bool SetFirstFrameImmediatelyOnBind;

            public int CurrentFlags;
            public int CurrentGeneration;
            public IntPtr BoundHandle = IntPtr.Zero;
            public int BoundSurfaceGen;
            public readonly List<string> CallLog = new List<string>();

            public bool TryBindExternalSurface(
                IntPtr surfaceHandle,
                int surfaceGeneration,
                int expectedLiveGeneration,
                out string failureReason)
            {
                CallLog.Add($"bind:{surfaceHandle.ToInt64()}:{surfaceGeneration}:{expectedLiveGeneration}");
                if (FailNextBind)
                {
                    FailNextBind = false;
                    failureReason = FailBindReason;
                    return false;
                }
                if (expectedLiveGeneration > 0 && expectedLiveGeneration != CurrentGeneration)
                {
                    failureReason = "generation_mismatch";
                    return false;
                }

                BoundHandle = surfaceHandle;
                BoundSurfaceGen = surfaceGeneration;
                CurrentFlags |= LiveDirectSurfaceCoordinator.FlagDirectSurfaceActive;
                if (SetFirstFrameImmediatelyOnBind)
                {
                    CurrentFlags |= LiveDirectSurfaceCoordinator.FlagDirectFirstFrame;
                }
                else
                {
                    CurrentFlags &= ~LiveDirectSurfaceCoordinator.FlagDirectFirstFrame;
                }
                failureReason = "";
                return true;
            }

            public void ClearExternalSurfaceSync(int expectedSurfaceGeneration, bool restoreInternalSurface)
            {
                CallLog.Add($"clear:{expectedSurfaceGeneration}:{(restoreInternalSurface ? 1 : 0)}");
                if (expectedSurfaceGeneration <= 0 || BoundSurfaceGen == expectedSurfaceGeneration)
                {
                    BoundHandle = IntPtr.Zero;
                    BoundSurfaceGen = 0;
                    CurrentFlags &= ~(LiveDirectSurfaceCoordinator.FlagDirectSurfaceActive
                        | LiveDirectSurfaceCoordinator.FlagDirectFirstFrame);
                }
            }

            public bool ReadLiveFlags(out int flags, out int currentLiveGeneration)
            {
                flags = CurrentFlags;
                currentLiveGeneration = CurrentGeneration;
                return true;
            }
        }

        [Test]
        public void BindRejectsInvalidInputsAndStaleRequestId()
        {
            var bridge = new FakeLiveDirectSurfaceBridge { CurrentGeneration = 1 };
            using var coord = new LiveDirectSurfaceCoordinator(bridge);

            // Not active yet
            Assert.IsFalse(coord.TryBindSurface(new IntPtr(101), 1, 10, out string reason));
            Assert.AreEqual("live_player_not_active", reason);

            coord.NotifyLivePrepareStarted(requestId: 10, liveGeneration: 1);

            // Zero handle / non-positive surfaceGen
            Assert.IsFalse(coord.TryBindSurface(IntPtr.Zero, 1, 10, out reason));
            Assert.AreEqual("invalid_surface_handle", reason);
            Assert.IsFalse(coord.TryBindSurface(new IntPtr(101), 0, 10, out reason));
            Assert.AreEqual("invalid_surface_handle", reason);

            // Stale requestId
            Assert.IsFalse(coord.TryBindSurface(new IntPtr(101), 1, 9, out reason));
            Assert.AreEqual("stale_request_id", reason);

            // Native bind failure
            bridge.FailNextBind = true;
            bridge.FailBindReason = "surface_invalid";
            Assert.IsFalse(coord.TryBindSurface(new IntPtr(101), 1, 10, out reason));
            Assert.AreEqual("surface_invalid", reason);
            Assert.IsFalse(coord.IsDirectSurfaceBound);
            Assert.AreEqual("surface_invalid", coord.LastFallbackReason);
        }

        [Test]
        public void BindStopsReadbackAndFiresDirectFirstFrameOnMatchingGeneration()
        {
            var bridge = new FakeLiveDirectSurfaceBridge { CurrentGeneration = 2 };
            using var coord = new LiveDirectSurfaceCoordinator(bridge);

            var firstFrames = new List<(long req, int surfGen)>();
            coord.DirectFirstFrameArrived += (req, surfGen) => firstFrames.Add((req, surfGen));

            coord.NotifyLivePrepareStarted(requestId: 20, liveGeneration: 2);
            Assert.IsFalse(coord.ShouldSkipReadbackUpload());
            coord.RecordReadbackUpload();
            Assert.AreEqual(1, coord.TotalReadbackUploads);
            Assert.AreEqual(0, coord.ReadbackUploadsWhileDirect);

            Assert.IsTrue(coord.TryBindSurface(new IntPtr(202), surfaceGeneration: 5, expectedRequestId: 20, out string reason));
            Assert.IsEmpty(reason);
            Assert.IsTrue(coord.IsDirectSurfaceBound);
            Assert.IsTrue(coord.ShouldSkipReadbackUpload());
            Assert.AreEqual(1, coord.DirectBindCount);
            Assert.AreEqual(0, firstFrames.Count);

            // Late/stale generation flag must be ignored
            bridge.CurrentGeneration = 1;
            bridge.CurrentFlags |= LiveDirectSurfaceCoordinator.FlagDirectFirstFrame;
            coord.Tick(0.016f, isPrepared: true, isPlaying: true, isAppFocused: true);
            Assert.IsFalse(coord.IsDirectFirstFrameReported);
            Assert.AreEqual(0, firstFrames.Count);

            // Matching generation delivers first frame once
            bridge.CurrentGeneration = 2;
            coord.Tick(0.016f, isPrepared: true, isPlaying: true, isAppFocused: true);
            coord.Tick(0.016f, isPrepared: true, isPlaying: true, isAppFocused: true);
            Assert.IsTrue(coord.IsDirectFirstFrameReported);
            Assert.AreEqual(1, firstFrames.Count);
            Assert.AreEqual((20L, 5), firstFrames[0]);
            Assert.AreEqual(0, coord.ReadbackUploadsWhileDirect);
        }

        [Test]
        public void HotSwapMidStreamEmitsFirstFrameImmediatelyWhenAlreadyRendered()
        {
            var bridge = new FakeLiveDirectSurfaceBridge
            {
                CurrentGeneration = 3,
                SetFirstFrameImmediatelyOnBind = true
            };
            using var coord = new LiveDirectSurfaceCoordinator(bridge);

            int arrivedCount = 0;
            coord.DirectFirstFrameArrived += (_, __) => arrivedCount++;

            coord.NotifyLivePrepareStarted(requestId: 30, liveGeneration: 3);
            Assert.IsTrue(coord.TryBindSurface(new IntPtr(303), surfaceGeneration: 7, expectedRequestId: 30, out _));
            Assert.IsTrue(coord.IsDirectFirstFrameReported);
            Assert.AreEqual(1, arrivedCount);
        }

        [Test]
        public void SynchronousUnbindBeforeLayerDestroyRestoresFallbackAndIgnoresStaleSurfGen()
        {
            var bridge = new FakeLiveDirectSurfaceBridge { CurrentGeneration = 4 };
            using var coord = new LiveDirectSurfaceCoordinator(bridge);

            coord.NotifyLivePrepareStarted(requestId: 40, liveGeneration: 4);
            Assert.IsTrue(coord.TryBindSurface(new IntPtr(404), surfaceGeneration: 10, expectedRequestId: 40, out _));

            // Stale unbind for an older surface generation must NOT clear surfGen=10
            coord.UnbindSurfaceSync(surfaceGeneration: 9, restoreInternalSurface: true, reason: "stale");
            Assert.IsTrue(coord.IsDirectSurfaceBound);
            Assert.AreEqual(10, coord.BoundSurfaceGeneration);
            Assert.AreEqual(0, coord.DirectUnbindCount);

            // Matching unbind clears synchronously and resumes readback eligibility
            coord.UnbindSurfaceSync(surfaceGeneration: 10, restoreInternalSurface: true, reason: "layer_invalidating");
            Assert.IsFalse(coord.IsDirectSurfaceBound);
            Assert.AreEqual(0, coord.BoundSurfaceGeneration);
            Assert.AreEqual(1, coord.DirectUnbindCount);
            Assert.IsFalse(coord.ShouldSkipReadbackUpload());
            Assert.AreEqual("layer_invalidating", coord.LastFallbackReason);
            Assert.Contains("clear:10:1", bridge.CallLog);

            coord.RecordReadbackUpload();
            Assert.AreEqual(1, coord.TotalReadbackUploads);
            Assert.AreEqual(0, coord.ReadbackUploadsWhileDirect);
        }

        [Test]
        public void SurfaceRecreationUnbindsOldBeforeBindingNew()
        {
            var bridge = new FakeLiveDirectSurfaceBridge { CurrentGeneration = 5 };
            using var coord = new LiveDirectSurfaceCoordinator(bridge);

            coord.NotifyLivePrepareStarted(requestId: 50, liveGeneration: 5);
            Assert.IsTrue(coord.TryBindSurface(new IntPtr(501), surfaceGeneration: 1, expectedRequestId: 50, out _));

            // Idempotent same handle + generation does not re-bind
            Assert.IsTrue(coord.TryBindSurface(new IntPtr(501), surfaceGeneration: 1, expectedRequestId: 50, out _));
            Assert.AreEqual(1, coord.DirectBindCount);

            // New handle + surfaceGen synchronously unbinds old before binding new
            Assert.IsTrue(coord.TryBindSurface(new IntPtr(502), surfaceGeneration: 2, expectedRequestId: 50, out _));
            Assert.AreEqual(2, coord.DirectBindCount);
            Assert.AreEqual(1, coord.DirectUnbindCount);
            Assert.AreEqual(2, coord.BoundSurfaceGeneration);
            Assert.AreEqual(new IntPtr(502), coord.BoundSurfaceHandle);
            CollectionAssert.AreEqual(
                new[] { "bind:501:1:5", "clear:1:0", "bind:502:2:5" },
                bridge.CallLog);
        }

        [Test]
        public void QualitySwitchResetsFirstFrameAndWaitsForNewGeneration()
        {
            var bridge = new FakeLiveDirectSurfaceBridge { CurrentGeneration = 6 };
            using var coord = new LiveDirectSurfaceCoordinator(bridge);

            var events = new List<(long req, int surfGen)>();
            coord.DirectFirstFrameArrived += (req, surfGen) => events.Add((req, surfGen));

            coord.NotifyLivePrepareStarted(requestId: 60, liveGeneration: 6);
            Assert.IsTrue(coord.TryBindSurface(new IntPtr(600), surfaceGeneration: 3, expectedRequestId: 60, out _));
            bridge.CurrentFlags |= LiveDirectSurfaceCoordinator.FlagDirectFirstFrame;
            coord.Tick(0.016f, isPrepared: true, isPlaying: true, isAppFocused: true);
            Assert.AreEqual(1, events.Count);

            // Quality switch bumps requestId & generation while reusing same surface
            coord.NotifyLivePrepareStarted(requestId: 61, liveGeneration: 7);
            Assert.IsTrue(coord.IsDirectSurfaceBound);
            Assert.IsFalse(coord.IsDirectFirstFrameReported);

            // Late gen=6 tick must NOT mark gen=7 as having first frame
            coord.Tick(0.016f, isPrepared: true, isPlaying: true, isAppFocused: true);
            Assert.IsFalse(coord.IsDirectFirstFrameReported);
            Assert.AreEqual(1, events.Count);

            // New gen=7 renders first frame
            bridge.CurrentGeneration = 7;
            bridge.CurrentFlags = LiveDirectSurfaceCoordinator.FlagDirectSurfaceActive
                | LiveDirectSurfaceCoordinator.FlagDirectFirstFrame;
            coord.Tick(0.016f, isPrepared: true, isPlaying: true, isAppFocused: true);
            Assert.IsTrue(coord.IsDirectFirstFrameReported);
            Assert.AreEqual(2, events.Count);
            Assert.AreEqual((61L, 3), events[1]);
        }

        [Test]
        public void RoomSwitchUnbindsCleanlyAndBindsNewRoom()
        {
            var bridge = new FakeLiveDirectSurfaceBridge { CurrentGeneration = 8 };
            using var coord = new LiveDirectSurfaceCoordinator(bridge);

            coord.NotifyLivePrepareStarted(requestId: 80, liveGeneration: 8);
            Assert.IsTrue(coord.TryBindSurface(new IntPtr(800), surfaceGeneration: 1, expectedRequestId: 80, out _));

            // Room switch transition invalidates surface first
            coord.UnbindSurfaceSync(surfaceGeneration: 1, restoreInternalSurface: true, reason: "room_switch");
            Assert.IsFalse(coord.IsDirectSurfaceBound);

            // New room prepares on new generation
            bridge.CurrentGeneration = 9;
            coord.NotifyLivePrepareStarted(requestId: 81, liveGeneration: 9);
            Assert.IsTrue(coord.TryBindSurface(new IntPtr(801), surfaceGeneration: 2, expectedRequestId: 81, out _));
            Assert.IsTrue(coord.IsDirectSurfaceBound);
            Assert.AreEqual(81L, coord.ActiveRequestId);
            Assert.AreEqual(2, coord.BoundSurfaceGeneration);
        }

        [Test]
        public void FirstFrameTimeoutTriggersAutomaticFallbackOnlyWhilePlayingAndFocused()
        {
            var bridge = new FakeLiveDirectSurfaceBridge { CurrentGeneration = 10 };
            using var coord = new LiveDirectSurfaceCoordinator(bridge, firstFrameTimeoutSeconds: 2.0f);

            var fallbacks = new List<(long req, int surfGen, string reason)>();
            coord.DirectFallbackTriggered += (req, surfGen, reason) => fallbacks.Add((req, surfGen, reason));

            coord.NotifyLivePrepareStarted(requestId: 100, liveGeneration: 10);
            Assert.IsTrue(coord.TryBindSurface(new IntPtr(1000), surfaceGeneration: 4, expectedRequestId: 100, out _));

            // Paused or unfocused MUST NOT accumulate timeout
            coord.Tick(3.0f, isPrepared: true, isPlaying: false, isAppFocused: true);
            coord.Tick(3.0f, isPrepared: true, isPlaying: true, isAppFocused: false);
            coord.Tick(3.0f, isPrepared: false, isPlaying: true, isAppFocused: true);
            Assert.IsTrue(coord.IsDirectSurfaceBound);
            Assert.AreEqual(0, fallbacks.Count);

            // Playing + focused + prepared hits timeout -> unbinds to internal fallback Surface
            coord.Tick(1.2f, isPrepared: true, isPlaying: true, isAppFocused: true);
            Assert.IsTrue(coord.IsDirectSurfaceBound);
            coord.Tick(0.9f, isPrepared: true, isPlaying: true, isAppFocused: true);

            Assert.IsFalse(coord.IsDirectSurfaceBound);
            Assert.IsFalse(coord.ShouldSkipReadbackUpload());
            Assert.AreEqual(1, fallbacks.Count);
            Assert.AreEqual((100L, 4, LiveDirectSurfaceCoordinator.ReasonFirstFrameTimeout), fallbacks[0]);
            Assert.Contains("clear:4:1", bridge.CallLog);
        }

        [Test]
        public void NativeSurfaceLossTriggersFallbackEvent()
        {
            var bridge = new FakeLiveDirectSurfaceBridge { CurrentGeneration = 11 };
            using var coord = new LiveDirectSurfaceCoordinator(bridge);

            string fallbackReason = null;
            coord.DirectFallbackTriggered += (_, __, reason) => fallbackReason = reason;

            coord.NotifyLivePrepareStarted(requestId: 110, liveGeneration: 11);
            Assert.IsTrue(coord.TryBindSurface(new IntPtr(1100), surfaceGeneration: 6, expectedRequestId: 110, out _));

            // Simulate native player dropping external surface (e.g. Surface became invalid)
            bridge.CurrentFlags = LiveDirectSurfaceCoordinator.FlagPrepared | LiveDirectSurfaceCoordinator.FlagPlaying;
            coord.Tick(0.016f, isPrepared: true, isPlaying: true, isAppFocused: true);

            Assert.IsFalse(coord.IsDirectSurfaceBound);
            Assert.AreEqual(LiveDirectSurfaceCoordinator.ReasonNativeSurfaceLost, fallbackReason);
            Assert.AreEqual(1, coord.DirectUnbindCount);
        }

        [Test]
        public void DisposeAndLiveStopAlwaysUnbindAndFormatDiagnosticLine()
        {
            var bridge = new FakeLiveDirectSurfaceBridge { CurrentGeneration = 12 };
            var coord = new LiveDirectSurfaceCoordinator(bridge);

            coord.NotifyLivePrepareStarted(requestId: 120, liveGeneration: 12);
            Assert.IsTrue(coord.TryBindSurface(new IntPtr(1200), surfaceGeneration: 8, expectedRequestId: 120, out _));

            string activeDiag = coord.FormatDiagnosticLine();
            StringAssert.Contains("active=1", activeDiag);
            StringAssert.Contains("surfGen=8", activeDiag);
            StringAssert.Contains("rbDirect=0", activeDiag);

            coord.NotifyLiveStopped(unbindExternalSurface: true);
            Assert.IsFalse(coord.IsDirectSurfaceBound);
            Assert.Contains("clear:8:0", bridge.CallLog);

            // Rebind then Dispose must also synchronously clear
            bridge.CurrentGeneration = 13;
            coord.NotifyLivePrepareStarted(requestId: 121, liveGeneration: 13);
            Assert.IsTrue(coord.TryBindSurface(new IntPtr(1201), surfaceGeneration: 9, expectedRequestId: 121, out _));
            coord.Dispose();

            Assert.IsFalse(coord.IsDirectSurfaceBound);
            Assert.Contains("clear:9:0", bridge.CallLog);
        }
    }
}
