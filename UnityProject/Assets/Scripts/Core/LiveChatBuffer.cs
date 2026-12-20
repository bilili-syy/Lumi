using System;
using System.Collections.Generic;

namespace PhotonVR.Core
{
    /// <summary>
    /// Pure C# bounded ring buffer and pending danmaku queue for live stream chat messages.
    /// Zero UnityEngine references so PhotonVR.Core stays standalone-testable.
    /// </summary>
    public sealed class LiveChatBuffer
    {
        public const int MaxMessages = 200;
        public const int MaxPendingDanmaku = 64;

        private readonly List<LiveChatMessage> _messages = new List<LiveChatMessage>();
        private readonly Queue<LiveChatMessage> _pendingDanmaku = new Queue<LiveChatMessage>();

        public int Version { get; private set; }
        public IReadOnlyList<LiveChatMessage> Messages { get { return _messages; } }

        public bool Push(LiveChatMessage msg, double nowSec)
        {
            if (msg == null)
            {
                return false;
            }

            string cleanText = DanmakuTimeline.Clean(msg.Text);
            if (cleanText.Length == 0)
            {
                return false;
            }

            long tsMs = msg.TimestampMs;
            if (tsMs <= 0 && nowSec > 0.0 && !double.IsNaN(nowSec) && !double.IsInfinity(nowSec))
            {
                tsMs = (long)(nowSec * 1000.0);
            }

            var entry = new LiveChatMessage
            {
                RoomId = msg.RoomId ?? "",
                Author = CleanAuthor(msg.Author),
                Text = cleanText,
                TimestampMs = tsMs
            };

            while (_messages.Count >= MaxMessages)
            {
                _messages.RemoveAt(0);
            }
            _messages.Add(entry);

            while (_pendingDanmaku.Count >= MaxPendingDanmaku)
            {
                _pendingDanmaku.Dequeue();
            }
            _pendingDanmaku.Enqueue(entry);

            Version++;
            return true;
        }

        public bool TryDequeueDanmaku(out LiveChatMessage msg)
        {
            if (_pendingDanmaku.Count > 0)
            {
                msg = _pendingDanmaku.Dequeue();
                return true;
            }
            msg = null;
            return false;
        }

        public void Clear()
        {
            _messages.Clear();
            _pendingDanmaku.Clear();
            Version++;
        }

        private static string CleanAuthor(string author)
        {
            if (string.IsNullOrWhiteSpace(author))
            {
                return "";
            }
            return author.Replace('\n', ' ').Replace('\r', ' ').Replace('\t', ' ').Trim();
        }
    }
}
