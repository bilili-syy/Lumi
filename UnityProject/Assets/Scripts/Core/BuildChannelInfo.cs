namespace PhotonVR.Core
{
    public static class BuildChannelInfo
    {
#if TARGET_PICO
        public const string Platform = "pico";
#else
        public const string Platform = "quest";
#endif
#if ENABLE_PERSONAL_DOUYIN
        public const string Channel = "personal";
#else
        public const string Channel = "stable";
#endif
        public const string PackageId = "com.photonvr.player." + Platform;
        public const string ChannelKey = Platform + ":" + Channel;
        public const string ManifestUrl = "https://github.com/bilili-syy/Lumi/releases/latest/download/releases.json";
        public const string ExpectedSigningCertSha256 = "a118930b4bc293bfe22a8edfb899a0c188850fe166a15ffc3e3418a14cc30c00";
    }
}
