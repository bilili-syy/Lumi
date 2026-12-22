using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace PhotonVR.Core
{
    public enum SearchIntent { None, VR180, VR360, Stereo3D, AnyPanorama }

    public static class SearchIntentParser
    {
        public static SearchIntent Parse(string query)
        {
            string text = (query ?? "").Trim();
            var projection = MediaFormatClassifier.Projection(text);
            if (projection == VideoProjectionMode.Equirect180) return SearchIntent.VR180;
            if (projection == VideoProjectionMode.Equirect360) return SearchIntent.VR360;
            if (MediaFormatClassifier.Stereo(text) != VideoStereoLayout.Mono ||
                Regex.IsMatch(text, @"^(?:3[dD]|立体)$|(?:3[dD]|立体)(?:电影|视频|影片)")) return SearchIntent.Stereo3D;
            return MediaFormatClassifier.PanoramaHint(text) ? SearchIntent.AnyPanorama : SearchIntent.None;
        }

        public static bool Matches(MediaItem item, SearchIntent intent)
        {
            if (item == null || item.IsLive || item.FormatConfidence < FormatConfidence.Medium) return false;
            var format = item.DetectedFormat;
            switch (intent)
            {
                case SearchIntent.VR180: return format.Projection == VideoProjectionMode.Equirect180;
                case SearchIntent.VR360: return format.Projection == VideoProjectionMode.Equirect360;
                case SearchIntent.Stereo3D: return format.Stereo == VideoStereoLayout.SideBySide || format.Stereo == VideoStereoLayout.TopBottom ||
                    (item.FormatConfidence == FormatConfidence.Medium && item.IsSpatialVideo);
                case SearchIntent.AnyPanorama: return format.Projection == VideoProjectionMode.Equirect180 || format.Projection == VideoProjectionMode.Equirect360 ||
                    (item.FormatConfidence == FormatConfidence.Medium && item.FormatSource != FormatSource.SpatialMeta);
                default: return false;
            }
        }

        // Partition only the incoming batch. Earlier pages and the order within each group stay intact.
        public static int Prioritize(List<MediaItem> items, SearchIntent intent)
        {
            if (items == null || intent == SearchIntent.None) return 0;
            var high = new List<MediaItem>();
            var medium = new List<MediaItem>();
            var other = new List<MediaItem>();
            foreach (var item in items)
            {
                if (!Matches(item, intent)) other.Add(item);
                else if (item.FormatConfidence == FormatConfidence.High) high.Add(item);
                else medium.Add(item);
            }
            items.Clear();
            items.AddRange(high);
            items.AddRange(medium);
            items.AddRange(other);
            return high.Count + medium.Count;
        }
    }
}
