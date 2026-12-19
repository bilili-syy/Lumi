using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;

namespace PhotonVR.Core
{
    public enum TelemetryStage
    {
        InputAccepted = 0,
        FeedbackVisible = 1,
        PageRequestStart = 2,
        PageRequestReturn = 3,
        CacheHit = 4,
        CacheDownloadStart = 5,
        CacheFileReady = 6,
        CacheCanceled = 7,
        PrepareCalled = 8,
        PrepareCompleted = 9,
        FirstFrameSubmitted = 10,
        FirstFrameRendered = 11,
        TransitionComplete = 12,
        SwitchCanceled = 13,
        SwitchFailed = 14,
        TabClicked = 15,
        TabIndicatorSettled = 16,
        HudManualHide = 17,
        HudWake = 18
    }

    public struct TelemetryRecord
    {
        public long SequenceId;
        public long SelectionSeq;
        public long AttemptSeq;
        public TelemetryStage Stage;
        public double TimestampMs;
        public double StageDeltaMs;
        public int AuxCode; // Anonymous numeric code (e.g. cache bucket, retry index, source kind) - NEVER media IDs/URLs/PII
    }

    public struct LatencyStats
    {
        public int Count;
        public double P50Ms;
        public double P95Ms;
        public double MaxMs;
    }

    /// <summary>
    /// Q0 Privacy-Safe Monotonic Stage Telemetry & Ring Buffer (Pure C#, zero per-frame logging).
    /// - Uses Stopwatch monotonic clock with anonymous monotonic sequence IDs only.
    /// - NEVER stores media IDs, URLs, titles, accounts, comments, or IP addresses.
    /// - Computes exact ceil(0.95 * n) P95 summaries on demand.
    /// - Can be completely disabled via Enabled = false with negligible overhead.
    /// </summary>
    public sealed class PlaybackTelemetry
    {
        public const int DefaultCapacity = 512;

        private readonly TelemetryRecord[] _ring;
        private readonly Dictionary<long, double> _selectionStartMs = new Dictionary<long, double>();
        private readonly Dictionary<long, double> _selectionCacheReadyMs = new Dictionary<long, double>();
        private readonly List<double> _inputToFeedbackMs = new List<double>();
        private readonly List<double> _inputToFirstRenderMs = new List<double>();
        private readonly List<double> _fileReadyToRenderMs = new List<double>();
        private readonly List<double> _tabClickToFeedbackMs = new List<double>();
        private readonly List<double> _hudActionMs = new List<double>();
        private readonly Stopwatch _clock = Stopwatch.StartNew();

        private int _writeCursor;
        private int _count;
        private long _globalSeq;

        public bool Enabled { get; set; }
        public int CanceledInputCount { get; private set; }
        public int FailedSwitchCount { get; private set; }
        public int RetryAttemptCount { get; private set; }
        public int RecordedEventCount { get { return _count; } }

        // Optional Q0 fault injection (default 0 / false in production; only enabled explicitly during QA tests)
        public int SyntheticDelayMs { get; set; }
        public bool InjectNextPrepareTimeout { get; set; }
        public bool InjectNextEmptyPage { get; set; }

        public PlaybackTelemetry(int capacity = DefaultCapacity, bool enabled = true)
        {
            _ring = new TelemetryRecord[Math.Max(32, capacity)];
            Enabled = enabled;
        }

        public double NowMs()
        {
            return _clock.Elapsed.TotalMilliseconds;
        }

        public void Record(TelemetryStage stage, long selectionSeq, long attemptSeq = 0, double explicitDeltaMs = -1.0, int auxCode = 0)
        {
            if (!Enabled) return;

            double now = NowMs();
            double delta = explicitDeltaMs;

            switch (stage)
            {
                case TelemetryStage.InputAccepted:
                    if (selectionSeq > 0)
                    {
                        _selectionStartMs[selectionSeq] = now;
                        TrimDictionaryIfLarge(_selectionStartMs);
                    }
                    break;

                case TelemetryStage.FeedbackVisible:
                    if (delta < 0.0 && selectionSeq > 0)
                    {
                        double startFb;
                        if (_selectionStartMs.TryGetValue(selectionSeq, out startFb))
                        {
                            delta = Math.Max(0.0, now - startFb);
                        }
                    }
                    if (delta >= 0.0) _inputToFeedbackMs.Add(delta);
                    break;

                case TelemetryStage.CacheHit:
                case TelemetryStage.CacheFileReady:
                    if (selectionSeq > 0)
                    {
                        _selectionCacheReadyMs[selectionSeq] = now;
                        TrimDictionaryIfLarge(_selectionCacheReadyMs);
                    }
                    break;

                case TelemetryStage.FirstFrameRendered:
                    if (delta < 0.0 && selectionSeq > 0)
                    {
                        double startRender;
                        if (_selectionStartMs.TryGetValue(selectionSeq, out startRender))
                        {
                            delta = Math.Max(0.0, now - startRender);
                        }
                    }
                    if (delta >= 0.0) _inputToFirstRenderMs.Add(delta);
                    if (selectionSeq > 0)
                    {
                        double readyAt;
                        if (_selectionCacheReadyMs.TryGetValue(selectionSeq, out readyAt))
                        {
                            _fileReadyToRenderMs.Add(Math.Max(0.0, now - readyAt));
                        }
                    }
                    break;

                case TelemetryStage.SwitchCanceled:
                    CanceledInputCount++;
                    break;

                case TelemetryStage.SwitchFailed:
                    FailedSwitchCount++;
                    break;

                case TelemetryStage.PrepareCalled:
                    if (auxCode > 0) RetryAttemptCount++;
                    break;

                case TelemetryStage.TabClicked:
                    if (delta >= 0.0) _tabClickToFeedbackMs.Add(delta);
                    break;

                case TelemetryStage.HudManualHide:
                case TelemetryStage.HudWake:
                    if (delta >= 0.0) _hudActionMs.Add(delta);
                    break;
            }

            _ring[_writeCursor] = new TelemetryRecord
            {
                SequenceId = ++_globalSeq,
                SelectionSeq = selectionSeq,
                AttemptSeq = attemptSeq,
                Stage = stage,
                TimestampMs = now,
                StageDeltaMs = delta,
                AuxCode = auxCode
            };
            _writeCursor = (_writeCursor + 1) % _ring.Length;
            if (_count < _ring.Length) _count++;
        }

        public static LatencyStats ComputeStats(IList<double> samples)
        {
            if (samples == null || samples.Count == 0)
            {
                return default(LatencyStats);
            }
            var sorted = new double[samples.Count];
            for (int i = 0; i < samples.Count; i++) sorted[i] = samples[i];
            Array.Sort(sorted);

            int n = sorted.Length;
            int idx50 = Math.Max(0, Math.Min(n - 1, (int)Math.Ceiling(0.50 * n) - 1));
            int idx95 = Math.Max(0, Math.Min(n - 1, (int)Math.Ceiling(0.95 * n) - 1));
            return new LatencyStats
            {
                Count = n,
                P50Ms = sorted[idx50],
                P95Ms = sorted[idx95],
                MaxMs = sorted[n - 1]
            };
        }

        public LatencyStats GetInputToFeedbackStats() { return ComputeStats(_inputToFeedbackMs); }
        public LatencyStats GetInputToFirstRenderStats() { return ComputeStats(_inputToFirstRenderMs); }
        public LatencyStats GetFileReadyToRenderStats() { return ComputeStats(_fileReadyToRenderMs); }
        public LatencyStats GetTabFeedbackStats() { return ComputeStats(_tabClickToFeedbackMs); }
        public LatencyStats GetHudActionStats() { return ComputeStats(_hudActionMs); }

        public string BuildAnonymousSummary()
        {
            var fb = GetInputToFeedbackStats();
            var fr = GetInputToFirstRenderStats();
            var dr = GetFileReadyToRenderStats();
            var tab = GetTabFeedbackStats();
            var hud = GetHudActionStats();
            var sb = new StringBuilder(256);
            sb.AppendFormat("[PhotonQ0] events={0} canceled={1} failed={2} retries={3}", _count, CanceledInputCount, FailedSwitchCount, RetryAttemptCount);
            sb.AppendFormat(" | input->fb(n={0},p50={1:F1}ms,p95={2:F1}ms,max={3:F1}ms)", fb.Count, fb.P50Ms, fb.P95Ms, fb.MaxMs);
            sb.AppendFormat(" | input->render(n={0},p50={1:F1}ms,p95={2:F1}ms,max={3:F1}ms)", fr.Count, fr.P50Ms, fr.P95Ms, fr.MaxMs);
            sb.AppendFormat(" | ready->render(n={0},p50={1:F1}ms,p95={2:F1}ms,max={3:F1}ms)", dr.Count, dr.P50Ms, dr.P95Ms, dr.MaxMs);
            sb.AppendFormat(" | tab(n={0},p95={1:F1}ms) | hud(n={2},p95={3:F1}ms)", tab.Count, tab.P95Ms, hud.Count, hud.P95Ms);
            return sb.ToString();
        }

        public void Reset()
        {
            _writeCursor = 0;
            _count = 0;
            CanceledInputCount = 0;
            FailedSwitchCount = 0;
            RetryAttemptCount = 0;
            _selectionStartMs.Clear();
            _selectionCacheReadyMs.Clear();
            _inputToFeedbackMs.Clear();
            _inputToFirstRenderMs.Clear();
            _fileReadyToRenderMs.Clear();
            _tabClickToFeedbackMs.Clear();
            _hudActionMs.Clear();
        }

        private static void TrimDictionaryIfLarge(Dictionary<long, double> dict)
        {
            if (dict.Count > 128)
            {
                dict.Clear();
            }
        }
    }
}
