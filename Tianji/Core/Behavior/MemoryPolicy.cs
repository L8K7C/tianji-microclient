namespace Tianji.Core.Behavior;

/// <summary>
/// 内存自动优化决策（基础设置 → 游戏选项 → 内存管理）。
/// 纯函数：输入工作集/目标/周期，输出"这一次要不要压工作集"，不碰进程。
/// </summary>
public readonly record struct MemoryPlan(
    bool Trim,
    long WorkingSet,
    long Target,
    long Threshold,
    long IdleMs,
    string Reason);

public static class MemoryPolicy
{
    public const long Mb = 1024L * 1024L;

    /// <summary>原版 IdealWorkingSize 的默认值（MB）。</summary>
    public const int DefaultIdealMb = 400;

    /// <summary>周期下限 0.5s、上限 1h；原版配置值是毫秒。</summary>
    public const int MinCycleMs = 500;
    public const int MaxCycleMs = 3_600_000;

    /// <summary>超目标多少才压：至少 10%，且不少于 16MB，避免目标线附近反复抖动。</summary>
    public static long Margin(long target) => Math.Max(target / 10, 16 * Mb);

    /// <summary>IdealWorkingSize=0 视为"自动"，退回默认 400MB。</summary>
    public static long TargetBytes(int idealMb)
    {
        var mb = idealMb <= 0 ? DefaultIdealMb : Math.Clamp(idealMb, 1, 65536);
        return mb * Mb;
    }

    public static int ClampCycle(int cycleMs) => Math.Clamp(cycleMs, MinCycleMs, MaxCycleMs);

    public static bool HoldForBattleTransition(long now, long lastBattleAt, long matchRequestedAt) =>
        (lastBattleAt > 0 && now - lastBattleAt is >= 0 and < 15_000) ||
        (matchRequestedAt > 0 && now - matchRequestedAt is >= 0 and < 60_000);

    /// <param name="hold">
    /// 战斗、回放或战斗切换期间 = true：一律不压。EmptyWorkingSet 会把 Flash 已加载的动画/贴图页挤出工作集，
    /// 下一帧全是缺页，表现为动画中途顿一下。
    /// 暂缓期间保留原优化周期，窗口结束后按原阈值判断。
    /// </param>
    public static MemoryPlan Evaluate(long workingSet, bool auto, int idealMb, int cycleMs, long idleMs, bool hold = false)
    {
        long target = TargetBytes(idealMb);
        long threshold = target + Margin(target);
        int cycle = ClampCycle(cycleMs);

        if (!auto) return new MemoryPlan(false, workingSet, target, threshold, idleMs, "off");
        if (hold) return new MemoryPlan(false, workingSet, target, threshold, idleMs, "battle");
        if (idleMs < cycle) return new MemoryPlan(false, workingSet, target, threshold, idleMs, "cycle");
        if (workingSet <= threshold) return new MemoryPlan(false, workingSet, target, threshold, idleMs, "under");
        return new MemoryPlan(true, workingSet, target, threshold, idleMs, "over");
    }

    /// <summary>手动「优化内存」按钮：跳过周期与目标，直接压一次。</summary>
    public static MemoryPlan Manual(long workingSet, int idealMb)
    {
        long target = TargetBytes(idealMb);
        return new MemoryPlan(true, workingSet, target, target + Margin(target), 0, "manual");
    }

    public static string Describe(MemoryPlan p) => p.Reason switch
    {
        "off" => "内存自动优化已关闭",
        "battle" => "战斗中不优化内存（脱战后再压）",
        "cycle" => "未到优化周期（" + ClampCycle((int)p.IdleMs) + "ms）",
        "under" => "内存 " + FormatMb(p.WorkingSet) + "，未超过 " + FormatMb(p.Threshold),
        "over" => "内存 " + FormatMb(p.WorkingSet) + " → 压到 " + FormatMb(p.Target),
        "manual" => "内存 " + FormatMb(p.WorkingSet) + " 已优化",
        _ => p.Reason,
    };

    public static string FormatMb(long bytes) => (bytes / (double)Mb).ToString("F1") + "MB";
}
