using System.Text.Json;

namespace Tianji.Core.Combat;

/// <summary>
/// 破晓凯瑞尔的曦光永久觉醒/云涛退出观察。来源：lkb_skills.json#/2174、2175/formula_text。
/// 两技能均映射12091变身；原AS1/3进入、2/4恢复普通形态。只发布状态，不修改战斗值。
/// </summary>
public sealed class DawnGuardMechanics
{
    public const uint Species = 2585, Cloud = 2103, Dawn = 2104;
    public const int Form = 12091;
    private const byte Off = 1, On = 2, Maybe = Off | On;
    private readonly CombatModel _model;
    private readonly record struct Pet(uint Uin, byte Index);
    private readonly record struct ActionKey(Pet Pet, byte Type, uint Skill);
    private sealed class State
    {
        public byte Mask, RoundBase;
        public bool SeenDawn, SeenCloud;
    }
    private sealed class Resource
    {
        public int? DawnPp, CloudPp;
        public uint Epoch;
    }
    private sealed class ObservedAction
    {
        public required ActionKey Key;
        public int Order;
        public bool Executed, Miss, FirstFormal, Consumed;
        public int? BeforePp;
        public uint BeforeEpoch;
    }
    private sealed record Transition(Pet Pet, ObservedAction Action, int Order, bool Enter, bool Exit);
    private readonly Dictionary<Pet, State> _states = new();
    private readonly Dictionary<Pet, Resource> _resources = new();
    private readonly Dictionary<uint, byte> _field = new();
    private readonly Dictionary<Pet, uint> _left = new();
    private readonly Dictionary<ActionKey, ObservedAction> _actions = new();
    private readonly Dictionary<uint, ActionKey> _actors = new();
    private readonly List<Transition> _transitions = new();
    private readonly HashSet<string> _blocks = new(StringComparer.Ordinal), _effects = new(StringComparer.Ordinal);
    private uint _round;
    private int _order;
    private bool _initialized, _completeHistory;

    public DawnGuardMechanics(CombatModel model) => _model = model;
    private bool Known(uint uid) => uid != 0 && (uid == _model.MyUin || uid == _model.RivalUin);
    private List<SpiritState>? Team(uint uid) => uid == _model.MyUin ? _model.MySpirits : uid == _model.RivalUin ? _model.RivalSpirits : null;
    private SpiritState? Find(Pet pet) => Team(pet.Uin) is { } team ? BattleState.Find(team, pet.Index) : null;
    private bool Relevant(Pet pet) => Find(pet) is { Id: > 0 } sp
        && (sp.Id == Species || sp.SkillIds.Any(id => (uint)id is Cloud or Dawn));
    private IEnumerable<(Pet Pet, SpiritState Spirit)> Pets()
    {
        foreach (var sp in _model.MySpirits) yield return (new(_model.MyUin, (byte)sp.Index), sp);
        foreach (var sp in _model.RivalSpirits) yield return (new(_model.RivalUin, (byte)sp.Index), sp);
    }
    private State? Ensure(Pet pet)
    {
        if (!Relevant(pet)) return null;
        if (!_states.TryGetValue(pet, out var state))
            _states[pet] = state = new() { Mask = _completeHistory ? Off : Maybe,
                RoundBase = _completeHistory ? Off : Maybe, SeenDawn = !_completeHistory, SeenCloud = !_completeHistory };
        _resources.TryAdd(pet, new());
        return state;
    }
    public void Reset()
    {
        _states.Clear(); _resources.Clear(); _field.Clear(); _left.Clear(); _actions.Clear(); _actors.Clear();
        _transitions.Clear(); _blocks.Clear(); _effects.Clear(); _round = 0; _order = 0; _initialized = true;
        _completeHistory = _model.StartedAt != default && _model.Round == 0;
        foreach (var (pet, sp) in Pets())
            if (Ensure(pet) is not null && _completeHistory && sp.PpKnown)
            {
                int dawn = Array.FindIndex(sp.SkillIds, id => id == Dawn), cloud = Array.FindIndex(sp.SkillIds, id => id == Cloud);
                if (dawn >= 0) _resources[pet].DawnPp = sp.Pps[dawn];
                if (cloud >= 0) _resources[pet].CloudPp = sp.Pps[cloud];
            }
        _field[_model.MyUin] = (byte)_model.MyActiveIndex; _field[_model.RivalUin] = (byte)_model.RivalActiveIndex;
    }
    private void Switch(uint uid, byte oldIndex, byte next)
    {
        if (!Known(uid) || next is < 1 or > 6 || Find(new(uid, next)) is not { Id: > 0 } || oldIndex == next) return;
        _left[new(uid, oldIndex)] = Math.Max(_round, _model.Round) + 1;
        _left.Remove(new(uid, next)); _field[uid] = next;
        Ensure(new(uid, next)); InvalidateCloud(); // 登退场来源可能回复非免删技能的PP。
    }
    public void OnReplace(ReplaceSpirit change)
    {
        if (!_initialized) Reset();
        Switch(change.Id, change.OldIndex, change.NewIndex);
        Publish(); // 永久觉醒本身不因退场清除。
    }
    private bool Retired(Pet pet) => _left.ContainsKey(pet) && _field.GetValueOrDefault(pet.Uin) != pet.Index;
    internal byte FieldIndex(uint uid) => _field.GetValueOrDefault(uid);
    private static bool Props(SpiritProps p) => p.Pa != 0 || p.Pd != 0 || p.Ma != 0 || p.Md != 0
        || p.Ve != 0 || p.Sp != 0 || p.Dp != 0 || p.Crit != 0;
    private static bool Execution(AttackResInfo a) => a.IsMiss || a.AttackAffects.Any(af =>
        af.HasHpReceipt() || Props(af.ProVars)
        || af.BuffVars.Count > 0 || af.ImmunityVars.Count > 0);
    private static bool Multi(uint skill, CombatCatalog? cat) => skill is Cloud or 2106 or 2434 or 2624 or 3268 or 3491 or 3768 or 3911 or 3971
        || cat?.Skill(skill)?.Description is { } text && (text.Contains("连续", StringComparison.Ordinal) || text.Contains("额外发动", StringComparison.Ordinal));
    private static bool FormMatches(uint skill, CombatCatalog? cat) => cat?.Skill(skill) is not { } known || known.SuperFormId == Form;
    internal static bool? AwakeningChange(AttackResInfo action, CombatCatalog? cat) => action switch
    {
        { SkillType: 1 or 5, SkillId: Dawn, SuperformType: 1 or 3 } when FormMatches(Dawn, cat) => true,
        { SkillType: 1 or 5, SkillId: Cloud, SuperformType: 2 or 4 } when FormMatches(Cloud, cat) => false,
        _ => null,
    };
    private int? Pp(Pet pet, uint skill) => _resources.TryGetValue(pet, out var value) ? skill == Dawn ? value.DawnPp : value.CloudPp : null;
    private int? PostPp(AttackResInfo a, Pet pet)
    {
        if (Find(pet) is not { } source) return null;
        int slot = Array.FindIndex(source.SkillIds, id => id == a.SkillId);
        if (slot < 0) return null;
        var values = a.AttackAffects.Where(af => af.Id == pet.Uin && af.Index == pet.Index && af.IsPp && slot < af.PpVar.Length)
            .Select(af => af.PpVar[slot]).Distinct().ToArray();
        return values.Length == 1 ? values[0] : null;
    }
    private void InvalidateCloud()
    {
        foreach (var resource in _resources.Values) { resource.CloudPp = null; resource.Epoch++; }
    }
    public void ObserveRound(FightResult result, CombatCatalog? cat, Action<string>? trace = null)
    {
        if (result.Round < _round || result.Round < _model.Round) return;
        if (!_initialized) Reset();
        if (_round != result.Round)
        {
            if (result.Round > _round + 1)
            {
                _completeHistory = false;
                foreach (var state in _states.Values) { state.Mask = Maybe; state.SeenDawn = state.SeenCloud = true; }
                foreach (var resource in _resources.Values) resource.DawnPp = null;
                InvalidateCloud();
            }
            _round = result.Round; _order = 0; _actions.Clear(); _actors.Clear(); _transitions.Clear(); _blocks.Clear(); _effects.Clear();
            foreach (var state in _states.Values) state.RoundBase = state.Mask;
            foreach (var pet in _left.Where(p => p.Value < result.Round).Select(p => p.Key).ToArray()) _left.Remove(pet);
        }
        foreach (var block in result.Blocks)
        {
            if (block.Value is BuffAffect) { InvalidateCloud(); continue; }
            if (block.Value is not AttackResInfo a || !Known(a.OffenseId) || !_blocks.Add(JsonSerializer.Serialize(a))) continue;
            _order++;
            var pet = new Pet(a.OffenseId, a.OffenseIndex);
            bool retired = Retired(pet);
            bool? change = retired ? null : AwakeningChange(a, cat);
            bool enter = change == true, exit = change == false;
            bool executed = Execution(a) || enter || exit;
            var key = new ActionKey(pet, a.SkillType, a.SkillId);
            ObservedAction? observed = null;
            if (!retired && a.SkillType is 1 or 5 && a.SkillId is Cloud or Dawn && Ensure(pet) is { } state)
            {
                if (!_actions.TryGetValue(key, out observed))
                    _actions[key] = observed = new() { Key = key };
                bool firstEffect = executed && !observed.Executed;
                int? beforeNow = Pp(pet, a.SkillId), post = PostPp(a, pet);
                if (firstEffect)
                {
                    observed.Order = _order; observed.BeforePp = beforeNow;
                    observed.BeforeEpoch = _resources[pet].Epoch;
                    observed.FirstFormal = _completeHistory && (a.SkillId == Dawn ? !state.SeenDawn : !state.SeenCloud);
                }
                bool consumedNow = executed && beforeNow is > 0 && post.HasValue && post.Value < beforeNow.Value;
                // 后补PP只补已经见过真实效果且期间没有其他可能改PP的动作；纯PP从不独立证明施放。
                bool consumedLater = observed.Executed && !executed && observed.BeforePp is > 0 && post.HasValue
                    && post.Value < observed.BeforePp.Value && (a.SkillId == Dawn || observed.BeforeEpoch + 1 == _resources[pet].Epoch);
                observed.Consumed |= consumedNow || consumedLater;
                observed.Executed |= executed; observed.Miss |= a.IsMiss;
                bool proof = enter || exit || observed.Consumed || observed.FirstFormal;
                if (a.SkillType == 1 && observed.Executed && !observed.Miss && proof)
                    _actors.TryAdd(a.OffenseId, key);
                if (executed)
                {
                    if (a.SkillId == Dawn) state.SeenDawn = true; else state.SeenCloud = true;
                    if (exit) state.SeenDawn = true; // 已明确退出过，后来旧曦光不能再冒充“首次使用”。
                    _transitions.Add(new(pet, observed, _order, enter, exit));
                }
            }
            else if (!retired && a.SkillType == 1 && executed && !Multi(a.SkillId, cat) && cat?.Skill(a.SkillId) is not null)
                _actors.TryAdd(a.OffenseId, key);
            else if (a.SkillType is >= 2 and <= 4 && Find(pet) is { Id: > 0 }) _actors.TryAdd(a.OffenseId, key);

            if (a.SkillType == 2 && a.SkillId is >= 1 and <= 6) Switch(a.OffenseId, a.OffenseIndex, (byte)a.SkillId);
            if (executed)
            {
                InvalidateCloud();
                if (a.SkillId == Dawn && _resources.TryGetValue(pet, out var resource)) resource.DawnPp = null;
            }
            ObservePps(a);
        }
        Publish();
        trace?.Invoke($"dawn-guard round={_round} tracked={_states.Count}");
    }
    private void ObservePps(AttackResInfo a)
    {
        foreach (var af in a.AttackAffects)
        {
            if (!af.IsPp || af.PpVar.Length < 4 || !Known(af.Id)) continue;
            var pet = new Pet(af.Id, af.Index);
            if (Ensure(pet) is null || Find(pet) is not { } sp || !_effects.Add(JsonSerializer.Serialize(new {
                a.OffenseId, a.OffenseIndex, a.SkillType, a.SkillId, af.Id, af.Index, af.PpVar }))) continue;
            int dawn = Array.FindIndex(sp.SkillIds, id => id == Dawn), cloud = Array.FindIndex(sp.SkillIds, id => id == Cloud);
            if (dawn >= 0) _resources[pet].DawnPp = af.PpVar[dawn];
            if (cloud >= 0) _resources[pet].CloudPp = af.PpVar[cloud];
        }
    }
    private bool Confirmed(ObservedAction action) => action.Key.Type == 1 && action.Executed && !action.Miss
        && _actors.TryGetValue(action.Key.Pet.Uin, out var actor) && actor == action.Key;
    private void Publish()
    {
        foreach (var state in _states.Values) state.Mask = state.RoundBase;
        foreach (var transition in _transitions.OrderBy(t => t.Order))
        {
            var action = transition.Action; var state = _states[transition.Pet];
            if (transition.Enter) { state.Mask = On; continue; }
            if (transition.Exit) { state.Mask = Off; continue; }
            if (action.Miss) continue;
            if (action.Key.Skill == Dawn)
            {
                if (Confirmed(action)) state.Mask = On;
                // 中途接手没有正式身份的曦光旧头不能从“未觉醒”凭空重入。
            }
            else if (Confirmed(action)) state.Mask = Off;
            else if (action.Key.Type == 1 && !_actors.ContainsKey(action.Key.Pet.Uin))
                state.Mask |= Off; // 孤立type1可能是主动，也可能是旧云涛；保留候选，不宣称已经退出。
        }
    }
    public bool? KnownPermanent(uint uid, int index) => index is >= 1 and <= 6 && Relevant(new(uid, (byte)index))
        && _states.TryGetValue(new(uid, (byte)index), out var state)
        ? state.Mask == On ? true : state.Mask == Off ? false : null : null;
    public bool IsConfirmedPrimary(uint uid, int index, uint skill) => index is >= 1 and <= 6 && skill is Cloud or Dawn
        && _actions.TryGetValue(new(new(uid, (byte)index), 1, skill), out var action) && Confirmed(action);
    public int? ResolveDuration(uint uid, int index, uint skill) => skill == Cloud && IsConfirmedPrimary(uid, index, skill) ? 5 : null;
}
