using System;
using PhotonVR.Core;
using UnityEngine;
using UnityEngine.UI;

namespace PhotonVR.UI
{
    /// <summary>
    /// Round 4 Q3 Sliding Top Channel Selection Indicator Pill.
    /// - Lives inside TopGlassChannelBar with NO collider, smoothly gliding behind stationary tab text & hitboxes.
    /// - Animates in 160ms cubic ease-out from its current interpolated position on rapid tab clicks (never jumps or doubles active tint).
    /// - Supports Reduced Motion (80ms fade-snap) and subtle >250ms loading pulse while candidate channel fetches.
    /// </summary>
    public sealed class SpatialTabIndicator : MonoBehaviour
    {
        private static readonly int PropTintColor = Shader.PropertyToID("_TintColor");
        private static readonly int PropRimColor = Shader.PropertyToID("_RimColor");
        private static readonly int PropAspectRatio = Shader.PropertyToID("_AspectRatio");
        private static readonly int PropCornerRadius = Shader.PropertyToID("_CornerRadius");
        private static readonly int PropBorderWidth = Shader.PropertyToID("_BorderWidth");

        // High-contrast smoked-slate glass active pill + crisp bright rim + pure white bold text (>= 5:1 even on bright sky!)
        private static readonly Color TextBright = new Color(1.00f, 1.00f, 1.00f, 1.00f);
        private static readonly Color TextDim = new Color(0.79f, 0.84f, 0.91f, 0.94f);
        private static readonly Color PillBaseTint = new Color(0.39f, 0.52f, 0.60f, 0.54f);
        private static readonly Color PillLoadingTint = new Color(0.19f, 0.66f, 0.68f, 0.66f);
        private static readonly Color PillRimColor = new Color(0.78f, 0.96f, 1.00f, 0.24f);

        private const float SlideDurationSec = 0.16f;
        private const float LoadingIndicatorDelaySec = 0.25f;

        [SerializeField] private Transform pillTransform;
        [SerializeField] private MeshRenderer pillRenderer;
        [SerializeField] private SpatialGlassButton[] tabButtons;
        [SerializeField] private float[] tabWidths;
        [SerializeField] private float pillHeight = 0.074f;

        [SerializeField] private Text channelPosition;
        private string _positionText = "";
        private int _index = -1, _count = -1;
        private bool _more;
        private Material _pillMat;
        private int _committedIndex = 0;
        private int _visualTargetIndex = 0;
        private bool _isCandidateLoading;
        private float _loadingElapsed;
        private bool _tintDirty;

        private float _currentX;
        private float _currentWidth = 0.185f;
        private float _startX;
        private float _startWidth = 0.185f;
        private float _targetX;
        private float _targetWidth = 0.185f;
        private float _slideProgress = 1f;
        private bool _initialized;

        public bool ReducedMotion { get; set; }
        public PlaybackTelemetry Telemetry { get; set; }
        public int CommittedIndex { get { return _committedIndex; } }
        public int VisualTargetIndex { get { return _visualTargetIndex; } }

        public void Configure(Transform pill, MeshRenderer rendererComp, SpatialGlassButton[] buttons, float[] widths, float height)
        {
            pillTransform = pill;
            pillRenderer = rendererComp;
            tabButtons = buttons;
            tabWidths = widths;
            pillHeight = height;
            InitializeState();
        }

        public void ConfigurePosition(Text label) => channelPosition = label;

        public void SetQueuePosition(int index, int count, bool more)
        {
            if (_index == index && _count == count && _more == more) return;
            _index = index;
            _count = count;
            _more = more;
            _positionText = index < 0 || count <= 0 ? "" : more ? $"第 {index + 1} 条" : $"{index + 1} / {count}";
            UpdatePositionLabel();
        }

        private void UpdatePositionLabel()
        {
            if (channelPosition == null) return;
            bool loading = _isCandidateLoading && _loadingElapsed >= LoadingIndicatorDelaySec;
            channelPosition.text = loading ? "加载中…" : _positionText;
            channelPosition.color = loading ? new Color(.68f,1f,.93f) : TextDim;
        }

        private void Awake()
        {
            InitializeState();
            SpatialFontUtility.ApplyChineseFont(channelPosition);
        }

        private void OnEnable()
        {
            // A channel may have committed while the panel was hidden.
            RefreshLayoutImmediate();
            _tintDirty = true;
            UpdatePositionLabel();
        }

        private void InitializeState()
        {
            if (_initialized) return;
            if (pillRenderer != null && pillRenderer.sharedMaterial != null)
            {
                _pillMat = new Material(pillRenderer.sharedMaterial);
                _pillMat.SetFloat(PropCornerRadius, 0.46f);
                _pillMat.SetFloat(PropBorderWidth, 0.009f);
                _pillMat.SetColor(PropRimColor, PillRimColor);
                _pillMat.SetColor(PropTintColor, PillBaseTint);
                pillRenderer.sharedMaterial = _pillMat;
            }
            if (tabButtons != null && tabButtons.Length > 0)
            {
                for (int i = 0; i < tabButtons.Length; i++)
                {
                    if (tabButtons[i] != null)
                    {
                        tabButtons[i].ConfigureTabBehavior(stationaryText: true, useExternalActivePill: true);
                    }
                }
                _currentX = GetTabX(0);
                _currentWidth = GetTabWidth(0);
                _startX = _targetX = _currentX;
                _startWidth = _targetWidth = _currentWidth;
                ApplyPillGeometry(_currentX, _currentWidth);
                ApplyTabLabelColors();
                _initialized = true;
            }
        }

        /// <summary>
        /// Immediately moves the indicator toward the clicked candidate tab on the very frame of click
        /// without waiting for network or download!
        /// </summary>
        public void SetCandidateTarget(int index, bool isLoading)
        {
            InitializeState();
            if (tabButtons == null || index < 0 || index >= tabButtons.Length) return;
            if (pillRenderer != null) pillRenderer.enabled=true;
            if (_visualTargetIndex == index && _isCandidateLoading == isLoading) return;
            _tintDirty = true;
            _visualTargetIndex = index;
            _isCandidateLoading = isLoading;
            _loadingElapsed = 0f;
            UpdatePositionLabel();
            StartSlideTo(index);
            ApplyTabLabelColors();
        }

        /// <summary>
        /// Confirms the active committed channel (clears any loading pulse and settles indicator).
        /// </summary>
        public void SetCommittedChannel(int index, bool immediate = false)
        {
            InitializeState();
            // A search or author playlist belongs to none of the three channel tabs.
            if (tabButtons == null || index < -1 || index >= tabButtons.Length) return;
            if (pillRenderer != null) pillRenderer.enabled=index>=0;
            if (!immediate && _committedIndex == index && _visualTargetIndex == index && !_isCandidateLoading) return;
            _tintDirty = true;
            _committedIndex = index;
            _visualTargetIndex = index;
            _isCandidateLoading = false;
            _loadingElapsed = 0f;
            UpdatePositionLabel();
            if (index < 0) { ApplyTabLabelColors(); return; }
            if (immediate)
            {
                _currentX = _startX = _targetX = GetTabX(index);
                _currentWidth = _startWidth = _targetWidth = GetTabWidth(index);
                _slideProgress = 1f;
                ApplyPillGeometry(_currentX, _currentWidth);
            }
            else
            {
                StartSlideTo(index);
            }
            ApplyTabLabelColors();
        }

        /// <summary>
        /// Immediately re-syncs pill position and width after dynamic 3-tab / 4-tab Top Bar layout resize.
        /// </summary>
        public void RefreshLayoutImmediate()
        {
            InitializeState();
            if (tabButtons == null || tabButtons.Length == 0) return;
            int idx = Mathf.Clamp(_visualTargetIndex, 0, tabButtons.Length - 1);
            _currentX = _startX = _targetX = GetTabX(idx);
            _currentWidth = _startWidth = _targetWidth = GetTabWidth(idx);
            _slideProgress = 1f;
            ApplyPillGeometry(_currentX, _currentWidth);
            ApplyTabLabelColors();
        }

        public void RevertToCommitted()
        {
            SetCommittedChannel(_committedIndex, immediate: false);
        }

        private void StartSlideTo(int index)
        {
            float nextX = GetTabX(index);
            float nextW = GetTabWidth(index);
            if (Mathf.Abs(nextX - _targetX) < 0.0005f && Mathf.Abs(nextW - _targetWidth) < 0.0005f)
            {
                return;
            }
            // Seamlessly continue from current interpolated position on rapid clicks!
            _startX = _currentX;
            _startWidth = _currentWidth;
            _targetX = nextX;
            _targetWidth = nextW;
            _slideProgress = 0f;
        }

        private void LateUpdate()
        {
            if (!_initialized || (!_tintDirty && !_isCandidateLoading && _slideProgress >= 1f)) return;
            _tintDirty = false;
            float dt = Mathf.Min(Time.unscaledDeltaTime, 1f / 40f);

            if (_slideProgress < 1f)
            {
                float dur = ReducedMotion ? 0.08f : SlideDurationSec;
                _slideProgress = Mathf.Min(1f, _slideProgress + dt / Mathf.Max(0.02f, dur));
                float remaining = 1f - _slideProgress;
                float eased = 1f - remaining * remaining * remaining;

                if (ReducedMotion)
                {
                    _currentX = _targetX;
                    _currentWidth = _targetWidth;
                }
                else
                {
                    _currentX = Mathf.Lerp(_startX, _targetX, eased);
                    // Stretch just the selection surface during travel. Text and hit areas remain fixed.
                    float stretch = Mathf.Min(.05f, Mathf.Abs(_targetX - _startX) * .2f);
                    _currentWidth = Mathf.Lerp(_startWidth, _targetWidth, eased) + stretch * 4f * eased * (1f - eased);
                }
                ApplyPillGeometry(_currentX, _currentWidth);

                if (_slideProgress >= 1f && Telemetry != null)
                {
                    Telemetry.Record(TelemetryStage.TabIndicatorSettled, _visualTargetIndex);
                }
            }

            if (_pillMat != null)
            {
                if (_isCandidateLoading)
                {
                    bool wasPending = _loadingElapsed < LoadingIndicatorDelaySec;
                    _loadingElapsed += Time.unscaledDeltaTime;
                    if (wasPending && _loadingElapsed >= LoadingIndicatorDelaySec) UpdatePositionLabel();
                    if (_loadingElapsed >= LoadingIndicatorDelaySec)
                    {
                        float pulse = ReducedMotion ? .55f : .5f - .5f * Mathf.Cos((_loadingElapsed - LoadingIndicatorDelaySec) * 5f);
                        _pillMat.SetColor(PropTintColor, Color.Lerp(PillBaseTint, PillLoadingTint, pulse));
                    }
                    else
                    {
                        _pillMat.SetColor(PropTintColor, PillBaseTint);
                    }
                }
                else
                {
                    Color c = PillBaseTint;
                    if (ReducedMotion && _slideProgress < 1f) c.a *= _slideProgress;
                    _pillMat.SetColor(PropTintColor, c);
                }
            }
        }

        private void ApplyPillGeometry(float x, float width)
        {
            if (pillTransform == null) return;
            Vector3 lp = pillTransform.localPosition;
            pillTransform.localPosition = new Vector3(x, lp.y, lp.z);
            pillTransform.localScale = new Vector3(width, pillHeight, 1f);
            if (_pillMat != null)
            {
                _pillMat.SetFloat(PropAspectRatio, width / Mathf.Max(0.01f, pillHeight));
            }
        }

        private void ApplyTabLabelColors()
        {
            if (tabButtons == null) return;
            for (int i = 0; i < tabButtons.Length; i++)
            {
                if (tabButtons[i] == null) continue;
                bool highlighted = (i == _visualTargetIndex) || (_isCandidateLoading && i == _committedIndex);
                Color col = (i == _visualTargetIndex)
                    ? TextBright
                    : (highlighted ? new Color(0.88f, 0.91f, 0.96f, 0.95f) : TextDim);
                tabButtons[i].SetLabelColor(col);
            }
        }

        private float GetTabX(int index)
        {
            if (tabButtons != null && index >= 0 && index < tabButtons.Length && tabButtons[index] != null)
            {
                return tabButtons[index].transform.localPosition.x;
            }
            return 0f;
        }

        private float GetTabWidth(int index)
        {
            if (tabWidths != null && index >= 0 && index < tabWidths.Length && tabWidths[index] > 0.01f)
            {
                return tabWidths[index];
            }
            return 0.185f;
        }

        private void OnDestroy()
        {
            if (_pillMat != null) { Destroy(_pillMat); _pillMat = null; }
        }
    }
}
