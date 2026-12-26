using System.Text.Json;

namespace Tianji.Core.Combat;

/// <summary>圣裁龙魂的自身资源观察；只发布血脉摘要，不发送指令或改写真实战斗状态。</summary>
public sealed class DragonSoulMechanics(CombatModel model)
{
    public const uint Species = 3039, Call = 2939, Wrath = 2940, Star = 2941;
    public const ushort Talent = 44;
    private const string SelfKey = "dragon_soul/self";
    private readonly record struct Pet(uint Uin, byte Index);
    private readonly record struct Plan(int Layers, bool Reflect = false);
    private sealed record ConfirmedSwitch(uint Uin, byte From, byte To, uint RetiredUntil);
    private readonly Dictionary<Pet, HashSet<Plan>> _states = new(), _initial = new();
    private readonly Dictionary<uint, byte> _field = new(), _initialField = new();
    private readonly Dictionary<Pet, uint> _wrathUntil = new(), _initialWrath = new(), _retired = new(), _initialRetired = new();
    private readonly List<object> _events = new(); // 攻击块与独立换宠通知按真实到达顺序重建。
    private readonly HashSet<string> _seen = new(StringComparer.Ordinal);
    private uint _round;
    private bool _begun, _completeStart;
    private CombatCatalog? _catalog;

    private bool Known(uint uid) => uid != 0 && (uid == model.MyUin || uid == model.RivalUin);
    private List<SpiritState> Team(uint uid) => uid == model.MyUin ? model.MySpirits : model.RivalSpirits;
    private SpiritState? Find(Pet pet) => Known(pet.Uin) ? BattleState.Find(Team(pet.Uin), pet.Index) : null;
    private bool Eligible(Pet pet) => Find(pet) is { } sp && (BloodRules.HasAwakenedTalent(sp, Talent)
        || pet.Uin == model.RivalUin && sp.Id == Species && sp.TalentId == 0);
    private bool TalentCertain(Pet pet) => BloodRules.HasAwakenedTalent(Find(pet), Talent);
    private HashSet<Plan> Ensure(Pet pet)
    {
        if (!_states.TryGetValue(pet, out var plans))
            _states[pet] = plans = (_completeStart ? new[] { 0 } : Enumerable.Range(0, 6))
                .Select(n => new Plan(n)).ToHashSet();
        return plans;
    }
    public void Reset()
    {
        foreach (var sp in model.MySpirits.Concat(model.RivalSpirits)) sp.TalentDisplayMarks.Remove(SelfKey);
        _states.Clear(); _initial.Clear(); _field.Clear(); _initialField.Clear(); _wrathUntil.Clear(); _initialWrath.Clear();
        _retired.Clear(); _initialRetired.Clear(); _events.Clear(); _seen.Clear();
        _round = 0; _begun = _completeStart = false; _catalog = null;
    }
    public void Begin()
    {
        if (_begun) return;
        _begun = true; _completeStart = model.Round == 0;
        _field[model.MyUin] = (byte)model.MyActiveIndex;
        _field[model.RivalUin] = (byte)model.RivalActiveIndex;
        foreach (var (uid, team) in new[] { (model.MyUin, model.MySpirits), (model.RivalUin, model.RivalSpirits) })
            foreach (var sp in team) { var p = new Pet(uid, (byte)sp.Index); if (Eligible(p)) Ensure(p); }
        StartRound(model.Round);
        Refresh(null);
    }
    public void OnReplace(ReplaceSpirit cs)
    {
        if (!Known(cs.Id) || cs.OldIndex == cs.NewIndex || cs.NewIndex is < 1 or > 6
            || Find(new(cs.Id, cs.NewIndex)) is not { Id: > 0 }) return;
        if (!_begun) Begin();
        byte old = _field.GetValueOrDefault(cs.Id, cs.OldIndex);
        if (old == cs.NewIndex) return;
        // 不能把最新换宠写回轮初快照后再重播旧placement；通知本身是有先后顺序的事件。
        _events.Add(new ConfirmedSwitch(cs.Id, old, cs.NewIndex, Math.Max(_round, model.Round) + 1));
        RebuildRound();
        Refresh(_catalog);
    }
    private bool Retired(Pet pet) => _retired.TryGetValue(pet, out uint until) && until >= _round;
    private static string Head(AttackResInfo a) =>
        $"{a.OffenseId}/{a.OffenseIndex}/{a.DefenseId}/{a.DefenseIndex}/{a.SkillType}/{a.SkillId}";
    private static bool Executed(AttackResInfo a) => a.IsMiss || a.AttackAffects.Any(af =>
        af.HasHpReceipt() || af.HasAllHp
        || af.BuffVars.Count > 0 || af.ImmunityVars.Count > 0
        || af.ProVars is not { Pa: 0, Pd: 0, Ma: 0, Md: 0, Ve: 0, Sp: 0, Dp: 0, Crit: 0 });
    private void StartRound(uint round)
    {
        _round = round; _events.Clear(); _seen.Clear(); _initial.Clear();
        foreach (var (p, plans) in _states) _initial[p] = plans.Select(x => new Plan(x.Layers)).ToHashSet();
        _initialField.Clear(); foreach (var pair in _field) _initialField[pair.Key] = pair.Value;
        _initialWrath.Clear(); foreach (var pair in _wrathUntil) _initialWrath[pair.Key] = pair.Value;
        foreach (var pet in _retired.Where(x => x.Value < round).Select(x => x.Key).ToArray()) _retired.Remove(pet);
        _initialRetired.Clear(); foreach (var pair in _retired) _initialRetired[pair.Key] = pair.Value;
    }
    public void ObserveRound(FightResult result, CombatCatalog? cat, Action<string>? trace = null)
    {
        if (result.Round < _round || result.Round < model.Round) return;
        if (!_begun) Begin();
        _catalog = cat ?? _catalog;
        if (result.Round != _round) StartRound(result.Round);
        bool added = false;
        foreach (var a in result.Blocks.Select(b => b.Value).OfType<AttackResInfo>())
            if (Known(a.OffenseId) && _seen.Add(JsonSerializer.Serialize(a)))
            { _events.Add(a); added = true; }
        if (added) RebuildRound();
        Refresh(_catalog);
        trace?.Invoke($"dragon-soul round={_round} tracked={_states.Count}");
    }
    private void Enter(uint uid, byte next)
    {
        if (!Known(uid) || next is < 1 or > 6 || Find(new(uid, next)) is not { Id: > 0 }) return;
        byte old = _field.GetValueOrDefault(uid);
        if (old == next) return;
        if (old > 0) { var leaving = new Pet(uid, old); _states[leaving] = new() { new(0) }; _wrathUntil.Remove(leaving); }
        _field[uid] = next;
    }
    private void RebuildRound()
    {
        _states.Clear(); foreach (var (pet, plans) in _initial) _states[pet] = new(plans);
        _field.Clear(); foreach (var pair in _initialField) _field[pair.Key] = pair.Value;
        _wrathUntil.Clear(); foreach (var pair in _initialWrath) _wrathUntil[pair.Key] = pair.Value;
        _retired.Clear(); foreach (var pair in _initialRetired) _retired[pair.Key] = pair.Value;
        // 正式动作选择同样尊重换宠事件的时间边界，不用轮末的retired状态否定轮初真实动作。
        var selectionRetired = new Dictionary<Pet, uint>(_initialRetired);
        var selectable = new List<AttackResInfo>();
        foreach (var item in _events)
        {
            if (item is ConfirmedSwitch change)
            {
                selectionRetired[new(change.Uin, change.From)] = change.RetiredUntil;
                selectionRetired.Remove(new(change.Uin, change.To));
                continue;
            }
            var a = (AttackResInfo)item;
            var pet = new Pet(a.OffenseId, a.OffenseIndex);
            if (a.SkillType is < 1 or > 4 || selectionRetired.TryGetValue(pet, out uint until) && until >= _round
                || a.SkillType == 1 && !Executed(a)) continue;
            selectable.Add(a);
        }
        var choices = new Dictionary<uint, AttackResInfo>();
        foreach (var a in selectable)
        {
            var pet = new Pet(a.OffenseId, a.OffenseIndex);
            bool pending = a.SkillType == 1 && a.SkillId == Wrath && _initialWrath.GetValueOrDefault(pet) >= _round;
            if (!choices.TryGetValue(a.OffenseId, out var old)) choices[a.OffenseId] = a;
            else if (old.SkillId == Wrath && _initialWrath.GetValueOrDefault(new(old.OffenseId, old.OffenseIndex)) >= _round
                && !pending && Head(old) != Head(a)) choices[a.OffenseId] = a;
        }
        var acted = new HashSet<uint>();
        var attempts = new Dictionary<(string Head, Pet Target, ushort Status), int>();
        var placements = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in _events)
        {
            if (item is ConfirmedSwitch change)
            {
                Enter(change.Uin, change.To);
                var leaving = new Pet(change.Uin, change.From);
                _states[leaving] = new() { new(0) }; _wrathUntil.Remove(leaving);
                _retired[leaving] = change.RetiredUntil;
                _retired.Remove(new(change.Uin, change.To));
                continue;
            }
            var a = (AttackResInfo)item;
            var pet = new Pet(a.OffenseId, a.OffenseIndex);
            // 同一动作的异构补块可以补效果，但旧type2不能在更新的独立换宠通知后再次改位。
            if (a.SkillType is >= 1 and <= 4 && !Retired(pet) && (a.SkillType != 1 || Executed(a))
                && placements.Add(Head(a)))
            {
                Enter(a.OffenseId, a.SkillType == 2 && a.SkillId is >= 1 and <= 6 ? (byte)a.SkillId : a.OffenseIndex);
                if (!Retired(new(a.DefenseId, a.DefenseIndex))) Enter(a.DefenseId, a.DefenseIndex);
            }
            bool primary = a.SkillType == 1 && !Retired(pet) && Executed(a)
                && choices.TryGetValue(a.OffenseId, out var choice) && Head(choice) == Head(a) && acted.Add(a.OffenseId);
            if (primary && Eligible(pet))
            {
                bool oldWrath = a.SkillId == Wrath && _initialWrath.GetValueOrDefault(pet) >= _round;
                bool hasOtherAction = selectable.Any(x => x.OffenseId == a.OffenseId && x.SkillId != Wrath);
                // 本侧首个type1可能是自动圣怒续段。缺少独立重施证据时保留两种结果，不直接再加一层。
                ApplyChange(pet, a.SkillId, oldWrath && !hasOtherAction);
                if (a.SkillId == Wrath) _wrathUntil[pet] = _round + 2;
            }
            if (a.SkillType is not (1 or 5) || a.IsMiss) continue;
            void CountAttempts(Pet target, ushort status, int count)
            {
                var key = (Head(a), target, status);
                int previous = attempts.GetValueOrDefault(key);
                for (int n = previous; n < count; n++)
                    _states[target] = Ensure(target).Select(p => p.Reflect || p.Layers == 0 ? p : p with { Layers = p.Layers - 1 }).ToHashSet();
                attempts[key] = Math.Max(previous, count);
            }
            // 142734：疯狂迷惑被龙魂挡下时可只回剩余层数的精力，最后一层则无回复且免疫标志消失。
            var defender = new Pet(a.DefenseId, a.DefenseIndex);
            if (a is { SkillId: 1002, SkillType: 1, IsHurt: true } && defender.Uin != pet.Uin
                && _field.GetValueOrDefault(defender.Uin) == defender.Index && Eligible(defender) && !Retired(defender))
            {
                var plans = Ensure(defender);
                bool foldedHeal = (a.OtherImbuff & 32768) != 0 && a.AttackAffects.Count == 1
                    && a.AttackAffects[0] is { IsPp: false, HpVar: { HitTimes: 1, HpV: > 0 and < 5 } } heal
                    && heal.Id == defender.Uin && heal.Index == defender.Index && plans.All(p => p.Layers == heal.HpVar.HpV + 1);
                bool lastLayer = a.AttackAffects.Count == 0 && a.OtherImbuff == 0 && plans.All(p => p.Layers == 1);
                if (foldedHeal || lastLayer) CountAttempts(defender, 11, 1);
            }
            foreach (var group in a.AttackAffects.Where(af => af.Id != a.OffenseId && Known(af.Id))
                .GroupBy(af => new Pet(af.Id, af.Index)))
            {
                var target = group.Key;
                if (!Eligible(target) || Retired(target)) continue;
                var immune = group.SelectMany(af => af.ImmunityVars).Where(im => im.TypeId is >= 1 and <= 13)
                    .GroupBy(im => im.TypeId).ToDictionary(g => g.Key, g => g.Count());
                var applied = group.SelectMany(af => af.BuffVars).Where(b => b.BuffType == 1 && b.Id is >= 1 and <= 13)
                    .GroupBy(b => (ushort)b.Id).ToDictionary(g => g.Key, g => g.Count());
                foreach (ushort status in immune.Keys.Concat(applied.Keys).Distinct())
                    CountAttempts(target, status, Math.Max(immune.GetValueOrDefault(status), applied.GetValueOrDefault(status)));
            }
        }
    }
    internal static int GainForPriority(int priority) => (int)Math.Min(5L, (Math.Abs((long)priority - 10) + 1) / 2);
    private int? DragonCount(Pet pet)
    {
        if (_catalog is null || !Known(pet.Uin)) return null;
        var team = Team(pet.Uin);
        if (team.Count is < 1 or > 6 || Enumerable.Range(1, team.Count).Any(i => team.Count(sp => sp.Index == i && sp.Id > 0) != 1)) return null;
        int count = 0;
        foreach (var sp in team)
        {
            var features = _catalog.Spirit(sp.Id)?.Features;
            if (features is null || features.Length is < 1 or > 2 || features.Any(f => f is < 1 or > 21)) return null;
            if (features.Contains(15)) count++; // 龙系；主副属性同为龙只计一只，原文未排除阵亡。
        }
        return count;
    }
    private void ApplyChange(Pet pet, uint skillId, bool ambiguousWrath)
    {
        var skill = _catalog?.Skill(skillId);
        if (skillId != Call && skillId != Wrath && skill?.DamageType != 3) return;
        IEnumerable<int> gains;
        if (skillId == Call)
        {
            int? dragons = DragonCount(pet);
            gains = dragons is int n ? new[] { GainForPriority(Math.Min(15, 13 + n)) }
                : Enumerable.Range(13, 3).Select(GainForPriority).Distinct();
        }
        else if (skill is not null) gains = new[] { GainForPriority(skill.Speed) };
        else if (skillId == Wrath) gains = new[] { GainForPriority(11) };
        else gains = Enumerable.Range(0, 6);
        var old = Ensure(pet);
        var next = old.SelectMany(p => gains.Select(g => new Plan(Math.Min(5, p.Layers + g + (skillId == Call ? 3 : 0)),
            p.Reflect || skillId == Wrath))).ToHashSet();
        if (ambiguousWrath || !TalentCertain(pet)) next.UnionWith(old);
        _states[pet] = next;
    }
    public bool Refresh(CombatCatalog? cat)
    {
        _catalog = cat ?? _catalog;
        bool changed = false;
        foreach (var (uid, team) in new[] { (model.MyUin, model.MySpirits), (model.RivalUin, model.RivalSpirits) })
            foreach (var sp in team)
            {
                var pet = new Pet(uid, (byte)sp.Index);
                if (!Eligible(pet)) { changed |= sp.TalentDisplayMarks.Remove(SelfKey); continue; }
                var values = Ensure(pet).Select(p => p.Layers).Distinct().Order().ToArray();
                string summary = values.Length == 1 ? $"龙魂 {values[0]}/5" : "龙魂";
                var mark = new TalentDisplayMark("dragon_soul", $"{summary}\n主动变化获得⌈|实际技能先手值−10|×0.5⌉层；唤魂龙谕额外获得3层。\n持有时免疫异常，每次被施加异常消耗1层；圣怒逆鳞首段反弹不消耗。自身换下清零。",
                    HoverOnly: true, Summary: summary) { ResourceLayers = values.Length == 1 ? values[0] : null };
                if (!sp.TalentDisplayMarks.TryGetValue(SelfKey, out var before) || before != mark)
                { sp.TalentDisplayMarks[SelfKey] = mark; changed = true; }
            }
        return changed;
    }
    internal (int Min, int Max)? Read(uint uid, byte index) => _states.TryGetValue(new(uid, index), out var plans)
        ? (plans.Min(p => p.Layers), plans.Max(p => p.Layers)) : null;
    internal byte FieldIndex(uint uid) => _field.GetValueOrDefault(uid);
}
