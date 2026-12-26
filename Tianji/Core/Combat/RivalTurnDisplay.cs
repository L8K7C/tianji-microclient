namespace Tianji.Core.Combat;

public enum RivalActionKind { None, Skill, Swap, Item, Escape, Other }

/// <summary>仅保存已收到的对方本回合行动，不预知出招；值类型供冻结快照独立保存。</summary>
public readonly record struct RivalTurnAction(uint Round, RivalActionKind Kind, uint SkillId = 0,
    int SpiritIndex = 0, bool PrimarySeen = false);

public static class RivalTurnDisplay
{
    public static bool BeginRound(BattleState state, uint round)
    {
        if (round <= state.RivalTurnAction.Round) return false;
        state.RivalTurnAction = new(round, RivalActionKind.None);
        return true;
    }

    public static void ObserveRound(BattleState state, FightResult result)
    {
        BeginRound(state, result.Round);
        if (state.RivalUin == 0 || state.RivalUin == state.MyUin
            || result.Round != state.RivalTurnAction.Round || state.RivalTurnAction.PrimarySeen) return;
        // 跨补包只认本侧第一次正式行动。type5不占主动位，后续type1也不是新的主动选择。
        foreach (var block in result.Blocks)
        {
            if (block.Value is not AttackResInfo a || a.OffenseId != state.RivalUin || a.SkillType is < 1 or > 4) continue;
            var kind = a.SkillType switch
            {
                1 when a.SkillId != 0 => RivalActionKind.Skill,
                2 => RivalActionKind.Swap,
                3 => RivalActionKind.Item,
                4 => RivalActionKind.Escape,
                _ => RivalActionKind.Other,
            };
            int next = a.SkillType == 2 ? (a.SkillId is >= 1 and <= 6 ? (int)a.SkillId : a.OffenseIndex) : 0;
            state.RivalTurnAction = new(result.Round, kind, kind == RivalActionKind.Skill ? a.SkillId : 0,
                next is >= 1 and <= 6 ? next : 0, PrimarySeen: true);
            return;
        }
    }

    public static void Replaced(BattleState state, ReplaceSpirit change)
    {
        if (state.RivalUin == 0 || state.RivalUin == state.MyUin || change.Id != state.RivalUin
            || change.NewIndex == state.RivalActiveIndex || change.NewIndex is < 1 or > 6
            || BattleState.Find(state.RivalSpirits, change.NewIndex) is not { Id: > 0 }) return;
        // 0B0007没有回合号；沿用换宠播报的Round+1口径，Ready同轮不再清掉已收到的换宠。
        uint round = state.Round + 1;
        if (round < state.RivalTurnAction.Round) return;
        BeginRound(state, round);
        state.RivalTurnAction = new(round, RivalActionKind.Swap, SpiritIndex: change.NewIndex,
            PrimarySeen: state.RivalTurnAction.PrimarySeen);
    }

    public static string Format(BattleState state, CombatCatalog? catalog, bool inBattle)
    {
        if (!inBattle) return "";
        var action = state.RivalTurnAction;
        string detail = action.Kind switch
        {
            RivalActionKind.Skill => catalog?.Skill(action.SkillId)?.Name ?? $"技能#{action.SkillId}",
            RivalActionKind.Swap => SwapName(state, catalog, action.SpiritIndex),
            RivalActionKind.Item => "使用道具",
            RivalActionKind.Escape => "逃跑",
            RivalActionKind.Other => "行动已结算",
            _ => "等待对方行动",
        };
        return "对方本回合：" + detail;
    }

    private static string SwapName(BattleState state, CombatCatalog? catalog, int index)
    {
        var spirit = BattleState.Find(state.RivalSpirits, index);
        string name = spirit is { Id: > 0 } ? catalog?.Spirit(spirit.Id)?.Name ?? $"{index}号位" : "待确认";
        return "换宠·" + name;
    }
}
