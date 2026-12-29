namespace PhotonVR.Core
{
    /// <summary>Zero-based XRHandJointIDUtility indices, in tracking space.</summary>
    public static class SpatialHandVisualRules
    {
        public const int JointCount = 26;
        public const int BoneCount = 20;
        public const int ThumbTip = 5;
        public const int IndexTip = 10;

        // Thumb starts at the wrist. Other digits start at their metacarpal.
        private static readonly byte[] Chain = {
            0,  2,  3,  4,  5,
            6,  7,  8,  9, 10,
           11, 12, 13, 14, 15,
           16, 17, 18, 19, 20,
           21, 22, 23, 24, 25
        };

        public static void GetBone(int bone, out int start, out int end)
        {
            int i = bone + bone / 4;
            start = Chain[i];
            end = Chain[i + 1];
        }

        public static bool CanShow(bool running, bool tracked, bool leftController, bool rightController)
        {
            return running && tracked && !leftController && !rightController;
        }

        public static float PinchGlow(float distanceMeters)
        {
            if (!(distanceMeters >= 0f) || distanceMeters >= 0.045f) return 0f;
            if (distanceMeters <= 0.032f) return 1f;
            float t = (0.045f - distanceMeters) / 0.013f;
            return t * t * (3f - 2f * t);
        }
    }
}
