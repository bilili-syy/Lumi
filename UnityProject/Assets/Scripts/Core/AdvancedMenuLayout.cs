using System;

namespace PhotonVR.Core
{
    // Local metres. Keep the upper edge fixed below the header as rows disappear.
    public struct AdvancedMenuLayout
    {
        private const float Pitch = .080f;
        private const float EndPadding = .040f;
        private const float HeaderGap = .085f;
        private readonly int count;

        public AdvancedMenuLayout(int visibleCount)
        {
            if (visibleCount < 0) throw new ArgumentOutOfRangeException("visibleCount");
            count = visibleCount;
        }

        public float Height { get { return count * Pitch + 2f * EndPadding; } }
        public float Drop { get { return HeaderGap + Height * .5f; } }

        public float RowY(int visibleIndex)
        {
            if (visibleIndex < 0 || visibleIndex >= count) throw new ArgumentOutOfRangeException("visibleIndex");
            return ((count - 1) * .5f - visibleIndex) * Pitch;
        }
    }
}
