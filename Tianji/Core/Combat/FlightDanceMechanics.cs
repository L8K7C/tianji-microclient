namespace Tianji.Core.Combat;

/// <summary>飞天与起舞属于自身技能资源；只读结算，不模拟伤害、PP或发送战斗帧。</summary>
public sealed class FlightDanceMechanics(CombatModel model, ContinuationMechanics continuations)
{
    public const uint Saint = 2675, Insect = 3141, Sky = 2150, Moon = 2151, Fire = 2152,
        Dance = 3188, BreakDance = 3189;
    public const string FlightKey = "flight-dance/flight", DanceKey = "flight-dance/dance";
    private readonly record struct Pet(uint Uin, byte Index);
    private sealed class Own
    {
        public int Flight, Dance, LastPhase;
        public bool FlightKnown, DanceKnown, DanceActive;
        public uint DanceStart;
    }
    private readonly Dictionary<Pet, Own> _states = new();
    private readonly Dictionary<uint, byte> _field = new();
    private readonly Dictionary<Pet, int> _hp = new();
    private readonly HashSet<Pet> _left = new();
    private readonly Dictionary<(Pet Pet, uint Skill), Pet> _primary = new();
    private readonly HashSet<(Pet Pet, uint Skill)> _credited = new();
    private readonly Dictionary<Pet, bool> _danceKnownBefore = new();
    private uint _round;
    private bool _begun, _complete;

    private bool Known(uint uid) => uid != 0 && (uid == model.MyUin || uid == model.RivalUin);
    private SpiritState? Find(Pet p) => !Known(p.Uin) ? null
        : BattleState.Find(p.Uin == model.MyUin ? model.MySpirits : model.RivalSpirits, p.Index);
    private IEnumerable<(Pet Pet, SpiritState Spirit)> Pets() => model.MySpirits.Select(s => (new Pet(model.MyUin, (byte)s.Index), s))
        .Concat(model.RivalSpirits.Select(s => (new Pet(model.RivalUin, (byte)s.Index), s)));
    private static bool FlightPet(SpiritState s) => s.Id == Saint || s.SkillIds.Any(id => id >= Sky && id <= Fire);
    private static bool DancePet(SpiritState s) => s.Id == Insect || s.SkillIds.Contains((ushort)Dance);
    private Own Ensure(Pet p)
    {
        if (!_states.TryGetValue(p, out var value))
            _states[p] = value = new() { FlightKnown = _complete, DanceKnown = _complete };
        return value;
    }
    public void Reset()
    {
        foreach (var (_, spirit) in Pets()) { spirit.TalentDisplayMarks.Remove(FlightKey); spirit.TalentDisplayMarks.Remove(DanceKey); }
        _states.Clear(); _field.Clear(); _hp.Clear(); _left.Clear(); _primary.Clear(); _credited.Clear(); _danceKnownBefore.Clear();
        _round = 0; _begun = _complete = false;
    }
    public void Begin()
    {
        _begun = true; _complete = model.Round == 0;
        _field[model.MyUin] = (byte)model.MyActiveIndex; _field[model.RivalUin] = (byte)model.RivalActiveIndex;
        foreach (var (p, s) in Pets())
        {
            _hp[p] = s.Hp;
            if (FlightPet(s) || DancePet(s)) Ensure(p);
        }
        Publish();
    }
    private static void ClearDance(Own value)
    {
        value.Dance = value.LastPhase = 0; value.DanceStart = 0;
        value.DanceKnown = true; value.DanceActive = false;
    }
    private void Enter(uint uid, byte index)
    {
        if (!Known(uid) || index is < 1 or > 6 || Find(new(uid, index)) is not { Id: > 0 }) return;
        byte before = _field.GetValueOrDefault(uid);
        if (before == index) return;
        var leaving = new Pet(uid, before);
        if (_states.TryGetValue(leaving, out var old)) ClearDance(old); // 飞天换下保留。
        if (before > 0) _left.Add(leaving);
        _left.Remove(new(uid, index)); _field[uid] = index;
    }
    public void OnReplace(ReplaceSpirit change)
    {
        if (!_begun) Begin();
        Enter(change.Id, change.NewIndex); Publish();
    }
    public bool BeginDecision(uint round)
    {
        foreach (var value in _states.Values)
            if (value.DanceActive && round > value.DanceStart + 3) ClearDance(value);
        return Publish();
    }
    private bool Alive(Pet p) => Find(p) is not { MaxHp: > 0 } s || _hp.GetValueOrDefault(p, s.Hp) > 0;
    private static bool Executed(AttackResInfo a) => a.IsMiss || a.AttackAffects.Any(f => f.HpVar.HitTimes > 0
        || f.HasAllHp || f.BuffVars.Count > 0 || f.ImmunityVars.Count > 0
        || f.ProVars != new SpiritProps(0, 0, 0, 0, 0, 0, 0, 0) || !f.IsPp && f.HpVar.HpV != 0);
    private void Hp(uint uid, byte index, int hp)
    {
        if (!Known(uid)) return;
        var p = new Pet(uid, index); _hp[p] = hp;
        if (hp == 0 && _states.TryGetValue(p, out var own)) ClearDance(own);
    }
    private void Hp(AttackAffect effect)
    {
        if (effect.HasHpReceipt()) Hp(effect.Id, effect.Index, effect.HpVar.HpLeft);
        if (effect.HasAllHp)
            for (int i = 0; i < Math.Min(6, effect.AllSpiritsHp.Count); i++) Hp(effect.Id, (byte)(i + 1), effect.AllSpiritsHp[i]);
    }
    private void Buff(BuffAffect effect)
    {
        if (effect.HasHpReceipt()) Hp(effect.Id, effect.Index, effect.HpVar.HpLeft);
        if (effect.Other is { } other) Buff(other);
    }
    public void ObserveRound(FightResult result, Action<string>? trace = null)
    {
        if (result.Round < _round || result.Round < model.Round) return;
        if (!_begun) Begin();
        if (result.Round != _round)
        {
            if (result.Round > _round + 1)
            {
                _complete = false;
                foreach (var value in _states.Values) { value.FlightKnown = false; value.DanceKnown = false; }
            }
            _round = result.Round; _primary.Clear(); _credited.Clear(); _danceKnownBefore.Clear();
            foreach (var (p, s) in Pets()) _hp[p] = s.Hp;
        }
        int order = 0;
        foreach (var block in result.Blocks)
        {
            if (block.Value is BuffAffect buff) { Buff(buff); continue; }
            if (block.Value is not AttackResInfo a) continue;
            order++;
            if (!Known(a.OffenseId)) continue;
            var p = new Pet(a.OffenseId, a.OffenseIndex);
            if (a.SkillType == CombatSession.SkillTypeChangeSpirit && a.SkillId is >= 1 and <= 6)
            {
                if (model.AttackActiveIndex(a, p.Uin, _field.GetValueOrDefault(p.Uin)) == a.SkillId) Enter(p.Uin, (byte)a.SkillId);
            }
            else if (a.SkillType == CombatSession.SkillTypeEscape && result.CombatResInfo is { Finished: not 0 }) break;
            else if (a.SkillType is 1 or 5 && Find(p) is { } spirit)
            {
                if (a.SkillType == 1 && !_left.Contains(p) && Executed(a)) Enter(p.Uin, p.Index);
                bool onField = _field.GetValueOrDefault(p.Uin) == p.Index && Alive(p)
                    && Alive(new(p.Uin == model.MyUin ? model.RivalUin : model.MyUin,
                        _field.GetValueOrDefault(p.Uin == model.MyUin ? model.RivalUin : model.MyUin)));
                var target = new Pet(a.DefenseId, a.DefenseIndex);
                if (onField && a.SkillType == 1) _primary.TryAdd((p, a.SkillId), target);
                // 得层属于已开始的那次动作。招中阵亡/强制换下后补到明细，仍可完成一次招后得层。
                if (FlightPet(spirit) && a.SkillId is >= Sky and <= Fire && Executed(a)
                    && !CombatModel.IsPpOnlySupplement(a) && _primary.TryGetValue((p, a.SkillId), out var startedTarget)
                    && target == startedTarget && _credited.Add((p, a.SkillId)))
                {
                    var own = Ensure(p);
                    // 2026-11-22 用户更正：飞天 9 层后不再有用，到 9 封顶，不再继续加。
                    own.Flight = (int)Math.Min(9, (long)own.Flight + (a.SkillId == Sky ? 1 : 2));
                }
                if (onField && DancePet(spirit) && a.SkillId == BreakDance && Executed(a) && !CombatModel.IsPpOnlySupplement(a)
                    && _credited.Add((p, BreakDance)) && _states.TryGetValue(p, out var dancing) && dancing.DanceActive)
                    ClearDance(dancing);
                if (onField && DancePet(spirit) && a.SkillId == Dance) ObserveDance(p, a, order);
            }
            foreach (var effect in a.AttackAffects) Hp(effect);
        }
        Publish();
        trace?.Invoke($"flight-dance round={_round} holders={_states.Count}");
    }
    private void ObserveDance(Pet p, AttackResInfo a, int order)
    {
        var own = Ensure(p);
        var cast = continuations.WithReadout(new(_round, order, a.OffenseId, a.OffenseType, a.OffenseIndex,
            a.SkillId, a.SkillType, a.DefenseId, a.DefenseIndex, a.IsMiss, a.IsShaut, a.IsHurt, a.Weather, a.SuperformType));
        if (cast.IsImplicitExpiry) { ClearDance(own); return; }
        if (cast is { ImplicitContinuation: true, ImplicitPhase: 4, ContinuationPhaseUnknown: false }
            && own.DanceActive && own.DanceStart + 3 == _round && a.AttackAffects.Count == 0)
        {
            ClearDance(own);
            _credited.Add((p, Dance));
            return;
        }
        if (!Executed(a) || CombatModel.IsPpOnlySupplement(a) || _credited.Contains((p, Dance))) return;
        // 首段miss不等于自身起舞失败。实际type5带出与已知本次四回合窗口可共同证明段数。
        if ((cast.ContinuationPhaseUnknown || cast.ImplicitPhase is not > 0) && a.SkillType == 5 && own.DanceActive
            && _round >= own.DanceStart && _round <= own.DanceStart + 3)
            cast = cast with { ImplicitPhase = (int)(_round - own.DanceStart) + 1, ContinuationPhaseUnknown = false };
        _danceKnownBefore.TryAdd(p, own.DanceKnown);
        if (cast.ContinuationPhaseUnknown || cast.ImplicitPhase is not (> 0 and <= 4))
        {
            if (own.DanceActive) own.DanceKnown = false;
            return;
        }
        int phase = cast.ImplicitPhase.Value;
        if (phase == 1)
        {
            own.Dance = 1; own.DanceKnown = true; own.DanceActive = true; own.DanceStart = _round; own.LastPhase = 1;
        }
        else if (own.DanceActive && phase == 4) ClearDance(own);
        else if (own.DanceActive)
        {
            own.Dance = Math.Min(3, own.Dance + 1);
            own.DanceKnown = _danceKnownBefore[p] && phase == own.LastPhase + 1;
            own.LastPhase = phase;
        }
        else return; // 已被跳珠或换下终止的旧带出，不能重新挂起舞。
        _credited.Add((p, Dance));
    }
    private bool Publish()
    {
        bool changed = false;
        void Put(SpiritState spirit, string key, TalentDisplayMark mark)
        {
            changed |= spirit.TalentDisplayMarks.GetValueOrDefault(key) != mark;
            spirit.TalentDisplayMarks[key] = mark;
        }
        foreach (var (p, spirit) in Pets())
        {
            if (!FlightPet(spirit) && !DancePet(spirit)) continue;
            var own = Ensure(p);
            if (FlightPet(spirit))
            {
                string count = own.Flight + (own.FlightKnown ? "" : "+");
                string threshold = own.Flight >= 9 ? "已达到9层增益阈值。" : own.FlightKnown
                    ? $"距9层还差{9 - own.Flight}层。" : "记录有缺失，9层阈值尚不能确认。";
                Put(spirit, FlightKey, new("feitian", $"飞天层数：{(own.FlightKnown ? "" : "至少")}{own.Flight}\n{threshold}\n"
                    + "九天揽月结算后＋1；幻火月象、月影圣火结算后各＋2。本招加成先读取加层前数值。\n"
                    + "9层时：九天额外一段50%伤害；幻火队友攻击威力150并取消后手闪避；月影威力＋30。\n"
                    + "双方换宠不清除飞天；9层封顶（9层之后不再增加）。", count, Summary: "飞天" + (own.FlightKnown ? "" : "≥") + own.Flight)
                    { ResourceLayers = own.FlightKnown ? own.Flight : null });
            }
            if (DancePet(spirit))
            {
                string count = own.DanceKnown ? own.Dance + "/3" : "?";
                Put(spirit, DanceKey, new("qiwu", "起舞层数：" + count + "\n"
                    + "凌波弄影首段先清旧标记再获得1层；前三段各＋1，上限3；第4段清除。\n"
                    + "自身换下清除；跳珠撼玉终止凌波时清除。虹裳蜉羽、应律和鸣读取层数，不另加层。"
                    + (own.DanceKnown ? "" : "\n当前连续段或历史不完整，不能显示假确定层数。"), count, Summary: "起舞" + count)
                    { ResourceLayers = own.DanceKnown ? own.Dance : null });
            }
        }
        return changed;
    }
    internal (int Layers, bool Known)? ReadFlight(uint uid, byte index) => _states.TryGetValue(new(uid, index), out var s) ? (s.Flight, s.FlightKnown) : null;
    internal (int Layers, bool Known)? ReadDance(uint uid, byte index) => _states.TryGetValue(new(uid, index), out var s) ? (s.Dance, s.DanceKnown) : null;
}
