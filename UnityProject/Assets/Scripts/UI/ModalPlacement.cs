using PhotonVR.Core;
using UnityEngine;

namespace PhotonVR.UI
{
    internal static class ModalPlacement
    {
        internal enum Facing { Login, ScenePicker }

        internal static void PlaceInFrontOfEye(Camera eye, GameObject root, Facing facing, float distance,
            float width, float height, float pitchDown, out float relAngleDeg, out bool bothEyesInMargin)
        {
            relAngleDeg = 0f;
            bothEyesInMargin = true;
            if (eye == null || root == null) return;

            Vector3 gaze = Gaze(eye);
            bool picker = facing == Facing.ScenePicker;
            Quaternion orientation;
            if (picker)
            {
                SpatialWindowLayoutMemory.ComputePostureAwareForward(gaze.x, gaze.y, gaze.z,
                    out float x, out float y, out float z, out _);
                orientation = Quaternion.LookRotation(new Vector3(x, y, z).normalized, Vector3.up);
            }
            else orientation = WithoutRoll(gaze, .85f, -30f, 35f);

            var card = root.transform;
            relAngleDeg = Place(card, eye.transform.position, gaze, orientation * Quaternion.Euler(pitchDown, 0, 0), distance);
            if (eye.stereoEnabled)
            {
                bothEyesInMargin = InMargin(eye, card, width, height, picker ? .92f : .90f, false, null, out _);
            }
            else if (!picker)
            {
                // Flat-screen login preview historically uses an angular cone. The picker skips this test.
                for (int i = 0; i < 4; i++)
                {
                    Vector3 delta = Corner(card, width, height, i) - eye.transform.position;
                    if (Vector3.Angle(eye.transform.forward, delta.normalized) > 38f) bothEyesInMargin = false;
                }
            }
        }

        // Called only after restoring a user placement and docking beside the video have both failed.
        internal static void PlaceInFov(Camera eye, Transform card, Transform close, float distance,
            float width, float height, float[] yawOffsets, out float chosenYawDeg, out float relAngleDeg,
            out bool bothEyesInMargin, out bool closeBtnVisible)
        {
            chosenYawDeg = relAngleDeg = 0f;
            bothEyesInMargin = closeBtnVisible = true;
            Vector3 gaze = Gaze(eye);
            Quaternion orientation = WithoutRoll(gaze, .82f, -38f, 38f);
            foreach (float yaw in yawOffsets)
            {
                chosenYawDeg = yaw;
                relAngleDeg = Place(card, eye.transform.position, gaze, orientation * Quaternion.Euler(0, yaw, 0), distance);
                bothEyesInMargin = InMargin(eye, card, width, height, .90f, true, close, out closeBtnVisible);
                if (bothEyesInMargin && closeBtnVisible) break;
            }
        }

        private static Vector3 Gaze(Camera eye)
        {
            Vector3 forward = eye.transform.forward;
            return forward.sqrMagnitude < .0001f ? Vector3.forward : forward.normalized;
        }

        private static Quaternion WithoutRoll(Vector3 gaze, float limit, float minPitch, float maxPitch)
        {
            Vector3 flat = Vector3.ProjectOnPlane(gaze, Vector3.up);
            if (flat.sqrMagnitude < .001f) flat = Vector3.forward;
            float pitch = Mathf.Asin(Mathf.Clamp(gaze.y, -limit, limit)) * Mathf.Rad2Deg;
            return Quaternion.LookRotation(flat.normalized, Vector3.up) * Quaternion.Euler(-Mathf.Clamp(pitch, minPitch, maxPitch), 0, 0);
        }

        private static float Place(Transform card, Vector3 origin, Vector3 gaze, Quaternion orientation, float distance)
        {
            Vector3 dir = (orientation * Vector3.forward).normalized;
            Vector3 position = origin + dir * distance;
            card.SetPositionAndRotation(position, Quaternion.LookRotation(dir, Vector3.up));
            card.localScale = Vector3.one;
            return Vector3.Angle(gaze, (position - origin).normalized);
        }

        private static Vector3 Corner(Transform root, float width, float height, int index)
        {
            return root.TransformPoint(new Vector3((index & 1) == 0 ? -.5f * width : .5f * width,
                (index & 2) == 0 ? -.5f * height : .5f * height, 0));
        }

        private static bool InMargin(Camera eye, Transform card, float width, float height, float maxNdc,
            bool checkDepth, Transform close, out bool closeVisible)
        {
            bool stereo = eye.stereoEnabled;
            bool visible = closeVisible = true;
            for (int i = 0; i < (stereo ? 2 : 1); i++)
            {
                var side = i == 0 ? Camera.StereoscopicEye.Left : Camera.StereoscopicEye.Right;
                var view = stereo ? eye.GetStereoViewMatrix(side) : eye.worldToCameraMatrix;
                var projection = stereo ? eye.GetStereoProjectionMatrix(side) : eye.projectionMatrix;
                var vp = projection * view;
                // Preserve per-eye short circuit: a failed card does not mark the close button invisible.
                if (!Fits(card, width, height, view, vp, maxNdc, checkDepth)) visible = false;
                else if (close != null && !Fits(close, .084f, .084f, view, vp, maxNdc, checkDepth))
                    visible = closeVisible = false;
            }
            return visible;
        }

        private static bool Fits(Transform rect, float width, float height, Matrix4x4 view, Matrix4x4 vp,
            float maxNdc, bool checkDepth)
        {
            for (int i = 0; i < 4; i++)
            {
                Vector3 p = Corner(rect, width, height, i);
                if (checkDepth && view.MultiplyPoint(p).z >= -.05f) return false;
                Vector4 clip = vp * new Vector4(p.x, p.y, p.z, 1f);
                if (clip.w <= (checkDepth ? .0001f : .01f) ||
                    Mathf.Abs(clip.x / clip.w) > maxNdc || Mathf.Abs(clip.y / clip.w) > maxNdc) return false;
            }
            return true;
        }
    }
}
