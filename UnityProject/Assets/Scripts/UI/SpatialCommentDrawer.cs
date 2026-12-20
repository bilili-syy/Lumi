using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Threading;
using PhotonVR.Core;
using UnityEngine;
using UnityEngine.UI;

namespace PhotonVR.UI
{
    /// <summary>
    /// R3 + R15 Independent World-Space Comment Panel Controller.
    /// - Fixed Header + Clipped Scrollable Viewport (RectMask2D) + Fixed Action/Footer Bar:
    ///   zero comment pixels can ever overflow onto the footer or outside the card.
    /// - Dynamically measures each comment row's real wrapped height (author, wrapped/multiline body,
    ///   SDF vs Legacy font, and 1.0x/1.15x/1.25x GlobalScaleMultiplier) so scrolling to the end always
    ///   reveals the complete final comment cleanly inside the viewport.
    /// - Supports plain-text rendering (richText disabled), surrogate-safe emoji truncation,
    ///   long-comment expand/collapse, pagination ("加载更多"), and error/retry vs true empty state.
    /// </summary>
    public sealed class SpatialCommentDrawer : MonoBehaviour
    {
        private const float CardDistanceMeters = 1.50f;
        private const float CardWidthMeters = 0.52f;
        private const float CardHeightMeters = 0.74f;
        private const int CommentTextRenderQueue = 3162;
        private const float CanvasOversample = 2.0f; // 0.0005 m per canvas unit
        private const float RowHorizontalInset = 34f; // R19: text sits inside a rounded row card
        private const float RowTopPad = 22f;
        private const float RowAuthorBodyGap = 8f;
        private const float RowBottomPad = 34f; // includes the 12px gap between cards
        private const float RowCardGap = 12f;
        private const float RowCardInset = 8f;
        private const float ExpandButtonHeight = 46f;
        private const float ScrollStepCanvasPx = 180f; // ~90 mm per notch
        private const int CollapseGraphemeLimit = 56;
        private const int CollapseLineLimit = 3;
        private const int MaxLiveChatRows = 200;
        private const float LiveAutoScrollThresholdPx = 120f;
        private static readonly float[] CandidateYawOffsetsDeg = { 12f, 8f, 4f, 0f };

        private sealed class RowVisual
        {
            public GameObject Root;
            public RectTransform Rect;
            public Text AuthorText;
            public SpatialCrispText AuthorCrisp;
            public RectTransform AuthorRect;
            public Text BodyText;
            public SpatialCrispText BodyCrisp;
            public RectTransform BodyRect;
            public GameObject ExpandObj;
            public RectTransform ExpandRect;
            public BoxCollider ExpandCollider;
            public SpatialGlassButton ExpandButton;
            public Text ExpandLabel;
            public Transform CardTf;
            public Material CardMat;
            public int BoundCommentIndex = -1;
        }

        [SerializeField] private GameObject drawerRoot;
        [SerializeField] private Text headerLabel;
        [SerializeField] private Text bodyLabel;
        [SerializeField] private Text footerLabel;
        [SerializeField] private SpatialGlassButton btnClose;
        [SerializeField] private SpatialGlassButton btnAction;

        private Camera _mainCamera;
        private readonly List<CommentEntry> _comments = new List<CommentEntry>();
        private readonly HashSet<int> _expandedIndices = new HashSet<int>();
        private readonly List<float> _rowTops = new List<float>();
        private readonly List<float> _rowHeights = new List<float>();
        private readonly List<RowVisual> _rowPool = new List<RowVisual>();

        private RectTransform _viewportRect;
        private RectTransform _contentRect;
        private float _scrollPx;
        private float _totalContentPx;
        private float _maxScrollPx;

        private ICommentCapability _activeSource;
        private string _activeMediaId = "";
        private long _totalCommentCount = -1;
        private string _nextCursor = "";
        private bool _hasMore;
        private bool _isLoading;
        private bool _isLoadingMore;
        private string _errorMessage;

        private long _openSeq;
        private CancellationTokenSource _loadCts;
        private Material _commentTextMat;
        private Material _expandBtnMat;
        private Action _onClosed;

        private bool _lastUseSdf;
        private float _lastScaleMult = -1f;
        private bool _layoutDirty;

        private bool _isLiveChatMode;
        private string _liveRoomTitle = "";
        private long _liveViewerCount;
        private bool _liveScrollToBottomPending;

        public bool IsOpen => drawerRoot != null && drawerRoot.activeSelf;
        public bool IsLiveChatMode => _isLiveChatMode;
        public Transform DrawerRootTransform => drawerRoot != null ? drawerRoot.transform : null;
        public int LoadedCount => _comments.Count;
        public long TotalCount => _totalCommentCount;
        public bool HasMoreComments => _hasMore;
        public float ScrollOffsetPx => _scrollPx;
        public float MaxScrollPx => _maxScrollPx;
        public float TotalContentPx => _totalContentPx;

        public void Configure(
            GameObject root,
            Text header,
            Text body,
            Text footer,
            SpatialGlassButton closeButton,
            SpatialGlassButton actionButton = null)
        {
            drawerRoot = root;
            headerLabel = header;
            bodyLabel = body;
            footerLabel = footer;
            btnClose = closeButton;
            btnAction = actionButton;
            if (drawerRoot != null) drawerRoot.SetActive(false);
        }

        public void BindSceneContext(Camera mainCam)
        {
            _mainCamera = mainCam;
        }

        private void Awake()
        {
            ApplyCommentTextStyle(headerLabel, new Color(0.953f, 0.965f, 0.980f, 1f));
            ApplyCommentTextStyle(bodyLabel, new Color(0.90f, 0.94f, 0.98f, 0.94f));
            ApplyCommentTextStyle(footerLabel, new Color(0.72f, 0.78f, 0.85f, 0.92f));
            if (bodyLabel != null) bodyLabel.supportRichText = false;
            if (headerLabel != null) headerLabel.supportRichText = false;
            if (footerLabel != null) footerLabel.supportRichText = false;

            if (btnClose != null)
            {
                Text t = btnClose.GetComponentInChildren<Text>(true);
                ApplyCommentTextStyle(t, new Color(0.953f, 0.965f, 0.980f, 1f));
                btnClose.Clicked += HandleCloseClicked;
            }
            if (btnAction != null)
            {
                Text t = btnAction.GetComponentInChildren<Text>(true);
                ApplyCommentTextStyle(t, new Color(0.953f, 0.965f, 0.980f, 1f));
                btnAction.Clicked += HandleActionClicked;
                btnAction.gameObject.SetActive(false);
            }
            EnsureViewportHierarchy();
            if (drawerRoot != null) drawerRoot.SetActive(false);
        }

        // R19: the card can be dragged by its grab pill; the spot is remembered relative to the video.
        private SpatialWindowGrabBar _grab;
        private bool _wasDragging;
        private bool _userPlaced;
        private Vector3 _userLocalPos;
        private Quaternion _userLocalRot = Quaternion.identity;
        private float _userScale = 1f;

        private void TrackUserDrag()
        {
            if (_grab == null && drawerRoot != null) _grab = drawerRoot.GetComponentInChildren<SpatialWindowGrabBar>(true);
            if (_grab == null) return;
            bool dragging = _grab.IsDragging;
            if (_wasDragging && !dragging)
            {
                var screen = FindFirstObjectByType<PhotonVR.Rendering.SpatialScreenController>();
                if (screen != null)
                {
                    Transform st = screen.transform;
                    _userLocalPos = st.InverseTransformPoint(drawerRoot.transform.position);
                    _userLocalRot = Quaternion.Inverse(st.rotation) * drawerRoot.transform.rotation;
                    _userScale = drawerRoot.transform.localScale.x;
                    _userPlaced = true;
                    Debug.Log("[PhotonR19] Comment card placed by user at " + _userLocalPos.ToString("F2"));
                }
            }
            _wasDragging = dragging;
        }

        private bool TryRestoreUserPlacement()
        {
            if (!_userPlaced) return false;
            var screen = FindFirstObjectByType<PhotonVR.Rendering.SpatialScreenController>();
            if (screen == null || !screen.isActiveAndEnabled) return false;
            Transform st = screen.transform;
            drawerRoot.transform.position = st.TransformPoint(_userLocalPos);
            drawerRoot.transform.rotation = st.rotation * _userLocalRot;
            drawerRoot.transform.localScale = Vector3.one * _userScale;
            return true;
        }

        private int _relayoutFrames;
        private int _lastLaidOutCount = -1;

        private void LateUpdate()
        {
            if (!IsOpen) return;
            TrackUserDrag();
            FollowScreen();
            // R20: SDF text measures correctly only after its first sync, so re-measure a few frames after rows
            // change; otherwise long comments overlap the next row on the headset.
            if (_comments.Count != _lastLaidOutCount) { _lastLaidOutCount = _comments.Count; _relayoutFrames = 4; }
            if (_relayoutFrames > 0) { _relayoutFrames--; _layoutDirty = true; }
            if (_lastUseSdf != SpatialCrispText.UseSdf || !Mathf.Approximately(_lastScaleMult, SpatialCrispText.GlobalScaleMultiplier))
            {
                _lastUseSdf = SpatialCrispText.UseSdf;
                _lastScaleMult = SpatialCrispText.GlobalScaleMultiplier;
                _layoutDirty = true;
            }
            if (_layoutDirty && _comments.Count > 0)
            {
                _layoutDirty = false;
                if (_isLiveChatMode && _liveScrollToBottomPending)
                {
                    RebuildRowLayout(preserveScrollRatio: false);
                    _scrollPx = _maxScrollPx;
                    ApplyScrollAndVisibleRows();
                    if (_relayoutFrames <= 0) _liveScrollToBottomPending = false;
                    UpdateHeaderAndFooter();
                }
                else
                {
                    RebuildRowLayout(preserveScrollRatio: true);
                }
            }
        }

        public void OpenForMedia(string mediaId, ICommentCapability source, Action onClosed)
        {
            _isLiveChatMode = false;
            _liveRoomTitle = "";
            _liveViewerCount = 0;
            _liveScrollToBottomPending = false;
            _onClosed = onClosed;
            _openSeq++;

            PositionInFov(out float chosenYawDeg, out float relAngleDeg, out bool bothEyesInMargin, out bool closeBtnVisible);
            if (drawerRoot != null) drawerRoot.SetActive(true);

            Debug.Log(string.Format(
                "[PhotonR3] CommentOpen seq={0} chosenYawDeg={1:F1} relAngleDeg={2:F2} distM={3:F2} bothEyesInMargin={4} closeBtnVisible={5}",
                _openSeq, chosenYawDeg, relAngleDeg, CardDistanceMeters, bothEyesInMargin, closeBtnVisible));

            LoadForMedia(mediaId, source);
        }

        public void OpenForLiveChat(
            string roomTitle,
            long viewerCount,
            IReadOnlyList<LiveChatMessage> initialMessages,
            Action onClosed)
        {
            CancelPendingLoad();
            _onClosed = onClosed;
            _openSeq++;
            _isLiveChatMode = true;
            _liveRoomTitle = roomTitle ?? "";
            _liveViewerCount = Math.Max(0, viewerCount);
            _activeMediaId = "";
            _activeSource = null;
            _comments.Clear();
            _expandedIndices.Clear();
            _totalCommentCount = -1;
            _nextCursor = "";
            _hasMore = false;
            _isLoading = false;
            _isLoadingMore = false;
            _errorMessage = null;
            _scrollPx = 0f;
            _totalContentPx = 0f;
            _maxScrollPx = 0f;
            _liveScrollToBottomPending = true;

            PositionInFov(out float chosenYawDeg, out float relAngleDeg, out bool bothEyesInMargin, out bool closeBtnVisible);
            if (drawerRoot != null) drawerRoot.SetActive(true);

            Debug.Log(string.Format(
                "[PhotonLive] ChatOpen seq={0} viewers={1} initial={2} chosenYawDeg={3:F1} relAngleDeg={4:F2}",
                _openSeq, _liveViewerCount, initialMessages != null ? initialMessages.Count : 0, chosenYawDeg, relAngleDeg));

            if (initialMessages != null && initialMessages.Count > 0)
            {
                int startIdx = Math.Max(0, initialMessages.Count - MaxLiveChatRows);
                for (int i = startIdx; i < initialMessages.Count; i++)
                {
                    LiveChatMessage msg = initialMessages[i];
                    if (msg == null || string.IsNullOrWhiteSpace(msg.Text)) continue;
                    _comments.Add(ToLiveCommentEntry(msg));
                }
            }

            if (_comments.Count == 0)
            {
                HideAllRows();
                ShowStatusText("等待直播弹幕…");
            }
            else
            {
                HideStatusText();
                RebuildRowLayout(preserveScrollRatio: false);
                _scrollPx = _maxScrollPx;
                ApplyScrollAndVisibleRows();
            }
            UpdateHeaderAndFooter();
        }

        public void AppendLiveMessage(LiveChatMessage msg)
        {
            if (!_isLiveChatMode || msg == null || string.IsNullOrWhiteSpace(msg.Text)) return;

            bool wasNearBottom = _comments.Count == 0 || (_maxScrollPx - _scrollPx) <= LiveAutoScrollThresholdPx;
            _comments.Add(ToLiveCommentEntry(msg));

            int removed = 0;
            while (_comments.Count > MaxLiveChatRows)
            {
                _comments.RemoveAt(0);
                removed++;
            }
            if (removed > 0 && _expandedIndices.Count > 0)
            {
                var shifted = new HashSet<int>();
                foreach (int idx in _expandedIndices)
                {
                    if (idx >= removed) shifted.Add(idx - removed);
                }
                _expandedIndices.Clear();
                foreach (int idx in shifted) _expandedIndices.Add(idx);
            }

            if (!IsOpen)
            {
                _layoutDirty = true;
                return;
            }

            float removedHeight = 0f;
            if (!wasNearBottom && removed > 0)
            {
                for (int r = 0; r < removed && r < _rowHeights.Count; r++) removedHeight += _rowHeights[r];
            }

            HideStatusText();
            RebuildRowLayout(preserveScrollRatio: false);
            if (wasNearBottom)
            {
                _scrollPx = _maxScrollPx;
                _liveScrollToBottomPending = true;
                ApplyScrollAndVisibleRows();
            }
            else if (removedHeight > 0f)
            {
                _scrollPx = Mathf.Clamp(_scrollPx - removedHeight, 0f, _maxScrollPx);
                ApplyScrollAndVisibleRows();
            }
            UpdateHeaderAndFooter();
        }

        public void UpdateLiveViewerCount(long viewerCount)
        {
            long next = Math.Max(0, viewerCount);
            if (_liveViewerCount == next) return;
            _liveViewerCount = next;
            if (_isLiveChatMode) UpdateHeaderAndFooter();
        }

        private static CommentEntry ToLiveCommentEntry(LiveChatMessage msg)
        {
            return new CommentEntry
            {
                CommentId = "",
                Author = string.IsNullOrWhiteSpace(msg.Author) ? "观众" : msg.Author.Trim(),
                Text = msg.Text.Trim(),
                LikeCount = 0
            };
        }

        public void Close()
        {
            CancelPendingLoad();
            _openSeq++;
            _isLiveChatMode = false;
            _liveScrollToBottomPending = false;
            bool wasOpen = drawerRoot != null && drawerRoot.activeSelf;
            if (drawerRoot != null) drawerRoot.SetActive(false);
            if (wasOpen)
            {
                Debug.Log("[PhotonR3] CommentClosed");
            }
            Action cb = _onClosed;
            _onClosed = null;
            cb?.Invoke();
        }

        public void SetOpen(bool open)
        {
            if (!open)
            {
                Close();
            }
            else if (drawerRoot != null && !drawerRoot.activeSelf)
            {
                PositionInFov(out _, out _, out _, out _);
                drawerRoot.SetActive(true);
            }
        }

        public void RecenterPanel()
        {
            if (drawerRoot == null || !drawerRoot.activeSelf) return;
            PositionInFov(out float chosenYawDeg, out float relAngleDeg, out bool bothEyesInMargin, out bool closeBtnVisible);
            Debug.Log(string.Format(
                "[PhotonR3] CommentRecenter chosenYawDeg={0:F1} relAngleDeg={1:F2} bothEyesInMargin={2} closeBtnVisible={3}",
                chosenYawDeg, relAngleDeg, bothEyesInMargin, closeBtnVisible));
        }

        public void Clear()
        {
            CancelPendingLoad();
            _isLiveChatMode = false;
            _liveRoomTitle = "";
            _liveViewerCount = 0;
            _liveScrollToBottomPending = false;
            _activeMediaId = "";
            _activeSource = null;
            _comments.Clear();
            _expandedIndices.Clear();
            _totalCommentCount = -1;
            _nextCursor = "";
            _hasMore = false;
            _isLoading = false;
            _isLoadingMore = false;
            _errorMessage = null;
            _scrollPx = 0f;
            _totalContentPx = 0f;
            _maxScrollPx = 0f;
            HideAllRows();
            ShowStatusText("暂无评论");
            UpdateHeaderAndFooter();
        }

        public async void LoadForMedia(string mediaId, ICommentCapability source)
        {
            CancelPendingLoad();
            _isLiveChatMode = false;
            _liveRoomTitle = "";
            _liveViewerCount = 0;
            _liveScrollToBottomPending = false;
            _comments.Clear();
            _expandedIndices.Clear();
            _totalCommentCount = -1;
            _nextCursor = "";
            _hasMore = false;
            _errorMessage = null;
            _scrollPx = 0f;
            _totalContentPx = 0f;
            _maxScrollPx = 0f;
            _activeMediaId = mediaId ?? "";
            _activeSource = source;
            _isLoadingMore = false;

            long capturedSeq = _openSeq;
            string capturedId = _activeMediaId;

            HideAllRows();
            if (string.IsNullOrEmpty(capturedId) || source == null)
            {
                _isLoading = false;
                ShowStatusText("当前视频源不支持评论");
                UpdateHeaderAndFooter();
                return;
            }

            _isLoading = true;
            ShowStatusText("正在加载评论…");
            UpdateHeaderAndFooter();

            _loadCts = new CancellationTokenSource();
            CancellationToken ct = _loadCts.Token;

            try
            {
                CommentPageResult page = await FetchPageAsync(source, capturedId, "0", 24, ct);
                if (ct.IsCancellationRequested || capturedSeq != _openSeq || _activeMediaId != capturedId || !IsOpen)
                {
                    return;
                }

                _isLoading = false;
                if (page == null || !page.Ok)
                {
                    _errorMessage = page != null && !string.IsNullOrEmpty(page.ErrorMessage) ? page.ErrorMessage : "评论加载失败，请重试";
                    ShowStatusText(_errorMessage);
                    UpdateHeaderAndFooter();
                    return;
                }

                if (page.Items != null) _comments.AddRange(page.Items);
                _totalCommentCount = page.Total >= _comments.Count ? page.Total : -1;
                _nextCursor = page.NextCursor ?? "";
                _hasMore = page.HasMore && !string.IsNullOrEmpty(_nextCursor);
                _scrollPx = 0f;

                if (_comments.Count == 0)
                {
                    ShowStatusText("暂无评论");
                }
                else
                {
                    HideStatusText();
                    RebuildRowLayout(preserveScrollRatio: false);
                }
                UpdateHeaderAndFooter();
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception)
            {
                if (capturedSeq == _openSeq && _activeMediaId == capturedId && IsOpen)
                {
                    _isLoading = false;
                    _errorMessage = "评论加载失败，请重试";
                    ShowStatusText(_errorMessage);
                    UpdateHeaderAndFooter();
                }
            }
        }

        public async void LoadMore()
        {
            if (_isLoading || _isLoadingMore || !_hasMore || _activeSource == null || string.IsNullOrEmpty(_activeMediaId)) return;
            long capturedSeq = _openSeq;
            string capturedId = _activeMediaId;
            string cursor = _nextCursor;

            _isLoadingMore = true;
            UpdateHeaderAndFooter();

            _loadCts?.Cancel();
            _loadCts?.Dispose();
            _loadCts = new CancellationTokenSource();
            CancellationToken ct = _loadCts.Token;

            try
            {
                CommentPageResult page = await FetchPageAsync(_activeSource, capturedId, cursor, 24, ct);
                if (ct.IsCancellationRequested || capturedSeq != _openSeq || _activeMediaId != capturedId || !IsOpen)
                {
                    return;
                }

                _isLoadingMore = false;
                if (page == null || !page.Ok)
                {
                    _errorMessage = page != null && !string.IsNullOrEmpty(page.ErrorMessage) ? page.ErrorMessage : "加载更多失败";
                    UpdateHeaderAndFooter();
                    return;
                }

                _errorMessage = null;
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (var existing in _comments)
                {
                    if (!string.IsNullOrEmpty(existing.CommentId)) seen.Add(existing.CommentId);
                }
                int added = 0;
                if (page.Items != null)
                {
                    foreach (var item in page.Items)
                    {
                        if (item == null) continue;
                        if (!string.IsNullOrEmpty(item.CommentId) && !seen.Add(item.CommentId)) continue;
                        _comments.Add(item);
                        added++;
                    }
                }
                if (page.Total >= _comments.Count) _totalCommentCount = page.Total;
                _nextCursor = page.NextCursor ?? "";
                _hasMore = page.HasMore && !string.IsNullOrEmpty(_nextCursor) && _nextCursor != cursor && added > 0;

                RebuildRowLayout(preserveScrollRatio: false);
                UpdateHeaderAndFooter();
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception)
            {
                if (capturedSeq == _openSeq && _activeMediaId == capturedId && IsOpen)
                {
                    _isLoadingMore = false;
                    _errorMessage = "加载更多失败";
                    UpdateHeaderAndFooter();
                }
            }
        }

        private static async System.Threading.Tasks.Task<CommentPageResult> FetchPageAsync(
            ICommentCapability source, string mediaId, string cursor, int count, CancellationToken ct)
        {
            if (source is IPagedCommentCapability paged)
            {
                return await paged.LoadCommentsPageAsync(mediaId, cursor, count, ct);
            }
            List<CommentEntry> list = await source.LoadCommentsAsync(mediaId, cursor, count, ct);
            return new CommentPageResult
            {
                Ok = true,
                Items = list ?? new List<CommentEntry>(),
                Total = -1,
                HasMore = false,
                NextCursor = ""
            };
        }

        public void Scroll(int deltaRows)
        {
            if (_comments.Count == 0) return;
            EnsureLayoutUpToDate();
            if (_maxScrollPx <= 0.5f) return;
            _scrollPx = Mathf.Clamp(_scrollPx + deltaRows * ScrollStepCanvasPx, 0f, _maxScrollPx);
            if (_isLiveChatMode) _liveScrollToBottomPending = (_maxScrollPx - _scrollPx) <= LiveAutoScrollThresholdPx;
            ApplyScrollAndVisibleRows();
            UpdateHeaderAndFooter();
        }

        public void ScrollPixels(float deltaCanvasPx)
        {
            if (_comments.Count == 0) return;
            EnsureLayoutUpToDate();
            if (_maxScrollPx <= 0.5f) return;
            _scrollPx = Mathf.Clamp(_scrollPx + deltaCanvasPx, 0f, _maxScrollPx);
            if (_isLiveChatMode) _liveScrollToBottomPending = (_maxScrollPx - _scrollPx) <= LiveAutoScrollThresholdPx;
            ApplyScrollAndVisibleRows();
            UpdateHeaderAndFooter();
        }

        public void ToggleExpandComment(int commentIndex)
        {
            if (commentIndex < 0 || commentIndex >= _comments.Count) return;
            if (!_expandedIndices.Add(commentIndex)) _expandedIndices.Remove(commentIndex);
            RebuildRowLayout(preserveScrollRatio: false);
            UpdateHeaderAndFooter();
        }

        private void EnsureLayoutUpToDate()
        {
            if (_lastUseSdf != SpatialCrispText.UseSdf || !Mathf.Approximately(_lastScaleMult, SpatialCrispText.GlobalScaleMultiplier) || _layoutDirty)
            {
                _lastUseSdf = SpatialCrispText.UseSdf;
                _lastScaleMult = SpatialCrispText.GlobalScaleMultiplier;
                _layoutDirty = false;
                RebuildRowLayout(preserveScrollRatio: true);
            }
        }

        private void EnsureViewportHierarchy()
        {
            if (bodyLabel == null) return;
            _viewportRect = bodyLabel.transform.parent as RectTransform;
            if (_viewportRect == null) return;

            var mask = _viewportRect.GetComponent<RectMask2D>();
            if (mask == null)
            {
                mask = _viewportRect.gameObject.AddComponent<RectMask2D>();
                mask.softness = new Vector2Int(0, 6);
            }

            Transform existing = _viewportRect.Find("CommentContent");
            if (existing != null)
            {
                _contentRect = existing as RectTransform;
            }
            else
            {
                var contentObj = new GameObject("CommentContent", typeof(RectTransform));
                contentObj.layer = _viewportRect.gameObject.layer;
                _contentRect = contentObj.GetComponent<RectTransform>();
                _contentRect.SetParent(_viewportRect, false);
                _contentRect.anchorMin = new Vector2(0f, 1f);
                _contentRect.anchorMax = new Vector2(1f, 1f);
                _contentRect.pivot = new Vector2(0.5f, 1f);
                _contentRect.anchoredPosition = Vector2.zero;
                _contentRect.sizeDelta = new Vector2(0f, _viewportRect.rect.height);
            }
        }

        private void RebuildRowLayout(bool preserveScrollRatio)
        {
            EnsureViewportHierarchy();
            if (_viewportRect == null || _contentRect == null) return;

            _lastUseSdf = SpatialCrispText.UseSdf;
            _lastScaleMult = SpatialCrispText.GlobalScaleMultiplier;

            float prevRatio = preserveScrollRatio && _maxScrollPx > 1f ? Mathf.Clamp01(_scrollPx / _maxScrollPx) : -1f;
            float viewportW = Mathf.Max(200f, _viewportRect.rect.width);
            float viewportH = Mathf.Max(200f, _viewportRect.rect.height);
            float innerW = Mathf.Max(120f, viewportW - RowHorizontalInset * 2f);

            // Ensure pool has enough rows for measurement/display (at most _comments.Count).
            // Use row 0 as a lightweight scratch measurer when rows > pool or allocate lazily for visible window.
            EnsureRowPoolCount(Mathf.Min(_comments.Count, 12));
            RowVisual measurer = EnsureRowPoolCount(1);

            _rowTops.Clear();
            _rowHeights.Clear();
            float cursorY = 0f;
            float scaleMult = Mathf.Clamp(SpatialCrispText.GlobalScaleMultiplier, 0.85f, 1.35f);
            int authorSize = Mathf.RoundToInt(21f * CanvasOversample);
            int bodySize = Mathf.RoundToInt(23f * CanvasOversample);

            for (int i = 0; i < _comments.Count; i++)
            {
                CommentEntry c = _comments[i];
                string authorLine = FormatAuthorLine(c);
                bool expandable = IsLongComment(c.Text);
                bool expanded = _expandedIndices.Contains(i);
                string displayBody = expandable && !expanded ? BuildCollapsedPreview(c.Text) : SanitizePlainBody(c.Text);

                float authorH = MeasureHeight(measurer.AuthorText, measurer.AuthorCrisp, authorLine, authorSize, innerW, scaleMult);
                float bodyH = MeasureHeight(measurer.BodyText, measurer.BodyCrisp, displayBody, bodySize, innerW, scaleMult);
                float expandH = expandable ? (ExpandButtonHeight + 8f) : 0f;
                float rowH = RowTopPad + authorH + RowAuthorBodyGap + bodyH + expandH + RowBottomPad;

                _rowTops.Add(cursorY);
                _rowHeights.Add(rowH);
                cursorY += rowH;
            }

            _totalContentPx = cursorY;
            _maxScrollPx = Mathf.Max(0f, _totalContentPx - viewportH);
            _contentRect.sizeDelta = new Vector2(0f, Mathf.Max(viewportH, _totalContentPx));

            if (prevRatio >= 0f) _scrollPx = Mathf.Clamp(prevRatio * _maxScrollPx, 0f, _maxScrollPx);
            else _scrollPx = Mathf.Clamp(_scrollPx, 0f, _maxScrollPx);

            ApplyScrollAndVisibleRows();
        }

        private void ApplyScrollAndVisibleRows()
        {
            if (_viewportRect == null || _contentRect == null) return;
            float viewportW = Mathf.Max(200f, _viewportRect.rect.width);
            float viewportH = Mathf.Max(200f, _viewportRect.rect.height);
            float innerW = Mathf.Max(120f, viewportW - RowHorizontalInset * 2f);
            float scaleMult = Mathf.Clamp(SpatialCrispText.GlobalScaleMultiplier, 0.85f, 1.35f);
            int authorSize = Mathf.RoundToInt(21f * CanvasOversample);
            int bodySize = Mathf.RoundToInt(23f * CanvasOversample);

            _contentRect.anchoredPosition = new Vector2(0f, _scrollPx);

            // Identify visible range [firstVisible..lastVisible] intersecting [_scrollPx, _scrollPx + viewportH]
            float viewTop = _scrollPx;
            float viewBot = _scrollPx + viewportH;
            int poolIdx = 0;

            for (int i = 0; i < _comments.Count; i++)
            {
                float rTop = _rowTops[i];
                float rH = _rowHeights[i];
                float rBot = rTop + rH;
                if (rBot <= viewTop - 2f || rTop >= viewBot + 2f) continue;

                RowVisual row = EnsureRowAtIndex(poolIdx++);
                BindRowVisual(row, i, rTop, rH, innerW, authorSize, bodySize, scaleMult);
            }

            for (int p = poolIdx; p < _rowPool.Count; p++)
            {
                _rowPool[p].Root.SetActive(false);
                _rowPool[p].BoundCommentIndex = -1;
            }
        }

        private void BindRowVisual(
            RowVisual row, int commentIndex, float topY, float rowH, float innerW,
            int authorSize, int bodySize, float scaleMult)
        {
            CommentEntry c = _comments[commentIndex];
            string authorLine = FormatAuthorLine(c);
            bool expandable = IsLongComment(c.Text);
            bool expanded = _expandedIndices.Contains(commentIndex);
            string displayBody = expandable && !expanded ? BuildCollapsedPreview(c.Text) : SanitizePlainBody(c.Text);

            row.BoundCommentIndex = commentIndex;
            row.Root.SetActive(true);
            row.Rect.anchoredPosition = new Vector2(0f, -topY);
            row.Rect.sizeDelta = new Vector2(0f, rowH);
            if (row.CardTf != null)
            {
                float cardW = Mathf.Max(40f, innerW + RowHorizontalInset * 2f - RowCardInset * 2f);
                float cardH = Mathf.Max(20f, rowH - RowCardGap);
                row.CardTf.localPosition = new Vector3(0f, -cardH * 0.5f, 3f);
                row.CardTf.localScale = new Vector3(cardW, cardH, 1f);
                if (row.CardMat != null) row.CardMat.SetFloat("_AspectRatio", cardW / cardH);
            }

            float authorH = MeasureHeight(row.AuthorText, row.AuthorCrisp, authorLine, authorSize, innerW, scaleMult);
            row.AuthorRect.anchoredPosition = new Vector2(RowHorizontalInset, -RowTopPad);
            row.AuthorRect.sizeDelta = new Vector2(innerW, authorH + 4f);
            row.AuthorText.fontSize = authorSize;
            row.AuthorText.text = authorLine;
            row.AuthorCrisp?.Sync(force: false);

            float bodyTop = RowTopPad + authorH + RowAuthorBodyGap;
            float bodyH = MeasureHeight(row.BodyText, row.BodyCrisp, displayBody, bodySize, innerW, scaleMult);
            row.BodyRect.anchoredPosition = new Vector2(RowHorizontalInset, -bodyTop);
            row.BodyRect.sizeDelta = new Vector2(innerW, bodyH + 6f);
            row.BodyText.fontSize = bodySize;
            row.BodyText.text = displayBody;
            row.BodyCrisp?.Sync(force: false);

            if (row.ExpandObj != null)
            {
                row.ExpandObj.SetActive(expandable);
                if (expandable)
                {
                    float btnTop = bodyTop + bodyH + 6f;
                    row.ExpandRect.anchoredPosition = new Vector2(RowHorizontalInset + 84f, -(btnTop + ExpandButtonHeight * 0.5f));
                    row.ExpandLabel.text = expanded ? "收起" : "展开全文";
                    row.ExpandLabel.GetComponent<SpatialCrispText>()?.Sync(force: false);
                }
            }
        }

        private float MeasureHeight(Text uiText, SpatialCrispText crisp, string content, int fontSize, float widthPx, float scaleMult)
        {
            if (uiText == null) return fontSize * 1.4f;
            uiText.fontSize = fontSize;
            uiText.text = content;
            float h;
            if (crisp != null && crisp.IsUsingSdf)
            {
                crisp.Sync(force: false);
                h = crisp.GetPreferredHeight(content, widthPx);
            }
            else
            {
                var settings = uiText.GetGenerationSettings(new Vector2(widthPx, 0f));
                h = uiText.cachedTextGeneratorForLayout.GetPreferredHeight(content, settings) / Mathf.Max(0.01f, uiText.pixelsPerUnit);
            }
            float effectiveSize = (crisp != null && crisp.IsUsingSdf) ? (fontSize * scaleMult) : fontSize;
            return Mathf.Max(effectiveSize * 1.25f, h + 4f);
        }

        private RowVisual EnsureRowPoolCount(int count)
        {
            RowVisual last = null;
            for (int i = _rowPool.Count; i < count; i++)
            {
                last = CreateRowVisual(i);
                _rowPool.Add(last);
            }
            return _rowPool.Count > 0 ? _rowPool[0] : last;
        }

        private RowVisual EnsureRowAtIndex(int index)
        {
            while (_rowPool.Count <= index)
            {
                _rowPool.Add(CreateRowVisual(_rowPool.Count));
            }
            return _rowPool[index];
        }

        private RowVisual CreateRowVisual(int index)
        {
            int layer = _viewportRect != null ? _viewportRect.gameObject.layer : 5;
            var rootObj = new GameObject("CommentRow_" + index, typeof(RectTransform));
            rootObj.layer = layer;
            var rect = rootObj.GetComponent<RectTransform>();
            rect.SetParent(_contentRect, false);
            rect.anchorMin = new Vector2(0f, 1f);
            rect.anchorMax = new Vector2(1f, 1f);
            rect.pivot = new Vector2(0.5f, 1f);

            Text MakeLabel(string name, int size, Color color, out RectTransform r, out SpatialCrispText crisp)
            {
                var go = new GameObject(name, typeof(RectTransform));
                go.layer = layer;
                r = go.GetComponent<RectTransform>();
                r.SetParent(rect, false);
                r.anchorMin = new Vector2(0f, 1f);
                r.anchorMax = new Vector2(0f, 1f);
                r.pivot = new Vector2(0f, 1f);
                var txt = go.AddComponent<Text>();
                txt.fontSize = size;
                txt.alignment = TextAnchor.UpperLeft;
                txt.horizontalOverflow = HorizontalWrapMode.Wrap;
                txt.verticalOverflow = VerticalWrapMode.Overflow;
                txt.supportRichText = false;
                txt.raycastTarget = false;
                ApplyCommentTextStyle(txt, color);
                crisp = go.AddComponent<SpatialCrispText>();
                return txt;
            }

            // R19: each comment is its own soft glass card, neutral like the player chrome.
            var card = GameObject.CreatePrimitive(PrimitiveType.Quad);
            card.name = "RowCard";
            card.layer = layer;
            card.transform.SetParent(rect, false);
            Destroy(card.GetComponent<Collider>());
            Shader cardShader = Shader.Find("PhotonVR/SpatialModalGlass");
            Material cardMat = null;
            if (cardShader != null)
            {
                cardMat = new Material(cardShader);
                cardMat.SetColor("_TintColor", new Color(0.62f, 0.62f, 0.64f, 0.075f));
                cardMat.SetFloat("_BorderWidth", 0.004f);
                cardMat.SetFloat("_UseBackdrop", 0f);
                cardMat.SetFloat("_CornerRadius", 0.16f);
                cardMat.renderQueue = 3150;
                card.GetComponent<MeshRenderer>().sharedMaterial = cardMat;
            }
            else card.SetActive(false);
            card.SetActive(false); // R20: Photon rows are flat, no per-row card

            var author = MakeLabel("Author", 42, new Color(0.67f, 0.68f, 0.71f, 0.96f), out var authorRect, out var authorCrisp);
            var body = MakeLabel("Body", 46, new Color(0.96f, 0.96f, 0.97f, 0.99f), out var bodyRect, out var bodyCrisp);

            // Inline expand/collapse pill for long comments (> 3 lines)
            var expandObj = new GameObject("Btn_ExpandRow_" + index, typeof(RectTransform));
            expandObj.layer = layer;
            var expandRect = expandObj.GetComponent<RectTransform>();
            expandRect.SetParent(rect, false);
            expandRect.anchorMin = new Vector2(0f, 1f);
            expandRect.anchorMax = new Vector2(0f, 1f);
            expandRect.pivot = new Vector2(0.5f, 0.5f);
            expandRect.sizeDelta = new Vector2(168f, ExpandButtonHeight);

            var col = expandObj.AddComponent<BoxCollider>();
            col.size = new Vector3(168f, ExpandButtonHeight, 30f);

            var visual = new GameObject("VisualRoot");
            visual.layer = layer;
            visual.transform.SetParent(expandObj.transform, false);

            var bg = GameObject.CreatePrimitive(PrimitiveType.Quad);
            bg.name = "ExpandBg";
            bg.layer = layer;
            bg.transform.SetParent(visual.transform, false);
            bg.transform.localPosition = new Vector3(0f, 0f, 2f);
            bg.transform.localScale = new Vector3(168f, ExpandButtonHeight, 1f);
            Destroy(bg.GetComponent<Collider>());
            EnsureExpandButtonMaterial();
            var bgMr = bg.GetComponent<MeshRenderer>();
            bgMr.sharedMaterial = _expandBtnMat;

            var lblObj = new GameObject("Label", typeof(RectTransform));
            lblObj.layer = layer;
            var lblRect = lblObj.GetComponent<RectTransform>();
            lblRect.SetParent(visual.transform, false);
            lblRect.anchorMin = Vector2.zero;
            lblRect.anchorMax = Vector2.one;
            lblRect.offsetMin = Vector2.zero;
            lblRect.offsetMax = Vector2.zero;
            lblRect.sizeDelta = new Vector2(168f, ExpandButtonHeight);
            var expandLabel = lblObj.AddComponent<Text>();
            expandLabel.text = "展开全文";
            expandLabel.fontSize = 36;
            expandLabel.alignment = TextAnchor.MiddleCenter;
            expandLabel.supportRichText = false;
            expandLabel.raycastTarget = false;
            ApplyCommentTextStyle(expandLabel, new Color(0.72f, 0.92f, 1f, 0.98f));
            lblObj.AddComponent<SpatialCrispText>();

            var btn = expandObj.AddComponent<SpatialGlassButton>();
            btn.Configure(
                bgMr, expandLabel, "展开全文",
                accentActiveColor: new Color(0.26f, 0.34f, 0.44f, 0.72f),
                aspectRatio: 168f / ExpandButtonHeight,
                cornerRadius: 0.44f,
                customNormalTint: new Color(0.18f, 0.24f, 0.32f, 0.48f),
                customHoverTint: new Color(0.28f, 0.36f, 0.46f, 0.74f),
                renderQueue: 3152,
                borderWidth: 0.01f,
                visualChild: visual.transform);

            var rowVisual = new RowVisual
            {
                Root = rootObj,
                Rect = rect,
                AuthorText = author,
                AuthorCrisp = authorCrisp,
                AuthorRect = authorRect,
                BodyText = body,
                BodyCrisp = bodyCrisp,
                BodyRect = bodyRect,
                ExpandObj = expandObj,
                ExpandRect = expandRect,
                ExpandCollider = col,
                ExpandButton = btn,
                ExpandLabel = expandLabel,
                CardTf = card.transform,
                CardMat = cardMat
            };
            btn.Clicked += () =>
            {
                if (rowVisual.BoundCommentIndex >= 0) ToggleExpandComment(rowVisual.BoundCommentIndex);
            };
            expandObj.SetActive(false);
            rootObj.SetActive(false);
            return rowVisual;
        }

        private void EnsureExpandButtonMaterial()
        {
            if (_expandBtnMat != null) return;
            MeshRenderer closeMr = btnClose != null ? btnClose.GetComponentInChildren<MeshRenderer>(true) : null;
            if (closeMr != null && closeMr.sharedMaterial != null)
            {
                _expandBtnMat = new Material(closeMr.sharedMaterial);
            }
            else
            {
                Shader sh = Shader.Find("PhotonVR/SpatialModalGlass") ?? Shader.Find("PhotonVR/SpatialGlass");
                _expandBtnMat = new Material(sh != null ? sh : Shader.Find("Universal Render Pipeline/Unlit"));
            }
            _expandBtnMat.SetFloat("_UseBackdrop", 0f);
            _expandBtnMat.renderQueue = 3152;
        }

        private void HideAllRows()
        {
            for (int i = 0; i < _rowPool.Count; i++)
            {
                _rowPool[i].Root.SetActive(false);
                _rowPool[i].BoundCommentIndex = -1;
            }
        }

        private void ShowStatusText(string message)
        {
            if (bodyLabel == null) return;
            bodyLabel.gameObject.SetActive(true);
            bodyLabel.alignment = TextAnchor.MiddleCenter;
            bodyLabel.text = message ?? "";
            bodyLabel.GetComponent<SpatialCrispText>()?.Sync(force: false);
        }

        private void HideStatusText()
        {
            if (bodyLabel == null) return;
            bodyLabel.text = "";
            bodyLabel.gameObject.SetActive(false);
        }

        private void UpdateHeaderAndFooter()
        {
            if (_isLiveChatMode)
            {
                if (headerLabel != null)
                {
                    headerLabel.text = _liveViewerCount > 0
                        ? $"直播聊天 · {CompactLikes(_liveViewerCount)}人"
                        : "直播聊天";
                }

                bool scrolledUp = _comments.Count > 0 && (_maxScrollPx - _scrollPx) > LiveAutoScrollThresholdPx;
                if (btnAction != null)
                {
                    btnAction.gameObject.SetActive(scrolledUp);
                    if (scrolledUp)
                    {
                        btnAction.SetLabel("回到底部");
                        btnAction.Interactable = true;
                    }
                }

                if (footerLabel != null)
                {
                    if (_comments.Count > 0)
                    {
                        string status = scrolledUp ? "已暂停自动滚动" : "实时滚动中";
                        footerLabel.text = $"{status}  ·  共 {_comments.Count} 条  ·  右摇杆滚动";
                    }
                    else
                    {
                        footerLabel.text = "实时聊天已连接  ·  点击空白或 × 关闭";
                    }
                }
                return;
            }

            if (headerLabel != null)
            {
                if (_totalCommentCount > 0 && _totalCommentCount > _comments.Count)
                {
                    headerLabel.text = $"评论 ({_comments.Count} / {_totalCommentCount})";
                }
                else if (_comments.Count > 0)
                {
                    headerLabel.text = $"评论 ({_comments.Count})";
                }
                else
                {
                    headerLabel.text = "评论";
                }
            }

            if (btnAction != null)
            {
                bool showRetry = !_isLoading && !_isLoadingMore && !string.IsNullOrEmpty(_errorMessage);
                bool showMore = !showRetry && !_isLoading && _hasMore && _comments.Count > 0;
                btnAction.gameObject.SetActive(showRetry || showMore);
                if (showRetry)
                {
                    btnAction.SetLabel(_comments.Count > 0 ? "重试加载更多" : "重试加载");
                    btnAction.Interactable = true;
                }
                else if (showMore)
                {
                    btnAction.SetLabel(_isLoadingMore ? "加载中…" : "加载更多评论");
                    btnAction.Interactable = !_isLoadingMore;
                }
            }

            if (footerLabel != null)
            {
                if (_comments.Count > 0 && _rowTops.Count == _comments.Count && _viewportRect != null)
                {
                    float viewTop = _scrollPx;
                    float viewBot = _scrollPx + Mathf.Max(1f, _viewportRect.rect.height);
                    int first = _comments.Count;
                    int last = 0;
                    for (int i = 0; i < _comments.Count; i++)
                    {
                        float rTop = _rowTops[i];
                        float rBot = rTop + _rowHeights[i];
                        if (rBot > viewTop + 4f && rTop < viewBot - 4f)
                        {
                            if (i + 1 < first) first = i + 1;
                            if (i + 1 > last) last = i + 1;
                        }
                    }
                    if (last >= first)
                    {
                        string range = _maxScrollPx > 1f ? $"第 {first}–{last} / {_comments.Count} 条" : $"共 {_comments.Count} 条";
                        footerLabel.text = $"右摇杆滚动  ·  {range}  ·  × 关闭";
                    }
                    else
                    {
                        footerLabel.text = "右摇杆滚动  ·  点击空白或 × 关闭";
                    }
                }
                else
                {
                    footerLabel.text = "右摇杆滚动  ·  点击空白或 × 关闭";
                }
            }
        }

        private void HandleActionClicked()
        {
            if (_isLiveChatMode)
            {
                _scrollPx = _maxScrollPx;
                _liveScrollToBottomPending = true;
                ApplyScrollAndVisibleRows();
                UpdateHeaderAndFooter();
                return;
            }
            if (_isLoading || _isLoadingMore) return;
            if (!string.IsNullOrEmpty(_errorMessage))
            {
                if (_comments.Count == 0) LoadForMedia(_activeMediaId, _activeSource);
                else LoadMore();
            }
            else if (_hasMore)
            {
                LoadMore();
            }
        }

        private static string FormatAuthorLine(CommentEntry c)
        {
            string author = TruncateGraphemes((c.Author ?? "匿名用户").Replace('\r', ' ').Replace('\n', ' ').Trim(), 16);
            if (string.IsNullOrEmpty(author)) author = "匿名用户";
            return c.LikeCount > 0 ? $"{author}  ·  {CompactLikes(c.LikeCount)}" : author;
        }

        private static string CompactLikes(long n) =>
            n >= 100000000 ? (n / 100000000d).ToString("0.#") + "亿" :
            n >= 10000 ? (n / 10000d).ToString("0.#") + "万" : n.ToString();

        private static string SanitizePlainBody(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "";
            return raw.Replace("\r\n", "\n").Replace('\r', '\n').Trim();
        }

        private static bool IsLongComment(string raw)
        {
            string clean = SanitizePlainBody(raw);
            if (clean.Length == 0) return false;
            int lines = 1;
            for (int i = 0; i < clean.Length; i++)
            {
                if (clean[i] == '\n') lines++;
            }
            if (lines > CollapseLineLimit) return true;
            return new StringInfo(clean).LengthInTextElements > CollapseGraphemeLimit;
        }

        private static string BuildCollapsedPreview(string raw)
        {
            string clean = SanitizePlainBody(raw);
            string[] lines = clean.Split('\n');
            if (lines.Length > CollapseLineLimit)
            {
                clean = string.Join("\n", lines, 0, CollapseLineLimit);
            }
            string truncated = TruncateGraphemes(clean, CollapseGraphemeLimit);
            return truncated.EndsWith("…", StringComparison.Ordinal) ? truncated : truncated + "…";
        }

        private static string TruncateGraphemes(string text, int maxElements)
        {
            if (string.IsNullOrEmpty(text) || maxElements <= 0) return "";
            var info = new StringInfo(text);
            if (info.LengthInTextElements <= maxElements) return text;
            return info.SubstringByTextElements(0, maxElements) + "…";
        }

        private void PositionInFov(out float chosenYawDeg, out float relAngleDeg, out bool bothEyesInMargin, out bool closeBtnVisible)
        {
            chosenYawDeg = 0f;
            relAngleDeg = 0f;
            bothEyesInMargin = true;
            closeBtnVisible = true;
            if (_mainCamera == null || drawerRoot == null) return;

            Vector3 eyePos = _mainCamera.transform.position;
            if (TryRestoreUserPlacement()) return;
            if (TryDockBesideScreen(eyePos, out chosenYawDeg, out relAngleDeg, out bothEyesInMargin, out closeBtnVisible)) return;
            Vector3 gazeForward = _mainCamera.transform.forward;
            if (gazeForward.sqrMagnitude < 0.0001f) gazeForward = Vector3.forward;
            gazeForward.Normalize();

            Vector3 flatForward = Vector3.ProjectOnPlane(gazeForward, Vector3.up);
            if (flatForward.sqrMagnitude < 0.001f) flatForward = Vector3.forward;
            flatForward.Normalize();

            float gazePitchDeg = Mathf.Asin(Mathf.Clamp(gazeForward.y, -0.82f, 0.82f)) * Mathf.Rad2Deg;
            float clampedPitchDeg = Mathf.Clamp(gazePitchDeg, -38f, 38f);
            Quaternion baseEyeNoRoll = Quaternion.LookRotation(flatForward, Vector3.up) * Quaternion.Euler(-clampedPitchDeg, 0f, 0f);

            for (int i = 0; i < CandidateYawOffsetsDeg.Length; i++)
            {
                float yaw = CandidateYawOffsetsDeg[i];
                Quaternion dirRot = baseEyeNoRoll * Quaternion.Euler(0f, yaw, 0f);
                Vector3 dir = (dirRot * Vector3.forward).normalized;
                Vector3 pos = eyePos + dir * CardDistanceMeters;
                Quaternion rot = Quaternion.LookRotation(dir, Vector3.up);

                drawerRoot.transform.position = pos;
                drawerRoot.transform.rotation = rot;
                drawerRoot.transform.localScale = Vector3.one;

                bool allOk = CheckBothEyesViewportMargin(drawerRoot.transform, out bool closeOk);
                chosenYawDeg = yaw;
                relAngleDeg = Vector3.Angle(gazeForward, (pos - eyePos).normalized);
                bothEyesInMargin = allOk;
                closeBtnVisible = closeOk;

                if (allOk && closeOk) break;
            }
        }

        // R20: like Photon, the comment card belongs to the player: it always stands upright beside the
        // video's right edge, as tall as the video, and follows the video while open. No FOV fallback.
        private bool TryDockBesideScreen(Vector3 eyePos, out float chosenYawDeg, out float relAngleDeg, out bool bothEyesInMargin, out bool closeBtnVisible)
        {
            chosenYawDeg = 0f; relAngleDeg = 0f; bothEyesInMargin = true; closeBtnVisible = true;
            var screen = FindFirstObjectByType<PhotonVR.Rendering.SpatialScreenController>();
            if (screen == null || !screen.isActiveAndEnabled) return false;
            Vector2 size = screen.CurrentWorldSize;
            if (size.x < 0.1f || size.y < 0.1f) return false;
            Transform st = screen.transform;
            float scale = Mathf.Clamp(size.y * 0.96f / CardHeightMeters, 0.7f, 3.0f);
            float gap = 0.05f * scale;
            float halfCard = CardWidthMeters * scale * 0.5f;
            // Turn the card a little toward the viewer around its inner (left) edge.
            const float inwardYaw = -14f;
            Quaternion rot = st.rotation * Quaternion.Euler(0f, inwardYaw, 0f);
            Vector3 hinge = st.position + st.right * (size.x * 0.5f + gap) - st.forward * 0.012f;
            Vector3 center = hinge + rot * Vector3.right * halfCard;
            drawerRoot.transform.SetPositionAndRotation(center, rot);
            drawerRoot.transform.localScale = Vector3.one * scale;
            if (_mainCamera != null) relAngleDeg = Vector3.Angle(_mainCamera.transform.forward, (center - eyePos).normalized);
            return true;
        }

        private void FollowScreen()
        {
            if (_grab != null && _grab.IsDragging) return;
            if (_mainCamera == null || drawerRoot == null) return;
            if (TryRestoreUserPlacement()) return;
            TryDockBesideScreen(_mainCamera.transform.position, out _, out _, out _, out _);
        }

        private bool CheckBothEyesViewportMargin(Transform cardRoot, out bool closeBtnOk)
        {
            closeBtnOk = true;
            if (_mainCamera == null) return true;

            float hw = CardWidthMeters * 0.5f;
            float hh = CardHeightMeters * 0.5f;
            Vector3[] cardCorners =
            {
                cardRoot.TransformPoint(new Vector3(-hw, -hh, 0f)),
                cardRoot.TransformPoint(new Vector3( hw, -hh, 0f)),
                cardRoot.TransformPoint(new Vector3(-hw,  hh, 0f)),
                cardRoot.TransformPoint(new Vector3( hw,  hh, 0f))
            };

            Vector3[] closeCorners = null;
            if (btnClose != null)
            {
                Transform ct = btnClose.transform;
                float cw = 0.042f;
                closeCorners = new[]
                {
                    ct.TransformPoint(new Vector3(-cw, -cw, 0f)),
                    ct.TransformPoint(new Vector3( cw, -cw, 0f)),
                    ct.TransformPoint(new Vector3(-cw,  cw, 0f)),
                    ct.TransformPoint(new Vector3( cw,  cw, 0f))
                };
            }

            if (_mainCamera.stereoEnabled)
            {
                bool leftOk = CheckEyePoints(
                    _mainCamera.GetStereoViewMatrix(Camera.StereoscopicEye.Left),
                    _mainCamera.GetStereoProjectionMatrix(Camera.StereoscopicEye.Left),
                    cardCorners, closeCorners, out bool leftCloseOk);
                bool rightOk = CheckEyePoints(
                    _mainCamera.GetStereoViewMatrix(Camera.StereoscopicEye.Right),
                    _mainCamera.GetStereoProjectionMatrix(Camera.StereoscopicEye.Right),
                    cardCorners, closeCorners, out bool rightCloseOk);
                closeBtnOk = leftCloseOk && rightCloseOk;
                return leftOk && rightOk;
            }
            return CheckEyePoints(
                _mainCamera.worldToCameraMatrix,
                _mainCamera.projectionMatrix,
                cardCorners, closeCorners, out closeBtnOk);
        }

        private static bool CheckEyePoints(Matrix4x4 view, Matrix4x4 proj, Vector3[] cardPts, Vector3[] closePts, out bool closeOk)
        {
            closeOk = true;
            Matrix4x4 vp = proj * view;
            const float maxNdc = 0.90f;

            for (int i = 0; i < cardPts.Length; i++)
            {
                if (!PointInNdcMargin(view, vp, cardPts[i], maxNdc)) return false;
            }
            if (closePts != null)
            {
                for (int i = 0; i < closePts.Length; i++)
                {
                    if (!PointInNdcMargin(view, vp, closePts[i], maxNdc))
                    {
                        closeOk = false;
                        return false;
                    }
                }
            }
            return true;
        }

        private static bool PointInNdcMargin(Matrix4x4 view, Matrix4x4 vp, Vector3 worldPt, float maxNdc)
        {
            Vector3 viewPt = view.MultiplyPoint(worldPt);
            if (viewPt.z >= -0.05f) return false;
            Vector4 clip = vp * new Vector4(worldPt.x, worldPt.y, worldPt.z, 1f);
            if (clip.w <= 0.0001f) return false;
            float ndcX = clip.x / clip.w;
            float ndcY = clip.y / clip.w;
            return Mathf.Abs(ndcX) <= maxNdc && Mathf.Abs(ndcY) <= maxNdc;
        }

        private void HandleCloseClicked()
        {
            Close();
        }

        private void ApplyCommentTextStyle(Text txt, Color color)
        {
            if (txt == null) return;
            SpatialFontUtility.ApplyChineseFont(txt);
            txt.color = color;
            EnsureCommentTextMaterial();
            if (_commentTextMat != null) txt.material = _commentTextMat;
        }

        private void EnsureCommentTextMaterial()
        {
            if (_commentTextMat != null) return;
            Material baseMat = Canvas.GetDefaultCanvasMaterial();
            if (baseMat != null)
            {
                _commentTextMat = new Material(baseMat);
                _commentTextMat.renderQueue = CommentTextRenderQueue;
            }
        }

        private void CancelPendingLoad()
        {
            if (_loadCts != null)
            {
                try { _loadCts.Cancel(); } catch { }
                try { _loadCts.Dispose(); } catch { }
                _loadCts = null;
            }
        }

        private void OnDestroy()
        {
            CancelPendingLoad();
            if (btnClose != null) btnClose.Clicked -= HandleCloseClicked;
            if (btnAction != null) btnAction.Clicked -= HandleActionClicked;
            if (_commentTextMat != null)
            {
                Destroy(_commentTextMat);
                _commentTextMat = null;
            }
            if (_expandBtnMat != null)
            {
                Destroy(_expandBtnMat);
                _expandBtnMat = null;
            }
        }
    }
}
