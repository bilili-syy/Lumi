using System.Collections.Generic;
using PhotonVR.UI;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.XR;
using UnityEngine.XR.Hands;
using Rules = PhotonVR.Core.SpatialHandVisualRules;

namespace PhotonVR.XR
{
    [DisallowMultipleComponent]
    public sealed class SpatialHandVisualController : MonoBehaviour
    {
        [SerializeField] private Camera mainCamera;
        [SerializeField] private SpatialRayInteractor rayInteractor;
        [SerializeField] private Shader handShader;

        private readonly List<XRHandSubsystem> _subsystems = new List<XRHandSubsystem>(2);
        private readonly List<InputDevice> _devices = new List<InputDevice>(4);
        [SerializeField] private GameObject leftHandModel;
        [SerializeField] private GameObject rightHandModel;
        private readonly Pose[] _joints = new Pose[Rules.JointCount];
        private XRHandSubsystem _hands;
        private float _nextProbe;
        private bool _paused, _focusLost;
        private Material _material;
        private HandMesh _left, _right;

        public void Configure(Camera camera, SpatialRayInteractor interactor, Shader shader = null)
        {
            mainCamera = camera;
            rayInteractor = interactor;
            if (shader != null) handShader = shader;
            if (handShader == null) handShader = Shader.Find("PhotonVR/SpatialHandVisual");
        }

        public void SetHandModels(GameObject left, GameObject right)
        {
            leftHandModel = left;
            rightHandModel = right;
        }

        private void OnEnable()
        {
            _nextProbe = 0;
            Application.onBeforeRender += RenderHands;
        }

        private void OnDisable()
        {
            Application.onBeforeRender -= RenderHands;
            _hands = null;
            HideBoth();
        }

        private void OnApplicationFocus(bool focused)
        {
            _focusLost = !focused;
            if (_focusLost) HideBoth();
        }

        private void OnApplicationPause(bool paused)
        {
            _paused = paused;
            if (paused) HideBoth();
        }

        private void HideBoth()
        {
            _left?.Hide();
            _right?.Hide();
        }

        private void LateUpdate()
        {
            if (_hands != null && _hands.running) return;
            HideBoth();
            if (Time.unscaledTime < _nextProbe) return;
            _nextProbe = Time.unscaledTime + 0.5f;
            _hands = null;
            _subsystems.Clear();
            SubsystemManager.GetSubsystems(_subsystems);
            foreach (var candidate in _subsystems)
            {
                if (!candidate.running) continue;
                _hands = candidate;
                break;
            }
        }

        // Read the most recent XR Hands sample after the provider's before-render update.
        [BeforeRenderOrder(100)]
        private void RenderHands()
        {
            if (_paused || _focusLost || !Application.isFocused ||
                _hands == null || !_hands.running || mainCamera == null || !mainCamera.isActiveAndEnabled ||
                handShader == null || !handShader.isSupported)
            {
                HideBoth();
                return;
            }

            bool leftController, rightController;
            if (rayInteractor != null && rayInteractor.isActiveAndEnabled)
            {
                leftController = rayInteractor.LeftControllerTracked;
                rightController = rayInteractor.RightControllerTracked;
            }
            else
            {
                leftController = SpatialRayInteractor.TryGetHandDevice(XRNode.LeftHand, _devices, out _, out _);
                rightController = SpatialRayInteractor.TryGetHandDevice(XRNode.RightHand, _devices, out _, out _);
            }

            RenderHand(_hands.leftHand, ref _left, leftController, rightController);
            RenderHand(_hands.rightHand, ref _right, leftController, rightController);
        }

        private void RenderHand(XRHand hand, ref HandMesh mesh, bool leftController, bool rightController)
        {
            if (!Rules.CanShow(_hands.running, hand.isTracked, leftController, rightController))
            {
                mesh?.Hide();
                return;
            }
            for (int i = 0; i < _joints.Length; ++i)
            {
                if (!hand.GetJoint(XRHandJointIDUtility.FromIndex(i)).TryGetPose(out Pose pose) ||
                    !float.IsFinite(pose.position.sqrMagnitude) ||
                    !(Mathf.Abs(Quaternion.Dot(pose.rotation, pose.rotation) - 1f) < 0.01f))
                {
                    mesh?.Hide();
                    return;
                }
                _joints[i] = pose;
            }

            // XRHandJoint poses are relative to the tracking origin, just like WorldRay in SpatialRayInteractor.
            // Do not parent to the head or apply an extra camera transform after recentering.
            Transform origin = mainCamera.transform.parent;
            var model = hand.handedness == Handedness.Left ? leftHandModel : rightHandModel;
            if (model == null || origin == null)
            {
                mesh?.Hide();
                return;
            }
            if (_material == null) _material = new Material(handShader) { name = "Spatial Hand Glass" };
            mesh ??= new HandMesh(model, _material, origin);
            mesh.Update(_joints, origin);
        }

        private void OnDestroy()
        {
            _left?.Dispose();
            _right?.Dispose();
            Release(_material);
        }

        private static void Release(Object obj)
        {
            if (obj == null) return;
            if (Application.isPlaying) Destroy(obj);
            else DestroyImmediate(obj);
        }

        // XR Hands HandVisualizer FBXs use L_/R_ followed by the XR joint name.
        // Resolve once, then apply tracking-space poses parent first, including the wrist.
        private sealed class HandMesh
        {
            private static readonly int PinchGlow = Shader.PropertyToID("_PinchGlow");
            private static readonly int Thumb = Shader.PropertyToID("_ThumbTipWS");
            private static readonly int Index = Shader.PropertyToID("_IndexTipWS");
            private static readonly int Wrist = Shader.PropertyToID("_WristWS");
            private static readonly int Forward = Shader.PropertyToID("_PalmDirectionWS");
            private readonly MaterialPropertyBlock _block = new MaterialPropertyBlock();
            private readonly Transform[] _bones = new Transform[Rules.JointCount];
            private readonly GameObject _model;
            private readonly SkinnedMeshRenderer _renderer;

            public HandMesh(GameObject prefab, Material material, Transform origin)
            {
                _model = Instantiate(prefab, origin, false);
                _renderer = _model.GetComponentInChildren<SkinnedMeshRenderer>(true);
                _renderer.enabled = false;
                _renderer.sharedMaterial = material;
                _renderer.shadowCastingMode = ShadowCastingMode.Off;
                _renderer.receiveShadows = false;
                _renderer.updateWhenOffscreen = true;
                var transforms = _model.GetComponentsInChildren<Transform>(true);
                for (int i = 0; i < _bones.Length; ++i)
                {
                    string suffix = "_" + (i == 0 ? "Wrist" : XRHandJointIDUtility.FromIndex(i).ToString());
                    foreach (var bone in transforms)
                    {
                        if (!bone.name.EndsWith(suffix, System.StringComparison.Ordinal)) continue;
                        _bones[i] = bone;
                        break;
                    }
                    if (_bones[i] != null) continue;
                    Debug.LogError("[SpatialHand] Missing joint " + suffix + " in " + prefab.name);
                    return;
                }
                _bound = true;
            }

            private readonly bool _bound;

            public void Update(Pose[] poses, Transform origin)
            {
                if (!_bound) return;
                var wrist = origin.TransformPoint(poses[0].position);
                var forward = origin.TransformPoint(poses[XRHandJointID.MiddleProximal.ToIndex()].position) - wrist;
                if (forward.sqrMagnitude < 0.0001f)
                {
                    Hide();
                    return;
                }
                Quaternion rotation = origin.rotation;
                for (int i = 0; i < _bones.Length; ++i)
                    _bones[i].SetPositionAndRotation(origin.TransformPoint(poses[i].position), rotation * poses[i].rotation);

                var thumb = _bones[Rules.ThumbTip].position;
                var index = _bones[Rules.IndexTip].position;
                _block.SetVector(Wrist, wrist);
                _block.SetVector(Forward, forward.normalized);
                _block.SetVector(Thumb, thumb);
                _block.SetVector(Index, index);
                _block.SetFloat(PinchGlow, Rules.PinchGlow(Vector3.Distance(thumb, index)));
                _renderer.SetPropertyBlock(_block);
                // Publish a newly tracked hand only after all 26 bones and glow points are current.
                if (!_renderer.enabled) _renderer.enabled = true;
            }

            public void Hide()
            {
                if (_renderer != null && _renderer.enabled) _renderer.enabled = false;
            }
            public void Dispose() => Release(_model);
        }
    }
}
