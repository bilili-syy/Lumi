using System;
using System.Threading;
using System.Threading.Tasks;

namespace PhotonVR.Core
{
    public enum ChannelSwitchOutcome
    {
        Committed = 0,
        NoOpAlreadyActive = 1,
        BlockedNeedLogin = 2,
        BlockedServiceUnavailable = 3,
        CandidateFailedPreservedCurrent = 4,
        CandidateCanceled = 5
    }

    /// <summary>
    /// R2 Atomic Channel Switch & Auth Guard Coordinator (Pure C#, fully unit-testable).
    /// - Blocks unauthenticated Following switches BEFORE touching active playback, queue, cursor, or ambient glow.
    /// - Coalesces repeated clicks on the already-active channel (and cancels any pending candidate switch to another channel).
    /// - Fetches candidate first page in isolation when switching channels while logged in; commits atomically ONLY on valid items.
    /// </summary>
    public sealed class ChannelSwitchGuard
    {
        private long _candidateSeq;
        private string _pendingCandidateKey = "";
        private CancellationTokenSource _candidateCts;

        public bool HasPendingCandidate { get { return !string.IsNullOrEmpty(_pendingCandidateKey); } }
        public string PendingCandidateKey { get { return _pendingCandidateKey; } }

        public void CancelPendingCandidate()
        {
            _candidateSeq++;
            _pendingCandidateKey = "";
            if (_candidateCts != null)
            {
                try { _candidateCts.Cancel(); } catch { }
                try { _candidateCts.Dispose(); } catch { }
                _candidateCts = null;
            }
        }

        public async Task<ChannelSwitchOutcome> RequestChannelSwitchAsync(
            string targetKey,
            string currentActiveKey,
            bool currentHasValidSession,
            bool requiresLogin,
            bool isBridgeAvailable,
            bool isLoggedIn,
            bool forceExplicitReload,
            Func<CancellationToken, Task<MediaPageResult>> fetchCandidateFirstPage,
            Action<MediaPageResult> commitCandidatePage,
            Action<string> showToast,
            int timeoutMs = 10000)
        {
            // A rejected click still supersedes the previous request. Leave active playback alone.
            if (HasPendingCandidate && (!isBridgeAvailable || (requiresLogin && !isLoggedIn)))
                CancelPendingCandidate();
            if (!isBridgeAvailable)
            {
                if (showToast != null) showToast("当前构建未启用在线频道");
                return ChannelSwitchOutcome.BlockedServiceUnavailable;
            }

            // 1. Auth guard FIRST — zero mutation to active channel, playback, queue, or ambient!
            if (requiresLogin && !isLoggedIn)
            {
                if (showToast != null) showToast("登录后可查看关注");
                return ChannelSwitchOutcome.BlockedNeedLogin;
            }

            // 2. Duplicate click on already-active channel: cancel any pending switch to another channel and stay put!
            if (!forceExplicitReload && currentHasValidSession && string.Equals(targetKey, currentActiveKey, StringComparison.Ordinal))
            {
                if (!string.IsNullOrEmpty(_pendingCandidateKey) && !string.Equals(_pendingCandidateKey, targetKey, StringComparison.Ordinal))
                {
                    CancelPendingCandidate();
                }
                return ChannelSwitchOutcome.NoOpAlreadyActive;
            }

            // 3. Coalesce duplicate clicks on the same in-flight candidate target
            if (!forceExplicitReload && string.Equals(_pendingCandidateKey, targetKey, StringComparison.Ordinal))
            {
                return ChannelSwitchOutcome.NoOpAlreadyActive;
            }

            // 4. Launch isolated candidate first-page fetch (does NOT interrupt active playback!)
            CancelPendingCandidate();
            long mySeq = ++_candidateSeq;
            _pendingCandidateKey = targetKey;
            var cts = new CancellationTokenSource();
            _candidateCts = cts;

            try
            {
                Task<MediaPageResult> fetchTask = fetchCandidateFirstPage(cts.Token);
                Task completed = timeoutMs > 0
                    ? await Task.WhenAny(fetchTask, Task.Delay(timeoutMs, cts.Token))
                    : fetchTask;

                if (mySeq != _candidateSeq || cts.IsCancellationRequested)
                {
                    return ChannelSwitchOutcome.CandidateCanceled;
                }

                if (completed != fetchTask)
                {
                    try { cts.Cancel(); } catch { }
                    if (showToast != null) showToast("频道加载超时，继续播放当前视频");
                    return ChannelSwitchOutcome.CandidateFailedPreservedCurrent;
                }

                MediaPageResult page = await fetchTask;
                if (mySeq != _candidateSeq || cts.IsCancellationRequested)
                {
                    return ChannelSwitchOutcome.CandidateCanceled;
                }

                if (page == null || page.Error != PlaybackErrorKind.None || page.Items == null || page.Items.Count == 0)
                {
                    string msg = (page != null && !string.IsNullOrEmpty(page.ErrorMessage))
                        ? page.ErrorMessage
                        : "该频道暂无可播内容";
                    if (showToast != null) showToast(msg);
                    return ChannelSwitchOutcome.CandidateFailedPreservedCurrent;
                }

                if (commitCandidatePage != null)
                {
                    commitCandidatePage(page);
                }
                return ChannelSwitchOutcome.Committed;
            }
            catch (OperationCanceledException)
            {
                return ChannelSwitchOutcome.CandidateCanceled;
            }
            catch (Exception)
            {
                if (mySeq != _candidateSeq) return ChannelSwitchOutcome.CandidateCanceled;
                if (showToast != null)
                {
                    showToast("频道切换失败，继续播放当前视频");
                }
                return ChannelSwitchOutcome.CandidateFailedPreservedCurrent;
            }
            finally
            {
                if (mySeq == _candidateSeq)
                {
                    _pendingCandidateKey = "";
                    if (_candidateCts == cts) _candidateCts = null;
                }
                try { cts.Dispose(); } catch { }
            }
        }
    }
}
