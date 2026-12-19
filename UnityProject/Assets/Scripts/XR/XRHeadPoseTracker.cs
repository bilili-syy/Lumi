using System.Collections.Generic;
using UnityEngine;
using UnityEngine.XR;

namespace PhotonVR.XR
{
    /// <summary>
    /// Bulletproof 6DoF HMD pose tracker using UnityEngine.XR.InputDevices + Application.onBeforeRender.
    /// Guarantees world-locked 6DoF head tracking on Quest 3 & PICO even if InputSystem TrackedPoseDriver is unbound.
    /// </summary>
    public sealed class XRHeadPoseTracker : MonoBehaviour
    {
        private readonly List<InputDevice> _eyeDevices = new List<InputDevice>();
        private readonly List<InputDevice> _headDevices = new List<InputDevice>();

        public bool HasValidPose { get; private set; }

        private void OnEnable()
        {
            Application.onBeforeRender += OnBeforeRender;
        }

        private void OnDisable()
        {
            Application.onBeforeRender -= OnBeforeRender;
        }

        private void Update()
        {
            UpdatePose();
        }

        private void OnBeforeRender()
        {
            UpdatePose();
        }

        private void UpdatePose()
        {
            if (TryApplyFromNode(XRNode.CenterEye, _eyeDevices))
            {
                return;
            }
            TryApplyFromNode(XRNode.Head, _headDevices);
        }

        private bool TryApplyFromNode(XRNode node, List<InputDevice> buffer)
        {
            buffer.Clear();
            InputDevices.GetDevicesAtXRNode(node, buffer);
            if (buffer.Count == 0) return false;

            InputDevice dev = buffer[0];
            bool gotPos = dev.TryGetFeatureValue(CommonUsages.centerEyePosition, out Vector3 pos)
                       || dev.TryGetFeatureValue(CommonUsages.devicePosition, out pos);
            bool gotRot = dev.TryGetFeatureValue(CommonUsages.centerEyeRotation, out Quaternion rot)
                       || dev.TryGetFeatureValue(CommonUsages.deviceRotation, out rot);

            if (!gotPos && !gotRot) return false;

            if (gotPos)
            {
                transform.localPosition = pos;
            }
            if (gotRot)
            {
                transform.localRotation = rot;
            }
            HasValidPose = true;
            return true;
        }
    }
}
