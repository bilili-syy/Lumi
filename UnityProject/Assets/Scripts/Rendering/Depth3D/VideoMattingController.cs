using System;
using System.Collections;
using System.IO;
using System.Security.Cryptography;
using PhotonVR.Core;
using PhotonVR.Playback;
using UnityEngine;
using UnityEngine.Networking;
using UnityEngine.Rendering;

namespace PhotonVR.Rendering.Depth3D
{
    public sealed class VideoMattingController : MonoBehaviour
    {
        private const int InferWidth = NativeMnnMattingProvider.DefaultInputWidth;
        private const int InferHeight = NativeMnnMattingProvider.DefaultInputHeight;
        private const double SeekJumpThresholdSeconds = 0.35;
        private const float SeekNewFrameTimeoutSeconds = 0.50f;
        [SerializeField] private Shader preprocessShader;
        [SerializeField] private SpatialScreenController screenController;
        [SerializeField] private UnityVideoPlayerBackend videoBackend;
        private PortraitMattingSettingsStore _settings;
        private NativeMnnMattingProvider _provider;
        [SerializeField] private VideoDepth3DController depthController;
        private Texture2D _matteTex, _portraitReliefTex;
        private PortraitReliefBuilder _reliefBuilder;
        private byte[] _reliefR8;
        private bool _usingDepthDetail;
        public Texture2D PortraitReliefTexture => _portraitReliefTex;
        private byte[] _uploadR8;
        private RenderTexture _preprocessRt;
        private Material _preprocessMat;
        private long _matteVersion, _request = -1, _submittedFrame = -1;
        private bool _eligible, _yield, _readbackInFlight, _forceRestage;
        private float _nextSubmit, _nextLog, _sumMs;
        private int _samples, _readbackFailures;
        private string _failure;
        private Action<AsyncGPUReadbackRequest> _callback;
        private long _readbackVersion;
        // Track playback time, seeking state, and geometry to invalidate stale masks immediately
        private bool _hasObservedVideoTime;
        private double _lastObservedVideoTimeSec;
        private bool _wasSeeking;
        private bool _awaitingPostSeekFrame;
        private long _seekStartFrameIndex = -1;
        private float _postSeekWaitStartTime;
        private int _lastGeometryRotDeg = -1;
        private bool _lastGeometryFlipY;
        private int _lastGeometryW = -1;
        private int _lastGeometryH = -1;

        public bool IsUserEnabled { get; private set; }
        public bool HasValidMatteForCurrentRequest { get; private set; }
        public bool IsProviderReady => _provider != null && _provider.IsHealthy;
        public string LastError => _failure ?? _provider?.LastError;
        public bool IsUnhealthy => LastError != null;
        public bool ShouldYieldCompositionLayer => isActiveAndEnabled && IsUserEnabled && _eligible && !IsUnhealthy;
        public event Action<bool> YieldCompositionLayerChanged;
        public Texture2D MatteTexture => _matteTex;
        public long MatteVersion => _matteVersion;
        public float LastInferMs { get; private set; }

        public void Configure(SpatialScreenController screen, UnityVideoPlayerBackend backend, Shader preprocess = null)
        {
            screenController = screen;
            videoBackend = backend;
            if (preprocess != null) preprocessShader = preprocess;
        }

        // Binding never enables ZipDepth. The matte stream only consumes an already active provider.
        public void BindDepthController(VideoDepth3DController depth)
        {
            if (depthController != null && depthController != depth) depthController.PortraitPriority = false;
            depthController = depth;
            if (depthController != null) depthController.PortraitPriority = ShouldYieldCompositionLayer;
        }

        public void Initialize(PortraitMattingSettingsStore settings = null)
        {
            if (_settings != null) return;
            _settings = settings ?? new PortraitMattingSettingsStore(PlayerPrefsDepth3DSettingsStorage.Instance);
            IsUserEnabled = _settings.LoadEnabled();
            if (IsUserEnabled && isActiveAndEnabled) Begin();
        }

        public void SetUserEnabled(bool enabled)
        {
            Initialize();
            if (IsUserEnabled == enabled)
            {
                if (enabled && IsUnhealthy && isActiveAndEnabled)
                {
                    _forceRestage = true;
                    InvalidateMatte("retry");
                    Begin();
                }
                return;
            }
            _forceRestage |= IsUnhealthy;
            IsUserEnabled = enabled;
            _settings.SaveEnabled(enabled);
            StopPipeline();
            if (enabled && isActiveAndEnabled) Begin();
            SyncComposition();
        }

        private void Begin()
        {
            if (depthController == null) BindDepthController(GetComponent<VideoDepth3DController>());
            _failure = null;
            _readbackFailures = 0;
            _nextLog = _sumMs = 0f;
            _samples = 0;
            if (!SystemInfo.supportsAsyncGPUReadback || !SystemInfo.SupportsTextureFormat(TextureFormat.R8))
            {
                Fail("AsyncGPUReadback or R8 unavailable");
                return;
            }
            if (_provider == null) _provider = new NativeMnnMattingProvider();
            _provider.NotifyVideoChanged(_matteVersion);
#if UNITY_ANDROID && !UNITY_EDITOR
            StartCoroutine(StageAndroidModelAndStartProvider(_provider, _forceRestage));
#else
            _provider.StartOrRetry(Path.Combine(Application.streamingAssetsPath, "Depth3D", "rvm_256x256.onnx"));
#endif
        }

        private void Fail(string reason)
        {
            _failure = reason;
            _forceRestage = true;
            Debug.LogWarning("[PhotonMatting] " + reason);
            InvalidateMatte("failure");
            SyncComposition();
        }

        private void SyncComposition()
        {
            bool value = ShouldYieldCompositionLayer;
            if (_yield == value) return;
            _yield = value;
            if (depthController != null) depthController.PortraitPriority = value;
            YieldCompositionLayerChanged?.Invoke(value);
        }

        public void InvalidateMatte(string reason)
        {
            ++_matteVersion;
            _submittedFrame = -1;
            if (reason == "seek" && IsUserEnabled && videoBackend != null)
            {
                _awaitingPostSeekFrame = true;
                _seekStartFrameIndex = videoBackend.LastRenderedFrameIndex;
                _postSeekWaitStartTime = Time.unscaledTime;
            }
            _nextSubmit = 0f;
            _hasObservedVideoTime = false;
            _provider?.NotifyVideoChanged(_matteVersion);
            if (HasValidMatteForCurrentRequest && screenController != null)
                screenController.SetPortraitMattingVisuals(null, 0f);
            HasValidMatteForCurrentRequest = false;
        }

        private void UploadRelief(bool detail)
        {
            _reliefBuilder.BuildRelief64(_uploadR8, InferWidth, InferHeight,
                detail ? depthController.LatestDepthR8Copy : null,
                detail ? depthController.DepthTexture.width : 0, detail ? depthController.DepthTexture.height : 0,
                _reliefR8, detail && depthController.IsDepthRotated);
            _portraitReliefTex.LoadRawTextureData(_reliefR8);
            _portraitReliefTex.Apply(false, false);
            _usingDepthDetail = detail;
        }

        public void Tick(bool isMono2D, bool isPanorama, float deltaTime)
        {
            if (!IsUserEnabled || !isActiveAndEnabled || videoBackend == null || screenController == null) return;
            long request = videoBackend.LastAttemptRequestId;
            if (_request != request)
            {
                _request = request;
                _wasSeeking = _awaitingPostSeekFrame = false;
                _lastGeometryRotDeg = -1;
                InvalidateMatte("request_changed");
            }
            bool eligible = PortraitMattingEligibility.Evaluate(IsUserEnabled, isMono2D, isPanorama,
                videoBackend.IsLiveDirectSurfaceActive, screenController.IsTransitionActive, IsProviderReady).Active
                && !IsUnhealthy && videoBackend.CanSampleTexture && videoBackend.HasRenderedFrameForCurrentVideo;
            if (_eligible && !eligible) InvalidateMatte("ineligible");
            _eligible = eligible;
            SyncComposition();
            if (!eligible || HandleSeekGatingAndJumpDetection(deltaTime)) return;
            CheckGeometryChangedAndInvalidate();
            if (!EnsureGpuResources()) return;
            try
            {
                bool detail = depthController != null && depthController.HasFreshPortraitDetail(request);
                if (_provider.TryConsumeLatest(_matteVersion, _uploadR8, out float ms, out bool cut))
                {
                    _matteTex.LoadRawTextureData(_uploadR8);
                    _matteTex.Apply(false, false);
                    UploadRelief(detail);
                    if (!HasValidMatteForCurrentRequest)
                        screenController.SetPortraitMattingVisuals(_matteTex, 1f, _portraitReliefTex);
                    HasValidMatteForCurrentRequest = true;
                    LastInferMs = ms;
                    _sumMs += ms;
                    ++_samples;
                    if (Time.unscaledTime >= _nextLog)
                    {
                        Debug.Log($"[PhotonMatting] backend={_provider.BackendName} inferMs={_sumMs/_samples:F2} samples={_samples} cut={cut}");
                        _nextLog = Time.unscaledTime + 10f;
                        _sumMs = 0f;
                        _samples = 0;
                    }
                }
                else if (HasValidMatteForCurrentRequest && detail != _usingDepthDetail)
                {
                    // A paused frame can outlive the last valid depth or a depth toggle.
                    UploadRelief(detail);
                }
                if (_readbackInFlight || Time.unscaledTime < _nextSubmit) return;
                long index = videoBackend.LastRenderedFrameIndex;
                if (HasValidMatteForCurrentRequest && index >= 0 && index == _submittedFrame) return;
                if (!ReadbackOrientationProbe.TryApply(_preprocessMat)) return;
                _preprocessMat.SetFloat("_RotationDeg", _lastGeometryRotDeg);
                _preprocessMat.SetFloat("_FlipY", _lastGeometryFlipY ? 1f : 0f);
                _preprocessMat.SetFloat("_RotatePortrait", 0f);
                Graphics.Blit(videoBackend.OutputTexture, _preprocessRt, _preprocessMat);
                _submittedFrame = index;
                _nextSubmit = Time.unscaledTime + 0.05f;
                _readbackVersion = _matteVersion;
                _readbackInFlight = true;
                if (_callback == null) _callback = OnReadback;
                AsyncGPUReadback.Request(_preprocessRt, 0, TextureFormat.RGBA32, _callback);
            }
            catch (Exception ex)
            {
                _readbackInFlight = false;
                Fail(ex.Message);
            }
        }

        private void OnReadback(AsyncGPUReadbackRequest request)
        {
            _readbackInFlight = false;
            if (this == null || !isActiveAndEnabled || !IsUserEnabled)
            {
                ReleaseTarget();
                return;
            }
            if (_readbackVersion != _matteVersion || !IsProviderReady || videoBackend == null ||
                videoBackend.IsSeeking || videoBackend.LastAttemptRequestId != _request) return;
            if (request.hasError)
            {
                _submittedFrame = -1;
                if (++_readbackFailures >= 5) Fail("AsyncGPUReadback failed repeatedly");
                return;
            }
            _readbackFailures = 0;
            _provider.SubmitRgbaFrame(request.GetData<byte>(), _readbackVersion);
        }

        private bool HandleSeekGatingAndJumpDetection(float deltaTime)
        {
            if (videoBackend == null)
            {
                _hasObservedVideoTime = false;
                _wasSeeking = false;
                _awaitingPostSeekFrame = false;
                return false;
            }

            if (videoBackend.IsSeeking)
            {
                if (!_wasSeeking || HasValidMatteForCurrentRequest)
                {
                    _seekStartFrameIndex = videoBackend.LastRenderedFrameIndex;
                    InvalidateMatte("backend_seeking");
                }
                _wasSeeking = true;
                _awaitingPostSeekFrame = true;
                _hasObservedVideoTime = false;
                return true;
            }

            if (_wasSeeking)
            {
                _wasSeeking = false;
                _postSeekWaitStartTime = Time.unscaledTime;
            }

            if (_awaitingPostSeekFrame)
            {
                long curFrame = videoBackend.LastRenderedFrameIndex;
                bool frameAdvanced = curFrame >= 0 && curFrame != _seekStartFrameIndex;
                bool timedOut = (Time.unscaledTime - _postSeekWaitStartTime) >= SeekNewFrameTimeoutSeconds;
                if (!frameAdvanced && !timedOut)
                {
                    return true;
                }
                _awaitingPostSeekFrame = false;
            }

            if (!videoBackend.HasRenderedFrameForCurrentVideo)
            {
                _hasObservedVideoTime = false;
                return false;
            }

            double curTime = videoBackend.CurrentTimeSeconds;
            if (double.IsNaN(curTime) || double.IsInfinity(curTime))
            {
                return false;
            }

            if (_hasObservedVideoTime)
            {
                double dt = curTime - _lastObservedVideoTimeSec;
                double maxForward = Math.Max(0.05, deltaTime) + SeekJumpThresholdSeconds;
                if (dt < -SeekJumpThresholdSeconds || dt > maxForward)
                {
                    InvalidateMatte("seek_or_restart");
                }
            }

            _lastObservedVideoTimeSec = curTime;
            _hasObservedVideoTime = true;
            return false;
        }

        private void CheckGeometryChangedAndInvalidate()
        {
            if (videoBackend == null || screenController == null)
            {
                return;
            }
            RenderTexture videoTex = videoBackend.OutputTexture;
            if (videoTex == null || videoTex.width <= 0 || videoTex.height <= 0)
            {
                return;
            }

            int rotDeg = Mathf.RoundToInt(screenController.CurrentRotationDegrees);
            int normRot = ((rotDeg % 360) + 360) % 360;
            bool flipY = screenController.CurrentFlipY;
            int srcW = videoBackend.VideoWidth > 0 ? videoBackend.VideoWidth : videoTex.width;
            int srcH = videoBackend.VideoHeight > 0 ? videoBackend.VideoHeight : videoTex.height;

            if (_lastGeometryRotDeg >= 0 &&
                (_lastGeometryRotDeg != normRot || _lastGeometryFlipY != flipY || _lastGeometryW != srcW || _lastGeometryH != srcH))
            {
                InvalidateMatte("geometry_changed");
            }
            _lastGeometryRotDeg = normRot;
            _lastGeometryFlipY = flipY;
            _lastGeometryW = srcW;
            _lastGeometryH = srcH;
        }

#if UNITY_ANDROID && !UNITY_EDITOR
        private IEnumerator StageAndroidModelAndStartProvider(NativeMnnMattingProvider owner, bool forceRestage)
        {
            // Catch synchronous I/O and UnityWebRequest setup errors outside the yielding iterator.
            using (var steps = StageModel(owner, forceRestage))
            {
                while (true)
                {
                    bool more;
                    try { more = steps.MoveNext(); }
                    catch (Exception ex) { Fail(ex.Message); more = false; }
                    if (!more) yield break;
                    yield return steps.Current;
                }
            }
        }

        private System.Collections.Generic.IEnumerator<AsyncOperation> StageModel(NativeMnnMattingProvider owner, bool forceRestage)
        {
            const string file = "rvm_256x256.mnn";
            const string relPath = "Depth3D/" + file;
            string uri = Application.streamingAssetsPath.TrimEnd('/') + "/" + relPath;
            string expected;
            using (var sha = UnityWebRequest.Get(uri + ".sha256"))
            {
                yield return sha.SendWebRequest();
                if (sha.result != UnityWebRequest.Result.Success) throw new IOException("RVM checksum unavailable: " + sha.error);
                expected = sha.downloadHandler.text.Trim();
                if (expected.Length != 64) throw new IOException("Invalid RVM checksum");
            }
            string dir = Path.Combine(Application.persistentDataPath, "depth3d");
            Directory.CreateDirectory(dir);
            string target = Path.Combine(dir, file);
            long size = TryQueryAndroidAssetLength(relPath);
            if (forceRestage || !Verified(target, expected, size))
            {
                string temp = target + ".tmp";
                try
                {
                    File.Delete(temp);
                    using (var req = new UnityWebRequest(uri, UnityWebRequest.kHttpVerbGET, new DownloadHandlerFile(temp), null))
                    {
                        yield return req.SendWebRequest();
                        if (req.result != UnityWebRequest.Result.Success) throw new IOException("RVM staging failed: " + req.error);
                    }
                    if (!Verified(temp, expected, size)) throw new IOException("RVM SHA-256 or size mismatch");
                    File.Delete(target);
                    File.Move(temp, target);
                }
                finally { File.Delete(temp); }
            }
            if (owner == _provider && IsUserEnabled && isActiveAndEnabled)
            {
                _forceRestage = false;
                owner.StartOrRetry(target);
            }
        }

        private static bool Verified(string path, string expected, long size)
        {
            if (!File.Exists(path) || (size > 0 && new FileInfo(path).Length != size)) return false;
            using (var stream = File.OpenRead(path))
            using (var sha = SHA256.Create())
                return string.Equals(BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", ""), expected,
                    StringComparison.OrdinalIgnoreCase);
        }

        private static long TryQueryAndroidAssetLength(string assetRelPath)
        {
            AndroidJavaObject afd = null;
            try
            {
                using (var unityPlayer = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                using (var activity = unityPlayer.GetStatic<AndroidJavaObject>("currentActivity"))
                using (var assets = activity.Call<AndroidJavaObject>("getAssets"))
                {
                    afd = assets.Call<AndroidJavaObject>("openFd", assetRelPath);
                    return afd != null ? afd.Call<long>("getLength") : -1L;
                }
            }
            catch (Exception)
            {
                return -1L;
            }
            finally
            {
                if (afd != null)
                {
                    try { afd.Call("close"); } catch (Exception) { }
                    afd.Dispose();
                }
            }
        }
#endif

        private bool EnsureGpuResources()
        {
            try
            {
                if (_preprocessRt == null)
                {
                    var rt = new RenderTexture(InferWidth, InferHeight, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB)
                    {
                        name = "MattePreprocess_RT",
                        useMipMap = false,
                        autoGenerateMips = false,
                        wrapMode = TextureWrapMode.Clamp,
                        filterMode = FilterMode.Bilinear
                    };
                    if (!rt.Create())
                    {
                        DestroySafe(rt);
                        Fail("Failed to create MattePreprocess_RT");
                        return false;
                    }
                    _preprocessRt = rt;
                }

                if (_preprocessMat == null)
                {
                    Shader sh = preprocessShader != null ? preprocessShader : Shader.Find("PhotonVR/SpatialDepthPreprocess");
                    if (sh == null || !sh.isSupported)
                    {
                        Fail("Shader PhotonVR/SpatialDepthPreprocess unavailable or unsupported");
                        return false;
                    }
                    _preprocessMat = new Material(sh) { name = "MattePreprocess_Mat" };
                    ReadbackOrientationProbe.Begin(_preprocessMat);
                }

                if (_matteTex == null)
                {
                    var tex = new Texture2D(InferWidth, InferHeight, TextureFormat.R8, mipChain: false, linear: true)
                    {
                        name = "PortraitMatte_R8",
                        filterMode = FilterMode.Bilinear,
                        wrapMode = TextureWrapMode.Clamp
                    };
                    _uploadR8 = new byte[InferWidth * InferHeight];
                    _matteTex = tex;
                }

                if (_portraitReliefTex == null)
                {
                    const int size = PortraitReliefBuilder.Size;
                    _reliefBuilder ??= new PortraitReliefBuilder();
                    _reliefR8 ??= new byte[size * size];
                    _portraitReliefTex = new Texture2D(size, size, TextureFormat.R8, false, true)
                    {
                        name = "PortraitRelief_R8",
                        filterMode = FilterMode.Bilinear,
                        wrapMode = TextureWrapMode.Clamp
                    };
                }
                return _preprocessRt != null && _preprocessMat != null && _matteTex != null && _portraitReliefTex != null;
            }
            catch (Exception ex)
            {
                Fail("GPU resource initialization exception: " + ex.Message);
                return false;
            }
        }

        private static void DestroySafe(UnityEngine.Object obj)
        {
            if (obj == null) return;
            if (Application.isPlaying) Destroy(obj);
            else DestroyImmediate(obj);
        }

        private void ReleaseTarget()
        {
            if (_preprocessRt == null) return;
            _preprocessRt.Release();
            DestroySafe(_preprocessRt);
            _preprocessRt = null;
        }

        private void StopPipeline()
        {
            StopAllCoroutines();
            _forceRestage |= IsUnhealthy;
            InvalidateMatte("stop");
            _eligible = false;
            _wasSeeking = _awaitingPostSeekFrame = false;
            _provider?.Dispose();
            _provider = null;
            if (!_readbackInFlight) ReleaseTarget();
            DestroySafe(_matteTex);
            DestroySafe(_portraitReliefTex);
            _portraitReliefTex = null;
            _usingDepthDetail = false;
            DestroySafe(_preprocessMat);
            _matteTex = null;
            _uploadR8 = null;
            _preprocessMat = null;
            SyncComposition();
        }

        private void OnDisable() { StopPipeline(); }
        private void OnEnable() { if (IsUserEnabled && _provider == null) Begin(); }
    }
}
