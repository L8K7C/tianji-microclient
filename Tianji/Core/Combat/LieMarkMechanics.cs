namespace Tianji.Core.Combat;

/// <summary>织魇帅帅的谎言资源：携带假面被动与剧幕/诡步技能分别结算，标记全局保留。</summary>
public sealed class LieMarkMechanics(CombatModel model)
{
    public const uint Species = 3306, Mask = 3665, Words = 3666, Drama = 3667, Puppet = 3668;
    private const string Key = "lies/self";
    private readonly record struct Pet(uint Uin, byte Index);
    private sealed class Lies
    {
        public HashSet<int> Layers = new() { 0 };
        public bool MaskSeen;
        public int[] LastDrain = Array.Empty<int>();
    }
    private sealed class Turn
    {
        public required int[] Before;
        public bool ActiveExecuted, PuppetHit, DramaHit;
        public uint ActiveSkill;
    }
    private readonly Dictionary<Pet, Lies> _states = new();
    private readonly Dictionary<Pet, Turn> _turns = new();
    private readonly Dictionary<uint, (byte Index, uint Skill, byte Type)> _choices = new();
    private readonly Dictionary<uint, byte> _active = new();
    private readonly Dictionary<Pet, uint> _retired = new();
    private readonly HashSet<(uint Uin, byte Index, uint Skill, byte Type)> _placements = new();
    private uint _round;
    private bool _begun;
    private CombatCatalog? _catalog;
    private bool Known(uint uid) => uid != 0 && (uid == model.MyUin || uid == model.RivalUin);
    private SpiritState? Find(Pet p) => Known(p.Uin) ? BattleState.Find(p.Uin == model.MyUin ? model.MySpirits : model.RivalSpirits, p.Index) : null;
    private Lies? Ensure(Pet p)
    {
        if (Find(p) is not { } sp || !(sp.Id == Species || sp.SkillIds.Contains((ushort)Mask) || sp.SkillIds.Contains((ushort)Drama))) return null;
        if (!_states.TryGetValue(p, out var s)) _states[p] = s = new();
        return s;
    }
    public void Reset()
    {
        _states.Clear(); _turns.Clear(); _choices.Clear(); _active.Clear(); _retired.Clear(); _placements.Clear(); _round = 0; _begun = false;
        foreach (var sp in model.MySpirits.Concat(model.RivalSpirits)) sp.TalentDisplayMarks.Remove(Key);
    }
    public void Begin()
    {
        _begun = true; _active[model.MyUin] = (byte)model.MyActiveIndex; _active[model.RivalUin] = (byte)model.RivalActiveIndex;
        foreach (var (uid, team) in new[] { (model.MyUin, model.MySpirits), (model.RivalUin, model.RivalSpirits) })
            foreach (var sp in team) Ensure(new(uid, (byte)sp.Index));
        Publish();
    }
    private void Switch(uint uid, byte next, uint round, bool explicitChange = false)
    {
        if (!Known(uid) || next is < 1 or > 6 || Find(new(uid, next)) is not { Id: > 0 }) return;
        byte old = _active.GetValueOrDefault(uid); if (old == next) return;
        if (!explicitChange && _retired.GetValueOrDefault(new(uid, next)) >= round && round > 0) return;
        _retired.Remove(new(uid, next));
        if (old > 0) { _retired[new(uid, old)] = round; _turns.Remove(new(uid, old)); }
        _active[uid] = next; Ensure(new(uid, next));
    }
    public void OnReplace(ReplaceSpirit cs)
    {
        if (!_begun) Begin();
        Switch(cs.Id, cs.NewIndex, Math.Max(_round, model.Round) + 1, explicitChange: true); Publish();
    }
    public void ObserveRound(FightResult result, CombatCatalog? catalog, Action<string>? trace = null)
    {
        if (!_begun) Begin();
        if (_states.Count == 0 || result.Round < _round || result.Round < model.Round) return;
        _catalog = catalog ?? _catalog;
        if (result.Round != _round) { _round = result.Round; _turns.Clear(); _choices.Clear(); _placements.Clear(); }
        foreach (var a in result.Blocks.Select(b => b.Value).OfType<AttackResInfo>())
        {
            if (!Known(a.OffenseId)) continue;
            if (a.SkillType is >= 1 and <= 4) _choices.TryAdd(a.OffenseId, (a.OffenseIndex, a.SkillId, a.SkillType));
            bool placement = a.SkillType is >= 1 and <= 4 && _placements.Add((a.OffenseId, a.OffenseIndex, a.SkillId, a.SkillType));
            if (placement)
            {
                if (a.SkillType == 2 && a.SkillId is >= 1 and <= 6) Switch(a.OffenseId, (byte)a.SkillId, result.Round, true);
                else Switch(a.OffenseId, a.OffenseIndex, result.Round);
                Switch(a.DefenseId, a.DefenseIndex, result.Round);
            }
            if (_active.GetValueOrDefault(a.OffenseId) != a.OffenseIndex) continue;
            var pet = new Pet(a.OffenseId, a.OffenseIndex);
            if (Ensure(pet) is not { } state) continue;
            bool executed = a.IsMiss || a.IsHurt || a.AttackAffects.Any(af => !af.IsPp || af.HpVar.HitTimes > 0);
            // 空type5能证明携带假面，但不能证明剧幕又执行一轮。
            if (a.SkillId == Mask && (executed && a.SkillType == 1 || a.SkillType == 5)) state.MaskSeen = true;
            if (!_turns.TryGetValue(pet, out var turn)) _turns[pet] = turn = new() { Before = state.Layers.ToArray() };
            if (a.SkillType == 1 && executed && _choices.GetValueOrDefault(a.OffenseId) == (a.OffenseIndex, a.SkillId, a.SkillType))
            {
                turn.ActiveExecuted = true; turn.ActiveSkill = a.SkillId;
                if (a.SkillId == Puppet && !a.IsMiss) turn.PuppetHit = true;
            }
            if (a.SkillId == Drama && (a.SkillType == 1 || a.SkillType == 5 && a.AttackAffects.Count > 0)
                && executed && !a.IsMiss) turn.DramaHit = true;
        }
        // 对方动作可能在同轮的后一个包；始终从本轮前值重算，既能收敛候选也不会重复加层。
        foreach (var (pet, turn) in _turns)
        {
            if (_active.GetValueOrDefault(pet.Uin) != pet.Index || !_states.TryGetValue(pet, out var state) || Find(pet) is not { } sp) continue;
            bool mask = state.MaskSeen || sp.SkillIds.Contains((ushort)Mask);
            bool unknownMask = !mask && pet.Uin != model.MyUin && sp.SkillIds.Any(id => id == 0);
            var next = new HashSet<int>();
            foreach (int before in turn.Before)
            foreach (bool carries in unknownMask ? new[] { false, true } : new[] { mask })
            {
                int n = turn.PuppetHit && before >= 8 ? 0 : before;
                // 诡步先按出手时层数消费，再结算恶魔系主动技能的携带被动+2。
                if (turn.ActiveExecuted && carries && IsDemon(turn.ActiveSkill)) n = Math.Min(10, n + 2);
                if (!turn.DramaHit) { next.Add(n); continue; }
                bool? same = DramaSameKind(pet);
                if (same is not false) next.Add(Math.Min(10, n + 2));
                if (same is not true) next.Add(Math.Max(0, n - 1));
            }
            state.Layers = next;
            if (turn.DramaHit) state.LastDrain = next.Select(n => Math.Max(1, (n + 3) / 4)).Distinct().Order().ToArray();
            trace?.Invoke($"lies round={result.Round} index={pet.Index} layers={string.Join('/', next.Order())}");
        }
        Publish();
    }
    private bool IsDemon(uint skill) => skill is Words or Puppet || _catalog?.Skill(skill)?.Property == 16;
    internal int? ConfirmedLayers(uint owner, byte index) =>
        _states.TryGetValue(new(owner, index), out var state) && state.Layers.Count == 1 ? state.Layers.Single() : null;
    /// <summary>
    /// 谎言剧幕的“双方当回合技能类型”按本招自身类型（威力）与对手本回合技能比较，
    /// 不用织魇当回合另选的技能：134234 R5 另选变化系傀儡诡步、对手984也是变化，
    /// 但服务端把本回合判为异类型扣1层（R6假面回复291=272×1.07，即7层；按另选技能会得10层）。
    /// 对手本回合动作还没到时不属于“异类型”，返回 null 保留加2/扣1两个候选，迟到回包再收敛；
    /// 对手明确是换宠/道具/逃跑（不是技能）才算异类型。
    /// </summary>
    private bool? DramaSameKind(Pet pet)
    {
        uint enemy = pet.Uin == model.MyUin ? model.RivalUin : model.MyUin;
        if (!_choices.TryGetValue(enemy, out var foe)) return null;
        if (foe.Type != 1) return false;
        bool? mine = PowerKind(Drama), theirs = PowerKind(foe.Skill);
        return mine.HasValue && theirs.HasValue ? mine.Value == theirs.Value : null;
    }
    private bool? PowerKind(uint skill) => skill is Words or Drama ? true : skill is Mask or Puppet ? false
        : _catalog?.Skill(skill) is { } s ? s.DamageType == 3 ? false : s.DamageType is 1 or 2 ? true : null : null;
    private void Publish()
    {
        foreach (var (pet, state) in _states)
        {
            if (Find(pet) is not { } sp) continue;
            string n = state.Layers.Count == 1 ? state.Layers.Single().ToString() : state.Layers.Min() + "～" + state.Layers.Max();
            sp.TalentDisplayMarks[Key] = new("lies", "谎言：" + n + "/10\n全局保留；携带假面之邀，主动使用恶魔系技能后+2。"
                + "\n剧幕每轮比较双方威力/变化类型：相同+2，否则-1；全部增层后计算删PP，向上取整且至少1。"
                + (state.LastDrain.Length > 0 ? "\n最近剧幕删PP：" + string.Join('/', state.LastDrain) : "")
                + "\n诡步出手时≥8层可消费全部、净化束缚等异常，再烧伤自身；该恶魔技能结束后被动重新获得2层。",
                HoverOnly: true, Summary: "谎言" + n + "/10")
                { ResourceLayers = state.Layers.Count == 1 ? state.Layers.Single() : null };
        }
    }
}
