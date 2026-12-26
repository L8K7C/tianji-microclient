using System.Text.Json;
using System.Text.RegularExpressions;

namespace Tianji.Core.Combat;

/// <summary>伊西希斯的望月与在场期间血脉加成。只写展示，不模拟服务端战斗效果。</summary>
public sealed class MoonFluxMechanics
{
    public const uint Species = 3219, Oath = 3378, Snow = 3379, Cloud = 3380, Heal = 3381, Blossom = 3382;
    public const ushort Talent = 91;
    private const string Prefix = "moon/";
    private const int SnowHealing = 50;
    private const byte Burn = 3;
    private const uint MoYilaiNpc = 10176;
    private readonly CombatModel _model;
    private readonly record struct Pet(uint Uin, byte Index);
    private readonly record struct Plan(int Moon, int Power, int Solid, int HealDown, bool Revived, bool Priority);
    private sealed class Own
    {
        public HashSet<Plan> Plans = new() { new(0, 0, 0, 0, false, false) };
        public uint OathUntil, ObservedOathStart, LastOathNotice;
        public bool DeathSeen, UnseenControl;
    }
    private sealed record Reduction(Pet Source, Pet Target, uint Start, uint End, int Flat, bool Certain);
    private readonly Dictionary<Pet, Own> _states = new();
    private readonly Dictionary<uint, byte> _field = new();
    private readonly Dictionary<Pet, int> _hp = new();
    private readonly Dictionary<(string Mark, uint Window), Reduction> _reductions = new();
    private readonly HashSet<string> _blocks = new(StringComparer.Ordinal), _effects = new(StringComparer.Ordinal);
    private readonly HashSet<uint> _actors = new();
    private readonly HashSet<Pet> _oathPower = new(), _oathControl = new();
    private readonly HashSet<(Pet Source, int Flat)> _snowHealingSettled = new();
    private readonly Dictionary<uint, byte> _order = new();
    private readonly Dictionary<(Pet Pet, uint Skill), uint> _chains = new();
    // 效果补帧仍处理；同一动作头只校正一次在场位，续段不能让离场宠返场。
    private readonly HashSet<string> _entryHeads = new(StringComparer.Ordinal);
    private readonly Dictionary<Pet, uint> _explicitLeft = new();
    private readonly List<ContinuationEffectNotice> _notices = new();
    private CombatCatalog? _catalog;
    private ContinuationCutoff? _cutoff;
    private uint _round, _decision;
    private int _weather;
    private uint _weatherEnd;
    private bool _fromStart;

    public MoonFluxMechanics(CombatModel model) => _model = model;
    private bool Known(uint uid) => uid != 0 && (uid == _model.MyUin || uid == _model.RivalUin);
    private SpiritState? Find(Pet p) => p.Uin == _model.MyUin ? BattleState.Find(_model.MySpirits, p.Index)
        : p.Uin == _model.RivalUin ? BattleState.Find(_model.RivalSpirits, p.Index) : null;
    private bool Blood(Pet p) => Find(p) is { } s && BloodRules.HasAwakenedTalent(s, Talent);
    private bool PossibleBlood(Pet p) => Blood(p) || p.Uin == _model.RivalUin && Find(p) is { Id: Species, TalentId: 0 };
    private bool Relevant(Pet p) => Find(p) is { } s && (s.Id == Species || BloodRules.HasAwakenedTalent(s, Talent)
        || s.SkillIds.Any(x => (uint)x is >= Oath and <= Blossom));
    private static bool Executed(AttackResInfo a) => a.IsMiss || a.AttackAffects.Count > 0
        // 20261128/142503 R26 誓约没有效果项，仍有主动成功与冰雹七轮，R27 引雪回4。
        || a is { SkillType: 1, SkillId: Oath, IsHurt: true, Weather: 3, SkillBgFlag: 7 };
    private Own? Ensure(Pet p)
    {
        if (!Relevant(p)) return null;
        if (!_states.TryGetValue(p, out var s))
        {
            s = new(); _states[p] = s;
            if (!_fromStart) s.Plans = (from n in Enumerable.Range(0, 6) from power in Enumerable.Range(0, 4)
                from solid in Enumerable.Range(0, 4) from heal in Enumerable.Range(0, 6) from revived in new[] { false, true }
                select new Plan(n, power, solid, heal, revived, false)).ToHashSet();
        }
        return s;
    }
    public void Reset()
    {
        _entryHeads.Clear(); _explicitLeft.Clear(); ClearPublished(); _states.Clear(); _field.Clear(); _hp.Clear(); _reductions.Clear(); _blocks.Clear(); _effects.Clear();
        _actors.Clear(); _oathPower.Clear(); _oathControl.Clear(); _order.Clear(); _chains.Clear(); _round = _decision = _weatherEnd = 0;
        _notices.Clear(); _snowHealingSettled.Clear();
        _weather = 0; _fromStart = false; _catalog = null;
    }
    public void Begin()
    {
        _fromStart = true;
        foreach (var (uid, team) in new[] { (_model.MyUin, _model.MySpirits), (_model.RivalUin, _model.RivalSpirits) })
            foreach (var sp in team) { var p = new Pet(uid, (byte)sp.Index); _hp[p] = sp.Hp; Ensure(p); }
        _weather = _model.State.WeatherId; _weatherEnd = _model.State.WeatherEndRound;
        Enter(_model.MyUin, (byte)_model.MyActiveIndex); Enter(_model.RivalUin, (byte)_model.RivalActiveIndex); Publish();
    }
    private void Enter(uint uid, byte i)
    {
        if (!Known(uid) || i is < 1 or > 6 || Find(new(uid, i)) is not { Id: > 0 }) return;
        byte old = _field.GetValueOrDefault(uid);
        if (old == i) return;
        if (old > 0 && _states.TryGetValue(new(uid, old), out var s))
        {
            // 截图明确：望月、累计威力/固伤/自身降疗换下重置，首次复起的+30为全局保留。
            int moon = _weather == 3 && _weatherEnd > Math.Max(_round, _decision) ? 2 : 0;
            s.Plans = s.Plans.Select(p => p with { Moon = moon, Power = 0, Solid = 0, HealDown = 0, Priority = false }).ToHashSet(); s.OathUntil = 0;
            s.ObservedOathStart = 0;
        }
        _field[uid] = i; Ensure(new(uid, i));
    }
    private bool DepartedAction(AttackResInfo a) => a.SkillType != 2
        && _explicitLeft.ContainsKey(new(a.OffenseId, a.OffenseIndex))
        && _field.GetValueOrDefault(a.OffenseId) != a.OffenseIndex;
    private void ExplicitEnter(uint uid, byte oldIndex, byte newIndex)
    {
        if (!Known(uid) || newIndex is < 1 or > 6 || Find(new(uid, newIndex)) is not { Id: > 0 }) return;
        // Replace通知可能早于该自然轮首帧；至少覆盖当前/下一自然轮，不能在首帧到达时清掉。
        if (oldIndex != newIndex) _explicitLeft[new(uid, oldIndex)] = Math.Max(_round, _model.Round) + 1;
        _explicitLeft.Remove(new(uid, newIndex));
        Enter(uid, newIndex);
    }
    public void OnReplace(ReplaceSpirit cs)
    {
        if (!_field.ContainsKey(cs.Id)) _field[cs.Id] = cs.OldIndex;
        _weather = _model.State.WeatherId; _weatherEnd = _model.State.WeatherEndRound;
        ExplicitEnter(cs.Id, cs.OldIndex, cs.NewIndex); Publish();
    }
    internal byte FieldIndex(uint uid) => _field.GetValueOrDefault(uid);
    public bool BeginDecision(uint round)
    {
        _decision = Math.Max(_decision, round);
        return Publish();
    }

    internal void RefreshDisplay() => Publish();
    internal RecoverySource? ReadReduction(string key)
    {
        uint now = Math.Max(_round, _decision);
        var best = _reductions.Where(p => p.Key.Mark == key && p.Value.Certain && p.Value.End > now
            && !ReductionSourceDefeated(p.Value.Source)).Select(p => p.Value).MinBy(r => r.Start);
        return best == null ? null : new(best.Source.Uin, best.Source.Index, Snow,
            best.End - Math.Max(now, best.Start), flatDelta: -best.Flat, starts: best.Start);
    }
    private void Map(Pet p, Own s, Func<Plan, Plan> change, bool bloodOnly = false)
    {
        var changed = s.Plans.Select(change).ToHashSet();
        if (bloodOnly && !Blood(p)) { if (!PossibleBlood(p)) return; changed.UnionWith(s.Plans); }
        s.Plans = changed;
    }
    private void Reduce(Pet source, Pet target, uint start, uint end, int flat, bool certain)
    {
        if (Find(target) is null) return;
        string key = $"{Prefix}healing/{source.Uin}/{source.Index}/{target.Uin}/{target.Index}/{flat}";
        // 下一回合才生效的100点可与本轮的100点并存；50点仍刷新原来的窗口。
        uint window = flat == 100 ? start : 0;
        _reductions[(key, window)] = new(source, target, start, end, flat, certain);
    }

    private bool ReductionSourceDefeated(Pet source) => Find(source) is { MaxHp: > 0 } spirit
        && _hp.GetValueOrDefault(source, spirit.Hp) == 0;

    public void ObserveRound(FightResult result, CombatCatalog? cat, Action<string>? trace = null)
    {
        _notices.Clear();
        if (result.Round < _round || result.Round < _model.Round) return;
        if (_states.Count == 0 && _reductions.Count == 0 && !_model.MySpirits.Concat(_model.RivalSpirits).Any(s => s.TalentId == Talent || s.Id == Species || s.SkillIds.Any(id => (uint)id is >= Oath and <= Blossom))) return;
        _catalog = cat ?? _catalog;
        if (_field.Count == 0) { Enter(_model.MyUin, (byte)_model.MyActiveIndex); Enter(_model.RivalUin, (byte)_model.RivalActiveIndex); }
        if (result.Round != _round)
        {
            if (_round > 0 && result.Round != _round + 1)
                foreach (var old in _states.Values) old.ObservedOathStart = 0;
            _entryHeads.Clear();
            foreach (var departed in _explicitLeft.Where(x => x.Value < result.Round).Select(x => x.Key).ToArray()) _explicitLeft.Remove(departed);
            _round = result.Round; _actors.Clear(); _blocks.Clear(); _effects.Clear(); _oathPower.Clear(); _oathControl.Clear(); _order.Clear();
            _snowHealingSettled.Clear();
            _weather = _model.State.WeatherEndRound > _round ? _model.State.WeatherId : 0; _weatherEnd = _model.State.WeatherEndRound;
            foreach (var (uid, team) in new[] { (_model.MyUin, _model.MySpirits), (_model.RivalUin, _model.RivalSpirits) })
                foreach (var sp in team) _hp[new(uid, (byte)sp.Index)] = sp.Hp;
            // 同轮归零后还可能收到首次复起的回执。新回合开始仍阵亡时才丢弃旧窗口。
            foreach (var key in _reductions.Where(x => ReductionSourceDefeated(x.Value.Source)).Select(x => x.Key).ToArray())
                _reductions.Remove(key);
        }
        _cutoff = result.ReportCutoff;
        ObserveSnowHealingSettlements(result);
        int attackOrder = 0;
        foreach (var block in result.Blocks)
        {
            if (block.Value is BuffAffect b) { Hp(new(b.Id, b.Index), b.HpVar, b); if (b.Other is { } other) Hp(new(other.Id, other.Index), other.HpVar, other); continue; }
            if (block.Value is not AttackResInfo a) continue;
            attackOrder++;
            if (!Known(a.OffenseId) || !_blocks.Add(JsonSerializer.Serialize(a))) continue;
            if (a.SkillType != 5 && _entryHeads.Add(JsonSerializer.Serialize(new {
                a.OffenseId, a.OffenseIndex, a.SkillType, a.SkillId, a.DefenseId, a.DefenseIndex })))
            {
                if (a.SkillType == 2)
                { if (a.SkillId is >= 1 and <= 6) ExplicitEnter(a.OffenseId, a.OffenseIndex, (byte)a.SkillId); }
                else if (!_explicitLeft.ContainsKey(new(a.OffenseId, a.OffenseIndex))) Enter(a.OffenseId, a.OffenseIndex);
                if (!_explicitLeft.ContainsKey(new(a.DefenseId, a.DefenseIndex))) Enter(a.DefenseId, a.DefenseIndex);
            }
            var p = new Pet(a.OffenseId, a.OffenseIndex); var target = new Pet(a.DefenseId, a.DefenseIndex);
            var state = Ensure(p); var skill = _catalog?.Skill(a.SkillId);
            bool continuing = a.SkillType == 1 && _chains.TryGetValue((p, a.SkillId), out uint until) && until >= _round;
            bool active = !DepartedAction(a) && !continuing && a.SkillType is >= 1 and <= 4 && (a.SkillType != 1 || Executed(a)) && _actors.Add(a.OffenseId);
            if (active && a.SkillType == 1 && ChainLength(a) is int length && length > 1) _chains[(p, a.SkillId)] = _round + (uint)length - 1;
            if (active) _order[a.OffenseId] = (byte)(_order.Count + 1);
            bool cast = active && a.SkillType == 1;
            bool cloudAtFullHealth = cast && a.SkillId == Cloud && Find(p) is { MaxHp: > 0 } caster
                && _hp.GetValueOrDefault(p) == caster.MaxHp;
            // 必中的本宠专属技能按已执行判定。云行非必中，miss不施加命中后效果。
            if (cast && state is not null)
            {
                if (PowerSkill(a.SkillId)) Map(p, state, x => x with { Priority = false });
                if (a.SkillId == Oath)
                {
                    Map(p, state, x => x with { Moon = 5 }); state.OathUntil = _round + 7; _weather = 3; _weatherEnd = _round + 7;
                    state.ObservedOathStart = a is { IsHurt: true, IsMiss: false, Weather: 3, SkillBgFlag: 7 } ? _round : 0;
                }
                if (a.SkillId == Snow)
                {
                    bool knownHp = _hp.TryGetValue(p, out int ownHp) && (ownHp > 0 || Find(p)?.MaxHp > 0) && _hp.TryGetValue(target, out int foeHp) && (foeHp > 0 || Find(target)?.MaxHp > 0);
                    if (!knownHp || ownHp < _hp.GetValueOrDefault(target))
                        Reduce(p, target, _round + 1, _round + 4, SnowHealing, knownHp);
                    var before = state.Plans;
                    bool canLast = before.Any(x => x.Moon is 1 or 2), mustLast = before.All(x => x.Moon is 1 or 2);
                    Map(p, state, x => x with { Moon = Math.Max(0, x.Moon - 1) });
                    // 引雪提示回复不受增减疗影响；与同招冰雹时长交叉核对后筛掉旧消费候选。
                    var indicators = a.AttackAffects.TakeWhile(f => !(f.Id == target.Uin && f.Index == target.Index
                            && f.HpVar.HitTimes > 0 && f.HpVar.HpV < 0))
                        .Where(f => f.Id == p.Uin && f.Index == p.Index && !f.IsPp && f.HpVar.HitTimes == 1
                            && f.HpVar.HpV is >= 0 and <= 4).ToArray();
                    int? moonRead = a.Weather == 3 && a.SkillBgFlag is >= 2 and <= 4 ? a.SkillBgFlag : null;
                    if (a.Weather == 3 && indicators.Length == 1 && Math.Max(1, (int)indicators[0].HpVar.HpV) == a.SkillBgFlag)
                        moonRead = indicators[0].HpVar.HpV;
                    if (moonRead is { } moon)
                    {
                        var matching = state.Plans.Where(x => x.Moon == moon).ToHashSet();
                        if (matching.Count > 0)
                        {
                            state.Plans = matching; state.UnseenControl = false;
                            var origins = before.Where(x => Math.Max(0, x.Moon - 1) == moon).ToArray();
                            canLast = origins.Any(x => x.Moon is 1 or 2);
                            mustLast = origins.All(x => x.Moon is 1 or 2);
                        }
                        else if (moon > 0 && a.IsHurt && !a.IsMiss && a.Weather == 3 && a.SkillBgFlag == moon && indicators.Length == 1
                            && indicators[0].HpVar.HpV == moon && indicators[0].HpVar.HpLeft >= moon
                            && target.Uin != p.Uin && a.AttackAffects.Any(f => f.Id == target.Uin && f.Index == target.Index
                                && f.HpVar is { HitTimes: > 0, HpV: < 0 }))
                        {
                            // 20261219/120147 R5：引雪伤害前本人回1，冰雹1轮，对手归零。
                            // 两项一致才纠正旧推算。读到的是消费后的值，不能再扣一次或据此重置其他资源。
                            Map(p, state, x => x with { Moon = moon });
                            state.UnseenControl = false;
                            canLast = mustLast = moon == 1;
                        }
                    }
                    if (canLast) Reduce(p, target, _round + 1, _round + 2, 100, mustLast);
                }
                if (a.SkillId == Blossom)
                {
                    bool clear = _weather != 0 && _weather != 3 && _weatherEnd > _round;
                    if (clear)
                    {
                        bool any = state.Plans.Any(x => x.Moon > 0);
                        Map(p, state, x => x with { Moon = Math.Max(0, x.Moon - 1) });
                        if (any) { _weather = 0; _weatherEnd = 0; }
                    }
                    Map(p, state, x => x with { Priority = true });
                }
            }
            int revivalCurse = -1;
            for (int effectIndex = 0; effectIndex < a.AttackAffects.Count; effectIndex++)
            {
                var af = a.AttackAffects[effectIndex];
                string key = JsonSerializer.Serialize(new { a.OffenseId, a.OffenseIndex, a.SkillType, a.SkillId, af.Id, af.Index, af.IsPp, af.HpVar, af.BuffVars, af.HasAllHp, af.AllSpiritsHp });
                if (!_effects.Add(key)) continue;
                var hit = new Pet(af.Id, af.Index); var victim = Ensure(hit);
                if (victim is not null && af.Id != a.OffenseId && victim.OathUntil > _round && a.SkillType is 1 or 5)
                {
                    // 20261218/221935 R11：暝行掠辰续段打至0，复起150并自咒。
                    // 这条诅咒不来自恐惧转换；同招更早的真实受控、克制威力仍分别结算。
                    if (revivalCurse < 0 && hit == target && PossibleBlood(hit)
                        && af.HpVar is { HpV: < 0, HpLeft: 0 } && (af.HpVar.HitTimes > 0 || !af.IsPp))
                        revivalCurse = CombatRules.MoonRevivalCurseIndex(a.AttackAffects, effectIndex);
                    if (skill?.DamageType is 1 or 2 && skill.Property is 2 or 7 or 13 or 17 or 19 or 20 or 21
                        && (af.HpVar.HitTimes > 0 || !af.IsPp) && af.HpVar.HpV < 0 && _oathPower.Add(hit))
                    {
                        // 225332 R2/R11：谎言剧幕的真实威力伤害后紧跟望月回复，技能本身只回施放者。
                        bool powerReceipt = a.SkillId == LieMarkMechanics.Drama && af.RestrainType is (-3 or -2 or 1 or 2 or 3)
                            && af.HpVar is { HitTimes: 1, HpLeft: > 0 }
                            && HasOathRecovery(a, hit, victim, effectIndex + 1);
                        if (powerReceipt) RecordOathNotice(hit, victim, attackOrder);
                        var old = victim.Plans; Map(hit, victim, x => x with { Moon = Math.Max(0, x.Moon - 1) });
                        if (af.RestrainType == 0) victim.Plans.UnionWith(old); // 固伤也能掉血，未见威力伤害标志不定论。
                    }
                    if (af.BuffVars.Any(x => x.BuffType == 1 && x.Id is 1 or 2 or 4 or 7 or 8 or 11 or 13) && _oathControl.Add(hit))
                    {
                        Map(hit, victim, x => x with { Moon = Math.Max(0, x.Moon - 1) });
                    }
                    else if (af.BuffVars.Any(x => x.BuffType == 1 && (x.Id is 3 or 5 or 6
                        || x.Id == 10 && effectIndex != revivalCurse)) && _oathControl.Add(hit))
                    {
                        // 101014 R3：恶魔典籍只有恐惧，同块却先实收诅咒，再收到对应的望月回复。
                        bool bookReceipt = a.SkillId == TimedEffectBroadcastPolicy.AnuraniBook
                            && af.BuffVars.Any(status => status is { Id: 10, BuffType: 1, Cause: 1 })
                            && HasOathRecovery(a, hit, victim, effectIndex + 1);
                        if (bookReceipt) RecordOathNotice(hit, victim, attackOrder);
                        var old = victim.Plans; Map(hit, victim, x => x with { Moon = Math.Max(0, x.Moon - 1) });
                        // 085641实录：NPC疯狂迷惑转为掉血异常并带出提示回复；R3引雪剩2层交叉确认R2已消费。
                        // 不拿这段回复量当层数，也不把一般掉血异常一律视为控制。
                        bool converted = bookReceipt || ControlAttempt(a.SkillId, skill?.Description ?? "")
                            || a.OffenseType == 2 && a.SkillId == 1002 && a.AttackAffects.Any(f =>
                                f.Id == hit.Uin && f.Index == hit.Index && f.HpVar.HitTimes == 1 && f.HpVar.HpV is >= 0 and <= 4);
                        if (!converted) { victim.Plans.UnionWith(old); victim.UnseenControl = true; }
                    }
                }
                Hp(hit, af.HpVar, af, af.IsPp);
                if (effectIndex == revivalCurse && victim is not null)
                    ConfirmRevivalMoon(result, a, hit, victim);
                if (af.HasAllHp) for (int i = 0; i < Math.Min(6, af.AllSpiritsHp.Count); i++) Hp(new(af.Id, (byte)(i + 1)), new(1, 0, af.AllSpiritsHp[i]), af, team: true);
            }
            if (a.SkillType is 1 or 5 && Executed(a) && a.OffenseId != a.DefenseId
                && Ensure(target) is { } protectedTarget && protectedTarget.OathUntil > _round
                && revivalCurse < 0 && !_oathControl.Contains(target)
                && (ControlAttempt(a.SkillId, skill?.Description ?? "") || ConvertedNpcControlReceipt(a,target,protectedTarget)))
            {
                // 125251 R5再次转到已有掉血异常，没有重复BuffVar；提示回复1与剩2层、70%回复系数相符。
                bool converted=ConvertedNpcControlReceipt(a,target,protectedTarget);
                if (converted) RecordOathNotice(target, protectedTarget, attackOrder);
                _oathControl.Add(target); var unchanged = protectedTarget.Plans;
                Map(target, protectedTarget, x => x with { Moon = Math.Max(0, x.Moon - 1) });
                if(!converted){protectedTarget.Plans.UnionWith(unchanged);protectedTarget.UnseenControl=true;}
            }
            if (cast && state is not null)
            {
                // 增幅②检查本次技能结算后的望月；续段、主动换宠与道具不能累计。
                if (PowerSkill(a.SkillId))
                {
                    Map(p, state, x => x with { Power = x.Moon == 0 ? Math.Min(3, x.Power + 1) : x.Power }, bloodOnly: true);
                    int npcCloudTail = a.SkillId == Cloud && Blood(p) && Find(target)?.Id == MoYilaiNpc
                        ? NpcCloudTail(a) : 0;
                    bool powerHit = !a.IsMiss && (npcCloudTail > 0
                        || a.AttackAffects.Any(af => af.Id != a.OffenseId && (af.HpVar.HitTimes > 0 || !af.IsPp)
                            && af.RestrainType is -3 or -2 or 1 or 2 or 3 && af.HpVar.HpV < 0));
                    if (npcCloudTail > 0 && cloudAtFullHealth
                        && !a.AttackAffects.Any(af => af.Id == p.Uin && af.Index == p.Index && af.HpVar.HpV < 0))
                    {
                        // 满血且本招无自伤时，云行按已损精力追加的固伤为0；尾伤是盈亏流转的40+10×累计次数。
                        var matching = state.Plans.Where(x => 40 + 10 * x.Power == npcCloudTail).ToHashSet();
                        if (matching.Count > 0) state.Plans = matching;
                    }
                    if (!a.IsMiss)
                    {
                        var beforeDamage = state.Plans;
                        Map(p, state, x => x with { Solid = Math.Min(3, x.Solid + 1), HealDown = Math.Min(5, x.HealDown + 1) }, bloodOnly: true);
                        if (!powerHit) state.Plans.UnionWith(beforeDamage); // PP/固伤/护盾结算无法单独证明发生威力伤害。
                    }
                    if (a.SkillId == Blossom && _order.GetValueOrDefault(a.OffenseId) == 2)
                        Map(p, state, x => x with { HealDown = Math.Min(5, x.HealDown + 1) }, bloodOnly: true);
                }
                // 素晖只重置血脉自身降疗，目标身上的外部减疗不删。
                if (a.SkillId == Heal) Map(p, state, x => x with { HealDown = 0 });
            }
            if (a.Weather != 0) { _weather = a.Weather; _weatherEnd = _round + a.SkillBgFlag; }
        }
        Publish(); trace?.Invoke($"moon-flux round={_round} sources={_states.Count}");
    }

    // 20261219/120518 R32 复起360、回复90%，对应四层；R33 引雪消费后提示三层。
    // 只在同槽归零、复起、自咒的完整链上筛选原有候选，不把普通回血当复起。
    private void ConfirmRevivalMoon(FightResult frame, AttackResInfo attack, Pet hit, Own state)
    {
        if (attack.OtherDetreat == 0 || Find(hit) is not { Id: Species } spirit
            || !_hp.TryGetValue(hit, out int healed) || healed <= 0 || healed >= spirit.MaxHp
            || ResourceHealingEvidence.StablePercent(attack.OtherDetreat, spirit.HealingRate) is not int rate
            || ResourceHealingEvidence.FlatReduction(spirit, frame, attack) != 0
            || spirit.TalentDisplayMarks.Values.Any(m => m.FlatHealingReduction)
            || _reductions.Values.Any(r => r.Target == hit && r.Start <= _round && r.End > _round))
            return;
        var matching = state.Plans.Where(x => (200 + 50 * x.Moon) * rate / 100 == healed).ToHashSet();
        if (matching.Count == 0 || matching.Select(x => x.Moon).Distinct().Count() != 1) return;
        state.Plans = matching;
        state.UnseenControl = false;
    }

    private void ObserveSnowHealingSettlements(FightResult result)
    {
        if (result.CombatResInfo is not { Finished: 0 }
            && !result.Blocks.Any(block => block.Value is AttackResInfo or BuffAffect)) return;

        // 先处理这轮已生效的窗口，随后同轮重施可以续开下一轮。
        // 定额减疗在本轮行动前已适用，无需等待目标真的回血才编号。
        var active = _reductions.Values.Where(r => r.Certain && r.Start <= _round && _round < r.End
            && !ReductionSourceDefeated(r.Source));
        foreach (var source in active.GroupBy(r => r.Source))
        {
            ContinuationEffectNotice? reported = null;
            // 两种减疗各走自己的计时窗口。同一来源同轮都结算时，只交付50点的编号。
            foreach (var reduction in source.OrderBy(r => r.Flat).ThenByDescending(r => r.Start))
            {
                if (Find(reduction.Target) is not { Id: > 0, Died: false }) continue;
                var notice = new ContinuationEffectNotice(_round, 0, reduction.Source.Uin, reduction.Source.Index,
                    Snow, (int)(_round - reduction.Start + 1));
                if (_cutoff?.AllowsNotice(notice) != false && _snowHealingSettled.Add((reduction.Source, reduction.Flat)))
                    reported ??= notice;
            }
            if (reported is not null) _notices.Add(reported);
        }
    }

    internal IEnumerable<ContinuationEffectNotice> EffectNotices(uint round) => _notices.Where(notice => notice.Round == round);

    private static bool HasOathRecovery(AttackResInfo action, Pet target, Own state, int index)
    {
        if (action.IsMiss || target.Uin != action.DefenseId || target.Index != action.DefenseIndex
            || index >= action.AttackAffects.Count || state.Plans.Count == 0) return false;
        int moon = state.Plans.First().Moon;
        if (moon <= 1 || state.Plans.Any(plan => plan.Moon != moon)) return false;
        int amount = (moon - 1) * (action.OtherDetreat == 0 ? 100 : action.OtherDetreat) / 100;
        var recovery = action.AttackAffects[index];
        return amount > 0 && recovery.Id == target.Uin && recovery.Index == target.Index && !recovery.IsPp
            && recovery.HpVar is { HitTimes: 1, HpLeft: > 0 } && recovery.HpVar.HpV == amount;
    }

    private void RecordOathNotice(Pet target, Own state, int order)
    {
        if (_cutoff?.AllowsCast(order, target.Uin, target.Index, Oath) == false) return;
        if (state.ObservedOathStart == 0 || _round <= state.ObservedOathStart || _field.GetValueOrDefault(target.Uin) != target.Index
            || _hp.GetValueOrDefault(target) <= 0 || state.Plans.All(plan => plan.Moon == 0)) return;
        if (state.LastOathNotice == _round) return;
        state.LastOathNotice = _round;
        _notices.Add(new(_round, order, target.Uin, target.Index, Oath, (int)(_round - state.ObservedOathStart))
            { FollowsTrigger = true });
    }
    private static bool ControlAttempt(uint id, string description) => id == Snow || Regex.IsMatch(description,
        @"(?:睡眠|麻醉|冰冻|混乱|恐惧|迷惑|束缚)对手|(?:令|使|让)对手.{0,8}(?:睡眠|麻醉|冰冻|混乱|恐惧|迷惑|束缚)");
    private static bool ConvertedNpcControlReceipt(AttackResInfo a,Pet target,Own state)
    {
        if(a.OffenseType!=2||a.SkillId!=1002||a.IsMiss)return false;
        var heals=a.AttackAffects.Where(f=>f.Id==target.Uin&&f.Index==target.Index&&f.HpVar.HitTimes==1&&f.HpVar.HpV is >=0 and <=4).ToArray();
        if(heals.Length!=1)return false;
        int percent=a.OtherDetreat==0?100:a.OtherDetreat;
        // 雪域受控消费后的回复受增减疗影响；不能套用引雪“提示回复不乘系数”的规则。
        return state.Plans.Count>0&&state.Plans.All(p=>p.Moon>0&&Math.Max(0,p.Moon-1)*percent/100==heals[0].HpVar.HpV);
    }
    private bool PowerSkill(uint id) => _catalog?.Skill(id)?.DamageType is 1 or 2 || id is Snow or Cloud or Blossom;

    private static int NpcCloudTail(AttackResInfo action)
    {
        if (action.IsMiss || !action.IsHurt || action.DefenseType != 2 || action.DefenseId == action.OffenseId)
            return 0;
        var hits = action.AttackAffects.Where(af => af.Id == action.DefenseId && af.Index == action.DefenseIndex
            && !af.IsPp && af.HpVar.HpV < 0).ToArray();
        // 190827 R1/2/5/9：莫伊莱的三段均无相克码，只有中段超过本招固伤的150点上限。
        if (hits is not [var first, var middle, var tail]
            || hits.Any(af => af.RestrainType != 0 || af.HpVar is not { HitTimes: 1, HpLeft: > 0 })
            || first.HpVar.HpV is > -40 or < -150 || middle.HpVar.HpV >= -150
            || tail.HpVar.HpV is not (-40 or -50 or -60 or -70)
            || first.HpVar.HpLeft + middle.HpVar.HpV != middle.HpVar.HpLeft
            || middle.HpVar.HpLeft + tail.HpVar.HpV != tail.HpVar.HpLeft)
            return 0;
        return -tail.HpVar.HpV;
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
    private void Hp(Pet p, HpVar hp, object receipt, bool isPp = false, bool team = false)
    {
        if (receipt is BuffAffect b ? !b.HasHpReceipt() : hp.HitTimes == 0 && (isPp || hp.HpV == 0)) return;
        _hp[p] = hp.HpLeft;
        if (!_states.TryGetValue(p, out var s)) return;
        if (hp.HpLeft == 0 && _cutoff?.Recovered(receipt, p.Index, team) != true) s.ObservedOathStart = 0;
        if (!PossibleBlood(p)) return;
        if (hp.HpLeft == 0) s.DeathSeen = true;
        if (hp.HpLeft > 0 && s.DeathSeen)
        {
            var before = s.Plans; Map(p, s, x => x with { Revived = true }, bloodOnly: true); s.Plans.UnionWith(before);
            s.DeathSeen = false; // 复起可见，但来源可能为其他复活机制，保留血脉未触发候选。
        }
    }
    private static string Range(IEnumerable<int> values)
    { var a = values.Distinct().Order().ToArray(); return a.Length == 1 ? a[0].ToString() : $"{a[0]}～{a[^1]}（待确认）"; }
    private static string SummaryRange(IEnumerable<int> values)
    { var a = values.Distinct().Order().ToArray(); return a.Length == 1 ? a[0].ToString() : $"{a[0]}–{a[^1]}"; }
    public (int MoonMin, int MoonMax, int PowerMin, int PowerMax, int SolidMin, int SolidMax, int HealMin, int HealMax)? Read(uint uid, byte index)
    { return _states.TryGetValue(new(uid, index), out var s) ? (s.Plans.Min(x => x.Moon), s.Plans.Max(x => x.Moon), s.Plans.Min(x => x.Power), s.Plans.Max(x => x.Power), s.Plans.Min(x => x.Solid), s.Plans.Max(x => x.Solid), s.Plans.Min(x => x.HealDown), s.Plans.Max(x => x.HealDown)) : null; }
    private void ClearPublished()
    {
        foreach (var sp in _model.MySpirits.Concat(_model.RivalSpirits))
            foreach (var key in sp.TalentDisplayMarks.Keys.Where(k => k.StartsWith(Prefix, StringComparison.Ordinal)).ToArray()) sp.TalentDisplayMarks.Remove(key);
    }
    private static int StatePowerBonus(SpiritState spirit)
    {
        if (!BloodRules.HasAwakenedTalent(spirit, Talent)) return 0;

        var ailments = spirit.Buffs.Where(buff => buff.BuffType == 1 && BuffNames.Status(buff.Id).Length > 0)
            .Select(buff => buff.Id).ToHashSet();
        int negatives = spirit.Stages.Count(stage => stage < 0);
        // 烧伤在异常结算块附带物攻-2，常规能力等级只记录技能等来源的升降。
        // 物攻负面按一个项目算，烧伤解除后只保留仍在的常规等级。
        if (ailments.Contains(Burn) && spirit.Stages[0] >= 0) negatives++;
        return Math.Min(80, 30 * (ailments.Count + negatives));
    }

    private bool Publish()
    {
        string before = string.Join('|', _model.MySpirits.Concat(_model.RivalSpirits).SelectMany(s => s.TalentDisplayMarks.Where(x => x.Key.StartsWith(Prefix, StringComparison.Ordinal))).Select(x => x.Value.Tip));
        ClearPublished(); uint now = Math.Max(_round, _decision);
        foreach (var (p, s) in _states)
        {
            var sp = Find(p); if (sp is null) continue;
            int statePowerBonus = StatePowerBonus(sp);
            string text = "望月：" + Range(s.Plans.Select(x => x.Moon)) + "层（换下清空，冰雹下重置为2层）";
            if (PossibleBlood(p))
            {
                text += $"\n无望月累计增幅：{Range(s.Plans.Select(x => x.Power))} / 3次；威力+{Range(s.Plans.Select(x => 40 * x.Power))}点。";
                if (statePowerBonus > 0) text += $"\n异常与负面增威：+{statePowerBonus}点（每项30点，上限80点）。";
                text += $"\n血脉固伤：{Range(s.Plans.Select(x => x.Solid))} / 3层；当前公式档位{Range(s.Plans.Select(x => 40 + 10 * x.Power))}点（40+10×无望月累计增幅次数）。既有层合计待确认：旧层是否同步更新未公开；首次血脉复起后另+30点。";
                text += $"\n血脉自身回复效果：{Range(s.Plans.Select(x => 100 - 10 * x.HealDown))}%（最多降低50%；其他来源另算）。";
                text += "\n首次复起：" + (s.Plans.All(x => x.Revived) ? "已观察复起；复活额外固伤+30" : s.Plans.Any(x => x.Revived) ? "已观察复起，是否由首次血脉复起触发待确认" : s.DeathSeen ? "已观察归零，等待后续复起回包" : "尚未观察触发");
                text += "\n累计威力、固伤层数与血脉自身降疗均换下重置；首次血脉复起后的额外30固伤全局保留。";
                text += "\n控制免疫：持有望月或异常时生效；烧伤/中毒/剧毒/诅咒掉血转为等额回复。";
                if (!Blood(p)) text += "\n对方血脉未公开：保留携带/未携带候选。";
            }
            else text += "\n本局未确认觉醒盈亏流转：只跟踪技能望月，不套用血脉累计加成。";
            text += "\n下次主动威力先手+1：" + (s.Plans.All(x => x.Priority) ? "已准备" : s.Plans.Any(x => x.Priority) ? "待确认" : "无");
            if (s.OathUntil > now) text += $"\n雪域誓约保护：还剩{s.OathUntil - now}回合；威力减伤25%，每回合两项独立消耗望月。";
            if (s.UnseenControl) text += "\n部分控制尝试未直接公开，望月保留消耗候选。";
            text += "\n云行/素晖的≤80%与≤70%分支需实际回复系数；不由溢出回血反推，不把触发条件画成已生效图标。";
            // 已知层数独立于旧层固伤总额；说明里的“总额待确认”不能抹掉已观察的层数。
            string summary = "望月 " + SummaryRange(s.Plans.Select(x => x.Moon));
            if (PossibleBlood(p)) summary += " · 增威 " + SummaryRange(s.Plans.Select(x => 40 * x.Power + statePowerBonus)) + "点"
                + " · 固伤 " + SummaryRange(s.Plans.Select(x => x.Solid)) + "层";
            var moonLayers = s.Plans.Select(x => x.Moon).Distinct().ToArray();
            sp.TalentDisplayMarks[Prefix + "self"] = new("moon_flux", text, Summary: summary)
                {
                    ResourceLayers = moonLayers.Length == 1 ? moonLayers[0] : null,
                    MoonResources = PossibleBlood(p) ? (
                        TalentDisplayMark.Consensus(s.Plans.Select(x => x.Power)),
                        TalentDisplayMark.Consensus(s.Plans.Select(x => x.Solid)),
                        TalentDisplayMark.Consensus(s.Plans.Select(x => x.HealDown))) : null
                };
        }
        foreach (var key in _reductions.Where(x => x.Value.End <= now).Select(x => x.Key).ToArray())
            _reductions.Remove(key);
        foreach (var windows in _reductions.Where(x => !ReductionSourceDefeated(x.Value.Source)).GroupBy(x => x.Key.Mark, x => x.Value))
        {
            // 同一效果只显示一条。优先保留已确认的当前窗口，再接到已确认的下一窗口。
            var reduction = windows.OrderByDescending(x => x.Certain).ThenBy(x => x.Start).First();
            var sp = Find(reduction.Target); if (sp is null) continue;
            uint turns = reduction.End - Math.Max(now, reduction.Start);
            string phase = reduction.Flat == 100 && reduction.Start > now ? "下回合生效" : $"还剩{turns}回合";
            string tip = $"精力回复量降低{reduction.Flat}点（伊西希斯·擎琼引雪）\n{phase}。"
                + (reduction.Certain ? "" : "\n条件/剩余望月待确认，可能生效。");
            string count = reduction.Certain ? turns.ToString() : "?";
            string summary = reduction.Certain ? $"回复-{reduction.Flat}点·{turns}回合" : "";
            sp.TalentDisplayMarks[windows.Key] = new("healing_down", tip, count, HoverOnly: false, Summary: summary)
                { FlatHealingReduction = true };
        }
        string after = string.Join('|', _model.MySpirits.Concat(_model.RivalSpirits).SelectMany(s => s.TalentDisplayMarks.Where(x => x.Key.StartsWith(Prefix, StringComparison.Ordinal))).Select(x => x.Value.Tip));
        return before != after;
    }
}
