namespace Tianji.Core.Net;

public enum GuideCacheItemState { Removed, Preserved, Unreadable, QueryFailed, DeleteFailed }

/// <summary>旧版已知坏缓存修复独立于网络和指南模式。未知和占用条目保留。</summary>
public readonly record struct GuideCacheRepairReport(int Removed, int Preserved, int Unreadable,
    int QueryFailed, int DeleteFailed, bool ScanComplete)
{
    public int Pending => Unreadable + QueryFailed + DeleteFailed;
    public string Summary => $"旧版指南缓存：已清理{Removed}项，保留{Preserved}项，待重试{Pending}项"
        + (ScanComplete ? "" : "；扫描未完成");
    public string Warning => Pending == 0 && ScanComplete ? "" :
        $"旧共享缓存已保留{Pending}项待重试" + (ScanComplete ? "" : "，扫描未完成") + "（未改动其他内容）";
}

public static class GuideCacheRepair
{
    /// <summary>只遍历指南共享键；单项失败继续，不将不可读内容视为已知污染。</summary>
    public static GuideCacheRepairReport Clean(IEnumerable<string> urls, bool scanComplete,
        Func<string, GuideCacheItemState> repair)
    {
        int removed = 0, preserved = 0, unreadable = 0, query = 0, delete = 0;
        foreach (string url in urls.Where(GuideResourcePolicy.IsSharedGuideUrl).Distinct(StringComparer.Ordinal))
        {
            GuideCacheItemState result;
            try { result = repair(url); }
            catch { result = GuideCacheItemState.QueryFailed; }
            switch (result)
            {
                case GuideCacheItemState.Removed: removed++; break;
                case GuideCacheItemState.Preserved: preserved++; break;
                case GuideCacheItemState.Unreadable: unreadable++; break;
                case GuideCacheItemState.QueryFailed: query++; break;
                case GuideCacheItemState.DeleteFailed: delete++; break;
                default: query++; break;
            }
        }
        return new(removed, preserved, unreadable, query, delete, scanComplete);
    }
}
