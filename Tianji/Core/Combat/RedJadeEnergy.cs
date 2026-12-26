namespace Tianji.Core.Combat;

/// <summary>伴生红玉只读取实际结算、存活位置和双方实际的技能槽。</summary>
internal sealed class RedJadeEnergy(CombatModel model)
{
    internal const string Key = "red_jade_energy";
    private const ushort Talent = 124;
    private const int Capacity = 100;

    private readonly record struct Levels(int Min, int Max)
    {
        public Levels Add(Levels gain) => new(Math.Min(Capacity, Min + gain.Min), Math.Min(Capacity, Max + gain.Max));
        public Levels Half() => new(Min / 2, Max / 2);
        public Levels Include(Levels other) => new(Math.Min(Min, other.Min), Math.Max(Max, other.Max));
    }

    private sealed class Entry(SpiritState spirit)
    {
        public SpiritState Spirit { get; } = spirit;
        public Levels Before;
        public Levels? Gain;
        public bool ActiveCast, GainedBeforeCast;
    }

    private readonly record struct Turn(bool Skill, int? Slot = null, bool Confirmed = true);
    private readonly MarkRoundReceipts _receipts = new();
    private readonly Dictionary<uint, byte> _field = new();
    private readonly Dictionary<uint, Entry> _entries = new();
    private readonly Dictionary<(uint, byte), ushort> _hp = new();
    private readonly Dictionary<uint, Turn> _turns = new();
    private bool _enabled, _settled;
    private uint _round;

    private static bool Equipped(SpiritState? sp) => BloodRules.HasAwakenedTalent(sp, Talent);
    private uint Enemy(uint uid) => uid == model.MyUin ? model.RivalUin : model.MyUin;

    public void Reset()
    {
        foreach (var entry in _entries.Values) entry.Spirit.TalentDisplayMarks.Remove(Key);
        _receipts.Reset();
        _field.Clear();
        _entries.Clear();
        _hp.Clear();
        _turns.Clear();
        _enabled = _settled = false;
        _round = 0;
    }

    public void Begin()
    {
        _enabled = model.MySpirits.Any(Equipped) || model.RivalSpirits.Any(Equipped);
        if (!_enabled) return;
        foreach (var sp in model.MySpirits) _hp[(model.MyUin, (byte)sp.Index)] = sp.Hp;
        foreach (var sp in model.RivalSpirits) _hp[(model.RivalUin, (byte)sp.Index)] = sp.Hp;
        Enter(model.MyUin, (byte)model.MyActiveIndex);
        Enter(model.RivalUin, (byte)model.RivalActiveIndex);
        Publish();
    }

    private void Enter(uint uin, byte index)
    {
        if (_field.GetValueOrDefault(uin) == index || model.State.SideOf(uin) is not { } side
            || BattleState.Find(side, index) is not { Id: > 0 } sp) return;
        _field[uin] = index;
        if (_entries.Remove(uin, out var leaving)) leaving.Spirit.TalentDisplayMarks.Remove(Key);
        if (Equipped(sp)) _entries[uin] = new(sp);
    }

    public void OnReplace(ReplaceSpirit change)
    {
        if (!_enabled) return;
        Enter(change.Id, change.NewIndex);
        Publish();
    }

    public void ObserveRound(FightResult result, Func<AttackResInfo, int, bool> continuation)
    {
        if (!_enabled || result.Round < _round) return;
        if (result.Round != _round)
        {
            foreach (var (uid, entry) in _entries)
            {
                entry.Before = Current(uid, entry);
                entry.Gain = null;
                entry.ActiveCast = entry.GainedBeforeCast = false;
            }
            _round = result.Round;
            _turns.Clear();
            _settled = false;
        }

        foreach (var (block, order) in _receipts.Read(result))
        {
            if (block.Value is AttackResInfo attack) ObserveAttack(attack, order, continuation);
            if (block.Value is BuffAffect buff)
            {
                if (buff.HasHpReceipt()) Record(buff.Id, buff.Index, buff.HpVar);
                if (buff.Other is { } other && other.HasHpReceipt()) Record(other.Id, other.Index, other.HpVar);
            }
        }
        _settled |= result.CombatResInfo is not null;
        Publish();
    }

    private void ObserveAttack(AttackResInfo attack, int order, Func<AttackResInfo, int, bool> continuation)
    {
        uint uid = attack.OffenseId;
        if (attack.SkillType is >= 2 and <= 4 && _field.ContainsKey(uid))
            _turns.TryAdd(uid, new(false));
        if (attack.SkillType == CombatSession.SkillTypeChangeSpirit && attack.SkillId is >= 1 and <= 6)
            Enter(uid, (byte)attack.SkillId);

        Entry? earning = null;
        Levels before = default;
        if (attack.SkillId > 0 && attack.SkillType is 1 or 5 && _field.GetValueOrDefault(uid) == attack.OffenseIndex
            && model.State.SideOf(uid) is { } side)
        {
            bool carry = continuation(attack, order);
            bool payload = attack.AttackAffects.Count > 0 && !CombatModel.IsPpOnlySupplement(attack);
            bool formal = attack.SkillType == 1 && !carry;
            bool active = formal && (payload || attack.IsMiss || uid == model.MyUin
                && model.ContinuationActions.Matches(_round, attack.OffenseIndex, attack.SkillId));
            bool firstChoice = false;
            if (formal && (!_turns.TryGetValue(uid, out var existing) || !existing.Confirmed))
            {
                _turns[uid] = active ? new(true, SlotOf(BattleState.Find(side, attack.OffenseIndex), attack.SkillId))
                    : new(true, Confirmed: false);
                firstChoice = active;
            }
            if (_entries.TryGetValue(uid, out var entry) && entry.Spirit.Index == attack.OffenseIndex)
            {
                if (firstChoice)
                {
                    entry.ActiveCast = true;
                    entry.GainedBeforeCast = entry.Gain.HasValue;
                }
                if (!entry.Gain.HasValue && (active || carry || attack.SkillType == 5 && payload))
                {
                    earning = entry;
                    before = GainFrom(Enemy(uid));
                }
            }
        }

        foreach (var affect in attack.AttackAffects)
        {
            if (affect.HasHpReceipt()) Record(affect.Id, affect.Index, affect.HpVar);
            if (affect.HasAllHp)
                for (int i = 0; i < affect.AllSpiritsHp.Count && i < 6; i++)
                    if (_hp.ContainsKey((affect.Id, (byte)(i + 1)))) _hp[(affect.Id, (byte)(i + 1))] = affect.AllSpiritsHp[i];
        }
        if (earning is not null) earning.Gain = before.Include(GainFrom(Enemy(uid)));
    }

    private static int? SlotOf(SpiritState? sp, uint skill)
    {
        if (sp is null || skill > ushort.MaxValue) return null;
        int slot = Array.IndexOf(sp.SkillIds, (ushort)skill);
        return slot >= 0 && Array.LastIndexOf(sp.SkillIds, (ushort)skill) == slot ? slot : null;
    }

    private void Record(uint uid, byte index, HpVar hp)
    {
        if (_hp.ContainsKey((uid, index))) _hp[(uid, index)] = hp.HpLeft;
    }

    private Levels GainFrom(uint enemy)
    {
        if (!_field.TryGetValue(enemy, out byte active) || model.State.SideOf(enemy) is not { } team) return new(0, 20);
        int ordinary = 0, unknown = 0;
        foreach (var pet in team.Where(sp => sp.Index != active && sp.Id > 0))
        {
            if (pet.MaxHp == 0 || !_hp.TryGetValue((enemy, (byte)pet.Index), out ushort hp)) unknown++;
            else if (hp > 0) ordinary++;
        }
        return new(4 * ordinary, 4 * (ordinary + unknown));
    }

    private Levels Current(uint uid, Entry entry)
    {
        var added = entry.Before.Add(entry.Gain.GetValueOrDefault());
        if (!entry.ActiveCast)
        {
            if (_turns.TryGetValue(uid, out var pending) && !pending.Confirmed)
                return added.Half().Include(added.Add(GainFrom(Enemy(uid))));
            return added;
        }
        bool enemyActed = _turns.TryGetValue(Enemy(uid), out var enemy);
        if (enemyActed && !enemy.Skill || !enemyActed && _settled) return added;
        int? mine = _turns[uid].Slot;
        if (mine.HasValue && enemy.Slot.HasValue && mine != enemy.Slot) return added;
        var halved = added.Half();
        // 同段进账与同槽扣减没有本机顺序证据。先独立结算过进账时，后来的主动才确定是先加后减。
        if (!entry.GainedBeforeCast) halved = halved.Include(entry.Before.Half().Add(entry.Gain.GetValueOrDefault()));
        return mine.HasValue && enemy.Slot.HasValue ? halved : added.Include(halved);
    }

    private void Publish()
    {
        foreach (var (uid, entry) in _entries)
        {
            if (_hp.GetValueOrDefault((uid, (byte)entry.Spirit.Index)) == 0)
            {
                entry.Spirit.TalentDisplayMarks.Remove(Key);
                continue;
            }
            var value = Current(uid, entry);
            string summary = value.Min == value.Max ? $"红玉能量{value.Min}" : "红玉能量";
            string tip = value.Min == value.Max ? $"红玉能量：{value.Min} / {Capacity}" : "红玉能量";
            entry.Spirit.TalentDisplayMarks[Key] = new(Key,
                tip + "\n每轮首次技能结算按敌方场下存活宠物数积攒。双方主动使用同槽技能时扣除一半，扣除量向上取整。换下后重新起算。",
                Summary: summary) { Origin = MarkOrigin.Self, ResourceLayers = value.Min == value.Max ? value.Min : null };
        }
    }
}
