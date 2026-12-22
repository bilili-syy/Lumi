using System;
using System.Text.RegularExpressions;
using System.Collections.Generic;

namespace PhotonVR.Core
{
    [Serializable]
    public sealed class AppUpdateManifest
    {
        public int schema;
        public string platform, channel, packageId;
        public long versionCode, minSupportedVersionCode;
        public string versionName;
        public bool force;
        public string url;
        public long size;
        public string sha256, signingCertSha256;
        public int minOsSdk;
        public string releasedAt, notes;
        public int rollout;
    }

    public static class AppUpdateManifestParser
    {
        public static AppUpdateManifest ParseForChannel(string json, string platform, string channel)
        {
            try
            {
                var root = (Dictionary<string, object>)StrictJson.Parse(json);
                if (StrictJson.Integer(root, "schema", 0) != 1) return null;
                var row = root;
                if (root.ContainsKey("releases"))
                {
                    var releases = (Dictionary<string, object>)root["releases"];
                    row = (Dictionary<string, object>)releases[platform + ":" + channel];
                }
                if (StrictJson.Integer(row, "schema", 1) != 1) return null;
                var release = new AppUpdateManifest {
                    schema = 1, platform = StrictJson.Field(row, "platform", ""), channel = StrictJson.Field(row, "channel", ""),
                    packageId = StrictJson.Field(row, "packageId", ""), versionName = StrictJson.Field(row, "versionName", ""),
                    versionCode = StrictJson.Integer(row, "versionCode", 0),
                    minSupportedVersionCode = StrictJson.Integer(row, "minSupportedVersionCode", 0),
                    force = StrictJson.Field(row, "force", false), url = StrictJson.Field(row, "url", ""),
                    size = StrictJson.Integer(row, "size", 0), sha256 = StrictJson.Field(row, "sha256", ""),
                    signingCertSha256 = StrictJson.Field(row, "signingCertSha256", ""),
                    minOsSdk = checked((int)StrictJson.Integer(row, "minOsSdk", 0)),
                    rollout = checked((int)StrictJson.Integer(row, "rollout", 100)),
                    releasedAt = StrictJson.Field(row, "releasedAt", ""), notes = StrictJson.Field(row, "notes", "")
                };
                return release.platform == platform && release.channel == channel ? release : null;
            }
            catch (Exception) { return null; }
        }
    }

    public sealed class AppUpdateLocalContext
    {
        public string Platform, Channel, PackageId, ExpectedSigningCertSha256;
        public long VersionCode, SkippedVersionCode;
        public int OsSdk, DeviceBucket0To99;
    }

    public enum AppUpdateDecision { Invalid, UpToDate, Skipped, Optional, Forced }

    public static class AppUpdateEvaluator
    {
        private static bool Matches(string value, string local)
        {
            return !string.IsNullOrWhiteSpace(value) && value == local;
        }

        private static bool ValidUrl(string value)
        {
            if (string.IsNullOrEmpty(value) || Regex.IsMatch(value, @"[\s\p{Cc}\\#]")) return false;
            if (value.StartsWith("/api/", StringComparison.Ordinal))
            {
                string path = value.Split('?')[0];
                if (path.Length == 5 || Regex.IsMatch(path, @"%(?:2f|5c|25)", RegexOptions.IgnoreCase)) return false;
                foreach (string segment in path.Split('/'))
                {
                    string decoded = Uri.UnescapeDataString(segment);
                    if (decoded == ".." || decoded == ".") return false;
                }
                return true;
            }
            Uri uri;
            return value.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                && Uri.TryCreate(value, UriKind.Absolute, out uri) && uri.Scheme == Uri.UriSchemeHttps
                && uri.Host.Length > 0 && uri.UserInfo.Length == 0 && uri.Port > 0
                && !Regex.IsMatch(value, @"%(?![a-fA-F0-9]{2})");
        }

        public static AppUpdateDecision Evaluate(AppUpdateLocalContext local, AppUpdateManifest manifest, bool isManualCheck)
        {
            if (local == null || manifest == null || manifest.schema != 1 || manifest.versionCode <= 0
                || manifest.minSupportedVersionCode < 0 || manifest.minSupportedVersionCode > manifest.versionCode
                || manifest.rollout < 0 || manifest.rollout > 100 || manifest.minOsSdk < 0
                || (!string.IsNullOrEmpty(local.ExpectedSigningCertSha256) && !string.IsNullOrEmpty(manifest.signingCertSha256)
                    && !string.Equals(local.ExpectedSigningCertSha256, manifest.signingCertSha256, StringComparison.OrdinalIgnoreCase))
                || manifest.size <= 0 || !Regex.IsMatch(manifest.sha256 ?? "", @"\A[0-9a-fA-F]{64}\z")
                || !ValidUrl(manifest.url) || !Matches(manifest.packageId, local.PackageId)
                || !Matches(manifest.platform, local.Platform) || !Matches(manifest.channel, local.Channel))
                return AppUpdateDecision.Invalid;
            if (local.OsSdk < manifest.minOsSdk || manifest.versionCode <= local.VersionCode)
                return AppUpdateDecision.UpToDate;
            if (local.VersionCode < manifest.minSupportedVersionCode || manifest.force)
                return AppUpdateDecision.Forced;
            if (manifest.rollout >= 1 && manifest.rollout < 100 && local.DeviceBucket0To99 >= manifest.rollout)
                return AppUpdateDecision.UpToDate;
            if (!isManualCheck && manifest.versionCode == local.SkippedVersionCode)
                return AppUpdateDecision.Skipped;
            return AppUpdateDecision.Optional;
        }
    }

    public static class AppUpdateCheckPolicy
    {
        public static int IntervalSeconds(int consecutiveFailures)
        {
            return consecutiveFailures == 1 ? 3600 : consecutiveFailures == 2 ? 21600 : 86400;
        }

        // lastAttemptUtcSeconds <= 0 means no prior check. Recover after a device clock rollback.
        public static bool ShouldCheck(long nowUtcSeconds, long lastAttemptUtcSeconds,
            int consecutiveFailures, bool isManualCheck)
        {
            return isManualCheck || lastAttemptUtcSeconds <= 0 || nowUtcSeconds < lastAttemptUtcSeconds
                || nowUtcSeconds - lastAttemptUtcSeconds >= IntervalSeconds(consecutiveFailures);
        }
    }
}
