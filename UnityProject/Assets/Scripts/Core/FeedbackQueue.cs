using System;
using System.Collections.Generic;

namespace PhotonVR.Core
{
    public enum FeedbackPriority { Info = 0, Success = 1, Error = 2 }

    public sealed class FeedbackMessage
    {
        public readonly string Message;
        public readonly FeedbackPriority Priority;
        public readonly float DurationSec;

        internal FeedbackMessage(string message, FeedbackPriority priority, float durationSec)
        {
            Message = message;
            Priority = priority;
            DurationSec = durationSec;
        }
    }

    // Only the visible message ages. Pending messages are FIFO within each priority.
    public sealed class FeedbackQueue
    {
        public const int MaxPending = 6;
        private readonly List<FeedbackMessage> _pending = new List<FeedbackMessage>(MaxPending + 1);
        private readonly float _minimum;
        private FeedbackMessage _current;
        private float _until, _protectedUntil;

        public FeedbackQueue(float minimumSec = 1.6f)
        {
            _minimum = Math.Max(0f, minimumSec);
        }

        public void Enqueue(string message, FeedbackPriority priority, float durationSec, float now)
        {
            if (string.IsNullOrWhiteSpace(message)) return;
            durationSec = Math.Max(_minimum, durationSec);
            if (_current != null && _current.Message == message && now < _until)
            {
                if (priority < _current.Priority) priority = _current.Priority;
                _until = Math.Max(_until, now + durationSec);
                _current = new FeedbackMessage(message, priority, _until - now);
                return;
            }

            for (int i = 0; i < _pending.Count; i++)
            {
                FeedbackMessage previous = _pending[i];
                if (previous.Message != message) continue;
                durationSec = Math.Max(durationSec, previous.DurationSec);
                if (priority <= previous.Priority)
                {
                    _pending[i] = new FeedbackMessage(message, previous.Priority, durationSec);
                    Tick(now);
                    return;
                }
                _pending.RemoveAt(i);
                break;
            }

            int index = 0;
            while (index < _pending.Count && _pending[index].Priority >= priority) index++;
            _pending.Insert(index, new FeedbackMessage(message, priority, durationSec));
            Tick(now);
            if (_pending.Count > MaxPending) _pending.RemoveAt(MaxPending);
        }

        public FeedbackMessage Tick(float now)
        {
            if (_current != null && now >= _until) _current = null;
            if (_pending.Count == 0) return _current;
            FeedbackMessage next = _pending[0];
            if (_current != null && (next.Priority <= _current.Priority
                || (next.Priority != FeedbackPriority.Error && now < _protectedUntil))) return _current;

            // An error interrupts immediately. Do not replay the displaced, stale notification.
            _current = next;
            _pending.RemoveAt(0);
            _protectedUntil = now + _minimum;
            _until = now + next.DurationSec;
            return _current;
        }

        public void Clear()
        {
            _current = null;
            _pending.Clear();
            _until = _protectedUntil = 0f;
        }
    }

    public enum PlaybackFeedbackAction { None, Retry, FallbackLocal, Skip }

    public static class PlaybackFeedback
    {
        public static PlaybackFeedbackAction ActionAt(PlaybackErrorInfo error, bool postLoginFailed, int index)
        {
            if (index < 0 || index > 1) return PlaybackFeedbackAction.None;
            if (postLoginFailed) return index == 0 ? PlaybackFeedbackAction.Retry : PlaybackFeedbackAction.FallbackLocal;
            if (error == null) return PlaybackFeedbackAction.None;
            if (error.CanRetry && index-- == 0) return PlaybackFeedbackAction.Retry;
            if (error.CanFallbackToLocal && index-- == 0) return PlaybackFeedbackAction.FallbackLocal;
            if (error.CanSkip && index == 0) return PlaybackFeedbackAction.Skip;
            return PlaybackFeedbackAction.None;
        }
    }
}
