using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using PhotonVR.Core;
using UnityEngine;
using UnityEngine.Networking;

namespace PhotonVR.Sources
{
    /// <summary>
    /// Offline local media source for M1:
    /// 1) Loads bundled Section 7 diagnostic samples from StreamingAssets/Samples/ (copying to persistentDataPath on Android APK).
    /// 2) Also scans persistentDataPath/UserVideos/ for user-supplied local MP4 files.
    /// </summary>
    public sealed class LocalSampleMediaSource : IMediaSource
    {
        [Serializable]
        private sealed class SampleIndexWrapper
        {
            public SampleEntry[] samples;
        }

        [Serializable]
        private sealed class SampleEntry
        {
            public string file;
            public string role;
            public string rotation;
        }

        private readonly List<MediaItem> _cachedItems = new List<MediaItem>();
        private bool _loaded;
        private Task _buildingCatalog;

        public string SourceId { get { return "local_samples"; } }
        public string DisplayName { get { return "本地样片与用户视频"; } }
        public bool IsDemoSource { get { return false; } }
        public MediaSourceCapabilities Capabilities { get; private set; }

        public LocalSampleMediaSource()
        {
            Capabilities = new MediaSourceCapabilities
            {
                CanSampleTexture = true,
                CanPreload = true,
                SupportsSeek = true,
                SupportsComments = false,
                SupportsDanmaku = false,
                SupportsLike = false,
                IsDemoOnly = false,
                OutputType = PlaybackOutputType.SampleableTexture
            };
        }

        public void ResetPagination()
        {
            _loaded = false;
        }

        public async Task<MediaPageResult> LoadPageAsync(string cursor, int count, CancellationToken cancellationToken)
        {
            var page = new MediaPageResult();
            if (_loaded && !string.IsNullOrEmpty(cursor))
            {
                page.HasMore = false;
                return page;
            }

            // Browser tabs and the playback fallback can request the APK files concurrently.
            // Finish a single extraction and let each caller cancel its own result.
            cancellationToken.ThrowIfCancellationRequested();
            if (_buildingCatalog == null || _buildingCatalog.IsFaulted || _buildingCatalog.IsCanceled ||
                (_buildingCatalog.IsCompleted && _cachedItems.Count == 0))
            {
                _cachedItems.Clear();
                _buildingCatalog = BuildLocalCatalogAsync(CancellationToken.None);
            }
            await _buildingCatalog;
            cancellationToken.ThrowIfCancellationRequested();

            _loaded = true;
            page.Items.AddRange(_cachedItems);
            page.HasMore = false;
            page.NextCursor = "";
            return page;
        }

        private async Task BuildLocalCatalogAsync(CancellationToken ct)
        {
            string samplesRoot = Path.Combine(Application.streamingAssetsPath, "Samples");
            string indexPath = Path.Combine(samplesRoot, "samples_index.json");

            string jsonText = await ReadStreamingTextAsync(indexPath, ct);
            if (!string.IsNullOrEmpty(jsonText))
            {
                SampleIndexWrapper wrapper = JsonUtility.FromJson<SampleIndexWrapper>(jsonText);
                if (wrapper != null && wrapper.samples != null)
                {
                    foreach (SampleEntry entry in wrapper.samples)
                    {
                        ct.ThrowIfCancellationRequested();
                        if (entry == null || string.IsNullOrEmpty(entry.file))
                        {
                            continue;
                        }

                        string playablePath = await EnsurePlayableSamplePathAsync(entry.file, ct);
                        if (string.IsNullOrEmpty(playablePath))
                        {
                            continue;
                        }

                        int rot = 0;
                        if (!string.IsNullOrEmpty(entry.rotation))
                        {
                            string digits = entry.rotation.Replace("°", "").Trim();
                            int.TryParse(digits, out rot);
                        }

                        _cachedItems.Add(new MediaItem
                        {
                            Id = "sample_" + entry.file,
                            Title = string.IsNullOrEmpty(entry.role) ? entry.file : entry.role,
                            Author = "内置测试样片",
                            Uri = playablePath,
                            DetectedFormat = VideoProjectionDetector.Detect(entry.file),
                            RotationDegrees = rot,
                            PixelAspectRatio = 1.0f,
                            IsDemo = false,
                            Capabilities = Capabilities.Clone()
                        });
                    }
                }
            }

            string userDir = Path.Combine(Application.persistentDataPath, "UserVideos");
            try { _cachedItems.AddRange(await Task.Run(() => Scan(userDir, ct), ct)); }
            catch (IOException) { Debug.LogWarning("[Local] UserVideos unavailable"); }
            catch (UnauthorizedAccessException) { Debug.LogWarning("[Local] UserVideos permission denied"); }
        }

        public async Task RegisterImportAsync(string path, CancellationToken ct)
        {
            if (_buildingCatalog != null) await _buildingCatalog;
            var item = await Task.Run(() => ReadLocalItem(path), ct);
            ct.ThrowIfCancellationRequested();
            if (item == null) throw new IOException("Invalid video reference");
            _cachedItems.RemoveAll(existing => existing.Id == item.Id);
            _cachedItems.Insert(0, item);
        }

        private List<MediaItem> Scan(string directory, CancellationToken ct)
        {
            Directory.CreateDirectory(directory);
            var files = Directory.GetFiles(directory);
            Array.Sort(files, StringComparer.OrdinalIgnoreCase);
            var items = new List<MediaItem>();
            foreach (string path in files)
            {
                ct.ThrowIfCancellationRequested();
                try { var item = ReadLocalItem(path); if (item != null) items.Add(item); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            return items;
        }

        private MediaItem ReadLocalItem(string path)
        {
            bool reference = path.EndsWith(".vrref", StringComparison.OrdinalIgnoreCase);
            string name = reference ? Path.GetFileNameWithoutExtension(path) : Path.GetFileName(path);
            switch (Path.GetExtension(name).ToLowerInvariant())
            {
                case ".mp4": case ".mov": case ".webm": case ".mkv": break;
                default: return null;
            }
            string uri = path;
            VideoProjectionInfo format;
            if (!reference) format = VideoProjectionDetector.DetectFile(path);
            else
            {
#if UNITY_ANDROID && !UNITY_EDITOR
                if (new FileInfo(path).Length > 16384) return null;
                uri = File.ReadAllText(path);
                if (!uri.StartsWith("content://", StringComparison.Ordinal)) return null;
                AndroidJNI.AttachCurrentThread();
                try
                {
                    using var bridge = new AndroidJavaClass("com.photonvr.media.LocalFilePickerBridge");
                    using var unity = new AndroidJavaClass("com.unity3d.player.UnityPlayer");
                    using var host = unity.GetStatic<AndroidJavaObject>("currentActivity");
                    using var fd = bridge.CallStatic<AndroidJavaObject>("openMetadata", host, uri);
                    if (fd == null) return null;
                    try { format = VideoProjectionDetector.DetectFile("/proc/self/fd/" + fd.Call<int>("getFd"), name); }
                    finally { fd.Call("close"); }
                }
                catch (AndroidJavaException) { return null; }
                finally { AndroidJNI.DetachCurrentThread(); }
#else
                return null;
#endif
            }
            string badge = MediaFormatClassifier.Badge(format);
            return new MediaItem { Id = "user_" + name, Title = "[本地] " + Path.GetFileNameWithoutExtension(name),
                Author = "用户本地视频", Uri = uri, DetectedFormat = format, SwapEyes = format.SwapEyes,
                FormatBadge = badge,
                FormatConfidence = format.HasMp4Metadata || badge.Length != 0 ? FormatConfidence.High : FormatConfidence.None,
                FormatSource = format.HasMp4Metadata ? FormatSource.Mp4Box : badge.Length != 0 ? FormatSource.Title : FormatSource.None,
                Capabilities = Capabilities.Clone() };
        }

        private static async Task<string> ReadStreamingTextAsync(string path, CancellationToken ct)
        {
            if (path.Contains("://") || path.Contains(":///"))
            {
                using (UnityWebRequest req = UnityWebRequest.Get(path))
                {
                    var op = req.SendWebRequest();
                    while (!op.isDone)
                    {
                        ct.ThrowIfCancellationRequested();
                        await Task.Yield();
                    }
                    if (req.result == UnityWebRequest.Result.Success)
                    {
                        return req.downloadHandler.text;
                    }
                    Debug.LogWarning("[LocalSampleMediaSource] Cannot read StreamingAssets index: " + req.error);
                    return null;
                }
            }

            return File.Exists(path) ? File.ReadAllText(path) : null;
        }

        private static async Task<string> EnsurePlayableSamplePathAsync(string fileName, CancellationToken ct)
        {
            string srcPath = Path.Combine(Application.streamingAssetsPath, "Samples", fileName);
            if (!srcPath.Contains("://") && !srcPath.Contains(":///"))
            {
                return File.Exists(srcPath) ? srcPath : null;
            }

            // On Android APK, extract bundled sample to persistentDataPath once so VideoPlayer can seek cleanly.
            string cacheDir = Path.Combine(Application.persistentDataPath, "BundledSamples");
            if (!Directory.Exists(cacheDir))
            {
                Directory.CreateDirectory(cacheDir);
            }
            string dstPath = Path.Combine(cacheDir, fileName);
            if (File.Exists(dstPath) && new FileInfo(dstPath).Length > 0)
            {
                return dstPath;
            }

            using (UnityWebRequest req = UnityWebRequest.Get(srcPath))
            {
                var op = req.SendWebRequest();
                while (!op.isDone)
                {
                    ct.ThrowIfCancellationRequested();
                    await Task.Yield();
                }

                if (req.result != UnityWebRequest.Result.Success)
                {
                    Debug.LogWarning("[LocalSampleMediaSource] Failed extracting sample " + fileName + ": " + req.error);
                    return null;
                }

                File.WriteAllBytes(dstPath, req.downloadHandler.data);
                return dstPath;
            }
        }
    }
}
