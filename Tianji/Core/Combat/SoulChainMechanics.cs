using System.Text.Json;
using Tianji.Core.Behavior;

namespace Tianji.Core.Combat;

/// <summary>瑟雷纳斯的魂链与四技能展示。只读真实HP/PP，身份与未证实条件分开，不计算伪精确威力固伤。</summary>
public sealed class SoulChainMechanics(CombatModel model)
{
    public const uint Species = 3355, Codex = 3790, Prison = 3791, Curse = 3792, Drain = 3793;
    public const ushort Talent = 117;
    public const string Prefix = "soul-chain/", GhostIcon = "soul_ghost", InvertIcon = "healing_invert";
    private readonly record struct Pet(uint Uin, byte Index);
    private enum Fact { No, Yes, Unknown }
    private enum Phase { None, Field, BenchAlive, BenchDead, Unknown }
    private sealed class Shadow
    {
        public int Hp, MaxHp;
        public byte[]? Pps;
    }
    private sealed class Soul
    {
        public readonly HashSet<Pet> Ghosts = new();
        public Pet[] RevivalCandidates = [];
        public Fact Linked, ExpelSpent, Strike;
        public bool LinkCertain, AwaitingRevival, BonusMaySpent;
        public int? ClearedSlot;
        public uint GuardEnd, ExtraRound;
        public readonly HashSet<int> Bonus = new();
    }
    private sealed record TargetEffect(Pet Source, Pet Target, uint End, bool Invert);
    private readonly Dictionary<Pet, Soul> _souls = new();
    private readonly Dictionary<Pet, Shadow> _shadow = new();
    private readonly Dictionary<Pet, uint> _retired = new();
    private readonly Dictionary<uint, byte> _field = new();
    private readonly Dictionary<string, TargetEffect> _targets = new(StringComparer.Ordinal);
    private readonly Dictionary<(Pet Source, Pet Target), (int Immune, bool Applied)> _prisonAttempts = new();
    private readonly HashSet<string> _blocks = new(StringComparer.Ordinal), _deltas = new(StringComparer.Ordinal), _heads = new(StringComparer.Ordinal);
    private readonly HashSet<uint> _acted = new();
    private readonly HashSet<(Pet, uint)> _used = new();
    private CombatCatalog? _catalog;
    private uint _round, _decision;
    private bool _begun, _fromStart;
    private bool Known(uint u) => u != 0 && (u == model.MyUin || u == model.RivalUin);
    private uint Enemy(uint u) => u == model.MyUin ? model.RivalUin : u == model.RivalUin ? model.MyUin : 0;
    private IEnumerable<SpiritState> Team(uint u) => u == model.MyUin ? model.MySpirits : u == model.RivalUin ? model.RivalSpirits : Array.Empty<SpiritState>();
    private SpiritState? Find(Pet p) => Team(p.Uin).FirstOrDefault(s => s.Index == p.Index);
    private Pet Opponent(Pet p) => new(Enemy(p.Uin), _field.GetValueOrDefault(Enemy(p.Uin)));
    private bool Retired(Pet p) => _retired.TryGetValue(p, out uint end) && end >= _round && _field.GetValueOrDefault(p.Uin) != p.Index;
    private bool Power(uint id) => _catalog?.Skill(id) is { PowerValue: > 0, DamageType: 1 or 2 };
    private bool Change(uint id) => _catalog?.Skill(id) is { DamageType: 3 };
    private static bool RealHp(AttackAffect f) => f.HasHpReceipt();
    private static bool Executed(AttackResInfo a) => a.IsMiss || a.AttackAffects.Any(f => RealHp(f) || f.HasAllHp || f.BuffVars.Count > 0
        || f.ImmunityVars.Count > 0 || f.ProVars != new SpiritProps(0, 0, 0, 0, 0, 0, 0, 0));
    private Fact Blood(Pet p) => Find(p) is not { } s ? Fact.No : s.TalentId != 0
        ? BloodRules.HasAwakenedTalent(s, Talent) ? Fact.Yes : Fact.No
        : p.Uin == model.RivalUin && s.Id == Species ? Fact.Unknown : Fact.No;
    private Soul? Ensure(Pet p)
    {
        if (_souls.TryGetValue(p, out var state)) return state;
        if (Find(p) is not { Id: Species } && Find(p)?.TalentId != Talent) return null;
        state = new() { Linked = _fromStart ? Fact.No : Fact.Unknown, ExpelSpent = _fromStart ? Fact.No : Fact.Unknown, Strike = _fromStart ? Fact.No : Fact.Unknown };
        _souls[p] = state; return state;
    }
    public void Reset()
    {
        ClearPublished(); _souls.Clear(); _shadow.Clear(); _retired.Clear(); _field.Clear(); _targets.Clear();
        _prisonAttempts.Clear();
        _blocks.Clear(); _deltas.Clear(); _heads.Clear(); _acted.Clear(); _used.Clear(); _round = _decision = 0; _begun = _fromStart = false; _catalog = null;
    }
    public void Begin()
    {
        _begun = true; _fromStart = model.StartedAt != default && model.Round == 0;
        _field[model.MyUin] = (byte)model.MyActiveIndex; _field[model.RivalUin] = (byte)model.RivalActiveIndex;
        foreach (uint uid in new[] { model.MyUin, model.RivalUin }) foreach (var sp in Team(uid))
        {
            var p = new Pet(uid, (byte)sp.Index);
            _shadow[p] = new() { Hp = sp.Hp, MaxHp = sp.MaxHp, Pps = sp.PpKnown ? (byte[])sp.Pps.Clone() : null }; Ensure(p);
        }
        Publish();
    }
    private void Enter(uint uid, byte index, bool explicitChange = false)
    {
        if (!Known(uid) || index is < 1 or > 6 || Find(new(uid, index)) is not { Id: > 0 }) return;
        byte old = _field.GetValueOrDefault(uid); if (old == index) return;
        var leaving = new Pet(uid, old); _retired[leaving] = Math.Max(_round, model.Round) + 1;
        if (explicitChange) _retired.Remove(new(uid, index));
        _field[uid] = index;
        if (_souls.TryGetValue(leaving, out var state)) ClearEntry(state);
        // 新减疗原文未说明退场存续；离场后停止技能推断，已知服务端百分比仍由原链路显示。
        foreach (var k in _targets.Where(x => x.Value.Source == leaving || x.Value.Target == leaving).Select(x => x.Key).ToArray()) _targets.Remove(k);
        foreach (var k in _prisonAttempts.Keys.Where(k => k.Source == leaving || k.Target == leaving).ToArray()) _prisonAttempts.Remove(k);
        if (Ensure(new(uid, index)) is { } incoming) incoming.ExpelSpent = Fact.No;
    }
    private static void ClearEntry(Soul s)
    { s.ExpelSpent = Fact.No; s.Strike = Fact.No; s.Bonus.Clear(); s.BonusMaySpent = false; s.GuardEnd = s.ExtraRound = 0; }
    public void OnReplace(ReplaceSpirit c) { if (!_begun) Begin(); Enter(c.Id, c.NewIndex, true); Publish(); }
    public bool BeginDecision(uint round) { _decision = Math.Max(_decision, round); return Publish(); }

    private Phase Location(Soul s)
    {
        if (s.Ghosts.Count == 0) return s.Linked == Fact.No ? Phase.None : Phase.Unknown;
        if (!s.LinkCertain || s.Ghosts.Count != 1 || s.AwaitingRevival) return Phase.Unknown;
        var p = s.Ghosts.Single(); if (!_shadow.TryGetValue(p, out var sh)) return Phase.Unknown;
        return _field.GetValueOrDefault(p.Uin) == p.Index ? sh.Hp > 0 ? Phase.Field : Phase.Unknown : sh.Hp > 0 ? Phase.BenchAlive : Phase.BenchDead;
    }
    private bool Spent(Pet p, AttackResInfo a)
    {
        if (a.SkillType != 1 || Find(p) is not { } sp || _shadow.GetValueOrDefault(p)?.Pps is not { } before) return false;
        int slot = Array.IndexOf(sp.SkillIds, (ushort)a.SkillId);
        var after = a.AttackAffects.LastOrDefault(f => f.Id == p.Uin && f.Index == p.Index && f.IsPp)?.PpVar;
        return slot >= 0 && after is { Length: >= 4 } && after[slot] < before[slot];
    }
    private Pet[] DeadOnBench(Pet owner)
    {
        uint enemy = Enemy(owner.Uin);
        return Team(enemy).Where(s => s.Index != _field.GetValueOrDefault(enemy) && s.Id > 0
            && _shadow.GetValueOrDefault(new(enemy, (byte)s.Index))?.Hp == 0).Select(s => new Pet(enemy, (byte)s.Index)).ToArray();
    }
    private IEnumerable<Pet> SelectGhostCandidates(Pet[] dead)
    {
        int Min(Pet p) => _shadow[p].Pps?.Sum(n => (int)n) ?? 0;
        int Max(Pet p) => _shadow[p].Pps?.Sum(n => (int)n) ?? 1020;
        // 两只阵亡宠物的已知PP只差1时，按左侧位置优先。
        if (dead.Length == 2 && _shadow[dead[0]].Pps is not null && _shadow[dead[1]].Pps is not null
            && Math.Abs(Min(dead[0]) - Min(dead[1])) <= 1)
            return new[] { dead[0].Index < dead[1].Index ? dead[0] : dead[1] };
        // 未知PP拥有区间，不能以0参加“最少”；只排除在所有可能值下都不可能胜出的候选。
        return dead.Where(p => !dead.Any(q => q != p && (Max(q) < Min(p) || Max(q) == Min(p) && q.Index < p.Index)));
    }
    private int? HighestSpeedSlot(Pet p)
    {
        if (Find(p) is not { } sp || sp.SkillIds.Any(id => id == 0) || sp.SkillIds.Any(id => _catalog?.Skill(id) is null)) return null;
        return Enumerable.Range(0, 4).OrderByDescending(i => _catalog!.Skill(sp.SkillIds[i])!.Speed).ThenBy(i => i).First();
    }
    private void Link(Pet owner, Soul s, AttackResInfo a, bool primary)
    {
        Fact blood = Blood(owner); if (blood == Fact.No || a.SkillId != Codex || a.IsMiss) return;
        if (primary && (s.Linked == Fact.No || s.Linked == Fact.Unknown && s.Ghosts.Count == 0))
        {
            bool knownUnused = s.Linked == Fact.No;
            s.RevivalCandidates = DeadOnBench(owner);
            foreach (var p in SelectGhostCandidates(s.RevivalCandidates)) s.Ghosts.Add(p);
            if (s.Ghosts.Count > 0)
            {
                s.Linked = knownUnused && blood == Fact.Yes && s.Ghosts.Count == 1 ? Fact.Yes : Fact.Unknown;
                s.LinkCertain = s.Linked == Fact.Yes; s.AwaitingRevival = true;
                if (s.Ghosts.Count == 1) s.ClearedSlot = HighestSpeedSlot(s.Ghosts.Single());
            }
        }
        if (!s.AwaitingRevival) return;
        var revived = s.RevivalCandidates.Where(p => a.AttackAffects.Any(f => f.Id == p.Uin && (f.Index == p.Index && RealHp(f) && f.HpVar.HpLeft > 0
            || f.HasAllHp && f.AllSpiritsHp.Count >= p.Index && f.AllSpiritsHp[p.Index - 1] > 0))).ToArray();
        if (revived.Length == 1)
        {
            var p = revived[0];
            // 对方觉醒字段可能未给：复活+本技能双攻各-1+明确PP快照是本分支的独立实录证据。
            bool lowered = a.AttackAffects.Where(f => f.Id == p.Uin && f.Index == p.Index).Sum(f => f.ProVars.Pa) <= -1
                && a.AttackAffects.Where(f => f.Id == p.Uin && f.Index == p.Index).Sum(f => f.ProVars.Ma) <= -1;
            bool pp = a.AttackAffects.Any(f => f.Id == p.Uin && f.Index == p.Index && f.IsPp && (_shadow.GetValueOrDefault(p)?.Pps is not null || f.PpVar.Any(n => n > 0)));
            // 实际复活并附带双攻与PP回执时，以游戏选中的宠物为准，包括本地PP推选不一致时。
            if (blood == Fact.Yes && s.Ghosts.Contains(p) || lowered && pp)
            {
                s.Ghosts.Clear(); s.Ghosts.Add(p); s.Linked = Fact.Yes; s.LinkCertain = true; s.ClearedSlot = HighestSpeedSlot(p);
                s.RevivalCandidates = [];
                s.AwaitingRevival = false;
            }
        }
    }
    public void ObserveRound(FightResult result, CombatCatalog? cat, Action<string>? trace = null)
    {
        if (result.Round < _round || result.Round < model.Round) return;
        if (_souls.Count == 0 && !model.MySpirits.Concat(model.RivalSpirits).Any(p => p.Id == Species || p.TalentId == Talent)) return;
        if (!_begun) Begin(); _catalog = cat ?? _catalog;
        if (result.Round != _round)
        { _round = result.Round; _blocks.Clear(); _deltas.Clear(); _heads.Clear(); _acted.Clear(); _used.Clear(); _prisonAttempts.Clear(); }
        foreach (var block in result.Blocks)
        {
            if (block.Value is BuffAffect buff) { AffectBuff(buff); continue; }
            if (block.Value is not AttackResInfo a || !Known(a.OffenseId) || !_blocks.Add(JsonSerializer.Serialize(a))) continue;
            var owner = new Pet(a.OffenseId, a.OffenseIndex);
            bool executed = Executed(a) || Spent(owner, a);
            bool formal = a.SkillType is >= 1 and <= 4 && (a.SkillType != 1 || executed);
            if (a.SkillType == 2 && a.SkillId is >= 1 and <= 6) { _acted.Add(owner.Uin); Enter(owner.Uin, (byte)a.SkillId, true); Apply(a); continue; }
            if (Retired(owner)) continue;
            if (formal && _heads.Add($"{owner}/{a.SkillType}/{a.SkillId}"))
            {
                if (a.DefenseId == Enemy(owner.Uin) && !Retired(new(a.DefenseId, a.DefenseIndex))) Enter(a.DefenseId, a.DefenseIndex);
                Enter(owner.Uin, owner.Index);
            }
            bool first = !_acted.Contains(Enemy(owner.Uin));
            bool primary = formal && _acted.Add(owner.Uin) && a.SkillType == 1;
            bool fresh = executed && a.SkillType is 1 or 5 && _used.Add((owner, a.SkillId));
            if (Ensure(owner) is { } state && _field.GetValueOrDefault(owner.Uin) == owner.Index && _shadow.GetValueOrDefault(owner)?.Hp > 0)
            {
                bool continuation = a.SkillId == Curse && state.ExtraRound == _round && (!primary || a.SkillType == 5 || !Spent(owner, a));
                if (continuation && fresh) state.ExtraRound = 0;
                if (continuation) primary = false;
                Link(owner, state, a, primary);
                if (primary) Use(owner, state, a, first);
                // 只给确认为主动的囚魂登记尝试，同轮补帧按原受击宠物合并。
                if (a.SkillId == Prison && a.SkillType == 1 && executed && !a.IsMiss && a.DefenseId == Enemy(owner.Uin))
                {
                    var target = new Pet(a.DefenseId, a.DefenseIndex);
                    if (primary && target == Opponent(owner)) _prisonAttempts.TryAdd((owner, target), default);
                    FailureReduction(owner, target, a);
                }
                if (primary && !a.IsMiss && a.SkillId == Drain && Location(state) == Phase.BenchAlive) ArmBonus(state, a);
            }
            Apply(a);
        }
        foreach (var (p, state) in _souls) if (_shadow.GetValueOrDefault(p)?.Hp == 0) ClearEntry(state);
        Publish(); trace?.Invoke($"soul-chain round={_round} owners={_souls.Count}");
    }
    private void Use(Pet owner, Soul s, AttackResInfo a, bool first)
    {
        Phase phase = Location(s);
        if (Power(a.SkillId))
        {
            // 囚魂追加写的是“主动使用威力技能后”；失手也消费使用，自动续段不消费。
            s.Strike = Fact.No;
            if (!a.IsMiss && s.Bonus.Count > 0 && a.AttackAffects.Any(f => f.Id == Enemy(owner.Uin) && RealHp(f) && f.HpVar.HpV < 0))
                s.BonusMaySpent = true; // 报文未分离威力/技能固伤，不以同码固伤冒充确定已消费。
        }
        if (a.IsMiss) return;
        switch (a.SkillId)
        {
            case Codex: s.GuardEnd = _round + 6; break;
            case Prison:
                if (phase == Phase.Field && s.ExpelSpent == Fact.No) s.ExpelSpent = Fact.Yes;
                else if (phase == Phase.Unknown && s.ExpelSpent != Fact.Yes) s.ExpelSpent = Fact.Unknown;
                if (phase == Phase.BenchDead) s.Strike = Fact.Yes;
                else if (phase == Phase.Unknown) s.Strike = Fact.Unknown;
                if (first && phase is Phase.None or Phase.BenchAlive or Phase.BenchDead)
                    _targets[$"{owner}/invert/{Opponent(owner)}"] = new(owner, Opponent(owner), _round + 1, true);
                break;
            case Curse:
                // 击杀已结束当前动作时，不把尚未执行的额外回合凭描述补出来。
                if (phase == Phase.BenchAlive && EndHp(Opponent(owner), a) > 0) s.ExtraRound = _round + 1;
                break;
        }
    }
    private int EndHp(Pet p, AttackResInfo a)
    {
        int hp = _shadow.GetValueOrDefault(p)?.Hp ?? 0;
        foreach (var f in a.AttackAffects.Where(f => f.Id == p.Uin))
        { if (f.Index == p.Index && RealHp(f)) hp = f.HpVar.HpLeft; if (f.HasAllHp && f.AllSpiritsHp.Count >= p.Index) hp = f.AllSpiritsHp[p.Index - 1]; }
        return hp;
    }
    private void ArmBonus(Soul s, AttackResInfo a)
    {
        s.Bonus.Clear(); s.BonusMaySpent = false;
        var ghost = s.Ghosts.Single(); var old = _shadow.GetValueOrDefault(ghost)?.Pps;
        if (Find(ghost)?.SkillIds.Any(id => id == 0) != false)
        { foreach (int n in new[] { 10, 20, 30, 40, 50 }) s.Bonus.Add(n); return; }
        var current = a.AttackAffects.LastOrDefault(f => f.Id == ghost.Uin && f.Index == ghost.Index && f.IsPp)?.PpVar;
        if (current is { Length: >= 4 } && (old is not null || current.Any(n => n > 0))) s.Bonus.Add(10 + 10 * current.Count(n => n == 0));
        else if (old is { Length: >= 4 })
        {
            int zeros = old.Count(n => n == 0); s.Bonus.Add(10 + 10 * zeros);
            // 清空最高PP发生在回复空PP/赋予增伤之前；缺少本次幽魂快照时保留清空与否两种可能。
            if (zeros < 4) s.Bonus.Add(20 + 10 * zeros);
        }
        else foreach (int n in new[] { 10, 20, 30, 40, 50 }) s.Bonus.Add(n);
    }
    private void FailureReduction(Pet source, Pet target, AttackResInfo a)
    {
        var attempt = (Source: source, Target: target);
        if (!_prisonAttempts.TryGetValue(attempt, out var outcome) || outcome.Applied) return;
        foreach (var affect in a.AttackAffects.Where(f => f.Id == target.Uin && f.Index == target.Index))
        {
            outcome.Applied |= affect.BuffVars.Any(b => b.BuffType == 1 && b.Id is 5 or 13 or 1);
            foreach (var immune in affect.ImmunityVars.Where(i => i.ImmunityType == 2))
                outcome.Immune |= immune.TypeId switch { 5 => 1, 13 => 2, 1 => 4, _ => 0 };
        }
        _prisonAttempts[attempt] = outcome;
        string key = $"{source}/reduction/{target}";
        if (outcome.Applied)
        {
            if (_targets.TryGetValue(key, out var window) && window.End == _round + 3) _targets.Remove(key);
        }
        else if (outcome.Immune == 7) _targets[key] = new(source, target, _round + 3, false);
    }
    private void Apply(AttackResInfo a)
    {
        var occurrences = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var f in a.AttackAffects)
        {
            string sig = JsonSerializer.Serialize(new { a.OffenseId, a.OffenseIndex, a.SkillId, Affect = f });
            int n = occurrences.GetValueOrDefault(sig); occurrences[sig] = n + 1;
            if (!_deltas.Add(sig + "/" + n)) continue;
            if (_shadow.TryGetValue(new(f.Id, f.Index), out var sh))
            {
                if (RealHp(f)) sh.Hp = f.HpVar.HpLeft;
                if (f.IsPp && f.PpVar.Length >= 4 && (sh.Pps is not null || f.PpVar.Any(v => v > 0))) sh.Pps = (byte[])f.PpVar.Clone();
            }
            if (f.HasAllHp) for (int i = 0; i < Math.Min(6, f.AllSpiritsHp.Count); i++) if (_shadow.TryGetValue(new(f.Id, (byte)(i + 1)), out var other)) other.Hp = f.AllSpiritsHp[i];
        }
    }
    private void AffectBuff(BuffAffect b)
    {
        if (_deltas.Add("buff/" + JsonSerializer.Serialize(b)) && (b.HasHpReceipt()) && _shadow.TryGetValue(new(b.Id, b.Index), out var sh)) sh.Hp = b.HpVar.HpLeft;
        if (b.Other is { } other) AffectBuff(other);
    }
    private static string Flag(Fact f) => f == Fact.Yes ? "已用" : f == Fact.No ? "可用" : "?";
    private string Name(Pet p) => (p.Uin == model.MyUin ? "我方" : "对方") + "#" + p.Index + " " + (_catalog?.Spirit(Find(p)?.Id ?? 0)?.Name ?? "宠物");
    private static string PhaseText(Phase p) => p switch { Phase.None => "未选定", Phase.Field => "在场", Phase.BenchAlive => "场下存活", Phase.BenchDead => "场下阵亡", _ => "状态?" };
    private void AddGhostSummary(List<string> brief, Soul soul)
    {
        if (soul.Linked == Fact.No) { brief.Add("幽魂×"); return; }
        if (!soul.LinkCertain || soul.AwaitingRevival || soul.Ghosts.Count != 1) return;
        var ghost = soul.Ghosts.Single();
        if (!_shadow.TryGetValue(ghost, out var target)) return;
        if (_catalog?.Spirit(Find(ghost)?.Id ?? 0)?.Name is { Length: > 0 } name)
            brief.Add(MarkTipParser.GhostPrefix + name + (target.Hp == 0 ? MarkTipParser.DeadGhostSuffix : "") + "]");
        if (target.Hp > 0 && soul.ExpelSpent != Fact.Unknown)
            brief.Add(soul.ExpelSpent == Fact.Yes ? "驱逐×" : "驱逐√");
    }
    private void ClearPublished()
    {
        foreach (var sp in model.MySpirits.Concat(model.RivalSpirits)) foreach (string k in sp.TalentDisplayMarks.Keys.Where(k => k.StartsWith(Prefix, StringComparison.Ordinal)).ToArray()) sp.TalentDisplayMarks.Remove(k);
    }
    private bool Publish()
    {
        string Published() => string.Join('|', model.MySpirits.Concat(model.RivalSpirits).SelectMany(s => s.TalentDisplayMarks.Where(m => m.Key.StartsWith(Prefix, StringComparison.Ordinal))).Select(m => m.Value.ToString()));
        string before = Published(); ClearPublished(); uint now = Math.Max(_round, _decision);
        foreach (var (owner, s) in _souls)
        {
            if (Find(owner) is not { } sp) continue;
            Phase phase = Location(s); bool active = _field.GetValueOrDefault(owner.Uin) == owner.Index && _shadow.GetValueOrDefault(owner)?.Hp > 0;
            string target = s.Ghosts.Count == 0 ? PhaseText(phase) : string.Join('/', s.Ghosts.OrderBy(p => p.Index).Select(p => "#" + p.Index)) + "·" + PhaseText(phase);
            var brief = new List<string>();
            AddGhostSummary(brief, s);
            string details = "魂链：" + (Blood(owner) == Fact.No ? "未觉醒或本局未携带；" : "") + "幽魂" + target + "；全局只选一次。\n驱逐：本次在场" + Flag(s.ExpelSpent) + "（至多1次）；换下重置。";
            if (s.GuardEnd > now && active)
            {
                uint turns = s.GuardEnd - now;
                details += "\n魔典" + turns + "回合：每段减伤80（至少受1）；被动免疫诅咒/混乱/迷惑需携带本技能。";
                if (phase == Phase.BenchAlive) details += "\n场下幽魂存活：减伤为幽魂最大精力15%（80–100）；转移负面，克制/暴击威力减半并转移降低部分，可致幽魂死亡。";
                if (phase == Phase.BenchDead) { brief.Add("伤害+30%·魔攻视作+1"); details += "\n场下幽魂阵亡：任意伤害+30%，主动威力视作额外1级魔攻（最多6级）。"; }
            }
            if (s.Strike != Fact.No) { brief.Add(s.Strike == Fact.Yes ? "魂击待发120威力" : "魂击?"); details += "\n下一次主动威力后追加魂击：120威力，以幽魂主属性与强化后的优势攻击计算；双攻相等取魔法。不是固定120点伤害。"; }
            if (s.Bonus.Count > 0)
            {
                string amount = CounterValueText.Set(s.Bonus) + "%";
                brief.Add("汲魂增伤" + amount + (s.BonusMaySpent ? "（未消费时，可能已消费）" : ""));
                details += "\n下一次主动威力伤害+" + amount + (s.BonusMaySpent ? "：已见出手和伤害，但威力/附加固伤未独立确认消费。" : "（清空幽魂PP后的空PP技能数；换下清除）。");
            }
            if (s.ExtraRound >= now && s.ExtraRound != 0) brief.Add("魔咒续段1");
            details += "\n" + (phase == Phase.Field ? "幽魂在场：它对来源伤害-60%；来源威力攻击它时全技能+1PP且该次任意伤害+60%。"
                : phase == Phase.BenchAlive ? "幽魂场下存活：主动变化供养20%最大精力（≤150）；来源低于半血时主动威力吸魂20%最大精力（≤120、至少留1）。" : "");
            if (active) sp.TalentDisplayMarks[Prefix + "self"] = new("soul_chain", details, HoverOnly: true, Summary: string.Join("·", brief));
            foreach (var ghost in s.Ghosts)
            {
                if (Find(ghost) is not { } holder) continue;
                string tip = "幽魂（魂链）\n来源：" + Name(owner) + "\n当前：" + PhaseText(phase) + (active ? "" : "；来源已离场，关系保留")
                    + "\n全局仅选一次；双方换下及幽魂阵亡不抹去身份。";
                if (!s.LinkCertain) tip += "\nPP或觉醒信息不足，当前为身份候选。";
                else if (s.ClearedSlot is int slot) tip += "\n选中时清空先手值最高的第" + (slot + 1) + "格技能PP（同先手取靠左），双攻各-1；此项不在每次上场重施。";
                if (active && phase == Phase.Field) tip += "\n只对来源：你的任意伤害-60%；来源威力攻击你时该次伤害+60%且全技能回1PP。";
                if (active && s.GuardEnd > now && phase == Phase.BenchAlive) tip += "\n魔典余" + (s.GuardEnd - now) + "回合：承接来源负面强化，以及克制/暴击威力伤害降低的50%部分（可致死）。";
                holder.TalentDisplayMarks[$"{Prefix}ghost/{owner.Uin}/{owner.Index}"] = new(GhostIcon, tip, s.LinkCertain ? null : "?", HoverOnly: false, Summary: s.LinkCertain ? "幽魂" : "幽魂?");
            }
        }
        foreach (var k in _targets.Where(p => p.Value.End <= now).Select(p => p.Key).ToArray()) _targets.Remove(k);
        foreach (var (k, e) in _targets)
        {
            if (Find(e.Target) is not { } target || _shadow.GetValueOrDefault(e.Target)?.Hp is not > 0) continue;
            string remaining = (e.End - now).ToString();
            target.TalentDisplayMarks[Prefix + k] = e.Invert
                ? new(InvertIcon, "后手回血倒置\n来源：" + Name(e.Source) + "·囚魂敛雾\n仅当前回合后手回血；倒置成功另删所用技能3PP。不是禁疗。", remaining, false, "回血倒置1回合")
                : new("healing_down", "囚魂敛雾：中毒、束缚、睡眠均明确失败，回复效果降低35%\n剩余" + remaining + "回合", remaining, false, "减疗");
        }
        return before != Published();
    }
}
