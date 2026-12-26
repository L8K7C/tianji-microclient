namespace Tianji.Core.Combat;

internal sealed class JinyaoSleepMarks(CombatModel model)
{
    internal const string Key = "jinyao_sleep";
    private const ushort Talent = 96;

    private sealed class Entry(SpiritState pet)
    {
        internal readonly SpiritState Pet = pet;
        internal bool Started;
        internal int Low, High;
        internal int? Awake, BenchHp;
        internal uint LastAction;
    }

    private readonly MarkRoundReceipts _receipts = new();
    private readonly Dictionary<(uint, int), int?> _hp = new();
    private readonly Dictionary<uint, Entry> _entries = new();
    private bool _enabled;
    private uint _round;

    internal void Reset()
    {
        foreach (var entry in _entries.Values) entry.Pet.TalentDisplayMarks.Remove(Key);
        _entries.Clear();
        _hp.Clear();
        _receipts.Reset();
        _enabled = false;
        _round = 0;
    }

    internal void Begin()
    {
        _enabled = model.MySpirits.Concat(model.RivalSpirits).Any(p => BloodRules.HasAwakenedTalent(p, Talent));
        if (!_enabled) return;
        foreach (var (uid, team, index) in new[] { (model.MyUin, model.MySpirits, model.MyActiveIndex),
            (model.RivalUin, model.RivalSpirits, model.RivalActiveIndex) })
        {
            foreach (var pet in team.Where(p => p.Id > 0))
                _hp[(uid, pet.Index)] = pet.MaxHp > 0 ? pet.Hp : null;
            Enter(uid, index);
        }
    }

    private void Enter(uint uid, int index)
    {
        if (model.State.SideOf(uid) is not { } team || BattleState.Find(team, index) is not { Id: > 0 } pet) return;
        if (_entries.TryGetValue(uid, out var old) && old.Pet == pet) return;
        if (_entries.Remove(uid, out old)) old.Pet.TalentDisplayMarks.Remove(Key);
        if (BloodRules.HasAwakenedTalent(pet, Talent)) _entries[uid] = new(pet);
    }

    internal void OnReplace(ReplaceSpirit change)
    {
        if (_enabled) Enter(change.Id, change.NewIndex);
    }

    internal void ObserveRound(FightResult result, Func<AttackResInfo, int, bool> continuation)
    {
        if (!_enabled || result.Round < _round) return;
        if (result.Round > _round + 1)
        {
            foreach (var key in _hp.Keys.ToArray()) _hp[key] = null;
            foreach (var entry in _entries.Values)
            {
                entry.Low = 0;
                entry.High = 5;
                entry.BenchHp = null;
                entry.Started = true;
                entry.Awake = null;
                Publish(entry);
            }
        }
        _round = result.Round;
        foreach (var (block, order) in _receipts.Read(result))
        {
            if (block.Value is BuffAffect buff)
            {
                for (BuffAffect? b = buff; b != null; b = b.Other) if (b.HasHpReceipt()) SetHp(b.Id, b.Index, b.HpVar.HpLeft);
                continue;
            }
            if (block.Value is not AttackResInfo a) continue;
            if (a.SkillType == CombatSession.SkillTypeChangeSpirit && a.SkillId is >= 1 and <= 6)
                Enter(a.OffenseId, (int)a.SkillId);
            _entries.TryGetValue(a.OffenseId, out var entry);
            bool active = entry != null && entry.Pet.Index == a.OffenseIndex && entry.LastAction != _round
                && a.SkillType == 1 && a.SkillId != 0 && !continuation(a, order)
                && (a.IsMiss || !CombatModel.IsPpOnlySupplement(a) && (a.IsHurt || a.AttackAffects.Count > 0)
                    || a.OffenseId == model.MyUin && model.ContinuationActions.Matches(_round, a.OffenseIndex, a.SkillId));
            if (active && !entry!.Started)
            {
                var bench = Bench(a.OffenseId, entry.Pet.Index);
                int alive = bench.Count(h => h is > 0);
                entry.Low = (alive + 1) / 2;
                entry.High = (alive + bench.Count(h => h is null) + 1) / 2;
                entry.Awake = entry.Low == entry.High ? entry.Low : null;
            }
            foreach (var affect in a.AttackAffects)
            {
                if (affect.HasHpReceipt()) SetHp(affect.Id, affect.Index, affect.HpVar.HpLeft);
                if (affect.HasAllHp)
                    for (int i = 0; i < Math.Min(6, affect.AllSpiritsHp.Count); i++)
                        SetHp(affect.Id, i + 1, affect.AllSpiritsHp[i]);
            }
            if (!active || !_entries.TryGetValue(a.OffenseId, out entry)) continue;
            var after = Bench(a.OffenseId, entry.Pet.Index);
            int? sum = after.All(h => h.HasValue) ? after.Sum(h => h.GetValueOrDefault()) : null;
            if (entry.Started)
            {
                int? change = sum.HasValue && entry.BenchHp.HasValue ? sum.Value.CompareTo(entry.BenchHp.Value) : null;
                entry.Low = Math.Clamp(entry.Low + (change ?? -1), 0, 5);
                entry.High = Math.Clamp(entry.High + (change ?? 1), 0, 5);
            }
            entry.Started = true;
            entry.BenchHp = sum;
            entry.LastAction = _round;
            Publish(entry);
        }
    }

    private int?[] Bench(uint uid, int active) =>
        _hp.Where(pair => pair.Key.Item1 == uid && pair.Key.Item2 != active).Select(pair => pair.Value).ToArray();


    private void SetHp(uint uid, int index, int hp)
    {
        if (!_hp.ContainsKey((uid, index))) return;
        _hp[(uid, index)] = hp;
        if (hp == 0 && _entries.TryGetValue(uid, out var entry) && entry.Pet.Index == index)
        {
            entry.Pet.TalentDisplayMarks.Remove(Key);
            _entries.Remove(uid);
        }
    }

    private static void Publish(Entry entry)
    {
        var parts = new List<string>(2);
        if (entry.Low == entry.High) parts.Add($"寐{entry.Low}");
        if (entry.Awake.HasValue) parts.Add($"寤{entry.Awake}");
        if (parts.Count == 0) { entry.Pet.TalentDisplayMarks.Remove(Key); return; }
        string summary = string.Join("·", parts);
        entry.Pet.TalentDisplayMarks[Key] = PetMarkDefinition.Sleep.Create(summary, summary, origin: MarkOrigin.Self)
            with { ResourceLayers = entry.Low == entry.High ? entry.Low : null };
    }
}
