using System.Text.RegularExpressions;

namespace Tianji.Core.Combat;

/// <summary>
/// 青钟翾狐、云举瑶鹿和爱丽赛亚的自身资源。只发布血脉文本，不改HP/PP/强化、不发送帧。
/// 资料：雷鸣千古47、灵珏御光36、技能2996–2999/2855–2858/3699–3701完整解析。
/// 减伤比例与护盾已知时按公式保留整数候选；缺帧、合并多段及通灵保命另行保留范围。
/// </summary>
public sealed partial class FieldResourceMechanics(CombatModel model)
{
    public const uint Fox = 3081, Deer = 3018, Rabbit = 3317;
    internal const uint FoxDance = 2996;
    public const string FoxKey = "field-resource/fox", DeerKey = "field-resource/deer", RabbitKey = "field-resource/rabbit";
    private readonly record struct Pet(uint Uin, byte Index);
    private readonly record struct Head(uint Uin, byte Index, byte Type, uint Skill);
    private sealed class Resource
    {
        public int Min, Max;
        public long WheelMin;
        public long? WheelMax = 0;
        public uint DanceEnd;
        public (uint Round, int Hp, bool AlreadyHit)? ThunderStrike;
        public bool CarriedRabbit;
        public uint RabbitGuardUntil;
        public uint GoldGuardUntil;
        public SlyState? Sly;
        public int DeerHits, ShieldMin, ShieldMax;
        public bool DeerFatalUnknown;
        public bool DeerChannelled, DeerShieldBand, DeerMergedHits;
        public bool DeerUpperFromMissingHits;
        public string LastHeal = "";
    }
    private readonly Dictionary<Pet, Resource> _resources = new();
    private readonly Dictionary<uint, byte> _field = new();
    private readonly Dictionary<Pet, uint> _retired = new();
    private readonly Dictionary<(Pet, uint), (uint Start, uint End)> _chains = new();
    private readonly RoundHealth<Pet> _health = new();
    private Dictionary<Pet, int> _hp => _health.Current;
    internal int? ObservedHp(uint uid, byte index) =>
        _hp.TryGetValue(new(uid, index), out int hp) ? hp : null;

    private readonly Dictionary<Pet, byte[]> _pps = new();
    private readonly HashSet<Head> _heads = new();
    private readonly HashSet<(Head Source, Pet Target)> _wheelWuShengHits = new();
    private readonly HashSet<uint> _actors = new();
    private readonly HashSet<Pet> _hit = new();
    private readonly HashSet<string> _effects = new(StringComparer.Ordinal);
    private uint _round, _decision;
    private bool _begun, _fromStart;
    private CombatCatalog? _catalog;
    private FightResult? _healingFrame;
    private bool Known(uint uid) => uid != 0 && (uid == model.MyUin || uid == model.RivalUin);
    private SpiritState? Find(Pet p) => !Known(p.Uin) ? null
        : BattleState.Find(p.Uin == model.MyUin ? model.MySpirits : model.RivalSpirits, p.Index);
    private static Head Header(AttackResInfo a) => new(a.OffenseId, a.OffenseIndex, a.SkillType, a.SkillId);
    private bool Relevant(SpiritState sp) => sp.Id is Fox or Deer or Rabbit or SunDragon or Gold or FrostDragon or FrostJudge
        || BloodRules.HasAwakenedTalent(sp, SlyTalent);
    // 0=明确未觉醒；1=对手隐藏血脉；2=帧明确觉醒。携带3699的被动不要求血脉。
    private int Blood(Pet p, ushort talent) => BloodRules.HasAwakenedTalent(Find(p), talent) ? 2
        : p.Uin == model.RivalUin && Find(p) is { TalentId: 0 } ? 1 : 0;
    private int Cap(Pet p) => Find(p) is { MaxHp: > 0 } sp ? Math.Min(650, (int)sp.MaxHp) : 650;
    private Resource? Ensure(Pet p)
    {
        if (Find(p) is not { } sp || !Relevant(sp)) return null;
        if (sp.Id is FrostDragon or FrostJudge && !BloodRules.HasAwakenedTalent(sp, SlyTalent)) return null;
        if (_resources.TryGetValue(p, out var s)) return s;
        if (sp.Id == Gold) _hasGold = true;
        s = new() { CarriedRabbit = sp.SkillIds.Contains((ushort)3699), ShieldMin = sp.Shield, ShieldMax = sp.Shield };
        if (!_fromStart && (sp.Id is Deer or Gold || _field.GetValueOrDefault(p.Uin) == p.Index))
        {
            s.Max = sp.Id == Gold ? 700 : sp.Id == SunDragon ? 3 : sp.Id == Fox ? 9 : Blood(p, 36) == 0 ? 0 : Cap(p);
            s.DeerFatalUnknown = sp.Id == Deer;
            s.WheelMax = null;
        }
        if (BloodRules.HasAwakenedTalent(sp, SlyTalent))
        {
            _hasSly = true;
            s.Sly = new() { MayHaveEntered = !_fromStart };
            if (_field.GetValueOrDefault(p.Uin) == p.Index) s.Sly.Enter();
        }
        _resources[p] = s; return s;
    }
    public void Reset()
    {
        _frostPacts.Clear();
        _frostWindows.Clear();
        _swordIntentEvidence.Clear();
        _swordQiEvidence.Clear();
        _swordThirdRound.Clear();
        _swordOpening.Clear();
        _swordSecond.Clear();
        _swordTeamKnown.Clear();
        _swordGuard.Clear();
        PublishSwordGuard();
        _swordRenew.Clear();
        _fallenSwordQi.Clear();
        _sun.Clear();
        ClearPublished(); _resources.Clear(); _field.Clear(); _retired.Clear(); _chains.Clear(); _health.Reset(); _pps.Clear();
        _heads.Clear(); _wheelWuShengHits.Clear(); _actors.Clear(); _hit.Clear(); _effects.Clear(); _round = _decision = 0;
        _begun = _fromStart = _hasGold = _hasSly = false; _catalog = null; _healingFrame = null;
    }
    public void Begin()
    {
        _begun = true; _fromStart = model.Round == 0;
        if (_fromStart) _swordTeamKnown.UnionWith([model.MyUin, model.RivalUin]);
        _field[model.MyUin] = (byte)model.MyActiveIndex; _field[model.RivalUin] = (byte)model.RivalActiveIndex;
        foreach (var (uid, team) in new[] { (model.MyUin, model.MySpirits), (model.RivalUin, model.RivalSpirits) })
            foreach (var sp in team)
            {
                var pet = new Pet(uid, (byte)sp.Index);
                if (_fromStart && sp.Id == FrostJudge && _field.GetValueOrDefault(uid) == sp.Index)
                    _swordOpening.Add(pet);
                Ensure(pet);
                if (CarriesFrostPact(sp) && !_frostPacts.ContainsKey(pet))
                {
                    var pact = _frostPacts[pet] = new();
                    if (!_fromStart) pact.LoseHistory();
                    else if (_field.GetValueOrDefault(uid) == sp.Index) pact.Enter(starter: true);
                }
            }
        Publish();
    }
    private void Enter(uint uid, byte index, bool explicitChange = false)
    {
        var entering = new Pet(uid, index);
        if (!Known(uid) || index is < 1 or > 6 || Find(entering) is not { Id: > 0 }) return;
        byte old = _field.GetValueOrDefault(uid); if (old == index) return;
        var leaving = new Pet(uid, old);
        if (explicitChange)
        {
            _retired.Remove(entering);
            if (old > 0) _retired[leaving] = Math.Max(_round, model.Round) + 1;
        }
        if (_resources.TryGetValue(leaving, out var s))
        {
            if (Find(leaving)?.Id == SunDragon) { s.Min = s.Max = 0; _sun.Remove(leaving); }
            if (Find(leaving)?.Id == Fox) { s.Min = s.Max = 0; s.LastHeal = ""; s.DanceEnd = 0; s.ThunderStrike = null; }
            if (Find(leaving)?.Id == Rabbit) { s.WheelMin = 0; s.WheelMax = 0; s.RabbitGuardUntil = 0; }
            if (Find(leaving)?.Id == Gold) s.GoldGuardUntil = 0;
            // 瑶鹿灵气换下保留。不同技能累计不是灵气，本观察器不改原战斗/登场免控实现。
        }
        if (_frostPacts.TryGetValue(leaving, out var oldPact)) oldPact.Leave();
        _frostWindows.Remove(leaving);
        _swordIntentEvidence.Remove(leaving);
        _swordThirdRound.Remove(leaving);
        _swordSecond.Remove(leaving);
        _swordOpening.Remove(leaving);
        _swordGuard.Remove(leaving);
        _swordRenew.Remove(leaving);
        _fallenSwordQi.Remove(entering);
        if (Find(entering)?.Id == FrostJudge && old != 0) _swordOpening.Add(entering);
        if (old != 0 && Find(leaving)?.Died == true && _hp.GetValueOrDefault(leaving, 1) > 0)
            SwordFainted(leaving);
        // 剑气归受术者，双方换宠都不搬移或清空。164401 R56 仍吸取了两个场下位置。
        foreach (var key in _chains.Keys.Where(k => k.Item1 == leaving).ToArray()) _chains.Remove(key);
        _field[uid] = index; Ensure(entering)?.Sly?.Enter();
        if (_frostPacts.TryGetValue(entering, out var pact)) pact.Enter();
    }
    public void OnReplace(ReplaceSpirit change)
    {
        if (!_begun) Begin();
        if (!_field.ContainsKey(change.Id)) _field[change.Id] = change.OldIndex;
        Enter(change.Id, change.NewIndex, true); Publish();
    }
    private bool Retired(Pet p) => _retired.TryGetValue(p, out uint until) && _round <= until && _field.GetValueOrDefault(p.Uin) != p.Index;
    private bool Continuing(AttackResInfo a) => _chains.TryGetValue((new(a.OffenseId, a.OffenseIndex), a.SkillId), out var c) && c.Start < _round && c.End >= _round;
    private static bool FirstSegmentEvidence(AttackResInfo a) => a.SkillId switch
    {
        // 鸣钟首段吸取至少50；续段只有对方固伤，不会把每轮血脉至多9点回复当首段吸取。
        2997 => a.Weather != 0 && a.SkillBgFlag == 3 || a.AttackAffects.Any(af => af.Id == a.OffenseId && af.Index == a.OffenseIndex && af.HpVar.HitTimes > 0 && af.HpVar.HpV >= 50),
        // 远举首段才有自身回复/重置强化，续段只有敌方固伤。
        2856 => a.AttackAffects.Any(af => af.Id == a.OffenseId && af.Index == a.OffenseIndex
            && (af.HpVar.HitTimes > 0 && af.HpVar.HpV > 0 || af.ProVars != new SpiritProps(0,0,0,0,0,0,0,0))),
        _ => false,
    };
    private bool Executed(AttackResInfo a)
    {
        if (a.IsMiss || a.AttackAffects.Any(af => af.HasAllHp || af.HpVar.HitTimes > 0 || !af.IsPp &&
            (af.HpVar.HpV != 0 || af.BuffVars.Count > 0 || af.ProVars != new SpiritProps(0, 0, 0, 0, 0, 0, 0, 0)))) return true;
        var p = new Pet(a.OffenseId, a.OffenseIndex); var sp = Find(p);
        int slot = sp is null ? -1 : Array.IndexOf(sp.SkillIds, (ushort)a.SkillId);
        return slot >= 0 && _pps.TryGetValue(p, out var before) && before[slot] > 0
            && a.AttackAffects.Any(af => af.Id == p.Uin && af.Index == p.Index && af.IsPp && af.PpVar.Length > slot && af.PpVar[slot] < before[slot]);
    }
    private int ChainLength(uint skill)
    {
        if (skill is 2997 or 1305 or 3700) return 3;
        if (skill == 2856) return 2;
        var match = Regex.Match(_catalog?.Skill(skill)?.Description ?? "", @"连续\s*([2-9二三四五六七八九])\s*回合发动");
        if (!match.Success) return 1;
        char c = match.Groups[1].Value[0]; return char.IsAsciiDigit(c) ? c - '0' : "〇一二三四五六七八九".IndexOf(c);
    }
    private void BeginRound(uint round)
    {
        if (round > _round + 1)
        {
            foreach (var pact in _frostPacts.Values) pact.LoseHistory();
            // 缺轮期间可能换下、返场或重施，不能继续显示旧的冰霜映魄/剑意裁芒倒计时。
            _frostWindows.Clear();
            _swordIntentEvidence.Clear();
            _swordQiEvidence.Clear();
            _swordThirdRound.Clear();
            _swordOpening.Clear();
            _swordSecond.Clear();
            _swordTeamKnown.Clear();
            _swordGuard.Clear();
            _swordRenew.Clear();
            _fallenSwordQi.Clear();
        }
        _frostWeather = model.State.WeatherEndRound > round ? model.State.WeatherId : 0;
        if (_round != 0 && round > _round + 1)
            foreach (var (p, s) in _resources)
            {
                if (s.Sly is { } sly) { sly.MayHaveEntered = true; sly.Min = 0; sly.Max = 3; }
                if (Find(p)?.Id == Gold) { s.Min = 0; s.Max = 700; s.GoldGuardUntil = 0; continue; }
                if (_field.GetValueOrDefault(p.Uin) != p.Index) continue;
                s.Min = 0; s.Max = Find(p)?.Id switch { SunDragon => 3, Fox => 9, _ => Blood(p, 36) == 0 ? 0 : Cap(p) };
                s.WheelMin = 0; s.WheelMax = null;
                s.RabbitGuardUntil = 0;
                s.DeerFatalUnknown |= Find(p)?.Id == Deer && !s.DeerChannelled;
                s.DeerShieldBand = false;
                if (Find(p) is { Id: Rabbit } rabbit && !rabbit.SkillIds.Contains((ushort)3699) && rabbit.SkillIds.All(id => id != 0))
                    s.WheelMax = 0;
            }
        foreach (var s in _resources.Values)
        {
            s.DeerHits = 0;
            s.DeerMergedHits = false;
        }
        bool consecutive = _round != 0 && model.Round == _round && round == _round + 1;
        _goldWeather = model.State.WeatherEndRound > round ? model.State.WeatherId : 0;
        _round = round; _heads.Clear(); _wheelWuShengHits.Clear(); _actors.Clear(); _hit.Clear(); _effects.Clear(); _hp.Clear(); _pps.Clear();
        foreach (var (uid, team) in new[] { (model.MyUin, model.MySpirits), (model.RivalUin, model.RivalSpirits) })
            foreach (var sp in team)
            {
                var p = new Pet(uid, (byte)sp.Index); _hp[p] = sp.Hp;
                if (consecutive && sp.Id == Deer && sp.FieldStatusKnown && _field.GetValueOrDefault(uid) == p.Index
                    && _resources.TryGetValue(p, out var deer))
                    deer.ShieldMin = deer.ShieldMax = sp.Shield;
                if (sp.Id == SunDragon) Sun(p).BeginRound(sp);
                if (sp.PpKnown) _pps[p] = (byte[])sp.Pps.Clone();
            }
    }
    public void ObserveRound(FightResult result, CombatCatalog? cat, Action<string>? trace = null)
    {
        if (!model.MySpirits.Concat(model.RivalSpirits).Any(Relevant)) return;
        if (!_begun) Begin();
        if (result.Round < _round || result.Round < model.Round) return;
        _catalog = cat ?? _catalog;
        _healingFrame = result;
        _health.BeginPacket(_round != result.Round);
        if (_round != result.Round) BeginRound(result.Round);
        // 仅在同一实际包内看见双方主动动作时采用其先后。跨补帧到达顺序不是出手顺序。
        // 220515 R3：疯狂迷惑有命中标志、没有效果明细。单独出现的普通技能仍能证明先后手。
        // 只用它排顺序；给自己算主动得尾仍按下方 execution 检查。
        bool EmptyOrderWitness(AttackResInfo action) =>
            action is { IsHurt: true, IsMiss: false, AttackAffects.Count: 0 }
            && _field.GetValueOrDefault(action.OffenseId) == action.OffenseIndex
            && !ContinuationKnowledge.BySkill.ContainsKey(action.SkillId)
            && !result.Blocks.Any(b => b.Value is AttackResInfo other && !ReferenceEquals(other, action)
                && other.OffenseId == action.OffenseId && other.SkillType is >= 1 and <= 4);
        bool FoxChose(AttackResInfo a) => a.OffenseId == model.MyUin && Find(new(a.OffenseId,a.OffenseIndex))?.Id == Fox
            && model.ContinuationActions.Matches(_round, a.OffenseIndex, a.SkillId);
        bool FoxChoseOther(AttackResInfo a) => a.SkillType == 1 && a.OffenseId == model.MyUin
            && Find(new(a.OffenseId,a.OffenseIndex))?.Id == Fox && model.ContinuationActions.ConfirmedOtherSkill(_round, a.OffenseIndex, a.SkillId);
        var order = result.Blocks.Select(b => b.Value).OfType<AttackResInfo>()
            .Where(a => Known(a.OffenseId) && a.SkillType is >= 1 and <= 4 && !Retired(new(a.OffenseId, a.OffenseIndex))
                && (a.SkillType != 1 || a.SkillId != 0 && !FoxChoseOther(a)
                    && (!Continuing(a) || FoxChose(a) || a.SkillId == 2997 && FirstSegmentEvidence(a))
                    && (Executed(a) || EmptyOrderWitness(a))))
            .DistinctBy(a => a.OffenseId).Select(a => a.OffenseId).ToArray();
        foreach (var block in result.Blocks)
        {
            if (block.Value is BuffAffect b)
            { ObserveBuff(b); if (b.Other is { } other) ObserveBuff(other); continue; }
            if (block.Value is not AttackResInfo a || !Known(a.OffenseId)) continue;
            var pet = new Pet(a.OffenseId, a.OffenseIndex);
            bool pending = Continuing(a);
            bool uncertainUse = pending && a.SkillType == 1 && !FirstSegmentEvidence(a) && !FoxChose(a);
            bool continuation = a.SkillType == 5 || FoxChoseOther(a);
            bool execution = Executed(a);
            bool eligible = !Retired(pet) || a.IsReturningSlot(_retired.GetValueOrDefault(pet), _round);
            bool selected = eligible && a.SkillType is >= 1 and <= 4 && !continuation && (a.SkillType != 1 || a.SkillId != 0 && execution);
            if (selected && _heads.Add(Header(a)))
            {
                if (!Retired(new(a.DefenseId, a.DefenseIndex))) Enter(a.DefenseId, a.DefenseIndex);
                if (a.SkillType == 2 && a.SkillId is >= 1 and <= 6) Enter(a.OffenseId, (byte)a.SkillId, true);
                else Enter(a.OffenseId, a.OffenseIndex);
            }
            if (Retired(pet) || a.SkillType != 2 && _field.GetValueOrDefault(pet.Uin) != pet.Index) continue;
            bool active = selected && _actors.Add(a.OffenseId) && a.SkillType == 1;
            bool swordSegment = a.SkillId == SwordStrikeSkill && a.SkillType is 1 or 5 && execution &&
                ObserveSwordSegment(pet, a);
            if (!swordSegment && active && !uncertainUse) ObserveFrostWindow(pet, a);
            if (_frostPacts.Count > 0)
            {
                ObserveFrostAction(pet, a, active, uncertainUse, execution);
                ObserveFrostBoosts(a);
            }
            if (_hasGold && active && Find(pet)?.Id == Gold) GoldCast(pet, a);
            if (_hasGold && a.SkillId == GoldValley) GoldWeather(a);
            // 四招的变身模型均为12684，宝典限定为通灵后。只认施放方自己的专属变身。
            if (a.SkillType is 1 or 5 && a.SkillId is >= 2855 and <= 2858 && a.SuperformType is >= 1 and <= 4
                && Find(pet)?.Id == Deer && Blood(pet, 36) == 2 && Ensure(pet) is { DeerChannelled: false } deer)
            {
                deer.DeerChannelled = true;
                deer.DeerFatalUnknown = false;
                deer.DeerShieldBand = false;
                deer.Min = 0; deer.Max = Cap(pet); deer.LastHeal = "";
            }
            if (a.SkillType is 1 or 5)
                ObserveSun(a, pet, new(a.DefenseId, a.DefenseIndex), active, execution);
            if (active)
            {
                int length = ChainLength(a.SkillId);
                if (!uncertainUse)
                    foreach (var key in _chains.Keys.Where(k => k.Item1 == pet).ToArray()) _chains.Remove(key);
                if (length > 1)
                {
                    var old = _chains.GetValueOrDefault((pet, a.SkillId));
                    _chains[(pet, a.SkillId)] = (uncertainUse ? old.Start : _round, _round + (uint)length - 1);
                }
                Use(pet, a, order.Length == 2 ? order[1] == pet.Uin : null, uncertainUse);
            }
            if (a is { SkillType:1, SkillId:2998 } && _resources.TryGetValue(pet, out var fox) && fox.ThunderStrike?.Round == _round)
                ConfirmThunderStrikeTails(pet, fox, a);
            bool sourceHit = false, targetHit = false;
            foreach (var af in a.AttackAffects)
            {
                // 真实HP签名不含PP数组/IsPp，复合HP与PP补帧不重放同一伤害；包内重复段保留序号。
                var target = new Pet(af.Id, af.Index);
                if (_health.TakeHit(a, target, af))
                {
                    if (target.Uin == a.DefenseId && target.Index == a.DefenseIndex && target.Uin != pet.Uin
                        && a.IsHurt && !a.IsMiss && af.HpVar is { HitTimes: 1, HpV: 0 }
                        && _resources.TryGetValue(target, out var shielded) && shielded.DeerChannelled
                        && shielded.ShieldMin == shielded.ShieldMax && shielded.ShieldMin != a.OtherProxy)
                        targetHit = true;
                    CalibrateDeerHealing(target, a, af);
                    if (_hasGold) GoldDamage(pet, target, a, af);
                    if (_hasSly) ObserveSly(pet, target, a, af);
                    Damage(target, a, af);
                    if (af.HpVar is { HitTimes: > 0, HpV: < 0 })
                    {
                        sourceHit |= target == pet;
                        targetHit |= target.Uin == a.DefenseId && target.Index == a.DefenseIndex;
                    }
                }
                // 跟 CombatModel 一致：先单体，后该侧全队。整队精力是状态，不能再作为六次受击。
                if (af.HasAllHp && Find(target) is not null && _health.TakeTeam(a, af))
                    ObserveTeamHp(target, af.AllSpiritsHp);
                af.RecordPp(_pps, target);
            }
            if (a.SkillType is 1 or 5)
            {
                if (sourceHit) ReadDeerShield(pet, a.MyProxy);
                if (targetHit) ReadDeerShield(new(a.DefenseId, a.DefenseIndex), a.OtherProxy);
            }
            if (_hasGold && a.SkillId != GoldValley) GoldWeather(a);
        }
        if (_hasGold && result.CombatResInfo is not null) GoldEndRound();
        Publish(); trace?.Invoke($"field-resources round={_round} pets={_resources.Count}");
    }
    private void GainTail(Pet p, Resource s, int min, int max, bool bloodOnly)
    {
        int blood = Blood(p, 47);
        if (bloodOnly && blood == 0) return;
        s.Min = Math.Min(9, s.Min + (bloodOnly && blood == 1 ? 0 : min)); s.Max = Math.Min(9, s.Max + max);
        if (bloodOnly) s.LastHeal = _hp.GetValueOrDefault(p) == 0 ? "阵亡，本次无回复。" : "";
    }
    private void Use(Pet p, AttackResInfo a, bool? later, bool uncertain)
    {
        var s = Ensure(p); if (s is null) return;
        switch (Find(p)!.Id)
        {
            case Fox:
                GainTail(p, s, uncertain ? 0 : 1, 1, true);
                if (a.SkillId == FoxDance) s.DanceEnd = _round + 6;
                if (a.SkillId == 2998)
                {
                    if (later != false) GainTail(p, s, later == true ? 1 : 0, 1, false);
                    s.ThunderStrike = (_round, _hp.GetValueOrDefault(p), _hit.Contains(p));
                }
                break;
            case Deer:
                int blood = Blood(p, 36); if (blood == 0) break;
                var values = Enumerable.Range(s.Min, s.Max - s.Min + 1).Select(n => Math.Min(Cap(p), n < 300 ? n + 30 : n)).ToArray();
                s.Min = blood == 1 || uncertain ? Math.Min(s.Min, values.Min()) : values.Min(); s.Max = Math.Max(values.Max(), blood == 1 || uncertain ? s.Max : 0);
                break;
            case Rabbit:
                if (a.SkillId == 3699)
                {
                    s.CarriedRabbit = true;
                    if (!a.IsMiss) s.RabbitGuardUntil = _round + 6;
                }
                break;
        }
    }
    private void Damage(Pet p, AttackResInfo a, AttackAffect af)
    {
        bool onField = _field.GetValueOrDefault(p.Uin) == p.Index && !Retired(p);
        var s = onField ? Ensure(p) : null;
        // 例如 R63 受击掉 0，随后直接回到七成。先撤掉消费前的读数；专属技能的变身再确认通灵。
        if (s is { DeerChannelled: false, DeerFatalUnknown: false } && Find(p) is { Id: Deer, MaxHp: > 0 } sp
            && p.Uin == a.DefenseId && p.Index == a.DefenseIndex && p.Uin != a.OffenseId && Blood(p, 36) == 2
            && af.HpVar.HpV > 0 && af.HpVar.HpLeft == sp.MaxHp * 7 / 10
            && af.HpVar.HpLeft == _hp.GetValueOrDefault(p) + af.HpVar.HpV
            && a.AttackAffects.TakeWhile(f => !ReferenceEquals(f, af)).LastOrDefault(f =>
                f.Id == p.Uin && f.Index == p.Index && f.HpVar.HitTimes > 0)?.HpVar is { HpV: 0 } prevented
            && prevented.HpLeft == _hp.GetValueOrDefault(p))
        {
            s.DeerFatalUnknown = true; s.Min = 0; s.Max = Cap(p); s.LastHeal = "";
            s.DeerShieldBand = false;
        }
        if (s is not null && (af.HpVar.HpV < 0 || af.HpVar.HpV == 0 && af.HpVar.HitTimes > 0 && !a.IsMiss))
        {
            switch (Find(p)!.Id)
            {
                case Fox when p.Uin != a.OffenseId && !a.IsMiss && af.HpVar.HpV < 0 && af.HpVar.HitTimes > 0 && _hit.Add(p):
                    _hp[p] = af.HpVar.HpLeft; GainTail(p, s, 1, 1, true); break;
                case Deer when Blood(p, 36) != 0 && (af.HpVar.HpV < 0
                    || p.Uin != a.OffenseId && a.IsHurt && !a.IsMiss && af.HpVar.HitTimes > 0):
                    DeerDamage(p, s, af.HpVar, DeerSelfDamage(p, a, af)); break;
                case Rabbit when !a.IsMiss && a.SkillType is 1 or 5 && (af.HpVar.HpV < 0 || a.SkillId is 3696 or 3698):
                    WheelDamage(p, s, a, af); break;
            }
        }
        if (af.HpVar is { HpV: < 0, HpLeft: 0 } && _hp.GetValueOrDefault(p) > 0) SwordFainted(p);
        _hp[p] = af.HpVar.HpLeft;
    }
    private BattleDamageCalculator.DamageRange? DeerSelfDamage(Pet p, AttackResInfo a, AttackAffect hit)
    {
        if (p.Uin != a.OffenseId || p.Index != a.OffenseIndex || a.SkillType != 1
            || a.SkillId is not (2855 or 2857 or 2858) || hit.HpVar is not { HitTimes: 1, HpV: < 0 }
            || Find(p) is not { MaxHp: > 0 } sp || !_hp.TryGetValue(p, out int before)
            || before > sp.MaxHp || before + hit.HpVar.HpV != hit.HpVar.HpLeft || before * 4 < sp.MaxHp * 3) return null;
        var losses = a.AttackAffects.Where(f => f.HpVar is { HitTimes: > 0, HpV: < 0 }
            && (f.Id == p.Uin && f.Index == p.Index || f.Id == a.DefenseId && f.Index == a.DefenseIndex)).ToArray();
        if (losses.Length == 0 || !ReferenceEquals(losses[0], hit)) return null;
        if (a.SkillId == 2855)
        {
            // 日月齐光按回复后的血量算自伤。只用同一招内确实收到的回复。
            var heal = a.AttackAffects.TakeWhile(f => !ReferenceEquals(f, hit)).LastOrDefault(f =>
                f.Id == p.Uin && f.Index == p.Index && f.HpVar.HitTimes > 0);
            if (heal is null || heal.HpVar.HpV <= 0 || heal.HpVar.HpLeft != before) return null;
            int missing = sp.MaxHp - before;
            return new(10 + missing / 5, 10 + (missing + 4) / 5);
        }
        // 华采若英、极横四海：自身扣血、对手同额固伤、对手威力段。用配对的固伤核实归属。
        if (losses.Length != 3 || losses.Skip(1).Any(f => f.Id != a.DefenseId || f.Index != a.DefenseIndex
            || f.HpVar.HitTimes != 1) || losses[1].HpVar.HpLeft == 0) return null;
        int threshold = sp.MaxHp * 3;
        int low = Math.Min(120, 50 + (before - (threshold + 3) / 4) * 45 / 100);
        int high = Math.Min(120, 50 + ((before - threshold / 4) * 45 + 99) / 100);
        int fixedLoss = -(int)losses[1].HpVar.HpV;
        return fixedLoss >= low && fixedLoss <= high ? new(low, high) : null;
    }
    private void DeerDamage(Pet p, Resource s, HpVar hp, BattleDamageCalculator.DamageRange? original = null)
    {
        int cap = Cap(p), actual = Math.Max(0, -(int)hp.HpV);
        s.DeerHits++;
        // 合并多段不知道每段落在20/40/50%的哪一步；通灵还有消费与减伤模式切换。
        s.DeerShieldBand = false;
        s.DeerMergedHits |= hp.HitTimes > 1;
        if (s.DeerFatalUnknown || s.DeerMergedHits || hp.HpLeft <= 1)
        {
            if (!s.DeerChannelled || hp.HpLeft == 0) s.Min = 0;
            s.Max = cap; s.DeerFatalUnknown |= !s.DeerChannelled && hp.HpLeft <= 1;
            s.DeerUpperFromMissingHits = true;
            s.ShieldMin = 0; s.ShieldMax = cap / 100; return;
        }
        int percent = s.DeerChannelled ? Math.Max(20, 70 - s.DeerHits * 20) : Math.Min(50, s.DeerHits * 20);
        var lower = BattleDamageCalculator.ReductionGain(actual, s.ShieldMin, percent);
        var upper = BattleDamageCalculator.ReductionGain(actual, s.ShieldMax, percent);
        int gainMin = lower.Min, gainMax = upper.Max;
        if (original is { } raw && s.ShieldMax == 0
            && actual >= raw.Min * (100 - percent) / 100 && actual <= (raw.Max * (100 - percent) + 99) / 100)
        {
            // 灵气和扣血各自可能取整，不直接拿“原伤－掉血”当作所得层数。
            gainMin = Math.Max(gainMin, raw.Min * percent / 100);
            gainMax = Math.Min(gainMax, raw.Max * percent / 100);
        }
        s.Min = Math.Min(cap, s.Min + (Blood(p, 36) == 2 ? gainMin : 0));
        s.Max = Math.Min(cap, s.Max + gainMax);
        s.ShieldMin = s.Min / 100; s.ShieldMax = s.Max / 100;
    }
    private void ReadDeerShield(Pet p, int shield)
    {
        if (!_resources.TryGetValue(p, out var s) || !s.DeerChannelled || _hp.GetValueOrDefault(p) <= 0
            || _field.GetValueOrDefault(p.Uin) != p.Index) return;
        int cap = Cap(p);
        int low = shield * 100, high = Math.Min(cap, low + 99);
        // 只用本次受伤刷新后的盾。盾值超出血脉上限或与承伤不符时，不能认成灵气盾。
        if (low > cap) return;
        if (low > s.Max || high < s.Min)
        {
            s.Min = 0; s.Max = cap; s.DeerShieldBand = false;
            s.ShieldMin = s.ShieldMax = shield;
            return;
        }
        s.Min = Math.Max(s.Min, low); s.Max = Math.Min(s.Max, high);
        s.ShieldMin = s.ShieldMax = shield;
        s.DeerShieldBand = true;
    }
    private void CalibrateDeerHealing(Pet p, AttackResInfo a, AttackAffect heal)
    {
        if (p.Uin != a.OffenseId || p.Index != a.OffenseIndex || a.SkillId is not (2857 or 2858)
            || a.IsMiss || Blood(p, 36) != 2 || Find(p) is not { Id: Deer } sp
            || !_resources.TryGetValue(p, out var s) || s.DeerFatalUnknown || heal.HpVar.HpV <= 0
            || !ResourceHealingEvidence.HasUnclippedAmount(_hp.GetValueOrDefault(p), sp.MaxHp, heal.HpVar)) return;
        // 高血线顺序为自身扣血、对方固伤、对方威力、自己回血。收据缺段时不能把固伤当威力。
        var losses = a.AttackAffects.TakeWhile(f => !ReferenceEquals(f, heal)).Where(f => f.HpVar is { HitTimes: > 0, HpV: < 0 }
            && (f.Id == p.Uin && f.Index == p.Index || f.Id == a.DefenseId && f.Index == a.DefenseIndex)).ToArray();
        bool powerOnly = losses.Length == 1 && _hp[p] * 4 < sp.MaxHp * 3;
        bool costAndPower = losses.Length == 3 && losses[0].Id == p.Uin
            && losses[1].Id == a.DefenseId && losses[1].HpVar is { HitTimes: 1, HpLeft: > 0 };
        if (!(powerOnly || costAndPower) || losses[^1].Id != a.DefenseId || losses[^1].HpVar.HitTimes != 1) return;
        var damage = losses[^1];
        int? percent = ResourceHealingEvidence.StablePercent(a.MyDetreat, sp.HealingRate);
        if (FlatHealingMechanics.MayChangeBeforeHealing(model, _healingFrame, a)) return;
        if (percent != 100 || sp.TalentDisplayMarks.Values.Any(m => m.Key is "healing_down" or "pandora_healing_flat"))
            return; // 定额减疗不编码在百分比字段中，不能把它误反推成灵气减少。
        int powerDamage = -(int)damage.HpVar.HpV, healed = heal.HpVar.HpV;
        var possible = Enumerable.Range(s.Min, s.Max - s.Min + 1).Where(n =>
            Math.Min(180, (long)powerDamage * n / 1000) == healed).ToArray();
        if (possible.Length == 0) return; // 不能用归属不完整的回血覆盖先前证据。
        s.Min = possible.Min(); s.Max = possible.Max();
        if (s.Max < Cap(p) || s.Min == s.Max) s.DeerUpperFromMissingHits = false;
        s.LastHeal = $"第{_round}回合威力伤害{powerDamage}，回复{healed}点精力。";
    }
    private void WheelDamage(Pet p, Resource s, AttackResInfo a, AttackAffect af)
    {
        var sp = Find(p)!;
        bool listed = sp.SkillIds.Contains((ushort)3699);
        // 当前四个明确技能槽优先于开局/历史缓存；重同步已确认未携带时不能沿用旧true。
        bool impossible = !listed && sp.SkillIds.All(id => id != 0);
        if (impossible) return;
        bool carried = listed || s.CarriedRabbit;
        var kind = ClassifyWheelHit(p, s, a, af);
        if (kind == WheelHit.Fixed || af.HpVar.HpV == 0) return;
        long amount = -(long)af.HpVar.HpV;
        // 击倒或锁血时，收据可能仍给出截断前的伤害。只累计这段实际能扣掉的精力。
        if (af.HpVar.HpLeft <= 1 && sp.MaxHp > 0 && _hp.TryGetValue(p, out int before) && before > 0)
            amount = Math.Min(amount, before - af.HpVar.HpLeft);
        bool exact = carried && kind == WheelHit.Power;
        if (exact) s.WheelMin += amount;
        if (s.WheelMax is { } max) s.WheelMax = max + amount;
    }

    private enum WheelHit { Unknown, Fixed, Power }
    private enum WheelOrder { Unknown, First, Last, Only, AboveFixedLimit }

    // 这里只收录已对过宝典顺序和回放段型的技能。上限是同一目标的独立伤害条数。
    private static (WheelOrder Order, int Limit) ReviewedWheelOrder(uint skill) => skill switch
    {
        // 威力在前，后接固伤或吸取。
        1978 or 2566 or 2567 or 2713 or 2998 or 3244 or 3270 or 3277 or 3353 or 3379 or 3401 or 3440
            or 3493 or 3494 or 3666 or 3784 or 3837 or 3908 or 3913 or 3970 => (WheelOrder.First, 2),
        2674 or 2712 or 3197 or 3642 or 3812 => (WheelOrder.First, 3),
        1806 => (WheelOrder.First, 5),
        // 固伤在前，留到最后的是威力段。
        1357 or 2415 or 3229 or 3263 or 3266 or 3439 or 3618 or 3619 or 3632 or 3675 or 3680
            or 3903 or 3914 or 3971 => (WheelOrder.Last, 2),
        2942 or 3792 => (WheelOrder.Last, 3),
        // 该招的其它伤害只会落在场下、施法者或另一招。场上多出了第二段就不猜。
        2430 or 2542 or 2683 or 3072 or 3149 or 3382 or 3647 or 3656 or 3746 or 3963 => (WheelOrder.Only, 1),
        // 固伤顺序可能分支变化，只有唯一一段超过各自上限时才确认威力。
        3148 => (WheelOrder.AboveFixedLimit, 200),
        3380 or 3677 => (WheelOrder.AboveFixedLimit, 150),
        3939 => (WheelOrder.AboveFixedLimit, 120),
        3651 => (WheelOrder.AboveFixedLimit, 100),
        _ => default,
    };

    private bool EntropyHasWeatherBefore(AttackResInfo action)
    {
        int weather = _healingFrame?.Blocks.TakeWhile(b => !ReferenceEquals(b.Value, action)).Select(b => b.Value)
            .OfType<AttackResInfo>().LastOrDefault(a => a.Weather != 0)?.Weather ?? 0;
        if (weather == 0 && model.Round < _round && model.State.WeatherEndRound > _round)
            weather = model.State.WeatherId;
        return weather is >= 1 and <= 20 or >= 22 and <= 24;
    }

    private int ProxyOf(AttackResInfo a, uint owner) => owner == model.MyUin ? a.MyProxy : a.OtherProxy;

    private int ProxyBefore(AttackResInfo action, Pet foe)
    {
        var previous = _healingFrame?.Blocks.TakeWhile(b => !ReferenceEquals(b.Value, action)).Select(b => b.Value)
            .OfType<AttackResInfo>().LastOrDefault(a =>
                (a.OffenseId == foe.Uin && (a.SkillType == CombatSession.SkillTypeChangeSpirit
                    ? a.SkillId == foe.Index : a.OffenseIndex == foe.Index))
                || (a.DefenseId == foe.Uin && a.DefenseIndex == foe.Index));
        if (previous is not null) return ProxyOf(previous, foe.Uin);
        var active = model.State.ActiveOf(foe.Uin == model.MyUin);
        return active is not null && active.Index == foe.Index ? active.Proxy : 0;
    }

    private bool ConfirmedRabbitCounterDamage(Pet rabbit, Resource state, AttackResInfo action, AttackAffect segment)
    {
        if (action.SkillId is not (3700 or 3701) || !action.IsHurt || action.OffenseId != rabbit.Uin
            || action.OffenseIndex != rabbit.Index || action.DefenseId == rabbit.Uin || segment.HpVar.HitTimes != 1)
            return false;
        var foe = new Pet(action.DefenseId, action.DefenseIndex);
        if (Find(foe) is not { } defender || _field.GetValueOrDefault(foe.Uin) != foe.Index
            || !((defender.Id == 2949 && BloodRules.HasAwakenedTalent(defender, CombatModel.RuinTalent))
                || (defender.Id == 3306 && BloodRules.HasAwakenedTalent(defender, 68)))) return false;
        if (action.AttackAffects.Count(f => f.Id == rabbit.Uin && f.Index == rabbit.Index && f.HpVar.HpV < 0) != 1)
            return false;

        var beforeCounter = action.AttackAffects.TakeWhile(f => !ReferenceEquals(f, segment))
            .Where(f => f.Id == foe.Uin && f.Index == foe.Index).ToArray();
        var hit = beforeCounter.LastOrDefault(f => f.HpVar.HitTimes > 0);
        if (hit?.HpVar is not { HitTimes: 1, HpV: <= 0 } hp) return false;

        decimal actual = -segment.HpVar.HpV;
        bool Matches(decimal fixedDamage)
        {
            if (_round < state.RabbitGuardUntil) fixedDamage *= .75m;
            int hpBefore = _hp.GetValueOrDefault(rabbit);
            if (segment.HpVar.HpLeft == 0 && hpBefore > 0) fixedDamage = Math.Min(fixedDamage, hpBefore);
            return actual >= Math.Floor(fixedDamage) && actual <= Math.Ceiling(fixedDamage);
        }

        if (defender.Id == 2949)
        {
            // 223750 R41 先由 200 护盾挡住前段，火王活着破盾后反打，再收到迷境威力段。
            if (hp.HpLeft == 0 || ProxyOf(action, foe.Uin) != 0 || ProxyBefore(action, foe) <= 0
                || _catalog?.Skill(action.SkillId) is not { PpMax: > 0 } skill) return false;
            return Matches(Math.Min(80, 8 * skill.PpMax));
        }

        // 154304 R23 的迷惑先落地，随后织魇阵亡并给出剩余PP，才出现返给爱丽赛亚的固伤。
        if (hp.HpLeft != 0 || hp.HpV == 0 || defender.SkillIds.Length != 4) return false;
        var statuses = defender.Buffs.Where(b => BuffNames.Status(b.Id).Length > 0).Select(b => b.Id).ToHashSet();
        foreach (var affect in beforeCounter.TakeWhile(f => !ReferenceEquals(f, hit)))
            foreach (var buff in affect.BuffVars.Where(b => BuffNames.Status(b.Id).Length > 0))
                if (buff.BuffType == 1) statuses.Add(buff.Id);
                else if (buff.BuffType == 2) statuses.Remove(buff.Id);
        var pp = beforeCounter.SkipWhile(f => !ReferenceEquals(f, hit)).LastOrDefault(f => f.IsPp)?.PpVar;
        if (statuses.Count == 0 || pp is not { Length: 4 }) return false;
        int power = 0, maxPp = 0, currentPp = 0;
        for (int i = 0; i < pp.Length; i++)
        {
            if (_catalog?.Skill(defender.SkillIds[i]) is not { PpMax: > 0 } skill || pp[i] > skill.PpMax) return false;
            power += skill.PowerValue;
            maxPp += skill.PpMax;
            currentPp += pp[i];
        }
        return Matches((decimal)power * currentPp / maxPp);
    }

    private WheelHit ClassifyWheelHit(Pet p, Resource? state, AttackResInfo a, AttackAffect segment)
    {
        var skill = _catalog?.Skill(a.SkillId);
        // 健步和凋零术按完整解析只造成固伤。
        if (skill?.DamageType == 3 || a.SkillId is 566 or 3600) return WheelHit.Fixed;
        if (p.Uin == a.OffenseId || p.Uin != a.DefenseId || p.Index != a.DefenseIndex)
            return state is not null && ConfirmedRabbitCounterDamage(p, state, a, segment) ? WheelHit.Fixed : WheelHit.Unknown;
        if (a.SkillId is 3696 or 3698)
        {
            // 万象、一默先结算威力。格挡为 0 的首段也占位，分包的追加固伤不能再算一个威力段。
            var action = (new Head(a.OffenseId, a.OffenseIndex, 1, a.SkillId), p);
            if (_wheelWuShengHits.Contains(action)) return WheelHit.Fixed;
            if (a.SkillType != 1 || !a.IsHurt || segment.HpVar.HitTimes == 0) return WheelHit.Unknown;
            _wheelWuShengHits.Add(action);
            return segment.HpVar.HitTimes == 1 ? WheelHit.Power : WheelHit.Unknown;
        }
        if (segment.HpVar.HitTimes != 1) return WheelHit.Unknown;
        if (a.SkillId == 3809 && a.SkillType == 1 && !a.IsMiss)
        {
            // 离舟疏影：100821 R63 的三段为吸取60、威力314、追加150。
            // 只认能单独分出威力段的收据。两段固伤各自最多60、150。
            var hits = a.AttackAffects.Where(f => f.Id == p.Uin && f.Index == p.Index
                && f.HpVar.HitTimes > 0 && f.HpVar.HpV <= 0).ToArray();
            int powerIndex = Array.FindIndex(hits, f => f.HpVar.HpV < -150);
            // 125716 R18 的前置固伤受增伤变成75，施法者仍在威力前回复60，锁定这条前置固伤。
            bool confirmedDrain = powerIndex == 1 && hits[0] is { RestrainType: 0, HpVar.HpV: >= -80 }
                && a.AttackAffects.SkipWhile(f => !ReferenceEquals(f, hits[0])).TakeWhile(f => !ReferenceEquals(f, hits[1]))
                    .Any(f => f.Id == a.OffenseId && f.Index == a.OffenseIndex && f.HpVar is { HitTimes: 1, HpV: 60 });
            if (powerIndex is < 0 or > 1 || hits.Length - powerIndex > 2
                || hits.Any(f => f.HpVar.HitTimes != 1)
                || powerIndex == 1 && hits[0].HpVar.HpV < -60 && !confirmedDrain
                || hits[^1] != hits[powerIndex] && hits[^1].HpVar.HpV < -150)
                return WheelHit.Unknown;
            return ReferenceEquals(hits[powerIndex], segment) ? WheelHit.Power : WheelHit.Fixed;
        }
        bool powerLast = a.SkillId is 3022 or 3498 or 3700 or 3814;
        bool powerFirst = a.SkillId is 3633 or 3813 or SandGoldMechanics.Wind || a.SkillId is 3601 or 3602 && a.SkillType == 1;
        bool powerOnly = a.SkillId is 3701 or 3838;
        bool flowerPair = a.SkillType == 1 && a.SkillId == 2857;
        bool sandGold = a.SkillType == 1 && a.SkillId is SandGoldMechanics.Plain or SandGoldMechanics.Moon;
        bool liuHui = a is { SkillId: 2105, SkillType: 1, IsHurt: true };
        var reviewed = a is { SkillType: 1, IsHurt: true } ? ReviewedWheelOrder(a.SkillId) : default;
        if (a.IsMiss && (powerLast || powerFirst || powerOnly)) return WheelHit.Fixed;

        if (powerLast || powerFirst || powerOnly || flowerPair || sandGold || liuHui || reviewed.Order != WheelOrder.Unknown)
        {
            // 两份实录的主段和固伤都可能挂同一个相克码。先按技能的顺序找场上目标的独立收据。
            var hits = a.AttackAffects.Where(f => f.Id == p.Uin && f.Index == p.Index
                && f.HpVar is { HitTimes: > 0, HpV: <= 0 }).ToArray();
            if (hits.Length == 0 || hits.Any(f => f.HpVar.HitTimes != 1)) return WheelHit.Unknown;
            if (reviewed.Order != WheelOrder.Unknown)
            {
                if (reviewed.Order == WheelOrder.AboveFixedLimit)
                {
                    if (a.SkillId == 3677 && hits.Length == 1 && EntropyHasWeatherBefore(a)) return WheelHit.Power;
                    if (hits.Length > (a.SkillId == 3651 ? 1 : 4)
                        || hits.Count(h => -h.HpVar.HpV > reviewed.Limit) != 1) return WheelHit.Unknown;
                    return -segment.HpVar.HpV > reviewed.Limit ? WheelHit.Power : WheelHit.Fixed;
                }
                if (hits.Length > reviewed.Limit) return WheelHit.Unknown;
                if (reviewed.Order != WheelOrder.Last)
                    return ReferenceEquals(hits[0], segment) ? WheelHit.Power : WheelHit.Fixed;
                if (hits.Length == 1 && hits[0].HpVar.HpLeft == 0)
                {
                    // 只剩一条致死结算时，必须超过前置固伤的上限。烬羽把最高60%的固伤提升一并算入。
                    int fixedLimit = a.SkillId switch { 3439 => 120, 3619 => 288, 3632 => 150, _ => int.MaxValue };
                    return -segment.HpVar.HpV > fixedLimit ? WheelHit.Power : WheelHit.Unknown;
                }
                if (hits.Take(hits.Length - 1).Any(h => h.HpVar.HpLeft == 0))
                    return WheelHit.Unknown;
                return ReferenceEquals(hits[^1], segment) ? WheelHit.Power : WheelHit.Fixed;
            }
            if (liuHui)
            {
                // 202718 R45 的两段及 131503 R24 的单段均可用最大精力的18%界线确认。
                if (Find(p) is not { MaxHp: > 0 } target) return WheelHit.Unknown;
                int fixedLimit = (target.MaxHp * 18 + 99) / 100;
                if (hits.Length == 1) return -segment.HpVar.HpV > fixedLimit ? WheelHit.Power : WheelHit.Unknown;
                if (hits.Length != 2 || hits[0].HpVar.HpLeft == 0) return WheelHit.Unknown;
                if ((-hits[0].HpVar.HpV > fixedLimit) == (-hits[1].HpVar.HpV > fixedLimit)) return WheelHit.Unknown;
                return -segment.HpVar.HpV > fixedLimit ? WheelHit.Power : WheelHit.Fixed;
            }
            if (sandGold)
            {
                int powerIndex = a.IsMiss ? -1 : SandGoldPowerIndex(a.SkillId, hits);
                if (powerIndex < 0) return WheelHit.Unknown;
                return ReferenceEquals(hits[powerIndex], segment) ? WheelHit.Power : WheelHit.Fixed;
            }
            if (flowerPair)
            {
                // 华采在四分之三精力以下没有前置固伤。能看到自扣时，仍须收到分开的两段。
                var caster = new Pet(a.OffenseId, a.OffenseIndex);
                bool paid = a.AttackAffects.TakeWhile(f => !ReferenceEquals(f, hits[0])).Any(f => f.Id == caster.Uin && f.Index == caster.Index
                    && f.HpVar is { HitTimes: > 0, HpV: < 0 });
                if (!paid && a.IsHurt && hits.Length == 1 && Find(caster) is { MaxHp: > 0 } deer
                    && _hp.TryGetValue(caster, out int hp) && hp > 0 && hp * 4 < deer.MaxHp * 3) return WheelHit.Power;
                if (!paid || hits.Length != 2 || hits[0].HpVar.HpLeft == 0) return WheelHit.Unknown;
                return ReferenceEquals(segment, hits[1]) ? WheelHit.Power : WheelHit.Fixed;
            }
            if (powerLast)
            {
                // 这组固定段在威力前。首段固伤直接击倒时，唯一的收据不能当作威力。
                if (!ReferenceEquals(hits[^1], segment)) return WheelHit.Fixed;
                if (hits.Length == 1 && (segment.HpVar.HpLeft == 0 || a.SkillId == 3498 || a.SkillId == 3700 && a.AttackAffects.Any(f => f.IsPp
                    && f.Id == a.OffenseId && f.Index == a.OffenseIndex)) || hits.Take(hits.Length - 1).Any(f => f.HpVar.HpLeft == 0))
                    return WheelHit.Unknown;
                return WheelHit.Power;
            }
            if (powerFirst)
                return ReferenceEquals(hits[0], segment) ? WheelHit.Power : WheelHit.Fixed;
            // 裁光与生克的自身直伤各一段，旁及场下不改变这条收据的归属。
            if (hits.Length == 1) return WheelHit.Power;
            return WheelHit.Unknown;
        }

        if (a.IsMiss || skill is not { DamageType: 1 or 2, PowerValue: > 0 }) return WheelHit.Unknown;
        // 普通威力的相克码可以是0。传说力量559则将固定段并在同一收据，短描述没有写明。
        string desc = skill.Description;
        bool mixed = a.SkillId == 559 || new[] { "固伤", "固定伤害", "波及", "反弹", "反伤" }
            .Any(word => desc.Contains(word, StringComparison.Ordinal));
        return mixed ? WheelHit.Unknown : WheelHit.Power;
    }

    private static int SandGoldPowerIndex(uint skill, AttackAffect[] hits)
    {
        if (skill == SandGoldMechanics.Plain)
        {
            // 平川：砂金固伤最多 140，在威力之前；瀚海追加最多 90，在威力之后且沿用相克码。
            var first = hits[0];
            if (hits.Length == 1) return first.HpVar.HpV < -140 ? 0 : -1;
            if (hits.Length > 3 || first.HpVar.HpLeft == 0) return -1;
            var second = hits[1];
            if (hits.Length == 3)
                return first.RestrainType == 0 && first.HpVar.HpV >= -140 && hits[2].HpVar.HpV >= -90
                    && hits[2].RestrainType == second.RestrainType ? 1 : -1;
            if (first.RestrainType == 0 && first.HpVar.HpV >= -140
                && (second.RestrainType != 0 || second.HpVar.HpV < -90)) return 1;
            return second.HpVar.HpV >= -90 && first.RestrainType == second.RestrainType
                && (first.RestrainType != 0 || first.HpVar.HpV < -140) ? 0 : -1;
        }

        // 络月：独立大段可确认；否则用威力后的 2 或 3 段 20% 固伤反核主段。
        if (hits.Length == 1) return hits[0].HpVar.HpV < -120 ? 0 : -1;
        int large = Array.FindIndex(hits, h => h.HpVar.HpV < -120);
        if (hits.Length <= 5 && large is 0 or 1 && (large == 0 || hits[0].HpVar is { HpLeft: > 0, HpV: >= -60 })
            && hits.Count(h => h.HpVar.HpV < -120) == 1) return large;
        int power = -1;
        for (int i = 0; i < 2 && i < hits.Length; i++)
        {
            if (hits.Length - i is not (3 or 4) || i == 1 && hits[0].HpVar is { HpLeft: 0 } or { HpV: < -60 }) continue;
            int damage = -hits[i].HpVar.HpV;
            int floor = Math.Min(120, damage / 5), ceiling = Math.Min(120, (damage + 4) / 5);
            if (floor == 0 || hits.Skip(i + 1).Any(h => -h.HpVar.HpV < floor || -h.HpVar.HpV > ceiling)) continue;
            if (power >= 0) return -1;
            power = i;
        }
        return power;
    }
    private void ObserveTeamHp(Pet carrier, List<ushort> values)
    {
        for (byte slot = 1; slot <= 6; slot++)
        {
            var pet = new Pet(carrier.Uin, slot);
            if (!_hp.TryGetValue(pet, out int before)) continue;
            int after = values[slot - 1];
            if (before > 0 && after == 0 && _swordQiEvidence.ContainsKey(pet)) SwordFainted(pet);
            _hp[pet] = after;
        }
    }

    private void ObserveBuff(BuffAffect b)
    {
        if (_frostPacts.Count > 0) ObserveFrostBoost(new(b.Id, b.Index), b.ProVars, $"buff/{b.BuffId}/{b.Type}");
        if (_sun.TryGetValue(new(b.Id, b.Index), out var sun) && b.IsRemove != 0) sun.Abnormal.Remove(b.BuffId);
        var p = new Pet(b.Id, b.Index);
        if (!_health.TakeBuff(p, b)) return;
        if (_hasGold) GoldSpend(p, b.HpVar);
        if (b.HpVar.HpV < 0 && _field.GetValueOrDefault(p.Uin) == p.Index && Find(p)?.Id == Deer && Blood(p, 36) != 0 && Ensure(p) is { } s)
            DeerDamage(p, s, b.HpVar);
        if (b.HpVar is { HpV: < 0, HpLeft: 0 } && _hp.GetValueOrDefault(p) > 0) SwordFainted(p);
        _hp[p] = b.HpVar.HpLeft; // 异常掉血不视为狐狸受击/兔子威力伤害。
    }
    public bool BeginDecision(uint round)
    {
        if (round <= _decision || _resources.Count == 0 && _frostPacts.Count == 0 &&
            _frostWindows.Count == 0 && _swordIntentEvidence.Count == 0 && _swordGuard.Count == 0) return false;
        _decision = round; Publish(); return true;
    }
    private void ClearPublished()
    {
        foreach (var sp in model.MySpirits.Concat(model.RivalSpirits))
        {
            foreach (var key in new[] { FoxKey, DeerKey, RabbitKey, SunKey, GoldKey, SlyKey, FrostKey }) sp.TalentDisplayMarks.Remove(key);
            sp.TalentDisplayMarks.Remove(PetMarkDefinition.FrostVeil.Key);
            sp.TalentDisplayMarks.Remove(PetMarkDefinition.FrostEntry.Key);
            sp.TalentDisplayMarks.Remove(PetMarkDefinition.FrostIce.Key);
            sp.TalentDisplayMarks.Remove(PetMarkDefinition.FrostChain.Key);
            sp.TalentDisplayMarks.Remove(PetMarkDefinition.SwordEdge.Key);
            sp.TalentDisplayMarks.Remove(PetMarkDefinition.SwordIntent.Key);
            sp.TalentDisplayMarks.Remove(PetMarkDefinition.SwordQi.Key);
        }
    }
    private void ConfirmThunderStrikeTails(Pet p, Resource s, AttackResInfo a)
    {
        if (s.Min == s.Max || s.ThunderStrike is not { } strike || Blood(p, 47) != 2 || Find(p) is not { } sp
            || ResourceHealingEvidence.StablePercent(a.MyDetreat, sp.HealingRate) != 100
            || ResourceHealingEvidence.FlatReduction(sp, _healingFrame, a) != 0
            || FlatHealingMechanics.MayChangeBeforeHealing(model, _healingFrame, a)) return;
        // 091907 R6 对方阵亡前来不及行动。击雷先按技能阶段尾数×10回血，血脉随后加尾并回等量精力。
        var heals = a.AttackAffects.TakeWhile(f => !(f.Id == a.DefenseId && f.Index == a.DefenseIndex && f.HpVar.HpV < 0))
            .Where(f => f.Id == p.Uin && f.Index == p.Index && f.HpVar.HitTimes > 0).Select(f => f.HpVar).ToArray();
        if (heals.Length != 2 || !ResourceHealingEvidence.HasUnclippedAmount(strike.Hp, sp.MaxHp, heals[0])
            || !ResourceHealingEvidence.HasUnclippedAmount(heals[0].HpLeft, sp.MaxHp, heals[1])) return;
        int previous = heals[0].HpV / 10, current = heals[1].HpV;
        if (previous is < 0 or > 9 || previous * 10 != heals[0].HpV || current != Math.Min(9, previous + 1)) return;
        // 同轮补包才给出完整回血时，保留击雷之后实际受伤所得的那一尾。
        if (!strike.AlreadyHit && _hit.Contains(p)) current = Math.Min(9, current + 1);
        if (current >= s.Min && current <= s.Max) s.Min = s.Max = current;
    }
    private void Publish()
    {
        ClearPublished();
        PublishFrostWindows();
        PublishSwordEvidence();
        PublishSwordGuard();
        foreach (var (pet, pact) in _frostPacts)
            if (Find(pet) is { Died: false } holder && _hp.GetValueOrDefault(pet, 1) > 0)
            {
                holder.TalentDisplayMarks[FrostKey] = pact.Mark(HasFrostGuard(holder) == true);
                pact.PublishExtras(holder, _field.GetValueOrDefault(pet.Uin) == pet.Index, Math.Max(_decision, _round));
            }
        foreach (var (p, s) in _resources)
        {
            var sp = Find(p); if (sp is null) continue;
            if (s.Sly is { Entered:true } sly)
            {
                string text = sly.Min == sly.Max ? $"狡黠{sly.Min}/3" : "狡黠";
                sp.TalentDisplayMarks[SlyKey] = PetMarkDefinition.Sly.Create(text
                    + "\n① 主动先手使用任意技能，对手后手打出的普通相性威力伤害减半。"
                    + "\n② 本局首次上场获得3层，上限3层。换下保留，返场沿用剩余层数。"
                    + "\n③ 打出的伤害被抵抗时，加1层，再按当前层数回复精力，每层1点。"
                    + "\n④ 自己抵抗对手伤害时，先加1层并按当前层数回复精力，再结算伤害。"
                    + "\n⑤ 有印记时，若受到的克制伤害原本超过100点，消耗1层，本次最多受100点伤害。",
                    text) with { ResourceLayers = sly.Min == sly.Max ? sly.Min : null };
            }
            if (sp.Id == SunDragon)
            {
                if ((s.Min == s.Max || s.Min > 0) && _field.GetValueOrDefault(p.Uin) == p.Index && !sp.Died)
                {
                    string value = s.Min == s.Max ? $"炎阳{s.Min}层" : "炎阳";
                    sp.TalentDisplayMarks[SunKey] = PetMarkDefinition.Sun.Create(value + "\n祓魔龙鳞期间受控转化加层，击败对手置为3层。振臂摧山额外回合无异常时加1层，自身换下清零。", value) with { ResourceLayers = s.Min == s.Max ? s.Min : null };
                }
            }
            else if (sp.Id == Gold)
            {
                string summary = s.Min == s.Max ? $"灵力{s.Min}" : "灵力";
                sp.TalentDisplayMarks[GoldKey] = PetMarkDefinition.Spirit.Create(summary
                    + "\n灵曜按造成的威力伤害获得30%灵力，芬芳环境翻倍。单次最多200，整局最多700，换下保留。"
                    + "\n超过700的部分转为护盾，护盾最多200。成功从无天气环境或其他环境召唤芬芳后，免疫负面至下一次主动使用威力技能，该招追加最多200点魔法固伤。",
                    summary) with { ResourceLayers = s.Min == s.Max ? s.Min : null };
            }
            else if (sp.Id == Fox)
            {
                int blood = Blood(p, 47);
                string summary = blood != 2 ? "" : s.Min == s.Max ? $"尾数{s.Min}·威增{s.Min * 5}%" : "尾数";
                uint current = Math.Max(_round, _decision);
                string dance = s.DanceEnd > current ? $"展诗会舞：剩余{s.DanceEnd - current}回合，威力技能＋30点。" : "";
                string tip = (summary.Length > 0 ? summary : dance) + "\n雷鸣千古：每回合实际受伤一次、每次主动用技能各得1尾，上限9；零伤害不加受击尾，带出技能不算主动。对方换下保留，自身换下清零。"
                    + "\n威增表示血脉对威力伤害与双抗的加成，每尾提升5%。"
                    + "\n承伤减免75−尾数×5点；单段承伤上限为最大精力×（20%＋尾数×5%）。"
                    + "\n驰援北斗：基础120＋尾数×10点威力；展诗会舞生效时再加30点威力。"
                    + "\n展诗会舞：6回合内变化技能（含带出）全队回25；实际HP/PP只认服务端。";
                if (dance.Length > 0 && summary.Length > 0) tip += "\n" + dance;
                if (s.LastHeal.Length > 0) tip += "\n" + s.LastHeal;
                sp.TalentDisplayMarks[FoxKey] = new("thunder_tail", tip, HoverOnly: true, Summary: summary) { ResourceLayers = blood == 2 && s.Min == s.Max ? s.Min : null };
            }
            else if (sp.Id == Deer)
            {
                int blood = Blood(p, 36);
                if (blood == 0) continue;
                int lowerPower = Math.Min(150, s.Min / 4), upperPower = Math.Min(150, s.Max / 4);
                string summary = "";
                if (blood == 2)
                {
                    // 通灵前取本次推算的最大灵气。缺段时用于兜底的容量上限不能当作读数。
                    if (s.Min == s.Max || !s.DeerChannelled && !s.DeerFatalUnknown && !s.DeerUpperFromMissingHits)
                        summary = $"灵气{s.Max}·增威{upperPower}点";
                    else
                    {
                        bool shieldBand = s.DeerShieldBand && s.Min / 100 == s.Max / 100;
                        summary = shieldBand ? $"灵气{s.Min / 100 * 100}+" : "灵气";
                        if (lowerPower == upperPower) summary += $"·增威{lowerPower}点";
                        else if (shieldBand) summary += $"·增威{lowerPower}~{upperPower}点";
                    }
                }
                string tip = summary + "\n灵珏御光：每满4层灵气增威1点，最多150点。灵气最多为最大精力、上限650，换下保留。"
                    + "\n灵气不足300时，每次主动使用技能＋30；远举云中续段不重复增加。"
                    + "\n每轮逐段减伤20%/40%/50%，通灵后为50%/30%/20%。自伤也加灵气，每段减免单独舍去小数。每满100层刷新1点盾。"
                    + "\n按威力伤害×灵气×0.1%回复精力，上限180；不与华采若英低血量＋40%伤害混算。"
                    + "\n通灵保命全局最多一次：消费致命伤害等额灵气；未阵亡才有后续回复。";
                if (s.LastHeal.Length > 0) tip += "\n" + s.LastHeal;
                sp.TalentDisplayMarks[DeerKey] = new("jade_deer", tip, HoverOnly: true, Summary: summary) { ResourceLayers = blood == 2 && s.Min == s.Max ? s.Min : null };
            }
            else if (sp.Id == Rabbit)
            {
                if (!sp.SkillIds.Contains((ushort)3699) && (!s.CarriedRabbit || sp.SkillIds.All(id => id != 0))) continue;
                var progress = new TimeWheelProgress(s.WheelMin, s.WheelMax, sp.MaxHp);
                string summary = progress.Display is { } value ? "时轮值：" + value : progress.BonusText;
                string tip = summary + "\n来源：携带蹁若棄云，累计本次在场受到的威力伤害；无需主动开防控或觉醒血脉。自身换下清零，对方换下不清。"
                    + "\n" + progress.Tip;
                if (progress.Display is not null && progress.BonusText is { Length: > 0 } bonus)
                    tip += "\n" + bonus;
                sp.TalentDisplayMarks[RabbitKey] = new("time_wheel", tip, HoverOnly: true, Summary: summary) { TimeWheel = progress };
            }
        }
    }
    public sealed record Readout(int Min, int Max, long WheelMin, long? WheelMax);
    public Readout? Read(uint uid, byte index) => _frostPacts.TryGetValue(new(uid, index), out var pact)
        ? pact.Read() : _resources.TryGetValue(new(uid, index), out var s) ? new(s.Min, s.Max, s.WheelMin, s.WheelMax) : null;
}
