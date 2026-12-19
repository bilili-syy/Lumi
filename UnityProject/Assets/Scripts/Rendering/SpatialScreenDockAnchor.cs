using UnityEngine;

namespace PhotonVR.Rendering
{
    /// <summary>
    /// R17: marks a wall mount inside a virtual scene (e.g. 家庭影院). While that scene is active the
    /// video screen snaps to this transform, fits inside MaxWidth x MaxHeight metres, and cannot be
    /// dragged or resized. Forward (+Z) points away from the viewer, like the screen itself.
    /// </summary>
    public sealed class SpatialScreenDockAnchor : MonoBehaviour
    {
        public float MaxWidth = 2.6f;
        public float MaxHeight = 1.5f;
    }
}
