namespace Tianji.Core.Combat;

/// <summary>
/// 「动作发出去 4 秒没回包就自动脱战」的准入（用户 2026-11-07 明令）。
///
/// 只允许：**例程自己开的那一场** + 野怪/NPC（combatType 1 / 2）。
/// 天梯(17) / 自由对战 / 系别(21) / 玩家对战(3) / 类型未知(0) —— 一律不许自动逃。
///
/// 证据：RecoveryPolicy（17 天梯、3 玩家对战）、RecordPolicy（17 天梯）、
/// ResistSwapRefresh（17、21 受保护）。3 还没细分自由/系别，按 PvP 处理最安全。
/// </summary>
public static class RoutineAutoEscape
{
    public const int SilentMs = 4000;

    /// <summary>PvP 场：天梯 17、玩家对战 3、系别 21。</summary>
    public static bool IsPlayerBattle(byte combatType) => combatType is 3 or 17 or 21;

    /// <summary>只有「例程自己开的野怪场」才允许静默自动脱战。</summary>
    public static bool MayEscape(bool currentBattleByRoutine, byte combatType) =>
        currentBattleByRoutine && combatType is 1 or 2;

    /// <summary>拒发原因（写日志用）；放行时返回空串。</summary>
    public static string Why(bool currentBattleByRoutine, byte combatType)
    {
        if (MayEscape(currentBattleByRoutine, combatType)) return "";
        if (!currentBattleByRoutine) return $"这场不是例程开的（combatType={combatType}）";
        return IsPlayerBattle(combatType)
            ? $"玩家对战（combatType={combatType}），不自动逃"
            : $"类型未知（combatType={combatType}），不自动逃";
    }
}
