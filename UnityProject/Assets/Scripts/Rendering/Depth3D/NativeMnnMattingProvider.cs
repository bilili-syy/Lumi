using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Unity.Collections;
using UnityEngine;

namespace PhotonVR.Rendering.Depth3D
{
    /// <summary>
    /// Native C ABI portrait matting provider backed by libphoton_depth.so (Android ARM64 MNN)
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
    public sealed class NativeMnnMattingProvider : IDisposable
    {
        public const int DefaultInputWidth = 256;
        public const int DefaultInputHeight = 256;
        public const int DefaultNumThreads = 2;
        public const int MaxConsecutiveErrors = 5;

        private const int OpenClErrorLimit = 2;
        // A toggle can recreate this provider. Keep the downgrade per model for this process only.
        private static volatile bool _forceCpuFallback;
        private const int BackendCpu = 0;
        private const int BackendOpenCL = 1;
#if UNITY_ANDROID && !UNITY_EDITOR
        private const int PreferredBackend = BackendOpenCL;
#else
        private const int PreferredBackend = BackendCpu;
#endif

        [DllImport("photon_depth", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr photon_matting_create(
            [MarshalAs(UnmanagedType.LPUTF8Str)] string modelPath,
            int width,
            int height,
            int numThreads,
            int backendPreference,
            byte[] errBuf,
            int errBufLen);

        [DllImport("photon_depth", CallingConvention = CallingConvention.Cdecl)]
        private static extern void photon_matting_destroy(IntPtr handle);

        [DllImport("photon_depth", CallingConvention = CallingConvention.Cdecl)]
        private static extern void photon_matting_reset_state(IntPtr handle);

        [DllImport("photon_depth", CallingConvention = CallingConvention.Cdecl)]
        private static extern int photon_matting_infer_rgba8(
            IntPtr handle,
            byte[] rgba,
            int strideBytes,
            int flipY,
            byte[] outAlphaR8,
            out float outInferMs,
            out int outSceneCut);

        [DllImport("photon_depth", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr photon_matting_backend_name(IntPtr handle);

        private const int Pixels = DefaultInputWidth * DefaultInputHeight;
        private readonly object _sync = new object();
        private byte[] _pending = new byte[Pixels * 4], _input = new byte[Pixels * 4];
        private byte[] _output = new byte[Pixels], _ready = new byte[Pixels];
        private Thread _worker;
        private string _modelPath;
        private bool _pendingRestart, _reset, _hasInput, _hasOutput;
        private long _version;
        private float _readyMs;
        private bool _readyCut;
        private volatile bool _disposed, _isReady;
        private volatile string _error, _backend;

        public bool IsHealthy => !_disposed && _isReady && _error == null;
        public string LastError => _error;
        public string BackendName => _backend;

        // Called only after staging/verification, so the worker never touches Unity paths.
        public void StartOrRetry(string modelPath)
        {
            lock (_sync)
            {
                if (_disposed || IsHealthy) return;
                _modelPath = modelPath;
                _error = null;
                if (_worker != null)
                {
                    _pendingRestart = true;
                    Monitor.PulseAll(_sync);
                }
                else StartWorkerLocked();
            }
        }

        private void StartWorkerLocked()
        {
            _pendingRestart = false;
            _hasInput = _hasOutput = false;
            _error = null;
            _worker = new Thread(WorkerLoop) { Name = "PhotonMattingWorker", IsBackground = true };
            _worker.Start();
        }

        public void NotifyVideoChanged(long version)
        {
            lock (_sync)
            {
                _version = version;
                _reset = true;
                _hasInput = _hasOutput = false;
                Monitor.PulseAll(_sync);
            }
        }

        public void SubmitRgbaFrame(NativeArray<byte> rgba, long version)
        {
            lock (_sync)
            {
                if (!IsHealthy || version != _version || !rgba.IsCreated || rgba.Length != _pending.Length) return;
                rgba.CopyTo(_pending);
                _hasInput = true;
                Monitor.PulseAll(_sync);
            }
        }

        public bool TryConsumeLatest(long version, byte[] dest, out float ms, out bool cut)
        {
            lock (_sync)
            {
                ms = _readyMs;
                cut = _readyCut;
                if (!IsHealthy || !_hasOutput || version != _version) return false;
                Buffer.BlockCopy(_ready, 0, dest, 0, Pixels);
                _hasOutput = false;
                return true;
            }
        }

        private static void DestroyHandleOnWorker(ref IntPtr handle)
        {
            IntPtr owned = handle;
            handle = IntPtr.Zero;
            if (owned == IntPtr.Zero) return;
            try { photon_matting_destroy(owned); }
            catch (Exception ex) { Debug.LogWarning("[PhotonMatting] Native destroy warning: " + ex.Message); }
        }

        private void InitializeNativeHandleOnWorker(string path, ref IntPtr nativeHandle)
        {
            if (!File.Exists(path)) throw new FileNotFoundException("Missing RVM model: " + path);
            byte[] error = new byte[512];
            nativeHandle = photon_matting_create(path, DefaultInputWidth, DefaultInputHeight,
                DefaultNumThreads, _forceCpuFallback ? BackendCpu : PreferredBackend, error, error.Length);
            if (nativeHandle == IntPtr.Zero)
                throw new InvalidOperationException("RVM initialization failed: " + Encoding.UTF8.GetString(error).TrimEnd('\0'));
            _backend = Marshal.PtrToStringAnsi(photon_matting_backend_name(nativeHandle));
            _isReady = true;
        }

        private void WorkerLoop()
        {
            IntPtr nativeHandle = IntPtr.Zero;
            try
            {
                string path;
                lock (_sync) path = _modelPath;
                InitializeNativeHandleOnWorker(path, ref nativeHandle);
                int failures = 0;
                var watchdog = new OpenClWatchdog();
                while (true)
                {
                    bool reset, infer;
                    long version;
                    lock (_sync)
                    {
                        while (!_disposed && !_pendingRestart && !_reset && !_hasInput) Monitor.Wait(_sync);
                        if (_disposed || _pendingRestart) return;
                        version = _version;
                        reset = _reset;
                        infer = _hasInput;
                        _reset = _hasInput = false;
                        if (infer) Swap(ref _pending, ref _input);
                    }
                    string failure = null;
                    float ms = 0f;
                    int cut = 0;
                    try
                    {
                        if (reset) photon_matting_reset_state(nativeHandle);
                        if (!infer) continue;
                        int rc = photon_matting_infer_rgba8(nativeHandle, _input, DefaultInputWidth * 4,
                            flipY: 1, _output, out ms, out cut);
                        if (rc != 0) failure = "RVM inference failed rc=" + rc;
                    }
                    catch (Exception ex)
                    {
                        failure = "RVM inference exception: " + ex.Message;
                    }

                    if (failure != null)
                    {
                        watchdog.Interrupt();
                        ++failures;
                        Debug.LogWarning("[PhotonMatting] " + failure + " (consecutive=" + failures + ")");
                        if (_backend == "mnn-opencl" && failures >= OpenClErrorLimit)
                        {
                            _forceCpuFallback = true;
                            _isReady = false;
                            DestroyHandleOnWorker(ref nativeHandle);
                            if (_disposed) return;
                            failures = 0;
                            InitializeNativeHandleOnWorker(path, ref nativeHandle);
                            Debug.LogWarning("[PhotonMatting] OpenCL runtime failure -> fell back to mnn-cpu");
                        }
                        else if (failures >= MaxConsecutiveErrors)
                            throw new InvalidOperationException(failure);
                        else if (infer)
                        {
                            lock (_sync) _reset = true;
                        }
                        continue;
                    }

                    failures = 0;
                    bool tooSlow = _backend == "mnn-opencl" && watchdog.IsTooSlow(ms);
                    lock (_sync)
                    {
                        if (!_disposed && !_pendingRestart && version == _version)
                        {
                            Swap(ref _output, ref _ready);
                            _readyMs = ms;
                            _readyCut = cut != 0;
                            _hasOutput = true;
                        }
                    }

                    if (tooSlow)
                    {
                        Debug.LogWarning($"[PhotonMatting] OpenCL too slow ({ms:F1} ms) -> falling back to mnn-cpu");
                        _forceCpuFallback = true;
                        DestroyHandleOnWorker(ref nativeHandle);
                        if (_disposed) return;
                        InitializeNativeHandleOnWorker(path, ref nativeHandle);
                    }
                }
            }
            catch (Exception ex)
            {
                _isReady = false;
                _error = ex.Message;
                Debug.LogWarning("[PhotonMatting] " + ex.Message);
            }
            finally
            {
                _isReady = false;
                DestroyHandleOnWorker(ref nativeHandle);
                lock (_sync)
                {
                    _worker = null;
                    if (!_disposed && _pendingRestart) StartWorkerLocked();
                    Monitor.PulseAll(_sync);
                }
            }
        }

        private static void Swap(ref byte[] a, ref byte[] b)
        {
            var tmp = a;
            a = b;
            b = tmp;
        }

        public void Dispose()
        {
            Thread worker;
            lock (_sync)
            {
                if (_disposed) return;
                _disposed = true;
                _pendingRestart = false;
                worker = _worker;
                Monitor.PulseAll(_sync);
            }
            worker?.Join(400);
        }
    }
}
