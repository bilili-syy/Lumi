using System;
using UnityEngine;
using UnityEngine.UI;

namespace PhotonVR.UI
{
    /// <summary>
    /// P2 + Round 3 Detail #3 Photon / visionOS slim video timeline scrubber:
    /// - Plane-projected dragging: BeginScrubDrag() captures scrub mode so live playback ticks don't fight the thumb,
    ///   UpdateScrubPreview(t) moves fill/thumb & previews MM:SS cleanly (even if hand drifts vertically off the bar),
    ///   CommitScrubDrag() fires ONE single SeekRequested(sec) on release, and CancelScrubDrag() restores live progress!
    /// - Updates time text ONLY when integer displayed seconds change (zero per-frame string GC).
    /// </summary>
    [RequireComponent(typeof(BoxCollider))]
    public sealed class SpatialSeekBar : MonoBehaviour
    {
        [SerializeField] private Transform fillTransform;
        [SerializeField] private Transform thumbTransform;
        [SerializeField] private Text currentTimeLabel;
        [SerializeField] private Text totalTimeLabel;

        private float _normalizedProgress = -1f;
        private bool _lastScrubbing;
        private bool _hovered;
        private MaterialPropertyBlock _tint;
        private MeshRenderer _track, _fill, _thumb;

        public void SetHovered(bool hovered)
        {
            if (_hovered == hovered) return;
            _hovered = hovered;
            RefreshEmphasis();
        }

        private void RefreshEmphasis()
        {
            if (currentTimeLabel == null) return;
            bool show = _hovered || _isScrubbing;
            currentTimeLabel.transform.parent.gameObject.SetActive(show);
            if (_tint == null)
            {
                _tint = new MaterialPropertyBlock();
                _track = GetComponent<MeshRenderer>();
                _fill = fillTransform.GetComponent<MeshRenderer>();
                _thumb = thumbTransform.GetComponent<MeshRenderer>();
            }
            void Tint(MeshRenderer renderer, float alpha)
            {
                _tint.SetColor("_TintColor", new Color(1,1,1,alpha));
                renderer.SetPropertyBlock(_tint);
            }
            Tint(_track, show ? .29f : 0f);
            Tint(_fill, show ? .86f : .149f);
            Tint(_thumb, show ? 1f : 0f);
        }

        private void OnDisable() => SetHovered(false);
        private Vector3 _trackScale;
        private double _durationSeconds;
        private double _lastLiveCurrentSeconds;
        private double _dragStartSeconds;
        private bool _isScrubbing;
        private float _scrubPreviewT;
        private bool _hasPendingSeek;
        private double _pendingSeekTargetSec;
        private float _pendingSeekSetRealtime;
        private int _lastCurrentSec = -1;
        private int _lastDurationSec = -1;

        public bool IsScrubbing { get { return _isScrubbing; } }
        public double DurationSeconds { get { return _durationSeconds; } }

        public event Action<double> SeekRequested;
        public event Action<double> ScrubPreviewChanged;
        public event Action<double> ScrubCanceled;

        public void Configure(Transform fillBar, Text currentLabel, Text totalLabel = null, Transform thumbKnob = null)
        {
            fillTransform = fillBar;
            thumbTransform = thumbKnob;
            currentTimeLabel = currentLabel;
            totalTimeLabel = totalLabel;
            _lastCurrentSec = -1;
            _lastDurationSec = -1;
            _isScrubbing = false;
            UpdateProgress(0.0, 0.0);
        }

        private void Awake()
        {
            SpatialFontUtility.ApplyChineseFont(currentTimeLabel);
            SpatialFontUtility.ApplyChineseFont(totalTimeLabel);
        }

        public void UpdateProgress(double currentSeconds, double durationSeconds)
        {
            double prevDuration = _durationSeconds;
            _durationSeconds = durationSeconds > 0.0 ? durationSeconds : 0.0;
            _lastLiveCurrentSeconds = currentSeconds;

            // Release optimistic seek lock cleanly when switching to a different video
            if (_hasPendingSeek && (durationSeconds <= 0.1 || Math.Abs(prevDuration - _durationSeconds) > 0.8))
            {
                _hasPendingSeek = false;
            }

            if (_isScrubbing)
            {
                // While user is dragging thumb, keep displaying smooth scrub preview instead of snapping back
                ApplyVisual(_scrubPreviewT, _scrubPreviewT * _durationSeconds, _durationSeconds);
                return;
            }

            if (_hasPendingSeek)
            {
                // Hold the seek target immediately on click/release until Android MediaPlayer catches up (zero snap-back!)
                bool arrived = Math.Abs(currentSeconds - _pendingSeekTargetSec) <= 1.5;
                bool expired = (Time.realtimeSinceStartup - _pendingSeekSetRealtime) >= 2.5f;
                if (arrived || expired)
                {
                    _hasPendingSeek = false;
                }
                else
                {
                    float targetNorm = _durationSeconds > 0.05
                        ? Mathf.Clamp01((float)(_pendingSeekTargetSec / _durationSeconds))
                        : 0f;
                    ApplyVisual(targetNorm, _pendingSeekTargetSec, _durationSeconds);
                    return;
                }
            }

            float norm = _durationSeconds > 0.05
                ? Mathf.Clamp01((float)(currentSeconds / _durationSeconds))
                : 0f;
            ApplyVisual(norm, currentSeconds, _durationSeconds);
        }

        public void BeginScrubDrag(Vector3 worldHitPoint)
        {
            if (_durationSeconds <= 0.1) return;
            _dragStartSeconds = _hasPendingSeek ? _pendingSeekTargetSec : _lastLiveCurrentSeconds;
            _isScrubbing = true;
            UpdateScrubFromWorldPoint(worldHitPoint);
        }

        public void UpdateScrubFromWorldPoint(Vector3 worldPointOnPlane)
        {
            if (!_isScrubbing || _durationSeconds <= 0.1) return;
            Vector3 local = transform.InverseTransformPoint(worldPointOnPlane);
            _scrubPreviewT = Mathf.Clamp01(local.x + 0.5f);
            double previewSec = _scrubPreviewT * _durationSeconds;
            ApplyVisual(_scrubPreviewT, previewSec, _durationSeconds);
            ScrubPreviewChanged?.Invoke(previewSec);
        }

        public void CommitScrubDrag()
        {
            if (!_isScrubbing) return;
            _isScrubbing = false;
            if (_durationSeconds > 0.1)
            {
                double targetSec = _scrubPreviewT * _durationSeconds;
                _lastLiveCurrentSeconds = targetSec;
                _hasPendingSeek = true;
                _pendingSeekTargetSec = targetSec;
                _pendingSeekSetRealtime = Time.realtimeSinceStartup;
                ApplyVisual(_scrubPreviewT, targetSec, _durationSeconds);
                if (SeekRequested != null)
                {
                    SeekRequested(targetSec);
                }
            }
        }

        public void CancelScrubDrag()
        {
            if (!_isScrubbing) return;
            _isScrubbing = false;
            _hasPendingSeek = false;
            _lastLiveCurrentSeconds = _dragStartSeconds;
            UpdateProgress(_dragStartSeconds, _durationSeconds);
            ScrubCanceled?.Invoke(_dragStartSeconds);
        }

        public void HandleRayHitPoint(Vector3 worldHitPoint)
        {
            if (_durationSeconds <= 0.1) return;
            Vector3 local = transform.InverseTransformPoint(worldHitPoint);
            float t = Mathf.Clamp01(local.x + 0.5f);
            double targetSec = t * _durationSeconds;
            _hasPendingSeek = true;
            _pendingSeekTargetSec = targetSec;
            _pendingSeekSetRealtime = Time.realtimeSinceStartup;
            ApplyVisual(t, targetSec, _durationSeconds);
            if (SeekRequested != null)
            {
                SeekRequested(targetSec);
            }
        }

        private void ApplyVisual(float norm, double displayCurSec, double displayDurSec)
        {
            float progress = Mathf.Clamp01(norm);
            bool moved = progress != _normalizedProgress;
            _normalizedProgress = progress;

            if (moved && fillTransform != null)
            {
                Vector3 s = fillTransform.localScale;
                s.x = Mathf.Max(0.004f, _normalizedProgress);
                fillTransform.localScale = s;
                Vector3 p = fillTransform.localPosition;
                p.x = -0.5f + s.x * 0.5f;
                fillTransform.localPosition = p;
            }

            if (thumbTransform != null)
            {
                if (moved)
                {
                    Vector3 tp = thumbTransform.localPosition;
                    tp.x = -0.5f + _normalizedProgress;
                    thumbTransform.localPosition = tp;
                }
                // The thumb is a child of a very wide, thin track. Undo its nonuniform
                // scale while retaining the dock's overall distance compensation.
                Vector3 track = transform.localScale;
                if (_trackScale != track || _lastScrubbing != _isScrubbing)
                {
                    _trackScale = track;
                    _lastScrubbing = _isScrubbing;
                    if (Application.isPlaying) RefreshEmphasis();
                    float diameter = currentTimeLabel == null ? (_isScrubbing ? .030f : .026f) : (_isScrubbing ? .032f : .014f);
                    thumbTransform.localScale = new Vector3(diameter / Mathf.Max(.0001f, Mathf.Abs(track.x)),
                        diameter / Mathf.Max(.0001f, Mathf.Abs(track.y)), 1f);
                }
            }

            int curSec = ClampSeconds(displayCurSec);
            int durSec = ClampSeconds(displayDurSec);

            if (totalTimeLabel != null)
            {
                if (curSec != _lastCurrentSec && currentTimeLabel != null)
                {
                    _lastCurrentSec = curSec;
                    currentTimeLabel.text = FormatSeconds(curSec);
                }
                if (durSec != _lastDurationSec)
                {
                    _lastDurationSec = durSec;
                    totalTimeLabel.text = FormatSeconds(durSec);
                }
            }
            else if (currentTimeLabel != null && (curSec != _lastCurrentSec || durSec != _lastDurationSec))
            {
                _lastCurrentSec = curSec;
                _lastDurationSec = durSec;
                currentTimeLabel.text = FormatSeconds(curSec) + " / " + FormatSeconds(durSec);
            }
        }

        private static int ClampSeconds(double sec)
        {
            if (sec < 0.0 || double.IsNaN(sec) || double.IsInfinity(sec)) return 0;
            return (int)sec;
        }

        private static string FormatSeconds(int total)
        {
            int m = total / 60;
            int s = total % 60;
            return string.Format("{0:00}:{1:00}", m, s);
        }
    }
}
