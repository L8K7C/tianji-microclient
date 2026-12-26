using System.Text.Json;

namespace Tianji.Core.Combat;

/// <summary>神龙现首的不灭之印属于自身技能资源；只观察展示，不写HP/PP、强化或发包。</summary>
public sealed class ImmortalSealMechanics(CombatModel model)
{
    public const uint Skill = 2358;
    public const string Key = "immortal-seals/self", Resource = "immortal_seals";
    private readonly record struct Pet(uint Uin, byte Index);
    private readonly record struct Plan(int Remaining, bool Reborn, uint BoostRound);
    private sealed record Fatal(bool Certain, HashSet<Plan> Before, string Origin);
    private sealed class Seals
    {
        public HashSet<Plan> Plans = new() { new(2, false, 0) };
        public uint GuardEnd;
        public bool HistoryGap, MergedRevival;
    }
    private readonly Dictionary<Pet, Seals> _seals = new();
    private readonly Dictionary<Pet, int> _hp = new();
    private readonly Dictionary<Pet, Fatal> _fatal = new();
    private readonly Dictionary<uint, byte> _field = new();
    private readonly Dictionary<Pet, uint> _left = new();
    private readonly HashSet<string> _blocks = new(StringComparer.Ordinal), _effects = new(StringComparer.Ordinal);
    private readonly HashSet<uint> _actors = new();
    private readonly HashSet<Pet> _grants = new();
    private uint _round, _decision;
    private bool Known(uint u) => u != 0 && (u == model.MyUin || u == model.RivalUin);
    private SpiritState? Find(Pet p) => !Known(p.Uin) ? null
        : BattleState.Find(p.Uin == model.MyUin ? model.MySpirits : model.RivalSpirits, p.Index);
    private IEnumerable<(Pet Pet, SpiritState Spirit)> Pets()
    {
        foreach (var (u, team) in new[] { (model.MyUin, model.MySpirits), (model.RivalUin, model.RivalSpirits) })
            foreach (var s in team) yield return (new(u, (byte)s.Index), s);
    }
    public void Reset()
    {
        foreach (var (_, s) in Pets()) s.TalentDisplayMarks.Remove(Key);
        _seals.Clear(); _hp.Clear(); _fatal.Clear(); _field.Clear(); _left.Clear();
        _blocks.Clear(); _effects.Clear(); _actors.Clear(); _grants.Clear(); _round = _decision = 0;
    }
    public void Begin()
    {
        _field[model.MyUin] = (byte)model.MyActiveIndex; _field[model.RivalUin] = (byte)model.RivalActiveIndex;
        foreach (var (p, s) in Pets()) _hp[p] = s.Hp;
    }
    private bool Retired(Pet p) => _left.TryGetValue(p, out uint until) && until >= _round && _field.GetValueOrDefault(p.Uin) != p.Index;
    private void Enter(uint u, byte index, bool explicitChange = false)
    {
        if (Find(new(u, index)) is not { Id: > 0 }) return;
        byte old = _field.GetValueOrDefault(u); if (old == index) return;
        var leaving = new Pet(u, old); _seals.Remove(leaving); _fatal.Remove(leaving);
        _left[leaving] = Math.Max(_round, model.Round) + 1;
        if (explicitChange) _left.Remove(new(u, index));
        _field[u] = index;
    }
    public void OnReplace(ReplaceSpirit c) { if (_field.Count == 0) Begin(); Enter(c.Id, c.NewIndex, true); Publish(); }
    public bool BeginDecision(uint round) { _decision = Math.Max(_decision, round); return Publish(); }
    private static bool RealHp(AttackAffect f) => f.HasHpReceipt();
    private static bool Execution(AttackResInfo a) => a.IsMiss || a.MyImbuff != 0 || a.AttackAffects.Any(f => RealHp(f)
        || f.HasAllHp || f.BuffVars.Count > 0 || f.ProVars != new SpiritProps(0, 0, 0, 0, 0, 0, 0, 0));
    private void Consume(Pet p, bool uncertain)
    {
        if (!_seals.TryGetValue(p, out var state)) return;
        var next = uncertain ? new HashSet<Plan>(state.Plans) : new HashSet<Plan>();
        foreach (var plan in state.Plans)
            next.Add(plan.Remaining <= 0 ? plan : new(plan.Remaining - 1, true, plan.Reborn ? plan.BoostRound : _round + 1));
        state.Plans = next; state.MergedRevival |= uncertain;
    }
    private void Hp(Pet p, int value, int? delta, string origin, bool sealRecovery = false)
    {
        if (Find(p) is not { } spirit) return;
        int before = _hp.GetValueOrDefault(p); _hp[p] = value;
        if (!_seals.TryGetValue(p, out var state)) return;
        if (delta is < 0 && value > 0) _fatal.Remove(p);
        if (value == 0 && before > 0)
            _fatal[p] = new(delta is < 0, new(state.Plans), origin);
        else if (value > 0 && _fatal.TryGetValue(p, out var fatal))
        {
            if (origin != fatal.Origin && !sealRecovery)
            {
                _fatal.Remove(p);
                if (before == 0) Consume(p, true);
                return; // 其他技能的普通回血不能收窄旧复起候选。
            }
            // 只确认回满；部分复起、其他来源或缺最大精力时不能断言是耗印。
            state.Plans = new(fatal.Before);
            bool uncertain = !fatal.Certain || delta is not > 0 || spirit.MaxHp == 0 || value != spirit.MaxHp;
            Consume(p, uncertain);
            // 绝对快照候选后若同轮补到显式回血，仍可从原始候选收窄，不再扣第二次。
            if (delta is > 0) _fatal.Remove(p);
        }
        else if (before > 0 && delta is < 0 && -(long)delta.Value >= before
            && spirit.MaxHp > 0 && value == spirit.MaxHp)
            Consume(p, true); // 合并致命伤+回满，无独立归零：保留原值和消费候选。
    }
    public void ObserveRound(FightResult frame, CombatCatalog? catalog = null, Action<string>? trace = null)
    {
        if (frame.Round < _round || frame.Round < model.Round) return;
        if (_field.Count == 0) Begin();
        if (frame.Round != _round)
        {
            if (_round > 0 && frame.Round > _round + 1)
                foreach (var state in _seals.Values)
                {
                    state.Plans = state.Plans.SelectMany(p => Enumerable.Range(0, p.Remaining + 1)
                        .Select(n => n == p.Remaining ? p : new Plan(n, true, 0))).ToHashSet();
                    state.HistoryGap = true;
                }
            _round = frame.Round; _blocks.Clear(); _effects.Clear(); _actors.Clear(); _grants.Clear(); _fatal.Clear();
            foreach (var (p, s) in Pets()) _hp[p] = s.Hp;
            foreach (var state in _seals.Values)
                state.Plans = state.Plans.Select(p => p.BoostRound < _round ? p with { BoostRound = 0 } : p).ToHashSet();
        }
        foreach (var block in frame.Blocks)
        {
            if (block.Value is BuffAffect buff) { ObserveBuff(buff); continue; }
            if (block.Value is not AttackResInfo a || !Known(a.OffenseId) || !_blocks.Add(JsonSerializer.Serialize(a))) continue;
            var source = new Pet(a.OffenseId, a.OffenseIndex);
            if (a.SkillType == 2 && a.SkillId is >= 1 and <= 6)
            { _actors.Add(source.Uin); Enter(source.Uin, (byte)a.SkillId, true); }
            else
            {
                if (Retired(source)) continue;
                bool formal = a.SkillType is >= 1 and <= 4 && (a.SkillType != 1 || Execution(a));
                if (formal) Enter(source.Uin, source.Index);
                var target = new Pet(a.DefenseId, a.DefenseIndex);
                if (formal && target.Uin != source.Uin && !Retired(target)) Enter(target.Uin, target.Index);
                if (formal && _actors.Add(source.Uin) && a.SkillType == 1 && a.SkillId == Skill && !a.IsMiss
                    && _hp.GetValueOrDefault(source) > 0 && _grants.Add(source))
                {
                    _seals[source] = new Seals { GuardEnd = _round + 7 };
                    _fatal.Remove(source);
                }
            }
            var occurrences = new Dictionary<string, int>(StringComparer.Ordinal);
            string origin = JsonSerializer.Serialize(new { a.OffenseId, a.OffenseIndex, a.SkillId, a.DefenseId, a.DefenseIndex });
            foreach (var f in a.AttackAffects)
            {
                string sig = JsonSerializer.Serialize(new { a.OffenseId, a.OffenseIndex, a.SkillId, a.DefenseId, a.DefenseIndex,
                    f.Id, f.Index, f.HpVar });
                int n = occurrences.GetValueOrDefault(sig); occurrences[sig] = n + 1;
                bool freshHp = _effects.Add("hp/" + sig + "/" + n);
                if (RealHp(f) && freshHp) Hp(new(f.Id, f.Index), f.HpVar.HpLeft, f.HpVar.HpV, origin,
                    a.SkillId == Skill && a.SkillType == 5 && a.OffenseId == f.Id && a.OffenseIndex == f.Index);
                string absolute = JsonSerializer.Serialize(new { a.OffenseId, a.OffenseIndex, a.SkillId, f.Id, f.Index, f.AllSpiritsHp });
                if (f.HasAllHp && _effects.Add("all/" + absolute))
                    for (int i = 0; i < Math.Min(6, f.AllSpiritsHp.Count); i++)
                    {
                        // 补在旧HP行上的全队快照不能把该行承受者倒退至旧归零；其他成员仍采纳。
                        if (!freshHp && RealHp(f) && i + 1 == f.Index && f.AllSpiritsHp[i] == f.HpVar.HpLeft) continue;
                        Hp(new(f.Id, (byte)(i + 1)), f.AllSpiritsHp[i], null, origin);
                    }
            }
        }
        Publish(); trace?.Invoke($"immortal-seals round={_round} owners={_seals.Count}");
    }
    private void ObserveBuff(BuffAffect b)
    {
        if (_effects.Add("buff/" + JsonSerializer.Serialize(new { b.Id, b.Index, b.BuffId, b.IsRemove, b.HpVar }))
            && (b.HasHpReceipt())) Hp(new(b.Id, b.Index), b.HpVar.HpLeft, b.HpVar.HpV,
                $"buff/{b.Id}/{b.Index}/{b.BuffId}/{b.IsRemove}");
        if (b.Other is { } other) ObserveBuff(other);
    }
    private bool Publish()
    {
        string Snapshot() => string.Join('|', Pets().Select(p => p.Spirit.TalentDisplayMarks.GetValueOrDefault(Key)?.ToString()));
        string before = Snapshot(); foreach (var (_, s) in Pets()) s.TalentDisplayMarks.Remove(Key);
        uint now = Math.Max(_round, _decision);
        foreach (var (p, state) in _seals)
        {
            if (Find(p) is not { } spirit || _hp.GetValueOrDefault(p) <= 0 || _field.GetValueOrDefault(p.Uin) != p.Index) continue;
            int min = state.Plans.Min(s => s.Remaining), max = state.Plans.Max(s => s.Remaining);
            string count = min == max ? min.ToString() : min + "–" + max;
            string tip = $"不灭之印 {count}/2\n神龙现首实际施放后获得，不要求觉醒血脉；换下失效，防控结束不清印。\n受到致命伤后消耗1枚并回满重生；首次耗印重生仅令下回合技能先手+1。";
            string boost = "";
            var timing = state.Plans.Select(s => s.BoostRound > 0 && (s.BoostRound == now || s.BoostRound == now + 1) ? s.BoostRound : 0).Distinct().ToArray();
            if (timing.Length == 1 && timing[0] > 0) boost = timing[0] == now ? "·本回合先手+1" : "·下回合先手+1";
            else if (timing.Any(n => n > 0)) tip += "\n首次耗印及先手加成时点尚未唯一确认。";
            if (state.GuardEnd > now) tip += $"\n神龙防控余{state.GuardEnd - now}回合：自身技能提供的正面强化减半；对手给的强化不受影响。";
            if (state.MergedRevival && min != max) tip += "\n合并或非满精力复起不能唯一确认印记消费，保留范围。";
            if (state.HistoryGap) tip += "\n缺少历史回合，印记数保留范围。";
            spirit.TalentDisplayMarks[Key] = new(Resource, tip + (boost.Length > 0 ? "\n" + boost[1..] : ""), count,
                HoverOnly: true, Summary: $"不灭{count}/2" + boost)
                { ResourceLayers = min == max ? min : null };
        }
        return before != Snapshot();
    }
}
