namespace Tianji.Core.Behavior;

/// <summary>只对尚无回执的匹配请求留证；超时不是判负依据，也不授权自动脱战。</summary>
public static class MatchGuardPolicy
{
    public static bool ShouldReport(long now, long requested, long handled, long replied, long closed,
        bool inBattle, bool routine, bool replaying) =>
        !inBattle && !routine && !replaying && requested > 0 && requested != handled
        && replied < requested && closed < requested && now >= requested && now - requested >= 5000;
}
