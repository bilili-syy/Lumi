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
                            RotationDegrees = rot,
                            PixelAspectRatio = 1.0f,
                            IsDemo = false,
                            Capabilities = Capabilities.Clone()
                        });
                    }
                }
            }

            // Also discover user-copied MP4 files inside app-specific directory (Section 5.2)
            string userDir = Path.Combine(Application.persistentDataPath, "UserVideos");
            try
            {
                if (!Directory.Exists(userDir))
                {
                    Directory.CreateDirectory(userDir);
                }

                string[] userFiles = Directory.GetFiles(userDir, "*.mp4", SearchOption.TopDirectoryOnly);
                Array.Sort(userFiles, StringComparer.OrdinalIgnoreCase);
                foreach (string fullPath in userFiles)
                {
                    string fileName = Path.GetFileName(fullPath);
                    _cachedItems.Add(new MediaItem
                    {
                        Id = "user_" + fileName,
                        Title = "[本地] " + Path.GetFileNameWithoutExtension(fileName),
                        Author = "用户本地视频",
                        Uri = fullPath,
                        PixelAspectRatio = 1.0f,
                        IsDemo = false,
                        Capabilities = Capabilities.Clone()
                    });
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[LocalSampleMediaSource] Failed scanning UserVideos directory: " + ex.Message);
            }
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
