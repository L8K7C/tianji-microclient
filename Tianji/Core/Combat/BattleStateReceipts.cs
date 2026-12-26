namespace Tianji.Core.Combat;

// 精力、强化和 PP 可能共用一条记录。每项独立读取，不能因其中一项重复就丢弃整行。
internal static class BattleStateReceipts
{
    internal static int ClampStage(int slot, int level) => Math.Clamp(level, slot == 5 ? -12 : -6, 6);

    internal static void ApplyStages(int[] levels, SpiritProps delta)
    {
        ReadOnlySpan<short> d = [delta.Pa, delta.Pd, delta.Ma, delta.Md, delta.Ve, delta.Sp, delta.Dp, delta.Crit];
        for (int i = 0; i < Math.Min(levels.Length, d.Length); i++)
            if (d[i] != 0) levels[i] = ClampStage(i, levels[i] + d[i]);
    }

    // 四槽绝对快照。需要防 NPC 占位的观察器须传入自己的已知性，其他场合允许明确的零 PP。
    internal static bool HasPpSnapshot(this AttackAffect part, bool allowZero = true) =>
        part.IsPp && part.PpVar.Length >= 4 && (allowZero || part.PpVar.AsSpan(0,4).IndexOfAnyExcept((byte)0) >= 0);

    internal static void RecordPp<T>(this AttackAffect part, Dictionary<T,byte[]> snapshots, T slot,
        bool requirePriorForZero = false) where T : notnull
    {
        if (!part.HasPpSnapshot(!requirePriorForZero || snapshots.ContainsKey(slot))) return;
        if (snapshots.TryGetValue(slot,out var old) && part.PpVar.AsSpan().SequenceEqual(old)) return;
        snapshots[slot] = (byte[])part.PpVar.Clone();
    }

    internal static bool IsSwapHead(this AttackResInfo action) =>
        action.SkillType == CombatSession.SkillTypeChangeSpirit && action.SkillId is >= 1 and <= 6;

    // 只报目标槽的换宠头不证明来源。A→B、B→C 后迟到的 A→B 才能按已见边界过滤。
    internal static bool StaleSwap(int current, int from, int next, bool seen) =>
        seen && from != next && current != from && current != next;

    // my/other 相对于本块的出招方。合法换宠时出招侧是旧宠，不能写到新宠。
    internal static ushort? FieldShield(this AttackResInfo a, bool offense, bool validSwap) =>
        offense ? validSwap ? null : a.MyProxy : a.OtherProxy;
}

internal sealed class RoundStatReceipts
{
    private readonly record struct Key(uint Owner, byte From, byte Type, uint Skill, uint Side, byte Slot, SpiritProps Delta);
    private readonly RoundOccurrences<Key> _seen = new();
    private readonly record struct PpKey(uint Owner, byte From, byte Type, uint Skill, uint Side, byte Slot,
        byte A, byte B, byte C, byte D);
    private readonly RoundOccurrences<PpKey> _pps = new();
    internal void BeginPacket(bool newRound)
    {
        _seen.BeginPacket(newRound);
        _pps.BeginPacket(newRound);
    }
    internal void RecordPp<T>(AttackResInfo a, AttackAffect f, Dictionary<T,byte[]> snapshots, T slot,
        bool requirePriorForZero = false) where T : notnull
    {
        if (!f.HasPpSnapshot(!requirePriorForZero || snapshots.ContainsKey(slot))) return;
        var v = f.PpVar;
        if (_pps.Fresh(new(a.OffenseId,a.OffenseIndex,a.SkillType,a.SkillId,f.Id,f.Index,v[0],v[1],v[2],v[3])))
            f.RecordPp(snapshots, slot);
    }
    internal bool Take(AttackResInfo a, AttackAffect f) =>
        f.ProVars is not { Pa:0, Pd:0, Ma:0, Md:0, Ve:0, Sp:0, Dp:0, Crit:0 } &&
        _seen.Fresh(new(a.OffenseId,a.OffenseIndex,a.SkillType,a.SkillId,f.Id,f.Index,f.ProVars));
}
