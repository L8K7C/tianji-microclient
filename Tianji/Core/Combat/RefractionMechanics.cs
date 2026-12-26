using System.Text.Json;
using System.Text.RegularExpressions;

namespace Tianji.Core.Combat;

/// <summary>伊里斯／伊莉斯：只观察折射资源；不改真实强化、伤害、HP或PP。</summary>
public sealed class RefractionMechanics
{
    public const ushort Talent = 132;
    public const uint Iris = 3422, Ilis = 3423, Rainbow = 3938, Cloud = 3939, Light = 3940, Sky = 3941;
    private const string Prefix = "refraction/";
    private readonly CombatModel _model;
    private readonly record struct Pet(uint Uin, byte Index);
    private readonly record struct Plan(int Glow, int Refracted);
    private readonly Dictionary<Pet, HashSet<Plan>> _states = new();
    private readonly Dictionary<Pet, HashSet<Plan>> _gainBase = new();
    private readonly Dictionary<uint, byte> _field = new();
    private readonly Dictionary<Pet, int> _hp = new();
    private readonly HashSet<Pet> _entered = new();
    private readonly HashSet<string> _blocks = new(StringComparer.Ordinal), _effects = new(StringComparer.Ordinal);
    private readonly HashSet<uint> _actors = new();
    private readonly Dictionary<(Pet Pet, uint Skill), uint> _chains = new();
    // 效果补帧仍处理；同一动作头只校正一次在场位，续段不能让离场宠返场。
    private readonly HashSet<string> _entryHeads = new(StringComparer.Ordinal);
    private readonly Dictionary<Pet, uint> _explicitLeft = new();
    private CombatCatalog? _catalog;
    private uint _round;
    private bool _fromStart, _entryHistoryComplete;

    public RefractionMechanics(CombatModel model) => _model = model;
    private bool Known(uint uid) => uid != 0 && (uid == _model.MyUin || uid == _model.RivalUin);
    private SpiritState? Find(Pet p) => p.Uin == _model.MyUin ? BattleState.Find(_model.MySpirits, p.Index)
        : p.Uin == _model.RivalUin ? BattleState.Find(_model.RivalSpirits, p.Index) : null;
    private bool Eligible(Pet p) => Find(p) is { } s && (BloodRules.HasAwakenedTalent(s, Talent)
        || p.Uin == _model.RivalUin && s.TalentId == 0 && s.Id is Iris or Ilis);
    private bool Assumed(Pet p) => Find(p) is { TalentId: 0 };
    private static bool Executed(AttackResInfo a) => a.IsMiss || a.AttackAffects.Count > 0;
    private void Ensure(Pet p)
    {
        if (_states.ContainsKey(p) || !Eligible(p)) return;
        _states[p] = _fromStart ? new() { new(0, 0) }
            : (from n in Enumerable.Range(0, 7) from r in Enumerable.Range(0, 4) select new Plan(r == 3 ? -1 : n, r)).ToHashSet();
    }
    public void Reset()
    {
        _entryHeads.Clear(); _explicitLeft.Clear(); ClearPublished(); _states.Clear(); _gainBase.Clear(); _field.Clear(); _hp.Clear(); _entered.Clear();
        _blocks.Clear(); _effects.Clear(); _actors.Clear(); _chains.Clear(); _round = 0; _fromStart = _entryHistoryComplete = false; _catalog = null;
    }
    public void Begin()
    {
        _fromStart = _entryHistoryComplete = true;
        foreach (var (uid, team) in new[] { (_model.MyUin, _model.MySpirits), (_model.RivalUin, _model.RivalSpirits) })
            foreach (var s in team) { var p = new Pet(uid, (byte)s.Index); _hp[p] = s.Hp; Ensure(p); }
        Enter(_model.MyUin, (byte)_model.MyActiveIndex); Enter(_model.RivalUin, (byte)_model.RivalActiveIndex); Publish();
    }
    private void Enter(uint uid, byte index)
    {
        if (!Known(uid) || index is < 1 or > 6) return;
        _field[uid] = index; var p = new Pet(uid, index); _entered.Add(p); Ensure(p);
    }
    private bool DepartedAction(AttackResInfo a) => a.SkillType != 2
        && _explicitLeft.ContainsKey(new(a.OffenseId, a.OffenseIndex))
        && _field.GetValueOrDefault(a.OffenseId) != a.OffenseIndex;
    private void ExplicitEnter(uint uid, byte oldIndex, byte newIndex)
    {
        if (!Known(uid) || newIndex is < 1 or > 6) return;
        // Replace通知可能早于该自然轮首帧；至少覆盖当前/下一自然轮，不能在首帧到达时清掉。
        if (oldIndex == newIndex) oldIndex = _field.GetValueOrDefault(uid);
        if (oldIndex > 0 && oldIndex != newIndex) _explicitLeft[new(uid, oldIndex)] = Math.Max(_round, _model.Round) + 1;
        _explicitLeft.Remove(new(uid, newIndex));
        Enter(uid, newIndex);
    }
    public void OnReplace(ReplaceSpirit cs) { ExplicitEnter(cs.Id, cs.OldIndex, cs.NewIndex); Publish(); }
    internal byte FieldIndex(uint uid) => _field.GetValueOrDefault(uid);
    public bool BeginDecision(uint round) => Publish();
    private static Plan Gain(Plan p) => p.Refracted >= 3 ? p with { Glow = -1 } // 已满3次后的光彩上限/清空规则未公开，不能编造7层封顶。
        : p.Glow >= 6 ? new(0, p.Refracted + 1) : p with { Glow = p.Glow + 1 };
    private void Credit(uint uid, bool certain)
    {
        foreach (var p in _states.Keys.Where(p => p.Uin == uid && _field.GetValueOrDefault(uid) != p.Index && _hp.GetValueOrDefault(p) > 0).ToArray())
        {
            if (!_gainBase.TryGetValue(p, out var baseline)) _gainBase[p] = baseline = new(_states[p]);
            var next = baseline.Select(Gain).ToHashSet();
            if (!certain || Assumed(p)) next.UnionWith(baseline);
            _states[p] = next;
        }
    }
    private void RestoreCredit(uint uid)
    {
        foreach (var (pet, baseline) in _gainBase.Where(x => x.Key.Uin == uid)) _states[pet] = new(baseline);
    }
    private int ChainLength(AttackResInfo a)
    {
        if (a.SkillId == 2434) return 4;
        if (a.SkillId is 3491 or 3911) return 3;
        if (a.SkillId == 3268) return Math.Clamp(2 + (a.OffenseId == _model.MyUin ? _model.RivalSpirits : _model.MySpirits).Sum(s => s.GangB), 2, 5);
        var m = Regex.Match(_catalog?.Skill(a.SkillId)?.Description ?? "", @"连续\s*([2-9二三四五六七八九])\s*回合发动");
        if (!m.Success) return 0;
        char n = m.Groups[1].Value[0]; return char.IsAsciiDigit(n) ? n - '0' : "〇一二三四五六七八九".IndexOf(n);
    }
    public void ObserveRound(FightResult result, CombatCatalog? cat, Action<string>? trace = null,
        Func<AttackResInfo, int, bool>? confirmedContinuation = null)
    {
        if (result.Round < _round || result.Round < _model.Round) return;
        if (_states.Count == 0 && !_model.MySpirits.Concat(_model.RivalSpirits).Any(s => s.TalentId == Talent || s.Id is Iris or Ilis)) return;
        _catalog = cat ?? _catalog;
        if (_field.Count == 0) { Enter(_model.MyUin, (byte)_model.MyActiveIndex); Enter(_model.RivalUin, (byte)_model.RivalActiveIndex); }
        if (result.Round != _round)
        {
            if (result.Round - _round > 1) _entryHistoryComplete = false;
            _entryHeads.Clear();
            foreach (var departed in _explicitLeft.Where(x => x.Value < result.Round).Select(x => x.Key).ToArray()) _explicitLeft.Remove(departed);
            _round = result.Round; _blocks.Clear(); _effects.Clear(); _actors.Clear(); _gainBase.Clear();
            foreach (var (uid, team) in new[] { (_model.MyUin, _model.MySpirits), (_model.RivalUin, _model.RivalSpirits) })
                foreach (var s in team) { var p = new Pet(uid, (byte)s.Index); _hp[p] = s.Hp; Ensure(p); }
        }
        int attackOrder = 0;
        foreach (var block in result.Blocks)
        {
            if (block.Value is BuffAffect b) { UpdateHp(b.Id, b.Index, b.HpVar, b.HasHpReceipt()); if (b.Other is { } other) UpdateHp(other.Id, other.Index, other.HpVar, other.HasHpReceipt()); continue; }
            if (block.Value is not AttackResInfo a) continue;
            attackOrder++;
            if (!Known(a.OffenseId) || !_blocks.Add(JsonSerializer.Serialize(a))) continue;
            // 已确认的 type1 续段仍可包含有效HP，跳过主动与登场判定即可。
            bool isContinuation = a.SkillType == 1 && confirmedContinuation?.Invoke(a, attackOrder) == true;
            var p = new Pet(a.OffenseId, a.OffenseIndex);
            if (!isContinuation && a.SkillType != 5 && _entryHeads.Add(JsonSerializer.Serialize(new {
                a.OffenseId, a.OffenseIndex, a.SkillType, a.SkillId, a.DefenseId, a.DefenseIndex })))
            {
                if (a.SkillType == 2)
                { if (a.SkillId is >= 1 and <= 6) ExplicitEnter(a.OffenseId, a.OffenseIndex, (byte)a.SkillId); }
                else if (!_explicitLeft.ContainsKey(new(a.OffenseId, a.OffenseIndex))) Enter(a.OffenseId, a.OffenseIndex);
                if (!_explicitLeft.ContainsKey(new(a.DefenseId, a.DefenseIndex))) Enter(a.DefenseId, a.DefenseIndex);
            }
            if (!isContinuation && !DepartedAction(a) && a.SkillType is >= 1 and <= 4 && (a.SkillType != 1 || Executed(a)) && !_actors.Contains(a.OffenseId))
            {
                bool ongoing = a.SkillType == 1 && _chains.TryGetValue((p, a.SkillId), out var end) && end >= _round;
                bool otherPrimary = ongoing && result.Blocks.Select(x => x.Value).OfType<AttackResInfo>().Any(x => x.OffenseId == a.OffenseId
                    && x.SkillType is >= 1 and <= 4 && (x.SkillType != 1 || Executed(x)) && (x.SkillId != a.SkillId || x.SkillType != 1));
                if (!otherPrimary)
                {
                    var skill = _catalog?.Skill(a.SkillId);
                    if (a.SkillType == 1)
                    {
                        bool power = skill?.DamageType is 1 or 2 || a.SkillId is Cloud or Light or Sky;
                        if (power || skill is null && a.SkillId != Rainbow) Credit(a.OffenseId, power && !ongoing);
                        else if (!ongoing) RestoreCredit(a.OffenseId);
                    }
                    if (!ongoing)
                    {
                        if (a.SkillType != 1) RestoreCredit(a.OffenseId);
                        _actors.Add(a.OffenseId);
                        if (a.SkillType == 1 && ChainLength(a) is int length && length > 1) _chains[(p, a.SkillId)] = _round + (uint)length - 1;
                    }
                }
            }
            foreach (var af in a.AttackAffects)
            {
                string key = JsonSerializer.Serialize(new { a.OffenseId, a.OffenseIndex, a.SkillType, a.SkillId, af.Id, af.Index, af.IsPp, af.HpVar, af.HasAllHp, af.AllSpiritsHp });
                if (!_effects.Add(key)) continue;
                UpdateHp(af.Id, af.Index, af.HpVar, af.HasHpReceipt());
                if (af.HasAllHp) for (int i = 0; i < Math.Min(6, af.AllSpiritsHp.Count); i++) _hp[new(af.Id, (byte)(i + 1))] = af.AllSpiritsHp[i];
            }
        }
        Publish(); trace?.Invoke($"refraction round={_round} sources={_states.Count}");
    }
    private void UpdateHp(uint uid, byte i, HpVar hp, bool hasHp)
    { if (hasHp) _hp[new(uid, i)] = hp.HpLeft; }
    private static string Range(IEnumerable<int> values)
    {
        var a = values.Distinct().Order().ToArray();
        return a[0] < 0 ? "待确认（已满3次，后续光彩规则未公开）" : a.Length == 1 ? a[0].ToString() : $"{a[0]}～{a[^1]}（待确认）";
    }
    public (int GlowMin, int GlowMax, int TimesMin, int TimesMax)? Read(uint uid, byte index)
    { return _states.TryGetValue(new(uid, index), out var s) ? (s.Min(x => x.Glow), s.Max(x => x.Glow), s.Min(x => x.Refracted), s.Max(x => x.Refracted)) : null; }
    private void ClearPublished()
    {
        foreach (var sp in _model.MySpirits.Concat(_model.RivalSpirits))
            foreach (var key in sp.TalentDisplayMarks.Keys.Where(k => k.StartsWith(Prefix, StringComparison.Ordinal)).ToArray()) sp.TalentDisplayMarks.Remove(key);
    }
    private int[]? Features(Pet pet) => Find(pet) is { Id: > 0 } sp ? _catalog?.Spirit(sp.Id)?.Features : null;
    private static bool KnownFeatures(int[]? features) =>
        features is { Length: > 0 } && features.All(id => id >= 1 && id <= AttrChart.Names.Length);

    private bool Publish()
    {
        string before = string.Join('|', _states.Keys.Select(p => Find(p)?.TalentDisplayMarks.GetValueOrDefault(Prefix + "self")?.Tip));
        ClearPublished();
        foreach (var (p, s) in _states)
        {
            var sp = Find(p); if (sp is null) continue;
            var teammates = _entered.Where(x => x.Uin == p.Uin && x != p).Select(Features).ToArray();
            var attributes = teammates.SelectMany(types => types ?? Array.Empty<int>())
                .Where(id => id is >= 1 and <= 18).Distinct().Order().ToArray();
            bool complete = _entryHistoryComplete && teammates.All(KnownFeatures);
            string text = $"光彩：{Range(s.Select(x => x.Glow))}层\n折射：{Range(s.Select(x => x.Refracted))} / 3次（全局保留）";
            text += $"\n折射回复效果加成：+{Range(s.Select(x => x.Refracted * 5))}%\n主动威力技能加成：+{Range(s.Select(x => x.Refracted * 30))}点威力。";
            text += "\n第1/2/3次折射依次获得魔攻/速度/双防强化；再次登场对应等级不足1时置为1。实际等级仍读取服务端。";
            text += "\n自身在场下存活时，队友每次主动使用威力技能获得1光彩，7层清空并折射；续段不当成新主动。";
            text += $"\n已观察登场队友：{teammates.Length}只；已确认的非神属性：" + (attributes.Length > 0
                ? string.Join('/', attributes.Select(AttrChart.Name)) : complete ? "无" : "待确认");
            text += "\n折射≥1次后，主动光系技能才使用已登场队友属性关系并重置对手正强化；最多达2倍克制，克制效果可无视星云。记录只放自身血脉，不给对手画常驻减益。";
            if (Assumed(p)) text += "\n对方血脉未公开：以上保留携带/未携带候选。";
            var observedGlow = s.Where(x => x.Glow >= 0).Select(x => x.Glow).ToArray();
            string glow = CounterValueText.Set(observedGlow);
            if (s.Any(x => x.Glow < 0)) glow = (observedGlow.Length == 0 ? "" : glow + "或") + "满折射后未记录";
            string summary = (Assumed(p) ? "携带时·" : "") + "光彩" + glow + "·折射" + CounterValueText.Fraction(s.Select(x => x.Refracted), 3);
            if (!Assumed(p) && s.All(plan => plan.Refracted >= 1))
            {
                uint opponent = p.Uin == _model.MyUin ? _model.RivalUin : _model.MyUin;
                var target = new Pet(opponent, FieldIndex(opponent));
                var defense = Features(target);
                string fields = complete ? "属性[" + (attributes.Length == 0 ? "无" : string.Join("、", attributes.Select(AttrChart.Name))) + "]" : "";
                if (defense is { Length: > 0 } && _hp.GetValueOrDefault(target) > 0)
                {
                    // 主副属性任一命中就到两倍上限。其它抵抗面不抵消这一次克制。
                    bool effective = attributes.Any(atk => defense.Any(def => AttrChart.Of(atk, def) > 0));
                    if (effective || complete && KnownFeatures(defense))
                        fields += (fields.Length > 0 ? "·" : "") + (effective ? "修正克制(+1)" : "修正(0)");
                }
                if (fields.Length > 0) { summary += "·" + fields; text += "\n主动光系技能：" + fields; }
            }
            sp.TalentDisplayMarks[Prefix + "self"] = new("refraction", text, Summary: summary)
            {
                ResourceLayers = TalentDisplayMark.Consensus(s.Select(v => (int)v.Glow)),
                SecondaryLayers = TalentDisplayMark.Consensus(s.Select(v => (int)v.Refracted))
            };
        }
        return before != string.Join('|', _states.Keys.Select(p => Find(p)?.TalentDisplayMarks.GetValueOrDefault(Prefix + "self")?.Tip));
    }
}
