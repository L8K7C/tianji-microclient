namespace Tianji.Core.Combat;

/// <summary>
/// 天梯避开共享黑名单的每日配额。
/// 洛克王国防连续避让：一天内触发 3 次会被禁赛一天，所以默认只放行 2 次；
/// 超出后不再放弃对局（正常打），避免用户为了躲一个黑名单把号打禁赛。
/// 计数按本地日期落盘：%APPDATA%\Tianji\blacklist_avoid_quota.json。
/// </summary>
public static class BlacklistAvoidanceQuota
{
    public const int DefaultDailyLimit = 2;

    /// <summary>纯判定：今天还没用满就放行；跨天自动视为 0。</summary>
    public static bool ShouldAllow(string storedDate, int used, string today, int limit = DefaultDailyLimit)
        => limit > 0 && (storedDate != today || used < limit);

    /// <summary>取一次配额。返回 false 表示今天已经用满（调用方应正常对战，不再避让）。</summary>
    public static bool TryTake(out int usedAfter, out int limit)
    {
        limit = DefaultDailyLimit;
        string today = DateTime.Now.ToString("yyyy-MM-dd");
        string storedDate = "";
        int used = 0;
        try
        {
            string path = FilePath;
            if (File.Exists(path))
            {
                var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path));
                if (doc.RootElement.TryGetProperty("date", out var d)) storedDate = d.GetString() ?? "";
                if (doc.RootElement.TryGetProperty("used", out var u) && u.TryGetInt32(out int n)) used = n;
                if (doc.RootElement.TryGetProperty("limit", out var l) && l.TryGetInt32(out int lim) && lim > 0) limit = lim;
            }
        }
        catch { }

        if (!ShouldAllow(storedDate, used, today, limit)) { usedAfter = used; return false; }
        if (storedDate != today) used = 0;
        usedAfter = used + 1;
        try
        {
            string path = FilePath;
            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(new { date = today, used = usedAfter, limit }));
        }
        catch { }
        return true;
    }

    public static string FilePath
    {
        get
        {
            var dir = Tianji.Core.AppConfig.OwnDir;
            try { Directory.CreateDirectory(dir); } catch { }
            return Path.Combine(dir, "blacklist_avoid_quota.json");
        }
    }
}
