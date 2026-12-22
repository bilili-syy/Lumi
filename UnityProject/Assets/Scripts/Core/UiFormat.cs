using System;
using System.Globalization;

namespace PhotonVR.Core
{
    public static class UiFormat
    {
        public static string Count(long n)
        {
            if (n < 10000) return Math.Max(0L, n).ToString(CultureInfo.InvariantCulture);
            bool large = n >= 100000000;
            decimal scaled = n / (large ? 100000000m : 10000m);
            return Math.Round(scaled, 1, MidpointRounding.AwayFromZero).ToString("0.0", CultureInfo.InvariantCulture)
                + (large ? "亿" : "万");
        }

        public static string Duration(double seconds)
        {
            if (seconds <= 0 || double.IsNaN(seconds) || double.IsInfinity(seconds)) return "00:00";
            long total = seconds >= long.MaxValue ? long.MaxValue : (long)seconds;
            string mmss = string.Format(CultureInfo.InvariantCulture, "{0:00}:{1:00}", total / 60 % 60, total % 60);
            return total < 3600 ? mmss : (total / 3600).ToString(CultureInfo.InvariantCulture) + ":" + mmss;
        }

        private static readonly DateTime UnixEpochUtc = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        private const long MaxUnixUtcSeconds = 253402300799L;

        public static string LiveViewers(long viewers)
        {
            return viewers <= 0 ? "直播" : "直播" + UiStrings.Sep + Count(viewers) + "人";
        }

        public static string RelativeTime(long createTimeUtcSeconds, long nowUtcSeconds)
        {
            if (createTimeUtcSeconds <= 0 || createTimeUtcSeconds > MaxUnixUtcSeconds) return "";
            if (nowUtcSeconds <= createTimeUtcSeconds) return "刚刚";
            long diff = nowUtcSeconds - createTimeUtcSeconds;
            if (diff < 60L) return "刚刚";
            if (diff < 3600L) return (diff / 60L).ToString(CultureInfo.InvariantCulture) + "分钟前";
            if (diff < 86400L) return (diff / 3600L).ToString(CultureInfo.InvariantCulture) + "小时前";
            if (diff < 30L * 86400L) return (diff / 86400L).ToString(CultureInfo.InvariantCulture) + "天前";
            if (diff < 365L * 86400L) return (diff / (30L * 86400L)).ToString(CultureInfo.InvariantCulture) + "月前";
            return UnixEpochUtc.AddSeconds(createTimeUtcSeconds).ToString("yyyy-MM", CultureInfo.InvariantCulture);
        }
    }
}
