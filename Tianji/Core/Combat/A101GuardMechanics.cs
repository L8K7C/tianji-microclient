using System.Text.Json;

namespace Tianji.Core.Combat;

/// <summary>
/// A101再生的用前PP/双损分支。双损指额外耗1PP，绝非精力损失。
/// 来源：lkb_skills.json#/1678/formula_text；血脉db_buff.json#/28/test_desc（宝典29映射游戏30）。
/// 只提供本轮已证正式施放的时长，不改PP、HP、防控或形态，不决定场下是否停表。
/// </summary>
public sealed class A101GuardMechanics
{
    public const uint Skill = 2622, Species = 2930;
    private readonly CombatModel _model;
    private readonly record struct Pet(uint Uin, byte Index);
    private readonly record struct ActionKey(Pet Pet, byte Type, uint Skill);
    private sealed record Cast(AttackResInfo Action, int? Turns);
    private readonly Dictionary<Pet, int?> _pp = new();
    private readonly Dictionary<Pet, bool?> _extra = new();
    private readonly Dictionary<uint, byte> _field = new();
    private readonly Dictionary<Pet, uint> _left = new();
    private readonly HashSet<Pet> _castHistory = new();
    private readonly Dictionary<uint, ActionKey> _actors = new();
    private readonly Dictionary<Pet, Cast> _casts = new();
    private readonly HashSet<string> _blocks = new(StringComparer.Ordinal), _effects = new(StringComparer.Ordinal);
    private readonly HashSet<ActionKey> _executions = new();
    private uint _round;
    private bool _initialized, _fromStart;

    public A101GuardMechanics(CombatModel model) => _model = model;
    private bool Known(uint uid) => uid != 0 && (uid == _model.MyUin || uid == _model.RivalUin);
    private List<SpiritState>? Team(uint uid) => uid == _model.MyUin ? _model.MySpirits : uid == _model.RivalUin ? _model.RivalSpirits : null;
    private SpiritState? Find(Pet pet) => Team(pet.Uin) is { } side ? BattleState.Find(side, pet.Index) : null;
    private IEnumerable<(Pet Pet, SpiritState Spirit)> Pets()
    {
        foreach (var sp in _model.MySpirits) yield return (new(_model.MyUin, (byte)sp.Index), sp);
        foreach (var sp in _model.RivalSpirits) yield return (new(_model.RivalUin, (byte)sp.Index), sp);
    }
    private int Slot(Pet pet) => Find(pet) is { } sp ? Array.FindIndex(sp.SkillIds, id => id == Skill) : -1;
    private bool Relevant(Pet pet) => Find(pet) is { } sp && (sp.Id == Species || Slot(pet) >= 0);
    public void Reset()
    {
        _pp.Clear(); _extra.Clear(); _field.Clear(); _left.Clear(); _castHistory.Clear(); _actors.Clear(); _casts.Clear();
        _blocks.Clear(); _effects.Clear(); _executions.Clear(); _round = 0; _initialized = true;
        _fromStart = _model.StartedAt != default && _model.Round == 0;
        foreach (var (pet, sp) in Pets())
        {
            if (!Relevant(pet)) continue;
            int slot = Slot(pet);
            _pp[pet] = _fromStart && sp.PpKnown && slot >= 0 ? sp.Pps[slot] : null;
            // false也可能只是模型默认值；未见服务器状态前不能把它冒充“确认无双损”。
            _extra[pet] = sp.ExtraPp ? true : null;
        }
        _field[_model.MyUin] = (byte)_model.MyActiveIndex; _field[_model.RivalUin] = (byte)_model.RivalActiveIndex;
    }
    public void OnReplace(ReplaceSpirit change)
    {
        if (!_initialized) Reset();
        if (!Known(change.Id) || change.OldIndex == change.NewIndex) return;
        Switch(change.Id, change.OldIndex, change.NewIndex);
        // 换入/退场血脉可能影响队伍PP；没有对应绝对PP读数时不沿用此前值。
        foreach (var pet in _pp.Keys.ToArray()) _pp[pet] = null;
    }
    private void Switch(uint uid, byte oldIndex, byte next)
    {
        if (!Known(uid) || next is < 1 or > 6 || Find(new(uid, next)) is not { Id: > 0 }) return;
        if (oldIndex != next) _left[new(uid, oldIndex)] = Math.Max(_round, _model.Round) + 1;
        _left.Remove(new(uid, next)); _field[uid] = next;
        _extra[new(uid, next)] = null;
    }
    private bool Retired(Pet pet) => _left.ContainsKey(pet) && _field.GetValueOrDefault(pet.Uin) != pet.Index;
    private static bool Props(SpiritProps p) => p.Pa != 0 || p.Pd != 0 || p.Ma != 0 || p.Md != 0
        || p.Ve != 0 || p.Sp != 0 || p.Dp != 0 || p.Crit != 0;
    private static bool Execution(AttackResInfo a) => a.IsMiss || a.AttackAffects.Any(af =>
        af.HasHpReceipt() || Props(af.ProVars)
        || af.BuffVars.Count > 0 || af.ImmunityVars.Count > 0);
    private static bool Multi(uint skill, CombatCatalog? cat) => skill is 2434 or 2624 or 3268 or 3491 or 3768 or 3911 or 3971
        || cat?.Skill(skill)?.Description is { } text && (text.Contains("连续", StringComparison.Ordinal) || text.Contains("额外发动", StringComparison.Ordinal));
    private byte[]? OwnPps(AttackResInfo a, Pet owner) => a.AttackAffects.LastOrDefault(af =>
        af.Id == owner.Uin && af.Index == owner.Index && af.IsPp && af.PpVar.Length >= 4)?.PpVar;
    private bool FreshProof(AttackResInfo a, Pet owner, int? before)
    {
        // 原AS VideoSuperformConverter：1/3是进入变身，2/4是退出。只用于本技能身份。
        if (a.SkillId == Skill && a.SuperformType is 1 or 3) return true;
        int slot = Slot(owner);
        return before is > 0 && slot >= 0 && OwnPps(a, owner) is { } pps && pps[slot] < before.Value;
    }
    /// <summary>用前PP=1或确认双损为3；用前PP=2且确认无双损为4；零PP及其余缺项不猜。</summary>
    internal static int? FromBefore(int? pp, bool? extraPp)
    {
        if (pp is <= 0) return null;
        if (pp == 1 || extraPp == true) return 3;
        return pp == 2 && extraPp == false ? 4 : null;
    }
    public void ObserveRound(FightResult result, CombatCatalog? cat, Action<string>? trace = null)
    {
        if (result.Round < _round || result.Round < _model.Round) return;
        if (!_initialized) Reset();
        if (_round != result.Round)
        {
            _round = result.Round; _actors.Clear(); _casts.Clear(); _blocks.Clear(); _effects.Clear(); _executions.Clear();
            foreach (var pet in _left.Where(p => p.Value < result.Round).Select(p => p.Key).ToArray()) _left.Remove(pet);
        }
        foreach (var block in result.Blocks)
        {
            if (block.Value is BuffAffect)
            {
                // 血脉独立段没有PP字段；不能把未知恢复路径当作“肯定没回PP”。
                foreach (var pet in _pp.Keys.ToArray()) _pp[pet] = null;
                continue;
            }
            if (block.Value is not AttackResInfo a || !Known(a.OffenseId) || !_blocks.Add(JsonSerializer.Serialize(a))) continue;
            var owner = new Pet(a.OffenseId, a.OffenseIndex);
            var key = new ActionKey(owner, a.SkillType, a.SkillId);
            bool actual = Execution(a) || a.SkillId == Skill && a.SuperformType is 1 or 3;
            int? before = _pp.GetValueOrDefault(owner);
            bool? extra = _extra.GetValueOrDefault(owner);
            bool proof = FreshProof(a, owner, before);
            // 已见过施放后的同名type1也可能是旧结算；不因自然轮过去就把它重新认成主动。
            bool oldA101 = a.SkillId == Skill && (a.SuperformType is 2 or 4
                || (!_fromStart || _castHistory.Contains(owner)) && !proof);
            bool primary = a.SkillType == 1 && actual && !Retired(owner) && Find(owner) is { Id: > 0 }
                && !Multi(a.SkillId, cat) && !oldA101 && !_actors.ContainsKey(a.OffenseId);
            if (primary)
            {
                _actors[a.OffenseId] = key;
                if (a.SkillId == Skill && !a.IsMiss && Relevant(owner))
                {
                    _casts[owner] = new(a, FromBefore(before, extra));
                    _castHistory.Add(owner);
                }
            }
            else if (a.SkillType is >= 2 and <= 4 && !Retired(owner) && Find(owner) is { Id: > 0 })
                _actors.TryAdd(a.OffenseId, key);

            if (a.SkillType == 2 && a.SkillId is >= 1 and <= 6)
                Switch(a.OffenseId, a.OffenseIndex, (byte)a.SkillId);
            if ((actual || a.SkillType is >= 2 and <= 4) && _executions.Add(key))
            {
                // A101自身会清空PP并可能召唤失败回1；其他技能、狂暴及陨石亲和也可能回PP。
                // 缺本块绝对值时，不用上次读数推断本次用前值，更不凭结算后0/1倒算。
                foreach (var pet in _pp.Keys.ToArray()) _pp[pet] = null;
            }
            ObservePps(a);
            // 这些是当前攻击块给出的状态，供后续动作使用；绝不倒灌到本次已经冻结的用前分支。
            if (a.SkillType != 2 && !Retired(owner) && Find(owner) is { Id: > 0 }) _extra[owner] = a.MyUsePp != 0;
            var defense = new Pet(a.DefenseId, a.DefenseIndex);
            if (Known(defense.Uin) && !Retired(defense) && Find(defense) is { Id: > 0 }) _extra[defense] = a.OtherUsePp != 0;
        }
        trace?.Invoke($"a101-guard round={_round} confirmed={_casts.Count}");
    }
    private void ObservePps(AttackResInfo action)
    {
        foreach (var af in action.AttackAffects)
        {
            if (!af.IsPp || af.PpVar.Length < 4 || !Known(af.Id)) continue;
            var owner = new Pet(af.Id, af.Index);
            int slot = Slot(owner);
            if (slot < 0 || !_effects.Add(JsonSerializer.Serialize(new { action.OffenseId, action.OffenseIndex,
                action.SkillType, action.SkillId, af.Id, af.Index, af.PpVar }))) continue;
            _pp[owner] = af.PpVar[slot];
        }
    }
    public bool IsConfirmedPrimary(uint uid, int index, uint skill = Skill) => skill == Skill && index is >= 1 and <= 6
        && _casts.ContainsKey(new(uid, (byte)index));
    internal bool IsConfirmedPrimary(AttackResInfo action) =>
        ReferenceEquals(_casts.GetValueOrDefault(new(action.OffenseId, action.OffenseIndex))?.Action, action);
    public int? Resolve(uint uid, int index, uint skill = Skill) => IsConfirmedPrimary(uid, index, skill)
        ? _casts[new(uid, (byte)index)].Turns : null;
}
