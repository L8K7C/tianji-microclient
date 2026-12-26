using System.Text.Json;

namespace Tianji.Core.Combat;

/// <summary>海芙约忒的怒气/战意只读展示；原始未限伤伤害缺失时保持范围，不倒推溢出怒气。</summary>
public sealed class SeaMomentumMechanics(CombatModel model)
{
    public const uint Species = 3092, Ink = 3045, Screen = 3016, River = 3046, Star = 3047;
    public const ushort WaterTalent = 46, SmokeTalent = 48;
    private const int InkRageSpendLimit = 100;
    private readonly record struct Pet(uint Uin, byte Index);
    private readonly record struct Candidate(ushort Talent, int RageMin, int RageMax, int Will, bool NextImmune, bool EntryImmune,
        int StarGain = -1, int InkSpendMin = -1, int InkSpendMax = -1);
    private readonly record struct InkHeal(AttackAffect Main, int Percent, int FlatReduction, int SpendMin, int SpendMax);
    private sealed class State
    {
        public HashSet<Candidate> Values = new();
        public uint InkEnd, CaptureRound, InkRound;
        public int InkSpentMin, InkSpentMax, InkHpBefore, InkMaxHp;
        public byte? InkHealingRate;
        public bool CapturedThisStay, BlockReady, BlockUncertain;
        public bool RageZeroHistory, WillZeroHistory;
        public byte PendingStatus;
        public uint LastBlocked;
        public string LastTransfer = "", LastStar = "", HealingProof = "", WillProof = "";
    }
    private sealed class Shadow
    {
        public int Hp, MaxHp, Shield;
        public byte? HealingRate;
        public byte[]? Pps;
    }
    private sealed record Reduction(Pet Source, Pet Target, uint End, bool Uncertain = false);
    private readonly Dictionary<Pet, State> _states = new();
    private readonly Dictionary<Pet, Shadow> _shadow = new();
    private readonly Dictionary<uint, byte> _active = new();
    private readonly Dictionary<Pet, uint> _retired = new();
    private readonly Dictionary<uint, AttackResInfo> _choices = new();
    private readonly HashSet<uint> _acted = new();
    private readonly HashSet<(uint Uin, byte Index, byte Type, uint Skill)> _synced = new();
    private readonly HashSet<string> _seen = new(StringComparer.Ordinal), _effects = new(StringComparer.Ordinal);
    private readonly Dictionary<(Pet Source, Pet Target), Reduction> _reductions = new();
    // 同轮补包只收窄飞星的两个分支，不在已经加过怒气的结果上再加一次。
    private readonly Dictionary<Pet, (int? Weather, List<AttackResInfo> Heads)> _stars = new();
    private uint _round, _decision;
    private int _weather;
    private CombatCatalog? _catalog;
    private FightResult? _healingFrame;
    private bool _begun, _fromStart, _roundComplete;
    private bool Known(uint uid) => uid != 0 && (uid == model.MyUin || uid == model.RivalUin);
    private uint Enemy(uint uid) => uid == model.MyUin ? model.RivalUin : model.MyUin;
    private List<SpiritState> Team(uint uid) => uid == model.MyUin ? model.MySpirits : model.RivalSpirits;
    private SpiritState? Find(Pet pet) => Known(pet.Uin) ? BattleState.Find(Team(pet.Uin), pet.Index) : null;
    private static bool Sea(SpiritState? sp) => sp is { Id: Species } || sp?.TalentId is WaterTalent or SmokeTalent;
    private static int Cap(ushort talent) => talent == SmokeTalent ? 300 : 200;
    private ushort[] Talents(SpiritState sp, uint uid) => sp.TalentId is WaterTalent or SmokeTalent && sp.TalentLevel > 0
        ? new[] { sp.TalentId } : sp.TalentId != 0 || uid == model.MyUin ? new ushort[] { 0 } : new ushort[] { 0, WaterTalent, SmokeTalent };
    private State? Ensure(Pet pet, bool initialFromStart = false)
    {
        var sp = Find(pet); if (!Sea(sp)) return null;
        var talents = Talents(sp!, pet.Uin);
        if (!_states.TryGetValue(pet, out var s))
        {
            s = new State { RageZeroHistory = initialFromStart, WillZeroHistory = initialFromStart };
            foreach (ushort t in talents)
                foreach (int will in initialFromStart || t == 0 ? new[] { 0 } : Enumerable.Range(0, 6))
                    s.Values.Add(new(t, 0, initialFromStart || t == 0 ? 0 : Cap(t), will, false, false));
            _states.Add(pet, s);
        }
        else
        {
            var narrowed = s.Values.Where(v => talents.Contains(v.Talent)).ToHashSet();
            if (narrowed.Count > 0) s.Values = narrowed;
            else
            {
                // 迟到血脉可以保留从开局完整观察、尚无相关资源影响的0；有活动/缺失历史则保留范围。
                s.Values = talents.SelectMany(t => Enumerable.Range(0, t == 0 || s.WillZeroHistory ? 1 : 6)
                    .Select(w => new Candidate(t, 0, t == 0 || s.RageZeroHistory ? 0 : Cap(t), w, false, false))).ToHashSet();
            }
        }
        return s;
    }
    public void Reset()
    {
        _states.Clear(); _shadow.Clear(); _active.Clear(); _retired.Clear(); _choices.Clear(); _acted.Clear(); _synced.Clear(); _seen.Clear(); _effects.Clear(); _reductions.Clear();
        _stars.Clear(); _roundComplete = false; _round = _decision = 0; _weather = 0; _begun = _fromStart = false; ClearPublished();
    }
    public void Begin()
    {
        _begun = true; _fromStart = model.Round == 0;
        _active[model.MyUin] = (byte)model.MyActiveIndex; _active[model.RivalUin] = (byte)model.RivalActiveIndex;
        foreach (var (uid, team) in new[] { (model.MyUin, model.MySpirits), (model.RivalUin, model.RivalSpirits) })
            foreach (var sp in team) Ensure(new(uid, (byte)sp.Index), initialFromStart: _fromStart);
        Publish();
    }
    public void OnReplace(ReplaceSpirit cs)
    {
        if (!_begun) Begin();
        if (!_active.ContainsKey(cs.Id)) _active[cs.Id] = cs.OldIndex;
        Switch(cs.Id, cs.NewIndex, explicitChange: true); Publish();
    }
    private bool Retired(uint uid, byte index) => _retired.TryGetValue(new(uid, index), out uint end) && _round <= end;
    private void Switch(uint uid, byte index, bool explicitChange = false)
    {
        if (!Known(uid) || index is < 1 or > 6 || Find(new(uid, index)) is not { Id: > 0 }) return;
        byte old = _active.GetValueOrDefault(uid); if (old == index) return;
        if (explicitChange)
        {
            _retired.Remove(new(uid, index));
            if (old > 0) _retired[new(uid, old)] = Math.Max(_round, model.Round) + 1;
        }
        var leaving = new Pet(uid, old);
        if (_shadow.TryGetValue(leaving, out var oldShadow)) oldShadow.Shield = 0;
        if (_states.TryGetValue(leaving, out var s))
        {
            // 下场是减2并可归0；“至少留1”只属于乘胜中主动变化，不适用于退场。
            s.Values = Normalize(s.Values.Select(v => v with { Will = Math.Max(0, v.Will - 2),
                NextImmune = v.NextImmune || v.Will > 0, EntryImmune = false }));
            s.CaptureRound = 0;
            s.CapturedThisStay = false;
        }
        foreach (var key in _reductions.Keys.Where(k => k.Target == leaving).ToArray())
            _reductions[key] = _reductions[key] with { Uncertain = true };
        // 缓存只等待对方下一只入场，不伪造它身上的异常；实际异常交服务端原图显示。
        foreach (var (owner, state) in _states.Where(p => Enemy(p.Key.Uin) == uid))
        {
            state.CaptureRound = 0;
            if (state.PendingStatus == 0) continue;
            state.LastTransfer = $"已等到对方下一宠，叠嶂此前记录了{BuffNames.Status(state.PendingStatus)}；实际异常以服务端状态为准。";
            state.PendingStatus = 0;
        }
        _active[uid] = index;
        if (Ensure(new(uid, index)) is { } entered)
            entered.Values = Normalize(entered.Values.Select(v => v with { EntryImmune = v.NextImmune, NextImmune = false }));
    }
    private static HashSet<Candidate> Normalize(IEnumerable<Candidate> values) => values
        .GroupBy(v => (v.Talent, v.Will, v.NextImmune, v.EntryImmune, v.StarGain, v.InkSpendMin, v.InkSpendMax))
        .Select(g => new Candidate(g.Key.Talent, g.Min(v => v.RageMin), g.Max(v => v.RageMax),
            g.Key.Will, g.Key.NextImmune, g.Key.EntryImmune, g.Key.StarGain, g.Key.InkSpendMin, g.Key.InkSpendMax)).ToHashSet();
    private void BeginRound(uint round)
    {
        foreach (var (pet, state) in _states)
        {
            state.LastStar = StarMessage(pet, state);
            state.Values = Normalize(StarResolved(pet, state).Select(v => v with { StarGain = -1, InkSpendMin = -1, InkSpendMax = -1 }));
        }
        _stars.Clear(); _roundComplete = false;
        _round = round; _decision = Math.Max(_decision, round); _choices.Clear(); _acted.Clear(); _synced.Clear(); _seen.Clear(); _effects.Clear(); _shadow.Clear();
        foreach (var p in _retired.Keys.Where(p => _retired[p] < round).ToArray()) _retired.Remove(p);
        _weather = model.State.WeatherEndRound > round ? model.State.WeatherId : 0;
        foreach (var (uid, team) in new[] { (model.MyUin, model.MySpirits), (model.RivalUin, model.RivalSpirits) })
            foreach (var sp in team) _shadow[new(uid, (byte)sp.Index)] = new() { Hp = sp.Hp, MaxHp = sp.MaxHp,
                Shield = sp.Shield, HealingRate = sp.HealingRate, Pps = sp.PpKnown ? (byte[])sp.Pps.Clone() : null };
    }
    private static bool Executed(AttackResInfo a) => a.IsMiss || a.AttackAffects.Count > 0
        && (a.SkillId is not (Star or 3044) || !CombatModel.IsPpOnlySupplement(a));

    private bool? StarBonus(Pet pet)
    {
        if (!_stars.TryGetValue(pet, out var star) || Find(pet) is not { } caster) return null;
        bool ink = caster.SkillIds.Contains((ushort)Ink), screen = caster.SkillIds.Contains((ushort)Screen);
        if (ink && screen) return true;
        bool completeLoadout = caster.SkillIds.All(id => id != 0);
        if (!ink && !screen && completeLoadout) return false;
        // 19=海市蜃楼，100=无天气，0只是“此次不更新”。SkillBgFlag是持续回合数。
        if (star.Heads.Any(a => a.Weather == 19)) return completeLoadout ? false : null;
        bool failed = _roundComplete && star.Weather is int weather && weather is not (0 or 19 or 100) && _catalog?.Weather(weather) is not null
            && star.Heads.All(a => a.Weather == 0) && star.Heads.Any(a => Executed(a) && !a.IsMiss);
        if (failed && (ink || screen)) return true;
        return null;
    }
    private string StarMessage(Pet pet, State state) => !_stars.ContainsKey(pet) || state.LastStar.Contains("未命中")
        || state.LastStar.Length == 0 ? state.LastStar : StarBonus(pet) switch
    {
        true => "上次飞星满足目标技能回复条件，追加50点怒气（满PP仍成立）。",
        false => "上次飞星未满足追加怒气条件。",
        _ => "上次飞星的配招或天气证据不完整：怒气+0/+50均保留。",
    };
    private IEnumerable<Candidate> StarResolved(Pet pet, State state)
    {
        bool? bonus = StarBonus(pet);
        return bonus is null ? state.Values : state.Values.Where(v => v.StarGain < 0 || v.StarGain == (bonus.Value ? 1 : 0));
    }
    private static bool Same(AttackResInfo a, AttackResInfo b) => a.OffenseId == b.OffenseId && a.OffenseIndex == b.OffenseIndex
        && a.SkillType == b.SkillType && a.SkillId == b.SkillId;
    public void ObserveRound(FightResult result, CombatCatalog? cat, Action<string>? trace = null)
    {
        _healingFrame = result;
        if (_states.Count == 0 && !model.MySpirits.Any(Sea) && !model.RivalSpirits.Any(Sea)
            && !result.Blocks.Any(b => b.Value is AttackResInfo { SkillId: Ink or Screen or River or Star })) return;
        if (!_begun) Begin();
        _catalog = cat ?? _catalog;
        if (result.Round < _round || result.Round < model.Round) return;
        if (result.Round > _round + 1)
            foreach (var state in _states.Values)
            {
                // 缺失自然轮可能发生场上或波及资源事件，不能靠最初从开局观察就永久补0。
                state.RageZeroHistory = state.WillZeroHistory = false;
                state.Values = Normalize(state.Values.SelectMany(v => Enumerable.Range(0, v.Talent == 0 ? 1 : 6)
                    .Select(w => v with { RageMin = 0, RageMax = v.Talent == 0 ? 0 : Cap(v.Talent), Will = w })));
            }
        if (result.Round != _round || _shadow.Count == 0) BeginRound(result.Round);
        _roundComplete |= result.CombatResInfo is not null;
        foreach (var a in result.Blocks.Select(b => b.Value).OfType<AttackResInfo>())
            if (Known(a.OffenseId) && a.SkillType is >= 1 and <= 4
                && (a.SkillType == CombatSession.SkillTypeChangeSpirit || !Retired(a.OffenseId, a.OffenseIndex)))
            {
                if (_choices.TryAdd(a.OffenseId, a)) continue;
                if (Same(_choices[a.OffenseId], a) && !Executed(_choices[a.OffenseId]) && Executed(a)) _choices[a.OffenseId] = a;
            }
        foreach (var block in result.Blocks)
        {
            if (block.Value is BuffAffect buff) { UpdateBuff(buff); if (buff.Other is { } other) UpdateBuff(other); continue; }
            if (block.Value is not AttackResInfo a || !Known(a.OffenseId) || !_seen.Add(JsonSerializer.Serialize(a))) continue;
            bool chosen = _choices.TryGetValue(a.OffenseId, out var c) && Same(c, a);
            bool retired = a.SkillType != CombatSession.SkillTypeChangeSpirit && Retired(a.OffenseId, a.OffenseIndex);
            bool sync = (chosen || a.SkillType == CombatSession.SkillTypeChangeSpirit) && !retired
                && _synced.Add((a.OffenseId, a.OffenseIndex, a.SkillType, a.SkillId));
            if (sync)
            {
                if (Known(a.DefenseId) && !Retired(a.DefenseId, a.DefenseIndex)) Switch(a.DefenseId, a.DefenseIndex);
                if (a.SkillType == CombatSession.SkillTypeChangeSpirit)
                { if (a.SkillId is >= 1 and <= 6) Switch(a.OffenseId, (byte)a.SkillId, explicitChange: true); }
                else if (a.SkillType is >= 1 and <= 4) Switch(a.OffenseId, a.OffenseIndex);
            }
            if (retired) continue;
            var pet = new Pet(a.OffenseId, a.OffenseIndex);
            if (a.SkillId == Star && a.SkillType is 1 or 5)
            {
                if (!_stars.ContainsKey(pet)) _stars[pet] = (null, new());
                _stars[pet].Heads.Add(a);
            }
            bool primary = chosen && !retired && a.SkillType == CombatSession.SkillTypeSkill && a.SkillId != 0 && Executed(a) && _acted.Add(a.OffenseId);
            if (primary && Ensure(pet) is { } source)
            {
                if (a.SkillId == Star) _stars[pet] = (_weather, _stars[pet].Heads);
                Use(pet, source, a, cat);
                trace?.Invoke($"sea round={result.Round} index={pet.Index} skill={a.SkillId} states={source.Values.Count}");
            }
            // 同轮迟到的真实回血只筛原消费分支，不再次扣怒气、加战意或重开持续回合。
            if (!primary && chosen && a.SkillType == 1 && a.SkillId == Ink && Ensure(pet) is { } inkState && inkState.InkRound == _round
                && ReadInkHealing(pet, inkState, a) is { } lateInk)
                ApplyInkHealing(inkState, lateInk);
            foreach (var af in a.AttackAffects)
            {
                string key = JsonSerializer.Serialize(new { a.OffenseId, a.OffenseIndex, a.SkillType, a.SkillId, af.Id, af.IsPp,
                    af.Index, af.HpVar, af.ProVars, af.BuffVars, af.HasAllHp, af.AllSpiritsHp });
                if (!_effects.Add(key)) continue;
                var target = new Pet(af.Id, af.Index);
                if (target.Uin != a.OffenseId && Ensure(target) is { } sea)
                {
                    Incoming(sea, a, af, cat);
                    if (sea.CaptureRound != 0 && sea.CaptureRound == _round && _acted.Contains(pet.Uin) && a.SkillType is 1 or 5
                        && _active.GetValueOrDefault(target.Uin) == target.Index && _active.GetValueOrDefault(pet.Uin) == pet.Index
                        && af.BuffVars.FirstOrDefault(b => b.BuffType == 1 && b.Id is >= 1 and <= 13) is { } first)
                    {
                        sea.PendingStatus = first.Id;
                        sea.CapturedThisStay = true;
                        sea.CaptureRound = 0;
                        sea.LastTransfer = "";
                    }
                }
                UpdateAffect(af);
            }
            if (a.Weather != 0) _weather = a.SkillBgFlag > 0 ? a.Weather : 0;
            bool swap = a.SkillType == CombatSession.SkillTypeChangeSpirit && a.SkillId is >= 1 and <= 6;
            if (!swap && _shadow.TryGetValue(pet, out var off)) { off.Shield = a.MyProxy; off.HealingRate = a.MyDetreat; }
            if (_shadow.TryGetValue(new(a.DefenseId, a.DefenseIndex), out var def)) { def.Shield = a.OtherProxy; def.HealingRate = a.OtherDetreat; }
        }
        Publish();
    }
    private void Incoming(State state, AttackResInfo a, AttackAffect af, CombatCatalog? cat)
    {
        if (state.BlockReady && !a.IsMiss && af.HpVar.HitTimes > 0 && cat?.Skill(a.SkillId) is { PowerValue: > 0 })
            state.BlockUncertain = true;
        int amount = -af.HpVar.HpV;
        if (af.HpVar.HitTimes == 0 || amount < 200 || a.IsMiss || cat?.Skill(a.SkillId)?.Property == 21) return;
        state.RageZeroHistory = state.WillZeroHistory = false;
        // 恰好200也可能本来就只打200；看不到原始超额，所以不能断言触限伤或加了固定怒气。
        var next = new List<Candidate>();
        foreach (var v in state.Values)
        {
            next.Add(v);
            if (v.Talent == 0) continue;
            for (int count = 0; count <= (v.Talent == SmokeTalent ? Math.Min(5, (int)af.HpVar.HitTimes) : 0); count++)
                next.Add(v with { RageMax = Cap(v.Talent), Will = Math.Min(5, v.Will + count) });
        }
        state.Values = Normalize(next);
    }
    private void Use(Pet pet, State state, AttackResInfo a, CombatCatalog? cat)
    {
        var target = new Pet(Enemy(pet.Uin), _active.GetValueOrDefault(Enemy(pet.Uin)));
        var enemy = _shadow.GetValueOrDefault(target);
        InkHeal? inkHealing = null;
        if (a.SkillId == Ink)
        {
            var own = _shadow.GetValueOrDefault(pet);
            state.InkRound = _round; state.InkHpBefore = own?.Hp ?? 0; state.InkMaxHp = own?.MaxHp ?? 0;
            state.InkHealingRate = own?.HealingRate;
            inkHealing = ReadInkHealing(pet, state, a);
            if (inkHealing is { } ink) CalibrateInkBeforeSpend(state, ink);
        }
        int? willReadout = a.SkillId switch
        {
            3044 => ReadMoonlitWill(pet, a),
            River => CalibrateRiverHealing(pet, target, state, a),
            Star or Screen => ReadDamageWillTail(pet, target, a),
            _ => null,
        };
        int? hpAfter = enemy?.Hp;
        foreach (var af in a.AttackAffects)
        {
            if (af.Id == target.Uin && af.Index == target.Index && (af.HasHpReceipt())) hpAfter = af.HpVar.HpLeft;
            if (af.Id == target.Uin && af.HasAllHp && af.AllSpiritsHp.Count >= target.Index && target.Index > 0) hpAfter = af.AllSpiritsHp[target.Index - 1];
        }
        bool? low = enemy is { MaxHp: > 0 } && hpAfter is { } hp ? hp * 2 <= enemy.MaxHp : null;
        bool mayBreak = !a.IsMiss && enemy is { Shield: > 0 } && a.OtherProxy == 0;
        bool provedBreak = mayBreak && a.AttackAffects.Any(af => af.Id == target.Uin && af.Index == target.Index
            && af.HpVar.HitTimes > 0 && (af.HpVar.HpV < 0 || a.IsHurt));
        if (low != false || mayBreak || a.SkillId == Ink && !state.RageZeroHistory)
            state.WillZeroHistory = false;
        if (a.SkillId == Star && !a.IsMiss && StarBonus(pet) != false)
            state.RageZeroHistory = false;
        var next = new List<Candidate>(); var spent = new List<int>();
        foreach (var old in state.Values)
        {
            var branches = new List<(Candidate Value, int WarGain)> { (old, 0) };
            if (a.SkillId == Ink)
            {
                branches.Clear();
                if (old.RageMin < InkRageSpendLimit)
                {
                    int maxSpend = Math.Min(InkRageSpendLimit - 1, old.RageMax);
                    branches.Add((old with { RageMin = 0, RageMax = 0, InkSpendMin = old.RageMin, InkSpendMax = maxSpend }, 0));
                    spent.Add(old.RageMin); spent.Add(maxSpend);
                }
                if (old.RageMax >= InkRageSpendLimit)
                {
                    branches.Add((old with { RageMin = Math.Max(0, old.RageMin - InkRageSpendLimit), RageMax = old.RageMax - InkRageSpendLimit,
                        InkSpendMin = InkRageSpendLimit, InkSpendMax = InkRageSpendLimit }, 2));
                    spent.Add(InkRageSpendLimit);
                }
            }
            foreach (var branch in branches)
            {
                var value = branch.Value;
                bool[] isPower = cat?.Skill(a.SkillId) is { } skill ? new[] { skill.PowerValue > 0 && skill.DamageType is 1 or 2 } : new[] { false, true };
                foreach (bool power in isPower)
                {
                    int Generic(int w) => value.Talent == 0 || w == 0 ? w : power ? Math.Min(5, w + 1)
                        : Math.Max(1, w - (value.Talent == SmokeTalent ? 1 : 2));
                    // 两种血脉的实录都支持渊云满额先加2，再结算当次变化技能的扣层。
                    int will = value.Talent == 0 ? 0 : Generic(Math.Min(5, value.Will + branch.WarGain));
                    bool[] waterGain = value.Talent != WaterTalent ? new[] { false }
                        : provedBreak || low == true ? new[] { true } : low == false && !mayBreak ? new[] { false } : new[] { false, true };
                    foreach (bool gain in waterGain)
                    {
                        var result = value with { Will = Math.Min(5, will + (gain ? 1 : 0)) };
                        if (a.SkillId == Star && !a.IsMiss && result.Talent != 0)
                        {
                            next.Add(result with { StarGain = 0 });
                            next.Add(result with { StarGain = 1, RageMin = Math.Min(Cap(result.Talent), result.RageMin + 50), RageMax = Math.Min(Cap(result.Talent), result.RageMax + 50) });
                        }
                        else next.Add(result);
                    }
                }
            }
        }
        state.Values = Normalize(next);
        if (a.SkillId == Star) state.LastStar = a.IsMiss ? "上次飞星本体未命中，不追加怒气。" : "上次飞星待结算。";
        if (a.SkillId == Ink)
        {
            state.InkEnd = _round + 5; state.InkSpentMin = spent.Count == 0 ? 0 : spent.Min(); state.InkSpentMax = spent.Count == 0 ? 0 : spent.Max();
            if (inkHealing is { } ink)
            {
                ApplyInkHealing(state, ink);
                if (ink is { Percent: 100, FlatReduction: 0 })
                    willReadout = ReadWillTail(pet, a, ink.Main.HpVar.HpLeft, state.InkMaxHp, a.AttackAffects.IndexOf(ink.Main));
            }
            // 原图明确：表面miss不影响渊云的实际效果。
            if (Find(target) is { Id: > 0 }) _reductions[(pet, target)] = new(pet, target, _round + 5);
        }
        // 战意先按出招与血脉规则结算。禁疗等情况没有尾段回血时，保留结算结果及其候选。
        if (willReadout is int observedWill) ApplyWillReadout(state, observedWill);
        if (a.SkillId == Screen)
        {
            state.BlockReady = true; state.BlockUncertain = false;
            var targetEffects = a.AttackAffects.Where(af => af.Id == target.Uin && af.Index == target.Index);
            bool freezeFailed = !targetEffects.Any(af => af.BuffVars.Any(b => b is { Id: 4, BuffType: 1 }))
                && (targetEffects.Any(af => af.ImmunityVars.Any(im => im.TypeId == 4))
                    || a.IsHurt && a.DefenseId == target.Uin && a.DefenseIndex == target.Index
                    && (a.OtherImbuff & (0x8000 | (1 << 3))) != 0);
            string? weather = cat?.Weather(_weather)?.Tooltip;
            bool? unfavorable = _weather == 0 ? true : weather is null ? null
                : !weather.Contains("阴雨", StringComparison.Ordinal) && !weather.Contains("海市蜃楼", StringComparison.Ordinal);
            if (!state.CapturedThisStay && state.PendingStatus == 0 && !_acted.Contains(target.Uin)
                && freezeFailed && unfavorable == true)
                state.CaptureRound = _round;
        }
    }
    private InkHeal? ReadInkHealing(Pet pet, State state, AttackResInfo action)
    {
        // 渊云先回复100+实际消耗，后面的小额战意回复不能并入本段。
        var first = action.AttackAffects.FirstOrDefault(f => f.Id == pet.Uin && f.Index == pet.Index
            && (f.HasHpReceipt()));
        if (first is null || !ResourceHealingEvidence.HasUnclippedAmount(state.InkHpBefore, state.InkMaxHp, first.HpVar)) return null;
        int? percent = ResourceHealingEvidence.StablePercent(action.MyDetreat, state.InkHealingRate);
        if (percent is null || FlatHealingMechanics.MayChangeBeforeHealing(model, _healingFrame, action)) return null;
        int? flat = ResourceHealingEvidence.FlatReduction(Find(pet), _healingFrame, action);
        if (flat is null || ResourceHealingEvidence.ResourceBounds(first.HpVar.HpV, InkRageSpendLimit, 1, 100, percent.Value, flat.Value) is not { } range)
            return null;
        return new(first, percent.Value, flat.Value, range.Min, range.Max);
    }

    private static void CalibrateInkBeforeSpend(State state, InkHeal ink)
    {
        // 回复独立证明的是实际消耗。消费100时，消费前仍可能高于100。
        var plausible = new List<Candidate>(); var narrowed = new List<Candidate>();
        foreach (var value in state.Values)
        {
            int cap = value.Talent == 0 ? 0 : Cap(value.Talent);
            int max = ink.SpendMax == InkRageSpendLimit ? cap : Math.Min(cap, ink.SpendMax);
            if (ink.SpendMin > max) continue;
            plausible.Add(value with { RageMin = ink.SpendMin, RageMax = max });
            if (value.RageMax >= ink.SpendMin && value.RageMin <= max)
                narrowed.Add(value with { RageMin = Math.Max(value.RageMin, ink.SpendMin), RageMax = Math.Min(value.RageMax, max) });
        }
        if (plausible.Count > 0) state.Values = Normalize(narrowed.Count > 0 ? narrowed : plausible);
    }

    private void ApplyInkHealing(State state, InkHeal ink)
    {
        var narrowed = state.Values.Where(v => v.InkSpendMin >= 0 && v.InkSpendMax >= ink.SpendMin && v.InkSpendMin <= ink.SpendMax)
            .Select(v => v with { InkSpendMin = Math.Max(v.InkSpendMin, ink.SpendMin), InkSpendMax = Math.Min(v.InkSpendMax, ink.SpendMax) }).ToArray();
        if (narrowed.Length == 0) return;
        state.Values = Normalize(narrowed);
        state.InkSpentMin = narrowed.Min(v => v.InkSpendMin); state.InkSpentMax = narrowed.Max(v => v.InkSpendMax);
        state.RageZeroHistory = state.Values.All(v => v.RageMax == 0);
        state.HealingProof = $"第{_round}回合渊云主段回血{ink.Main.HpVar.HpV}，回复系数{ink.Percent}%，定额减疗{ink.FlatReduction}点：已按100+实际消耗校准，消耗{Range(state.InkSpentMin, state.InkSpentMax)}。";
    }

    private int? CalibrateRiverHealing(Pet pet, Pet target, State state, AttackResInfo action)
    {
        if (!_shadow.TryGetValue(pet, out var own) || !_shadow.TryGetValue(target, out var foe)
            || own.MaxHp <= 0 || own.Hp <= 0 || foe.MaxHp <= 0) return null;
        // 敌方精力更低时走返PP分支，尾回可以校准战意，但没有汲取主回复可反校怒气。
        if (foe.Hp < own.Hp) return ReadDamageWillTail(pet, target, action);
        if (own.Hp >= own.MaxHp) return null;
        // R13实录出招前已满650，70点回复全部溢出；不把这种天河记录作独立怒气校准。
        // 缺血时HpV明确保留的溢出量仍可读取，不更改反刍等其他回血来源的判据。
        // 汲取目标精力→自身回血→威力伤害；只用这段自身回血，排除随后战意回血。
        bool TargetHit(AttackAffect f) => f.Id == target.Uin && f.Index == target.Index && f.HpVar.HitTimes > 0;
        // 223053 R7：有盾且实收0伤、目标精力未变，仍是汲取头。后续必须有独立威力伤害。
        int drain = action.AttackAffects.FindIndex(f => TargetHit(f) && (f.HpVar.HpV < 0
            || !f.IsPp && f.HpVar.HpV == 0 && foe.Shield > 0 && f.HpVar.HpLeft == foe.Hp));
        if (drain < 0 || action.AttackAffects[drain].HpVar.HpLeft == 0) return null;
        int damage = action.AttackAffects.FindIndex(drain + 1, f => TargetHit(f) && f.HpVar.HpV < 0);
        if (damage < 0) return null;
        var heals = action.AttackAffects.Skip(drain + 1).Take(damage - drain - 1)
            .Where(f => f.Id == pet.Uin && f.Index == pet.Index && f.HpVar.HpV > 0
                && (f.HpVar.HitTimes > 0 || !f.IsPp)).ToArray();
        if (heals.Length != 1) return null;
        int healIndex = action.AttackAffects.IndexOf(heals[0]);
        // 200411 R8：同头先结算旧渊云回血和反伤，汲取前精力应读取最后一条自身精力回执。
        int hpBefore = action.AttackAffects.Take(healIndex)
            .Where(f => f.Id == pet.Uin && f.Index == pet.Index && (f.HasHpReceipt()))
            .Select(f => (int)f.HpVar.HpLeft).LastOrDefault(own.Hp);
        if (!ResourceHealingEvidence.HasUnclippedAmount(hpBefore, own.MaxHp, heals[0].HpVar)) return null;
        int? percent = ResourceHealingEvidence.StablePercent(action.MyDetreat, own.HealingRate);
        if (FlatHealingMechanics.MayChangeBeforeHealing(model, _healingFrame, action)) return null;
        int? flatReduction = ResourceHealingEvidence.FlatReduction(Find(pet), _healingFrame, action);
        if (percent is null || flatReduction is null) return null;
        var plausible = new List<Candidate>(); var narrowed = new List<Candidate>();
        foreach (var value in state.Values)
        {
            // 未觉醒候选只能按怒气0；不能凭这一支创造非零资源。
            int cap = value.Talent == 0 ? 1 : Cap(value.Talent);
            var bound = ResourceHealingEvidence.ResourceBounds(heals[0].HpVar.HpV, cap, 5, 60, percent.Value, flatReduction.Value);
            if (bound is not { } range || value.Talent == 0 && range.Min != 0) continue;
            int max = value.Talent == 0 ? 0 : range.Max;
            plausible.Add(value with { RageMin = range.Min, RageMax = max });
            if (value.RageMax >= range.Min && value.RageMin <= max)
                narrowed.Add(value with { RageMin = Math.Max(value.RageMin, range.Min), RageMax = Math.Min(value.RageMax, max) });
        }
        if (plausible.Count == 0) return null;
        state.Values = Normalize(narrowed.Count > 0 ? narrowed : plausible);
        state.RageZeroHistory = state.Values.All(v => v.RageMax == 0);
        state.HealingProof = $"第{_round}回合天河汲取回血{heals[0].HpVar.HpV}，回复系数{percent}%，定额减疗{flatReduction}点：已按60+怒气/5校准。";
        return percent == 100 && flatReduction == 0
            ? ReadWillTail(pet, action, heals[0].HpVar.HpLeft, own.MaxHp, healIndex, damage) : null;
    }

    private int? ReadDamageWillTail(Pet pet, Pet target, AttackResInfo action)
    {
        if (!_shadow.TryGetValue(pet, out var own) || action.IsMiss
            || ResourceHealingEvidence.StablePercent(action.MyDetreat, own.HealingRate) != 100
            || FlatHealingMechanics.MayChangeBeforeHealing(model, _healingFrame, action)
            || ResourceHealingEvidence.FlatReduction(Find(pet), _healingFrame, action) != 0) return null;
        int damage = action.AttackAffects.FindLastIndex(f => f.Id == target.Uin && f.Index == target.Index
            && f.HpVar.HitTimes > 0 && f.HpVar.HpV < 0);
        return damage < 0 ? null : ReadWillTail(pet, action, own.Hp, own.MaxHp, afterDamage: damage);
    }

    // 1127/125430 R13、1129/140852 R12：霞姿本体回血之后，战意会单独回传。
    // 必须是本槽连续两笔、末笔未撞满血。PP 返还及场下全体回血不参与。
    private int? ReadMoonlitWill(Pet pet, AttackResInfo action)
    {
        if (action.IsMiss || !action.IsHurt || Find(pet) is not { MaxHp: > 0 } owner) return null;
        int main = action.AttackAffects.FindIndex(f => f.Id == pet.Uin && f.Index == pet.Index && f.HasHpReceipt());
        if (main < 0 || action.AttackAffects[main] is not { IsPp: false, HpVar: { HitTimes: 1, HpV: >= 40, HpLeft: > 0 } })
            return null;
        int? will = ReadWillTail(pet, action, action.AttackAffects[main].HpVar.HpLeft, owner.MaxHp, main);
        if (!will.HasValue) return null;
        // 140852 R12、215944 R21 尾段之后还有全队同步，只有本槽余量完全一致才接受。
        int tail = action.AttackAffects.FindLastIndex(f => f.Id == pet.Uin && f.Index == pet.Index && f.HasHpReceipt());
        for (int i = 0; i < action.AttackAffects.Count; ++i)
        {
            var f = action.AttackAffects[i];
            if (f.Id != pet.Uin || !f.HasAllHp) continue;
            if (i <= tail || pet.Index == 0 || f.AllSpiritsHp.Count < pet.Index
                || f.AllSpiritsHp[pet.Index - 1] != action.AttackAffects[tail].HpVar.HpLeft) return null;
        }
        return will;
    }

    private int? ReadWillTail(Pet pet, AttackResInfo action, int hpBefore, int maxHp, int afterMain = -1, int afterDamage = -1)
    {
        var tail = action.AttackAffects.Skip(afterMain + 1).Where(f => f.Id == pet.Uin && f.Index == pet.Index
            && (f.HasHpReceipt())).Take(3).ToArray();
        int weather = action.Weather == 0 ? _weather : action.SkillBgFlag > 0 ? action.Weather : 0;
        // 120049 R18/R19、174728 R16/R17：海市蜃楼的50点回复在战意之前单独回传。
        // 只跳过能与当前环境及精力顺序同时对上的一条，不把任意混合回复都归给血脉。
        bool hasMirageHealing = weather == 19 && tail.Length == 2 && !tail[0].IsPp
            && tail[0].HpVar is { HitTimes: 1, HpV: 50 } mirage
            && mirage.HpLeft == Math.Min(maxHp, hpBefore + 50);
        if (hasMirageHealing) hpBefore = tail[0].HpVar.HpLeft;
        else if (tail.Length != 1) return null;
        if (action.AttackAffects.IndexOf(tail[^1]) <= afterDamage
            || tail[^1].HpVar is not { HitTimes: 1, HpV: >= 1 and <= 5 } hp
            || !ResourceHealingEvidence.HasUnclippedAmount(hpBefore, maxHp, hp)) return null;
        return hp.HpV;
    }

    private void ApplyWillReadout(State state, int will)
    {
        var awakened = state.Values.Where(v => v.Talent != 0).ToArray();
        if (awakened.Length == 0) return;
        var matched = awakened.Where(v => v.Will == will).ToArray();
        state.Values = Normalize(matched.Length > 0 ? matched : awakened.Select(v => v with { Will = will }));
        state.WillZeroHistory = false;
        state.WillProof = $"第{_round}回合尾段独立回复{will}点，战意{will}层。";
    }
    private void UpdateBuff(BuffAffect b)
    {
        if (!_effects.Add(JsonSerializer.Serialize(new { Kind = "buff", b.Id, b.Index, b.HpVar }))) return;
        if (_shadow.TryGetValue(new(b.Id, b.Index), out var s) && (b.HasHpReceipt())) s.Hp = b.HpVar.HpLeft;
    }
    private void UpdateAffect(AttackAffect af)
    {
        if (_shadow.TryGetValue(new(af.Id, af.Index), out var s))
        {
            if (af.HasHpReceipt()) s.Hp = af.HpVar.HpLeft;
            if (af.IsPp) s.Pps = (byte[])af.PpVar.Clone();
        }
        if (!af.HasAllHp) return;
        for (int i = 0; i < af.AllSpiritsHp.Count && i < 6; i++)
            if (_shadow.TryGetValue(new(af.Id, (byte)(i + 1)), out var p)) p.Hp = af.AllSpiritsHp[i];
    }
    public bool BeginDecision(uint round)
    {
        if (round < _decision) return false;
        uint displayedRound = Math.Max(_round, _decision);
        // 剩余回合随自然轮前进就会变化，未到期也要发布快照并通知UI刷新。
        bool changed = round > displayedRound && (_reductions.Values.Any(r => r.End > displayedRound)
            || _states.Values.Any(s => s.InkEnd > displayedRound));
        _decision = round;
        foreach (var key in _reductions.Keys.Where(k => _reductions[k].End <= round).ToArray()) { _reductions.Remove(key); changed = true; }
        foreach (var (pet, s) in _states)
        {
            var before = s.Values;
            Ensure(pet);
            changed |= !before.SetEquals(s.Values);
            if (s.CaptureRound != 0 && s.CaptureRound < round) { s.CaptureRound = 0; changed = true; }
            if (Find(pet) is { } sp && s.LastBlocked != sp.BlockedSkillId) { s.LastBlocked = sp.BlockedSkillId; s.BlockReady = s.BlockUncertain = false; changed = true; }
        }
        if (changed) Publish(); return changed;
    }
    private static string Range(int min, int max) => min == max ? min.ToString() : $"{min}–{max}（范围）";
    private static string Values(IEnumerable<int> input)
    { var a = input.Distinct().Order().ToArray(); return a.Length == 1 ? a[0].ToString() : string.Join('/', a) + "（候选）"; }
    private void ClearPublished()
    {
        foreach (var sp in model.MySpirits.Concat(model.RivalSpirits))
            foreach (var key in sp.TalentDisplayMarks.Keys.Where(k => k.StartsWith("sea/", StringComparison.Ordinal)).ToArray()) sp.TalentDisplayMarks.Remove(key);
    }
    internal (int? Rage, int? Will) ConfirmedResources(uint owner, byte index)
    {
        var pet = new Pet(owner, index);
        if (!_states.TryGetValue(pet, out var state)) return default;
        var values = StarResolved(pet, state).ToArray();
        if (values.Length == 0) return default;
        int min = values.Min(v => v.RageMin), max = values.Max(v => v.RageMax);
        int will = values[0].Will;
        return (min == max ? min : null, values.All(v => v.Will == will) ? will : null);
    }

    private void Publish()
    {
        ClearPublished();
        foreach (var (pet, s) in _states)
        {
            Ensure(pet);
            var values = StarResolved(pet, s).ToArray();
            var sp = Find(pet); if (sp is null || values.Length == 0) continue;
            int min = values.Min(v => v.RageMin), max = values.Max(v => v.RageMax);
            string blood = string.Join('、', values.Select(v => v.Talent).Distinct().Order().Select(t => t == WaterTalent ? "碧水惊秋" : t == SmokeTalent ? "凌虚含烟" : "未生效候选"));
            string tip = $"血脉：{blood}\n怒气：{Range(min, max)}；上限{Values(values.Where(v => v.Talent != 0).Select(v => Cap(v.Talent)).DefaultIfEmpty(0))}\n战意：{Values(values.Select(v => v.Will))} / 5（全局）";
            tip += "\n战意按技能和血脉规则结算。独立尾段回血可用于校准。";
            tip += "\n乘胜状态：" + (values.All(v => v.Will > 0) ? "已进入" : values.All(v => v.Will == 0) ? "未进入" : "待确认");
            tip += "\n当前主动威力增威：+" + Values(values.Select(v => Math.Min(100, 25 * v.Will))) + "点；乘胜中主动威力后+1战意。";
            tip += "\n主动变化：碧水消耗2战意、凌虚消耗1，乘胜时至少留1；退场统一-2且可归0退出乘胜。";
            tip += "\n怒气不能由实际200点受伤反推原始溢出；未见原始值时保持范围。\n碧水≤50%对手/击破盾可获战意；凌虚触限伤可获战意，均只观察不改血量。";
            if (s.HealingProof.Length > 0) tip += "\n" + s.HealingProof;
            if (s.WillProof.Length > 0) tip += "\n" + s.WillProof;
            var defenseLimits = new HashSet<string>();
            foreach (var v in values)
            {
                if (v.Talent == 0 || v.RageMin == 0) defenseLimits.Add("不触发");
                if (v.RageMax > 0 && v.RageMin <= 100) defenseLimits.Add("高于2级视为2级");
                if (v.RageMax > 100 && v.RageMin <= 200) defenseLimits.Add("高于1级视为1级");
                if (v.RageMax > 200) defenseLimits.Add("高于0级视为0级");
            }
            tip += "\n主动威力对手魔防上限：" + string.Join('、', defenseLimits) + (defenseLimits.Count > 1 ? "（候选）" : "");
            tip += "\n下一次入场免异常：" + (values.All(v => v.NextImmune) ? "已准备" : values.Any(v => v.NextImmune) ? "待确认" : "无");
            if (values.Any(v => v.EntryImmune)) tip += "\n本次入场免异常：" + (values.All(v => v.EntryImmune) ? "来自上次乘胜退场" : "候选");
            if (s.InkEnd > Math.Max(_round, _decision)) tip += $"\n渊云还剩{s.InkEnd - Math.Max(_round, _decision)}回合；本次消耗怒气{Range(s.InkSpentMin, s.InkSpentMax)}，每回合首次受伤前回复同量精力。";
            if (s.InkEnd > Math.Max(_round, _decision) && s.InkSpentMax >= 50)
                tip += "\n渊云消耗≥50附加：" + (s.InkSpentMin >= 50 ? "已准备" : "候选") + "，对神水/神草降魔防至-1，否则提升本次威力伤害。";
            tip += "\n叠嶂下一次威力格挡：" + (s.BlockReady ? s.BlockUncertain ? "消费时点待确认" : "已准备（推断）" : "未建立新的待格挡记录");
            if (s.LastBlocked != 0) tip += "\n已记录格挡技能：" + (_catalog?.Skill(s.LastBlocked)?.Name ?? $"#{s.LastBlocked}") + "；原始面板威力待确认。";
            if (s.PendingStatus != 0) tip += "\n待转移给对方下一宠的异常缓存：" + BuffNames.Status(s.PendingStatus);
            if (s.LastTransfer.Length > 0) tip += "\n" + s.LastTransfer;
            string lastStar = StarMessage(pet, s);
            if (lastStar.Length > 0) tip += "\n" + lastStar;
            if (values.Any(v => v.Talent == SmokeTalent)) tip += "\n凌虚队友治疗溢出波及：原始溢出量未公开时不反推精确波及。";
            var wills = values.Select(v => v.Will).Distinct().ToArray();
            string summary = $"怒气 {(min == max ? min.ToString() : $"{min}–{max}")} · 战意 {string.Join('或', wills.Order())}";
            sp.TalentDisplayMarks["sea/self"] = new("sea_fury", tip, HoverOnly: true, Summary: summary)
                { ResourceLayers = min == max ? min : null, SecondaryLayers = wills.Length == 1 ? wills[0] : null };
        }
        foreach (var r in _reductions.Values.Where(r => r.End > Math.Max(_round, _decision)))
        {
            var sp = Find(r.Target); if (sp is null) continue;
            int left = (int)(r.End - Math.Max(_round, _decision));
            sp.TalentDisplayMarks[$"sea/healing/{r.Source.Uin}/{r.Source.Index}"] = new("healing_down",
                $"精力回复效果降低20%（海芙约忒·渊云点墨，推断）\n还剩{left}回合。" + (r.Uncertain ? "\n目标换宠后是否存续待确认。" : ""), r.Uncertain ? "?" : left.ToString(), HoverOnly: false);
        }
    }
}
