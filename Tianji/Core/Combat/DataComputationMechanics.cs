using System.Text;
using System.Text.Json;

namespace Tianji.Core.Combat;

/// <summary>
/// 艾克斯菲特的自身演算与技能准备状态。只写血脉悬停资料，不改变实际伤害、HP、PP或防控。
/// 规则以2026-11-13用户给出的细解析为准，不能套用talents.json的旧简述。
/// </summary>
public sealed class DataComputationMechanics
{
    public const uint Species = 3409;
    public const ushort Talent = 128;
    public const uint Thought = 3915, Load = 3916, Iterate = 3917, Structure = 3918, Optimize = 3919;
    private const string MarkKey = "computation/self";
    private const long EvidenceMaxAgeMs = 5 * 60 * 1000;
    private readonly CombatModel _model;
    private readonly record struct Pet(uint Uin, byte Index);
    // Mode:0=血脉未生效；1=物攻>=魔攻（魔法为弱势）；2=魔攻>物攻（物理为弱势）。
    private readonly record struct Plan(byte Mode, byte Count, bool Universal, bool Enhanced,
        byte IterateLeft, byte StructureLeft, byte OptimizeLeft);
    private sealed class State
    {
        public uint Species;
        public HashSet<Plan> Plans = new();
        public HashSet<int> ThoughtLeft = new() { 0 };
        public int ThoughtExtraLeft;
        public bool MissingHistory, AmbiguousTypeOne, LeftField;
        public string HealingProof = "";
    }
    private sealed record OwnEvidence(ushort Attack, ushort Magic, byte[] Efforts);
    private sealed class HealingShadow
    {
        public int Hp, MaxHp;
        public byte? Rate;
    }
    private readonly record struct Healing(int Amount, int Percent, int Flat);
    private readonly Dictionary<Pet, State> _states = new();
    private readonly Dictionary<byte, OwnEvidence> _own = new();
    private readonly Dictionary<uint, byte> _active = new();
    private readonly Dictionary<uint, AttackResInfo> _choices = new();
    private readonly HashSet<uint> _actors = new();
    private readonly HashSet<string> _blocks = new(StringComparer.Ordinal);
    private readonly HashSet<(uint Uid, byte Index, uint Foe, byte FoeIndex, byte Type, uint Skill)> _placementHeads = new();
    private readonly Dictionary<uint, (byte Old, byte Next, uint Round)> _replacements = new();
    private readonly Dictionary<Pet, uint> _leftAtRound = new();
    private readonly HashSet<(Pet Pet, uint Skill)> _extraSeen = new();
    private readonly HashSet<(Pet Pet, uint Skill)> _bloodHealingEligible = new();
    private readonly HashSet<string> _healingSeen = new(StringComparer.Ordinal);
    private readonly Dictionary<Pet, HealingShadow> _healingShadow = new();
    private bool _begun;
    private uint _round, _decisionRound;

    public DataComputationMechanics(CombatModel model) => _model = model;

    public void Reset()
    {
        foreach (var sp in _model.MySpirits.Concat(_model.RivalSpirits)) sp.TalentDisplayMarks.Remove(MarkKey);
        _states.Clear(); _own.Clear(); _active.Clear(); _choices.Clear(); _actors.Clear();
        _blocks.Clear(); _placementHeads.Clear(); _replacements.Clear(); _leftAtRound.Clear();
        _extraSeen.Clear(); _bloodHealingEligible.Clear(); _healingSeen.Clear(); _healingShadow.Clear();
        _round = _decisionRound = 0; _begun = false;
    }

    public void Begin()
    {
        _begun = true;
        _active[_model.MyUin] = (byte)_model.MyActiveIndex;
        _active[_model.RivalUin] = (byte)_model.RivalActiveIndex;
        PublishAll();
    }

    /// <summary>
    /// 仅接收已经观察到的本号背包，时间为Unix毫秒。只在开局注入，之后冻结；不发查询。
    /// 五分钟、完整技能/等级/槽位/物种匹配且两份队伍都无重复物种，才采用面板和EV。
    /// </summary>
    public void SetOwnEvidence(uint account, IReadOnlyList<TeamPet> team, long observedAtMs, long nowMs)
    {
        OwnBattlePanelEvidence.Capture(_model, account, team, observedAtMs, nowMs);
        _own.Clear();
        if (account == 0 || account != _model.MyUin || observedAtMs <= 0 || nowMs < observedAtMs
            || nowMs - observedAtMs > EvidenceMaxAgeMs) { PublishAll(); return; }
        foreach (var sp in _model.MySpirits)
        {
            if (!Relevant(sp) || sp.Index is < 1 or > 6 || sp.Level == 0 || sp.SkillIds.Any(id => id == 0)
                || _model.MySpirits.Count(s => s.Id == sp.Id) != 1) continue;
            var matches = team.Where(p => p.Slot == sp.Index && p.Species == sp.Id && p.Level == sp.Level).ToArray();
            if (matches.Length != 1 || team.Count(p => p.Species == sp.Id) != 1) continue;
            var bag = matches[0];
            if (bag.CatchTime == 0 || bag.Skills.Count != 4 || !bag.Skills.Select(s => s.Id).SequenceEqual(sp.SkillIds)
                || bag.Efforts.Count != 6 || bag.Efforts.Sum(v => (int)v) > 510
                || bag.PanelAttack is not { } attack || bag.PanelMagic is not { } magic || attack == 0 || magic == 0) continue;
            _own[(byte)sp.Index] = new(attack, magic, bag.Efforts.ToArray());
        }
        // 初始候选包含所有可能的攻击比较结果，真实面板只筛选，不反造过去的层数。
        foreach (var pair in _states.Where(p => p.Key.Uin == _model.MyUin))
            if (_own.TryGetValue(pair.Key.Index, out var evidence))
            {
                var allowed = Modes(pair.Key, Find(pair.Key)!, evidence).ToHashSet();
                var narrowed = pair.Value.Plans.Where(p => allowed.Contains(p.Mode)).ToHashSet();
                if (narrowed.Count > 0) pair.Value.Plans = narrowed;
            }
        PublishAll();
    }

    public void OnReplace(ReplaceSpirit change)
    {
        if (!Known(change.Id) || change.OldIndex == change.NewIndex) return;
        if (!_active.ContainsKey(change.Id)) _active[change.Id] = change.OldIndex;
        uint round = _model.Round + 1;
        Sync(change.Id, change.NewIndex, round);
        _replacements[change.Id] = (change.OldIndex, change.NewIndex, round);
        PublishAll();
    }

    public bool BeginDecision(uint round)
    {
        bool changed = Advance(round);
        PublishAll();
        return changed;
    }

    private static bool Relevant(SpiritState sp) => sp.Id == Species || sp.TalentId == Talent;
    private bool Known(uint uid) => uid != 0 && (uid == _model.MyUin || uid == _model.RivalUin);
    private SpiritState? Find(Pet pet) => pet.Uin == _model.MyUin ? BattleState.Find(_model.MySpirits, pet.Index)
        : pet.Uin == _model.RivalUin ? BattleState.Find(_model.RivalSpirits, pet.Index) : null;

    private IEnumerable<byte> Modes(Pet pet, SpiritState sp, OwnEvidence? evidence = null)
    {
        if (sp.TalentId != 0 && (sp.TalentId != Talent || sp.TalentLevel == 0)
            || sp.TalentId == 0 && pet.Uin == _model.MyUin) return new byte[] { 0 };
        evidence ??= pet.Uin == _model.MyUin ? _own.GetValueOrDefault(pet.Index) : null;
        if (evidence is not null) return new[] { evidence.Attack >= evidence.Magic ? (byte)1 : (byte)2 };
        return sp.TalentId == Talent ? new byte[] { 1, 2 } : new byte[] { 0, 1, 2 };
    }

    private State Ensure(Pet pet, SpiritState sp)
    {
        if (_states.TryGetValue(pet, out var state) && state.Species == sp.Id) return state;
        state = new State { Species = sp.Id, MissingHistory = !_begun };
        foreach (byte mode in Modes(pet, sp))
            foreach (byte count in _begun || mode == 0 ? new byte[] { 0 } : new byte[] { 0, 1, 2, 3 })
                state.Plans.Add(new(mode, count, false, false, 0, 0, 0));
        _states[pet] = state;
        return state;
    }

    private void Sync(uint uid, byte index, uint round)
    {
        if (!Known(uid) || index is < 1 or > 6 || Find(new(uid, index)) is not { Id: > 0 }) return;
        byte old = _active.GetValueOrDefault(uid);
        if (old == index) return;
        if (old != 0) _leftAtRound[new(uid, old)] = round;
        _leftAtRound.Remove(new(uid, index));
        if (old != 0 && old != index && _states.TryGetValue(new(uid, old), out var leaving))
        {
            // 演算明确全局有效。其他“下次”准备未写明换下存续，保留清除/继续两支。
            var next = leaving.Plans.ToHashSet();
            foreach (var p in leaving.Plans) next.Add(p with
                { Universal = false, Enhanced = false, IterateLeft = 0, StructureLeft = 0, OptimizeLeft = 0 });
            leaving.Plans = next; leaving.ThoughtLeft = new() { 0 }; leaving.ThoughtExtraLeft = 0; leaving.LeftField = true;
        }
        _active[uid] = index;
    }

    private void ObserveIndex(uint uid, byte index, uint round)
    {
        // 换宠通知优先；同回合已经离场的槽位不能被迟到的旧动作头召回。
        if (_replacements.TryGetValue(uid, out var notice) && notice.Round >= round
            && _active.GetValueOrDefault(uid) == notice.Next && index == notice.Old) return;
        if (_active.GetValueOrDefault(uid) != index && _leftAtRound.GetValueOrDefault(new(uid, index)) >= round) return;
        Sync(uid, index, round);
    }

    private bool DepartedAction(AttackResInfo a, uint round) => a.SkillType != CombatSession.SkillTypeChangeSpirit
        && _active.GetValueOrDefault(a.OffenseId) != a.OffenseIndex
        && (_leftAtRound.TryGetValue(new(a.OffenseId, a.OffenseIndex), out uint left) && left >= round
            || _replacements.TryGetValue(a.OffenseId, out var notice) && notice.Round >= round && notice.Old == a.OffenseIndex);

    private bool Advance(uint round)
    {
        if (round <= _decisionRound) return false;
        uint elapsed = _decisionRound == 0 ? 0 : round - _decisionRound;
        _decisionRound = round;
        bool changed = false;
        if (elapsed == 0) return false;
        foreach (var state in _states.Values)
        {
            var next = state.ThoughtLeft.Select(n => Math.Max(0, n - (int)Math.Min(elapsed, 10))).ToHashSet();
            changed |= !next.SetEquals(state.ThoughtLeft); state.ThoughtLeft = next;
            int extra = Math.Max(0, state.ThoughtExtraLeft - (int)Math.Min(elapsed, 10));
            changed |= extra != state.ThoughtExtraLeft; state.ThoughtExtraLeft = extra;
        }
        return changed;
    }

    public void ObserveRound(FightResult result, CombatCatalog? cat, Action<string>? trace = null)
    {
        if (_states.Count == 0 && !_model.MySpirits.Any(Relevant) && !_model.RivalSpirits.Any(Relevant)) return;
        if (result.Round < _model.Round || result.Round < _round) return;
        Advance(result.Round);
        if (result.Round != _round)
        {
            if (_round != 0 && result.Round > _round + 1)
                foreach (var state in _states.Values)
                {
                    state.Plans = state.Plans.SelectMany(p => Enumerable.Range(0, p.Mode == 0 ? 1 : 4)
                        .Select(n => p with { Count = (byte)n })).ToHashSet();
                    state.MissingHistory = true;
                }
            _round = result.Round; _choices.Clear(); _actors.Clear(); _blocks.Clear(); _placementHeads.Clear(); _extraSeen.Clear();
            _bloodHealingEligible.Clear(); _healingSeen.Clear(); _healingShadow.Clear();
            foreach (var (uid, team) in new[] { (_model.MyUin, _model.MySpirits), (_model.RivalUin, _model.RivalSpirits) })
                foreach (var sp in team) _healingShadow[new(uid, (byte)sp.Index)] = new() { Hp = sp.Hp, MaxHp = sp.MaxHp, Rate = sp.HealingRate };
            foreach (var pet in _leftAtRound.Where(p => p.Value < result.Round).Select(p => p.Key).ToArray()) _leftAtRound.Remove(pet);
        }
        var healing = ReadBloodHealing(result);
        foreach (var a in result.Blocks.Select(b => b.Value).OfType<AttackResInfo>())
            if (Known(a.OffenseId) && a.SkillType is >= 1 and <= 4 && !DepartedAction(a, result.Round))
            {
                if (_choices.TryAdd(a.OffenseId, a)) continue;
                var first = _choices[a.OffenseId];
                if (SameAction(first, a) && !Executed(first) && Executed(a)) _choices[a.OffenseId] = a;
            }
        foreach (var a in result.Blocks.Select(b => b.Value).OfType<AttackResInfo>())
        {
            if (!Known(a.OffenseId) || !_blocks.Add(JsonSerializer.Serialize(a))) continue;
            // JSON中的PP等效果可以补到同一动作；只有首次动作头能推断场上槽位。
            // type5是额外结算，离场宠物也能出现，不能作为再次入场的证据。
            if (a.SkillType is >= 1 and <= 4 && _placementHeads.Add((a.OffenseId, a.OffenseIndex,
                a.DefenseId, a.DefenseIndex, a.SkillType, a.SkillId)))
            {
                if (a.SkillType == CombatSession.SkillTypeChangeSpirit)
                {
                    if (a.SkillId is >= 1 and <= 6)
                    { Sync(a.OffenseId, (byte)a.SkillId, result.Round); _replacements.Remove(a.OffenseId); }
                }
                else ObserveIndex(a.OffenseId, a.OffenseIndex, result.Round);
                if (Known(a.DefenseId) && (a.SkillType == CombatSession.SkillTypeChangeSpirit
                    || _active.GetValueOrDefault(a.OffenseId) == a.OffenseIndex))
                    ObserveIndex(a.DefenseId, a.DefenseIndex, result.Round);
            }
            var pet = new Pet(a.OffenseId, a.OffenseIndex);
            if (Find(pet) is not { Id: > 0 } sp || !Relevant(sp) || !Executed(a) || a.SkillType is not (1 or 5)) continue;
            var state = Ensure(pet, sp);
            // 旧宠补帧仍可走后续效果观察，但不能在已确认离场后冒领主动使用/新增演算。
            bool primary = a.SkillType == 1 && !DepartedAction(a, result.Round) && _choices.TryGetValue(a.OffenseId, out var choice)
                && SameAction(choice, a) && _actors.Add(a.OffenseId);
            if (!primary)
            {
                if (a.SkillType == 1 && !DepartedAction(a, result.Round) && _bloodHealingEligible.Contains((pet, a.SkillId))
                    && _choices.TryGetValue(a.OffenseId, out var selected) && SameAction(selected, a)
                    && healing.TryGetValue(a, out var lateHeal)) CalibrateBloodHealing(pet, state, lateHeal);
                // 只有已知末回合真正执行了思维持续段，才建立额外两回合；不从最终天气或纯PP猜。
                if (a.SkillId == Thought && !a.IsMiss && state.ThoughtLeft.SetEquals(new[] { 1 })
                    && a.AttackAffects.Any(af => af.HasHpReceipt()
                        || af.BuffVars.Count > 0 || af.ProVars is not { Pa: 0, Pd: 0, Ma: 0, Md: 0, Ve: 0, Sp: 0, Dp: 0, Crit: 0 })
                    && _extraSeen.Add((pet, Thought))) state.ThoughtExtraLeft = 2;
                if (_extraSeen.Add((pet, a.SkillId))) ObserveExtra(state, a.SkillId);
                continue;
            }
            var before = state.Plans;
            // 续段也可能编码type1；有这种候选时不能把结构末段等回血冒认成血脉回复。
            if ((a.SkillId == Load || !state.MissingHistory) && before.All(p => !PendingExtra(p, a.SkillId)))
                _bloodHealingEligible.Add((pet, a.SkillId));
            var next = new HashSet<Plan>();
            foreach (var plan in before)
            {
                foreach (var p in Active(plan, pet, a, cat)) next.Add(p);
                if (PendingExtra(plan, a.SkillId))
                {
                    // 部分续段也编码type1。没有主动请求证据时，不把它强行当成又点了一次。
                    next.Add(Extra(plan, a.SkillId)); state.AmbiguousTypeOne = true;
                }
            }
            state.Plans = next;
            if (_bloodHealingEligible.Contains((pet, a.SkillId)) && healing.TryGetValue(a, out var heal))
                CalibrateBloodHealing(pet, state, heal);
            if (a.SkillId == Thought && !a.IsMiss)
            { state.ThoughtLeft = ThoughtDurations(pet, state); state.ThoughtExtraLeft = 0; }
            if (a.SkillId == Load && !a.IsMiss)
                state.ThoughtLeft = state.ThoughtLeft.Select(n => Math.Max(0, n - 1)).ToHashSet();
            _extraSeen.Add((pet, a.SkillId));
            trace?.Invoke($"data-computation round={result.Round} side={(pet.Uin == _model.MyUin ? "my" : "rival")} index={pet.Index} skill={a.SkillId} candidates={state.Plans.Count}");
        }
        PublishAll();
    }

    private Dictionary<AttackResInfo, Healing> ReadBloodHealing(FightResult result)
    {
        var found = new Dictionary<AttackResInfo, Healing>();
        foreach (var block in result.Blocks)
        {
            if (block.Value is BuffAffect buff)
            {
                UpdateHealingBuff(buff); if (buff.Other is { } other) UpdateHealingBuff(other);
                continue;
            }
            if (block.Value is not AttackResInfo a || !_healingSeen.Add("action/" + JsonSerializer.Serialize(a))) continue;
            var pet = new Pet(a.OffenseId, a.OffenseIndex);
            // 负载/迭代的主段回复在伤害之前；仅取最后一次对敌伤害后的独立自身回复。
            int lastDamage = a.AttackAffects.FindLastIndex(f => f.Id == a.DefenseId && f.Index == a.DefenseIndex
                && f.HpVar.HitTimes > 0 && f.HpVar.HpV < 0);
            var tails = a.AttackAffects.Select((f, index) => (f, index)).Where(x => x.index > lastDamage
                && x.f.Id == pet.Uin && x.f.Index == pet.Index && x.f.HpVar.HpV > 0
                && (x.f.HpVar.HitTimes > 0 || !x.f.IsPp)).ToArray();
            int tail = a.SkillType == 1 && !a.IsMiss && a.SkillId is Load or Iterate or Structure or Optimize
                && lastDamage >= 0 && tails.Length == 1 ? tails[0].index : -1;
            for (int i = 0; i < a.AttackAffects.Count; i++)
            {
                var f = a.AttackAffects[i];
                if (_healingShadow.TryGetValue(new(f.Id, f.Index), out var shadow))
                {
                    if (i == tail && ResourceHealingEvidence.HasUnclippedAmount(shadow.Hp, shadow.MaxHp, f.HpVar)
                        && ResourceHealingEvidence.StablePercent(a.MyDetreat, shadow.Rate) is { } percent
                        && !FlatHealingMechanics.MayChangeBeforeHealing(_model, result, a)
                        && ResourceHealingEvidence.FlatReduction(Find(pet), result, a) is { } flat)
                        found[a] = new(f.HpVar.HpV, percent, flat);
                    if (f.HasHpReceipt()) shadow.Hp = f.HpVar.HpLeft;
                }
                if (f.HasAllHp)
                    for (int slot = 1; slot <= Math.Min(6, f.AllSpiritsHp.Count); slot++)
                        if (_healingShadow.TryGetValue(new(f.Id, (byte)slot), out var all)) all.Hp = f.AllSpiritsHp[slot - 1];
            }
            if (a.SkillType != CombatSession.SkillTypeChangeSpirit && _healingShadow.TryGetValue(pet, out var own)) own.Rate = a.MyDetreat;
            if (_healingShadow.TryGetValue(new(a.DefenseId, a.DefenseIndex), out var foe)) foe.Rate = a.OtherDetreat;
        }
        return found;
    }
    private void UpdateHealingBuff(BuffAffect buff)
    {
        if (_healingSeen.Add("buff/" + JsonSerializer.Serialize(buff))
            && (buff.HasHpReceipt())
            && _healingShadow.TryGetValue(new(buff.Id, buff.Index), out var shadow)) shadow.Hp = buff.HpVar.HpLeft;
    }
    private void CalibrateBloodHealing(Pet pet, State state, Healing heal)
    {
        // 精力EV的0/40/80追加独立枚举；未公开对手面板时不用默认EV或种族值代替。
        int[] bonuses = pet.Uin == _model.MyUin && _own.TryGetValue(pet.Index, out var own)
            ? new[] { own.Efforts[5] >= 252 ? 80 : own.Efforts[5] >= 120 ? 40 : 0 } : new[] { 0, 40, 80 };
        var counts = new HashSet<int>();
        foreach (int bonus in bonuses)
            if (ResourceHealingEvidence.ResourceBounds(heal.Amount, 3, 1, bonus, heal.Percent, heal.Flat) is { } range)
                foreach (int count in Enumerable.Range(range.Min, range.Max - range.Min + 1)) counts.Add(count);
        var narrowed = state.Plans.Where(p => p.Mode != 0 && counts.Contains(p.Count)).ToHashSet();
        if (narrowed.Count == 0)
        {
            // 已确认血脉生效时，用独立回血能支持的层数纠正旧推算。
            // 这里只更新当前层数，不重新结算本招的消耗和额外效果。
            if (counts.Count == 0 || state.Plans.Count == 0 || state.Plans.Any(p => p.Mode == 0)) return;
            narrowed = state.Plans.SelectMany(p => counts.Select(count => p with { Count = (byte)count })).ToHashSet();
        }
        state.Plans = narrowed;
        state.HealingProof = $"第{_round}回合威力结算后血脉回复{heal.Amount}，回复系数{heal.Percent}%，定额减疗{heal.Flat}点：已按演算层数及精力努力值追加筛选。";
    }

    private static bool Executed(AttackResInfo a) => a.IsMiss || a.AttackAffects.Count > 0;
    private static bool SameAction(AttackResInfo a, AttackResInfo b) => a.OffenseId == b.OffenseId
        && a.OffenseIndex == b.OffenseIndex && a.SkillType == b.SkillType && a.SkillId == b.SkillId;
    private static bool PendingExtra(Plan p, uint skill) => skill == Iterate && p.IterateLeft > 0
        || skill == Structure && p.StructureLeft > 0 || skill == Optimize && p.OptimizeLeft > 0;
    private static Plan Extra(Plan p, uint skill) => skill switch
    {
        Iterate when p.IterateLeft > 0 => p with { IterateLeft = (byte)(p.IterateLeft - 1) },
        Structure when p.StructureLeft > 0 => p with { StructureLeft = (byte)(p.StructureLeft - 1), Enhanced = p.Enhanced || p.StructureLeft == 1 },
        Optimize when p.OptimizeLeft > 0 => p with { OptimizeLeft = (byte)(p.OptimizeLeft - 1) },
        _ => p,
    };
    private static void ObserveExtra(State state, uint skill) => state.Plans = state.Plans.Select(p => Extra(p, skill)).ToHashSet();

    private IEnumerable<Plan> Active(Plan old, Pet pet, AttackResInfo a, CombatCatalog? cat)
    {
        var current = old;
        if (!a.IsMiss)
        {
            if (a.SkillId == Load)
                current = current with { Universal = true, Count = (byte)(old.Count >= 2 ? old.Count - 2 : old.Count), Enhanced = old.Enhanced || old.Count >= 2 };
            else if (a.SkillId == Iterate)
                current = current with { Universal = false, Enhanced = false, IterateLeft = (byte)(old.Enhanced ? 1 : 0) };
            else if (a.SkillId == Structure)
                current = current with { StructureLeft = old.Count };
            else if (a.SkillId == Optimize && old.Count == 3)
                current = current with { Count = 1, OptimizeLeft = 1 };
        }
        // 血脉加层在技能消费/效果之后；比较本人基础双攻，完全不读取Stages。
        int? kind = cat?.Skill(a.SkillId) is { } skill ? skill.PowerValue > 0 ? skill.DamageType : 3
            : a.SkillId == Thought ? 3 : a.SkillId is Load or Optimize ? 2 : a.SkillId is Iterate or Structure ? 1 : null;
        bool couldGain = old.Mode != 0 && (kind is null || old.Mode == 1 && kind == 2 || old.Mode == 2 && kind == 1);
        if (couldGain) yield return current with { Count = (byte)Math.Min(3, current.Count + 1) };
        if (!couldGain || kind is null) yield return current;
    }

    private HashSet<int> ThoughtDurations(Pet pet, State state)
    {
        // 思维技能本身按EV延长，不以数据演算血脉是否觉醒作为EV生效条件。
        if (pet.Uin == _model.MyUin && _own.TryGetValue(pet.Index, out var own))
            return new() { 2 + own.Efforts.Count(n => n >= 120) };
        // 总EV不超过510，达到120的项目至多4项；不是凭空假设六项均加点。
        return new() { 2, 3, 4, 5, 6 };
    }

    /// <summary>防控统一读取此观察器的可信EV与缩短结果；未知多候选不取基础2冒充精确值。</summary>
    internal int? ExactCount(uint uid, byte index) =>
        _states.TryGetValue(new(uid, index), out var state) && state.Plans.Count > 0
        && state.Plans.All(p => p.Count == state.Plans.First().Count) ? state.Plans.First().Count : null;

    internal int? ThoughtGuardRemaining(uint uid, byte index)
    {
        if (!_states.TryGetValue(new(uid, index), out var state)) return null;
        var values = state.ThoughtLeft.Select(n => Math.Max(n, state.ThoughtExtraLeft)).Distinct().ToArray();
        return values.Length == 1 ? values[0] : null;
    }

    internal bool HasThoughtGuardForSummary(uint uid, byte index) =>
        _states.TryGetValue(new(uid, index), out var state) && (state.ThoughtExtraLeft > 0
            || state.ThoughtLeft.Count > 0 && state.ThoughtLeft.All(n => n > 0));

    private void PublishAll()
    {
        foreach (var (uid, team) in new[] { (_model.MyUin, _model.MySpirits), (_model.RivalUin, _model.RivalSpirits) })
            foreach (var sp in team)
            {
                if (!Relevant(sp)) { sp.TalentDisplayMarks.Remove(MarkKey); continue; }
                var pet = new Pet(uid, (byte)sp.Index); var state = Ensure(pet, sp);
                var counts = state.Plans.Select(p => (int)p.Count).Distinct().Order().ToArray();
                string value = counts.Length == 1 ? counts[0].ToString()
                    : counts[^1] - counts[0] + 1 == counts.Length ? $"{counts[0]}–{counts[^1]}" : string.Join('或', counts);
                sp.TalentDisplayMarks[MarkKey] = new("data_computation", Tip(pet, sp, state), HoverOnly: true, Summary: $"演算 {value}/3") { ResourceLayers = counts.Length == 1 ? counts[0] : null };
            }
    }
    private string Tip(Pet pet, SpiritState sp, State state)
    {
        var text = new StringBuilder("数据演算（按已观察动作推断）\n");
        text.Append(_active.GetValueOrDefault(pet.Uin) == pet.Index ? "当前：场上\n" : "当前：场下\n");
        var counts = state.Plans.Select(p => (int)p.Count).Distinct().Order().ToArray();
        text.Append("演算：").Append(Values(counts, 3)).Append("\n演算全局有效，换下保留。");
        text.Append("\n主动任意技能后，按演算层数提示回复等额精力。");
        text.Append("\n首格电／机械系技能主动使用后回复其他技能1PP（血脉启用时）。");
        if (state.Plans.All(p => p.Mode == 0)) text.Append("\n本局未携带或未觉醒数据演算，不推算血脉加层及血脉的努力值追加。");
        else if (sp.TalentId == 0) text.Append("\n对方血脉未公开，保留未携带与已生效候选。");
        if (pet.Uin == _model.MyUin && _own.TryGetValue(pet.Index, out var own))
        {
            text.Append($"\n基础双攻：物攻{own.Attack}／魔攻{own.Magic}（不计强化）。");
            if (state.Plans.Any(p => p.Mode != 0))
            {
                text.Append(own.Attack >= own.Magic ? "\n魔法威力技能主动使用后可获得演算。" : "\n物理威力技能主动使用后可获得演算。");
                AppendEfforts(text, own.Efforts);
            }
        }
        else text.Append("\n基础双攻／努力值未确认，不用种族值或默认加点代替。");
        AppendReady(text, "下次迭代：努力值追加无条件触发", state.Plans.Select(p => p.Universal));
        AppendReady(text, "下次迭代：增强并额外发动1回合", state.Plans.Select(p => p.Enhanced));
        AppendExtra(text, "迭代跃升额外回合", state.Plans.Select(p => (int)p.IterateLeft));
        AppendExtra(text, "结构转换额外回合", state.Plans.Select(p => (int)p.StructureLeft));
        AppendExtra(text, "算法优化额外回合", state.Plans.Select(p => (int)p.OptimizeLeft));
        if (state.ThoughtLeft.Any(n => n > 0)) text.Append("\n思维跳跃基础防控估计剩余：")
            .Append(Values(state.ThoughtLeft.Order().ToArray(), null)).Append("回合（含当前回合，不含末回合额外防控）。");
        if (state.ThoughtExtraLeft > 0) text.Append("\n思维末段额外免异常：").Append(state.ThoughtExtraLeft).Append("回合");
        if (state.LeftField && state.Plans.Select(p => (p.Universal, p.Enhanced, p.IterateLeft, p.StructureLeft, p.OptimizeLeft)).Distinct().Count() > 1)
            text.Append("\n换下后准备状态是否保留尚未确认，以上保留候选。");
        if (state.MissingHistory || state.AmbiguousTypeOne) text.Append("\n部分动作缺失或续段与主动重开未能区分，保留候选值。");
        if (state.HealingProof.Length > 0) text.Append('\n').Append(state.HealingProof);
        text.Append("\n仅记录自身资源；删PP、重置强化等即时效果不另挂对手印记。");
        return text.ToString();
    }
    private static string Values(int[] values, int? max)
    {
        string value = values.Length == 1 ? values[0].ToString() : "可能为" + string.Join('、', values);
        return max is { } cap ? value + "/" + cap : value;
    }
    private static void AppendReady(StringBuilder text, string label, IEnumerable<bool> ready)
    {
        var states = ready.Distinct().ToArray();
        if (!states.Contains(true)) return;
        text.Append('\n').Append(label).Append(states.Length == 1 ? "：已准备" : "：待确认");
    }
    private static void AppendExtra(StringBuilder text, string label, IEnumerable<int> remaining)
    {
        var values = remaining.Distinct().Order().ToArray();
        if (values.All(n => n == 0)) return;
        text.Append('\n').Append(label).Append('：').Append(Values(values, null)).Append("（待观察结算）");
    }
    private static void AppendEfforts(StringBuilder text, byte[] effort)
    {
        string[] names = { "物攻", "物防", "魔攻", "魔防", "速度", "精力" };
        text.Append("\n已确认努力值：").Append(string.Join('、', effort.Select((n, i) => names[i] + n)));
        var effects = new List<string>();
        for (int i = 0; i < 6; i++)
        {
            if (effort[i] < 120) continue;
            bool full = effort[i] >= 252;
            effects.Add(i switch
            {
                0 => $"物理技能威力+{(full ? 50 : 25)}",
                1 => $"对手物理技能威力-{(full ? 30 : 15)}",
                2 => $"魔法技能威力+{(full ? 50 : 25)}",
                3 => $"对手魔法技能威力-{(full ? 30 : 15)}",
                4 => $"威力技能先手+{(full ? 2 : 1)}",
                _ => $"每次回复精力+{(full ? 80 : 40)}",
            });
        }
        text.Append("\n努力值血脉追加：").Append(effects.Count == 0 ? "未达到120阈值" : string.Join('；', effects));
    }
}
