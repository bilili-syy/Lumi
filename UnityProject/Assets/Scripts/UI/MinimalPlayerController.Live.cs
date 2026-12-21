using System;
using System.Threading;
using System.Threading.Tasks;
using PhotonVR.Core;
using PhotonVR.Sources;
using UnityEngine;
using UnityEngine.UI;

namespace PhotonVR.UI
{
    public sealed partial class MinimalPlayerController
    {
        private const int MaxLiveQualityTabs = 5;
        private const float LiveBadgeWidth = 0.220f;
        private const float LiveBadgeGap = 0.022f;
        private const float LiveQualityTabPitch = 0.110f;
        private const float LiveQualityBarPadding = 0.016f;
        private const float LiveQualityBarHeight = 0.052f;
        private static readonly int PropLiveBarAspectRatio = Shader.PropertyToID("_AspectRatio");
        private static readonly Color LiveQualityTabActiveText = new Color(1.00f, 1.00f, 1.00f, 1.00f);
        private static readonly Color LiveQualityTabInactiveText = new Color(0.80f, 0.85f, 0.92f, 0.94f);

        [Header("Live Streaming Controls")]
        [SerializeField] private SpatialGlassButton btnLive;
        [SerializeField] private GameObject liveHudRoot;
        [SerializeField] private Text liveStatusLabel;
        [SerializeField] private Transform liveBadgePlate;
        [SerializeField] private Transform liveQualityBarPlate;
        [SerializeField] private SpatialGlassButton[] liveQualityTabs;
        [SerializeField] private SpatialGlassButton btnLiveQuality;

        private DouyinLiveMediaSource _liveSource;
        private LiveChatBuffer _liveChatBuffer;
        private string _activeLiveChatRoomId = "";
        private string _lastLiveBadgeText = "";
        private string _lastLiveQualityLabel = "";
        private readonly string[] _liveQualityTabKeys = new string[MaxLiveQualityTabs];
        private int _lastLiveQualityTabCount = -1;
        private Material _liveQualityBarMatInstance;
        private MeshRenderer _liveQualityBarRenderer;
        private Transform _liveStatusLabelTransform;
        private bool _liveQualityTabsBound;

        internal DouyinLiveMediaSource LiveSource => _liveSource;
        internal bool IsPlayingLive => _session?.CommittedItem?.IsLive == true;

        public void WireLiveControls(
            SpatialGlassButton liveTabButton,
            GameObject hudRoot,
            Text statusBadgeLabel,
            SpatialGlassButton qualityButton = null)
        {
            btnLive = liveTabButton;
            liveHudRoot = hudRoot;
            liveStatusLabel = statusBadgeLabel;
            btnLiveQuality = qualityButton;
            ResolveLiveHudHierarchy();
        }

        public void WireLiveControls(
            SpatialGlassButton liveTabButton,
            GameObject hudRoot,
            Text statusBadgeLabel,
            Transform badgePlate,
            Transform qualityBarPlate,
            SpatialGlassButton[] qualityTabs,
            SpatialGlassButton qualityButton = null)
        {
            btnLive = liveTabButton;
            liveHudRoot = hudRoot;
            liveStatusLabel = statusBadgeLabel;
            liveBadgePlate = badgePlate;
            liveQualityBarPlate = qualityBarPlate;
            liveQualityTabs = qualityTabs;
            btnLiveQuality = qualityButton;
        }

        private void ResolveLiveHudHierarchy()
        {
            if (liveHudRoot != null)
            {
                Transform root = liveHudRoot.transform;
                if (liveBadgePlate == null)
                {
                    liveBadgePlate = root.Find("LiveBadgePlate");
                }
                if (liveQualityBarPlate == null)
                {
                    liveQualityBarPlate = root.Find("LiveQualityBarPlate");
                }
                if (liveQualityTabs == null || liveQualityTabs.Length == 0)
                {
                    var found = new SpatialGlassButton[MaxLiveQualityTabs];
                    int foundCount = 0;
                    for (int i = 0; i < MaxLiveQualityTabs; i++)
                    {
                        Transform tabTf = root.Find("Btn_LiveQualityTab" + i);
                        if (tabTf == null && liveQualityBarPlate != null)
                        {
                            tabTf = liveQualityBarPlate.Find("Btn_LiveQualityTab" + i);
                        }
                        if (tabTf != null)
                        {
                            var btn = tabTf.GetComponent<SpatialGlassButton>();
                            if (btn != null)
                            {
                                found[i] = btn;
                                foundCount++;
                            }
                        }
                    }
                    if (foundCount > 0)
                    {
                        liveQualityTabs = found;
                    }
                }
            }

            if (liveQualityBarPlate != null && _liveQualityBarRenderer == null)
            {
                _liveQualityBarRenderer = liveQualityBarPlate.GetComponent<MeshRenderer>();
            }
            if (liveStatusLabel != null && _liveStatusLabelTransform == null)
            {
                Transform parent = liveStatusLabel.transform.parent;
                _liveStatusLabelTransform = (parent != null && (liveHudRoot == null || parent != liveHudRoot.transform))
                    ? parent
                    : liveStatusLabel.transform;
            }
        }

        private void InitializeLiveSystem()
        {
            _liveChatBuffer = new LiveChatBuffer();
            _liveSource = new DouyinLiveMediaSource();
            _liveSource.LiveChatReceived += OnLiveChatReceived;
            ResolveLiveHudHierarchy();
            if (videoBackend != null)
            {
                videoBackend.LiveRoomResolverWithCancel = ResolveLiveRoomForBackendAsync;
            }
            if (liveHudRoot != null) liveHudRoot.SetActive(false);
        }

        private async Task<MediaItem> ResolveLiveRoomForBackendAsync(MediaItem item, CancellationToken ct)
        {
            if (_liveSource == null || item == null || string.IsNullOrEmpty(item.LiveWebRid))
            {
                return null;
            }
            MediaItem resolved = await _liveSource.ResolveLiveRoomAsync(item.LiveWebRid, ct);
            if (resolved != null && !string.IsNullOrEmpty(resolved.LiveRoomId))
            {
                _liveSource.SetActiveLiveRoomId(resolved.LiveRoomId);
            }
            return resolved;
        }

        private void BindLiveButtons()
        {
            ResolveLiveHudHierarchy();
            SpatialFontUtility.ApplyChineseFont(liveStatusLabel);
            if (btnLive != null) btnLive.Clicked += () => RequestLiveChannel(LiveFeedMode.Recommend);
            if (liveQualityTabs != null && liveQualityTabs.Length > 0 && !_liveQualityTabsBound)
            {
                _liveQualityTabsBound = true;
                for (int i = 0; i < liveQualityTabs.Length; i++)
                {
                    SpatialGlassButton tab = liveQualityTabs[i];
                    if (tab == null) continue;
                    int capturedIndex = i;
                    tab.Clicked += () => OnLiveQualityTabClicked(capturedIndex);
                }
            }
            if (btnLiveQuality != null) btnLiveQuality.Clicked += CycleLiveQuality;
        }

        private void DisposeLiveSystem()
        {
            StopLiveChatSession(clearRoomFilter: true);
            if (_liveQualityBarMatInstance != null)
            {
                Destroy(_liveQualityBarMatInstance);
                _liveQualityBarMatInstance = null;
            }
            if (videoBackend != null)
            {
                videoBackend.LiveRoomResolverWithCancel = null;
            }
            if (_liveSource != null)
            {
                _liveSource.LiveChatReceived -= OnLiveChatReceived;
            }
        }

        internal async void RequestLiveChannel(LiveFeedMode mode = LiveFeedMode.Recommend)
        {
            if (_session == null || _channelGuard == null || _liveSource == null || !_liveSource.IsAvailable)
            {
                ShowToast("当前构建未启用直播频道");
                return;
            }

            int liveTabIdx = GetChannelTabIndex("live");
            bool requiresLogin = mode == LiveFeedMode.Following && !_liveSource.IsMockMode;
            bool loggedIn = !requiresLogin || (_douyinSource != null && _douyinSource.GetCachedLoggedIn(forceRefresh: true));
            bool isLiveActive = _session.ActiveSource == _liveSource;
            bool hasValidSession = isLiveActive && _session.State != PlaybackState.Error && _session.QueueCount > 0;
            bool switchingMode = isLiveActive && _liveSource.Mode != mode;

            if (_telemetry != null) _telemetry.Record(TelemetryStage.TabClicked, liveTabIdx, 0, 0.0);

            if (requiresLogin && !loggedIn)
            {
                _channelGuard.CancelPendingCandidate();
                ShowToast("登录后可查看关注直播");
                if (tabIndicator != null) tabIndicator.RevertToCommitted();
                return;
            }

            if (hasValidSession && !switchingMode)
            {
                _channelGuard.CancelPendingCandidate();
                if (tabIndicator != null) tabIndicator.SetCommittedChannel(liveTabIdx, immediate: false);
                return;
            }

            if (tabIndicator != null) tabIndicator.SetCandidateTarget(liveTabIdx, isLoading: true);

            ChannelSwitchOutcome outcome = await _channelGuard.RequestChannelSwitchAsync(
                targetKey: "live",
                currentActiveKey: GetActiveChannelKey(),
                currentHasValidSession: _session.State != PlaybackState.Error && _session.QueueCount > 0,
                requiresLogin: requiresLogin,
                isBridgeAvailable: _liveSource.IsAvailable,
                isLoggedIn: loggedIn,
                forceExplicitReload: switchingMode,
                fetchCandidateFirstPage: ct => _liveSource.FetchRoomsPageAsync(mode, "", 12, ct),
                commitCandidatePage: page =>
                {
                    SaveActiveChannelSnapshot();
                    _localSelection = false;
                    _liveSource.SetMode(mode, resetPagination: false);
                    _session.CommitPrefetchedSource(_liveSource, page, 0, autoAdvance: false, transitionDirection: +1);
                    if (tabIndicator != null) tabIndicator.SetCommittedChannel(liveTabIdx, immediate: false);
                    RefreshHudState(forceSync: true);
                },
                showToast: ShowToast);

            if (outcome == ChannelSwitchOutcome.CandidateFailedPreservedCurrent ||
                outcome == ChannelSwitchOutcome.BlockedNeedLogin ||
                outcome == ChannelSwitchOutcome.BlockedServiceUnavailable)
            {
                if (tabIndicator != null && !_channelGuard.HasPendingCandidate)
                {
                    tabIndicator.RevertToCommitted();
                }
            }
            RefreshHudState();
        }

        internal void PlaySelectedLive(LiveFeedMode mode, MediaPageResult page, int index)
        {
            if (_session == null || _liveSource == null || page == null || page.Items == null ||
                index < 0 || index >= page.Items.Count)
            {
                return;
            }

            _channelGuard?.CancelPendingCandidate();
            SaveActiveChannelSnapshot();
            _localSelection = false;
            _liveSource.SetMode(mode, resetPagination: false);
            ExitLibrary();
            _session.CommitPrefetchedSource(_liveSource, page, index, autoAdvance: false, transitionDirection: +1);
            if (tabIndicator != null) tabIndicator.SetCommittedChannel(GetChannelTabIndex("live"), immediate: false);
            RefreshHudState(forceSync: true);
        }

        internal void SwitchLiveQuality(string qualityKey)
        {
            if (!IsPlayingLive || _liveSource == null || _session == null || string.IsNullOrEmpty(qualityKey))
            {
                return;
            }
            if (_session.State == PlaybackState.Preparing && _session.PendingItem != null && _session.PendingItem != _session.CommittedItem)
            {
                return;
            }

            MediaItem item = _session.CommittedItem;
            if (string.Equals(item.ActiveQualityKey, qualityKey, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            if (_liveSource.TrySwitchQuality(item, qualityKey, out string newUrl) && !string.IsNullOrEmpty(newUrl))
            {
                UnbindActiveLiveDirectSurface("live_quality_switch");
                if (_session.SwitchCurrentQuality(qualityKey, newUrl))
                {
                    NotifyDisplaySwitchStarted(_session.CurrentSwitchSeq, isLive: true);
                    string label = FindLiveQualityLabel(item, qualityKey);
                    ShowToast("已切换画质：" + label);
                    RefreshLiveHudVisuals(force: true);
                    return;
                }
            }
            ShowToast("该画质暂不可用");
            RefreshLiveHudVisuals(force: true);
        }

        private void OnLiveQualityTabClicked(int tabIndex)
        {
            if (!IsPlayingLive || tabIndex < 0 || tabIndex >= _liveQualityTabKeys.Length) return;
            if (_session.State == PlaybackState.Preparing && _session.PendingItem != null && _session.PendingItem != _session.CommittedItem) return;
            WakeHud("live_quality");
            string targetKey = _liveQualityTabKeys[tabIndex];
            if (string.IsNullOrEmpty(targetKey)) return;

            MediaItem item = _session.CommittedItem;
            if (item == null || string.Equals(item.ActiveQualityKey, targetKey, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            SetActiveLiveQualityTabVisual(tabIndex);
            SwitchLiveQuality(targetKey);
        }

        private void SetActiveLiveQualityTabVisual(int activeTabIndex)
        {
            if (liveQualityTabs == null) return;
            for (int i = 0; i < liveQualityTabs.Length; i++)
            {
                SpatialGlassButton tab = liveQualityTabs[i];
                if (tab == null || !tab.gameObject.activeSelf) continue;
                bool active = i == activeTabIndex;
                tab.IsActive = active;
                tab.SetLabelColor(active ? LiveQualityTabActiveText : LiveQualityTabInactiveText);
            }
        }

        private void CycleLiveQuality()
        {
            if (!IsPlayingLive) return;
            if (_session.State == PlaybackState.Preparing && _session.PendingItem != null && _session.PendingItem != _session.CommittedItem) return;
            WakeHud("live_quality");
            MediaItem item = _session.CommittedItem;
            var opts = item.QualityOptions;
            if (opts == null || opts.Count <= 1)
            {
                ShowToast("当前直播间仅支持单一画质");
                return;
            }

            int currentIdx = -1;
            for (int i = 0; i < opts.Count; i++)
            {
                if (opts[i] != null && string.Equals(opts[i].Key, item.ActiveQualityKey, StringComparison.OrdinalIgnoreCase))
                {
                    currentIdx = i;
                    break;
                }
            }

            int nextIdx = (currentIdx + 1) % opts.Count;
            if (opts[nextIdx] != null && !string.IsNullOrEmpty(opts[nextIdx].Key))
            {
                SwitchLiveQuality(opts[nextIdx].Key);
            }
        }

        private static string FindLiveQualityLabel(MediaItem item, string qualityKey)
        {
            if (item?.QualityOptions != null)
            {
                for (int i = 0; i < item.QualityOptions.Count; i++)
                {
                    var opt = item.QualityOptions[i];
                    if (opt != null && string.Equals(opt.Key, qualityKey, StringComparison.OrdinalIgnoreCase))
                    {
                        return string.IsNullOrEmpty(opt.Label) ? opt.Key : opt.Label;
                    }
                }
            }
            return string.IsNullOrEmpty(qualityKey) ? "画质" : qualityKey;
        }

        private bool IsSameActiveLiveRoom(MediaItem item)
        {
            return item != null
                && item.IsLive
                && !string.IsNullOrEmpty(item.LiveRoomId)
                && string.Equals(_activeLiveChatRoomId, item.LiveRoomId, StringComparison.Ordinal);
        }

        private void StartLiveChatForItem(MediaItem item)
        {
            if (item == null || !item.IsLive || _liveSource == null)
            {
                StopLiveChatSession(clearRoomFilter: false);
                return;
            }

            if (IsSameActiveLiveRoom(item))
            {
                // Same room already active on chat (e.g. quality switch): preserve chat history & danmaku WebSocket.
                if (danmakuLayer != null)
                {
                    danmakuLayer.SetLiveMode(true);
                }
                if (commentDrawer != null && commentDrawer.IsOpen && commentDrawer.IsLiveChatMode)
                {
                    commentDrawer.UpdateLiveViewerCount(item.ViewerCount);
                }
                RefreshLiveHudVisuals(force: true);
                return;
            }

            StopLiveChatSession(clearRoomFilter: false);
            _activeLiveChatRoomId = item.LiveRoomId ?? "";
            _liveChatBuffer?.Clear();
            _liveSource.SetActiveLiveRoomId(_activeLiveChatRoomId);
            _liveSource.StartLiveChat(item.LiveRoomId ?? "", item.LiveWebRid ?? "");

            if (danmakuLayer != null)
            {
                danmakuLayer.SetLiveMode(true);
            }

            if (commentDrawer != null && commentDrawer.IsOpen)
            {
                commentDrawer.OpenForLiveChat(
                    item.Title,
                    item.ViewerCount,
                    _liveChatBuffer != null ? _liveChatBuffer.Messages : null,
                    OnCommentDrawerClosed);
            }
        }

        private void StopLiveChatSession(bool clearRoomFilter = true)
        {
            _activeLiveChatRoomId = "";
            _liveChatBuffer?.Clear();
            if (_liveSource != null)
            {
                _liveSource.StopLiveChat();
                if (clearRoomFilter) _liveSource.SetActiveLiveRoomId("");
            }
            if (danmakuLayer != null)
            {
                danmakuLayer.SetLiveMode(false);
            }
        }

        private void OnLiveChatReceived(LiveChatMessage msg)
        {
            if (!IsPlayingLive || msg == null) return;
            if (!string.IsNullOrEmpty(msg.RoomId) && !string.IsNullOrEmpty(_activeLiveChatRoomId) &&
                !string.Equals(msg.RoomId, _activeLiveChatRoomId, StringComparison.Ordinal))
            {
                return;
            }

            if (_liveChatBuffer == null || !_liveChatBuffer.Push(msg, Time.unscaledTimeAsDouble))
            {
                return;
            }

            if (commentDrawer != null && commentDrawer.IsOpen && commentDrawer.IsLiveChatMode && _liveChatBuffer.Messages.Count > 0)
            {
                commentDrawer.AppendLiveMessage(_liveChatBuffer.Messages[_liveChatBuffer.Messages.Count - 1]);
            }
        }

        private void TickLivePlayback()
        {
            if (!IsPlayingLive) return;

            double wallNow = Time.unscaledTimeAsDouble;
            _liveSource?.Tick(wallNow);

            if (danmakuLayer != null)
            {
                if (_liveChatBuffer != null)
                {
                    while (_liveChatBuffer.TryDequeueDanmaku(out LiveChatMessage dm))
                    {
                        if (danmakuLayer.DanmakuEnabled && !_manualImmersiveActive)
                        {
                            danmakuLayer.PushRealtime(dm.Text, isPersonal: false);
                        }
                    }
                }
                if (screenController == null || !screenController.IsTransitionActive)
                {
                    danmakuLayer.TickRealtime(wallNow);
                }
            }
        }

        private void OnDanmakuButtonClicked()
        {
            if (!IsPlayingLive)
            {
                ToggleDanmaku();
                return;
            }
            if (danmakuLayer == null) return;
            if (_manualImmersiveActive) { ShowToast("沉浸观看时隐藏弹幕"); return; }
            _danmakuWanted = !_danmakuWanted;
            PlayerPrefs.SetInt(DanmakuPrefs + "enabled", _danmakuWanted ? 1 : 0);
            danmakuLayer.DanmakuEnabled = _danmakuWanted;
            danmakuLayer.SetLiveMode(true);
            ApplyFoveatedRenderingForHud(hudVisibility == null || !hudVisibility.IsHidden);
            if (danmakuPanel == null || !danmakuPanel.isActiveAndEnabled)
            {
                ShowToast(_danmakuWanted ? "直播弹幕已开启" : "直播弹幕已关闭");
            }
            RefreshHudState();
            UpdateDanmakuPanel();
        }

        private void RefreshLiveHudVisuals(bool force = false)
        {
            MediaItem item = GetHudDisplayItem();
            bool live = item != null && item.IsLive;
            if (seekBar != null)
            {
                if (live && seekBar.IsScrubbing) seekBar.CancelScrubDrag();
                if (seekBar.gameObject.activeSelf == live)
                {
                    seekBar.gameObject.SetActive(!live);
                }
            }

            if (liveHudRoot != null && liveHudRoot.activeSelf != live)
            {
                liveHudRoot.SetActive(live);
            }

            if (!live)
            {
                _lastLiveBadgeText = "";
                _lastLiveQualityLabel = "";
                _lastLiveQualityTabCount = -1;
                for (int i = 0; i < _liveQualityTabKeys.Length; i++)
                {
                    _liveQualityTabKeys[i] = "";
                }
                return;
            }

            ResolveLiveHudHierarchy();

            string badgeText = item.ViewerCount > 0
                ? "LIVE · " + CompactCount(item.ViewerCount) + "人"
                : "LIVE · 直播中";
            if (liveStatusLabel != null && (force || !string.Equals(_lastLiveBadgeText, badgeText, StringComparison.Ordinal)))
            {
                _lastLiveBadgeText = badgeText;
                liveStatusLabel.text = badgeText;
                liveStatusLabel.GetComponent<SpatialCrispText>()?.Sync(force: false);
            }

            if (commentDrawer != null && commentDrawer.IsOpen && commentDrawer.IsLiveChatMode)
            {
                commentDrawer.UpdateLiveViewerCount(item.ViewerCount);
            }

            if (liveQualityTabs != null && liveQualityTabs.Length > 0)
            {
                RefreshLiveQualityTabBar(item, force);
            }
            else if (btnLiveQuality != null)
            {
                bool hasQualities = item.QualityOptions != null && item.QualityOptions.Count > 0;
                if (btnLiveQuality.gameObject.activeSelf != hasQualities)
                {
                    btnLiveQuality.gameObject.SetActive(hasQualities);
                }
                if (hasQualities)
                {
                    string qLabel = FindLiveQualityLabel(item, item.ActiveQualityKey);
                    if (force || !string.Equals(_lastLiveQualityLabel, qLabel, StringComparison.Ordinal))
                    {
                        _lastLiveQualityLabel = qLabel;
                        btnLiveQuality.SetLabel(qLabel);
                    }
                    btnLiveQuality.Interactable = item.QualityOptions.Count > 1;
                }
            }
        }

        private void RefreshLiveQualityTabBar(MediaItem item, bool force)
        {
            int maxTabs = Mathf.Min(liveQualityTabs.Length, _liveQualityTabKeys.Length);
            var options = item?.QualityOptions;
            string activeKey = item?.ActiveQualityKey ?? "";
            int visibleCount = 0;

            if (options != null)
            {
                for (int i = 0; i < options.Count && visibleCount < maxTabs; i++)
                {
                    LiveQualityOption opt = options[i];
                    if (opt == null || string.IsNullOrEmpty(opt.Key)) continue;

                    SpatialGlassButton tab = liveQualityTabs[visibleCount];
                    if (tab == null) continue;

                    _liveQualityTabKeys[visibleCount] = opt.Key;
                    string label = !string.IsNullOrEmpty(opt.Label) ? opt.Label : opt.Key;
                    if (!tab.gameObject.activeSelf) tab.gameObject.SetActive(true);
                    tab.Interactable = true;
                    tab.SetLabel(label);

                    bool isActive = !string.IsNullOrEmpty(activeKey)
                        ? string.Equals(opt.Key, activeKey, StringComparison.OrdinalIgnoreCase)
                        : (visibleCount == 0);
                    tab.IsActive = isActive;
                    tab.SetLabelColor(isActive ? LiveQualityTabActiveText : LiveQualityTabInactiveText);
                    visibleCount++;
                }
            }

            for (int i = visibleCount; i < liveQualityTabs.Length; i++)
            {
                if (i < _liveQualityTabKeys.Length) _liveQualityTabKeys[i] = "";
                SpatialGlassButton tab = liveQualityTabs[i];
                if (tab == null) continue;
                tab.IsActive = false;
                if (tab.gameObject.activeSelf) tab.gameObject.SetActive(false);
            }

            if (force || _lastLiveQualityTabCount != visibleCount)
            {
                _lastLiveQualityTabCount = visibleCount;
                LayoutLiveQualityHud(visibleCount);
            }
        }

        private void LayoutLiveQualityHud(int visibleTabCount)
        {
            if (visibleTabCount <= 0)
            {
                if (liveQualityBarPlate != null && liveQualityBarPlate.gameObject.activeSelf)
                {
                    liveQualityBarPlate.gameObject.SetActive(false);
                }
                SetLiveBadgeCenterX(0f);
                return;
            }

            float barW = visibleTabCount * LiveQualityTabPitch + LiveQualityBarPadding;
            float totalW = LiveBadgeWidth + LiveBadgeGap + barW;
            float badgeCenterX = -totalW * 0.5f + LiveBadgeWidth * 0.5f;
            float barCenterX = totalW * 0.5f - barW * 0.5f;

            SetLiveBadgeCenterX(badgeCenterX);

            if (liveQualityBarPlate != null)
            {
                if (!liveQualityBarPlate.gameObject.activeSelf)
                {
                    liveQualityBarPlate.gameObject.SetActive(true);
                }
                Vector3 barPos = liveQualityBarPlate.localPosition;
                liveQualityBarPlate.localPosition = new Vector3(barCenterX, barPos.y, barPos.z);
                liveQualityBarPlate.localScale = new Vector3(barW, LiveQualityBarHeight, 1f);

                if (_liveQualityBarRenderer == null)
                {
                    _liveQualityBarRenderer = liveQualityBarPlate.GetComponent<MeshRenderer>();
                }
                if (_liveQualityBarMatInstance == null && _liveQualityBarRenderer != null && _liveQualityBarRenderer.sharedMaterial != null)
                {
                    _liveQualityBarMatInstance = new Material(_liveQualityBarRenderer.sharedMaterial);
                    _liveQualityBarRenderer.sharedMaterial = _liveQualityBarMatInstance;
                }
                if (_liveQualityBarMatInstance != null && _liveQualityBarMatInstance.HasProperty(PropLiveBarAspectRatio))
                {
                    _liveQualityBarMatInstance.SetFloat(PropLiveBarAspectRatio, barW / LiveQualityBarHeight);
                }
            }

            if (liveQualityTabs != null)
            {
                float halfSpan = (visibleTabCount - 1) * 0.5f;
                for (int i = 0; i < visibleTabCount && i < liveQualityTabs.Length; i++)
                {
                    SpatialGlassButton tab = liveQualityTabs[i];
                    if (tab == null) continue;
                    Vector3 tp = tab.transform.localPosition;
                    float tabX = barCenterX + (i - halfSpan) * LiveQualityTabPitch;
                    tab.transform.localPosition = new Vector3(tabX, tp.y, tp.z);
                }
            }
        }

        private void SetLiveBadgeCenterX(float centerX)
        {
            if (liveBadgePlate != null)
            {
                Vector3 bp = liveBadgePlate.localPosition;
                liveBadgePlate.localPosition = new Vector3(centerX, bp.y, bp.z);
            }
            if (_liveStatusLabelTransform != null)
            {
                Vector3 lp = _liveStatusLabelTransform.localPosition;
                _liveStatusLabelTransform.localPosition = new Vector3(centerX, lp.y, lp.z);
            }
        }

        private void OnDisable()
        {
            StopLiveChatSession(clearRoomFilter: true);
        }
    }
}
