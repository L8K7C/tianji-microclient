namespace Tianji.Core.Combat;

public enum RankLookupMiss { NoRecord, Unauthorized, Unavailable }

public static class RankLookupFeedback
{
    public static RankLookupMiss FromStatus(string status) => status.StartsWith("401", StringComparison.Ordinal)
        || status.StartsWith("403", StringComparison.Ordinal) ? RankLookupMiss.Unauthorized
        : status.StartsWith("204", StringComparison.Ordinal) ? RankLookupMiss.NoRecord : RankLookupMiss.Unavailable;

    public static string Missing(byte mode, bool checking, bool authorized, RankLookupMiss reason)
    {
        string name = mode == 21 ? "系别段位" : "天梯段位";
        if (checking) return name + "查询中";
        if (!authorized) return name + "·未开启共享查询";
        return name + (reason == RankLookupMiss.Unauthorized ? "·共享授权失效"
            : reason == RankLookupMiss.Unavailable ? "·查询失败" : "·暂无共享记录");
    }
}
