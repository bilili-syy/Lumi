using System;
using System.Collections.Generic;

namespace PhotonVR.Core
{
    public enum VideoProjectionMode { Auto, Flat2D, Curved2D, Equirect180, Equirect360 }
    public enum VideoStereoLayout { Auto, Mono, SideBySide, TopBottom }
    public enum FormatConfidence { None, Low, Medium, High }
    public enum FormatSource { None, Title, Hashtag, SpatialMeta, Geometry, Mp4Box, Manual }

    public enum PlaybackOutputType
    {
        SampleableTexture = 0,
        AndroidSurfaceLayer = 1,
        HostedComponent = 2
    }

    public enum PlaybackErrorKind
    {
        None = 0,
        PrepareTimeout = 1,
        FileCorrupted = 2,
        NetworkError = 3,
        AuthExpired = 4,
        SourceEmpty = 5,
        UnsupportedFormat = 6,
        Unknown = 7,
        StreamEnded = 8
    }

    public enum PlaybackState
    {
        Idle = 0,
        LoadingSource = 1,
        Preparing = 2,
        Prepared = 3,
        FirstFrameSubmitted = 4,
        Playing = 5,
        Paused = 6,
        Error = 7
    }

    public enum EnvironmentMode
    {
        PassthroughMR = 0,
        DarkTheater = 1
    }

    [Serializable]
    public sealed class MediaSourceCapabilities
    {
        public bool CanSampleTexture = true;
        public bool CanPreload = false;
        public bool SupportsSeek = true;
        public bool SupportsComments = false;
        public bool SupportsDanmaku = false;
        public bool SupportsLike = false;
        public bool IsDemoOnly = false;
        public PlaybackOutputType OutputType = PlaybackOutputType.SampleableTexture;

        public MediaSourceCapabilities Clone()
        {
            return new MediaSourceCapabilities
            {
                CanSampleTexture = CanSampleTexture,
                CanPreload = CanPreload,
                SupportsSeek = SupportsSeek,
                SupportsComments = SupportsComments,
                SupportsDanmaku = SupportsDanmaku,
                SupportsLike = SupportsLike,
                IsDemoOnly = IsDemoOnly,
                OutputType = OutputType
            };
        }
    }

    [Serializable]
    public sealed class LiveQualityOption
    {
        public string Key = "";
        public string Label = "";
        public string Url = "";
    }

    [Serializable]
    public sealed class MediaItem
    {
        public string Id = "";
        public string Title = "";
        public string Author = "";
        public string Uri = "";
        public VideoProjectionMode Projection;
        public VideoStereoLayout Stereo;
        public bool SwapEyes;
        public VideoProjectionInfo DetectedFormat;
        public bool SizeKnown;
        public bool IsSpatialVideo;
        public bool ChannelFormatHinted;
        public string[] Hashtags = new string[0];
        public FormatConfidence FormatConfidence;
        public FormatSource FormatSource;
        public string FormatBadge = "";
        public bool HasManualFormat
        {
            get { return FormatSource == FormatSource.Manual || Projection != VideoProjectionMode.Auto ||
                Stereo != VideoStereoLayout.Auto || SwapEyes != DetectedFormat.SwapEyes; }
        }
        public void ApplyFormatOverride(VideoProjectionInfo format)
        {
            if (FormatSource != FormatSource.Manual) _automaticSource = FormatSource;
            Projection = format.Projection;
            Stereo = format.Stereo;
            SwapEyes = format.SwapEyes;
            FormatSource = FormatSource.Manual;
        }
        private FormatSource _automaticSource;
        public VideoProjectionMode ResolvedProjection
        {
            get { return Projection != VideoProjectionMode.Auto ? Projection :
                DetectedFormat.Projection != VideoProjectionMode.Auto ? DetectedFormat.Projection : VideoProjectionMode.Flat2D; }
        }
        public VideoStereoLayout ResolvedStereo
        {
            get { return Stereo != VideoStereoLayout.Auto ? Stereo :
                DetectedFormat.Stereo != VideoStereoLayout.Auto ? DetectedFormat.Stereo : VideoStereoLayout.Mono; }
        }
        public bool IsPanorama
        {
            get { return ResolvedProjection == VideoProjectionMode.Equirect180 || ResolvedProjection == VideoProjectionMode.Equirect360; }
        }

        public void ResetProjection()
        {
            if (FormatSource == FormatSource.Manual) FormatSource = _automaticSource;
            Projection = VideoProjectionMode.Auto;
            Stereo = VideoStereoLayout.Auto;
            SwapEyes = DetectedFormat.SwapEyes;
        }

        public int Width = 1080;
        public int Height = 1920;
        public int RotationDegrees = 0;
        public float PixelAspectRatio = 1.0f;
        public double DurationSeconds = 0.0;
        public bool IsDemo = false;
        public bool IsLive = false;
        public string LiveRoomId = "";
        public string LiveWebRid = "";
        public string CoverUrl = "";
        public string AuthorAvatarUrl = "";
        public long ViewerCount = 0;
        public long LikeCount = 0;
        public long CreateTimeUtcSeconds = 0;
        public bool NeedsStreamResolve = false;
        public string ActiveQualityKey = "";
        public List<LiveQualityOption> QualityOptions = new List<LiveQualityOption>();
        public MediaSourceCapabilities Capabilities = new MediaSourceCapabilities();

        /// <summary>
        /// Creates a safe copy of this media item (cloning Capabilities, QualityOptions list, and Hashtags array)
        /// so playback resolution or format overrides never mutate shared queue or search snapshot items.
        /// </summary>
        public MediaItem Clone()
        {
            var copy = new MediaItem
            {
                Id = Id,
                Title = Title,
                Author = Author,
                Uri = Uri,
                Projection = Projection,
                Stereo = Stereo,
                SwapEyes = SwapEyes,
                DetectedFormat = DetectedFormat,
                SizeKnown = SizeKnown,
                IsSpatialVideo = IsSpatialVideo,
                ChannelFormatHinted = ChannelFormatHinted,
                Hashtags = Hashtags != null ? (string[])Hashtags.Clone() : new string[0],
                FormatConfidence = FormatConfidence,
                FormatSource = FormatSource,
                FormatBadge = FormatBadge,
                Width = Width,
                Height = Height,
                RotationDegrees = RotationDegrees,
                PixelAspectRatio = PixelAspectRatio,
                DurationSeconds = DurationSeconds,
                IsDemo = IsDemo,
                IsLive = IsLive,
                LiveRoomId = LiveRoomId,
                LiveWebRid = LiveWebRid,
                CoverUrl = CoverUrl,
                AuthorAvatarUrl = AuthorAvatarUrl,
                ViewerCount = ViewerCount,
                LikeCount = LikeCount,
                CreateTimeUtcSeconds = CreateTimeUtcSeconds,
                NeedsStreamResolve = NeedsStreamResolve,
                ActiveQualityKey = ActiveQualityKey,
                QualityOptions = QualityOptions != null ? new List<LiveQualityOption>(QualityOptions) : new List<LiveQualityOption>(),
                Capabilities = Capabilities != null ? Capabilities.Clone() : new MediaSourceCapabilities()
            };
            copy._automaticSource = _automaticSource;
            return copy;
        }

        /// <summary>
        /// Computes display aspect ratio respecting MP4 rotation metadata and pixel aspect ratio.
        /// </summary>
        public float GetDisplayAspectRatio()
        {
            int w = Width > 0 ? Width : 1080;
            int h = Height > 0 ? Height : 1920;
            float par = PixelAspectRatio > 0.01f ? PixelAspectRatio : 1.0f;
            int normRot = ((RotationDegrees % 360) + 360) % 360;
            bool swap = normRot == 90 || normRot == 270;
            float perEyeWidth = w * par * (ResolvedStereo == VideoStereoLayout.SideBySide ? 0.5f : 1f);
            float perEyeHeight = h * (ResolvedStereo == VideoStereoLayout.TopBottom ? 0.5f : 1f);
            float effW = swap ? perEyeHeight : perEyeWidth;
            float effH = swap ? perEyeWidth : perEyeHeight;
            return effH > 0.01f ? effW / effH : 9f / 16f;
        }
    }

    public sealed class MediaPageResult
    {
        public List<MediaItem> Items = new List<MediaItem>();
        public string NextCursor = "";
        public bool HasMore = false;
        public PlaybackErrorKind Error = PlaybackErrorKind.None;
        public string ErrorMessage = "";
    }

    public sealed class PlaybackErrorInfo
    {
        public PlaybackErrorKind Kind;
        public string Message;
        public bool CanRetry;
        public bool CanSkip;
        public bool CanFallbackToLocal;

        public PlaybackErrorInfo(
            PlaybackErrorKind kind,
            string message,
            bool canRetry = true,
            bool canSkip = true,
            bool canFallbackToLocal = true)
        {
            Kind = kind;
            Message = message ?? "";
            CanRetry = canRetry;
            CanSkip = canSkip;
            CanFallbackToLocal = canFallbackToLocal;
        }
    }
}
