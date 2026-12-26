using System.Text.Json;

namespace Tianji.Core.Combat;

/// <summary>萌少游灵及104首招姿态的只读观察；资源来自3642携带被动，不由血脉编号虚构。</summary>
public sealed class YoulingMechanics(CombatModel model)
{
    public const uint Species = 3297, Murmur = 3639, Dream = 3640, Bind = 3641, Fright = 3642;
    public const ushort Talent = 104;
    public const string StorageKey = "youling/self", MarkKey = "youling";
    private const byte No = 1, Yes = 2, Maybe = 3;
    private const byte Unchosen = 1, PowerMode = 2, ChangeMode = 4;
    private const ushort Innate = (1 << 7) | (1 << 11) | (1 << 13); // 混乱、迷惑、束缚。
    private readonly record struct Pet(uint Uin, byte Index);
    private readonly record struct Resource(int Count, ushort Immune);
    private sealed class State
    {
        public HashSet<Resource> Resources = new() { new(0, 0) };
        public byte Passive, Blood, Mode = Unchosen, Next = No, Survival = No;
        public bool Entered, ImmunityHistoryComplete = true, SurvivalObserved, PassiveObserved;
    }
    private sealed class Shadow { public int Hp, MaxHp; }
    private readonly Dictionary<Pet, State> _states = new();
    private readonly Dictionary<Pet, Shadow> _shadow = new();
    private readonly Dictionary<uint, byte> _field = new();
    private readonly Dictionary<Pet, uint> _retired = new();
    private readonly HashSet<Pet> _acted = new(), _automatic = new(), _controlled = new();
    private readonly HashSet<uint> _sideActed = new();
    private readonly HashSet<string> _blocks = new(StringComparer.Ordinal);
    private uint _round;
    private bool _begun, _fromStart;
    private bool HasApplicablePet() => model.MySpirits.Any(sp => sp.Id == Species || sp.TalentId == Talent)
        || model.RivalSpirits.Any(sp => sp.Id == Species || sp.TalentId == Talent);
    private bool Known(uint id) => id != 0 && (id == model.MyUin || id == model.RivalUin);
    private bool Retired(Pet pet) => _retired.TryGetValue(pet, out uint round) && _round <= round;
    private IEnumerable<SpiritState> Team(uint id) => id == model.MyUin ? model.MySpirits
        : id == model.RivalUin ? model.RivalSpirits : Array.Empty<SpiritState>();
    private SpiritState? Find(Pet p) => Team(p.Uin).FirstOrDefault(s => s.Index == p.Index);
    private static bool RealHp(AttackAffect f) => f.HasHpReceipt();
    private static bool Executed(AttackResInfo a) => a.IsMiss || a.AttackAffects.Any(f => RealHp(f) || f.HasAllHp
        || f.BuffVars.Count > 0 || f.ImmunityVars.Count > 0 || f.ProVars != new SpiritProps(0, 0, 0, 0, 0, 0, 0, 0));
    private void UpdateEquipment(Pet p, SpiritState sp, State s)
    {
        s.Passive = sp.SkillIds.Contains((ushort)Fright) ? Yes
            : sp.SkillIds.All(n => n != 0) || p.Uin == model.MyUin && sp.PpKnown ? No
            : s.PassiveObserved ? Yes : Maybe;
        s.Blood = sp.TalentId != 0 ? BloodRules.HasAwakenedTalent(sp, Talent) ? Yes : No
            : p.Uin == model.RivalUin ? Maybe : No;
    }
    private State? Ensure(Pet p)
    {
        if (Find(p) is not { } sp || sp.Id != Species && sp.TalentId != Talent) return null;
        if (!_states.TryGetValue(p, out var s))
        {
            s = new();
            if (!_fromStart)
            {
                s.Resources = Enumerable.Range(0, 4).Select(n => new Resource(n, 0)).ToHashSet();
                s.Entered = true; s.Mode = Unchosen | PowerMode | ChangeMode; s.Next = s.Survival = Maybe;
                s.ImmunityHistoryComplete = false;
            }
            _states[p] = s;
        }
        UpdateEquipment(p, sp, s);
        return s;
    }
    public void Reset()
    {
        ClearPublished(); _states.Clear(); _shadow.Clear(); _field.Clear(); _retired.Clear();
        _acted.Clear(); _sideActed.Clear(); _automatic.Clear(); _controlled.Clear(); _blocks.Clear(); _round = 0; _begun = _fromStart = false;
    }
    public void Begin()
    {
        _begun = true; _fromStart = model.Round == 0 && model.StartedAt != default;
        foreach (uint uid in new[] { model.MyUin, model.RivalUin })
        {
            foreach (var sp in Team(uid))
            {
                var p = new Pet(uid, (byte)sp.Index); _shadow[p] = new() { Hp = sp.Hp, MaxHp = sp.MaxHp }; Ensure(p);
            }
            Enter(uid, (byte)(uid == model.MyUin ? model.MyActiveIndex : model.RivalActiveIndex), initial: true);
        }
        Publish();
    }
    private void Enter(uint uid, byte index, bool initial = false)
    {
        if (!Known(uid) || index is < 1 or > 6 || Find(new(uid, index)) is not { Id: > 0 }) return;
        byte old = _field.GetValueOrDefault(uid); if (old == index) return;
        if (old > 0)
        {
            var leaving = new Pet(uid, old); _retired[leaving] = Math.Max(_round, model.Round);
            if (_states.TryGetValue(leaving, out var previous)) previous.Mode = Unchosen;
        }
        _field[uid] = index;
        var p = new Pet(uid, index); _retired.Remove(p);
        if (Ensure(p) is not { } s) return;
        if (!s.Entered)
        {
            s.Resources = s.Passive == Yes ? new() { new(3, 0) }
                : s.Passive == No ? new() { new(0, 0) } : new() { new(0, 0), new(3, 0) };
            s.Entered = true;
        }
        else if (!initial && s.Passive != No)
            SetResources(s, s.Resources.SelectMany(r => r.Count == 0
                ? s.Passive == Yes ? new[] { r with { Count = 1 } } : new[] { r, r with { Count = 1 } }
                : new[] { r }));
        if (!initial || _fromStart) s.Mode = Unchosen;
    }
    public void OnReplace(ReplaceSpirit cs)
    {
        if (!_begun) Begin();
        if (_field.GetValueOrDefault(cs.Id) is var current && (current == cs.OldIndex || current == cs.NewIndex)) Enter(cs.Id, cs.NewIndex);
        Publish();
    }
    private static void SetResources(State s, IEnumerable<Resource> resources)
    {
        var next = resources.Select(r => r with { Count = Math.Clamp(r.Count, 0, 3) }).ToHashSet();
        if (next.Count > 512)
        {
            ushort common = next.Aggregate((ushort)0x3FFE, (mask, r) => (ushort)(mask & r.Immune));
            next = next.Select(r => new Resource(r.Count, common)).ToHashSet(); s.ImmunityHistoryComplete = false;
        }
        if (next.Count > 0) s.Resources = next;
    }
    private static int SkillMode(uint id, CombatCatalog? cat) => id is Dream or Fright or 399 or 1786 or 2502 or 2365 ? PowerMode
        : id is Murmur or Bind or 405 or 401 or 394 or 1451 ? ChangeMode
        : cat?.Skill(id) is { PowerValue: > 0, DamageType: 1 or 2 } ? PowerMode
        : cat?.Skill(id)?.DamageType == 3 ? ChangeMode : 0;
    public void ObserveRound(FightResult frame, CombatCatalog? cat, Action<string>? trace = null,
        Func<AttackResInfo, int, bool>? observedImplicit = null)
    {
        if (!_begun) Begin();
        if (frame.Round < _round || frame.Round < model.Round) return;
        if (_states.Count == 0 && !HasApplicablePet()) return;
        if (frame.Round > _round + 1)
            foreach (var (pet, state) in _states.Where(x => x.Value.Entered))
            {
                // 中间回合缺失可包含异常消费/回场/沉吟；旧精确值不能冒充当前值。
                SetResources(state, state.Resources.SelectMany(r => Enumerable.Range(0, 4).Select(n => r with { Count = n })));
                state.ImmunityHistoryComplete = false;
                if (_field.GetValueOrDefault(pet.Uin) == pet.Index) state.Mode = Unchosen | PowerMode | ChangeMode;
                if (state.Blood != No) state.Next = Maybe;
            }
        if (frame.Round != _round)
        {
            _round = frame.Round; _blocks.Clear(); _acted.Clear(); _sideActed.Clear(); _automatic.Clear(); _controlled.Clear();
            foreach (var pet in _retired.Keys.Where(p => _retired[p] < _round).ToArray()) _retired.Remove(pet);
        }
        int order = 0;
        foreach (var block in frame.Blocks)
        {
            if (block.Value is BuffAffect buff) { ObserveBuff(buff); continue; }
            if (block.Value is not AttackResInfo a) continue;
            order++;
            if (!Known(a.OffenseId) || !_blocks.Add(JsonSerializer.Serialize(a))) continue;
            var source = new Pet(a.OffenseId, a.OffenseIndex);
            bool automatic = observedImplicit?.Invoke(a, order) == true;
            bool action = a.SkillType == 1 && !automatic && Executed(a) && (!CombatModel.IsPpOnlySupplement(a) || a.IsMiss);
            if (a.SkillType == 2 && a.SkillId is >= 1 and <= 6)
            {
                Enter(a.OffenseId, (byte)a.SkillId); _sideActed.Add(a.OffenseId);
            }
            else if (action && !Retired(source))
            {
                Enter(a.OffenseId, a.OffenseIndex);
                if (Known(a.DefenseId) && !Retired(new(a.DefenseId, a.DefenseIndex))) Enter(a.DefenseId, a.DefenseIndex);
            }
            bool present = _field.GetValueOrDefault(source.Uin) == source.Index && !Retired(source);
            if (present && Ensure(source) is { } state)
            {
                int kind = SkillMode(a.SkillId, cat);
                if (a.SkillId == Fright && action && state.Passive != No)
                { state.Passive = Yes; state.PassiveObserved = true; }
                if ((action || automatic) && state.Mode == Unchosen && kind != 0) state.Mode = (byte)kind;
                if (automatic) _automatic.Add(source);
                if (action && _acted.Add(source))
                {
                    _sideActed.Add(source.Uin);
                    // 正式头没有诱导来源字段；只消费已准备/候选，不因普通续头再消费。
                    state.Next = No;
                    if (a.SkillId == Murmur && !a.IsMiss && state.Passive == Yes)
                        SetResources(state, state.Resources.Select(r => r.Count == 0 ? r with { Count = 1 } : r));
                }
            }
            ObserveAffects(a);
            // 提示性回复位于主动技能结算后，必须晚于本头异常消费；同头不能再减一次。
            if (present && action && Ensure(source) is { } readout) CalibrateReadout(source, readout, a);
        }
        foreach (var p in _automatic.Where(p => !_sideActed.Contains(p.Uin)))
            if (Ensure(p) is { Blood: not No } s) s.Next = s.Blood == Yes ? Yes : Maybe;
        foreach (var p in _controlled.Where(p => !_sideActed.Contains(p.Uin) && !_automatic.Contains(p)))
            if (Ensure(p) is { Blood: not No } s) s.Next |= Maybe; // 控制不等于已证本轮无法主动，诱导更不能按空档认定。
        Publish();
        trace?.Invoke($"youling round={frame.Round} tracked={_states.Count}");
    }
    private void CalibrateReadout(Pet pet, State s, AttackResInfo a)
    {
        if (s.Passive != Yes || a.SkillType != 1) return;
        var heals = a.AttackAffects.Where(f => f.Id == pet.Uin && f.Index == pet.Index && !f.IsPp
            && f.HpVar.HitTimes > 0 && f.HpVar.HpV > 0).Select(f => f.HpVar.HpV).ToArray();
        if (heals.Length == 0 || heals[^1] is < 1 or > 3) return;
        // 3641及无自身本体回复的已知技能，或先大额本体后独立末尾提示；不拿普通小额回血猜资源。
        bool noBodyHeal = a.SkillId is Bind or 399 or 405 or 401 or 394 or 1786 or 1451;
        bool separateTail = heals.Length >= 2 && heals.Take(heals.Length - 1).Any(n => n > 3);
        if (!noBodyHeal && !separateTail) return;
        int observed = heals[^1];
        var narrowed = s.Resources.Where(r => r.Count == observed).ToArray();
        if (narrowed.Length == 0) s.ImmunityHistoryComplete = false; // 数量可校准，缺失的异常身份不能补造。
        SetResources(s, narrowed.Length > 0 ? narrowed : s.Resources.Select(r => r with { Count = observed }));
    }
    private void ApplyStatus(Pet p, State s, byte id, byte weather, bool immuneReceipt = false)
    {
        if (id is < 1 or > 13 || s.Passive == No || (Innate & (1 << id)) != 0) return;
        if (weather == 12 || weather == 17 && s.Blood == Yes) return; // 圣光双方免疫；104迷雾免疫。
        ushort bit = (ushort)(1 << id);
        var sp = Find(p);
        bool knownOtherImmunity = sp?.Guards.Any(g => g.Active && g.Scope == "AllAbnormal"
            && (g.Permanent || !g.CountdownUnknown && g.LastSettledRound >= _round)) == true;
        if (knownOtherImmunity) return;
        bool possibleOtherImmunity = sp is not null && (sp.FieldStatusKnown
            && (sp.ImmuneStatus & (0x8000 | (1 << (id - 1)))) != 0
            || sp.Guards.Any(g => (g.Active || g.CountdownUnknown) && g.Scope == "AllAbnormal"));
        SetResources(s, s.Resources.SelectMany(r => r.Count == 0 || (r.Immune & bit) != 0 ? new[] { r }
            : immuneReceipt || s.Passive == Maybe || !s.ImmunityHistoryComplete || possibleOtherImmunity || weather == 17 && s.Blood == Maybe
                ? new[] { r, new Resource(r.Count - 1, (ushort)(r.Immune | bit)) }
                : new[] { new Resource(r.Count - 1, (ushort)(r.Immune | bit)) }));
        if (!immuneReceipt && BuffNames.IsControl(id)) _controlled.Add(p);
    }
    private void ObserveAffects(AttackResInfo a)
    {
        // AS异常免疫回执只说明结果，不能区分此前免疫与本次耗灵所得免疫。
        // 同头ADD与免疫回执合并为一次尝试，不能先扣后再加一条免疫候选。
        var attempts = new Dictionary<(Pet Pet, byte Id), bool>();
        foreach (var f in a.AttackAffects)
        {
            var p = new Pet(f.Id, f.Index);
            foreach (var b in f.BuffVars.Where(b => b.BuffType == 1 && b.Id is >= 1 and <= 13))
                attempts.TryAdd((p, b.Id), false);
            foreach (var immune in f.ImmunityVars.Where(i => i.ImmunityType == 2 && i.TypeId is >= 1 and <= 13))
                attempts[(p, (byte)immune.TypeId)] = true;
        }
        foreach (var (attempt, uncertain) in attempts)
            if (Ensure(attempt.Pet) is { } state) ApplyStatus(attempt.Pet, state, attempt.Id, a.Weather, uncertain);
        var atOne = new HashSet<Pet>();
        foreach (var f in a.AttackAffects)
        {
            var p = new Pet(f.Id, f.Index);
            var s = Ensure(p);
            if (RealHp(f) && _shadow.TryGetValue(p, out var shadow))
            {
                var hp = f.HpVar;
                if (s is { Blood: not No } && a.OffenseId != p.Uin)
                {
                    if (hp.HpV < 0 && hp.HpLeft == 1 && shadow.Hp > 1) { atOne.Add(p); s.Survival |= Maybe; }
                    if (hp.HpV > 0 && atOne.Contains(p) && shadow.Hp == 1 && shadow.MaxHp > 6
                        && (hp.HpV == shadow.MaxHp / 2 || hp.HpV == (shadow.MaxHp + 1) / 2))
                    { s.Survival = Yes; s.SurvivalObserved = true; }
                }
                shadow.Hp = hp.HpLeft;
            }
            // 与Model落地次序一致：同记录直接HP后覆盖完整六槽绝对快照，仅更新私有影子。
            if (f.HasAllHp && f.AllSpiritsHp.Count >= 6 && Known(f.Id))
                for (int i = 0; i < 6; i++)
                    if (_shadow.TryGetValue(new(f.Id, (byte)(i + 1)), out var mate)) mate.Hp = f.AllSpiritsHp[i];
        }
    }
    private void ObserveBuff(BuffAffect buff)
    {
        var p = new Pet(buff.Id, buff.Index);
        if ((buff.HasHpReceipt()) && _shadow.TryGetValue(p, out var shadow)) shadow.Hp = buff.HpVar.HpLeft;
        if (buff.Other is { } other) ObserveBuff(other);
    }
    private void ClearPublished()
    { foreach (var sp in model.MySpirits.Concat(model.RivalSpirits)) sp.TalentDisplayMarks.Remove(StorageKey); }
    public void RefreshDisplay() => Publish();
    private void Publish()
    {
        if (_states.Count == 0) return;
        ClearPublished();
        foreach (var (pet, state) in _states)
        {
            var sp = Find(pet); if (sp is null || !state.Entered) continue;
            UpdateEquipment(pet, sp, state);
            bool hasSkill = state.Passive == Yes, hasBlood = state.Blood == Yes;
            if (!hasSkill && !hasBlood) continue;
            var summary = new List<string>(3);
            var tip = new List<string>();
            string? badgeCount = null;
            if (hasSkill)
            {
                var counts = state.Resources.Select(r => r.Count).Distinct().Order().ToArray();
                string count = CounterValueText.Set(counts);
                badgeCount = counts.Length == 1 ? count : null;
                summary.Add($"游灵{CounterValueText.Fraction(counts, 3)}");
                tip.Add($"游灵：{count}{(badgeCount is null ? "（候选）" : "")} / 3（全局保留）");
                tip.Add("游灵惊魂携带：已确认");
                tip.Add("每次任意伤害降低50+10×游灵数点（最低1点）；克制伤害上限为最大精力×(60%-5%×游灵数)。");
                tip.Add("主动后独立提示回复等于游灵数，不受增减疗。");
                ushort common = state.Resources.Aggregate((ushort)0x3FFE, (mask, r) => (ushort)(mask & r.Immune));
                var learned = Enumerable.Range(1, 13).Where(id => (common & (1 << id)) != 0).Select(id => BuffNames.Status((byte)id)).ToArray();
                if (learned.Length > 0) tip.Add("已观察永久免疫：" + string.Join('、', learned));
            }

            // 血脉的形态和一次保命独立于游灵惊魂的携带被动。
            if (hasBlood)
            {
                string? mode = state.Mode switch { PowerMode => "威力", ChangeMode => "变化", _ => null };
                tip.Add("游灵血脉：已觉醒");
                if (mode is not null)
                {
                    summary.Add($"{mode}形态");
                    tip.Add($"本次登场首招：{mode}。换下重新选择。");
                }
                if (hasSkill)
                {
                    string next = state.Next == Yes ? "已准备" : state.Next == No ? "未观察到准备" : "候选";
                    tip.Add($"下次主动强化：{next}（自动带出须已证，诱导不计）");
                }
                if (hasSkill || state.SurvivalObserved)
                {
                    string survival = state.SurvivalObserved ? "已观察触发" : state.Survival == No ? "尚未观察触发" : "触发候选";
                    tip.Add($"首次保命：{survival}。保留1精力后立即回复50%最大精力。");
                }
                if (hasSkill || mode == "威力")
                    tip.Add("威力形态：威力必中、主动威力不暴击（掠魂除外），主动威力+15%+5%×威力技能数，全部固伤-20%-10%×威力技能数。");
                if (hasSkill || mode == "变化")
                    tip.Add("变化形态：变化必中，主动变化固伤+15%+5%×变化技能数，全部威力-20%-10%×变化技能数。");
                if (hasSkill) tip.Add("下次主动威力结算后净化负面并+1魔攻。下次主动变化的正面强化翻倍。");
                if (state.SurvivalObserved) summary.Add("已掉甲");
            }
            if (summary.Count > 0)
                sp.TalentDisplayMarks[StorageKey] = new(MarkKey, string.Join('\n', tip), badgeCount, HoverOnly: true,
                    Summary: string.Join('·', summary))
                    { ResourceLayers = badgeCount is not null ? int.Parse(badgeCount) : null };
        }
    }
}
