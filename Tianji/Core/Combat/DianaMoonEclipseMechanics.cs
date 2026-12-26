namespace Tianji.Core.Combat;

/// <summary>戴安娜月蚀：只观察玉凝窗口内实际受伤段，独立展示，不改真实技能、HP或PP。</summary>
public sealed class DianaMoonEclipseMechanics(CombatModel model)
{
    public const uint Species = 2665, Jade = 2379, Clear = 2380, Emerald = 2381;
    public const string Key = "diana_eclipse", DictionaryKey = "diana/eclipse";
    private const byte Off = 1, On = 2;
    private readonly record struct Pet(uint Uin, byte Index);
    public readonly record struct Readout(int Min, int Max);
    private readonly Dictionary<Pet, Readout> _counts = new();
    private readonly Dictionary<Pet, byte> _windows = new();
    private readonly Dictionary<uint, byte> _field = new();
    private readonly Dictionary<Pet, uint> _retired = new();
    private readonly Dictionary<string, int> _damageSeen = new(StringComparer.Ordinal);
    private readonly HashSet<string> _actions = new(StringComparer.Ordinal);
    private uint _round;
    private bool _begun, _completeStart;

    private bool Known(uint uid) => uid != 0 && (uid == model.MyUin || uid == model.RivalUin);
    private SpiritState? Find(Pet pet) => !Known(pet.Uin) ? null
        : BattleState.Find(pet.Uin == model.MyUin ? model.MySpirits : model.RivalSpirits, pet.Index);
    private bool Relevant(Pet pet) => Find(pet)?.Id == Species;
    private bool HasApplicablePet() => model.MySpirits.Any(sp => sp.Id == Species)
        || model.RivalSpirits.Any(sp => sp.Id == Species);
    private Readout Ensure(Pet pet)
    {
        if (!_counts.TryGetValue(pet, out var state))
            _counts[pet] = state = _completeStart && _round == 0 ? new(0, 0) : new(0, 10);
        return state;
    }

    public void Reset()
    {
        foreach (var sp in model.MySpirits.Concat(model.RivalSpirits)) sp.TalentDisplayMarks.Remove(DictionaryKey);
        _counts.Clear(); _windows.Clear(); _field.Clear(); _retired.Clear(); _damageSeen.Clear(); _actions.Clear();
        _round = 0; _begun = _completeStart = false;
    }

    public void Begin()
    {
        if (_begun) return;
        _begun = true;
        _completeStart = model.Round == 0 && model.StartedAt != default;
        _field[model.MyUin] = (byte)model.MyActiveIndex;
        _field[model.RivalUin] = (byte)model.RivalActiveIndex;
        foreach (var (uid, team) in new[] { (model.MyUin, model.MySpirits), (model.RivalUin, model.RivalSpirits) })
            foreach (var sp in team) if (sp.Id == Species) Ensure(new(uid, (byte)sp.Index));
        StartRound(model.Round);
        Publish();
    }

    private byte GuardWindow(Pet pet)
    {
        // 只认玉凝这一来源；其它异常免疫不能替代玉凝的伤害减免/资源窗口。
        if (Find(pet)?.GuardEffects.GetValueOrDefault(Jade) is not { Active: true } guard) return Off;
        if (guard.Permanent || !guard.CountdownUnknown || guard.MinimumTurns > 0) return On;
        return Off | On;
    }

    private void StartRound(uint round)
    {
        bool gap = round > _round + 1;
        if (gap)
        {
            _completeStart = false;
            foreach (var pet in _counts.Keys.ToArray()) _counts[pet] = new(0, 10);
        }
        _round = round;
        _damageSeen.Clear(); _actions.Clear(); _windows.Clear();
        foreach (var pet in _counts.Keys)
        {
            byte window = GuardWindow(pet);
            // 观察在共享Guard推进前：遗漏回合后的旧Active不能证明当前仍在玉凝内。
            // 只扩大本轮观察候选，不另造倒计时；本帧真实新玉凝可在后续头重新确认On。
            _windows[pet] = gap && (window & On) != 0 ? (byte)(Off | On) : window;
        }
        foreach (var pet in _retired.Where(p => p.Value < round).Select(p => p.Key).ToArray()) _retired.Remove(pet);
    }

    private bool Retired(Pet pet) => _retired.TryGetValue(pet, out uint until) && until >= _round;
    private void Switch(uint uid, byte index, bool confirmed = false)
    {
        if (!Known(uid) || index is < 1 or > 6 || Find(new(uid, index)) is not { Id: > 0 }) return;
        byte old = _field.GetValueOrDefault(uid);
        if (old == index) return;
        foreach (byte slot in new[] { old, index })
        {
            var pet = new Pet(uid, slot);
            if (Relevant(pet)) { _counts[pet] = new(0, 0); _windows[pet] = Off; }
        }
        if (old > 0) _retired[new(uid, old)] = Math.Max(_round, model.Round) + 1;
        if (confirmed) _retired.Remove(new(uid, index));
        _field[uid] = index;
    }

    public void OnReplace(ReplaceSpirit change)
    {
        if (!Known(change.Id) || change.OldIndex == change.NewIndex || change.NewIndex is < 1 or > 6
            || Find(new(change.Id, change.NewIndex)) is not { Id: > 0 }) return;
        byte current = _begun ? _field.GetValueOrDefault(change.Id)
            : (byte)(change.Id == model.MyUin ? model.MyActiveIndex : model.RivalActiveIndex);
        if (current != change.OldIndex && current != change.NewIndex) return;
        if (_begun && current == change.NewIndex) return; // 已应用的重复通知不清资源。
        if (!_begun)
        {
            Begin();
            // 宿主已先应用替换通知时，Begin读到的是新active，仍须按通知清双方旧存量。
            foreach (byte slot in new[] { change.OldIndex, change.NewIndex })
                if (Relevant(new(change.Id, slot))) { _counts[new(change.Id, slot)] = new(0, 0); _windows[new(change.Id, slot)] = Off; }
            _retired[new(change.Id, change.OldIndex)] = Math.Max(_round, model.Round) + 1;
            _retired.Remove(new(change.Id, change.NewIndex));
        }
        Switch(change.Id, change.NewIndex, confirmed: true);
        Publish();
    }

    public bool BeginDecision(uint round) => Publish();
    public void RefreshDisplay() => Publish();

    private static bool Executed(AttackResInfo a) => a.IsMiss || a.AttackAffects.Any(af =>
        af.HasHpReceipt() || af.HasAllHp
        || af.BuffVars.Count > 0 || af.ImmunityVars.Count > 0
        || af.ProVars is not { Pa: 0, Pd: 0, Ma: 0, Md: 0, Ve: 0, Sp: 0, Dp: 0, Crit: 0 });

    public void ObserveRound(FightResult result, CombatCatalog? cat, Action<string>? trace = null)
    {
        if (result.Round < _round || result.Round < model.Round) return;
        if (!_begun) Begin();
        if (_counts.Count == 0 && !HasApplicablePet()) return;
        if (result.Round != _round) StartRound(result.Round);
        var occurrences = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var block in result.Blocks)
        {
            if (block.Value is BuffAffect buff)
            {
                Damage(buff.Id, buff.Index, buff.HpVar, false, $"buff/{buff.Id}/{buff.Index}/{buff.BuffId}", occurrences);
                if (buff.Other is { } other)
                    Damage(other.Id, other.Index, other.HpVar, false, $"buff-other/{buff.Id}/{buff.Index}/{buff.BuffId}", occurrences);
                continue;
            }
            if (block.Value is not AttackResInfo a) continue;
            var actor = new Pet(a.OffenseId, a.OffenseIndex);
            bool ppOnly = a.SkillType is 1 or 5 && CombatModel.IsPpOnlySupplement(a);
            bool executed = Executed(a) && !ppOnly;
            if (Known(a.OffenseId) && !Retired(actor) && a.SkillType is >= 1 and <= 4 && (a.SkillType != 1 || executed))
            {
                if (a.SkillType == CombatSession.SkillTypeChangeSpirit && a.SkillId is >= 1 and <= 6)
                    Switch(a.OffenseId, (byte)a.SkillId, confirmed: true);
                else Switch(a.OffenseId, a.OffenseIndex);
                if (!Retired(new(a.DefenseId, a.DefenseIndex))) Switch(a.DefenseId, a.DefenseIndex);
            }
            if (!Retired(actor) && Relevant(actor) && _field.GetValueOrDefault(actor.Uin) == actor.Index
                && a.SkillType == CombatSession.SkillTypeSkill && a.SkillId == Jade && !a.IsMiss && executed
                && _actions.Add($"jade/{actor.Uin}/{actor.Index}"))
                _windows[actor] = On;
            string source = $"attack/{a.OffenseId}/{a.OffenseIndex}/{a.DefenseId}/{a.DefenseIndex}/{a.SkillId}";
            foreach (var affect in a.AttackAffects)
                Damage(affect.Id, affect.Index, affect.HpVar, affect.IsPp, source, occurrences);
        }
        Publish();
        trace?.Invoke($"diana-eclipse round={_round} tracked={_counts.Count}");
    }

    private void Damage(uint uid, byte index, HpVar hp, bool isPp, string source, Dictionary<string, int> occurrences)
    {
        var pet = new Pet(uid, index);
        // HP=0占位、回血、纯PP负占位、场下波及不冒充玉凝在场受伤。
        if (!Relevant(pet) || _field.GetValueOrDefault(uid) != index || hp.HpV >= 0 || isPp && hp.HitTimes == 0) return;
        string stamp = $"{source}/{uid}/{index}/{hp.HitTimes}/{hp.HpV}/{hp.HpLeft}";
        int occurrence = occurrences.GetValueOrDefault(stamp) + 1;
        occurrences[stamp] = occurrence;
        if (_damageSeen.GetValueOrDefault(stamp) >= occurrence) return;
        _damageSeen[stamp] = occurrence;
        byte window = _windows.GetValueOrDefault(pet, GuardWindow(pet));
        if ((window & On) == 0) return;
        var state = Ensure(pet);
        int hits = Math.Min(10, Math.Max(1, (int)hp.HitTimes));
        _counts[pet] = new(Math.Min(10, state.Min + (window == On ? hits : 0)), Math.Min(10, state.Max + hits));
    }

    public Readout? Read(uint uid, int index) => index is >= 1 and <= 6 && _counts.TryGetValue(new(uid, (byte)index), out var state)
        ? state : null;

    private bool Publish()
    {
        if (_counts.Count == 0) return false;
        bool changed = false;
        foreach (var (pet, count) in _counts)
        {
            var sp = Find(pet);
            if (sp is null || sp.Id != Species) continue;
            string number = count.Min == count.Max ? count.Min.ToString() : $"{count.Min}～{count.Max}";
            string tip = $"月蚀印记：{number} / 10（自身换下清除）\n玉凝防控期间：每段任意伤害获得1层；玉凝来源与其他防控分别判断。";
            if (count.Min != count.Max) tip += "\n起点、缺轮或窗口时点未完整确认，保留候选，不当作0层。";
            tip += count.Max <= 3 ? "\n月蚀≤3：玉凝威力受击后的冰冻未生效或被免疫时，PP吸取额度2。"
                : count.Min > 3 ? "\n月蚀>3：玉凝对应分支的PP吸取额度1。"
                : "\n玉凝对应分支PP吸取额度1或2，取决于当时月蚀是否≤3。";
            tip += "\n碧华：月蚀≥4必定命中；月蚀≥8且场上有任意天气时必定暴击。\n上述阈值只作说明，不改变真实技能命中、暴击、伤害或PP。";
            var mark = new TalentDisplayMark(Key, tip, number, HoverOnly: true, Summary: "月蚀 " + number + "/10")
                { Origin = MarkOrigin.Self, ResourceLayers = count.Min == count.Max ? count.Min : null };
            changed |= sp.TalentDisplayMarks.GetValueOrDefault(DictionaryKey) != mark;
            sp.TalentDisplayMarks[DictionaryKey] = mark;
        }
        return changed;
    }
}
