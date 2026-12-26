namespace Tianji.Core.Combat;

// 统一精力证据。方法不参与 JSON 序列化，不能把纯 PP 或无余量的状态占位当成阵亡。
internal static class HealthReceipts
{
    internal static bool HasHpReceipt(this AttackAffect a) =>
        a.HpVar.HitTimes > 0 || !a.IsPp && a.HpVar.HpV != 0;

    internal static bool HasHpReceipt(this BuffAffect b) =>
        b.HpVar.HitTimes > 0 || b.HpVar.HpLeft > 0;

    // 190343 R53→54：换回块把新上场槽同时写在来源和 SkillId。
    // 只解除上一轮的退场保护，同轮迟到的换宠、技能和续段仍受保护。
    internal static bool IsReturningSlot(this AttackResInfo a, uint retiredUntil, uint round) =>
        retiredUntil == round && a.SkillType == 2 && a.SkillId is >= 1 and <= 6 && a.SkillId == a.OffenseIndex
        && !CombatModel.IsPpOnlySupplement(a);
}

// 每包从头编号，同轮补包只结算超过历史最大次数的部分。同包内跨攻击块不重置。
internal sealed class RoundOccurrences<T> where T : notnull
{
    private readonly Dictionary<T, int> _packet = new(), _round = new();
    internal void BeginPacket(bool newRound)
    {
        _packet.Clear();
        if (newRound) _round.Clear();
    }
    internal bool Fresh(T key)
    {
        int count = _packet[key] = _packet.GetValueOrDefault(key) + 1;
        if (_round.GetValueOrDefault(key) >= count) return false;
        _round[key] = count;
        return true;
    }
}

// 观察器依次遍历整包，各持有自己的逐段读数，防止后一个观察器提前看见轮末结果。
// 退场筛选、同轮复活保护和伤害/治疗副作用仍由观察器执行。
internal sealed class RoundHealth<T> where T : notnull
{
    private readonly record struct Source(uint Owner, byte Slot, byte Kind, uint Skill)
    {
        internal Source(AttackResInfo a) : this(a.OffenseId, a.OffenseIndex,
            a.SkillType == 5 ? (byte)1 : a.SkillType, a.SkillId) { }
    }
    private readonly RoundOccurrences<(Source, T, HpVar)> _hits = new();
    private readonly RoundOccurrences<(T, byte Buff, byte Type, HpVar)> _buffs = new();
    private readonly RoundOccurrences<(Source, uint Side, ushort, ushort, ushort, ushort, ushort, ushort)> _teams = new();
    internal Dictionary<T, int> Current { get; } = new();

    internal void Reset()
    {
        Current.Clear();
        BeginPacket(true);
    }
    internal void BeginPacket(bool newRound)
    {
        _hits.BeginPacket(newRound);
        _buffs.BeginPacket(newRound);
        _teams.BeginPacket(newRound);
    }
    internal bool TakeHit(AttackResInfo a, T target, AttackAffect part) =>
        part.HasHpReceipt() && _hits.Fresh((new Source(a), target, part.HpVar));
    internal bool TakeBuff(T target, BuffAffect b) =>
        b.HasHpReceipt() && _buffs.Fresh((target, b.BuffId, b.Type, b.HpVar));
    internal bool TakeTeam(AttackResInfo a, AttackAffect part)
    {
        var v = part.AllSpiritsHp;
        return part.HasAllHp && v.Count == 6 &&
            _teams.Fresh((new Source(a), part.Id, v[0], v[1], v[2], v[3], v[4], v[5]));
    }
}
