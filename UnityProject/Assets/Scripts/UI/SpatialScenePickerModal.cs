using System;
using PhotonVR.Core;
using UnityEngine;
using UnityEngine.UI;

namespace PhotonVR.UI
{
    /// <summary>
    /// Exclusive world-space Scene Picker modal (docs/quest3-environments.md).
    /// Displays MR Passthrough (icon) + 4 original virtual viewing environments with procedural thumbnails,
    /// names, subtitles, and luminous active highlight ring.
    /// Single tap switches smoothly without interrupting video playback; closes via × or outside click.
    /// </summary>
    public sealed class SpatialScenePickerModal : MonoBehaviour
    {
        private const float PickerDistanceMeters = 1.45f;
        public const float PickerWidthMeters = 1.25f;
        public static float PickerHeightMeters { get { return SpatialEnvironmentCatalog.ShowLegacyScenes ? 0.842f : 0.56f; } }
        private const int PickerTextRenderQueue = 3162;

        [SerializeField] private GameObject modalRoot;
        [SerializeField] private SpatialGlassButton btnClose;
        [SerializeField] private SpatialGlassButton[] sceneButtons; // Catalog order, independent of saved IDs
        [SerializeField] private MeshRenderer[] selectionRings;
        [SerializeField] private GameObject[] selectionBadges;

        private Camera _mainCamera;
        private Action<SpatialSceneId> _onSceneSelected;
        private Action _onClosed;
        private SpatialSceneId _currentActive = SpatialSceneId.PassthroughMR;
        private Material _textMat;

        public bool IsOpen { get { return modalRoot != null && modalRoot.activeSelf; } }
        public Transform ModalRootTransform { get { return modalRoot != null ? modalRoot.transform : null; } }

        public void Configure(
            GameObject root,
            SpatialGlassButton closeButton,
            SpatialGlassButton[] cards,
            MeshRenderer[] rings,
            GameObject[] badges = null)
        {
            modalRoot = root;
            btnClose = closeButton;
            sceneButtons = cards;
            selectionRings = rings;
            selectionBadges = badges;
            if (modalRoot != null) modalRoot.SetActive(false);
        }

        public void BindSceneContext(Camera mainCam)
        {
            _mainCamera = mainCam;
        }

        private void Awake()
        {
            EnsureTextMaterial();
            if (modalRoot != null && _textMat != null)
            {
                foreach (Text t in modalRoot.GetComponentsInChildren<Text>(true))
                {
                    SpatialFontUtility.ApplyChineseFont(t);
                    t.material = _textMat;
                }
            }

            if (btnClose != null)
            {
                btnClose.Clicked += Close;
            }
            if (sceneButtons != null)
            {
                for (int i = 0; i < sceneButtons.Length; i++)
                {
                    SpatialGlassButton btn = sceneButtons[i];
                    if (btn == null) continue;
                    SpatialSceneId id = SpatialEnvironmentCatalog.GetSpecByIndex(i).Id;
                    btn.Clicked += () => HandleCardClicked(id);
                }
            }
            if (modalRoot != null) modalRoot.SetActive(false);
        }

        public void Open(SpatialSceneId activeScene, Action<SpatialSceneId> onSceneSelected, Action onClosed)
        {
            _currentActive = activeScene;
            _onSceneSelected = onSceneSelected;
            _onClosed = onClosed;

            if (modalRoot == null) return;
            PositionInFrontOfEye(out bool bothEyesInMargin);
            modalRoot.SetActive(true);
            RefreshSelectionVisuals();
            Debug.Log("[PhotonEnv] ScenePicker Open active=" + activeScene + " bothEyesInMargin=" + bothEyesInMargin);
        }

        public void SetActiveSceneHighlight(SpatialSceneId activeScene)
        {
            _currentActive = activeScene;
            RefreshSelectionVisuals();
        }

        public void Close()
        {
            if (modalRoot != null) modalRoot.SetActive(false);
            Action cb = _onClosed;
            _onClosed = null;
            if (cb != null) cb();
        }

        public void RecenterPanel()
        {
            if (modalRoot == null || !modalRoot.activeSelf) return;
            PositionInFrontOfEye(out _);
        }

        private void HandleCardClicked(SpatialSceneId id)
        {
            _currentActive = id;
            RefreshSelectionVisuals();
            if (_onSceneSelected != null)
            {
                _onSceneSelected(id);
            }
        }

        private void RefreshSelectionVisuals()
        {
            int activeIdx = -1;
            for (int i = 0; i < SpatialEnvironmentCatalog.Count; ++i)
                if (SpatialEnvironmentCatalog.GetSpecByIndex(i).Id == _currentActive) activeIdx = i;
            if (sceneButtons != null)
            {
                for (int i = 0; i < sceneButtons.Length; i++)
                {
                    if (sceneButtons[i] != null) sceneButtons[i].IsActive = (i == activeIdx);
                }
            }
            if (selectionRings != null)
            {
                for (int i = 0; i < selectionRings.Length; i++)
                {
                    if (selectionRings[i] != null) selectionRings[i].enabled = (i == activeIdx);
                }
            }
            if (selectionBadges != null)
            {
                for (int i = 0; i < selectionBadges.Length; i++)
                {
                    if (selectionBadges[i] != null) selectionBadges[i].SetActive(i == activeIdx);
                }
            }
        }

        private void PositionInFrontOfEye(out bool bothEyesInMargin)
        {
            bothEyesInMargin = true;
            if (_mainCamera == null || modalRoot == null) return;

            Vector3 eyePos = _mainCamera.transform.position;
            Vector3 fwd = _mainCamera.transform.forward;
            if (fwd.sqrMagnitude < 0.0001f) fwd = Vector3.forward;
            fwd.Normalize();

            float fx, fy, fz, _;
            SpatialWindowLayoutMemory.ComputePostureAwareForward(fwd.x, fwd.y, fwd.z, out fx, out fy, out fz, out _);
            Vector3 targetDir = new Vector3(fx, fy, fz).normalized;
            Quaternion rot = Quaternion.LookRotation(targetDir, Vector3.up) * Quaternion.Euler(3f, 0f, 0f);
            Vector3 finalDir = (rot * Vector3.forward).normalized;

            modalRoot.transform.position = eyePos + finalDir * PickerDistanceMeters;
            modalRoot.transform.rotation = Quaternion.LookRotation(finalDir, Vector3.up);
            modalRoot.transform.localScale = Vector3.one;

            if (_mainCamera.stereoEnabled)
            {
                float hw = PickerWidthMeters * 0.5f;
                float hh = PickerHeightMeters * 0.5f;
                Vector3[] corners =
                {
                    new Vector3(-hw, -hh, 0f), new Vector3(hw, -hh, 0f),
                    new Vector3(-hw,  hh, 0f), new Vector3(hw,  hh, 0f)
                };
                Camera.StereoscopicEye[] eyes = { Camera.StereoscopicEye.Left, Camera.StereoscopicEye.Right };
                for (int e = 0; e < eyes.Length; e++)
                {
                    Matrix4x4 vp = _mainCamera.GetStereoProjectionMatrix(eyes[e]) * _mainCamera.GetStereoViewMatrix(eyes[e]);
                    for (int c = 0; c < corners.Length; c++)
                    {
                        Vector3 wp = modalRoot.transform.TransformPoint(corners[c]);
                        Vector4 clip = vp * new Vector4(wp.x, wp.y, wp.z, 1f);
                        if (clip.w <= 0.01f || Mathf.Abs(clip.x / clip.w) > 0.92f || Mathf.Abs(clip.y / clip.w) > 0.92f)
                        {
                            bothEyesInMargin = false;
                            return;
                        }
                    }
                }
            }
        }

        private void EnsureTextMaterial()
        {
            if (_textMat != null) return;
            Material baseMat = Canvas.GetDefaultCanvasMaterial();
            if (baseMat != null)
            {
                _textMat = new Material(baseMat);
                _textMat.renderQueue = PickerTextRenderQueue;
            }
        }

        private void OnDestroy()
        {
            if (btnClose != null) btnClose.Clicked -= Close;
            if (_textMat != null)
            {
                Destroy(_textMat);
                _textMat = null;
            }
        }
    }
}
