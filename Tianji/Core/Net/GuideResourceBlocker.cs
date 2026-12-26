namespace Tianji.Core.Net;

public static class GuideResourceBlocker
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    public static GuideCacheRepairReport LastRepair { get; private set; }
    public static async Task<GuideCacheRepairReport> RepairLegacyAsync(CancellationToken ct = default)
    {
        await Gate.WaitAsync(ct);
        try
        {
            var report = await Task.Run(RestoreLegacyCache, ct).ConfigureAwait(false);
            LastRepair = report;
            return report;
        }
        finally { Gate.Release(); }
    }
    private static GuideCacheRepairReport RestoreLegacyCache()
    {
        var entries = CacheProbe.EnumerateChecked(100000, out bool complete);
        return GuideCacheRepair.Clean(entries.Select(x => x.Url), complete, url =>
        {
            var state = GuideCacheItemState.Preserved;
            var result = CacheInjector.TryDeleteChecked(url, () =>
            {
                if (!CacheProbe.TryQuery(url, out var current, out string error))
                { state = GuideCacheItemState.QueryFailed; return (false, error); }
                if (!current.Hit || current.Size <= 0 || current.Size > 2 * 1024 * 1024) return (false, "");
                byte[] body;
                try { body = File.ReadAllBytes(current.LocalFile); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                { state = GuideCacheItemState.Unreadable; return (false, "指南旧缓存仍被占用"); }
                return (GuideResourcePolicy.IsLegacyPollution(url, body), "");
            });
            if (result.Removed) return GuideCacheItemState.Removed;
            return !result.Success && state == GuideCacheItemState.Preserved ? GuideCacheItemState.DeleteFailed : state;
        });
    }
}
