namespace Tianji.Core.Combat;

/// <summary>一侧的队伍快照（对战助手面板的读数）。</summary>
public readonly record struct SideSnapshot(
    int Total,
    int Alive,
    int Hp,
    int MaxHp,
    int PpLeft,
    int PpEmpty,
    int Buffs,
    int Up,
    int Down)
{
    public int HpPercent => MaxHp <= 0 ? 0 : (int)Math.Round(Hp * 100.0 / MaxHp, MidpointRounding.AwayFromZero);

    public string AliveText => Alive + "/" + Total;
}

/// <summary>
/// 对战助手页的数据：把 <see cref="CombatModel"/> 压成一行可显示的读数。
/// 纯计算，不碰 UI —— 面板只负责画。
/// </summary>
public sealed class BattleInsight
{
    public bool InBattle { get; init; }
    public uint Round { get; init; }
    public byte Finished { get; init; }
    public int ResultType { get; init; }
    public byte CanCombat { get; init; }
    public CombatBar Bar { get; init; }
    public SideSnapshot Mine { get; init; }
    public SideSnapshot Rival { get; init; }
    public int MyCrits { get; init; }
    public int RivalCrits { get; init; }
    public int MyPartnerIndex { get; init; }
    public int RivalPartnerIndex { get; init; }
    public int MyActiveIndex { get; init; }
    public int RivalActiveIndex { get; init; }
    public int MyControlTurns { get; init; }
    public int RivalControlTurns { get; init; }
    public string MyControlLabel { get; init; } = "无";
    public string RivalControlLabel { get; init; } = "无";

    public static BattleInsight Empty { get; } = new();

    /// <summary>展示层入口：战况面板只读状态层快照（<see cref="BattleState"/>）；防控与播报共用 SpiritState.Guard。</summary>
    public static BattleInsight From(BattleState? state)
    {
        if (state is null) return Empty;
        var mine = Of(state.MySpirits);
        var rival = Of(state.RivalSpirits);
        bool inBattle = state.Finished == 0 && (mine.Total > 0 || rival.Total > 0);
        return new BattleInsight
        {
            InBattle = inBattle,
            Round = state.Round,
            Finished = state.Finished,
            ResultType = state.ResultType,
            CanCombat = (byte)state.CanCombat,
            Bar = state.Bar,
            Mine = mine,
            Rival = rival,
            MyCrits = state.MyCrits,
            RivalCrits = state.RivalCrits,
            MyPartnerIndex = state.MyPartnerIndex,
            RivalPartnerIndex = state.RivalPartnerIndex,
            MyActiveIndex = state.MyActiveIndex,
            RivalActiveIndex = state.RivalActiveIndex,
            MyControlTurns = state.MyActive?.Guard.Turns ?? 0,
            RivalControlTurns = state.RivalActive?.Guard.Turns ?? 0,
            MyControlLabel = ControlGuard.DurationLabel(state.MyActive?.Guard),
            RivalControlLabel = ControlGuard.DurationLabel(state.RivalActive?.Guard),
        };
    }


    public static SideSnapshot Of(IEnumerable<SpiritState>? list)
    {
        if (list is null) return default;
        int total = 0, alive = 0, hp = 0, maxHp = 0, pp = 0, ppEmpty = 0, buffs = 0, up = 0, down = 0;
        foreach (var s in list)
        {
            total++;
            hp += s.Hp;
            maxHp += s.MaxHp;
            if (!s.Died) alive++;
            for (int i = 0; i < s.Pps.Length && i < s.SkillIds.Length; i++)
            {
                if (s.SkillIds[i] == 0) continue;
                pp += s.Pps[i];
                if (s.Pps[i] == 0) ppEmpty++;
            }
            buffs += s.Buffs.Select(b => b.Id).Distinct().Count();
            for (int i = 0; i < s.Stages.Length; i++)
            {
                if (s.Stages[i] > 0) up++;
                else if (s.Stages[i] < 0) down++;
            }
        }
        return new SideSnapshot(total, alive, hp, maxHp, pp, ppEmpty, buffs, up, down);
    }

    /// <summary>优/均/劣：存活差按 20 分一档，精力差按百分点折算。</summary>
    public static string VerdictOf(int myAlive, int rivalAlive, int myHpPct, int rivalHpPct)
    {
        int diff = (myAlive - rivalAlive) * 20 + (myHpPct - rivalHpPct) / 2;
        if (diff >= 20) return "优势";
        if (diff <= -20) return "劣势";
        return "均势";
    }

    public string Verdict => InBattle ? VerdictOf(Mine.Alive, Rival.Alive, Mine.HpPercent, Rival.HpPercent) : "未开战";

    public string RoundText => InBattle ? "第 " + Round + " 回合" : "等待战斗";
}
