namespace Tianji.Core.Combat;

/// <summary>避匿分支由独立治疗和全槽删PP回执确认，随机分支保留在内部。</summary>
internal sealed class VeilBloodlineMarks(CombatModel model)
{
    internal const string FogKey = "veil_fog", BladeKey = "veil_blade";
    internal const uint Prison = 3817, Rail = 3818, Pierce = 3819;
    private const int Dark = 16;
    private const ushort Talent = 120;
    private readonly MarkRoundReceipts _receipts = new();
    private readonly Dictionary<uint, Entry> _entries = new();
    private bool _enabled;

    private sealed class Entry(SpiritState spirit)
    {
        public SpiritState Spirit { get; } = spirit;
        public int PrisonUses;
        public uint PrisonRound, LastRead;
        public bool Fog, Blade, CouldHaveFog;
    }

    private static bool Equipped(SpiritState? spirit) => BloodRules.HasAwakenedTalent(spirit, Talent);
    private static void Clear(Entry entry)
    {
        entry.Spirit.TalentDisplayMarks.Remove(FogKey);
        entry.Spirit.TalentDisplayMarks.Remove(BladeKey);
    }

    public void Reset()
    {
        foreach (var entry in _entries.Values) Clear(entry);
        _entries.Clear();
        _receipts.Reset();
        _enabled = false;
    }

    public void Begin()
    {
        _enabled = model.MySpirits.Any(Equipped) || model.RivalSpirits.Any(Equipped);
        if (!_enabled) return;
        Enter(model.MyUin, (byte)model.MyActiveIndex);
        Enter(model.RivalUin, (byte)model.RivalActiveIndex);
    }

    private void Enter(uint uid, byte index)
    {
        if (model.State.SideOf(uid) is not { } side || BattleState.Find(side, index) is not { Id: > 0 } sp) return;
        if (_entries.TryGetValue(uid, out var old) && old.Spirit.Index == index) return;
        if (_entries.Remove(uid, out var leaving)) Clear(leaving);
        if (Equipped(sp)) _entries[uid] = new(sp);
    }

    public void OnReplace(ReplaceSpirit change)
    {
        if (_enabled) Enter(change.Id, change.NewIndex);
    }

    public void ObserveRound(FightResult result, CombatCatalog? cat)
    {
        if (!_enabled) return;
        foreach (var (block, _) in _receipts.Read(result))
        {
            if (block.Value is not AttackResInfo a) continue;
            if (a.SkillType == CombatSession.SkillTypeChangeSpirit && a.SkillId is >= 1 and <= 6)
                Enter(a.OffenseId, (byte)a.SkillId);
            if (a.SkillType != 1 || !_entries.TryGetValue(a.OffenseId, out var entry) || entry.Spirit.Index != a.OffenseIndex) continue;
            if (!a.IsMiss && (a.AttackAffects.Count == 0 || CombatModel.IsPpOnlySupplement(a))) continue;
            if (a.SkillId == Prison)
                ObservePrison(a, entry, result.Round,
                    entry.Spirit.TalentDisplayMarks.Values.Any(mark => mark.FlatHealingReduction)
                    || FlatHealingMechanics.MayChangeBeforeHealing(model, result, a));
            else if (a.SkillId == Rail) ObserveRail(a, entry);
            else if (a.SkillId == Pierce || cat?.Skill(a.SkillId)?.Property == Dark) entry.CouldHaveFog = true;
        }
    }

    private static void ObservePrison(AttackResInfo attack, Entry entry, uint round, bool flatHealingPossible)
    {
        if (entry.PrisonRound != round)
        {
            entry.PrisonRound = round;
            entry.PrisonUses++;
        }
        if (entry.LastRead == round) return;
        var heal = attack.AttackAffects.FirstOrDefault(a => a.Id == attack.OffenseId && a.Index == attack.OffenseIndex
            && !a.IsPp && a.HpVar is { HitTimes: 1, HpV: > 0 });
        if (heal is null || attack.MyDetreat == 0 || flatHealingPossible)
        {
            entry.CouldHaveFog = true;
            return;
        }
        entry.LastRead = round;
        int scaled = Math.Min(550, 200 + 50 * entry.PrisonUses) * attack.MyDetreat;
        int baseHeal = scaled / 100;
        // 回执的回复系数已经含5%标记被动和其它增减疗，避匿当轮15%另乘。
        if (heal.HpVar.HpV > baseHeal && (heal.HpVar.HpV == scaled * 115 / 10_000 || heal.HpVar.HpV == baseHeal * 115 / 100))
            entry.Blade = true;
        else if (heal.HpVar.HpV == baseHeal)
            entry.Fog = entry.CouldHaveFog = true;
        else entry.CouldHaveFog = true;
    }

    private static void ObserveRail(AttackResInfo attack, Entry entry)
    {
        if (attack.IsMiss) return;
        byte[]? previous = null;
        bool hit = false;
        foreach (var affect in attack.AttackAffects.Where(a => a.Id == attack.DefenseId && a.Index == attack.DefenseIndex))
        {
            if (affect.HpVar.HitTimes > 0) hit = true;
            if (!affect.IsPp || affect.PpVar.Length != 4) continue;
            var now = affect.PpVar;
            if (previous is not null && previous.Count(pp => pp > 0) >= 2
                && previous.Select(pp => Math.Max(pp - 1, 0)).SequenceEqual(now.Select(pp => (int)pp)))
                entry.Fog = entry.CouldHaveFog = hit = true;
            previous = now;
        }
        // 烙轨链命中时雾灵分支会清仗剑。若分支未区分，原仗剑也失去存在的确证。
        if (hit && entry.CouldHaveFog) entry.Blade = false;
    }

    public void Publish()
    {
        foreach (var entry in _entries.Values)
        {
            Clear(entry);
            if (entry.Spirit.Died) continue;
            if (entry.Fog)
                entry.Spirit.TalentDisplayMarks[FogKey] = new(FogKey,
                    "雾灵\n取得时先手值+1，该自然回合对手的精力回复和伤害降低15%。\n烙轨链命中可删对手全技能1PP并清除仗剑。",
                    Summary: "雾灵") { Origin = MarkOrigin.Self };
            if (entry.Blade)
                entry.Spirit.TalentDisplayMarks[BladeKey] = new(BladeKey,
                    "仗剑\n取得时先手值−1，该自然回合自身的精力回复和伤害提升15%。\n烙轨链必中，先手值−1，后手必定暴击。",
                    Summary: "仗剑") { Origin = MarkOrigin.Self };
        }
    }
}
