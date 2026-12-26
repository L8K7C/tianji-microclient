using System.Text.Json;

namespace Tianji.Core.Combat;

/// <summary>
/// 琴澜鸣鹤：只观察共鸣、浮影被动与目标狩猎，不改真实能力、HP、PP或出招。
/// 98按完整解析及用户最新纠正（物攻最多视为3级）；浮影溢出为每层15点威力，非百分比。
/// </summary>
public sealed class CraneResonanceMechanics(CombatModel model)
{
    public const uint Species = 3266, Wave = 3496, Float = 3497, Lift = 3494, Oar = 3498, Dragon = 3495;
    public const ushort Talent = 98;
    internal const ushort HunterTalent = 57;
    private const byte No = 1, Yes = 2, Maybe = No | Yes;
    private readonly record struct Pet(uint Uin, byte Index);
    private sealed class State
    {
        public HashSet<int> Resonance = new() { 0 };
        public HashSet<int> FlatLeft = new() { 0 };
        public HashSet<int> Overflow = new() { 0 };
        public byte Blood, Passive, NextBonus = No, First = Yes;
        public uint ProtectionRound, LastWave;
        public bool ProtectionCertain;
        public int WaveSegments;
    }
    private sealed class Shadow(SpiritState spirit)
    {
        public int Hp = spirit.Hp;
        public readonly int[] Stages = (int[])spirit.Stages.Clone();
        public int Pa => Stages[0];
        public int Speed => Stages[4];

        public void Apply(SpiritProps props)
        {
            ReadOnlySpan<short> delta = stackalloc short[] { props.Pa, props.Pd, props.Ma, props.Md, props.Ve, props.Sp, props.Dp, props.Crit };
            for (int i = 0; i < delta.Length; i++) Stages[i] = Math.Clamp(Stages[i] + delta[i], i == 5 ? -12 : -6, 6);
        }
    }
    private sealed record Reduction(Pet Source, Pet Target, uint End, int Settlement, bool Certain, bool PreviewHidden = false);
    private readonly Dictionary<Pet, State> _states = new();
    private readonly Dictionary<Pet, HashSet<int>> _hunt = new();
    private readonly Dictionary<Pet, HashSet<Pet>> _huntSources = new();
    private readonly Dictionary<Pet, uint> _dualIceHuntEnds = new();
    private readonly Dictionary<(Pet Source, Pet Target), Reduction> _reductions = new();
    private readonly Dictionary<Pet, Shadow> _shadow = new();
    private readonly Dictionary<uint, byte> _active = new();
    private readonly Dictionary<Pet, uint> _retired = new();
    private readonly Dictionary<uint, AttackResInfo> _choices = new();
    private readonly HashSet<uint> _acted = new(), _formalSeen = new();
    private readonly HashSet<(Pet, uint)> _segments = new();
    private readonly HashSet<(uint Uin, byte Index, byte Type, uint Skill)> _synced = new();
    private readonly HashSet<string> _seen = new(StringComparer.Ordinal), _deltas = new(StringComparer.Ordinal);
    private readonly HashSet<Pet> _hurt = new();
    private readonly Dictionary<Pet, List<HpVar>> _dragonHeals = new();
    private readonly List<ContinuationEffectNotice> _waveExpiries = new();
    private uint _round, _decision;
    private bool _interrupted;
    private bool _begun, _fromStart, _watchHunters;
    private bool Known(uint uid) => uid != 0 && (uid == model.MyUin || uid == model.RivalUin);
    private uint Enemy(uint uid) => uid == model.MyUin ? model.RivalUin : model.MyUin;
    private List<SpiritState> Team(uint uid) => uid == model.MyUin ? model.MySpirits : model.RivalSpirits;
    private SpiritState? Find(Pet p) => Known(p.Uin) ? BattleState.Find(Team(p.Uin), p.Index) : null;
    private static bool Crane(SpiritState? sp) => sp is { Id: Species } || sp?.TalentId == Talent;
    private bool PossibleHunter(SpiritState sp, uint uid) => uid == model.RivalUin && sp.TalentId == 0
        && TalentCatalog.Candidates(sp.Id).Contains(HunterTalent);
    private static IEnumerable<bool> Options(byte mask)
    {
        if ((mask & No) != 0) yield return false;
        if ((mask & Yes) != 0) yield return true;
    }
    private byte Blood(SpiritState sp, uint uid) => sp.TalentId != 0
        ? BloodRules.HasAwakenedTalent(sp, Talent) ? Yes : No : uid == model.MyUin ? No : Maybe;
    private byte Passive(SpiritState sp, uint uid) => sp.SkillIds.Contains((ushort)Float) ? Yes
        : sp.SkillIds.All(id => id != 0) || uid == model.MyUin && sp.PpKnown ? No : Maybe;
    private State? Ensure(Pet p)
    {
        var sp = Find(p);
        if (!Crane(sp)) return null;
        if (!_states.TryGetValue(p, out var s))
        {
            s = new State { Blood = Blood(sp!, p.Uin), Passive = Passive(sp!, p.Uin) };
            if (!_fromStart) { s.Resonance = Enumerable.Range(0, 5).ToHashSet(); s.First = Maybe; }
            _states.Add(p, s);
        }
        else { s.Blood = Blood(sp!, p.Uin); s.Passive = Passive(sp!, p.Uin); }
        return s;
    }
    public void Reset()
    {
        _states.Clear(); _hunt.Clear(); _huntSources.Clear(); _dualIceHuntEnds.Clear(); _reductions.Clear(); _shadow.Clear();
        _active.Clear(); _retired.Clear(); _choices.Clear(); _acted.Clear(); _formalSeen.Clear(); _segments.Clear(); _synced.Clear();
        _seen.Clear(); _deltas.Clear(); _hurt.Clear(); _dragonHeals.Clear(); _round = _decision = 0; _begun = _fromStart = false;
        _watchHunters = false;
        _waveExpiries.Clear();
        ClearPublished();
    }
    public void Begin()
    {
        _begun = true; _fromStart = model.Round == 0;
        _active[model.MyUin] = (byte)model.MyActiveIndex;
        _active[model.RivalUin] = (byte)model.RivalActiveIndex;
        _watchHunters = model.MySpirits.Any(sp => BloodRules.HasAwakenedTalent(sp, HunterTalent))
            || model.RivalSpirits.Any(sp => BloodRules.HasAwakenedTalent(sp, HunterTalent) || PossibleHunter(sp, model.RivalUin));
        foreach (var (uid, team) in new[] { (model.MyUin, model.MySpirits), (model.RivalUin, model.RivalSpirits) })
            foreach (var sp in team) Ensure(new(uid, (byte)sp.Index));
        Publish();
    }
    public void OnReplace(ReplaceSpirit cs)
    {
        if (!_begun) Begin();
        if (!_active.ContainsKey(cs.Id)) _active[cs.Id] = cs.OldIndex;
        if (_active.GetValueOrDefault(cs.Id) == cs.OldIndex)
            Switch(cs.Id, cs.NewIndex, explicitChange: true, useShadow: false);
        Publish();
    }
    private bool Retired(uint uid, byte index) => _retired.TryGetValue(new(uid, index), out uint end) && _round <= end;
    private void Switch(uint uid, byte next, bool explicitChange = false, bool useShadow = true)
    {
        if (!Known(uid) || next is < 1 or > 6 || Find(new(uid, next)) is not { Id: > 0 }) return;
        byte old = _active.GetValueOrDefault(uid);
        if (old == next) return;
        if (explicitChange)
        {
            _retired.Remove(new(uid, next));
            if (old > 0) _retired[new(uid, old)] = Math.Max(_round, model.Round) + 1;
        }
        var leaving = new Pet(uid, old);
        _dragonHeals.Remove(leaving);
        _dualIceHuntEnds.Remove(leaving);
        // 被标记者换下清狩猎；来源换下不会清对方已有的狩猎。
        _hunt.Remove(leaving); _huntSources.Remove(leaving);
        // 11-15实录R6：平波减疗随施放者换下立即结束；与跨换保留的狩猎分开处理。
        foreach (var key in _reductions.Keys.Where(k => k.Source == leaving).ToArray())
            _reductions.Remove(key);
        foreach (var key in _reductions.Keys.Where(k => k.Target == leaving).ToArray())
            _reductions[key] = _reductions[key] with { Certain = false };
        if (_states.TryGetValue(leaving, out var source))
        {
            var target = new Pet(Enemy(uid), _active.GetValueOrDefault(Enemy(uid)));
            var amounts = source.Resonance.SelectMany(n => Options(source.Passive).Select(on => on ? n : 0));
            // 阵亡不是主动换下；不凭空产生浮影退场狩猎。
            if (Find(leaving) is { Died: false } && _shadow.GetValueOrDefault(leaving)?.Hp != 0)
                AddHunt(target, amounts, leaving);
            source.FlatLeft = new() { 0 }; source.ProtectionRound = 0; source.First = No;
            if ((source.NextBonus & Yes) != 0) source.NextBonus = Maybe; // 解析未证明下一次增幅跨换存续
        }
        _active[uid] = next;
        var entered = new Pet(uid, next);
        if (Ensure(entered) is { } state) { state.First = Yes; state.FlatLeft = new() { 0 }; state.WaveSegments = 0; }
        if (explicitChange && old != 0 && _watchHunters) GrantHunter(entered, useShadow);
    }

    private void GrantHunter(Pet entered, bool useShadow)
    {
        uint uid = entered.Uin;
        if (Find(entered) is not { } sp) return;
        bool equipped = BloodRules.HasAwakenedTalent(sp, HunterTalent);
        if (!equipped && !PossibleHunter(sp, uid)) return;
        Shadow? Seen(SpiritState pet) => useShadow ? _shadow.GetValueOrDefault(new(uid, (byte)pet.Index)) : null;
        if ((Seen(sp)?.Hp ?? sp.Hp) <= 0) return;
        var living = Team(uid).Where(pet => pet.Id > 0 && (Seen(pet)?.Hp ?? pet.Hp) > 0).ToArray();
        int known = living.Count(pet => BloodRules.HasAwakenedTalent(pet, HunterTalent));
        int possible = living.Count(pet => PossibleHunter(pet, uid));
        // 入场前的强化才会被重置。结算末尾已经置1的优势攻击与速度不能再算作重置量。
        int[] stages = Seen(sp)?.Stages ?? sp.Stages;
        int resetLimit = 1 + stages.Take(7).Sum(stage => Math.Abs(stage)) + (stages[7] > 0 ? 1 : 0);
        int lower = equipped ? Math.Min(known, resetLimit) : 0;
        int upper = Math.Min(known + possible, resetLimit);
        uint enemy = Enemy(uid);
        var target = new Pet(enemy, _active.GetValueOrDefault(enemy));
        if (Find(target) is not { } foe || (useShadow ? _shadow.GetValueOrDefault(target)?.Hp ?? foe.Hp : foe.Hp) <= 0) return;
        AddHunt(target, Enumerable.Range(lower, upper - lower + 1), entered);
    }
    private HashSet<int> Hunts(Pet p) => _hunt.TryGetValue(p, out var h) ? h : new() { 0 };
    private void AddHunt(Pet target, IEnumerable<int> amounts, Pet source)
    {
        if (Find(target) is not { Id: > 0 }) return;
        var values = amounts.Distinct().ToArray();
        var sum = Hunts(target).SelectMany(n => values.Select(add => Math.Clamp(n + add, 0, 8))).ToHashSet();
        if (!sum.Any(n => n > 0)) return;
        _hunt[target] = sum;
        if (!_huntSources.TryGetValue(target, out var sources)) _huntSources[target] = sources = new();
        sources.Add(source);
    }
    private void BeginRound(uint round)
    {
        _round = round; _decision = Math.Max(_decision, round);
        foreach (var p in _retired.Keys.Where(p => _retired[p] < round).ToArray()) _retired.Remove(p);
        _choices.Clear(); _acted.Clear(); _formalSeen.Clear(); _segments.Clear(); _synced.Clear(); _seen.Clear(); _deltas.Clear(); _hurt.Clear(); _dragonHeals.Clear();
        _waveExpiries.Clear();
        _shadow.Clear();
        foreach (var (uid, team) in new[] { (model.MyUin, model.MySpirits), (model.RivalUin, model.RivalSpirits) })
            foreach (var sp in team) _shadow[new(uid, (byte)sp.Index)] = new(sp);
    }
    // 152726 R31：曙光把同位物攻回零恰好装在平波空头里；其中没有平波攻击或返PP。
    internal static bool IsWaveStageResetSnapshot(AttackResInfo a) =>
        a is { SkillId: Wave, SkillType: 5, IsMiss: false, Weather: 0, AttackAffects.Count: 1 }
        && a.AttackAffects[0] is { IsPp: false, HasAllHp: false, HpVar: { HitTimes: 0, HpV: 0 } } own
        && own.Id == a.OffenseId && own.Index == a.OffenseIndex
        && own.ProVars.Pa < 0 && own.ProVars == new SpiritProps(own.ProVars.Pa, 0, 0, 0, 0, 0, 0, 0)
        && own.BuffVars.Count == 0 && own.ImmunityVars.Count == 0;

    private static bool Execution(AttackResInfo a) => a.IsMiss
        || !IsWaveStageResetSnapshot(a) && a.AttackAffects.Any(af => !af.IsPp || af.HpVar.HitTimes > 0);
    private static bool Same(AttackResInfo a, AttackResInfo b) => a.OffenseId == b.OffenseId && a.OffenseIndex == b.OffenseIndex
        && a.SkillType == b.SkillType && a.SkillId == b.SkillId;
    internal IEnumerable<ContinuationEffectNotice> EffectNotices(uint round) => _waveExpiries.Where(n => n.Round == round
        && !_segments.Contains((new Pet(n.OwnerUin, n.SourceIndex), Wave)));
    public void ObserveRound(FightResult result, CombatCatalog? cat, Action<string>? trace = null,
        Func<AttackResInfo, int, bool>? observedImplicit = null)
    {
        if (!_watchHunters && _states.Count == 0 && !model.MySpirits.Any(Crane) && !model.RivalSpirits.Any(Crane)
            && !result.Blocks.Any(b => b.Value is AttackResInfo { SkillId: Wave or Float or Lift or Oar or Dragon })) return;
        if (!_begun) Begin();
        if (result.Round < _round || result.Round < model.Round) return;
        if (_interrupted && result.Round == _round + 1)
            foreach (var state in _states.Values)
                if (state.LastWave > 0 && state.LastWave + 1 == _round && state.FlatLeft.Any(n => n > 0))
                    state.LastWave = _round;
        if (result.Round != _round || _shadow.Count == 0) BeginRound(result.Round);
        _interrupted = result.ReportCutoff?.Interrupted == true;
        var explicitTargets = _watchHunters ? result.Blocks.Select(b => b.Value).OfType<AttackResInfo>()
            .Where(a => a.SkillType == CombatSession.SkillTypeChangeSpirit && a.SkillId is >= 1 and <= 6)
            .Select(a => (a.OffenseId, (byte)a.SkillId)).ToHashSet() : null;
        foreach (var a in result.Blocks.Select(b => b.Value).OfType<AttackResInfo>())
            if (Known(a.OffenseId) && a.SkillType is >= 1 and <= 4
                && (a.SkillType == CombatSession.SkillTypeChangeSpirit || !Retired(a.OffenseId, a.OffenseIndex)))
            {
                if (_choices.TryAdd(a.OffenseId, a)) continue;
                if (Same(_choices[a.OffenseId], a) && !Execution(_choices[a.OffenseId]) && Execution(a)) _choices[a.OffenseId] = a;
            }
        int attackOrder = 0;
        foreach (var block in result.Blocks)
        {
            if (block.Value is BuffAffect b) { ObserveBuff(b); if (b.Other is { } other) ObserveBuff(other); continue; }
            if (block.Value is AttackResInfo) attackOrder++;
            if (block.Value is not AttackResInfo a || !Known(a.OffenseId) || !_seen.Add(JsonSerializer.Serialize(a))) continue;
            var pet = new Pet(a.OffenseId, a.OffenseIndex);
            bool chosen = _choices.TryGetValue(a.OffenseId, out var c) && Same(c, a);
            bool retired = a.SkillType != CombatSession.SkillTypeChangeSpirit && Retired(a.OffenseId, a.OffenseIndex);
            // 同一动作的PP补帧不能把显式换下后的旧index叫回；结算/连段头也不代表重新登场。
            bool sync = (chosen || a.SkillType == CombatSession.SkillTypeChangeSpirit) && !retired
                && _synced.Add((a.OffenseId, a.OffenseIndex, a.SkillType, a.SkillId));
            if (sync)
            {
                if (Known(a.DefenseId) && !Retired(a.DefenseId, a.DefenseIndex)
                    && explicitTargets?.Contains((a.DefenseId, a.DefenseIndex)) != true)
                    Switch(a.DefenseId, a.DefenseIndex);
                if (a.SkillType == CombatSession.SkillTypeChangeSpirit)
                { if (a.SkillId is >= 1 and <= 6) Switch(a.OffenseId, (byte)a.SkillId, explicitChange: true); }
                else if (a.SkillType is >= 1 and <= 4) Switch(a.OffenseId, a.OffenseIndex);
            }
            if (retired) continue;
            bool first = !_formalSeen.Contains(Enemy(a.OffenseId));
            bool formal = chosen && !retired && (a.SkillType != 1 || Execution(a));
            bool actualTurn = chosen && !retired && !CombatModel.IsPpOnlySupplement(a);
            bool wave = !retired && a.SkillId == Wave && a.SkillType is 1 or 5 && Execution(a) && _segments.Add((pet, Wave));
            bool continuationTurn = wave || !retired && a.SkillType == 5 && a.SkillId is 3351 or 2436
                && observedImplicit?.Invoke(a, attackOrder) == true;
            if (actualTurn || continuationTurn)
                foreach (var key in _reductions.Where(p => p.Value.Target == pet && p.Value.End <= _round
                    && !_formalSeen.Contains(p.Value.Source.Uin)).Select(p => p.Key).ToArray())
                    _reductions[key] = _reductions[key] with { PreviewHidden = true };
            if (actualTurn || continuationTurn) _formalSeen.Add(a.OffenseId); // 已证续段与空效果真实变化招占先手，纯PP同步不计。
            if (actualTurn || continuationTurn)
                foreach (var key in _reductions.Where(p => p.Value.Source == pet && p.Value.End <= _round).Select(p => p.Key).ToArray())
                {
                    var reduction = _reductions[key];
                    // 194116 R4：上一轮平波先手续上减疗，这次行动解除。后手的上一段不会建立这个到期回执。
                    if (reduction.Certain && reduction.End == _round && a.SkillType != CombatSession.SkillTypeEscape
                        && _shadow.GetValueOrDefault(pet)?.Hp > 0 && _shadow.GetValueOrDefault(key.Target)?.Hp > 0)
                        _waveExpiries.Add(new(_round, attackOrder, pet.Uin, pet.Index, Wave, reduction.Settlement));
                    _reductions.Remove(key);
                }
            bool primary = formal && a.SkillType == CombatSession.SkillTypeSkill && a.SkillId != 0 && _acted.Add(a.OffenseId);
            if (Ensure(pet) is { } state && ((primary && Execution(a)) || wave))
            {
                if (a.SkillId == Float) state.Passive = Yes; // 实际使用揭示携带，不凭物种猜
                byte active = primary ? Yes : No;
                byte continuation = No;
                if (wave)
                {
                    bool follows = state.LastWave + 1 == result.Round;
                    // 平波首段才在威力前加物攻；明确首段不能被上一轮的持续候选拖成未知。
                    bool startEvidence = primary && a.AttackAffects.Any(af => af.Id == pet.Uin && af.Index == pet.Index
                        && af.ProVars.Pa > 0);
                    bool mayContinue = !startEvidence && follows && state.FlatLeft.Any(n => n > 0);
                    bool mayStart = primary && (startEvidence || !follows || state.FlatLeft.Contains(0));
                    if (!mayContinue && mayStart) state.WaveSegments = 0;
                    active = (byte)((mayContinue || !primary ? No : 0) | (mayStart ? Yes : 0));
                    if (active == 0) active = No;
                    continuation = mayContinue && mayStart ? Maybe : mayContinue || !primary ? Yes : No;
                }
                ApplySkill(pet, state, a, active, continuation, wave, first, cat);
                trace?.Invoke($"crane round={result.Round} index={pet.Index} skill={a.SkillId} resonance={string.Join('/', state.Resonance.Order())}");
            }
            if (chosen && a.SkillType == 1 && a.SkillId is Dragon or Float && !a.IsMiss && Ensure(pet) is { Passive: Yes })
                ObserveHuntReadout(pet, a);
            if (_watchHunters && !a.IsMiss) ObserveOtherHuntReadout(pet, a, primary);
            ObserveAffects(a);
        }
        // 先读完同帧回血，再清除阵亡双方的平波窗口；不重置共鸣或狩猎资源。
        foreach (var key in _reductions.Keys.Where(k => _shadow.GetValueOrDefault(k.Source)?.Hp == 0
            || _shadow.GetValueOrDefault(k.Target)?.Hp == 0).ToArray()) _reductions.Remove(key);
        Publish();
    }
    private void ApplySkill(Pet pet, State s, AttackResInfo a, byte active, byte continuation, bool wave, bool first, CombatCatalog? cat)
    {
        var target = new Pet(Enemy(pet.Uin), _active.GetValueOrDefault(Enemy(pet.Uin)));
        var skill = cat?.Skill(a.SkillId);
        byte power = skill is null ? Maybe : skill.PowerValue > 0 && skill.DamageType is 1 or 2 ? Yes : No;
        if (a.SkillId is Wave or Lift or Oar) power = Yes;
        if (a.SkillId is Float or Dragon) power = No;
        // 飞龙首轮将共鸣清空，并按消费前层数的两倍给实际对手挂狩猎。
        // 防控续段、同头PP补帧均不能再次转换；不从实际固伤反推层数。
        if (a.SkillId == Dragon && active == Yes && !a.IsMiss)
        {
            AddHunt(target, s.Resonance.Select(n => 2 * Math.Clamp(n, 0, 4)), pet);
            s.Resonance = new() { 0 };
        }
        var hits = a.AttackAffects.Where(af => af.Id == target.Uin && af.Index == target.Index
            && af.HpVar.HitTimes > 0 && (af.HpVar.HpV < 0 || a.IsHurt)).ToArray();
        // 平波同样先造成单次威力；桂枻则先固伤、后威力，必须分开取段。
        bool knownPowerFirst = a.SkillId is Lift or Wave;
        var targetHits = a.AttackAffects.Where(af => af.Id == target.Uin && af.Index == target.Index
            && af.HpVar.HitTimes > 0 && af.HpVar.HpV <= 0).ToArray();
        var powerHits = knownPowerFirst ? targetHits.Take(1).ToArray()
            : a.SkillId == Oar ? targetHits.Skip(1).Take(1).ToArray() : hits;
        bool knownPowerStage = knownPowerFirst || a.SkillId == Oar;
        bool resisted = !a.IsMiss && powerHits.Any(af => af.HpVar.HpV < 0 && af.RestrainType is -3 or -2);
        bool provedDamage = !a.IsMiss && powerHits.Any(af => af.HpVar.HpV < 0
            && (knownPowerStage || af.RestrainType is -3 or -2 or 1 or 2 or 3));
        bool zeroPower = knownPowerStage && powerHits.Length > 0 && powerHits[0].HpVar.HpV == 0;
        bool killedBeforePower = a.SkillId == Oar && targetHits.Length == 1 && targetHits[0].HpVar.HpLeft == 0;
        byte damage = a.IsMiss || power == No || zeroPower || killedBeforePower ? No : provedDamage ? Yes : Maybe;
        var gains = new HashSet<int> { 0 };
        foreach (var af in powerHits.Where(af => !a.IsMiss && af.HpVar.HpV < 0 && af.RestrainType is -3 or -2))
        {
            var perHit = af.HpVar.HitTimes > 1 ? new[] { 1, (int)af.HpVar.HitTimes } : new[] { 1 };
            gains = gains.SelectMany(n => perHit.Select(add => Math.Min(4, n + add))).ToHashSet();
        }
        if (!a.IsMiss && power != No && powerHits.Length == 0 && !killedBeforePower)
            gains = Enumerable.Range(0, knownPowerStage ? 2 : 5).ToHashSet();
        var pa = _shadow.GetValueOrDefault(pet)?.Pa ?? 0;
        var pas = new HashSet<int> { Math.Max(0, pa) };
        if (knownPowerStage && powerHits.Length > 0)
        {
            // 读取威力段之前已发生的真实强化；平波伤害前+攻应计入，桂枻伤害后+攻不能提前计入。
            int stageAtPower = pa;
            foreach (var af in a.AttackAffects.TakeWhile(af => !ReferenceEquals(af, powerHits[0])))
                if (af.Id == pet.Uin && af.Index == pet.Index)
                    stageAtPower = Math.Clamp(stageAtPower + af.ProVars.Pa, -6, 6);
            pas = new() { Math.Max(0, stageAtPower) };
        }
        else
        {
            int observedPa = a.AttackAffects.Where(af => af.Id == pet.Uin && af.Index == pet.Index).Sum(af => (int)af.ProVars.Pa);
            if (observedPa != 0) pas.Add(Math.Max(0, Math.Clamp(pa + observedPa, -6, 6)));
        }
        var before = s.Resonance.ToArray(); var hunt = Hunts(target).ToArray();
        var next = new HashSet<int>(); var overflow = new HashSet<int>();
        foreach (int old in before)
        foreach (bool isActive in Options(active))
        foreach (bool isPower in Options(power))
        foreach (bool passive in Options(s.Passive))
        foreach (bool blood in Options(s.Blood))
        foreach (bool hurt in Options(damage))
        foreach (int h in hunt)
        foreach (int gain in gains)
        {
            int raw = old + (isActive && isPower && passive ? h : 0);
            overflow.Add(isActive && isPower && passive ? Math.Min(60, Math.Max(0, raw - 4) * 15) : 0);
            // 平波每段各给1层；仅主动首段的抵抗可另触发鹤鸣九皋。
            int resistGain = isPower && blood && (a.SkillId != Wave || isActive) ? gain : 0;
            int n = Math.Min(4, raw + (wave ? 1 : 0) + resistGain);
            // 浮影先回收狩猎、计算本次威力溢出，再进入98血脉的满层先手威力判定。
            // 这次威力自身的抵抗增层不能倒推到伤害之前；猎手57及未觉醒98不套该消费。
            if (raw >= 4 && isActive && isPower && blood && first && hurt)
                foreach (int attackStage in pas) next.Add(Math.Min(4, Math.Max(1, 3 - attackStage) + (wave ? 1 : 0)));
            else next.Add(n);
        }
        s.Resonance = next;
        if ((active & Yes) != 0 && (power & Yes) != 0)
        {
            s.Overflow = overflow;
            if ((s.Passive & Yes) != 0 && _hunt.ContainsKey(target))
            {
                if (active == Yes && power == Yes && s.Passive == Yes) { _hunt.Remove(target); _huntSources.Remove(target); }
                else _hunt[target].Add(0);
            }
            s.NextBonus = active == Yes && power == Yes ? No : (byte)(s.NextBonus | No);
        }
        if (a.SkillId == Lift && (active & Yes) != 0 && resisted)
            s.NextBonus = active == Yes ? Yes : Maybe;
        else if (a.SkillId == Lift && (active & Yes) != 0 && damage == Maybe) s.NextBonus = Maybe;
        if ((active & Yes) != 0 && (s.First & Yes) != 0)
        {
            if ((s.Blood & Yes) != 0) { s.ProtectionRound = _round; s.ProtectionCertain = active == Yes && s.First == Yes && s.Blood == Yes; }
            s.First = active == Yes ? No : Maybe;
        }
        if (!wave) return;
        // 用户11-15扫号实测：首段及后续平波每回合都判先手；有效至下一轮施放方行动。
        if (first && !a.IsMiss && _active.GetValueOrDefault(pet.Uin) == pet.Index
            && Find(target) is { Id: > 0 })
            _reductions[(pet, target)] = new(pet, target, _round + 1, s.WaveSegments + 1, true);
        var remaining = new HashSet<int>();
        if ((active & No) != 0)
            foreach (int left in s.FlatLeft) remaining.Add(Math.Max(0, left - 1));
        if ((active & Yes) != 0)
        {
            // 额外一段只在首段判定，续段不会因本轮未受伤而无限延长。
            // 140541 R1出手前速度0，回包只加1，故两段总长；到速度2再强制重置才是三段。
            if (_hurt.Contains(pet)) remaining.Add(1);
            else if (_fromStart && _shadow.TryGetValue(pet, out var speedSnap))
            {
                var changes = a.AttackAffects.Where(f => f.Id == pet.Uin && f.Index == pet.Index)
                    .Select(f => (int)f.ProVars.Ve).Where(n => n != 0).ToArray();
                // 214451 R1：同一首段先升1级再降2级，直接确认速度重置及额外一段。
                // 开局速度快照可以缺少进场时的强化，此时仍能用本段完整的升速、重置顺序确认。
                if (changes is [1, <= -2]
                    || speedSnap.Speed > 0 && changes.Any(n => n < 0) && changes.Sum() == -speedSnap.Speed) remaining.Add(2);
                else if (changes.Length > 0 && changes.All(n => n > 0) && speedSnap.Speed + changes.Sum() < 2) remaining.Add(1);
                else if ((a.MyIntensify & (1 << 4)) != 0 && speedSnap.Speed < 2 && changes.Length == 0) remaining.Add(1);
                else { remaining.Add(1); remaining.Add(2); }
            }
            else { remaining.Add(1); remaining.Add(2); }
        }
        if (remaining.Count == 0) remaining.Add(0);
        s.FlatLeft = remaining; s.LastWave = _round; s.WaveSegments++;
    }
    private void ObserveHuntReadout(Pet pet, AttackResInfo action)
    {
        // 浮影原文：主动后回复“对手狩猎层数”点，为不受增减疗影响的指示性效果。
        // 飞龙先有100以上本体回血，再有0..8指示回血；不从受减免的固伤反推层数。
        if (!_dragonHeals.TryGetValue(pet, out var heals)) _dragonHeals[pet] = heals = new();
        foreach (var af in action.AttackAffects.Where(af => af.Id == pet.Uin && af.Index == pet.Index
            && !af.IsPp && af.HpVar.HitTimes > 0 && af.HpVar.HpV > 0))
            if (!heals.Contains(af.HpVar)) heals.Add(af.HpVar);
        if (heals.Count != 2 || heals[0].HpV <= 8 || heals[1].HpV is < 1 or > 8) return;
        ConfirmHunt(pet, new(action.DefenseId, action.DefenseIndex), heals[1].HpV);
    }
    private void ObserveOtherHuntReadout(Pet pet, AttackResInfo action, bool primary)
    {
        if (action.SkillId is not (3249 or 3250 or 3711 or 3712 or 3713 or 3714)) return;
        var target = new Pet(action.DefenseId, action.DefenseIndex);
        if (target.Uin != Enemy(pet.Uin) || _active.GetValueOrDefault(target.Uin) != target.Index) return;
        var last = action.AttackAffects.FindLastIndex(af => af.Id == pet.Uin && af.Index == pet.Index && !af.IsPp
            && af.HpVar is { HitTimes: 1, HpV: > 0 });
        bool TargetHit(AttackAffect af) => af.Id == target.Uin && af.Index == target.Index && af.HpVar is { HitTimes: > 0, HpV: <= 0 };
        bool prompt = primary && action.SkillId is 3249 or 3250 or 3712 or 3713 && last >= 0
            && action.AttackAffects[last].HpVar.HpV <= 8 && action.AttackAffects.Any(TargetHit);
        // 四个技能末段独立回复对手狩猎层数。满精力仍会给实际提示数，故不从HP差值倒推。
        if (prompt) ConfirmHunt(pet, target, action.AttackAffects[last].HpVar.HpV);
        else if (primary && action.SkillId is 3249 or 3712 && action.AttackAffects.Any(TargetHit))
            AddHunt(target, new[] { 1 }, pet);

        if (primary && action.SkillId == 3711 && last >= 0 && (action.MyImbuff & 0x8000) != 0)
            _dualIceHuntEnds[pet] = _round + 4;
        if (action.SkillId is 3711 or 3712 or 3714 && _dualIceHuntEnds.TryGetValue(pet, out uint end) && end >= _round
            && _active.GetValueOrDefault(pet.Uin) == pet.Index && (action.MyImbuff & 0x8000) != 0)
        {
            // 182641和202725：极寒先给提示回复，然后才有克制威力，后续冰炎龙息还会独立再叠一层。
            var power = action.AttackAffects.Skip(prompt ? last + 1 : 0).LastOrDefault(TargetHit);
            if (power is { RestrainType: 2 or 3, HpVar.HpV: < 0 }) AddHunt(target, new[] { 1 }, pet);
        }
    }
    private void ConfirmHunt(Pet pet, Pet target, int layers)
    {
        if (target.Uin != Enemy(pet.Uin) || _active.GetValueOrDefault(target.Uin) != target.Index) return;
        _hunt[target] = new() { layers };
        if (!_huntSources.TryGetValue(target, out var sources)) _huntSources[target] = sources = new();
        sources.Add(pet);
    }
    private void ObserveBuff(BuffAffect b)
    {
        if (!_deltas.Add(JsonSerializer.Serialize(new { Kind = "buff", b.Id, b.Index, b.HpVar, b.ProVars }))) return;
        UpdateShadow(new(b.Id, b.Index), b.HpVar, b.ProVars);
    }
    private void ObserveAffects(AttackResInfo a)
    {
        foreach (var af in a.AttackAffects)
        {
            if (!_deltas.Add(JsonSerializer.Serialize(new { a.OffenseId, a.OffenseIndex, a.SkillId, a.SkillType,
                af.Id, af.Index, af.IsPp, af.HpVar, af.ProVars, af.HasAllHp, af.AllSpiritsHp }))) continue;
            UpdateShadow(new(af.Id, af.Index), af.HpVar, af.ProVars, af.IsPp);
            if (!af.HasAllHp) continue;
            for (int i = 0; i < af.AllSpiritsHp.Count && i < 6; i++)
            {
                var p = new Pet(af.Id, (byte)(i + 1));
                if (!_shadow.TryGetValue(p, out var sh)) continue;
                if (af.AllSpiritsHp[i] < sh.Hp) _hurt.Add(p);
                sh.Hp = af.AllSpiritsHp[i];
            }
        }
    }
    private void UpdateShadow(Pet p, HpVar hp, SpiritProps stages, bool isPp = false)
    {
        if (!_shadow.TryGetValue(p, out var s)) return;
        // 与主模型同口径：纯PP占位不算受伤，带真实命中段的复合PP/HP仍需采用。
        if (hp.HitTimes > 0 || !isPp && hp.HpV != 0) { if (hp.HpV < 0 || hp.HpLeft < s.Hp) _hurt.Add(p); s.Hp = hp.HpLeft; }
        s.Apply(stages);
    }
    public bool BeginDecision(uint round)
    {
        if (round <= _decision) return false;
        _decision = round; bool changed = _reductions.Count > 0;
        foreach (var key in _reductions.Keys.Where(k => _reductions[k].End < round).ToArray()) { _reductions.Remove(key); changed = true; }
        foreach (var s in _states.Values) if (s.ProtectionRound != 0 && s.ProtectionRound < round) { s.ProtectionRound = 0; changed = true; }
        if (changed) Publish();
        return changed;
    }
    private static string Numbers(IEnumerable<int> values)
    {
        var a = values.Distinct().Order().ToArray(); return a.Length == 1 ? a[0].ToString() : string.Join("/", a) + "（候选）";
    }
    private void ClearPublished()
    {
        foreach (var sp in model.MySpirits.Concat(model.RivalSpirits))
            foreach (var key in sp.TalentDisplayMarks.Keys.Where(k => k.StartsWith("crane/", StringComparison.Ordinal)).ToArray()) sp.TalentDisplayMarks.Remove(key);
    }
    /// <summary>真实强化和独立防控来源结算后刷新，不另开保护计时器。</summary>
    public void RefreshDisplay() => Publish();
    internal int? ConfirmedResonance(uint owner, byte index) =>
        _states.TryGetValue(new(owner, index), out var state) && state.Resonance.Count == 1
            ? state.Resonance.Single() : null;
    private void Publish()
    {
        ClearPublished();
        foreach (var (pet, s) in _states)
        {
            var sp = Find(pet); if (sp is null) continue;
            string text = $"共鸣之势：{Numbers(s.Resonance)} / 4（全局保留，按已观察动作推断）";
            text += s.Blood == Yes ? "\n鹤鸣九皋：已确认觉醒" : s.Blood == No ? "\n本局不是已觉醒鹤鸣九皋；不套用98血脉消耗/增层。" : "\n血脉未公开：保留鹤鸣九皋/其他血脉候选。";
            text += "\n浮影撷秀携带被动：" + (s.Passive == Yes ? "已确认" : s.Passive == No ? "未携带" : "待确认");
            if ((s.Passive & Yes) != 0) text += "\n浮影：每层共鸣使回复效果+5%；速度有正强化时先手+1。\n主动威力后将对手狩猎转为共鸣，溢出每层+15点本次威力，上限60点。";
            text += "\n本次登场首次技能：" + (s.First == Yes ? "尚未使用" : s.First == No ? "已使用" : "待确认");
            if (s.ProtectionRound != 0) text += "\n首次技能保护：本回合" + (s.ProtectionCertain ? "" : "可能生效") + "；转移异常、对手后手任意伤害-50%，首技为威力时视对手物防为-1级。";
            text += "\n扬灵下次威力技能克制伤害+25%：" + (s.NextBonus == Yes ? "已准备" : s.NextBonus == No ? "无" : "待确认");
            if (s.LastWave != 0) text += $"\n连续平波：已观察第{s.WaveSegments}段，后续{Numbers(s.FlatLeft)}回合；续段不直接当成新的主动使用。";
            if (s.Overflow.Any(n => n > 0)) text += "\n最近主动威力技能溢出加成：+" + Numbers(s.Overflow) + "点威力（非百分比）。";
            if ((s.Blood & Yes) != 0)
                text += "\n" + (s.Blood == Yes ? "鹤鸣九皋专属：" : "若已觉醒鹤鸣九皋：")
                    + "回收狩猎后满4层且先手主动造成威力伤害，本次物攻视为原等级+1且最多3级；随后共鸣置为max(1,3-自身物攻正强化等级)。";
            string summary = "共鸣 " + string.Join('/', s.Resonance.Order()) + "/4";
            if (!sp.Died && _active.GetValueOrDefault(pet.Uin) == pet.Index
                && sp.GuardEffects.GetValueOrDefault(Float) is { Active: true } floating)
            {
                int positives = sp.Stages.Count(n => n > 0), percent = 25 + 5 * positives;
                string duration = ControlGuard.DurationLabel(floating);
                if (sp.MaxHp > 0)
                {
                    int cap = Math.Max(150, sp.MaxHp * percent / 100);
                    text += $"\n浮影保护：剩{duration}回合；每次任意伤害上限{cap}点。";
                    summary += $" · 限伤：{cap}";
                }
            }
            sp.TalentDisplayMarks["crane/self"] = new("crane_resonance", text, HoverOnly: true, Summary: summary) { ResourceLayers = s.Resonance.Count == 1 ? s.Resonance.First() : null };
        }
        foreach (var (target, layers) in _hunt.Where(p => !p.Value.Contains(0)))
        {
            var sp = Find(target); if (sp is null) continue;
            string? count = layers.Count == 1 ? layers.Single().ToString() : null;
            sp.TalentDisplayMarks["crane/hunt"] = new("crane_hunt",
                (count is null ? "狩猎印记" : $"狩猎印记：{count} / 8") + "\n受术宠物换下时清除。", count, HoverOnly: false,
                Summary: count is null ? "狩猎" : $"狩猎{count}/8")
                { ResourceLayers = layers.Count == 1 ? layers.Single() : null };
        }
        foreach (var r in _reductions.Values.Where(r => r.End >= Math.Max(_round, _decision)))
        {
            var sp = Find(r.Target); if (sp is null) continue;
            int left = Math.Max(1, (int)(r.End - Math.Max(_round, _decision)));
            sp.TalentDisplayMarks[$"crane/healing/{r.Source.Uin}/{r.Source.Index}"] = new("healing_down",
                $"精力回复量降低50点（琴澜鸣鹤·平波鹤唳）\n先手当场生效，1回合；下回合施放方行动后解除，之前对方先手回血仍受影响；施放方换下立即失效。" + (r.Certain ? "" : "\n目标换下后存续未确认。"), r.Certain ? left.ToString() : "?", HoverOnly: false,
                Summary: $"回复-50点·{(r.Certain ? left.ToString() : "?")}回合")
                { FlatHealingReduction = true, HealingSourceUin = r.Source.Uin, HealingSourceIndex = r.Source.Index, HealingExpiresAfterSourceAction = r.End,
                    HealingPreviewHidden = r.PreviewHidden, HealingPreviewName = "平波鹤唳",
                    HealingPreviewCount = _states.TryGetValue(r.Source, out var state) ? Numbers(state.FlatLeft.Select(n => n + 1)) : "?" };
        }
    }
}
