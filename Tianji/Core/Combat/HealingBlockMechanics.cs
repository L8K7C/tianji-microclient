using System.Text.Json;

namespace Tianji.Core.Combat;

/// <summary>
/// 完全禁止回复精力的只读观察器。与百分比系数、定额减疗及无法行动的禁锢独立。
/// 来源/目标/期限分别记录；未证明的条件只显示问号，不修改真实HP、PP或服务端状态。
/// 完整父级条件与本机样本见 docs/evidence/healing-block-20261115/。
/// </summary>
public sealed class HealingBlockMechanics(CombatModel model)
{
    public const string Icon = "healing_block", Prefix = "healing-block/";
    private const uint QianLuHuiYing = 3674;
    private readonly record struct Pet(uint Uin, byte Index);
    private enum StateCertainty { No, Yes, Unknown }
    private enum Leave { Both, Opponent, Unspecified, Self }
    private sealed record Effect(Pet Source, Pet Target, Pet Opponent, uint Skill, uint End,
        Leave Clear, string Condition, bool Certain = true, bool HoverOnly = false);
    private sealed class Memory
    {
        public Pet Target;
        public int Hits, Attempts, PossibleAttempts;
        public readonly HashSet<int> Attributes = new();
    }
    private readonly Dictionary<string, Effect> _marks = new(StringComparer.Ordinal);
    private readonly Dictionary<Pet, int> _hp = new(), _shields = new(), _threads = new();
    private readonly RoundStatReceipts _stats = new();
    private readonly Dictionary<Pet, int[]> _stages = new();
    private readonly Dictionary<Pet, byte[]> _pps = new();
    private readonly Dictionary<Pet, uint> _crown = new(), _toxinWindow = new(), _performanceWindow = new();
    private readonly Dictionary<Pet, (uint Round, uint Skill)> _lastSkill = new();
    private readonly Dictionary<(Pet, uint), uint> _castStart = new();
    private readonly Dictionary<Pet, uint> _left = new(), _protection = new();
    private readonly Dictionary<Pet, Memory> _memory = new();
    private readonly Dictionary<Pet, StateCertainty> _pot = new(), _nextBlock = new();
    private readonly Dictionary<(Pet Source, Pet Target), int> _toxins = new(), _toxinAdded = new();
    private readonly HashSet<(Pet Source, Pet Target)> _webs = new();
    private readonly HashSet<Pet> _webSuccessors = new();
    private readonly HashSet<Pet> _threadGaps = new();
    private readonly HashSet<SpiritState> _silkCards = new();

    // 结网、耗丝禁疗和卡片必须读同一组状态。阵亡后可能晚一帧才收到换宠通知。
    private void ShowSilk(Pet p, PetMarkDefinition mark, int? count = null)
    {
        if (Find(p) is not { } pet) return;
        _silkCards.Add(pet);
        pet.TalentDisplayMarks[mark.Key] = mark.Create(mark.Description, mark.Name + count,
            count?.ToString(), mark.SelfResource ? MarkOrigin.Self : MarkOrigin.Enemy) with { ResourceLayers = count };
    }

    private void ResetSilk()
    {
        foreach (var p in _silkCards)
        {
            p.TalentDisplayMarks.Remove(PetMarkDefinition.SilkThread.Key);
            p.TalentDisplayMarks.Remove(PetMarkDefinition.SilkWeb.Key);
            p.TalentDisplayMarks.Remove(PetMarkDefinition.SilkSlow.Key);
        }
        _silkCards.Clear(); _webSuccessors.Clear(); _threadGaps.Clear();
        _threads.Clear(); _webs.Clear();
    }
    private readonly HashSet<Pet> _hurt = new(), _performing = new(), _performanceTriggered = new();
    private readonly Dictionary<Pet, uint> _green = new();
    private readonly Dictionary<uint, byte> _field = new();
    private readonly Dictionary<uint,int> _acted = new();
    private readonly Dictionary<uint,(Pet Pet,uint Skill,byte Type)> _primaryHeads = new();
    private readonly Dictionary<Pet, uint> _roundSkill = new();
    private readonly HashSet<Pet> _newPlunder = new();
    private readonly HashSet<string> _blocks = new(StringComparer.Ordinal), _deltas = new(StringComparer.Ordinal);
    private readonly HashSet<string> _toxinDeltas = new(StringComparer.Ordinal);
    private readonly HashSet<(Pet, uint)> _uses = new(), _attempts = new();
    private uint _round, _decision;
    private int _weather;
    private uint _weatherEnd;
    private CombatCatalog? _catalog;
    private bool _complete;

    private bool Known(uint u) => u != 0 && (u == model.MyUin || u == model.RivalUin);
    private uint Enemy(uint u) => u == model.MyUin ? model.RivalUin : u == model.RivalUin ? model.MyUin : 0;
    private IEnumerable<SpiritState> Team(uint u) => u == model.MyUin ? model.MySpirits : u == model.RivalUin ? model.RivalSpirits : Array.Empty<SpiritState>();
    private SpiritState? Find(Pet p) => Team(p.Uin).FirstOrDefault(s => s.Index == p.Index);
    private Pet Opponent(Pet p) => new(Enemy(p.Uin), _field.GetValueOrDefault(Enemy(p.Uin)));
    private bool Alive(Pet p) => Find(p) is { Id: > 0 } && _hp.GetValueOrDefault(p) > 0;
    private bool Retired(Pet p) => _left.TryGetValue(p, out uint until) && until >= _round && _field.GetValueOrDefault(p.Uin) != p.Index;
    private bool Power(uint skill) => _catalog?.Skill(skill) is { DamageType: 1 or 2, PowerValue: > 0 };
    private static bool RealHp(AttackAffect f) => f.HasHpReceipt();
    private static bool Execution(AttackResInfo a) => a.IsMiss || a.AttackAffects.Any(f => RealHp(f) || f.HasAllHp
        || f.BuffVars.Count > 0 || f.ImmunityVars.Count > 0 || f.ProVars != new SpiritProps(0, 0, 0, 0, 0, 0, 0, 0));

    public void Reset()
    {
        _stats.BeginPacket(true);
        ClearPublished(); _marks.Clear(); _hp.Clear(); _pps.Clear(); _stages.Clear(); _shields.Clear();
        ResetSilk(); _lastSkill.Clear(); _castStart.Clear(); _newPlunder.Clear(); _crown.Clear(); _toxinWindow.Clear(); _performanceWindow.Clear();
        _left.Clear(); _protection.Clear(); _memory.Clear(); _pot.Clear(); _nextBlock.Clear(); _toxins.Clear(); _toxinAdded.Clear();
        _hurt.Clear(); _performing.Clear(); _performanceTriggered.Clear(); _green.Clear(); _field.Clear();
        _acted.Clear(); _primaryHeads.Clear(); _roundSkill.Clear(); _blocks.Clear(); _deltas.Clear(); _toxinDeltas.Clear(); _uses.Clear(); _attempts.Clear();
        _round = _decision = 0; _catalog = null;
        _complete = model.StartedAt != default && model.Round == 0;
    }
    public void Begin()
    {
        _field[model.MyUin] = (byte)model.MyActiveIndex; _field[model.RivalUin] = (byte)model.RivalActiveIndex;
        Snapshot(); _weather = model.State.WeatherId; _weatherEnd = model.State.WeatherEndRound;
    }
    private void Snapshot()
    {
        foreach (uint uid in new[] { model.MyUin, model.RivalUin }) foreach (var s in Team(uid))
        {
            var p = new Pet(uid, (byte)s.Index); _hp[p] = s.Hp; _shields[p] = s.Shield;
            _stages[p] = (int[])s.Stages.Clone();
            // 之后只读服务端PP快照，不让本地乐观扣减/ACK覆盖本次观察前值。
            if (_round == 0 && !_pps.ContainsKey(p) && s.PpKnown) _pps[p] = (byte[])s.Pps.Clone();
        }
    }
    private void Enter(uint uid, byte index, bool explicitChange = false)
    {
        if (!Known(uid) || index is < 1 or > 6 || Find(new(uid, index)) is not { Id: > 0 }) return;
        byte old = _field.GetValueOrDefault(uid); if (old == index) return;
        var p = new Pet(uid, old); _left[p] = Math.Max(model.Round, _round) + 1;
        if (explicitChange) _left.Remove(new(uid, index));
        _field[uid] = index;
        LeaveField(p);
        if (_webSuccessors.Remove(p)) ShowSilk(new(uid, index), PetMarkDefinition.SilkSlow);
    }
    private void LeaveField(Pet p)
    {
        _shields[p] = 0;
        _threads.Remove(p); _pot.Remove(p); _nextBlock.Remove(p); _crown.Remove(p); _green.Remove(p);
        foreach (var k in _castStart.Keys.Where(k => k.Item1 == p).ToArray()) _castStart.Remove(k);
        _toxinWindow.Remove(p); _protection.Remove(p); _performanceWindow.Remove(p); _performing.Remove(p); _performanceTriggered.Remove(p);
        foreach (var k in _toxins.Keys.Where(k => k.Target == p).ToArray()) _toxins.Remove(k);
        if (_webs.RemoveWhere(w => w.Target == p) != 0) _webSuccessors.Add(p);
        _threadGaps.Remove(p);
        if (_silkCards.Count != 0 && Find(p) is { } departed)
        {
            departed.TalentDisplayMarks.Remove(PetMarkDefinition.SilkThread.Key);
            departed.TalentDisplayMarks.Remove(PetMarkDefinition.SilkWeb.Key);
            departed.TalentDisplayMarks.Remove(PetMarkDefinition.SilkSlow.Key);
        }
        foreach (var m in _memory.Values) if (m.Target == p) { m.Target = default; m.Hits = 0; }
        if (_memory.TryGetValue(p, out var own)) { own.Target = default; own.Hits = 0; }
        foreach (var k in _marks.Keys.ToArray())
        {
            var e = _marks[k];
            bool clear = e.Clear switch
            {
                Leave.Both => e.Source == p || e.Target == p || e.Opponent == p,
                Leave.Opponent => e.Opponent == p,
                Leave.Self => e.Source == p,
                _ => false,
            };
            if (clear) _marks.Remove(k);
            else if (e.Clear == Leave.Unspecified && (e.Source == p || e.Target == p)) _marks[k] = e with { Certain = false };
        }
    }
    public void OnReplace(ReplaceSpirit c)
    {
        if (_field.Count == 0) Begin(); Enter(c.Id, c.NewIndex, true); Publish();
    }
    public bool BeginDecision(uint round) { _decision = Math.Max(_decision, round); return Publish(); }

    internal bool ConfirmedBlock(uint owner, int index)
    {
        var target = new Pet(owner, (byte)index);
        uint now = Math.Max(_round, _decision);
        return Alive(target) && _marks.Values.Any(e => e.Target == target && e.Certain && (e.End == 0 || e.End > now));
    }

    internal RecoverySource? ReadReduction(string key)
    {
        if (!_marks.TryGetValue(key, out var e) || !e.Certain || !Alive(e.Target)) return null;
        uint now = Math.Max(_round, _decision);
        if (e.End > 0 && e.End <= now) return null;
        return new(e.Source.Uin, e.Source.Index, e.Skill, e.End > 0 ? e.End - now : null, cap: 0);
    }

    private void Give(Pet source, Pet target, uint skill, uint end, string condition,
        Leave leave = Leave.Unspecified, bool certain = true, bool hover = false, Pet anchor = default)
    {
        if (!Alive(target) || Retired(target)) return;
        string key = $"{Prefix}{source.Uin}/{source.Index}/{skill}/{target.Uin}/{target.Index}";
        // 补帧的不完整条件不能把同回合已确认效果降级。
        if (_marks.TryGetValue(key, out var old) && old.Certain && !certain && old.End == end) return;
        _marks[key] = new(source, target, anchor == default ? Opponent(source) : anchor, skill, end, leave, condition, certain, hover);
    }
    private void Both(Pet source, Pet target, uint skill, uint end, string condition, Leave leave = Leave.Both, bool certain = true)
    {
        Give(source, target, skill, end, condition, leave, certain, anchor: target);
        Give(source, source, skill, end, condition, leave, certain, anchor: target);
    }
    private StateCertainty StatusApplied(AttackResInfo a, Pet target, byte status)
    {
        var affects = a.AttackAffects.Where(f => f.Id == target.Uin && f.Index == target.Index).ToArray();
        if (affects.Any(f => f.BuffVars.Any(b => b.Id == status && b.BuffType == 1))) return StateCertainty.Yes;
        if (affects.Any(f => f.ImmunityVars.Any(i => i.ImmunityType == 2 && i.TypeId == status))) return StateCertainty.No;
        // 214558：凋零术的原目标全免（或单项剧毒免疫）可只出现在同一攻击头。
        if (a.SkillId == 3600 && a.DefenseId == target.Uin && a.DefenseIndex == target.Index
            && (a.OtherImbuff & (0x8000 | (1 << (status - 1)))) != 0) return StateCertainty.No;
        return StateCertainty.Unknown;
    }
    private int? AfterPp(Pet source, AttackResInfo a)
    {
        if (Find(source) is not { } sp) return null;
        int slot = Array.IndexOf(sp.SkillIds, (ushort)a.SkillId); if (slot < 0) return null;
        var pp = a.AttackAffects.LastOrDefault(f => f.Id == source.Uin && f.Index == source.Index && f.IsPp)?.PpVar;
        return pp is { Length: >= 4 } && (_pps.ContainsKey(source) || pp.Any(n => n > 0)) ? pp[slot] : null;
    }
    private StateCertainty AxeCondition(Pet s, Pet t, AttackResInfo a)
    {
        if (Find(t) is not { MaxHp: > 0 } target) return StateCertainty.Unknown;
        int mine = _hp.GetValueOrDefault(s), other = _hp.GetValueOrDefault(t);
        StateCertainty condition = StateCertainty.Unknown;
        foreach (var f in a.AttackAffects)
        {
            if (!RealHp(f)) continue;
            if (f.Id == s.Uin && f.Index == s.Index) mine = f.HpVar.HpLeft;
            if (f.Id == t.Uin && f.Index == t.Index)
            {
                other = f.HpVar.HpLeft;
                // 读取最后一段对目标造成伤害后的值，不能拿后续血脉回血反推固伤时点。
                if (f.HpVar.HpV < 0) condition = mine > other && other * 5 < target.MaxHp * 3 ? StateCertainty.Yes : StateCertainty.No;
            }
        }
        return condition;
    }
    private StateCertainty ClawCondition(Pet source, AttackResInfo a)
    {
        if (Find(source) is not { MaxHp: > 0 } sp) return StateCertainty.Unknown;
        if (_hp.GetValueOrDefault(source) * 2 > sp.MaxHp) return StateCertainty.No;
        var bench = Team(source.Uin).Where(s => s.Index != source.Index && s.Id > 0 && _hp.GetValueOrDefault(new(source.Uin, (byte)s.Index)) > 0).ToArray();
        if (bench.Any(s => _pps.TryGetValue(new(source.Uin, (byte)s.Index), out var pp) && pp.All(n => n == 0))) return StateCertainty.Yes;
        // 本技能把零PP队友置0是可归属的支路证据，不能把普通溅射击杀当成它。
        if (bench.Any(s => a.AttackAffects.Any(f => f.Id == source.Uin && f.HasAllHp && f.AllSpiritsHp.Count >= s.Index
            && f.AllSpiritsHp[s.Index - 1] == 0) && _pps.ContainsKey(new(source.Uin, (byte)s.Index)))) return StateCertainty.Unknown;
        return bench.Any(s => !_pps.ContainsKey(new(source.Uin, (byte)s.Index))) ? StateCertainty.Unknown : StateCertainty.No;
    }

    public void ObserveRound(FightResult result, CombatCatalog? cat, Action<string>? trace = null,
        Func<AttackResInfo,int,bool>? isContinuation = null)
    {
        if (result.Round < _round || result.Round < model.Round) return;
        if (_field.Count == 0) Begin(); _catalog = cat ?? _catalog;
        _stats.BeginPacket(_round != result.Round);
        if (_round != result.Round)
        {
            if (result.Round > _round + 1)
            {
                ResetSilk();
                foreach (var (uid, index) in _field)
                    if (Find(new(uid, index))?.Id == 3323) _threadGaps.Add(new(uid, index));
            }
            foreach (var p in _roundSkill) _lastSkill[p.Key] = (_round, p.Value);
            _round = result.Round; _blocks.Clear(); _deltas.Clear(); _toxinDeltas.Clear(); _uses.Clear(); _attempts.Clear(); _acted.Clear(); _primaryHeads.Clear(); _roundSkill.Clear();
            _hurt.Clear(); _toxinAdded.Clear(); Snapshot(); _weather = model.State.WeatherId; _weatherEnd = model.State.WeatherEndRound;
        }
        int order=0;
        foreach (var block in result.Blocks)
        {
            if (block.Value is BuffAffect buff) { Buff(buff); continue; }
            if (block.Value is not AttackResInfo a)continue;
            order++;
            if(!Known(a.OffenseId))continue;
            var source = new Pet(a.OffenseId, a.OffenseIndex);
            bool swapping = a.IsSwapHead() && Find(new(a.OffenseId,(byte)a.SkillId)) is { Id: > 0 };
            if (Retired(source)&&!swapping) continue;
            if (!_blocks.Add(JsonSerializer.Serialize(a)))
            {
                foreach (var f in a.AttackAffects)
                    if (Known(f.Id)) ObserveStats(a, f, new(f.Id, f.Index));
                continue;
            }
            // 千露绘影的曙光和护盾可只出现在技能头，结算明细为空或只有PP。
            bool qianLuEffect = a.SkillType == 1 && a.SkillId == QianLuHuiYing && !a.IsMiss
                && (a is { Weather: 22, SkillBgFlag: > 0 } || a.MyProxy > _shields.GetValueOrDefault(source));
            bool executed = Execution(a) || qianLuEffect;
            bool ppOnly = !qianLuEffect && CombatModel.IsPpOnlySupplement(a);
            bool formal=a.SkillType is >=1 and <=4&&!ppOnly&&!(isContinuation?.Invoke(a,order)??false);
            if(formal||a.SkillType is 1 or 5&&executed&&!ppOnly)_acted.TryAdd(source.Uin,_acted.Count+1);
            if(formal&&(executed||a.SkillType is >=2 and <=4))_primaryHeads.TryAdd(source.Uin,(source,a.SkillId,a.SkillType));
            if (swapping) { Enter(source.Uin, (byte)a.SkillId, true); Apply(a, source, swapping:true); continue; }
            if (formal)
            {
                Enter(source.Uin, source.Index);
                if (a.DefenseId == Enemy(source.Uin) && !Retired(new(a.DefenseId, a.DefenseIndex))) Enter(a.DefenseId, a.DefenseIndex);
            }
            var target = Opponent(source);
            bool first = _acted.TryGetValue(source.Uin,out int ownOrder)
                && (!_acted.TryGetValue(target.Uin,out int otherOrder)||ownOrder<otherOrder);
            bool primary = formal && a.SkillType==1 && _primaryHeads.GetValueOrDefault(source.Uin)==(source,a.SkillId,a.SkillType);
            if (primary) _roundSkill[source] = a.SkillId;
            // 对手主动头迟到到另一补包时，仍要兑现/否决先前设伏的条件候选。
            if (formal)
            {
                foreach (var k in _marks.Where(x => x.Value.Skill == 3243 && x.Value.Target.Uin == source.Uin && x.Value.End == _round + 1 && !x.Value.Certain).Select(x => x.Key).ToArray())
                {
                    if (a.SkillType == 1 && Power(a.SkillId)) _marks[k] = _marks[k] with { Certain = true };
                    else _marks.Remove(k);
                }
            }
            bool fresh = executed && a.SkillType is 1 or 5 && _uses.Add((source, a.SkillId));
            if (_field.GetValueOrDefault(source.Uin) == source.Index && Alive(source) && executed && a.SkillType is 1 or 5)
            {
                _newPlunder.Remove(source);
                if (fresh) TrackMemory(source, target, a);
                Trigger(source, target, a, first, primary, fresh, result);
            }
            Apply(a, source);
            if (a.Weather != 0) { _weather = a.Weather; _weatherEnd = _round + a.SkillBgFlag; }
        }
        // 同一结算中先降0再复活不等于真正退场；只在完整结算最终HP为0时清生命周期。
        foreach (var p in _hp.Where(x => x.Value == 0).Select(x => x.Key).ToArray()) ConfirmDeath(p);
        Publish(); trace?.Invoke($"healing-block round={_round} marks={_marks.Count}");
    }
    private void Trigger(Pet s, Pet t, AttackResInfo a, bool first, bool primary, bool fresh, FightResult result)
    {
        if (a.IsMiss)
        {
            // “下次威力技能”消费使用次数；不能把一次失手留到更晚的命中再触发。
            if (fresh && Power(a.SkillId)) _nextBlock.Remove(s);
            return;
        }
        uint skill = a.SkillId;
        // 这些效果只限制当前回合的后手；主动/带出重复头不延长。首段技能不从后续type5复制效果。
        bool initial = Initial(s, a, primary, fresh);
        bool firstOnly = skill is 2431 or 2997 or 3226 or 3419;
        if (first && (!firstOnly || initial) && skill is 2035 or 2413 or 2431 or 2537 or 2997 or 3226 or 3759)
            Give(s, t, skill, _round + 1, firstOnly ? "首回合先手，禁止对手当回合后手回复精力" : "先手，禁止对手当回合后手回复精力");
        if (skill == QianLuHuiYing && primary && fresh && first)
            Give(s, t, skill, _round + 1, "先手使用千露绘影，禁止对手当回合后手回复精力", Leave.Both);
        if (skill == 3419 && initial && first && _weather is not(0 or 21 or 100) && _weatherEnd > _round)
            Give(s, t, skill, _round + 1, "首段先手且场上有天气/环境");
        if (skill == 3243 && first)
        {
            var enemy = result.Blocks.Select(b => b.Value).OfType<AttackResInfo>().FirstOrDefault(x => x.OffenseId == t.Uin && x.SkillType is >= 1 and <= 4 && !CombatModel.IsPpOnlySupplement(x));
            if (enemy is { SkillType: 1 } && Power(enemy.SkillId)) Give(s, t, skill, _round + 1, "先手且对手本回合主动使用威力技能");
            else if (enemy is null) Give(s, t, skill, _round + 1, "需先手且对手本回合主动使用威力技能", certain: false);
        }
        if (skill == 2971 && first && _lastSkill.TryGetValue(s, out var previous) && previous.Round + 1 == _round && Power(previous.Skill)) Give(s, t, skill, _round + 1, "先手且自身上回合使用威力技能");
        if (skill == 3600 && initial || skill == 3131)
        {
            byte status = skill == 3600 ? (byte)6 : (byte)3;
            var applied = StatusApplied(a, t, status);
            if (applied != StateCertainty.No) Give(s, t, skill, _round + (skill == 3600 ? 2u : 1u),
                skill == 3600 ? "本次成功施加剧毒；任一方换下失效" : "本次成功烧伤；任一方换下失效", Leave.Both, applied == StateCertainty.Yes);
            else foreach (var k in _marks.Where(x => x.Value.Source == s && x.Value.Target == t && x.Value.Skill == skill && !x.Value.Certain).Select(x => x.Key).ToArray()) _marks.Remove(k);
        }
        if (skill == 3279)
        {
            var condition = ClawCondition(s, a);
            // 野怪/NPC是否Boss并无独立可靠字段；不能把所有PVE都说成非Boss。
            bool player = model.CombatType is 3 or 17 or 21;
            if (condition != StateCertainty.No) Both(s, t, skill, 0, "自身精力≤半血且有零PP存活场下队友；双方禁疗（对Boss无效），至该对手换下", Leave.Opponent, condition == StateCertainty.Yes && player);
        }
        if (skill == 2435 && fresh) Expel(s, t, a);
        if (skill == 2604 && _shields.GetValueOrDefault(s) > 0) Both(s, t, skill, _round + 1, "自身有护盾，双方当回合精力回复无效");
        if (skill == 2631 && AxeCondition(s, t, a) is var axe && axe != StateCertainty.No)
            Both(s, t, skill, 0, "固伤结算后自身精力高于对手，且对手低于60%；任一方换下/阵亡清除", certain: axe == StateCertainty.Yes);
        if (skill == 2839 && primary) Give(s, s, skill, _round + 7, "心如止水回合内自身精力回复无效", Leave.Self);
        if (skill == 3029 && primary) _crown[s] = _round + 5;
        if (primary && skill != 3029 && !Power(skill) && _crown.GetValueOrDefault(s) > _round && first)
        {
            int? pp = AfterPp(s, a);
            if (pp is null || pp >= 7) Give(s, t, 3029, _round + 1, "荣光加冕内主动使用其他变化技能，结算后该技能PP≥7", certain: pp.HasValue);
        }
        if (skill == 3922 && _hurt.Contains(s)) Give(s, t, skill, _round + 1, "命中且出手前已受伤，目标1回合无法回复精力");
        if (fresh && skill == 3715 && !_threadGaps.Contains(s))
        {
            int threads = Math.Min(3, _threads.GetValueOrDefault(s) + 1);
            if (threads == 3 && !_webs.Any(w => w.Target == t))
            {
                _webs.Add((s, t)); threads = 0;
                ShowSilk(t, PetMarkDefinition.SilkWeb);
            }
            _threads[s] = threads;
            if (threads > 0) ShowSilk(s, PetMarkDefinition.SilkThread, threads);
            else Find(s)?.TalentDisplayMarks.Remove(PetMarkDefinition.SilkThread.Key);
        }
        if (fresh && skill == 3722 && _webs.Any(w => w.Target == t) && _threads.GetValueOrDefault(s) == 3)
        {
            _threads[s] = 0; Find(s)?.TalentDisplayMarks.Remove(PetMarkDefinition.SilkThread.Key);
            Give(s, t, skill, _round + 2, "目标带蛛网且本次消耗3层蛛丝，禁疗2回合");
        }
        if (fresh && skill == 3722 && Find(s) is { MaxHp: > 0 } own && _hp.GetValueOrDefault(s) * 2 <= own.MaxHp)
        {
            _webs.RemoveWhere(w => w.Target == t);
            Find(t)?.TalentDisplayMarks.Remove(PetMarkDefinition.SilkWeb.Key);
            Find(t)?.TalentDisplayMarks.Remove(PetMarkDefinition.SilkSlow.Key);
        }
        if (skill == 3823 && primary) _pot[s] = _stages.TryGetValue(s, out var stages) ? stages.Any(n => n < 0) ? StateCertainty.Yes : _pot.GetValueOrDefault(s, StateCertainty.No) : StateCertainty.Unknown;
        if (skill == 3824 && fresh && _pot.GetValueOrDefault(s, _complete ? StateCertainty.No : StateCertainty.Unknown) is var pot && pot != StateCertainty.No) _nextBlock[s] = pot;
        else if (fresh && Power(skill) && _nextBlock.Remove(s, out var pending) && first) Give(s, t, 3824, _round + 1, "踏罡步斗持壶天法宝后，下一次威力技能先手禁疗", certain: pending == StateCertainty.Yes);
        if (skill == 3860 && fresh)
        {
            if (initial && (_catalog?.Weather(_weather)?.Tooltip.Contains("暴晒", StringComparison.Ordinal) != true || _weatherEnd <= _round)) _green[s] = _round + 1;
            else if (!initial && _green.GetValueOrDefault(s) == _round && a.AttackAffects.Any(f => f.Id == t.Uin && f.Index == t.Index && RealHp(f) && f.HpVar.HpV > 0))
                Give(s, t, skill, _round + 1, "非暴晒的额外回合，目标精力回到记录值且表现为回复");
        }
        if (skill == 3863 && primary) _toxinWindow[s] = _round + 6;
        if (skill == 3864 && primary) _protection[s] = _round;
        if (skill == 3865 && a.SkillType == 5 && fresh && _left.Any(p => p.Key.Uin == t.Uin && p.Value == _round + 1 && _hp.GetValueOrDefault(p.Key) > 0)) AddToxin(s, t, 4); // 总量仍服从每回合最多3层；原文4层冲突留证据。
        if (skill == 3754 && primary) { _performanceWindow[s] = _round + 6; _performanceTriggered.Remove(s); }
        if (skill == 3756 && primary && _performing.Contains(s) && _hp.GetValueOrDefault(s) <= 200)
        { _performing.Remove(s); Remove(s, 3754); }
    }
    private bool Initial(Pet s, AttackResInfo a, bool primary, bool fresh)
    {
        if (a.SkillType != 1) return false;
        if (a.SkillId is not (2431 or 2997 or 3226 or 3419 or 3600 or 3860)) return true;
        var key = (s, a.SkillId);
        if (_castStart.GetValueOrDefault(key) == _round) return true;
        if (!primary || !fresh) return false;
        bool spent = false;
        if (Find(s) is { } sp && _pps.TryGetValue(s, out var before))
        {
            int slot = Array.IndexOf(sp.SkillIds, (ushort)a.SkillId);
            spent = slot >= 0 && AfterPp(s, a) is int after && after < before[slot];
        }
        // 黏黏可按抵抗及出招前多次大伤叠加额外段；不能两轮后把旧type1续段误认新首段。
        // 未有本机主威力段布局证据，不借固伤继承的相克码猜总长；重开须独立扣PP证据。
        if(a.SkillId==3419&&_castStart.ContainsKey(key)&&!spent)return false;
        uint window = a.SkillId is 3600 or 3860 ? 2u : 3u;
        if (_castStart.TryGetValue(key, out uint start) && _round < start + window && !spent) return false;
        _castStart[key] = _round; return true;
    }
    private void TrackMemory(Pet s, Pet t, AttackResInfo a)
    {
        if (BloodRules.TalentOf(Find(s)) != BloodRules.TalentShiYuan || Find(s) is { TalentId: 24, TalentLevel: 0 } || !Power(a.SkillId)) return;
        if (!_memory.TryGetValue(s, out var m)) _memory[s] = m = new();
        if (m.Target != t) { m.Target = t; m.Hits = 0; }
        if (++m.Hits >= 3)
        {
            m.Hits = 0;
            foreach (int attr in _catalog?.Spirit(Find(t)?.Id ?? 0)?.Features ?? Array.Empty<int>()) if (attr > 0 && m.Attributes.Add(attr)) _newPlunder.Add(s);
        }
    }
    private void Expel(Pet s, Pet t, AttackResInfo a)
    {
        if (!_memory.TryGetValue(s, out var m) || m.Attempts >= 2) return;
        int[] attrs = _catalog?.Spirit(Find(t)?.Id ?? 0)?.Features.Where(n => n > 0).ToArray() ?? Array.Empty<int>();
        if (attrs.Length == 0 || !attrs.All(m.Attributes.Contains)) return;
        if (!_attempts.Add((s, 2435))) return;
        bool certain = Find(s) is { TalentId: 24, TalentLevel: > 0 } && !_newPlunder.Contains(s) && m.Attempts + m.PossibleAttempts < 2;
        if (certain) m.Attempts++; else m.PossibleAttempts++;
        if (a.OtherImexpel != 0) Give(s, t, 2435, _round + 2, "主副属性均已被噬元械龙掠夺且免疫驱逐；全局前两次驱逐分支（本次刚掠夺或此前分支次数不明时仅候选）", certain: certain);
    }
    private void AddToxin(Pet s, Pet t, int amount)
    {
        if (!Alive(t)) return;
        var k = (s, t); int used = _toxinAdded.GetValueOrDefault(k), add = Math.Min(amount, 3 - used);
        _toxinAdded[k] = used + add; _toxins[k] = Math.Min(12, _toxins.GetValueOrDefault(k) + add);
    }
    internal int? ObservedShield(uint uid, byte index) =>
        _shields.TryGetValue(new(uid,index), out int shield) ? shield : null;

    private void ObserveStats(AttackResInfo a, AttackAffect f, Pet p)
    {
        _stats.RecordPp(a, f, _pps, p, requirePriorForZero:true);
        if (_stages.TryGetValue(p, out var st) && _stats.Take(a,f))
            BattleStateReceipts.ApplyStages(st, f.ProVars);
    }

    private void Apply(AttackResInfo a, Pet source, bool swapping=false)
    {
        var occurs = new Dictionary<string, int>(StringComparer.Ordinal);
        var immunityOccurs = new Dictionary<string,int>(StringComparer.Ordinal);
        var damageOccurs = new Dictionary<string,int>(StringComparer.Ordinal);
        foreach (var f in a.AttackAffects)
        {
            var immunePet=new Pet(f.Id,f.Index);
            if(RealHp(f)&&f.HpVar.HpV<0)
            {
                string damageSig="damage/"+JsonSerializer.Serialize(new{a.OffenseId,a.OffenseIndex,a.SkillId,f.Id,f.Index,f.HpVar});
                int damageOccurrence=damageOccurs.GetValueOrDefault(damageSig);damageOccurs[damageSig]=damageOccurrence+1;
                if(_toxinDeltas.Add(damageSig+"/"+damageOccurrence)&&_toxinWindow.GetValueOrDefault(immunePet)>_round)
                    AddToxin(immunePet,Opponent(immunePet),1);
            }
            if(source.Uin==Enemy(immunePet.Uin)&&_protection.GetValueOrDefault(immunePet)==_round)
                foreach(var immunity in f.ImmunityVars.Where(i=>i.ImmunityType==2&&i.TypeId is >=1 and <=13))
                {
                    // 免疫是独立事件；补回同一异常记录时PP或HP字段变更不代表再次免疫。
                    string immuneSig=JsonSerializer.Serialize(new{a.OffenseId,a.OffenseIndex,a.SkillId,f.Id,f.Index,immunity});
                    int immuneOccurrence=immunityOccurs.GetValueOrDefault(immuneSig);immunityOccurs[immuneSig]=immuneOccurrence+1;
                    if(_toxinDeltas.Add(immuneSig+"/"+immuneOccurrence))AddToxin(immunePet,source,2);
                }
            string sig = JsonSerializer.Serialize(new { a.OffenseId, a.OffenseIndex, a.SkillId, Affect = f });
            int occurrence = occurs.GetValueOrDefault(sig); occurs[sig] = occurrence + 1;
            var p = new Pet(f.Id, f.Index); if (!Known(p.Uin)) continue;
            ObserveStats(a, f, p);
            if (!_deltas.Add(sig + "/" + occurrence)) continue;
            if (RealHp(f))
            {
                if (f.HpVar.HpV < 0)
                {
                    _hurt.Add(p);
                    // 毒素伤害计数在独立去重通道完成；不受PP补包影响，也不把HitTimes当独立触发次数。
                }
                SetHp(p, f.HpVar.HpLeft);
            }
            if (f.HasAllHp) for (int i = 0; i < Math.Min(6, f.AllSpiritsHp.Count); i++) SetHp(new(f.Id, (byte)(i + 1)), f.AllSpiritsHp[i]);
        }
        if (a.FieldShield(true, swapping) is ushort ownShield) ObserveShield(source,ownShield);
        ObserveShield(Opponent(source),a.OtherProxy);
        void ObserveShield(Pet p, int shield)
        {
            if (_performanceWindow.GetValueOrDefault(p) > _round && !_performanceTriggered.Contains(p) && _shields.GetValueOrDefault(p) > 0 && shield == 0)
            { _performanceTriggered.Add(p); _performing.Add(p); }
            _shields[p] = shield;
        }
    }
    private void Buff(BuffAffect b)
    {
        if (_deltas.Add("buff/" + JsonSerializer.Serialize(b)) && (b.HasHpReceipt()))
        {
            var p = new Pet(b.Id, b.Index);
            if (b.HpVar.HpV < 0)
            { _hurt.Add(p); if (_toxinWindow.GetValueOrDefault(p) > _round) AddToxin(p, Opponent(p), 1); }
            SetHp(p, b.HpVar.HpLeft);
        }
        if (b.Other is { } other) Buff(other);
    }
    private void SetHp(Pet p, int hp)
    {
        _hp[p] = hp;
    }
    private void ConfirmDeath(Pet p)
    {
        LeaveField(p);
        foreach (var k in _marks.Where(x => x.Value.Target == p || x.Value.Source == p && x.Value.Clear != Leave.Opponent).Select(x => x.Key).ToArray()) _marks.Remove(k);
    }
    private void Remove(Pet source, uint skill)
    { foreach (var k in _marks.Where(x => x.Value.Source == source && x.Value.Skill == skill).Select(x => x.Key).ToArray()) _marks.Remove(k); }
    private void ClearPublished()
    {
        foreach (var s in model.MySpirits.Concat(model.RivalSpirits)) foreach (var k in s.TalentDisplayMarks.Keys.Where(k => k.StartsWith(Prefix, StringComparison.Ordinal)).ToArray()) s.TalentDisplayMarks.Remove(k);
    }
    private bool Publish()
    {
        uint now = Math.Max(_round, _decision);
        foreach (var k in _marks.Where(x => x.Value.End > 0 && x.Value.End <= now).Select(x => x.Key).ToArray()) _marks.Remove(k);
        foreach (var k in _marks.Where(x => x.Value.Skill is 3754 or 3863).Select(x => x.Key).ToArray()) _marks.Remove(k);
        foreach (var ((s, t), n) in _toxins) if (n >= 12 && _toxinWindow.GetValueOrDefault(s) > now && Alive(s) && _field.GetValueOrDefault(s.Uin) == s.Index)
            Give(s, t, 3863, _toxinWindow[s], "重溟掠影回合内，当前对手毒素已达12层；对手换下清除", Leave.Opponent);
        // 6回合只界定首次失盾触发窗口。原文明示演奏由换下/五谷退出，不能凭窗口到期另造退出条件。
        foreach (var s in _performing) Give(s, s, 3754, 0, "鸣音瑞禾护盾首次消失后进入演奏，五谷协奏满足条件或自身换下退出", Leave.Self);
        string Before() => string.Join('|', model.MySpirits.Concat(model.RivalSpirits).SelectMany(s => s.TalentDisplayMarks.Where(x => x.Key.StartsWith(Prefix, StringComparison.Ordinal))).Select(x => x.Value.ToString()));
        string before = Before(); ClearPublished();
        foreach (var (k, e) in _marks)
        {
            if (!Alive(e.Target) || Find(e.Target) is not { } sp) continue;
            string duration = e.End > 0 ? $"剩余{e.End - now}回合（含生效当回合）" : e.Clear == Leave.Opponent ? "至施加时的对手换下" : e.Clear == Leave.Self ? "至自身换下或满足技能退出条件" : "至任一方换下/阵亡";
            string name = _catalog?.Skill(e.Skill)?.Name ?? e.Skill.ToString();
            string owner = (e.Source.Uin == model.MyUin ? "我方" : "对方") + "#" + e.Source.Index + " " + (_catalog?.Spirit(Find(e.Source)?.Id ?? 0)?.Name ?? "宠物");
            string tip = (e.Certain ? "禁疗：无法回复精力" : "禁疗条件候选：触发尚未证实") + $"\n来源：{owner}·{name}\n条件：{e.Condition}\n" + duration;
            if (e.End == 0) tip += "\n∞表示没有固定回合数，按上述换下/退出条件解除。";
            if (!e.Certain) tip += "\n触发条件尚未证实，不代表已经禁疗。";
            sp.TalentDisplayMarks[k] = new(Icon, tip, e.End == 0 ? "∞" : !e.Certain ? "?" : (e.End - now).ToString(), e.HoverOnly,
                e.Certain ? e.End > 0 ? $"禁疗{e.End - now}回合" : "禁疗∞" : e.End == 0 ? "禁疗∞（触发待确认）" : "禁疗?");
        }
        return before != Before();
    }
}
