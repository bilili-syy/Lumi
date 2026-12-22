using System;
using System.Collections;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using PhotonVR.Core;
using PhotonVR.Sources;
using UnityEngine;
using UnityEngine.Networking;
using UnityEngine.Scripting;

namespace PhotonVR.UI
{
    public sealed partial class MinimalPlayerController
    {
        private const string UpdateBridgeClass = "com.photonvr.media.AppUpdateBridge";
        private const string UpdatePanelId = "app-update";
        [SerializeField] private SpatialGlassButton btnCheckUpdate;
        [SerializeField] private SpatialUpdateModal updateModal;
        private AppUpdateService _updates;
        private bool UpdateOpen => updateModal != null && updateModal.IsOpen;

        public void WireUpdate(SpatialGlassButton entry, SpatialUpdateModal modal)
        {
            btnCheckUpdate = entry;
            updateModal = modal;
        }

        private void InitializeUpdates()
        {
            if (btnCheckUpdate == null || updateModal == null) return; // Older generated scenes.
#if UNITY_ANDROID && !UNITY_EDITOR
            var platform = new AndroidUpdates(this);
            _updates = new AppUpdateService(new ManifestFetcher(), platform, new UpdatePreferences(), Application.version);
            _updates.Changed += UpdateChanged;
            _updates.OptionalUpdate += s => ShowToast("发现新版本 v" + SpatialUpdateModal.VersionLabel(s.LatestVersionName) + "，可在 更多→高级→检查更新 查看");
            _updates.ForceRequired += ShowUpdate;
            updateModal.Bind(CloseUpdate, UpdatePrimary, UpdateSecondary);
            btnCheckUpdate.Clicked += CheckForUpdate;
            try { platform.Cleanup(); } catch (Exception) { Debug.LogWarning("[Update] Cleanup unavailable"); }
            StartCoroutine(CheckAfterPlayback());
#else
            btnCheckUpdate.Clicked += () => ShowToast("应用内更新仅支持 Android 头显");
#endif
        }

        private IEnumerator CheckAfterPlayback()
        {
            float stable = 0;
            while (stable < 8f)
            {
                yield return null;
                if (_updates == null || _session == null) yield break;
                stable = _session.State == PlaybackState.Playing && _session.CommittedItem != null &&
                    videoBackend != null && videoBackend.IsPlaying && Application.isFocused
                    ? stable + Mathf.Min(Time.unscaledDeltaTime, .25f) : 0;
            }
            _ = _updates.CheckAsync(false);
        }

        private void CheckForUpdate()
        {
            var snapshot = _updates.Snapshot;
            ShowUpdate(snapshot);
            if (!snapshot.HasPackage && !snapshot.HasActiveDownload) _ = _updates.CheckAsync(true);
        }

        private void ShowUpdate(AppUpdateSnapshot snapshot)
        {
            if (this == null || updateModal == null) return;
            // Forced results can arrive while a manually opened Checking panel is already on the stack.
            if (UpdateOpen) _uiStack.Remove(UpdatePanelId);
            WakeHud();
            updateModal.Show(mainCamera, snapshot);
            _uiStack.Push(new UiPanelEntry(UpdatePanelId, OverlayGroup, true, snapshot.CanClose,
                CloseUpdate, () => !_updates.Snapshot.CanClose));
            RefreshHudState();
        }

        private void UpdateChanged(AppUpdateSnapshot snapshot)
        {
            if (UpdateOpen) updateModal.Render(snapshot);
            else if (snapshot.State == AppUpdateState.NeedPermission)
                ShowToast("安装包已校验，可在检查更新中授权安装");
            else if (snapshot.State == AppUpdateState.Error) ShowToast(snapshot.ErrorMessage);
        }

        private void CloseUpdate()
        {
            if (!_updates.Snapshot.CanClose) return;
            updateModal.Hide();
            _uiStack.Remove(UpdatePanelId);
            if (_updates.Snapshot.HasActiveDownload) ShowToast("更新将继续下载，完成后请确认安装");
            RefreshHudState();
        }

        private void ResumeUpdateAuthorization()
        {
            if (UpdateOpen && _updates != null && _updates.Snapshot.State == AppUpdateState.NeedPermission)
                _ = _updates.InstallAsync();
        }

        private void UpdatePrimary()
        {
            var s = _updates.Snapshot;
            if (s.HasActiveDownload) _updates.CancelDownload();
            else if (s.State == AppUpdateState.NeedPermission) _ = _updates.OpenSettings();
            else if (s.HasPackage) _ = _updates.InstallAsync();
            else if (s.State == AppUpdateState.UpdateAvailable || s.State == AppUpdateState.ForcedUpdate ||
                     (s.State == AppUpdateState.Error && s.LatestVersionCode > 0)) _ = _updates.DownloadAsync();
            else _ = _updates.CheckAsync(true);
        }

        private void UpdateSecondary()
        {
            var s = _updates.Snapshot;
            if (s.IsForced) { Application.Quit(); return; }
            if (s.State == AppUpdateState.NeedPermission) { _ = _updates.InstallAsync(); return; }
            if (s.State == AppUpdateState.UpdateAvailable) _updates.SkipVersion();
            CloseUpdate();
        }

#if UNITY_ANDROID && !UNITY_EDITOR
        private sealed class UpdatePreferences : IUpdatePreferences
        {
            private readonly string prefix = "photonvr.update." + BuildChannelInfo.ChannelKey + ".";
            private long Get(string key, long fallback = 0) => long.TryParse(PlayerPrefs.GetString(prefix + key), out var n) ? n : fallback;
            private void Set(string key, long value)
            {
                PlayerPrefs.SetString(prefix + key, value.ToString());
                PlayerPrefs.Save();
            }
            public long LastCheckUtc { get => Get("lastCheckUtc"); set => Set("lastCheckUtc", value); }
            public int ConsecutiveFailures { get => (int)Get("consecutiveFailures"); set => Set("consecutiveFailures", value); }
            public long SkippedVersionCode { get => Get("skipVersionCode"); set => Set("skipVersionCode", value); }
            public int DeviceBucket
            {
                get
                {
                    int bucket = (int)Get("deviceBucket", -1);
                    if (bucket < 0 || bucket >= 100) DeviceBucket = bucket = UnityEngine.Random.Range(0, 100);
                    return bucket;
                }
                set => Set("deviceBucket", value);
            }
        }

        private sealed class ManifestBuffer : DownloadHandlerScript
        {
            private readonly byte[] bytes = new byte[256 * 1024];
            private int count;
            public bool Oversize { get; private set; }
            public string Json => new UTF8Encoding(false, true).GetString(bytes, 0, count);
            protected override bool ReceiveData(byte[] chunk, int length)
            {
                if (length > bytes.Length - count) { Oversize = true; return false; }
                if (length > 0) Buffer.BlockCopy(chunk, 0, bytes, count, length);
                count += length;
                return true;
            }
        }

        private sealed class ManifestFetcher : IUpdateManifestFetcher
        {
            public async Task<UpdateFetchResult> FetchManifestAsync(string url, CancellationToken ct)
            {
                using (var request = UnityWebRequest.Get(url))
                {
                    var original = request.downloadHandler;
                    var buffer = new ManifestBuffer();
                    request.downloadHandler = buffer;
                    original.Dispose();
                    request.timeout = 12;
                    request.redirectLimit = 5;
                    float deadline = Time.realtimeSinceStartup + 12;
                    var op = request.SendWebRequest();
                    while (!op.isDone)
                    {
                        if (ct.IsCancellationRequested || Time.realtimeSinceStartup >= deadline)
                        {
                            request.Abort();
                            ct.ThrowIfCancellationRequested();
                            return new UpdateFetchResult { ErrorKind = "timeout" };
                        }
                        await Task.Yield();
                    }
                    if (buffer.Oversize) return new UpdateFetchResult { ErrorKind = "size" };
                    if (request.result != UnityWebRequest.Result.Success || request.uri.Scheme != Uri.UriSchemeHttps)
                        return new UpdateFetchResult { ErrorKind = "network" };
                    return new UpdateFetchResult { Json = buffer.Json };
                }
            }
        }

        private sealed class AndroidUpdates : IUpdatePlatformBridge
        {
            private readonly MinimalPlayerController owner;
            public AndroidUpdates(MinimalPlayerController controller) { owner = controller; }
            private static T Call<T>(Func<AndroidJavaClass, AndroidJavaObject, T> call)
            {
                using (var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                using (var activity = player.GetStatic<AndroidJavaObject>("currentActivity"))
                using (var bridge = new AndroidJavaClass(UpdateBridgeClass)) return call(bridge, activity);
            }
            public long GetLocalVersionCode() => Call((b,a) => b.CallStatic<long>("getVersionCode", a));
            public string GetLocalSigningCertSha256() => Call((b,a) => b.CallStatic<string>("getSigningCertSha256", a));
            public int GetOsSdk()
            {
                using (var version = new AndroidJavaClass("android.os.Build$VERSION")) return version.GetStatic<int>("SDK_INT");
            }
            public bool CanRequestInstalls() => Call((b,a) => b.CallStatic<bool>("canRequestInstalls", a));
            public bool OpenUnknownSourcesSettings() => Call((b,a) => b.CallStatic<bool>("openUnknownSourcesSettings", a));
            public void Cleanup() => Call((b,a) => { b.CallStatic("cleanup", a, b.CallStatic<long>("getVersionCode", a)); return true; });
            public void CancelDownload()
            {
                try { using (var bridge = new AndroidJavaClass(UpdateBridgeClass)) bridge.CallStatic("cancelDownload"); }
                catch (AndroidJavaException) { Debug.LogWarning("[Update] Cancel unavailable"); }
            }
            public async Task<string> DownloadAsync(string url, string name, long size, string digest, Action<long,long,long> progress)
            {
                var proxy = new DownloadProxy(progress);
                Call((b,a) => { b.CallStatic("download", a, url, name, size, digest, "{}", proxy); return true; });
                try { return await proxy.Completion.Task; }
                finally { GC.KeepAlive(proxy); }
            }
            public async Task<string> InstallAsync(string path, string cert, Action<string> status)
            {
                owner.SaveCurrentProgress();
                PlayerPrefs.Save();
                var proxy = new UpdateInstallProxy(status);
                Call((b,a) => { b.CallStatic("install", a, path, cert, proxy); return true; });
                try { return await proxy.Completion.Task; }
                finally { GC.KeepAlive(proxy); }
            }
        }

        private sealed class DownloadProxy : AndroidJavaProxy
        {
            private readonly UnityMainThreadDispatcher dispatcher = UnityMainThreadDispatcher.Instance;
            private readonly Action<long,long,long> progress;
            public readonly TaskCompletionSource<string> Completion = new TaskCompletionSource<string>();
            public DownloadProxy(Action<long,long,long> report) : base(UpdateBridgeClass + "$DownloadCallback") { progress = report; }
            [Preserve] public void onProgress(long done, long total, long speed) => dispatcher.Enqueue(() => progress(done, total, speed));
            [Preserve] public void onComplete(bool ok, string path, string errorKind, string message)
            {
                dispatcher.Enqueue(() => {
                    if (errorKind == "canceled") Completion.TrySetCanceled();
                    else Completion.TrySetResult(ok ? path : null);
                });
            }
        }

        private sealed class UpdateInstallProxy : AndroidJavaProxy
        {
            private readonly UnityMainThreadDispatcher dispatcher = UnityMainThreadDispatcher.Instance;
            private readonly Action<string> notify;
            public readonly TaskCompletionSource<string> Completion = new TaskCompletionSource<string>();
            public UpdateInstallProxy(Action<string> status) : base(UpdateBridgeClass + "$InstallCallback") { notify = status; }
            [Preserve] public void onStatus(string state, int code, string message)
            {
                dispatcher.Enqueue(() => {
                    if (state == "pending") notify(state);
                    else Completion.TrySetResult(state);
                });
            }
        }
#endif
    }
}
