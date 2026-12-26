namespace Tianji.Core.Combat;

/// <summary>
/// 采集层事件：帧 decoded 之后的**唯一**中间形态。
/// 这里只翻译 wire 字段（谁、什么技能、命中与否、掉多少血、加了什么 buff、换了哪只），
/// 不做任何判断：不知道名字、不知道是不是防控、不读状态、不改状态。
/// 规则层按事件推进状态；展示层按事件出文本。
/// </summary>
public abstract record BattleEvent;
/// <summary>播报来源分类；不改变wire技能类型、实际次数或效果时钟。</summary>
public enum BroadcastContinuationKind { Unspecified, ContinuousSkill, ImplicitSettlement, ConditionalSettlement, DelayedSettlement }
/// <summary>1=我方、2=对方；重置成功范围与永久锁范围分别冻结于动作发生前后。</summary>
public sealed record HolyLockReadout(byte ResetSides, byte LockedSides);

/// <summary>开战（0x0B0001 code==0）。</summary>
public sealed record BattleStartedEvent(StartResponse Start) : BattleEvent;

/// <summary>回合开始（0x0B0004 的 round）。</summary>
public sealed record RoundStartedEvent(uint Round) : BattleEvent;

/// <summary>已结算的道具动作，沿用攻击块位置作为播报顺序。</summary>
internal sealed record BattleItemUsedEvent(uint Round, int Order, uint Owner, byte Index, uint Item) : BattleEvent;

/// <summary>
/// 一次出手（0x0B0004 的攻击块头 41 B）。<c>Order</c> = 本回合第几个攻击块（1-based）。
/// </summary>
public sealed record SkillCastEvent(
    uint Round,
    int Order,
    uint CasterUin,
    byte CasterType,
    byte CasterIndex,
    uint SkillId,
    byte SkillType,
    uint TargetUin,
    byte TargetIndex,
    bool IsMiss,
    bool IsShaut,
    bool IsHurt,
    byte Weather,
    byte SuperformType,
    byte Hits = 0) : BattleEvent   // 本次出招打了几段（目标那条 affect 的 hitTimes；0 = 没打到/没带）
{
    /// <summary>同一个攻击块的 BUFF_ADD。独立状态段可能只是持续结算。</summary>
    public IReadOnlyList<StatusAppliedEvent>? AppliedStatuses { get; init; }
    public bool HasAffects { get; init; }
    internal bool HasFriendlyRecovery { get; init; }
    public byte? CasterLock { get; init; }
    public byte? TargetLock { get; init; }
    internal bool CynthiaLocksTarget { get; init; }
    public bool HolyFieldLock { get; init; }
    public HolyLockReadout? HolyLock { get; init; }
    /// <summary>规则层冻结的万象本次在场使用次数；null=开局/入场或动作资料不完整，不代表0次。</summary>
    public int? WanxiangUses { get; init; }
    /// <summary>规则层确认的隐式/连段轮次；0=缺少起点，不从剩余回合倒推。</summary>
    public int? ImplicitPhase { get; init; }
    public bool ImplicitContinuation { get; init; }
    public bool IsImplicitExpiry { get; init; }
    public int? ContinuationSpeed { get; init; }
    public bool ShowActivePhase { get; init; }
    public bool ContinuationPhaseUnknown { get; init; }
    internal int? ObservedDamageWithoutOrigin { get; init; }
    /// <summary>由来源窗口确认的展示分类；普通连段不能因type5头被误标为隐式结算。</summary>
    public BroadcastContinuationKind ContinuationKind { get; init; }
    /// <summary>已审连续技能的纯PP补快照，没有实际发动凭证；PP事件仍正常应用。</summary>
    public bool SuppressContinuationCast { get; init; }
}

/// <summary>精力变化（攻击块的 affect：hitTimes&gt;0 的那条才是真实血量）。</summary>
public sealed record DamageEvent(
    uint Round,
    uint OwnerUin,
    byte Index,
    ushort HpLeft,
    short HpDelta,
    byte HitTimes,
    bool HasAllHp,
    ushort[] AllSpiritsHp) : BattleEvent;

/// <summary>PP 变化（攻击块的 affect：isPP=1）。</summary>
public sealed record PpChangedEvent(
    uint Round,
    uint OwnerUin,
    byte Index,
    byte[] PpLeft) : BattleEvent;

/// <summary>
/// 状态生效/解除（攻击块 affect 里的 buffVars，或回合段 tag2 的 BuffAffect）。
/// <c>Cause</c> 是服务端给的剩余回合（0 = 帧里没带）；<c>FromRoundBlock</c> = tag2 独立段。
/// </summary>
public sealed record StatusAppliedEvent(
    uint Round,
    uint OwnerUin,
    byte Index,
    byte BuffId,
    byte BuffType,
    byte Cause,
    bool Removed,
    bool FromRoundBlock) : BattleEvent;

/// <summary>换宠（0x0B0007）。</summary>
public sealed record SpiritSwitchedEvent(uint Round, ReplaceSpirit Spirit) : BattleEvent;

/// <summary>回合结算段（0x0B0004 tag3）：canCombat / finished / 掉落。</summary>
public sealed record RoundEndedEvent(uint Round, CombatResultInfo? Result) : BattleEvent;

/// <summary>
/// 帧 → 事件。纯翻译，无状态、无副作用；同一份 wire 结构永远得到同一串事件。
/// </summary>
public static class CombatEventCollector
{
    public static IReadOnlyList<BattleEvent> FromStart(StartResponse start) =>
        new BattleEvent[] { new BattleStartedEvent(start) };

    public static IReadOnlyList<BattleEvent> FromReplace(ReplaceSpirit cs, uint round) =>
        new BattleEvent[] { new SpiritSwitchedEvent(round, cs) };

    /// <summary>回合结果 → 事件流（顺序 = wire 块顺序；展示层按这个顺序排版）。</summary>
    public static IReadOnlyList<BattleEvent> FromRound(FightResult result)
    {
        var events = new List<BattleEvent>(8 + result.Blocks.Count * 2);
        events.Add(new RoundStartedEvent(result.Round));

        int attackNo = 0;
        bool hasResultBlock = false;
        foreach (var block in result.Blocks)
        {
            switch (block.Value)
            {
                case AttackResInfo atk:
                {
                    attackNo++;
                    int castIndex = -1;
                    List<StatusAppliedEvent>? applied = null;
                    // 只有 skillType=1 才是“发动技能”。2=换宠（skillID 是目标位）、
                    // 3=道具（skillID 是道具 ID）、4=逃跑；把它们当技能会显示成“投弹/接力棒”。
                    if (atk.SkillType is CombatSession.SkillTypeSkill or 5)
                    {
                        castIndex = events.Count;
                        events.Add(new SkillCastEvent(
                            result.Round, attackNo,
                            atk.OffenseId, atk.OffenseType, atk.OffenseIndex,
                            atk.SkillId, atk.SkillType,
                            atk.DefenseId, atk.DefenseIndex,
                            atk.IsMiss, atk.IsShaut, atk.IsHurt,
                            atk.Weather, atk.SuperformType, HitsOf(atk)) { HasAffects = atk.AttackAffects.Count > 0,
                                HasFriendlyRecovery = atk.SkillType == 5 && atk.AttackAffects.Any(af => af.Id == atk.OffenseId
                                    && af.Index is >= 1 and <= 6 && !af.IsPp && af.HpVar is { HitTimes: > 0, HpV: > 0 }),
                                CasterLock = atk.MyIntensify, TargetLock = atk.ConfirmedTargetLock,
                                HolyFieldLock = CombatModel.IsHolyFieldLock(atk) });
                    }
                    else if (atk.SkillType == CombatSession.SkillTypeUseItem)
                        events.Add(new BattleItemUsedEvent(result.Round, attackNo, atk.OffenseId, atk.OffenseIndex, atk.SkillId));

                    foreach (var af in atk.AttackAffects)
                    {
                        // 同回合同一只宠会有多条 affect：PP 记录（isPP=1/hitTimes=0）与 HP 记录分开
                        if (af.HpVar.HitTimes > 0)
                            events.Add(new DamageEvent(
                                result.Round, af.Id, af.Index,
                                af.HpVar.HpLeft, af.HpVar.HpV, af.HpVar.HitTimes,
                                af.HasAllHp, af.AllSpiritsHp.ToArray()));

                        if (af.IsPp)
                            events.Add(new PpChangedEvent(result.Round, af.Id, af.Index, (byte[])af.PpVar.Clone()));

                        foreach (var b in af.BuffVars)
                        {
                            var status = new StatusAppliedEvent(
                                result.Round, af.Id, af.Index, b.Id, b.BuffType, b.Cause,
                                Removed: b.BuffType == 2, FromRoundBlock: false);
                            events.Add(status);
                            if (castIndex >= 0 && b.BuffType == 1) (applied ??= new()).Add(status);
                        }
                    }
                    if (applied is not null && events[castIndex] is SkillCastEvent cast)
                        events[castIndex] = cast with { AppliedStatuses = applied };
                    break;
                }
                case BuffAffect buff:
                {
                    // tag2：帧里独立的状态段（播报的「状态生效/解除」就是它）
                    events.Add(new StatusAppliedEvent(
                        result.Round, buff.Id, buff.Index, buff.BuffId, 1, 0,
                        Removed: buff.IsRemove != 0, FromRoundBlock: true));
                    // 帧里的 Other 只是状态数据（ApplyBuff 也只写状态），播报没有对应文本
                    if (buff.Other is { } other)
                        events.Add(new StatusAppliedEvent(
                            result.Round, other.Id, other.Index, other.BuffId, 1, 0,
                            Removed: other.IsRemove != 0, FromRoundBlock: false));
                    break;
                }
                case CombatResultInfo info:
                    hasResultBlock = true;
                    events.Add(new RoundEndedEvent(result.Round, info));
                    break;
            }
        }

        // 只保留顶层终局信息时在动作之后补派发，实收结果块已有对应事件。
        if (!hasResultBlock && result.CombatResInfo is { Finished: not 0 } terminal)
            events.Add(new RoundEndedEvent(result.Round, terminal));

        return events;
    }

    /// <summary>
    /// 连段次数：优先取"被打的那只"那条 affect 的 hitTimes；没有就取打到对面任意一只的最大值
    /// （全体技能目标不止一只）。打自己/回血那条不算。
    /// </summary>
    public static byte HitsOf(AttackResInfo atk)
    {
        byte best = 0;
        foreach (var af in atk.AttackAffects)
        {
            if (af.Id == atk.DefenseId && af.Index == atk.DefenseIndex && af.HpVar.HitTimes > 0)
                return af.HpVar.HitTimes;
            if (af.Id != atk.OffenseId && af.HpVar.HitTimes > best) best = af.HpVar.HitTimes;
        }
        return best;
    }
}
