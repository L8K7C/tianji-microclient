using System.Text.Json;
using System.Text.RegularExpressions;

namespace Tianji.Core.Combat;

/// <summary>抓瞎展示变化。Kind=Uses 时 Remaining 是剩余次数（-1表示次数待确认）；
/// Kind=Rounds 时 Remaining 是剩余回合。0表示已确认解除，不是一次普通miss。</summary>
public sealed record SkillBlindChangedEvent(uint Round, int Order, uint OwnerUin, byte Index,
    uint SkillId, int Remaining, SkillBlindKind Kind = SkillBlindKind.Uses) : BattleEvent;

/// <summary>
/// 按已观察到的技能和明确触发条件推断抓瞎；只写展示读数，不改HP/PP、不发送数据。
/// 次数型按实际执行扣一次；回合型（2999驰援北斗 / 3641华光缚灵）在每个回合初递减，
/// 次数型跟随原宠整局保留，回合型在施放者或受术者换下时解除。资料：docs/evidence/blind-report-20261113/skill-catalog.json。
/// </summary>
public sealed class SkillBlindMechanics
{
    private readonly CombatModel _model;
    private readonly SkillBlindStore _store;
    private enum Scope { Current, Previous, Recent, RecentOrPrevious, Changes, PowerKind }
    private enum Trigger { Hit, IceBench, FreezeImmune, ConfuseFailed, Damaged,
        TargetChange, PreviousChange, SpeedSix, ShieldBefore, WeatherBefore, HailBefore, Unobserved,
        Effect, SolidBelow }
    private sealed record Rule(int Uses, Scope Scope, Trigger Trigger,
        bool BossLimited = false, bool FirstOnly = false, int Rounds = 0);
    /// <summary>3641华光缚灵原文：本次固伤<200 才进入抓瞎分支，否则额外发动本技能3回合。</summary>
    private const int SolidBlindLimit = 200, SolidExtraRounds = 3;
    private static readonly Dictionary<uint, Rule> Rules = new()
    {
        [24] = new(5, Scope.Current, Trigger.Hit),
        [1601] = new(4, Scope.Current, Trigger.Hit),
        [1664] = new(3, Scope.Current, Trigger.IceBench, BossLimited: true),
        [1912] = new(3, Scope.Recent, Trigger.Hit, FirstOnly: true),
        [1998] = new(2, Scope.Previous, Trigger.FreezeImmune),
        // 紫灵标记、碎冰矛累计结算标记和猫眼的技能作用对象，当前协议模型没有确认字段。
        // 保留目录条目，但不能仅看施加技能ID就生成一个确定次数。
        [2086] = new(1, Scope.Recent, Trigger.Unobserved),
        // 2332红镜灼炎：首回合若命中，令对方「最近使用」的技能在后续 3 次使用内无法命中。
        // 2026-11-22 用户更正：凯妹这条是次数型，不是回合型（显示「抓瞎剩余次数」，逐次消耗）。
        // 目标按出手先后取：对方本回合还没行动→上回合技能；对方本回合已行动→本回合技能。换下不取消。
        [2332] = new(3, Scope.RecentOrPrevious, Trigger.Hit, FirstOnly: true),
        [2424] = new(3, Scope.PowerKind, Trigger.Unobserved),
        [2573] = new(3, Scope.Current, Trigger.ConfuseFailed),
        [2639] = new(3, Scope.Current, Trigger.Hit, FirstOnly: true),
        [2651] = new(3, Scope.Current, Trigger.Damaged),
        [2684] = new(3, Scope.Changes, Trigger.TargetChange),
        [2699] = new(3, Scope.Current, Trigger.FreezeImmune, BossLimited: true),
        [2711] = new(3, Scope.Current, Trigger.Damaged),
        [2894] = new(3, Scope.Current, Trigger.Hit),
        [2950] = new(2, Scope.Current, Trigger.SpeedSix, BossLimited: true),
        [2971] = new(2, Scope.Changes, Trigger.PreviousChange),
        // 2999驰援北斗：威力非必中、效果必中，令对方本回合使用技能3回合内无法命中；任一方换下即解除。
        [2999] = new(0, Scope.Current, Trigger.Effect, Rounds: 3),
        [3089] = new(3, Scope.Recent, Trigger.Hit, FirstOnly: true),
        [3095] = new(5, Scope.Current, Trigger.Unobserved, BossLimited: true),
        [3160] = new(1, Scope.Current, Trigger.HailBefore),
        [3166] = new(3, Scope.Current, Trigger.ConfuseFailed),
        [3631] = new(2, Scope.Current, Trigger.ShieldBefore),
        // 3641华光缚灵：命中且本次固伤<200时，令对方本回合使用技能3回合无法命中（任一方换下失效）。
        [3641] = new(0, Scope.Current, Trigger.SolidBelow, FirstOnly: true, Rounds: 3),
        [3677] = new(3, Scope.Current, Trigger.WeatherBefore),
        [3927] = new(1, Scope.Current, Trigger.Hit, FirstOnly: true),
    };
    private readonly record struct Pet(uint Uin, byte Index);
    private readonly record struct Use(uint Round, uint Skill, bool ActiveChange = false);
    private sealed record Pending(uint SourceUin, byte SourceIndex, uint SourceSkill,
        uint TargetUin, byte TargetIndex, Rule Rule);
    private sealed class Category
    {
        public required Pending Grant;
        public readonly HashSet<uint> Assigned = new();
    }
    private sealed class Shadow
    {
        public int Hp, MaxHp, Shield;
        public int[] Stages = new int[8];
        public readonly HashSet<byte> Statuses = new();
    }
    private readonly Dictionary<Pet, Shadow> _before = new();
    private readonly Dictionary<Pet, Use> _recent = new();
    private readonly Dictionary<Pet, Use> _previous = new();
    private readonly HashSet<Pet> _damaged = new();
    private readonly Dictionary<(Pet Pet, uint Skill), (uint Round, int Phase, int Length)> _chains = new();
    private readonly Dictionary<(Pet Pet, uint Skill), (uint Round, int Phase)> _implicitSegments = new();
    private readonly Dictionary<(Pet Pet, uint Skill), uint> _implicitStarts = new();
    private readonly Dictionary<(Pet Pet, uint Skill), int> _implicitLengths = new();
    private readonly Dictionary<(Pet Pet, uint Skill), Pet> _implicitTargets = new();
    private readonly Dictionary<int, (uint Uin, byte Index, uint Skill, int Phase, bool Continuation)> _implicitReadouts = new();
    private readonly HashSet<(Pet Pet, uint Skill, uint Start)> _implicitUses = new();
    private readonly HashSet<(Pet Pet, uint Skill, int Phase)> _consumedCarries = new();

    // 抓瞎的施加条件要读块前状态，折叠结算有些要到整帧确认。按原动作位置合并后再记账。
    internal sealed class CountFrame
    {
        private readonly List<(int Order, Action<List<SkillBlindChangedEvent>> Apply)> _steps = [];
        internal readonly HashSet<(int Order, uint Owner, byte Index, uint Skill)> ClassifiedHeads = [];
        internal readonly HashSet<(uint Owner, byte Index, uint Skill)> Carries = [];
        internal void At(int order, Action<List<SkillBlindChangedEvent>> apply) => _steps.Add((order, apply));
        internal IReadOnlyList<SkillBlindChangedEvent> Finish()
        {
            var changes = new List<SkillBlindChangedEvent>();
            foreach (var step in _steps.OrderBy(s => s.Order)) step.Apply(changes);
            _steps.Clear();
            // 同块首次公开技能类别并消费时，只展示该额度最终的剩余数。
            return changes.GroupBy(c => (c.Order, c.OwnerUin, c.Index, c.SkillId, c.Kind))
                .Select(group => group.Last()).ToArray();
        }
    }
    private readonly List<SkillCastEvent> _foldedSettlements = new();
    private readonly Dictionary<uint, AttackResInfo> _choices = new();
    private readonly HashSet<uint> _actors = new();
    private readonly HashSet<(Pet Pet, uint Skill)> _effects = new();
    private readonly HashSet<string> _blocks = new(StringComparer.Ordinal);
    private readonly HashSet<string> _fieldUpdates = new(StringComparer.Ordinal);
    private readonly HashSet<string> _effectUpdates = new(StringComparer.Ordinal);
    private readonly List<Pending> _pending = new();
    private readonly List<Category> _categories = new();
    private readonly Dictionary<uint, byte> _active = new();
    private readonly Dictionary<Pet, uint> _left = new();
    /// <summary>本回合新获得的状态：判断“回合开始时已混乱”时不能把本回合先手刚施加的混乱算进去。</summary>
    private readonly HashSet<(Pet Pet, byte Id)> _statusAdded = new();
    /// <summary>3641：本次固伤≥200走额外3回合的失效回合；追加段不能按「固伤<200」再施加一次抓瞎。</summary>
    private readonly Dictionary<Pet, uint> _solidExtraUntil = new();
    private uint _round;
    private bool _interrupted;
    private int _weather;
    private readonly Dictionary<Pet, int> _weatherBeforeEntropy = new();
    private readonly Dictionary<Pet, uint> _frostMirrorThrough = new();
    private uint _frostObservedSince;

    public SkillBlindMechanics(CombatModel model) { _model = model; _store = new(model); }
    internal int? RemainingImplicitSegments(uint sourceUin, byte sourceIndex, uint skill, uint round)
    {
        var key = (new Pet(sourceUin, sourceIndex), skill);
        if (!_implicitStarts.ContainsKey(key) || !_implicitSegments.TryGetValue(key, out var segment)
            || segment.Round != round || segment.Phase <= 0 || !_implicitLengths.TryGetValue(key, out int length)) return null;
        return Math.Max(0, length - segment.Phase);
    }
    public void Reset()
    {
        _store.Reset(); _before.Clear(); _recent.Clear(); _previous.Clear(); _damaged.Clear(); _chains.Clear(); _choices.Clear();
        _actors.Clear(); _effects.Clear(); _blocks.Clear(); _fieldUpdates.Clear(); _effectUpdates.Clear(); _pending.Clear(); _categories.Clear();
        _active.Clear(); _left.Clear(); _round = 0; _weather = 0; _interrupted = false;
        _weatherBeforeEntropy.Clear();
        _frostMirrorThrough.Clear(); _frostObservedSince = 0;
        _implicitSegments.Clear(); _implicitStarts.Clear(); _implicitLengths.Clear(); _implicitReadouts.Clear(); _implicitUses.Clear();
        _implicitTargets.Clear();
        _consumedCarries.Clear();
        _statusAdded.Clear(); _solidExtraUntil.Clear();
        _foldedSettlements.Clear();
    }
    private SpiritState? Find(uint uid, byte index) => uid == _model.MyUin
        ? BattleState.Find(_model.MySpirits, index) : uid == _model.RivalUin
        ? BattleState.Find(_model.RivalSpirits, index) : null;
    private bool Known(uint uid) => uid != 0 && (uid == _model.MyUin || uid == _model.RivalUin);
    private static Shadow Snapshot(SpiritState sp)
    {
        var value = new Shadow { Hp = sp.Hp, MaxHp = sp.MaxHp, Shield = sp.Shield, Stages = (int[])sp.Stages.Clone() };
        foreach (var b in sp.Buffs) value.Statuses.Add(b.Id);
        return value;
    }
    private void Begin(uint round)
    {
        if (_frostObservedSince == 0 || round > _round + 1) _frostObservedSince = round;
        _round = round; _actors.Clear(); _choices.Clear(); _effects.Clear(); _blocks.Clear(); _pending.Clear();
        _implicitReadouts.Clear(); _implicitUses.Clear();
        _consumedCarries.Clear();
        _foldedSettlements.Clear();
        _fieldUpdates.Clear(); _effectUpdates.Clear();
        _previous.Clear();
        _statusAdded.Clear();
        foreach (var use in _recent) _previous.Add(use.Key, use.Value);
        _damaged.Clear();
        _before.Clear();
        foreach (var (uid, team) in new[] { (_model.MyUin, _model.MySpirits), (_model.RivalUin, _model.RivalSpirits) })
            foreach (var sp in team) _before[new(uid, (byte)sp.Index)] = Snapshot(sp);
        _active[_model.MyUin] = (byte)_model.MyActiveIndex;
        _active[_model.RivalUin] = (byte)_model.RivalActiveIndex;
        _weather = _model.State.WeatherEndRound > round ? _model.State.WeatherId : 0;
        _weatherBeforeEntropy.Clear();
    }
    private void Switch(uint uid, byte index, uint round, int order, CountFrame frame)
    {
        if (!Known(uid) || index is < 1 or > 6 || Find(uid, index) is not { Id: > 0 }) return;
        byte old = _active.GetValueOrDefault(uid);
        if (old != 0 && old != index)
        {
            _left[new(uid, old)] = Math.Max(_round, _model.Round) + 1;
            frame.At(order, changes => changes.AddRange(_store.OnSwitch(round, order, uid, old, index)));
            if (_before.TryGetValue(new(uid, old), out var leaving))
            {
                leaving.Shield = 0;
                leaving.Statuses.Remove(10); // 与CombatModel.OnSpiritLeave一致；换宠不清能力等级。
            }
            foreach (var key in _chains.Keys.Where(k => k.Pet.Uin == uid && k.Pet.Index == old).ToArray()) _chains.Remove(key);
            foreach (var key in _implicitSegments.Keys.Where(k => k.Pet.Uin == uid && k.Pet.Index == old).ToArray()) _implicitSegments.Remove(key);
            foreach (var key in _implicitStarts.Keys.Where(k => k.Pet.Uin == uid && k.Pet.Index == old).ToArray()) _implicitStarts.Remove(key);
            foreach (var key in _implicitLengths.Keys.Where(k => k.Pet.Uin == uid && k.Pet.Index == old).ToArray()) _implicitLengths.Remove(key);
            foreach (var key in _implicitTargets.Keys.Where(k => k.Pet.Uin == uid && k.Pet.Index == old
                || k.Skill == 2436 && _implicitTargets[k] == new Pet(uid, old)).ToArray())
            {
                _implicitTargets.Remove(key); _implicitStarts.Remove(key); _implicitLengths.Remove(key); _implicitSegments.Remove(key);
            }
        }
        _active[uid] = index;
        _left.Remove(new(uid, index));
    }
    public IReadOnlyList<SkillBlindChangedEvent> OnReplace(ReplaceSpirit change, uint round)
    {
        var notices = new CountFrame();
        if (!_active.ContainsKey(change.Id)) _active[change.Id] = change.OldIndex;
        Switch(change.Id, change.NewIndex, round, 0, notices);
        return notices.Finish();
    }

    /// <summary>在模型落整帧之前调用：条件读取每个攻击块之前的护盾/天气/速度，而非本技能的新状态。</summary>
    public IReadOnlyList<SkillBlindChangedEvent> ObserveRound(FightResult result, CombatCatalog? catalog, Action<string>? trace = null) =>
        PrepareRound(result, catalog, trace).Finish();

    internal CountFrame PrepareRound(FightResult result, CombatCatalog? catalog, Action<string>? trace,
        ControlledContinuationEvidence? control = null)
    {
        var changes = new CountFrame();
        if (result.Round < _model.Round || result.Round < _round) return changes;
        _foldedSettlements.Clear();
        // 新回合：先按失效回合重算回合型抓瞎（同一回合重复观察不会重复递减），再记录本回合前态。
        if (result.Round > _round) changes.At(0, output => output.AddRange(_store.AdvanceRound(result.Round)));
        if (_interrupted && result.Round == _round + 1)
        {
            foreach (var (key, chain) in _chains.ToArray())
                if (chain.Round + 1 == _round && chain.Phase < chain.Length)
                    _chains[key] = (_round, chain.Phase, chain.Length);
            foreach (var (key, segment) in _implicitSegments.ToArray())
                if (segment.Round + 1 == _round && segment.Phase < _implicitLengths.GetValueOrDefault(key)
                    && _implicitStarts.TryGetValue(key, out uint start))
                {
                    _implicitStarts[key] = start + 1;
                    _implicitSegments[key] = (_round, segment.Phase);
                }
        }
        if (result.Round != _round || _before.Count == 0) Begin(result.Round);
        _interrupted = result.ReportCutoff?.Interrupted == true;
        // 只预读本回合真实动作，不拿下一回合的技能填补当前未知选择。
        foreach (var a in result.Blocks.Select(b => b.Value).OfType<AttackResInfo>())
            if (Known(a.OffenseId) && a.SkillType is >= 1 and <= 4)
            {
                if (_choices.TryAdd(a.OffenseId, a)) continue;
                var first = _choices[a.OffenseId];
                bool firstExecuted = first.SkillId is 2436 or 3351 ? ImplicitPayload(first) : HasExecution(first);
                bool nowExecuted = a.SkillId is 2436 or 3351 ? ImplicitPayload(a) : HasExecution(a);
                if (SameAction(first, a) && !firstExecuted && nowExecuted) _choices[a.OffenseId] = a;
            }
        foreach (var p in _pending.ToArray())
            if (Apply(p, result.Round, 0, catalog, changes)) _pending.Remove(p);
        int order = 0;
        var damaged = _damaged;
        // 追加结算之前已确认的受伤证据也要保留；这里不借用最终HP反推伤害先后。
        foreach (var block in result.Blocks)
        {
            if (block.Value is BuffAffect buff)
            {
                ObserveBuff(buff, damaged);
                if (buff.Other is { } other) ObserveBuff(other, damaged);
                continue;
            }
            if (block.Value is not AttackResInfo a) continue;
            order++;
            if (!Known(a.OffenseId) || !_blocks.Add(JsonSerializer.Serialize(a))) continue;
            if (a.SkillType != CombatSession.SkillTypeChangeSpirit
                && _left.TryGetValue(new(a.OffenseId, a.OffenseIndex), out uint until)
                && until >= result.Round && _active.GetValueOrDefault(a.OffenseId) != a.OffenseIndex) continue;
            if (a.SkillType == CombatSession.SkillTypeChangeSpirit)
            {
                if (a.SkillId is >= 1 and <= 6) Switch(a.OffenseId, (byte)a.SkillId, result.Round, order, changes);
            }
            else Switch(a.OffenseId, a.OffenseIndex, result.Round, order, changes);
            if (Known(a.DefenseId) && !(_left.TryGetValue(new(a.DefenseId, a.DefenseIndex), out uint targetUntil)
                && targetUntil >= result.Round && _active.GetValueOrDefault(a.DefenseId) != a.DefenseIndex))
                Switch(a.DefenseId, a.DefenseIndex, result.Round, order, changes);
            bool formal = _choices.TryGetValue(a.OffenseId, out var chosen) && SameAction(chosen, a);
            var pet = new Pet(a.OffenseId, a.OffenseIndex);
            // 天气变化和技能效果可分包；保留刻法首次实际动作消息之前的场地。
            if (formal && a is { SkillType: 1, SkillId: 3677 } && (HasExecution(a) || a.Weather != 0))
                _weatherBeforeEntropy.TryAdd(pet, _weather);
            bool skill = a.SkillType == CombatSession.SkillTypeSkill && a.SkillId != 0 && Find(pet.Uin, pet.Index) is { Id: > 0 };
            // 没有affect且非miss的空技能头可能只是通知，不据点击/选择猜一次实际执行。
            bool executed = skill && formal && (a.SkillId is 2436 or 3351 ? ImplicitPayload(a) : HasExecution(a)) && _actors.Add(a.OffenseId);
            int phase = executed ? Phase(a, result.Round, catalog) : 0;
            bool implicitUse = a.SkillId is 2436 or 3351 && a.SkillType is 1 or 5
                && Find(pet.Uin, pet.Index) is { Id: > 0 } && _before.GetValueOrDefault(pet) is { Hp: > 0 }
                && (ImplicitPayload(a)
                    || a.SkillType == 5 && a.AttackAffects.Count == 0
                        && _implicitStarts.TryGetValue((pet, a.SkillId), out uint start)
                        && (a.SkillId != 2436 || _implicitTargets.GetValueOrDefault((pet, a.SkillId)) == new Pet(a.DefenseId, a.DefenseIndex))
                        && result.Round >= start && result.Round - start < (a.SkillId == 2436 ? 4u
                            : (uint)_implicitLengths.GetValueOrDefault((pet, a.SkillId), 3)));
            if (implicitUse) ObserveImplicitUse(a, pet, result.Round, order, executed, phase, changes, catalog, control);
            if (a.SkillId is not (0 or 2436 or 3351)
                && result.ReportCutoff?.AllowsCast(order, pet.Uin, pet.Index, a.SkillId) != false)
            {
                if (executed)
                    ScheduleUse(changes, result.Round, order, pet, a.SkillId, catalog, phase > 1 ? phase : 0);
                else if (a.SkillType is 1 or 5 && chosen?.SkillId != a.SkillId
                    && _before.GetValueOrDefault(pet) is { Hp: > 0 }
                    && (a.IsMiss || a.AttackAffects.Any(f => f.HpVar.HitTimes > 0
                        || f.BuffVars.Count > 0 || f.ImmunityVars.Count > 0 || f.ProVars != ZeroProps)))
                    ScheduleUse(changes, result.Round, order, pet, a.SkillId, catalog, UnknownCarryPhase);
            }
            bool flyingContinuation = a.SkillId == 2950 && a.SkillType is 1 or 5 && !a.IsMiss
                && a.AttackAffects.Count > 0 && IsPendingChain(pet, a.SkillId, result.Round);
            uint enemy = pet.Uin == _model.MyUin ? _model.RivalUin : _model.MyUin;
            var opponent = new Pet(enemy, _active.GetValueOrDefault(enemy));
            if (Find(pet.Uin, pet.Index)?.Id == FieldResourceMechanics.FrostDragon)
                ObserveFrostBlind(a, pet, opponent, skill && formal, result.Round, order, catalog, changes);
            // 3641：本次固伤≥200走「额外发动本技能3回合」分支，后续追加段只是续段，
            // 不能再按「固伤<200」重新施加抓瞎（本机未见3641追加段实测，保守跳过）。
            bool solidExtraSegment = a.SkillId == 3641
                && _solidExtraUntil.TryGetValue(pet, out uint solidUntil) && result.Round <= solidUntil;
            if (!solidExtraSegment && executed && a.SkillId == 3641 && phase == 1
                && FixedDamageTo(a, opponent) >= SolidBlindLimit)
                _solidExtraUntil[pet] = result.Round + (uint)SolidExtraRounds;
            if ((executed || flyingContinuation) && !solidExtraSegment && Rules.TryGetValue(a.SkillId, out var rule)
                && (!rule.FirstOnly || phase == 1) && _effects.Add((pet, a.SkillId)))
            {
                var target = opponent;
                bool waitForChoice = rule.Trigger == Trigger.TargetChange && CurrentSkill(target) == 0
                    && TriggerConfirmed(rule with { Trigger = Trigger.Hit }, a, pet, target, damaged, catalog);
                if (waitForChoice || TriggerConfirmed(rule, a, pet, target, damaged, catalog))
                {
                    var grant = new Pending(pet.Uin, pet.Index, a.SkillId, target.Uin, target.Index, rule);
                    bool applied = !waitForChoice && Apply(grant, result.Round, order, catalog, changes);
                    if (waitForChoice) _pending.Add(grant);
                    else if (applied) { }
                    else if (rule.Scope == Scope.Current)
                    {
                        // 回合型不晚一回合重试：那会把「本回合技能」错挂到下一回合的选择上。
                        if (rule.Rounds == 0) _pending.Add(grant);
                        else trace?.Invoke($"skill-blind no-target round={result.Round} source={a.SkillId} caster={pet.Index}");
                    }
                    else trace?.Invoke($"skill-blind no-target round={result.Round} source={a.SkillId} caster={pet.Index}");
                }
                else trace?.Invoke($"skill-blind not-confirmed round={result.Round} source={a.SkillId} caster={pet.Index}");
            }
            if (executed)
            {
                var use = new Use(result.Round, a.SkillId);
                _recent[pet] = use;
                // 龙皇只读上一回合的主动变化。续段仍可扣抓瞎，但不能作为这条施加条件。
                int castOrder = order;
                if (phase == 1 && catalog?.Skill(a.SkillId)?.DamageType == 3
                    && !_implicitReadouts.GetValueOrDefault(castOrder).Continuation
                    && result.ReportCutoff?.AllowsCast(castOrder, pet.Uin, pet.Index, a.SkillId) != false)
                    changes.At(castOrder, _ =>
                    {
                        if (!changes.ClassifiedHeads.Contains((castOrder, pet.Uin, pet.Index, a.SkillId)))
                            _recent[pet] = use with { ActiveChange = true };
                    });
            }
            if (result.ReportCutoff?.AllowsCast(order, pet.Uin, pet.Index, 2436) != false)
                ObserveFoldedEarth(a, result.Round, order, catalog, changes);
            ObserveAttack(a, damaged);
        }
        if (_interrupted)
            foreach (var (key, target) in _implicitTargets.ToArray())
                if (key.Skill == 2436 && _before.GetValueOrDefault(target) is { Hp: 0 })
                {
                    _implicitTargets.Remove(key); _implicitStarts.Remove(key);
                    _implicitLengths.Remove(key); _implicitSegments.Remove(key); _chains.Remove(key);
                }
        return changes;
    }

    private void ObserveImplicitUse(AttackResInfo a, Pet pet, uint round, int order, bool executed, int phase,
        CountFrame changes, CombatCatalog? catalog, ControlledContinuationEvidence? control)
    {
        var key = (pet, a.SkillId);
        bool continuation = !executed || phase > 1;
        int number = executed ? phase : 0;
        if (a.SkillId == 3351)
        {
            // 184628 R4 再次主动用刻笔，旧周期即使还剩一段，也从本次首段重数。
            // 同轮先收到续段再补正式头时，仅已配对的本次选招可以另开周期。
            bool mine = pet.Uin == _model.MyUin;
            bool sameRoundCarry = _implicitSegments.TryGetValue(key, out var seen) && seen.Round == round
                && _implicitStarts.GetValueOrDefault(key) != round;
            bool selected = mine && a.SkillType == 1 && _model.ContinuationActions.Matches(round, pet.Index, a.SkillId)
                && _implicitStarts.GetValueOrDefault(key) != round;
            bool controlledCarry = seen.Round + 1 == round && seen.Phase > 0
                && seen.Phase < _implicitLengths.GetValueOrDefault(key) && control?.BlocksSelection(a) == true
                && !a.AttackAffects.Any(f => f.IsPp && f.Id == pet.Uin && f.Index == pet.Index);
            continuation = a.IsMiss || !selected && (!executed || sameRoundCarry
                || controlledCarry
                || mine && _model.ContinuationActions.ConfirmedOtherSkill(round, pet.Index, a.SkillId));
            number = continuation ? 0 : 1;
        }
        if (continuation && _implicitSegments.TryGetValue(key, out var prior))
        {
            if (prior.Round == round) number = prior.Phase;
            else if (prior.Round + 1 == round && prior.Phase > 0
                && (a.SkillId != 3351 || prior.Phase < _implicitLengths.GetValueOrDefault(key))) number = prior.Phase + 1;
        }
        if (a.SkillId == 3351 && continuation && number == 0 && _implicitStarts.TryGetValue(key, out uint opened)
            && round >= opened && round - opened >= _implicitLengths[key])
            return;
        _implicitReadouts[order] = (pet.Uin, pet.Index, a.SkillId, number, continuation);
        // 同轮主段/type5/不同PP补帧只消费一次；无实际块、纯PP和空通知不消费。
        if (!continuation && (a.SkillId == 3351 || a.OtherDetreat == 65
            || Find(a.DefenseId, a.DefenseIndex)?.TalentDisplayMarks.Values.Any(m => m.Key == PermanentTargetMarkMechanics.LockIcon && m.Count is null) == true))
            _implicitStarts[key] = round;
        if (!continuation)
        {
            _implicitLengths[key] = a.SkillId == 2436 ? 4 : 3;
            _implicitTargets[key] = new(a.DefenseId, a.DefenseIndex);
        }
        _implicitSegments[key] = (round, number);
        if (_implicitUses.Add((pet, a.SkillId, _implicitStarts.GetValueOrDefault(key))))
        {
            ScheduleUse(changes, round, order, pet, a.SkillId, catalog);
        }
    }

    internal const int UnknownCarryPhase = -1;
    private static readonly SpiritProps ZeroProps = new(0, 0, 0, 0, 0, 0, 0, 0);

    private bool FirstCarry(Pet pet, uint skill, int phase)
    {
        if (phase == UnknownCarryPhase && _consumedCarries.Any(k => k.Pet == pet && k.Skill == skill)) return false;
        if (!_consumedCarries.Add((pet, skill, phase))) return false;
        // 已按无段号的实收头扣过，后来补齐段号只更新身份。
        return phase == UnknownCarryPhase || !_consumedCarries.Remove((pet, skill, UnknownCarryPhase));
    }

    private void ScheduleUse(CountFrame frame, uint round, int order, Pet pet, uint skill, CombatCatalog? cat, int phase = 0)
    {
        frame.At(order, output =>
        {
            // 同一攻击头若由专项规则确认是续段，交给其段号去重。
            if (frame.ClassifiedHeads.Contains((order, pet.Uin, pet.Index, skill))) return;
            if (phase != 0 && !FirstCarry(pet, skill, phase)) return;
            AssignCategories(pet, skill, round, order, cat, output);
            output.AddRange(_store.Consume(round, order, pet.Uin, pet.Index, skill));
        });
    }

    internal void ConfirmCarry(CountFrame frame, uint round, int order, uint owner, byte index, uint skill,
        int phase, CombatCatalog? cat, bool head = false, bool guardFallback = false)
    {
        // 天动与刻笔已有自己的执行证据、同轮重开和折叠回执去重。
        if (round != _round || skill is 0 or 2436 or 3351 || phase == 0 || !Known(owner)
            || Find(owner, index) is not { Id: > 0 }) return;
        var pet = new Pet(owner, index);
        if (!guardFallback) frame.Carries.Add((owner, index, skill));
        if (head) frame.ClassifiedHeads.Add((order, owner, index, skill));
        frame.At(order, output =>
        {
            // 防控和专项回执可能用不同起点编号。同轮的防控时钟只补缺，
            // 后续补包拿到专项段号时再关联到同一次执行。
            if (guardFallback && frame.Carries.Contains((owner, index, skill))) return;
            if (!FirstCarry(pet, skill, guardFallback ? UnknownCarryPhase : phase)) return;
            AssignCategories(pet, skill, round, order, cat, output);
            output.AddRange(_store.Consume(round, order, owner, index, skill));
        });
    }
    public SkillCastEvent WithImplicitReadout(SkillCastEvent cast)
    {
        if (cast.Round != _round) return cast;
        if (_implicitReadouts.TryGetValue(cast.Order, out var r) && r.Uin == cast.CasterUin
            && r.Index == cast.CasterIndex && r.Skill == cast.SkillId)
            return cast with { ImplicitPhase = r.Phase, ImplicitContinuation = r.Continuation };
        var pen = (new Pet(cast.CasterUin, cast.CasterIndex), 3351u);
        if (cast.SkillId == 3351 && cast.SkillType is 1 or 5 && _implicitStarts.TryGetValue(pen, out uint opened)
            && cast.Round >= opened && cast.Round - opened >= _implicitLengths[pen])
            return cast with { IsImplicitExpiry = true };
        if (cast.SkillId == 2436 && cast.SkillType == 5 && !cast.HasAffects && !cast.IsMiss
            && _implicitStarts.TryGetValue((new Pet(cast.CasterUin, cast.CasterIndex), 2436u), out uint start)
            && cast.Round >= start && cast.Round - start >= 4)
            return cast with { IsImplicitExpiry = true };
        return cast;
    }
    public bool HasImplicitUse(uint round, int order, AttackResInfo a) => round == _round
        && _implicitReadouts.TryGetValue(order, out var r) && r.Uin == a.OffenseId
        && r.Index == a.OffenseIndex && r.Skill == a.SkillId;
    public bool StartsImplicitCycle(uint round, int order, AttackResInfo a) => HasImplicitUse(round, order, a)
        && !_implicitReadouts[order].Continuation;
    internal int? FinalPenPhase(AttackResInfo a, int order) =>
        a.SkillId == 3351 && HasImplicitUse(_round, order, a) && _implicitReadouts[order] is { Continuation: true, Phase: > 0 } last
        && RemainingImplicitSegments(a.OffenseId, a.OffenseIndex, a.SkillId, _round) == 0 ? last.Phase : null;
    public IEnumerable<SkillCastEvent> FoldedSettlements(uint round, int order) =>
        _foldedSettlements.Where(s => s.Round == round && s.Order == order);
    private void ObserveFoldedEarth(AttackResInfo a, uint round, int order, CombatCatalog? catalog,
        CountFrame changes)
    {
        var pet = new Pet(a.OffenseId, a.OffenseIndex); var key = (pet, 2436u);
        // 123840实录R4~R6：本轮实际使用其他技能，65%持续值随该动作头回传，没有独立天动头。
        // 必须同时有已确认天动起点、有效四回合窗口、真实动作和当前65%证据，不能只按日历补段。
        if (a.SkillId == 2436 || a.SkillType is not (1 or 5) || a.OtherDetreat != 65 || !ImplicitPayload(a)
            || _before.GetValueOrDefault(pet) is not { Hp: > 0 } || !_implicitStarts.TryGetValue(key, out uint start)
            || _implicitTargets.GetValueOrDefault(key) != new Pet(a.DefenseId, a.DefenseIndex)
            || _active.GetValueOrDefault(a.DefenseId) != a.DefenseIndex
            || round <= start || round - start >= 4 || !_implicitUses.Add((pet, 2436u, start))) return;
        int phase = (int)(round - start) + 1;
        _implicitSegments[key] = (round, phase);
        ScheduleUse(changes, round, order, pet, 2436, catalog);
        _foldedSettlements.Add(new(round, order, a.OffenseId, a.OffenseType, a.OffenseIndex, 2436, 5,
            a.DefenseId, a.DefenseIndex, false, false, false, a.Weather, a.SuperformType)
            { ImplicitPhase = phase, ImplicitContinuation = true });
    }
    private uint CurrentSkill(Pet target)
    {
        return _choices.TryGetValue(target.Uin, out var a) && a.SkillType == CombatSession.SkillTypeSkill
            && a.OffenseIndex == target.Index && (a.SkillId is 2436 or 3351 ? ImplicitPayload(a) : HasExecution(a)) ? a.SkillId : 0;
    }
    private void ObserveFrostBlind(AttackResInfo a, Pet caster, Pet target, bool chosen, uint round, int order,
        CombatCatalog? catalog, CountFrame frame)
    {
        string? name = FieldResourceMechanics.FrostSkillName(catalog, a.SkillId);
        if (name == FieldResourceMechanics.FrostMirror && a.SkillType is 1 or 5 && !a.IsMiss && ImplicitPayload(a)
            && _frostMirrorThrough.GetValueOrDefault(caster) < round)
        {
            // 新版固定三段，后手不再扩段。
            _frostMirrorThrough[caster] = round + FieldResourceMechanics.FrostMirrorRounds - 1;
        }
        if (name != FieldResourceMechanics.FrostPeak || !chosen || a.IsMiss
            || _frostObservedSince != 1 && round - _frostObservedSince < FieldResourceMechanics.FrostMirrorRounds - 1
            || _frostMirrorThrough.GetValueOrDefault(caster) >= round
            || target.Uin != a.DefenseId || target.Index != a.DefenseIndex
            || !a.AttackAffects.Any(f => f.Id == target.Uin && f.Index == target.Index
                && f.HpVar is { HitTimes: > 0, HpV: < 0 })) return;

        uint affected = CurrentSkill(target);
        if (affected == 0 || !_effects.Add((caster, a.SkillId))) return;
        // “后续3次”从施加所在回合之后使用的次数算，本次已选中的技能不先扣。
        frame.At(int.MaxValue, changes => changes.AddRange(_store.Apply(round, order, caster.Uin,
            caster.Index, a.SkillId, target.Uin, target.Index, affected, 3)));
    }
    private static bool ImplicitPayload(AttackResInfo a) => a.IsMiss || a.AttackAffects.Any(f => f.HpVar.HitTimes > 0
        || !f.IsPp || f.HasAllHp || f.BuffVars.Count > 0 || f.ImmunityVars.Count > 0
        || f.ProVars != ZeroProps);
    private static bool HasExecution(AttackResInfo a) => a.IsMiss || a.AttackAffects.Count > 0;
    private static bool SameAction(AttackResInfo a, AttackResInfo b) => a.OffenseId == b.OffenseId
        && a.OffenseIndex == b.OffenseIndex && a.SkillType == b.SkillType && a.SkillId == b.SkillId;
    private bool Apply(Pending p, uint round, int order, CombatCatalog? catalog, CountFrame frame)
    {
        var target = new Pet(p.TargetUin, p.TargetIndex);
        if (Find(target.Uin, target.Index) is not { Id: > 0 } sp) return false;
        if (p.Rule.Trigger == Trigger.TargetChange && catalog?.Skill(CurrentSkill(target))?.DamageType != 3) return false;
        uint id = p.Rule.Scope switch
        {
            Scope.Current => CurrentSkill(target),
            Scope.Previous => _previous.TryGetValue(target, out var last) && last.Round + 1 == round ? last.Skill : 0,
            Scope.Recent => _recent.GetValueOrDefault(target).Skill,
            Scope.RecentOrPrevious => RecentOrPreviousSkill(target, round),
            _ => 0,
        };
        if (p.Rule.Scope == Scope.Changes)
        {
            var knownSkills = sp.SkillIds.Select(x => (uint)x).Append(CurrentSkill(target)).Distinct().ToArray();
            frame.At(order, changes =>
            {
                _categories.RemoveAll(c => c.Grant.SourceUin == p.SourceUin && c.Grant.SourceIndex == p.SourceIndex
                    && c.Grant.SourceSkill == p.SourceSkill && c.Grant.TargetUin == p.TargetUin && c.Grant.TargetIndex == p.TargetIndex);
                var category = new Category { Grant = p }; _categories.Add(category);
                foreach (uint known in knownSkills) AssignCategory(category, known, round, order, catalog, changes);
            });
            return true;
        }
        if (id == 0) return false;
        if (p.Rule.Rounds > 0)
        {
            frame.At(order, changes => changes.AddRange(_store.ApplyRounds(round, order, p.SourceUin, p.SourceIndex, p.SourceSkill,
                target.Uin, target.Index, id, p.Rule.Rounds)));
            return true;
        }
        frame.At(order, changes => changes.AddRange(_store.Apply(round, order, p.SourceUin, p.SourceIndex, p.SourceSkill,
            target.Uin, target.Index, id, p.Rule.Uses, replaceSource: p.SourceSkill == 2894)));
        return true;
    }
    private void AssignCategories(Pet pet, uint id, uint round, int order, CombatCatalog? cat, List<SkillBlindChangedEvent> changes)
    {
        foreach (var c in _categories)
            if (c.Grant.TargetUin == pet.Uin && c.Grant.TargetIndex == pet.Index) AssignCategory(c, id, round, order, cat, changes);
    }
    private void AssignCategory(Category category, uint id, uint round, int order, CombatCatalog? cat, List<SkillBlindChangedEvent> changes)
    {
        var p = category.Grant;
        if (id == 0 || cat?.Skill(id) is not { DamageType: 3 }
            || p.SourceSkill == 2684 && SkillBlindAccuracy.IgnoresBlind(id) || !category.Assigned.Add(id)) return;
        changes.AddRange(_store.Apply(round, order, p.SourceUin, p.SourceIndex, p.SourceSkill,
            p.TargetUin, p.TargetIndex, id, p.Rule.Uses));
    }
    private bool TriggerConfirmed(Rule rule, AttackResInfo a, Pet caster, Pet target, HashSet<Pet> damaged, CombatCatalog? cat)
    {
        if (!_before.TryGetValue(caster, out var source) || !_before.TryGetValue(target, out var foe)) return false;
        if (rule.BossLimited && !Tianji.Core.Behavior.RecordPolicy.IsPlayer(_model.CombatType, _model.RivalUin)) return false;
        // 2999原文「威力非必中，效果必中」：miss 仍建立抓瞎；其余规则都要求本块命中。
        if (a.IsMiss && rule.Trigger != Trigger.Effect) return false;
        bool Immune(byte status) => a.AttackAffects.Any(af => af.Id == target.Uin && af.Index == target.Index
            && af.ImmunityVars.Any(im => im.TypeId == status));
        bool Failed(byte status) => Immune(status) || foe.Statuses.Contains(status);
        return rule.Trigger switch
        {
            Trigger.Hit or Trigger.Effect => true,
            Trigger.FreezeImmune => Immune(4),
            Trigger.ConfuseFailed => a.SkillId == 2573 ? ConfusionFailed(a, target, foe) : Immune(11),
            Trigger.SolidBelow => FixedDamageTo(a, target) is > 0 and < SolidBlindLimit,
            Trigger.Damaged => damaged.Contains(caster),
            Trigger.TargetChange => cat?.Skill(CurrentSkill(target))?.DamageType == 3,
            Trigger.PreviousChange => _previous.TryGetValue(caster, out var old) && old.Round + 1 == _round && old.ActiveChange,
            Trigger.SpeedSix => source.Stages[4] == 6 && Failed(11),
            Trigger.ShieldBefore => source.Shield > 0 && foe.MaxHp > 0 && foe.Hp > 100 + 50 * Math.Max(0, source.Stages.Max()),
            // weathers.json：21 为锁定无天气，100 为清空，25 为空项。
            Trigger.WeatherBefore => _weatherBeforeEntropy.GetValueOrDefault(caster) is >= 1 and <= 20 or >= 22 and <= 24,
            Trigger.HailBefore => _weather != 0 && cat?.Weather(_weather)?.Tooltip.Contains("冰雹", StringComparison.Ordinal) == true,
            Trigger.IceBench => cat?.Skill(a.SkillId) is { } ice && (caster.Uin == _model.MyUin ? _model.MySpirits : _model.RivalSpirits)
                .Any(sp => sp.Index != caster.Index && _before.TryGetValue(new(caster.Uin, (byte)sp.Index), out var bench)
                    && bench.Hp > 0 && cat.Spirit(sp.Id)?.Features.Contains(ice.Property) == true),
            _ => false,
        };
    }
    /// <summary>
    /// 2573重明万方「混乱失败」：本块明确 ADD 混乱算成功（不挂抓瞎）；免疫回执或目标头部免疫掩码算失败。
    /// 满免疫/单项免疫有时只回传攻击头掩码（VideoCombatProcessConverter.setImbuffByIndex：bit15=全异常、
    /// bit(7-1)=混乱），没有逐项 ImmunityVars 也要认。目标回合开始前已混乱时按失败（保留原实现意图，
    /// 但排除本回合内新施加的混乱，避免先后手之间串味；该分支无实录确认，待实测）。
    /// </summary>
    private bool ConfusionFailed(AttackResInfo a, Pet target, Shadow foe)
    {
        var affects = a.AttackAffects.Where(f => f.Id == target.Uin && f.Index == target.Index).ToArray();
        if (affects.Any(f => f.BuffVars.Any(b => b.Id == 7 && b.BuffType == 1))) return false;
        if (affects.Any(f => f.ImmunityVars.Any(i => i.TypeId == 7))) return true;
        if (a.DefenseId == target.Uin && a.DefenseIndex == target.Index
            && (a.OtherImbuff & (0x8000 | (1 << 6))) != 0) return true;
        return foe.Statuses.Contains(7) && !_statusAdded.Contains((target, 7));
    }
    /// <summary>本次攻击块对目标造成的伤害合计（固伤读取：对目标生效的 HpVar.HpV 负值求和）。</summary>
    private static int FixedDamageTo(AttackResInfo a, Pet target) => a.AttackAffects
        .Where(f => f.Id == target.Uin && f.Index == target.Index && f.HpVar.HpV < 0)
        .Sum(f => -(int)f.HpVar.HpV);
    /// <summary>2332「最近使用的技能」：对方本回合已行动取本回合技能，否则取上回合主动使用的技能。</summary>
    private uint RecentOrPreviousSkill(Pet target, uint round) =>
        _recent.TryGetValue(target, out var current) && current.Round == round && current.Skill != 0 ? current.Skill
        : _previous.TryGetValue(target, out var previous) && previous.Round + 1 == round ? previous.Skill : 0;
    private bool IsPendingChain(Pet pet, uint skill, uint round) => _chains.TryGetValue((pet, skill), out var c)
        && c.Round + 1 == round && c.Phase < c.Length;
    private int Phase(AttackResInfo a, uint round, CombatCatalog? cat)
    {
        var pet = new Pet(a.OffenseId, a.OffenseIndex); var key = (pet, a.SkillId);
        if (_chains.TryGetValue(key, out var previous) && previous.Round + 1 == round && previous.Phase < previous.Length)
        {
            _chains[key] = (round, previous.Phase + 1, previous.Length); return previous.Phase + 1;
        }
        foreach (var old in _chains.Keys.Where(k => k.Pet == pet).ToArray()) _chains.Remove(old);
        int length = a.SkillId switch
        {
            // 2332红镜灼炎原文「连续3回合发动技能」：显式给3段，追加段不再被当成新的主动施加。
            3351 => 1, // 刻笔的实际段数由首段净化及本轮主动选招单独判定。
            2434 => 4, 2332 or 3491 or 3911 or 1912 or 3089 => 3,
            2639 or 3927 => 2, 2950 => a.IsMiss ? 2 : 1,
            3268 => Math.Clamp(2 + (a.OffenseId == _model.MyUin ? _model.RivalSpirits : _model.MySpirits).Sum(sp => sp.GangB), 2, 5),
            _ => FixedLength(cat?.Skill(a.SkillId)?.Description),
        };
        if (length > 1) _chains[key] = (round, 1, length);
        return 1;
    }
    private static int FixedLength(string? description)
    {
        if (string.IsNullOrEmpty(description)) return 1;
        // “连续N回合扣精力/提升威力”等增益可以主动重开（如诸神泣血），不是一次自动续段。
        var match = Regex.Match(description, @"(?:连续([2-9二三四五六七八九])回合发动|连续发动(?:本?技能)?([2-9二三四五六七八九])回合)");
        if (!match.Success) return 1;
        char c = (match.Groups[1].Success ? match.Groups[1] : match.Groups[2]).Value[0];
        return char.IsAsciiDigit(c) ? c - '0' : "〇一二三四五六七八九".IndexOf(c);
    }
    private void ObserveBuff(BuffAffect buff, HashSet<Pet> damaged)
    {
        if (!_effectUpdates.Add(JsonSerializer.Serialize(new { Kind = "buff", buff.Id, buff.Index, buff.BuffId,
            buff.HpVar, buff.ProVars, buff.IsRemove }))) return;
        var pet = new Pet(buff.Id, buff.Index);
        if (!_before.TryGetValue(pet, out var s)) return;
        ObserveHp(pet, s, buff.HpVar, damaged); ObserveStages(s, buff.ProVars);
        if (buff.IsRemove != 0) s.Statuses.Remove(buff.BuffId);
        else { s.Statuses.Add(buff.BuffId); _statusAdded.Add((pet, buff.BuffId)); }
    }
    private static void ObserveStages(Shadow s, SpiritProps p)
    {
        int[] values = { p.Pa, p.Pd, p.Ma, p.Md, p.Ve, p.Sp, p.Dp, p.Crit };
        for (int i = 0; i < values.Length; i++) s.Stages[i] = Math.Clamp(s.Stages[i] + values[i], i == 5 ? -12 : -6, 6);
    }
    private static void ObserveHp(Pet pet, Shadow s, HpVar hp, HashSet<Pet> damaged)
    {
        if (hp.HitTimes == 0 && hp.HpV == 0) return;
        if (hp.HpV < 0 || hp.HpLeft < s.Hp) damaged.Add(pet);
        s.Hp = hp.HpLeft;
    }
    private void ObserveAttack(AttackResInfo a, HashSet<Pet> damaged)
    {
        int appliedStatuses = 0, loweredStages = 0;
        if (_fieldUpdates.Add(JsonSerializer.Serialize(new { a.OffenseId, a.OffenseIndex, a.DefenseId, a.DefenseIndex,
            a.SkillType, a.SkillId, a.MyProxy, a.OtherProxy, a.Weather })))
        {
            bool validSwap = a.SkillType == CombatSession.SkillTypeChangeSpirit && a.SkillId is >= 1 and <= 6
                && Find(a.OffenseId, (byte)a.SkillId) is { Id: > 0 };
            if (!validSwap && _before.TryGetValue(new(a.OffenseId, a.OffenseIndex), out var source)) source.Shield = a.MyProxy;
            if (_before.TryGetValue(new(a.DefenseId, a.DefenseIndex), out var target)) target.Shield = a.OtherProxy;
            // 攻击头是本块结算后的天气；不得用它回溯判断本块前置条件。
            if (a.Weather != 0) _weather = a.Weather; // 0=不替换，与CombatModel.ApplyAttack一致。
        }
        foreach (var af in a.AttackAffects)
        {
            // 追加帧可重带同一动作，只多了PP信息。其HP/属性/异常增量不是一次新效果。
            // 不把PP放进此键，避免把速度4→5再次加成6，进而误触发飞烟垂幕。
            if (!_effectUpdates.Add(JsonSerializer.Serialize(new { a.OffenseId, a.OffenseIndex, a.SkillType,
                a.SkillId, af.Id, af.Index, af.HpVar, af.ProVars, af.HasAllHp, af.AllSpiritsHp, af.BuffVars }))) continue;
            var pet = new Pet(af.Id, af.Index);
            if (_before.TryGetValue(pet, out var s))
            {
                var pen = (pet, 3351u);
                bool penCast = a.SkillId == 3351 && pet == new Pet(a.OffenseId, a.OffenseIndex);
                bool laterEnemySkill = a.SkillType is 1 or 5 && a.OffenseId != pet.Uin && pet == new Pet(a.DefenseId, a.DefenseIndex);
                if ((penCast || laterEnemySkill) && _implicitStarts.TryGetValue(pen, out uint opening) && opening == _round
                    && _implicitLengths[pen] == 3 && PenPurified(af, s, penCast, ref appliedStatuses, ref loweredStages))
                    _implicitLengths[pen] = 4;
                ObserveHp(pet, s, af.HpVar, damaged); ObserveStages(s, af.ProVars);
                foreach (var b in af.BuffVars)
                {
                    if (b.BuffType == 2) s.Statuses.Remove(b.Id);
                    else if (b.BuffType == 1) { s.Statuses.Add(b.Id); _statusAdded.Add((pet, b.Id)); }
                }
            }
            if (!af.HasAllHp) continue;
            for (int i = 0; i < af.AllSpiritsHp.Count && i < 6; i++)
                if (_before.TryGetValue(new(af.Id, (byte)(i + 1)), out var bench))
                {
                    if (af.AllSpiritsHp[i] < bench.Hp) damaged.Add(new(af.Id, (byte)(i + 1)));
                    bench.Hp = af.AllSpiritsHp[i];
                }
        }
    }

    // 184405 R4：敌方后手的同一技能块先降物防、再复原。只在刻笔首回合核对这对回执。
    private static bool PenPurified(AttackAffect af, Shadow before, bool ownSkill, ref int appliedStatuses, ref int loweredStages)
    {
        foreach (var buff in af.BuffVars)
        {
            if (buff.Id is < 1 or > 13) continue;
            int bit = 1 << buff.Id;
            if (!ownSkill && buff.BuffType == 1) appliedStatuses |= bit;
            if (buff.BuffType == 2 && (ownSkill || (appliedStatuses & bit) != 0)) return true;
        }
        var p = af.ProVars;
        if (p == ZeroProps) return false;
        ReadOnlySpan<int> delta = [p.Pa, p.Pd, p.Ma, p.Md, p.Ve, p.Sp, p.Dp, p.Crit];
        for (int i = 0; i < delta.Length; i++)
        {
            if (!ownSkill && delta[i] < 0 && before.Stages[i] + delta[i] < 0) loweredStages |= 1 << i;
            if (before.Stages[i] < 0 && before.Stages[i] + delta[i] == 0
                && (ownSkill || (loweredStages & (1 << i)) != 0)) return true;
        }
        return false;
    }
}
