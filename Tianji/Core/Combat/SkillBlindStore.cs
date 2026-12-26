namespace Tianji.Core.Combat;

/// <summary>抓瞎读数类型：次数型按实际执行扣一次；回合型在每个回合初减一，到0消失。</summary>
public enum SkillBlindKind { Uses, Rounds }

/// <summary>
/// Only stores inferred use limits; the observer owns trigger checks, active-use recognition and deduplication.
/// Different sources may overwrite or coexist. Keep possible remaining totals rather than asserting a sum.
/// Source bounds deliberately over-approximate allocation after overlapping uses or replacement.
///
/// 回合型（2999驰援北斗 / 3641华光缚灵）与次数型分开记账：次数读 <c>Remaining</c>，
/// 回合读 <c>RemainingRounds</c>。回合读数另投影进 <see cref="SpiritState.BlindUsesBySkill"/> 的高位键，
/// 这样 BattleState.Copy 的冻结快照（卡片/播报只读它）也能拿到同一时刻的剩余回合。
/// </summary>
public sealed class SkillBlindStore(CombatModel model)
{
    /// <summary>回合型投影键的高位标记。技能ID在 wire 上是 ushort，带此位不会与次数型的键冲突。</summary>
    public const uint RoundsKey = 0x8000_0000;

    private readonly record struct Target(uint Uin, byte Index, uint Skill);
    private readonly record struct Source(uint Uin, byte Index, uint Skill);
    private sealed class Entry
    {
        internal readonly Dictionary<Source, int> Sources = new();
        internal HashSet<int> Counts = new();
    }
    private sealed class RoundEntry
    {
        internal readonly Dictionary<Source, uint> Sources = new();
    }

    private readonly Dictionary<Target, Entry> _entries = new();
    private readonly Dictionary<Target, RoundEntry> _rounds = new();
    private uint _round;

    private SpiritState? Find(uint uin, byte index)
    {
        if (uin == 0 || index is < 1 or > 6) return null;
        if (uin == model.MyUin) return BattleState.Find(model.MySpirits, index);
        return uin == model.RivalUin ? BattleState.Find(model.RivalSpirits, index) : null;
    }

    public static int Remaining(SpiritState spirit, uint skillId) =>
        spirit.BlindUsesBySkill.GetValueOrDefault(skillId);

    /// <summary>回合型剩余回合；0 表示没有该条回合型抓瞎。回合型都由已知回合数的规则产生，不返回“待确认”。</summary>
    public static int RemainingRounds(SpiritState spirit, uint skillId) =>
        spirit.BlindUsesBySkill.GetValueOrDefault(skillId | RoundsKey);

    public void Reset()
    {
        _entries.Clear();
        _rounds.Clear();
        _round = 0;
        foreach (var spirit in model.MySpirits.Concat(model.RivalSpirits)) spirit.BlindUsesBySkill.Clear();
    }

    public IReadOnlyList<SkillBlindChangedEvent> Apply(uint round, int order, uint sourceUin,
        byte sourceIndex, uint sourceSkill, uint targetUin, byte targetIndex, uint skillId, int uses,
        bool replaceSource = false)
    {
        var changes = new List<SkillBlindChangedEvent>();
        if (uses <= 0 || skillId == 0 || sourceSkill == 0 || Find(targetUin, targetIndex) is not { Id: > 0 }
            || Find(sourceUin, sourceIndex) is not { Id: > 0 }) return changes;
        var source = new Source(sourceUin, sourceIndex, sourceSkill);
        var target = new Target(targetUin, targetIndex, skillId);
        if (replaceSource)
        {
            foreach (var pair in _entries.ToArray())
            {
                if (pair.Key == target || !pair.Value.Sources.ContainsKey(source)) continue;
                RemoveSources(pair.Value, new[] { source });
                Publish(pair.Key, pair.Value, round, order, changes);
            }
        }

        if (!_entries.TryGetValue(target, out var entry)) _entries[target] = entry = new Entry();
        bool refresh = entry.Sources.TryGetValue(source, out var previous);
        var before = entry.Counts;
        entry.Sources[source] = uses;
        if (before.Count == 0 || refresh && entry.Sources.Count == 1)
            entry.Counts = new HashSet<int> { uses }; // same source refreshes its quota, never adds to itself
        else if (!refresh)
        {
            var next = new HashSet<int> { uses };
            int cap = Capacity(entry);
            foreach (int n in before)
            {
                if (n == 0) continue; // no old effect in this branch, so the confirmed new one applies
                next.Add(n);
                next.Add((int)Math.Min(cap, (long)n + uses));
            }
            entry.Counts = next;
        }
        else
        {
            // The old source's share of an overlapping pool is unknown. Replace any possible old share;
            // also retain overwrite-by-other-source possibilities, bounded by one quota per source.
            int cap = Capacity(entry);
            var next = new HashSet<int> { uses };
            foreach (int n in before)
            {
                if (n > 0) next.Add(Math.Min(n, cap));
                int low = (int)Math.Min(cap, (long)Math.Max(0, n - previous) + uses);
                int high = (int)Math.Min(cap, (long)n + uses);
                AddRange(next, low, high);
            }
            entry.Counts = next;
        }
        Publish(target, entry, round, order, changes);
        return changes;
    }

    /// <summary>
    /// 回合型施加：绑定「受影响技能 + 来源宠物」。同源重复施加取较晚的失效回合（刷新，不叠加成两份）；
    /// 不同来源取并集（显示最大剩余），不把多个 3 回合窗口相加虚报更大数字。
    /// 失效回合 = 施加回合 + rounds，因此施加当回合显示 rounds，之后每个新回合初减 1。
    /// </summary>
    public IReadOnlyList<SkillBlindChangedEvent> ApplyRounds(uint round, int order, uint sourceUin,
        byte sourceIndex, uint sourceSkill, uint targetUin, byte targetIndex, uint skillId, int rounds)
    {
        var changes = new List<SkillBlindChangedEvent>();
        if (rounds <= 0 || skillId == 0 || sourceSkill == 0 || Find(targetUin, targetIndex) is not { Id: > 0 }
            || Find(sourceUin, sourceIndex) is not { Id: > 0 }) return changes;
        var source = new Source(sourceUin, sourceIndex, sourceSkill);
        var target = new Target(targetUin, targetIndex, skillId);
        if (!_rounds.TryGetValue(target, out var entry)) _rounds[target] = entry = new RoundEntry();
        uint end = round + (uint)rounds;
        if (entry.Sources.TryGetValue(source, out var previous) && previous > end) end = previous;
        entry.Sources[source] = end;
        PublishRounds(target, entry, round, order, changes);
        return changes;
    }

    /// <summary>每个新回合初调用一次：按失效回合重算剩余并逐条产生变更事件；同一回合重复观察不会重复递减。</summary>
    public IReadOnlyList<SkillBlindChangedEvent> AdvanceRound(uint round)
    {
        var changes = new List<SkillBlindChangedEvent>();
        if (round <= _round) return changes;
        _round = round;
        foreach (var pair in _rounds.ToArray())
        {
            var entry = pair.Value;
            foreach (var source in entry.Sources.Where(p => p.Value <= round).Select(p => p.Key).ToArray())
                entry.Sources.Remove(source);
            PublishRounds(pair.Key, entry, round, 0, changes);
        }
        return changes;
    }

    public IReadOnlyList<SkillBlindChangedEvent> Consume(uint round, int order, uint ownerUin,
        byte index, uint skillId)
    {
        var changes = new List<SkillBlindChangedEvent>();
        var key = new Target(ownerUin, index, skillId);
        if (!_entries.TryGetValue(key, out var entry)) return changes;
        entry.Counts = entry.Counts.Select(n => Math.Max(0, n - 1)).ToHashSet();
        Publish(key, entry, round, order, changes);
        return changes;
    }

    public IReadOnlyList<SkillBlindChangedEvent> OnSwitch(uint round, int order, uint ownerUin,
        byte oldIndex, byte newIndex)
    {
        var changes = new List<SkillBlindChangedEvent>();
        if (oldIndex == newIndex || Find(ownerUin, oldIndex) is not { Id: > 0 }
            || Find(ownerUin, newIndex) is not { Id: > 0 }) return changes;
        // 次数型由原宠的对应技能继续持有。换下只处理回合型。
        foreach (var pair in _rounds.ToArray())
        {
            var entry = pair.Value;
            var removed = entry.Sources.Keys.Where(source =>
                source.Uin == ownerUin && source.Index == oldIndex
                || pair.Key.Uin == ownerUin && pair.Key.Index == oldIndex).ToArray();
            if (removed.Length == 0) continue;
            foreach (var source in removed) entry.Sources.Remove(source);
            PublishRounds(pair.Key, entry, round, order, changes);
        }
        return changes;
    }

    private static int Capacity(Entry entry) =>
        (int)Math.Min(int.MaxValue, entry.Sources.Values.Sum(g => (long)g));

    private static void AddRange(HashSet<int> counts, int low, int high)
    {
        for (int n = low; n <= high; n++)
        {
            counts.Add(n);
            if (n == int.MaxValue) break;
        }
    }

    private static HashSet<int> WithoutSources(Entry entry, IReadOnlyCollection<Source> sources)
    {
        if (entry.Sources.Keys.All(sources.Contains)) return new HashSet<int> { 0 };
        int removedCap = (int)Math.Min(int.MaxValue, sources.Where(entry.Sources.ContainsKey)
            .Sum(source => (long)entry.Sources[source]));
        int retainedCap = (int)Math.Min(int.MaxValue, entry.Sources.Where(p => !sources.Contains(p.Key))
            .Sum(p => (long)p.Value));
        var counts = new HashSet<int>();
        foreach (int n in entry.Counts)
            AddRange(counts, Math.Max(0, n - removedCap), Math.Min(n, retainedCap));
        return counts;
    }

    private static void RemoveSources(Entry entry, IReadOnlyCollection<Source> sources)
    {
        var next = WithoutSources(entry, sources);
        foreach (var source in sources) entry.Sources.Remove(source);
        entry.Counts = next;
    }

    private void Publish(Target key, Entry entry, uint round, int order, List<SkillBlindChangedEvent> changes)
    {
        var spirit = Find(key.Uin, key.Index);
        if (spirit is null) { _entries.Remove(key); return; }
        int remaining = entry.Counts.Count == 1 ? entry.Counts.First() : -1;
        if (remaining == 0 || entry.Counts.Count == 0)
        {
            spirit.BlindUsesBySkill.Remove(key.Skill);
            _entries.Remove(key);
            remaining = 0;
        }
        else spirit.BlindUsesBySkill[key.Skill] = remaining;
        changes.Add(new SkillBlindChangedEvent(round, order, key.Uin, key.Index, key.Skill, remaining));
    }

    /// <summary>回合型读数只写展示投影（高位键），不改真实技能/PP；到 0 时移除并保留一条解除事件。</summary>
    private void PublishRounds(Target key, RoundEntry entry, uint round, int order,
        List<SkillBlindChangedEvent> changes)
    {
        var spirit = Find(key.Uin, key.Index);
        if (spirit is null) { _rounds.Remove(key); return; }
        int remaining = entry.Sources.Count == 0 ? 0
            : (int)entry.Sources.Values.Max(end => Math.Max(0L, (long)end - round));
        if (remaining <= 0)
        {
            spirit.BlindUsesBySkill.Remove(key.Skill | RoundsKey);
            _rounds.Remove(key);
            remaining = 0;
        }
        else spirit.BlindUsesBySkill[key.Skill | RoundsKey] = remaining;
        changes.Add(new SkillBlindChangedEvent(round, order, key.Uin, key.Index, key.Skill, remaining,
            SkillBlindKind.Rounds));
    }
}
