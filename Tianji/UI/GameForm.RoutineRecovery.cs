using Tianji.Core.Combat;

namespace Tianji.UI;

public sealed partial class GameForm
{
    /// <summary>
    /// 返回 false = 没清掉，调用方应停手（连点会把服务端那场一直续着）。
    /// </summary>
    private async Task<bool> ClearStuckBattleIfAny(string who)
    {
        var b = _battle;
        if (b is null || !b.ServerBattleStuck) return true;
        SetStatus(who + "：服务端还在上一场对局里（0x3D），先强制脱战…");
        bool cleared = await ForceEscapeOut(force: true);
        LogB($"{who} pre-clear stuck=true cleared={cleared} code=0x{b.LastStartCode:X}");
        if (cleared) { SetStatus(who + "：上一场已清掉，继续…"); return true; }
        SetStatus(who + "：服务端对局没清掉（0x3D）—— 别再点，等约 1 分钟自动过期");
        ShowDonePopup("天机 · " + who, BattleRecovery.Hint(b.LastStartCode), false);
        return false;
    }

    /// <summary>
    /// 兜底脱战：mvend + 逐槽逃跑，没确认就换宠再逃跑。
    /// force=true 时本地没在战斗也照发 —— 0x3D 之后「本地不在战斗、服务端还在对局」只能靠它清。
    /// 返回 true 只代表拿到服务端结算（0xB0004 finished）或本地确实退出了战斗，不再假装成功。
    /// </summary>
    /// <summary>
    /// 例程自动脱战的唯一闸门：只对「例程自己开的野怪场」放行。
    /// 天梯 / 自由对战 / 系别 / 类型未知 —— 一律不动（用户 2026-11-07 明令：这些场次绝不自动逃）。
    /// </summary>
    private bool MayAutoEscapeRoutineBattle(out string why)
    {
        why = "";
        if (_battle is not { InBattle: true }) { why = "不在战斗"; return false; }
        if (!_battle.CurrentBattleByRoutine) { why = "这场不是例程开的"; return false; }
        why = RoutineAutoEscape.Why(true, _battle.CurrentCombatType);
        return why.Length == 0;
    }

    /// <summary>自动脱战（带闸门）；返回 false = 这一场不允许自动逃（PvP / 非例程场）。</summary>
    private async Task<bool> RoutineEscapeOrSkip(string who, int? pressureReserve = null)
    {
        if (!MayAutoEscapeRoutineBattle(out var why))
        {
            LogB($"{who}: 跳过自动脱战（{why}）");
            return false;
        }
        return await ForceEscapeOut(routineOnly: true, pressureReserve: pressureReserve);
    }

    /// <summary>动作发出后 4 秒没回包 + 本场允许自动逃 → 立刻脱战。返回 true = 已经脱战。</summary>
    private async Task<bool> RoutineEscapeIfSilent(string who)
    {
        if (_battle is not { InBattle: true }) return false;
        if (!MayAutoEscapeRoutineBattle(out _)) return false;
        if (!_battle.NoReplySinceInject(RoutineAutoEscape.SilentMs)) return false;
        LogB($"{who}: {RoutineAutoEscape.SilentMs}ms 无回包 → 自动脱战 (combatType={_battle.CurrentCombatType})");
        SetStatus($"{who}：4 秒没回包，自动脱战…");
        return await ForceEscapeOut(routineOnly: true);
    }
    private async Task<bool> ForceEscapeOut(bool force = false, bool routineOnly = false, int? pressureReserve = null)
    {
        var b = _battle;
        if (b is null) return false;
        if (!b.InBattle && !force) return true;
        uint account = b.MyUin;
        bool wasInBattle = b.InBattle;
        long endedBefore = b.BattleEndedAt;
        long closedBefore = b.ServerBattleClosedAt;
        long startedAt = b.BattleStartedAt;
        bool Confirmed() => routineOnly ? startedAt != 0 && b.SettledRoutineBattle == startedAt
            : b.BattleEndedAt != endedBefore || b.ServerBattleClosedAt != closedBefore;
        int cur = b.Model.MyActive?.Index ?? 1;
        var frames = pressureReserve is { } reserve
            ? new[] { cur, reserve }.Where(slot => slot is >= 1 and <= 6).Distinct()
                .SelectMany(slot => new[] { BattleRecovery.Escape(slot), BattleRecovery.MvEnd() })
                .Prepend(BattleRecovery.MvEnd()).ToArray()
            : BattleRecovery.Round(cur);
        int maxRounds = pressureReserve.HasValue ? 1 : BattleRecovery.MaxRounds;
        for (int round = 0; round < maxRounds; round++)
        {
            foreach (var f in frames)
            {
                if (!ReferenceEquals(b, _battle) || b.MyUin != account || Replaying) return Confirmed();
                if (force && !wasInBattle && (b.InBattle || b.MatchRequestAt != 0)) return Confirmed();
                if (routineOnly && (!ReferenceEquals(b, _battle) || b.BattleStartedAt != startedAt ||
                    !b.InBattle || !RoutineAutoEscape.MayEscape(b.CurrentBattleByRoutine, b.CurrentCombatType)))
                    return Confirmed();
                // 强制脱战通道：故意在战斗里发逃跑（这是「清场」，不是例程发帧）。见 AGENTS.md。
                b.InjectRecoveryFrame(f.Cmd, f.Body, f.Serial);
                await Task.Delay(BattleRecovery.FrameGapMs);
                if (Confirmed())
                {
                    LogB($"escape ok round={round} {f.Name} finished=true");
                    return true;
                }
                if (!b.InBattle && !force) return !routineOnly;
            }
            // 等这一轮的结算回包：动作被丢时服务端不会回任何东西。
            for (int w = 0; w < BattleRecovery.SettleMs / 50; w++)
            {
                if (Confirmed())
                {
                    LogB($"escape ok round={round} finished=true");
                    return true;
                }
                if (!b.InBattle && !force) return !routineOnly;
                await Task.Delay(50);
            }
            LogB($"escape round={round} cur={cur} inBattle={b.InBattle} code=0x{b.LastStartCode:X}");
        }
        return Confirmed() || (!routineOnly && wasInBattle && !b.InBattle);
    }
}
