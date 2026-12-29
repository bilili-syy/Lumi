using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using PhotonVR.Core;
using PhotonVR.Sources;
using UnityEngine;

namespace PhotonVR.UI
{
    public sealed partial class MinimalPlayerController
    {
        [Serializable] private sealed class RecentVideo
        {
            public string id, title, author;
            public int width, height;
            public bool online;
        }
        [Serializable] private sealed class RecentCatalog
        {
            public List<RecentVideo> videos = new List<RecentVideo>();
            public List<string> terms = new List<string>();
        }
        private RecentCatalog _catalog = new RecentCatalog();
        private string _catalogKey;
        private string _identityPartition = "guest";
        private int _identityEpoch;
        private string _legacyIdentityPartition = "";
        private DouyinMediaSource _boundDouyinSource;
        private bool _catalogDirty;
        private bool _localSelection;
        private float _nextHistorySave;
        private MediaItem _skipHistoryItem;
        internal long IdentityEpoch => _identityEpoch;
        internal List<string> SearchHistory => _catalog.terms;
        internal DouyinMediaSource Online => _douyinSource;
        internal PlaybackSession Playback => _session;
        internal bool SignedIn => Online != null && Online.GetCachedLoggedIn();
        internal bool PlayingOnline => Online != null && _session?.ActiveSource == Online;
        internal bool PlayingSelection => PlayingOnline ? Online.IsCollection : _localSelection;
        internal double ResumeAt(string id) => _resumePersistenceEnabled ? _resumeStore.GetResumePosition(id) : 0;
        internal void ManageAccount() { CloseTools(); ToggleQrLoginPanel(); }
        internal void QuickControls() => ShowTools(dockPlaybackContent);
        internal void ExitLibrary() { CloseTools(); }

        private void EnsureDouyinSourceEventsBound()
        {
            if (_boundDouyinSource == _douyinSource) return;
            if (_boundDouyinSource != null)
            {
                _boundDouyinSource.AuthSessionExpired -= OnDouyinAuthSessionExpired;
                _boundDouyinSource.IdentityResolved -= OnDouyinIdentityResolved;
            }
            _boundDouyinSource = _douyinSource;
            if (_boundDouyinSource != null)
            {
                _boundDouyinSource.AuthSessionExpired += OnDouyinAuthSessionExpired;
                _boundDouyinSource.IdentityResolved += OnDouyinIdentityResolved;
            }
        }

        private void OnDouyinAuthSessionExpired()
        {
            SyncIdentityContext(forceReload: true);
            RefreshHudState(forceSync: true);
        }

        private void OnDouyinIdentityResolved(string resolvedKey)
        {
            SyncIdentityContext(forceReload: false);
        }

        internal string ResolveCurrentIdentityPartition()
        {
            if (!SignedIn) return "guest";
            string key = Online != null ? Online.CurrentIdentityKey : "";
            return string.IsNullOrEmpty(key) ? "unconfirmed" : key;
        }

        private static void DeleteAccountPartition(string partition)
        {
            if (string.IsNullOrEmpty(partition) || partition == "guest" || partition == "unconfirmed") return;
            PlayerPrefs.DeleteKey("photonvr.discovery." + partition);
            PlayerPrefs.DeleteKey(PrefKeyResumePrefix + partition);
        }

        private static bool MigratePartitionKey(string prefix, string legacy, string current)
        {
            if (string.IsNullOrEmpty(legacy) || legacy == current || !PlayerPrefs.HasKey(prefix + legacy)) return false;
            if (!PlayerPrefs.HasKey(prefix + current))
                PlayerPrefs.SetString(prefix + current, PlayerPrefs.GetString(prefix + legacy));
            PlayerPrefs.DeleteKey(prefix + legacy);
            return true;
        }

        internal void SyncIdentityContext(bool forceReload = false, bool isExplicitLogout = false)
        {
            EnsureDouyinSourceEventsBound();
            string nextPartition = isExplicitLogout ? "guest" : ResolveCurrentIdentityPartition();
            string legacy = nextPartition.StartsWith("u_", StringComparison.Ordinal) ? Online.LegacyIdentityKey : "";
            bool identitySwitched = !string.Equals(_identityPartition, nextPartition, StringComparison.Ordinal) || isExplicitLogout;
            if (!forceReload && !identitySwitched && legacy == _legacyIdentityPartition) return;

            if (isExplicitLogout)
            {
                // Logout has already invalidated the source's cached identity. Use the loaded pair.
                DeleteAccountPartition(_identityPartition);
                DeleteAccountPartition(_legacyIdentityPartition);
                DeleteAccountPartition("account");
                PlayerPrefs.Save();
            }
            else if (!string.IsNullOrEmpty(GetResumePrefKey()) && (_resumeStoreDirty || _catalogDirty))
            {
                FlushDirtyResumeStoreIfNeeded(force: true);
                SaveCatalog();
                PlayerPrefs.Save();
            }

            if (identitySwitched)
            {
                _identityEpoch++;
                _channelGuard?.CancelPendingCandidate();
                _channelSnapshots.Clear();
                DiscoveryImage.ClearCache();
                queuePanel?.ResetSessionStateForIdentityChange();
            }

            _identityPartition = nextPartition;
            _legacyIdentityPartition = legacy;
            bool migrated = MigratePartitionKey("photonvr.discovery.", legacy, nextPartition);
            migrated |= MigratePartitionKey(PrefKeyResumePrefix, legacy, nextPartition);
            if (migrated) PlayerPrefs.Save();
            LoadCatalog();
            ReloadResumeStoreForCurrentIdentity();
        }

        internal void RememberSearch(string term)
        {
            SyncIdentityContext();
            DiscoveryCatalog.Remember(_catalog.terms,term);
            _catalogDirty = true;
            SaveCatalog();
        }
        internal void ClearSearch()
        {
            _catalog.terms.Clear();
            _catalogDirty = true;
            SaveCatalog();
        }
        internal void ClearRecents()
        {
            _skipHistoryItem=_session?.CommittedItem;
            _catalog.videos.Clear();
            _resumeStore.ClearAll();
            _resumeStoreDirty = true;
            FlushDirtyResumeStoreIfNeeded(true);
            _catalogDirty = true;
            SaveCatalog();
        }
        private void LoadCatalog()
        {
            // Never fall back to a shared "account" bucket when logged-in identity is unconfirmed:
            // keep unconfirmed signed-in sessions strictly ephemeral in memory until secUid/hash resolves!
            _catalogKey = (_identityPartition == "unconfirmed" || string.IsNullOrEmpty(_identityPartition))
                ? null
                : "photonvr.discovery." + _identityPartition;
            _catalog = new RecentCatalog();
            _catalogDirty = false;
            if (string.IsNullOrEmpty(_catalogKey) || !PlayerPrefs.HasKey(_catalogKey)) return;
            try
            {
                var stored = JsonUtility.FromJson<RecentCatalog>(PlayerPrefs.GetString(_catalogKey));
                if (stored?.videos != null && stored.terms != null) _catalog = stored;
            }
            catch (ArgumentException) { Debug.LogWarning("[Discovery] Invalid device history"); }
        }
        private void SaveCatalog()
        {
            if (!_catalogDirty || string.IsNullOrEmpty(_catalogKey)) return;
            PlayerPrefs.SetString(_catalogKey,JsonUtility.ToJson(_catalog));
            _catalogDirty = false;
        }
        private void RecordVideo(MediaItem item)
        {
            if (_activeSessionIdentityEpoch != _identityEpoch) return;
            if (item == null || item.IsLive || !_resumePersistenceEnabled || (_session.ActiveSource != _localSource && !PlayingOnline)) return;
            bool online = PlayingOnline;
            var list = _catalog.videos;
            list.RemoveAll(v => v.id == item.Id && v.online == online);
            // Never persist stream URLs, session identifiers, avatar URLs or private account details.
            list.Insert(0,new RecentVideo { id=item.Id, title=DiscoveryCatalog.Short(item.Title,80),
                author=DiscoveryCatalog.Short(item.Author,36), width=item.Width, height=item.Height, online=online });
            if (list.Count > 80) list.RemoveRange(80,list.Count-80);
            _catalogDirty = true;
        }
        private void TickHistory()
        {
            if (Time.unscaledTime < _nextHistorySave) return;
            _nextHistorySave = Time.unscaledTime + 5;
            SaveCatalog();
            if (_session?.State == PlaybackState.Playing) SaveCurrentProgressInMemory();
        }
        internal async Task<List<MediaItem>> RecentItems(bool unfinished, CancellationToken ct)
        {
            SaveCurrentProgressInMemory();
            var local = await LocalItems(ct);
            var result = new List<MediaItem>();
            foreach (var row in _catalog.videos)
            {
                if (unfinished && ResumeAt(row.id) <= 0) continue;
                if (row.online)
                {
                    if (Online != null) result.Add(new MediaItem { Id=row.id, Author=row.author, Title=row.title,
                        Width=row.width, Height=row.height, Uri="" });
                }
                else
                {
                    var match = local.Find(i => i.Id == row.id);
                    if (match != null) result.Add(match);
                }
            }
            return result;
        }
        internal async Task<List<MediaItem>> LocalItems(CancellationToken ct)
        {
            if (_hasImportedVideo) return (await _localSource.LoadPageAsync("", 12, ct)).Items;
            if (_session.ActiveSource == _localSource && !_localSelection) return _session.CopyQueueSnapshot();
            if (_channelSnapshots.TryGetValue("local",out var snap) && snap.IdentityEpoch == _identityEpoch) return new List<MediaItem>(snap.Items);
            return (await _localSource.LoadPageAsync("",12,ct)).Items;
        }
        private void Browse(string view)
        {
            if (_session == null || queuePanel == null) return;
            SyncIdentityContext();
            if (view == "home" && _openTools == dockPlaybackContent) { CloseTools(); return; }
            if (_openTools == queuePanel.gameObject && queuePanel.View == view) { ExitLibrary(); return; }
            _channelGuard.CancelPendingCandidate();
            tabIndicator?.RevertToCommitted();
            ClearToast();
            ShowTools(queuePanel.gameObject);
            queuePanel.Show(this,view);
        }
        internal static int FindItemIndex(List<MediaItem> list, MediaItem target)
        {
            if (list == null || target == null) return -1;
            int idx = list.IndexOf(target);
            if (idx >= 0 || string.IsNullOrEmpty(target.Id)) return idx;
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i] != null && string.Equals(list[i].Id, target.Id, StringComparison.Ordinal)) return i;
            }
            return -1;
        }

        internal void PlaySelected(string section,string value,MediaPageResult page,int index,bool online,bool continuous)
        {
            if (index < 0 || index >= page.Items.Count || (online && Online == null)) return;
            _channelGuard.CancelPendingCandidate();
            if (section == "current")
            {
                var chosen = page.Items[index];
                var live = _session.CopyQueueSnapshot();
                int at = FindItemIndex(live, chosen);
                if (at < 0) { queuePanel.Show(this,"home"); return; }
                ExitLibrary();
                if (at != _session.CurrentIndex) _session.SelectIndex(at);
                return;
            }
            SaveActiveChannelSnapshot();
            _localSelection = !online && section != "local";
            if (online)
            {
                if (section == "recommend" || section == "followFeed")
                {
                    Online.DiscardCandidateMetadata();
                    Online.CommitChannelAfterCandidateFetch(section == "recommend" ? DouyinChannel.Recommend : DouyinChannel.Following, page.NextCursor, page.Items);
                }
                else Online.SelectCollection(section,value);
            }
            ExitLibrary();
            CommitChannelSource(online ? (IMediaSource)Online : _localSource, page, index, continuous);
            if (tabIndicator != null) tabIndicator.SetCommittedChannel(GetChannelTabIndex(GetActiveChannelKey()), immediate: false);
            RefreshHudState(forceSync:true);
        }
    }
}
