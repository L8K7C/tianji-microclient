namespace Tianji.Core.Behavior;

/// <summary>
/// 渲染策略（基础设置 → 播放控制 → 渲染策略）：给面板重绘做节流。
/// 标准 30fps / 丝滑 60fps / 极限不节流。
/// </summary>
public static class RepaintPolicy
{
    public static int IntervalMs(int frameRateMode) => frameRateMode switch
    {
        0 => 33,   // 标准
        1 => 16,   // 丝滑（原版默认）
        2 => 0,    // 极限
        _ => 16,
    };

    public static string Name(int frameRateMode) => frameRateMode switch
    {
        0 => "标准",
        1 => "丝滑",
        2 => "极限",
        _ => "丝滑",
    };

    public static bool ShouldRepaint(int frameRateMode, long msSinceLast, bool dirty = true)
    {
        if (!dirty) return false;
        var interval = IntervalMs(frameRateMode);
        return interval <= 0 || msSinceLast >= interval;
    }
}
