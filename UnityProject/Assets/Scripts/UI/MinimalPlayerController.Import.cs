using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace PhotonVR.UI
{
    public sealed partial class MinimalPlayerController
    {
        private CancellationTokenSource _import;
        private bool _hasImportedVideo;
        internal bool ImportingVideo => _import != null;

        private void CancelImport()
        {
            if (_import == null) return;
            _import.Cancel();
#if UNITY_ANDROID && !UNITY_EDITOR
            using var bridge = new AndroidJavaClass("com.photonvr.media.LocalFilePickerBridge");
            bridge.CallStatic("cancel");
#endif
        }

        internal async void ToggleVideoImport()
        {
            if (ImportingVideo) { CancelImport(); return; }
            using var operation = new CancellationTokenSource();
            _import = operation;
            bool reload = false;
            try
            {
                queuePanel?.ImportChanged(false);
                ShowToast("正在选择本地视频");
                var progress = new Progress<string>(text => { if (this && _import == operation) ShowToast(text); });
                string path = await PickAsync(operation.Token, progress);
                if (!this) return;
                if (string.IsNullOrEmpty(path)) { ShowToast("已取消导入"); return; }
                await _localSource.RegisterImportAsync(path, destroyCancellationToken);
                if (!this) return;
                _hasImportedVideo = reload = true;
                _channelSnapshots.Remove("local");
                ShowToast("导入完成，已添加到本地列表");
            }
            catch (OperationCanceledException) { if (this) ShowToast("已取消导入"); }
            catch (Exception e) { if (this) ShowToast(e is ImportException ? e.Message : "导入失败，请检查文件和可用空间"); }
            finally { _import = null; if (this) queuePanel?.ImportChanged(reload); }
        }

        private sealed class ImportException : Exception { public ImportException(string message) : base(message) { } }
        private static string ProgressText(long done, long size) => size > 0 ? $"正在导入 {100d * done / size:F0}%" : $"正在导入 {done >> 20} MB";

        private static Task<string> PickAsync(CancellationToken ct, IProgress<string> progress)
        {
#if UNITY_EDITOR
            string source = UnityEditor.EditorUtility.OpenFilePanelWithFilters("导入本地视频", "", new[] { "视频", "mp4,mkv,webm,mov" });
            if (string.IsNullOrEmpty(source)) return Task.FromResult("");
            string dir = Path.Combine(Application.persistentDataPath, "UserVideos");
            return Task.Run(() => CopyLocal(source, dir, ct, progress), ct);
#elif UNITY_ANDROID
            var cb = new ImportCallback(progress);
            using var unity = new AndroidJavaClass("com.unity3d.player.UnityPlayer");
            using var host = unity.GetStatic<AndroidJavaObject>("currentActivity");
            using var bridge = new AndroidJavaClass("com.photonvr.media.LocalFilePickerBridge");
            bridge.CallStatic("pick", host, cb);
            return cb.Result.Task;
#else
            throw new ImportException("此平台可将视频放入 UserVideos 目录");
#endif
        }

#if UNITY_EDITOR
        public static string CopyLocal(string source, string directory, CancellationToken ct, IProgress<string> progress)
        {
            Directory.CreateDirectory(directory);
            string temp = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".part");
            string name = Path.GetFileNameWithoutExtension(source), ext = Path.GetExtension(source);
            try
            {
                using (var input = File.OpenRead(source))
                using (var output = File.Open(temp, FileMode.CreateNew, FileAccess.Write))
                {
                    if (input.Length == 0 || new DriveInfo(Path.GetPathRoot(directory)).AvailableFreeSpace < input.Length + 134217728L) throw new IOException();
                    byte[] block = new byte[262144];
                    var watch = System.Diagnostics.Stopwatch.StartNew();
                    progress.Report("正在导入本地视频");
                    int n;
                    while ((n = input.Read(block, 0, block.Length)) > 0)
                    {
                        ct.ThrowIfCancellationRequested();
                        output.Write(block, 0, n);
                        if (watch.ElapsedMilliseconds >= 1000) { watch.Restart(); progress.Report(ProgressText(input.Position, input.Length)); }
                    }
                }
                ct.ThrowIfCancellationRequested();
                for (int i = 0; i < 10000; i++)
                {
                    string path = Path.Combine(directory, name + (i == 0 ? "" : "_" + i) + ext);
                    if (File.Exists(path)) continue;
                    File.Move(temp, path);
                    return path;
                }
                throw new IOException();
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
#elif UNITY_ANDROID
        [UnityEngine.Scripting.Preserve]
        private sealed class ImportCallback : AndroidJavaProxy
        {
            private readonly IProgress<string> _progress;
            internal readonly TaskCompletionSource<string> Result = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            internal ImportCallback(IProgress<string> progress) : base("com.photonvr.media.LocalFilePickerBridge$ImportCallback") { _progress = progress; }
            [UnityEngine.Scripting.Preserve] public void onProgress(long done, long total) => _progress.Report(ProgressText(done, total));
            [UnityEngine.Scripting.Preserve] public void onImported(bool ok, string path, string message)
            {
                if (ok) Result.TrySetResult(path); else Result.TrySetException(new ImportException(message));
            }
        }
#endif
    }
}
