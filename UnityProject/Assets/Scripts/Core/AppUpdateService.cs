using System;
using System.Threading;
using System.Threading.Tasks;

namespace PhotonVR.Core
{
    public sealed class UpdateFetchResult
    {
        public string Json;
        public string ErrorKind;
    }

    public interface IUpdateManifestFetcher
    {
        Task<UpdateFetchResult> FetchManifestAsync(string url, CancellationToken ct);
    }

    public interface IUpdatePlatformBridge
    {
        long GetLocalVersionCode();
        string GetLocalSigningCertSha256();
        int GetOsSdk();
        bool CanRequestInstalls();
        bool OpenUnknownSourcesSettings();
        Task<string> DownloadAsync(string url, string fileName, long size, string sha256, Action<long,long,long> progress);
        void CancelDownload();
        // The callback reports intermediate states. The task completes only on a terminal result.
        Task<string> InstallAsync(string path, string cert, Action<string> status);
        void Cleanup();
    }

    public interface IUpdatePreferences
    {
        long LastCheckUtc { get; set; }
        int ConsecutiveFailures { get; set; }
        long SkippedVersionCode { get; set; }
        int DeviceBucket { get; set; }
    }

    public enum AppUpdateState
    {
        Idle, Checking, UpToDate, UpdateAvailable, ForcedUpdate, Downloading, ReadyToInstall, NeedPermission, Installing, Error
    }

    public sealed class AppUpdateSnapshot
    {
        public AppUpdateState State { get; internal set; }
        public string LocalVersionName { get; internal set; }
        public long LocalVersionCode { get; internal set; }
        public string LatestVersionName { get; internal set; }
        public long LatestVersionCode { get; internal set; }
        public string Notes { get; internal set; }
        public long PackageSizeBytes { get; internal set; }
        public long DownloadedBytes { get; internal set; }
        public long TotalBytes { get; internal set; }
        public long SpeedBytesPerSec { get; internal set; }
        public string ErrorMessage { get; internal set; }
        public bool IsForced { get; internal set; }
        public bool CanClose { get { return !IsForced; } }
        public bool HasActiveDownload { get { return State == AppUpdateState.Downloading; } }
        public bool HasPackage { get; internal set; }
    }

    // Called on the UI thread. Platform adapters marshal progress and completion back to that thread.
    public sealed class AppUpdateService : IDisposable
    {
        private readonly IUpdateManifestFetcher _fetcher;
        private readonly IUpdatePlatformBridge _bridge;
        private readonly IUpdatePreferences _prefs;
        private readonly Func<long> _now;
        private readonly string _version;
        private readonly CancellationTokenSource _lifetime = new CancellationTokenSource();
        private AppUpdateManifest _release;
        private long _localCode, _done, _speed;
        private string _path;
        private int _generation;
        private bool _forced, _disposed, _manual;
        private Task _checking;
        public AppUpdateSnapshot Snapshot { get; private set; }
        public event Action<AppUpdateSnapshot> Changed;
        public event Action<AppUpdateSnapshot> OptionalUpdate;
        public event Action<AppUpdateSnapshot> ForceRequired;

        public AppUpdateService(IUpdateManifestFetcher fetcher, IUpdatePlatformBridge bridge, IUpdatePreferences prefs,
            string version, Func<long> now = null)
        {
            _fetcher = fetcher;
            _bridge = bridge;
            _prefs = prefs;
            _version = version;
            _now = now ?? (() => (DateTime.UtcNow.Ticks - 621355968000000000L) / TimeSpan.TicksPerSecond);
            Publish(AppUpdateState.Idle);
        }

        private void Publish(AppUpdateState state, string message = "")
        {
            if (_disposed) return;
            Snapshot = new AppUpdateSnapshot {
                State = state, IsForced = _forced, ErrorMessage = message,
                LocalVersionName = _version, LocalVersionCode = _localCode,
                LatestVersionName = _release == null ? "" : _release.versionName,
                LatestVersionCode = _release == null ? 0 : _release.versionCode,
                Notes = _release == null ? "" : _release.notes,
                PackageSizeBytes = _release == null ? 0 : _release.size,
                TotalBytes = _release == null ? 0 : _release.size, DownloadedBytes = _done,
                SpeedBytesPerSec = state == AppUpdateState.Downloading ? _speed : 0,
                HasPackage = !string.IsNullOrEmpty(_path)
            };
            if (Changed != null) Changed(Snapshot);
        }

        private void CheckFailed(bool manual, string message)
        {
            _prefs.ConsecutiveFailures = Math.Min(3, _prefs.ConsecutiveFailures + 1);
            Publish(manual ? AppUpdateState.Error : AppUpdateState.Idle, manual ? message : "");
        }

        public Task CheckAsync(bool isManual)
        {
            if (_disposed || _forced || Snapshot.HasActiveDownload || Snapshot.State == AppUpdateState.Installing ||
                !string.IsNullOrEmpty(_path)) return Task.FromResult(0);
            if (Snapshot.State == AppUpdateState.Checking)
            {
                // A manual click can join the automatic request, but must never inherit silent/skip behavior.
                _manual |= isManual;
                return _checking ?? Task.FromResult(0);
            }
            long now = _now();
            if (!AppUpdateCheckPolicy.ShouldCheck(now, _prefs.LastCheckUtc, _prefs.ConsecutiveFailures, isManual)) return Task.FromResult(0);
            _manual = isManual;
            _checking = CheckCoreAsync(now);
            return _checking;
        }

        private async Task CheckCoreAsync(long now)
        {
            _prefs.LastCheckUtc = now;
            _release = null;
            _done = 0;
            Publish(AppUpdateState.Checking);
            try
            {
                _localCode = _bridge.GetLocalVersionCode();
                string cert = _bridge.GetLocalSigningCertSha256();
                if (_localCode <= 0 || !string.Equals(cert, BuildChannelInfo.ExpectedSigningCertSha256, StringComparison.OrdinalIgnoreCase))
                {
                    CheckFailed(_manual, "无法确认当前版本或应用签名");
                    return;
                }
                var result = await _fetcher.FetchManifestAsync(BuildChannelInfo.ManifestUrl, _lifetime.Token);
                if (_disposed) return;
                if (result == null || string.IsNullOrEmpty(result.Json))
                {
                    CheckFailed(_manual, result != null && result.ErrorKind == "size" ? "更新清单超过大小限制" :
                        result != null && result.ErrorKind == "timeout" ? "检查更新超时，请重试" : "无法连接 GitHub，请检查网络后重试");
                    return;
                }
                var manifest = AppUpdateManifestParser.ParseForChannel(result.Json, BuildChannelInfo.Platform, BuildChannelInfo.Channel);
                var local = new AppUpdateLocalContext { Platform = BuildChannelInfo.Platform, Channel = BuildChannelInfo.Channel,
                    PackageId = BuildChannelInfo.PackageId, ExpectedSigningCertSha256 = BuildChannelInfo.ExpectedSigningCertSha256,
                    VersionCode = _localCode, OsSdk = _bridge.GetOsSdk(), SkippedVersionCode = _prefs.SkippedVersionCode,
                    DeviceBucket0To99 = _prefs.DeviceBucket };
                var decision = AppUpdateEvaluator.Evaluate(local, manifest, _manual);
                if (decision == AppUpdateDecision.Invalid)
                {
                    CheckFailed(_manual, "更新清单无效或与当前渠道不匹配");
                    return;
                }
                _prefs.ConsecutiveFailures = 0;
                if (decision == AppUpdateDecision.UpToDate || decision == AppUpdateDecision.Skipped)
                {
                    Publish(decision == AppUpdateDecision.Skipped ? AppUpdateState.Idle : AppUpdateState.UpToDate);
                    return;
                }
                _release = manifest;
                _forced = decision == AppUpdateDecision.Forced;
                Publish(AvailableState);
                if (_forced && ForceRequired != null) ForceRequired(Snapshot);
                else if (!_forced && !_manual && OptionalUpdate != null) OptionalUpdate(Snapshot);
            }
            catch (Exception) { if (!_disposed) CheckFailed(_manual, "检查更新失败，请稍后重试"); }
        }

        private AppUpdateState AvailableState { get { return _forced ? AppUpdateState.ForcedUpdate : AppUpdateState.UpdateAvailable; } }

        public void SkipVersion()
        {
            if (_disposed || _forced || Snapshot.State != AppUpdateState.UpdateAvailable) return;
            _prefs.SkippedVersionCode = _release.versionCode;
            _release = null;
            _done = 0;
            Publish(AppUpdateState.Idle);
        }

        public async Task DownloadAsync()
        {
            if (_disposed || _release == null || Snapshot.HasPackage ||
                (Snapshot.State != AvailableState && Snapshot.State != AppUpdateState.Error)) return;
            int attempt = ++_generation;
            _speed = _done = 0;
            Publish(AppUpdateState.Downloading);
            try
            {
                string name = "PhotonVR-" + BuildChannelInfo.Platform + "-" + BuildChannelInfo.Channel + "-" + _release.versionCode + ".apk";
                string url = new Uri(new Uri(BuildChannelInfo.ManifestUrl), _release.url).AbsoluteUri;
                string path = await _bridge.DownloadAsync(url, name, _release.size, _release.sha256, (done, total, speed) => {
                    if (_disposed || attempt != _generation || !Snapshot.HasActiveDownload || total != _release.size ||
                        done < _done || done > total || speed < 0) return;
                    _done = done;
                    _speed = speed;
                    Publish(AppUpdateState.Downloading);
                });
                if (_disposed || attempt != _generation) return;
                if (string.IsNullOrEmpty(path)) throw new InvalidOperationException();
                _done = _release.size;
                _path = path;
                Publish(AppUpdateState.ReadyToInstall);
                await InstallAsync();
            }
            catch (OperationCanceledException) { if (attempt == _generation) Publish(AvailableState); }
            catch (Exception) { if (attempt == _generation) Publish(AppUpdateState.Error, "下载或校验失败，请检查网络和可用空间"); }
        }

        public void CancelDownload()
        {
            if (_disposed || !Snapshot.HasActiveDownload) return;
            _generation++;
            try { _bridge.CancelDownload(); }
            catch (Exception) { Publish(AppUpdateState.Error, "未能取消下载，请稍后重试"); return; }
            Publish(AvailableState);
        }

        public Task OpenSettings()
        {
            if (_disposed || Snapshot.State != AppUpdateState.NeedPermission) return Task.FromResult(0);
            try
            {
                if (_bridge.CanRequestInstalls()) return InstallAsync();
                if (_bridge.OpenUnknownSourcesSettings()) return Task.FromResult(0);
            }
            catch (Exception) { }
            Publish(AppUpdateState.NeedPermission, "请在系统设置中允许安装未知应用");
            return Task.FromResult(0);
        }

        public async Task InstallAsync()
        {
            if (_disposed || !Snapshot.HasPackage || Snapshot.State == AppUpdateState.Installing) return;
            try
            {
                if (!_bridge.CanRequestInstalls()) { Publish(AppUpdateState.NeedPermission); return; }
                int attempt = ++_generation;
                Publish(AppUpdateState.Installing);
                var state = await _bridge.InstallAsync(_path, BuildChannelInfo.ExpectedSigningCertSha256, status => {
                    if (status == "pending" && attempt == _generation && Snapshot.State == AppUpdateState.Installing)
                        Publish(AppUpdateState.Installing);
                });
                if (_disposed) return;
                if (state == "success")
                {
                    _path = null;
                    _forced = false;
                    Publish(AppUpdateState.UpToDate);
                }
                else if (state == "permission") Publish(AppUpdateState.NeedPermission);
                else if (state == "canceled") Publish(AppUpdateState.ReadyToInstall);
                else if (state != "pending")
                {
                    if (state == "missing" || state == "corrupt" || state == "signature_mismatch" || state == "package_mismatch") _path = null;
                    Publish(AppUpdateState.Error, "安装失败，请检查签名、系统权限与存储空间");
                }
            }
            catch (Exception) { Publish(AppUpdateState.Error, "无法启动安装，请重试"); }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _generation++;
            _lifetime.Cancel();
            _lifetime.Dispose();
            if (Snapshot.HasActiveDownload) _bridge.CancelDownload();
        }
    }
}
