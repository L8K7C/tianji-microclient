using System.Text;

namespace Tianji.Core.Combat;

/// <summary>
/// 一只宠物身上"规则层推断出来、但不在 <see cref="SpiritState"/> 里"的读数（花蕾/层岚/罡气）。
/// 展示层以前在 UI 里现读 <see cref="CombatRules"/>（socket 线程正在改），
/// 现在跟着状态一起冻结进快照，卡片和播报读到的就是同一时刻的值。
/// </summary>
public readonly record struct SpiritReadout(BudState Bud, int Layer, string GangQi)
{
    public static readonly SpiritReadout Empty = new(default, 0, "");
}

/// <summary>
/// 一次战斗状态变更的冻结读模型 —— 计数助手 / 本阵点兵 / 战斗播报 / 战况面板**只读这一份**。
///
/// 为什么要有它（2026-10-30 专项）：
/// 1. 以前三处展示各自在 UI 线程现读 <see cref="BattleState"/>，而规则层在 Flash 的 socket 钩子线程上改同一批
///    对象，既可能读到半更新的状态（PP 是新的、HP 还是旧的），也可能在 <c>foreach (sp.Buffs)</c> 时撞上
///    "集合已修改" → 整个 OnBattleChanged 被 catch 吞掉 → 界面停在上一帧（玩家说的"要再按一次技能才动"）。
/// 2. 三处展示各自刷新，没有共同的时间点；<see cref="Version"/> 让它们能证明"我看到的是第几版"。
///
/// 快照由状态持有者（<see cref="BattleWatcher"/> 在线 / <see cref="BattleReplay"/> 离线）在锁内捕获，
/// 捕获后不再可变；规则层继续改原对象不影响它。
/// </summary>
public sealed class BattleSnapshot
{
    // 只给卡片和本阵表头使用。后续快照直接指向终局，不形成逐帧引用链。
    private BattleSnapshot? _settledCards;
    internal BattleSnapshot CardView => _settledCards ?? this;

    internal void RetainSettledCards(BattleSnapshot? previous)
    {
        if (InBattle || State.Finished == 0 || previous is null) return;
        var end = previous.CardView;
        if (end.InBattle || end.State.Finished == 0 || BroadcastGeneration != end.BroadcastGeneration ||
            State.StartedAt != end.State.StartedAt || State.MyUin != end.State.MyUin ||
            State.RivalUin != end.State.RivalUin || State.Round != end.State.Round) return;
        _settledCards = end;
    }

    internal IReadOnlyDictionary<(uint, int), System.Text.Json.JsonElement>? NativeCards { get; private set; }

    internal void CaptureDisplay(NativeRuleDisplay? display, CombatRules rules)
    {
        if (display is null) return;
        display.Publish(this, rules);
        NativeCards = display.Cards;
    }

    internal SpiritState CardPet(uint owner, SpiritState managed)
    {
        if (NativeCards is null || !NativeCards.TryGetValue((owner, managed.Index), out var row)) return managed;
        var pet = managed.Copy();
        if (row.TryGetProperty("shield", out var shield)) pet.Shield = shield.GetInt32();
        pet.HealingRate = row.TryGetProperty("healingRate", out var rate) ? rate.GetByte() : null;
        foreach (var item in row.GetProperty("guards").EnumerateArray())
        {
            uint id = item.GetProperty("skill").GetUInt32();
            void Apply(GuardState guard)
            {
                guard.Permanent = item.GetProperty("permanent").GetBoolean();
                guard.Source = Enum.Parse<GuardSource>(item.GetProperty("source").GetString()!);
                if (item.TryGetProperty("remaining", out var remaining)) guard.Turns = remaining.GetInt32();
            }
            if (pet.GuardEffects.TryGetValue(id, out var guard)) Apply(guard);
            if (pet.Guard.SkillId == id) Apply(pet.Guard);
        }
        foreach (var item in row.GetProperty("marks").EnumerateArray())
        {
            string key = item.GetProperty("key").GetString()!;
            var mark = pet.TalentDisplayMarks[key];
            string? count = mark.Count;
            if (item.TryGetProperty("value", out var value) && int.TryParse(count, out _))
                count = value.GetInt32().ToString(System.Globalization.CultureInfo.InvariantCulture);
            pet.TalentDisplayMarks[key] = mark with
            {
                Key = item.GetProperty("name").GetString()!,
                Count = count,
                HealingSourceUin = item.TryGetProperty("source", out var source) ? source.GetUInt32() : 0,
                HealingSourceIndex = item.TryGetProperty("sourceIndex", out var index) ? index.GetByte() : (byte)0,
                HealingExpiresAfterSourceAction = item.TryGetProperty("expiresAfterAction", out var expiry) ? expiry.GetUInt32() : 0
            };
        }
        return pet;
    }
    /// <summary>单调递增的版本号：每次状态变更 +1，展示层据此判断"这份比手里那份新"。</summary>
    public long Version { get; init; }

    /// <summary>捕获时刻（<see cref="Environment.TickCount64"/>）：用来算"按技能 → 卡片变化"的延迟。</summary>
    public long CapturedAtMs { get; init; }

    /// <summary>本地是否还在战斗中（0x0B0001 开战 / 0x0B0004 finished 结束）。</summary>
    public bool InBattle { get; init; }
    public RoundDelaySnapshot Delay { get; init; }

    /// <summary>
    /// 急件：开战 / 回合结算 / 换宠 / 本地出招。这类快照要**当拍**画出去，
    /// 不等渲染策略的 33ms 合并窗口（玩家点了技能、回合刚结算的那一刻就该看到结果）。
    /// </summary>
    public bool Urgent { get; init; }

    /// <summary>冻结的状态层（深拷贝，展示层只读）。</summary>
    public BattleState State { get; init; } = new();

    /// <summary>我方每只宠的花蕾/层岚/罡气读数，下标与 <see cref="BattleState.MySpirits"/> 对齐。</summary>
    public SpiritReadout[] Mine { get; init; } = Array.Empty<SpiritReadout>();

    /// <summary>对方每只宠的读数，下标与 <see cref="BattleState.RivalSpirits"/> 对齐。</summary>
    public SpiritReadout[] Rival { get; init; } = Array.Empty<SpiritReadout>();

    /// <summary>段位（0 = 没抓到；来源 0x030003/0x03000D/0x030015 的被动缓存）。</summary>
    public int MyTrainerLevel { get; init; }
    public int RivalTrainerLevel { get; init; }
    /// <summary>天梯战绩简报的段位。null 表示没有可信回包，0 表示回包明确给出未定级。</summary>
    public int? MyLadderRank { get; init; }
    public int? RivalLadderRank { get; init; }
    internal string? MyElementRank { get; init; }
    internal string? RivalElementRank { get; init; }
    internal bool LiveRankedOpponent { get; init; }
    internal bool InterceptedZeroLoss { get; init; }

    /// <summary>播报的"清场代号"（换局 +1）与累计行数（单调递增，展示层按它做增量）。</summary>
    public int BroadcastGeneration { get; init; }
    public int BroadcastRevision { get; init; }
    public int BroadcastLines { get; init; }

    /// <summary>战况面板读数（从冻结状态算出来的，不再二次读 live 状态）。</summary>
    public BattleInsight Insight { get; init; } = BattleInsight.Empty;

    /// <summary>按 1-based 队伍位取那只宠的推断读数；没这号就返回 <see cref="SpiritReadout.Empty"/>。</summary>
    public SpiritReadout ReadoutOf(bool mine, int index)
    {
        var list = mine ? State.MySpirits : State.RivalSpirits;
        var table = mine ? Mine : Rival;
        for (int i = 0; i < list.Count; i++)
            if (list[i].Index == index) return i < table.Length ? table[i] : SpiritReadout.Empty;
        return SpiritReadout.Empty;
    }

    /// <summary>某一侧 6 只的 PP 摘要（诊断/测试用）：<c>1:[4,12,4,0] 2:[...]</c>。</summary>
    public string PpLine(bool mine)
    {
        var sb = new StringBuilder();
        foreach (var s in mine ? State.MySpirits : State.RivalSpirits)
        {
            if (sb.Length > 0) sb.Append(' ');
            sb.Append(s.Index).Append(":[").Append(string.Join(",", s.Pps)).Append(']');
            if (!s.PpKnown) sb.Append('?');
        }
        return sb.ToString();
    }
}

/// <summary>快照捕获：在线（BattleWatcher）与离线（BattleReplay）共用这一条路径。</summary>
public static class BattleSnapshotBuilder
{
    /// <summary>
    /// 在持有状态锁的前提下调用：深拷贝状态 + 取规则层读数 + 记播报位置 + 预算战况。
    /// 不写日志、不碰 IO，几十微秒级，可以每帧调用。
    /// </summary>
    public static BattleSnapshot Capture(
        CombatModel model, CombatRules rules, BattleBroadcast broadcast,
        bool inBattle, long version, long nowMs, Func<uint, int>? trainerLevelOf = null, bool urgent = false,
        Func<uint, int?>? ladderRankOf = null, Func<uint, string?>? elementRankOf = null,
        bool liveRankedOpponent = false, bool interceptedZeroLoss = false)
    {
        var state = model.State.Copy();
        return new BattleSnapshot
        {
            Version = version,
            CapturedAtMs = nowMs,
            InBattle = inBattle,
            Delay = rules.Delay.Snapshot,
            Urgent = urgent,
            State = state,
            Mine = Readouts(rules, state.MySpirits, true),
            Rival = Readouts(rules, state.RivalSpirits, false),
            MyTrainerLevel = trainerLevelOf?.Invoke(state.MyUin) ?? 0,
            RivalTrainerLevel = trainerLevelOf?.Invoke(state.RivalUin) ?? 0,
            MyLadderRank = state.CombatType == 17 ? ladderRankOf?.Invoke(state.MyUin) : null,
            RivalLadderRank = state.CombatType == 17 ? ladderRankOf?.Invoke(state.RivalUin) : null,
            MyElementRank = state.CombatType == 21 ? elementRankOf?.Invoke(state.MyUin) : null,
            RivalElementRank = state.CombatType == 21 ? elementRankOf?.Invoke(state.RivalUin) : null,
            LiveRankedOpponent = liveRankedOpponent,
            InterceptedZeroLoss = !inBattle && interceptedZeroLoss,
            BroadcastGeneration = broadcast.Generation,
            BroadcastRevision = broadcast.Revision,
            BroadcastLines = broadcast.LineCount,
            Insight = BattleInsight.From(state),
        };
    }

    private static SpiritReadout[] Readouts(CombatRules rules, List<SpiritState> list, bool mine)
    {
        if (list.Count == 0) return Array.Empty<SpiritReadout>();
        var arr = new SpiritReadout[list.Count];
        for (int i = 0; i < list.Count; i++)
        {
            int idx = list[i].Index;
            arr[i] = new SpiritReadout(rules.BudOf(mine, idx), rules.LayerOf(mine, idx), rules.GangQiLabel(mine, idx));
        }
        return arr;
    }
}
