namespace PhotonVR.Core
{
    public enum SearchSortType
    {
        Default = 0,
        MostLiked = 1,
        Latest = 2
    }

    public enum SearchPublishTime
    {
        Any = 0,
        Day = 1,
        Week = 7,
        HalfYear = 182
    }

    public static class SearchFilters
    {
        public static SearchSortType NextSort(SearchSortType current)
        {
            switch (current)
            {
                case SearchSortType.Default: return SearchSortType.MostLiked;
                case SearchSortType.MostLiked: return SearchSortType.Latest;
                default: return SearchSortType.Default;
            }
        }

        public static SearchPublishTime NextPublishTime(SearchPublishTime current)
        {
            switch (current)
            {
                case SearchPublishTime.Any: return SearchPublishTime.Day;
                case SearchPublishTime.Day: return SearchPublishTime.Week;
                case SearchPublishTime.Week: return SearchPublishTime.HalfYear;
                default: return SearchPublishTime.Any;
            }
        }

        public static string SortLabel(SearchSortType sort)
        {
            switch (sort)
            {
                case SearchSortType.MostLiked: return "最多点赞";
                case SearchSortType.Latest: return "最新发布";
                default: return "综合排序";
            }
        }

        public static string PublishTimeLabel(SearchPublishTime publishTime)
        {
            switch (publishTime)
            {
                case SearchPublishTime.Day: return "一天内";
                case SearchPublishTime.Week: return "一周内";
                case SearchPublishTime.HalfYear: return "半年内";
                default: return "全部时间";
            }
        }

        public static bool IsFiltered(SearchSortType sort, SearchPublishTime publishTime)
        {
            return sort != SearchSortType.Default || publishTime != SearchPublishTime.Any;
        }
    }

    public static class SearchPaginationHelper
    {
        public const int PageSize = 8;
        public const int MaxExtraFetches = 2;

        public static bool ShouldAutoFetchMore(int visibleCountAfterBatch, bool hasMore, int extraFetchesDone)
        {
            return visibleCountAfterBatch < PageSize && hasMore && extraFetchesDone < MaxExtraFetches;
        }
    }
}
