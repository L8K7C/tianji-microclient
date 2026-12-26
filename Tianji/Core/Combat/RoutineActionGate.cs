namespace Tianji.Core.Combat;

/// <summary>一次PVE例程动作所绑定的原局身份；不以当前碰巧又持有租约来替换。</summary>
internal readonly record struct RoutineBattleStamp(long StartedAt, int Generation, uint Account);

internal static class RoutineActionGate
{
    internal static bool MaySend(RoutineBattleStamp expected, RoutineBattleStamp current,
        bool inBattle, bool lease, bool byRoutine, byte combatType, bool replay, bool nativePending) =>
        expected is { StartedAt: > 0, Generation: > 0, Account: > 0 } && expected == current
        && inBattle && lease && !replay && !nativePending
        && RoutineAutoEscape.MayEscape(byRoutine, combatType);
}
