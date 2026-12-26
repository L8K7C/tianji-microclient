using System.Text;
using System.Text.Json;

namespace Tianji.Core.Combat;

/// <summary>赛诺拉斯的暗影回溯、湮影与自身记录；不修改真实HP/能力/PP，不把记录目标画成对方负面。</summary>
public sealed class ShadowRewindMechanics
{
    public const uint Species = 3309;
    public const ushort Talent = 110, PassiveSkill = 3678;
    private const uint RecordSkill = 3680, ChainSkill = 3681;
    private const string SelfKey = "shadow_rewind/self";
    private readonly CombatModel _model;
    private readonly record struct Pet(uint Uin, byte Index);
    private readonly record struct Plan(bool Enabled, byte Remaining, byte Shade, bool Used);
    private sealed class Shadow
    {
        public int Hp;
        public bool HpKnown;
        public int[] Stages = new int[8];
    }
    private sealed class State
    {
        public uint Species, EntryRound, FirstSkillRound;
        public bool InEntry, SnapshotCommitted, StageThreeObserved, StageThreeCertain, Missing;
        public int? DraftHp, SnapshotHp;
        public int[]? DraftStages, SnapshotStages;
        public HashSet<Plan> Plans = new();
        public byte RecordedOpponent;
        public int[]? OpponentStages;
        public bool OpponentStagesUncertain;
        public int AttackBonusLower;
        public bool AttackBonusUncertain;
        public int? ConfirmedAttackBonus => AttackBonusLower == 300 || (AttackBonusLower > 0 && !AttackBonusUncertain && !Missing)
            ? AttackBonusLower : null;
    }
    private readonly Dictionary<Pet, State> _states = new();
    private readonly Dictionary<Pet, Shadow> _shadow = new();
    private readonly Dictionary<uint, byte> _active = new();
    private readonly Dictionary<uint, AttackResInfo> _choices = new();
    private readonly Dictionary<Pet, (uint Skill, uint Round, int Phase, int Length)> _chains = new();
    private readonly HashSet<Pet> _seenPassive = new();
    private readonly HashSet<uint> _actors = new();
    private readonly HashSet<string> _blocks = new(StringComparer.Ordinal), _deltas = new(StringComparer.Ordinal);
    private readonly Dictionary<uint, (byte Old, byte Next, uint Round)> _replacements = new();
    private readonly HashSet<(uint Uid, byte Index, uint Foe, byte FoeIndex, byte Type, uint Skill)> _placementHeads = new();
    private readonly Dictionary<Pet, uint> _leftAtRound = new();
    private uint _round, _decisionRound;
    private bool _begun;

    public ShadowRewindMechanics(CombatModel model) => _model = model;
    public void Reset()
    {
        foreach (var sp in _model.MySpirits.Concat(_model.RivalSpirits)) sp.TalentDisplayMarks.Remove(SelfKey);
        _states.Clear(); _shadow.Clear(); _active.Clear(); _choices.Clear(); _chains.Clear(); _seenPassive.Clear();
        _actors.Clear(); _blocks.Clear(); _deltas.Clear(); _replacements.Clear(); _placementHeads.Clear();
        _leftAtRound.Clear(); _round = _decisionRound = 0; _begun = false;
    }
    public void Begin()
    {
        _begun = true;
        _active[_model.MyUin] = (byte)_model.MyActiveIndex; _active[_model.RivalUin] = (byte)_model.RivalActiveIndex;
        // 首发不建立入场记录或倒计时；仍显示全局3次、湮影0层。
        PublishAll();
    }
    private bool Known(uint uid) => uid != 0 && (uid == _model.MyUin || uid == _model.RivalUin);
    private SpiritState? Find(Pet pet) => pet.Uin == _model.MyUin ? BattleState.Find(_model.MySpirits, pet.Index)
        : pet.Uin == _model.RivalUin ? BattleState.Find(_model.RivalSpirits, pet.Index) : null;
    private static bool Relevant(SpiritState sp) => sp.Id == Species || sp.TalentId == Talent;
    // null为血脉或必带技能未公开。显式未觉醒/未携带与资料未知严格区分。
    private bool? Enabled(Pet pet, SpiritState sp)
    {
        bool? blood = sp.TalentId != 0 ? sp.TalentId == Talent && sp.TalentLevel > 0
            : pet.Uin == _model.MyUin ? false : null;
        bool? carries = _seenPassive.Contains(pet) || sp.SkillIds.Contains(PassiveSkill) ? true
            : sp.SkillIds.Any(id => id == 0) ? null : false;
        return blood == false || carries == false ? false : blood == true && carries == true ? true : null;
    }
    private State Ensure(Pet pet, SpiritState sp)
    {
        if (!_states.TryGetValue(pet, out var state) || state.Species != sp.Id)
        {
            state = new State { Species = sp.Id, Missing = !_begun };
            foreach (bool enabled in Enabled(pet, sp) is { } certain ? new[] { certain } : new[] { false, true })
                foreach (byte left in _begun ? new byte[] { 3 } : new byte[] { 0, 1, 2, 3 })
                    state.Plans.Add(new(enabled, left, 0, false));
            _states[pet] = state;
        }
        else if (Enabled(pet, sp) is { } enabled)
        {
            var narrowed = state.Plans.Where(p => p.Enabled == enabled).ToHashSet();
            if (narrowed.Count > 0) state.Plans = narrowed;
        }
        return state;
    }
    private void Sync(uint uid, byte next, uint round)
    {
        if (!Known(uid) || next is < 1 or > 6 || Find(new(uid, next)) is not { Id: > 0 } incoming) return;
        byte previous = _active.GetValueOrDefault(uid);
        if (previous == next) return;
        if (previous > 0) _leftAtRound[new(uid, previous)] = round;
        _leftAtRound.Remove(new(uid, next));
        if (previous > 0)
        {
            var oldPet = new Pet(uid, previous);
            if (_states.TryGetValue(oldPet, out var leaving)) { leaving.InEntry = false; leaving.RecordedOpponent = 0; leaving.OpponentStages = null; }
            _chains.Remove(oldPet);
            if (Relevant(incoming))
            {
                var entered = Ensure(new(uid, next), incoming);
                entered.EntryRound = entered.FirstSkillRound = round; entered.InEntry = true; entered.SnapshotCommitted = false;
                entered.DraftHp = entered.SnapshotHp = null; entered.DraftStages = entered.SnapshotStages = null;
                entered.StageThreeObserved = entered.StageThreeCertain = false;
                entered.Plans = entered.Plans.Select(p => p with { Used = false }).ToHashSet();
            }
        }
        _active[uid] = next;
    }
    public void OnReplace(ReplaceSpirit change)
    {
        if (!Known(change.Id) || change.OldIndex == change.NewIndex) return;
        if (!_active.ContainsKey(change.Id)) _active[change.Id] = change.OldIndex;
        uint entryRound = _model.Round + 1;
        Sync(change.Id, change.NewIndex, entryRound);
        _replacements[change.Id] = (change.OldIndex, change.NewIndex, entryRound);
        PublishAll();
    }
    private void ObserveIndex(uint uid, byte index, uint round)
    {
        // 独立换宠通知后补到的旧动作头不能令已进入的新宠再次虚假进场。
        if (_replacements.TryGetValue(uid, out var notice) && notice.Round >= round
            && _active.GetValueOrDefault(uid) == notice.Next && index == notice.Old) return;
        if (_active.GetValueOrDefault(uid) != index && _leftAtRound.GetValueOrDefault(new(uid, index)) >= round) return;
        Sync(uid, index, round);
    }
    private bool CommitSnapshots(uint nextRound)
    {
        bool changed = false;
        foreach (var state in _states.Values)
            if (state.InEntry && !state.SnapshotCommitted && nextRound > state.EntryRound)
            {
                state.SnapshotHp = state.DraftHp; state.SnapshotStages = state.DraftStages is null ? null : (int[])state.DraftStages.Clone();
                state.SnapshotCommitted = true; changed = true;
            }
        return changed;
    }
    public bool BeginDecision(uint round)
    {
        if (round < Math.Max(_round, _decisionRound)) return false;
        _decisionRound = round;
        bool changed = CommitSnapshots(round);
        return PublishAll() || changed;
    }

    public void ObserveRound(FightResult result, CombatCatalog? cat, Action<string>? trace = null)
    {
        if (_states.Count == 0 && !_model.MySpirits.Any(Relevant) && !_model.RivalSpirits.Any(Relevant)) return;
        if (result.Round < _model.Round || result.Round < _round) return;
        CommitSnapshots(result.Round);
        if (result.Round != _round || _shadow.Count == 0)
        {
            if (_round == 0 && result.Round > 1)
                foreach (var state in _states.Values) state.AttackBonusUncertain = true;
            if (_round != 0 && result.Round > _round + 1)
                foreach (var state in _states.Values)
                {
                    state.Missing = true;
                    state.Plans = state.Plans.SelectMany(p => Enumerable.Range(0, p.Enabled ? p.Remaining + 1 : 1)
                        .Select(n => p with { Remaining = p.Enabled ? (byte)n : p.Remaining, Shade = p.Enabled ? (byte)Math.Min(3, p.Shade + p.Remaining - n) : p.Shade })).ToHashSet();
                }
            _round = result.Round; _choices.Clear(); _actors.Clear(); _blocks.Clear(); _deltas.Clear(); _shadow.Clear(); _placementHeads.Clear();
            foreach (var pet in _leftAtRound.Where(p => p.Value < result.Round).Select(p => p.Key).ToArray()) _leftAtRound.Remove(pet);
            foreach (var (uid, team) in new[] { (_model.MyUin, _model.MySpirits), (_model.RivalUin, _model.RivalSpirits) })
                foreach (var sp in team) _shadow[new(uid, (byte)sp.Index)] = new() { Hp = sp.Hp, HpKnown = sp.MaxHp > 0, Stages = (int[])sp.Stages.Clone() };
        }
        foreach (var a in result.Blocks.Select(b => b.Value).OfType<AttackResInfo>())
            if (Known(a.OffenseId) && a.SkillType is >= 1 and <= 4)
            {
                if (a.SkillType == 1 && a.OffenseId == _model.MyUin &&
                    _model.ContinuationActions.ConfirmedOtherSkill(result.Round, a.OffenseIndex, a.SkillId)) continue;
                if (_choices.TryAdd(a.OffenseId, a)) continue;
                var first = _choices[a.OffenseId];
                if (Same(first, a) && !Executed(first) && Executed(a)) _choices[a.OffenseId] = a;
            }
        foreach (var block in result.Blocks)
        {
            if (block.Value is BuffAffect buff) { ObserveBuff(buff); if (buff.Other is { } other) ObserveBuff(other); continue; }
            if (block.Value is not AttackResInfo a || !Known(a.OffenseId) || !_blocks.Add(JsonSerializer.Serialize(a))) continue;
            // PP补帧继续结算效果，但不重新解释同一动作头；type5不能证明返场。
            if (a.SkillType is >= 1 and <= 4 && _placementHeads.Add((a.OffenseId, a.OffenseIndex,
                a.DefenseId, a.DefenseIndex, a.SkillType, a.SkillId)))
            {
                if (a.SkillType == CombatSession.SkillTypeChangeSpirit)
                {
                    if (a.SkillId is >= 1 and <= 6)
                    {
                        var slot = new Pet(a.OffenseId, (byte)a.SkillId);
                        Sync(slot.Uin, slot.Index, result.Round);
                        // 主动换上当轮记录精力；下一自然回合才是登场后的第1回合。
                        if (_states.TryGetValue(slot, out var entered) && entered.InEntry && entered.EntryRound == result.Round)
                            entered.FirstSkillRound = result.Round + 1;
                        _replacements.Remove(slot.Uin);
                    }
                }
                else ObserveIndex(a.OffenseId, a.OffenseIndex, result.Round);
                if (Known(a.DefenseId) && (a.SkillType == CombatSession.SkillTypeChangeSpirit
                    || _active.GetValueOrDefault(a.OffenseId) == a.OffenseIndex))
                    ObserveIndex(a.DefenseId, a.DefenseIndex, result.Round);
            }
            var pet = new Pet(a.OffenseId, a.OffenseIndex);
            var source = Find(pet);
            if (source is not null && Relevant(source) && a.SkillId == PassiveSkill && a.SkillType is 1 or 5 && Executed(a)) _seenPassive.Add(pet);
            bool primary = a.SkillType == 1 && Executed(a) && _choices.TryGetValue(a.OffenseId, out var chosen)
                && Same(chosen, a) && _actors.Add(a.OffenseId);
            if (source is not null && Relevant(source) && primary && Fresh(pet, a, result.Round))
            {
                var state = Ensure(pet, source);
                uint age = state.InEntry && result.Round >= state.FirstSkillRound ? result.Round - state.FirstSkillRound + 1 : 0;
                if (age == 3)
                {
                    state.StageThreeObserved = state.Plans.Any(p => p.Enabled);
                    state.StageThreeCertain = state.Plans.All(p => p.Enabled);
                }
                // 112353 R17 用道具，R18 主动出招才回溯。就绪后等这次登场的第一招。
                if (age >= 4 && state.Plans.Any(p => p.Enabled && !p.Used && p.Remaining > 0))
                {
                    state.Plans = state.Plans.Select(p => p.Enabled && !p.Used && p.Remaining > 0
                        ? p with { Remaining = (byte)(p.Remaining - 1), Shade = (byte)Math.Min(3, p.Shade + 1), Used = true } : p).ToHashSet();
                    trace?.Invoke($"shadow-rewind round={result.Round} side={(pet.Uin == _model.MyUin ? "my" : "rival")} index={pet.Index} candidates={state.Plans.Count}");
                }
                if (a.SkillId == RecordSkill && !a.IsMiss) RecordOpponent(pet, state, a);
            }
            ObserveAttack(a);
        }
        ApplyFinalStages(result);
        foreach (var pair in _states)
            if (pair.Value.InEntry && pair.Value.EntryRound == result.Round && _active.GetValueOrDefault(pair.Key.Uin) == pair.Key.Index
                && _shadow.TryGetValue(pair.Key, out var shadow))
            { pair.Value.DraftHp = shadow.HpKnown ? shadow.Hp : null; pair.Value.DraftStages = (int[])shadow.Stages.Clone(); }
        PublishAll();
    }
    private bool Fresh(Pet pet, AttackResInfo a, uint round)
    {
        if (_chains.TryGetValue(pet, out var chain) && chain.Skill == a.SkillId && chain.Round + 1 == round && chain.Phase < chain.Length &&
            !(pet.Uin == _model.MyUin && _model.ContinuationActions.Matches(round, pet.Index, a.SkillId)))
        { _chains[pet] = (chain.Skill, round, chain.Phase + 1, chain.Length); return false; }
        _chains.Remove(pet);
        if (a.SkillId == ChainSkill)
        {
            uint enemy = pet.Uin == _model.MyUin ? _model.RivalUin : _model.MyUin;
            var target = new Pet(enemy, _active.GetValueOrDefault(enemy));
            if (_shadow.TryGetValue(target, out var stats))
                _chains[pet] = (a.SkillId, round, 1, Math.Min(4, 2 + stats.Stages.Where(n => n > 0).Sum() / 2));
        }
        return true;
    }
    private void RecordOpponent(Pet source, State state, AttackResInfo a)
    {
        uint enemy = source.Uin == _model.MyUin ? _model.RivalUin : _model.MyUin;
        byte index = _active.GetValueOrDefault(enemy);
        if (index == 0 || state.RecordedOpponent == index || !_shadow.TryGetValue(new(enemy, index), out var target)) return;
        state.RecordedOpponent = index; state.OpponentStages = (int[])target.Stages.Clone();
        var shades = state.Plans.Select(p => p.Shade >= 2 ? 2 : 1).Distinct().ToArray();
        state.OpponentStagesUncertain = shades.Length != 1;
        // 这是自己保存的记录，不对真实目标能力等级写值。
        var foe = Find(new(enemy, index));
        if (foe is not null && (foe.IntensifyLock & (1 << 5)) == 0 && shades.Length == 1) state.OpponentStages[5] = shades[0];
    }
    private static bool Executed(AttackResInfo a) => a.IsMiss || a.AttackAffects.Count > 0;
    private static bool Same(AttackResInfo a, AttackResInfo b) => a.OffenseId == b.OffenseId && a.OffenseIndex == b.OffenseIndex
        && a.SkillType == b.SkillType && a.SkillId == b.SkillId;
    private void ObserveAttack(AttackResInfo a)
    {
        var occurrences = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var af in a.AttackAffects)
        {
            string key = JsonSerializer.Serialize(new { a.OffenseId, a.OffenseIndex, a.SkillType, a.SkillId,
                af.Id, af.Index, af.IsPp, af.HpVar, af.ProVars, af.HasAllHp, af.AllSpiritsHp });
            // 同一动作内可以连续降两次同样的强化；补发该动作时，两条都已经算过。
            int occurrence = occurrences.GetValueOrDefault(key) + 1;
            occurrences[key] = occurrence;
            if (!_deltas.Add($"{occurrence}:{key}")) continue;
            Update(new(af.Id, af.Index), af.HpVar, af.ProVars, af.IsPp);
            if (af.HasAllHp)
                for (int i = 0; i < af.AllSpiritsHp.Count && i < 6; i++)
                    if (_shadow.TryGetValue(new(af.Id, (byte)(i + 1)), out var s)) { s.Hp = af.AllSpiritsHp[i]; s.HpKnown = true; }
        }
    }
    private void ObserveBuff(BuffAffect b)
    {
        if (_deltas.Add(JsonSerializer.Serialize(new { Kind = "buff", b.Id, b.Index, b.BuffId, b.IsRemove, b.HpVar, b.ProVars })))
            Update(new(b.Id, b.Index), b.HpVar, b.ProVars);
    }
    private void Update(Pet pet, HpVar hp, SpiritProps props, bool isPp = false)
    {
        if (!_shadow.TryGetValue(pet, out var s)) return;
        if (hp.HitTimes > 0 || !isPp && (hp.HpV != 0 || hp.HpLeft > 0)) { s.Hp = hp.HpLeft; s.HpKnown = true; }
        int[] delta = { props.Pa, props.Pd, props.Ma, props.Md, props.Ve, props.Sp, props.Dp, props.Crit };
        if (_states.TryGetValue(pet, out var state) && state.Plans.Any(p => p.Enabled && p.Shade > 0))
        {
            int dropped = delta.Where(n => n < 0).Sum(n => -n);
            if (dropped > 0)
            {
                if (state.Plans.All(p => p.Enabled && p.Shade > 0))
                {
                    state.AttackBonusLower = Math.Min(300, state.AttackBonusLower + 20 * dropped);
                    // 达到强化下限时，实际下降可能小于技能应降的级数。
                    for (int i = 0; i < delta.Length; i++)
                        if (delta[i] < 0 && s.Stages[i] + delta[i] <= (i == 5 ? -12 : -6))
                            state.AttackBonusUncertain = true;
                }
                else state.AttackBonusUncertain = true;
            }
        }
        for (int i = 0; i < 8; i++) s.Stages[i] = Math.Clamp(s.Stages[i] + delta[i], i == 5 ? -12 : -6, 6);
    }
    private void ApplyFinalStages(FightResult result)
    {
        if (result.CombatResInfo is null || result.Spirit0Uid == result.Spirit1Uid) return;
        foreach (var (uid, p) in new[] { (result.Spirit0Uid, result.Spirit0Base), (result.Spirit1Uid, result.Spirit1Base) })
            if (_shadow.TryGetValue(new(uid, _active.GetValueOrDefault(uid)), out var s))
                s.Stages = new[] { (int)p.Pa, p.Pd, p.Ma, p.Md, p.Ve, p.Sp, p.Dp, p.Crit };
    }
    private bool PublishAll()
    {
        bool changed = false;
        foreach (var (uid, team) in new[] { (_model.MyUin, _model.MySpirits), (_model.RivalUin, _model.RivalSpirits) })
            foreach (var sp in team)
            {
                if (!Relevant(sp)) { changed |= sp.TalentDisplayMarks.Remove(SelfKey); continue; }
                var pet = new Pet(uid, (byte)sp.Index); var state = Ensure(pet, sp);
                var shades = state.Plans.Select(p => (int)p.Shade).Distinct().ToArray();
            var mark = new TalentDisplayMark("shadow_rewind", Tip(state), HoverOnly: true, Summary: Summary(state))
                { ResourceLayers = shades.Length == 1 ? shades[0] : null };
                changed |= sp.TalentDisplayMarks.GetValueOrDefault(SelfKey) != mark;
                sp.TalentDisplayMarks[SelfKey] = mark;
            }
        return changed;
    }
    private string RewindTiming(State state)
    {
        if (!state.InEntry || state.Plans.All(p => !p.Enabled || p.Shade == 3)) return "";
        if (state.Plans.All(p => p.Used)) return "已回溯";
        if (state.Missing || state.Plans.Any(p => !p.Enabled || p.Used || p.Remaining == 0)) return "";
        uint now = Math.Max(Math.Max(_round, _decisionRound), state.FirstSkillRound), due = state.FirstSkillRound + 3;
        return now < due ? $"回溯剩{due - now}回合" : "可回溯";
    }
    private string Summary(State state)
    {
        var shades = state.Plans.Select(p => (int)p.Shade).Distinct().ToArray();
        string timing = RewindTiming(state);
        string text = (timing.Length > 0 ? timing + " · " : "") + "湮影 " + CounterValueText.Fraction(shades, 3);
        if (state.ConfirmedAttackBonus is int bonus) text += $" · 物攻增益 +{bonus}";
        return text;
    }
    private static string Values(IEnumerable<int> numbers, int max)
    { var n = numbers.Distinct().Order().ToArray(); return (n.Length == 1 ? n[0].ToString() : "可能为" + string.Join('、', n)) + "/" + max; }
    private string Tip(State state)
    {
        var text = new StringBuilder("暗影回溯（按已观察动作推断）\n回溯次数：")
            .Append(Values(state.Plans.Select(p => (int)p.Remaining), 3)).Append("\n湮影：")
            .Append(Values(state.Plans.Select(p => (int)p.Shade), 3)).Append("\n回溯次数与湮影全局有效，换下保留。");
        if (state.Plans.All(p => !p.Enabled)) text.Append("\n本局血脉未启用或未携带啸月呼星，不触发暗影回溯。");
        else if (state.Plans.Any(p => !p.Enabled)) text.Append("\n血脉或啸月呼星未公开，保留未启用候选。");
        if (!state.InEntry) text.Append("\n本次未建立非首发入场计划（首发或已换下）。");
        else
        {
            text.Append($"\n本次入场：第{state.EntryRound}自然回合；从第{state.FirstSkillRound}回合开始计时。");
            text.Append("\n入场自然回合末记录：精力").Append(state.SnapshotCommitted ? state.SnapshotHp?.ToString() ?? "未知" : "待回合结束确认");
            if (state.SnapshotStages is { } record) text.Append("；强化：").Append(StageText(record));
            if (state.StageThreeObserved) text.Append(state.StageThreeCertain ? "\n第3回合主动用技前强化条件：已触发。" : "\n第3回合强化：是否启用待确认。");
            text.Append("\n本次回溯：").Append(state.Plans.All(p => p.Used) ? "已用一次" : state.Plans.Any(p => p.Used) ? "是否已触发待确认" : "尚未观察到触发");
        }
        if (state.RecordedOpponent > 0)
        {
            text.Append($"\n砺爪记录：对方第{state.RecordedOpponent}位（仅保存在自身记录中）。");
            if (state.OpponentStages is { } record) text.Append("\n记录强化：").Append(StageText(record));
            if (state.OpponentStagesUncertain) text.Append("；其中命中等级待确认");
        }
        text.Append("\n").Append(RewindTiming(state));
        if (state.ConfirmedAttackBonus is int bonus) text.Append($"\n啸月被动物攻能力值增益：+{bonus}，上限300，换下保留。\n强化每降低一级，计算伤害时的物攻增加20点。");
        if (state.Missing) text.Append("\n缺少开局或中间回合，回溯读数保留候选。");
        text.Append("\n暮云额外耗PP沿用服务端状态；本模块不新增对手图案。");
        return text.ToString();
    }
    private static string StageText(int[] stages)
    {
        string[] names = { "物攻", "物防", "魔攻", "魔防", "速度", "命中", "闪避", "暴击" };
        var parts = stages.Select((n, i) => (n, i)).Where(p => p.n != 0).Select(p => names[p.i] + (p.n > 0 ? "+" : "") + p.n).ToArray();
        return parts.Length == 0 ? "全0" : string.Join('、', parts);
    }
}
