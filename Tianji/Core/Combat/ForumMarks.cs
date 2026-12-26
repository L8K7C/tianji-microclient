using D = Tianji.Core.Combat.PetMarkDefinition;

namespace Tianji.Core.Combat;

/// <summary>论坛目标标记，只写展示。按阵容对象隔离双方与同种宠物，不修改战斗数值。</summary>
internal sealed partial class ForumMarks(CombatModel model)
{
    private CombatModel Battle => model;
    private readonly MarkRoundReceipts _receipts = new();
    private readonly Dictionary<uint, SpiritState> _active = new();
    private readonly Dictionary<(uint, int), SpiritState> _slots = new();
    private readonly HashSet<(SpiritState Source, uint Skill)> _used = new();
    private readonly HashSet<SpiritState> _hurt = new();
    private readonly Dictionary<SpiritState, uint> _actions = new();
    private readonly Dictionary<SpiritState, uint> _wings = new(), _stars = new();
    private readonly Dictionary<SpiritState, Record> _records = new();
    private readonly Dictionary<(SpiritState, D), Window> _windows = new();
    private readonly HashSet<(SpiritState, D)> _published = new();
    private sealed record Window(SpiritState Source, uint End);
    private sealed record Record(SpiritState Target, uint Start, uint Skill, uint Segment, bool Provisional = false);
    private uint _round, _decision;
    private int _weather;
    private bool _incomplete;
    // 缺轮后只有实际换下的承受者重新取得“换下清零”基线，全局资源不适用。
    private readonly HashSet<SpiritState> _leftSinceGap = new();
    private readonly Dictionary<SpiritState, uint> _boneUntil = new();
    private readonly Dictionary<SpiritState, (SpiritState Actor, int Layers, bool Spend)> _boneFirst = new();
    private readonly HashSet<SpiritState> _boneUnknown = new();

    internal void Reset()
    {
        ResetPalace();
        _extra = null;
        foreach (var (pet, mark) in _published) pet.TalentDisplayMarks.Remove(mark.Key);
        _published.Clear();
        _receipts.Reset();
        _active.Clear();
        foreach (var pet in _slots.Values) pet.NatureTeamReceipt = null;
        _slots.Clear();
        ClearRound();
        _windows.Clear();
        _wings.Clear();
        _stars.Clear();
        foreach (var source in _records.Keys) source.TalentDisplayMarks.Remove(RecordKey);
        _records.Clear();
        _round = _decision = 0;
        _weather = 0;
        _boneUntil.Clear();
        _boneUnknown.Clear();
        _leftSinceGap.Clear();
        _incomplete = false;
    }

    private void ClearRound()
    {
        _used.Clear();
        _hurt.Clear();
        _actions.Clear();
        _boneFirst.Clear();
    }

    internal void Begin(CombatCatalog? catalog = null)
    {
        Reset();
        if (model.MySpirits.Concat(model.RivalSpirits).Any(p => ExtendedSpecies(p.Id)))
            _extra = new();
        if (_extra is null && !model.MySpirits.Concat(model.RivalSpirits).Any(p => p.Id is
            2560 or 3021 or 2456 or 2528 or 2811 or 3307 or 2792 or 3297 or 3116 or 3044
            or 3053 or 3276 or 3237 or 2445 or 3190 or 2309 or 2628 or 3313 or 2982
            or 2396 or 2390 or 2757 or 3181 or 3139 or 3249 or 3320 or 3457 or 3468)) return;
        void Team(uint uid, List<SpiritState> list, int active)
        {
            foreach (var pet in list.Where(p => p.Id > 0 && p.Index is >= 1 and <= 6))
            {
                _slots[(uid, pet.Index)] = pet;
                if (active == pet.Index) _active[uid] = pet;
            }
        }
        Team(model.MyUin, model.MySpirits, model.MyActiveIndex);
        Team(model.RivalUin, model.RivalSpirits, model.RivalActiveIndex);
        BeginPalace(catalog);
        RefreshPanelResources(catalog);
    }

    private void Put(SpiritState target, D mark, string tip, int? layers = null, string? duration = null, bool selfApplied = false)
    {
        var text = layers is int n ? n + "层" : duration ?? "";
        var origin = mark.SelfResource || selfApplied ? MarkOrigin.Ally : MarkOrigin.Enemy;
        if (mark == D.SummerSeed || mark == D.CurseEntry || mark == D.DuetDomain || mark == D.CorrosionWait
            || mark == D.LotusRelic || mark == D.Chord || mark.SelfResource && _extra?.Unknown.Contains((target, mark)) == true)
            origin = MarkOrigin.Self;
        target.TalentDisplayMarks[mark.Key] = mark.Create(mark.Name + text + "\n" + tip,
            mark.Name + text, layers?.ToString() ?? (duration?.EndsWith("回合") == true ? duration[..^2] : null),
            origin) with { ResourceLayers = layers };
        _published.Add((target, mark));
    }

    private static int Layers(SpiritState pet, D mark) =>
        pet.TalentDisplayMarks.GetValueOrDefault(mark.Key)?.ResourceLayers ?? 0;

    private void Remove(SpiritState pet, D mark)
    {
        if (_published.Remove((pet, mark))) pet.TalentDisplayMarks.Remove(mark.Key);
        _windows.Remove((pet, mark));
    }

    private void Stack(SpiritState target, D mark, int cap, string tip, bool consume = false)
    {
        if (_incomplete && (mark == D.Dome || !_leftSinceGap.Contains(target)))
        {
            if (!consume) Put(target, mark, mark.Description);
            return;
        }
        int n = Math.Min(cap, Layers(target, mark) + 1);
        if (consume && n == cap) { Remove(target, mark); return; }
        Put(target, mark, tip + ForumMarkTips.Bonus(mark, n), n);
    }

    private void Time(SpiritState source, SpiritState target, D mark, uint turns)
    {
        var key = (target, mark);
        if (_windows.TryGetValue(key, out var old) && old.End == uint.MaxValue) return;
        var window = new Window(source, _round + turns);
        _windows[key] = window;
        ShowWindow(target, mark, window);
    }

    private void ShowWindow(SpiritState pet, D mark, Window window)
    {
        // “N回合后结算”在最后一次选择操作时仍生效；其余持续效果按决策轮倒数。
        uint clock = mark == D.DuelTrap || mark == D.DeathSeal ? _round : _decision;
        if (window.End <= clock) { Remove(pet, mark); return; }
        if (window.End == uint.MaxValue)
        {
            if (mark == D.Dark) Put(pet, mark, "黑暗权能提前退场，队伍免疫概率性暴击。", duration: "·本局");
            else Put(pet, mark, "石王提前下场，非石系技能额外消耗1点PP。", duration: "·换下解除");
            return;
        }
        uint turns = window.End - clock;
        if (mark == D.FestivalGuard) turns = Math.Min(turns, 1u);
        Put(pet, mark, mark.Description, duration: turns + "回合", selfApplied: pet == window.Source);
    }

    internal bool BeginDecision(uint round)
    {
        if (round <= _decision) return false;
        _decision = round;
        bool changed = _windows.Count != 0;
        foreach (var (key, win) in _windows.ToArray()) ShowWindow(key.Item1, key.Item2, win);
        foreach (var (source, record) in _records.ToArray())
            if (round >= record.Start + 4) { Forget(source); changed = true; }
        return changed;
    }

    internal void OnReplace(ReplaceSpirit change)
    {
        if (_active.TryGetValue(change.Id, out var now) && change.OldIndex is >= 1 and <= 6
            && change.OldIndex != now.Index && change.NewIndex != now.Index) return;
        Enter(change.Id, change.NewIndex, nextDecision: true);
    }

    private void Enter(uint uid, int index, bool nextDecision = false)
    {
        if (!_slots.TryGetValue((uid, index), out var next)) return;
        if (_active.TryGetValue(uid, out var old))
        {
            if (old == next) return;
            if (_incomplete) _leftSinceGap.Add(old);
            _ridgeTail.Remove(old);
            if (_pendingEntry.Remove(old)) _unknownBlessing.Add(old);
            _scaleWindow.Remove(old);
            if (_extra is not null) Transfer(uid, old, next, nextDecision);
            foreach (var (key, win) in _windows.ToArray())
            {
                if (win.Source != old || key.Item2 == D.DuelTrap || key.Item2 == D.DeathSeal || key.Item2 == D.Pox) continue;
                var (target, mark) = key;
                if (mark == D.Gravel || mark == D.Dark)
                {
                    var keep = win with { End = uint.MaxValue };
                    _windows[key] = keep;
                    ShowWindow(target, mark, keep);
                }
                else Remove(target, mark);
            }
            foreach (var (target, mark) in _published.ToArray())
                if (target == old && mark != D.Dome && mark != D.EquipVoid && mark != D.PigStar && mark != D.Dark
                    && mark != D.Bone && mark != D.Blade && !Persists(mark))
                    Remove(old, mark);
            _boneUntil.Remove(old);
            _boneFirst.Remove(old);
            _wings.Remove(old);
            _stars.Remove(old);
            foreach (var (source, record) in _records.ToArray())
                if (source == old || record.Target == old) Forget(source);
        }
        _active[uid] = next;
        PalaceEnter(next);
        if (_extra is not null) RefreshForm(next, _extra.Catalog);
    }

    private void Damage(uint uid, int slot, HpVar hp, bool ppBlock = false)
    {
        if (hp.HpV >= 0 || !_slots.TryGetValue((uid, slot), out var pet)) return;
        _hurt.Add(pet);
        if (_extra is not null && !ppBlock) OnDamage(pet, hp);
        // 星星按整帧确认的阵亡清除，不在中间扣血时提前判负。
        if (!_wings.TryGetValue(pet, out var until) || until <= _round || _active.GetValueOrDefault(uid) != pet
            || !_active.TryGetValue(uid == model.MyUin ? model.RivalUin : model.MyUin, out var foe)) return;
        Stack(foe, D.Wing, 6, D.Wing.Description);
        if (Layers(foe, D.Wing) == 6) Put(foe, D.EquipVoid, D.EquipVoid.Description, duration: "·本局");
    }

    internal void ObserveRound(FightResult frame, CombatCatalog? cat, Func<AttackResInfo, int, bool> carry)
    {
        if (_slots.Count == 0 || frame.Round < _round || frame.Round < model.Round) return;
        if (frame.Round != _round)
        {
            // 丢轮后无法知道中间是否换过宠或消耗过印记，不能从旧层数接着累加。
            if (frame.Round > _round + 1)
            {
                ResetPalace();
                foreach (var (pet, mark) in _published.ToArray())
                    if (mark != D.EquipVoid && mark != D.Dome && !(mark == D.Dark && _windows.TryGetValue((pet, mark), out var w) && w.End == uint.MaxValue)) Remove(pet, mark);
                foreach (var source in _records.Keys.ToArray()) Forget(source);
                _stars.Clear();
                _wings.Clear();
                _boneUntil.Clear();
                _leftSinceGap.Clear();
                _incomplete = true;
                if (_extra is not null) _extra = new();
                foreach (var (pet, mark) in _published.ToArray())
                    if (mark == D.Dome) Put(pet, mark, mark.Description);
            }
            ClearRound();
            _extra?.NewRound();
            _round = frame.Round;
            if (_decision < _round) BeginDecision(_round);
            else if (_windows.Count != 0)
                foreach (var (key, win) in _windows.ToArray())
                    if (key.Item2 == D.DuelTrap || key.Item2 == D.DeathSeal)
                        ShowWindow(key.Item1, key.Item2, win);
            _weather = model.State.WeatherEndRound > _round ? model.State.WeatherId : 0;
        }
        if (_extra is not null) _extra.Catalog ??= cat;
        foreach (var (block, order) in _receipts.Read(frame))
        {
            if (block.Value is BuffAffect b)
            {
                if (b.HasHpReceipt()) Damage(b.Id, b.Index, b.HpVar);
                if (b.Other is { } other && other.HasHpReceipt()) Damage(other.Id, other.Index, other.HpVar);
                continue;
            }
            if (block.Value is not AttackResInfo a) continue;
            if (_palaceEnabled) PalaceReceipt(a, cat, carry, order, frame.ReportCutoff?.UnreachedHead(order) == true);
            bool passive = a.SkillType == 5;
            if (a.SkillType == CombatSession.SkillTypeChangeSpirit)
            {
                Enter(a.OffenseId, model.AttackActiveIndex(a, a.OffenseId, _active.GetValueOrDefault(a.OffenseId)?.Index ?? 0), nextDecision: true);
                continue;
            }
            if (a.SkillType == CombatSession.SkillTypeSkill && a.IsHurt && a.SkillId != 0 && a.OffenseId != a.DefenseId
                && _slots.TryGetValue((a.OffenseId, a.OffenseIndex), out var actor)
                && _slots.TryGetValue((a.DefenseId, a.DefenseIndex), out var target))
            {
                bool ppOnly = CombatModel.IsPpOnlySupplement(a);
                if (ppOnly && !LotusDrain(a, actor, target))
                {
                    if (a.Weather != 0) _weather = a.Weather;
                    continue;
                }
                // 20261126/103845 R77、78 连续空头。R80 目标回血且双方同步 PP，唯一对应触发分支。
                bool charmPaid = actor.Id == 3307 && a.SkillId == 3670 && !a.IsMiss
                    && frame.ReportCutoff?.UnreachedHead(order) != true
                    && _active.GetValueOrDefault(a.OffenseId) == actor && _active.GetValueOrDefault(a.DefenseId) == target
                    && a.AttackAffects.Any(f => f.Id == a.DefenseId && f.Index == target.Index
                        && f.HasHpReceipt() && f.HpVar.HpV > 0)
                    && a.AttackAffects.Any(f => f.Id == a.DefenseId && f.Index == target.Index && f.IsPp)
                    && a.AttackAffects.Any(f => f.Id == a.OffenseId && f.Index == actor.Index && f.IsPp);
                if (charmPaid) GrantCharm(actor, target);
                bool prior = charmPaid || carry(a, order);
                passive = prior;
                // 171636 R21、213215 R49：灯引重施后紧跟逆流旧段。同槽转盾和逐段回血
                // 能确认灯引本体，单有旧防控窗口不能把本次转盾当成续段。
                if (prior && actor.Id == 3139 && a.SkillId == 3183 && !a.IsMiss && a.MyProxy > 0
                    && BloodRules.HasAwakenedTalent(actor, 63) && !_actions.ContainsKey(actor)
                    && LampZeroReceipt(a, actor, target))
                    prior = false;
                // 20261124/105327 R5 首段无明细，R6–8 同轮另有主动招。
                // 空头只暂存配对，不公开记录、不计主动。后续必须有独立续段证据。
                if (actor.Id == 3307 && a.SkillId == 3670 && !a.IsMiss && !prior)
                {
                    bool another = _actions.TryGetValue(actor, out var chosen) && chosen != a.SkillId;
                    if (_records.TryGetValue(actor, out var pending) && pending.Start < _round && another)
                        prior = true;
                    else if (a.AttackAffects.Count == 0 && !another && !_records.ContainsKey(actor)
                        && _active.GetValueOrDefault(a.OffenseId) == actor && _active.GetValueOrDefault(a.DefenseId) == target)
                        _records[actor] = new(target, _round, 0, _round, Provisional: true);
                }
                bool execution = ppOnly || GuardFormulaObserver.Execution(a) || a.AttackAffects.Any(f => f.HasAllHp)
                    // 20261122/124931 R4 等 14 个天花头均无明细，不能扩大到其他空头。
                    || actor.Id == 2150 && a.SkillId == 1437 && a.AttackAffects.Count == 0 && a.MyImbuff == 0x8000
                    || a.SkillId == 2865 && prior && !a.AttackAffects.Any(f => f.IsPp);
                bool active = !prior && frame.ReportCutoff?.AllowsCast(order, a.OffenseId, a.OffenseIndex, a.SkillId) != false
                    && !(a.OffenseId == model.MyUin && model.ContinuationActions.ConfirmedOtherSkill(_round, a.OffenseIndex, a.SkillId));
                if (_extra is not null && execution && prior && !a.IsMiss && a.SkillId is (2933 or 3104 or 3473 or 3772 or 3820)
                    && frame.ReportCutoff?.UnreachedHead(order) != true
                    && _active.GetValueOrDefault(a.OffenseId) == actor && _active.GetValueOrDefault(a.DefenseId) == target
                    && (a.SkillId is 2933 or 3104 ? _used : _extra.Tails).Add((actor, a.SkillId)))
                    ObserveTail(a, actor, target);
                if (!charmPaid && execution && (active || prior && a.SkillId is (2041 or 2865 or 3670))
                    && _used.Add((actor, a.SkillId)))
                {
                    // 场下延迟结算不代表换回原宠，不能清掉新上场宠物的标记。
                    if (active)
                    {
                        Enter(a.OffenseId, a.OffenseIndex);
                        Enter(a.DefenseId, a.DefenseIndex);
                        if (_actions.TryAdd(actor, a.SkillId))
                        {
                            if (_palaceEnabled && !a.IsMiss) PalaceCast(actor, target, a, cat);
                            if (_extra is not null) ExtendedAction(a, actor, target);
                            ObserveResources(a, actor, target, cat);
                        }
                    }
                    Apply(a, actor, target, active);
                    if (active && _stars.GetValueOrDefault(actor) > _round)
                        Put(target, D.PigStar, "星星相随·全局。登场受1点固伤，被击败后清除。", 1);
                }
            }
            foreach (var f in a.AttackAffects)
                if (f.HasHpReceipt())
                {
                    if (_extra is not null && !f.IsPp && f.HpVar.HpV < 0 && f.Id != a.OffenseId
                        && _slots.TryGetValue((a.OffenseId, a.OffenseIndex), out var dealer)
                        && _slots.TryGetValue((f.Id, f.Index), out var receiver))
                        AttackDamage(dealer, receiver, f.HpVar, passive);
                    Damage(f.Id, f.Index, f.HpVar, f.IsPp);
                }
            if (_palaceEnabled && frame.ReportCutoff?.UnreachedHead(order) != true) PalaceAfter(a);
            if (a.Weather != 0) _weather = a.Weather;
        }
        // 复用播报的阵亡裁定，覆盖同帧归零后恢复和只有全队精力的场下阵亡。
        // 正常路径由 CombatRound 提供。独立观察时只为需要阵亡判定的标记补读。
        var cutoff = frame.ReportCutoff;
        if (cutoff is null && _published.Any(x => x.Item2 == D.PigStar || x.Item2 == D.MedeaBacklash || x.Item2 == D.DanceCover))
            cutoff = ContinuationCutoff.Read(model.State, frame, model);
        if (cutoff?.Defeats is { Count: > 0 } defeats)
            foreach (var death in defeats)
                if (_slots.TryGetValue((death.Uin, death.Index), out var fallen))
                {
                    Remove(fallen, D.PigStar);
                    if (_extra is not null) Defeated(fallen);
                }
        ResolveCharm(cat);
    }

    // 20261201/100702 R48：威力段没有扣血明细，但双方各有一块 PP，目标四格实降。
    // 只承认焚世自身的全栏删除回执，不改变通用 PP 补帧或其他技能的主动判定。
    private bool LotusDrain(AttackResInfo a, SpiritState actor, SpiritState target)
    {
        if (actor.Id != 2757 || a.SkillId != 2392 || a.IsMiss || _actions.ContainsKey(actor)
            || _active.GetValueOrDefault(a.OffenseId) != actor || _active.GetValueOrDefault(a.DefenseId) != target
            || a.AttackAffects.Count != 2 || !a.AttackAffects.Any(f => f.Id == a.OffenseId && f.Index == actor.Index))
            return false;
        var after = a.AttackAffects.FirstOrDefault(f => f.Id == a.DefenseId && f.Index == target.Index)?.PpVar;
        if (after is not { Length: 4 }) return false;
        int decreased = 0;
        for (int i = 0; i < 4; ++i)
        {
            if (target.KnownPpAt(i) is not byte before || after[i] > Math.Max(0, before - 1)) return false;
            if (before > 0) ++decreased;
        }
        return decreased >= 2; // 单格下降可能仅为对手自己的技能消耗。
    }

    private static bool LampZeroReceipt(AttackResInfo a, SpiritState source, SpiritState target)
    {
        int segments = a.AttackAffects.Count(f => f.Id == a.DefenseId && f.Index == target.Index
            && !f.IsPp && f.HpVar is { HitTimes: > 0, HpV: 0 });
        return segments is >= 1 and <= 3 && a.AttackAffects.Any(f => f.Id == a.OffenseId
            && f.Index == source.Index && !f.IsPp && f.HpVar.HitTimes > 0 && f.HpVar.HpV == segments * 50);
    }

    // 只处理本轮确认的首次主动头。续段仍由原来的分支处理。
    private void ObserveResources(AttackResInfo a, SpiritState source, SpiritState target, CombatCatalog? cat)
    {
        if (_boneFirst.Remove(source, out var pending) && pending.Actor == target
            && _active.GetValueOrDefault(a.DefenseId) == target)
            SetBone(target, Math.Min(5, pending.Layers + 1) - (pending.Spend ? 1 : 0));
        if (source.Id == 3181)
            ObserveBone(a, source, target);
        if (a.IsMiss) return;
        if (source.Id == 3320)
        {
            if (a.SkillId == 3707) Remove(source, D.Blade);
            if (a.SkillId == 3706)
            {
                // 20261211/225647 R22：同一头有+9、+120及对方+9。只读本槽独立提示。
                var hints = a.AttackAffects.Where(f => f.Id == a.OffenseId && f.Index == source.Index
                    && f.HasHpReceipt() && f.HpVar.HpV is >= 1 and <= 10).ToArray();
                if (hints.Length == 1)
                    Put(source, D.Blade, D.Blade.Description, hints[0].HpVar.HpV);
                else Remove(source, D.Blade);
            }
        }
        if (source.Id == 3139 && BloodRules.HasAwakenedTalent(source, 63)
            && a.AttackAffects.Any(f => f.Id == a.DefenseId && f.Index == target.Index
                && f.HasHpReceipt() && (f.HpVar.HpV < 0
                    // 20261219/185155 R10 逆流命中两段均为零，本段仍召唤三轮血月。
                    // 只认本次主动技能的召唤回执，不能读场上残留天气或场下波及。
                    // 222029 R51/52、171202 R41 对方精力变化为正，血月回执仍确认触发。
                    || f.HpVar.HitTimes > 0 && (f.HpVar.HpV == 0 || a.SkillId == 3182)
                        && a is { SkillId: 3181 or 3182, Weather: 13, SkillBgFlag: 3 })))
        {
            // 逆流只认主动首段。涟煞水刃的场下波及不能充当场上固定伤害。
            if (a.SkillId is 3181 or 3182) Stack(source, D.Tide, 5, D.Tide.Description);
            else if (a.SkillId == 3183) Remove(source, D.Tide);
        }
        else if (source.Id == 3139 && a.SkillId == 3183 && BloodRules.HasAwakenedTalent(source, 63))
        {
            // 20261218/210411 R16：三段均未扣精力，但施放者随即实收 150。
            // 只看目标本槽的零伤段和本槽每段 50 的回复，不推算护盾余额。
            if (LampZeroReceipt(a, source, target)) Remove(source, D.Tide);
        }
        if (source.Id != 3249 || !BloodRules.HasAwakenedTalent(source, 97)) return;
        // 消费在血脉重新赋予之前。仅看本次真实目标的强化变动，不读回合末快照倒推。
        if (a.SkillId == 3459 && a.AttackAffects.Any(f => f.Id == a.DefenseId
                && f.Index == target.Index && f.ProVars.Sp > 0))
            Remove(source, D.Thunder);
        if (a.SkillId == 3461 && a.AttackAffects.Any(f => f.Id == a.DefenseId
                && f.Index == target.Index && (f.ProVars.Pd < 0 || f.ProVars.Md < 0)))
            Remove(source, D.EarthFire);
        int? type = cat?.Skill(a.SkillId)?.DamageType;
        if (type is 1 or 3) Put(source, D.Thunder, D.Thunder.Description, 1);
        if (type is 2 or 3) Put(source, D.EarthFire, D.EarthFire.Description, 1);
    }

    private void ObserveBone(AttackResInfo a, SpiritState source, SpiritState target)
    {
        if (a.SkillId == 3292)
        {
            // 20261124/202932 R1 未命中但本槽回复323且全免，R2至R5回复75、60、45、30。
            if (a.IsMiss && !((a.MyImbuff == 8191 || (a.MyImbuff & 0x8000) != 0)
                && a.AttackAffects.Any(f => f.Id == a.OffenseId && f.Index == source.Index
                    && f.HasHpReceipt() && f.HpVar.HpV > 0))) return;
            SetBone(source, 5);
            _boneUntil[source] = _round + 6;
            return;
        }
        bool spending = _boneUntil.GetValueOrDefault(source) > _round;
        int n = Layers(source, D.Bone);
        if (!spending && a.SkillId != 3294) return;
        if (a.SkillId == 3294 && !a.IsMiss)
        {
            // 龙吟裂云先手加层后才消费。若对方还没有行动，不能据此断言对方一定出了技能。
            if (!_actions.ContainsKey(target) && n < 5)
            {
                if (n > 0 || !_incomplete && !_boneUnknown.Contains(source))
                    _boneFirst[target] = (source, n, spending);
                _boneUnknown.Add(source);
                Remove(source, D.Bone);
                return;
            }
        }
        if (!spending || n == 0) return;
        SetBone(source, n - 1);
    }

    private void SetBone(SpiritState source, int n)
    {
        _boneUnknown.Remove(source);
        if (n <= 0) Remove(source, D.Bone);
        else Put(source, D.Bone, D.Bone.Description, n);
    }

    private void Apply(AttackResInfo a, SpiritState source, SpiritState target, bool active)
    {
        if (a.IsMiss && a.SkillId is not (2041 or 2398 or 1771)) return;
        switch (source.Id, a.SkillId)
        {
            case (2396, 1771):
                Time(source, source, D.DuelTrap, 3);
                Time(source, target, D.DuelTrap, 3);
                break;
            case (2390, 1714):
                Time(source, target, D.DeathSeal, 2);
                break;
            case (2757, 2392):
                Stack(target, D.Lotus, 2, D.Lotus.Description, consume: true);
                break;
            case (2982, 1735):
                // 20261103/182622 R5。同一头的 PP 块可能属于另一只队友。
                // 按实际双攻/双防回执识别分支，不用面板 PP 减一猜测。
                source.NatureTeamReceipt = null;
                var allies = a.AttackAffects.Where(f => f.Id == a.OffenseId && f.Index != source.Index)
                    .GroupBy(f => f.Index).Where(g => _slots.ContainsKey((a.OffenseId, g.Key))).ToArray();
                bool attack = allies.Any(g => g.Any(f => f.ProVars.Pa > 0) && g.Any(f => f.ProVars.Ma > 0));
                bool defense = allies.Any(g => g.Any(f => f.ProVars.Pd > 0) && g.Any(f => f.ProVars.Md > 0));
                if (attack != defense)
                    source.NatureTeamReceipt = $"第{_round}回合已收到队友{(attack ? "双攻提升" : "双防提升")}。";
                break;
            case (2560, 2041):
                // 论坛的 50+5×层数为基础值。只列本次可配对的实收，不用受修正后的数值倒推层数。
                var loss = a.AttackAffects.Where(f => f.Id == a.DefenseId && f.Index == target.Index
                    && f.HpVar is { HitTimes: > 0, HpV: < 0 }).ToArray();
                var heal = a.AttackAffects.Where(f => f.Id == a.OffenseId && f.Index == source.Index
                    && f.HpVar is { HitTimes: > 0, HpV: > 0 }).ToArray();
                string paired = loss.Length == 1 && heal.Length == 1 && -loss[0].HpVar.HpV == heal[0].HpVar.HpV
                    ? $"\n第{_round}回合实扣与回复各{heal[0].HpVar.HpV}点。" : "";
                Stack(target, D.EarthBurst, 5, D.EarthBurst.Description + paired);
                break;
            case (3021, 2865):
                Stack(target, D.Dome, 8, D.Dome.Description);
                break;
            case (2456, 1842):
                Time(source, target, D.Gravel, 3);
                break;
            case (2528 or 2811, 1992):
                Stack(target, D.Hunt, 3, D.Hunt.Description, consume: true);
                break;
            case (3307, 3670):
                if (active)
                {
                    Forget(source);
                    _records[source] = new(target, _round, 0, _round);
                }
                else if (_records.TryGetValue(source, out var old) && old.Target == target)
                    _records[source] = old with { Segment = _round };
                break;
            case (2792, 2398) when _weather != 17:
                Put(target, D.Lost, "寒音萦绕·非迷雾。使用技能后使另一方混乱，后手回复精力变为等量伤害。换下解除。");
                break;
            case (3297, 2365) when !_hurt.Contains(source) && !target.TalentDisplayMarks.ContainsKey(D.Lost.Key):
                Put(target, D.Lost, "掠魂·出手前未受伤。使用技能后使另一方混乱，换下解除。");
                break;
            case (3116, 3111):
                Stack(target, D.Flame, 3, D.Flame.Description, consume: true);
                break;
            case (3044, 2919):
                _wings[source] = _round + 5;
                break;
            case (3053, 2951):
                // 烧伤失败须有单项免疫或全免下的双边结算。
                ObserveBurn(target, a);
                break;
            case (3276, 3591):
                Stack(target, D.Hook, 3, D.Hook.Description, consume: true);
                break;
            case (3237, 3437):
                // 20261202/154045 两次命中后仅见 141+28。重复施加保留存在性，不猜累计值。
                if (target.TalentDisplayMarks.ContainsKey(D.Sluggish.Key))
                    Put(target, D.Sluggish, D.Sluggish.Description);
                else Stack(target, D.Sluggish, 1, D.Sluggish.Description);
                break;
            case (3237, 3444):
                Remove(target, D.Sluggish);
                break;
            case (2445, 1819):
                Time(source, target, D.Root, 3);
                break;
            case (3190, 3313):
                _stars[source] = _round + 5;
                break;
            case (2309, 1569):
                Time(source, target, D.Gear, 4);
                break;
            case (2628, 2321):
                foreach (var (slot, pet) in _slots)
                    if (slot.Item1 == a.OffenseId) Time(source, pet, D.Dark, 6);
                break;
            case (3313, 3690):
                Put(source, D.Light, "辉光时域·下一只上场的队友若为光系或电系，获得最大精力25%的护盾。协律艾米获得500点。");
                break;
        }
    }

    private void ObserveBurn(SpiritState target, AttackResInfo action)
    {
        var effects = action.AttackAffects.Where(f => f.Id == action.DefenseId && f.Index == target.Index).ToArray();
        if (effects.Any(f => f.BuffVars.Any(b => b.Id == 3))) return;
        bool immune = effects.Any(f => f.ImmunityVars.Any(i => i.ImmunityType == 2 && i.TypeId == 3));
        // 20261130/195244 R3、R5 全免但没有单项免疫明细。先对双方结算，再打威力段。
        // 只认同一技能头的两个实际槽。伤害可能被修正或抵消，不能按相等或比例倒推层数。
        if (!immune && (action.OtherImbuff == 8191 || (action.OtherImbuff & 0x8000) != 0))
            immune = action.AttackAffects.Any(f => f.Id == action.OffenseId && f.Index == action.OffenseIndex
                    && f.HpVar is { HitTimes: > 0, HpV: < 0 })
                && effects.Any(f => f.HpVar is { HitTimes: > 0, HpV: <= 0 });
        if (immune)
            Stack(target, D.Bullet, 3, D.Bullet.Description);
    }

    private void ResolveCharm(CombatCatalog? cat)
    {
        foreach (var (source, record) in _records.ToArray())
        {
            if (record.Segment != _round || !_actions.TryGetValue(record.Target, out uint skill)) continue;
            if (record.Start == _round)
            {
                _records[source] = record with { Skill = skill };
                if (!record.Provisional && cat?.Skill(skill)?.Name is { Length: > 0 } name)
                    source.TalentDisplayMarks[RecordKey] = new(D.Charm.Key,
                        $"腐化蛊惑记录了对方第{record.Target.Index}只的【{name}】。续段中再次主动使用才触发。",
                        HoverOnly: true, Summary: "记录·" + name);
            }
            else if (record.Skill != 0 && record.Skill == skill)
                GrantCharm(source, record.Target);
        }
    }

    private void GrantCharm(SpiritState source, SpiritState target)
    {
        Put(target, D.Charm, "腐化蛊惑·非抵抗威力伤害改为抵抗，晨星状态与恶魔系互克优先。破魔明光威力伤害提升20%。换下解除。");
        Forget(source);
    }

    internal const string RecordKey = "forum/charm-record";
    private void Forget(SpiritState source)
    {
        _records.Remove(source);
        source.TalentDisplayMarks.Remove(RecordKey);
    }
}
