namespace Tianji.Core.Combat;

/// <summary>
/// 百分比回复效果的来源与时限。服务器仍独占总系数及HP结算；这里不相乘、不改HP、不制造技能头。
/// 完整来源及版本差异：healing-sources.json、pet-context/sources-3444.json（同证据目录）。
/// </summary>
public sealed class PercentageHealingMechanics(CombatModel model)
{
    public const string Prefix = "healing-rate/source/";
    private readonly record struct Pet(uint Uin, byte Index);
    private readonly record struct Head(Pet Source, uint Skill, byte Type, Pet Target);
    private sealed record Window(Pet Source, Pet Target, uint Skill, uint Start, uint End, bool Certain, string? Note);
    private sealed record Trap(Pet Source, Pet Target, uint Cast, bool Undisturbed);
    private readonly Dictionary<(Pet, Pet, uint, uint), Window> _windows = new();
    private readonly Dictionary<(Pet, Pet, uint), Trap> _traps = new();
    private readonly Dictionary<uint, byte> _field = new();
    private readonly RoundHealth<Pet> _health = new();
    private Dictionary<Pet, int> _hp => _health.Current;
    internal int? ObservedHp(uint uid, byte index) => _hp.TryGetValue(new(uid,index), out int hp) ? hp : null;
    private readonly Dictionary<Pet, byte[]> _pps = new();
    private readonly Dictionary<Pet, uint> _left = new();
    private readonly Dictionary<(uint Uin, byte From, uint To), uint> _swaps = new();
    private readonly HashSet<Head> _heads = new();
    private readonly Dictionary<uint, (Head Head, int Order)> _actors = new();
    private uint _round, _decision;
    private int _order;
    private bool _completeHistory;

    private bool Known(uint uid) => uid != 0 && (uid == model.MyUin || uid == model.RivalUin);
    private SpiritState? Find(Pet p) => !Known(p.Uin) ? null
        : BattleState.Find(p.Uin == model.MyUin ? model.MySpirits : model.RivalSpirits, p.Index);
    private IEnumerable<SpiritState> Pets() => model.MySpirits.Concat(model.RivalSpirits);
    private bool Present(Pet p) => Known(p.Uin) && _field.GetValueOrDefault(p.Uin) == p.Index && _hp.GetValueOrDefault(p) > 0;
    private static bool Actual(AttackResInfo a) => a.IsMiss || a.AttackAffects.Any(f => f.HasHpReceipt() || f.HasAllHp || f.BuffVars.Count > 0 || f.ImmunityVars.Count > 0
        || f.ProVars != new SpiritProps(0, 0, 0, 0, 0, 0, 0, 0));

    public void Reset()
    {
        ClearPublished(); _windows.Clear(); _traps.Clear(); _field.Clear(); _health.Reset(); _pps.Clear();
        _left.Clear(); _swaps.Clear(); _heads.Clear(); _actors.Clear(); _round = _decision = 0; _order = 0; _completeHistory = false;
    }
    public void Begin()
    {
        _field[model.MyUin] = (byte)model.MyActiveIndex; _field[model.RivalUin] = (byte)model.RivalActiveIndex;
        _completeHistory = model.Round == 0 && model.StartedAt != default;
        foreach (var (uid, team) in new[] { (model.MyUin, model.MySpirits), (model.RivalUin, model.RivalSpirits) })
            foreach (var sp in team)
            {
                var p = new Pet(uid, (byte)sp.Index); _hp[p] = sp.Hp;
                if (sp.PpKnown) _pps[p] = (byte[])sp.Pps.Clone();
            }
    }
    private void Enter(uint uid, byte next)
    {
        if (Find(new(uid, next)) is not { Id: > 0 }) return;
        byte old = _field.GetValueOrDefault(uid); if (old == next) return;
        var leaving = new Pet(uid, old); _field[uid] = next; _left[leaving] = Math.Max(_round, model.Round) + 1;
        foreach (var key in _windows.Keys.ToArray())
        {
            var w = _windows[key]; if (w.Source != leaving && w.Target != leaving) continue;
            if (ClearsOnSwitch(w.Skill) || w.Skill == 3070) _windows.Remove(key);
            else _windows[key] = w with { Certain = false, Note = "离场后的存续未确认" };
        }
        foreach (var key in _traps.Keys.ToArray())
            if (_traps[key].Source == leaving || _traps[key].Target == leaving)
                _traps[key] = _traps[key] with { Undisturbed = false };
    }
    private bool AcceptSwap(uint uid, byte from, uint next)
    {
        byte current = _field.GetValueOrDefault(uid);
        if (next is < 1 or > 6 || !Known(uid)) return false;
        if (BattleStateReceipts.StaleSwap(current, from, (int)next,
            _swaps.TryGetValue((uid, from, next), out uint until) && _round <= until)) return false;
        _swaps[(uid, from, next)] = Math.Max(_round, model.Round) + 1; return true;
    }
    private static bool ClearsOnSwitch(uint skill) => skill is 3466 or 3535;
    internal RecoverySource? ReadReduction(uint owner, int index, string key)
    {
        var target = new Pet(owner, (byte)index);
        uint now = Math.Max(_round, _decision);
        var best = _windows.Values.Where(w => w.Target == target && w.Certain && w.End > now
            && $"{Prefix}{w.Source.Uin}/{w.Source.Index}/{w.Skill}" == key).MaxBy(w => w.End);
        if (best == null || !Present(target)) return null;
        int rate = best.Skill switch
        {
            3070 => 10, 3370 => 20,
            2008 or 2152 or 3276 => -50, 2464 or 2502 => -35,
            2085 or 2411 or 2522 or 2664 or 2669 or 2840 or 2962 or 3898 => -30,
            3099 or 3466 => -25, 3535 or 3937 => -40, 3085 => -15, _ => -20,
        };
        return new(best.Source.Uin, best.Source.Index, best.Skill, best.End - now, percentDelta: rate);
    }
    public void OnReplace(ReplaceSpirit c)
    {
        if (_field.Count == 0) Begin();
        if ((_field.GetValueOrDefault(c.Id) == c.OldIndex || _field.GetValueOrDefault(c.Id) == c.NewIndex)
            && AcceptSwap(c.Id, c.OldIndex, c.NewIndex)) { Enter(c.Id, c.NewIndex); Publish(); }
    }
    public bool BeginDecision(uint round) { _decision = Math.Max(_decision, round); return Publish(); }
    private void Give(Pet source, Pet target, uint skill, uint length, bool certain, string? note = null)
    {
        if (!Present(source) || !Present(target)) return;
        // 补包不延期；重施规则未明确时不能把新候选覆盖旧确定窗口。
        var key = (source, target, skill, _round);
        if (_windows.TryGetValue(key, out var same) && same.Certain) return;
        bool SameSource(Window w) => w.Source == source && w.Target == target && w.Skill == skill && w.Start != _round;
        if (certain && skill == FlightDanceMechanics.Fire)
        {
            // 224708 R1–R5：每次实际主动都重置原目标的五轮减疗。
            foreach (var previous in _windows.Where(p => SameSource(p.Value)).Select(p => p.Key).ToArray())
                _windows.Remove(previous);
        }
        else if (_windows.Values.Any(w => w.End > _round && SameSource(w)))
        { certain = false; note = "再次施放的刷新规则未确认"; }
        _windows[key] = new(source, target, skill, _round, _round + length, certain, note);
    }
    private bool Spent(Pet p, AttackResInfo a)
    {
        if (Find(p) is not { } sp || !_pps.TryGetValue(p, out var before)) return false;
        int slot = Array.FindIndex(sp.SkillIds, id => id == a.SkillId);
        return slot >= 0 && slot < before.Length && a.AttackAffects.Any(f => f.Id == p.Uin && f.Index == p.Index
            && f.IsPp && f.PpVar.Length > slot && f.PpVar[slot] < before[slot]);
    }
    public void ObserveRound(FightResult frame, Func<AttackResInfo, int, bool>? isContinuation = null)
    {
        if (frame.Round < _round || frame.Round < model.Round) return;
        if (_field.Count == 0) Begin();
        _health.BeginPacket(frame.Round != _round);
        if (frame.Round != _round)
        {
            if (frame.Round != _round + 1)
            {
                _completeHistory = false;
                foreach (var key in _windows.Keys.ToArray()) _windows[key] = _windows[key] with { Certain = false, Note = "中间回合记录不完整" };
                foreach (var key in _traps.Keys.ToArray()) _traps[key] = _traps[key] with { Undisturbed = false };
            }
            _round = frame.Round; _heads.Clear(); _actors.Clear(); _order = 0;
        }
        int attackOrder = 0;
        foreach (var block in frame.Blocks)
        {
            if (block.Value is BuffAffect buff) { ApplyBuff(buff); continue; }
            if (block.Value is not AttackResInfo a) continue;
            attackOrder++;
            if (!Known(a.OffenseId)) continue;
            var source = new Pet(a.OffenseId, a.OffenseIndex); var target = new Pet(a.DefenseId, a.DefenseIndex);
            var head = new Head(source, a.SkillId, a.SkillType, target);
            bool actual = Actual(a), ppOnly = CombatModel.IsPpOnlySupplement(a), seen = !_heads.Add(head);
            bool carried = isContinuation?.Invoke(a, attackOrder) == true;
            bool spent = Spent(source, a);
            bool dueTrap = a.SkillId == 3898 && _round >= 2 && _traps.ContainsKey((source, target, _round - 2));
            // 同名头也可能是延迟结算；没有重新出招的PP证据时，不用它覆盖已知换宠。
            bool ambiguousTrap = dueTrap && !spent && a.OtherDetreat == 70
                && (_field.GetValueOrDefault(source.Uin) != source.Index || _field.GetValueOrDefault(target.Uin) != target.Index);
            if (a.SkillType == 2 && !AcceptSwap(a.OffenseId, a.OffenseIndex, a.SkillId)) continue;
            // 已确认续段的头保留原施放者和目标，不能把已换下的宠物改回场上。
            if (a.SkillType == 2 || a.SkillType == 1 && actual && !ppOnly && !carried && !ambiguousTrap)
                foreach (uint uid in new[] { model.MyUin, model.RivalUin })
                {
                    byte next = (byte)model.AttackActiveIndex(a, uid, _field.GetValueOrDefault(uid));
                    if (a.SkillType != 2 && seen && next != _field.GetValueOrDefault(uid)
                        && _left.TryGetValue(new(uid, next), out uint until) && _round <= until) continue;
                    Enter(uid, next);
                }
            bool primary = false;
            if (a.SkillType is >= 1 and <= 4 && !ppOnly && !carried && !ambiguousTrap && (a.SkillType is 2 or 3 or 4 || Present(source)))
            {
                if (!_actors.ContainsKey(source.Uin)) _actors[source.Uin] = (head, ++_order);
                primary = a.SkillType == 1 && _actors[source.Uin].Head == head;
            }
            if (actual && !ppOnly && primary && a.SkillId == 3370) Give(source, source, 3370, 5, true);
            if (actual && !ppOnly && primary && !a.IsMiss)
            {
                // 萌生枝的增疗属于自身的形态窗口，瘴满雾实际主动使用时互相覆盖。
                if (a.SkillId == 3070) Give(source, source, 3070, 5, true);
                if (a.SkillId == 3069)
                    foreach (var key in _windows.Where(w => w.Value.Source == source && w.Value.Skill == 3070).Select(w => w.Key).ToArray())
                        _windows.Remove(key);
            }
            if (actual && !ppOnly && Present(source) && Present(target))
            {
                // 安枕入梦、小型雷电的减疗附效必中，按主动先手开启当轮后手窗口。
                if (primary && (a.SkillId is 2956 or 3085) && _actors[source.Uin].Order == 1)
                    Give(source, target, a.SkillId, 1, true);
                // 安魂终曲与月影圣火仅威力伤害可闪避，减疗跟随实际主动结算。
                if (primary && (a.SkillId is 2008 or 2152))
                    Give(source, target, a.SkillId, a.SkillId == 2008 ? 3u : 5u, true);
                if (!a.IsMiss)
                {
                    if (primary && a.SkillId == 2085) Give(source, target, 2085, 2, true);
                    if (primary && a.SkillId == 2411 && _actors[source.Uin].Order == 1)
                        Give(source, target, 2411, 1, true);
                    // 天星闪耀完整解析第2条；负面免疫是独立条件，不能仅凭相同65%猜来源。
                    // 总回复系数可以叠加其他来源，仍只读服务器，不强制改成65。
                    if (primary && a.SkillId == 2502 && a.OtherImdebuff == 1) Give(source, target, 2502, 3, true);
                    // 狂怒撕咬第1条独立于暴晒是否召唤成功。
                    if (primary && a.SkillId == 2522) Give(source, target, 2522, 2, true);
                    // 这三招先手命中时减疗。火云满天第3条另明确任一方换下失效。
                    if (primary && (a.SkillId is 2840 or 2962 or 3535) && _actors[source.Uin].Order == 1)
                        Give(source, target, a.SkillId, a.SkillId == 2962 ? 3u : 2u, true);
                    // 这些招的减疗只作用于当轮后手；同名带出不重挂。
                    if (primary && (a.SkillId is 2464 or 2664 or 3276) && _actors[source.Uin].Order == 1)
                        Give(source, target, a.SkillId, 1, true);
                    if (primary && (a.SkillId is 2669 or 3099)) Give(source, target, a.SkillId, 3, true);
                    if (primary && a.SkillId == 3466) Give(source, target, 3466, 4, true);
                    if (primary && a.SkillId == 3955 && _actors.TryGetValue(target.Uin, out var foe)
                        && foe.Order < _actors[source.Uin].Order) Give(source, target, 3955, 5, true);
                    if (a.SkillId == 3470 && (primary || carried) && a.OtherDetreat == 80)
                        Give(source, target, 3470, 1, true);
                    if (primary && a.SkillId == 3937 && a.OtherDetreat == 60)
                        Give(source, target, 3937, 3, false, "旋舞条件及本次触发尚未独立确认");
                    if (a.SkillId == 3898)
                    {
                        var due = _traps.Values.Where(t => t.Source == source && t.Target == target && t.Cast + 2 == _round).ToArray();
                        if (due.Length > 0 && a.OtherDetreat == 70 && (a.SkillType == 5 || carried || !spent))
                            Give(source, target, 3898, 4, due.Any(t => t.Undisturbed) && (a.SkillType == 5 || carried),
                                a.SkillType == 1 && !carried ? "同名主动与延迟结算尚未区分"
                                    : due.Any(t => t.Undisturbed) ? null : "中间曾离场或缺回合，预约存续未确认");
                        if (primary && (due.Length == 0 || spent))
                            _traps.TryAdd((source, target, _round), new(source, target, _round, _completeHistory));
                    }
                }
            }
            foreach (var f in a.AttackAffects)
            {
                var p = new Pet(f.Id, f.Index);
                if (_health.TakeHit(a, p, f)) _hp[p] = f.HpVar.HpLeft;
                f.RecordPp(_pps, p);
                if (_health.TakeTeam(a, f)) for (int i = 0; i < 6; i++) _hp[new(f.Id, (byte)(i + 1))] = f.AllSpiritsHp[i];
            }
        }
        foreach (var key in _windows.Keys.ToArray())
        {
            var w = _windows[key];
            if (_hp.GetValueOrDefault(w.Source) <= 0 || _hp.GetValueOrDefault(w.Target) <= 0)
                _windows[key] = w with { Certain = false, Note = "阵亡后的存续未确认" };
        }
        foreach (var key in _traps.Where(p => p.Value.Cast + 2 < _round).Select(p => p.Key).ToArray()) _traps.Remove(key);
        if (frame.CombatResInfo is { Finished: not 0 }) { _windows.Clear(); _traps.Clear(); }
        Publish();
    }
    private void ApplyBuff(BuffAffect b)
    {
        var p = new Pet(b.Id, b.Index);
        if (_health.TakeBuff(p, b)) _hp[p] = b.HpVar.HpLeft;
        if (b.Other is { } other) ApplyBuff(other);
    }
    private void ClearPublished()
    {
        foreach (var sp in Pets())
            foreach (string key in sp.TalentDisplayMarks.Keys.Where(k => k.StartsWith(Prefix, StringComparison.Ordinal)).ToArray())
                sp.TalentDisplayMarks.Remove(key);
    }
    private bool Publish()
    {
        string State() => string.Join('|', Pets().SelectMany(s => s.TalentDisplayMarks.Where(p => p.Key.StartsWith(Prefix, StringComparison.Ordinal)))
            .Select(p => p.Key + p.Value.ToString()));
        string before = State(); uint now = Math.Max(_round, _decision); ClearPublished();
        foreach (var key in _windows.Where(p => p.Value.End <= now).Select(p => p.Key).ToArray()) _windows.Remove(key);
        foreach (var group in _windows.Values.GroupBy(w => (w.Source, w.Target, w.Skill)))
        {
            var w = group.Where(w => w.Certain).MaxBy(w => w.End) ?? group.MaxBy(w => w.End)!;
            if (!Present(w.Target) || Find(w.Target) is not { } sp) continue;
            string name = w.Skill switch
            {
                2008 => "安魂终曲", 2085 => "聚灵破", 2152 => "月影圣火", 2411 => "白景",
                2464 => "渴血指刃", 2502 => "天星闪耀", 2522 => "狂怒撕咬", 2664 => "横冲直撞",
                2669 => "雾镜白涛", 2840 => "行云流水", 2956 => "安枕入梦", 2962 => "以静制动",
                3070 => "萌生枝", 3085 => "小型雷电", 3099 => "神圣气泡", 3276 => "孤爪一闪", 3370 => "马踏飞燕",
                3466 => "偷云追猎", 3470 => "破空", 3535 => "火云满天", 3898 => "橙皮陷阱",
                3937 => "禁忌舞步", 3955 => "懒抱歪桃", _ => ""
            };
            string effect = w.Skill switch
            {
                2464 => "后手回复降低35%",
                2664 => "后手回复降低30%",
                2956 => "后手回复降低20%",
                3070 => "回复提升10%",
                3085 => "后手回复降低15%",
                3276 => "后手回复降低50%",
                3370 => "回复提升20%",
                _ => "回复降低" + (w.Skill switch
                {
                    2008 or 2152 => 50, 2502 => 35,
                    2085 or 2411 or 2522 or 2669 or 2840 or 2962 or 3898 => 30,
                    3099 or 3466 => 25, 3535 or 3937 => 40, _ => 20
                }) + "%"
            };
            string time = w.Certain ? $"剩余{w.End - now}回合" : $"期限候选{w.End - now}回合（{w.Note ?? "触发未确认"}）";
            string tip = $"{name}：{effect}；{time}";
            if (ClearsOnSwitch(w.Skill)) tip += "；任一方换下失效";
            if (w.Certain && group.Any(p => !p.Certain)) tip += "\n另有再次施放候选，当前仅列原已确认窗口";
            sp.TalentDisplayMarks[$"{Prefix}{w.Source.Uin}/{w.Source.Index}/{w.Skill}"] = new(HealingRateWindowMechanics.Key, tip,
                w.Certain ? (w.End - now).ToString() : "?");
        }
        return before != State();
    }
}
