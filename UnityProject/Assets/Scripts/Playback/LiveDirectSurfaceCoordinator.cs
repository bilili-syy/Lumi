using System;

namespace PhotonVR.Playback
{
    /// <summary>
    /// Test-seam bridge over AndroidLivePlayer JNI direct Android Surface calls.
    /// Keeps all direct-surface generation, timeout, fallback, and ownership rules
    /// deterministically unit-testable in EditMode without an Android headset.
    /// </summary>
    public interface ILiveDirectSurfaceBridge
    {
        bool TryBindExternalSurface(IntPtr surfaceHandle, int surfaceGeneration, int expectedLiveGeneration, out string failureReason);
        void ClearExternalSurfaceSync(int expectedSurfaceGeneration, bool restoreInternalSurface);
        bool ReadLiveFlags(out int flags, out int currentLiveGeneration);
    }

    /// <summary>
    /// Deterministic coordinator for Phase C Live Android Surface direct output.
    /// - Validates request ID, player generation, and OpenXR surface generation.
    /// - Synchronously unbinds MediaPlayer before OpenXR layer/swapchain destruction.
    /// - Stops SurfaceTexture readback/upload/Blit while direct Surface is active.
    /// - Handles surface recreation, quality switch, room switch, late callbacks, and
    ///   first-frame timeout automatic fallback back to the internal SurfaceTexture path.
    /// </summary>
    public sealed class LiveDirectSurfaceCoordinator : IDisposable
    {
        public const int FlagPrepared = 1;
        public const int FlagPlaying = 2;
        public const int FlagEnded = 4;
        public const int FlagHasError = 8;
        public const int FlagDirectSurfaceActive = 16;
        public const int FlagDirectFirstFrame = 32;

        public const string ReasonFirstFrameTimeout = "live_direct_first_frame_timeout";
        public const string ReasonNativeSurfaceLost = "live_direct_surface_lost";

        private readonly ILiveDirectSurfaceBridge _bridge;
        private float _firstFrameTimeoutSeconds = 4.5f;

        private bool _isNativeLiveActive;
        private long _activeRequestId = -1;
        private int _activeLiveGeneration;

        private bool _isDirectSurfaceBound;
        private bool _isDirectFirstFrameReported;
        private int _boundSurfaceGeneration;
        private IntPtr _boundSurfaceHandle = IntPtr.Zero;
        private float _directFirstFrameElapsed;

        private long _directBindCount;
        private long _directUnbindCount;
        private long _totalReadbackUploads;
        private long _readbackUploadsWhileDirect;
        private string _lastFallbackReason = "";
        private bool _disposed;

        public event Action<long, int> DirectFirstFrameArrived;
        public event Action<long, int, string> DirectFallbackTriggered;

        public bool IsNativeLiveActive => _isNativeLiveActive;
        public bool IsDirectSurfaceBound => _isDirectSurfaceBound;
        public bool IsDirectFirstFrameReported => _isDirectFirstFrameReported;
        public long ActiveRequestId => _activeRequestId;
        public int ActiveLiveGeneration => _activeLiveGeneration;
        public int BoundSurfaceGeneration => _boundSurfaceGeneration;
        public IntPtr BoundSurfaceHandle => _boundSurfaceHandle;
        public long DirectBindCount => _directBindCount;
        public long DirectUnbindCount => _directUnbindCount;
        public long TotalReadbackUploads => _totalReadbackUploads;
        public long ReadbackUploadsWhileDirect => _readbackUploadsWhileDirect;
        public string LastFallbackReason => _lastFallbackReason;

        public float FirstFrameTimeoutSeconds
        {
            get => _firstFrameTimeoutSeconds;
            set => _firstFrameTimeoutSeconds = value > 0.25f ? value : 0.25f;
        }

        public LiveDirectSurfaceCoordinator(ILiveDirectSurfaceBridge bridge, float firstFrameTimeoutSeconds = 4.5f)
        {
            _bridge = bridge ?? throw new ArgumentNullException(nameof(bridge));
            FirstFrameTimeoutSeconds = firstFrameTimeoutSeconds;
        }

        public void NotifyLivePrepareStarted(long requestId, int liveGeneration)
        {
            if (_disposed) return;
            _isNativeLiveActive = true;
            _activeRequestId = requestId;
            _activeLiveGeneration = liveGeneration;
            _isDirectFirstFrameReported = false;
            _directFirstFrameElapsed = 0f;
            _lastFallbackReason = "";
        }

        public void NotifyLiveStopped(bool unbindExternalSurface)
        {
            if (_disposed) return;
            if (unbindExternalSurface && _isDirectSurfaceBound)
            {
                int surfGen = _boundSurfaceGeneration;
                _isDirectSurfaceBound = false;
                _isDirectFirstFrameReported = false;
                _boundSurfaceGeneration = 0;
                _boundSurfaceHandle = IntPtr.Zero;
                _directFirstFrameElapsed = 0f;
                _bridge.ClearExternalSurfaceSync(surfGen, restoreInternalSurface: false);
                _directUnbindCount++;
            }

            _isNativeLiveActive = false;
            _activeRequestId = -1;
            _activeLiveGeneration = 0;
            _isDirectFirstFrameReported = false;
            _directFirstFrameElapsed = 0f;
        }

        public bool TryBindSurface(IntPtr surfaceHandle, int surfaceGeneration, long expectedRequestId, out string failureReason)
        {
            failureReason = "";
            if (_disposed)
            {
                failureReason = "coordinator_disposed";
                return false;
            }
            if (!_isNativeLiveActive || _activeRequestId <= 0 || _activeLiveGeneration <= 0)
            {
                failureReason = "live_player_not_active";
                return false;
            }
            if (surfaceHandle == IntPtr.Zero || surfaceGeneration <= 0)
            {
                failureReason = "invalid_surface_handle";
                return false;
            }
            if (expectedRequestId > 0 && expectedRequestId != _activeRequestId)
            {
                failureReason = "stale_request_id";
                return false;
            }

            if (_isDirectSurfaceBound && _boundSurfaceHandle == surfaceHandle && _boundSurfaceGeneration == surfaceGeneration)
            {
                return true;
            }

            // Surface recreation without prior invalidation: synchronously unbind old surface first.
            if (_isDirectSurfaceBound)
            {
                int oldSurfGen = _boundSurfaceGeneration;
                _isDirectSurfaceBound = false;
                _isDirectFirstFrameReported = false;
                _boundSurfaceGeneration = 0;
                _boundSurfaceHandle = IntPtr.Zero;
                _directFirstFrameElapsed = 0f;
                _bridge.ClearExternalSurfaceSync(oldSurfGen, restoreInternalSurface: false);
                _directUnbindCount++;
            }

            if (!_bridge.TryBindExternalSurface(surfaceHandle, surfaceGeneration, _activeLiveGeneration, out string bindFail))
            {
                failureReason = string.IsNullOrEmpty(bindFail) ? "native_bind_failed" : bindFail;
                _lastFallbackReason = failureReason;
                return false;
            }

            _isDirectSurfaceBound = true;
            _boundSurfaceHandle = surfaceHandle;
            _boundSurfaceGeneration = surfaceGeneration;
            _directBindCount++;
            _directFirstFrameElapsed = 0f;
            _lastFallbackReason = "";

            // Hot-swap mid-stream: if the active generation already rendered frames, AndroidLivePlayer
            // sets FlagDirectFirstFrame immediately during bind.
            if (_bridge.ReadLiveFlags(out int flags, out int curGen)
                && curGen == _activeLiveGeneration
                && (flags & FlagDirectSurfaceActive) != 0
                && (flags & FlagDirectFirstFrame) != 0)
            {
                _isDirectFirstFrameReported = true;
                DirectFirstFrameArrived?.Invoke(_activeRequestId, _boundSurfaceGeneration);
            }

            return true;
        }

        public void UnbindSurfaceSync(int surfaceGeneration, bool restoreInternalSurface, string reason)
        {
            if (_disposed) return;

            // Reject stale unbinds for superseded surface generations.
            if (surfaceGeneration > 0 && _isDirectSurfaceBound && _boundSurfaceGeneration != surfaceGeneration)
            {
                return;
            }

            if (!_isDirectSurfaceBound)
            {
                if (surfaceGeneration <= 0)
                {
                    _bridge.ClearExternalSurfaceSync(0, restoreInternalSurface);
                }
                return;
            }

            int genToClear = surfaceGeneration > 0 ? surfaceGeneration : _boundSurfaceGeneration;
            _isDirectSurfaceBound = false;
            _isDirectFirstFrameReported = false;
            _boundSurfaceGeneration = 0;
            _boundSurfaceHandle = IntPtr.Zero;
            _directFirstFrameElapsed = 0f;
            if (!string.IsNullOrEmpty(reason))
            {
                _lastFallbackReason = reason;
            }

            _bridge.ClearExternalSurfaceSync(genToClear, restoreInternalSurface);
            _directUnbindCount++;
        }

        public bool ShouldSkipReadbackUpload()
        {
            return _isNativeLiveActive && _isDirectSurfaceBound;
        }

        public void RecordReadbackUpload()
        {
            _totalReadbackUploads++;
            if (_isDirectSurfaceBound)
            {
                _readbackUploadsWhileDirect++;
            }
        }

        public void Tick(float unscaledDeltaTime, bool isPrepared, bool isPlaying, bool isAppFocused)
        {
            if (_disposed || !_isNativeLiveActive || !_isDirectSurfaceBound)
            {
                return;
            }

            if (!_bridge.ReadLiveFlags(out int flags, out int curGen))
            {
                return;
            }

            // Ignore stale/mismatched generation state.
            if (curGen != _activeLiveGeneration)
            {
                return;
            }

            // Native player fell back or invalidated external surface on its own (e.g., Surface became invalid).
            if ((flags & FlagDirectSurfaceActive) == 0)
            {
                int lostSurfGen = _boundSurfaceGeneration;
                long reqId = _activeRequestId;
                _isDirectSurfaceBound = false;
                _isDirectFirstFrameReported = false;
                _boundSurfaceGeneration = 0;
                _boundSurfaceHandle = IntPtr.Zero;
                _directFirstFrameElapsed = 0f;
                _directUnbindCount++;
                _lastFallbackReason = ReasonNativeSurfaceLost;
                DirectFallbackTriggered?.Invoke(reqId, lostSurfGen, ReasonNativeSurfaceLost);
                return;
            }

            if ((flags & FlagDirectFirstFrame) != 0)
            {
                if (!_isDirectFirstFrameReported)
                {
                    _isDirectFirstFrameReported = true;
                    _directFirstFrameElapsed = 0f;
                    DirectFirstFrameArrived?.Invoke(_activeRequestId, _boundSurfaceGeneration);
                }
                return;
            }

            // Count direct first-frame timeout ONLY while prepared, playing, and focused.
            if (isPrepared && isPlaying && isAppFocused)
            {
                _directFirstFrameElapsed += unscaledDeltaTime > 0f ? unscaledDeltaTime : 0f;
                if (_directFirstFrameElapsed >= _firstFrameTimeoutSeconds)
                {
                    int timedOutSurfGen = _boundSurfaceGeneration;
                    long reqId = _activeRequestId;
                    UnbindSurfaceSync(timedOutSurfGen, restoreInternalSurface: true, reason: ReasonFirstFrameTimeout);
                    DirectFallbackTriggered?.Invoke(reqId, timedOutSurfGen, ReasonFirstFrameTimeout);
                }
            }
        }

        public string FormatDiagnosticLine()
        {
            string fb = string.IsNullOrEmpty(_lastFallbackReason) ? "none" : _lastFallbackReason;
            return string.Format(
                "LiveDirect active={0} ff={1} gen={2} surfGen={3} bind={4} unbind={5} rb={6} rbDirect={7} fb={8}",
                _isDirectSurfaceBound ? 1 : 0,
                _isDirectFirstFrameReported ? 1 : 0,
                _activeLiveGeneration,
                _boundSurfaceGeneration,
                _directBindCount,
                _directUnbindCount,
                _totalReadbackUploads,
                _readbackUploadsWhileDirect,
                fb);
        }

        public void Dispose()
        {
            if (_disposed) return;
            if (_isDirectSurfaceBound)
            {
                int surfGen = _boundSurfaceGeneration;
                _isDirectSurfaceBound = false;
                _isDirectFirstFrameReported = false;
                _boundSurfaceGeneration = 0;
                _boundSurfaceHandle = IntPtr.Zero;
                _bridge.ClearExternalSurfaceSync(surfGen, restoreInternalSurface: false);
                _directUnbindCount++;
            }
            _isNativeLiveActive = false;
            _disposed = true;
        }
    }
}
