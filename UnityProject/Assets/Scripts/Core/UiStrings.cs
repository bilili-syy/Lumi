namespace PhotonVR.Core
{
    public static class UiStrings
    {
        public const string Sep = " · ";
        public const string Loading = "正在加载…";
        public const string LoadingComments = "正在加载评论…";
        public const string SearchingOnline = "正在搜索抖音全站…";
        public const string SearchingLive = "正在搜索直播间…";
        public const string LiveNow = "直播中";
        public const string Retry = "重试";
        public const string Skip = "跳过";
        public const string FallbackLocal = "切本地";
        public const string Back = "返回";
        public const string Close = "×";
        public const string CloseHint = "按 B 或 × 关闭";
        public const string ScrollHint = "摇杆/拖拽滚动";
        public const string LoadListFailed = "视频列表加载失败，请重试";
        public const string PlaybackFailed = "视频播放失败，请重试";
        public const string LoadLiveFailed = "直播列表加载失败，请重试";
        public const string SearchLiveFailed = "直播搜索失败，请重试";
        public const string LivePlaybackFailed = "直播播放失败，请重试";
        public const string LoadCommentsFailed = "评论加载失败，请重试";
        public const string LoadMoreFailed = "加载更多失败，请重试";
        public const string PostLoginFailed = "已登录，视频列表加载失败";
        public const string RefreshDetecting = "刷新率" + Sep + "检测中";
        public const string GlowOff = "流光：关";
        public const string GlowSoft = "流光：柔和";
        public const string GlowStandard = "流光：标准";

        public static string Resend(int seconds)
        {
            return seconds > 0 ? "重新发送（" + seconds + " 秒）" : "重新发送";
        }
    }
}
