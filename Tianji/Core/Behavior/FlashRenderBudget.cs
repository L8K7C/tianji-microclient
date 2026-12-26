namespace Tianji.Core.Behavior;

/// <summary>连续完整慢窗口后临时减轻绘制负载；不修改舞台帧率、动画倍率或用户配置。</summary>
internal sealed class FlashRenderBudget
{
    private long _battleAt;
    private int _slowWindows;
    private int _qualityLimit = 2;

    /// <returns>旧局存在画质上限，需要按当前用户设置恢复。</returns>
    internal bool SetBattle(long battleAt)
    {
        if (_battleAt == battleAt) return false;
        bool restore = _qualityLimit < 2;
        _battleAt = battleAt;
        _slowWindows = 0;
        _qualityLimit = 2;
        return restore;
    }

    internal void Interrupt() => _slowWindows = 0;

    internal string LimitQuality(string preferred) => Rank(preferred) >= 0 && Rank(preferred) > _qualityLimit
        ? Quality(_qualityLimit) : preferred;

    internal string? Observe(long battleAt, bool eligible, FlashPlaybackState? clock,
        FlashPerformanceSample? sample, string? actualQuality)
    {
        SetBattle(battleAt);
        if (!eligible || battleAt <= 0 || clock is not { BattleState: 1, StageRate: >= 24 and <= 240 } state ||
            state.LadderPhase == 1 || sample is not { ElapsedMs: >= 4000 and <= 10000 } window ||
            window.Frames * 1000m >= state.StageRate * 0.85m * window.ElapsedMs || Rank(actualQuality) < 0)
        {
            Interrupt();
            return null;
        }
        if (++_slowWindows < 2) return null;
        Interrupt();
        int current = Rank(actualQuality);
        if (current <= 0) return null;
        _qualityLimit = Math.Max(0, Math.Min(_qualityLimit, current) - 1);
        return Quality(_qualityLimit);
    }

    private static int Rank(string? quality) => quality?.Trim().ToLowerInvariant() switch
    {
        "low" => 0, "medium" => 1, "high" or "best" => 2, _ => -1,
    };
    private static string Quality(int rank) => rank switch { 0 => "low", 1 => "medium", _ => "high" };
}
