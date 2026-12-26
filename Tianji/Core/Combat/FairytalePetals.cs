namespace Tianji.Core.Combat;

/// <summary>童话书页的花瓣按实际承伤段观察，仅发布自身血脉读数。</summary>
internal sealed class FairytalePetals(CombatModel model)
{
    internal const string Key = "fairytale_petals";
    private const uint Species = 3425;
    private const ushort Talent = 133;
    private const int Capacity = 20;
    private readonly MarkRoundReceipts _receipts = new();
    private readonly Dictionary<uint, byte> _active = new();
    private readonly Dictionary<uint, Entry> _entries = new();
    private bool _enabled;

    private sealed class Entry(SpiritState spirit)
    {
        public SpiritState Spirit { get; } = spirit;
        public int Hp = spirit.Hp;
        public int Shield = spirit.Shield;
        public int Collected;
        public bool Complete = true;

        public void Receive(HpVar hp, bool absorbed = false)
        {
            if (hp.HitTimes == 0 && hp.HpV == 0) return;
            if (Hp > 0 && (hp.HpV < 0 || absorbed))
            {
                Collected = Math.Min(Capacity, Collected + 1);
                if (hp.HitTimes != 1) Complete = false;
            }
            Hp = hp.HpLeft;
        }

        public void Snapshot(int hp)
        {
            if (hp < Hp) Complete = false;
            Hp = hp;
        }
    }

    private static bool Equipped(SpiritState? spirit) => spirit is { Id: Species } && BloodRules.HasAwakenedTalent(spirit, Talent);

    public void Reset()
    {
        foreach (var entry in _entries.Values) entry.Spirit.TalentDisplayMarks.Remove(Key);
        _active.Clear();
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
        Publish();
    }

    private void Enter(uint uin, byte next)
    {
        if (_active.GetValueOrDefault(uin) == next || model.State.SideOf(uin) is not { } side
            || BattleState.Find(side, next) is not { Id: > 0 } sp) return;
        _active[uin] = next;
        if (_entries.Remove(uin, out var leaving)) leaving.Spirit.TalentDisplayMarks.Remove(Key);
        if (Equipped(sp)) _entries[uin] = new(sp);
    }

    public void OnReplace(ReplaceSpirit change)
    {
        if (!_enabled) return;
        Enter(change.Id, change.NewIndex);
        Publish();
    }

    public void ObserveRound(FightResult result)
    {
        if (!_enabled) return;
        foreach (var (block, _) in _receipts.Read(result))
        {
            if (block.Value is BuffAffect buff)
            {
                ReceiveBuff(buff);
                if (buff.Other is { } other) ReceiveBuff(other);
            }
            else if (block.Value is AttackResInfo attack) ObserveAttack(attack);
        }
        Publish();
    }

    private void ReceiveBuff(BuffAffect buff)
    {
        if (_entries.TryGetValue(buff.Id, out var active) && active.Spirit.Index == buff.Index)
            active.Receive(buff.HpVar);
    }

    private void ObserveAttack(AttackResInfo attack)
    {
        if (CombatModel.IsPpOnlySupplement(attack)) return;
        bool swap = attack.SkillType == CombatSession.SkillTypeChangeSpirit;
        // 护盾末值与真实承伤收据配对。换宠头的 myProxy 属于换出位置。
        if (!swap) ObserveSide(attack, attack.OffenseId, attack.OffenseIndex, attack.MyProxy, incoming: false);
        ObserveSide(attack, attack.DefenseId, attack.DefenseIndex, attack.OtherProxy, incoming: true);
        if (swap && attack.SkillId is >= 1 and <= 6) Enter(attack.OffenseId, (byte)attack.SkillId);
    }

    private void ObserveSide(AttackResInfo attack, uint uin, byte slot, ushort shield, bool incoming)
    {
        if (!_entries.TryGetValue(uin, out var active)) return;
        bool shieldKnown = active.Spirit.Index == slot && attack.AttackAffects.Count != 0;
        bool shieldHit = shieldKnown && incoming && attack.IsHurt && !attack.IsMiss && shield < active.Shield;
        var affects = attack.AttackAffects.Where(affect => affect.Id == uin);
        int zeroHits = shieldHit ? affects.Count(a => a.Index == active.Spirit.Index && a.HpVar is { HitTimes: 1, HpV: 0 }) : 0;
        foreach (var affect in affects)
        {
            if (affect.Index == active.Spirit.Index && (affect.HasHpReceipt()))
                active.Receive(affect.HpVar, zeroHits == 1 && affect.HpVar is { HitTimes: 1, HpV: 0 });
            if (affect.HasAllHp && affect.AllSpiritsHp.Count >= active.Spirit.Index)
                active.Snapshot(affect.AllSpiritsHp[active.Spirit.Index - 1]);
        }
        if (shieldHit && (zeroHits > 1 || zeroHits == 0 && !affects.Any(a => a.Index == slot && a.HpVar.HpV < 0
            && (a.HpVar.HitTimes > 0 || !a.IsPp))))
            active.Complete = false;
        if (shieldKnown) active.Shield = shield;
    }

    private void Publish()
    {
        foreach (var entry in _entries.Values)
        {
            if (entry.Hp <= 0)
            {
                entry.Spirit.TalentDisplayMarks.Remove(Key);
                continue;
            }
            bool exact = entry.Complete || entry.Collected == Capacity;
            string summary = exact ? $"花瓣{entry.Collected}/{Capacity}" : "花瓣";
            string tip = exact ? $"花瓣：已收藏 {entry.Collected} / {Capacity}" : "花瓣";
            entry.Spirit.TalentDisplayMarks[Key] = new(Key, tip, Summary: summary) { Origin = MarkOrigin.Self, ResourceLayers = exact ? entry.Collected : null };
        }
    }
}
