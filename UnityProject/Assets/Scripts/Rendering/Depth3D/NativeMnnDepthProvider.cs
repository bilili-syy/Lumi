using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Unity.Collections;
using UnityEngine;

namespace PhotonVR.Rendering.Depth3D
{
    // One instance per worker session. A new video only resets the model's temporal state.
    internal struct OpenClWatchdog
    {
        private int _warmup, _consecutiveSlow;

        internal void Interrupt() => _consecutiveSlow = 0;

        internal bool IsTooSlow(float ms)
        {
            if (_warmup < 3)
            {
                ++_warmup;
                return false;
            }
            _consecutiveSlow = ms > 250f ? _consecutiveSlow + 1 : 0;
            return _consecutiveSlow >= 3;
        }
    }

    /// <summary>
    /// Native C ABI depth inference provider backed by libphoton_depth.so (Android ARM64 MNN)
    /// and photon_depth.dll (Windows x64 Editor ONNX Runtime).
    ///
    /// Ownership & Concurrency Invariants:
    /// - The native handle is strictly created, used, reset, and destroyed exclusively on the
    ///   dedicated background worker thread (eliminates Dispose timeout UAF, local leak windows, and double-free).
    /// - Uses lock(_sync) + Monitor.Wait/PulseAll (zero disposable wait-handle races).
    /// - 1-slot latest-frame mailbox drops stale intermediate frames without queuing.
    /// - Retry requests arriving while a previous worker is winding down are latched via _pendingRestart
    ///   so retries are never silently lost.
    /// </summary>
    public sealed class NativeMnnDepthProvider : IVideoDepthProvider
    {
        public const int DefaultInputWidth = 320;
        public const int DefaultInputHeight = 192;
        public const int DefaultNumThreads = 2;
        public const int MaxConsecutiveErrors = 5;

        private const int OpenClErrorLimit = 2;
        // A toggle can recreate this provider. Keep the downgrade per model for this process only.
        private static volatile bool _forceCpuFallback;
        private const int BackendCpu = 0;
        private const int BackendOpenCL = 1;
        // Quest's Vulkan renderer can starve OpenCL. Start on two CPU threads without a watchdog delay.
        private const int PreferredBackend = BackendCpu;

        [DllImport("photon_depth", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr photon_depth_create(
            [MarshalAs(UnmanagedType.LPUTF8Str)] string modelPath,
            int width,
            int height,
            int numThreads,
            int backendPreference,
            byte[] errBuf,
            int errBufLen);

        [DllImport("photon_depth", CallingConvention = CallingConvention.Cdecl)]
        private static extern void photon_depth_destroy(IntPtr handle);

        [DllImport("photon_depth", CallingConvention = CallingConvention.Cdecl)]
        private static extern void photon_depth_reset_stabilizer(IntPtr handle);

        [DllImport("photon_depth", CallingConvention = CallingConvention.Cdecl)]
        private static extern int photon_depth_infer_rgba8(
            IntPtr handle,
            byte[] rgba,
            int strideBytes,
            int flipY,
            byte[] outNearR8,
            out float outInferMs,
            out int outSceneCut);

        [DllImport("photon_depth", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr photon_depth_backend_name(IntPtr handle);

        private readonly int _width;
        private readonly int _height;
        private readonly int _numThreads;
        private readonly string _streamingAssetsPath;
        private readonly string _persistentDataPath;
        private readonly string _dataPath;

        private readonly object _sync = new object();

        private readonly byte[] _pendingRgba;
        private readonly byte[] _workerRgba;
        private readonly byte[] _workerOutR8;
        private readonly byte[] _readyR8;

        private Thread _workerThread;
        private bool _workerRunning;
        private bool _pendingRestart;

        private volatile bool _initializedRequested;
        private volatile bool _isInitializing;
        private volatile bool _isReady;
        private volatile bool _hasInitFailed;
        private volatile bool _disposing;
        private volatile bool _disposed;
        private volatile string _backendName = "uninitialized";
        private volatile string _lastError = string.Empty;
        private float _lastInferMs;
        private long _completedFrames;
        private int _consecutiveErrors;

        // Mailbox state protected by _sync
        private long _activeDepthVersion = -1;
        private bool _hasPendingInput;
        private long _pendingVersion = -1;
        private bool _pendingFlipY = true;
        private bool _pendingRotated;
        private bool _pendingResetStabilizer;

        private bool _hasReadyOutput;
        private long _readyVersion = -1;
        private bool _readyRotated;
        private float _readyInferMs;
        private bool _readySceneCut;

        private string _resolvedModelPath;
        private bool _stagingFailedSignal;

        public int InputWidth => _width;
        public int InputHeight => _height;
        public bool IsReady => _isReady && !_disposing && _consecutiveErrors < MaxConsecutiveErrors;
        public bool IsInitializing => _isInitializing && !_disposing;
        public bool HasInitFailed => _hasInitFailed;
        public int ConsecutiveErrors => Volatile.Read(ref _consecutiveErrors);
        public bool IsHealthy => IsReady && !_hasInitFailed && ConsecutiveErrors < MaxConsecutiveErrors;
        public string BackendName => _backendName;
        public string LastError => _lastError;
        public float LastInferMs => _lastInferMs;
        public long CompletedFrames => Interlocked.Read(ref _completedFrames);

        public NativeMnnDepthProvider(
            int width = DefaultInputWidth,
            int height = DefaultInputHeight,
            int numThreads = DefaultNumThreads)
        {
            _width = Mathf.Max(16, width);
            _height = Mathf.Max(16, height);
            _numThreads = Mathf.Clamp(numThreads, 1, 4);

            // Capture Unity paths on the main thread during construction.
            _streamingAssetsPath = Application.streamingAssetsPath;
            _persistentDataPath = Application.persistentDataPath;
            _dataPath = Application.dataPath;

            int rgbaBytes = _width * _height * 4;
            int r8Bytes = _width * _height;
            _pendingRgba = new byte[rgbaBytes];
            _workerRgba = new byte[rgbaBytes];
            _workerOutR8 = new byte[r8Bytes];
            _readyR8 = new byte[r8Bytes];
        }

        public void EnsureInitialized()
        {
            lock (_sync)
            {
                if (_disposing || _disposed || _initializedRequested || _workerRunning)
                {
                    return;
                }
                StartWorkerLocked();
            }
        }

        public void RetryInitialize()
        {
            lock (_sync)
            {
                if (_disposing || _disposed)
                {
                    return;
                }
                if (_workerRunning && _isReady && _consecutiveErrors < MaxConsecutiveErrors)
                {
                    return;
                }
                if (_workerRunning)
                {
                    // Latch restart request so the winding-down worker immediately spawns a fresh
                    // worker in its finally block once the old native handle is destroyed.
                    _pendingRestart = true;
                    _hasInitFailed = false;
                    _stagingFailedSignal = false;
                    _isInitializing = true;
                    _lastError = string.Empty;
                    Monitor.PulseAll(_sync);
                    return;
                }

                _pendingRestart = false;
                _hasInitFailed = false;
                _stagingFailedSignal = false;
                _consecutiveErrors = 0;
                _lastError = string.Empty;
                _initializedRequested = false;
                StartWorkerLocked();
            }
        }

        private void StartWorkerLocked()
        {
            _initializedRequested = true;
            _isInitializing = true;
            _hasInitFailed = false;
            _isReady = false;
            _stagingFailedSignal = false;
            _consecutiveErrors = 0;
            _lastError = string.Empty;
            _workerRunning = true;

            _workerThread = new Thread(WorkerLoop)
            {
                Name = "PhotonDepth3DWorker",
                IsBackground = true
            };
            _workerThread.Start();
        }

        /// <summary>
        /// Supplies the verified local filesystem model path (used by Android Staging coroutine).
        /// </summary>
        public void SetPreparedModelPath(string localModelPath)
        {
            if (string.IsNullOrEmpty(localModelPath)) return;
            lock (_sync)
            {
                _resolvedModelPath = localModelPath;
                _stagingFailedSignal = false;
                Monitor.PulseAll(_sync);
            }
        }

        /// <summary>
        /// Notifies the worker that external model staging failed so it does not wait until timeout.
        /// </summary>
        public void NotifyModelStagingFailed(string reason)
        {
            lock (_sync)
            {
                _resolvedModelPath = null;
                _stagingFailedSignal = true;
                _lastError = string.IsNullOrEmpty(reason) ? "Model staging failed" : reason;
                _hasInitFailed = true;
                _isInitializing = false;
                _initializedRequested = false;
                Monitor.PulseAll(_sync);
            }
        }

        public void NotifyVideoChanged(long depthVersion)
        {
            lock (_sync)
            {
                _activeDepthVersion = depthVersion;
                _hasPendingInput = false;
                _hasReadyOutput = false;
                _readyVersion = -1;
                _pendingResetStabilizer = true;
                Monitor.PulseAll(_sync);
            }
        }

        public bool SubmitRgbaFrame(
            NativeArray<byte> rgba,
            int width,
            int height,
            bool flipY,
            long depthVersion,
            bool rotatedPortrait)
        {
            if (!IsHealthy || !rgba.IsCreated)
            {
                return false;
            }
            int expectedBytes = _width * _height * 4;
            if (width != _width || height != _height || rgba.Length < expectedBytes)
            {
                return false;
            }

            lock (_sync)
            {
                if (_disposing || !_isReady || _consecutiveErrors >= MaxConsecutiveErrors || depthVersion != _activeDepthVersion)
                {
                    return false;
                }
                NativeArray<byte>.Copy(rgba, 0, _pendingRgba, 0, expectedBytes);
                _pendingVersion = depthVersion;
                _pendingFlipY = flipY;
                _pendingRotated = rotatedPortrait;
                _hasPendingInput = true;
                Monitor.Pulse(_sync);
            }
            return true;
        }

        public bool TryConsumeLatest(
            long expectedDepthVersion,
            byte[] destR8,
            out bool rotatedPortrait,
            out float inferMs,
            out bool sceneCut)
        {
            rotatedPortrait = false;
            inferMs = 0f;
            sceneCut = false;

            if (destR8 == null || destR8.Length < _readyR8.Length)
            {
                return false;
            }

            lock (_sync)
            {
                if (!_hasReadyOutput)
                {
                    return false;
                }
                if (_readyVersion != expectedDepthVersion)
                {
                    _hasReadyOutput = false;
                    return false;
                }
                Buffer.BlockCopy(_readyR8, 0, destR8, 0, _readyR8.Length);
                rotatedPortrait = _readyRotated;
                inferMs = _readyInferMs;
                sceneCut = _readySceneCut;
                _hasReadyOutput = false;
                return true;
            }
        }

        private void WorkerLoop()
        {
            // Strictly thread-local native handle: ONLY this worker thread may create, use, or destroy it.
            IntPtr nativeHandle = IntPtr.Zero;
            try
            {
                if (!InitializeNativeHandleOnWorker(ref nativeHandle) || nativeHandle == IntPtr.Zero)
                {
                    return;
                }

                int strideBytes = _width * 4;
                var watchdog = new OpenClWatchdog();
                while (true)
                {
                    bool doReset = false;
                    bool hasWork = false;
                    long workVersion = -1;
                    bool workFlipY = true;
                    bool workRotated = false;

                    lock (_sync)
                    {
                        while (!_disposing && !_pendingRestart && !_pendingResetStabilizer && !_hasPendingInput && _consecutiveErrors < MaxConsecutiveErrors)
                        {
                            Monitor.Wait(_sync, 50);
                        }

                        if (_disposing || _pendingRestart || _consecutiveErrors >= MaxConsecutiveErrors)
                        {
                            break;
                        }

                        if (_pendingResetStabilizer)
                        {
                            doReset = true;
                            _pendingResetStabilizer = false;
                        }

                        if (_hasPendingInput)
                        {
                            Buffer.BlockCopy(_pendingRgba, 0, _workerRgba, 0, _workerRgba.Length);
                            workVersion = _pendingVersion;
                            workFlipY = _pendingFlipY;
                            workRotated = _pendingRotated;
                            _hasPendingInput = false;
                            hasWork = true;
                        }
                    }

                    if (_disposing) break;
                    string failure = null;
                    float inferMs = 0f;
                    int sceneCutInt = 0;
                    try
                    {
                        if (doReset) photon_depth_reset_stabilizer(nativeHandle);
                        if (!hasWork) continue;
                        int rc = photon_depth_infer_rgba8(nativeHandle, _workerRgba, strideBytes,
                            workFlipY ? 1 : 0, _workerOutR8, out inferMs, out sceneCutInt);
                        if (rc != 0) failure = "photon_depth_infer_rgba8 failed rc=" + rc;
                    }
                    catch (Exception ex)
                    {
                        failure = "Depth inference exception: " + ex.Message;
                    }

                    if (failure != null)
                    {
                        watchdog.Interrupt();
                        int errs = Interlocked.Increment(ref _consecutiveErrors);
                        _lastError = failure + " (consecutive=" + errs + ")";
                        Debug.LogWarning("[PhotonDepth3D] " + _lastError);
                        // The native session may already have fallen back during creation.
                        if (_backendName == "mnn-opencl" && errs >= OpenClErrorLimit)
                        {
                            _forceCpuFallback = true;
                            _isInitializing = true;
                            _isReady = false;
                            DestroyHandleOnWorker(ref nativeHandle);
                            Interlocked.Exchange(ref _consecutiveErrors, 0);
                            _lastError = string.Empty;
                            if (_disposing || !InitializeNativeHandleOnWorker(ref nativeHandle)) break;
                            Debug.LogWarning("[PhotonDepth3D] OpenCL runtime failure -> fell back to mnn-cpu");
                        }
                        else if (errs >= MaxConsecutiveErrors)
                        {
                            _isReady = false;
                            break;
                        }
                        continue;
                    }

                    Interlocked.Exchange(ref _consecutiveErrors, 0);
                    _lastError = string.Empty;
                    bool tooSlow = _backendName == "mnn-opencl" && watchdog.IsTooSlow(inferMs);
                    _lastInferMs = inferMs;
                    Interlocked.Increment(ref _completedFrames);

                    lock (_sync)
                    {
                        if (!_disposing && !_pendingRestart && workVersion == _activeDepthVersion)
                        {
                            Buffer.BlockCopy(_workerOutR8, 0, _readyR8, 0, _readyR8.Length);
                            _readyVersion = workVersion;
                            _readyRotated = workRotated;
                            _readyInferMs = inferMs;
                            _readySceneCut = sceneCutInt != 0;
                            _hasReadyOutput = true;
                        }
                    }

                    if (tooSlow)
                    {
                        Debug.LogWarning($"[PhotonDepth3D] OpenCL too slow ({inferMs:F1} ms) -> falling back to mnn-cpu");
                        _forceCpuFallback = true;
                        DestroyHandleOnWorker(ref nativeHandle);
                        if (_disposing || !InitializeNativeHandleOnWorker(ref nativeHandle)) break;
                    }
                }
            }
            catch (DllNotFoundException ex)
            {
                MarkInitFailure("Native plugin photon_depth not found: " + ex.Message);
            }
            catch (EntryPointNotFoundException ex)
            {
                MarkInitFailure("Native plugin photon_depth entry point missing: " + ex.Message);
            }
            catch (Exception ex)
            {
                MarkInitFailure("Worker exception: " + ex.Message);
            }
            finally
            {
                _isReady = false;
                DestroyHandleOnWorker(ref nativeHandle);

                lock (_sync)
                {
                    _workerRunning = false;
                    if (!_disposing && _pendingRestart)
                    {
                        _pendingRestart = false;
                        StartWorkerLocked();
                    }
                    else
                    {
                        _isInitializing = false;
                        if (!_disposing)
                        {
                            _initializedRequested = false;
                        }
                    }
                    Monitor.PulseAll(_sync);
                }
            }
        }

        private static void DestroyHandleOnWorker(ref IntPtr handle)
        {
            IntPtr owned = handle;
            handle = IntPtr.Zero;
            if (owned == IntPtr.Zero) return;
            try { photon_depth_destroy(owned); }
            catch (Exception ex) { Debug.LogWarning("[PhotonDepth3D] Native destroy warning: " + ex.Message); }
        }

        private void MarkInitFailure(string message)
        {
            _lastError = message;
            _hasInitFailed = true;
            _isReady = false;
            _isInitializing = false;
            Debug.LogWarning("[PhotonDepth3D] " + message);
        }

        private bool InitializeNativeHandleOnWorker(ref IntPtr nativeHandle)
        {
            string modelPath = ResolveModelPathOnWorker();
            if (_disposing)
            {
                return false;
            }
            if (string.IsNullOrEmpty(modelPath) || !File.Exists(modelPath))
            {
                MarkInitFailure("Depth model file not found: " + (modelPath ?? "<null>"));
                return false;
            }

            var errBuf = new byte[512];
            // Assign directly to outer ref parameter immediately so WorkerLoop's finally block
            // always owns and destroys the handle even if any subsequent call throws.
            bool forceCpu = _forceCpuFallback;
            int threads = forceCpu ? DefaultNumThreads : _numThreads;
            nativeHandle = photon_depth_create(
                modelPath,
                _width,
                _height,
                threads,
                forceCpu ? BackendCpu : PreferredBackend,
                errBuf,
                errBuf.Length);

            if (nativeHandle == IntPtr.Zero)
            {
                int zeroIdx = Array.IndexOf(errBuf, (byte)0);
                int len = zeroIdx >= 0 ? zeroIdx : errBuf.Length;
                string detail = len > 0 ? Encoding.UTF8.GetString(errBuf, 0, len) : "unknown native error";
                MarkInitFailure("photon_depth_create failed: " + detail);
                return false;
            }

            IntPtr namePtr = photon_depth_backend_name(nativeHandle);
            _backendName = namePtr != IntPtr.Zero
                ? (Marshal.PtrToStringAnsi(namePtr) ?? "unknown")
                : "unknown";
            _hasInitFailed = false;
            _isInitializing = false;
            _isReady = true;
            Debug.Log("[PhotonDepth3D] Initialized backend=" + _backendName + " model=" + Path.GetFileName(modelPath) +
                      " input=" + _width + "x" + _height + " threads=" + threads);
            return true;
        }

        private string ResolveModelPathOnWorker()
        {
            lock (_sync)
            {
                if (!string.IsNullOrEmpty(_resolvedModelPath))
                {
                    return _resolvedModelPath;
                }
                if (_stagingFailedSignal)
                {
                    return string.Empty;
                }
            }

#if UNITY_ANDROID && !UNITY_EDITOR
            int waitMs = 0;
            lock (_sync)
            {
                while (!_disposing && !_pendingRestart && string.IsNullOrEmpty(_resolvedModelPath) && !_stagingFailedSignal && waitMs < 15000)
                {
                    Monitor.Wait(_sync, 50);
                    waitMs += 50;
                }
                return (!_disposing && !_stagingFailedSignal) ? _resolvedModelPath : string.Empty;
            }
#else
            string streamingOnnx = Path.Combine(_streamingAssetsPath, "Depth3D", "zipdepth_320x192.onnx");
            if (File.Exists(streamingOnnx))
            {
                return streamingOnnx;
            }

            string artifactFallback = Path.GetFullPath(
                Path.Combine(_dataPath, "..", "..", "artifacts", "poc-2d3d", "zipdepth_320x192.onnx"));
            if (File.Exists(artifactFallback))
            {
                return artifactFallback;
            }
            return streamingOnnx;
#endif
        }

        public void Dispose()
        {
            Thread workerToJoin;
            lock (_sync)
            {
                if (_disposed)
                {
                    return;
                }
                _disposed = true;
                _disposing = true;
                _pendingRestart = false;
                _isReady = false;
                _isInitializing = false;
                workerToJoin = _workerThread;
                _workerThread = null;
                Monitor.PulseAll(_sync);
            }

            // Lightweight join only: NEVER destroy nativeHandle on the main thread.
            // Only the worker destroys handles, including during a backend switch.
            if (workerToJoin != null && workerToJoin.IsAlive)
            {
                workerToJoin.Join(400);
            }
        }
    }
}
