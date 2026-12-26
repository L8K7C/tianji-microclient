using System.Text;
using System.Text.Json;

namespace Tianji.Core.Combat;

/// <summary>赤翼牦牛·反刍的显示推断。封包未给原始超额威力伤害时保留区间，不把被保护后的150当原伤。</summary>
public sealed class YakRageMechanics
{
    public const uint Species = 3238, Gather = 3438, Chase = 3439, Wing = 3440, Horn = 3441;
    public const ushort Talent = 94;
    private const string Prefix = "yak/", SelfKey = "yak/self";
    private readonly CombatModel _model;
    private readonly BudMechanics? _buds;
    private FightResult? _healingFrame;
    private readonly record struct Pet(uint Uin, byte Index);
    internal readonly record struct Span(int Min, int Max, int Flames);
    private sealed record HealingEvidence(int Min, int Max, string Proof);
    public sealed record DeductionReadout(uint Round,int Before,int Cost,int After);
    private sealed class Rage
    {
        public int Cap;
        public List<Span> States = new() { new(0, 0, 0) };
        public uint LastSkill;
        public bool HistoryUnknown, RawUnknown, WingDamageUnknown, HealingCalibrationEnabled;
        public string HealingProof = "";
        public string RepeatProof = "";
        public string IncomingProof = "";
        public string FlameProof = "";
        public bool PhaseUncertain;
        public DeductionReadout? Deduction;
        public (int Min,int Max)? HealingMoment;
    }
    private sealed class PurifyEvidence
    {
        public HealingEvidence? Healing;
        public required List<Span> BeforeGain;
        public required int[] Stages;
        public readonly int[] Changes = new int[8];
        public readonly HashSet<byte> Removed = new();
        public readonly HashSet<string> Seen = new(StringComparer.Ordinal);
        public bool FirstFlameSeen, MayRaiseAttack, Repeated, RepeatUncertain;
        public (int Min,int Max)? LaterIncoming;
    }
    private sealed class WingEvidence
    {
        public HealingEvidence? Healing;
        public required List<Span> BeforeGain;
        public required Pet Target;
        public int MinHp, MaxHp, PrefixSegments;
        public bool FirstCertain, Repeated, RepeatUncertain;
        public bool FirstFlameObservable, FirstFlameSeen, AttackRaised, SpeedRaised;
        public int? ShieldBefore;
        public bool ShieldSeen, ShieldConsumptionPossible, CompleteNoShieldHead;
        public (int Min,int Max)? LaterIncoming;
        public readonly List<(Pet Pet, HpVar Hp)> Changes = new();
        public readonly HashSet<string> Seen = new(StringComparer.Ordinal);
    }
    private readonly Dictionary<Pet, WingEvidence> _wingEvidence = new();
    private readonly Dictionary<Pet, PurifyEvidence> _purifyEvidence = new();
    private sealed class IncomingEvidence
    {
        public required string Key;
        public required List<Span> Before;
        public uint Round;
        public int ShieldSpent;
        public bool Ambiguous;
    }
    private readonly Dictionary<string,(int Min,int Max)> _incomingBases = new(StringComparer.Ordinal);
    private readonly Dictionary<Pet,IncomingEvidence> _incomingPending = new();
    private int _damageWeather;
    // 同一在场辛西娅的含英 → 焚云回血 → 皓彩。跨招只传递原伤下界。
    private sealed record MagicHit(Pet Caster, Pet Target, uint Round, int Power, int Ma, int Md,
        int RageBeforeMax);
    private MagicHit? _previousMagicHit;
    private uint _gatherEnd;
    private bool _missedMagicHistory;
    private readonly Dictionary<Pet, Rage> _rage = new();
    private readonly Dictionary<uint, byte> _field = new();
    private readonly Dictionary<Pet, int> _shield = new();
    private readonly HashSet<Pet> _shieldUncertain = new();
    private readonly Dictionary<uint, AttackResInfo> _choices = new();
    private readonly Dictionary<Pet, SpiritState> _before = new();
    private readonly HashSet<uint> _used = new();
    private readonly HashSet<string> _blocks = new(StringComparer.Ordinal), _effects = new(StringComparer.Ordinal), _headers = new(StringComparer.Ordinal);
    private readonly HashSet<Pet> _confirmedBursts = new();
    private uint _round, _first;
    private bool _firstOrderCertain;
    // 效果补帧仍处理；同一动作头只校正一次在场位，续段不能让离场宠返场。
    private readonly HashSet<string> _entryHeads = new(StringComparer.Ordinal);
    private readonly Dictionary<Pet, uint> _explicitLeft = new();
    private CombatCatalog? _catalog;

    public YakRageMechanics(CombatModel model, BudMechanics? buds = null)
    { _model = model; _buds = buds; }
    private bool Known(uint uid) => uid != 0 && (uid == _model.MyUin || uid == _model.RivalUin);
    private SpiritState? Find(Pet pet) => pet.Uin == _model.MyUin ? BattleState.Find(_model.MySpirits, pet.Index)
        : pet.Uin == _model.RivalUin ? BattleState.Find(_model.RivalSpirits, pet.Index) : null;
    private bool Eligible(Pet pet) => Find(pet) is { } sp && (BloodRules.HasAwakenedTalent(sp, Talent)
        || pet.Uin == _model.RivalUin && sp.Id == Species && sp.TalentId == 0);
    private Rage? Ensure(Pet pet)
    {
        if (!Eligible(pet) || Find(pet) is not { } sp) return null;
        if (!_rage.TryGetValue(pet, out var rage)) _rage[pet] = rage = new() { Cap = sp.MaxHp };
        if (rage.Cap == 0 && sp.MaxHp > 0)
        { rage.Cap = sp.MaxHp; if (rage.RawUnknown) rage.States = new() { new(0, rage.Cap, 0) }; }
        return rage;
    }
    public void Reset()
    {
        foreach (var sp in _model.MySpirits.Concat(_model.RivalSpirits))
            foreach (string key in sp.TalentDisplayMarks.Keys.Where(k => k.StartsWith(Prefix, StringComparison.Ordinal)).ToArray()) sp.TalentDisplayMarks.Remove(key);
        _wingEvidence.Clear(); _purifyEvidence.Clear(); _entryHeads.Clear(); _explicitLeft.Clear(); _rage.Clear(); _field.Clear(); _shield.Clear(); _shieldUncertain.Clear(); _choices.Clear(); _before.Clear(); _used.Clear();
        _blocks.Clear(); _effects.Clear(); _headers.Clear(); _confirmedBursts.Clear();
        _round = _first = 0; _firstOrderCertain = false; _catalog = null;
        _incomingBases.Clear();_incomingPending.Clear();_damageWeather=0;
        _previousMagicHit = null; _gatherEnd = 0; _missedMagicHistory = false;
    }
    public void Begin() { Enter(_model.MyUin, (byte)_model.MyActiveIndex); Enter(_model.RivalUin, (byte)_model.RivalActiveIndex); Publish(); }
    private void Enter(uint uid, byte index)
    {
        var pet = new Pet(uid, index);
        if (!Known(uid) || index is < 1 or > 6 || Find(pet) is not { Id: > 0 }) return;
        byte old = _field.GetValueOrDefault(uid);
        if (old == index) return;
        if (old > 0)
        {
            _incomingBases.Clear();_incomingPending.Clear();
            _previousMagicHit = null; _gatherEnd = 0;
            var leaving = new Pet(uid, old);
            if (_rage.TryGetValue(leaving, out var state)) state.HistoryUnknown = true;
            _shield[leaving] = 0;
            _shieldUncertain.Remove(leaving);
            if (_before.TryGetValue(leaving, out var oldState))
            { oldState.Shield = 0; oldState.Buffs.RemoveAll(b => b.Id == 10); }
        }
        _field[uid] = index; Ensure(pet);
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
    { if (!_field.ContainsKey(cs.Id)) _field[cs.Id] = cs.OldIndex; ExplicitEnter(cs.Id, cs.OldIndex, cs.NewIndex); Publish(); }
    internal byte FieldIndex(uint uid) => _field.GetValueOrDefault(uid);
    public bool BeginDecision(uint round) => Publish(); // 怒火、焰影均全局，不按回合递减。
    private static bool Executed(AttackResInfo a) => a.IsMiss || a.AttackAffects.Any(af =>
        af.HasHpReceipt() || af.HasAllHp
        || af.ProVars is not { Pa: 0, Pd: 0, Ma: 0, Md: 0, Ve: 0, Sp: 0, Dp: 0, Crit: 0 }
        || af.BuffVars.Count > 0 || af.ImmunityVars.Count > 0);
    public void ObserveRound(FightResult result, CombatCatalog? cat, Action<string>? trace = null)
    {
        if (result.Round < _round || result.Round < _model.Round) return;
        if (_rage.Count == 0 && !_model.MySpirits.Concat(_model.RivalSpirits).Any(s => s.TalentId == Talent || s.Id == Species || s.SkillIds.Any(id => (uint)id is >= Gather and <= Horn))) return;
        _catalog = cat;
        _healingFrame = result;
        if (result.Trailing != 0) _missedMagicHistory = true;
        if (_missedMagicHistory || result.CombatResInfo?.SpiritPropsVar.Count > 0) _previousMagicHit = null;
        if (_field.Count == 0) Begin();
        if (_round != result.Round)
        {
            if (result.Round > _round + 1)
            {
                _incomingBases.Clear(); _incomingPending.Clear();
                _previousMagicHit = null; _missedMagicHistory = true;
            }
            if (_previousMagicHit is { } prior && result.Round > prior.Round + 1) _previousMagicHit = null;
            _damageWeather=_model.State.WeatherEndRound>result.Round?_model.State.WeatherId:0;
            _entryHeads.Clear(); _purifyEvidence.Clear(); _wingEvidence.Clear();
            _confirmedBursts.Clear();
            foreach (var departed in _explicitLeft.Where(x => x.Value < result.Round).Select(x => x.Key).ToArray()) _explicitLeft.Remove(departed);
            _round = result.Round; _first = 0; _firstOrderCertain = false; _choices.Clear(); _used.Clear(); _blocks.Clear(); _effects.Clear(); _headers.Clear();
            _before.Clear(); _shield.Clear();
            foreach (var (uid, team) in new[] { (_model.MyUin, _model.MySpirits), (_model.RivalUin, _model.RivalSpirits) })
                foreach (var sp in team) { var p = new Pet(uid, (byte)sp.Index); _before[p] = sp.Copy(); _shield[p] = sp.Shield; }
        }
        foreach (var a in result.Blocks.Select(b => b.Value).OfType<AttackResInfo>())
            if (Known(a.OffenseId) && !DepartedAction(a) && a.SkillType is >= 1 and <= 4
                && (a.SkillType != 1 || Executed(a)))
            {
                if (_choices.TryAdd(a.OffenseId, a)) continue;
                var old = _choices[a.OffenseId];
                if (old.SkillType == a.SkillType && old.OffenseIndex == a.OffenseIndex && old.SkillId == a.SkillId
                    && !Executed(old) && Executed(a)) _choices[a.OffenseId] = a;
            }
        foreach (var block in result.Blocks)
        {
            if (block.Value is BuffAffect buff)
            { _previousMagicHit = null; ObserveBuff(buff); if (buff.Other is { } other) ObserveBuff(other); continue; }
            if (block.Value is not AttackResInfo a || !Known(a.OffenseId) || !_blocks.Add(JsonSerializer.Serialize(a))) continue;
            if (_previousMagicHit is { } previous && !ContinuesMagicComparison(previous, a))
                _previousMagicHit = null;
            if (a.SkillType != 5 && _entryHeads.Add(JsonSerializer.Serialize(new {
                a.OffenseId, a.OffenseIndex, a.SkillType, a.SkillId, a.DefenseId, a.DefenseIndex })))
            {
                if (a.SkillType == 2)
                { if (a.SkillId is >= 1 and <= 6) ExplicitEnter(a.OffenseId, a.OffenseIndex, (byte)a.SkillId); }
                else if (!_explicitLeft.ContainsKey(new(a.OffenseId, a.OffenseIndex))) Enter(a.OffenseId, a.OffenseIndex);
                if (!_explicitLeft.ContainsKey(new(a.DefenseId, a.DefenseIndex))) Enter(a.DefenseId, a.DefenseIndex);
            }
            var pet = new Pet(a.OffenseId, a.OffenseIndex);
            bool formal = !DepartedAction(a) && _choices.TryGetValue(a.OffenseId, out var chosen) && chosen.SkillType == a.SkillType
                && chosen.OffenseIndex == a.OffenseIndex && chosen.SkillId == a.SkillId;
            if (formal && a.SkillType is >= 1 and <= 4 && (a.SkillType != 1 || Executed(a)) && _used.Add(a.OffenseId))
            {
                if (_first == 0)
                {
                    _first = a.OffenseId;
                    var firstSkill = cat?.Skill(a.SkillId);
                    _firstOrderCertain = a.SkillType != 1 || firstSkill is not null
                        && a.SkillId is not (2434 or 3268 or 3491 or 3768 or 3911 or 3971)
                        && !firstSkill.Description.Contains("连续", StringComparison.Ordinal)
                        && !firstSkill.Description.Contains("额外发动", StringComparison.Ordinal);
                }
                if (Ensure(pet) is { } rage)
                {
                    if (a.SkillType == 1 && a.SkillId == Gather && !a.IsMiss && a.Weather == 1 && a.SkillBgFlag == 6)
                        _gatherEnd = _round + a.SkillBgFlag;
                    if (a.SkillType == 1 && a.SkillId != 0) Active(pet, rage, a);
                    else rage.HistoryUnknown = true;
                }
            }
            if (formal && _rage.TryGetValue(pet, out var activeRage) && !_confirmedBursts.Contains(pet)
                && HasFourthFlameReceipt(a, activeRage.Cap))
            {
                _confirmedBursts.Add(pet);
                // 爆发回执比本招的怒火估算更直接。此前的回血和收益细化不能把旧焰影写回来。
                _wingEvidence.Remove(pet);
                _purifyEvidence.Remove(pet);
                activeRage.States = new() { new(0, 0, 0) };
                activeRage.RawUnknown = activeRage.WingDamageUnknown = activeRage.PhaseUncertain = false;
                activeRage.HealingMoment = null;
                activeRage.Deduction = null;
                activeRage.HealingProof = activeRage.RepeatProof = "";
                activeRage.FlameProof = "本招已触发第四焰爆发，清空怒火与焰影。";
            }
            if(a.Weather!=0)_damageWeather=a.Weather==100?0:a.Weather;
            Incoming(a);
            ObserveWingEvidence(a);
            ObservePurifyEvidence(a);
            foreach (var af in a.AttackAffects)
                if (_effects.Add(JsonSerializer.Serialize(new { Kind = "state", a.OffenseId, a.OffenseIndex, a.SkillType,
                    a.SkillId, af.Id, af.Index, af.IsPp, af.HpVar, af.ProVars, af.BuffVars })))
                    ObserveState(new(af.Id, af.Index), af.HpVar, af.ProVars, af.BuffVars, af.IsPp);
            if (_headers.Add(JsonSerializer.Serialize(new { a.OffenseId, a.OffenseIndex, a.DefenseId, a.DefenseIndex,
                a.SkillType, a.SkillId, a.MyProxy, a.OtherProxy })))
            {
                bool swap = a.SkillType == 2 && a.SkillId is >= 1 and <= 6 && Find(new(a.OffenseId, (byte)a.SkillId)) is { Id: > 0 };
                if (!swap)
                {
                    _shield[pet] = a.MyProxy;
                    _shieldUncertain.Remove(pet);
                    if (_before.TryGetValue(pet, out var off)) off.HealingRate = a.MyDetreat;
                }
                if (Known(a.DefenseId))
                {
                    var target = new Pet(a.DefenseId, a.DefenseIndex);
                    _shield[target] = a.OtherProxy;
                    _shieldUncertain.Remove(target);
                    if (_before.TryGetValue(target, out var def)) def.HealingRate = a.OtherDetreat;
                }
            }
        }
        RefineWingEvidence();
        RefinePurifyEvidence();
        Publish();
        trace?.Invoke($"yak-rage round={_round} tracked={_rage.Count}");
    }

    internal static bool HasFourthFlameReceipt(AttackResInfo action, int cap)
    {
        if (cap <= 150 || action.SkillType != 1 || action.SkillId is not (Chase or Wing or Horn)
            || action.OffenseId == action.DefenseId || action.DefenseIndex is < 1 or > 6) return false;
        var effects = action.AttackAffects;
        for (int i = 0; i + 2 < effects.Count; i++)
        {
            var self = effects[i];
            if (self.Id != action.OffenseId || self.Index != action.OffenseIndex
                || self.HpVar.HitTimes != 1 || self.HpVar.HpV > 150 - cap) continue;
            var target = effects[i + 1];
            var splash = effects[i + 2];
            if (target.Id != action.DefenseId || target.Index != action.DefenseIndex
                || target.HpVar is not { HitTimes: 1, HpV: < 0 }
                || splash.Id != target.Id || splash.Index != target.Index
                || !splash.HasAllHp || splash.AllSpiritsHp.Count < 6) continue;
            bool normalSelfDamage = self.HpVar.HpV == 150 - cap;
            bool normalTargetDamage = target.HpVar.HpV == -cap;
            if (normalSelfDamage && normalTargetDamage) return true;

            // 一侧固伤有额外修正时，另需自伤前同招收到的满怒回血。
            if (i == 0 || (!normalSelfDamage && !normalTargetDamage)) continue;
            var heal = effects[i - 1];
            if (heal.Id == self.Id && heal.Index == self.Index
                && heal.HpVar.HitTimes == 1 && heal.HpVar.HpV == cap / 10) return true;
        }
        return false;
    }

    private void ObserveBuff(BuffAffect buff)
    {
        if (!_effects.Add(JsonSerializer.Serialize(new { Kind = "buff", buff.Id, buff.Index, buff.BuffId, buff.HpVar, buff.ProVars, buff.IsRemove }))) return;
        if(buff.BuffId==10&&Known(buff.Id)&&buff.Index is >=1 and <=6)_shieldUncertain.Add(new(buff.Id,buff.Index));
        if (_wingEvidence.TryGetValue(new(buff.Id,buff.Index),out var wing)
            && (buff.BuffId==10||buff.HpVar.HpV<0||buff.HpVar.HitTimes>0&&buff.HpVar.HpV<=0))
            wing.ShieldConsumptionPossible=true;
        ObserveState(new(buff.Id, buff.Index), buff.HpVar, buff.ProVars,
            new[] { new BuffInfo(buff.BuffId, buff.IsRemove != 0 ? (byte)2 : (byte)1, 0) });
    }
    private void ObserveState(Pet pet, HpVar hp, SpiritProps props, IEnumerable<BuffInfo> buffs, bool isPp = false)
    {
        if (!_before.TryGetValue(pet, out var sp)) return;
        if (hp.HitTimes > 0 || !isPp && hp.HpV != 0) sp.Hp = hp.HpLeft;
        int[] deltas = { props.Pa, props.Pd, props.Ma, props.Md, props.Ve, props.Sp, props.Dp, props.Crit };
        for (int i = 0; i < deltas.Length; i++) sp.Stages[i] = Math.Clamp(sp.Stages[i] + deltas[i], i == 5 ? -12 : -6, 6);
        foreach (var b in buffs)
        { if (b.BuffType is 1 or 2) sp.Buffs.RemoveAll(old => old.Id == b.Id); if (b.BuffType == 1) sp.Buffs.Add(b); }
    }
    private void Incoming(AttackResInfo a)
    {
        var skill = _catalog?.Skill(a.SkillId);
        if (a.IsMiss || skill is not null && skill is not { DamageType: 1 or 2, PowerValue: > 0 }) return;
        foreach (var af in a.AttackAffects)
        {
            var target = new Pet(af.Id, af.Index);
            byte active = _field.GetValueOrDefault(target.Uin);
            // 换宠通知可早于旧目标的受击回执。直接受击仍记原槽，场下波及不能当成威力命中。
            bool direct = a.DefenseId == target.Uin && a.DefenseIndex == target.Index;
            if (af.Id == a.OffenseId || af.HpVar.HitTimes == 0 || af.HpVar.HpV > 0
                || (!direct && active != 0 && active != target.Index) || Ensure(target) is not { } rage) continue;
            if (!_effects.Add(JsonSerializer.Serialize(new { a.OffenseId, a.OffenseIndex, a.SkillType, a.SkillId,
                af.Id, af.Index, af.HpVar, af.HasAllHp, af.AllSpiritsHp }))) continue;
            int actual = Math.Max(0, -(int)af.HpVar.HpV);
            rage.IncomingProof="";
            bool single=af.HpVar.HitTimes==1&&a.AttackAffects.Count(f=>f.Id==af.Id&&f.Index==af.Index&&f.HpVar.HitTimes>0&&f.HpVar.HpV<=0)==1;
            int beforeShield=_shield.GetValueOrDefault(target);
            int afterShield=target==new Pet(a.DefenseId,a.DefenseIndex)?a.OtherProxy:beforeShield;
            int shieldSpent=Math.Max(0,beforeShield-afterShield);
            string? damageKey=single?IncomingKey(a,target):null;
            // 用户123319：盾100→0，掉血58，未到150限伤，怒火不增加；不是“有盾就0～满”。
            if(actual<150&&single)
            {
                rage.IncomingProof=$"第{_round}回合威力实扣{actual}，未到150限伤，本次受击不增加怒火。";
                if(damageKey is not null&&afterShield<=beforeShield&&af.HpVar.HpLeft>0&&actual+shieldSpent>0)
                    RecordIncomingBase(damageKey,actual+shieldSpent,actual+shieldSpent);
                continue;
            }
            int gainMin=0,gainMax=rage.Cap;
            if (single && actual == 150 && a.SkillId is 3492 or 3493)
                gainMin = ComparableMagicGain(a, af, target, rage);
            if(actual==150&&single&&damageKey is not null&&_incomingBases.TryGetValue(damageKey,out var basis))
            {
                int rawMin=(int)(basis.Min*.8),rawMax=basis.Max;
                if(rawMax-shieldSpent>=150)
                {
                    gainMin=Math.Max(0,rawMin-shieldSpent-150);gainMax=Math.Max(0,rawMax-shieldSpent-150);
                    if (gainMin == gainMax) rage.IncomingProof = $"第{_round}回合对照同条件的受击与回血，本次新增怒火{gainMin}。";
                }
                else _incomingBases.Remove(damageKey); // 与新服务端事实冲突，撤销旧估计。
            }
            if(actual==150&&damageKey is not null)
            {
                if(_incomingPending.TryGetValue(target,out var old)&&old.Round==_round)old.Ambiguous=true;
                else _incomingPending[target]=new(){Key=damageKey,Before=new(rage.States),Round=_round,ShieldSpent=shieldSpent};
            }
            rage.RawUnknown|=gainMin!=gainMax;rage.HealingCalibrationEnabled=true;
            if(_wingEvidence.TryGetValue(target,out var wing))wing.LaterIncoming=AddIncoming(wing.LaterIncoming,gainMin,gainMax,rage.Cap);
            if(_purifyEvidence.TryGetValue(target,out var purify))purify.LaterIncoming=AddIncoming(purify.LaterIncoming,gainMin,gainMax,rage.Cap);
            if(rage.Cap>0)Gain(rage,gainMin,gainMax);
        }
    }
    private static (int Min,int Max) AddIncoming((int Min,int Max)? old,int min,int max,int cap) =>
        (Math.Min(cap,(old?.Min??0)+min),Math.Min(cap,(old?.Max??0)+max));

    private bool ContinuesMagicComparison(MagicHit hit, AttackResInfo a)
    {
        if (a.Weather != 0 || a.SuperformType != 0 || a.MyProxy != 0 || a.OtherProxy != 0) return false;
        if (a.SkillType == 5 && a.AttackAffects.Count == 0) return true;
        if (a.SkillType != 1 || _round != hit.Round + 1 || a.IsMiss || _used.Contains(a.OffenseId)) return false;
        var caster = new Pet(a.OffenseId, a.OffenseIndex);
        var target = new Pet(a.DefenseId, a.DefenseIndex);
        return a.SkillId == Wing && caster == hit.Target && target == hit.Caster
            && !a.AttackAffects.Any(f => f.HasAllHp || f.BuffVars.Count > 0
                || f.Id == caster.Uin && f.Index == caster.Index && f.HpVar.HpV < 0 && (f.HpVar.HitTimes > 0 || !f.IsPp))
            || a.SkillId == 3493 && caster == hit.Caster && target == hit.Target;
    }

    private bool UnharvestedMagicTarget(Pet target, AttackResInfo action)
    {
        // 任一已采花蕾都会使威力转固伤。用本次治疗倍率同时核对双方已跟踪的花蕾读数。
        bool mine = target.Uin == _model.MyUin;
        if (_buds is null || _buds.Of(mine, target.Index) is not
            { Present: true, Harvested: false, Nourish: > 0 and < BudPolicy.MaxNourish } bud) return false;
        return action.MyDetreat is 0 or 100 && action.OtherDetreat == 100 + 5 * bud.Nourish
            && (mine ? _model.MySpirits : _model.RivalSpirits)
                .All(s => s.Id != 0 && s.Hp > 0 && _buds.Of(mine, s.Index) is { Present: true, Harvested: false });
    }

    private int ComparableMagicGain(AttackResInfo a, AttackAffect hit, Pet target, Rage rage)
    {
        var prior = _previousMagicHit;
        _previousMagicHit = null;
        var caster = new Pet(a.OffenseId, a.OffenseIndex);
        var frame = _healingFrame;
        if (_missedMagicHistory || a.SkillType != 1 || !ReferenceEquals(_choices.GetValueOrDefault(caster.Uin), a)
            || a.IsShaut || !a.IsHurt || a.SuperformType != 0 || a.Weather != 0 || _damageWeather != 1 || _round >= _gatherEnd
            || a.DefenseId != target.Uin || a.DefenseIndex != target.Index || _field.GetValueOrDefault(target.Uin) != target.Index
            || a.MyProxy != 0 || a.OtherProxy != 0 || _shield.GetValueOrDefault(target) != 0 || _shieldUncertain.Contains(target)
            || frame?.CombatResInfo is not { SpiritPropsVar.Count: 0 } || frame.Trailing != 0) return 0;
        if (_before.GetValueOrDefault(caster) is not { Id: 3262, IsOpeningEntry: true, Level: > 0, Hp: > 0 } attacker
            || _before.GetValueOrDefault(target) is not { Id: Species, IsOpeningEntry: true, Level: > 0 } defender
            || !BloodRules.HasAwakenedTalent(attacker, 100) || !BloodRules.HasAwakenedTalent(defender, Talent)
            || attacker.Buffs.Count != 0 || defender.Buffs.Count != 0 || a.AttackAffects.Any(f => f.BuffVars.Count != 0)
            || hit.HpVar.HpLeft * 2 <= rage.Cap || defender.Hp - 150 != hit.HpVar.HpLeft || hit.RestrainType != 2
            || _catalog?.Skill(a.SkillId) is not { Property: 20, DamageType: 2, PowerValue: > 0 } skill
            || !UnharvestedMagicTarget(target, a)) return 0;

        int ma = attacker.Stages[2], md = defender.Stages[3];
        foreach (var f in a.AttackAffects)
        {
            if (ReferenceEquals(f, hit)) break;
            if (f.Id == caster.Uin && f.Index == caster.Index) ma = Math.Clamp(ma + f.ProVars.Ma, -6, 6);
            if (f.Id == target.Uin && f.Index == target.Index) md = Math.Clamp(md + f.ProVars.Md, -6, 6);
        }
        // 同头命中前的能力变化须与回合末绝对等级相符。排除正魔防被忽略的分支。
        bool stagesMatch = frame.Spirit0Uid == caster.Uin && frame.Spirit1Uid == target.Uin
            && frame.Spirit0Base.Ma == ma && frame.Spirit1Base.Md == md
            || frame.Spirit1Uid == caster.Uin && frame.Spirit0Uid == target.Uin
            && frame.Spirit1Base.Ma == ma && frame.Spirit0Base.Md == md;
        if (md > 0 || !stagesMatch) return 0;

        if (a.SkillId == 3492)
        {
            // 火牛已行动且没有待细化的主动收益；记录实扣前所有候选中的最大怒火。
            if (_used.Contains(target.Uin) && !_wingEvidence.ContainsKey(target) && !_purifyEvidence.ContainsKey(target))
                _previousMagicHit = new(caster, target, _round, skill.PowerValue, ma, md, rage.States.Max(s => s.Max));
            return 0;
        }
        // 皓彩滋养增威至少20。只用单调关系，即使增威在本次魔攻提升前读取也成立。
        if (prior is null || prior.Round + 1 != _round || prior.Caster != caster || prior.Target != target
            || skill.PowerValue + 20 < prior.Power || ma < prior.Ma || md > prior.Md
            || !_wingEvidence.TryGetValue(target, out var wing) || wing.Healing is not { } heal
            || !wing.FirstCertain || wing.Repeated || wing.RepeatUncertain || wing.BeforeGain.Any(s => s.Flames == 3)
            || wing.LaterIncoming.HasValue) return 0;
        // 即使焚云的最大收益全部在回血前入账，超出的部分也只能来自上一击。
        int wingMax = WingGainBounds(0, rage.Cap, null).Max;
        int previousRawMin = 150 + Math.Max(0, heal.Min - prior.RageBeforeMax - wingMax);
        int gainMin = Math.Max(0, previousRawMin * 4 / 5 - 150);
        if (heal.Min + gainMin < rage.Cap) return 0;
        rage.IncomingProof = $"第{_round}回合皓彩命中后，即使按最低威力伤害结算，反刍也已达到怒火上限。";
        return gainMin;
    }
    private string? IncomingKey(AttackResInfo a,Pet target)
    {
        // 已有独立原帧的普通NPC疯狂打击。未核定的动态威力/血脉技能不能只因同名就复用伤害。
        if(a.OffenseType!=2||a.SkillId!=989||_before.GetValueOrDefault(new(a.OffenseId,a.OffenseIndex))is not{} attacker
            ||_before.GetValueOrDefault(target)is not{} defender)return null;
        return JsonSerializer.Serialize(new{a.OffenseId,a.OffenseIndex,a.SkillId,a.IsShaut,a.IsHurt,
            Attacker=attacker.Id,AttackerLevel=attacker.Level,AttackStages=attacker.Stages,
            AttackBuffs=attacker.Buffs.Where(b=>b.Id!=10).Select(b=>b.Id).Order(),
            Target=target,defender.Id,defender.Level,DefenseStages=defender.Stages,
            DefenseBuffs=defender.Buffs.Where(b=>b.Id!=10).Select(b=>b.Id).Order(),Weather=_damageWeather});
    }
    private void RecordIncomingBase(string key,int min,int max)
    {
        // 本地宝典BattleDamageCalculator：最终威力随机系数0.8～1；不把某一击当作恒定伤害。
        var sample=(Min:Math.Max(0,min),Max:(int)Math.Ceiling((max+1)/.8)-1);
        if(_incomingBases.TryGetValue(key,out var old))
        {
            var intersection=(Min:Math.Max(old.Min,sample.Min),Max:Math.Min(old.Max,sample.Max));
            if(intersection.Min<=intersection.Max)sample=intersection;
        }
        if(_incomingBases.Count>=256)_incomingBases.Clear();
        _incomingBases[key]=sample;
    }
    private void LearnIncomingFromHealing(Pet owner,AttackResInfo action,HealingEvidence? healing)
    {
        if(!_incomingPending.Remove(owner,out var pending)||healing is null||pending.Ambiguous
            ||pending.Round+1!=_round||action.SkillId!=Gather||Find(owner)is not{} pet||healing.Max>=pet.MaxHp)return;
        // 纳火不做威力连续消费，也无焚云新增收益；这时相邻回血差额才能归属上次受击。
        int min=Math.Max(0,healing.Min-pending.Before.Max(s=>s.Max));
        int max=healing.Max-pending.Before.Min(s=>s.Min);
        if(max<min)return;
        RecordIncomingBase(pending.Key,150+pending.ShieldSpent+min,150+pending.ShieldSpent+max);
    }
    private void ApplyLaterIncoming(Pet owner,Rage rage,(int Min,int Max)? gain,int possibleOwnGainAfterHealing=0)
    {
        if(gain is not{} add)return;
        if(_incomingPending.TryGetValue(owner,out var pending)&&pending.Round==_round)
        {
            // 回血只证明读取时刻的怒火。焚云/烜角自身收益的阶段未明时，下一轮回血差额
            // 不能全归给对手：083340 R3焚云回血25→R4纳火233包含这种歧义。
            // 此宽区间只用于学习原伤；不重复增加当前显示怒火，已证扣除个位数仍保留。
            pending.Before=Merge(rage.States.Select(s=>new Span(s.Min,
                Math.Min(rage.Cap,s.Max+possibleOwnGainAfterHealing),s.Flames)));
        }
        Gain(rage,add.Min,add.Max);rage.RawUnknown|=add.Min!=add.Max;
    }
    private void Active(Pet owner, Rage rage, AttackResInfo a)
    {
        var healing = ReadHealing(owner, rage, a);
        LearnIncomingFromHealing(owner,a,healing);
        rage.Deduction=null;rage.HealingMoment=null;
        rage.PhaseUncertain=false;
        var beforeOwnGain=new List<Span>(rage.States);
        int otherGainMin=0,otherGainMax=0;
        // 火牛.jsonl R4：逐日后手收益先进入当前怒火，再结算连续同招消费及反刍回血。
        if (!a.IsMiss && rage.Cap > 0 && a.SkillId == Chase && (_first != owner.Uin || !_firstOrderCertain))
        {
            otherGainMin=_firstOrderCertain?rage.Cap/5:0;otherGainMax=rage.Cap/5;
            Gain(rage,otherGainMin,otherGainMax);
        }
        bool power = a.SkillId is Chase or Wing or Horn || _catalog?.Skill(a.SkillId) is { DamageType: 1 or 2, PowerValue: > 0 };
        bool repeated = power && rage.LastSkill == a.SkillId;
        bool repeatUncertain = repeated && rage.HistoryUnknown;
        rage.RepeatProof = "";rage.FlameProof="";
        int possibleGain = !a.IsMiss && a.SkillId == Wing ? 120 : !a.IsMiss && a.SkillId == Horn
            ? 30 * ((_before.GetValueOrDefault(owner)?.Stages.Count(n => n < 0) ?? 0)
                + a.AttackAffects.Where(f => f.Id == owner.Uin && f.Index == owner.Index)
                    .SelectMany(f => f.BuffVars).Where(b => b.BuffType == 2 && b.Id is >= 1 and <= 13).Select(b => b.Id).Distinct().Count()) : 0;
        bool couldBurst = power && rage.States.Any(s => s.Max + (a.SkillId==Wing?0:possibleGain) >= rage.Cap && s.Flames == 3);
        int prefixSegments = 0;
        if (couldBurst || repeated && rage.HistoryUnknown) prefixSegments = -1;
        else if (repeated)
        {
            // 消费段存在与否取决于本招收益后的怒火；例如0怒先手焚云也会先获得怒火。
            int minGain = !a.IsMiss && a.SkillId == Wing && _firstOrderCertain && _first == owner.Uin
                ? WingGainBounds(_before.GetValueOrDefault(owner)?.Hp ?? 0, rage.Cap, null).Min : 0;
            int low = rage.States.Min(s => Math.Min(120, Math.Min(rage.Cap,s.Min+minGain) / 4));
            int high = rage.States.Max(s => Math.Min(120, Math.Min(rage.Cap,s.Max+possibleGain) / 4));
            prefixSegments = low > 0 ? 1 : high == 0 ? 0 : -1;
        }
        if (!a.IsMiss && rage.Cap > 0)
        {
            if (a.SkillId == Wing && (_first == owner.Uin || !_firstOrderCertain))
            {
                // 完整解析：min(威力伤害*0.2+自身当前精力*0.1,120)。
                // HpVar没有伤害来源标签，RestrainType也只表示相克，不能把合计伤害当威力。
                // 先利用真实出手前HP给出下界；血脉可能回血，四焰爆发可能自伤时保留相应范围。
                int minHp = 0, maxHp = rage.Cap;
                bool firstFlameObservable=false;
                if (_before.TryGetValue(owner, out var source))
                {
                    minHp = source.Hp; // 第四焰在本招收益之后，不能提前拿爆发自伤压低本招收益。
                    maxHp = Math.Min(rage.Cap, source.Hp + (int)Math.Ceiling(rage.States.Max(s => s.Max) * .1));
                    firstFlameObservable=source.Stages[0]<6&&source.Stages[4]<6
                        &&source.IntensifyLock==0&&source.StageLockTurns==0&&a.MyIntensify==0;
                }
                var gain = WingGainBounds(minHp, maxHp, null);
                _wingEvidence[owner] = new()
                {
                    Healing = healing,
                    BeforeGain = new(rage.States), Target = new(a.DefenseId, a.DefenseIndex),
                    MinHp = minHp, MaxHp = maxHp,
                    PrefixSegments = _shield.GetValueOrDefault(new(a.DefenseId, a.DefenseIndex)) > 0 ? -1 : prefixSegments,
                    FirstCertain = _firstOrderCertain,
                    FirstFlameObservable=firstFlameObservable,
                    ShieldBefore=!_shieldUncertain.Contains(owner)&&_shield.TryGetValue(owner,out int beforeShield)?beforeShield:null,
                    Repeated = repeated, RepeatUncertain = repeatUncertain,
                };
                // 消费只按血脉公式；固伤受减免后不能反推消费或新增怒火。
                Gain(rage, _firstOrderCertain ? gain.Min : 0, gain.Max);
                rage.WingDamageUnknown = gain.Min != gain.Max;
            }
            else if (a.SkillId == Horn && _before.TryGetValue(owner, out var source))
            {
                _purifyEvidence[owner]=new()
                {
                    Healing=healing,
                    BeforeGain=new(rage.States),Stages=(int[])source.Stages.Clone(),
                    MayRaiseAttack=!_before.TryGetValue(new(a.DefenseId,a.DefenseIndex),out var foe)||source.Hp<foe.Hp,
                    Repeated=repeated,RepeatUncertain=repeatUncertain,
                };
            }
        }
        // 满怒血脉仍在连续消费前；焚云的威力伤害转怒火不能反向触发本招威力前的满怒资格。
        if (power && rage.Cap > 0)
        {
            if (a.SkillId == Wing && _wingEvidence.TryGetValue(owner,out var wing))
            {
                var gain=WingGainBounds(wing.MinHp,wing.MaxHp,null);
                SettlePower(rage,rage.States,repeated,repeatUncertain,wing.BeforeGain,wing.FirstCertain?gain.Min:0,gain.Max);
            }
            else SettlePower(rage, rage.States, repeated, repeatUncertain);
        }
        else if (!power && a.SkillId != Gather && _catalog?.Skill(a.SkillId) is null && rage.Cap > 0)
            rage.States = Merge(rage.States.Concat(Step(rage.States, rage.Cap, repeat: rage.LastSkill == a.SkillId)));
        // 完整焚云/烜角先细化本招收益，再用回血校准这次结算；不能在校准后重复加收益。
        if (!_wingEvidence.ContainsKey(owner) && !_purifyEvidence.ContainsKey(owner))
        {
            if(power&&rage.Cap>0)ApplySkillHealing(rage,healing,beforeOwnGain,otherGainMin,otherGainMax,repeated,repeatUncertain);
            else ApplyHealing(rage, healing);
        }
        rage.LastSkill = a.SkillId; rage.HistoryUnknown = false;
    }
    private HealingEvidence? ReadHealing(Pet owner, Rage rage, AttackResInfo action)
    {
        // 这四招自身回血只有纳火的200+n/10或反刍的n/10；其他技能可能带独立回血，不混用。
        // 未知原伤或追加实扣与公式不符时保留校准资格。相容的精确值不重置成整十区间。
        // 收窄到满怒等单值后，仍保留限伤触发的校准资格；后续回血不能停止纠偏。
        if (!rage.RawUnknown && !rage.HealingCalibrationEnabled && action.SkillId!=Wing) return null;
        var source = _before.GetValueOrDefault(owner);
        if (action.SkillId is not (Gather or Chase or Wing or Horn) || source is null
            || source.MaxHp <= 0 || source.Hp <= 0) return null;
        var heals = action.AttackAffects.Where(f => f.Id == owner.Uin && f.Index == owner.Index
            && f.HpVar.HpV > 0 && (f.HpVar.HitTimes > 0 || !f.IsPp)).ToArray();
        if (heals.Length != 1) return null;
        int hpBeforeHeal = source.Hp;
        foreach (var affect in action.AttackAffects)
        {
            if (ReferenceEquals(affect, heals[0])) break;
            if (affect.Id == owner.Uin && affect.Index == owner.Index
                && (affect.HasHpReceipt())) hpBeforeHeal = affect.HpVar.HpLeft;
        }
        if (!ResourceHealingEvidence.HasUnclippedAmount(hpBeforeHeal, source.MaxHp, heals[0].HpVar)) return null;
        int? percent = ResourceHealingEvidence.StablePercent(action.MyDetreat, source.HealingRate);
        if (FlatHealingMechanics.MayChangeBeforeHealing(_model, _healingFrame, action)) return null;
        int? flatReduction = ResourceHealingEvidence.FlatReduction(Find(owner), _healingFrame, action);
        if (percent is null || flatReduction is null) return null;
        // 185054 与 171150：花蕾滋养计入纳火主动回血，独立反刍回复不乘这项系数。
        // 只用上轮已跟踪的花蕾且与实收系数完全相符的情况，未知或混合系数仍按原证据处理。
        bool budOnly = action.SkillId != Gather
            && _buds?.Of(owner.Uin == _model.MyUin, owner.Index) is { Present: true, Harvested: false, Nourish: > 0 } bud
            && percent == 100 + 5 * bud.Nourish;
        if (budOnly) percent = 100;
        var bound = ResourceHealingEvidence.ResourceBounds(heals[0].HpVar.HpV, rage.Cap, 10,
            action.SkillId == Gather ? 200 : 0, percent.Value, flatReduction.Value);
        // 用户11-14明确口径：无增减疗的纳火200视为0怒；273/73在上限730时自然唯一。
        if (action.SkillId == Gather && heals[0].HpVar.HpV == 200 && percent == 100 && flatReduction == 0) bound = (0, 0);
        return bound is { } range ? new(range.Min, range.Max,
            $"第{_round}回合主动回血{heals[0].HpVar.HpV}，回复系数{percent}%，定额减疗{flatReduction}点"
            + (budOnly ? "（反刍回血不计花蕾增疗）" : "") + "：已按"
            + (action.SkillId == Gather ? "200+怒火/10" : "怒火/10") + "校准怒火范围。") : null;
    }
    private static void ApplyHealing(Rage rage, HealingEvidence? evidence, IReadOnlyList<Span>? beforeGain = null)
    {
        if (evidence is null) return;
        // 已知公式的精确结果与回血相符时保留个位数；只有矛盾的后续读数才修正旧估算。
        bool Matches(IReadOnlyList<Span> values) => values.Count > 0 && values.All(s => s.Min == s.Max && s.Min >= evidence.Min && s.Max <= evidence.Max);
        if (Matches(rage.States))
        {
            rage.HealingMoment=(rage.States.Min(s=>s.Min),rage.States.Max(s=>s.Max));
            rage.HealingProof = evidence.Proof;
            return;
        }
        // 回血与精确扣除值相符时保留独立个位数。此读数不证明焚云新增收益的内部阶段。
        // 150815 R13→14/15、083340 R5→6均证明不能校准后再无条件加一次收益。
        if (beforeGain is not null && Matches(beforeGain))
        {
            rage.States = Merge(beforeGain);
            rage.RawUnknown = false;
            rage.PhaseUncertain=true;
            rage.HealingMoment=(beforeGain.Min(s=>s.Min),beforeGain.Max(s=>s.Max));
            rage.HealingProof = evidence.Proof + " 回血与此前的扣除结果相符。";
            return;
        }
        // 这是限伤后未知部分的独立读数；保留完整的取整区间，不把旧估算中的个位数当作约束。
        // 先筛焰影历史，再替换怒火区间：满怒加焰影的候选不能套上证明“未满怒”的低值。
        // 仅用重叠决定哪种离散历史仍可能，最终保留完整取整区间，不强留旧估算的个位。
        var compatibleFlames = rage.States.Where(s => s.Min <= evidence.Max && s.Max >= evidence.Min)
            .Select(s => s.Flames).ToHashSet();
        // 没有相容分支时仍允许独立读数纠正旧估算；不清零或凭空重建已知焰影历史。
        var histories = compatibleFlames.Count > 0 ? rage.States.Where(s => compatibleFlames.Contains(s.Flames)) : rage.States;
        rage.States = Merge(histories.Select(s => new Span(evidence.Min, evidence.Max, s.Flames)));
        rage.HealingMoment=(evidence.Min,evidence.Max);
        rage.RawUnknown = rage.States.Any(s => s.Min != s.Max);
        rage.HealingProof = evidence.Proof;
    }
    // 只在本招可能满怒时保留源分支关联；不把某个旧阶段的回血套到另一条焰影历史。
    private static void ApplySkillHealing(Rage rage, HealingEvidence? healing, IReadOnlyList<Span> before,
        int gainMin, int gainMax, bool repeated, bool repeatUncertain, bool damageGain=false)
    {
        rage.PhaseUncertain=false;
        if(healing is null)return;
        bool lifecycle=before.Any(s=>s.Max+gainMax>=rage.Cap);
        var baseline=Step(before,rage.Cap,repeated);
        if(repeatUncertain)baseline=Merge(baseline.Concat(Step(before,rage.Cap,false)));
        if(!lifecycle){ApplyHealing(rage,healing,baseline);return;}
        rage.HealingMoment=(healing.Min,healing.Max);rage.HealingProof=healing.Proof;
        // 有界整数源枚举，不枚举收益；战斗内每次最多4096个源候选。
        long width=before.Sum(s=>(long)s.Max-s.Min+1)*(repeatUncertain?2:1);
        if(width>4096){rage.PhaseUncertain=true;return;}
        var refined=CompatibleSkillHealing(before,rage.Cap,gainMin,gainMax,repeated,repeatUncertain,healing.Min,healing.Max,damageGain);
        if(refined.States.Count>0){rage.States=refined.States;rage.RawUnknown=refined.States.Any(s=>s.Min!=s.Max);}
        // 无相容阶段时保留结算事实，尤其不能用正回血读数复活第四焰已清空的怒火。
        rage.PhaseUncertain=refined.UsedBaseline||refined.States.Count==0;
    }

    // 纯候选细化：普通源仍可读取基线，但不能借别的满怒源保留未经读数支持的收益后上界。
    internal static (List<Span> States,bool UsedBaseline) CompatibleSkillHealing(IReadOnlyList<Span> before,int cap,
        int gainMin,int gainMax,bool repeated,bool repeatUncertain,int healingMin,int healingMax,bool damageGain=false)
    {
        int[] low=[int.MaxValue,int.MaxValue,int.MaxValue,int.MaxValue],high=[-1,-1,-1,-1];
        bool usedBaseline=false;
        void Add(int min,int max,int flames){low[flames]=Math.Min(low[flames],min);high[flames]=Math.Max(high[flames],max);}
        foreach(var source in before)
        for(int n=source.Min;n<=source.Max;n++)
        for(int variant=0;variant<(repeatUncertain?2:1);variant++)
        {
            bool repeat=repeated&&variant==0;
            int baseFlame=n>=cap?(source.Flames+1)%4:source.Flames;
            int baseRage=n>=cap&&baseFlame==0?0:n;
            if(repeat)baseRage-=Math.Min(120,baseRage/4);
            bool oldMatch=baseRage>=healingMin&&baseRage<=healingMax;
            void Candidate(int min,int max,int flames)
            {
                if(repeat){min-=Math.Min(120,min/4);max-=Math.Min(120,max/4);}
                if(oldMatch)
                {
                    // 新焰/第四焰不能被旧阶段回血回滚；未改变焰影的普通分支只保已匹配基线。
                    if(flames!=baseFlame){Add(min,max,flames);usedBaseline|=min<healingMin||max>healingMax;}
                    else {Add(baseRage,baseRage,baseFlame);usedBaseline|=min!=baseRage||max!=baseRage;}
                }
                int from=Math.Max(min,healingMin),to=Math.Min(max,healingMax);
                if(from<=to)Add(from,to,flames);
            }
            int gainedLow=Math.Min(cap,n+gainMin),gainedHigh=Math.Min(cap,n+gainMax);
            if(damageGain&&n<cap)Candidate(gainedLow,gainedHigh,source.Flames);
            else
            {
                if(gainedLow<cap)Candidate(gainedLow,Math.Min(cap-1,gainedHigh),source.Flames);
                if(gainedHigh>=cap){int f=(source.Flames+1)%4;Candidate(f==0?0:cap,f==0?0:cap,f);}
            }
        }
        var compatible=new List<Span>();
        for(int f=0;f<4;f++)if(high[f]>=0)compatible.Add(new(low[f],high[f],f));
        return (compatible,usedBaseline);
    }
    private void ObserveWingEvidence(AttackResInfo action)
    {
        var owner = new Pet(action.OffenseId, action.OffenseIndex);
        if (action.SkillType != 1 || action.SkillId != Wing || !_wingEvidence.TryGetValue(owner, out var evidence)) return;
        evidence.FirstFlameObservable&=action.MyIntensify==0&&!action.IsMiss;
        evidence.FirstFlameSeen |= HasFirstFlameReceipt(action);
        // 正护盾晚包可以撤销此前的缺盾负证据；保留原始BeforeGain，不永久裁历史。
        evidence.ShieldSeen|=action.MyProxy>0;
        var headHealing=_rage.TryGetValue(owner,out var rage)?ReadHealing(owner,rage,action):null;
        evidence.Healing??=headHealing;
        foreach (var affect in action.AttackAffects)
        {
            if(affect.Id==owner.Uin&&affect.HasAllHp)evidence.ShieldConsumptionPossible=true;
            if(affect.Id==owner.Uin&&affect.Index==owner.Index)
            {
                evidence.AttackRaised|=affect.ProVars.Pa>0;evidence.SpeedRaised|=affect.ProVars.Ve>0;
                evidence.ShieldConsumptionPossible|=affect.HpVar.HpV<0
                    ||affect.HpVar.HitTimes>0&&affect.HpVar.HpV<=0
                    ||affect.BuffVars.Any(b=>b.Id==10);
            }
            if (affect.HpVar.HitTimes == 0 && (affect.IsPp || affect.HpVar.HpV == 0)) continue;
            var pet = new Pet(affect.Id, affect.Index);
            if (pet != owner && pet != evidence.Target) continue;
            if (evidence.Seen.Add(JsonSerializer.Serialize(new { affect.Id, affect.Index, affect.HpVar })))
            {
                evidence.Changes.Add((pet, affect.HpVar));
            }
        }
        // 缺盾只用同一个原生头中完整的威力/追加/回血证明，不能把跨敌方动作的晚包0盾倒填到早包。
        var headDamage=action.AttackAffects.Where(f=>f.Id==evidence.Target.Uin&&f.Index==evidence.Target.Index
            &&f.HpVar.HitTimes>0&&f.HpVar.HpV<=0).ToArray();
        evidence.CompleteNoShieldHead|=action.MyProxy==0&&headHealing is not null&&evidence.PrefixSegments>=0
            &&headDamage.Length==evidence.PrefixSegments+2&&headDamage.All(f=>f.HpVar.HitTimes==1);
    }
    private void RefineWingEvidence()
    {
        foreach (var (owner, evidence) in _wingEvidence)
        {
            if (!_rage.TryGetValue(owner, out var rage)) continue;
            var damage = evidence.Changes.Select((change, index) => (change, index))
                .Where(x => x.change.Pet == evidence.Target && x.change.Hp.HitTimes > 0 && x.change.Hp.HpV <= 0).ToArray();
            int minHp = evidence.MinHp, maxHp = evidence.MaxHp;
            int? powerDamage = null;
            // 血脉消费固伤（若有）→威力段→焚云追加段。必须收到独立完整段序，合计HP不拆猜。
            // 这里只读取威力段；追加固伤即使被固减到0，也不拿实际固伤反推怒火。
            if (evidence.PrefixSegments >= 0 && damage.Length == evidence.PrefixSegments + 2
                && damage.All(x => x.change.Hp.HitTimes == 1))
            {
                // 22:29实录连续焚云首段超过120，故不可能是上限120的连续消费固伤。
                // 此种明确排序使用首段威力，不能错读第二段消费固伤作伤害转怒火的基数。
                int powerIndex = evidence.PrefixSegments == 1 && damage[0].change.Hp.HpV < -120 ? 0 : evidence.PrefixSegments;
                powerDamage = Math.Max(0, -(int)damage[powerIndex].change.Hp.HpV);
                int fixedOffset = damage[^1].index;
                for (int i = 0; i < fixedOffset; i++)
                    if (evidence.Changes[i].Pet == owner)
                        minHp = maxHp = evidence.Changes[i].Hp.HpLeft;
            }
            var gain = WingGainBounds(minHp,maxHp,powerDamage);
            // 202421 / 202425 R15：公式 89、追加实扣 81，R16/R32 独立回复 22/222。
            // 实扣可能经过固减，不拿 81 覆盖怒火。保留后续独立回血纠偏资格，
            // 否则即使下一次未截断回血与当前精确值矛盾，ReadHealing 也会直接跳过。
            if (powerDamage.HasValue && evidence.FirstCertain && gain.Min == gain.Max &&
                -damage[^1].change.Hp.HpV != gain.Min)
                rage.HealingCalibrationEnabled = true;
            // 完整威力/追加段与可用回血到齐后，首焰必须与本头实际双强化相容。
            // 只过滤原始来源；随后收益、血脉和回血必须用同一份来源，不能被基线再捡回。
            bool complete=powerDamage.HasValue&&evidence.Healing is not null;
            var firstSources=evidence.FirstFlameSeen
                ? WingFirstFlameSources(evidence.BeforeGain,rage.Cap,true,true,true,true)
                : WingFirstFlameSources(evidence.BeforeGain,rage.Cap,evidence.FirstFlameObservable,
                    evidence.FirstCertain&&complete,evidence.AttackRaised,evidence.SpeedRaised);
            bool missingShield=WingShieldAbsenceObservable(complete&&evidence.CompleteNoShieldHead,evidence.FirstCertain,evidence.ShieldBefore,
                evidence.ShieldSeen,evidence.ShieldConsumptionPossible);
            var sources=WingMissingShieldSources(firstSources,rage.Cap,missingShield);
            rage.FlameProof=firstSources.SequenceEqual(evidence.BeforeGain)?"":evidence.FirstFlameSeen||evidence.AttackRaised&&evidence.SpeedRaised
                ?"本招焚云记录物攻、速度提升，按首焰双强化筛选伤害前满怒来源。"
                :"本招完整焚云头未见首焰双强化，且双项未封顶、未锁强；排除伤害前已满的首焰来源。";
            if(!sources.SequenceEqual(firstSources))rage.FlameProof+=(rage.FlameProof.Length>0?" ":"")
                +"本招完整焚云结算前无盾，结算中未见新盾或耗盾；排除本应新生护盾的伤害前满怒来源。";
            rage.States=Merge(sources.Select(s=>new Span(
                Math.Min(rage.Cap,s.Min+(evidence.FirstCertain?gain.Min:0)),
                Math.Min(rage.Cap,s.Max+gain.Max),s.Flames)));
            SettlePower(rage,rage.States,evidence.Repeated,evidence.RepeatUncertain,sources,
                evidence.FirstCertain?gain.Min:0,gain.Max);
            ApplySkillHealing(rage,evidence.Healing,sources,evidence.FirstCertain?gain.Min:0,
                gain.Max,evidence.Repeated,evidence.RepeatUncertain,damageGain:true);
            ApplyLaterIncoming(owner,rage,evidence.LaterIncoming,evidence.Healing is null?0:gain.Max);
            rage.WingDamageUnknown = powerDamage is null || gain.Min != gain.Max;
        }
    }
    // 不裁焰影上下界；只排除与可观察的首焰双强化矛盾的伤害前来源。
    internal static List<Span> WingFirstFlameSources(IReadOnlyList<Span> before,int cap,bool observable,
        bool complete,bool attackRaised,bool speedRaised)
    {
        if(cap<=0||!observable||!complete||attackRaised!=speedRaised)return new(before);
        var result=new List<Span>();
        foreach(var source in before)
        {
            if(attackRaised)
            {
                if(source.Flames==0&&source.Max>=cap)result.Add(new(cap,cap,0));
            }
            else if(source.Flames!=0)result.Add(source);
            else if(source.Min<cap)result.Add(new(source.Min,Math.Min(source.Max,cap-1),0));
        }
        // 历史与新证据完全不相容时不捏造缺失来源，也不让后续Min/Max读取空集合。
        return result.Count>0?Merge(result):new(before);
    }
    internal static bool WingShieldAbsenceObservable(bool complete,bool firstCertain,int? shieldBefore,
        bool shieldSeen,bool consumptionPossible)=>complete&&firstCertain&&shieldBefore==0&&!shieldSeen&&!consumptionPossible;

    // 已有一/二焰且伤害前满怒必有新盾。只有完整、可观察的缺盾证据才排除对应源值；
    // 零焰仍由双强化确认，三焰可能爆发耗盾，不能借“头部0盾”裁掉第四焰。
    internal static List<Span> WingMissingShieldSources(IReadOnlyList<Span> before,int cap,bool missingShield)
    {
        if(cap<=0||!missingShield)return new(before);
        var result=new List<Span>();
        foreach(var source in before)
            if(source.Flames is not (1 or 2))result.Add(source);
            else if(source.Min<cap)result.Add(new(source.Min,Math.Min(source.Max,cap-1),source.Flames));
        return result.Count>0?Merge(result):new(before);
    }

    // 185054 R4/R62：同一命中头的前两个自身能力回执是独立物攻+1、速度+1，且在伤害前。
    // 尾部的追加伤害即使同值、缺段或被截断，这两个已实收的强化也能独立证明首焰。
    private static bool HasFirstFlameReceipt(AttackResInfo action)
    {
        if (action.IsMiss || action.MyIntensify != 0 || action.OffenseId == action.DefenseId) return false;
        int positivePair = 0;
        foreach (var affect in action.AttackAffects)
        {
            if (affect.Id == action.DefenseId && affect.Index == action.DefenseIndex
                && affect.HpVar is { HitTimes: > 0, HpV: < 0 }) return positivePair == 2;
            if (positivePair == 2 || affect.Id != action.OffenseId || affect.Index != action.OffenseIndex
                || affect.ProVars is { Pa: 0, Pd: 0, Ma: 0, Md: 0, Ve: 0, Sp: 0, Dp: 0, Crit: 0 }) continue;
            var expected = positivePair == 0 ? new SpiritProps(1, 0, 0, 0, 0, 0, 0, 0) : new SpiritProps(0, 0, 0, 0, 1, 0, 0, 0);
            if (affect.ProVars != expected || affect.HpVar is not { HitTimes: 0, HpV: 0 } || affect.BuffVars.Count != 0) return false;
            positivePair++;
        }
        return false;
    }

    private void ObservePurifyEvidence(AttackResInfo action)
    {
        var pet=new Pet(action.OffenseId,action.OffenseIndex);
        if(action.SkillType!=1||action.SkillId!=Horn||!_purifyEvidence.TryGetValue(pet,out var evidence))return;
        if(evidence.Healing is null&&_rage.TryGetValue(pet,out var rage))evidence.Healing=ReadHealing(pet,rage,action);
        // 负速度被净化也可能出现+1，只有出手前速度非负时才用独立双强化确认首焰。
        evidence.FirstFlameSeen |= evidence.Stages[4] >= 0 && HasFirstFlameReceipt(action);
        foreach(var affect in action.AttackAffects.Where(f=>f.Id==pet.Uin&&f.Index==pet.Index))
        {
            string key=JsonSerializer.Serialize(new{affect.ProVars,affect.BuffVars});
            if(!evidence.Seen.Add(key))continue;
            int[] delta=[affect.ProVars.Pa,affect.ProVars.Pd,affect.ProVars.Ma,affect.ProVars.Md,affect.ProVars.Ve,affect.ProVars.Sp,affect.ProVars.Dp,affect.ProVars.Crit];
            for(int i=0;i<8;i++)evidence.Changes[i]+=delta[i];
            foreach(var buff in affect.BuffVars.Where(b=>b.BuffType==2&&b.Id is >=1 and <=13))evidence.Removed.Add(buff.Id);
        }
    }
    private void RefinePurifyEvidence()
    {
        foreach(var(pet,evidence)in _purifyEvidence)
        {
            if(!_rage.TryGetValue(pet,out var rage))continue;
            int certain=evidence.Removed.Count,possible=certain;
            // 后到的解除异常也能使本招达满；先判断焰影自带强化，再认定-1→0是不是净化。
            bool couldRaise=evidence.BeforeGain.Any(s=>s.Flames==0
                &&s.Max+30*(evidence.Removed.Count+evidence.Stages.Count(n=>n<0))>=rage.Cap);
            for(int i=0;i<8;i++)
            {
                if(evidence.Stages[i]>=0)continue;
                possible++;
                bool otherRaise=evidence.Stages[i]==-1&&(i==0&&(evidence.MayRaiseAttack||couldRaise)||i==4&&couldRaise);
                if(!otherRaise&&evidence.Stages[i]+evidence.Changes[i]>=0)certain++;
            }
            List<Span> sources = evidence.BeforeGain;
            int gainMin = 30 * certain, gainMax = 30 * possible;
            if (evidence.FirstFlameSeen && sources.Any(s => s.Flames == 0 && s.Max + gainMax >= rage.Cap))
            {
                // 实收首焰定住的是净化后满怒。后面的连续消费仍由 SettlePower 正常扣除。
                sources = new() { new(rage.Cap, rage.Cap, 0) };
                gainMin = gainMax = 0;
                rage.FlameProof = "本招烜角实收首焰的物攻、速度提升，确认净化后已满怒。";
            }
            rage.States=Merge(sources.Select(s=>new Span(Math.Min(rage.Cap,s.Min+gainMin),
                Math.Min(rage.Cap,s.Max+gainMax),s.Flames)));
            SettlePower(rage,rage.States,evidence.Repeated,evidence.RepeatUncertain);
            ApplySkillHealing(rage,evidence.Healing,sources,gainMin,gainMax,
                evidence.Repeated,evidence.RepeatUncertain);
            ApplyLaterIncoming(pet,rage,evidence.LaterIncoming,evidence.Healing is null?0:gainMax);
        }
    }
    /// <summary>已知威力和精力时按公式取整数；只对未知输入保留边界。</summary>
    internal static (int Min, int Max) WingGainBounds(int minHp, int maxHp, int? powerDamage)
    {
        minHp = Math.Max(0, minHp); maxHp = Math.Max(minHp, maxHp);
        long low = 2L * Math.Max(0, powerDamage ?? 0) + minHp;
        long high = powerDamage.HasValue ? 2L * Math.Max(0, powerDamage.Value) + maxHp : 1200L;
        return ((int)Math.Min(120, low / 10), (int)Math.Min(120, high / 10));
    }
    private static List<Span> Step(IEnumerable<Span> states, int cap, bool repeat)
    {
        var output = new List<Span>();
        foreach (var s in states)
        {
            int min = s.Min, max = s.Max;
            min = Math.Max(0, min); max = Math.Max(min, max);
            if (min < cap) output.Add(new(min, Math.Min(cap - 1, max), s.Flames));
            if (max >= cap)
            { int flames = s.Flames + 1; output.Add(flames >= 4 ? new(0, 0, 0) : new(cap, cap, flames)); }
        }
        return Merge(repeat ? output.Select(s =>
        { var after=YakRageEvidence.AfterRepeat(s.Min,s.Max); return new Span(after.Min,after.Max,s.Flames); }) : output);
    }
    // 资格先读、收益后入账；只用于焚云伤害转怒火，不改变烜角净化等已验证的前置收益。
    private static List<Span> StepBeforeDamageGain(IReadOnlyList<Span> before,int cap,int gainMin,int gainMax)
    {
        var output=new List<Span>();
        foreach(var source in before)
        {
            if(source.Min<cap)
                output.Add(new(Math.Min(cap,source.Min+gainMin),Math.Min(cap,Math.Min(cap-1,source.Max)+gainMax),source.Flames));
            if(source.Max>=cap)
            {
                int flames=source.Flames+1;
                output.Add(flames>=4?new(0,0,0):new(cap,cap,flames));
            }
        }
        return Merge(output);
    }
    private void SettlePower(Rage rage, IEnumerable<Span> gained, bool repeated, bool repeatUncertain,
        IReadOnlyList<Span>? beforeDamageGain=null,int gainMin=0,int gainMax=0)
    {
        var afterBlood=beforeDamageGain is null?Step(gained,rage.Cap,repeat:false)
            :StepBeforeDamageGain(beforeDamageGain,rage.Cap,gainMin,gainMax);
        rage.Deduction=null;rage.RepeatProof="";
        if(repeated&&!repeatUncertain&&afterBlood.Min(s=>s.Min)==afterBlood.Max(s=>s.Max))
        {
            int before=afterBlood[0].Min,after=YakRageEvidence.AfterRepeat(before,before).Min;
            rage.Deduction=new(_round,before,before-after,after);
            rage.RepeatProof=$"本次连续惩罚：{before}−{before-after}＝{after}（本招收益及满怒结算之后）。";
        }
        // afterBlood已经处理满怒；此处仅扣除，不能再加一层焰影。
        rage.States=Merge(afterBlood.Select(s=>
        { var after=repeated?YakRageEvidence.AfterRepeat(s.Min,s.Max):(s.Min,s.Max); return new Span(after.Item1,after.Item2,s.Flames); }));
        if(repeatUncertain)rage.States=Merge(rage.States.Concat(afterBlood));
    }
    private static void Gain(Rage rage, int min, int max) => rage.States = Merge(rage.States.Select(s =>
        new Span(Math.Min(rage.Cap, s.Min + min), Math.Min(rage.Cap, s.Max + max), s.Flames)));
    private static List<Span> Merge(IEnumerable<Span> states) => states.GroupBy(s => s.Flames)
        .Select(g => new Span(g.Min(s => s.Min), g.Max(s => s.Max), g.Key)).OrderBy(s => s.Flames).ToList();
    // 离散候选是诊断历史，不能作为已确认的层数范围放进普通摘要。
    internal static (string Detail, string SummarySuffix) FormatFlames(int min, int max) => min == max
        ? ($"焰影：{min}/4（全局保留）", $" · 焰影 {min}/4")
        : ("焰影：待核实（当前证据不能唯一确定层数）", "");
    private bool Publish()
    {
        bool changed = false;
        foreach (var pair in _rage)
        {
            var pet = pair.Key; var rage = pair.Value; var sp = Find(pet);
            if (sp is null) continue;
            if (!Eligible(pet)) { changed |= sp.TalentDisplayMarks.Remove(SelfKey); continue; }
            int min = rage.States.Min(s => s.Min), max = rage.States.Max(s => s.Max);
            int fMin = rage.States.Min(s => s.Flames), fMax = rage.States.Max(s => s.Flames);
            var flames = FormatFlames(fMin, fMax);
            string summary = "";
            var sb = new StringBuilder("反刍");
            // 离场仍沿用同一份怒火；受击后读数未定时省略数值，不能把候选下界当成零。
            if (rage.Cap > 0 && (min == max || _field.GetValueOrDefault(pet.Uin) == pet.Index))
            {
                string reading = $"{CounterValueText.Bounds(min, max)}/{rage.Cap}";
                summary = "怒火值 " + reading;
                sb.Append("\n怒火值：").Append(reading);
            }
            if (fMin == fMax) summary += summary.Length > 0 ? flames.SummarySuffix : $"焰影 {fMin}/4";
            sb.Append('\n').Append(flames.Detail);
            if (rage.WingDamageUnknown && min != max) sb.Append("\n焚云炽翼按威力伤害×0.2+当前精力×0.1计算，上限120；当前帧未区分威力段与固伤段。");
            if(rage.FlameProof.Length>0)sb.Append('\n').Append(rage.FlameProof);
            if(rage.PhaseUncertain)sb.Append("\n本招回血读取阶段仍未确认；保留已结算的焰影／爆发，不从旧阶段读数回滚。");
            if (pet.Uin == _model.RivalUin && sp.TalentId == 0) sb.Append("\n对方血脉未公开，以上仅按反刍候选推断。");
            if (rage.LastSkill != 0) sb.Append("\n上次主动技能：").Append(_catalog?.Skill(rage.LastSkill)?.Name ?? "#" + rage.LastSkill);
            if (rage.HistoryUnknown) sb.Append("\n连续使用判定待确认。");
            if (rage.HealingProof.Length > 0) sb.Append('\n').Append(rage.HealingProof);
            if (rage.RepeatProof.Length > 0) sb.Append('\n').Append(rage.RepeatProof);
            if (rage.IncomingProof.Length > 0) sb.Append('\n').Append(rage.IncomingProof);
            if (rage.HealingMoment is { } moment && moment.Min == moment.Max)
                sb.Append($"\n本招回血读取怒火：{moment.Min}。");
            sb.Append("\n满怒焰影先于连续同招消费；焚云的伤害转怒火不反向触发本招威力前满怒，其他前置收益按各招条件结算。");
            var mark = new TalentDisplayMark("yak_rage", sb.ToString(), HoverOnly: true,
                Summary: summary) { ResourceLayers = rage.Cap > 0 && min == max ? min : null,
                    SecondaryLayers = fMin == fMax ? fMin : null };
            if (!sp.TalentDisplayMarks.TryGetValue(SelfKey, out var old) || old != mark) { sp.TalentDisplayMarks[SelfKey] = mark; changed = true; }
        }
        return changed;
    }
    internal (int Min, int Max, int FlamesMin, int FlamesMax)? Read(uint uid, byte index) => _rage.TryGetValue(new(uid, index), out var s)
        ? (s.States.Min(p => p.Min), s.States.Max(p => p.Max), s.States.Min(p => p.Flames), s.States.Max(p => p.Flames)) : null;
    public DeductionReadout? ReadDeduction(uint uid,byte index)=>_rage.GetValueOrDefault(new(uid,index))?.Deduction;
    public (int Min,int Max)? ReadHealingMoment(uint uid,byte index)=>_rage.GetValueOrDefault(new(uid,index))?.HealingMoment;
}
