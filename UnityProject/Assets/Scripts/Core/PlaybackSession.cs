using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace PhotonVR.Core
{
    /// <summary>
    /// Central playback session & queue coordinator (Section 5.2).
    /// Guarantees:
    /// - Monotonic request sequence invalidates stale prepare/first-frame/error callbacks on rapid switching.
    /// - Audio stops immediately when switching; metadata/aspect/ambient commit only when target first frame arrives.
    /// - Focus / headset unmount pauses cleanly and only auto-resumes if user was playing prior to focus loss.
    /// - Bounded retries prevent infinite spinners and always preserve Skip / Retry / Local Fallback actions.
    /// </summary>
    public sealed class PlaybackSession : IDisposable
    {
        public const int MaxAutoRetries = 2;

        private readonly IPlaybackBackend _backend;
        private readonly List<MediaItem> _queue = new List<MediaItem>();
        private readonly HashSet<string> _seenIds = new HashSet<string>();

        private IMediaSource _activeSource;
        private IMediaSource _localFallbackSource;
        private CancellationTokenSource _sourceLoadCts;

        private string _nextCursor = "";
        private bool _hasMore = true;
        private const int MaxConsecutiveEmptyPages = 3;
        private int _consecutiveEmptyPages;
        private readonly HashSet<string> _emptyPageCursors = new HashSet<string>(StringComparer.Ordinal);
        private bool _isLoadingPage = false;
        private int _requestedNextPageIndex = -1;

        private int _currentIndex = -1;
        private long _sourceEpoch = 0;
        private long _pageLoadSeq = 0;
        private long _requestSeq = 0;
        // Q1: SwitchStarted and FirstFrameReady identify the same logical selection across retries.
        // Backend callbacks still carry a unique _requestSeq for every attempt.
        private long _switchSeq = 0;
        private int _consecutiveRetries = 0;
        private int _pendingDirection = 0;

        // Q1.5: Stage geometry on Prepared and commit synchronously when first frame becomes displayable
        private bool _hasPendingGeometry = false;
        private int _pendingGeoW;
        private int _pendingGeoH;
        private int _pendingGeoRot;
        private float _pendingGeoPar = 1f;

        private bool _hasAppFocus = true;
        private bool _hasAudioFocus = true;
        private bool _headsetMounted = true;
        private bool _modalPaused = false;
        private bool _wasPlayingBeforeInterruption = false;
        private bool _userIntendedPlay = true;

        private MediaItem _committedItem;
        private MediaItem _pendingItem;

        public PlaybackState State { get; private set; }
        public MediaItem CommittedItem { get { return _committedItem; } }
        public MediaItem PendingItem { get { return _pendingItem; } }
        public int CurrentIndex { get { return _currentIndex; } }
        public int QueueCount { get { return _queue.Count; } }
        public long CurrentRequestSeq { get { return _requestSeq; } }
        public long CurrentSwitchSeq { get { return _switchSeq; } }
        public bool HasMorePages { get { return _hasMore; } }
        public bool AutoAdvance { get; set; }
        public Task<bool> LoadNextPageAsync() { return LoadMoreInternalAsync(12, _sourceEpoch); }
        public string NextCursor { get { return _nextCursor; } }
        public bool IsWaitingForNextPage { get { return _requestedNextPageIndex >= 0; } }
        public IMediaSource ActiveSource { get { return _activeSource; } }
        public PlaybackErrorInfo LastError { get; private set; }
        public bool IsMuted { get; private set; }
        public bool WasPlayingBeforeInterruption { get { return _wasPlayingBeforeInterruption; } }
        public bool UserIntendedPlay { get { return _userIntendedPlay; } }

        public event Action<PlaybackState> StateChanged;
        public event Action<MediaItem> CommittedItemChanged;
        /// <summary>
        /// Q1.4: Fires ONLY when a concrete playable target exists, right BEFORE stopping the outgoing backend.
        /// Subscribers save progress, capture outgoing GPU snapshot, and freeze Ambilight here (never on page-tail wait!).
        /// </summary>
        public event Action<MediaItem, int> BeforeSwitchHandover;
        public event Action<MediaItem, long> SwitchStarted;
        public event Action<MediaItem, long> FirstFrameReady;
        public event Action<int, int, int, float> GeometryCommitted;
        public event Action ClearAmbientRequested;
        public event Action<PlaybackErrorInfo> ErrorOccurred;
        public event Action<MediaItem> PreloadNextRequested;
        public event Action<long, int> RetryPrepareAttempted;

        public PlaybackSession(IPlaybackBackend backend)
        {
            if (backend == null)
            {
                throw new ArgumentNullException("backend");
            }

            _backend = backend;
            State = PlaybackState.Idle;

            _backend.Prepared += HandleBackendPrepared;
            _backend.FirstFrameSubmitted += HandleBackendFirstFrameSubmitted;
            _backend.FirstFrameDisplayed += HandleBackendFirstFrameDisplayed;
            _backend.VideoGeometryReady += HandleBackendGeometryReady;
            _backend.PlaybackFailed += HandleBackendFailed;
            _backend.PlaybackCompleted += HandleBackendCompleted;
        }

        public void SetLocalFallbackSource(IMediaSource localSource)
        {
            _localFallbackSource = localSource;
        }

        public async Task<bool> SetSourceAsync(IMediaSource source, int initialCount = 10)
        {
            return await SetSourceWithInitialSelectionAsync(source, initialCount, null, 0, startPaused: false);
        }

        /// <summary>
        /// Round 3 Stage A1: Loads source and selects the exact handoff mediaId (or fallback index) directly
        /// without needlessly preparing index 0 first, honoring manual pause intent.
        /// </summary>
        public async Task<bool> SetSourceWithInitialSelectionAsync(
            IMediaSource source,
            int initialCount,
            string preferMediaId,
            int preferIndex,
            bool startPaused)
        {
            if (source == null)
            {
                throw new ArgumentNullException("source");
            }

            long mySourceEpoch = ++_sourceEpoch;
            InvalidateActiveRequests();
            _backend.StopAudioImmediately();
            RaiseClearAmbient();

            AutoAdvance = false;
            _activeSource = source;
            _activeSource.ResetPagination();
            _queue.Clear();
            _seenIds.Clear();
            _currentIndex = -1;
            _committedItem = null;
            _pendingItem = null;
            _nextCursor = "";
            _hasMore = true;
            ResetEmptyPages();
            _consecutiveRetries = 0;
            _userIntendedPlay = !startPaused;
            LastError = null;

            SetState(PlaybackState.LoadingSource);

            bool loaded = await LoadMoreInternalAsync(initialCount, mySourceEpoch);

            // R2: Strictly discard late failure/empty results if another source switch took ownership!
            if (mySourceEpoch != _sourceEpoch || _activeSource != source)
            {
                return false;
            }

            if (!loaded || _queue.Count == 0)
            {
                if (State != PlaybackState.Error)
                {
                    RaiseError(new PlaybackErrorInfo(
                        PlaybackErrorKind.SourceEmpty,
                        "当前视频源没有可播放内容。",
                        canRetry: true,
                        canSkip: false,
                        canFallbackToLocal: _localFallbackSource != null && _localFallbackSource != _activeSource));
                }
                return false;
            }

            int targetIdx = 0;
            if (!string.IsNullOrEmpty(preferMediaId))
            {
                for (int i = 0; i < _queue.Count; i++)
                {
                    if (string.Equals(_queue[i].Id, preferMediaId, StringComparison.Ordinal))
                    {
                        targetIdx = i;
                        break;
                    }
                }
            }
            else if (preferIndex >= 0 && preferIndex < _queue.Count)
            {
                targetIdx = preferIndex;
            }

            SelectIndex(targetIdx);
            return true;
        }

        /// <summary>
        /// R2 + Q3: Atomically commits an already-fetched valid candidate first page without re-running LoadPageAsync
        /// or tearing down the previous session until valid playable items are ready.
        /// </summary>
        public bool CommitPrefetchedSource(IMediaSource source, MediaPageResult firstPage, int initialIndex = 0, bool autoAdvance = false, int transitionDirection = 0)
        {
            if (source == null || firstPage == null || firstPage.Error != PlaybackErrorKind.None || firstPage.Items == null || firstPage.Items.Count == 0)
            {
                return false;
            }

            var dedupSet = new HashSet<string>();
            List<MediaItem> deduped = MediaSourceHelpers.Deduplicate(firstPage.Items, dedupSet);
            if (deduped.Count == 0)
            {
                return false;
            }

            int targetIndex = Math.Max(0, Math.Min(initialIndex, deduped.Count - 1));
            int clampedDir = Math.Max(-1, Math.Min(1, transitionDirection));
            if (BeforeSwitchHandover != null)
            {
                BeforeSwitchHandover(deduped[targetIndex], clampedDir);
            }

            ++_sourceEpoch;
            InvalidateActiveRequests();
            AutoAdvance = autoAdvance;
            _activeSource = source;
            _queue.Clear();
            _seenIds.Clear();
            foreach (string id in dedupSet) _seenIds.Add(id);
            _queue.AddRange(deduped);
            _currentIndex = -1;
            _committedItem = null;
            _pendingItem = null;
            _nextCursor = firstPage.NextCursor ?? "";
            _hasMore = firstPage.HasMore;
            ResetEmptyPages();
            _consecutiveRetries = 0;
            LastError = null;

            return SelectIndexInternal(targetIndex, direction: clampedDir, fireBeforeHandover: false);
        }

        public List<MediaItem> CopyQueueSnapshot()
        {
            return new List<MediaItem>(_queue);
        }

        public MediaItem PeekItemAt(int index)
        {
            if (index < 0 || index >= _queue.Count) return null;
            return _queue[index];
        }

        private bool IsFiniteLoopablePlaylist()
        {
            if (_activeSource == null) return true;
            if (_activeSource.IsDemoSource) return true;
            string sid = _activeSource.SourceId ?? "";
            return string.Equals(sid, "local_samples", StringComparison.OrdinalIgnoreCase) ||
                   sid.StartsWith("local", StringComparison.OrdinalIgnoreCase) ||
                   sid.StartsWith("demo", StringComparison.OrdinalIgnoreCase) ||
                   sid.StartsWith("fake", StringComparison.OrdinalIgnoreCase);
        }

        public bool Next()
        {
            if (_queue.Count == 0)
            {
                return false;
            }

            int target = _currentIndex + 1;
            if (target >= _queue.Count)
            {
                if (_hasMore)
                {
                    // Q1.1: Record pending advance intent and reuse any in-flight pagination request.
                    // Never wrap back to item 0 or stop/clear current playback while waiting for the next page!
                    _requestedNextPageIndex = target;
                    if (!_isLoadingPage)
                    {
                        var _ = LoadMoreInternalAsync(12, _sourceEpoch);
                    }
                    return false;
                }
                // Q1.1: Only finite local/demo playlists wrap around to index 0;
                // online feeds with empty/all-duplicate tail pages MUST keep current video instead of wrapping!
                if (!IsFiniteLoopablePlaylist())
                {
                    return false;
                }
                target = 0;
            }

            SelectIndexInternal(target, direction: +1, fireBeforeHandover: true);

            // Prefetch next page early (4 videos ahead) so 6-item Douyin feed pages never stall rapid swipes!
            if (_hasMore && !_isLoadingPage && _queue.Count - target <= 4)
            {
                var _ = LoadMoreInternalAsync(12, _sourceEpoch);
            }
            return true;
        }

        public bool Previous()
        {
            if (_queue.Count == 0)
            {
                return false;
            }

            // Explicit reverse always cancels any pending page-tail advance intent.
            _requestedNextPageIndex = -1;

            int target = _currentIndex - 1;
            if (target < 0)
            {
                target = _queue.Count - 1;
            }
            SelectIndexInternal(target, direction: -1, fireBeforeHandover: true);
            return true;
        }

        public bool SelectIndex(int index)
        {
            int dir = 0;
            if (_currentIndex >= 0 && index != _currentIndex)
            {
                dir = index > _currentIndex ? +1 : -1;
            }
            return SelectIndexInternal(index, dir, fireBeforeHandover: true);
        }

        private bool SelectIndexInternal(int index, int direction, bool fireBeforeHandover)
        {
            if (index < 0 || index >= _queue.Count)
            {
                return false;
            }

            _requestedNextPageIndex = -1;
            MediaItem targetItem = _queue[index];

            if (fireBeforeHandover && BeforeSwitchHandover != null)
            {
                BeforeSwitchHandover(targetItem, direction);
            }

            _currentIndex = index;
            _pendingItem = targetItem;
            _pendingDirection = direction;
            _consecutiveRetries = 0;
            _hasPendingGeometry = false;
            LastError = null;

            long reqId = ++_requestSeq;
            _switchSeq = reqId;
            _backend.StopAudioImmediately();
            SetState(PlaybackState.Preparing);

            // Q1.4: Notify SwitchStarted BEFORE ClearAmbient so smooth transition freezes outgoing glow instead of flashing black!
            if (SwitchStarted != null)
            {
                SwitchStarted(_pendingItem, _switchSeq);
            }
            RaiseClearAmbient();

            _backend.Prepare(_pendingItem, reqId);
            return true;
        }

        public void TogglePlayPause()
        {
            if (State == PlaybackState.Playing)
            {
                Pause(userInitiated: true);
            }
            else if (State == PlaybackState.Paused || State == PlaybackState.Prepared || State == PlaybackState.FirstFrameSubmitted)
            {
                Play(userInitiated: true);
            }
        }

        public void Play(bool userInitiated = true)
        {
            if (userInitiated)
            {
                _userIntendedPlay = true;
            }

            if (!CanCurrentlyPlay())
            {
                _wasPlayingBeforeInterruption = true;
                return;
            }

            _backend.Play();
            SetState(PlaybackState.Playing);
        }

        public void Pause(bool userInitiated = true)
        {
            if (userInitiated)
            {
                _userIntendedPlay = false;
                _wasPlayingBeforeInterruption = false;
                _requestedNextPageIndex = -1; // Q1.1: Explicit user pause cancels pending page-tail auto-advance
            }

            _backend.Pause();
            if (State == PlaybackState.Playing || State == PlaybackState.Prepared || State == PlaybackState.FirstFrameSubmitted)
            {
                SetState(PlaybackState.Paused);
            }
        }

        public void Seek(double seconds)
        {
            if (_committedItem != null &&
                (_committedItem.IsLive || (_committedItem.Capabilities != null && !_committedItem.Capabilities.SupportsSeek)))
            {
                return;
            }
            _requestedNextPageIndex = -1;
            if (seconds < 0.0)
            {
                seconds = 0.0;
            }
            _backend.Seek(seconds);
        }

        public bool SwitchCurrentQuality(string qualityKey, string newUrl)
        {
            if (_committedItem == null || !_committedItem.IsLive || string.IsNullOrEmpty(newUrl))
            {
                return false;
            }

            _committedItem.ActiveQualityKey = qualityKey ?? "";
            _committedItem.Uri = newUrl;
            _pendingItem = _committedItem;
            _consecutiveRetries = 0;
            _hasPendingGeometry = false;
            LastError = null;

            long reqId = ++_requestSeq;
            _switchSeq = reqId;
            _backend.StopAudioImmediately();
            SetState(PlaybackState.Preparing);
            _backend.Prepare(_committedItem, reqId);
            return true;
        }

        public void SetMuted(bool muted)
        {
            IsMuted = muted;
            _backend.SetMuted(muted);
        }

        public void RetryCurrent()
        {
            if (_currentIndex >= 0 && _currentIndex < _queue.Count)
            {
                SelectIndex(_currentIndex);
            }
            else if (_activeSource != null)
            {
                var _ = SetSourceAsync(_activeSource);
            }
        }

        public async Task<bool> FallbackToLocalSourceAsync()
        {
            if (_localFallbackSource == null)
            {
                return false;
            }
            return await SetSourceAsync(_localFallbackSource);
        }

        public void SetAppFocus(bool hasFocus)
        {
            _hasAppFocus = hasFocus;
            ApplyFocusTransition();
        }

        public void SetHeadsetMounted(bool mounted)
        {
            _headsetMounted = mounted;
            ApplyFocusTransition();
        }

        public void SetAudioFocus(bool hasAudioFocus)
        {
            _hasAudioFocus = hasAudioFocus;
            ApplyFocusTransition();
        }

        public void SetModalPaused(bool paused)
        {
            if (_modalPaused == paused) return;
            _modalPaused = paused;
            ApplyFocusTransition();
        }

        public bool IsModalPaused { get { return _modalPaused; } }

        private bool CanCurrentlyPlay()
        {
            return _hasAppFocus && _headsetMounted && _hasAudioFocus && !_modalPaused;
        }

        private void ApplyFocusTransition()
        {
            if (!CanCurrentlyPlay())
            {
                if (State == PlaybackState.Playing || State == PlaybackState.Prepared || State == PlaybackState.FirstFrameSubmitted)
                {
                    _wasPlayingBeforeInterruption = _userIntendedPlay;
                    _backend.Pause();
                    SetState(PlaybackState.Paused);
                }
            }
            else
            {
                // Section 5.2: Resume ONLY if previously playing AND focus is fully restored.
                if (_wasPlayingBeforeInterruption && _userIntendedPlay && State == PlaybackState.Paused)
                {
                    _wasPlayingBeforeInterruption = false;
                    _backend.Play();
                    SetState(PlaybackState.Playing);
                }
            }
        }

        private void ResetEmptyPages()
        {
            _consecutiveEmptyPages = 0;
            _emptyPageCursors.Clear();
        }

        private async Task<bool> LoadMoreInternalAsync(int count, long expectedSourceEpoch)
        {
            if (_activeSource == null || _isLoadingPage || !_hasMore || expectedSourceEpoch != _sourceEpoch)
            {
                return false;
            }

            _isLoadingPage = true;
            long myLoadSeq = ++_pageLoadSeq;
            IMediaSource capturedSource = _activeSource;

            if (_sourceLoadCts == null || _sourceLoadCts.IsCancellationRequested)
            {
                _sourceLoadCts = new CancellationTokenSource();
            }
            CancellationToken ct = _sourceLoadCts.Token;

            try
            {
                do
                {
                    string cursor = _nextCursor;
                    MediaPageResult page = await capturedSource.LoadPageAsync(cursor, count, ct);
                    // R2: Validate ownership by sourceEpoch & pageLoadSeq (NEVER compare against _requestSeq, which increments on SelectIndex!)
                    if (ct.IsCancellationRequested || expectedSourceEpoch != _sourceEpoch || myLoadSeq != _pageLoadSeq || capturedSource != _activeSource)
                    {
                        return false;
                    }

                    if (page == null)
                    {
                        return false;
                    }

                    if (page.Error != PlaybackErrorKind.None)
                    {
                        if (_queue.Count == 0 && expectedSourceEpoch == _sourceEpoch && myLoadSeq == _pageLoadSeq)
                        {
                            RaiseError(new PlaybackErrorInfo(
                                page.Error,
                                string.IsNullOrEmpty(page.ErrorMessage) ? UiStrings.LoadListFailed : page.ErrorMessage,
                                canRetry: true,
                                canSkip: false,
                                canFallbackToLocal: _localFallbackSource != null && _localFallbackSource != _activeSource));
                        }
                        return false;
                    }

                    List<MediaItem> deduped = MediaSourceHelpers.Deduplicate(page.Items, _seenIds);
                    _nextCursor = page.NextCursor ?? "";
                    if (deduped.Count > 0)
                    {
                        ResetEmptyPages();
                        _queue.AddRange(deduped);
                        _hasMore = page.HasMore;
                        return true;
                    }

                    _emptyPageCursors.Add(cursor);
                    _consecutiveEmptyPages++;
                    _hasMore = page.HasMore && !capturedSource.IsDemoSource && _nextCursor.Length > 0 &&
                        !_emptyPageCursors.Contains(_nextCursor) && _consecutiveEmptyPages < MaxConsecutiveEmptyPages;
                    // Keep the original load owner while startup or a pending Next needs a playable item.
                } while (_hasMore && (_queue.Count == 0 || _requestedNextPageIndex >= 0));
                return false;
            }
            catch (OperationCanceledException)
            {
                return false;
            }
            catch (Exception)
            {
                if (expectedSourceEpoch == _sourceEpoch && myLoadSeq == _pageLoadSeq && capturedSource == _activeSource && _queue.Count == 0)
                {
                    RaiseError(new PlaybackErrorInfo(
                        PlaybackErrorKind.NetworkError,
                        UiStrings.LoadListFailed,
                        canRetry: true,
                        canSkip: false,
                        canFallbackToLocal: _localFallbackSource != null && _localFallbackSource != _activeSource));
                }
                return false;
            }
            finally
            {
                // R2 + Q1.1: Stale task MUST NOT clear a newer task's _isLoadingPage flag;
                // advance ONLY if the latest intent still targets the exact next index!
                if (myLoadSeq == _pageLoadSeq)
                {
                    _isLoadingPage = false;
                    int requested = _requestedNextPageIndex;
                    _requestedNextPageIndex = -1;
                    if (expectedSourceEpoch == _sourceEpoch && !ct.IsCancellationRequested &&
                        requested > 0 && requested == _currentIndex + 1 && requested < _queue.Count)
                    {
                        SelectIndexInternal(requested, direction: +1, fireBeforeHandover: true);
                    }
                }
            }
        }

        private void HandleBackendPrepared(long reqId)
        {
            if (reqId != _requestSeq)
            {
                return; // Stale callback strictly discarded
            }

            SetState(PlaybackState.Prepared);
            if (reqId != _requestSeq) return;
            if (_userIntendedPlay && CanCurrentlyPlay())
            {
                _backend.Play();
            }
            else
            {
                _wasPlayingBeforeInterruption = _userIntendedPlay && !CanCurrentlyPlay();
                _backend.Pause();
                SetState(PlaybackState.Paused);
            }
        }

        private void HandleBackendFirstFrameSubmitted(long reqId)
        {
            if (reqId != _requestSeq)
            {
                return;
            }
            if (State == PlaybackState.Preparing || State == PlaybackState.Prepared)
            {
                SetState(PlaybackState.FirstFrameSubmitted);
            }
        }

        private void HandleBackendFirstFrameDisplayed(long reqId)
        {
            if (reqId != _requestSeq)
            {
                return; // Late first frame from old video discarded
            }

            _committedItem = _pendingItem;
            _consecutiveRetries = 0;

            // Q1.5: Commit staged video geometry synchronously with the first displayable frame
            // so aspect ratio & HUD anchor placement never jump before the new video is visible!
            if (_hasPendingGeometry)
            {
                _hasPendingGeometry = false;
                if (GeometryCommitted != null)
                {
                    GeometryCommitted(_pendingGeoW, _pendingGeoH, _pendingGeoRot, _pendingGeoPar);
                }
            }
            if (reqId != _requestSeq) return;

            if (CommittedItemChanged != null && _committedItem != null)
            {
                CommittedItemChanged(_committedItem);
            }
            if (reqId != _requestSeq) return;
            if (FirstFrameReady != null && _committedItem != null)
            {
                FirstFrameReady(_committedItem, _switchSeq);
            }
            if (reqId != _requestSeq) return;

            if (_userIntendedPlay && CanCurrentlyPlay())
            {
                SetState(PlaybackState.Playing);
            }
            else
            {
                _wasPlayingBeforeInterruption = _userIntendedPlay && !CanCurrentlyPlay();
                _backend.Pause();
                SetState(PlaybackState.Paused);
            }

            // Trigger bounded single-next-item preload only after active playback stabilizes.
            if ((_committedItem == null || !_committedItem.IsLive) && _currentIndex + 1 < _queue.Count)
            {
                MediaItem nextItem = _queue[_currentIndex + 1];
                if (nextItem != null && !nextItem.IsLive && nextItem.Capabilities != null && nextItem.Capabilities.CanPreload)
                {
                    if (PreloadNextRequested != null)
                    {
                        PreloadNextRequested(nextItem);
                    }
                }
            }
        }

        private void HandleBackendGeometryReady(long reqId, int width, int height, int rotationDeg, float pixelAspect)
        {
            if (reqId != _requestSeq)
            {
                return;
            }

            if (_pendingItem != null)
            {
                if (width > 0 && height > 0)
                {
                    _pendingItem.Width = width;
                    _pendingItem.Height = height;
                    _pendingItem.SizeKnown = true;
                    MediaFormatClassifier.UpgradeWithGeometry(_pendingItem);
                }
                _pendingItem.RotationDegrees = rotationDeg;
                if (pixelAspect > 0.01f) _pendingItem.PixelAspectRatio = pixelAspect;
            }

            // Q1.5: Stage geometry until the target first frame is ready to avoid premature aspect jumps.
            // If already committed/playing (e.g. dynamic mid-stream resolution change), commit immediately.
            if (State == PlaybackState.Playing && _committedItem == _pendingItem)
            {
                _hasPendingGeometry = false;
                if (GeometryCommitted != null)
                {
                    GeometryCommitted(width, height, rotationDeg, pixelAspect);
                }
            }
            else
            {
                _hasPendingGeometry = true;
                _pendingGeoW = width;
                _pendingGeoH = height;
                _pendingGeoRot = rotationDeg;
                _pendingGeoPar = pixelAspect;
            }
        }

        private void HandleBackendFailed(long reqId, PlaybackErrorKind kind, string message)
        {
            if (reqId != _requestSeq)
            {
                return; // Stale error discarded
            }

            bool retryable = kind == PlaybackErrorKind.PrepareTimeout || kind == PlaybackErrorKind.NetworkError;
            if (retryable && _consecutiveRetries < MaxAutoRetries && _pendingItem != null)
            {
                _consecutiveRetries++;
                long retryReq = ++_requestSeq;
                _hasPendingGeometry = false;
                if (RetryPrepareAttempted != null)
                {
                    RetryPrepareAttempted(retryReq, _consecutiveRetries);
                }
                _backend.Prepare(_pendingItem, retryReq);
                return;
            }

            // Q1.2: Retire the failed attempt BEFORE notifying observers so late backend callbacks
            // can never resurrect playback or emit stale geometry/frames!
            ++_requestSeq;
            _hasPendingGeometry = false;
            RaiseError(new PlaybackErrorInfo(
                kind,
                string.IsNullOrEmpty(message) ? UiStrings.PlaybackFailed : message,
                canRetry: true,
                canSkip: _queue.Count > 1,
                canFallbackToLocal: _localFallbackSource != null && _localFallbackSource != _activeSource));
        }

        private void HandleBackendCompleted(long reqId)
        {
            if (reqId != _requestSeq)
            {
                return;
            }
            if (_committedItem != null && _committedItem.IsLive)
            {
                ++_requestSeq;
                _hasPendingGeometry = false;
                RaiseError(new PlaybackErrorInfo(
                    PlaybackErrorKind.StreamEnded,
                    "主播已下播或直播连接已断开",
                    canRetry: true,
                    canSkip: _queue.Count > 1,
                    canFallbackToLocal: _localFallbackSource != null && _localFallbackSource != _activeSource));
                return;
            }
            if (State == PlaybackState.Playing && CanCurrentlyPlay())
            {
                // Replay if the next page is still pending. The page owner performs the handover.
                if (AutoAdvance && (_currentIndex + 1 < _queue.Count || _hasMore))
                {
                    if (Next() || reqId != _requestSeq) return;
                }
                _backend.Seek(0.0);
                _backend.Play();
            }
        }

        private void InvalidateActiveRequests()
        {
            _requestedNextPageIndex = -1;
            _hasPendingGeometry = false;
            ++_requestSeq;
            ++_pageLoadSeq;
            if (_sourceLoadCts != null)
            {
                try { _sourceLoadCts.Cancel(); } catch { }
                try { _sourceLoadCts.Dispose(); } catch { }
                _sourceLoadCts = null;
            }
            _isLoadingPage = false;
        }

        private void RaiseClearAmbient()
        {
            if (ClearAmbientRequested != null)
            {
                ClearAmbientRequested();
            }
        }

        private void RaiseError(PlaybackErrorInfo info)
        {
            LastError = info;
            SetState(PlaybackState.Error);
            if (ErrorOccurred != null)
            {
                ErrorOccurred(info);
            }
        }

        private void SetState(PlaybackState next)
        {
            if (State == next)
            {
                return;
            }
            State = next;
            if (StateChanged != null)
            {
                StateChanged(next);
            }
        }

        public void Dispose()
        {
            InvalidateActiveRequests();
            _backend.Prepared -= HandleBackendPrepared;
            _backend.FirstFrameSubmitted -= HandleBackendFirstFrameSubmitted;
            _backend.FirstFrameDisplayed -= HandleBackendFirstFrameDisplayed;
            _backend.VideoGeometryReady -= HandleBackendGeometryReady;
            _backend.PlaybackFailed -= HandleBackendFailed;
            _backend.PlaybackCompleted -= HandleBackendCompleted;
            _backend.Release();
        }
    }
}
