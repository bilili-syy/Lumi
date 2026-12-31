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
        private const int CommentTextRenderQueue = UiLayer.ModalText;
        private const float CanvasOversample = UiType.Oversample; // 0.0005 m per canvas unit
        private const float RowHorizontalInset = 34f; // R19: text sits inside a rounded row card
        private const float RowTopPad = 22f;
        private const float RowAuthorBodyGap = 8f;
        private const float RowBottomPad = 34f; // includes the 12px gap between cards
        private const float RowCardGap = 12f;
        private const float RowCardInset = 8f;
        private const float ExpandButtonWidth = 132f * CanvasOversample;
        private const float ExpandButtonHeight = 36f * CanvasOversample;
        private const float ExpandHitHeight = UiHit.MinH * 1000f * CanvasOversample;
        private const float ScrollStepCanvasPx = 180f; // ~90 mm per notch
        private const int CollapseGraphemeLimit = 56;
        private const int CollapseLineLimit = 3;
        private const int MaxLiveChatRows = 200;
        private const float LiveAutoScrollThresholdPx = 120f;
        private static readonly float[] CandidateYawOffsetsDeg = { 12f, 8f, 4f, 0f };

        private struct RowLayoutEntry
        {
            public string AuthorLine;
            public string DisplayBody;
            public bool Expandable;
            public bool Expanded;
            public float AuthorHeight;
            public float BodyHeight;
            public float TopY;
            public float RowHeight;
        }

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
            public int BoundCommentIndex = -1;
            public int BoundLayoutVersion = -1;
            public bool BoundExpanded;
        }

        [SerializeField] private GameObject drawerRoot;
        [SerializeField] private Text headerLabel;
        [SerializeField] private Text bodyLabel;
        [SerializeField] private Text footerLabel;
        [SerializeField] private SpatialGlassButton btnClose;
        [SerializeField] private SpatialGlassButton btnAction;

        private Camera _mainCamera;
        private PhotonVR.Rendering.SpatialScreenController _cachedScreen;
        private readonly List<CommentEntry> _comments = new List<CommentEntry>();
        private readonly HashSet<int> _expandedIndices = new HashSet<int>();
        private readonly List<RowLayoutEntry> _rowLayouts = new List<RowLayoutEntry>(64);
        private readonly List<RowVisual> _rowPool = new List<RowVisual>();
        private readonly List<int> _freePoolSlots = new List<int>(16);
        private readonly List<int> _shiftedExpandedScratch = new List<int>(16);
        private bool[] _visibleBound = Array.Empty<bool>();
        private int _layoutVersion;

        // Cached header/footer state to avoid per-scroll-pixel string allocations when unchanged.
        private bool _footerCacheValid;
        private bool _cachedFooterLive;
        private bool _cachedFooterScrolledUp;
        private int _cachedFooterFirst;
        private int _cachedFooterLast;
        private int _cachedFooterCount;
        private bool _cachedFooterScrollable;
        private long _cachedHeaderTotal = long.MinValue;
        private int _cachedHeaderCount = -1;
        private long _cachedHeaderViewers = -1;
        private bool _cachedHeaderLive;
        private bool _headerCacheValid;

        private RectTransform _viewportRect;
        private RectTransform _contentRect;
        private float _scrollPx, _targetScrollPx;
        internal RectTransform Viewport => _viewportRect;
        public bool IsViewportCollider(Collider col) => col != null && _viewportRect != null && col.transform.IsChildOf(_viewportRect);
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
            ApplyCommentTextStyle(headerLabel, UiColor.TextPrimary);
            ApplyCommentTextStyle(bodyLabel, UiColor.TextPrimary);
            ApplyCommentTextStyle(footerLabel, UiColor.TextSecondary);
            if (bodyLabel != null) bodyLabel.supportRichText = false;
            if (headerLabel != null) headerLabel.supportRichText = false;
            if (footerLabel != null) footerLabel.supportRichText = false;

            if (btnClose != null)
            {
                Text t = btnClose.GetComponentInChildren<Text>(true);
                ApplyCommentTextStyle(t, UiColor.TextPrimary);
                btnClose.Clicked += HandleCloseClicked;
            }
            if (btnAction != null)
            {
                Text t = btnAction.GetComponentInChildren<Text>(true);
                ApplyCommentTextStyle(t, UiColor.TextPrimary);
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

        private PhotonVR.Rendering.SpatialScreenController GetScreenController()
        {
            if (_cachedScreen == null)
            {
                _cachedScreen = FindFirstObjectByType<PhotonVR.Rendering.SpatialScreenController>();
            }
            return _cachedScreen;
        }

        private void TrackUserDrag()
        {
            if (_grab == null && drawerRoot != null) _grab = drawerRoot.GetComponentInChildren<SpatialWindowGrabBar>(true);
            if (_grab == null) return;
            bool dragging = _grab.IsDragging;
            if (_wasDragging && !dragging)
            {
                var screen = GetScreenController();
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
            var screen = GetScreenController();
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
            // R20: SDF text measures accurately once synced; one next-frame pass after row count changes
            // catches initial atlas/SDF metric sync without re-measuring on the same frame or for 4 consecutive frames.
            if (_comments.Count != _lastLaidOutCount) { _lastLaidOutCount = _comments.Count; _relayoutFrames = 1; }
            else if (_relayoutFrames > 0) { _relayoutFrames--; _layoutDirty = true; }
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
                    _scrollPx = _targetScrollPx = _maxScrollPx;
                    ApplyScrollAndVisibleRows();
                    if (_relayoutFrames <= 0) _liveScrollToBottomPending = false;
                    UpdateHeaderAndFooter();
                }
                else
                {
                    RebuildRowLayout(preserveScrollRatio: true);
                }
            }
            if (_scrollPx != _targetScrollPx)
            {
                _scrollPx = DampScroll(_scrollPx, _targetScrollPx, _maxScrollPx, Time.unscaledDeltaTime);
                ApplyScrollAndVisibleRows();
                UpdateHeaderAndFooter();
            }
        }

        private static float DampScroll(float current, float target, float maximum, float dt)
        {
            target = Mathf.Clamp(target, 0f, maximum);
            float next = Mathf.Lerp(Mathf.Clamp(current, 0f, maximum), target, 1f - Mathf.Exp(-18f * dt));
            return Mathf.Abs(next - target) < .1f ? target : next;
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
            _rowLayouts.Clear();
            // Reserve MaxLiveChatRows + 1 on _comments because AppendLiveMessage adds before evicting.
            if (_comments.Capacity < MaxLiveChatRows + 1) _comments.Capacity = MaxLiveChatRows + 1;
            if (_rowLayouts.Capacity < MaxLiveChatRows) _rowLayouts.Capacity = MaxLiveChatRows;
            _layoutVersion++;
            _headerCacheValid = false;
            _footerCacheValid = false;
            _totalCommentCount = -1;
            _nextCursor = "";
            _hasMore = false;
            _isLoading = false;
            _isLoadingMore = false;
            _errorMessage = null;
            _scrollPx = _targetScrollPx = 0f;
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
                _scrollPx = _targetScrollPx = _maxScrollPx;
                ApplyScrollAndVisibleRows();
            }
            UpdateHeaderAndFooter();
        }

        public void AppendLiveMessage(LiveChatMessage msg)
        {
            if (!_isLiveChatMode || msg == null || string.IsNullOrWhiteSpace(msg.Text)) return;

            bool wasNearBottom = _comments.Count == 0 || (_maxScrollPx - _targetScrollPx) <= LiveAutoScrollThresholdPx;
            _comments.Add(ToLiveCommentEntry(msg));

            int removed = 0;
            while (_comments.Count > MaxLiveChatRows)
            {
                _comments.RemoveAt(0);
                removed++;
            }
            if (removed > 0 && _expandedIndices.Count > 0)
            {
                _shiftedExpandedScratch.Clear();
                foreach (int idx in _expandedIndices)
                {
                    if (idx >= removed) _shiftedExpandedScratch.Add(idx - removed);
                }
                _expandedIndices.Clear();
                for (int i = 0; i < _shiftedExpandedScratch.Count; i++) _expandedIndices.Add(_shiftedExpandedScratch[i]);
            }

            if (!IsOpen)
            {
                _layoutDirty = true;
                return;
            }

            float removedHeight = 0f;
            if (!wasNearBottom && removed > 0)
            {
                for (int r = 0; r < removed && r < _rowLayouts.Count; r++) removedHeight += _rowLayouts[r].RowHeight;
            }

            HideStatusText();
            RebuildRowLayout(preserveScrollRatio: false);
            if (wasNearBottom)
            {
                _scrollPx = _targetScrollPx = _maxScrollPx;
                _liveScrollToBottomPending = true;
                ApplyScrollAndVisibleRows();
            }
            else if (removedHeight > 0f)
            {
                _scrollPx = Mathf.Clamp(_scrollPx - removedHeight, 0f, _maxScrollPx);
                _targetScrollPx = Mathf.Clamp(_targetScrollPx - removedHeight, 0f, _maxScrollPx);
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
            _rowLayouts.Clear();
            _layoutVersion++;
            _headerCacheValid = false;
            _footerCacheValid = false;
            _totalCommentCount = -1;
            _nextCursor = "";
            _hasMore = false;
            _isLoading = false;
            _isLoadingMore = false;
            _errorMessage = null;
            _scrollPx = _targetScrollPx = 0f;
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
            _rowLayouts.Clear();
            _layoutVersion++;
            _headerCacheValid = false;
            _footerCacheValid = false;
            _totalCommentCount = -1;
            _nextCursor = "";
            _hasMore = false;
            _errorMessage = null;
            _scrollPx = _targetScrollPx = 0f;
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
            ShowStatusText(UiStrings.LoadingComments);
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
                    _errorMessage = page != null && !string.IsNullOrEmpty(page.ErrorMessage) ? page.ErrorMessage : UiStrings.LoadCommentsFailed;
                    ShowStatusText(_errorMessage);
                    UpdateHeaderAndFooter();
                    return;
                }

                if (page.Items != null) _comments.AddRange(page.Items);
                _totalCommentCount = page.Total >= _comments.Count ? page.Total : -1;
                _nextCursor = page.NextCursor ?? "";
                _hasMore = page.HasMore && !string.IsNullOrEmpty(_nextCursor);
                _scrollPx = _targetScrollPx = 0f;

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
                    _errorMessage = UiStrings.LoadCommentsFailed;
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
                    _errorMessage = page != null && !string.IsNullOrEmpty(page.ErrorMessage) ? page.ErrorMessage : UiStrings.LoadMoreFailed;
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
                    _errorMessage = UiStrings.LoadMoreFailed;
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
            _targetScrollPx = Mathf.Clamp(_targetScrollPx + deltaRows * ScrollStepCanvasPx, 0f, _maxScrollPx);
            _liveScrollToBottomPending = false;
        }

        public void ScrollPixels(float deltaCanvasPx)
        {
            if (_comments.Count == 0) return;
            EnsureLayoutUpToDate();
            if (_maxScrollPx <= 0.5f) return;
            _scrollPx = _targetScrollPx = Mathf.Clamp(_scrollPx + deltaCanvasPx, 0f, _maxScrollPx);
            _liveScrollToBottomPending = false;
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

            if (!_viewportRect.TryGetComponent<BoxCollider>(out var viewportHit))
                viewportHit = _viewportRect.gameObject.AddComponent<BoxCollider>();
            Rect bounds = _viewportRect.rect;
            viewportHit.center = bounds.center;
            viewportHit.size = new Vector3(bounds.width, bounds.height, 2f);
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
            float targetRatio = prevRatio >= 0f ? Mathf.Clamp01(_targetScrollPx / _maxScrollPx) : -1f;
            float viewportW = Mathf.Max(200f, _viewportRect.rect.width);
            float viewportH = Mathf.Max(200f, _viewportRect.rect.height);
            float innerW = Mathf.Max(120f, viewportW - RowHorizontalInset * 2f);

            // Ensure pool has enough rows for measurement/display (at most _comments.Count).
            // Use row 0 as a lightweight scratch measurer when rows > pool or allocate lazily for visible window.
            EnsureRowPoolCount(Mathf.Min(_comments.Count, 12));
            RowVisual measurer = EnsureRowPoolCount(1);

            _rowLayouts.Clear();
            float cursorY = 0f;
            float scaleMult = Mathf.Clamp(SpatialCrispText.GlobalScaleMultiplier, 0.85f, 1.35f);
            int authorSize = UiType.WorldSize(UiType.Caption);
            int bodySize = UiType.WorldSize(UiType.Caption);

            for (int i = 0; i < _comments.Count; i++)
            {
                CommentEntry c = _comments[i];
                string authorLine = FormatAuthorLine(c);
                bool expandable = IsLongComment(c.Text);
                bool expanded = _expandedIndices.Contains(i);
                string displayBody = expandable && !expanded ? BuildCollapsedPreview(c.Text) : SanitizePlainBody(c.Text);

                float authorH = MeasureHeight(measurer.AuthorText, measurer.AuthorCrisp, authorLine, authorSize, innerW, scaleMult);
                float bodyH = MeasureHeight(measurer.BodyText, measurer.BodyCrisp, displayBody, bodySize, innerW, scaleMult);
                float expandH = expandable ? (ExpandHitHeight + 8f) : 0f;
                float rowH = RowTopPad + authorH + RowAuthorBodyGap + bodyH + expandH + RowBottomPad;

                _rowLayouts.Add(new RowLayoutEntry
                {
                    AuthorLine = authorLine,
                    DisplayBody = displayBody,
                    Expandable = expandable,
                    Expanded = expanded,
                    AuthorHeight = authorH,
                    BodyHeight = bodyH,
                    TopY = cursorY,
                    RowHeight = rowH
                });
                cursorY += rowH;
            }

            _layoutVersion++;
            _footerCacheValid = false;
            _totalContentPx = cursorY;
            _maxScrollPx = Mathf.Max(0f, _totalContentPx - viewportH);
            _contentRect.sizeDelta = new Vector2(0f, Mathf.Max(viewportH, _totalContentPx));

            if (prevRatio >= 0f) _scrollPx = Mathf.Clamp(prevRatio * _maxScrollPx, 0f, _maxScrollPx);
            else _scrollPx = Mathf.Clamp(_scrollPx, 0f, _maxScrollPx);
            _targetScrollPx = targetRatio >= 0f ? targetRatio * _maxScrollPx : Mathf.Clamp(_targetScrollPx, 0f, _maxScrollPx);

            ApplyScrollAndVisibleRows();
        }

        private void FindVisibleRange(float viewTop, float viewBot, out int firstVisible, out int lastVisible)
        {
            int count = _rowLayouts.Count;
            if (count == 0)
            {
                firstVisible = 0;
                lastVisible = -1;
                return;
            }

            // First row whose bottom > viewTop (binary search on monotonic TopY + RowHeight).
            int lo = 0, hi = count;
            while (lo < hi)
            {
                int mid = (lo + hi) >> 1;
                RowLayoutEntry e = _rowLayouts[mid];
                if (e.TopY + e.RowHeight <= viewTop) lo = mid + 1;
                else hi = mid;
            }
            firstVisible = lo;

            // Last row whose top < viewBot (binary search on monotonic TopY).
            lo = firstVisible;
            hi = count;
            while (lo < hi)
            {
                int mid = (lo + hi) >> 1;
                if (_rowLayouts[mid].TopY < viewBot) lo = mid + 1;
                else hi = mid;
            }
            lastVisible = lo - 1;
        }

        private void ApplyScrollAndVisibleRows()
        {
            if (_viewportRect == null || _contentRect == null) return;
            int count = _rowLayouts.Count;
            if (count == 0)
            {
                HideAllRows();
                return;
            }

            float viewportW = Mathf.Max(200f, _viewportRect.rect.width);
            float viewportH = Mathf.Max(200f, _viewportRect.rect.height);
            float innerW = Mathf.Max(120f, viewportW - RowHorizontalInset * 2f);
            int authorSize = UiType.WorldSize(UiType.Caption);
            int bodySize = UiType.WorldSize(UiType.Caption);

            _contentRect.anchoredPosition = new Vector2(0f, _scrollPx);

            FindVisibleRange(_scrollPx - 2f, _scrollPx + viewportH + 2f, out int firstVisible, out int lastVisible);
            int visibleCount = lastVisible >= firstVisible ? (lastVisible - firstVisible + 1) : 0;
            if (visibleCount == 0)
            {
                HideAllRows();
                return;
            }

            if (_visibleBound.Length < visibleCount)
            {
                _visibleBound = new bool[Mathf.NextPowerOfTwo(visibleCount)];
            }
            Array.Clear(_visibleBound, 0, visibleCount);
            _freePoolSlots.Clear();

            // Keep rows already bound to visible comments in place; defer deactivation of retired slots
            // until after newly visible rows claim recycled slots so active rows reused on the same scroll
            // frame do not churn SetActive(false -> true) / TextMeshProUGUI.OnEnable GC bursts.
            for (int p = 0; p < _rowPool.Count; p++)
            {
                RowVisual row = _rowPool[p];
                int idx = row.BoundCommentIndex;
                if (idx >= firstVisible && idx <= lastVisible && !_visibleBound[idx - firstVisible])
                {
                    _visibleBound[idx - firstVisible] = true;
                    RowLayoutEntry entry = _rowLayouts[idx];
                    if (!row.Root.activeSelf || row.BoundLayoutVersion != _layoutVersion || row.BoundExpanded != entry.Expanded)
                    {
                        BindRowVisual(row, idx, in entry, innerW, authorSize, bodySize);
                    }
                }
                else
                {
                    row.BoundCommentIndex = -1;
                    _freePoolSlots.Add(p);
                }
            }

            int freeCursor = 0;
            for (int i = firstVisible; i <= lastVisible; i++)
            {
                if (_visibleBound[i - firstVisible]) continue;
                RowVisual row = freeCursor < _freePoolSlots.Count
                    ? _rowPool[_freePoolSlots[freeCursor++]]
                    : EnsureRowAtIndex(_rowPool.Count);
                RowLayoutEntry entry = _rowLayouts[i];
                BindRowVisual(row, i, in entry, innerW, authorSize, bodySize);
            }

            for (int f = freeCursor; f < _freePoolSlots.Count; f++)
            {
                RowVisual unused = _rowPool[_freePoolSlots[f]];
                if (unused.Root.activeSelf) unused.Root.SetActive(false);
            }
        }

        private void BindRowVisual(
            RowVisual row, int commentIndex, in RowLayoutEntry entry, float innerW,
            int authorSize, int bodySize)
        {
            row.BoundCommentIndex = commentIndex;
            row.BoundLayoutVersion = _layoutVersion;
            row.BoundExpanded = entry.Expanded;
            if (!row.Root.activeSelf) row.Root.SetActive(true);
            row.Rect.anchoredPosition = new Vector2(0f, -entry.TopY);
            row.Rect.sizeDelta = new Vector2(0f, entry.RowHeight);

            float authorH = entry.AuthorHeight;
            row.AuthorRect.anchoredPosition = new Vector2(RowHorizontalInset, -RowTopPad);
            row.AuthorRect.sizeDelta = new Vector2(innerW, authorH + 4f);
            row.AuthorText.fontSize = authorSize;
            row.AuthorText.text = entry.AuthorLine;
            row.AuthorCrisp?.Sync(force: false);

            float bodyTop = RowTopPad + authorH + RowAuthorBodyGap;
            float bodyH = entry.BodyHeight;
            row.BodyRect.anchoredPosition = new Vector2(RowHorizontalInset, -bodyTop);
            row.BodyRect.sizeDelta = new Vector2(innerW, bodyH + 6f);
            row.BodyText.fontSize = bodySize;
            row.BodyText.text = entry.DisplayBody;
            row.BodyCrisp?.Sync(force: false);

            if (row.ExpandObj != null)
            {
                if (row.ExpandObj.activeSelf != entry.Expandable) row.ExpandObj.SetActive(entry.Expandable);
                if (entry.Expandable)
                {
                    float btnTop = bodyTop + bodyH + 6f;
                    row.ExpandRect.anchoredPosition = new Vector2(RowHorizontalInset + ExpandButtonWidth * .5f, -(btnTop + ExpandHitHeight * 0.5f));
                    row.ExpandLabel.SetCrispText(entry.Expanded ? "收起" : "展开全文");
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

            var author = MakeLabel("Author", UiType.WorldSize(UiType.Caption), UiColor.TextSecondary, out var authorRect, out var authorCrisp);
            var body = MakeLabel("Body", UiType.WorldSize(UiType.Caption), UiColor.TextPrimary, out var bodyRect, out var bodyCrisp);

            // Inline expand/collapse pill for long comments (> 3 lines)
            var expandObj = new GameObject("Btn_ExpandRow_" + index, typeof(RectTransform));
            expandObj.layer = layer;
            var expandRect = expandObj.GetComponent<RectTransform>();
            expandRect.SetParent(rect, false);
            expandRect.anchorMin = new Vector2(0f, 1f);
            expandRect.anchorMax = new Vector2(0f, 1f);
            expandRect.pivot = new Vector2(0.5f, 0.5f);
            expandRect.sizeDelta = new Vector2(ExpandButtonWidth, ExpandButtonHeight);

            var col = expandObj.AddComponent<BoxCollider>();
            col.size = new Vector3(ExpandButtonWidth, ExpandHitHeight, 30f);

            var visual = new GameObject("VisualRoot");
            visual.layer = layer;
            visual.transform.SetParent(expandObj.transform, false);

            var bg = GameObject.CreatePrimitive(PrimitiveType.Quad);
            bg.name = "ExpandBg";
            bg.layer = layer;
            bg.transform.SetParent(visual.transform, false);
            bg.transform.localPosition = new Vector3(0f, 0f, 2f);
            bg.transform.localScale = new Vector3(ExpandButtonWidth, ExpandButtonHeight, 1f);
            DestroyUnityObject(bg.GetComponent<Collider>());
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
            lblRect.sizeDelta = new Vector2(ExpandButtonWidth, ExpandButtonHeight);
            var expandLabel = lblObj.AddComponent<Text>();
            expandLabel.text = "展开全文";
            expandLabel.fontSize = UiType.WorldSize(UiType.Caption);
            expandLabel.alignment = TextAnchor.MiddleCenter;
            expandLabel.supportRichText = false;
            expandLabel.raycastTarget = false;
            ApplyCommentTextStyle(expandLabel, UiColor.TextPrimary);
            lblObj.AddComponent<SpatialCrispText>();

            var btn = expandObj.AddComponent<SpatialGlassButton>();
            btn.Configure(
                bgMr, expandLabel, "展开全文",
                UiButtonStyle.Secondary,
                aspectRatio: ExpandButtonWidth / ExpandButtonHeight,
                cornerRadius: UiRadius.Control,
                renderQueue: UiLayer.ModalControl,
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
                ExpandLabel = expandLabel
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
            _expandBtnMat.renderQueue = UiLayer.ModalControl;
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
            bodyLabel.SetCrispText(message);
        }

        private void HideStatusText()
        {
            if (bodyLabel == null) return;
            bodyLabel.text = "";
            bodyLabel.gameObject.SetActive(false);
        }

        private void UpdateHeaderAndFooter()
        {
            // Keep the single-line footer clear of the load-more button at caption size.
            const string compactHints = UiStrings.ScrollHint + UiStrings.Sep + "B 关闭";
            if (_isLiveChatMode)
            {
                if (headerLabel != null && (!_headerCacheValid || !_cachedHeaderLive || _cachedHeaderViewers != _liveViewerCount))
                {
                    _headerCacheValid = true;
                    _cachedHeaderLive = true;
                    _cachedHeaderViewers = _liveViewerCount;
                    headerLabel.SetCrispText(_liveViewerCount > 0
                        ? "直播聊天" + UiStrings.Sep + UiFormat.Count(_liveViewerCount) + "人"
                        : "直播聊天");
                }

                bool scrolledUp = _comments.Count > 0 && (_maxScrollPx - _scrollPx) > LiveAutoScrollThresholdPx;
                if (btnAction != null)
                {
                    if (btnAction.gameObject.activeSelf != scrolledUp) btnAction.gameObject.SetActive(scrolledUp);
                    if (scrolledUp)
                    {
                        btnAction.SetLabel("回到底部");
                        btnAction.Interactable = true;
                    }
                }

                if (footerLabel != null && (!_footerCacheValid || !_cachedFooterLive || _cachedFooterCount != _comments.Count || _cachedFooterScrolledUp != scrolledUp))
                {
                    _footerCacheValid = true;
                    _cachedFooterLive = true;
                    _cachedFooterCount = _comments.Count;
                    _cachedFooterScrolledUp = scrolledUp;
                    if (_comments.Count > 0)
                    {
                        string status = scrolledUp ? "暂停滚动" : "实时滚动";
                        footerLabel.SetCrispText($"{status}{UiStrings.Sep}{_comments.Count} 条{UiStrings.Sep}{compactHints}");
                    }
                    else
                    {
                        footerLabel.SetCrispText("实时聊天已连接" + UiStrings.Sep + UiStrings.CloseHint);
                    }
                }
                return;
            }

            if (headerLabel != null && (!_headerCacheValid || _cachedHeaderLive || _cachedHeaderCount != _comments.Count || _cachedHeaderTotal != _totalCommentCount))
            {
                _headerCacheValid = true;
                _cachedHeaderLive = false;
                _cachedHeaderCount = _comments.Count;
                _cachedHeaderTotal = _totalCommentCount;
                if (_totalCommentCount > 0 && _totalCommentCount > _comments.Count)
                {
                    headerLabel.SetCrispText($"评论（{_comments.Count} / {_totalCommentCount}）");
                }
                else if (_comments.Count > 0)
                {
                    headerLabel.SetCrispText($"评论（{_comments.Count}）");
                }
                else
                {
                    headerLabel.SetCrispText("评论");
                }
            }

            if (btnAction != null)
            {
                bool showRetry = !_isLoading && !_isLoadingMore && !string.IsNullOrEmpty(_errorMessage);
                bool showMore = !showRetry && !_isLoading && _hasMore && _comments.Count > 0;
                bool showAction = showRetry || showMore;
                if (btnAction.gameObject.activeSelf != showAction) btnAction.gameObject.SetActive(showAction);
                if (showRetry)
                {
                    btnAction.SetLabel(_comments.Count > 0 ? "重试加载更多" : UiStrings.Retry);
                    btnAction.Interactable = true;
                }
                else if (showMore)
                {
                    btnAction.SetLabel(_isLoadingMore ? UiStrings.Loading : "加载更多评论");
                    btnAction.Interactable = !_isLoadingMore;
                }
            }

            if (footerLabel != null)
            {
                int first = 0;
                int last = -1;
                bool scrollable = _maxScrollPx > 1f;
                if (_comments.Count > 0 && _rowLayouts.Count == _comments.Count && _viewportRect != null)
                {
                    float viewTop = _scrollPx;
                    float viewBot = _scrollPx + Mathf.Max(1f, _viewportRect.rect.height);
                    FindVisibleRange(viewTop + 4f, viewBot - 4f, out int fIdx, out int lIdx);
                    if (lIdx >= fIdx)
                    {
                        first = fIdx + 1;
                        last = lIdx + 1;
                    }
                }

                if (_footerCacheValid && !_cachedFooterLive &&
                    _cachedFooterFirst == first && _cachedFooterLast == last &&
                    _cachedFooterCount == _comments.Count && _cachedFooterScrollable == scrollable)
                {
                    return;
                }

                _footerCacheValid = true;
                _cachedFooterLive = false;
                _cachedFooterFirst = first;
                _cachedFooterLast = last;
                _cachedFooterCount = _comments.Count;
                _cachedFooterScrollable = scrollable;

                if (last >= first && first > 0)
                {
                    string range = scrollable ? $"{first}–{last}/{_comments.Count} 条" : $"共 {_comments.Count} 条";
                    footerLabel.SetCrispText(range + UiStrings.Sep + compactHints);
                    return;
                }
                footerLabel.SetCrispText(UiStrings.ScrollHint + UiStrings.Sep + UiStrings.CloseHint);
            }
        }

        private void HandleActionClicked()
        {
            if (_isLiveChatMode)
            {
                _scrollPx = _targetScrollPx = _maxScrollPx;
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
            return c.LikeCount > 0 ? author + UiStrings.Sep + UiFormat.Count(c.LikeCount) : author;
        }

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
            ModalPlacement.PlaceInFov(_mainCamera, drawerRoot.transform, btnClose != null ? btnClose.transform : null,
                CardDistanceMeters, CardWidthMeters, CardHeightMeters, CandidateYawOffsetsDeg,
                out chosenYawDeg, out relAngleDeg, out bothEyesInMargin, out closeBtnVisible);
        }

        // R20: like Photon, the comment card belongs to the player: it always stands upright beside the
        // video's right edge, as tall as the video, and follows the video while open. No FOV fallback.
        private bool TryDockBesideScreen(Vector3 eyePos, out float chosenYawDeg, out float relAngleDeg, out bool bothEyesInMargin, out bool closeBtnVisible)
        {
            chosenYawDeg = 0f; relAngleDeg = 0f; bothEyesInMargin = true; closeBtnVisible = true;
            var screen = GetScreenController();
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

        private static void DestroyUnityObject(UnityEngine.Object obj)
        {
            if (obj == null) return;
            if (Application.isPlaying) Destroy(obj);
            else DestroyImmediate(obj);
        }

        private void OnDestroy()
        {
            CancelPendingLoad();
            if (btnClose != null) btnClose.Clicked -= HandleCloseClicked;
            if (btnAction != null) btnAction.Clicked -= HandleActionClicked;
            if (_commentTextMat != null)
            {
                DestroyUnityObject(_commentTextMat);
                _commentTextMat = null;
            }
            if (_expandBtnMat != null)
            {
                DestroyUnityObject(_expandBtnMat);
                _expandBtnMat = null;
            }
        }
    }
}
