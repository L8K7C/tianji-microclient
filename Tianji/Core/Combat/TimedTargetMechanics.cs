namespace Tianji.Core.Combat;

/// <summary>按回执观察时光交错、水流镜及专属目标印记，只发布展示。</summary>
public sealed partial class TimedTargetMechanics(CombatModel model, GuardFormulaObserver? actions = null)
{
    public const string Prefix="timed-target/";
    public const string FirelightIcon = "firelight_target", GuardianIcon = "guardian_target", MilkConfusionIcon = "milk_confusion";
    internal const string FireDanceIcon = "fire_dance";
    internal const string FuyingIcon = "fuying";
    internal const string FormationIcon = "reincarnation_circle";
    internal const string IllusionIcon = "war_illusion";
    private const uint ThousandVeins = 1659;
    private const uint PoisonAwakening = 1760, PoisonPlume = 1763;
    internal const uint SpiritStrike = 2430, EternalNight = 2432;
    internal const uint MoonReflection = 3323, ClearWater = 3931;
    internal const uint FireDanceSpecies = 2427, FireDanceWaltz = 1805, FireDanceSword = 1807;
    private readonly record struct Pet(uint Uin,byte Index);
    private sealed record Effect(Pet Source,Pet Target,uint Skill,uint Start,uint End,bool Certain);
    private sealed record TargetMark(string Icon, string Name, string Effect);
    private readonly Dictionary<(Pet,Pet,uint,uint),Effect> _effects=new();
    private readonly Dictionary<(Pet Target, string Icon), TargetMark> _targetMarks = new();
    private readonly Dictionary<Pet, int> _fireDanceLayers = new();
    private readonly Dictionary<Pet, int> _formationLayers = new();
    private readonly Dictionary<Pet, MarkOrigin> _illusion = new();
    private readonly Dictionary<Pet, uint> _thousandVeinStarts = new();
    // 缺回合时无法区分此前为0层还是即将触发第4层。直到受术方明确换宠才重新计数。
    private readonly HashSet<uint> _unknownFormation = new();
    private uint _formationGap;
    private readonly Dictionary<Pet, uint> _clearWaterEnds = new();
    private readonly Dictionary<Pet, int> _speed = new();
    private readonly MarkRoundReceipts _clearWaterReceipts = new();
    private bool _watchClearWater;
    private readonly HashSet<(Pet Source, Pet Target, uint Skill)> _appliedMarks = new();
    private static readonly TargetMark Fuying = new(FuyingIcon, "浮映", "浮光映月命中已标记的对手时强制重置其正面强化，追加40点固伤并回复施放者。已觉醒溺海秘法携带者主动使用威力技能时读取对手的浮映。");
    private static readonly Dictionary<uint, TargetMark> TargetMarks = new()
    {
        [946] = new(FirelightIcon, "火光治愈", "高能火光造成威力伤害时，施放者回复25%最大精力。"),
        [947] = new(FirelightIcon, "火光易伤", "高能火光命中时追加30点固伤。"),
        [1049] = new(GuardianIcon, "雷霆爆捶", "守护光环命中时提高暴击率。"),
        [1050] = new(GuardianIcon, "灵蛇一击", "守护光环命中时追加40点固伤。"),
        [1051] = new(GuardianIcon, "不败十字剑", "守护光环命中时，施放者回复25%最大精力。"),
        [3902] = new(MilkConfusionIcon, "柴影奶光·混乱印记", "携带者主动用招后会向对手施加混乱。"),
        [MoonReflection] = Fuying
    };
    internal static string? IconForSkill(uint skillId) => skillId switch
    {
        FireDanceWaltz or FireDanceSword => FireDanceIcon,
        SpiritStrike or EternalNight => FormationIcon,
        ThousandVeins => IllusionIcon,
        StarMoon => HatredIcon,
        3921 => GarbleIcon,
        3651 => ElectronIcon,
        _ => TargetMarks.GetValueOrDefault(skillId)?.Icon
    };
    private readonly Dictionary<(uint Uin,byte From,uint To),uint> _swaps=new();
    private readonly HashSet<(uint,byte,uint,byte,uint,byte)> _seenHeads=new();
    private readonly Dictionary<Pet,uint> _left=new();
    private readonly Dictionary<uint,byte> _field=new();
    private readonly Dictionary<Pet,int> _hp=new();
    private readonly HashSet<(Pet,uint)> _uses=new();
    private uint _round,_decision;
    private bool Known(uint uid)=>uid!=0&&(uid==model.MyUin||uid==model.RivalUin);
    private uint Enemy(uint uid)=>uid==model.MyUin?model.RivalUin:model.MyUin;
    private SpiritState? Find(Pet pet)=>!Known(pet.Uin)?null:BattleState.Find(pet.Uin==model.MyUin?model.MySpirits:model.RivalSpirits,pet.Index);
    private IEnumerable<SpiritState> Pets()=>model.MySpirits.Concat(model.RivalSpirits);
    private bool InField(Pet p)=>_field.GetValueOrDefault(p.Uin)==p.Index&&_hp.GetValueOrDefault(p)>0;
    private static bool Actual(AttackResInfo a)=>a.IsMiss||a.AttackAffects.Any(f=>f.HasHpReceipt()
        ||f.BuffVars.Count>0||f.ImmunityVars.Count>0||f.HasAllHp||f.ProVars!=new SpiritProps(0,0,0,0,0,0,0,0));
    public void Reset(){ClearPublished();ResetEarth();ResetCrystal();_garble.Clear();_garbleMissing.Clear();_illusion.Clear();_thousandVeinStarts.Clear();_effects.Clear();_targetMarks.Clear();_fireDanceLayers.Clear();_formationLayers.Clear();_unknownFormation.Clear();_formationGap=0;_appliedMarks.Clear();_field.Clear();_hp.Clear();_swaps.Clear();_seenHeads.Clear();_left.Clear();_uses.Clear();_clearWaterEnds.Clear();_speed.Clear();_clearWaterReceipts.Reset();_watchClearWater=false;_round=_decision=0;}
    public void Begin(CombatCatalog? catalog = null)
    {
        _garble.Clear();
        _garbleMissing.Clear();
        BeginEarth();
        _field[model.MyUin]=(byte)model.MyActiveIndex;_field[model.RivalUin]=(byte)model.RivalActiveIndex;
        foreach(var sp in model.MySpirits)_hp[new(model.MyUin,(byte)sp.Index)]=sp.Hp;
        foreach(var sp in model.RivalSpirits)_hp[new(model.RivalUin,(byte)sp.Index)]=sp.Hp;
        BeginCrystal(catalog);
        if (Pets().Any(sp => sp.Id == 3420 || sp.SkillIds.Contains((ushort)ClearWater))) WatchClearWater();
    }
    private void WatchClearWater()
    {
        _watchClearWater = true;
        foreach (var sp in model.MySpirits) _speed[new(model.MyUin, (byte)sp.Index)] = sp.Stages[4];
        foreach (var sp in model.RivalSpirits) _speed[new(model.RivalUin, (byte)sp.Index)] = sp.Stages[4];
    }
    private void Enter(uint uid,byte next,bool explicitSwap = false)
    {
        if(!Known(uid)||next is <1 or >6||Find(new(uid,next))is not{Id:>0})return;
        byte old=_field.GetValueOrDefault(uid);if(old==next)return;
        var leaving=new Pet(uid,old);_field[uid]=next;_left[leaving]=Math.Max(_round,model.Round)+1;
        CrystalSwitch(leaving, new(uid,next));
        ClearGarbleSource(leaving);
        _formationLayers.Remove(leaving);
        if (explicitSwap || _round > _formationGap) _unknownFormation.Remove(uid);
        _illusion.Remove(leaving);
        _thousandVeinStarts.Remove(leaving);
        ClearTargetMarks(leaving);
        _clearWaterEnds.Remove(leaving);
        _starMoonStarts.Remove(leaving);
        foreach(var key in _effects.Keys.ToArray())
        {
            var effect=_effects[key];if(effect.Source!=leaving&&effect.Target!=leaving)continue;
            if(effect.Skill is 2383 or PoisonPlume)_effects.Remove(key);
            else _effects[key]=effect with{Certain=false}; // 水流镜离场规则缺失；不把旧目标迁移到新宠。
        }
    }
    private bool AcceptSwap(uint uid,byte from,uint next)
    {
        byte current=_field.GetValueOrDefault(uid);
        if(current!=from&&current!=next&&_swaps.TryGetValue((uid,from,next),out var until)&&_round<=until)return false;
        _swaps[(uid,from,next)]=Math.Max(_round,model.Round)+1;return true;
    }
    public void OnReplace(ReplaceSpirit c)
    {
        if(_field.GetValueOrDefault(c.Id)==c.OldIndex||_field.GetValueOrDefault(c.Id)==c.NewIndex)
        {AcceptSwap(c.Id,c.OldIndex,c.NewIndex);Enter(c.Id,c.NewIndex,true);Publish();}
    }
    public bool BeginDecision(uint round, CombatCatalog? catalog = null)
    {
        _decision=Math.Max(_decision,round);
        CrystalRound(round, catalog);
        return Publish();
    }
    public IReadOnlyList<ContinuationEffectNotice> ObserveRound(FightResult result, CombatCatalog? catalog = null,
        Func<AttackResInfo,int,bool>? isContinuation = null)
    {
        if(result.Round<_round||result.Round<model.Round)return [];
        List<ContinuationEffectNotice>? notices = null;
        int order = 0;
        if(_field.Count==0)Begin(catalog);
        CrystalRound(result.Round, catalog);
        if (!_watchClearWater && result.Blocks.Any(b => b.Value is AttackResInfo { SkillId: ClearWater })) WatchClearWater();
        var waterBlocks = _watchClearWater || _watchEarth ? _clearWaterReceipts.Read(result).Select(item => item.Block)
            .ToHashSet(ReferenceEqualityComparer.Instance) : null;
        if(result.Round!=_round)
        {
            if(result.Round-_round>1)
            {
                _garble.Clear();
                foreach (var (uid, index) in _field)
                    if (Find(new(uid, index))?.Id == 3410) _garbleMissing.Add(new(uid, index));
                _targetMarks.Clear();_fireDanceLayers.Clear();_formationLayers.Clear();
                _formationGap = result.Round;
                _unknownFormation.Add(model.MyUin); _unknownFormation.Add(model.RivalUin);
                _illusion.Clear();
                _thousandVeinStarts.Clear();
                _starMoonStarts.Clear();
                _unknownFirstHatred |= _firstHatredTarget is null;
                _hasHatred = false;
                _moonStages.Clear();
            }
            _round=result.Round;_uses.Clear();_seenHeads.Clear();_appliedMarks.Clear();
            _earthActed.Clear();
        }
        foreach(var block in result.Blocks)
        {
            bool fresh = waterBlocks?.Contains(block) == true;
            bool newWaterBlock = _watchClearWater && fresh;
            if(block.Value is BuffAffect b){if (_watchEarth && fresh) EarthBuff(b); Buff(b, newWaterBlock);continue;}
            if(block.Value is not AttackResInfo a)continue;
            order++;
            if(!Known(a.OffenseId))continue;
            if(a.SkillType==2&&!AcceptSwap(a.OffenseId,a.OffenseIndex,a.SkillId))continue;
            bool actual=Actual(a),ppOnly=CombatModel.IsPpOnlySupplement(a);
            TargetMarks.TryGetValue(a.SkillId, out var targetMark);
            bool fireDance = a.SkillId is FireDanceWaltz or FireDanceSword;
            bool formation = a.SkillId is SpiritStrike or EternalNight;
            bool seenHead=!_seenHeads.Add((a.OffenseId,a.OffenseIndex,a.SkillId,a.SkillType,a.DefenseId,a.DefenseIndex));
            if(a.SkillType==2||a.SkillType==1&&actual&&!ppOnly)
                foreach(uint uid in new[]{model.MyUin,model.RivalUin})
                {
                    byte next=(byte)model.AttackActiveIndex(a,uid,_field.GetValueOrDefault(uid));
                    // 本包尚未Apply到模型；自己的离场边界先拦已见旧动作的异构补头，HP仍落原宠。
                    if(a.SkillType!=2&&(seenHead||targetMark is not null||fireDance||formation||a.SkillId is StarMoon or HolyFlame or ThousandVeins or PoisonPlume or 3921 or 3922)&&next!=_field.GetValueOrDefault(uid)
                        &&_left.TryGetValue(new(uid,next),out var until)&&_round<=until)continue;
                    Enter(uid,next, a.SkillType == 2 && a.OffenseId == uid);
                }
            var source=new Pet(a.OffenseId,a.OffenseIndex);
            var namedTarget = new Pet(a.DefenseId, a.DefenseIndex);
            if (_crystals.Count != 0)
                ObserveCrystal(a, source, namedTarget, actual, ppOnly, isContinuation?.Invoke(a, order) == true);
            if (a.SkillId is 3921 or 3922) ObserveGarble(a, source, namedTarget, actual, ppOnly);
            if (a.SkillId == ThousandVeins && a.SkillType == 1 && !ppOnly && Find(source)?.Id == 2366
                && InField(source) && InField(namedTarget) && namedTarget.Uin == Enemy(source.Uin)
                && IllusionOpening(a, source, namedTarget) && _uses.Add((source, ThousandVeins)))
            {
                _illusion[source] = MarkOrigin.Self;
                _illusion[namedTarget] = MarkOrigin.Enemy;
                _thousandVeinStarts[source] = _round;
            }
            // 130129 R3/R4/R8：同名头只有原目标的四槽 PP 回执，四槽全零也能确认这一次结算。
            else if (a is { SkillId: ThousandVeins, SkillType: 1 or 5, IsHurt: true } && ppOnly
                && namedTarget.Uin == Enemy(source.Uin) && InField(source) && InField(namedTarget)
                && _thousandVeinStarts.TryGetValue(source, out uint start) && _round > start && _round - start <= 2
                && result.ReportCutoff?.AllowsCast(order, source.Uin, source.Index, ThousandVeins) != false
                && a.AttackAffects.All(f => f.Id == namedTarget.Uin && f.Index == namedTarget.Index && f.PpVar.Length == 4))
            {
                (notices ??= []).Add(new(_round, order, source.Uin, source.Index, ThousandVeins, 1 + (int)(_round - start),
                    Kind: BroadcastContinuationKind.ContinuousSkill)
                    { CutoffCause = a });
            }
            if (_watchEarth && fresh) ObserveEarth(a, source, namedTarget);
            if (formation && a.SkillType == 1 && !a.IsMiss && namedTarget.Uin == Enemy(source.Uin)
                && Find(source)?.Id == 2806 && InField(source) && InField(namedTarget)
                && !_unknownFormation.Contains(namedTarget.Uin)
                && a.AttackAffects.Any(f => f.Id == namedTarget.Uin && f.Index == namedTarget.Index && !f.IsPp
                    && (f.HpVar.HitTimes > 0 || f.BuffVars.Count > 0 || f.ImmunityVars.Count > 0))
                && _uses.Add((source, a.SkillId)))
            {
                int layer = _formationLayers.GetValueOrDefault(namedTarget) + 1;
                if (layer == 4) _formationLayers.Remove(namedTarget);
                else _formationLayers[namedTarget] = layer;
            }
            if (newWaterBlock && a.SkillId == ClearWater) ObserveClearWater(a, source, namedTarget, ppOnly);
            // 万毒鸩羽的永久防控记录可确认这只毒王已经觉醒。娑罗的提示即使写未命中，倒置仍生效。
            if (a is { SkillId: PoisonPlume, SkillType: 1 } && actual && (!ppOnly || a.IsMiss) && namedTarget.Uin == Enemy(source.Uin)
                && InField(source) && InField(namedTarget)
                && Find(source)?.GuardEffects.GetValueOrDefault(PoisonAwakening) is { Permanent: true })
                _effects[(source, namedTarget, PoisonPlume, _round)] = new(source, namedTarget, PoisonPlume, _round, _round + 1, false);
            // 只按原受击位的真实命中挂标。补包、未命中和同名带出不能覆盖同组标记。
            if (targetMark is not null && a.SkillType == 1 && !a.IsMiss && !ppOnly
                && namedTarget.Uin == Enemy(source.Uin) && InField(source) && InField(namedTarget)
                && (a.SkillId == 3902 ? HasMilkConfusionReceipt(a, source, namedTarget)
                    : a.AttackAffects.Any(f => f.Id == namedTarget.Uin && f.Index == namedTarget.Index
                        && (a.SkillId == MoonReflection ? !f.IsPp && f.HpVar is { HitTimes: > 0, HpV: <= 0 }
                            : f.HpVar.HitTimes > 0 || !f.IsPp && f.HpVar.HpV < 0)))
                && _appliedMarks.Add((source, namedTarget, a.SkillId)))
                _targetMarks[(namedTarget, targetMark.Icon)] = targetMark;
            // 本机实录舞火续段仍用type1，可只有自身回血。剑胆可仅有自身扣PP回执。
            if (fireDance && !a.IsMiss && namedTarget.Uin == Enemy(source.Uin)
                && InField(source) && InField(namedTarget) && Find(source) is { Id: FireDanceSpecies } caster
                && FireDanceExecuted(a, caster) && _uses.Add((source, a.SkillId)))
                _fireDanceLayers[namedTarget] = _fireDanceLayers.GetValueOrDefault(namedTarget) + 1;
            if(a.SkillType==1&&a.SkillId is 2017 or 2383&&actual&&!ppOnly&&InField(source)&&_uses.Add((source,a.SkillId)))
            {
                var target=new Pet(Enemy(source.Uin),_field.GetValueOrDefault(Enemy(source.Uin)));
                if(InField(target))
                {
                    var key=(source,target,a.SkillId,_round);
                    bool repeated=_effects.Values.Any(e=>e.Source==source&&e.Target==target&&e.Skill==a.SkillId&&e.End>_round);
                    // 原文只对2017明确miss时附效正常；2383 miss及重施策略未明确时仅保留候选。
                    bool certain=(a.SkillId==2017||!a.IsMiss)&&!repeated;
                    _effects[key]=new(source,target,a.SkillId,_round+(a.SkillId==2017?1u:0u),_round+(a.SkillId==2017?4u:2u),certain);
                }
            }
            foreach(var f in a.AttackAffects)
            {
                if (newWaterBlock && f.ProVars.Ve != 0) AddSpeed(new(f.Id, f.Index), f.ProVars.Ve);
                if(f.HasHpReceipt())RecordHp(new(f.Id,f.Index),f.HpVar.HpLeft);
                if(f.HasAllHp)for(int i=0;i<f.AllSpiritsHp.Count;i++)RecordHp(new(f.Id,(byte)(i+1)),f.AllSpiritsHp[i]);
            }
        }
        // 连续发动三回合。即使这一回合目标已换下、没有可扣的技能或没有同名追加块，连段仍属于施放者。
        if (result.CombatResInfo is { Finished: 0 } && result.ReportCutoff?.Interrupted != true)
            foreach (var (caster, start) in _thousandVeinStarts)
            {
                if (!InField(caster) || _round <= start || _round - start > 2
                    || notices?.Any(n => n.SkillId == ThousandVeins && n.OwnerUin == caster.Uin && n.SourceIndex == caster.Index) == true) continue;
                int actionOrder = result.Blocks.Select(b => b.Value).OfType<AttackResInfo>().TakeWhile(a =>
                    a.OffenseId != caster.Uin || a.OffenseIndex != caster.Index || a.SkillType is not (1 or 3)).Count();
                (notices ??= []).Add(new(_round, Math.Min(order, actionOrder + 1), caster.Uin, caster.Index, ThousandVeins,
                    1 + (int)(_round - start), Kind: BroadcastContinuationKind.ContinuousSkill));
            }
        if (_watchClearWater && result.CombatResInfo is not null)
        {
            if (Known(result.Spirit0Uid)) _speed[new(result.Spirit0Uid, _field.GetValueOrDefault(result.Spirit0Uid))] = result.Spirit0Base.Ve;
            if (Known(result.Spirit1Uid)) _speed[new(result.Spirit1Uid, _field.GetValueOrDefault(result.Spirit1Uid))] = result.Spirit1Base.Ve;
        }
        // 同包0→复活不触发；跨结算仍死亡时，返场前的旧效果只保留候选。
        foreach(var key in _effects.Keys.ToArray())
        {
            var e=_effects[key];
            if (e.Skill == PoisonPlume)
            {
                if (e.Start != _round || !InField(e.Source) || !InField(e.Target)) _effects.Remove(key);
                // 双方动作可分开到达。用同一回合的记录确认毒王先手。
                else if (!e.Certain && actions?.IsConfirmedPrimaryAttempt(e.Source.Uin, e.Source.Index, PoisonPlume) == true
                    && actions.IsFirstActor(e.Source.Uin) == true) _effects[key] = e with { Certain = true };
            }
            else if(_hp.GetValueOrDefault(e.Source)<=0||_hp.GetValueOrDefault(e.Target)<=0)_effects[key]=e with{Certain=false};
        }
        if (_watchEarth) SyncEarthStages(result);
        if (result.CombatResInfo is { Finished: not 0 }) _electrons.Clear();
        if (result.CombatResInfo is { Finished: not 0 }) _garble.Clear();
        if(result.CombatResInfo is{Finished:not 0}){_effects.Clear();_targetMarks.Clear();_fireDanceLayers.Clear();_formationLayers.Clear();_illusion.Clear();_thousandVeinStarts.Clear();_hasHatred=false;}
        Publish();
        return notices is null ? Array.Empty<ContinuationEffectNotice>() : notices;
    }
    private void AddSpeed(Pet pet, int change) => _speed[pet] = Math.Clamp(_speed.GetValueOrDefault(pet) + change, -6, 6);
    private void ObserveClearWater(AttackResInfo attack, Pet source, Pet target, bool ppOnly)
    {
        if (attack.IsMiss || ppOnly || !InField(source) || !InField(target) || target.Uin != Enemy(source.Uin)) return;
        bool guard = (attack.MyImbuff & 0x8000) != 0;
        if (attack.SkillType == 1 && guard && attack.AttackAffects.Any(f => f.Id == source.Uin
            && f.Index == source.Index && f.HpVar is { HitTimes: > 0, HpV: > 0 })
            && _uses.Add((source, ClearWater)))
            _clearWaterEnds[source] = _round + 5;
        // 泓澄映宇每轮的type5也能是空头。只在已经确认的独立防控窗口内读取该头和当时速度。
        if (attack.SkillType is 1 or 5 && guard && _clearWaterEnds.TryGetValue(source, out uint last)
            && last >= _round && _speed.GetValueOrDefault(target) > 0)
            _targetMarks[(target, FuyingIcon)] = Fuying;
    }
    private bool IllusionOpening(AttackResInfo a, Pet source, Pet target)
    {
        // 150251 R2 首段有目标固伤，R3、R4 的同名 type1 只有对手 PP。
        // 非必中动画可能提示 miss，但不会取消已有首段实效。
        if (a.AttackAffects.Any(f => f.Id == target.Uin && f.Index == target.Index && !f.IsPp
            && (f.HpVar is { HitTimes: > 0, HpV: <= 0 } || f.ProVars.Pa < 0 || f.ProVars.Pd < 0
                || f.ProVars.Ma < 0 || f.ProVars.Md < 0 || f.ProVars.Ve < 0 || f.ProVars.Sp < 0
                || f.ProVars.Dp < 0 || f.ProVars.Crit < 0))) return true;
        return a.IsMiss && source.Uin == model.MyUin && model.ContinuationActions.Matches(_round, source.Index, ThousandVeins);
    }
    private void ClearTargetMarks(Pet target)
    {
        _targetMarks.Remove((target, FirelightIcon));
        _targetMarks.Remove((target, GuardianIcon));
        _targetMarks.Remove((target, MilkConfusionIcon));
        _targetMarks.Remove((target, FuyingIcon));
        _fireDanceLayers.Remove(target);
    }
    private bool FireDanceExecuted(AttackResInfo action, SpiritState caster)
    {
        if (action.SkillId == FireDanceWaltz)
            return action.SkillType is 1 or 5 && action.AttackAffects.Any(f => !f.IsPp
                && (f.Id == action.OffenseId && f.Index == action.OffenseIndex
                    || f.Id == action.DefenseId && f.Index == action.DefenseIndex));
        if (action.SkillType != 1 || action.AttackAffects.Count == 0) return false;
        if (Actual(action) || action.OffenseId == model.MyUin
            && model.ContinuationActions.Matches(_round, action.OffenseIndex, action.SkillId)) return true;
        int slot = Array.IndexOf(caster.SkillIds, (ushort)FireDanceSword);
        return slot >= 0 && caster.PpKnown && action.AttackAffects.Any(f => f.Id == action.OffenseId
            && f.Index == action.OffenseIndex && f.IsPp && slot < f.PpVar.Length && f.PpVar[slot] < caster.Pps[slot]);
    }
    private static bool HasMilkConfusionReceipt(AttackResInfo a, Pet source, Pet target)
    {
        // 132512 R2：受术位固伤后剩666，原施放位586→686。独立+100是本分支的回执证据。
        var damage = a.AttackAffects.LastOrDefault(f => f.Id == target.Uin && f.Index == target.Index
            && !f.IsPp && f.RestrainType == 0 && f.HpVar.HpV < 0);
        return damage is not null && a.AttackAffects.Any(f => f.Id == source.Uin && f.Index == source.Index
            && !f.IsPp && f.HpVar.HpV == 100 && f.HpVar.HpLeft - 100 < damage.HpVar.HpLeft);
    }
    private void RecordHp(Pet target, int hp)
    {
        _hp[target] = hp;
        if (hp <= 0)
        {
            ClearGarbleSource(target);
            _thousandVeinStarts.Remove(target);
            ClearTargetMarks(target);
        }
    }
    private void Buff(BuffAffect b, bool newWaterBlock)
    {
        if (newWaterBlock && b.ProVars.Ve != 0) AddSpeed(new(b.Id, b.Index), b.ProVars.Ve);
        if(b.HasHpReceipt())RecordHp(new(b.Id,b.Index),b.HpVar.HpLeft);
        if(b.Other is{} other)Buff(other, newWaterBlock);
    }
    private void ClearPublished(){foreach(var sp in Pets())foreach(var key in sp.TalentDisplayMarks.Keys.Where(k=>k.StartsWith(Prefix,StringComparison.Ordinal)).ToArray())sp.TalentDisplayMarks.Remove(key);}
    private bool Publish()
    {
        string State()=>string.Join('|',Pets().SelectMany(s=>s.TalentDisplayMarks.Where(p=>p.Key.StartsWith(Prefix,StringComparison.Ordinal))).Select(p=>p.Value.ToString()));
        string before=State();ClearPublished();uint now=Math.Max(_round,_decision);
        PublishHatred();
        PublishGarble();
        PublishCrystal();
        foreach (var (pet, origin) in _illusion)
            if (InField(pet) && Find(pet) is { } spirit)
            {
                spirit.TalentDisplayMarks[Prefix + IllusionIcon] = new(IllusionIcon,
                    "虚幻（永久，换下失效）\n千脉玄虚首段赋予双方。连段可删除带标对手上回合技能3PP。\n武王持有虚幻时，万象降魔命中必暴击并波及场下，金刚绝命的斩杀门槛为对手至少两个技能空PP。",
                    HoverOnly: false, Summary: "虚幻（永久）") { Origin = origin };
            }
        foreach (var (key, mark) in _targetMarks)
        {
            if (InField(key.Target) && Find(key.Target) is { } target)
            {
                string expiry = mark.Icon == FuyingIcon ? "显示当前在场受术位。" : mark.Icon == MilkConfusionIcon ? "目标换下或阵亡时清除。"
                    : "同组印记以最后一次施加为准，目标换下或阵亡时清除。";
                target.TalentDisplayMarks[Prefix + mark.Icon] = new(mark.Icon,
                    $"{mark.Name}\n{mark.Effect}\n{expiry}",
                    HoverOnly: false, Summary: mark.Name) { Origin = MarkOrigin.Enemy };
            }
        }
        foreach (var (pet, layers) in _formationLayers)
            if (InField(pet) && Find(pet) is { } marked)
                marked.TalentDisplayMarks[Prefix + FormationIcon] = new(FormationIcon,
                    $"轮回法阵{layers}层\n凝灵击、永夜临共用层数，目标换下清除。\n凝灵击叠到第4层时回复轮回阵1PP并波及场下全体。永夜临叠到第4层时强制消强，幽王全技能回复2PP，对方全技能扣2PP。两招均在结算后清空法阵。\n轮回空间内，堕魂咒每层增加15威力。",
                    layers.ToString(), HoverOnly: false, Summary: $"法阵{layers}层") { Origin = MarkOrigin.Enemy, ResourceLayers = layers };
        foreach (var (pet, layers) in _fireDanceLayers)
            if (InField(pet) && Find(pet) is { } target)
                target.TalentDisplayMarks[Prefix + FireDanceIcon] = new(FireDanceIcon,
                    $"火舞 {layers}层\n艾瑟丽贝的舞火流风和剑胆琴心各可叠加1层。目标换下或阵亡时清除。",
                    layers.ToString(), HoverOnly: false, Summary: $"火舞{layers}层") { Origin = MarkOrigin.Enemy, ResourceLayers = layers };
        foreach(var key in _effects.Where(p=>p.Value.End<=now).Select(p=>p.Key).ToArray())_effects.Remove(key);
        foreach(var group in _effects.Values.GroupBy(e=>(e.Source,e.Target,e.Skill)))
        {
            // 重施条件未知时仍保留原已证窗口；候选延长不能覆盖已知下界。
            var e=group.Where(e=>e.Certain&&e.Start<=now).MaxBy(e=>e.End)
                ??group.Where(e=>e.Certain).MinBy(e=>e.Start)??group.MaxBy(e=>e.End)!;
            string candidate=group.Any(e=>!e.Certain)&&e.Certain?"\n另有再次施放候选，其延长/替代规则未确认；当前计数仅列仍有效的已确认窗口。":"";
            string owner=(e.Source.Uin==model.MyUin?"我方":"对方")+"#"+e.Source.Index;
            string left=(e.End-now).ToString();
            if (e.Skill == PoisonPlume)
            {
                if (e.Certain && InField(e.Source) && InField(e.Target) && Find(e.Target) is { } victim)
                    victim.TalentDisplayMarks[$"{Prefix}{PoisonPlume}/{e.Source.Uin}/{e.Source.Index}"] = new(SoulChainMechanics.InvertIcon,
                        $"娑罗蔓羽 · {owner}\n本宠后手回复的精力会变成等量伤害，仅本回合有效。",
                        "1", HoverOnly: false) { Origin = MarkOrigin.Enemy };
            }
            else if(e.Skill==2383)
            {
                if(!InField(e.Source)||!InField(e.Target))continue;
                foreach(var target in new[]{e.Source,e.Target})if(Find(target)is{} sp)
                    sp.TalentDisplayMarks[$"{Prefix}2383/{e.Source.Uin}/{e.Source.Index}/{e.Target.Uin}/{e.Target.Index}"]=new(SoulChainMechanics.InvertIcon,
                        $"时光交错：双方场上宠物治疗变为伤害\n来源：{owner}\n"+(e.Certain?$"剩余{left}回合（含本回合）；任一方换下失效。":"触发、离场或重施规则未确认；不表示已转换治疗。")+candidate,e.Certain?left:"?",false);
            }
            else if(InField(e.Target)&&Find(e.Target)is{} sp)
            {
                bool future=now<e.Start;
                string time=future?"下回合开始，持续3回合":$"剩余{left}回合（含本回合）";
                string tip=$"水流镜来源：{owner}\n{time}；使用技能额外消耗对应技能1PP。"+candidate;
                if(!e.Certain)tip+="\n离场或再次施放后的规则未确认；来源期限仅作候选，实际额外耗PP以服务器为准。";
                sp.TalentDisplayMarks[$"{Prefix}2017/{e.Source.Uin}/{e.Source.Index}/{e.Target.Index}"]=new("status_extra_pp",tip,
                    e.Certain?future?"3":left:"?",true);
            }
        }
        return before!=State();
    }
    public static TalentDisplayMark? ExtraPpDisplay(SpiritState pet)
    {
        var sources=pet.TalentDisplayMarks.Where(p=>p.Key.StartsWith(Prefix+"2017/",StringComparison.Ordinal)).Select(p=>p.Value).ToArray();
        if(!pet.ExtraPp&&sources.Length==0)return null;
        string tip=(pet.ExtraPp?"服务器当前状态：技能额外消耗1PP。":"来源预告/推断；不改写服务器额外耗PP状态。")
            +(sources.Length==0?"":"\n"+string.Join("\n",sources.Select(s=>s.Tip)));
        return new("status_extra_pp",tip,sources.Length==1?sources[0].Count:null,false);
    }
}
