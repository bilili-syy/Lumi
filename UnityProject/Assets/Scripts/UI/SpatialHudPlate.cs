using UnityEngine;

namespace PhotonVR.UI
{
    /// <summary>
    /// Marker component attached to non-interactive HUD glass plates (TopGlassPlate, RightGlassPlate,
    /// DockGlassPlate, MoreGlassPlate) so clicks landing in gaps between capsule buttons are recognized
    /// as HUD chrome rather than blank space (preventing accidental click-blank-to-hide).
    /// </summary>
    public sealed class SpatialHudPlate : MonoBehaviour
    {
        [SerializeField] private bool isMorePopover;
        public bool IsMorePopover { get { return isMorePopover; } set { isMorePopover = value; } }
    }
}
