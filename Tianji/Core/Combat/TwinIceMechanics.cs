using System.Text;
using System.Text.Json;

namespace Tianji.Core.Combat;

/// <summary>超大双筒丁丁的冰晶／冰雪展示。自身资源只进悬停，冰雪标记写在实际目标身上。</summary>
public sealed class TwinIceMechanics
{
    public const uint Species = 2900, Lemon = 3768, Smash = 3769, DoubleIce = 3770, Snow = 3771;
    public const ushort Talent = 115;
    private const string Prefix = "twin/", SelfKey = "twin/self", IceKey = "twin/ice";
    private readonly CombatModel _model;
    private readonly record struct Pet(uint Uin, byte Index);
    private sealed class Own { public int Min, Max; public uint LemonUntil, CertainLemonUntil, SnowUntil; public bool UnknownTarget; }
    private sealed record Ambiguous(int Min, int Max, bool Hit, bool AlreadyTicked = false);
    private readonly Dictionary<Pet, Own> _own = new();
    private readonly Dictionary<uint, byte> _field = new();
    private readonly HashSet<Pet> _ice = new();
    private readonly Dictionary<Pet, int> _hp = new();
    private readonly Dictionary<Pet, byte[]> _pps = new();
    private readonly HashSet<Pet> _unsettledPps = new();
    private readonly Dictionary<uint, AttackResInfo> _choices = new();
    private readonly HashSet<uint> _actors = new();
    private readonly HashSet<string> _blocks = new(StringComparer.Ordinal), _hpUpdates = new(StringComparer.Ordinal);
    private readonly HashSet<Pet> _lemonTicks = new();
    private readonly HashSet<Pet> _iceMarkTicks = new();
    private readonly Dictionary<Pet, Ambiguous> _ambiguous = new();
    // 效果补帧仍处理；同一动作头只校正一次在场位，续段不能让离场宠返场。
    private readonly HashSet<string> _entryHeads = new(StringComparer.Ordinal);
    private readonly Dictionary<Pet, uint> _explicitLeft = new();
    private uint _round, _decision;

    public TwinIceMechanics(CombatModel model) => _model = model;
    private bool Known(uint uid) => uid != 0 && (uid == _model.MyUin || uid == _model.RivalUin);
    private SpiritState? Find(Pet pet) => pet.Uin == _model.MyUin ? BattleState.Find(_model.MySpirits, pet.Index)
        : pet.Uin == _model.RivalUin ? BattleState.Find(_model.RivalSpirits, pet.Index) : null;
    private bool Relevant(Pet pet) => Find(pet) is { } s && (s.Id == Species || BloodRules.HasAwakenedTalent(s, Talent)
        || s.SkillIds.Any(id => (uint)id is >= 3768 and <= 3771));
    private static bool Executed(AttackResInfo a) => a.IsMiss || a.AttackAffects.Count > 0;
    private static bool LemonContinuationExecuted(AttackResInfo a) => a.IsMiss || a.AttackAffects.Any(af =>
        af.HasHpReceipt()
        || af.BuffVars.Count > 0 || af.ImmunityVars.Count > 0
        || af.ProVars is not { Pa: 0, Pd: 0, Ma: 0, Md: 0, Ve: 0, Sp: 0, Dp: 0, Crit: 0 });
    internal static bool HasEmptyLemonCarryReceipt(AttackResInfo a) =>
        a is { SkillId: Lemon, SkillType: 1, IsHurt: true, IsMiss: false, AttackAffects.Count: 0 }
        && (a.MyImbuff & 0x8000) != 0;
    private bool Ongoing(Pet pet, uint round) => _own.TryGetValue(pet, out var s) && s.LemonUntil >= round;
    public void Reset()
    {
        foreach (var sp in _model.MySpirits.Concat(_model.RivalSpirits))
            foreach (var key in sp.TalentDisplayMarks.Keys.Where(k => k.StartsWith(Prefix, StringComparison.Ordinal)).ToArray()) sp.TalentDisplayMarks.Remove(key);
        _entryHeads.Clear(); _explicitLeft.Clear(); _own.Clear(); _field.Clear(); _ice.Clear(); _hp.Clear(); _pps.Clear(); _unsettledPps.Clear(); _choices.Clear();
        _actors.Clear(); _blocks.Clear(); _hpUpdates.Clear(); _lemonTicks.Clear(); _iceMarkTicks.Clear(); _ambiguous.Clear(); _round = _decision = 0;
    }
    public void Begin()
    { SeedPps(); Enter(_model.MyUin, (byte)_model.MyActiveIndex); Enter(_model.RivalUin, (byte)_model.RivalActiveIndex); Publish(); }
    private void SeedPps()
    {
        foreach (var (uid, team) in new[] { (_model.MyUin, _model.MySpirits), (_model.RivalUin, _model.RivalSpirits) })
            foreach (var sp in team)
                if (sp.PpKnown) _pps.TryAdd(new(uid, (byte)sp.Index), (byte[])sp.Pps.Clone());
    }
    private void Enter(uint uid, byte index)
    {
        var pet = new Pet(uid, index);
        if (!Known(uid) || index is < 1 or > 6 || Find(pet) is not { Id: > 0 }) return;
        byte old = _field.GetValueOrDefault(uid);
        if (old == index) return;
        if (old > 0 && _own.TryGetValue(new(uid, old), out var leaving))
        { leaving.Min = 0; leaving.CertainLemonUntil = 0; } // 离场是否保留冰晶未明确，保留0～旧值。
        _field[uid] = index;
        if (Relevant(pet)) _own.TryAdd(pet, new());
    }
    private bool DepartedAction(AttackResInfo a) => a.SkillType != 2
        && _explicitLeft.ContainsKey(new(a.OffenseId, a.OffenseIndex))
        && _field.GetValueOrDefault(a.OffenseId) != a.OffenseIndex;
    private void ExplicitEnter(uint uid, byte oldIndex, byte newIndex)
    {
        if (!Known(uid) || newIndex is < 1 or > 6 || Find(new(uid, newIndex)) is not { Id: > 0 }) return;
        // Replace通知可能早于该自然轮首帧；至少覆盖当前/下一自然轮，不能在首帧到达时清掉。
        if (oldIndex != newIndex) _explicitLeft[new(uid, oldIndex)] = Math.Max(_round, _model.Round) + 1;
        _explicitLeft.Remove(new(uid, newIndex));
        Enter(uid, newIndex);
    }
    public void OnReplace(ReplaceSpirit cs)
    { if (!_field.ContainsKey(cs.Id)) _field[cs.Id] = cs.OldIndex; ExplicitEnter(cs.Id, cs.OldIndex, cs.NewIndex); Publish(); }
    internal byte FieldIndex(uint uid) => _field.GetValueOrDefault(uid);
    public bool BeginDecision(uint round) { _decision = Math.Max(_decision, round); return Publish(); }
    public void ObserveRound(FightResult result, CombatCatalog? cat, Action<string>? trace = null)
    {
        if (result.Round < _round || result.Round < _model.Round) return;
        if (_own.Count == 0 && _ice.Count == 0 && !_model.MySpirits.Concat(_model.RivalSpirits).Any(s => s.TalentId == Talent || s.Id == Species || s.SkillIds.Any(id => (uint)id is >= Lemon and <= Snow))) return;
        if (_field.Count == 0) Begin();
        if (result.Round != _round)
        {
            foreach (var pair in _ambiguous)
            {
                if (_own.TryGetValue(pair.Key, out var pending))
                    pending.LemonUntil = Math.Max(pending.LemonUntil, _round + 4);
            }
            _entryHeads.Clear();
            foreach (var departed in _explicitLeft.Where(x => x.Value < result.Round).Select(x => x.Key).ToArray()) _explicitLeft.Remove(departed);
            _round = result.Round; _choices.Clear(); _actors.Clear(); _blocks.Clear(); _hpUpdates.Clear(); _lemonTicks.Clear(); _iceMarkTicks.Clear(); _ambiguous.Clear();
            _hp.Clear(); SeedPps();
            foreach (var (uid, team) in new[] { (_model.MyUin, _model.MySpirits), (_model.RivalUin, _model.RivalSpirits) })
                foreach (var sp in team)
                {
                    var pet = new Pet(uid, (byte)sp.Index);
                    _hp[pet] = sp.Hp;
                }
        }
        foreach (var a in result.Blocks.Select(b => b.Value).OfType<AttackResInfo>())
        {
            if (!Known(a.OffenseId) || DepartedAction(a) || a.SkillType is < 1 or > 4) continue;
            if (a.SkillType == 1 && a.SkillId == Lemon && a.OffenseId == _model.MyUin &&
                _model.ContinuationActions.ConfirmedOtherSkill(_round, a.OffenseIndex, Lemon)) continue;
            // 旧持续技能先不抢本轮主动位；确认重施要在按顺序更新PP后判，
            // 否则前一段对手删PP会被预扫描误认作本技能主动消耗。
            if (a.SkillType == 1 && a.SkillId == Lemon && Ongoing(new(a.OffenseId, a.OffenseIndex), _round)) continue;
            if (!_choices.TryAdd(a.OffenseId, a) && _choices[a.OffenseId] is { } old && old.SkillType == a.SkillType
                && old.OffenseIndex == a.OffenseIndex && old.SkillId == a.SkillId && !Executed(old) && Executed(a)) _choices[a.OffenseId] = a;
        }
        foreach (var block in result.Blocks)
        {
            if (block.Value is BuffAffect buff)
            { Hp(buff.Id, buff.Index, buff.HpVar, buff.HasHpReceipt()); if (buff.Other is { } other) Hp(other.Id, other.Index, other.HpVar, other.HasHpReceipt()); continue; }
            if (block.Value is not AttackResInfo a || !Known(a.OffenseId) || !_blocks.Add(JsonSerializer.Serialize(a))) continue;
            if (a.SkillType != 5 && _entryHeads.Add(JsonSerializer.Serialize(new {
                a.OffenseId, a.OffenseIndex, a.SkillType, a.SkillId, a.DefenseId, a.DefenseIndex })))
            {
                if (a.SkillType == 2)
                { if (a.SkillId is >= 1 and <= 6) ExplicitEnter(a.OffenseId, a.OffenseIndex, (byte)a.SkillId); }
                else if (!_explicitLeft.ContainsKey(new(a.OffenseId, a.OffenseIndex))) Enter(a.OffenseId, a.OffenseIndex);
                if (!_explicitLeft.ContainsKey(new(a.DefenseId, a.DefenseIndex))) Enter(a.DefenseId, a.DefenseIndex);
            }
            var pet = new Pet(a.OffenseId, a.OffenseIndex);
            bool hasOwn = _own.TryGetValue(pet, out var state);
            // 同轮同槽的成功回执优先于净 PP 变化。选了其他招时，旧柠檬头不能抢主动位。
            bool otherChosen = a.SkillId == Lemon && a.OffenseId == _model.MyUin &&
                _model.ContinuationActions.ConfirmedOtherSkill(_round, a.OffenseIndex, Lemon);
            bool recast = a.SkillId == Lemon && a.SkillType == 1 && !DepartedAction(a)
                && !_actors.Contains(a.OffenseId) && !otherChosen &&
                (a.OffenseId == _model.MyUin && _model.ContinuationActions.Matches(_round, a.OffenseIndex, Lemon)
                    || LemonRecastEvidence(a));
            // 101923 R11：萌化先出手，旧柠檬空头与实收全免确认本轮冰晶结算。
            bool emptyCarry = HasEmptyLemonCarryReceipt(a) && state?.CertainLemonUntil >= _round
                && _hp.GetValueOrDefault(pet) > 0 && _actors.Contains(a.OffenseId)
                && _choices.GetValueOrDefault(a.OffenseId) is { SkillType: 1 } active && active.OffenseIndex == a.OffenseIndex
                && active.SkillId != Lemon
                && (a.OffenseId != _model.MyUin || !_model.ContinuationActions.Matches(_round, a.OffenseIndex, Lemon));
            // type5的旧PP尾块不是续段证据；不占本轮名额，后补真实效果仍可计一次。
            // 首段/重施的type1仍沿用自身PP与回血判断，不混用持续段门限。
            bool lemonTick = a.SkillId == Lemon && hasOwn
                && (!otherChosen || Ongoing(pet, _round) && (emptyCarry || LemonContinuationExecuted(a)))
                && (emptyCarry || a.SkillType == 1 && Executed(a) || a.SkillType == 5 && Ongoing(pet, _round) && LemonContinuationExecuted(a))
                && !DepartedAction(a) && _field.GetValueOrDefault(a.OffenseId) == a.OffenseIndex;
            // 明确type5续段独立于本轮主动技能；先使用其他招式不能吞掉随后柠檬的冰晶结算。
            bool continuation = a.SkillId == Lemon && hasOwn && Ongoing(pet, _round)
                && a.SkillType is 1 or 5 && !recast;
            if (lemonTick && (_lemonTicks.Add(pet) || recast))
            {
                if (continuation)
                {
                    if (a.SkillType == 1 && !otherChosen && !_actors.Contains(a.OffenseId))
                    { _ambiguous[pet] = new(state!.Min, state.Max, !a.IsMiss); state.Min = a.IsMiss ? 0 : 1; state.Max = a.IsMiss ? 0 : Math.Min(5, state.Max + 1); }
                    else { state!.Min = a.IsMiss ? 0 : Math.Min(5, state.Min + 1); state.Max = a.IsMiss ? 0 : Math.Min(5, state.Max + 1); }
                }
                else if (a.SkillType == 1 && !otherChosen && !DepartedAction(a) && !_actors.Contains(a.OffenseId))
                {
                    _ambiguous.Remove(pet);
                    _actors.Add(a.OffenseId); state!.Min = state.Max = a.IsMiss ? 0 : 1;
                    state.LemonUntil = state.CertainLemonUntil = _round + 4;
                    NoteConfirmedLemonPps(pet, a);
                }
            }
            else if (lemonTick && a.SkillType == 1 && !otherChosen && continuation && !_actors.Contains(a.OffenseId) && !_ambiguous.ContainsKey(pet))
            {
                _ambiguous[pet] = new(state!.Min, state.Max, !a.IsMiss, AlreadyTicked: true);
                state.Min = Math.Min(state.Min, a.IsMiss ? 0 : 1);
                state.Max = Math.Max(state.Max, a.IsMiss ? 0 : 1);
            }
            if (!DepartedAction(a) && _choices.TryGetValue(a.OffenseId, out var choice) && choice.SkillType == a.SkillType
                && choice.OffenseIndex == a.OffenseIndex && choice.SkillId == a.SkillId
                && a.SkillType is >= 1 and <= 4 && (a.SkillType != 1 || Executed(a)
                    // 真机R30/R58的瞬间萌化可只有空头；仍占主动位，后续柠檬明确是持续结算。
                    || a.SkillId == 1426 && a.AttackAffects.Count == 0) && _actors.Add(a.OffenseId))
            {
                if (_ambiguous.Remove(pet, out var old) && hasOwn)
                {
                    state!.Min = old.AlreadyTicked ? old.Min : old.Hit ? Math.Min(5, old.Min + 1) : 0;
                    state.Max = old.AlreadyTicked ? old.Max : old.Hit ? Math.Min(5, old.Max + 1) : 0;
                }
                if (hasOwn && a.SkillId == Snow && a.SkillType == 1 && !a.IsMiss) state!.SnowUntil = _round + 4;
            }
            // 用户确认每回合均赋冰雪，先当前位；是否重施只影响冰晶，不能令同轮多挂一只。
            if (lemonTick && !_iceMarkTicks.Contains(pet) && MarkNext(pet, state!)) _iceMarkTicks.Add(pet);
            foreach (var af in a.AttackAffects)
            {
                if (af.IsPp && Known(af.Id))
                { var owner = new Pet(af.Id, af.Index); _pps[owner] = (byte[])af.PpVar.Clone(); _unsettledPps.Remove(owner); }
                if (!_hpUpdates.Add(JsonSerializer.Serialize(new { a.OffenseId, a.OffenseIndex, a.SkillType, a.SkillId, af.Id, af.Index, af.IsPp, af.HpVar, af.HasAllHp, af.AllSpiritsHp }))) continue;
                Hp(af.Id, af.Index, af.HpVar, af.HasHpReceipt());
                if (af.HasAllHp) for (int i = 0; i < af.AllSpiritsHp.Count && i < 6; i++) _hp[new(af.Id, (byte)(i + 1))] = af.AllSpiritsHp[i];
            }
        }
        Publish();
        trace?.Invoke($"twin-ice round={_round} sources={_own.Count} ice={_ice.Count}");
    }
    private void Hp(uint uid, byte index, HpVar value, bool hasHp)
    { if (hasHp) _hp[new(uid, index)] = value.HpLeft; }
    internal static bool HasLemonOpeningHeal(AttackResInfo a) => a.AttackAffects.Any(af =>
        af.Id == a.OffenseId && af.Index == a.OffenseIndex
        && (!af.IsPp || af.HpVar.HitTimes > 0) && af.HpVar.HpV > 0);

    private bool LemonRecastEvidence(AttackResInfo a)
    {
        // 持续段只有伤害/冰晶，重复主动使用才重新净化、回复并消耗本技能PP。
        // 缺这些证据的同技type1仍保留区间；不能仅因连续出现同一技能就猜成续段或重施。
        if (a.SkillType != 1 || a.SkillId != Lemon) return false;
        var pet = new Pet(a.OffenseId, a.OffenseIndex);
        if (HasLemonOpeningHeal(a)) return true;
        // 使用观察器保存的上一结算PP，而非已被本地出招/ACK提前扣过的模型PP。
        if (_unsettledPps.Contains(pet) || !_pps.TryGetValue(pet, out var before) || Find(pet) is not { } sp) return false;
        int slot = Array.IndexOf(sp.SkillIds, (ushort)Lemon);
        var after = a.AttackAffects.LastOrDefault(af => af.Id == pet.Uin && af.Index == pet.Index && af.IsPp)?.PpVar;
        return slot >= 0 && slot < before.Length && after is not null && slot < after.Length && after[slot] < before[slot];
    }
    private void NoteConfirmedLemonPps(Pet pet, AttackResInfo a)
    {
        if (a.AttackAffects.Any(af => af.Id == pet.Uin && af.Index == pet.Index && af.IsPp)) return;
        // 已由首段/真实回血确认使用，但没有这一次的绝对PP，不能仍拿施放前的PP作下一次基线。
        // 模型Pps也会被NoteSkillSent乐观扣减，无法证明下降来自ACK；不借模型值恢复可信。
        _unsettledPps.Add(pet);
    }
    private bool MarkNext(Pet source, Own state)
    {
        uint enemy = source.Uin == _model.MyUin ? _model.RivalUin : _model.MyUin;
        byte active = _field.GetValueOrDefault(enemy);
        if (!Known(enemy) || active is < 1 or > 6) { state.UnknownTarget = true; return false; }
        if (active == 6) return false; // 用户明确6号位例外：不新增到6，也不向1号位回绕。
        var team = enemy == _model.MyUin ? _model.MySpirits : _model.RivalSpirits;
        for (int index = active; index < 6; index++)
        {
            var sp = team.FirstOrDefault(s => s.Index == index);
            if (sp is null)
            {
                // 单宠NPC到此即队尾；缺失槽位之后还有宠物时，不能猜该缺失位已死亡。
                if (team.Any(s => s.Index > index)) state.UnknownTarget = true;
                return false;
            }
            var target = new Pet(enemy, (byte)sp.Index);
            if (sp.Id == 0 || !_hp.TryGetValue(target, out int hp) || hp == 0 && sp.MaxHp == 0)
            { state.UnknownTarget = true; return false; }
            if (hp <= 0 || _ice.Contains(target)) continue;
            _ice.Add(target);
            sp.TalentDisplayMarks[IceKey] = new("ice_mark", "冰雪", HoverOnly: false, Summary: "冰雪");
            return true;
        }
        return false;
    }
    private bool Publish()
    {
        bool changed = false;
        foreach (var pair in _own)
        {
            var pet = pair.Key; var state = pair.Value; var sp = Find(pet);
            if (sp is null) continue;
            string crystal = CounterValueText.Bounds(state.Min, state.Max) + "层";
            var sb = new StringBuilder("冰晶 ").Append(crystal);
            uint display = Math.Max(_round, _decision); int offset = _decision > _round ? 1 : 0;
            int left = Math.Max(0, (int)state.LemonUntil - (int)display + offset);
            if (left > 0) sb.Append("\n柠檬吹雪 ").Append(state.CertainLemonUntil == state.LemonUntil ? "" : "≤").Append(left).Append("回合");
            int snow = Math.Max(0, (int)state.SnowUntil - (int)display - (_decision > _round ? 0 : 1));
            if (snow > 0) sb.Append("\n柠檬必中 ").Append(snow).Append("回合");
            var mark = new TalentDisplayMark("twin_sonata", sb.ToString(), HoverOnly: true, Summary: "冰晶 " + crystal)
                { ResourceLayers = state.Min == state.Max ? state.Min : null };
            if (!sp.TalentDisplayMarks.TryGetValue(SelfKey, out var old) || old != mark) { sp.TalentDisplayMarks[SelfKey] = mark; changed = true; }
        }
        return changed;
    }
    internal (int Min, int Max, int Ice)? Read(uint uid, byte index) => _own.TryGetValue(new(uid, index), out var s)
        ? (s.Min, s.Max, _ice.Count(p => p.Uin != uid)) : null;
}
