using System.Text.Json;

namespace Tianji.Core.Combat;

/// <summary>
/// 墨菲斯·着色的只读展示观察器。着色/写生挂实际目标，储能只读服务器PP，不改战斗值或发送数据。
/// 来源：db_buff.json#/148/test_desc；lkb_skills.json#/1242～1246/formula_text。
/// </summary>
public sealed class MorpheusMechanics
{
    public const uint Species = 3338, Guard = 3744, Ink = 3745, Sea = 3746, Wind = 3747, EnergySkill = 3748;
    public const ushort Talent = 114;
    private const string Prefix = "morpheus/", SelfKey = Prefix + "self";
    private readonly CombatModel _model;
    private readonly record struct Pet(uint Uin, byte Index);
    private sealed record Color(uint Species, int[] Attributes);
    // 回收有多个合法目标时保留各个结果；不把背包顺位当成未规定的选择规则。
    private readonly Dictionary<Pet, List<Dictionary<Pet, Color>>> _colors = new();
    private readonly Dictionary<Pet, byte[]> _serverPps = new();
    private readonly record struct EnergyRequest(Pet Pet, uint Species, uint Round, byte Slot, long Sequence);
    private readonly HashSet<EnergyRequest> _energyRequests = new(), _energyAcks = new();
    private bool _energyRequestOverflow;
    private long _energyRequestSequence;
    private readonly Dictionary<Pet, int> _hp = new();
    private readonly Dictionary<uint, byte> _field = new();
    private readonly Dictionary<Pet, uint> _left = new();
    private readonly Dictionary<uint, AttackResInfo> _choices = new();
    private readonly HashSet<uint> _actors = new();
    private readonly HashSet<string> _blocks = new(StringComparer.Ordinal), _effects = new(StringComparer.Ordinal), _heads = new(StringComparer.Ordinal);
    private CombatCatalog? _catalog;
    private uint _round;

    public MorpheusMechanics(CombatModel model) => _model = model;
    private bool Known(uint uid) => uid != 0 && (uid == _model.MyUin || uid == _model.RivalUin);
    private uint Enemy(uint uid) => uid == _model.MyUin ? _model.RivalUin : uid == _model.RivalUin ? _model.MyUin : 0;
    private SpiritState? Find(Pet pet) => pet.Uin == _model.MyUin ? BattleState.Find(_model.MySpirits, pet.Index)
        : pet.Uin == _model.RivalUin ? BattleState.Find(_model.RivalSpirits, pet.Index) : null;
    private bool Eligible(Pet pet) => Find(pet) is { } sp && (BloodRules.HasAwakenedTalent(sp, Talent)
        || pet.Uin == _model.RivalUin && sp.Id == Species && sp.TalentId == 0);
    private IEnumerable<(Pet Pet, SpiritState Spirit)> Pets()
    {
        foreach (var sp in _model.MySpirits) yield return (new(_model.MyUin, (byte)sp.Index), sp);
        foreach (var sp in _model.RivalSpirits) yield return (new(_model.RivalUin, (byte)sp.Index), sp);
    }
    private List<Dictionary<Pet, Color>>? Ensure(Pet owner)
    {
        if (!Eligible(owner)) return null;
        if (!_colors.TryGetValue(owner, out var states))
            _colors[owner] = states = new() { new() };
        return states;
    }
    public void Reset()
    {
        foreach (var (_, sp) in Pets())
            foreach (string key in sp.TalentDisplayMarks.Keys.Where(k => k.StartsWith(Prefix, StringComparison.Ordinal)).ToArray())
                sp.TalentDisplayMarks.Remove(key);
        _colors.Clear(); _serverPps.Clear(); _hp.Clear(); _field.Clear(); _left.Clear();
        _energyRequests.Clear(); _energyAcks.Clear(); _energyRequestOverflow = false;
        _energyRequestSequence = 0;
        _choices.Clear(); _actors.Clear(); _blocks.Clear(); _effects.Clear(); _heads.Clear(); _round = 0; _catalog = null;
    }
    public void Begin()
    {
        // Begin紧接ApplyStart；这里只接收开局已知的服务器值。后续Refresh不抄模型里乐观扣减的PP。
        foreach (var (pet, sp) in Pets())
        {
            if (sp.PpKnown) _serverPps[pet] = (byte[])sp.Pps.Clone();
            _hp[pet] = sp.Hp;
            Ensure(pet);
        }
        Enter(_model.MyUin, (byte)_model.MyActiveIndex);
        Enter(_model.RivalUin, (byte)_model.RivalActiveIndex);
        Refresh(null);
    }
    private void Enter(uint uid, byte index)
    {
        if (!Known(uid) || index is < 1 or > 6 || Find(new(uid, index)) is not { Id: > 0 }) return;
        _field[uid] = index;
        Ensure(new(uid, index)); // 着色和记录属性全局保留，进出场均不清。
    }
    private void ExplicitEnter(uint uid, byte oldIndex, byte next)
    {
        if (!Known(uid) || next is < 1 or > 6 || Find(new(uid, next)) is not { Id: > 0 }) return;
        if (oldIndex != next) _left[new(uid, oldIndex)] = Math.Max(_round, _model.Round) + 1;
        _left.Remove(new(uid, next));
        Enter(uid, next);
    }
    public void OnReplace(ReplaceSpirit change)
    {
        if (!Known(change.Id)) return;
        if (!_field.ContainsKey(change.Id)) _field[change.Id] = change.OldIndex;
        ExplicitEnter(change.Id, change.OldIndex, change.NewIndex);
        Refresh(null);
    }
    /// <summary>
    /// 采集层交付成功ACK，本组件再用本局真实上行请求唯一配对；无请求/迟到/多候选均不采用。
    /// 索引归属使用请求宠物，不校正出战位、不触发着色；相同绝对PP重复交付是幂等的。
    /// </summary>
    public bool NoteConfirmedUse(byte spiritIndex, byte skillIndex, byte ppLeft)
    {
        var owner = new Pet(_model.MyUin, spiritIndex);
        if (spiritIndex is < 1 or > 6 || skillIndex is < 1 or > 4 || !Eligible(owner)
            || Find(owner) is not { } source || source.SkillIds[skillIndex - 1] != EnergySkill) return false;
        if (_energyRequestOverflow) return false;
        var pending = _energyRequests.Where(r => r.Pet == owner && r.Slot == skillIndex && !_energyAcks.Contains(r)).ToArray();
        if (pending.Length != 1) return false;
        var request = pending[0];
        _energyAcks.Add(request);
        if (request.Species != source.Id || request.Round <= Math.Max(_round, _model.Round)) return false;
        if (!_serverPps.TryGetValue(owner, out var pps)) _serverPps[owner] = pps = new byte[4];
        pps[skillIndex - 1] = ppLeft;
        return Refresh(null);
    }
    /// <summary>只登记已经真正发送的己方储能技能请求；同轮两次真实上行分别保留，不冒充唯一配对。</summary>
    public void NoteRequestedUse(byte index, uint skill)
    {
        var owner = new Pet(_model.MyUin, index);
        if (_energyRequestOverflow || _model.StartedAt == default || skill != EnergySkill
            || !Eligible(owner) || Find(owner) is not { } source) return;
        int slot = Array.FindIndex(source.SkillIds, id => id == EnergySkill);
        if (slot < 0) return;
        if (_energyRequests.Count >= 128) { _energyRequestOverflow = true; return; }
        _energyRequests.Add(new(owner, source.Id, _model.Round + 1, (byte)(slot + 1), ++_energyRequestSequence));
    }
    internal byte FieldIndex(uint uid) => _field.GetValueOrDefault(uid);
    private bool Retired(AttackResInfo a) => a.SkillType != 2 && _left.ContainsKey(new(a.OffenseId, a.OffenseIndex))
        && _field.GetValueOrDefault(a.OffenseId) != a.OffenseIndex;
    private static bool Props(SpiritProps p) => p.Pa != 0 || p.Pd != 0 || p.Ma != 0 || p.Md != 0
        || p.Ve != 0 || p.Sp != 0 || p.Dp != 0 || p.Crit != 0;
    private static bool Execution(AttackResInfo a) => a.IsMiss || a.AttackAffects.Any(af =>
        af.HasHpReceipt() || af.HasAllHp
        || Props(af.ProVars) || af.BuffVars.Count > 0 || af.ImmunityVars.Count > 0);
    private bool Attacking(uint skill) => skill is 586 or 587 or 713 or 3360 or Ink or Sea or Wind
        || skill is not (189 or 226 or 712 or Guard or EnergySkill)
        && _catalog?.Skill(skill) is { DamageType: 1 or 2 };

    public void ObserveRound(FightResult result, CombatCatalog? cat, Action<string>? trace = null)
    {
        if (result.Round < _round || result.Round < _model.Round) return;
        if (cat is not null) _catalog = cat;
        if (_field.Count == 0) Begin();
        if (_round != result.Round)
        {
            _round = result.Round; _choices.Clear(); _actors.Clear(); _blocks.Clear(); _effects.Clear(); _heads.Clear();
            foreach (var pet in _left.Where(p => p.Value < result.Round).Select(p => p.Key).ToArray()) _left.Remove(pet);
            foreach (var (pet, sp) in Pets()) _hp[pet] = sp.Hp;
        }
        // type5续段不参与正式动作选择；纯PP旧尾块既不证明执行，也不抢占后补真实主动。
        foreach (var a in result.Blocks.Select(b => b.Value).OfType<AttackResInfo>())
            if (Known(a.OffenseId) && !Retired(a) && a.SkillType is >= 1 and <= 4
                && (a.SkillType != 1 || Execution(a))) _choices.TryAdd(a.OffenseId, a);
        foreach (var block in result.Blocks)
        {
            if (block.Value is BuffAffect buff)
            {
                ObserveHp(new(buff.Id, buff.Index), buff.HpVar, buff.HasHpReceipt());
                if (buff.Other is { } other) ObserveHp(new(other.Id, other.Index), other.HpVar, other.HasHpReceipt());
                continue;
            }
            if (block.Value is not AttackResInfo a || !Known(a.OffenseId) || !_blocks.Add(JsonSerializer.Serialize(a))) continue;
            if (a.SkillType != 5 && _heads.Add(JsonSerializer.Serialize(new {
                a.OffenseId, a.OffenseIndex, a.SkillType, a.SkillId, a.DefenseId, a.DefenseIndex })))
            {
                if (a.SkillType == 2 && a.SkillId is >= 1 and <= 6) ExplicitEnter(a.OffenseId, a.OffenseIndex, (byte)a.SkillId);
                else if (!_left.ContainsKey(new(a.OffenseId, a.OffenseIndex))) Enter(a.OffenseId, a.OffenseIndex);
                if (!_left.ContainsKey(new(a.DefenseId, a.DefenseIndex))) Enter(a.DefenseId, a.DefenseIndex);
            }
            bool formal = !Retired(a) && _choices.TryGetValue(a.OffenseId, out var chosen)
                && chosen.OffenseIndex == a.OffenseIndex && chosen.SkillType == a.SkillType && chosen.SkillId == a.SkillId;
            if (formal && a.SkillType is >= 1 and <= 4 && (a.SkillType != 1 || Execution(a)) && _actors.Add(a.OffenseId))
            {
                var owner = new Pet(a.OffenseId, a.OffenseIndex);
                var target = new Pet(a.DefenseId, a.DefenseIndex);
                if (a.SkillType == 1 && Attacking(a.SkillId) && a.DefenseId == Enemy(a.OffenseId)
                    && target.Index is >= 1 and <= 6 && Find(target) is { Id: > 0 } && Ensure(owner) is not null)
                    Use(owner, target, a.SkillId);
            }
            ObserveAffects(a);
        }
        Refresh(cat);
        trace?.Invoke($"morpheus round={_round} sources={_colors.Count}");
    }
    private Color Capture(Pet target)
    {
        uint species = Find(target)?.Id ?? 0;
        var attrs = _catalog?.Spirit(species)?.Features;
        return new(species, attrs is { Length: 1 or 2 } && attrs.All(x => x is >= 1 and <= 21)
            ? (int[])attrs.Clone() : Array.Empty<int>());
    }
    private void Use(Pet owner, Pet target, uint skill)
    {
        var states = _colors[owner];
        var next = new List<Dictionary<Pet, Color>>();
        foreach (var state in states)
        {
            // 技能自身回收先于“主动使用后”的血脉着色；本次攻击打死的场上目标不能当场下回收。
            var candidates = skill == Sea ? state.Keys.Where(p => p.Uin == Enemy(owner.Uin)
                && p.Index != _field.GetValueOrDefault(p.Uin) && _hp.TryGetValue(p, out int hp) && hp == 0).ToArray()
                : Array.Empty<Pet>();
            if (candidates.Length == 0) Add(state, null);
            else foreach (var candidate in candidates) Add(state, candidate);
        }
        _colors[owner] = next.GroupBy(StateKey, StringComparer.Ordinal).Select(g => g.First()).ToList();
        void Add(Dictionary<Pet, Color> before, Pet? remove)
        {
            var after = new Dictionary<Pet, Color>(before);
            if (remove.HasValue) after.Remove(remove.Value);
            if (!after.ContainsKey(target) && after.Count < 3) after[target] = Capture(target);
            next.Add(after);
        }
    }
    private static string StateKey(Dictionary<Pet, Color> state) => string.Join(';', state.OrderBy(p => p.Key.Uin)
        .ThenBy(p => p.Key.Index).Select(p => $"{p.Key.Uin}/{p.Key.Index}/{p.Value.Species}/{string.Join(',', p.Value.Attributes)}"));
    private void ObserveHp(Pet pet, HpVar hp, bool hasHp)
    {
        if (Known(pet.Uin) && Find(pet) is not null && (hasHp)) _hp[pet] = hp.HpLeft;
    }
    private void ObserveAffects(AttackResInfo a)
    {
        foreach (var af in a.AttackAffects)
        {
            if (!_effects.Add(JsonSerializer.Serialize(new { af.Id, af.Index, af.IsPp, af.PpVar, af.HpVar, af.HasAllHp, af.AllSpiritsHp }))) continue;
            var pet = new Pet(af.Id, af.Index);
            ObserveHp(pet, af.HpVar, af.HasHpReceipt());
            if (af.IsPp && Known(pet.Uin) && Find(pet) is not null && af.PpVar.Length >= 4)
                _serverPps[pet] = (byte[])af.PpVar.Clone();
            if (!af.HasAllHp || !Known(af.Id)) continue;
            for (byte index = 1; index <= af.AllSpiritsHp.Count && index <= 6; index++)
                if (Find(new(af.Id, index)) is not null) _hp[new(af.Id, index)] = af.AllSpiritsHp[index - 1];
        }
    }
    private int? Energy(Pet owner)
    {
        if (Find(owner) is not { } sp) return null;
        int slot = Array.FindIndex(sp.SkillIds, id => id == EnergySkill);
        if (slot < 0) return sp.SkillIds.Any(id => id != 0) ? 0 : null;
        return _serverPps.TryGetValue(owner, out var pps) && slot < pps.Length ? pps[slot] : null;
    }
    internal (int Min, int Max, int? Energy)? Read(uint uid, byte index)
    {
        var owner = new Pet(uid, index);
        return _colors.TryGetValue(owner, out var states) ? (states.Min(s => s.Count), states.Max(s => s.Count), Energy(owner)) : null;
    }
    public bool Refresh(CombatCatalog? cat)
    {
        if (cat is not null) _catalog = cat;
        var desired = new Dictionary<Pet, Dictionary<string, TalentDisplayMark>>();
        foreach (var (owner, source) in Pets())
        {
            var states = Ensure(owner);
            if (states is null) continue;
            string energy = Energy(owner) is { } value ? value + "层" : "未知";
            string count = states.Min(s => s.Count) == states.Max(s => s.Count) ? states[0].Count.ToString()
                : states.Min(s => s.Count) + "～" + states.Max(s => s.Count);
            Add(owner, SelfKey, new("morpheus_energy", $"储能：{energy}\n着色目标：{count}/3\n储能只取雕龙入画魂的服务器PP；未携带该技能时为0层。",
                HoverOnly: true, Summary: "储能 " + energy) {
                    ResourceLayers = Energy(owner) is { } energyLayers ? energyLayers : null,
                    SecondaryLayers = TalentDisplayMark.Consensus(states.Select(s => s.Count))
                });
            foreach (var target in states.SelectMany(s => s.Keys).Distinct())
            {
                bool certain = states.All(s => s.ContainsKey(target));
                var stamps = states.Where(s => s.ContainsKey(target)).Select(s => s[target]).ToArray();
                string[] attributes = stamps.Select(Attributes).Distinct(StringComparer.Ordinal).ToArray();
                string recorded = string.Join(" 或 ", attributes);
                string certainty = certain ? "着色" : "着色可能仍在（回收目标未唯一确定）";
                Add(target, Prefix + $"color/{owner.Uin}/{owner.Index}", new("morpheus_color",
                    $"{certainty}\n记录属性：{recorded}\n全局有效；换下或阵亡不自动清除。", certain ? null : "?", false,
                    certain ? "着色" : "着色 可能"));
            }
            if (source.MorpheusSketchIndex is >= 1 and <= 6)
            {
                var target = new Pet(owner.Uin, (byte)source.MorpheusSketchIndex);
                if (Find(target) is { Id: > 0, Hp: > 0, Died: false } && target != owner)
                    Add(target, Prefix + $"sketch/{owner.Uin}/{owner.Index}", new("morpheus_sketch",
                        "写生\n攻击被着色的对手时威力伤害提升20%。\n仅最新退场且存活队友有效，全局保留。", null, false, "写生"));
            }
        }
        bool changed = false;
        foreach (var (pet, sp) in Pets())
        {
            desired.TryGetValue(pet, out var marks);
            foreach (string key in sp.TalentDisplayMarks.Keys.Where(k => k.StartsWith(Prefix, StringComparison.Ordinal)
                && (marks is null || !marks.ContainsKey(k))).ToArray()) changed |= sp.TalentDisplayMarks.Remove(key);
            if (marks is null) continue;
            foreach (var (key, mark) in marks)
                if (!sp.TalentDisplayMarks.TryGetValue(key, out var old) || old != mark)
                { sp.TalentDisplayMarks[key] = mark; changed = true; }
        }
        return changed;
        void Add(Pet pet, string key, TalentDisplayMark mark)
        {
            if (!desired.TryGetValue(pet, out var marks)) desired[pet] = marks = new(StringComparer.Ordinal);
            marks[key] = mark;
        }
        string Attributes(Color color)
        {
            int[] attrs = color.Attributes;
            if (attrs.Length == 0 && _catalog?.Spirit(color.Species)?.Features is { Length: 1 or 2 } known
                && known.All(x => x is >= 1 and <= 21)) attrs = known;
            return attrs.Length == 0 ? "未知" : string.Join("/", attrs.Select(AttrChart.Name));
        }
    }
}
