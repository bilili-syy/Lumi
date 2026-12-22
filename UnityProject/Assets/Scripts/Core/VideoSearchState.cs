using System;

namespace PhotonVR.Core
{
    public enum SearchScope { OnlineVideo, LiveRoom, CurrentQueue }

    public sealed class SearchEditState
    {
        private float _openGraceUntil;
        private bool _seenVisible;

        public void Begin(float now)
        {
            _seenVisible = false;
            _openGraceUntil = now + .75f;
        }

        public void MarkVisible() { _seenVisible = true; }

        public bool AcceptDismissal(float now)
        {
            return _seenVisible || now >= _openGraceUntil;
        }

        public static bool FilterWhileTyping(SearchScope scope)
        {
            return scope == SearchScope.CurrentQueue;
        }
    }

    public sealed class VideoSearchState
    {
        private float _searchCooldownUntil;
        public bool LoginRequired { get; private set; }
        public bool Risk { get; private set; }
        public bool ShowSwitchToQueue { get { return LoginRequired || Risk; } }

        public void Apply(bool loginRequired, string errorKind, long cooldownSec, float now)
        {
            LoginRequired = loginRequired || errorKind == "login";
            Risk = !LoginRequired && errorKind == "risk";
            _searchCooldownUntil = Risk && cooldownSec > 0 ? now + cooldownSec : 0f;
        }

        public void Reset()
        {
            LoginRequired = Risk = false;
            _searchCooldownUntil = 0f;
        }

        public int RemainingSeconds(float now)
        {
            return (int)Math.Ceiling(Math.Max(0f, _searchCooldownUntil - now));
        }

        public bool CanSubmit(float now)
        {
            return RemainingSeconds(now) == 0;
        }

        public string Message(float now, string fallback)
        {
            if (LoginRequired) return "请先登录抖音后再搜索";
            if (!Risk) return fallback;
            int seconds = RemainingSeconds(now);
            if (seconds > 0) return "搜索触发抖音安全验证，请 " + seconds + " 秒后再试";
            return _searchCooldownUntil > 0f ? "冷却已结束，可以重新搜索" : "搜索触发抖音安全验证，请稍后再试";
        }
    }
}
