using System;
using System.Text.RegularExpressions;

namespace PhotonVR.Core
{
    public static class MediaFormatClassifier
    {
        // ASCII boundaries let Chinese characters touch an abbreviation without matching YOUTUBE or ABOUT.
        private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
        private static readonly Regex Vr180 = Angle("180");
        private static readonly Regex Vr360 = Angle("360");
        private static readonly Regex Side = Stereo("[hf]?sbs", "左右");
        private static readonly Regex Top = Stereo("tb|ou|[hf]tb", "上下");
        private static readonly Regex Panorama = new Regex(@"全景|环视|球幕|(?<![a-z0-9])(?:vr|panorama|equirectangular)(?![a-z0-9])", Options);

        private static Regex Angle(string angle)
        {
            string n = @"(?<![0-9])" + angle + @"(?![0-9])";
            return new Regex(@"(?<![a-z0-9])vr[ _-]*" + n + @"(?![a-z0-9])|(?<![a-z0-9])" + n +
                @"[ _-]*vr(?![a-z0-9])|" + n + @"\s*(?:°|度|全景)|全景\s*" + n, Options);
        }

        private static Regex Stereo(string tokens, string direction)
        {
            return new Regex(@"(?<![a-z0-9])(?:" + tokens + @")(?![a-z0-9])|" + direction +
                @"\s*(?:3d(?!\s*(?:打印|建模|动画))|立体|分屏|双目)|(?:3d|立体|双目)\s*" + direction, Options);
        }

        internal static VideoProjectionMode Projection(string text)
        {
            bool half = Vr180.IsMatch(text), full = Vr360.IsMatch(text);
            if (half == full) return VideoProjectionMode.Flat2D;
            return half ? VideoProjectionMode.Equirect180 : VideoProjectionMode.Equirect360;
        }

        internal static VideoStereoLayout Stereo(string text)
        {
            bool side = Side.IsMatch(text), top = Top.IsMatch(text);
            if (side == top) return VideoStereoLayout.Mono;
            return side ? VideoStereoLayout.SideBySide : VideoStereoLayout.TopBottom;
        }

        internal static bool PanoramaHint(string text) { return Panorama.IsMatch(text); }

        // Classify the displayed full frame before splitting stereo eyes. Pixel aspect belongs to encoded X.
        internal static double FullFrameAspect(MediaItem item)
        {
            double width = item.Width * (item.PixelAspectRatio > .01f ? (double)item.PixelAspectRatio : 1.0);
            int rotation = ((item.RotationDegrees % 360) + 360) % 360;
            return rotation == 90 || rotation == 270 ? item.Height / width : width / item.Height;
        }

        private static bool PanoramicFrame(MediaItem item)
        {
            if (!item.SizeKnown || item.Width <= 0 || item.Height <= 0) return false;
            double ratio = FullFrameAspect(item);
            return Math.Abs(ratio - 2) <= .08 || Math.Abs(ratio - 4) <= .16;
        }

        public static void Classify(MediaItem item)
        {
            if (item == null || item.IsLive || item.HasManualFormat || item.DetectedFormat.HasMp4Metadata || item.FormatSource == FormatSource.Mp4Box) return;
            string title = item.Title ?? "";
            // Separate tags so two unrelated tags cannot manufacture a compound signal.
            string tags = item.Hashtags == null ? "" : string.Join("#", item.Hashtags);
            var projection = Projection(title);
            var stereo = Stereo(title);
            bool fromTitle = projection != VideoProjectionMode.Flat2D || stereo != VideoStereoLayout.Mono;
            if (projection == VideoProjectionMode.Flat2D) projection = Projection(tags);
            if (stereo == VideoStereoLayout.Mono) stereo = Stereo(tags);
            bool hint = PanoramaHint(title) || PanoramaHint(tags);
            bool geometry = projection == VideoProjectionMode.Flat2D && hint && PanoramicFrame(item);
            if (geometry) projection = VideoProjectionMode.Equirect360;
            bool high = projection != VideoProjectionMode.Flat2D || stereo != VideoStereoLayout.Mono;
            item.DetectedFormat = new VideoProjectionInfo { Projection = projection, Stereo = stereo };
            item.FormatConfidence = high ? FormatConfidence.High : hint || item.IsSpatialVideo ? FormatConfidence.Medium : FormatConfidence.None;
            item.FormatSource = geometry ? FormatSource.Geometry : high ? (fromTitle ? FormatSource.Title : FormatSource.Hashtag) :
                hint ? (PanoramaHint(title) ? FormatSource.Title : FormatSource.Hashtag) : item.IsSpatialVideo ? FormatSource.SpatialMeta : FormatSource.None;
            item.FormatBadge = high ? Badge(item.DetectedFormat) : hint ? "疑似全景" : item.IsSpatialVideo ? "空间视频" : "";
        }

        public static string Badge(VideoProjectionInfo info)
        {
            string angle = info.Projection == VideoProjectionMode.Equirect180 ? "VR180" :
                info.Projection == VideoProjectionMode.Equirect360 ? "VR360" : "";
            string stereo = info.Stereo == VideoStereoLayout.SideBySide ? "SBS" : info.Stereo == VideoStereoLayout.TopBottom ? "TB" : "";
            return (angle + " " + stereo).Trim();
        }

        public static bool UpgradeWithGeometry(MediaItem item)
        {
            if (item == null || item.IsLive || item.HasManualFormat || item.DetectedFormat.HasMp4Metadata ||
                item.FormatSource == FormatSource.Mp4Box) return false;
            if (item.ChannelFormatHinted &&
                (item.DetectedFormat.Projection == VideoProjectionMode.Equirect180 ||
                 item.DetectedFormat.Projection == VideoProjectionMode.Equirect360) &&
                FormatChannelCatalog.IsPortraitIncompatibleWithPanorama(item))
            {
                item.DetectedFormat = new VideoProjectionInfo { Projection = VideoProjectionMode.Flat2D, Stereo = VideoStereoLayout.Mono };
                item.ChannelFormatHinted = false;
                item.FormatBadge = "";
                item.FormatSource = FormatSource.None;
                item.FormatConfidence = FormatConfidence.None;
                return true;
            }
            if (item.FormatConfidence != FormatConfidence.Medium ||
                !PanoramicFrame(item) || item.DetectedFormat.Projection != VideoProjectionMode.Flat2D ||
                item.DetectedFormat.Stereo != VideoStereoLayout.Mono) return false;
            if (!PanoramaHint(item.Title ?? "") && !PanoramaHint(string.Join("#", item.Hashtags ?? new string[0]))) return false;
            item.DetectedFormat.Projection = VideoProjectionMode.Equirect360;
            item.FormatSource = FormatSource.Geometry;
            item.FormatConfidence = FormatConfidence.High;
            item.FormatBadge = Badge(item.DetectedFormat);
            return true;
        }
    }
}
