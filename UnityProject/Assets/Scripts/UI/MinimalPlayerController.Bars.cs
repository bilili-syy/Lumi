using PhotonVR.Core;
using PhotonVR.Sources;
using UnityEngine;
using UnityEngine.UI;

namespace PhotonVR.UI
{
    public sealed partial class MinimalPlayerController
    {
        [SerializeField] private SpatialGlassButton home, search, profile, brightness, brightnessReset, creator, dismissChannels;
        [SerializeField] private Text authorName, likeCount, replyCount, brightnessLabel;
        [SerializeField] private PlayerQueuePanel queuePanel;
        [SerializeField] private SpatialSeekBar lightSlider;
        [SerializeField] private PlayerAvatar authorAvatar;
        private MediaItem _displayedMetadata;
        private long _likes;
        private bool _lastLike;
        private GameObject _openTools;
        private float _committedBrightness = 1.0f;

        public void WirePlayerBars(SpatialGlassButton homeButton, SpatialGlassButton searchButton,
            SpatialGlassButton profileButton, SpatialGlassButton brightnessButton, SpatialGlassButton authorButton,
            Text author, Text likes, Text replies, SpatialGlassButton dismiss, PlayerQueuePanel queue, SpatialSeekBar light, PlayerAvatar avatar,
            Text lightValueLabel = null, SpatialGlassButton lightResetButton = null)
        {
            home=homeButton; search=searchButton; profile=profileButton; brightness=brightnessButton; brightnessReset=lightResetButton; creator=authorButton;
            authorName=author; likeCount=likes; replyCount=replies; brightnessLabel=lightValueLabel; dismissChannels=dismiss; queuePanel=queue; lightSlider=light; authorAvatar=avatar;
        }

        private void ApplyBrightnessDisplay(float gain, bool syncSlider)
        {
            float clamped = Mathf.Clamp(gain, 0.15f, 1.50f);
            screenController?.SetBrightness(clamped);
            if (brightnessLabel != null)
            {
                brightnessLabel.text = $"视频亮度 {Mathf.RoundToInt(clamped * 100f)}%";
                brightnessLabel.GetComponent<SpatialCrispText>()?.Sync(force: false);
            }
            if (brightnessReset != null)
            {
                brightnessReset.Interactable = Mathf.Abs(clamped - 1.0f) >= 0.005f;
            }
            if (syncSlider && lightSlider != null)
            {
                lightSlider.UpdateProgress(clamped - 0.15f, 1.35);
            }
        }

        private void BindPlayerBars()
        {
            if (home==null) return;
            foreach (var label in new[]{authorName,likeCount,replyCount,brightnessLabel}) SpatialFontUtility.ApplyChineseFont(label);
            home.Clicked += () => Browse("home");
            if (dismissChannels != null) dismissChannels.Clicked += CloseTools;
            search.Clicked += () => Browse("search");
            profile.Clicked += () => Browse("me");
            creator.Clicked += () => Browse("author");
            if (btnImmersive != null) btnImmersive.Clicked += ToggleManualImmersiveMode;
            if (btnAdvanced != null && advancedMenuRoot != null) btnAdvanced.Clicked += () => ShowTools(advancedMenuRoot);
            if (btnAdvancedBack != null && moreMenuRoot != null) btnAdvancedBack.Clicked += () => ShowTools(moreMenuRoot);
            brightness.Clicked += () => ToggleTools(lightSlider.transform.parent.gameObject);
            if (btnVisualDiag != null) btnVisualDiag.Clicked += ToggleVisualDiagnosticPanel;
            if (visualDiagPanel != null)
            {
                visualDiagPanel.Bind(
                    this,
                    () => _glassDebugMode,
                    SetGlassDebugMode,
                    CloseTools,
                    () => _xrAdapter != null ? _xrAdapter.GetDisplayDiagnostics() : "no_adapter");
                Debug.Log("[PhotonR14] StartupMetrics " + visualDiagPanel.BuildMetricsReport().Replace('\n', ' '));
            }
            if (lightSlider != null)
            {
                lightSlider.ScrubPreviewChanged += value => ApplyBrightnessDisplay((float)value + 0.15f, syncSlider: false);
                lightSlider.SeekRequested += value =>
                {
                    _committedBrightness = Mathf.Clamp((float)value + 0.15f, 0.15f, 1.50f);
                    ApplyBrightnessDisplay(_committedBrightness, syncSlider: true);
                };
                lightSlider.ScrubCanceled += value =>
                {
                    _committedBrightness = Mathf.Clamp((float)value + 0.15f, 0.15f, 1.50f);
                    ApplyBrightnessDisplay(_committedBrightness, syncSlider: false);
                };
            }
            if (brightnessReset != null)
            {
                brightnessReset.Clicked += () =>
                {
                    _committedBrightness = 1.0f;
                    ApplyBrightnessDisplay(_committedBrightness, syncSlider: true);
                };
            }
            _committedBrightness = 1.0f;
            ApplyBrightnessDisplay(_committedBrightness, syncSlider: true);
        }

        private void CloseTools() => SetMoreMenuOpen(false);
        private void ToggleTools(GameObject panel) => ShowTools(_openTools==panel ? null : panel);

        private void UpdateChannelPanel()
        {
            screenController.GetCurrentSizeMeters(out float width, out float height);
            float scale = home.transform.parent.localScale.x;
            var dock = dockPlaybackContent.transform;
            // Centre below the picture's midpoint. Only sidestep the rail when both overlap vertically.
            float y = Mathf.Min(0, .18f * scale - height * .5f);
            float railOverlap = Mathf.InverseLerp(-.355f, -.32f, y / scale);
            float x = railOverlap * Mathf.Max(0, .45f * scale - width * .5f);
            var pos = new Vector3(x, y, -.015f);
            if (dock.localPosition != pos) dock.localPosition = pos;
            if (dock.localScale.x != scale) dock.localScale = Vector3.one * scale;
            tabIndicator.SetQueuePosition(_session.CurrentIndex, _session.QueueCount, _session.HasMorePages);
        }

        private bool _browserWorldPlaced;

        private void UpdateBrowserScale()
        {
            // R19: in the home theater the screen hangs far away on the wall, so a dock-relative panel lands
            // huge and off to the side. There the panel stands on its own in front of the viewer instead.
            if (screenController != null && screenController.IsDocked && mainCamera != null)
            {
                Transform t = queuePanel.transform;
                if (!_browserWorldPlaced)
                {
                    _browserWorldPlaced = true;
                    Vector3 fwd = Vector3.ProjectOnPlane(mainCamera.transform.forward, Vector3.up);
                    if (fwd.sqrMagnitude < 1e-4f) fwd = Vector3.forward;
                    fwd.Normalize();
                    t.position = mainCamera.transform.position + fwd * 1.85f + Vector3.down * 0.12f;
                    t.rotation = Quaternion.LookRotation(fwd, Vector3.up);
                }
                float parentScale = Mathf.Max(1e-3f, t.parent != null ? t.parent.lossyScale.x : 1f);
                float world = .84f * queuePanel.EntranceScale;
                float local = world / parentScale;
                if (!Mathf.Approximately(t.localScale.x, local)) t.localScale = Vector3.one * local;
                return;
            }
            if (_browserWorldPlaced)
            {
                _browserWorldPlaced = false;
                queuePanel.transform.localPosition = new Vector3(0, 0, -.015f);
                queuePanel.transform.localRotation = Quaternion.identity;
            }
            float baseScale=Mathf.Clamp(home.transform.parent.localScale.x * .94f,.68f,1.38f);
            float scale=baseScale * queuePanel.EntranceScale;
            if (!Mathf.Approximately(queuePanel.transform.localScale.x,scale)) queuePanel.transform.localScale=Vector3.one*scale;
        }

        // Called when the browser closes so the next open in the theater re-centres in front of the viewer.
        internal void ResetBrowserPlacement()
        {
            if (screenController != null && screenController.IsDocked) _browserWorldPlaced = false;
        }

        internal void SyncRailActive(string view)
        {
            bool browsing = _openTools != null && queuePanel != null && _openTools == queuePanel.gameObject;
            if (home != null) home.IsActive = (_openTools != null && _openTools == dockPlaybackContent) || (browsing && (view == "home" || view == "live"));
            if (search != null) search.IsActive = browsing && view == "search";
            if (profile != null) profile.IsActive = browsing && view == "me";
        }

        private void ShowTools(GameObject panel)
        {
            if (_openTools != null && _openTools != panel)
            {
                if (lightSlider != null && _openTools == lightSlider.transform.parent.gameObject && lightSlider.IsScrubbing)
                {
                    lightSlider.CancelScrubDrag();
                }
                if (queuePanel!=null && _openTools==queuePanel.gameObject) _inputResolver?.RequireInputReleaseBeforeResume();
                _openTools.SetActive(false);
            }
            _openTools=panel;
            if (panel!=null)
            {
                WakeHud();
                if (panel == moreMenuRoot || (advancedMenuRoot != null && panel == advancedMenuRoot))
                {
                    var header = btnMore.transform.parent;
                    float s = header.localScale.x;
                    panel.transform.localScale = Vector3.one * s;
                    float drop = panel == moreMenuRoot ? .255f : .365f; // R16: plate heights .34 / .56
                    panel.transform.localPosition = new Vector3(.716f*s, header.localPosition.y-drop*s, -.015f);
                }
                else if (panel == dockPlaybackContent) UpdateChannelPanel();
                else if (panel == queuePanel.gameObject)
                {
                    UpdateBrowserScale();
                    panel.transform.localPosition = new Vector3(0,0,-.09f);
                }
                else if (visualDiagPanel != null && panel == visualDiagPanel.gameObject)
                {
                    float baseScale = Mathf.Clamp(home.transform.parent.localScale.x * .94f, .68f, 1.38f);
                    panel.transform.localScale = Vector3.one * baseScale;
                    panel.transform.localPosition = new Vector3(0, 0, -.09f);
                }
                else if (lightSlider != null && panel == lightSlider.transform.parent.gameObject)
                {
                    ApplyBrightnessDisplay(_committedBrightness, syncSlider: true);
                }
                else
                {
                    screenController.GetCurrentSizeMeters(out float width, out _);
                    float shift = Mathf.Max(0, .55f - width*.5f);
                    panel.transform.localPosition = new Vector3(shift, 0, -.015f);
                }
                panel.SetActive(true);
            }
            SyncRailActive(queuePanel != null ? queuePanel.View : null);
            if (brightness!=null) brightness.IsActive=panel!=null && lightSlider!=null && panel==lightSlider.transform.parent.gameObject;
            if (btnMore!=null) btnMore.IsActive=panel==moreMenuRoot || (advancedMenuRoot!=null && panel==advancedMenuRoot);
            bool isPopover = panel == moreMenuRoot || (advancedMenuRoot != null && panel == advancedMenuRoot);
            if (rayInteractor!=null) rayInteractor.ConfigureMoreMenu(panel!=null ? panel.transform : null, CloseTools, swallowExternalButtons: isPopover);
        }

        private static string CompactCount(long n)
        {
            if (n>=100000000) return (n/100000000d).ToString("0.#")+"亿";
            if (n>=10000) return (n/10000d).ToString("0.#")+"万";
            return n.ToString();
        }

        private void UpdateMetadata(MediaItem item)
        {
            if (authorName==null || item==null) return;
            if (_displayedMetadata != item)
            {
                _displayedMetadata=item;
                string name=string.IsNullOrEmpty(item.Author) ? _session.ActiveSource?.DisplayName ?? "本地" : item.Author;
                authorName.text=name.Replace('\n',' ').Replace('\r',' ');
                if (item.IsLive)
                {
                    _likes = 0;
                    if (btnLike != null) btnLike.Interactable = false;
                    authorAvatar.SetSource(item.AuthorAvatarUrl);
                    if (likeCount != null) likeCount.text = "";
                    if (replyCount != null) replyCount.text = "聊天";
                    _lastLike = _currentLiked;
                    return;
                }
                if (btnLike != null) btnLike.Interactable = true;
                long comments=0;
                _likes=0;
                string avatar=null;
                if (_session.ActiveSource is DouyinMediaSource source) source.GetToolbarInfo(item.Id,out _likes,out comments,out avatar);
                if (_currentLiked && _likes>0) _likes--;
                authorAvatar.SetSource(avatar);
                replyCount.text=CompactCount(comments);
                _lastLike=!_currentLiked;
            }
            if (item.IsLive) return;
            if (_lastLike!=_currentLiked)
            {
                _lastLike=_currentLiked;
                likeCount.text=CompactCount(_likes+(_currentLiked?1:0));
            }
        }
    }
}
