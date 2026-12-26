using System.Text.Json;

namespace Tianji.Core.Combat;

/// <summary>
/// 蜜瓜啵啵甜品酿造的展示状态观察器。模型前读取；不改HP/PP、不发查询或动作。
/// 来源：lkb_skills.json#/1260、#/1261/formula_text；物种3345，无记录血脉。
/// 仅所有候选均确认本次酿造因甜度达到20而终止时，允许调用者清3761来源Guard。
/// 150伤害、最终天气、缺少续段均不是终止证据。
/// </summary>
public sealed class DessertGuardMechanics
{
    public const uint Species = 3345, Brew = 3761, Gift = 3762;
    private readonly CombatModel _model;
    private readonly record struct Pet(uint Uin, byte Index);
    private readonly record struct Plan(byte Sweet, byte Desserts, byte Left, bool Terminated, bool Started = false);
    private readonly record struct Head(Pet Pet, byte Type, uint Skill);
    private sealed record Entry(AttackResInfo? Attack = null, ReplaceSpirit? Replace = null);
    private sealed class Input
    {
        public bool PossibleBrew, BrewOne, BrewFive, GiftSeen, GiftReceived;
        public int BrewSpends;
    }
    private readonly record struct Choice(byte Type, uint Skill, bool Unknown = false, bool Conflict = false);
    private readonly Dictionary<Pet, HashSet<Plan>> _states = new(), _before = new();
    private readonly Dictionary<uint, byte> _field = new(), _fieldBefore = new();
    private readonly Dictionary<Pet, byte[]> _serverPps = new(), _ppsBefore = new();
    private readonly HashSet<Pet> _knownEmpty = new(), _emptyBefore = new();
    private readonly List<Entry> _entries = new();
    private readonly HashSet<string> _seen = new(StringComparer.Ordinal);
    private CombatCatalog? _catalog;
    private uint _round;
    private bool _begun, _completeOpening;

    public DessertGuardMechanics(CombatModel model) => _model = model;
    private bool Known(uint uid) => uid != 0 && (uid == _model.MyUin || uid == _model.RivalUin);
    private uint Enemy(uint uid) => uid == _model.MyUin ? _model.RivalUin : _model.MyUin;
    private SpiritState? Find(Pet pet) => pet.Uin == _model.MyUin ? BattleState.Find(_model.MySpirits, pet.Index)
        : pet.Uin == _model.RivalUin ? BattleState.Find(_model.RivalSpirits, pet.Index) : null;
    private static bool Relevant(SpiritState sp) => sp.Id == Species || sp.SkillIds.Any(id => id == Brew || id == Gift);
    private static HashSet<Plan> Zero() => new() { new(0, 0, 0, false) };
    private static HashSet<Plan> Unknown()
    {
        var result = new HashSet<Plan>();
        for (byte sweet = 0; sweet < 20; sweet++)
            for (byte count = 0; count <= 2; count++)
                for (byte left = 0; left <= 7; left++)
                {
                    result.Add(new(sweet, count, left, false, true));
                    if (left == 0) result.Add(new(sweet, count, left, false, false));
                }
        return result;
    }
    public void Reset()
    {
        _states.Clear(); _before.Clear(); _field.Clear(); _fieldBefore.Clear();
        _serverPps.Clear(); _ppsBefore.Clear(); _entries.Clear(); _seen.Clear();
        _knownEmpty.Clear(); _emptyBefore.Clear();
        _round = 0; _begun = _completeOpening = false; _catalog = null;
    }
    public void Begin()
    {
        Reset(); _begun = true;
        _completeOpening = _model.StartedAt != default && _model.Round == 0;
        foreach (var (uid, team) in new[] { (_model.MyUin, _model.MySpirits), (_model.RivalUin, _model.RivalSpirits) })
            foreach (var sp in team.Where(sp => sp.Id > 0 && sp.Index is >= 1 and <= 6))
            {
                var pet = new Pet(uid, (byte)sp.Index);
                if (_completeOpening) _knownEmpty.Add(pet);
                if (Relevant(sp)) _states[pet] = _completeOpening ? Zero() : Unknown();
                if (_completeOpening && sp.PpKnown) _serverPps[pet] = (byte[])sp.Pps.Clone();
            }
        _field[_model.MyUin] = (byte)_model.MyActiveIndex;
        _field[_model.RivalUin] = (byte)_model.RivalActiveIndex;
        SaveBefore();
    }
    private void SaveBefore()
    {
        _before.Clear(); foreach (var (pet, states) in _states) _before[pet] = states.ToHashSet();
        _fieldBefore.Clear(); foreach (var pair in _field) _fieldBefore[pair.Key] = pair.Value;
        _ppsBefore.Clear(); foreach (var (pet, pp) in _serverPps) _ppsBefore[pet] = (byte[])pp.Clone();
        _emptyBefore.Clear(); _emptyBefore.UnionWith(_knownEmpty);
    }
    public void OnReplace(ReplaceSpirit change)
    {
        if (!_begun) Begin();
        if (!Known(change.Id) || change.OldIndex == change.NewIndex
            || change.NewIndex is < 1 or > 6 || Find(new(change.Id, change.NewIndex)) is not { Id: > 0 }) return;
        // 同一轮可以先离场、返场、再离场。只有仍在原槽时，相同通知才是新的切换。
        string key = "replace/" + JsonSerializer.Serialize(change);
        if (!_seen.Add(key) && _field.GetValueOrDefault(change.Id) != change.OldIndex) return;
        _entries.Add(new(Replace: change)); Replay();
    }
    internal byte FieldIndex(uint uid) => _field.GetValueOrDefault(uid);
    private static bool Props(SpiritProps p) => p.Pa != 0 || p.Pd != 0 || p.Ma != 0 || p.Md != 0
        || p.Ve != 0 || p.Sp != 0 || p.Dp != 0 || p.Crit != 0;
    private static bool Effects(AttackResInfo a) => a.IsMiss || a.AttackAffects.Any(af =>
        af.HasHpReceipt() || af.HasAllHp
        || Props(af.ProVars) || af.BuffVars.Count > 0 || af.ImmunityVars.Count > 0);
    private bool MayContinue(AttackResInfo a, Dictionary<Pet, HashSet<Plan>> states)
    {
        if (a.SkillId == Brew && states.TryGetValue(new(a.OffenseId, a.OffenseIndex), out var old)
            && old.Any(p => p.Started || p.Left > 0)) return true;
        if (a.SkillId is 2434 or 3268 or 3491 or 3768 or 3911 or 3971) return true;
        string? description = _catalog?.Skill(a.SkillId)?.Description;
        return description is not null && (description.Contains("连续", StringComparison.Ordinal)
            || description.Contains("额外发动", StringComparison.Ordinal));
    }
    public void ObserveRound(FightResult result, CombatCatalog? cat, Action<string>? trace = null)
    {
        if (result.Round < _round || result.Round < _model.Round) return;
        if (!_begun) Begin();
        if (cat is not null) _catalog = cat;
        bool gap = _round == 0 ? result.Round > 1 : result.Round > _round + 1;
        bool relatedPacket = result.Blocks.Any(b => b.Value is AttackResInfo { SkillId: Brew or Gift });
        if (_states.Count == 0 && !_model.MySpirits.Any(Relevant) && !_model.RivalSpirits.Any(Relevant) && !relatedPacket)
        {
            // 普通局不创建全队资源候选、不重放动作。轻量空资源身份留给以后动态见到本技能。
            if (gap) { _knownEmpty.Clear(); _serverPps.Clear(); _completeOpening = false; }
            _round = result.Round; _entries.Clear(); _seen.Clear();
            _field[_model.MyUin] = (byte)_model.MyActiveIndex;
            _field[_model.RivalUin] = (byte)_model.RivalActiveIndex;
            SaveBefore(); return;
        }
        if (_round != result.Round)
        {
            if (gap)
            {
                // 未见动作可能包括重施、积累和赠予；旧PP不能证明本轮重新消耗。
                foreach (var pet in _states.Keys.ToArray()) _states[pet] = Unknown();
                _serverPps.Clear(); _knownEmpty.Clear(); _completeOpening = false;
            }
            else if (_round != 0)
                foreach (var pet in _states.Keys.ToArray())
                    _states[pet] = _states[pet].Select(p => p with { Left = (byte)Math.Max(0, p.Left - 1) }).ToHashSet();
            _round = result.Round; _entries.Clear(); _seen.Clear(); SaveBefore();
        }
        foreach (var a in result.Blocks.Select(b => b.Value).OfType<AttackResInfo>())
            if (Known(a.OffenseId) && _seen.Add("attack/" + JsonSerializer.Serialize(a))) _entries.Add(new(a));
        Replay();
        foreach (var pet in _states.Keys.Where(p => WasTerminated(p.Uin, p.Index, Brew)))
            trace?.Invoke($"dessert-guard terminated round={_round} side={pet.Uin} index={pet.Index} reason=sweetness20");
    }
    private void Replay()
    {
        var states = _before.ToDictionary(p => p.Key, p => p.Value.ToHashSet());
        var fields = new Dictionary<uint, byte>(_fieldBefore);
        var pps = _ppsBefore.ToDictionary(p => p.Key, p => (byte[])p.Value.Clone());
        var retired = new HashSet<Pet>();
        var inputs = new Dictionary<Pet, Input>();
        var choices = new Dictionary<uint, Choice>();
        var seenHeads = new HashSet<Head>();
        var spentHeads = new Dictionary<Head, int>();
        var empty = _emptyBefore.ToHashSet();
        // 同动作的绝对PP可晚于HP补到；先合并本轮所有服务端PP，再判本动作是否重新消耗。
        foreach (var a in _entries.Where(e => e.Attack is not null).Select(e => e.Attack!))
        {
            var pet = new Pet(a.OffenseId, a.OffenseIndex);
            var head = new Head(pet, a.SkillType, a.SkillId);
            foreach (var af in a.AttackAffects.Where(af => af.IsPp && af.PpVar.Length >= 4))
            {
                var ppPet = new Pet(af.Id, af.Index);
                if (!Known(ppPet.Uin) || Find(ppPet) is not { } source) continue;
                int slot = Array.FindIndex(source.SkillIds, id => id == a.SkillId);
                if (ppPet == pet && a.SkillType == 1 && slot >= 0 && pps.TryGetValue(pet, out var old)
                    && slot < old.Length && af.PpVar[slot] < old[slot])
                    spentHeads[head] = spentHeads.GetValueOrDefault(head) + 1;
                pps[ppPet] = (byte[])af.PpVar.Clone();
            }
        }
        void Ensure(Pet pet)
        {
            if (!states.ContainsKey(pet)) states[pet] = empty.Contains(pet) ? Zero() : Unknown();
        }
        Input For(Pet pet)
        {
            if (!inputs.TryGetValue(pet, out var input)) inputs[pet] = input = new();
            return input;
        }
        void Switch(uint uid, byte next, bool explicitSwitch)
        {
            var incoming = new Pet(uid, next);
            if (!Known(uid) || next is < 1 or > 6 || Find(incoming) is not { Id: > 0 }) return;
            byte old = fields.GetValueOrDefault(uid);
            if (old == next || !explicitSwitch && retired.Contains(incoming)) return;
            if (old != 0)
            {
                var leaving = new Pet(uid, old);
                if (states.ContainsKey(leaving)) states[leaving] = Zero();
                empty.Add(leaving); inputs.Remove(leaving); retired.Add(leaving);
            }
            fields[uid] = next;
            if (states.ContainsKey(incoming) || Find(incoming) is { } entered && Relevant(entered)) states[incoming] = Zero();
            empty.Add(incoming); inputs.Remove(incoming); retired.Remove(incoming);
        }
        void NoteChoice(uint uid, Choice choice)
        {
            if (!choices.TryGetValue(uid, out var old)) choices[uid] = choice;
            else if (old.Conflict || choice.Unknown) return;
            else if (old.Unknown) choices[uid] = choice;
            else if (old != choice) choices[uid] = new(0, 0, true, true);
        }
        foreach (var (uid, team) in new[] { (_model.MyUin, _model.MySpirits), (_model.RivalUin, _model.RivalSpirits) })
            foreach (var sp in team.Where(sp => Relevant(sp) && sp.Id > 0 && sp.Index is >= 1 and <= 6))
                Ensure(new(uid, (byte)sp.Index));
        foreach (var entry in _entries)
        {
            if (entry.Replace is { } replacement)
            { Switch(replacement.Id, replacement.NewIndex, true); continue; }
            if (entry.Attack is not { } a) continue;
            var pet = new Pet(a.OffenseId, a.OffenseIndex);
            if (Find(pet) is not { Id: > 0 }) continue;
            if (states.ContainsKey(pet) || Relevant(Find(pet)!) || a.SkillId is Brew or Gift) Ensure(pet);
            var head = new Head(pet, a.SkillType, a.SkillId);
            bool real = Effects(a), spent = spentHeads.ContainsKey(head);
            if (a.SkillType == 2 && a.SkillId is >= 1 and <= 6)
                Switch(a.OffenseId, (byte)a.SkillId, true);
            else if (a.SkillType is >= 1 and <= 4 && real && !retired.Contains(pet))
            {
                // 纯PP/续段头不能把已确认离场的旧宠叫回；真实头才可补隐式换入。
                Switch(a.OffenseId, a.OffenseIndex, false);
                if (Known(a.DefenseId)) Switch(a.DefenseId, a.DefenseIndex, false);
            }
            bool onField = fields.GetValueOrDefault(pet.Uin) == pet.Index && !retired.Contains(pet);
            if (!onField && a.SkillType != 2) continue;
            if (a.SkillType is >= 1 and <= 4 && (a.SkillType != 1 || real) && seenHeads.Add(head))
                NoteChoice(a.OffenseId, a.SkillType == 1 && MayContinue(a, states) && !spent
                    ? new(0, 0, true) : new(a.SkillType, a.SkillId));
            if (a.SkillType == 1 && a.SkillId == Brew) For(pet).PossibleBrew = true;
            if (a.SkillType is 1 or 5 && a.SkillId == Gift)
            {
                // 即使只有头部，也保留“并未赠予”的原状态，不能用缺效果排除可能消费。
                For(pet).GiftSeen = true;
                uint recipientUid = Enemy(pet.Uin);
                var recipient = new Pet(recipientUid, fields.GetValueOrDefault(recipientUid));
                if (Find(recipient) is { Id: > 0 } recipientSpirit)
                {
                    // 普通受赠者只撤销“已知空库存”，不为其建立数百资源候选。
                    if (states.ContainsKey(recipient) || Relevant(recipientSpirit))
                    { Ensure(recipient); For(recipient).GiftReceived = true; }
                    empty.Remove(recipient);
                }
            }
            if (a.SkillType is not (1 or 5) || !real || a.IsMiss) continue;
            if (a.SkillId != Brew) continue;
            var brewInput = For(pet);
            brewInput.BrewOne |= a.SkillType == 1; brewInput.BrewFive |= a.SkillType == 5;
            brewInput.BrewSpends = Math.Max(brewInput.BrewSpends, spentHeads.GetValueOrDefault(head));
        }
        foreach (var pet in states.Keys.ToArray())
        {
            if (fields.GetValueOrDefault(pet.Uin) != pet.Index) continue;
            inputs.TryGetValue(pet, out var input);
            if (input?.BrewSpends > 1) { states[pet] = Unknown(); continue; }
            var seed = states[pet];
            bool continuationOnly = input is { BrewOne: true, BrewSpends: 0 }
                && choices.TryGetValue(pet.Uin, out var own) && !own.Unknown && own.Skill != Brew;
            if (input is { BrewOne: true } && !continuationOnly)
            {
                seed = seed.SelectMany(p => p.Started && input.BrewSpends == 0
                    ? new[] { p, p with { Left = 7, Terminated = false, Started = true } }
                    : new[] { p with { Left = 7, Terminated = false, Started = true } }).ToHashSet();
            }
            else if (input is { PossibleBrew: true, BrewOne: false })
            {
                // 单独PP头不证明成功施放，但也不能让旧周期的终止标志误清可能的新周期。
                seed = seed.Concat(seed.Select(p => p with { Left = 7, Terminated = false, Started = true })).ToHashSet();
            }
            else if (input is { BrewFive: true } && seed.All(p => p.Left == 0))
                seed = Unknown(); // 无开局施放史的孤立续段，不凭它补造零资源。
            bool tickSeen = input is { BrewOne: true } or { BrewFive: true };
            int[] gains = Gains(pet.Uin, choices);
            var next = Tick(seed, gains, tickSeen);
            if (input is { GiftSeen: true, GiftReceived: true })
            {
                // 两只蜜瓜互赠时，受赠标记是否计入自身库存也未写明；保留独立标记/库存+1。
                // 补帧未证明相对时序时，枚举赠出、受赠、酿造的全部六种顺序。
                next = Give(Receive(next)); next.UnionWith(Receive(Give(Tick(seed, gains, tickSeen))));
                next.UnionWith(Tick(Give(Receive(seed)), gains, tickSeen));
                next.UnionWith(Tick(Receive(Give(seed)), gains, tickSeen));
                next.UnionWith(Give(Tick(Receive(seed), gains, tickSeen)));
                next.UnionWith(Receive(Tick(Give(seed), gains, tickSeen)));
            }
            else if (input?.GiftSeen == true)
            {
                // 原文未说明赠予是否/如何消费库存。保留0到全部持有数的消费及两种相对时序。
                next = Give(next);
                next.UnionWith(Tick(Give(seed), gains, tickSeen));
            }
            else if (input?.GiftReceived == true)
            {
                next = Receive(next);
                next.UnionWith(Tick(Receive(seed), gains, tickSeen));
            }
            states[pet] = next;
        }
        _states.Clear(); foreach (var pair in states) _states[pair.Key] = pair.Value;
        _field.Clear(); foreach (var pair in fields) _field[pair.Key] = pair.Value;
        _serverPps.Clear(); foreach (var pair in pps) _serverPps[pair.Key] = pair.Value;
        _knownEmpty.Clear(); _knownEmpty.UnionWith(empty);
    }
    private int[] Gains(uint uid, Dictionary<uint, Choice> choices)
    {
        if (!choices.TryGetValue(uid, out var own) || !choices.TryGetValue(Enemy(uid), out var foe)
            || own.Unknown || foe.Unknown) return new[] { 2, 3, 4 };
        if (own.Type != 1 || foe.Type != 1) return new[] { 2 };
        var a = _catalog?.Skill(own.Skill); var b = _catalog?.Skill(foe.Skill);
        int[] types = a is { DamageType: >= 1 and <= 3 } && b is { DamageType: >= 1 and <= 3 }
            ? new[] { a.DamageType == b.DamageType ? 1 : 0 } : new[] { 0, 1 };
        int[] speeds = a is not null && b is not null ? new[] { a.Speed == b.Speed ? 1 : 0 } : new[] { 0, 1 };
        return types.SelectMany(type => speeds.Select(speed => 2 + type + speed)).Distinct().ToArray();
    }
    private static HashSet<Plan> Tick(HashSet<Plan> source, int[] gains, bool observed)
    {
        var result = new HashSet<Plan>();
        foreach (var plan in source)
        {
            if (!observed || plan.Left == 0 || plan.Desserts >= 2) result.Add(plan);
            if (plan.Left == 0 || plan.Desserts >= 2) continue;
            foreach (int gain in gains)
            {
                int sweet = plan.Sweet + gain;
                result.Add(sweet >= 20 ? new(0, (byte)(plan.Desserts + 1), 0, true, true)
                    : plan with { Sweet = (byte)sweet, Terminated = false });
            }
        }
        return result;
    }
    private static HashSet<Plan> Give(HashSet<Plan> source)
    {
        var result = source.ToHashSet();
        foreach (var plan in source)
            for (byte remaining = 0; remaining < plan.Desserts; remaining++) result.Add(plan with { Desserts = remaining });
        return result;
    }
    private static HashSet<Plan> Receive(HashSet<Plan> source)
    {
        var result = source.ToHashSet();
        foreach (var plan in source) result.Add(plan with { Desserts = (byte)Math.Min(2, plan.Desserts + 1) });
        return result;
    }
    /// <summary>仅当前已观察周期所有候选都确认因20甜度终止；由统一Guard更新处清同来源，不能清其他Guard。</summary>
    public bool WasTerminated(uint uid, int index, uint skill = Brew) => skill == Brew && index is >= 1 and <= 6
        && _round >= _model.Round && _states.TryGetValue(new(uid, (byte)index), out var states)
        && states.Count > 0 && states.All(p => p.Terminated);
    internal int[] SweetCandidates(uint uid, byte index) => _states.TryGetValue(new(uid, index), out var states)
        ? states.Select(p => (int)p.Sweet).Distinct().Order().ToArray() : Array.Empty<int>();
    internal int[] DessertCandidates(uint uid, byte index) => _states.TryGetValue(new(uid, index), out var states)
        ? states.Select(p => (int)p.Desserts).Distinct().Order().ToArray() : Array.Empty<int>();
    internal int TrackedPets => _states.Count;
}
