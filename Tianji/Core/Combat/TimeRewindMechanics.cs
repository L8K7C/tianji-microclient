using System.Text;
using System.Text.Json;

namespace Tianji.Core.Combat;

/// <summary>艾莉丝贝斯的时光回溯和协律展示；只记录，不改真实天气、精力、强化、PP或技能。</summary>
public sealed class TimeRewindMechanics
{
    public const uint Species = 3308;
    public const ushort Talent = 107, PassiveSkill = 3673;
    private const uint Dew = 3674, Sun = 3675, Shift = 3676, Entropy = 3677;
    private const string SelfKey = "time_rewind/self", PendingKey = "time_rewind/pending";
    private static readonly string[] PublishedKeys = { SelfKey, PendingKey, "time_rewind/rewound", "time_rewind/weather", "time_rewind/departure" };
    private readonly CombatModel _model;
    private readonly record struct Pet(uint Uin, byte Index);
    private readonly record struct Plan(bool Enabled, byte Left, byte Harmony, bool Used, bool PowerReady, bool DamageReady);
    private enum Direction { Self, Enemy, Unknown }
    private sealed class State
    {
        public uint Species, EntryRound;
        public bool InEntry, Missing, FourthObserved, FourthCertain;
        public byte Target;
        public int? Hp;
        public int Weather, WeatherLeft;
        public HashSet<Plan> Plans = new();
    }
    private sealed class Shadow
    {
        public int Hp;
        public bool HpKnown;
        public int[] Stages = new int[8];
        public HashSet<byte> Statuses = new();
    }
    private sealed class TargetState
    {
        public int Confirmed, Possible;
        public readonly HashSet<Pet> RewindSources = new(), DepartureSources = new();
        public readonly Dictionary<Pet, HashSet<int>> WeatherSources = new();
    }
    private readonly Dictionary<Pet, State> _states = new();
    private readonly Dictionary<Pet, TargetState> _targets = new();
    private readonly Dictionary<Pet, Shadow> _shadow = new();
    private readonly Dictionary<uint, byte> _active = new();
    private readonly Dictionary<uint, AttackResInfo> _choices = new();
    private readonly HashSet<Pet> _seenPassive = new();
    private readonly HashSet<uint> _actors = new();
    private readonly HashSet<string> _blocks = new(StringComparer.Ordinal), _deltas = new(StringComparer.Ordinal);
    private readonly Dictionary<uint, (byte Old, byte Next, uint Round)> _replacements = new();
    private readonly HashSet<(uint Uid, byte Index, uint Foe, byte FoeIndex, byte Type, uint Skill)> _placementHeads = new();
    private readonly Dictionary<Pet, uint> _leftAtRound = new();
    private readonly Dictionary<Pet, (uint Skill, uint Round, int Phase, int Minimum, int Maximum)> _chains = new();
    private uint _round, _decisionRound;
    private int _weather, _weatherLeft;
    private bool _begun;
    private CombatCatalog? _catalog;

    public TimeRewindMechanics(CombatModel model) => _model = model;
    public void Reset()
    {
        foreach (var sp in _model.MySpirits.Concat(_model.RivalSpirits))
            foreach (var key in sp.TalentDisplayMarks.Keys.Where(k => k.StartsWith("time_rewind/", StringComparison.Ordinal)).ToArray()) sp.TalentDisplayMarks.Remove(key);
        _states.Clear(); _targets.Clear(); _shadow.Clear(); _active.Clear(); _choices.Clear(); _seenPassive.Clear();
        _actors.Clear(); _blocks.Clear(); _deltas.Clear(); _replacements.Clear(); _chains.Clear(); _placementHeads.Clear(); _leftAtRound.Clear();
        _round = _decisionRound = 0; _weather = _weatherLeft = 0; _begun = false; _catalog = null;
    }
    public void Begin()
    {
        _begun = true; _active[_model.MyUin] = (byte)_model.MyActiveIndex; _active[_model.RivalUin] = (byte)_model.RivalActiveIndex;
        _weather = _model.State.WeatherId; _weatherLeft = _model.State.WeatherLeft;
        PublishAll(); // 首发没有非首发入场计划。
    }
    private bool Known(uint uid) => uid != 0 && (uid == _model.MyUin || uid == _model.RivalUin);
    private SpiritState? Find(Pet pet) => pet.Uin == _model.MyUin ? BattleState.Find(_model.MySpirits, pet.Index)
        : pet.Uin == _model.RivalUin ? BattleState.Find(_model.RivalSpirits, pet.Index) : null;
    private static bool Relevant(SpiritState sp) => sp.Id == Species || sp.TalentId == Talent;
    private bool? Enabled(Pet pet, SpiritState sp)
    {
        bool? blood = sp.TalentId != 0 ? sp.TalentId == Talent && sp.TalentLevel > 0 : pet.Uin == _model.MyUin ? false : null;
        bool? carries = _seenPassive.Contains(pet) || sp.SkillIds.Contains(PassiveSkill) ? true : sp.SkillIds.Any(id => id == 0) ? null : false;
        return blood == false || carries == false ? false : blood == true && carries == true ? true : null;
    }
    private State Ensure(Pet pet, SpiritState sp)
    {
        if (!_states.TryGetValue(pet, out var state) || state.Species != sp.Id)
        {
            state = new State { Species = sp.Id, Missing = !_begun };
            foreach (bool enabled in Enabled(pet, sp) is { } certain ? new[] { certain } : new[] { false, true })
                foreach (byte left in _begun ? new byte[] { 3 } : new byte[] { 0, 1, 2, 3 })
                    state.Plans.Add(new(enabled, left, 0, false, false, false));
            _states[pet] = state;
        }
        else if (Enabled(pet, sp) is { } enabled)
        {
            var narrowed = state.Plans.Where(p => p.Enabled == enabled).ToHashSet();
            if (narrowed.Count > 0) state.Plans = narrowed;
        }
        return state;
    }
    private TargetState Target(Pet pet)
    { if (!_targets.TryGetValue(pet, out var target)) _targets[pet] = target = new(); return target; }
    private void Sync(uint uid, byte next, uint round, bool replacement, bool inFrame)
    {
        if (!Known(uid) || next is < 1 or > 6 || Find(new(uid, next)) is not { Id: > 0 } incoming) return;
        byte previous = _active.GetValueOrDefault(uid);
        if (previous == next) return;
        if (previous > 0) _leftAtRound[new(uid, previous)] = round;
        _leftAtRound.Remove(new(uid, next));
        if (previous > 0)
        {
            if (_states.TryGetValue(new(uid, previous), out var leaving)) leaving.InEntry = false;
            _chains.Remove(new(uid, previous));
            if (Relevant(incoming))
            {
                var pet = new Pet(uid, next); var state = Ensure(pet, incoming);
                state.InEntry = true;
                state.EntryRound = replacement ? round : round + 1;
                state.Target = 0; state.Hp = null;
                state.FourthObserved = state.FourthCertain = false;
                state.Plans = state.Plans.Select(p => p with { Used = false }).ToHashSet();
                if (replacement) Bind(pet, state, round, inFrame);
            }
        }
        _active[uid] = next;
    }
    private void Bind(Pet source, State state, uint round, bool inFrame)
    {
        uint enemy = source.Uin == _model.MyUin ? _model.RivalUin : _model.MyUin;
        var target = new Pet(enemy, _active.GetValueOrDefault(enemy));
        if (Find(target) is not { Id: > 0 } foe) return;
        state.Target = target.Index;
        state.Hp = inFrame && _shadow.TryGetValue(target, out var snapshot) && snapshot.HpKnown ? snapshot.Hp
            : foe.MaxHp > 0 ? foe.Hp : null;
        state.Weather = inFrame ? _weather : _model.State.WeatherEndRound > round ? _model.State.WeatherId : 0;
        state.WeatherLeft = state.Weather == 0 ? 0 : inFrame ? _weatherLeft : (int)(_model.State.WeatherEndRound - round);
    }

    private void BindPending(uint round, bool inFrame)
    {
        foreach (var (source, state) in _states)
            if (state.InEntry && state.Target == 0 && state.EntryRound == round
                && _active.GetValueOrDefault(source.Uin) == source.Index)
                Bind(source, state, round, inFrame);
    }

    public void OnReplace(ReplaceSpirit change)
    {
        if (!Known(change.Id) || change.OldIndex == change.NewIndex) return;
        if (!_active.ContainsKey(change.Id)) _active[change.Id] = change.OldIndex;
        uint round = _model.Round + 1;
        bool replacement = Find(new(change.Id, change.OldIndex)) is { Died: true };
        Sync(change.Id, change.NewIndex, round, replacement, inFrame: false);
        _replacements[change.Id] = (change.OldIndex, change.NewIndex, round); PublishAll();
    }
    private void ObserveIndex(uint uid, byte index, uint round)
    {
        if (_replacements.TryGetValue(uid, out var notice) && notice.Round >= round
            && _active.GetValueOrDefault(uid) == notice.Next && index == notice.Old) return;
        if (_active.GetValueOrDefault(uid) != index && _leftAtRound.GetValueOrDefault(new(uid, index)) >= round) return;
        var previous = new Pet(uid, _active.GetValueOrDefault(uid));
        bool replacement = _shadow.TryGetValue(previous, out var prior) && prior.HpKnown ? prior.Hp == 0
            : Find(previous) is { Died: true };
        Sync(uid, index, round, replacement, inFrame: true);
    }
    public bool BeginDecision(uint round)
    {
        if (round < _round) return false;
        _decisionRound = Math.Max(_decisionRound, round);
        BindPending(round, inFrame: false);
        return PublishAll();
    }

    public void ObserveRound(FightResult result, CombatCatalog? cat, Action<string>? trace = null)
    {
        if (_states.Count == 0 && _targets.Count == 0 && !_model.MySpirits.Any(Relevant) && !_model.RivalSpirits.Any(Relevant)) return;
        if (result.Round < _model.Round || result.Round < _round) return;
        _catalog = cat ?? _catalog;
        if (result.Round != _round || _shadow.Count == 0)
        {
            if (_round != 0 && result.Round > _round + 1)
                foreach (var state in _states.Values)
                {
                    state.Missing = true;
                    state.Plans = state.Plans.SelectMany(p => Enumerable.Range(0, p.Enabled ? p.Left + 1 : 1)
                        .SelectMany(n => Enumerable.Range(0, 4).Select(h => p with { Left = p.Enabled ? (byte)n : p.Left, Harmony = (byte)h }))).ToHashSet();
                }
            _round = result.Round; _choices.Clear(); _actors.Clear(); _blocks.Clear(); _deltas.Clear(); _shadow.Clear(); _placementHeads.Clear();
            foreach (var pet in _leftAtRound.Where(p => p.Value < result.Round).Select(p => p.Key).ToArray()) _leftAtRound.Remove(pet);
            _weather = _model.State.WeatherEndRound > result.Round ? _model.State.WeatherId : 0;
            _weatherLeft = _weather == 0 ? 0 : (int)(_model.State.WeatherEndRound - result.Round);
            foreach (var (uid, team) in new[] { (_model.MyUin, _model.MySpirits), (_model.RivalUin, _model.RivalSpirits) })
                foreach (var sp in team) _shadow[new(uid, (byte)sp.Index)] = new()
                    { Hp = sp.Hp, HpKnown = sp.MaxHp > 0, Stages = (int[])sp.Stages.Clone(), Statuses = sp.Buffs.Select(b => b.Id).ToHashSet() };
            BindPending(result.Round, inFrame: true);
        }
        foreach (var a in result.Blocks.Select(b => b.Value).OfType<AttackResInfo>())
            if (Known(a.OffenseId) && a.SkillType is >= 1 and <= 4)
            {
                if (_choices.TryAdd(a.OffenseId, a)) continue;
                var first = _choices[a.OffenseId];
                if (Same(first, a) && !Executed(first) && Executed(a)) _choices[a.OffenseId] = a;
            }
        foreach (var block in result.Blocks)
        {
            if (block.Value is BuffAffect buff) { ObserveBuff(buff); if (buff.Other is { } other) ObserveBuff(other); continue; }
            if (block.Value is not AttackResInfo a || !Known(a.OffenseId) || !_blocks.Add(JsonSerializer.Serialize(a))) continue;
            // 同头PP补帧仍处理效果，但不反复校正槽位；离场后的type5不能重新建立入场计划。
            if (a.SkillType is >= 1 and <= 4 && _placementHeads.Add((a.OffenseId, a.OffenseIndex,
                a.DefenseId, a.DefenseIndex, a.SkillType, a.SkillId)))
            {
                if (a.SkillType == CombatSession.SkillTypeChangeSpirit)
                {
                    if (a.SkillId is >= 1 and <= 6)
                    {
                        // 主动换宠占用了本轮动作；入场后的第1轮从下一轮开始。
                        Sync(a.OffenseId, (byte)a.SkillId, result.Round, replacement: false, inFrame: true);
                        // 0B0007（或对手动作头）可能先把新宠置为在场，Sync因此不会再进分支。
                        // 随后的正式换宠动作才确定本轮被换宠占用；只校正同轮新建计划，不重置旧入场。
                        if (_states.TryGetValue(new(a.OffenseId, (byte)a.SkillId), out var entered)
                            && entered.InEntry && entered.EntryRound == result.Round)
                        {
                            entered.EntryRound = result.Round + 1;
                            entered.Target = 0;
                            entered.Hp = null;
                        }
                        _replacements.Remove(a.OffenseId);
                    }
                }
                else ObserveIndex(a.OffenseId, a.OffenseIndex, result.Round);
                if (Known(a.DefenseId) && (a.SkillType == CombatSession.SkillTypeChangeSpirit
                    || _active.GetValueOrDefault(a.OffenseId) == a.OffenseIndex))
                    ObserveIndex(a.DefenseId, a.DefenseIndex, result.Round);
            }
            var pet = new Pet(a.OffenseId, a.OffenseIndex); var sp = Find(pet);
            if (sp is not null && Relevant(sp) && a.SkillId == PassiveSkill && a.SkillType is 1 or 5 && Executed(a)) _seenPassive.Add(pet);
            bool primary = a.SkillType == 1 && Executed(a) && _choices.TryGetValue(a.OffenseId, out var chosen)
                && Same(chosen, a) && _actors.Add(a.OffenseId);
            bool? fresh = sp is not null && Relevant(sp) && primary ? Fresh(pet, a, result.Round) : false;
            if (sp is not null && Relevant(sp) && primary && fresh is not false)
            {
                var state = Ensure(pet, sp);
                var unchanged = fresh is null ? state.Plans.ToHashSet() : null;
                uint enemy = pet.Uin == _model.MyUin ? _model.RivalUin : _model.MyUin;
                var target = new Pet(enemy, _active.GetValueOrDefault(enemy));
                uint age = state.InEntry && result.Round >= state.EntryRound ? result.Round - state.EntryRound + 1 : 0;
                var prior = _targets.GetValueOrDefault(target);
                // 对方血脉字段隐藏时，第四轮振晷后的自降闪避可确认觉醒。
                if (age == 4 && a.SkillId == PassiveSkill && _shadow.TryGetValue(pet, out var beforeDodge)
                    && state.Plans.Any(p => p.Enabled)
                    && a.AttackAffects.Any(af => af.Id == pet.Uin && af.Index == pet.Index && af.ProVars.Dp < 0
                        && Math.Clamp(beforeDodge.Stages[6] + af.ProVars.Dp, -6, 6) == -3))
                    state.Plans.RemoveWhere(p => !p.Enabled);
                if (age == 4 && state.Target == target.Index && (prior?.Confirmed ?? 0) == 0)
                { state.FourthObserved = state.Plans.Any(p => p.Enabled); state.FourthCertain = fresh == true && state.Plans.All(p => p.Enabled) && (prior?.Possible ?? 0) == 0; }
                // 第5回合开始可触发，自用防控不消费也不作废本次入场的回溯。
                // 190125诊断：R1换入、R5自降闪避、R6防控，R7羲轮才实际回溯。
                if (age >= 5 && state.Target != 0 && state.Target == target.Index)
                    Rewind(pet, state, target, fresh is null ? Direction.Unknown : TargetDirection(a.SkillId));
                ApplyOwnSkill(pet, state, a, target);
                if (unchanged is not null) { state.Plans.UnionWith(unchanged); state.Missing = true; }
                if (a.SkillId == Shift && !a.IsMiss && !_chains.ContainsKey(pet))
                {
                    int[] possible = state.Plans.Select(p => (int)p.Left).Distinct().ToArray();
                    if (possible.Max() > 0) _chains[pet] = (a.SkillId, result.Round, 1, 1 + possible.Min(), 1 + possible.Max());
                }
                trace?.Invoke($"time-rewind round={result.Round} side={(pet.Uin == _model.MyUin ? "my" : "rival")} index={pet.Index} skill={a.SkillId} candidates={state.Plans.Count}");
            }
            ObserveAttack(a);
            if (a.Weather != 0) { _weather = a.Weather; _weatherLeft = a.SkillBgFlag; }
        }
        PublishAll();
    }
    private void Rewind(Pet source, State state, Pet target, Direction direction)
    {
        if (direction == Direction.Self || Find(target) is not { Id: > 0 }) return;
        var before = state.Plans; var next = new HashSet<Plan>();
        int eligible = 0;
        foreach (var p in before)
        {
            bool take = p.Enabled && !p.Used && p.Left > 0;
            if (take) { eligible++; next.Add(p with { Left = (byte)(p.Left - 1), Harmony = 3, Used = true }); }
            if (!take || direction == Direction.Unknown) next.Add(p);
        }
        state.Plans = next;
        if (eligible == 0) return;
        var mark = Target(target); mark.RewindSources.Add(source);
        mark.Possible = Math.Min(3 * mark.RewindSources.Count, mark.Possible + 1);
        if (direction == Direction.Enemy && eligible == before.Count) mark.Confirmed++;
        // 先有天气压缩再被回溯时，其旧额度是否自动变5没有直接证据，保留3/5。
        foreach (var amounts in mark.WeatherSources.Values) if (amounts.Contains(3)) amounts.Add(5);
    }
    private static Direction TargetDirection(uint skill) => skill switch
    {
        PassiveSkill or Dew => Direction.Self,
        Sun or Shift or Entropy => Direction.Enemy,
        _ => Direction.Unknown, // 不把DamageType或头DefenseId猜成作用对象。
    };
    private void ApplyOwnSkill(Pet source, State state, AttackResInfo a, Pet target)
    {
        bool power = _catalog?.Skill(a.SkillId) is { } skill ? skill.PowerValue > 0 : a.SkillId is Sun or Shift or Entropy;
        if (power) state.Plans = state.Plans.Select(p => p with { PowerReady = false, DamageReady = false }).ToHashSet();
        if (a.IsMiss) return;
        if (a.SkillId == Dew)
            state.Plans = state.Plans.Select(p => p with { PowerReady = p.PowerReady || p.Harmony >= 1,
                DamageReady = p.DamageReady || p.Harmony == 3, Harmony = (byte)(p.Harmony == 3 ? 1 : p.Harmony) }).ToHashSet();
        else if (a.SkillId == Entropy)
        {
            bool? cleanse = Cleansed(source, a);
            state.Plans = state.Plans.SelectMany(p => cleanse == true ? new[] { p with { Harmony = (byte)Math.Min(3, p.Harmony + 1) } }
                : cleanse == false ? new[] { p } : new[] { p, p with { Harmony = (byte)Math.Min(3, p.Harmony + 1) } }).ToHashSet();
        }
        else if (a.SkillId == Sun)
        {
            int observedWeather = a.Weather != 0 ? a.SkillBgFlag : _weatherLeft;
            if (observedWeather >= 6)
            {
                state.Plans = state.Plans.Select(p => p with { Harmony = (byte)Math.Min(3, p.Harmony + 1) }).ToHashSet();
                var opponent = Target(target); var amounts = new HashSet<int>();
                if (opponent.Confirmed > 0) amounts.Add(5);
                else { amounts.Add(3); if (opponent.Possible > 0) amounts.Add(5); }
                opponent.WeatherSources[source] = amounts;
            }
        }
    }
    private bool? Cleansed(Pet pet, AttackResInfo a)
    {
        if (!_shadow.TryGetValue(pet, out var before)) return null;
        var affects = a.AttackAffects.Where(af => af.Id == pet.Uin && af.Index == pet.Index).ToArray();
        if (affects.SelectMany(af => af.BuffVars).Any(b => b.BuffType == 2 && b.Id is >= 1 and <= 13)) return true;
        foreach (var af in affects)
        {
            int[] d = { af.ProVars.Pa, af.ProVars.Pd, af.ProVars.Ma, af.ProVars.Md, af.ProVars.Ve, af.ProVars.Sp, af.ProVars.Dp, af.ProVars.Crit };
            if (d.Where((n, i) => n > 0 && before.Stages[i] < 0).Any()) return true;
        }
        return before.Stages.Any(n => n < 0) || before.Statuses.Any(id => id is >= 1 and <= 13) ? null : false;
    }
    private bool? Fresh(Pet pet, AttackResInfo a, uint round)
    {
        if (_chains.TryGetValue(pet, out var chain) && chain.Skill == a.SkillId && chain.Round + 1 == round && chain.Phase < chain.Maximum)
        {
            _chains[pet] = (chain.Skill, round, chain.Phase + 1, chain.Minimum, chain.Maximum);
            // 物换是额外发动，缺少主动请求证据时type1可能是续段，也可能主动重开。
            return null;
        }
        _chains.Remove(pet);
        return true;
    }
    private static bool Executed(AttackResInfo a) => a.IsMiss || a.AttackAffects.Count > 0;
    private static bool Same(AttackResInfo a, AttackResInfo b) => a.OffenseId == b.OffenseId && a.OffenseIndex == b.OffenseIndex
        && a.SkillType == b.SkillType && a.SkillId == b.SkillId;
    // 用户2026-11-22口径：振晷亡语易伤只认“对方主动技能的直接伤害块”把光狐打到0血。
    // 排除状态/BuffAffect每回合掉血、全队HP快照、type5带出段，以及螣岚暗殒灭3599的任何段。
    private bool IsDirectKillBlock(AttackResInfo a, AttackAffect af)
    {
        if (a.SkillType != 1 || a.IsMiss || a.SkillId == SpiritLureMechanics.Ruin) return false;
        if (a.DefenseId != af.Id || a.DefenseIndex != af.Index) return false;
        uint enemy = af.Id == _model.MyUin ? _model.RivalUin : af.Id == _model.RivalUin ? _model.MyUin : 0;
        return enemy != 0 && a.OffenseId == enemy
            && af.HpVar.HitTimes > 0 && af.HpVar.HpV < 0 && af.HpVar.HpLeft == 0;
    }
    private void ObserveAttack(AttackResInfo a)
    {
        foreach (var af in a.AttackAffects)
        {
            if (!_deltas.Add(JsonSerializer.Serialize(new { a.OffenseId, a.OffenseIndex, a.SkillType, a.SkillId,
                af.Id, af.Index, af.IsPp, af.HpVar, af.ProVars, af.HasAllHp, af.AllSpiritsHp, af.BuffVars }))) continue;
            Update(new(af.Id, af.Index), af.HpVar, af.ProVars, af.BuffVars, af.IsPp, IsDirectKillBlock(a, af));
            if (af.HasAllHp)
                for (int i = 0; i < af.AllSpiritsHp.Count && i < 6; i++) UpdateHp(new(af.Id, (byte)(i + 1)), af.AllSpiritsHp[i], directKill: false);
        }
    }
    private void ObserveBuff(BuffAffect b)
    {
        if (_deltas.Add(JsonSerializer.Serialize(new { Kind = "buff", b.Id, b.Index, b.BuffId, b.IsRemove, b.HpVar, b.ProVars })))
            Update(new(b.Id, b.Index), b.HpVar, b.ProVars, new[] { new BuffInfo(b.BuffId, b.IsRemove != 0 ? (byte)2 : (byte)1, 0) }, directKill: false);
    }
    private void Update(Pet pet, HpVar hp, SpiritProps props, IEnumerable<BuffInfo> buffs, bool isPp = false, bool directKill = false)
    {
        if (!_shadow.TryGetValue(pet, out var shadow)) return;
        // PP专用记录的负变化/零HP占位不是阵亡；复合记录有真实HitTimes时仍接纳HP。
        if (hp.HitTimes > 0 || !isPp && (hp.HpV != 0 || hp.HpLeft > 0)) UpdateHp(pet, hp.HpLeft, directKill && hp.HpV < 0);
        int[] delta = { props.Pa, props.Pd, props.Ma, props.Md, props.Ve, props.Sp, props.Dp, props.Crit };
        for (int i = 0; i < 8; i++) shadow.Stages[i] = Math.Clamp(shadow.Stages[i] + delta[i], i == 5 ? -12 : -6, 6);
        foreach (var b in buffs) { if (b.BuffType == 2) shadow.Statuses.Remove(b.Id); else if (b.BuffType == 1) shadow.Statuses.Add(b.Id); }
    }
    private void UpdateHp(Pet pet, int hp, bool directKill)
    {
        if (!_shadow.TryGetValue(pet, out var shadow)) return;
        bool died = shadow.HpKnown && shadow.Hp > 0 && hp == 0;
        shadow.Hp = hp; shadow.HpKnown = true;
        var sp = Find(pet);
        // 非直接击杀（状态掉血块、全队HP快照、带出/固伤结算等）只清待触发，不挂亡语易伤。
        if (!died || !directKill || sp is null || !Relevant(sp) || !(_seenPassive.Contains(pet) || sp.SkillIds.Contains(PassiveSkill))) return;
        uint enemy = pet.Uin == _model.MyUin ? _model.RivalUin : _model.MyUin;
        var target = new Pet(enemy, _active.GetValueOrDefault(enemy));
        if (Find(target) is { Id: > 0 }) Target(target).DepartureSources.Add(pet);
    }
    internal (int? Left, int? Harmony) ExactCounters(uint uid, byte index)
    {
        if (!_states.TryGetValue(new(uid, index), out var state) || state.Plans.Count == 0) return default;
        var first = state.Plans.First();
        return (state.Plans.All(p => p.Left == first.Left) ? first.Left : null,
            state.Plans.All(p => p.Harmony == first.Harmony) ? first.Harmony : null);
    }

    private bool PublishAll()
    {
        // 只保留本模块五个键的不可变记录引用；重复Ready用record相等判断，不序列化长提示。
        var before = _model.MySpirits.Concat(_model.RivalSpirits)
            .SelectMany(sp => PublishedKeys.Select(key => (Spirit: sp, Key: key, Mark: sp.TalentDisplayMarks.GetValueOrDefault(key)))).ToArray();
        foreach (var (uid, team) in new[] { (_model.MyUin, _model.MySpirits), (_model.RivalUin, _model.RivalSpirits) })
            foreach (var sp in team)
            {
                sp.TalentDisplayMarks.Remove(PendingKey);
                var pet = new Pet(uid, (byte)sp.Index);
                if (Relevant(sp))
                {
                    var state = Ensure(pet, sp);
                    var counters = ExactCounters(uid, (byte)sp.Index);
                    sp.TalentDisplayMarks[SelfKey] = new("time_rewind", SelfTip(state), HoverOnly: true,
                        Summary: "回溯" + CounterValueText.Fraction(state.Plans.Select(p => (int)p.Left), 3)
                            + "·协律" + CounterValueText.Fraction(state.Plans.Select(p => (int)p.Harmony), 3)
                            + (state.Plans.Any(p => !p.Enabled) ? "（启用候选）" : ""))
                        { ResourceLayers = counters.Left, SecondaryLayers = counters.Harmony };
                }
                else sp.TalentDisplayMarks.Remove(SelfKey);
                if (!_targets.TryGetValue(pet, out var t)) continue;
                bool hasRewind = t.Confirmed > 0;
                bool hasDeparture = t.DepartureSources.Count > 0;
                bool stacked = hasRewind && hasDeparture;
                string vulnerability = stacked ? "易伤56.25%" : "易伤25%";
                string stackTip = stacked ? "\n回溯与亡语易伤同时生效，承伤系数为1.25×1.25。" : "";
                if (t.Possible > 0)
                {
                    // 已确认回溯只保留图标；未回溯窗口的数字由PublishPending单独倒计时。
                    // 仅有候选时保留?，不能去掉角标后冒充已确认。
                    string? count = hasRewind ? null : "?";
                    string certainty = t.Confirmed == t.Possible ? $"已观察到{t.Confirmed}次回溯。" : $"可能已回溯：确认{t.Confirmed}次，至多{t.Possible}次；血脉或技能目标方向未完全公开。";
                    string title = hasRewind ? "时光回溯标记（本场永久）" : "时光回溯标记（待确认）";
                    string history = t.Confirmed == t.Possible ? $"被回溯{t.Confirmed}次" : "被回溯";
                    sp.TalentDisplayMarks["time_rewind/rewound"] = new("rewound", title + "\n" + certainty
                        + (hasRewind ? "\n回溯使" : "\n若回溯生效，")
                        + "目标受到的任意伤害增加25%，获得的正面强化减半并向下取整。对方艾莉丝贝斯在场时，自身主动用技后闪避置-1。"
                        + "\n首次回溯重置正面强化；再次回溯强化双攻后倒置正面强化。" + stackTip, count, HoverOnly: false,
                        Summary: hasRewind ? history + (hasDeparture ? "·亡语" : "") + "·" + vulnerability : "回溯印记 待确认");
                }
                if (t.WeatherSources.Count > 0)
                {
                    var values = t.WeatherSources.Values.SelectMany(x => x).Distinct().Order().ToArray();
                    string? amount = t.WeatherSources.Count == 1 ? CounterValueText.Set(values) : null;
                    string weatherSummary = t.WeatherSources.Count == 1 ? "天气压缩 " + amount + "回合"
                        : "天气压缩分来源 " + string.Join("、", t.WeatherSources.OrderBy(p => p.Key.Index).Select(p => (p.Key.Uin == _model.MyUin ? "我#" : "敌#") + p.Key.Index + ":" + CounterValueText.Set(p.Value) + "回合"));
                    sp.TalentDisplayMarks["time_rewind/weather"] = new("time_weather", "羲轮悬斡 · 天气压缩（本场持续）\n召唤天气环境时减少回合："
                        + string.Join('或', values) + "。不同来源是否相加不作推断；原先压缩后才被回溯时保留3/5候选。", amount, HoverOnly: false,
                        Summary: weatherSummary);
                }
                if (hasDeparture)
                    sp.TalentDisplayMarks["time_rewind/departure"] = new("time_departure", "振晷缓时 · 亡语易伤（本场持续）"
                        + "\n确认携带振晷缓时的艾莉丝贝斯阵亡时，对当前对手施加任意伤害+25%。" + stackTip,
                        // 回溯与亡语同时存在时，易伤读数只写在回溯那一条上，避免摘要里出现两遍。
                        HoverOnly: false, Summary: hasRewind ? "" : "亡语·" + vulnerability);
            }
        PublishPending();
        foreach (var pet in _targets.Keys)
        {
            if (Find(pet)?.TalentDisplayMarks is not { } marks
                || !marks.TryGetValue("time_rewind/rewound", out var permanent)
                || !marks.Remove(PendingKey, out var pending)) continue;
            string countdown = pending.Count is "?" or "0" ? "待回溯" : $"待回溯{pending.Count}回合";
            marks["time_rewind/rewound"] = permanent with { Count = pending.Count,
                Tip = permanent.Tip + "\n" + pending.Tip, Summary = permanent.Summary + "·" + countdown };
        }
        return before.Any(old => old.Mark != old.Spirit.TalentDisplayMarks.GetValueOrDefault(old.Key));
    }

    private void PublishPending()
    {
        foreach (var (source, state) in _states)
        {
            if (!state.InEntry || state.Target == 0 || _active.GetValueOrDefault(source.Uin) != source.Index
                || Find(source) is not { } caster) continue;
            bool dead = _shadow.TryGetValue(source, out var shadow) && shadow.HpKnown ? shadow.Hp == 0 : caster.Died;
            if (dead || !state.Plans.Any(p => p.Enabled && p.Left > 0 && !p.Used)) continue;
            uint enemy = source.Uin == _model.MyUin ? _model.RivalUin : _model.MyUin;
            var target = new Pet(enemy, state.Target);
            if (Find(target) is not { Id: > 0 } receiver
                || _targets.GetValueOrDefault(target) is { Confirmed: 0, Possible: > 0 }) continue;
            long now = Math.Max(Math.Max(_round, _decisionRound), state.EntryRound);
            long due = (long)state.EntryRound + 4; // 入场后的第5回合开始，等待实际对手目标技能。
            bool sameTarget = _active.GetValueOrDefault(enemy) == state.Target;
            bool targetDead = _shadow.TryGetValue(target, out var targetShadow) && targetShadow.HpKnown
                ? targetShadow.Hp == 0 : receiver.Died;
            // 计时完成后，场下的记录目标仍保留待回溯。换上的宠物不会接到这个标记。
            if (!sameTarget && targetDead) continue;
            bool certain = !state.Missing && state.Plans.All(p => p.Enabled && p.Left > 0 && !p.Used);
            // 0表示计时完成但尚未回溯；只有真实触发后才移除数字，避免连续两轮显示1。
            string count = certain ? Math.Max(0, due - now).ToString() : "?";
            string phase = now >= due ? "计时已完成，等待主动使用对手目标技能；自用技能不会取消本次回溯。"
                : $"距第5回合窗口还差{due - now}回合。";
            string tip = "回溯待触发\n来源：" + (source.Uin == _model.MyUin ? "我方" : "对方") + $"第{source.Index}位。\n" + phase
                + (sameTarget ? "" : "\n记录目标当前未在场，返场后才可触发。")
                + (certain ? "" : state.Missing ? "\n缺少回合记录，倒计时待确认。" : "\n血脉、被动或剩余次数待确认。");
            // 多来源只占一个图标；不同窗口或任一来源不确定时不能任挑一个精确数字。
            if (receiver.TalentDisplayMarks.TryGetValue(PendingKey, out var previous))
            {
                count = previous.Count == count ? count : "?";
                tip = previous.Tip + "\n\n" + tip;
            }
            receiver.TalentDisplayMarks[PendingKey] = new("rewound", tip, count, HoverOnly: false,
                Summary: count is "?" or "0" ? "待回溯" : $"待回溯{count}回合");
        }
    }
    private string SelfTip(State state)
    {
        var text = new StringBuilder("时光回溯（按已观察动作推断）\n回溯次数：").Append(Values(state.Plans.Select(p => (int)p.Left), 3))
            .Append("\n协律：").Append(Values(state.Plans.Select(p => (int)p.Harmony), 3)).Append("\n回溯次数与协律全局有效，换下保留；每次非首发入场至多回溯一次。");
        if (state.Plans.All(p => !p.Enabled)) text.Append("\n血脉未启用或未携带振晷缓时，不触发回溯。");
        else if (state.Plans.Any(p => !p.Enabled)) text.Append("\n血脉或振晷缓时未公开，保留未启用候选。");
        if (!state.InEntry) text.Append("\n本次未建立非首发入场计划（首发或已换下）。");
        else
        {
            uint age = _round >= state.EntryRound ? _round - state.EntryRound + 1 : 0;
            text.Append($"\n本次入场：第{state.EntryRound}自然回合；当前已观察{age}回合（入场回合作第1回合）。");
            if (state.Target == 0) text.Append("\n等待绑定回溯目标。");
            else
            {
                text.Append($"\n记录目标：对方第{state.Target}位；记录精力：{state.Hp?.ToString() ?? "未知"}。");
                text.Append($"\n记录天气：{state.Weather}，剩余{state.WeatherLeft}回合。对手中途换下不重置年龄。");
                text.Append("\n当前对手与记录：").Append(_active.GetValueOrDefault(_model.MyUin == OwnerOf(state) ? _model.RivalUin : _model.MyUin) == state.Target ? "一致" : "不一致");
            }
            if (state.FourthObserved) text.Append(state.FourthCertain ? "\n第4回合主动用技后闪避置负条件：已触发。" : "\n第4回合置负条件：是否触发待确认。");
            text.Append("\n本次回溯：").Append(state.Plans.All(p => p.Used) ? "已使用" : state.Plans.Any(p => p.Used) ? "是否触发待确认" : "尚未观察到触发");
        }
        AppendReady(text, "下次威力技能威力提升", state.Plans.Select(p => p.PowerReady));
        AppendReady(text, "下次主动威力技能追加固伤", state.Plans.Select(p => p.DamageReady));
        if (state.Missing) text.Append("\n缺少开局或中间回合，保留候选值。");
        text.Append("\n入场后第5回合开始可回溯；千露绘影等自身目标技能不触发、不取消等待。");
        return text.ToString();
    }
    private uint OwnerOf(State state) => _states.First(p => ReferenceEquals(p.Value, state)).Key.Uin;
    private static string Values(IEnumerable<int> numbers, int cap)
    { var a = numbers.Distinct().Order().ToArray(); return (a.Length == 1 ? a[0].ToString() : "可能为" + string.Join('、', a)) + "/" + cap; }
    private static void AppendReady(StringBuilder text, string label, IEnumerable<bool> values)
    { var a = values.Distinct().ToArray(); if (a.Contains(true)) text.Append('\n').Append(label).Append(a.Length == 1 ? "：已准备" : "：待确认"); }
}
