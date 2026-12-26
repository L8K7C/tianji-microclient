using System.Text.Json;

namespace Tianji.Core.Combat;

/// <summary>友情导弹与战斧限伤的只读观察器。</summary>
public sealed class GaruruMissileMechanics(CombatModel model)
{
    public const uint Species = 3116, Guard = 3112, Axe = 3113, Freeze = 3114, ColdStore = 3115;
    public const ushort Talent = 50; // 宝典buff64映射游戏talent50，不能拿宝典记录号直接匹配。
    public const string DisplayKey = "garuru/self";
    internal const string AxeLimitKey = "garuru/axe-limit";
    private const uint AxeLimitTurns = 5;
    private readonly record struct Pet(uint Uin, byte Index);
    private readonly record struct Candidate(int Missiles, int Axes, int Spent, int ColdPhase, bool Entered, bool Friendship);
    private sealed record AxeLimit(Pet Target, uint Start, int? Cap);
    private sealed class State
    {
        public HashSet<Candidate> Values = new();
        public AxeLimit? Limit;
        public uint GuardUntil;
        public bool GuardObserved;
        public bool HistoryComplete;
    }
    public readonly record struct Readout(int Min, int Max, int AxeMin, int AxeMax, int SpentMin, int SpentMax,
        bool HistoryComplete, int ColdPhaseMin = 0, int ColdPhaseMax = 0);
    private readonly Dictionary<Pet, State> _states = new();
    private readonly Dictionary<uint, byte> _active = new();
    private readonly Dictionary<Pet, uint> _retired = new();
    private readonly Dictionary<Pet, int> _hp = new();
    private readonly HashSet<string> _heads = new(StringComparer.Ordinal), _status = new(StringComparer.Ordinal);
    private readonly HashSet<Pet> _acted = new();
    private readonly HashSet<uint> _formalSides = new();
    private readonly HashSet<(Pet, uint)> _skills = new();
    private readonly Dictionary<int, int> _axeReadouts = new();
    private readonly List<ContinuationEffectNotice> _notices = new();
    private uint _round, _benchThrough, _decision;
    private ContinuationCutoff? _cutoff;
    private bool _begun, _fullHistory;
    private bool Known(uint uid) => uid != 0 && (uid == model.MyUin || uid == model.RivalUin);
    private bool Retired(Pet pet) => _retired.TryGetValue(pet, out uint through) && _round <= through;
    private uint Enemy(uint uid) => uid == model.MyUin ? model.RivalUin : model.MyUin;
    private List<SpiritState> Team(uint uid) => uid == model.MyUin ? model.MySpirits : model.RivalSpirits;
    private SpiritState? Find(Pet p) => Known(p.Uin) ? BattleState.Find(Team(p.Uin), p.Index) : null;
    private static bool Owner(SpiritState? sp) => sp is { Id: Species };
    private bool HasApplicablePet() => model.MySpirits.Any(Owner) || model.RivalSpirits.Any(Owner);
    private State? Ensure(Pet pet)
    {
        if (_states.TryGetValue(pet, out var known)) return known;
        var sp = Find(pet);
        if (!Owner(sp)) return null;
        bool yes = BloodRules.HasAwakenedTalent(sp, Talent);
        bool maybe = sp!.TalentId == 0 && pet.Uin != model.MyUin;
        var state = new State { HistoryComplete = _fullHistory };
        if (yes || maybe) state.Values.Add(new(0, 0, 0, 0, false, true));
        if (!yes) state.Values.Add(new(0, 0, 0, 0, false, false));
        if (!_fullHistory) ExpandUnknown(state);
        _states.Add(pet, state);
        return state;
    }
    private static void ExpandUnknown(State state)
    {
        var friendships = state.Values.Select(value => value.Friendship).Distinct().ToArray();
        var values = new HashSet<Candidate>();
        foreach (bool friendship in friendships)
        for (int missiles = 0; missiles <= 30; missiles++)
        for (int axes = 0; axes <= 3; axes++)
        for (int spent = 0; spent < (friendship ? 7 : 1); spent++)
        for (int phase = 0; phase < 3; phase++) values.Add(new(missiles, axes, spent, phase, true, friendship));
        state.Values = values; state.HistoryComplete = false;
        state.GuardUntil = 0; state.GuardObserved = false; state.Limit = null;
    }
    public void Reset()
    {
        _states.Clear(); _active.Clear(); _retired.Clear(); _hp.Clear(); _heads.Clear(); _status.Clear(); _acted.Clear(); _formalSides.Clear(); _skills.Clear();
        _axeReadouts.Clear(); _notices.Clear(); _round = _benchThrough = _decision = 0; _begun = _fullHistory = false;
        ClearPublished();
    }
    public void Begin()
    {
        if (_begun) return;
        _begun = true; _fullHistory = model.Round == 0; _round = model.Round; _benchThrough = model.Round;
        foreach (var (uid, team, active) in new[] { (model.MyUin, model.MySpirits, model.MyActiveIndex), (model.RivalUin, model.RivalSpirits, model.RivalActiveIndex) })
        {
            _active[uid] = (byte)active;
            foreach (var sp in team)
            {
                var pet = new Pet(uid, (byte)sp.Index);
                if (sp.Hp > 0 || sp.Died) _hp[pet] = sp.Hp;
                Ensure(pet);
            }
            if (active is >= 1 and <= 6) Enter(new(uid, (byte)active));
        }
        Publish();
    }
    private void Enter(Pet pet)
    {
        if (Ensure(pet) is not { } state) return;
        state.Values = state.Values.Select(value => value.Entered ? value : value with
        {
            Missiles = value.Friendship ? 30 : value.Missiles,
            Axes = value.Friendship ? Math.Min(3, value.Axes + 1) : value.Axes,
            Entered = true
        }).ToHashSet();
    }
    private void Switch(uint uid, byte next)
    {
        if (!Known(uid) || next is < 1 or > 6 || Find(new(uid, next)) is not { Id: > 0 }) return;
        byte old = _active.GetValueOrDefault(uid);
        if (old == next) return;
        if (old > 0) _retired[new(uid, old)] = Math.Max(_round, model.Round);
        _retired.Remove(new(uid, next));
        var previous = new Pet(uid, old);
        if (_states.TryGetValue(previous, out var leaving)) { leaving.GuardUntil = 0; leaving.GuardObserved = true; }
        ClearLimits(previous);
        _active[uid] = next;
        Enter(new(uid, next));
    }
    private void ClearLimits(Pet leaving)
    {
        foreach (var (source, state) in _states)
            if (source == leaving || state.Limit?.Target == leaving) state.Limit = null;
    }
    public void OnReplace(ReplaceSpirit replace)
    {
        if (!_begun) Begin();
        if (!Known(replace.Id) || replace.OldIndex == replace.NewIndex
            || _active.GetValueOrDefault(replace.Id) != replace.OldIndex
            || replace.NewIndex is < 1 or > 6 || Find(new(replace.Id, replace.NewIndex)) is not { Id: > 0 }) return;
        AdvanceBenchBefore(model.Round + 1);
        Switch(replace.Id, replace.NewIndex);
        Publish();
    }
    private bool AdvanceBenchBefore(uint decision)
    {
        if (decision == 0 || decision - 1 <= _benchThrough) return false;
        uint due = decision - 1 - _benchThrough;
        bool gap = due > 1;
        foreach (var (pet, state) in _states)
        {
            // 缺轮可能有施放、异常扣弹、守护补给、兑换与换宠，不能只猜场下+3。
            if (gap) { ExpandUnknown(state); continue; }
            if (Find(pet) is not { Hp: > 0 }) continue;
            bool bench = _active.GetValueOrDefault(pet.Uin) != pet.Index;
            if (!bench) continue;
            int amount = (int)Math.Min(30u, due >= 10 ? 30u : due * 3);
            state.Values = state.Values.SelectMany(value =>
            {
                if (!value.Friendship) return new[] { value };
                return new[] { value with { Missiles = Math.Min(30, value.Missiles + amount) } };
            }).ToHashSet();
        }
        _benchThrough = decision - 1;
        return true;
    }
    public bool BeginDecision(uint round)
    {
        if (!_begun) Begin();
        if (_states.Count == 0 && !HasApplicablePet()) return false;
        bool gap = round > _round + 1;
        if (gap)
            foreach (var state in _states.Values) ExpandUnknown(state);
        bool changed = AdvanceBenchBefore(round);
        _decision = Math.Max(_decision, round);
        foreach (var state in _states.Values)
            if (state.Limit is { } limit && _decision > limit.Start + AxeLimitTurns)
            {
                state.Limit = null;
                changed = true;
            }
        changed |= gap;
        if (changed) Publish();
        return changed;
    }
    private static bool Executed(AttackResInfo a) => a.IsMiss || a.Weather != 0 || a.AttackAffects.Any(af =>
        af.HasHpReceipt() || af.HasAllHp || af.BuffVars.Count > 0 || af.ImmunityVars.Count > 0
        || af.ProVars is not { Pa: 0, Pd: 0, Ma: 0, Md: 0, Ve: 0, Sp: 0, Dp: 0, Crit: 0 });
    private static Candidate Spend(Candidate value, int requested, bool active)
    {
        int used = Math.Min(value.Missiles, Math.Max(0, requested));
        int spent = value.Spent + (active && value.Friendship ? used : 0);
        return value with { Missiles = value.Missiles - used, Axes = Math.Min(3, value.Axes + spent / 7), Spent = spent % 7 };
    }
    private static IEnumerable<Candidate> Skill(Candidate value, uint skill, bool active, bool hit)
    {
        if (skill == Axe && hit)
        {
            // 131853 R6：本招开始没有战斧，击倒补一枚、耗弹跨7再兑一枚，回复读取两枚。
            // 本招只消费原有战斧，友情兑换的战斧留给下一招。
            yield return Spend(value with { Axes = Math.Max(0, value.Axes - 1) }, 2, active);
        }
        else if (skill == ColdStore)
        {
            int phase = value.ColdPhase + 1;
            if (value.Missiles == 0)
            {
                // 零弹时是否仍推进“累计使用次数”缺实录；两种候选均保留。
                yield return value;
                yield return value with { ColdPhase = phase % 3 };
                yield break;
            }
            value = Spend(value, phase * 2, active);
            if (value.Missiles > 0) value = Spend(value, 2, active);
            yield return value with { ColdPhase = phase % 3 };
        }
        else yield return value;
    }
    private bool? GuardWindow(Pet pet, State state, uint round)
    {
        // 本观察器在本轮ModelApply/Guard更新前运行，上一轮剩1的旧投影不能延长已知窗口。
        if (state.GuardObserved) return state.GuardUntil >= round && state.GuardUntil != 0;
        if (Find(pet)?.GuardEffects.GetValueOrDefault(Guard) is { Active: true } guard)
            return guard.Permanent || !guard.CountdownUnknown && guard.LastSettledRound >= round ? true : null;
        return state.HistoryComplete ? false : null;
    }
    private bool KnownAbnormalImmunity(Pet pet, uint round)
    {
        _states.TryGetValue(pet, out var state);
        if (state is { GuardObserved: true, GuardUntil: > 0 } && state.GuardUntil >= round) return true;
        var spirit = Find(pet);
        var oldGuard = state?.GuardObserved == true ? spirit?.GuardEffects.GetValueOrDefault(Guard) : null;
        return spirit?.Guards.Any(guard => !ReferenceEquals(guard, oldGuard) && guard.Active && !guard.CountdownUnknown
            && guard.Scope == "AllAbnormal" && (guard.Permanent || guard.LastSettledRound >= round)) == true;
    }
    private void ObserveImmuneReceipt(AttackResInfo action, AttackAffect affect, uint round)
    {
        var pet = new Pet(affect.Id, affect.Index);
        if (_active.GetValueOrDefault(pet.Uin) != pet.Index || Ensure(pet) is not { } state || KnownAbnormalImmunity(pet, round)) return;
        foreach (var immune in affect.ImmunityVars.Where(item => item.TypeId is >= 1 and <= 13))
        {
            // AS只显示“异常免疫”，未证明哪种免疫付费；回执最多支持0/5候选，普通immune不套。
            string key = $"{round}/{action.OffenseId}/{action.OffenseIndex}/{action.SkillId}/{action.SkillType}/{pet.Index}/{immune.ImmunityType}/{immune.DefiniteId}/{immune.TypeId}";
            if (!_status.Add(key)) continue;
            state.Values = state.Values.SelectMany(value => !value.Friendship ? new[] { value } : new[]
                { value, value with { Missiles = Math.Max(0, value.Missiles - 5) } }).ToHashSet();
        }
    }
    // 纯事实入口供回归；运行观察器只从真实回执调用候选路径，绝不因“没见异常”推扣5。
    internal void ConfirmStatusAttempt(uint uid, byte index, uint round, string evidence, bool alreadyImmune)
    {
        if (alreadyImmune || _active.GetValueOrDefault(uid) != index || Ensure(new(uid, index)) is not { } state
            || !_status.Add($"confirmed/{round}/{uid}/{index}/{evidence}")) return;
        state.Values = state.Values.Select(value => value.Friendship ? value with { Missiles = Math.Max(0, value.Missiles - 5) } : value).ToHashSet();
        Publish();
    }
    private void UpdateHp(Pet pet, int hp, object? receipt = null, bool team = false)
    {
        if (hp == 0 && receipt is not null && _cutoff?.Recovered(receipt, pet.Index, team) == true) return;
        _hp[pet] = hp;
        if (hp == 0) ClearLimits(pet);
    }
    private void ObserveBuffHp(BuffAffect buff)
    {
        if (buff.HasHpReceipt()) UpdateHp(new(buff.Id, buff.Index), buff.HpVar.HpLeft, buff);
        if (buff.Other is { } other) ObserveBuffHp(other);
    }
    private void ObserveHp(AttackAffect affect)
    {
        var pet = new Pet(affect.Id, affect.Index);
        if (affect.HasHpReceipt()) UpdateHp(pet, affect.HpVar.HpLeft, affect);
        if (affect.HasAllHp)
            for (int i = 0; i < Math.Min(6, affect.AllSpiritsHp.Count); i++) UpdateHp(new(affect.Id, (byte)(i + 1)), affect.AllSpiritsHp[i], affect, team: true);
    }
    private void StartAxeLimit(State state, Pet target)
    {
        if (!state.Values.Any(value => value.Missiles > 0)) return;
        var caps = state.Values.Select(value => value.Missiles == 0 ? 0 : 250 - 5 * Math.Max(0, value.Missiles - 2))
            .Distinct().ToArray();
        // 无弹分支不能证明这次施加；多个真实上限仍可确认持续效果，但不显示假精确数。
        state.Limit = caps.Contains(0) ? null : new(target, _round, caps.Length == 1 ? caps[0] : null);
    }
    internal IEnumerable<ContinuationEffectNotice> EffectNotices(uint round) => _notices.Where(notice => notice.Round == round);
    private int AxeLimitPhase(Pet source, Pet target, AxeLimit limit) =>
        limit.Target == target && _round > limit.Start && _round - limit.Start <= AxeLimitTurns
        && _active.GetValueOrDefault(source.Uin) == source.Index && _hp.GetValueOrDefault(source) > 0
        && _active.GetValueOrDefault(target.Uin) == target.Index && _hp.GetValueOrDefault(target) > 0
        ? (int)(_round - limit.Start) : 0;

    internal SkillCastEvent WithAxeLimitReadout(SkillCastEvent cast)
    {
        if (cast.SkillId != Axe || cast.SkillType != 5 || cast.Round != _round) return cast;
        // 无来源的空战斧头不占播报名额，后续仍可由原目标的动作确认限伤。
        if (!_axeReadouts.TryGetValue(cast.Order, out int phase))
            return cast with { ContinuationPhaseUnknown = true };
        return cast with { ImplicitPhase = phase, ImplicitContinuation = true,
            ContinuationPhaseUnknown = false, ContinuationKind = BroadcastContinuationKind.ImplicitSettlement };
    }
    public void ObserveRound(FightResult frame, CombatCatalog? catalog, Action<string>? trace = null,
        Func<AttackResInfo, int, bool>? confirmedImplicit = null)
    {
        if (!_begun) Begin();
        if (frame.Round < _round || frame.Round < model.Round) return;
        if (_states.Count == 0 && !HasApplicablePet()) return;
        _axeReadouts.Clear(); _notices.Clear();
        if (frame.Round != _round)
        {
            if (frame.Round > _round + 1)
                foreach (var state in _states.Values) ExpandUnknown(state);
            AdvanceBenchBefore(frame.Round);
            _round = frame.Round; _heads.Clear(); _status.Clear(); _acted.Clear(); _formalSides.Clear(); _skills.Clear();
            foreach (var pet in _retired.Keys.Where(p => _retired[p] < _round).ToArray()) _retired.Remove(pet);
            foreach (var (uid, team) in new[] { (model.MyUin, model.MySpirits), (model.RivalUin, model.RivalSpirits) })
                foreach (var spirit in team)
                    if (spirit.Hp > 0 || spirit.Died) UpdateHp(new(uid, (byte)spirit.Index), spirit.Hp);
        }
        _cutoff = frame.ReportCutoff;
        int order = 0;
        foreach (var block in frame.Blocks)
        {
            if (block.Value is BuffAffect buff)
            {
                ObserveBuffHp(buff);
                continue;
            }
            if (block.Value is not AttackResInfo action) continue;
            order++;
            if (!Known(action.OffenseId) || !_heads.Add(JsonSerializer.Serialize(action))) continue;
            var pet = new Pet(action.OffenseId, action.OffenseIndex);
            var target = new Pet(action.DefenseId, action.DefenseIndex);
            if (action.SkillType == 2 && action.SkillId is >= 1 and <= 6) Switch(action.OffenseId, (byte)action.SkillId);
            bool executed = action.SkillType is 1 or 5 && Executed(action) && !CombatModel.IsPpOnlySupplement(action);
            bool implicitUse = confirmedImplicit?.Invoke(action, order) == true || action.SkillType == 5;
            // 缺换宠通知时，只用同侧首个新鲜真实主动头确认源/目标出战位。
            // 同轮已换下旧宠、PP同步和自动/空续头不能叫回；下一新轮仍可由真实头确认返场。
            if (action.SkillType == 1 && action.SkillId != 0 && executed && !implicitUse && !Retired(pet)
                && pet.Index is >= 1 and <= 6
                && Find(pet) is { Id: > 0 } && _formalSides.Add(pet.Uin))
            {
                Switch(pet.Uin, pet.Index);
                if (Known(target.Uin) && target.Uin == Enemy(pet.Uin) && !Retired(target) && !_formalSides.Contains(target.Uin))
                    Switch(target.Uin, target.Index);
            }
            bool present = _active.GetValueOrDefault(pet.Uin) == pet.Index && !Retired(pet)
                && (!_hp.TryGetValue(pet, out int casterHp) || casterHp > 0);
            bool active = executed && !implicitUse && present && _acted.Add(pet);
            var opponent = new Pet(Enemy(pet.Uin), _active.GetValueOrDefault(Enemy(pet.Uin)));
            // 204822 R3/R4：疯狂迷惑是原目标的主动技能，有攻击头但没有效果明细。
            bool emptyTargetAction = !implicitUse && present && !_acted.Contains(pet) && target == opponent
                && action is { SkillType: 1, SkillId: > 0, IsHurt: true } && action.AttackAffects.Count == 0;
            if ((active || emptyTargetAction) && _states.GetValueOrDefault(opponent)?.Limit is { } receivedLimit)
            {
                int phase = AxeLimitPhase(opponent, pet, receivedLimit);
                if (phase > 0) _notices.Add(new(_round, order, opponent.Uin, opponent.Index, Axe, phase));
            }
            // 204822/205251 R2：持斧者的独立type5回执也能确认原目标与带出编号。
            State? owner = Ensure(pet);
            if (action is { SkillType: 5, SkillId: Axe, IsMiss: false } && owner?.Limit is { } ownLimit)
            {
                int phase = AxeLimitPhase(pet, target, ownLimit);
                if (phase > 0) _axeReadouts[order] = phase;
            }
            bool? aliveBefore = _hp.TryGetValue(opponent, out int hpBefore) ? hpBefore > 0 : null;
            bool skill = executed && present && owner is not null && (action.SkillId != Axe || active)
                && _skills.Add((pet, action.SkillId));
            if (skill)
            {
                if (action.SkillId == Guard && active && !action.IsMiss) { owner!.GuardUntil = frame.Round + 5; owner.GuardObserved = true; }
                if (action.SkillId == Axe && !action.IsMiss && aliveBefore == true
                    && opponent == target)
                    StartAxeLimit(owner!, opponent);
                owner!.Values = owner.Values.SelectMany(value => Skill(value, action.SkillId, active, !action.IsMiss)).ToHashSet();
            }
            foreach (var affect in action.AttackAffects) { ObserveHp(affect); ObserveImmuneReceipt(action, affect, frame.Round); }
            if (skill && active && owner is not null)
            {
                bool? guard = GuardWindow(pet, owner, frame.Round);
                bool? defeated = aliveBefore == false ? false
                    : _hp.TryGetValue(opponent, out int hp) ? hp > 0 ? false : aliveBefore : null;
                if (guard != false && defeated != false)
                    owner.Values = owner.Values.SelectMany(value =>
                    {
                        // 3112的技能授予独立于友情；非50也能在守护窗口主动击倒获弹。
                        var awarded = value with { Missiles = Math.Min(30, value.Missiles + 6), Axes = Math.Min(3, value.Axes + 1) };
                        return guard == true && defeated == true ? new[] { awarded } : new[] { value, awarded };
                    }).ToHashSet();
                trace?.Invoke($"garuru round={frame.Round} index={pet.Index} skill={action.SkillId} candidates={owner.Values.Count}");
            }
        }
        Publish();
    }
    public Readout? Read(uint uid, byte index)
    {
        if (!_states.TryGetValue(new(uid, index), out var state) || state.Values.Count == 0) return null;
        return new(state.Values.Min(value => value.Missiles), state.Values.Max(value => value.Missiles),
            state.Values.Min(value => value.Axes), state.Values.Max(value => value.Axes),
            state.Values.Min(value => value.Spent), state.Values.Max(value => value.Spent), state.HistoryComplete,
            state.Values.Min(value => value.ColdPhase), state.Values.Max(value => value.ColdPhase));
    }
    internal int FieldIndex(uint uid) => _active.GetValueOrDefault(uid);
    private void ClearPublished()
    {
        foreach (var pet in model.MySpirits.Concat(model.RivalSpirits))
        {
            pet.TalentDisplayMarks.Remove(DisplayKey);
            pet.TalentDisplayMarks.Remove(AxeLimitKey);
        }
    }
    public void RefreshDisplay() => Publish();
    private void Publish()
    {
        if (_states.Count == 0) return;
        ClearPublished();
        foreach (var (pet, state) in _states)
        {
            var spirit = Find(pet);
            if (spirit is null || state.Values.Count == 0) continue;
            string missiles = CounterValueText.Fraction(state.Values.Select(candidate => candidate.Missiles), 30);
            string axes = CounterValueText.Fraction(state.Values.Select(candidate => candidate.Axes), 3);
            string tip = $"导弹：{missiles}\n加鲁鲁战斧导弹：{axes}\n按已观察技能与友情规则推断，两类资源全局保留；多值为候选。"
                + $"\n主动使用技能耗弹累计余数：{CounterValueText.Set(state.Values.Select(candidate => candidate.Spent))}/7；异常免疫消耗不计入兑换。"
                + "\n觉醒友情时首次上场30导弹/1战斧，场下每回合补3导弹。战斧命中耗2导弹及已有的1战斧，主动耗弹每累计7层在技能结算后兑换。冷库按2/4/6循环，仍有弹再耗2。"
                + "\n守护6回合内主动技能结算后对手精力为0才补6导弹/1战斧。异常免疫回合内不耗弹；一般免疫回执不足以确认友情扣5，只保留候选。";
            if (!state.HistoryComplete) tip += "\n历史不完整：不伪造精确资源；零弹时冷库使用次数推进亦保留候选。";
            if (state.Values.All(candidate => !candidate.Friendship)) tip += "\n未觉醒友情：不套初始资源、场下补弹、主动兑换或异常扣弹；守护技能授予独立生效。";
            else if (state.Values.Any(candidate => !candidate.Friendship)) tip += "\n友情血脉未公开：候选包含未觉醒情况。";
            var missileValues = state.Values.Select(v => v.Missiles).Distinct().ToArray();
            spirit.TalentDisplayMarks[DisplayKey] = new("garuru_missiles", tip, HoverOnly: true,
                Summary: $"导弹{missiles} · 战斧{axes}") {
                    ResourceLayers = missileValues.Length == 1 ? missileValues[0] : null,
                    SecondaryLayers = TalentDisplayMark.Consensus(state.Values.Select(v => v.Axes)),
                    TertiaryLayers = TalentDisplayMark.Consensus(state.Values.Select(v => v.Spent))
                };
            if (state.Limit is { Cap: int cap } limit && Math.Max(_round, _decision) <= limit.Start + AxeLimitTurns
                && !spirit.Died && Find(limit.Target) is { Died: false } target)
                target.TalentDisplayMarks[AxeLimitKey] = new("garuru_missiles",
                    $"加鲁鲁战斧：本宠每次造成的威力伤害上限为{cap}点，任一方换下即解除。",
                    HoverOnly: true, Summary: $"限伤：{cap}") { Origin = MarkOrigin.Enemy, DamageCap = cap };
        }
    }
}
