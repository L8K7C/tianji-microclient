using System.Text.Json;

namespace Tianji.Core.Combat;

/// <summary>
/// 七彩王冠的保守资源观察。来源lkb_skills.json#/1785/formula_text；只提供判定，不写GuardState或发包。
/// 未写明的普通标记换下/到期生命周期，以及属性数去重口径，分别保留候选；永久免疫有独立真值。
/// </summary>
public sealed class CrownGuardMechanics(CombatModel model)
{
    public const uint Species = 2829, Crown = 2509;
    private readonly record struct Pet(uint Uin, byte Index);
    private readonly record struct Plan(byte Marks, uint WindowEnd, bool Permanent);
    private sealed record ConfirmedSwitch(uint Uin, byte From, byte To, uint RetiredUntil);
    private readonly Dictionary<Pet, HashSet<Plan>> _states = new(), _initial = new();
    private readonly Dictionary<uint, byte> _field = new(), _initialField = new();
    private readonly Dictionary<Pet, uint> _retired = new(), _initialRetired = new();
    private readonly Dictionary<Pet, int?> _crownUses = new();
    private readonly Dictionary<Pet, (int Min, int Max)> _beforeSkill = new();
    private readonly List<object> _events = new();
    private readonly HashSet<string> _seen = new(StringComparer.Ordinal);
    private uint _round, _decision;
    private bool _begun, _completeStart, _historyMissing;
    private CombatCatalog? _catalog;

    private bool Known(uint uid) => uid != 0 && (uid == model.MyUin || uid == model.RivalUin);
    private List<SpiritState> Team(uint uid) => uid == model.MyUin ? model.MySpirits : model.RivalSpirits;
    private SpiritState? Find(Pet p) => Known(p.Uin) ? BattleState.Find(Team(p.Uin), p.Index) : null;
    private static bool Relevant(SpiritState sp) => sp.Id == Species || sp.SkillIds.Contains((ushort)Crown);
    private static HashSet<Plan> UnknownAt(uint round)
    {
        var states = new HashSet<Plan>();
        for (byte marks = 0; marks <= 5; marks++)
            for (uint remaining = 0; remaining <= 6; remaining++)
                states.Add(new(marks, remaining == 0 ? 0 : round + remaining, false));
        states.Add(new(5, 0, true));
        return states;
    }
    private HashSet<Plan> Ensure(Pet pet)
    {
        if (!_states.TryGetValue(pet, out var states))
        {
            states = _completeStart && !_historyMissing ? new() { new(0, 0, false) } : UnknownAt(_round);
            _states[pet] = states;
        }
        return states;
    }
    public void Reset()
    {
        _states.Clear(); _initial.Clear(); _field.Clear(); _initialField.Clear(); _retired.Clear(); _initialRetired.Clear();
        _crownUses.Clear(); _beforeSkill.Clear(); _events.Clear(); _seen.Clear(); _round = _decision = 0;
        _begun = _completeStart = _historyMissing = false; _catalog = null;
    }
    public void Begin()
    {
        if (_begun) return;
        _begun = true; _completeStart = model.Round == 0 && model.StartedAt != default;
        _round = model.Round;
        _field[model.MyUin] = (byte)model.MyActiveIndex; _field[model.RivalUin] = (byte)model.RivalActiveIndex;
        foreach (var (uid, team) in new[] { (model.MyUin, model.MySpirits), (model.RivalUin, model.RivalSpirits) })
            foreach (var sp in team) if (Relevant(sp)) Ensure(new(uid, (byte)sp.Index));
        StartRound(_round);
    }
    private static HashSet<Plan> At(IEnumerable<Plan> states, uint round)
    {
        var result = new HashSet<Plan>();
        foreach (var state in states)
        {
            if (!state.Permanent && state.WindowEnd > 0 && round >= state.WindowEnd)
            {
                // 只明确6回合获取窗口；普通标记到期是否清除未写，不默选其中一种。
                result.Add(state with { WindowEnd = 0 }); result.Add(new(0, 0, false));
            }
            else result.Add(state);
        }
        return result;
    }
    private void StartRound(uint round)
    {
        _round = round; _decision = Math.Max(_decision, round);
        _events.Clear(); _seen.Clear(); _crownUses.Clear(); _beforeSkill.Clear(); _initial.Clear();
        foreach (var (pet, states) in _states) _initial[pet] = At(states, round);
        _initialField.Clear(); foreach (var pair in _field) _initialField[pair.Key] = pair.Value;
        foreach (var pet in _retired.Where(p => p.Value < round).Select(p => p.Key).ToArray()) _retired.Remove(pet);
        _initialRetired.Clear(); foreach (var pair in _retired) _initialRetired[pair.Key] = pair.Value;
    }
    private bool Retired(Pet pet) => _retired.TryGetValue(pet, out uint until) && until >= _round;
    private void Leave(Pet pet)
    {
        if (!_states.TryGetValue(pet, out var states)) return;
        _states[pet] = states.SelectMany(p => p.Permanent ? new[] { p }
            : new[] { p with { WindowEnd = 0 }, new Plan(0, 0, false) }).ToHashSet();
    }
    private void Enter(uint uid, byte index, bool explicitChange = false)
    {
        if (!Known(uid) || index is < 1 or > 6 || Find(new(uid, index)) is not { Id: > 0 }) return;
        byte old = _field.GetValueOrDefault(uid);
        if (old == index) return;
        if (old > 0) Leave(new(uid, old));
        if (explicitChange)
        {
            if (old > 0) _retired[new(uid, old)] = _round + 1;
            _retired.Remove(new(uid, index));
        }
        _field[uid] = index;
    }
    public void OnReplace(ReplaceSpirit change)
    {
        if (!Known(change.Id) || change.NewIndex is < 1 or > 6 || change.OldIndex == change.NewIndex
            || Find(new(change.Id, change.NewIndex)) is not { Id: > 0 }) return;
        if (!_begun) Begin();
        byte old = _field.GetValueOrDefault(change.Id, change.OldIndex);
        if (old == change.NewIndex) return;
        _events.Add(new ConfirmedSwitch(change.Id, old, change.NewIndex, Math.Max(_round, model.Round) + 1));
        Rebuild();
    }
    public bool BeginDecision(uint round)
    {
        if (round < _round || round <= _decision) return false;
        bool changed = _states.Values.SelectMany(x => x).Any(p => !p.Permanent && p.WindowEnd > _decision);
        _decision = round; return changed;
    }
    private static string Head(AttackResInfo a) => $"{a.OffenseId}/{a.OffenseIndex}/{a.SkillType}/{a.SkillId}";
    private static bool Executed(AttackResInfo a) => a.IsMiss || a.AttackAffects.Any(af => af.HasHpReceipt() || af.HasAllHp || af.BuffVars.Count > 0 || af.ImmunityVars.Count > 0
        || af.ProVars is not { Pa: 0, Pd: 0, Ma: 0, Md: 0, Ve: 0, Sp: 0, Dp: 0, Crit: 0 });
    public void ObserveRound(FightResult result, CombatCatalog? cat, Action<string>? trace = null)
    {
        if (result.Round < _round || result.Round < model.Round) return;
        if (!_begun) Begin();
        _catalog = cat ?? _catalog;
        if (result.Round > _round && result.Round - _round > 1)
        {
            // 缺轮内可能已攒满、再主动王冠并取得永久；不能只衰减旧的少量标记。
            // 既有明确永久不因缺记录丢失，其余状态扩至有界的完整候选域。
            _historyMissing = true;
            foreach (var pet in _states.Keys.ToArray())
                if (!_states[pet].All(p => p.Permanent)) _states[pet] = UnknownAt(result.Round);
        }
        if (result.Round != _round) StartRound(result.Round);
        bool added = false;
        foreach (var a in result.Blocks.Select(b => b.Value).OfType<AttackResInfo>())
            if (Known(a.OffenseId) && _seen.Add(JsonSerializer.Serialize(a))) { _events.Add(a); added = true; }
        if (added) Rebuild();
        trace?.Invoke($"crown-guard round={_round} tracked={_states.Count}");
    }
    private void Rebuild()
    {
        _states.Clear(); foreach (var (pet, states) in _initial) _states[pet] = new(states);
        _field.Clear(); foreach (var pair in _initialField) _field[pair.Key] = pair.Value;
        _retired.Clear(); foreach (var pair in _initialRetired) _retired[pair.Key] = pair.Value;
        _crownUses.Clear(); _beforeSkill.Clear();
        var selected = new Dictionary<uint, string>();
        var selectionRetired = new Dictionary<Pet, uint>(_initialRetired);
        foreach (var item in _events)
        {
            if (item is ConfirmedSwitch change)
            { selectionRetired[new(change.Uin, change.From)] = change.RetiredUntil; selectionRetired.Remove(new(change.Uin, change.To)); continue; }
            var a = (AttackResInfo)item; var pet = new Pet(a.OffenseId, a.OffenseIndex);
            if (a.SkillType is < 1 or > 4 || a.SkillType == 1 && !Executed(a)
                || selectionRetired.TryGetValue(pet, out uint until) && until >= _round) continue;
            selected.TryAdd(a.OffenseId, Head(a));
        }
        var placements = new HashSet<string>(StringComparer.Ordinal);
        var primary = new HashSet<uint>();
        var uses = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in _events)
        {
            if (item is ConfirmedSwitch change)
            {
                Enter(change.Uin, change.To, true); Leave(new(change.Uin, change.From));
                _retired[new(change.Uin, change.From)] = change.RetiredUntil; _retired.Remove(new(change.Uin, change.To)); continue;
            }
            var a = (AttackResInfo)item; var pet = new Pet(a.OffenseId, a.OffenseIndex);
            string head = Head(a);
            if (a.SkillType is >= 1 and <= 4 && !Retired(pet) && (a.SkillType != 1 || Executed(a)) && placements.Add(head))
            {
                Enter(a.OffenseId, a.SkillType == 2 && a.SkillId is >= 1 and <= 6 ? (byte)a.SkillId : a.OffenseIndex, a.SkillType == 2);
                if (!Retired(new(a.DefenseId, a.DefenseIndex))) Enter(a.DefenseId, a.DefenseIndex);
            }
            if (a.SkillType is not (1 or 5) || Retired(pet) || !Executed(a)
                || Find(pet) is not { Id: > 0 } caster || _field.GetValueOrDefault(pet.Uin) != pet.Index) continue;
            bool formal = a.SkillType == 1 && selected.GetValueOrDefault(a.OffenseId) == head && primary.Add(a.OffenseId);
            if (!Relevant(caster) && !_states.ContainsKey(pet) && a.SkillId != Crown) continue;
            if (a.SkillId == Crown)
            {
                if (!formal) continue; // 持续/旧头本身不能宣布永久，也不刷新6回合。
                var states = Ensure(pet);
                _beforeSkill[pet] = (states.Min(p => (int)p.Marks), states.Max(p => (int)p.Marks));
                _crownUses[pet] = states.All(p => !p.Permanent && p.Marks < 5) ? 6 : null;
                _states[pet] = states.Select(p => p.Permanent || p.Marks == 5
                    ? new Plan(5, 0, true) : p with { WindowEnd = _round + 6 }).ToHashSet();
                continue;
            }
            if (!uses.Add(head)) continue;
            var old = Ensure(pet);
            _beforeSkill[pet] = (old.Min(p => (int)p.Marks), old.Max(p => (int)p.Marks));
            bool? power = _catalog?.Skill(a.SkillId) is { } skill
                ? skill.DamageType is 1 or 2 && skill.PowerValue > 0
                : a.SkillId is 2510 or 2511 or 512 or 419 || model.IsPowerSkill?.Invoke(a.SkillId) == true ? true
                : model.IsChangeSkill?.Invoke(a.SkillId) == true ? false : null;
            bool? enough = EnoughEnemyAttributes(pet.Uin);
            var next = new HashSet<Plan>();
            foreach (var p in old)
            {
                if (p.Permanent || p.WindowEnd == 0 || _round >= p.WindowEnd || power == false || enough == false)
                { next.Add(p); continue; }
                next.Add(p with { Marks = (byte)Math.Min(5, p.Marks + 1) });
                // 未知技能/属性或续段是否属于一次新“使用”时，保留没获得的分支。
                if (!formal || power is null || enough is null) next.Add(p);
            }
            _states[pet] = next;
        }
    }
    private bool? EnoughEnemyAttributes(uint owner)
    {
        uint enemy = owner == model.MyUin ? model.RivalUin : owner == model.RivalUin ? model.MyUin : 0;
        if (!Known(enemy) || _catalog is null || model.StartedAt == default) return null;
        var team = Team(enemy);
        if (team.Count is < 1 or > 6 || Enumerable.Range(1, team.Count).Any(i => team.Count(sp => sp.Index == i && sp.Id > 0) != 1)) return null;
        var all = new List<int>();
        foreach (var sp in team)
        {
            var features = _catalog.Spirit(sp.Id)?.Features;
            if (features is null || features.Length is < 1 or > 2 || features.Any(f => f is < 1 or > 21)) return null;
            all.AddRange(features.Distinct().Where(f => f is not (10 or 11))); // 官方属性序：翼10、萌11。
        }
        int distinct = all.Distinct().Count(), total = all.Count;
        return distinct >= 5 ? true : total < 5 ? false : null;
    }
    public bool? KnownPermanent(uint uid, int index)
    {
        if (index is < 1 or > 6 || !_states.TryGetValue(new(uid, (byte)index), out var states)) return null;
        bool yes = states.Any(p => p.Permanent), no = states.Any(p => !p.Permanent);
        return yes && no ? null : yes;
    }
    public bool IsConfirmedPrimary(uint uid, int index, uint skill = Crown) => skill == Crown && index is >= 1 and <= 6
        && _crownUses.ContainsKey(new(uid, (byte)index));
    public int? ResolveDuration(uint uid, int index, uint skill = Crown) => skill == Crown && index is >= 1 and <= 6
        && _crownUses.TryGetValue(new(uid, (byte)index), out var duration) ? duration : null;
    internal (int MinMarks, int MaxMarks, int MinTurns, int MaxTurns)? Read(uint uid, byte index)
    {
        if (!_states.TryGetValue(new(uid, index), out var states)) return null;
        uint now = Math.Max(_round, _decision);
        var visible = At(states, now);
        int Turns(Plan p) => p.WindowEnd > now ? (int)Math.Min(6, p.WindowEnd - now) : 0;
        return (visible.Min(p => (int)p.Marks), visible.Max(p => (int)p.Marks), visible.Min(Turns), visible.Max(Turns));
    }
    internal (int Min, int Max)? MarksBeforeSkill(uint uid, byte index) => _beforeSkill.TryGetValue(new(uid, index), out var marks) ? marks : null;
    internal int CandidateCount(uint uid, byte index) => _states.GetValueOrDefault(new(uid, index))?.Count ?? 0;
}
