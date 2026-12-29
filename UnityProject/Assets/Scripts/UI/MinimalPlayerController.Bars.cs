using PhotonVR.Core;
using PhotonVR.Sources;
using PhotonVR.Rendering;
using UnityEngine;
using UnityEngine.UI;

namespace PhotonVR.UI
{
    public sealed partial class MinimalPlayerController
    {
        [SerializeField] private SpatialGlassButton home, search, profile, brightness, brightnessReset, creator, dismissChannels;
        [SerializeField] private Text authorName, likeCount, replyCount, brightnessLabel;
        [SerializeField] private PlayerQueuePanel queuePanel;
        [SerializeField] private SpatialSeekBar lightSlider, ambientSlider, dimmingSlider;
        [SerializeField] private Text ambientLabel, dimmingLabel;
        private AmbientGlowMode _beforeAmbientMode;
        private float _beforeIntensity;
        private static readonly string[] BrightnessLabels = PercentLabels("视频亮度 ", 150);
        private static readonly string[] AmbientLabels = PercentLabels("环境光亮度 ", 150);
        private static readonly string[] DimmingLabels = PercentLabels("透视环境暗度 ", 85);
        private static readonly string[] EnvironmentLabels = PercentLabels("虚拟环境亮度 ", EnvironmentExposureState.MaxPercent);
        private bool _dimmingSliderIsMr;

        // SpatialSeekBar starts at zero. The virtual track spans 0..0.80 with a 20% offset.
        private static int EnvSliderPercent(double value) => EnvironmentExposureState.ClampPercent(
            EnvironmentExposureState.MinPercent + Mathf.RoundToInt((float)value * 100f));
        [SerializeField] private PlayerAvatar authorAvatar;
        private MediaItem _displayedMetadata;
        private long _likes;
        private bool _lastLike;
        private GameObject _openTools;
        private UiPanelEntry _toolEntry;
        private float _committedBrightness = 1.0f;

        public void WirePlayerBars(SpatialGlassButton homeButton, SpatialGlassButton searchButton,
            SpatialGlassButton profileButton, SpatialGlassButton brightnessButton, SpatialGlassButton authorButton,
            Text author, Text likes, Text replies, SpatialGlassButton dismiss, PlayerQueuePanel queue, SpatialSeekBar light, PlayerAvatar avatar,
            Text lightValueLabel = null, SpatialGlassButton lightResetButton = null)
        {
            home=homeButton; search=searchButton; profile=profileButton; brightness=brightnessButton; brightnessReset=lightResetButton; creator=authorButton;
            authorName=author; likeCount=likes; replyCount=replies; brightnessLabel=lightValueLabel; dismissChannels=dismiss; queuePanel=queue; lightSlider=light; authorAvatar=avatar;
        }

        private static string[] PercentLabels(string prefix, int max)
        {
            var labels = new string[max + 1];
            for (int i = 0; i <= max; i++) labels[i] = prefix + i + "%";
            return labels;
        }

        public void WireAmbientSliders(SpatialSeekBar ambient, Text ambientValue, SpatialSeekBar dimming, Text dimmingValue)
        {
            ambientSlider = ambient;
            ambientLabel = ambientValue;
            dimmingSlider = dimming;
            dimmingLabel = dimmingValue;
        }

        private bool IsMrLighting => environmentController != null && environmentController.CurrentScene == SpatialSceneId.PassthroughMR;

        private void RefreshLightPanel()
        {
            if (ambientSampler == null || ambientSlider == null || dimmingSlider == null) return;
            _beforeAmbientMode = ambientSampler.Mode;
            _beforeIntensity = ambientSampler.AmbientIntensity;
            float intensity = ambientSampler.AmbientEnabled ? _beforeIntensity : 0f;
            ambientSlider.UpdateProgress(intensity, 1.5);
            ambientLabel.SetCrispText(AmbientLabels[Mathf.RoundToInt(intensity * 100f)]);
            bool mr = IsMrLighting;
            // Roll back using the old role before changing the track range and event routing.
            if (mr != _dimmingSliderIsMr && dimmingSlider.IsScrubbing) dimmingSlider.CancelScrubDrag();
            _dimmingSliderIsMr = mr;
            dimmingSlider.gameObject.SetActive(true);
            if (mr)
            {
                dimmingSlider.UpdateProgress(ambientSampler.PassthroughDimming, .85);
                dimmingLabel.SetCrispText(DimmingLabels[Mathf.RoundToInt(ambientSampler.PassthroughDimming * 100f)]);
            }
            else if (environmentController != null)
            {
                int percent = environmentController.EnvBrightnessPercent;
                dimmingSlider.UpdateProgress((percent - EnvironmentExposureState.MinPercent) / 100.0,
                    (EnvironmentExposureState.MaxPercent - EnvironmentExposureState.MinPercent) / 100.0);
                dimmingLabel.SetCrispText(EnvironmentLabels[percent]);
            }
            UpdateLightReset();
        }

        private void UpdateLightReset()
        {
            if (brightnessReset == null) return;
            bool virtualChanged = !IsMrLighting && environmentController != null &&
                environmentController.EnvBrightnessPercent != EnvironmentExposureState.DefaultPercent;
            brightnessReset.Interactable = virtualChanged || Mathf.Abs(_committedBrightness - 1f) >= .005f ||
                (ambientSampler != null && (!ambientSampler.AmbientEnabled || Mathf.Abs(ambientSampler.AmbientIntensity - 1f) >= .005f
                 || (IsMrLighting && Mathf.Abs(ambientSampler.PassthroughDimming - .25f) >= .005f)));
        }

        private void SamplePausedLighting()
        {
            if (videoBackend != null && videoBackend.CanSampleTexture && ambientSampler != null)
                ambientSampler.SampleFrame(videoBackend.OutputTexture, forceImmediate: true);
        }

        private void PreviewAmbient(double value)
        {
            float level = (float)value;
            bool waking = !ambientSampler.AmbientEnabled || ambientSampler.AmbientIntensity <= 0f;
            if (level > 0f && !ambientSampler.AmbientEnabled) ambientSampler.AmbientEnabled = true;
            ambientSampler.SetLightPreview(level, ambientSampler.PassthroughDimming);
            ambientSampler.RequestLightLog("ambient_preview");
            if (level > 0f && waking) SamplePausedLighting();
            ambientLabel.SetCrispText(AmbientLabels[Mathf.RoundToInt(level * 100f)]);
        }

        private void BindAmbientSliders()
        {
            if (ambientSampler == null || ambientSlider == null || dimmingSlider == null) return;
            ambientSlider.ScrubPreviewChanged += PreviewAmbient;
            ambientSlider.SeekRequested += value =>
            {
                PreviewAmbient(value);
                ambientSampler.AmbientIntensity = (float)value;
                ambientSampler.RequestLightLog("ambient_commit");
                RefreshLightPanel();
                RefreshHudState();
            };
            ambientSlider.ScrubCanceled += _ =>
            {
                ambientSampler.Mode = _beforeAmbientMode;
                ambientSampler.SetLightPreview(_beforeIntensity, ambientSampler.PassthroughDimming);
                SamplePausedLighting();
                RefreshLightPanel();
            };
            dimmingSlider.ScrubPreviewChanged += value =>
            {
                if (!_dimmingSliderIsMr)
                {
                    int percent = EnvSliderPercent(value);
                    environmentController?.PreviewEnvBrightness(percent);
                    dimmingLabel.SetCrispText(EnvironmentLabels[percent]);
                    return;
                }
                ambientSampler.SetLightPreview(ambientSampler.AmbientIntensity, (float)value);
                ambientSampler.RequestLightLog("dimming_preview");
                dimmingLabel.SetCrispText(DimmingLabels[Mathf.RoundToInt((float)value * 100f)]);
            };
            dimmingSlider.SeekRequested += value =>
            {
                if (_dimmingSliderIsMr)
                {
                    ambientSampler.PassthroughDimming = (float)value;
                    ambientSampler.RequestLightLog("dimming_commit");
                }
                else if (environmentController != null)
                {
                    int percent = EnvSliderPercent(value);
                    environmentController.SetEnvBrightness(percent);
                    _displaySettingsStore.SaveEnvBrightness(percent);
                }
                RefreshLightPanel();
            };
            dimmingSlider.ScrubCanceled += value =>
            {
                if (_dimmingSliderIsMr) ambientSampler.SetLightPreview(ambientSampler.AmbientIntensity, (float)value);
                else environmentController?.CancelEnvBrightnessPreview();
                RefreshLightPanel();
            };
            RefreshLightPanel();
        }

        private void ApplyBrightnessDisplay(float gain, bool syncSlider)
        {
            float clamped = Mathf.Clamp(gain, 0.15f, 1.50f);
            screenController?.SetBrightness(clamped);
            NotifyDisplayVisualParamsChanged();
            brightnessLabel.SetCrispText(BrightnessLabels[Mathf.RoundToInt(clamped * 100f)]);
            UpdateLightReset();
            if (syncSlider && lightSlider != null)
            {
                lightSlider.UpdateProgress(clamped - 0.15f, 1.35);
            }
        }

        [SerializeField] private SpatialGlassButton btnPlaybackSpeed;
        private static readonly float[] PlaybackRates = { .75f, 1f, 1.25f, 1.5f, 2f };

        public void WirePlaybackSpeed(SpatialGlassButton button) => btnPlaybackSpeed = button;

        private void CyclePlaybackSpeed()
        {
            if (videoBackend == null || IsPlayingLive) return;
            int next = (System.Array.IndexOf(PlaybackRates, videoBackend.PlaybackSpeed) + 1) % PlaybackRates.Length;
            videoBackend.SetPlaybackSpeed(PlaybackRates[next]);
            RefreshPlaybackSpeed();
            WakeHud("playback_speed");
        }

        private void RefreshPlaybackSpeed()
        {
            if (btnPlaybackSpeed == null || videoBackend == null) return;
            btnPlaybackSpeed.Interactable = !IsPlayingLive;
            btnPlaybackSpeed.SetLabel(IsPlayingLive ? "直播：1.0×" : "倍速：" + videoBackend.PlaybackSpeed.ToString("0.0#", System.Globalization.CultureInfo.InvariantCulture) + "×");
        }

        private void BindPlayerBars()
        {
            if (home==null) return;
            foreach (var label in new[]{authorName,likeCount,replyCount,brightnessLabel,ambientLabel,dimmingLabel}) SpatialFontUtility.ApplyChineseFont(label);
            BindAmbientSliders();
            home.Clicked += () => Browse("home");
            if (dismissChannels != null) dismissChannels.Clicked += CloseTools;
            search.Clicked += () => Browse("search");
            profile.Clicked += () => Browse("me");
            creator.Clicked += () => Browse("author");
            if (btnImmersive != null) btnImmersive.Clicked += ToggleManualImmersiveMode;
            if (btnPlaybackSpeed != null) btnPlaybackSpeed.Clicked += CyclePlaybackSpeed;
            if (rayInteractor != null) rayInteractor.ConsumeOutsidePress = EndSearchOnOutsidePress;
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
                    () => _xrAdapter != null ? _xrAdapter.GetDisplayDiagnostics() : "no_adapter",
                    GetRefreshRateDiagnosticLine,
                    GetVideoCompositionDiagnosticLine,
                    GetLiveDirectDiagnosticLine);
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
                    if (ambientSampler != null)
                    {
                        ambientSampler.AmbientEnabled = true;
                        ambientSampler.AmbientIntensity = 1f;
                        if (IsMrLighting) ambientSampler.PassthroughDimming = .25f;
                        else if (environmentController != null)
                        {
                            environmentController.ResetEnvBrightness();
                            _displaySettingsStore.SaveEnvBrightness(EnvironmentExposureState.DefaultPercent);
                        }
                        SamplePausedLighting();
                        RefreshLightPanel();
                        RefreshHudState();
                    }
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
            if (InPanorama) { width = 1.32f; height = .76f; }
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
            if (!InPanorama && screenController != null && screenController.IsDocked && mainCamera != null)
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

        private bool EndSearchOnOutsidePress()
        {
            if (queuePanel == null || !queuePanel.gameObject.activeInHierarchy || !queuePanel.Editing) return false;
            queuePanel.EndEdit(refresh: true);
            return true;
        }

        private bool HandleToolBack()
        {
            if (queuePanel != null && _openTools == queuePanel.gameObject)
            {
                queuePanel.Back();
                return true;
            }
            bool display = displaySettingsPanel != null && _openTools == displaySettingsPanel.gameObject;
            if (display && displaySettingsPanel.HandleBack()) return true;
            if (advancedMenuRoot != null && (display || (visualDiagPanel != null && _openTools == visualDiagPanel.gameObject)))
            {
                ShowTools(advancedMenuRoot);
                return true;
            }
            if (danmakuPanel != null && _openTools == danmakuPanel.gameObject)
                return danmakuPanel.HandleBack();
            if (advancedMenuRoot != null && _openTools == advancedMenuRoot && moreMenuRoot != null)
            {
                ShowTools(moreMenuRoot);
                return true;
            }
            return false;
        }

        private MaterialPropertyBlock _advancedPlateProperties;

        private float LayoutAdvancedMenu()
        {
            if (btnCheckUpdate != null) btnCheckUpdate.SetLabel("检查更新 v" + Application.version);
            RefreshPlaybackSpeed();
            Transform root = advancedMenuRoot.transform;
            // The panel is still inactive here. Only direct children with activeSelf count as rows.
            bool IsRow(Transform child) => child.gameObject.activeSelf && child.TryGetComponent<SpatialGlassButton>(out _);
            int count = 0;
            foreach (Transform child in root) if (IsRow(child)) count++;
            var layout = new AdvancedMenuLayout(count);
            int index = 0;
            foreach (Transform child in root)
            {
                if (!IsRow(child)) continue;
                var position = child.localPosition;
                position.y = layout.RowY(index++);
                child.localPosition = position;
            }

            var plate = root.Find("AdvancedPlate");
            if (plate != null)
            {
                var size = plate.localScale;
                size.y = layout.Height;
                plate.localScale = size;
                if (plate.TryGetComponent<MeshRenderer>(out var renderer))
                {
                    if (_advancedPlateProperties == null) _advancedPlateProperties = new MaterialPropertyBlock();
                    renderer.GetPropertyBlock(_advancedPlateProperties);
                    _advancedPlateProperties.SetFloat("_AspectRatio", size.x / size.y);
                    renderer.SetPropertyBlock(_advancedPlateProperties);
                }
            }
            var guard = root.Find("AdvancedGuardCollider");
            if (guard != null && guard.TryGetComponent<BoxCollider>(out var collider))
            {
                var size = collider.size;
                size.y = layout.Height;
                collider.size = size;
            }
            return layout.Drop;
        }

        private void ShowTools(GameObject panel)
        {
            if (panel != null && UpdateOpen) return;
            if (panel != null && panel != _openTools)
            {
                bool protectInput = danmakuPanel != null && panel == danmakuPanel.gameObject;
                var entry = new UiPanelEntry("tool/" + panel.name, OverlayGroup, false, !protectInput, CloseTools, HandleToolBack);
                // Push closes the previous overlay synchronously, before we publish the new tool.
                _uiStack.Push(entry);
                _toolEntry = entry;
            }
            else if (panel == null && _openTools != null)
            {
                if (lightSlider != null && _openTools == lightSlider.transform.parent.gameObject)
                {
                    lightSlider.CancelScrubDrag();
                    ambientSlider?.CancelScrubDrag();
                    dimmingSlider?.CancelScrubDrag();
                }
                _openTools.SetActive(false);
                if (_toolEntry != null) _uiStack.Remove(_toolEntry.Id);
                _toolEntry = null;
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
                    float drop = panel == moreMenuRoot ? .255f : LayoutAdvancedMenu();
                    panel.transform.localPosition = new Vector3(.716f*s, header.localPosition.y-drop*s, -.015f);
                }
                else if (panel == dockPlaybackContent) UpdateChannelPanel();
                else if (queuePanel != null && panel == queuePanel.gameObject)
                {
                    UpdateBrowserScale();
                    if (!_browserWorldPlaced) panel.transform.localPosition = new Vector3(0,0,-.09f);
                }
                else if (visualDiagPanel != null && panel == visualDiagPanel.gameObject)
                {
                    float baseScale = Mathf.Clamp(home.transform.parent.localScale.x * .94f, .68f, 1.38f);
                    panel.transform.localScale = Vector3.one * baseScale;
                    panel.transform.localPosition = new Vector3(0, 0, -.09f);
                }
                else if (lightSlider != null && panel == lightSlider.transform.parent.gameObject)
                {
                    RefreshLightPanel();
                    ApplyBrightnessDisplay(_committedBrightness, syncSlider: true);
                }
                else
                {
                    screenController.GetCurrentSizeMeters(out float width, out _);
                    float shift = Mathf.Max(0, .55f - width*.5f);
                    panel.transform.localPosition = new Vector3(shift, 0, -.015f);
                }
                panel.SetActive(true);
                if (displaySettingsPanel != null && panel == displaySettingsPanel.gameObject)
                {
                    RefreshDisplaySettingsPanel();
                }
            }
            SyncVideoCompositionContext();
            SyncRailActive(queuePanel != null ? queuePanel.View : null);
            if (brightness!=null) brightness.IsActive=panel!=null && lightSlider!=null && panel==lightSlider.transform.parent.gameObject;
            if (btnMore!=null) btnMore.IsActive=panel==moreMenuRoot || (advancedMenuRoot!=null && panel==advancedMenuRoot);
            bool isPopover = panel == moreMenuRoot || (advancedMenuRoot != null && panel == advancedMenuRoot);
            bool dismiss = _toolEntry != null && _toolEntry.DismissOnOutsideClick;
            if (rayInteractor != null) rayInteractor.ConfigureMoreMenu(panel != null ? panel.transform : null,
                dismiss ? (System.Action)CloseTools : null, swallowExternalButtons: isPopover || !dismiss);
        }

        private void UpdateMetadata(MediaItem item)
        {
            if (authorName==null || item==null) return;
            if (_displayedMetadata != item)
            {
                _displayedMetadata=item;
                string name=string.IsNullOrEmpty(item.Author) ? _session.ActiveSource?.DisplayName ?? "本地" : item.Author;
                authorName.SetCrispText(name.Replace('\n', ' ').Replace('\r', ' '));
                if (item.IsLive)
                {
                    _likes = 0;
                    if (btnLike != null) btnLike.Interactable = false;
                    authorAvatar.SetSource(item.AuthorAvatarUrl);
                    likeCount.SetCrispText("");
                    replyCount.SetCrispText("聊天");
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
                replyCount.SetCrispText(UiFormat.Count(comments));
                _lastLike=!_currentLiked;
            }
            if (item.IsLive) return;
            if (_lastLike!=_currentLiked)
            {
                _lastLike=_currentLiked;
                likeCount.SetCrispText(UiFormat.Count(_likes + (_currentLiked ? 1 : 0)));
            }
        }
    }
}
