using System.Text.Json;
using C = Tianji.Core.Combat.TimedEffectBroadcastPolicy.Condition;

namespace Tianji.Core.Combat;

/// <summary>播报专用的来源窗口。逐块冻结，不写战斗模型、不补造动作或推进实际状态。</summary>
internal sealed class TimedEffectBroadcastTracker
{
    private const uint LeechSeed = 345;
    private const uint LeafFlurry = 1758;
    private const byte LeechStatus = 9;
    private readonly record struct Pet(uint Uin, byte Index);
    private sealed record SeedDrain(Pet Source, uint Start, uint Last, int? Count);
    private sealed record Cycle(uint Start, Pet Target, TimedEffectBroadcastPolicy.Window[] Windows,
        byte TargetHealingRate = 0, int Triggers = 0, uint LastTrigger = 0, int FlamePercent = 0, uint FlameRecast = 0,
        uint TargetSkill = 0, bool WeaknessRetained = false, uint ThoughtLimitStart = 0, uint ThoughtNumberedThrough = 0,
        int Phases = 0, uint Paused = 0)
    {
        internal uint OpenedAt => Start - Paused;
    }
    private readonly record struct Readout(int Phase, bool Carry, bool Suppress = false,
        BroadcastContinuationKind Kind = BroadcastContinuationKind.ImplicitSettlement, bool RecastAfterCarry = false);
    private sealed class Shadow
    {
        internal int Hp;
        internal byte? HealingRate;
        internal byte? StageLock;
        internal bool ExtraPp;
        internal bool EmptyPpAtRoundStart;
        internal int[] Stages = [];
        internal byte[] Pps = [];
        internal byte[] PreviousRoundPps = [];
        internal (uint Round, byte[] Pps) MirageSettlement;
    }
    private readonly Dictionary<(Pet, uint), Cycle> _cycles = new();
    // 只用于 WithReadout 的同名结算。与影响动作识别的 _readouts 独立。
    private readonly Dictionary<(Pet Source, uint Skill), (Pet Target, uint Start)> _namedStarts = new();
    private readonly Dictionary<(string Signature, int Occurrence), int> _namedNumbers = new();
    private readonly Dictionary<(int Order, Pet Source, uint Skill), int> _namedDisplay = new();
    private readonly HashSet<(Pet Source, uint Skill)> _namedDisplayed = new();
    private readonly record struct DueInduction(Pet Target, uint TargetSkill, int Phase, bool HasReceipt = false, int? EndOrder = null);
    private readonly Dictionary<(Pet Source, uint Skill), DueInduction> _dueInductions = new();
    private readonly Dictionary<Pet, (uint Skill, int Sequence)> _primarySkills = new();
    private readonly Dictionary<(Pet, uint Skill), uint> _lastPrimaryRound = new();
    internal bool IsPrimarySkill(uint round, uint owner, byte index, uint skill) =>
        round == _round && _primarySkills.TryGetValue(new(owner, index), out var primary) && primary.Skill == skill;
    internal bool HasPrimarySkill(uint round, uint owner, byte index) =>
        round == _round && _primarySkills.ContainsKey(new(owner, index));
    // 同招重开只重置播报编号。连段、防控时长及实际触发条件各用自己的记录。
    internal int SettlementNumber(uint round, uint owner, byte index, uint skill, int phase)
    {
        // 砚海的防控按新目标起算；双抗按本次施法起算。两者的来源已经分别给出编号。
        if (skill == MorpheusMechanics.Sea || phase <= 0 || !_lastPrimaryRound.TryGetValue((new(owner, index), skill), out uint start) || round <= start)
            return phase;
        return (int)Math.Min((uint)phase, round - start);
    }
    private readonly Dictionary<Pet, int> _primaryOrders = new();
    private readonly Dictionary<(Pet Source, uint Skill), ContinuationEffectNotice> _pendingCasterNotices = new();
    private int _inductionOrder;
    private static bool IsInduction(uint skill, Cycle? cycle) =>
        skill is 1757 or TimedEffectBroadcastPolicy.KaliArgument || skill == TimedEffectBroadcastPolicy.Coercion && cycle?.Phases == 1;
    private readonly HashSet<(Pet, uint)> _replacedGuards = new();
    private readonly HashSet<(Pet, uint)> _endedTargets = new(), _settledInRound = new();
    private readonly HashSet<(Pet, uint)> _weaknessTargetFainted = new();
    private ContinuationCutoff? _cutoff;
    private readonly Dictionary<Pet, Shadow> _pets = new();
    private readonly Dictionary<uint, byte> _field = new();
    private readonly Dictionary<Pet, uint> _retired = new();
    private readonly Dictionary<Pet, uint> _mazeStarts = new();
    private readonly Dictionary<Pet, uint> _magicDefenseAnchors = new();
    private readonly Dictionary<Pet, SeedDrain> _seedDrains = new();
    private readonly HashSet<Pet> _lightPending = new();
    private readonly HashSet<Pet> _lifesavingFollowups = new();
    private readonly Dictionary<Pet, AttackResInfo> _leafReceipts = new();
    private readonly HashSet<Pet> _transformed = new(), _hurtSuperEffective = new();
    private readonly HashSet<Pet> _damaged = new();
    private readonly Dictionary<Pet, uint> _recent = new(), _previous = new();
    private readonly Dictionary<uint, (Pet Pet, uint Skill)> _actors = new();
    private readonly HashSet<(Pet, uint)> _activeStarts = new();
    // 打嗝震抓到一次变化招后，这只宠物本局再用都免控两回合，换下也保留资格。
    private readonly HashSet<Pet> _upgradedBelch = new();
    private int BelchTurns(Pet source) => _upgradedBelch.Contains(source) ? 2 : 1;
    private readonly Dictionary<(int, Pet, uint), Readout> _readouts = new();
    private readonly Dictionary<AttackResInfo, (int Percent, uint Start)> _flameReductions = new();
    private readonly Dictionary<(string, int), Readout> _frozen = new();
    private readonly HashSet<(string, int)> _applied = new();
    private readonly HashSet<(string, int)> _effectUpdates = new(), _buffUpdates = new();
    private readonly Dictionary<Pet, (int Order, ushort Immunity, byte Negative)> _guardEvidence = new();
    private readonly Dictionary<Pet, (int Order, ushort Immunity, byte Negative)> _incomingGuardEvidence = new();
    private readonly List<ContinuationEffectNotice> _notices = new();
    private uint _round;
    private int _weather;
    private bool _complete;

    internal void Reset()
    {
        _endedTargets.Clear(); _weaknessTargetFainted.Clear(); _settledInRound.Clear(); _cutoff = null;
        _leafReceipts.Clear();
        _cycles.Clear(); _replacedGuards.Clear(); _pets.Clear(); _field.Clear(); _retired.Clear(); _transformed.Clear();
        _namedStarts.Clear(); _namedNumbers.Clear(); _namedDisplay.Clear(); _namedDisplayed.Clear();
        _hurtSuperEffective.Clear(); _damaged.Clear(); _recent.Clear(); _previous.Clear(); _actors.Clear(); _activeStarts.Clear();
        _upgradedBelch.Clear();
        _mazeStarts.Clear(); _magicDefenseAnchors.Clear();
        _seedDrains.Clear();
        _dueInductions.Clear(); _primarySkills.Clear(); _primaryOrders.Clear(); _lastPrimaryRound.Clear();
        _pendingCasterNotices.Clear();
        _lightPending.Clear();
        _lifesavingFollowups.Clear();
        _readouts.Clear(); _frozen.Clear(); _applied.Clear(); _effectUpdates.Clear(); _buffUpdates.Clear();
        _flameReductions.Clear();
        _guardEvidence.Clear(); _incomingGuardEvidence.Clear(); _notices.Clear();
        _round = 0; _weather = 0; _complete = false;
    }
    internal void Replace(ReplaceSpirit change, BattleState state)
    {
        int active = change.Id == state.MyUin ? state.MyActiveIndex : change.Id == state.RivalUin ? state.RivalActiveIndex : 0;
        if (active == change.NewIndex) Enter(new(change.Id, change.NewIndex), state.Round + 1);
    }
    private bool Present(Pet p) => _field.GetValueOrDefault(p.Uin) == p.Index && _pets.GetValueOrDefault(p)?.Hp > 0;
    private void Enter(Pet p, uint round)
    {
        if (!_pets.ContainsKey(p) || _field.GetValueOrDefault(p.Uin) == p.Index) return;
        var old = new Pet(p.Uin, _field.GetValueOrDefault(p.Uin));
        EndNamedReceipts(old);
        _retired[old] = _round; _field[p.Uin] = p.Index; _retired.Remove(p);
        if (_pets.TryGetValue(old, out var leavingShadow)) leavingShadow.MirageSettlement = default;
        _mazeStarts.Remove(old);
        _magicDefenseAnchors.Remove(old);
        ClearSeedSource(old);
        ClearInductions(old);
        _lightPending.Remove(old);
        _leafReceipts.Remove(old);
        _replacedGuards.RemoveWhere(k => k.Item1 == old);
        foreach (var key in _cycles.Keys.ToArray())
        {
            var cycle = _cycles[key];
            if (key.Item1 == old)
            {
                // 实收184327 R22→R41：暴走返场仍带本招，但场下不补隐式编号。
                if (key.Item2 == A101GuardMechanics.Skill) continue;
                if (key.Item2 == TimedEffectBroadcastPolicy.FireWeakness && (cycle.WeaknessRetained || round <= cycle.Start + 1)
                    || key.Item2 == TimedEffectBroadcastPolicy.ShirleyFog && cycle.Windows.Any(w => w.Effect == "weakness")
                       && (cycle.WeaknessRetained || round <= cycle.Start + 3))
                    _cycles[key] = cycle with { WeaknessRetained = true };
                else _cycles.Remove(key);
            }
            else if (cycle.Target == old) EndTargetWindows(key, cycle);
        }
    }
    private void EndTargetWindows((Pet, uint) key, Cycle cycle, bool fainted = false)
    {
        if (key.Item2 == TimedEffectBroadcastPolicy.Coercion && cycle.Phases == 1)
        {
            _cycles.Remove(key);
            return;
        }
        if (!cycle.Windows.Any(w => w.TargetBound)) return;
        _endedTargets.Add(key);
        if (fainted && cycle.Windows.Any(w => w.TargetBound && w.Effect.StartsWith("weakness", StringComparison.Ordinal)))
        {
            _weaknessTargetFainted.Add(key);
            if (!cycle.Windows.Any(w => w.Effect == "self-weakness"))
            {
                _cycles.Remove(key);
                return;
            }
        }
        var kept = cycle.Windows.Where(w => !w.TargetBound).ToArray();
        if (kept.Length == 0) _cycles.Remove(key);
        else _cycles[key] = cycle with { Windows = kept };
    }
    private static bool ShirleyWeakness(Cycle cycle) => cycle.Windows.Any(w => w.Trigger == C.ShirleyFogWeakness);

    private void Health(Pet p, int hp, int? afterDamageOrder = null, int? receiptOrder = null,
        object? receipt = null, bool team = false)
    {
        if (!_pets.TryGetValue(p, out var shadow)) return;
        if (hp == 0 && receipt is not null && _cutoff?.Recovered(receipt, p.Index, team) == true) return;
        // 195721 R12：折锐主动头内火王实收致死伤害。先记录同次在场的虚弱收尾，再清除窗口。
        const uint fireWeakness = TimedEffectBroadcastPolicy.FireWeakness;
        if (hp == 0 && afterDamageOrder is int order && Present(p)
            && _cycles.TryGetValue((p, fireWeakness), out var weakness) && !weakness.WeaknessRetained
            && _round - weakness.Start <= weakness.Windows[0].Turns && Present(weakness.Target))
            _notices.Add(new(_round, order, p.Uin, p.Index, fireWeakness, 1, OnDeath: true));
        const uint fog = TimedEffectBroadcastPolicy.ShirleyFog;
        if (hp == 0 && receiptOrder is int at && Present(p)
            && _cycles.TryGetValue((p, fog), out var pending) && ShirleyWeakness(pending)
            && !pending.WeaknessRetained && _round - pending.Start <= pending.Windows[0].Turns && Present(pending.Target))
            _notices.Add(new(_round, at, p.Uin, p.Index, fog, 0, OnDeath: true));
        shadow.Hp = hp;
        if (hp != 0) return;
        shadow.MirageSettlement = default;
        EndNamedReceipts(p);
        _mazeStarts.Remove(p);
        _magicDefenseAnchors.Remove(p);
        ClearSeedSource(p);
        ClearInductions(p);
        _lightPending.Remove(p);
        _leafReceipts.Remove(p);
        foreach (var key in _cycles.Keys.ToArray())
        {
            var cycle = _cycles[key];
            if (key.Item1 == p)
            {
                if (key.Item2 != fog || !cycle.WeaknessRetained) _cycles.Remove(key);
            }
            else if (cycle.Target == p)
            {
                if (receiptOrder is int lethalOrder && _round > cycle.Start && !cycle.WeaknessRetained
                    && (_cutoff?.BeforeLethalSlot(key.Item1.Uin, key.Item1.Index, key.Item2) == true
                        || _cutoff?.ActedBeforeFinalStatus(key.Item1.Uin, key.Item1.Index) == true))
                {
                    int phase = (int)(_round - cycle.Start);
                    if (cycle.Windows.Any(w => w.TargetBound && w.Effect.StartsWith("weakness", StringComparison.Ordinal)
                        && phase <= w.Turns))
                        _notices.Add(new(_round, lethalOrder, key.Item1.Uin, key.Item1.Index, key.Item2, phase));
                }
                EndTargetWindows(key, cycle, fainted: true);
            }
        }
    }
    private void Buff(BuffAffect b, int order)
    {
        if (b.HasHpReceipt())
            Health(new(b.Id, b.Index), b.HpVar.HpLeft, b.HpVar.HpV < 0 ? order : null, order, b);
        if (_pets.TryGetValue(new(b.Id, b.Index), out var sp)) Stages(sp, b.ProVars);
        if (b.Other is {} other) Buff(other, order);
    }

    private void ClearInductions(Pet pet)
    {
        foreach (var (key, due) in _dueInductions.ToArray())
            if (due.EndOrder is null && (key.Source == pet || due.Target == pet))
                _dueInductions[key] = due with { EndOrder = _inductionOrder };
    }

    internal void CompleteInductions(FightResult frame, BattleState state, IEnumerable<SkillCastEvent> casts,
        ContinuationMechanics? continuations = null)
    {
        if (frame.Round != _round) return;
        foreach (var cast in casts)
        {
            if (cast.SkillType != 1 || cast.SkillId == 0 || _cutoff?.AllowsCast(cast.Order, cast.CasterUin,
                cast.CasterIndex, cast.SkillId) == false) continue;
            var pet = new Pet(cast.CasterUin, cast.CasterIndex);
            if (_primarySkills.ContainsKey(pet)) continue;
            var phase = CarryPhase(cast, state, out bool suppressed);
            if (suppressed || phase > 0) continue;
            var team = pet.Uin == state.MyUin ? state.MySpirits : state.RivalSpirits;
            var guards = BattleState.Find(team, pet.Index)?.Guards;
            if (_readouts.TryGetValue((cast.Order, pet, cast.SkillId), out var head))
            {
                if (head.Carry && !RecastAfterSettlement(head, cast, guards)) continue;
            }
            else if (cast.ImplicitContinuation || cast.IsImplicitExpiry || cast.SuppressContinuationCast
                || TimedEffectBroadcastPolicy.IsUnnumberedSnapshot(cast) || cast.ImplicitPhase is null && guards?.Any(g =>
                    g.SkillId == cast.SkillId && g.ElapsedTurns > 0 && g.StartedAtRound > 0 && g.StartedAtRound < _round) == true) continue;
            _primarySkills[pet] = (cast.SkillId, _primarySkills.Count + 1);
            // 虚言的增威、鸿篇的自身锁强都要重新触发，才从本次主动施放重新编号。
            if (cast.SkillId is not (LieMarkMechanics.Words or TimedEffectBroadcastPolicy.Hongpian)
                || !_cycles.TryGetValue((pet, cast.SkillId), out var effectWindow) || effectWindow.Start == frame.Round)
                _lastPrimaryRound[(pet, cast.SkillId)] = frame.Round;
            _primaryOrders[pet] = cast.Order;
        }
        foreach (var (key, due) in _dueInductions.ToArray())
        {
            if (due.EndOrder.HasValue) _dueInductions.Remove(key);
            if (_settledInRound.Contains(key) || !_primarySkills.TryGetValue(due.Target, out var induced)
                || induced.Skill != due.TargetSkill && !due.HasReceipt) continue;
            // 再点同一招只算这次主动；没有独立旧回执时不能另补一次、再扣一次抓瞎。
            if (!due.HasReceipt && _primarySkills.GetValueOrDefault(key.Source).Skill == key.Skill) continue;
            int targetOrder = _primaryOrders.GetValueOrDefault(due.Target);
            if (due.EndOrder is int end && targetOrder > end) continue;
            if (!due.EndOrder.HasValue && frame.CombatResInfo is null && !_primarySkills.ContainsKey(key.Source)) continue;
            int ownOrder = _primaryOrders.GetValueOrDefault(key.Source);
            if (due.EndOrder is int last && ownOrder > last) ownOrder = 0;
            var notice = new ContinuationEffectNotice(_round, Math.Max(targetOrder, ownOrder), key.Source.Uin, key.Source.Index, key.Skill, due.Phase)
                { FollowsTrigger = targetOrder > ownOrder };
            if (_cutoff?.AllowsNotice(notice) == false) continue;
            _notices.Add(notice);
            _settledInRound.Add(key);
            if (key.Skill == TimedEffectBroadcastPolicy.KaliArgument && due.TargetSkill == ContinuationMechanics.Requiem
                && induced.Skill == due.TargetSkill)
                continuations?.ConfirmInducedRequiem(_round, due.Target.Uin, due.Target.Index);
        }
        _inductionOrder = 0;
    }

    private void ClearSeedSource(Pet pet)
    {
        if (_seedDrains.Count == 0) return;
        _seedDrains.Remove(pet);
        foreach (var target in _seedDrains.Where(pair => pair.Value.Source == pet).Select(pair => pair.Key).ToArray())
            _seedDrains.Remove(target);
    }

    private void ObserveSeedDrain(BuffAffect buff, int order, CombatModel model)
    {
        if (buff.BuffId != LeechStatus || _seedDrains.Count == 0) return;
        var target = new Pet(buff.Id, buff.Index);
        if (!_seedDrains.TryGetValue(target, out var seed)) return;
        if (buff.IsRemove != 0 || _round - seed.Start >= 8)
        {
            _seedDrains.Remove(target);
            return;
        }
        if (_round == seed.Last || !Present(target) || !Present(seed.Source)
            || buff.HpVar is not { HitTimes: 1, HpV: < 0 }
            || buff.Other is not { BuffId: LeechStatus, HpVar: { HitTimes: 1, HpV: > 0 } } recovery
            || recovery.Id != seed.Source.Uin || recovery.Index != seed.Source.Index) return;
        var body = BattleState.Find(target.Uin == model.MyUin ? model.MySpirits : model.RivalSpirits, target.Index);
        if (body is null || -buff.HpVar.HpV != body.MaxHp / 8 || recovery.HpVar.HpV != -buff.HpVar.HpV) return;
        // 133452 R28、133753 R3：异常块自己给出扣血和等额回精。先播该笔结算，再处理其中的阵亡。
        int? phase = seed.Last + 1 == _round ? seed.Count + 1 : null;
        _seedDrains[target] = seed with { Last = _round, Count = phase };
        _notices.Add(new(_round, order, seed.Source.Uin, seed.Source.Index, LeechSeed, phase ?? 0,
            Kind: BroadcastContinuationKind.ConditionalSettlement) { ReceiptBuff = buff });
    }
    private static void Stages(Shadow sp, SpiritProps props)
    {
        int[] delta = [props.Pa, props.Pd, props.Ma, props.Md, props.Ve, props.Sp, props.Dp, props.Crit];
        for (int i = 0; i < 8; i++) sp.Stages[i] = Math.Clamp(sp.Stages[i] + delta[i], i == 5 ? -12 : -6, 6);
    }

    private static bool HasLifesavingRecovery(AttackResInfo attack, Pet target, int halfHp)
    {
        bool reducedToOne = false;
        foreach (var effect in attack.AttackAffects)
        {
            if (effect.Id != target.Uin || effect.Index != target.Index || effect.HpVar.HitTimes == 0) continue;
            if (reducedToOne && effect.HpVar.HpV == halfHp && effect.HpVar.HpLeft == 1 + halfHp) return true;
            reducedToOne = effect.HpVar is { HpV: < 0, HpLeft: 1 };
        }
        return false;
    }
    private bool PotionReducedHealing(Pet pet, byte current)
    {
        if (current == 0) return false;
        if (_pets.GetValueOrDefault(pet)?.HealingRate is not byte previous)
            return _complete && _round == 1 && _applied.Count == 1 && current == 10;
        int before = previous == 0 ? 100 : previous;
        return current < before && Math.Abs(10 * current - before) < 10;
    }

    private static bool HongpianResetOrCleanse(AttackResInfo a) => !a.IsMiss && a.AttackAffects.Any(f =>
        f.Id == a.OffenseId && f.Index == a.OffenseIndex && (f.ProVars.Dp == -1 || f.ProVars.Ve == -1
            || f.BuffVars.Any(b => b.BuffType == 2))
        || f.Id == a.DefenseId && f.Index == a.DefenseIndex && (f.ProVars.Pa != 0 || f.ProVars.Ma != 0));

    private bool Confirmed(TimedEffectBroadcastPolicy.Window w, AttackResInfo a, Pet p, Pet target, CombatModel model, CombatCatalog? cat,
        GuardFormulaObserver? guardFormula = null)
    {
        if (a.IsMiss && w.Trigger != C.Always && !w.MissApplies) return false;
        var sourceState = BattleState.Find(p.Uin == model.MyUin ? model.MySpirits : model.RivalSpirits, p.Index);
        var targetState = BattleState.Find(target.Uin == model.MyUin ? model.MySpirits : model.RivalSpirits, target.Index);
        var targetSpecies = targetState is null ? null : cat?.Spirit(targetState.Id);
        return w.Trigger switch
        {
            C.Hit or C.Always => a.SkillId != 2436 || a.OtherDetreat == 65
                || BattleState.Find(target.Uin == model.MyUin ? model.MySpirits : model.RivalSpirits, target.Index)?
                    .TalentDisplayMarks.Values.Any(m => m.Key == PermanentTargetMarkMechanics.LockIcon && m.Count is null) == true,
            C.FreezeImmune => HasFreezeImmuneReceipt(a, target),
            C.NegativeTarget => _pets.GetValueOrDefault(target)?.Stages.Any(v => v < 0) == true,
            C.MagicAboveTwo => _pets.GetValueOrDefault(p)?.Stages[2] > 2,
            C.Lightning => (a.Weather == 0 ? _weather : a.Weather) == 4,
            C.BloodMoon => (a.Weather == 0 ? _weather : a.Weather) == 13,
            C.LionStageLock => a.OtherIntensify == byte.MaxValue && (sourceState?.NextPiJiaUnconditional == true
                || BothLionNeighborsDefeated(a, model)),
            // 鸿篇可在已有锁强时重新生效。只有新置锁，或本招实际重置强化/净化，才开三轮。
            C.OwnStageLock => a.SkillType == 1 && a.MyIntensify == byte.MaxValue
                && (_pets.GetValueOrDefault(p)?.StageLock is < byte.MaxValue || HongpianResetOrCleanse(a)),
            C.Rose => sourceState?.Id == 2379 && _complete && !_transformed.Contains(p),
            C.PreviousPower => _previous.TryGetValue(target, out uint previous) && cat?.Skill(previous)?.DamageType is 1 or 2,
            C.SuperEffectiveHit => _hurtSuperEffective.Contains(p),
            C.ResistedPower => a.SkillType == 1 && target.Uin != p.Uin
                && a.AttackAffects.FirstOrDefault(f => f.Id == target.Uin && f.Index == target.Index
                    && !f.IsPp && f.HpVar.HitTimes > 0) is { HpVar.HpV: < 0, RestrainType: -2 or -3 },
            C.Rate70 => a.OtherDetreat == 70,
            C.NegativeImmune => a.OtherImdebuff == 1,
            C.AfterTargetAction => _actors.ContainsKey(target.Uin),
            C.GodTarget => targetSpecies?.Features.Any(AttrChart.IsGod) == true,
            C.OwnGuard => (a.MyImbuff & 32768) != 0,
            C.FearImmuneRefund => (a.OtherImbuff == 8191 || (a.OtherImbuff & 0x8080) != 0
                || a.AttackAffects.Any(f => f.Id == target.Uin && f.Index == target.Index
                    && f.ImmunityVars.Any(im => im.TypeId == 8)))
                && !a.AttackAffects.Any(f => f.Id == target.Uin && f.Index == target.Index
                    && f.BuffVars.Any(b => b is { Id: 8, BuffType: 1 })),
            C.OwnNegativeGuard => a.MyImdebuff == 1 && NoNegativeAfter(p, a),
            C.CharmedTargetReduction => a.OtherDetreat == 75
                || targetState is { Charmed: true, HealingRate: > 0 } && a.OtherDetreat > 0 && a.OtherDetreat < targetState.HealingRate,
            C.NoPriorDamageReduction => !_damaged.Contains(p) && a.OtherDetreat is > 0 and < 100,
            C.ExtraPp => a.OtherUsePp != 0 && _pets.GetValueOrDefault(target) is { ExtraPp: false }
                && (a.SkillId != TimedEffectBroadcastPolicy.ColdMelody || _weather == 17),
            C.PurpleBarrierExtraPp => guardFormula?.Resolve(p.Uin, p.Index, a.SkillId) == 0,
            // 202909 R8：实收重施时原目标仍带双损，重新计时不要求旗位从0变1。
            C.RhythmExtraPp => target.Uin != p.Uin && a is { IsHurt: true, OtherUsePp: not 0 },
            C.FirePowerBoost => sourceState is { Id: 2949 } && !sourceState.SkillIds.Contains((ushort)2690)
                && (sourceState.SkillIds.All(id => id != 0) || a.AttackAffects.Any(f => f.Id == p.Uin && f.Index == p.Index
                    && f.HpVar is { HitTimes: > 0, HpV: > 0 })),
            C.FirePpPair => a.MyUsePp != 0 && a.OtherUsePp != 0 && Present(target)
                && (_pets.GetValueOrDefault(p)?.ExtraPp != true || _pets.GetValueOrDefault(target)?.ExtraPp != true
                    || _weather == 0 && a.Weather == 0),
            C.FireWeakening => sourceState is { Id: 2949, RuinQi: > 0 } && target.Uin != p.Uin,
            C.A101Overdrive => sourceState is { Id: A101GuardMechanics.Species },
            C.ShirleyFogReduction => sourceState is { Id: A101GuardMechanics.Species } && Present(target)
                && _cycles.ContainsKey((p, A101GuardMechanics.Skill)) && HasA101Immunity(a.MyImbuff, a.MyImdebuff)
                && targetState is { MaxHp: > 0 } && HasShirleyFogDrain(a, target, targetState.MaxHp,
                    !Tianji.Core.Behavior.RecordPolicy.IsPlayer(model.CombatType, model.RivalUin) && target.Uin == model.RivalUin),
            C.ShirleyFogWeakness => _complete && sourceState is { Id: A101GuardMechanics.Species } && Present(target)
                && !_cycles.ContainsKey((p, A101GuardMechanics.Skill)) && !HasA101Immunity(a.MyImbuff, a.MyImdebuff)
                && ((a.OtherImbuff & (0x8000 | (1 << 12))) != 0
                    || a.AttackAffects.Any(f => f.Id == target.Uin && f.Index == target.Index
                        && f.ImmunityVars.Any(i => i.ImmunityType == 2 && i.TypeId == 13)))
                && a.AttackAffects.Any(f => f.Id == target.Uin && f.Index == target.Index
                    && f.HpVar is { HitTimes: > 0, HpV: < 0 })
                && !a.AttackAffects.Any(f => f.Id == target.Uin && f.Index == target.Index
                    && f.BuffVars.Any(b => b.Id == 13 && b.BuffType is 1 or 2)),
            C.DemonShieldDefense => TimedEffectBroadcastPolicy.HasDemonShieldDefenseChange(a, 3),
            C.DragonHorseOpening => a is { Weather: 10, SkillBgFlag: 6 } && (a.MyImbuff & 0x8000) != 0
                && a.AttackAffects.Any(f => f.Id == p.Uin && f.Index == p.Index && f.HpVar is { HitTimes: > 0, HpV: > 0 }),
            C.DawnFlowOpening => TimedEffectBroadcastPolicy.IsDawnFlowOpening(a),
            C.KaliArgumentOpening => a is { SkillType: 1, IsMiss: false } && Present(target),
            C.ArmorShieldOpening => a.MyProxy > 0 && a.AttackAffects.Any(f => f.Id == p.Uin && f.HasAllHp
                && f.AllSpiritsHp.Take(6).Where((hp, i) => hp == 1 && i + 1 != p.Index
                    && _pets.GetValueOrDefault(new(p.Uin, (byte)(i + 1))) is { Hp: > 1 } bench
                    && (bench.Hp - 1) * 3 / 2 == a.MyProxy).Any()),
            // 101007 R1及204234 R63：束缚失败也可实收铁壁或自身回复，之后有独立的假面结算。
            C.PuppetMaskOpening => a is { Weather: 15, SkillBgFlag: 4 }
                || a.AttackAffects.Any(f => f.Id == p.Uin && f.Index == p.Index && f.HpVar is { HitTimes: > 0, HpV: > 0 }),
            C.LowerAfterRecovery => target.Uin != p.Uin && Present(target) && RecoveredBelowTarget(a, p, target, sourceState?.MaxHp ?? 0),
            C.LowerCurrentHp => target.Uin != p.Uin && Present(p) && Present(target) && _pets[p].Hp < _pets[target].Hp,
            C.PotionHealingReduction => PotionReducedHealing(w.TargetBound ? target : p, w.TargetBound ? a.OtherDetreat : a.MyDetreat),
            C.HealingDrops25 => _pets.GetValueOrDefault(target)?.HealingRate is byte before
                ? a.OtherDetreat > 0 && a.OtherDetreat < (before == 0 ? 100 : before)
                    && Math.Abs(4 * a.OtherDetreat - 3 * (before == 0 ? 100 : before)) <= 3
                // 182925 R1 首个动作前没有回复系数快照。完整开局、选招回执与暴晒同头，
                // 再加原目标实收75%，足以确认若木开窗；中途缺系数不能按中性补。
                : _complete && _round == 1 && _applied.Count == 1
                    && p.Uin == model.MyUin && Present(target) && a is { SkillType: 1, OtherDetreat: 75 }
                    && model.ContinuationActions.Matches(_round, p.Index, a.SkillId)
                    && TimedEffectBroadcastPolicy.HasPhoenixWeatherOpening(a),
            _ => false,
        };
    }

    private bool BothLionNeighborsDefeated(AttackResInfo action, CombatModel model)
    {
        var team = model.State.SideOf(action.OffenseId);
        if (team is null) return false;
        var hp = action.AttackAffects.LastOrDefault(f => f.Id == action.OffenseId && f.HasAllHp)?.AllSpiritsHp;
        bool Dead(int slot) => BattleState.Find(team, slot) is { Id: > 0 } && (hp is not null && hp.Count >= slot
            ? hp[slot - 1] == 0 : _pets.GetValueOrDefault(new(action.OffenseId, (byte)slot))?.Hp == 0);
        return Dead(action.OffenseIndex - 1) && Dead(action.OffenseIndex + 1);
    }

    private bool HasDarkBenchDrain(AttackResInfo action)
    {
        if (action is not { SkillId: 2321, SkillType: 1, IsHurt: true, IsMiss: false }
            || action.OffenseId == action.DefenseId) return false;
        foreach (var effect in action.AttackAffects.Where(e => e.Id == action.DefenseId && e.HasAllHp))
        {
            int loss = 0;
            for (int i = 0; i < effect.AllSpiritsHp.Count; i++)
            {
                if (i + 1 == action.DefenseIndex) continue;
                if (!_pets.TryGetValue(new(effect.Id, (byte)(i + 1)), out var before))
                {
                    if (effect.AllSpiritsHp[i] != 0) return false;
                    continue;
                }
                loss += Math.Max(0, before.Hp - effect.AllSpiritsHp[i]);
            }
            if (loss > 0 && action.AttackAffects.Any(e => e.Id == action.OffenseId && e.Index == action.OffenseIndex
                && e.HpVar.HitTimes > 0 && e.HpVar.HpV == loss)) return true;
        }
        return false;
    }

    private bool RecoveredBelowTarget(AttackResInfo action, Pet source, Pet target, int maxHp)
    {
        int targetHp = _pets.GetValueOrDefault(target)?.Hp ?? 0;
        foreach (var affect in action.AttackAffects)
        {
            if (affect.Id == target.Uin)
            {
                if (affect.Index == target.Index && affect.HpVar.HitTimes > 0) targetHp = affect.HpVar.HpLeft;
                if (affect.HasAllHp && target.Index >= 1 && target.Index <= affect.AllSpiritsHp.Count)
                    targetHp = affect.AllSpiritsHp[target.Index - 1];
            }
            if (affect.Id != source.Uin || affect.Index != source.Index || affect.HpVar.HitTimes == 0) continue;
            var hp = affect.HpVar;
            if (hp.HpV > 0 || !action.IsMiss && hp.HpV == 0 && hp.HpLeft == maxHp && maxHp > 0)
                return hp.HpLeft < targetHp;
        }
        return false;
    }

    private bool ReversedNegativeStage(AttackResInfo action, Pet source)
    {
        if (action.SkillType != 5 || action.IsMiss || !_pets.TryGetValue(source, out var before)) return false;
        foreach (var effect in action.AttackAffects)
        {
            if (effect.Id != source.Uin || effect.Index != source.Index || effect.IsPp) continue;
            var props = effect.ProVars;
            int[] changes = [props.Pa, props.Pd, props.Ma, props.Md, props.Ve, props.Sp, props.Dp];
            for (int slot = 0; slot < changes.Length; slot++)
            {
                int stage = before.Stages[slot];
                if (stage < 0 && changes[slot] == Math.Min(6, -stage) - stage) return true;
            }
        }
        return false;
    }

    private static bool HasFreezeImmuneReceipt(AttackResInfo action, Pet target)
    {
        var effects = action.AttackAffects.Where(f => f.Id == target.Uin && f.Index == target.Index);
        bool explicitImmunity = effects.Any(f => f.ImmunityVars.Any(im => im.TypeId == 4));
        if (action.SkillId != TimedEffectBroadcastPolicy.SilverHeart) return explicitImmunity;
        if (effects.Any(f => f.BuffVars.Any(buff => buff is { Id: 4, BuffType: 1 }))) return false;
        // 204135 R7 的莫伊莱只在受术头回全异常/冰冻免疫，没有逐项免疫明细。
        return explicitImmunity || action.IsHurt && (action.OtherImbuff & (0x8000 | (1 << 3))) != 0;
    }

    private bool NoNegativeAfter(Pet p, AttackResInfo a)
    {
        if (!_pets.TryGetValue(p, out var shadow)) return false;
        var after = new Shadow { Stages = (int[])shadow.Stages.Clone() };
        foreach (var f in a.AttackAffects.Where(f => f.Id == p.Uin && f.Index == p.Index)) Stages(after, f.ProVars);
        return after.Stages.All(v => v >= 0);
    }
    private static bool GuardReceipt(TimedEffectBroadcastPolicy.Window w, AttackResInfo a) =>
        w.GuardReceipt && (w.Effect == "negative-immunity" ? a.MyImdebuff == 1 : (a.MyImbuff & 32768) != 0);

    private static bool HasA101Immunity(ushort immunity, byte negative) => (immunity & 0x8000) != 0 && negative != 0;

    private static bool IsA101Opening(AttackResInfo a) => a is
        { SkillId: A101GuardMechanics.Skill, SkillType: 1, IsMiss: false, SuperformType: 1 or 3 };

    private bool HasShirleyFogDrain(AttackResInfo a, Pet target, int maxHp, bool npcTarget)
    {
        // 184327 R51/R54：先独立吸走对方最大精力15%，随后才到本招威力伤害。
        var damage = a.AttackAffects.Where(f => f.Id == target.Uin && f.Index == target.Index && !f.IsPp
            && f.HpVar is { HitTimes: > 0, HpV: < 0 }).Take(2).ToArray();
        if (damage.Length != 2) return false;
        var recovery = a.AttackAffects.FirstOrDefault(f => f.Id == a.OffenseId && f.Index == a.OffenseIndex && !f.IsPp
            && f.HpVar is { HitTimes: > 0, HpV: > 0 });
        if (recovery is null) return false;
        if (damage[0].HpVar.HpV == -(maxHp * 15 / 100)) return true;
        // 221741 R7：Boss汲取实扣100、自回100，随后才是威力伤害，同时回复系数下降四分之一。
        return npcTarget && maxHp * 15 / 100 > 100 && damage[0].HpVar.HpV == -100 && recovery.HpVar.HpV == 100
            && a.AttackAffects.IndexOf(damage[0]) < a.AttackAffects.IndexOf(recovery)
            && a.AttackAffects.IndexOf(recovery) < a.AttackAffects.IndexOf(damage[1])
            && _pets.GetValueOrDefault(target)?.HealingRate is byte before && a.OtherDetreat > 0
            && Math.Abs(4 * a.OtherDetreat - 3 * (before == 0 ? 100 : before)) <= 3;
    }

    private static bool IsMaskReaction(AttackResInfo a) => a is
        { SkillId: LieMarkMechanics.Mask, SkillType: 1, Weather: 0, SkillBgFlag: 0, IsMiss: false, IsHurt: true }
        && a.AttackAffects.Any(f => f.Id == a.OffenseId && f.Index == a.OffenseIndex && f.BuffVars.Any(b => b.BuffType == 2))
        && a.AttackAffects.Any(f => f.Id == a.DefenseId && f.Index == a.DefenseIndex && f.HpVar is { HitTimes: > 0, HpV: < 0 })
        && a.AttackAffects.Any(f => f.Id == a.DefenseId && f.Index == a.DefenseIndex && f.IsPp)
        && a.AttackAffects.Any(f => f.Id == a.OffenseId && f.Index == a.OffenseIndex && f.HpVar is { HitTimes: > 0, HpV: > 0 });

    private static bool IsSustainedExtraPpWindow(uint skill, TimedEffectBroadcastPolicy.Window window) =>
        window.Trigger is C.RhythmExtraPp or C.PurpleBarrierExtraPp
        || window.Trigger == C.ExtraPp && (skill is TimedEffectBroadcastPolicy.RockBoundary or TimedEffectBroadcastPolicy.ColdMelody
            || TimedEffectBroadcastPolicy.KeepsExtraPpWindowOnRepeat(skill));

    private static bool ExtraPpActionReceipt(AttackResInfo a, Pet source, Pet target) =>
        a is { SkillType: 1, IsHurt: true } && !CombatModel.IsPpOnlySupplement(a)
        && (a.OffenseId == source.Uin && a.OffenseIndex == source.Index
            && a.DefenseId == target.Uin && a.DefenseIndex == target.Index && a.OtherUsePp != 0
            || a.OffenseId == target.Uin && a.OffenseIndex == target.Index
            && a.DefenseId == source.Uin && a.DefenseIndex == source.Index && a.MyUsePp != 0);

    internal bool IsContinuationHead(uint round, int order, AttackResInfo a) => round == _round
        && _readouts.TryGetValue((order, new(a.OffenseId, a.OffenseIndex), a.SkillId), out var r) && r.Carry;
    internal bool IsConfirmedContinuation(uint round, int order, AttackResInfo a) => round == _round
        && _readouts.TryGetValue((order, new(a.OffenseId, a.OffenseIndex), a.SkillId), out var r)
        && r.Carry && r.Phase > 0 && !r.Suppress;
    internal bool IsConfirmedStart(uint round, int order, AttackResInfo a) => round == _round && a.SkillType == 1
        && _readouts.TryGetValue((order, new(a.OffenseId, a.OffenseIndex), a.SkillId), out var r)
        && !r.Carry && !r.Suppress;
    internal IEnumerable<ContinuationEffectNotice> EffectNotices(uint round) => _notices.Where(n => n.Round == round);

    internal void ConfirmCoercionSeals(FightResult round)
    {
        foreach (var block in round.Blocks)
        {
            if (block.Value is not AttackResInfo { SkillId: TimedEffectBroadcastPolicy.Coercion, CoercionSealApplied: true } attack)
                continue;
            var key = (new Pet(attack.OffenseId, attack.OffenseIndex), attack.SkillId);
            if (_cycles.TryGetValue(key, out var cycle) && cycle.Start == round.Round)
                _cycles[key] = cycle with { Phases = TimedEffectBroadcastPolicy.CoercionSealPhases };
        }
    }

    internal ContinuationEffectNotice[] FinishTargetActionNotices()
    {
        if (_pendingCasterNotices.Count == 0) return [];
        var due = _pendingCasterNotices.Values.Where(n => n.TargetActionConfirmsEffect).ToArray();
        foreach (var n in due) _pendingCasterNotices.Remove((new(n.OwnerUin, n.SourceIndex), n.SkillId));
        return due;
    }

    internal ContinuationEffectNotice[] OrderNoticesForDisplay(FightResult frame, ContinuationEffectNotice[] notices)
    {
        const uint fire = FlightDanceMechanics.Fire;
        if (_pendingCasterNotices.Count == 0 && !notices.Any(n => n.SkillId == fire || n.TargetActionConfirmsEffect)) return notices;
        if (_cutoff?.Interrupted == true || frame.CombatResInfo is { Finished: not 0 })
        {
            // 本包致死的结算留在致死动作处，前一包已发生的效果在战败前交付。
            var earlier = FinishTargetActionNotices();
            _pendingCasterNotices.Clear();
            return earlier.Length == 0 ? notices : [.. earlier, .. notices];
        }

        // 月影、吹星及法天：对手的动作可以确认效果，显示时仍按施放者的出招位置排序。
        var display = new List<ContinuationEffectNotice>(notices.Length);
        foreach (var notice in notices)
        {
            if (notice.SkillId != fire && !notice.TargetActionConfirmsEffect) display.Add(notice);
            else _pendingCasterNotices[(new(notice.OwnerUin, notice.SourceIndex), notice.SkillId)] = notice;
        }
        foreach (var (key, notice) in _pendingCasterNotices.ToArray())
        {
            if (notice.TargetActionConfirmsEffect || _cycles.TryGetValue(key, out var cycle) && cycle.Start + notice.Phase == frame.Round
                && Present(key.Source) && Present(cycle.Target))
            {
                bool acted = _primarySkills.ContainsKey(key.Source);
                if (!acted && frame.CombatResInfo is null)
                {
                    // 分包内的动作编号不能带到下一包。整轮无主动时仍交付已发生的效果。
                    _pendingCasterNotices[key] = notice with { AfterOrder = 0 };
                    continue;
                }
                int after = notice.TargetActionConfirmsEffect ? notice.AfterOrder : int.MaxValue;
                if (acted) after = _primaryOrders.GetValueOrDefault(key.Source);
                display.Add(notice with { AfterOrder = after });
            }
            _pendingCasterNotices.Remove(key);
        }
        return display.OrderBy(n => n.AfterOrder).ToArray();
    }

    internal (int Percent, uint Start)? FlameReductionAt(AttackResInfo action) =>
        _flameReductions.TryGetValue(action, out var reduction) ? reduction : null;
    internal void Observe(FightResult frame, CombatModel model, CombatCatalog? cat,
        Func<AttackResInfo,bool>? priorContinuation = null, Func<AttackResInfo,int?>? flameLayersAt = null,
        IReadOnlySet<uint>? interruptedGuardOwners = null, Func<AttackResInfo,bool>? a101Primary = null,
        GuardFormulaObserver? guardFormula = null, ControlledContinuationEvidence? control = null)
    {
        const uint lifesavingHair = TimedEffectBroadcastPolicy.LifesavingHair;
        _flameReductions.Clear();
        if (frame.Round < _round) return;
        _notices.Clear();
        _primaryOrders.Clear();
        _inductionOrder = 0;
        bool Known(uint uid) => uid != 0 && (uid == model.MyUin || uid == model.RivalUin);
        if (_field.Count == 0)
        {
            _complete = model.Round == 0 && frame.Round == 1;
            foreach (var (uid, team, index) in new[] { (model.MyUin, model.MySpirits, model.MyActiveIndex),
                (model.RivalUin, model.RivalSpirits, model.RivalActiveIndex) })
            {
                _field[uid] = (byte)index;
                foreach (var sp in team) _pets[new(uid, (byte)sp.Index)] = new() {
                    Hp = sp.Hp, ExtraPp = sp.ExtraPp, HealingRate = sp.HealingRate,
                    Stages = (int[])sp.Stages.Clone(), Pps = sp.PpKnown ? (byte[])sp.Pps.Clone() : [] };
            }
        }
        if (frame.Round > _round)
        {
            // 等上一回合的双方行动收齐。先手、后手和分包都按同一回合的实际主动技能判断。
            foreach (var (source, skill) in _activeStarts)
                if (skill == SatietyMechanics.Belch && _primarySkills.Any(opponent =>
                    opponent.Key.Uin != source.Uin && cat?.Skill(opponent.Value.Skill)?.DamageType == 3))
                    _upgradedBelch.Add(source);
            if (_cutoff?.Interrupted == true && frame.Round == _round + 1)
                foreach (var (key, cycle) in _cycles.ToArray())
                    if (key.Item2 != MoonFluxMechanics.Oath && cycle.Start < _round && !_settledInRound.Contains(key)
                        && cycle.Windows.Any(w => _round - cycle.Start <= w.Turns))
                        _cycles[key] = cycle with { Start = cycle.Start + 1, Paused = cycle.Paused + 1 };
            _settledInRound.Clear();
            _pendingCasterNotices.Clear();
            _leafReceipts.Clear();
            _dueInductions.Clear();
            if (_round > 0 && frame.Round != _round + 1)
            {
                _namedStarts.Clear();
                _cycles.Clear(); _replacedGuards.Clear(); _mazeStarts.Clear();
                _magicDefenseAnchors.Clear(); _seedDrains.Clear(); _lightPending.Clear(); _complete = false;
            }
            foreach (var (key, cycle) in _cycles.ToArray())
            {
                if (!IsInduction(key.Item2, cycle)) continue;
                int phase = (int)(frame.Round - cycle.Start);
                uint targetSkill = cycle.TargetSkill;
                if (_round == cycle.OpenedAt)
                {
                    var owner = _primarySkills.GetValueOrDefault(key.Item1);
                    var target = _primarySkills.GetValueOrDefault(cycle.Target);
                    targetSkill = owner.Skill == key.Item2 && (key.Item2 != TimedEffectBroadcastPolicy.Coercion
                        || target.Sequence < owner.Sequence) ? target.Skill : 0;
                    _cycles[key] = cycle with { TargetSkill = targetSkill };
                }
                int turns = key.Item2 == TimedEffectBroadcastPolicy.Coercion ? 1 : cycle.Windows[0].Turns;
                if (targetSkill != 0 && phase > 0 && phase <= turns)
                    _dueInductions[key] = new(cycle.Target, targetSkill, phase);
            }
            _primarySkills.Clear();
            _previous.Clear(); foreach (var pair in _recent) _previous[pair.Key] = pair.Value;
            _namedNumbers.Clear(); _namedDisplayed.Clear();
            _recent.Clear(); _actors.Clear(); _activeStarts.Clear(); _frozen.Clear(); _applied.Clear(); _effectUpdates.Clear(); _buffUpdates.Clear();
            _lifesavingFollowups.Clear();
            _hurtSuperEffective.Clear(); _damaged.Clear(); _round = frame.Round;
            _guardEvidence.Clear(); _incomingGuardEvidence.Clear();
            _weather = model.State.WeatherEndRound > frame.Round ? model.State.WeatherId : 0;
            // 新轮以已经应用的权威模型重新冻结能力/PP，避免无增量的强制重置遗留旧条件。
            foreach (var (uid, team, index) in new[] { (model.MyUin, model.MySpirits, model.MyActiveIndex),
                (model.RivalUin, model.RivalSpirits, model.RivalActiveIndex) })
            {
                var activePet = new Pet(uid, (byte)index);
                Enter(activePet, _round);
                // 只读上一轮主动天动实际建立的一回合防控，入场被动保护另有来源。
                if (BattleState.Find(team, (byte)index)?.GuardEffects.GetValueOrDefault(PermanentTargetMarkMechanics.EarthSkill)
                    is { Turns: 1, CountdownUnknown: false, Permanent: false } earth && earth.StartedAtRound + 1 == _round
                    && earth.StartedAtRound > 0)
                    _namedStarts[(activePet, PermanentTargetMarkMechanics.EarthSkill)] = (activePet, earth.StartedAtRound);
                foreach (var sp in team)
                {
                    var p = new Pet(uid, (byte)sp.Index);
                    if (!_pets.TryGetValue(p, out var shadow)) continue;
                    Health(p, sp.Hp); shadow.Stages = (int[])sp.Stages.Clone();
                    shadow.PreviousRoundPps = shadow.Pps;
                    shadow.Pps = sp.PpKnown ? (byte[])sp.Pps.Clone() : [];
                    shadow.EmptyPpAtRoundStart = shadow.Pps.Length == 4 && shadow.Pps.All(pp => pp == 0);
                    shadow.ExtraPp = sp.ExtraPp; shadow.HealingRate = sp.HealingRate;
                    shadow.StageLock = sp.FieldStatusKnown || _complete ? sp.IntensifyLock : null;
                }
            }
        }
        _cutoff = frame.ReportCutoff;
        _namedDisplay.Clear();
        _readouts.Clear(); int order = 0;
        var occurrences = new Dictionary<string, int>(StringComparer.Ordinal);
        var effectOccurrences = new Dictionary<string, int>(StringComparer.Ordinal);
        var buffOccurrences = new Dictionary<string, int>(StringComparer.Ordinal);
        var actions = frame.Blocks.Select(b => b.Value).OfType<AttackResInfo>().ToArray();
        bool completed = frame.CombatResInfo is { Finished: 0 };
        AttackResInfo? myTargetAction = null, rivalTargetAction = null;
        var damageOrders = new Dictionary<Pet, int>();
        Dictionary<Pet, (int Order, int Phase, Pet Target, AttackResInfo Cause)>? mirrorContacts = null;
        Dictionary<Pet, (uint Start, int Order)>? lifesavingRecoveries = null;
        Dictionary<(Pet Source, uint Skill), (int Order, int Phase, Pet Target, AttackResInfo Cause)>? extraPpContacts = null;
        List<ContinuationEffectNotice>? beforeKnockout = null;
        bool CanUseTargetAction(uint skill, Cycle cycle)
        {
            if (skill != 1252 || Tianji.Core.Behavior.RecordPolicy.IsPlayer(model.CombatType, model.RivalUin)) return true;
            return cycle.Target.Uin == model.RivalUin && (cycle.Triggers > 0 ||
                BattleState.Find(model.RivalSpirits, cycle.Target.Index)?.Id is 10165 or 10176);
        }
        void ReportWordsTurn(Pet source, Cycle window, int afterOrder)
        {
            if (!Present(source) || _round <= window.Start || _round - window.Start > window.Windows[0].Turns
                || window.LastTrigger == _round) return;
            _notices.Add(new(_round, afterOrder, source.Uin, source.Index, LieMarkMechanics.Words,
                (int)(_round - window.Start), Kind: BroadcastContinuationKind.ConditionalSettlement));
            _cycles[(source, LieMarkMechanics.Words)] = window with { LastTrigger = _round };
        }
        int AdvanceDemonShield((Pet, uint) key, Cycle cycle)
        {
            if (cycle.LastTrigger == _round) return cycle.Triggers;
            int number = cycle.Triggers + 1;
            if (number == TimedEffectBroadcastPolicy.DemonShieldFinalPhase) _cycles.Remove(key);
            else _cycles[key] = cycle with { Triggers = number, LastTrigger = _round };
            return number;
        }
        int AdvanceA101(Pet source, Cycle cycle)
        {
            if (cycle.LastTrigger == _round) return cycle.Triggers;
            int number = cycle.Triggers + 1;
            if (number > TimedEffectBroadcastPolicy.A101MaximumTurns) return 0;
            _cycles[(source, A101GuardMechanics.Skill)] = cycle with { Triggers = number, LastTrigger = _round };
            return number;
        }
        void RecordMirrorContact(Pet source, Pet receiver, AttackResInfo cause)
        {
            if (!_cycles.TryGetValue((source, MirrorPhoenixMechanics.Mirror), out var mirror)
                || mirror.Target != receiver || mirror.Start >= _round) return;
            int phase = (int)(_round - mirror.Start);
            // cause 记下触发块：同块击倒/清场时这一轮的结算仍属于致死当块，不能被阵亡截断吞掉。
            if (mirror.Windows.Any(w => w.TargetBound && phase <= w.Turns))
                (mirrorContacts ??= new()).TryAdd(source, (order, phase, mirror.Target, cause));
        }
        bool SpentBefore(AttackResInfo a)
        {
            var p = new Pet(a.OffenseId, a.OffenseIndex);
            var sp = BattleState.Find(p.Uin == model.MyUin ? model.MySpirits : model.RivalSpirits, p.Index);
            int slot = sp is null ? -1 : Array.FindIndex(sp.SkillIds, id => id == a.SkillId);
            return slot >= 0 && _pets.TryGetValue(p, out var before) && slot < before.Pps.Length
                && a.AttackAffects.Any(f => f.Id == p.Uin && f.Index == p.Index && f.IsPp
                    && slot < f.PpVar.Length && f.PpVar[slot] < before.Pps[slot]);
        }
        bool PriorTimedHead(AttackResInfo a)
        {
            var p = new Pet(a.OffenseId, a.OffenseIndex);
            return _cycles.TryGetValue((p,a.SkillId),out var prior) && prior.Start < _round && Present(p)
                && !TimedEffectBroadcastPolicy.IsThoughtOpening(a)
                && !TimedEffectBroadcastPolicy.IsFireDanceWeatherOpening(a)
                && !SpentBefore(a) && !(p.Uin == model.MyUin && model.ContinuationActions.Matches(_round,p.Index,a.SkillId))
                && prior.Windows.Any(w => _round - prior.Start <= w.Turns && (GuardReceipt(w,a)
                    || w.HealingReceipt && prior.TargetHealingRate > 0 && a.OtherDetreat == prior.TargetHealingRate
                    || TimedEffectBroadcastPolicy.IsGreatImmortalRecovery(a) || IsMaskReaction(a)));
        }
        foreach (var block in frame.Blocks)
        {
            if (block.Value is BuffAffect buff)
            {
                string sig = JsonSerializer.Serialize(buff); int n = buffOccurrences.GetValueOrDefault(sig);
                buffOccurrences[sig] = n + 1;
                if (_buffUpdates.Add((sig, n)))
                {
                    ObserveSeedDrain(buff, order, model);
                    Buff(buff, order);
                }
                continue;
            }
            if (block.Value is not AttackResInfo a) continue;
            order++; _inductionOrder = order;
            if (!Known(a.OffenseId) || _cutoff?.UnreachedHead(order) == true) continue;
            var p = new Pet(a.OffenseId, a.OffenseIndex); var target = new Pet(a.DefenseId, a.DefenseIndex);
            string signature = JsonSerializer.Serialize(a);
            int occurrence = occurrences.GetValueOrDefault(signature); occurrences[signature] = occurrence + 1;
            if (_namedNumbers.TryGetValue((signature, occurrence), out int previousNumber))
                _namedDisplay[(order, p, a.SkillId)] = previousNumber;
            if (_frozen.TryGetValue((signature, occurrence), out var frozen))
            {
                // 相同主动明细不是第二次主动；交给来源去重，不重占先后手。
                _readouts[(order, p, a.SkillId)] = frozen with { Carry = true,
                    Suppress = frozen.Suppress || _endedTargets.Contains((p, a.SkillId)) ||
                        !frozen.Carry && (a.SkillId == SatietyMechanics.Belch || TimedEffectBroadcastPolicy.KeepsExtraPpWindowOnRepeat(a.SkillId)) };
                continue;
            }
            if (!_applied.Add((signature, occurrence))) continue;
            if (a.SkillType == 2 && a.SkillId is >= 1 and <= 6) Enter(new(p.Uin, (byte)a.SkillId), _round);
            bool retired = _retired.GetValueOrDefault(p) == _round && _field.GetValueOrDefault(p.Uin) != p.Index;
            bool receipt = a.AttackAffects.Count > 0;
            if (a.SkillType == 1 && receipt && !retired)
            {
                Enter(p, _round);
                if (Known(target.Uin) && !(_retired.GetValueOrDefault(target) == _round && !Present(target)))
                    Enter(target, _round);
            }
            var key = (p, a.SkillId); _cycles.TryGetValue(key, out var cycle);
            if (a.SkillType == 5 && _dueInductions.TryGetValue(key, out var pending) && pending.EndOrder is null && pending.Target == target
                && (a.SkillId != TimedEffectBroadcastPolicy.KaliArgument || a.IsHurt && !a.IsMiss))
                _dueInductions[key] = pending with { HasReceipt = true };
            // 153617 R17/R18 与 214648 R14：敌招内打至1点再实回半血，属于旧毫毛窗口。
            if (a.SkillType is 1 or 5 && !a.IsMiss && target.Uin != p.Uin && Present(target)
                && _pets[target].Hp > 1 && _cycles.TryGetValue((target, lifesavingHair), out var priorProtection)
                && priorProtection.Start + 1 == _round
                && BattleState.Find(target.Uin == model.MyUin ? model.MySpirits : model.RivalSpirits, target.Index)
                    is { MaxHp: > 2 } protectedPet && HasLifesavingRecovery(a, target, protectedPet.MaxHp / 2))
                (lifesavingRecoveries ??= new()).TryAdd(target, (priorProtection.Start, order));
            uint guardSpecies = a.SkillId is 1889 or 2933 or 3156 or 3159
                ? BattleState.Find(p.Uin == model.MyUin ? model.MySpirits : model.RivalSpirits, p.Index)?.Id ?? 0
                : 0;
            var definitions = TimedEffectBroadcastPolicy.Windows(a.SkillId, guardSpecies);
            int typeOneCount = actions.Count(x => x.OffenseId == p.Uin && x.OffenseIndex == p.Index
                && x.SkillId == a.SkillId && x.SkillType == 1);
            bool accepted = p.Uin == model.MyUin && typeOneCount == 1
                && model.ContinuationActions.Matches(_round, p.Index, a.SkillId);
            bool opponentPpReceipt = a.AttackAffects.Any(f => f.Id == target.Uin && f.Index == target.Index && f.IsPp);
            bool waltzOpening = typeOneCount == 1 && TimedEffectBroadcastPolicy.IsFireDanceWeatherOpening(a);
            bool earthOpening = a is { SkillId: 2037, SkillType: 1, Weather: 9, SkillBgFlag: 6, IsMiss: false }
                && typeOneCount == 1 && (a.MyImbuff & 32768) != 0;
            bool actualReceipt = earthOpening || waltzOpening || receipt && (!CombatModel.IsPpOnlySupplement(a) || opponentPpReceipt)
                // 幻魅实录只有自身PP明细，原文明示所有效果必中；还须通过已知蔷薇条件。
                || receipt && a.SkillId == 1762;
            bool lightClosing = CombatModel.IsLightGuardClosingHead(a) && !(a.SkillType == 1 && accepted);
            // 204135 R12 后到的锦瑟type1不抢银心主动。离线只有入站时，用本侧首个实收的银心伤害确认。
            bool silverStart = a.SkillId == TimedEffectBroadcastPolicy.SilverHeart && typeOneCount == 1 && actualReceipt
                && (accepted || !_actors.ContainsKey(p.Uin) && !a.IsMiss && a.AttackAffects.Any(f =>
                    f.Id == target.Uin && f.Index == target.Index && !f.IsPp && f.HpVar is { HitTimes: > 0, HpV: < 0 }));
            bool thoughtOpening = typeOneCount == 1 && TimedEffectBroadcastPolicy.IsThoughtOpening(a);
            bool flowOpening = typeOneCount == 1 && TimedEffectBroadcastPolicy.IsDawnFlowOpening(a)
                && a.AttackAffects.Any(f => f.Id == target.Uin && f.Index == target.Index && f.HpVar is { HitTimes: > 0, HpV: < 0 });
            bool argumentOpening = a is { SkillId: TimedEffectBroadcastPolicy.KaliArgument, SkillType: 1, IsMiss: false }
                && typeOneCount == 1 && (accepted || a is { Weather: 7, SkillBgFlag: 5 });
            bool chosenStart = a.SkillType == 1 && (silverStart || thoughtOpening || flowOpening || waltzOpening || argumentOpening || accepted
                && (TimedEffectBroadcastPolicy.FixedGuardTurns(a.SkillId) > 0 || a.SkillId is 1426 or 1749));
            // 225839 R9：敌方场下少了14点，黑暗权能自己的同一块正好回复14点。
            bool healingStart = typeOneCount == 1 && !_actors.ContainsKey(p.Uin)
                && (TimedEffectBroadcastPolicy.IsRewindHealingOpening(a) || HasDarkBenchDrain(a))
                && !(p.Uin == model.MyUin && model.ContinuationActions.ConfirmedOtherSkill(_round, p.Index, a.SkillId));
            chosenStart |= healingStart;
            if (earthOpening && Present(p)) _namedStarts[key] = (p, _round);
            if (a is { SkillId: 2037, SkillType: 5, IsMiss: false, MyImbuff: 0 } && !receipt && Present(p)
                && _namedStarts.TryGetValue(key, out var earthGuard) && earthGuard.Start + 5 == _round
                && (EarlierFullGuard(_guardEvidence.GetValueOrDefault(p)) || EarlierFullGuard(_incomingGuardEvidence.GetValueOrDefault(p))))
                _namedDisplay[(order, p, a.SkillId)] = _namedNumbers[(signature, occurrence)] = 5;
            bool otherAction = !chosenStart && (_actors.TryGetValue(p.Uin, out var actor) && actor != (p, a.SkillId)
                || actions.Any(x => x.OffenseId == p.Uin && x.OffenseIndex == p.Index && x.SkillType == 1
                    && x.SkillId != a.SkillId && x.AttackAffects.Count > 0
                    && priorContinuation?.Invoke(x) != true && !PriorTimedHead(x)));
            bool spent = SpentBefore(a);
            // 121058 R32：上轮本招取得一轮防控，本轮另一行动仍全免，随后同名结算头撤免。
            if (a is { SkillId: 3405, SkillType: 5, IsMiss: false } && typeOneCount == 0 && Present(p)
                && (a.MyImbuff & 32768) == 0
                && (EarlierFullGuard(_guardEvidence.GetValueOrDefault(p)) || EarlierFullGuard(_incomingGuardEvidence.GetValueOrDefault(p)))
                && BattleState.Find(p.Uin == model.MyUin ? model.MySpirits : model.RivalSpirits, p.Index)
                    is { FieldStatusKnown: true } sandPet && (sandPet.ImmuneStatus & 32768) != 0
                && sandPet.GuardEffects.GetValueOrDefault(a.SkillId) is { Turns: 1, Permanent: false, CountdownUnknown: false } sandGuard
                && sandGuard.StartedAtRound + 1 == _round)
                _namedDisplay[(order, p, a.SkillId)] = _namedNumbers[(signature, occurrence)] = 1;
            if ((a.SkillType == 1 && a.SkillId is 3898 or 2038 or 1636
                || a.SkillType is 1 or 5 && a.SkillId == 1771) && !a.IsMiss && Present(p)
                && (a.SkillId == 1636 || Present(target)))
            {
                bool otherMove = _actors.TryGetValue(p.Uin, out var earlier) && earlier.Skill != a.SkillId;
                int number = ObserveNamedReceipt(a, p, target, model, accepted, spent, otherMove);
                if (number > 0)
                    _namedDisplay[(order, p, a.SkillId)] = _namedNumbers[(signature, occurrence)] = number;
            }
            if (a.SkillType is 1 or 3 && Present(p))
            {
                // 下一轮梦境仍在时先报第一次；回复和强化只有下下轮收到回执才报第二次。
                if (_namedStarts.TryGetValue((p, 1636), out var dream) && dream.Start + 1 == _round
                    && _weather == 7 && a.Weather is 0 or 7 && (a.SkillType == 3 || accepted
                        || a.SkillId != 1636 && typeOneCount == 1 && (actualReceipt || a.IsHurt
                            || !actions.Take(order - 1).Any(x => x.OffenseId == p.Uin && x.SkillType is >= 1 and <= 4))))
                    _notices.Add(new(_round, order, p.Uin, p.Index, 1636, 1));
                // 决胜的中间轮没有效果时没有动画；锁定本次在场和原目标，按来源窗口编号。
                if (_namedStarts.TryGetValue((p, 1771), out var victory) && _round > victory.Start
                    && _round - victory.Start <= 2 && Present(victory.Target)
                    && !actions.Any(x => x.OffenseId == p.Uin && x.OffenseIndex == p.Index && x.SkillId == 1771))
                    _notices.Add(new(_round, order, p.Uin, p.Index, 1771, (int)(_round - victory.Start)));
            }
            // 182925 R6/R7 只带自身PP明细，选招回执和六轮暴晒同时确认这是主动使用。
            bool selectedPhoenix = accepted && TimedEffectBroadcastPolicy.HasPhoenixWeatherOpening(a);
            bool selectedMirror = accepted && a.SkillId == MirrorPhoenixMechanics.Mirror && a is { Weather: 1, SkillBgFlag: 5 };
            bool expired = cycle is not null && _round > cycle.Start + cycle.Windows.Max(w => w.Turns);
            bool emptyStart = !receipt && !a.IsMiss && definitions.Any(w => w.EmptyStart);
            bool branchReceipt = typeOneCount == 1 && a.SkillId is (TimedEffectBroadcastPolicy.RockBoundary or 2437 or 2684)
                && definitions.Any(w => Confirmed(w, a, p, target, model, cat));
            // 191529：同名type1带自身回血可为旧大品结算，除非有本次选招或实际扣PP证据。
            bool oldGreatImmortal = a.SkillId == 2134 && PriorTimedHead(a);
            bool active = a.SkillId == A101GuardMechanics.Skill ? Present(p) && !retired && (IsA101Opening(a)
                || a101Primary?.Invoke(a) == true || a is { SkillType: 1, SuperformType: 0, IsMiss: false }
                    && actualReceipt && (accepted || spent))
                : !lightClosing && !oldGreatImmortal && !IsMaskReaction(a) && a.SkillType == 1 && Present(p) && (!otherAction || branchReceipt || selectedPhoenix || selectedMirror) && (typeOneCount == 1 || spent)
                && (!_replacedGuards.Contains(key) || actualReceipt || accepted)
                && (actualReceipt || emptyStart || a.IsMiss || branchReceipt || argumentOpening
                    || selectedPhoenix || selectedMirror || thoughtOpening || chosenStart && (a.SkillId == 1749 || !CombatModel.IsPpOnlySupplement(a)))
                && (cycle is null || spent || accepted || expired || branchReceipt || thoughtOpening || argumentOpening || a.SkillId != 1097
                    && (a.IsMiss || actualReceipt && !definitions.Any(w => w.GuardReceipt || w.Kind is
                        BroadcastContinuationKind.ConditionalSettlement or BroadcastContinuationKind.DelayedSettlement)
                        || actualReceipt && a.SkillId == LieMarkMechanics.Mask
                        || actualReceipt && TimedEffectBroadcastPolicy.FixedGuardTurns(a.SkillId) > 0));
            if (healingStart && Present(p) && !retired) active = true;
            // 183005 / 184223 R2：乾明主动段先耗 PP，再回血和回满 PP。沿用防控层确认的首段凭证。
            if (a is { SkillId: 2682, SkillType: 1 } && Present(p) && !retired && typeOneCount == 1
                && guardFormula?.IsConfirmedPrimary(p.Uin, p.Index, a.SkillId) == true)
                active = true;
            if (a.SkillId == TimedEffectBroadcastPolicy.PurpleBarrier)
                active = a.SkillType == 1 && Present(p) && !retired && (accepted || actualReceipt || spent || a.IsMiss)
                    && guardFormula?.IsConfirmedPrimary(p.Uin, p.Index, a.SkillId) == true;
            if (a is { SkillId: TimedEffectBroadcastPolicy.Hongpian, SkillType: 1 } && Present(p) && !retired
                && typeOneCount == 1 && (accepted || a is { IsMiss: false, Weather: 16, SkillBgFlag: >= 2 }
                    || HongpianResetOrCleanse(a)))
                active = true;
            // 153641 R30 / 181059 R20：扬灵命中之后，同侧平波返还自身PP的续段也用type1。
            // 免负面的尾段不会造成扬灵的威力伤害、删对手PP或召唤迷宫。
            if (a is { SkillId: CraneResonanceMechanics.Lift, SkillType: 1 } && typeOneCount == 1
                && Present(p) && !retired && p.Uin != target.Uin && !_actors.ContainsKey(p.Uin)
                && (accepted || a is { Weather: 14, SkillBgFlag: 3 } || opponentPpReceipt
                    || a.AttackAffects.Any(f => f.Id == target.Uin && f.Index == target.Index && f.HpVar is { HitTimes: > 0, HpV: < 0 })))
                active = true;
            // 圣怒逆鳞可与唤魂同轮留下 type1。唤魂自身的回血或六轮龙阵可单独确认主动。
            if (a.SkillId == DragonSoulMechanics.Call)
                active = a.SkillType == 1 && Present(p) && !retired && (accepted || spent
                    || a is { Weather: 10, SkillBgFlag: 6 } || a.AttackAffects.Any(f => f.Id == p.Uin
                        && f.Index == p.Index && f.HpVar is { HitTimes: > 0, HpV: > 0 }));
            // 原目标离场后，孤立空头也可能是旧周期的补发。重开须有本次选招、扣PP或实际执行的证据。
            if (_endedTargets.Contains(key) && (!Present(target) || !accepted && !spent && !actualReceipt))
                active = false;
            if (active && _weaknessTargetFainted.Contains(key) && !accepted && !spent)
            {
                // 对方视角未必有选招回执。新目标实际承受本招的变化也可佐证重施，单个空头/精力快照不行。
                bool hitTarget = !a.IsMiss && a.AttackAffects.Any(f => f.Id == target.Uin && f.Index == target.Index
                    && (f.HpVar.HpV != 0 || f.BuffVars.Count > 0 || f.ProVars is not (0, 0, 0, 0, 0, 0, 0, 0)
                        || f.IsPp && _pets.TryGetValue(target, out var defender)
                        && f.PpVar.Zip(defender.Pps, (after, before) => after < before).Any(decreased => decreased)));
                bool otherChosen = p.Uin == model.MyUin && model.ContinuationActions.ConfirmedOtherSkill(_round, p.Index, a.SkillId);
                active = !otherChosen && (p.Uin == model.MyUin && model.ContinuationActions.HasSelection(_round, p.Index, a.SkillId)
                    || hitTarget && priorContinuation?.Invoke(a) != true && !PriorTimedHead(a));
            }
            bool frostRecovery = control?.IsFrostRecovery(a) == true;
            if (frostRecovery) active = false;
            if (!frostRecovery && (active || priorContinuation?.Invoke(a) != true && !PriorTimedHead(a))
                && a.SkillType is >= 1 and <= 4 && (active || a.SkillType != 1
                || definitions.Length == 0 && (!CombatModel.IsPpOnlySupplement(a) || a.IsMiss)))
            {
                if (_actors.TryAdd(p.Uin, (p, a.SkillId)) && Present(p) && a.SkillType == 1)
                {
                    _guardEvidence[p] = (order, a.MyImbuff, a.MyImdebuff);
                    // 083523 R13：花影的自身必闪在本轮行动时已生效，即使这招击败对方也在战败行前报一次。
                    var flowerKey = (p, TimedEffectBroadcastPolicy.FlowerSeeking);
                    if (_cycles.TryGetValue(flowerKey, out var flower) && flower.Start + 1 == _round
                        && (actualReceipt || a.IsMiss || accepted) && !_settledInRound.Contains(flowerKey))
                    {
                        bool defeatsOpponent = _cutoff?.Defeats.Any(d => d.OnField && d.Uin != p.Uin
                            && d.Order == order && ReferenceEquals(d.Action, a)) == true;
                        _notices.Add(new(_round, order, p.Uin, p.Index, flowerKey.Item2, 1)
                            { CutoffCause = defeatsOpponent ? a : null });
                        _cycles.Remove(flowerKey);
                    }
                    if (a.SkillId != 0 && (actualReceipt || a.IsMiss || a.IsHurt && !receipt) && Present(target))
                    {
                        if (a.SkillId != lifesavingHair && _cycles.GetValueOrDefault((p, lifesavingHair))?.Start + 1 == _round)
                            _lifesavingFollowups.Add(p);
                        _incomingGuardEvidence[target] = (order, a.OtherImbuff, a.OtherImdebuff);
                        if (p.Uin == model.MyUin) myTargetAction = a;
                        else rivalTargetAction = a;
                        if (a.IsMiss && a.IsHurt && _cycles.TryGetValue((target, LeafFlurry), out var leaf)
                            && leaf.Start + 1 == _round)
                            _leafReceipts.TryAdd(target, a);
                        if (_cutoff is { Interrupted: true } boundaryAtAction)
                            foreach (var ((source, timedSkill), priorCycle) in _cycles)
                            {
                                if (source != target || priorCycle.Target != p || _round <= priorCycle.Start ||
                                    !CanUseTargetAction(timedSkill, priorCycle)) continue;
                                int phase = (int)(_round - priorCycle.Start);
                                if (!priorCycle.Windows.Any(w => w.TargetBound && w.TargetActionReceipt && phase <= w.Turns)) continue;
                                var notice = new ContinuationEffectNotice(_round, order, source.Uin, source.Index, timedSkill, phase);
                                if (boundaryAtAction.AllowsNotice(notice)) (beforeKnockout ??= []).Add(notice);
                            }
                        // 190741 R4/R5 无昏镜头。双方对向行动前保留已证窗口，随后命中击倒也不会吞掉本次。
                        if (a.IsHurt && p.Uin != target.Uin)
                        {
                            if (a.SkillId != MirrorPhoenixMechanics.Mirror) RecordMirrorContact(p, target, a);
                            RecordMirrorContact(target, p, a);
                        }
                    }
                }
                if (a.SkillType == 1) _recent[p] = a.SkillId;
            }
            if (a.SkillId == SatietyMechanics.Belch && Present(p))
            {
                // 主动有自身回复，低精力目标的额外攻击不能重开免控。
                if (active && !a.IsMiss && (accepted || spent || a.AttackAffects.Any(f =>
                    f.Id == p.Uin && f.Index == p.Index && f.HpVar.HitTimes > 0 && f.HpVar.HpV >= 0)))
                {
                    _activeStarts.Add(key);
                    _cycles[key] = new(_round, target, [new("belch-immunity", 2, TargetBound: false)]);
                    _readouts[(order, p, a.SkillId)] = _frozen[(signature, occurrence)] = new(0, false);
                }
                else if (a.SkillType == 5 && !receipt && !a.IsMiss)
                {
                    int phase = cycle is null ? 0 : (int)(_round - cycle.Start);
                    _readouts[(order, p, a.SkillId)] = _frozen[(signature, occurrence)] =
                        new(phase, true, Suppress: phase < 1 || phase > BelchTurns(p));
                }
            }
            // 114521 R4：七控已结束，鸣钟只剩第3次隐式的独立收尾头。
            if (a.SkillId == 2997 && Present(p))
            {
                if (TimedEffectBroadcastPolicy.IsFoxBellOpening(a, accepted) && cycle?.Start != _round)
                    _cycles[key] = new(_round, target, [new("fox-bell-control", TimedEffectBroadcastPolicy.FoxBellControlTurns, TargetBound: false)]);
                else if (a is { SkillType: 5, IsMiss: false, IsHurt: true } && !receipt
                    && cycle is not null && _round == cycle.Start + TimedEffectBroadcastPolicy.FoxBellImplicitSettlements
                    && !TimedEffectBroadcastPolicy.HasFoxBellControl(a.MyImbuff))
                {
                    var closing = new Readout((int)(_round - cycle.Start), true);
                    _frozen[(signature, occurrence)] = closing;
                    _readouts[(order, p, a.SkillId)] = closing;
                }
            }
            // 柠檬空头只认同源防控到期；气蕴使用自己的首轮长度。
            int comboGuardExpiry = a is { SkillId: TwinIceMechanics.Lemon, MyImbuff: 0x0008 } ? 5 : 0;
            if (comboGuardExpiry > 0 && a is { SkillType: 5, IsHurt: true, IsMiss: false } && !receipt
                && typeOneCount == 0 && Present(p)
                && BattleState.Find(p.Uin == model.MyUin ? model.MySpirits : model.RivalSpirits, p.Index)
                    ?.GuardEffects.GetValueOrDefault(a.SkillId) is
                    { Turns: 1, Permanent: false, CountdownUnknown: false, StartedAtRound: > 0 } endingComboGuard
                && endingComboGuard.ElapsedTurns == comboGuardExpiry && endingComboGuard.LastSettledRound + 1 == _round)
            {
                var closing = new Readout(comboGuardExpiry, true);
                _frozen[(signature, occurrence)] = closing;
                _readouts[(order, p, a.SkillId)] = closing;
            }
            if (definitions.Length > 0 && !TimedEffectBroadcastPolicy.KeepsCastPhase(a.SkillId) && a.SkillType is 1 or 5
                && (a.SkillId != MorpheusMechanics.Sea || active))
            {
                Readout readout;
                // 虚言的旧窗口在本轮再次主动施放之前已生效。同名尾可定位这一轮，缺尾在结算时补报。
                if (a.SkillId == LieMarkMechanics.Words && cycle is not null && (active || a is { SkillType: 5, IsHurt: true, IsMiss: false }))
                    ReportWordsTurn(p, cycle, order);
                if (frostRecovery)
                    readout = new(0, true, Suppress: true);
                else if (active)
                {
                    var confirmed = definitions.Where(w => (!w.TargetBound || Present(target)) && Confirmed(w, a, p, target, model, cat, guardFormula)).ToArray();
                    if (confirmed.Length > 0)
                    {
                        _endedTargets.Remove(key);
                        _weaknessTargetFainted.Remove(key);
                    }
                    if (!a.IsMiss && (actualReceipt || accepted) && confirmed.Any(w => w.GuardReceipt))
                    {
                        // 120856与120505：互斥防控真主动后，旧技能的空头仍可能沿用新防控掩码。
                        _replacedGuards.Remove(key);
                        foreach (var oldKey in _cycles.Where(row => row.Key.Item1 == p && row.Value.Windows.Any(w => w.GuardReceipt)
                            && ControlGuard.ReplacesGuard(a.SkillId, row.Key.Item2)).Select(row => row.Key).ToArray())
                        {
                            _cycles.Remove(oldKey);
                            _replacedGuards.Add(oldKey);
                        }
                    }
                    int flamePercent = 0;
                    byte? targetRateBefore = _pets.GetValueOrDefault(target)?.HealingRate;
                    bool knownFlameTarget = a.SkillId == NightKingMechanics.Flame
                        && cycle is { FlamePercent: > 0 } && cycle.Target == target;
                    bool knownSameFlame = knownFlameTarget && a.OtherDetreat > 0 && a.OtherDetreat == targetRateBefore;
                    // 180127 R82：先受伤的重施走防控，原目标在主动头已从60%归零。
                    if (knownFlameTarget && _damaged.Contains(p) && targetRateBefore is > 0 && a.OtherDetreat == 0)
                        _flameReductions[a] = (0, _round);
                    // 133354 R15→R16：5层对应乘60%，目标已有120%增疗，合计72%。
                    if (a.SkillId == NightKingMechanics.Flame && !a.IsMiss && Present(target) && !_damaged.Contains(p)
                        && flameLayersAt?.Invoke(a) is int layers && targetRateBefore is byte beforeRate)
                    {
                        int before = beforeRate == 0 ? 100 : beforeRate;
                        int reduction = 15 + 5 * layers;
                        if (!knownSameFlame && a.OtherDetreat > 0 && a.OtherDetreat < before
                            && Math.Abs(100 * a.OtherDetreat - before * (100 - reduction)) < 100)
                        {
                            flamePercent = reduction;
                            _flameReductions[a] = (reduction, _round);
                            confirmed = definitions;
                        }
                        // lies-theatre R27：同系数只能暂记，等原窗口过去后的同来源回执确认。
                        else if (knownSameFlame && cycle is not null && _round == cycle.Start + cycle.Windows[0].Turns
                            && a.OtherDetreat == cycle.TargetHealingRate && cycle.FlamePercent == reduction)
                            _cycles[key] = cycle with { FlameRecast = _round };
                    }
                    // 同轮重带主动明细不刷新；未命中或未确认的新主动撤销本次来源资格。
                    bool unchangedPhoenix = a.SkillId == 2684 && confirmed.Length == 0 && !expired
                        && cycle is { TargetHealingRate: > 0 } && cycle.Target == target && a.OtherDetreat == cycle.TargetHealingRate;
                    // 已留存的折锐虚弱只被一次实际重新施加覆盖；返场、零层和空快照不能消耗它。
                    bool keptFireWeakness = a.SkillId == TimedEffectBroadcastPolicy.FireWeakness
                        && confirmed.Length == 0 && cycle is { WeaknessRetained: true };
                    // 吹星落雨重复使用不重置双损。沉彩飞光再次攻击原目标也不开新窗口。
                    bool keptExtraPp = TimedEffectBroadcastPolicy.KeepsExtraPpWindowOnRepeat(a.SkillId)
                        && cycle is not null && cycle.Target == target
                        && cycle.Windows.Any(w => IsSustainedExtraPpWindow(a.SkillId, w) && _round <= cycle.Start + w.Turns);
                    bool keptFogWeakness = a.SkillId == TimedEffectBroadcastPolicy.ShirleyFog && confirmed.Length == 0
                        && cycle is not null && ShirleyWeakness(cycle) && (cycle.WeaknessRetained || !expired);
                    bool keptOath = a.SkillId == MoonFluxMechanics.Oath && a.IsMiss && cycle is not null && !expired;
                    if (!knownSameFlame && !unchangedPhoenix && !keptFireWeakness && !keptFogWeakness && !keptExtraPp && !keptOath
                        && cycle?.Start != _round)
                    {
                        if (confirmed.Length == 0)
                        {
                            // 再次使用但没有新效果时，已确认的药剂减疗或增威按原起点到期。
                            if (expired || a.SkillId != LieMarkMechanics.Words
                                && a.SkillId is not (TimedEffectBroadcastPolicy.AbnormalPotion or TimedEffectBroadcastPolicy.Hongpian)
                                && !(a.SkillId == DragonSoulMechanics.Star && cycle?.Target == target)) _cycles.Remove(key);
                        }
                        else
                        {
                            if (confirmed.Any(w => w.Effect == "weakness"))
                                foreach (var oldKey in _cycles.Where(row => row.Key != key && row.Value.Target == target
                                    && row.Value.Windows.Any(w => w.Effect == "weakness")).Select(row => row.Key).ToArray())
                                {
                                    var old = _cycles[oldKey];
                                    var kept = old.Windows.Where(w => w.Effect != "weakness").ToArray();
                                    if (kept.Length == 0) _cycles.Remove(oldKey);
                                    else _cycles[oldKey] = old with { Windows = kept };
                                }
                            byte rate = confirmed.Any(w => w.HealingReceipt || w.Trigger == C.ShirleyFogReduction)
                                ? a.SkillId == 2436 ? (byte)65 : a.OtherDetreat : (byte)0;
                            var created = new Cycle(_round, target, confirmed, rate, FlamePercent: flamePercent);
                            if (a.SkillId == TimedEffectBroadcastPolicy.Coercion)
                                created = created with { Phases = 1 }; // 禁锢在按结算顺序消费白堕后再确认。
                            _cycles[key] = created;
                            // 召唤草灵1880：宝典只在先手出招时可能获得一回合闪避。敌方是否携带抵抗草系
                            // 系别帧内不可判，以“本轮首个动作”作为先手证据；后手不建必闪窗口。
                            if (a.SkillId == TimedEffectBroadcastPolicy.GrassSpirit && order != 1) _cycles.Remove(key);
                        }
                    }
                    bool repeatedStart = !_activeStarts.Add(key);
                    readout = new(0, repeatedStart, repeatedStart && TimedEffectBroadcastPolicy.KeepsExtraPpWindowOnRepeat(a.SkillId));
                }
                else if (a.SkillId is LieMarkMechanics.Words or TimedEffectBroadcastPolicy.WuShengClarity)
                    readout = new(0, true, Suppress: true);
                else
                {
                    if (a.SkillType == 5 && a.SkillId == NightKingMechanics.Flame && !a.IsMiss && Present(p)
                        && cycle is { FlameRecast: > 0 } && cycle.Target == target && Present(target)
                        && !CombatModel.IsPpOnlySupplement(a))
                    {
                        int turns = cycle.Windows[0].Turns;
                        if (_round > cycle.Start + turns && _round <= cycle.FlameRecast + turns
                            && a.OtherDetreat == cycle.TargetHealingRate)
                        {
                            cycle = cycle with { Start = cycle.FlameRecast, Paused = 0, FlameRecast = 0 };
                            _cycles[key] = cycle;
                            _flameReductions[a] = (cycle.FlamePercent, cycle.Start);
                        }
                        else if (a.OtherDetreat == 0 || _round > cycle.FlameRecast + turns)
                            _cycles[key] = cycle with { FlameRecast = 0 };
                    }
                    int phase = cycle is not null && _round > cycle.Start ? (int)(_round - cycle.Start) : 0;
                    bool empty = !receipt && !a.IsMiss;
                    bool maskTail = a.SkillId == LieMarkMechanics.Mask && a is { SkillType: 5, IsHurt: true }
                        && !receipt && Present(p);
                    var matching = cycle?.Windows.Where(w => phase > 0 && phase <= w.Turns
                        && (!w.TargetBound || cycle.Target == target && Present(target))
                        && (a.SkillId is TimedEffectBroadcastPolicy.DemonShield or A101GuardMechanics.Skill ? false
                            : a.SkillId is DragonSoulMechanics.Call or DragonSoulMechanics.Star ? a.SkillType == 5
                            : a.SkillId is TimedEffectBroadcastPolicy.PurpleBarrier or TimedEffectBroadcastPolicy.AbnormalPotion ? a.SkillType == 5
                            : a.SkillId == TimedEffectBroadcastPolicy.ShirleyFog
                                ? a is { SkillType: 5, IsHurt: true } && empty && !cycle.WeaknessRetained
                            : a.SkillId == TimedEffectBroadcastPolicy.DawnFlow
                                ? a is { SkillType: 5, Weather: 0, SkillBgFlag: 0, IsHurt: true } && empty
                            : a.SkillId == MoonFluxMechanics.Oath ? a is { SkillType: 5, IsHurt: true } && !receipt
                            : a.SkillId == TimedEffectBroadcastPolicy.HapuTsunami ? a is { SkillType: 5, IsHurt: true } && empty
                            : a.SkillId == LieMarkMechanics.Mask ? maskTail && !a.IsMiss || IsMaskReaction(a)
                            : a.SkillId == PressureOneHp.Armor ? false
                            : a.SkillId == TimedEffectBroadcastPolicy.KaliArgument ? false
                            : a.SkillId == 2134 ? TimedEffectBroadcastPolicy.IsGreatImmortalRecovery(a)
                            : a.SkillId == lifesavingHair ? a.SkillType == 5 && empty
                            : a.SkillId is TimedEffectBroadcastPolicy.FireBoost or TimedEffectBroadcastPolicy.FireDoublePp or TimedEffectBroadcastPolicy.FireWeakness
                                ? a is { SkillType: 5, IsHurt: true, IsMiss: false } && empty && !cycle.WeaknessRetained
                            : a.SkillId == TimedEffectBroadcastPolicy.DragonHorse ? ReversedNegativeStage(a, p)
                            : w.Kind == BroadcastContinuationKind.ConditionalSettlement ? actualReceipt && !a.IsMiss && SameActiveTypes(p.Uin, target.Uin)
                            : w.Kind == BroadcastContinuationKind.DelayedSettlement ? phase == w.Turns && actualReceipt
                            // 202909 R5/R12、205754 R4：原目标同轮仍有双损，同源空头随后将旗位清零。
                            : IsSustainedExtraPpWindow(a.SkillId, w) ?
                                // 101103：碎岩可只在双方动作上置位，末次同名头才将旗位清零。
                                (a.SkillId is PermanentTargetMarkMechanics.ColorSkill or TimedEffectBroadcastPolicy.RockBoundary) && a.OtherUsePp != 0
                                || a is { SkillType: 5, IsHurt: true } && empty && (a.OtherUsePp != 0 || phase == w.Turns
                                    && actions.Take(order - 1).Any(head => ExtraPpActionReceipt(head, p, target)))
                            : w.Trigger == C.ExtraPp ? a.OtherUsePp != 0
                            : a.SkillId == 2684 ? a.SkillType == 5 && !CombatModel.IsPpOnlySupplement(a)
                                && (a.OtherDetreat == cycle.TargetHealingRate || !a.IsMiss && phase == w.Turns && a.OtherDetreat == 0)
                            // 191803 R11/R18：当轮仍见完整免疫，乾明末头已经退到基础免疫。
                            : a.SkillId == FlightDanceMechanics.Fire ? a is { SkillType: 5, IsHurt: true, IsMiss: false }
                                && !CombatModel.IsPpOnlySupplement(a)
                                && (w.HealingReceipt && cycle.TargetHealingRate > 0 && a.OtherDetreat == cycle.TargetHealingRate
                                    || phase == w.Turns && empty && a.OtherDetreat == 0)
                            : a.SkillId == 2682 ? a.SkillType == 5 && (GuardReceipt(w, a)
                                || phase == w.Turns && empty && a.IsHurt
                                && ((_guardEvidence.GetValueOrDefault(p).Immunity
                                     | _incomingGuardEvidence.GetValueOrDefault(p).Immunity) & 32768) != 0)
                            : a.SkillId == 3309 ? (otherAction || a.SkillType == 5) && (GuardReceipt(w, a)
                                || phase == w.Turns && a.SkillType == 5 && a.MyImdebuff == 0)
                            // 184949：没有恐惧退款子窗口时，独立的下一轮返PP仍是这一窗口的第1次。
                            : a.SkillId == MirrorPhoenixMechanics.Mirror ? w.TargetBound
                                ? empty && a.SkillType == 5
                                || cycle.Windows.Length == 1 && phase == 1 && otherAction
                                    && CombatModel.IsPpOnlySupplement(a) && RefundsOtherOwnPp(a, p)
                                : phase == 1 && !accepted && CombatModel.IsPpOnlySupplement(a) && RefundsOtherOwnPp(a, p)
                            : a.SkillId == 3044 && CombatModel.IsPpOnlySupplement(a)
                                ? otherAction && GuardReceipt(w, a) && HasNamedRefund(a, p, checkLoss: true)
                            : a.SkillId == DataComputationMechanics.Thought && CombatModel.IsPpOnlySupplement(a)
                                ? otherAction && GuardReceipt(w, a) && HasNamedRefund(a, p, checkLoss: false)
                            : (empty && (a.SkillId is not (3915 or 3494) || GuardReceipt(w, a))
                            || a.SkillId == 1426 && a.SkillType == 5 && a.IsMiss
                            || w.HealingReceipt && (!CombatModel.IsPpOnlySupplement(a) || a.IsMiss)
                            && (cycle.TargetHealingRate > 0 && a.OtherDetreat == cycle.TargetHealingRate || a.IsMiss)
                            || GuardReceipt(w, a) && actualReceipt))).ToArray() ?? [];
                    bool ended = cycle is not null && phase > cycle.Windows.Max(w => w.Turns);
                    int number = Present(p) && matching.Length > 0 ? phase : 0;
                    if (a is { SkillId: 1252, SkillType: 5, IsHurt: true, IsMiss: false } && empty && number > 0)
                        _cycles[key] = cycle! with { Triggers = number };
                    // 末次归零之后的其它技能即使再置位，也不能回填旧碎岩。
                    if (a is { SkillId: TimedEffectBroadcastPolicy.RockBoundary, SkillType: 5, IsHurt: true, OtherUsePp: 0 }
                        && empty && cycle is not null && cycle.Target == target && phase == cycle.Windows[0].Turns)
                        _cycles.Remove(key);
                    if (a.SkillId == DataComputationMechanics.Thought && cycle is not null && phase > 0 && Present(p))
                    {
                        uint through = cycle.ThoughtNumberedThrough == 0 ? cycle.Start : cycle.ThoughtNumberedThrough;
                        // 100758 R11/R80：算力负载实收PP后，思维尾部返回双攻各+1与全槽各+1，另起两轮限伤免疫。
                        if (number > 0 && (through + 1 == _round || through == _round))
                            _cycles[key] = cycle with { ThoughtNumberedThrough = _round,
                                ThoughtLimitStart = GuardReceipt(cycle.Windows[0], a) && HasThoughtLimitStart(a, p)
                                    ? _round : cycle.ThoughtLimitStart };
                        // R13/R82此前同轮仍全免，随后同位思维的空头单独退到0。
                        else if (through + 1 == _round && cycle.ThoughtLimitStart > 0 && _round == cycle.ThoughtLimitStart + 2
                            && a is { SkillType: 5, IsHurt: true, MyImbuff: 0 } && empty
                            && (EarlierFullGuard(_guardEvidence.GetValueOrDefault(p)) || EarlierFullGuard(_incomingGuardEvidence.GetValueOrDefault(p))))
                        {
                            number = phase;
                            ended = false;
                            _cycles.Remove(key);
                        }
                    }
                    // 204601 R3/R9有本招空头。150410 R10/R12击倒跳过结算，实际第5次晚两轮收到。
                    if (a.SkillId == TimedEffectBroadcastPolicy.DemonShield && cycle is not null && phase > 0 && Present(p)
                        && a is { SkillType: 5, IsHurt: false, IsMiss: false })
                    {
                        // 095942 R7 双防为 0，180401 R13 双防均为 +3。自身免降时，第五次都只收到本招空头。
                        bool immuneExpiry = empty && cycle.Triggers == TimedEffectBroadcastPolicy.DemonShieldFinalPhase - 1
                            && cycle.LastTrigger < _round && a.MyImdebuff == 1
                            && interruptedGuardOwners?.Contains(p.Uin) != true;
                        if (phase >= TimedEffectBroadcastPolicy.DemonShieldFinalPhase
                            && (immuneExpiry || TimedEffectBroadcastPolicy.HasDemonShieldDefenseChange(a, -3)))
                        {
                            number = TimedEffectBroadcastPolicy.DemonShieldFinalPhase;
                            ended = false;
                            _cycles.Remove(key);
                        }
                        else if (empty && (cycle.Triggers < TimedEffectBroadcastPolicy.DemonShieldFinalPhase - 1
                            || cycle.LastTrigger == _round))
                        {
                            number = AdvanceDemonShield(key, cycle);
                            ended = false;
                        }
                    }
                    // 184327 R41返场仍是第1次，R43的type1退出形态不是重施。
                    if (a.SkillId == A101GuardMechanics.Skill && cycle is not null && phase > 0 && Present(p)
                        && a is { SkillType: 1 or 5, IsHurt: true, IsMiss: false } && !receipt)
                    {
                        bool formExit = a.SuperformType is 2 or 4;
                        if (formExit || a is { SkillType: 5, SuperformType: 0 } && HasA101Immunity(a.MyImbuff, a.MyImdebuff))
                        {
                            number = AdvanceA101(p, cycle);
                            ended = false;
                            if (formExit) _cycles.Remove(key);
                        }
                    }
                    // 中途击倒使防控暂停时，实际末轮可晚于自然窗口。
                    // 同源旧状态必须仍剩1，且本头实收由全免退到该技能已核对的部分免疫。
                    if (ended && empty && a is { SkillType: 5, IsHurt: true } && Present(p)
                        && TimedEffectBroadcastPolicy.LateGuardExpiryMask(a.SkillId) == a.MyImbuff
                        && BattleState.Find(p.Uin == model.MyUin ? model.MySpirits : model.RivalSpirits, p.Index)
                            is { FieldStatusKnown: true } previous && (previous.ImmuneStatus & 32768) != 0
                        && previous.GuardEffects.GetValueOrDefault(a.SkillId) is
                            { Turns: 1, Permanent: false, CountdownUnknown: false, ElapsedTurns: > 0 } guard
                        && guard.StartedAtRound == cycle!.OpenedAt && guard.LastSettledRound < _round)
                    {
                        number = TimedEffectBroadcastPolicy.GuardPhase(guard) + 1;
                        ended = false;
                    }
                    bool ppSnapshot = number == 0 && !a.IsMiss && CombatModel.IsPpOnlySupplement(a) && !actualReceipt;
                    var kind = matching.FirstOrDefault()?.Kind ?? BroadcastContinuationKind.ImplicitSettlement;
                    if (number > 0 && cycle is not null && kind == BroadcastContinuationKind.ConditionalSettlement)
                    {
                        int triggers = cycle.Triggers + (cycle.LastTrigger == _round ? 0 : 1);
                        _cycles[key] = cycle with { Triggers = triggers, LastTrigger = _round }; number = triggers;
                    }
                    if (number > 0 && kind == BroadcastContinuationKind.DelayedSettlement) number = 1;
                    // 胁天怼灵3228：type5头（无论带不带效果）都归窗口编号，旧分类Unresolved会落
                    // 无编号“带出技能”行。自然回合数即段号；诱导分支随后改成待播（只1段）。
                    bool coercionHead = a.SkillType == 5 && a.SkillId == TimedEffectBroadcastPolicy.Coercion
                        && cycle is not null;
                    int coercionHeadPhase = coercionHead ? (int)(_round - cycle!.Start) : 0;
                    if (coercionHeadPhase > 0 && number == 0 && cycle!.Windows.Any(w => coercionHeadPhase <= w.Turns))
                        number = coercionHeadPhase;
                    // 同帧先有旧type5，再有唯一空type1变化招：保留候选，待规则层确认新Guard起点。
                    // 两个type1、其它主动、道具/换宠及旧type1均不能借最终模型倒填为新主动。
                    bool recastAfterCarry = !lightClosing && a.SkillType == 1 && typeOneCount == 1 && emptyStart && !otherAction
                        && actions.Count(x => x.OffenseId == p.Uin && x.SkillType is >= 1 and <= 4) == 1
                        && actions.Take(order - 1).Any(x => x.OffenseId == p.Uin && x.OffenseIndex == p.Index
                            && x.SkillId == a.SkillId && x.SkillType == 5);
                    readout = new(number, true, empty && (_replacedGuards.Contains(key) || ended && !maskTail) || ppSnapshot || lightClosing && number == 0
                        // 虚弱无力首段未命中时没有窗口；后到的同名闪避头也不能扣抓瞎。
                        || number == 0 && a.SkillId == 1438
                        || number == 0 && a.SkillId is (DragonSoulMechanics.Call or DragonSoulMechanics.Star or TimedEffectBroadcastPolicy.LionArmor or TimedEffectBroadcastPolicy.Hongpian or TimedEffectBroadcastPolicy.AbnormalPotion or SoulChainMechanics.Prison or MoonFluxMechanics.Oath)
                        || number == 0 && a.SkillId == LieMarkMechanics.Mask && a.SkillType == 5 && !maskTail
                        || number == 0 && a.SkillId is (TimedEffectBroadcastPolicy.DemonShield or A101GuardMechanics.Skill or TimedEffectBroadcastPolicy.ShirleyFog or PressureOneHp.Armor or TimedEffectBroadcastPolicy.PurpleBarrier or TimedEffectBroadcastPolicy.ColdMelody)
                        || a.SkillId == TimedEffectBroadcastPolicy.DragonHorse && a.SkillType == 5 && (empty || !Present(p))
                        || number == 0 && empty && a.SkillId is (1426 or 1762 or TimedEffectBroadcastPolicy.RockBoundary or 2134 or lifesavingHair or 2437 or 2684
                            or TimedEffectBroadcastPolicy.HapuTsunami or TimedEffectBroadcastPolicy.FireBoost
                            or TimedEffectBroadcastPolicy.FireDoublePp or TimedEffectBroadcastPolicy.FireWeakness
                            or TimedEffectBroadcastPolicy.KaliArgument
                            or TimedEffectBroadcastPolicy.Snowfall), kind, recastAfterCarry);
                    if (a.SkillType == 5 && (IsInduction(a.SkillId, cycle) || _dueInductions.ContainsKey(key)
                        || a.SkillId == TimedEffectBroadcastPolicy.Coercion))
                        readout = new(0, true, Suppress: true);
                    // 千叶的一回合闪避已有独立收尾，但施放者的主动招可能在后一个分包。
                    if (a.SkillId == LeafFlurry && a.SkillType == 5 && empty && number == 1 && cycle is not null)
                    {
                        _leafReceipts.TryAdd(p, a);
                        readout = readout with { Suppress = true };
                    }
                    if (a.SkillType == 5 && (a.SkillId is TimedEffectBroadcastPolicy.VajraStrike or TimedEffectBroadcastPolicy.FlowerSeeking
                        || a.SkillId == TimedEffectBroadcastPolicy.GrassSpirit && cycle is not null))
                    {
                        // 一回合闪避按施放者的行动播一次，独立同名头不另起一行。
                        readout = new(0, true, Suppress: true);
                    }
                    if (lightClosing) _cycles.Remove(key);
                    if (number > 0 && a.SkillId is TimedEffectBroadcastPolicy.FireWeakness or lifesavingHair)
                        _cycles.Remove(key);
                    if (a.SkillId == TimedEffectBroadcastPolicy.ShirleyFog && cycle is not null && ShirleyWeakness(cycle)
                        && number == cycle.Windows[0].Turns) _cycles.Remove(key);
                }
                if (readout.Carry && _endedTargets.Contains(key) && (cycle is null || readout.Phase == 0))
                    readout = readout with { Suppress = true };
                _frozen[(signature, occurrence)] = readout; _readouts[(order, p, a.SkillId)] = readout;
            }
            // 225537 R5：混沌潮汐仍报全免，随后海啸的空尾退成部分免疫。两个同源窗口各结算一次。
            if (a.SkillId == TimedEffectBroadcastPolicy.HapuTsunami && (a.MyImbuff & 32768) == 0
                && interruptedGuardOwners?.Contains(p.Uin) != true
                && _readouts.GetValueOrDefault((order, p, a.SkillId)) is { Phase: 1, Suppress: false }
                && (EarlierFullGuard(_guardEvidence.GetValueOrDefault(p)) || EarlierFullGuard(_incomingGuardEvidence.GetValueOrDefault(p)))
                && _cycles.TryGetValue((p, TimedEffectBroadcastPolicy.HapuCurse), out var curse)
                && _round == curse.Start + curse.Windows[0].Turns)
                _notices.Add(new(_round, order - 1, p.Uin, p.Index, TimedEffectBroadcastPolicy.HapuCurse, curse.Windows[0].Turns));
            bool EarlierFullGuard((int Order, ushort Immunity, byte Negative) evidence) =>
                evidence.Order < order && (evidence.Immunity & 32768) != 0;
            if (a.SkillId == 1760 && active && !a.IsMiss) _transformed.Add(p);
            ObserveMazeReplacement(a, p, active, order, model);
            if (active && cat is not null) ObserveLightFollowup(a, p, order, model, cat);
            // 175550 R5：原目标出招时已承受双损，同头击倒伊莱娜仍要保留这次结算。
            if (a.MyUsePp != 0 || a.OtherUsePp != 0)
                foreach (var (effectKey, effectCycle) in _cycles)
                {
                    if (!ExtraPpActionReceipt(a, effectKey.Item1, effectCycle.Target) || effectCycle.Start >= _round
                        || !Present(effectKey.Item1) || !Present(effectCycle.Target)) continue;
                    int effectPhase = (int)(_round - effectCycle.Start);
                    // 175550 R5：双损/额外耗PP 回执所在块同时造成阵亡时，这一轮结算仍要保留；记下触发块。
                    if (effectCycle.Windows.Any(w => IsSustainedExtraPpWindow(effectKey.Item2, w) && effectPhase <= w.Turns))
                        (extraPpContacts ??= new()).TryAdd(effectKey, (order, effectPhase, effectCycle.Target, a));
                }
            if (a.SkillType is 1 or 5 && !CombatModel.IsPpOnlySupplement(a))
            {
                if (Present(p) && _pets.TryGetValue(p, out var sourceReceipt))
                { sourceReceipt.HealingRate = a.MyDetreat; sourceReceipt.ExtraPp = a.MyUsePp != 0; sourceReceipt.StageLock = a.MyIntensify; }
                if (Present(target) && _pets.TryGetValue(target, out var targetReceipt))
                {
                    targetReceipt.HealingRate = a.OtherDetreat;
                    targetReceipt.ExtraPp = a.OtherUsePp != 0;
                    if (a.ConfirmedTargetLock is byte targetLock) targetReceipt.StageLock = targetLock;
                }
            }
            if (a.Weather != 0) _weather = a.Weather;
            if (a.SkillId == 3044 && Present(p) && _cycles.ContainsKey(key)
                && (a.MyImbuff & 0x8000) != 0 && _pets[p].Pps.Length == 4)
                _pets[p].MirageSettlement = (_round, _pets[p].Pps);
            foreach (var f in a.AttackAffects)
            {
                var t = new Pet(f.Id, f.Index);
                // 主段与仅多PP的补包共用效果身份，不能把同一负面/重置应用两遍。
                string effect = JsonSerializer.Serialize(new { a.OffenseId, a.OffenseIndex, a.SkillId, a.SkillType,
                    f.Id, f.Index, f.HpVar, f.ProVars, f.HasAllHp, f.AllSpiritsHp, f.BuffVars, f.ImmunityVars });
                int n = effectOccurrences.GetValueOrDefault(effect); effectOccurrences[effect] = n + 1;
                if (_pets.TryGetValue(t, out var ppShadow) && f.IsPp) ppShadow.Pps = (byte[])f.PpVar.Clone();
                if (!_effectUpdates.Add((effect, n))) continue;
                if (f.BuffVars.Any(status => status.Id == LeechStatus && status.BuffType is 1 or 2))
                {
                    _seedDrains.Remove(t);
                    if (active && a is { SkillId: LeechSeed, IsMiss: false } && t == target && t.Uin != p.Uin
                        && Present(p) && Present(t) && f.BuffVars.Any(status => status is { Id: LeechStatus, BuffType: 1, Cause: 1 }))
                        _seedDrains[t] = new(p, _round, _round, 0);
                }
                if (f.HasHpReceipt())
                    Health(t, f.HpVar.HpLeft, f.HpVar.HpV < 0 ? order : null, order, f);
                if (f.Id != a.OffenseId && f.HpVar.HpV < 0 && (f.HpVar.HitTimes > 0 || !f.IsPp))
                {
                    _damaged.Add(t);
                    damageOrders[t] = order;
                }
                if (f.HpVar.HpV < 0 && f.RestrainType == 1) _hurtSuperEffective.Add(t);
                if (_pets.TryGetValue(t, out var shadow))
                    Stages(shadow, f.ProVars);
                if (f.HasAllHp) for (int i = 0; i < Math.Min(6, f.AllSpiritsHp.Count); i++)
                    Health(new(f.Id, (byte)(i + 1)), f.AllSpiritsHp[i], receiptOrder: order, receipt: f, team: true);
            }
        }
        // 紫岩壁垒的原目标效果位置（没有动作时退回回合尾）。
        int TargetActionOrder(Pet inducedTarget)
        {
            for (int slot = 0; slot < actions.Length; slot++)
                if (actions[slot].OffenseId == inducedTarget.Uin && actions[slot].OffenseIndex == inducedTarget.Index
                    && actions[slot].SkillType is 1 or 5) return slot + 1;
            return actions.Length;
        }
        // 已有主动时沿用技能栏顺序。无主动时，同名结算回执给出这一行在双方行动间的位置。
        // 分包尚未收齐时，只有选招时已确认四槽全空才提前采用该位置。
        int IdleReceiptOrder(Pet self, uint skill)
        {
            if (_actors.GetValueOrDefault(self.Uin).Pet == self
                || !completed && _pets.GetValueOrDefault(self)?.EmptyPpAtRoundStart != true) return 0;
            return Array.FindIndex(actions, a => a.OffenseId == self.Uin && a.OffenseIndex == self.Index
                && a.SkillType == 5 && a.SkillId == skill && !CombatModel.IsPpOnlySupplement(a)) + 1;
        }
        int OwnActionOrder(Pet self, uint skill)
        {
            int receipt = IdleReceiptOrder(self, skill);
            if (receipt > 0) return receipt;
            for (int slot = 0; slot < actions.Length; slot++)
                if (actions[slot].OffenseId == self.Uin && actions[slot].OffenseIndex == self.Index
                    && actions[slot].SkillType == 1) return slot + 1;
            return actions.Length;
        }
        // 205652 R3：千叶的凭证可以先于御临到达；同轮普通结算归入施放者主动后的技能栏排序。
        foreach (var (source, receipt) in _leafReceipts)
        {
            if (!Present(source) || _settledInRound.Contains((source, LeafFlurry)) || HasNumberedReadout(source, LeafFlurry)) continue;
            var actor = _actors.GetValueOrDefault(source.Uin);
            int receiptOrder = IdleReceiptOrder(source, LeafFlurry);
            if (actor.Pet != source && !completed && receiptOrder == 0) continue;
            int after = receiptOrder > 0 ? receiptOrder : actions.Length;
            if (actor.Pet == source)
            {
                var primary = source.Uin == model.MyUin ? myTargetAction : rivalTargetAction;
                int own = primary is not null && primary.OffenseIndex == source.Index ? Array.IndexOf(actions, primary)
                    : Array.FindIndex(actions, a => a.OffenseId == source.Uin && a.OffenseIndex == source.Index
                        && a.SkillType is >= 1 and <= 4 && a.SkillId == actor.Skill);
                after = own >= 0 ? own + 1 : Array.IndexOf(actions, receipt) + 1;
            }
            _notices.Add(new(_round, after, source.Uin, source.Index, LeafFlurry, 1));
        }
        // 并行防控（3146屏障缔造6回合/3147力场庇护5回合）的逐来源模型时钟确认：
        // ObserveTimedEffects 在模型应用本回合之前运行，这里读到的是上一轮结束后的逐来源时钟。
        // 施放起点相同、已结算段数正好等于当前段数，才承认这一来源确实在本回合结算。
        bool FixedGuardStateConfirms(Pet source, uint skill, uint start, int phase)
        {
            var team = source.Uin == model.MyUin ? model.MySpirits : model.RivalSpirits;
            var guard = BattleState.Find(team, source.Index)?.GuardEffects.GetValueOrDefault(skill);
            return guard is { Permanent: false, CountdownUnknown: false, StartedAtRound: > 0 } clock
                && clock.StartedAtRound == start && clock.ElapsedTurns == phase && clock.Turns > 0
                && clock.LastSettledRound + 1 == _round;
        }
        bool SameActiveTypes(uint left, uint right)
        {
            uint Primary(uint uid)
            {
                var candidates = actions.Where(x => x.OffenseId == uid && x.SkillType == 1
                    && x.AttackAffects.Count > 0 && !CombatModel.IsPpOnlySupplement(x)
                    && !_cycles.ContainsKey((new Pet(uid, x.OffenseIndex), x.SkillId)))
                    .Select(x => x.SkillId).Distinct().ToArray();
                return candidates.Length == 1 ? candidates[0] : _actors.GetValueOrDefault(uid).Skill;
            }
            return TimedEffectBroadcastPolicy.SameDamageType(cat?.Skill(Primary(left))?.DamageType,
                cat?.Skill(Primary(right))?.DamageType);
        }
        // 190543 R4：旧砚海防控剩1，原施放者在场且实收完整免疫。规则层将在回合尾清完，
        // 先冻结第3次的播报证据，避免丹青等其它防控窗口改变它的计数。
        foreach (var (owner, pet) in new[] { (model.MyUin, model.MyActive), (model.RivalUin, model.RivalActive) })
        {
            if (pet?.GuardEffects.GetValueOrDefault(MorpheusMechanics.Sea) is not
                { Turns: 1, CountdownUnknown: false, Permanent: false, StartedAtRound: > 0 } prior
                || prior.LastSettledRound + 1 != _round || prior.StartedAtRound + 3 != _round) continue;
            var source = new Pet(owner, (byte)pet.Index);
            if (!Present(source) || interruptedGuardOwners?.Contains(owner) == true
                || _activeStarts.Contains((source, MorpheusMechanics.Sea))
                    && guardFormula?.Resolve(owner, source.Index, MorpheusMechanics.Sea) != 0) continue;
            if ((_guardEvidence.GetValueOrDefault(source).Immunity & 32768) == 0
                && (_incomingGuardEvidence.GetValueOrDefault(source).Immunity & 32768) == 0) continue;
            _notices.Add(new(_round, actions.Length, owner, source.Index, MorpheusMechanics.Sea, 3, IsGuard: true));
        }
        bool HasNumberedReadout(Pet source, uint skill) => _readouts.Any(p =>
            p.Key.Item2 == source && p.Key.Item3 == skill && p.Value.Phase > 0 && !p.Value.Suppress);
        bool OwnSettlementInterrupted(Pet source, uint skill) => interruptedGuardOwners?.Contains(source.Uin) == true
            && _cutoff?.BeforeLethalSlot(source.Uin, source.Index, skill) != true
            && _cutoff?.ActedBeforeFinalStatus(source.Uin, source.Index) != true;
        // 一回合防控独立于锁定目标的四回合减疗，命中和未命中都可获得。
        foreach (var ((source, skill), window) in _namedStarts)
            if (skill == PermanentTargetMarkMechanics.EarthSkill && window.Start + 1 == _round && Present(source)
                && !OwnSettlementInterrupted(source, skill) && (completed || _actors.GetValueOrDefault(source.Uin).Pet == source))
                _notices.Add(new(_round, OwnActionOrder(source, skill), source.Uin, source.Index, skill, 1, IsGuard: true));
        // 完整回合可以没有本侧主动。只在仍有已确认的逐回合效果、且该轮未被打断时补播。
        if (completed && _cutoff?.Interrupted != true)
            foreach (var ((source, skill), window) in _namedStarts)
            {
                if (!Present(source) || _round <= window.Start || OwnSettlementInterrupted(source, skill)) continue;
                int phase = (int)(_round - window.Start);
                bool due = skill switch
                {
                    1636 => phase == 1 && _weather == 7,
                    1771 => phase <= 2 && Present(window.Target),
                    2038 => phase <= 2 && BattleState.Find(source.Uin == model.MyUin
                        ? model.MySpirits : model.RivalSpirits, source.Index)?.Id == 2559,
                    _ => false,
                };
                if (due && !_settledInRound.Contains((source, skill))
                    && !_namedDisplay.Keys.Any(k => k.Source == source && k.Skill == skill)
                    && !_notices.Any(n => n.OwnerUin == source.Uin && n.SourceIndex == source.Index && n.SkillId == skill))
                    _notices.Add(new(_round, OwnActionOrder(source, skill), source.Uin, source.Index, skill, phase));
            }
        if (beforeKnockout is not null)
            foreach (var notice in beforeKnockout)
                if (!HasNumberedReadout(new(notice.OwnerUin, notice.SourceIndex), notice.SkillId))
                    _notices.Add(notice);
        if (lifesavingRecoveries is not null)
            foreach (var (source, (start, afterOrder)) in lifesavingRecoveries)
            {
                if (HasNumberedReadout(source, lifesavingHair)) continue;
                // 真实重施可在回血后发生，保留新窗口，旧窗口独立报第1次。
                if (_cycles.GetValueOrDefault((source, lifesavingHair))?.Start == start)
                    _cycles.Remove((source, lifesavingHair));
                _notices.Add(new(_round, afterOrder, source.Uin, source.Index, lifesavingHair, 1, IsExpiry: true));
            }
        if (mirrorContacts is not null)
            foreach (var (source, (afterOrder, phase, contactTarget, cause)) in mirrorContacts)
                if (!HasNumberedReadout(source, MirrorPhoenixMechanics.Mirror))
                    _notices.Add(new(_round, afterOrder, source.Uin, source.Index, MirrorPhoenixMechanics.Mirror, phase)
                        { CutoffCause = cause, CutoffTarget = (contactTarget.Uin, contactTarget.Index) });
        if (extraPpContacts is not null)
            foreach (var ((source, skill), (afterOrder, phase, contactTarget, cause)) in extraPpContacts)
                if (!HasNumberedReadout(source, skill))
                    _notices.Add(new(_round, afterOrder, source.Uin, source.Index, skill, phase)
                        { CutoffCause = cause, CutoffTarget = (contactTarget.Uin, contactTarget.Index), TargetActionConfirmsEffect = true });

        // 回合尾各专项可能自行推进或关闭窗口。未真正轮到的结算保留到下一轮。
        var beforeFallback = _cutoff?.Interrupted == true ? new Dictionary<(Pet,uint),Cycle>(_cycles) : null;
        // 已确认的来源窗口缺独立头时，按原目标的回复系数或施放者当轮的免疫回执补一条播报。
        foreach (var (key, cycle) in _cycles.ToArray())
        {
            var source = key.Item1; uint skill = key.Item2;
            if (!Present(source)) continue;
            var targetAction = cycle.Target.Uin == model.MyUin ? myTargetAction : rivalTargetAction;
            bool originalTargetAction = targetAction is not null && targetAction.OffenseIndex == cycle.Target.Index
                && targetAction.DefenseId == source.Uin && targetAction.DefenseIndex == source.Index && Present(cycle.Target);
            // 193419莫伊莱和102002乐维已核。其它Boss只在本次干扰已有独立结算时用目标行动补播。
            originalTargetAction &= CanUseTargetAction(skill, cycle);
            if (_round <= cycle.Start || (skill is 2684 or TimedEffectBroadcastPolicy.AbnormalPotion) && _activeStarts.Contains(key)) continue;
            int phase = (int)(_round - cycle.Start);
            bool fullTurn = completed && _cutoff?.Interrupted != true;
            if (skill == MoonFluxMechanics.Oath)
            {
                if (phase > TimedEffectBroadcastPolicy.MoonOathSettlements) _cycles.Remove(key);
                else if (fullTurn && !_settledInRound.Contains(key) && !HasNumberedReadout(source, skill))
                    _notices.Add(new(_round, OwnActionOrder(source, skill), source.Uin, source.Index, skill, phase));
                continue;
            }
            if (skill == SatietyMechanics.Belch)
            {
                if (phase > BelchTurns(source)) _cycles.Remove(key);
                else if (fullTurn && !_settledInRound.Contains(key) && !HasNumberedReadout(source, skill))
                    _notices.Add(new(_round, OwnActionOrder(source, skill), source.Uin, source.Index, skill, phase));
                continue;
            }
            if (skill == TimedEffectBroadcastPolicy.WuShengClarity)
            {
                if (phase > cycle.Windows[0].Turns)
                {
                    _cycles.Remove(key);
                    continue;
                }
                if (_settledInRound.Contains(key) || !completed && !_guardEvidence.ContainsKey(source))
                    continue;
                // 213101：变化招、威力招、无同名回执均按同一个回合时钟播报。
                // 191641 的致死招内已实收回复，仍在战败前播报这一轮。
                var hit = source.Uin == model.MyUin ? myTargetAction : rivalTargetAction;
                bool lethalRecovery = _cutoff?.Interrupted == true
                    && hit is { IsMiss: false, SkillType: 1 } && hit.OffenseIndex == source.Index
                    && TimedEffectBroadcastPolicy.IsWuShengRecoveryFollowup(hit.SkillId)
                    && hit.AttackAffects.Any(f => f.Id == hit.OffenseId && f.Index == hit.OffenseIndex
                        && f.HpVar is { HitTimes: > 0, HpV: > 0 });
                int after = lethalRecovery ? Array.IndexOf(actions, hit!) + 1 : OwnActionOrder(source, skill);
                _notices.Add(new(_round, after, source.Uin, source.Index, skill, phase)
                    { CutoffCause = lethalRecovery ? hit : null });
                continue;
            }
            if (skill == TimedEffectBroadcastPolicy.PurpleBarrier)
            {
                // 125641 R2/R3 没有同名头。两轮自身效果与原目标三轮耗PP共用一个播报编号。
                if (cycle.Windows.All(w => phase > w.Turns))
                {
                    _cycles.Remove(key);
                    continue;
                }
                bool ownTurn = cycle.Windows.Any(w => !w.TargetBound && phase <= w.Turns)
                    && (fullTurn || _guardEvidence.ContainsKey(source) || _incomingGuardEvidence.ContainsKey(source));
                bool targetTurn = Present(cycle.Target) && (fullTurn || _guardEvidence.ContainsKey(cycle.Target))
                    && cycle.Windows.Any(w => w.TargetBound && phase <= w.Turns);
                if (completed && !OwnSettlementInterrupted(source, skill) && !HasNumberedReadout(source, skill)
                    && (ownTurn || targetTurn)
                    && extraPpContacts?.ContainsKey(key) != true)
                    _notices.Add(new(_round, ownTurn ? OwnActionOrder(source, skill) : TargetActionOrder(cycle.Target),
                        source.Uin, source.Index, skill, phase) { FollowsTrigger = !ownTurn });
                continue;
            }
            if (skill == LieMarkMechanics.Words)
            {
                // 223021 R6/R13 连同名空头都没有。增威是否用上与窗口是否经过这一回合分开。
                if (frame.CombatResInfo is not null && (completed || actions.Any(a => a.SkillType == 1)))
                {
                    ReportWordsTurn(source, cycle, actions.Length);
                    if (phase >= cycle.Windows[0].Turns) _cycles.Remove(key);
                }
                continue;
            }
            if (IsInduction(skill, cycle))
            {
                if (skill != 1757 || phase >= cycle.Windows[0].Turns) _cycles.Remove(key);
                continue;
            }
            if (skill == A101GuardMechanics.Skill)
            {
                var prior = BattleState.Find(source.Uin == model.MyUin ? model.MySpirits : model.RivalSpirits, source.Index)?
                    .GuardEffects.GetValueOrDefault(skill);
                int turns = prior is { CountdownUnknown: false, Turns: > 0 } && prior.StartedAtRound == cycle.OpenedAt
                    ? Math.Clamp(prior.ElapsedTurns - 1 + prior.Turns,
                        TimedEffectBroadcastPolicy.A101MinimumTurns, TimedEffectBroadcastPolicy.A101MaximumTurns)
                    : TimedEffectBroadcastPolicy.A101MinimumTurns;
                var ownEvidence = _guardEvidence.GetValueOrDefault(source);
                var incomingEvidence = _incomingGuardEvidence.GetValueOrDefault(source);
                // 缺同名头时只使用原施放位实收的双免。第四次还须有独立头或用前已确认四轮。
                if (completed && !OwnSettlementInterrupted(source, skill)
                    && cycle.LastTrigger != _round && cycle.Triggers < turns && !HasNumberedReadout(source, skill)
                    && (HasA101Immunity(ownEvidence.Immunity, ownEvidence.Negative)
                        || HasA101Immunity(incomingEvidence.Immunity, incomingEvidence.Negative)))
                    _notices.Add(new(_round, OwnActionOrder(source, skill), source.Uin, source.Index, skill, AdvanceA101(source, cycle)));
                continue;
            }
            if (skill == TimedEffectBroadcastPolicy.DemonShield)
            {
                // 221741/222406 R8 没有本招头，前四次已逐轮确认。有同名尾时由该块判定末次。
                if (completed && !OwnSettlementInterrupted(source, skill)
                    && cycle.LastTrigger != _round && cycle.Triggers < TimedEffectBroadcastPolicy.DemonShieldFinalPhase
                    && (cycle.Triggers < TimedEffectBroadcastPolicy.DemonShieldFinalPhase - 1
                        || !actions.Any(a => a.OffenseId == source.Uin && a.OffenseIndex == source.Index && a.SkillId == skill))
                    && actions.Any(a => a.SkillType is 1 or 3 && !CombatModel.IsPpOnlySupplement(a)
                        && (a.OffenseId == source.Uin && a.OffenseIndex == source.Index
                            || a.DefenseId == source.Uin && a.DefenseIndex == source.Index))
                    && !HasNumberedReadout(source, skill))
                    _notices.Add(new(_round, OwnActionOrder(source, skill), source.Uin, source.Index, skill, AdvanceDemonShield(key, cycle)));
                continue;
            }
            if (skill == PressureOneHp.Armor)
            {
                // 献祭与成盾已经在主动块确认。之后按完整回合编号，盾会在同回合受击时消耗。
                int turns = cycle.Windows[0].Turns;
                if (completed && phase <= turns && cycle.LastTrigger != _round && !OwnSettlementInterrupted(source, skill))
                {
                    _notices.Add(new(_round, OwnActionOrder(source, skill), source.Uin, source.Index, skill, phase));
                    _cycles[key] = cycle with { LastTrigger = _round };
                }
                if (phase > turns || phase == turns && completed) _cycles.Remove(key);
                continue;
            }
            if (skill == TimedEffectBroadcastPolicy.FeatherDust)
            {
                // 化羽归尘没有多回合结算条目，按用户口径：主动使用后的下一回合播一次“触发第1次隐式结算”。
                // 下一回合没有其它来源时也必须有这一条；若同轮已有真实同名头并已编号，这里不重复。
                if (phase == 1 && cycle.LastTrigger != _round && !HasNumberedReadout(source, skill)
                    && !OwnSettlementInterrupted(source, skill))
                {
                    int at = _guardEvidence.TryGetValue(source, out var ownEvidence) ? ownEvidence.Order
                        : _incomingGuardEvidence.TryGetValue(source, out var incomingEvidence) ? incomingEvidence.Order
                        : actions.Length;
                    _notices.Add(new(_round, at, source.Uin, source.Index, skill, 1));
                }
                _cycles.Remove(key);
                continue;
            }
            if (skill == TimedEffectBroadcastPolicy.FlameShadow)
            {
                // 残焰幻影两段：宝典“2回合内每回合至多1次烧伤触发 + 2回合后清除自身护盾”。
                // 175053 R2（不灭之炎后的1650 type5头）有独立头时由该块编号；R3/R7/R8 这类
                // 没有同名头的自然回合仍按窗口补“第1次/第2次”，播完第2段移除窗口。
                if (phase <= TimedEffectBroadcastPolicy.FlameShadowImplicitTurns && !HasNumberedReadout(source, skill)
                    && !OwnSettlementInterrupted(source, skill))
                {
                    int at = _guardEvidence.TryGetValue(source, out var flameOwn) ? flameOwn.Order
                        : _incomingGuardEvidence.TryGetValue(source, out var flameIncoming) ? flameIncoming.Order
                        : actions.Length;
                    _notices.Add(new(_round, at, source.Uin, source.Index, skill, phase));
                }
                if (phase >= TimedEffectBroadcastPolicy.FlameShadowImplicitTurns) _cycles.Remove(key);
                continue;
            }
            if (skill == TimedEffectBroadcastPolicy.Coercion)
            {
                // 诱导沿用上方的实收动作，禁锢结算统一由 SealMechanics 在回合末交付。
                if (phase >= TimedEffectBroadcastPolicy.CoercionSealPhases) _cycles.Remove(key);
                continue;
            }
            if (skill is TimedEffectBroadcastPolicy.GrassSpirit or TimedEffectBroadcastPolicy.VajraStrike or TimedEffectBroadcastPolicy.FlowerSeeking)
            {
                // 200015 R4：先收到对手的动作，随后武王使用知行合一；金刚绝命没有独立结算头。
                if (!completed && _actors.GetValueOrDefault(source.Uin).Pet != source && IdleReceiptOrder(source, skill) == 0) continue;
                if (phase == 1 && !HasNumberedReadout(source, skill)
                    && !OwnSettlementInterrupted(source, skill))
                {
                    _notices.Add(new(_round, OwnActionOrder(source, skill), source.Uin, source.Index, skill, 1));
                }
                _cycles.Remove(key);
                continue;
            }
            if (skill == 2997)
            {
                // 七控快照仅能佐证前两次。末次看同源收尾头，或由连段层按已确认的第3段收尾。
                bool observedGuard = TimedEffectBroadcastPolicy.HasFoxBellControl(_guardEvidence.GetValueOrDefault(source).Immunity)
                    || TimedEffectBroadcastPolicy.HasFoxBellControl(_incomingGuardEvidence.GetValueOrDefault(source).Immunity);
                if (phase < TimedEffectBroadcastPolicy.FoxBellImplicitSettlements && observedGuard
                    && !HasNumberedReadout(source, skill))
                    _notices.Add(new(_round, actions.Length, source.Uin, source.Index, skill, phase));
                continue;
            }
            int afterOrder;
            bool targetHealingReceipt = false;
            // 200732 R2：实收大品主动且该轮完整结算，救命毫毛只缺独立收尾头。
            if (skill == lifesavingHair && phase == 1 && completed
                && _lifesavingFollowups.Contains(source))
                afterOrder = actions.Length;
            // 204601 R5/R11：禁制还在，海啸的一轮到期被全免快照覆盖。只补相邻完成轮的原施放位。
            else if (skill == TimedEffectBroadcastPolicy.HapuTsunami && phase == 1 && completed
                && interruptedGuardOwners?.Contains(source.Uin) != true
                && _cycles.TryGetValue((source, TimedEffectBroadcastPolicy.HapuCurse), out var hapuCurse)
                && _round <= hapuCurse.Start + hapuCurse.Windows[0].Turns
                && ((_guardEvidence.GetValueOrDefault(source).Immunity
                    | _incomingGuardEvidence.GetValueOrDefault(source).Immunity) & 32768) != 0)
                afterOrder = actions.Length;
            else if (skill == TimedEffectBroadcastPolicy.DawnFlow && phase == 1 && completed
                // 102150 R9：本侧主动灼霞只有自身PP快照，对方仍对原施放位实际出招。
                && interruptedGuardOwners?.Contains(source.Uin) != true && (_actors.GetValueOrDefault(source.Uin).Pet == source
                    || _incomingGuardEvidence.ContainsKey(source))
                && !actions.Any(a => a.OffenseId == source.Uin && a.OffenseIndex == source.Index && a.SkillId == skill))
                afterOrder = actions.Length;
            else if (skill == TimedEffectBroadcastPolicy.ShirleyFog && phase <= cycle.Windows[0].Turns
                && completed && !cycle.WeaknessRetained && Present(cycle.Target)
                && interruptedGuardOwners?.Contains(source.Uin) != true
                && actions.Any(a => a.SkillType is 1 or 3 && !CombatModel.IsPpOnlySupplement(a)
                    && (a.OffenseId == source.Uin && a.OffenseIndex == source.Index
                        && a.DefenseId == cycle.Target.Uin && a.DefenseIndex == cycle.Target.Index
                        || a.OffenseId == cycle.Target.Uin && a.OffenseIndex == cycle.Target.Index
                        && a.DefenseId == source.Uin && a.DefenseIndex == source.Index)
                    && (cycle.Windows[0].Trigger == C.ShirleyFogWeakness || cycle.TargetHealingRate > 0
                        && (a.OffenseId == source.Uin ? a.OtherDetreat : a.MyDetreat) == cycle.TargetHealingRate)))
                afterOrder = actions.Length;
            else if (skill == MorpheusMechanics.Sea && phase == 1)
            {
                // 092839 R2：连续主动砚海会刷新双抗。仅收到对方行动时，等本方行动或完整回合再决定。
                // 新目标三回合防控由独立的防控计数播报。
                if (_activeStarts.Contains(key) || !fullTurn && !_guardEvidence.ContainsKey(source)) continue;
                int receipt = Array.FindIndex(actions, a => a.OffenseId == source.Uin && a.OffenseIndex == source.Index
                    && a.SkillId == skill && a.SkillType == 5);
                afterOrder = receipt >= 0 ? receipt + 1 : OwnActionOrder(source, skill);
            }
            // 194921 R5：双损随双方的行动头回传，无独立庸惟结算头。
            else if (skill == TimedEffectBroadcastPolicy.FireDoublePp && phase <= cycle.Windows[0].Turns
                && Present(cycle.Target) && actions.Any(a => a is { SkillType: 1, MyUsePp: not 0, OtherUsePp: not 0 }
                    && !CombatModel.IsPpOnlySupplement(a)
                    && (a.OffenseId == source.Uin && a.OffenseIndex == source.Index
                        && a.DefenseId == cycle.Target.Uin && a.DefenseIndex == cycle.Target.Index
                        || a.OffenseId == cycle.Target.Uin && a.OffenseIndex == cycle.Target.Index
                        && a.DefenseId == source.Uin && a.DefenseIndex == source.Index)))
                afterOrder = actions.Length;
            else if (originalTargetAction && cycle.Windows.FirstOrDefault(w => phase <= w.Turns && (w.TargetActionReceipt
                    || w.HealingReceipt && cycle.TargetHealingRate > 0 && targetAction!.MyDetreat == cycle.TargetHealingRate)) is { } targetWindow)
            {
                // 优先显示独立头和已识别的折叠结算。缺头时按原目标此次实际行动的状态补一行。
                afterOrder = Array.IndexOf(actions, targetAction!) + 1;
                // 224541 R8：对手先出招时已经带着减疗。月影圣火另有在场判定。
                targetHealingReceipt = targetWindow.HealingReceipt && skill != FlightDanceMechanics.Fire;
            }
            else if (skill == TimedEffectBroadcastPolicy.ColdMelody && phase == 1 && fullTurn
                && cycle.Windows.Any(w => w.Effect == "evasion") && extraPpContacts?.ContainsKey(key) != true
                && !_settledInRound.Contains(key))
                afterOrder = OwnActionOrder(source, skill);
            else if (skill == 1426 && cycle.Windows.All(w => !w.TargetBound)
                && phase <= cycle.Windows[0].Turns && completed
                && _guardEvidence.TryGetValue(source, out var ownMove))
                // 原目标离场后，只按施放者自己的行动续报自身虚弱；替补行动不能代触发。
                afterOrder = ownMove.Order;
            else if (damageOrders.TryGetValue(source, out int damageOrder)
                && cycle.Windows.Any(w => w.IncomingDamageReceipt && phase < w.Turns))
                afterOrder = damageOrder;
            else if (fullTurn && !cycle.WeaknessRetained && CanUseTargetAction(skill, cycle)
                && cycle.Windows.Any(w => w.SettlesEachRound && phase <= w.Turns && (!w.TargetBound || Present(cycle.Target))))
                afterOrder = OwnActionOrder(source, skill);
            else
            {
                if (OwnSettlementInterrupted(source, skill)) continue;
                bool evidenced = _guardEvidence.TryGetValue(source, out var evidence)
                    || _incomingGuardEvidence.TryGetValue(source, out evidence);
                // 固定防控（如屏障缔造3146/力场庇护3147）按逐来源模型时钟补缺：两个防控窗口并行时，
                // 共享的当场免疫掩码只反映其中一侧，不能拿它决定长窗口最后一次是否该播。
                bool useDuration = completed && _cutoff?.Interrupted != true
                    && cycle.Windows.Any(w => w.UseGuardDuration && phase <= w.Turns)
                    && !(ControlGuard.PausesAfterMiss(skill) && actions.Any(a => a.OffenseId == source.Uin
                        && a.OffenseIndex == source.Index && a.IsMiss));
                bool fixedGuardConfirmed = (useDuration || !evidenced && TimedEffectBroadcastPolicy.UsesPerSourceGuardClock(skill))
                    && FixedGuardStateConfirms(source, skill, cycle.OpenedAt, phase);
                if (!evidenced && !fixedGuardConfirmed) continue;
                if (!cycle.Windows.Any(w => w.GuardReceipt)) continue;
                if (evidenced && !fixedGuardConfirmed)
                {
                    bool endingSteelGuard = skill == GaruruMissileMechanics.Guard && (evidence.Immunity & 32768) != 0
                        && BattleState.Find(source.Uin == model.MyUin ? model.MySpirits : model.RivalSpirits, source.Index)?
                            .GuardEffects.GetValueOrDefault(skill) is { Turns: 1, CountdownUnknown: false, Permanent: false } ending
                        && ending.StartedAtRound == cycle.OpenedAt && ending.LastSettledRound + 1 == _round;
                    if (!cycle.Windows.Any(w => w.GuardReceipt && (w.MinimumTurns > phase || endingSteelGuard && phase == w.Turns)
                        && (w.Effect == "negative-immunity" ? evidence.Negative == 1 : (evidence.Immunity & 32768) != 0))) continue;
                }
                afterOrder = evidenced ? evidence.Order : actions.Length;
            }
            if (HasNumberedReadout(source, skill)) continue;
            _notices.Add(new(_round, afterOrder, source.Uin, source.Index, skill, phase)
                { TargetActionConfirmsEffect = targetHealingReceipt });
            if (skill == lifesavingHair || skill == TimedEffectBroadcastPolicy.ShirleyFog
                && ShirleyWeakness(cycle) && phase == cycle.Windows[0].Turns) _cycles.Remove(key);
        }

        foreach (var (key, value) in _readouts)
            if (value is { Carry: true, Suppress: false, Phase: > 0 }) _settledInRound.Add((key.Item2,key.Item3));
        if (_cutoff is { Interrupted: true } boundary)
            _notices.RemoveAll(n => !boundary.AllowsNotice(n));
        foreach (var n in _notices)
            if (!(n.IsGuard && n.SkillId == PermanentTargetMarkMechanics.EarthSkill))
                _settledInRound.Add((new(n.OwnerUin,n.SourceIndex),n.SkillId));
        if (beforeFallback is not null)
            foreach (var (key, cycle) in beforeFallback)
                if (!_settledInRound.Contains(key)) _cycles[key] = cycle;
        // 与 CombatModel 的结算尾覆盖口径一致。下一块只从实收绝对魔防接续，初始默认0没有证明力。
        if (frame.CombatResInfo is not null && frame.Spirit0Uid != frame.Spirit1Uid
            && (order > 0 || frame.Blocks.Any(block => block.Kind == FightBlockKind.Buff)))
        {
            CaptureMagicDefense(frame.Spirit0Uid, frame.Spirit0Base.Md);
            CaptureMagicDefense(frame.Spirit1Uid, frame.Spirit1Base.Md);
        }

        void CaptureMagicDefense(uint owner, sbyte value)
        {
            if (!Known(owner) || !_field.TryGetValue(owner, out byte index)) return;
            var pet = new Pet(owner, index);
            if (!Present(pet) || !_pets.TryGetValue(pet, out var shadow)) return;
            var entry = BattleState.Find(owner == model.MyUin ? model.MySpirits : model.RivalSpirits, index);
            if (entry is not { TalentId: 109, TalentLevel: > 0 }) return;
            _magicDefenseAnchors[pet] = _round;
            shadow.Stages[3] = Math.Clamp((int)value, -6, 6);
        }

        bool RefundsOtherOwnPp(AttackResInfo a, Pet p)
        {
            var pet = BattleState.Find(p.Uin == model.MyUin ? model.MySpirits : model.RivalSpirits, p.Index);
            if (pet is null || !_pets.TryGetValue(p, out var before)) return false;
            return a.AttackAffects.Any(f => f.Id == p.Uin && f.Index == p.Index && f.IsPp
                && Enumerable.Range(0, Math.Min(pet.SkillIds.Length, Math.Min(before.Pps.Length, f.PpVar.Length)))
                    .Any(i => pet.SkillIds[i] != 0 && pet.SkillIds[i] != a.SkillId && f.PpVar[i] > before.Pps[i]));
        }

        bool HasNamedRefund(AttackResInfo a, Pet p, bool checkLoss)
        {
            var pet = BattleState.Find(p.Uin == model.MyUin ? model.MySpirits : model.RivalSpirits, p.Index);
            if (pet is null || !_pets.TryGetValue(p, out var shadow) || shadow.Pps.Length != 4) return false;
            int slot = pet.PanelSkillSlot(a.SkillId);
            if (slot < 0) return false;
            var prior = shadow.MirageSettlement.Round + 1 == _round && shadow.MirageSettlement.Pps is { Length: 4 } last
                ? last : shadow.PreviousRoundPps;
            if (checkLoss && (prior.Length != 4 || Enumerable.Range(0, 4)
                    .Where(i => i != slot).Sum(i => prior[i] - shadow.Pps[i]) < 6)) return false;
            int usedSlot = _actors.TryGetValue(p.Uin, out var actor) && actor.Pet == p && actor.Skill != a.SkillId
                ? pet.PanelSkillSlot(actor.Skill) : -1;
            // 正式主动已消耗的那一格可以持平；其余三格须实增（霞姿允许满格）。
            return a.AttackAffects.Any(f => f.Id == p.Uin && f.Index == p.Index && f.IsPp && f.PpVar.Length == 4
                && Enumerable.Range(0, 4).All(i => f.PpVar[i] == shadow.Pps[i] + 1
                    || f.PpVar[i] == shadow.Pps[i] && (i == usedSlot && shadow.Pps[i] > 0
                        || checkLoss && cat?.Skill(pet.SkillIds[i])?.PpMax == f.PpVar[i]))
                && Enumerable.Range(0, 4).Any(i => f.PpVar[i] > shadow.Pps[i]));
        }

        bool HasThoughtLimitStart(AttackResInfo a, Pet p)
        {
            if (!_pets.TryGetValue(p, out var before) || before.Pps.Length != 4) return false;
            var own = a.AttackAffects.Where(f => f.Id == p.Uin && f.Index == p.Index).ToArray();
            return own.Sum(f => f.ProVars.Pa) == 1 && own.Sum(f => f.ProVars.Ma) == 1
                && own.Any(f => f.IsPp && f.PpVar.Length == 4
                    && Enumerable.Range(0, 4).All(i => f.PpVar[i] == before.Pps[i] + 1));
        }
    }

    private void EndNamedReceipts(Pet leaving)
    {
        if (_namedStarts.Count == 0) return;
        foreach (var (key, window) in _namedStarts.ToArray())
            if (key.Source == leaving || key.Skill != 1636 && window.Target == leaving) _namedStarts.Remove(key);
    }

    private int ObserveNamedReceipt(AttackResInfo a, Pet source, Pet target, CombatModel model, bool selected, bool spent,
        bool otherMove)
    {
        var key = (source, a.SkillId);
        var foe = a.AttackAffects.Where(f => f.Id == target.Uin && f.Index == target.Index).ToArray();
        var own = a.AttackAffects.Where(f => f.Id == source.Uin && f.Index == source.Index).ToArray();
        var pet = BattleState.Find(source.Uin == model.MyUin ? model.MySpirits : model.RivalSpirits, source.Index);
        if (pet is null) return 0;
        bool selfRecovery = a.SkillId == 2038 && pet.Id == 2559;
        bool anchored = _namedStarts.TryGetValue(key, out var window) && _round > window.Start
            && (a.SkillId == 1636 || selfRecovery || window.Target == target);
        if (a.SkillId == 1771)
        {
            if (a.SkillType == 1 && own.Any(f => f.ProVars.Ma == -1)
                && (selected || foe.Any(f => f.HpVar is { HitTimes: > 0, HpV: < 0 })))
                _namedStarts[key] = (target, _round);
            else if (anchored && !selected)
            {
                uint phase = _round - window.Start;
                if (phase is 1 or 2 && a.SkillType == 5 || phase == 3 &&
                    foe.Any(f => f.HpVar is { HitTimes: > 0, HpV: -9999 })) return (int)phase;
            }
            return 0;
        }
        if (a.SkillId == 1636)
        {
            if (a is { Weather: 7, SkillBgFlag: 6 } && (selected || own.Any(f => f.ProVars.Ve == -2)))
                _namedStarts[key] = (target, _round);
            else if (anchored && _round - window.Start == 2 && _weather == 7 && !selected && !spent
                && pet.MaxHp > 0 && own.Any(f => f.HpVar.HitTimes > 0 && (f.HpVar.HpV == pet.MaxHp / 2
                    || a.MyDetreat > 0 && f.HpVar.HpV == pet.MaxHp / 2 * a.MyDetreat / 100))
                && own.Any(f => f.ProVars.Md == 2) && own.Any(f => f.IsPp)) return 2;
            return 0;
        }
        if (a.SkillId == 3898)
        {
            // 命中时记录顺位并删对手技能；下下轮的同名头改为固伤及自身魔攻+2。
            if (foe.Any(f => f.HpVar.HitTimes > 0) && (foe.Any(f => f.IsPp)
                || own.Any(f => f.ProVars.Ma < 0) && !own.Any(f => f.ProVars.Ma > 0)))
                _namedStarts[key] = (target, _round);
            else if (anchored && _round - window.Start == 2 && !selected && !spent
                && foe.Any(f => f.HpVar is { HitTimes: > 0, HpV: < 0 }) && own.Any(f => f.ProVars.Ma == 2))
                return 1;
            return 0;
        }
        int slot = pet.PanelSkillSlot(a.SkillId);
        if (pet.MaxHp <= 0 || slot is < 0 or >= 4) return 0;
        var pps = own.Where(f => f.IsPp && f.PpVar.Length == 4).Select(f => f.PpVar).ToArray();
        // 上一轮有真实施放/扣除本招，此头回复自身一成精力并回其他格。已空的本招不能再次主动。
        if ((!anchored || selected || spent) && (a.OtherImbuff == 8191 || (a.OtherImbuff & 0x8080) != 0)
            && (selected || spent) && pps.Length > 0
            && own.Any(f => f.HpVar.HitTimes > 0 && (!selfRecovery || f.HpVar.HpV == pet.MaxHp / 10)))
            _namedStarts[key] = (selfRecovery ? source : target, _round);
        else if (anchored && _round - window.Start <= 2 && !selected && !spent
            && _pets[source].Pps is { Length: 4 } before && pps.Length == 1 && pps[0][slot] == before[slot]
            && (before[slot] == 0 || pet.Id == 2559 && (otherMove
                || source.Uin == model.MyUin && model.ContinuationActions.ConfirmedOtherSkill(_round, source.Index, a.SkillId)))
            && own.Any(f => f.HpVar.HitTimes > 0 && f.HpVar.HpV == pet.MaxHp / 10)
            && Enumerable.Range(0, 4).All(i => pps[0][i] == before[i] || i != slot && pps[0][i] == before[i] + 1)
            && (Enumerable.Range(0, 4).Any(i => pps[0][i] > before[i]) || pet.Id == 2559))
            return (int)(_round - window.Start);
        return 0;
    }

    private void ObserveMazeReplacement(AttackResInfo a, Pet caster, bool active, int order, CombatModel model)
    {
        const uint mazeSkill = TimedEffectBroadcastPolicy.RabbitMaze;
        if (active && a is { SkillId: mazeSkill, SkillType: 1, IsHurt: true, IsMiss: false, SkillBgFlag: 6, Weather: 14, MyImdebuff: 1 }
            && (a.MyImbuff & 0x8000) != 0) _mazeStarts[caster] = _round;

        // 105408 R14/R18：摇舸清除已存在的迷宫，块内另列原兔的魔防+1。
        if (_mazeStarts.Count == 0 || _weather != 14 || a is not { SkillType: 1 or 5, IsMiss: false, Weather: not (0 or 14) }) return;
        foreach (var (source, start) in _mazeStarts.ToArray())
        {
            _mazeStarts.Remove(source);
            if (source.Uin == caster.Uin || !Present(source) || _round >= start + 6) continue;
            var pet = BattleState.Find(source.Uin == model.MyUin ? model.MySpirits : model.RivalSpirits, source.Index);
            if (pet is not { TalentId: 109, TalentLevel: > 0 } || !a.AttackAffects.Any(af => IsSeparateMagicDefenseGain(af, source))
                || !ObservedMazeReplacement(a, caster, source)) continue;
            _notices.Add(new(_round, order, source.Uin, source.Index, mazeSkill, 1,
                Kind: BroadcastContinuationKind.ConditionalSettlement) { CutoffCause = a });
        }
    }

    private static bool IsSeparateMagicDefenseGain(AttackAffect effect, Pet target) =>
        effect.Id == target.Uin && effect.Index == target.Index && !effect.IsPp && !effect.HasAllHp
        && effect.HpVar is { HitTimes: 0, HpV: 0 } && effect.BuffVars.Count == 0 && effect.ImmunityVars.Count == 0
        && effect.ProVars == new SpiritProps(0, 0, 0, 1, 0, 0, 0, 0);

    private bool ObservedMazeReplacement(AttackResInfo action, Pet caster, Pet rabbit)
    {
        if (action is { SkillId: 3932 or 2796 or 2674 or 3405 or 3812, Weather: 100 }
            or { SkillId: 2646 or 3602, Weather: 8, SkillBgFlag: 6 }
            or { SkillId: 3598, Weather: 8 or 13, SkillBgFlag: 6 }
            or { SkillId: 3225, Weather: 9 or 13, SkillBgFlag: 6 }
            or { SkillId: 3309 or 3402, Weather: 9, SkillBgFlag: 6 }
            or { SkillId: 3489, Weather: 16, SkillBgFlag: 6 }
            or { SkillId: 1756, Weather: 16, SkillBgFlag: 5 }
            or { SkillId: 3910 or 3896, Weather: 24, SkillBgFlag: 6 }
            or { SkillId: 2004, Weather: 11, SkillBgFlag: 5 }
            or { SkillId: 3267 or 2412 or 3694, Weather: 11, SkillBgFlag: 6 }
            or { SkillId: 3696, Weather: 11, SkillBgFlag: 3 }
            or { SkillId: 3270 or 3839, Weather: 11, SkillBgFlag: 4 }
            or { SkillId: 2710, Weather: 5, SkillBgFlag: 6 }
            or { SkillId: 3044, Weather: 19, SkillBgFlag: 6 }
            or { SkillId: 3047, Weather: 19, SkillBgFlag: 3 }
            or { SkillId: TimedEffectBroadcastPolicy.AnuraniBook, Weather: 21, SkillBgFlag: >= 1 and <= 3 }
            or { SkillId: 3676, Weather: 21, SkillBgFlag: 6 }) return true;

        // 101010 R36：亡灵续曲的阵亡效果合在借尸块。225327 R22：原有沐兰在含英威力前开出五轮芬芳。
        if (action is { SkillId: 1284, Weather: 21, SkillBgFlag: 2 }
            && _previous.GetValueOrDefault(caster) == ContinuationMechanics.Requiem
            && action.AttackAffects.Any(af => af.Id == caster.Uin && af.Index == caster.Index
                && af.HpVar is { HitTimes: > 0, HpV: < 0, HpLeft: 0 })) return true;
        if (action is { SkillId: 3492, Weather: 16, SkillBgFlag: 5 }
            && _cycles.TryGetValue((caster, 3489u), out var orchid) && _round < orchid.Start + 6) return true;

        // 164032/163644：从实收绝对魔防0起，浪涌或蓄力复位无法单独产生+1。
        if (action is not ({ SkillId: 3633, Weather: 100 } or { SkillId: 3277, Weather: 8, SkillBgFlag: 4 })
            || !_magicDefenseAnchors.TryGetValue(rabbit, out uint anchor) || _round - anchor > 1
            || !_pets.TryGetValue(rabbit, out var before)) return false;
        var changes = action.AttackAffects.Where(af => af.Id == rabbit.Uin && af.Index == rabbit.Index && af.ProVars.Md != 0)
            .Select(af => af.ProVars.Md).ToArray();
        return before.Stages[3] == 0 && changes is [1]
            // 184036 R28：正魔防1被浪涌重置、再降1，最终一条+1另归蹁若。
            || action.SkillId == 3633 && before.Stages[3] == 1 && changes is [-1, -1, 1];
    }

    private void ObserveLightFollowup(AttackResInfo action, Pet caster, int order, CombatModel model, CombatCatalog cat)
    {
        const int lightAttribute = 18;
        if (action.SkillId != RefractionMechanics.Light && !_lightPending.Contains(caster)) return;
        if (cat.Skill(action.SkillId)?.Property != lightAttribute) return;
        var team = caster.Uin == model.MyUin ? model.MySpirits : model.RivalSpirits;
        var source = BattleState.Find(team, caster.Index);
        if (_lightPending.Remove(caster)
            && action is { SkillId: RefractionMechanics.Rainbow, Weather: 22, SkillBgFlag: 6, IsMiss: false })
        {
            // 140825 R65：幻彩主动后，同块最后一笔独立固伤等于场下属性总数×15。
            var bench = team.Where(pet => pet.Index != caster.Index).Select(pet => cat.Spirit(pet.Id)?.Features).ToArray();
            if (bench.Length > 0 && bench.All(features => features is { Length: > 0 } && features.All(id => id > 0)))
            {
                int expected = 15 * bench.Sum(features => features!.Length);
                var lastDamage = action.AttackAffects.LastOrDefault(effect => effect.Id == action.DefenseId
                    && effect.Index == action.DefenseIndex && !effect.IsPp && effect.HpVar is { HitTimes: > 0, HpV: < 0 });
                if (lastDamage?.HpVar is { HitTimes: 1 } hp && hp.HpV == -expected)
                    _notices.Add(new(_round, order, caster.Uin, caster.Index, RefractionMechanics.Light, 1, Kind: BroadcastContinuationKind.ConditionalSettlement));
            }
        }
        if (action.SkillId != RefractionMechanics.Light || action.IsMiss || source is null || source.SkillIds.Length != 4) return;
        var properties = source.SkillIds.Select(id => cat.Skill(id)?.Property ?? 0).Distinct().ToArray();
        if (properties.Length <= 2 && properties.All(id => id > 0)) _lightPending.Add(caster);
    }
    internal int NamedDisplayNumber(SkillCastEvent cast) => cast.Round == _round
        ? _namedDisplay.GetValueOrDefault((cast.Order, new(cast.CasterUin, cast.CasterIndex), cast.SkillId)) : 0;
    internal bool FirstNamedDisplay(SkillCastEvent cast) => _namedDisplayed.Add((new(cast.CasterUin, cast.CasterIndex), cast.SkillId));
    internal int? CarryPhase(SkillCastEvent cast, BattleState state, out bool suppressed)
    {
        suppressed = false;
        int named = NamedDisplayNumber(cast);
        if (named > 0) return named;
        if (cast.Round != _round || !_readouts.TryGetValue((cast.Order, new(cast.CasterUin, cast.CasterIndex), cast.SkillId), out var r))
            return null;
        var team = cast.CasterUin == state.MyUin ? state.MySpirits : state.RivalSpirits;
        if (RecastAfterSettlement(r, cast, BattleState.Find(team, cast.CasterIndex)?.Guards)) return 0;
        suppressed = r.Suppress;
        return r.Carry && !r.Suppress ? r.Phase : 0;
    }

    private static bool RecastAfterSettlement(Readout r, SkillCastEvent cast, IEnumerable<GuardState>? guards) =>
        r.RecastAfterCarry && cast.SkillType == 1 && guards?.Any(g => g.SkillId == cast.SkillId
            && g.StartedAtRound == cast.Round && g.LastSettledRound == cast.Round && g.ElapsedTurns == 1
            && TimedEffectBroadcastPolicy.HasConfirmedGuardWindow(g)) == true;

    internal SkillCastEvent WithReadout(SkillCastEvent cast, BattleState state)
    {
        int named = NamedDisplayNumber(cast);
        if (named > 0)
            return cast with { ImplicitPhase = named, ImplicitContinuation = true, ContinuationPhaseUnknown = false,
                IsImplicitExpiry = false, ShowActivePhase = false, SuppressContinuationCast = false,
                ContinuationKind = BroadcastContinuationKind.ImplicitSettlement };
        if (cast.Round != _round || !_readouts.TryGetValue((cast.Order, new(cast.CasterUin, cast.CasterIndex), cast.SkillId), out var r))
        {
            // 已有规则层确认的折叠天动，只转换其显示；内部减疗/抓瞎时钟保持原值。
            return cast.SkillId == 2436 && cast.ImplicitContinuation && cast.ImplicitPhase is > 1
                ? cast with { ImplicitPhase = cast.ImplicitPhase - 1,
                    ContinuationKind = BroadcastContinuationKind.ImplicitSettlement } : cast;
        }
        // 同名技能的虚弱条件未成立时，独立确认的防控仍可按自己的来源播报。
        var team = cast.CasterUin == state.MyUin ? state.MySpirits : state.RivalSpirits;
        var source = new Pet(cast.CasterUin,cast.CasterIndex);
        var guards = BattleState.Find(team,cast.CasterIndex)?.Guards;
        if (RecastAfterSettlement(r, cast, guards))
        {
            bool first = _activeStarts.Add((source,cast.SkillId));
            if (first && _cycles.TryGetValue((source,cast.SkillId),out var previous))
                _cycles[(source,cast.SkillId)] = previous with { Start=cast.Round,Paused=0,Target=new(cast.TargetUin,cast.TargetIndex) };
            return cast with { ImplicitPhase=0,ImplicitContinuation=false,ContinuationPhaseUnknown=false,
                IsImplicitExpiry=false,ShowActivePhase=false,SuppressContinuationCast=!first,
                ContinuationKind=BroadcastContinuationKind.ImplicitSettlement };
        }
        // 独立确认的结算优先于同招的防控余期，例如杀戮律动的第四轮双损。
        if (r.Carry && r.Kind == BroadcastContinuationKind.ImplicitSettlement
            && cast.SkillId is not (TimedEffectBroadcastPolicy.DragonHorse or A101GuardMechanics.Skill or SatietyMechanics.Belch)
            && (cast.SkillId is not (NightKingMechanics.Flame or PermanentTargetMarkMechanics.RhythmSkill or 2646 or 2647 or 2997)
                || r.Phase == 0) && guards?.Any(g =>
            g.SkillId == cast.SkillId && g.ElapsedTurns > 1 && g.LastSettledRound == cast.Round
            && TimedEffectBroadcastPolicy.HasConfirmedGuardWindow(g)) == true)
            return cast with { ImplicitPhase = null, ContinuationPhaseUnknown = false,
                IsImplicitExpiry = false, SuppressContinuationCast = false,
                ContinuationKind = BroadcastContinuationKind.ImplicitSettlement };
        return cast with { ImplicitPhase = r.Phase, ImplicitContinuation = r.Carry,
            ContinuationPhaseUnknown = r.Carry && r.Phase == 0 && cast.SkillId != LieMarkMechanics.Mask, IsImplicitExpiry = false,
            ShowActivePhase = false, SuppressContinuationCast = r.Suppress,
            ContinuationKind = r.Kind };
    }
}
