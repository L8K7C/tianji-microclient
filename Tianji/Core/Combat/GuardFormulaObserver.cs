using System.Text.Json;

namespace Tianji.Core.Combat;

/// <summary>
/// 条件防控的动作时刻证据。必须先于ApplyRound读取，不修改HP、PP、防控或天气。
/// 2168=/2097、3817=/1306、2590=/1713、3383=/3375（lkb_skills.json完整解析）。
/// Resolve为null时，调用者不得再用技能短描述补成固定时长。
/// </summary>
public sealed class GuardFormulaObserver
{
    private readonly CombatModel _model;
    private readonly record struct Pet(uint Uin, byte Index);
    private readonly record struct ActionKey(Pet Pet, byte Type, uint Skill);
    private sealed class Observation
    {
        public required ActionKey Key;
        public int Position, HeaderPosition;
        public int? EnemyDeaths;
        public int? WeatherBefore, ReferencedPpBefore;
        public bool? HurtBefore, NewTarget, HuntBefore;
        public ushort? ImmuneBefore, EnemyImmuneBefore;
        public bool NewFullImmunity, ParalysisImmune;
        public bool FearImmune, WeatherCleared, FragranceSummoned;
        public int? OwnPpBefore;
        public int? EnemyPositiveStages;
        public bool RemovedPositiveStages;
        public (int Min,int Max)? PrisonMarks;
        public readonly HashSet<bool> HasEmptyPp = new();
        public readonly HashSet<byte> ReferencedPostPp = new();
        public bool Executed, PpSpent, InitialEffect, UnknownSkill, Continuation, Miss;
        public bool WireMiss, MeteorTransition;
        public int? CastNumber;
        public readonly HashSet<byte> PostPp = new();
    }
    private readonly Dictionary<Pet, int> _hp = new();
    private readonly Dictionary<Pet, byte[]> _serverPps = new();
    private readonly Dictionary<uint, byte> _field = new();
    private readonly Dictionary<Pet, uint> _left = new();
    private readonly Dictionary<(Pet Pet, uint Skill), uint> _until = new();
    private readonly Dictionary<ActionKey, Observation> _observations = new();
    private readonly Dictionary<uint, Observation> _actors = new();
    // 实际结算位置独立于“是否主动重施”；连续技能无扣PP也能证明本侧已经出手。
    private readonly Dictionary<Pet, int> _executedAt = new();
    private readonly HashSet<Pet> _hurt = new(), _knownTargets = new();
    private readonly Dictionary<(Pet Pet,uint Skill), HashSet<byte>> _targets = new();
    private readonly Dictionary<Pet,(bool Debuff,bool Expel)> _fieldFlags = new();
    private readonly Dictionary<Pet,(int Min,int Max)> _prisonMarks = new();
    private readonly Dictionary<Pet,string> _prisonBasis = new();
    private readonly Dictionary<Pet,uint> _prisonCastRound = new();
    private readonly Dictionary<Pet,int> _prisonMeasuredDuration = new();
    private readonly Dictionary<Pet,ushort> _immunity = new();
    private readonly Dictionary<Pet,int[]> _stages = new();
    private readonly Dictionary<Pet,bool?> _huntPresent = new();
    private readonly Dictionary<Pet,uint> _huntWindow = new();
    private readonly Dictionary<(Pet Pet,uint Skill),int?> _uses = new();
    private bool _historyComplete;
    private readonly RoundStatReceipts _stats = new();
    private readonly HashSet<string> _blocks = new(StringComparer.Ordinal), _effects = new(StringComparer.Ordinal);
    private uint _round;
    private int _position;
    private bool _initialized;
    private bool _completeRound;
    private uint? _failedRound;
    private int _weather;
    private bool _fieldKnown;
    private uint _weatherEnd;
    private CombatCatalog? _catalog;

    public GuardFormulaObserver(CombatModel model) => _model = model;
    public static bool Supports(uint skill) => ReviewedGuardRules.Turns(skill).HasValue || skill is TimedEffectBroadcastPolicy.PurpleBarrier or 2168 or 3817 or 2590 or 3383
        or 1907 or 2291 or 2678 or 3294 or 3356 or 2656 or 2986 or 2208 or 2604 or 3207
        or 3704 or 3133 or 3221 or 3616 or 3760 or 3795 or 2997 or 3457 or 2256 or 2899 or 3461 or 3746 or 3887 or 2393
        or 2254 or 2897 or 3969 or 2154 or 2265 or 3555 or 3564 or 3620 or 3749 or 1317 or 1335 or 1356 or 1330
        or 2373 or 2682 or 2858 or 2895 or 3227 or 3405 or 3419 or 3424 or 3659 or 3732 or 3869
        or 900 or 1618 or 1619 or 1621 or 1623 or 2170 or 2188 or 2413 or 2521 or 2620 or 2683 or 2711 or 2733 or 2797 or 2884
        or 3099 or 3189 or 3214 or 3271 or 3339 or 3341 or 3403 or 3821 or 3864 or 3962;
    public static string Scope(uint skill) => skill==2997?"ControlOnly":ReviewedGuardRules.Scope(skill);
    private static bool DespiteMiss(uint skill) => ReviewedGuardRules.DespiteMiss(skill)||skill is TimedEffectBroadcastPolicy.PurpleBarrier or 2208 or 2256 or 2899 or 2291 or 3969 or 2858;
    private static uint ReferenceSkill(uint skill) => skill switch {2256=>2254,2899=>2897,3461=>3460,3869=>3867,3405=>3402,2733=>2732,2797=>2796,_=>0};
    private static bool FullImmunity(ushort mask) => (mask & 32768)!=0 || (mask & 8191)==8191;
    private bool Known(uint uid) => uid != 0 && (uid == _model.MyUin || uid == _model.RivalUin);
    private uint Enemy(uint uid) => uid == _model.MyUin ? _model.RivalUin : uid == _model.RivalUin ? _model.MyUin : 0;
    private List<SpiritState>? Team(uint uid) => uid == _model.MyUin ? _model.MySpirits : uid == _model.RivalUin ? _model.RivalSpirits : null;
    private SpiritState? Find(Pet pet) => Team(pet.Uin) is { } side ? BattleState.Find(side, pet.Index) : null;
    private IEnumerable<(Pet Pet, SpiritState Spirit)> Pets()
    {
        foreach (var sp in _model.MySpirits) yield return (new(_model.MyUin, (byte)sp.Index), sp);
        foreach (var sp in _model.RivalSpirits) yield return (new(_model.RivalUin, (byte)sp.Index), sp);
    }
    public void Reset()
    {
        ClearEvidence();
        _failedRound = null;
        _historyComplete = _model.StartedAt != default && _model.Round == 0;
        _fieldKnown = _historyComplete;
        // 正常入口紧接ApplyStart；开局以后不再抄可能已被本地乐观扣减的PP数组。
        if (_model.Round == 0)
            foreach (var (pet, sp) in Pets())
            {if(sp.PpKnown)_serverPps[pet]=(byte[])sp.Pps.Clone();if(_model.StartedAt!=default)_knownTargets.Add(pet);}
        Seed();
        foreach(var(pet,sp)in Pets())
        {
            if(sp.FieldStatusKnown)_fieldFlags[pet]=(sp.ImmuneDebuff,sp.ImmuneExpel);
            if(sp.FieldStatusKnown)_immunity[pet]=sp.ImmuneStatus;
            if(_historyComplete)_stages[pet]=(int[])sp.Stages.Clone();
            _huntPresent[pet]=_historyComplete?false:null;
            if(sp.Id==2791)
            {
                _prisonMarks[pet]=sp.IsOpeningEntry||!BloodRules.HasAwakenedTalent(sp,22)?(0,0):(0,3);
                _prisonBasis[pet]=sp.IsOpeningEntry?"首发不获得原焰":"本次入场条件未完整观察";
            }
        }
    }

    private void ClearEvidence()
    {
        _stats.BeginPacket(true);
        _hp.Clear(); _serverPps.Clear(); _field.Clear(); _left.Clear(); _until.Clear();
        _observations.Clear(); _actors.Clear(); _executedAt.Clear(); _blocks.Clear(); _effects.Clear();
        _hurt.Clear();_knownTargets.Clear();_targets.Clear();_weather=_model.State.WeatherId;_weatherEnd=_model.State.WeatherEndRound;
        _fieldFlags.Clear();_prisonMarks.Clear();_prisonBasis.Clear();_prisonCastRound.Clear();_prisonMeasuredDuration.Clear();_immunity.Clear();_stages.Clear();_huntPresent.Clear();_huntWindow.Clear();
        _uses.Clear();
        _historyComplete = _fieldKnown = _completeRound = false;
        _round = 0; _position = 0; _catalog = null; _initialized = true;
    }
    private void Seed()
    {
        foreach (var (pet, sp) in Pets()) _hp[pet] = sp.Hp;
        _field[_model.MyUin] = (byte)_model.MyActiveIndex;
        _field[_model.RivalUin] = (byte)_model.RivalActiveIndex;
    }
    private void Switch(uint uid, byte oldIndex, byte next,bool explicitChange=false)
    {
        if (!Known(uid) || next is < 1 or > 6 || Find(new(uid, next)) is not { Id: > 0 }) return;
        if(_field.GetValueOrDefault(uid)==next)return;
        if(!explicitChange&&_field.GetValueOrDefault(uid)!=oldIndex&&_left.ContainsKey(new(uid,oldIndex)))return;
        var leavingPrison=new Pet(uid,_field.GetValueOrDefault(uid));
        _executedAt.Remove(leavingPrison);_executedAt.Remove(new(uid,next));
        _prisonCastRound.Remove(leavingPrison);_prisonMeasuredDuration.Remove(leavingPrison);
        _prisonCastRound.Remove(new(uid,next));_prisonMeasuredDuration.Remove(new(uid,next));
        if (oldIndex != next)
        {
            _prisonMarks.Remove(new(uid,oldIndex));_prisonBasis.Remove(new(uid,oldIndex));
            Find(new(uid,oldIndex))?.TalentDisplayMarks.Remove(PrisonFlameEstimate.Key);
            _left[new(uid, oldIndex)] = Math.Max(_round, _model.Round) + 1;
            foreach(var key in _targets.Keys.Where(k=>k.Pet==new Pet(uid,oldIndex)||k.Pet==new Pet(uid,next)).ToArray())_targets.Remove(key);
            _knownTargets.Add(new(uid,oldIndex));_knownTargets.Add(new(uid,next));
            _immunity.Remove(new(uid,oldIndex));_immunity.Remove(new(uid,next));
            _fieldFlags.Remove(new(uid,oldIndex));_fieldFlags.Remove(new(uid,next));
            _huntPresent[new(uid,oldIndex)]=false;_huntPresent[new(uid,next)]=false;
        }
        _left.Remove(new(uid, next)); _field[uid] = next;
        var entering=new Pet(uid,next);
        var hunted=new Pet(Enemy(uid),_field.GetValueOrDefault(Enemy(uid)));
        if(Find(entering)is{} hunter)
        {
            if(BloodRules.HasAwakenedTalent(hunter,57))_huntPresent[hunted]=true;
            else if(uid==_model.RivalUin&&hunter.TalentId==0)_huntPresent[hunted]=null;
        }
        if(Find(entering)is{} sp&&sp.Id==2791)
        {
            bool active=BloodRules.HasAwakenedTalent(sp,22);
            if(!active)_prisonMarks[entering]=(0,0);
            else
            {
                var opponent=new Pet(Enemy(uid),_field.GetValueOrDefault(Enemy(uid)));
                bool known=_fieldFlags.TryGetValue(opponent,out var flags);
                var comparison=Find(opponent)is{} target?PrisonFlameEstimate.Compare(_model,_catalog,uid,sp,target):(null,"对手位置未确认");
                var bounds=PrisonEntryMarks(comparison.Item1,known?!flags.Debuff:null,known?flags.Expel:null);
                _prisonMarks[entering]=bounds;
                _prisonBasis[entering]=comparison.Item2+"\n免负面/免驱逐："+(known?$"{flags.Debuff}/{flags.Expel}":"入场时未确认");
            }
        }
    }
    internal static (int Min,int Max) PrisonEntryMarks(bool? attackGreater,bool? enemyVulnerable,bool? enemyExpelImmune)
    {
        bool?[] facts={attackGreater,enemyVulnerable,enemyExpelImmune};
        return(facts.Count(f=>f==true),facts.Count(f=>f!=false));
    }
    public void OnReplace(ReplaceSpirit change)
    {
        if (!_initialized) Reset();
        Switch(change.Id, change.OldIndex, change.NewIndex,explicitChange:true);
        RefreshPrisonFlame();
    }
    public (int Min,int Max)? ReadPrisonFlame(uint uid,int index) => index is >=1 and <=6
        && Find(new(uid,(byte)index)) is{} sp && BloodRules.HasAwakenedTalent(sp,22)
        && _field.GetValueOrDefault(uid)==index && _hp.GetValueOrDefault(new(uid,(byte)index))>0
        && _prisonMarks.TryGetValue(new(uid,(byte)index),out var range)?range:null;
    public void RefreshPrisonFlame()
    {
        foreach(var(pet,sp)in Pets())
        {
            if(sp.Id!=2791)continue;
            if(ReadPrisonFlame(pet.Uin,pet.Index)is not{} marks||sp.Hp==0)
            {sp.TalentDisplayMarks.Remove(PrisonFlameEstimate.Key);continue;}
            string count=marks.Min==marks.Max?marks.Min.ToString():$"{marks.Min}～{marks.Max}";
            var target=Find(new(Enemy(pet.Uin),_field.GetValueOrDefault(Enemy(pet.Uin))));
            bool pve=_model.CombatType is 1 or 2;
            string gain=pve?"20":target is{} foe?$"{0.02*marks.Min*foe.Hp:0.##}"+(marks.Min==marks.Max?"":$"～{0.02*marks.Max*foe.Hp:0.##}"):"未确认";
            string basis=_prisonMeasuredDuration.TryGetValue(pet,out int measured)?$"镇狱实际{measured}回合反校":"入场条件估算";
            string power=pve?"对Boss/野怪：血脉增威固定+20。":$"增威=0.02×原焰数×对方当前精力；当前+{gain}。";
            sp.TalentDisplayMarks[PrisonFlameEstimate.Key]=new(PrisonFlameEstimate.Key,
                $"原焰标记{count}（{basis}）\n{power}\n镇狱之力持续2+原焰数回合。\n"
                +_prisonBasis.GetValueOrDefault(pet,"入场条件未确认")
                +"\n换下失效，重新上场重新判定。"+(pve?"":"转盾回血后的实际威力以当时精力为准。"),
                Summary:$"原焰{count}·威力+{gain}")
                { ResourceLayers = marks.Min == marks.Max ? marks.Min : null };
        }
    }
    private void ObservePrisonExpiry(AttackResInfo action)
    {
        var pet=new Pet(action.OffenseId,action.OffenseIndex);
        // 225141 R9主动镇狱，R13空type5同名到期头：32768→4，随后真实受恐惧。
        // 只读这份独立服务端结束证据，绝不把本地推算的Guard.Turns反过来当证据。
        if(action.SkillId!=2393||action.SkillType!=5||action.AttackAffects.Count!=0
            ||FullImmunity(action.MyImbuff)||!_immunity.TryGetValue(pet,out var before)||!FullImmunity(before)
            ||_field.GetValueOrDefault(pet.Uin)!=pet.Index||Find(pet)is not{} source
            ||!BloodRules.HasAwakenedTalent(source,22)||!_prisonCastRound.TryGetValue(pet,out uint castRound)
            ||_round<=castRound)return;
        uint duration=_round-castRound;
        if(duration is <2 or >5)return;
        int marks=(int)duration-2;
        _prisonMarks[pet]=(marks,marks);_prisonMeasuredDuration[pet]=(int)duration;
        _prisonBasis[pet]=$"镇狱R{castRound}施放，R{_round}明确结束；{duration}−2={marks}原焰。";
        _prisonCastRound.Remove(pet);
    }
    private void ObservePrisonPersistence(AttackResInfo action)
    {
        // 122843 R5：我方行动之后，对方威力头仍报告32768；不能等R6结束头才排除短期限。
        var pet=new Pet(action.DefenseId,action.DefenseIndex);
        if(action.SkillType is not (1 or 5)||!Execution(action)||!FullImmunity(action.OtherImbuff)
            ||!_prisonCastRound.TryGetValue(pet,out uint start)||_round<start
            ||action.OffenseId!=Enemy(pet.Uin)||_field.GetValueOrDefault(action.OffenseId)!=action.OffenseIndex
            ||!_executedAt.TryGetValue(pet,out int executedAt)||executedAt>=_position
            ||_field.GetValueOrDefault(pet.Uin)!=pet.Index||Find(pet)is not{} source
            ||_hp.GetValueOrDefault(pet)<=0
            ||source.Guards.Any(g=>g.Active&&g.Scope=="AllAbnormal"&&g.SkillId!=2393))return;
        int minimum=(int)(_round-start)+1-2;
        if(minimum is <0 or >3||!_prisonMarks.TryGetValue(pet,out var old)||minimum<=old.Min)return;
        // 入场比较是估计；独立回执若与旧上界矛盾，恢复物理上限3，不把错误估计硬凑成精确值。
        _prisonMarks[pet]=(minimum,minimum>old.Max?3:old.Max);
        _prisonBasis[pet]=$"镇狱R{start}施放，R{_round}行动后仍有完整免疫：原焰至少{minimum}枚；结合本次入场条件收窄。";
    }
    public void ApplyPrisonRemaining(uint round,bool endedWithoutCombat=false)
    {
        if(endedWithoutCombat)return;
        foreach(var(pet,start)in _prisonCastRound)
        {
            if(round<start||_field.GetValueOrDefault(pet.Uin)!=pet.Index||Find(pet)is not{} source
                ||source.Died||!_prisonMarks.TryGetValue(pet,out var marks))continue;
            int min=Math.Max(0,2+marks.Min-(int)(round-start));
            int max=Math.Max(0,2+marks.Max-(int)(round-start));
            if(max==0)continue;
            var guard=source.GuardFor(2393);
            guard.SkillId=2393;guard.Skill="镇狱之力";guard.Scope="AllAbnormal";guard.Source=GuardSource.Inferred;
            guard.Permanent=false;guard.CountdownUnknown=min!=max;guard.Turns=min==max?min:0;
            guard.MinimumTurns=min==max?0:min;guard.MaximumTurns=min==max?0:max;
            guard.StartedAtRound=start;guard.LastSettledRound=round;guard.ElapsedTurns=(int)(round-start)+1;
        }
    }
    private bool Retired(Pet pet) => _left.ContainsKey(pet) && _field.GetValueOrDefault(pet.Uin) != pet.Index;
    private static bool Props(SpiritProps p) => p.Pa != 0 || p.Pd != 0 || p.Ma != 0 || p.Md != 0
        || p.Ve != 0 || p.Sp != 0 || p.Dp != 0 || p.Crit != 0;
    internal static bool Execution(AttackResInfo a) => a.IsMiss || a.SuperformType!=0 || a.AttackAffects.Any(af =>
        af.HasHpReceipt()
        || Props(af.ProVars) || af.BuffVars.Count > 0 || af.ImmunityVars.Count > 0);
    // 乾明的主动首段回血后回满自身4PP，不能要求结算后的PP下降。
    // 183005 R1/2/3、184223 R2/3均有这组首段效果；后一份回放环境字段为0。
    // 完整原文：lkb_skills.json#/1591/formula_text ①④，来源PP上限4。
    private bool InitialCastEffect(AttackResInfo a, Pet pet)
    {
        // 104751 R38、R40 水壁术本体均有本槽回复，但没有逐槽扣 PP。R39 等 type5 是旧窗口。
        // 冰凝再次施放还能由先手转后手，不能只因上次免疫尚在就吞掉反伤段。
        if (a.SkillId is 1907 or 2881)
        {
            if (a.SkillType != 1 || a.IsMiss) return false;
            if (pet.Uin == _model.MyUin && _model.ContinuationActions.Matches(_round, pet.Index, a.SkillId))
                return true;
            return a.SkillId == 2881
                ? Find(pet) is { Id: 3029 } && a.AttackAffects.Any(f => f.Id == pet.Uin && f.Index == pet.Index
                    && !f.IsPp && f.HpVar is { HitTimes: > 0, HpV: > 0 })
                : Find(pet) is { Id: 2484 } && a.AttackAffects.Any(f => !f.IsPp && f.HasHpReceipt()
                    && (f.Id == pet.Uin && f.Index == pet.Index
                        || f.Id == a.DefenseId && f.Index == a.DefenseIndex && f.HpVar.HpV < 0));
        }
        // 铁壁下析界可能当场返还消耗的PP。复用首段结算或实收的主动选招，不把同名旧段当重施。
        if (a.SkillId == CombatModel.XijieSkill)
            return a.SkillType == 1 && (pet.Uin == _model.MyUin && _model.ContinuationActions.Matches(_round, pet.Index, a.SkillId)
                || !a.IsMiss && ContinuationMechanics.XijieOpening(a));
        // 214145 R10：重施千古的结算只写回血，没有逐槽 PP。R7～9 的旧效果也用 type1。
        if (a.SkillId == 2590)
            return a.SkillType == 1 && (pet.Uin == _model.MyUin && _model.ContinuationActions.Matches(_round, pet.Index, a.SkillId)
                || a is { IsMiss: false, Weather: 18, SkillBgFlag: 5 });
        // 213729：重施无形铠甲时有五回合迷雾和自身回复，回包可以没有逐槽扣 PP。
        if (a.SkillId == 2397)
            return a.SkillType == 1 && (pet.Uin == _model.MyUin && _model.ContinuationActions.Matches(_round, pet.Index, a.SkillId)
                || a is { IsMiss: false, Weather: 17, SkillBgFlag: 5 }
                && a.AttackAffects.Any(f => f.Id == pet.Uin && f.Index == pet.Index && f.HpVar is { HitTimes: > 0, HpV: > 0 }));
        if (a.SkillId == TimedEffectBroadcastPolicy.PurpleBarrier)
            return a.SkillType == 1 && (a.IsMiss || a.AttackAffects.Any(f =>
                f.Id == pet.Uin && f.Index == pet.Index && f.ProVars.Pa == 1
                || f.Id == a.DefenseId && f.Index == a.DefenseIndex && !f.IsPp && f.HpVar.HpV < 0)
                || pet.Uin == _model.MyUin && _model.ContinuationActions.Matches(_round, pet.Index, a.SkillId));
        // 鸣钟首段可全无 PP 明细。确认七控位与首段吸取或天气后，可建立自己的防控来源。
        if (a.SkillId == 2997)
            return TimedEffectBroadcastPolicy.IsFoxBellOpening(a, pet.Uin == _model.MyUin
                && _model.ContinuationActions.Matches(_round, pet.Index, a.SkillId));
        if (a.SkillType != 1 || a.SkillId != 2682 || a.IsMiss || Find(pet) is not { } source) return false;
        int slot = Array.FindIndex(source.SkillIds, id => id == 2682);
        return slot >= 0 && a.AttackAffects.Any(af => af.Id == pet.Uin && af.Index == pet.Index
                && !af.IsPp && af.HpVar.HitTimes > 0 && af.HpVar.HpV > 0)
            && a.AttackAffects.Any(af => af.Id == pet.Uin && af.Index == pet.Index
                && af.IsPp && slot < af.PpVar.Length && af.PpVar[slot] == 4);
    }
    private bool PossiblyContinuing(Pet pet, uint skill)
    {
        if (_until.TryGetValue((pet, skill), out uint until) && _round <= until) return true;
        // 这些技能可把自动段写成type1。没有独立PP消费证据时不能拿它们证明正式先手。
        if (skill is 2434 or 3268 or 3491 or 3768 or 3911 or 3971) return true;
        // 新增的连续规则：完整首轮首次使用可确认首段；其余由已建立窗口和真实PP判断。
        if(ReviewedGuardRules.Continuation(skill)>0)return !_historyComplete&&_round>1;
        string? text = _catalog?.Skill(skill)?.Description;
        return text is not null && (text.Contains("连续", StringComparison.Ordinal) || text.Contains("额外发动", StringComparison.Ordinal));
    }
    private int? CountEnemyDeaths(uint uid)
    {
        var team = Team(Enemy(uid));
        if (_model.StartedAt == default || team is null || team.Count is < 1 or > 6 || team.Any(s => s.Id == 0 || s.MaxHp == 0)) return null;
        for (int index = 1; index <= team.Count; index++)
            if (team.Count(s => s.Index == index) != 1) return null;
        int dead = 0;
        foreach (var sp in team)
        {
            if (!_hp.TryGetValue(new(Enemy(uid), (byte)sp.Index), out int hp)) return null;
            if (hp == 0) dead++;
        }
        return dead;
    }
    private byte[]? OwnPps(AttackResInfo a, Pet pet) => a.AttackAffects.LastOrDefault(af =>
        af.Id == pet.Uin && af.Index == pet.Index && af.IsPp && af.PpVar.Length >= 4)?.PpVar;
    private bool PpSpent(AttackResInfo a, Pet pet)
    {
        if (Find(pet) is not { } source || !_serverPps.TryGetValue(pet, out var before) || OwnPps(a, pet) is not { } after) return false;
        int slot = Array.FindIndex(source.SkillIds, id => id == a.SkillId);
        return slot >= 0 && slot < before.Length && slot < after.Length && after[slot] < before[slot];
    }
    public void ObserveRound(FightResult result, CombatCatalog? cat, Action<string>? trace = null)
    {
        if (result.Round < _round || result.Round < _model.Round || _failedRound is uint failed && result.Round <= failed) return;
        try
        {
            ObserveFrame(result, cat);
        }
        catch (NullReferenceException ex)
        {
            // 条件防控只提供推断。半轮证据不可沿用，同回合补包也不能据此重新认定主动技能。
            ClearEvidence();
            _failedRound = result.Round;
            trace?.Invoke($"guard-formula failed round={result.Round} {ex}");
            return;
        }
        trace?.Invoke($"guard-formula round={_round} actors={_actors.Count}");
    }

    private void ObserveFrame(FightResult result, CombatCatalog? cat)
    {
        if (!_initialized) Reset();
        if (cat is not null) _catalog = cat;
        _stats.BeginPacket(_round != result.Round);
        if (_round != result.Round)
        {
            _completeRound=result.Round==_round+1&&_model.StartedAt!=default;
            if(!_completeRound)
            {
                _fieldKnown = false;
                _historyComplete=false;_immunity.Clear();_stages.Clear();_knownTargets.Clear();_serverPps.Clear();_fieldFlags.Clear();
                _prisonCastRound.Clear();_prisonMeasuredDuration.Clear();
                foreach(var pet in _prisonMarks.Keys.ToArray())
                {
                    bool opening=Find(pet)is {IsOpeningEntry:true};
                    _prisonMarks[pet]=!opening&&Find(pet)is{} sp&&BloodRules.HasAwakenedTalent(sp,22)?(0,3):(0,0);
                    _prisonBasis[pet]=opening?"首发不获得原焰":"历史缺轮，本次入场条件未确认";
                }
                foreach(var pet in _huntPresent.Keys.ToArray())_huntPresent[pet]=null;
                foreach(var key in _uses.Keys.ToArray())_uses[key]=null;
            }
            // 只在主模型已结算上轮时同步，独立观察/缺轮不能拿旧值补齐。
            if (_historyComplete && _round != 0 && _model.Round == _round)
                foreach (var (p,sp) in Pets())
                    if (_stages.TryGetValue(p,out var stages)) sp.Stages.CopyTo(stages,0);
            _hurt.Clear();_weather=_model.State.WeatherId;_weatherEnd=_model.State.WeatherEndRound;
            _round = result.Round; _position = 0; _observations.Clear(); _actors.Clear(); _executedAt.Clear(); _blocks.Clear(); _effects.Clear();
            foreach (var pet in _left.Where(p => p.Value < result.Round).Select(p => p.Key).ToArray()) _left.Remove(pet);
            Seed();
        }
        foreach (var block in result.Blocks)
        {
            if (block.Value is BuffAffect buff)
            {
                ObserveHp(new(buff.Id, buff.Index), buff.HpVar, buff.HasHpReceipt());
                if (buff.Other is { } other) ObserveHp(new(other.Id, other.Index), other.HpVar, other.HasHpReceipt());
                continue;
            }
            if (block.Value is not AttackResInfo a || !Known(a.OffenseId)) continue;
            if (!_blocks.Add(JsonSerializer.Serialize(a)))
            {
                // 同包的相同块可以有第二次强化，但不重复启动技能窗口。
                foreach (var af in a.AttackAffects) ObserveStats(a, af, new(af.Id, af.Index));
                continue;
            }
            _position++;
            var pet = new Pet(a.OffenseId, a.OffenseIndex);
            ObservePrisonExpiry(a);
            if(a.SkillType==1&&Execution(a))
            {
                if(!Retired(pet)&&_field.GetValueOrDefault(pet.Uin)!=pet.Index)Switch(pet.Uin,_field.GetValueOrDefault(pet.Uin),pet.Index);
                var target=new Pet(a.DefenseId,a.DefenseIndex);
                if(Known(target.Uin)&&!Retired(target)&&_field.GetValueOrDefault(target.Uin)!=target.Index)Switch(target.Uin,_field.GetValueOrDefault(target.Uin),target.Index);
            }
            var key = new ActionKey(pet, a.SkillType, a.SkillId);
            // 已证施放后换下，只补同一正式动作的绝对PP；不重新选动作、不返场。
            if (a.SkillId == 3383 && a.SkillType == 1 && _actors.TryGetValue(a.OffenseId, out var recorded)
                && recorded.Key == key) ObservePostPp(recorded, a);
            if (a.IsSwapHead())
            {
                byte current = _field.GetValueOrDefault(a.OffenseId);
                // 目标位头 6→6 可能是刚离场的 6 号重新登场，清理真正离开的槽。
                byte from = a.OffenseIndex == a.SkillId ? current : a.OffenseIndex;
                Switch(a.OffenseId, from, (byte)a.SkillId);
            }
            bool validSwap = a.SkillType != 2 || a.SkillId is >= 1 and <= 6 && Find(new(a.OffenseId, (byte)a.SkillId)) is { Id: > 0 };
            if (a.SkillType is >= 1 and <= 4 && validSwap && (a.SkillType == 2 || !Retired(pet)) && Find(pet) is { Id: > 0 })
            {
                bool spent = a.SkillType == 1 && PpSpent(a, pet);
                bool initialEffect = InitialCastEffect(a, pet);
                bool actual = a.SkillType != 1 || Execution(a);
                if (a.SkillId == TimedEffectBroadcastPolicy.PurpleBarrier && (spent || initialEffect)) actual = true;
                if (!_observations.TryGetValue(key, out var observation))
                {
                    observation = new() { Key = key, HeaderPosition = _position,
                        Continuation = a.SkillType == 1 && PossiblyContinuing(pet, a.SkillId),
                        UnknownSkill = a.SkillType == 1 && !Supports(a.SkillId) && _catalog?.Skill(a.SkillId) is null };
                    uint reference=ReferenceSkill(a.SkillId);
                    if(reference!=0&&Find(pet)is{} source)
                    {
                        int slot=Array.FindIndex(source.SkillIds,id=>id==reference);
                        observation.ReferencedPpBefore=slot>=0&&_serverPps.TryGetValue(pet,out var known)&&slot<known.Length?known[slot]:
                            a.SkillId==2733&&slot<0&&source.SkillIds.All(id=>id!=0)?0:null;
                    }
                    if(a.SkillId==3962&&Find(pet)is{} fox&&_serverPps.TryGetValue(pet,out var foxPps))
                    {int slot=Array.FindIndex(fox.SkillIds,id=>id==3962);if(slot>=0)observation.OwnPpBefore=foxPps[slot];}
                    _observations[key] = observation;
                }
                bool confirmedRecast = observation.Continuation && !observation.PpSpent && !observation.InitialEffect
                    && actual && (spent || initialEffect);
                if (actual && (!observation.Executed || confirmedRecast))
                {
                    // 纯PP头没有技能效果时刻；首次真实执行才冻结HP及动作位置。
                    observation.Position = _position; observation.EnemyDeaths = CountEnemyDeaths(a.OffenseId);
                    bool knownField = a.SkillId == TimedEffectBroadcastPolicy.PurpleBarrier ? _fieldKnown : _completeRound;
                    observation.WeatherBefore=knownField?_weatherEnd>_round?_weather:0:null;
                    observation.HurtBefore=_hurt.Contains(pet)?true:_completeRound?false:null;
                    observation.ImmuneBefore=_immunity.TryGetValue(pet,out var ownImmune)?ownImmune:null;
                    var opponent=new Pet(a.DefenseId,a.DefenseIndex);
                    observation.HuntBefore=_huntPresent.GetValueOrDefault(opponent);
                    observation.EnemyImmuneBefore=_immunity.TryGetValue(opponent,out var enemyImmune)?enemyImmune:null;
                    observation.EnemyPositiveStages=_stages.TryGetValue(opponent,out var enemyStages)?enemyStages.Sum(v=>Math.Max(0,v)):null;
                    if(a.SkillId==2393)
                        observation.PrisonMarks=Find(pet)is{IsOpeningEntry:true}?(0,0):_prisonMarks.GetValueOrDefault(pet,(0,3));
                    if(a.SkillId is 3746 or 2683)
                    {
                        observation.NewTarget=_knownTargets.Contains(pet)?!_targets.GetValueOrDefault((pet,a.SkillId),new()).Contains(a.DefenseIndex):null;
                    }
                }
                observation.Executed |= actual;
                if(actual&&observation.UnknownSkill)_huntPresent[new(a.DefenseId,a.DefenseIndex)]=null;
                if (actual) { observation.PpSpent |= spent; observation.InitialEffect |= initialEffect; }
                observation.Miss |= a.IsMiss&&!DespiteMiss(a.SkillId);
                observation.WireMiss |= a.IsMiss;
                if(a.SkillId==2590&&observation.WeatherBefore is{} oldWeather&&oldWeather!=18&&a.Weather==18&&a.SkillBgFlag==5)
                    observation.MeteorTransition=true;
                if(observation.WeatherBefore is{} weatherBefore)
                {
                    // 1=暴晒，100=清除，21=锁定无天气；知彼只清天气，化境等环境不能算成功。
                    observation.WeatherCleared|=FieldKind(weatherBefore)==1&&a.Weather==100;
                    observation.FragranceSummoned|=weatherBefore!=16&&a.Weather==16&&a.SkillBgFlag==4;
                }
                bool fresh = observation.Executed
                    && (!observation.Continuation || observation.PpSpent || observation.InitialEffect) && !observation.UnknownSkill;
                if (fresh && !_actors.ContainsKey(a.OffenseId))
                {
                    _actors[a.OffenseId] = observation;
                    if(a.SkillId==2394&&a.SkillType==1&&!observation.Miss)_prisonCastRound.Remove(pet);
                    if(a.SkillId==2393&&a.SkillType==1&&!observation.Miss&&FullImmunity(a.MyImbuff)&&Find(pet)is{} shura
                        &&BloodRules.HasAwakenedTalent(shura,22))_prisonCastRound[pet]=_round;
                    if(a.SkillId is 2254 or 2897)
                    {
                        int? count=_uses.TryGetValue((pet,a.SkillId),out var previous)?previous:_historyComplete?0:null;
                        observation.CastNumber=count+1;_uses[(pet,a.SkillId)]=observation.CastNumber;
                    }
                    if (!observation.Miss && Supports(a.SkillId)) _until[(pet, a.SkillId)] = _round + (uint)(ContinuationWindow(a.SkillId,Upper(a.SkillId)) - 1);
                    if(a.SkillId is 3746 or 2683&&!observation.Miss)
                    {if(!_targets.TryGetValue((pet,a.SkillId),out var targets))_targets[(pet,a.SkillId)]=targets=new();targets.Add(a.DefenseIndex);}
                    ObserveHuntAction(a,observation);
                }
                if (a.SkillId == 3383 && _actors.TryGetValue(a.OffenseId, out var accepted) && accepted.Key == key)
                    ObservePostPp(accepted, a);
                if(_actors.TryGetValue(a.OffenseId,out var current)&&current.Key==key)
                {
                    ObserveConditionalPps(current,a);
                    if(actual&&current.ImmuneBefore is{} before&&!FullImmunity(before)&&FullImmunity(a.MyImbuff))current.NewFullImmunity=true;
                    current.ParalysisImmune |= a.AttackAffects.Any(f=>f.Id==a.DefenseId&&f.Index==a.DefenseIndex&&f.ImmunityVars.Any(im=>im.TypeId==2));
                    current.FearImmune |= a.AttackAffects.Any(f=>f.Id==a.DefenseId&&f.Index==a.DefenseIndex&&f.ImmunityVars.Any(im=>im.TypeId==8));
                    if(_stages.TryGetValue(new(a.DefenseId,a.DefenseIndex),out var beforeStages))
                        current.RemovedPositiveStages |= a.AttackAffects.Where(f=>f.Id==a.DefenseId&&f.Index==a.DefenseIndex).Any(f=>
                            StageValues(f.ProVars).Where((v,i)=>v<0&&beforeStages[i]>0).Any());
                    if(a.SkillId==3659&&current.RemovedPositiveStages)_huntPresent[new(a.DefenseId,a.DefenseIndex)]=true;
                }
            }
            if(a.Weather!=0){_fieldKnown=true;_weather=a.Weather;_weatherEnd=_round+a.SkillBgFlag;}
            bool stateHeader=a.SkillType==2||Execution(a);
            if(a.SkillType is 1 or 5&&Execution(a)&&_field.GetValueOrDefault(pet.Uin)==pet.Index&&!Retired(pet))
                _executedAt.TryAdd(pet,_position);
            if(stateHeader)ObservePrisonPersistence(a);
            if(stateHeader&&a.SkillType!=2&&_field.GetValueOrDefault(a.OffenseId)==a.OffenseIndex)
            {_fieldFlags[pet]=(a.MyImdebuff!=0,a.MyImexpel!=0);_immunity[pet]=a.MyImbuff;}
            if(stateHeader&&Known(a.DefenseId)&&_field.GetValueOrDefault(a.DefenseId)==a.DefenseIndex)
            {_fieldFlags[new(a.DefenseId,a.DefenseIndex)]=(a.OtherImdebuff!=0,a.OtherImexpel!=0);_immunity[new(a.DefenseId,a.DefenseIndex)]=a.OtherImbuff;}
            ObserveAffects(a);
        }
        // 用后PP补帧可能把3383的未定分支精化为5或9，但不建立第二次主动使用。
        foreach (var observation in _actors.Values)
            if (!observation.Miss && Supports(observation.Key.Skill) && Duration(observation) is { } duration && duration>0)
                _until[(observation.Key.Pet, observation.Key.Skill)] = _round + (uint)(ContinuationWindow(observation.Key.Skill,duration) - 1);
    }
    private void ObservePostPp(Observation observation, AttackResInfo action)
    {
        var pet = observation.Key.Pet;
        if (Find(pet) is not { } source) return;
        int slot = Array.FindIndex(source.SkillIds, id => id == 3383);
        if (slot < 0) return;
        foreach (var af in action.AttackAffects.Where(af => af.Id == pet.Uin && af.Index == pet.Index
            && af.IsPp && slot < af.PpVar.Length)) observation.PostPp.Add(af.PpVar[slot]);
    }
    private static int ContinuationWindow(uint skill,int duration)=>Math.Max(1,Math.Max(duration,
        Math.Max(ReviewedGuardRules.Continuation(skill),skill==3424?5:skill==3732?4:0)));
    internal static int MaximumObservationWindow(uint skill) => ContinuationWindow(skill, Upper(skill));
    private static int Upper(uint skill) => ReviewedGuardRules.Turns(skill)??(skill switch
    {2168=>9,3817=>8,2590 or 2682=>6,3383=>9,2656=>7,2986=>6,3887=>7,3133 or 2154 or 3555 or 3564 or 3749 or 3227=>4,
     2393 or 2254 or 2897 or 2265 or 3620 or 1317 or 1335 or 1356 or 2373=>5,3969 or 1330 or 2895=>2,
     2997=>TimedEffectBroadcastPolicy.FoxBellControlTurns,2604 or 3221 or 3457 or 3746 or 2858=>3,
     1907 or 2291 or 2678 or 3356 or 2208 or 3207 or 3616 or 3795 or 2256 or 2899 or 3461 or 2884 or 3214 or 2683=>2,
     900=>6,3962 or 3341=>8,2521 or 2620=>4,2711 or 2733=>3,1618 or 1619 or 1621 or 1623=>0,_=>1});
    private void ObserveConditionalPps(Observation observation,AttackResInfo action)
    {
        if(Find(observation.Key.Pet)is not{} source)return;
        uint reference=ReferenceSkill(action.SkillId);
        int slot=Array.FindIndex(source.SkillIds,id=>id==reference);
        foreach(var affect in action.AttackAffects.Where(f=>f.Id==observation.Key.Pet.Uin&&f.Index==observation.Key.Pet.Index&&f.IsPp&&f.PpVar.Length>=4))
        {
            if(action.SkillId==3457&&source.SkillIds.All(id=>id!=0))observation.HasEmptyPp.Add(affect.PpVar.Take(4).Any(n=>n==0));
            if(reference!=0&&slot>=0)observation.ReferencedPostPp.Add(affect.PpVar[slot]);
            if(action.SkillId==3962)
            {int own=Array.FindIndex(source.SkillIds,id=>id==3962);if(own>=0)observation.PostPp.Add(affect.PpVar[own]);}
        }
    }
    private bool? First(Observation actor)
    {
        uint rival=Enemy(actor.Key.Pet.Uin);
        if(_actors.TryGetValue(rival,out var other))return other.Position>=actor.Position;
        return _completeRound&&!_observations.Values.Any(o=>o.Key.Pet.Uin==rival&&o.HeaderPosition<actor.Position)?true:null;
    }
    /// <summary>本轮已证实的正式施放；施放后再离场不抹掉历史身份，供3383场下存续入口核验。</summary>
    public bool IsConfirmedPrimary(uint uid, int index, uint skill) => Supports(skill) && index is >= 1 and <= 6
        && Known(uid) && _actors.TryGetValue(uid, out var actor) && actor.Key.Pet.Index == index
        && actor.Key.Skill == skill && actor.Key.Type == 1 && !actor.Miss;
    /// <summary>确认为主动尝试即可；仅供原文明示“主动使用后解除”的来源，不要求命中或提供防控。</summary>
    public bool IsConfirmedPrimaryAttempt(uint uid,int index,uint skill) => index is >=1 and <=6
        &&Known(uid)&&_actors.TryGetValue(uid,out var actor)&&actor.Key.Pet.Index==index
        &&actor.Key.Skill==skill&&actor.Key.Type==1&&actor.Executed;
    public int? Resolve(uint uid, int index, uint skill)
    {
        return IsConfirmedPrimary(uid, index, skill) ? Duration(_actors[uid]) : null;
    }
    public bool? IsFirstActor(uint uid) => _actors.TryGetValue(uid,out var actor)?First(actor):null;
    // 摘要另有本招的实收效果可确认起点时，读取当块前的条件。无需改写正式动作或公共防控计时。
    internal int ConfirmedSummaryTurns(AttackResInfo a)
    {
        if (!_observations.TryGetValue(new(new(a.OffenseId, a.OffenseIndex), a.SkillType, a.SkillId), out var o)
            || !o.Executed || o.Miss || o.UnknownSkill) return 0;
        return a.SkillId switch
        {
            2797 when o.ReferencedPpBefore == 0 => 1,
            3746 when o.NewTarget == true => 3,
            3962 => Duration(o) ?? 0,
            _ => 0,
        };
    }
    public (int Min,int Max)? ResolveRange(uint uid,int index,uint skill)
    {
        if(!IsConfirmedPrimary(uid,index,skill))return null;
        if(Duration(_actors[uid])is{} exact)return(exact,exact);
        if(skill==2393&&_actors[uid].PrisonMarks is{} marks)return(2+marks.Min,2+marks.Max);
        return skill switch
        {
            2590=>(5,6),2656=>(5,7),2986=>(5,6),3817=>(5,8),3383=>(5,9),
            2168=>(3,9),2254 or 2897=>(3,5),900=>(3,6),3962=>(6,8),_ => (0,Upper(skill)),
        };
    }
    // 0=无，1=天气，2=环境；没有本地资料的编号不猜。
    private int? FieldKind(int id)
    {
        if(id is 0 or 21 or 100)return 0;
        string? tip=_catalog?.Weather(id)?.Tooltip;
        if(string.IsNullOrWhiteSpace(tip))return null;
        string title=tip.Split('：')[0];
        return title.EndsWith("天气",StringComparison.Ordinal)?1:title.EndsWith("环境",StringComparison.Ordinal)?2:null;
    }
    private int? Duration(Observation actor)
    {
        if(ReviewedGuardRules.Turns(actor.Key.Skill)is{} reviewed)return reviewed;
        switch (actor.Key.Skill)
        {
            // 宝典 /2236 第2、6条。冻结主动施放前的天气，后手改场或威力落空都不改变分支。
            case TimedEffectBroadcastPolicy.PurpleBarrier:
                return actor.WeatherBefore is int field ? FieldKind(field) switch { 0 => 2, 1 or 2 => 0, _ => null } : null;
            case 900:case 1618:case 1619:case 1621:case 1623:case 3341:return null;
            case 3962:
                int max=_catalog?.Skill(3962)?.PpMax??0;
                if(max<=0||actor.OwnPpBefore is not{} before||actor.PostPp.Count!=1)return null;
                bool lowBefore=before*2<max,lowAfter=actor.PostPp.Single()*2<max;
                return lowBefore==lowAfter?lowBefore?8:6:null; // 原文未写用前/用后，跨阈值保留6～8。
            case 2733:case 2797:return actor.ReferencedPpBefore is{} related?related==0?actor.Key.Skill==2733?3:1:0:null;
            case 2188:return actor.HurtBefore is{} hurtWings?hurtWings?0:1:null;
            case 2711:return actor.HurtBefore is{} hurtFlame?hurtFlame?3:0:null;
            case 2620:case 2521:case 2884:
                if(actor.FearImmune||actor.NewFullImmunity||actor.EnemyImmuneBefore is{} fearMask&&((fearMask&32768)!=0||(fearMask&128)!=0))return actor.Key.Skill==2884?2:4;
                return null;
            case 2413:return actor.WeatherCleared?1:actor.WeatherBefore is{} clearBefore&&FieldKind(clearBefore) is 0 or 2?0:null;
            case 2170:return actor.FragranceSummoned?1:null;
            case 3214:
                if(First(actor)==true)return 0;
                if(First(actor)==false&&_actors.TryGetValue(Enemy(actor.Key.Pet.Uin),out var opponent)&&_catalog?.Skill(opponent.Key.Skill)is{} used)return used.DamageType==3?2:0;
                return null;
            case 2683:if(actor.NewTarget==true)return 2;goto case 3099;
            case 3189:
                if(!_until.TryGetValue((actor.Key.Pet,3188),out uint dance)||_round>dance)return _historyComplete?0:null;
                goto case 3099;
            case 3271:return 0; // 沐日只挡后手施加的异常；全异常免疫走独立罡气来源。
            case 3099:case 3339:case 3403:case 3821:case 3864:return First(actor)is{} earlier?earlier?1:0:null;
            case 2393:return actor.PrisonMarks is{} marks&&marks.Min==marks.Max?2+marks.Min:null;
            case 2254:case 2897:return actor.CastNumber is{} count?count%2==1?3:5:null;
            case 3969:return actor.WireMiss?1:2;
            // 用户要求按宝典完整解析；保留旧游戏短描述冲突，时长取已读完整条目。
            case 2154:case 3555:case 3564:case 3749:return 4;
            case 2265:case 3620:case 1317:case 1335:case 1356:return 5;
            case 1330:return 2; // 1924同名但PP不符且描述为空，保留映射冲突，不伪造规则。
            case 2373:return 5;
            case 2682:return 6;
            case 3227:return 4;
            case 3732:return 0; // 首次仅启动四回合窗口，后续先手由生命周期观察器授予。
            case 3424:return First(actor)is{} musicalFirst?musicalFirst?1:0:null;
            case 3869:return actor.ReferencedPpBefore is{} juice?juice>0?1:0:actor.NewFullImmunity?1:null;
            case 3405:
                if(actor.NewFullImmunity||actor.ReferencedPostPp.Any(pp=>pp>0))return 1;
                return null; // 天气清除可在3402被动回PP后再加砂金，不能把用后0PP当0层。
            case 3659:return actor.HuntBefore is{} hunted?hunted?1:0:actor.NewFullImmunity?1:null;
            case 3419:
                if(actor.ParalysisImmune||actor.NewFullImmunity)return 1;
                return actor.EnemyImmuneBefore is{} paralysisMask&&((paralysisMask&32768)!=0||(paralysisMask&2)!=0)?1:null;
            case 2858:
                if(actor.NewFullImmunity)return 3;
                if(actor.EnemyImmuneBefore is not{} controlMask)return null;
                if((controlMask&32768)!=0)return 0;
                return (controlMask & 137)!=137?3:null; // 睡眠/冰冻/恐惧任一不免疫；沉睡无已证独立位。
            case 2895:
                if(actor.RemovedPositiveStages)return 0;
                if(actor.EnemyPositiveStages==0||actor.NewFullImmunity)return 2;
                return null;
            case 1907:case 2291:case 2678:case 3356:return First(actor)is{} firstTwo?firstTwo?2:0:null;
            case 3294:return First(actor)is{} firstOne?firstOne?1:0:null;
            case 2656:return First(actor)is{} firstMist?firstMist?5:7:null;
            case 2986:return First(actor)is{} firstIce?firstIce?5:6:null;
            case 2208:return actor.WeatherBefore is{} weather&&FieldKind(weather)is{} kind?kind==0?0:2:null;
            case 2604:case 3207:return actor.HurtBefore is{} hurt?hurt?0:actor.Key.Skill==2604?3:2:null;
            case 3704:return _round%2==1?1:0;
            case 3133:return 4;
            case 3221:return 3;
            case 2997:return TimedEffectBroadcastPolicy.FoxBellControlTurns;
            case 3616:case 3795:return 2;
            case 3760:return 1;
            case 3887:return 7;
            case 3457:return actor.HasEmptyPp.Count==1?actor.HasEmptyPp.Single()?3:0:null;
            case 2256:case 2899:return actor.ReferencedPostPp.Count==1?actor.ReferencedPostPp.Single()==0?2:0:null;
            case 3461:return actor.ReferencedPpBefore is{} pp?pp>0?2:0:null;
            case 3746:return actor.NewTarget is{} fresh?fresh?3:0:null;
            case 2168: return actor.EnemyDeaths is { } dead ? 3 + dead : null;
            case 3383: return actor.PostPp.Count == 1 ? actor.PostPp.Single() == 0 ? 9 : 5 : null;
            case 2590:
                // 仅本技能把非陨石明确变为5回合陨石可证明成功；已有陨石/无变更仍保留5～6。
                return actor.MeteorTransition?5:null;
            case 3817:
                return First(actor)is{} prior?prior?5:8:null;
            default: return null;
        }
    }
    private void ObserveHp(Pet pet, HpVar hp, bool hasHp)
    {
        if (Known(pet.Uin) && Find(pet) is not null && (hasHp))
        {
            if(_hp.TryGetValue(pet,out int before)&&hp.HpLeft<before)_hurt.Add(pet);_hp[pet] = hp.HpLeft;
            // 原焰只在实际换下时失效；单个HP=0可能随后在本包复活，不能删除本次入场冻结值。
            if(hp.HpLeft==0)Find(pet)?.TalentDisplayMarks.Remove(PrisonFlameEstimate.Key);
        }
    }
    internal int? ObservedStage(uint uid, byte index, int stat) =>
        _stages.TryGetValue(new(uid,index), out var levels) ? levels[stat] : null;
    internal byte ObservedActive(uint uid) => _field.GetValueOrDefault(uid);
    internal int? ObservedPp(uint uid, byte index, int slot) =>
        _serverPps.TryGetValue(new(uid,index), out var pp) && slot < pp.Length ? pp[slot] : null;

    private void ObserveStats(AttackResInfo a, AttackAffect af, Pet pet)
    {
        if (_stages.TryGetValue(pet,out var levels) && _stats.Take(a,af))
            BattleStateReceipts.ApplyStages(levels, af.ProVars);
        if (af.IsPp && Known(pet.Uin) && Find(pet) is not null)
            _stats.RecordPp(a, af, _serverPps, pet);
    }

    private void ObserveAffects(AttackResInfo a)
    {
        foreach (var af in a.AttackAffects)
        {
            var pet = new Pet(af.Id, af.Index);
            ObserveStats(a, af, pet);
            if (!_effects.Add(JsonSerializer.Serialize(new { a.OffenseId, a.OffenseIndex, a.SkillType, a.SkillId,
                af.Id, af.Index, af.IsPp, af.PpVar, af.HpVar, af.ProVars, af.HasAllHp, af.AllSpiritsHp }))) continue;
            ObserveHp(pet, af.HpVar, af.HasHpReceipt());
            if (!af.HasAllHp || !Known(af.Id)) continue;
            for (byte index = 1; index <= af.AllSpiritsHp.Count && index <= 6; index++)
                if (Find(new(af.Id, index)) is not null)
                {var target=new Pet(af.Id,index);int after=af.AllSpiritsHp[index-1];if(_hp.TryGetValue(target,out int before)&&after<before)_hurt.Add(target);_hp[target]=after;
                    if(after==0)Find(target)?.TalentDisplayMarks.Remove(PrisonFlameEstimate.Key);}
        }
    }
    private static int[] StageValues(SpiritProps p)=>[p.Pa,p.Pd,p.Ma,p.Md,p.Ve,p.Sp,p.Dp,p.Crit];
    private void ObserveHuntAction(AttackResInfo action,Observation actor)
    {
        var pet=actor.Key.Pet;var target=new Pet(action.DefenseId,action.DefenseIndex);
        if(actor.Miss)return;
        if(action.SkillId==3656)_huntWindow[pet]=_round+4;
        if(action.SkillId==3658)_huntPresent[target]=true;
        if(action.SkillId==3657)
        {
            bool? hail=actor.WeatherBefore is{} weather?_catalog?.Weather(weather)?.Tooltip.Contains("冰雹",StringComparison.Ordinal)??false:null;
            if(hail==false)_huntPresent[target]=true;
            else if(hail is null)_huntPresent[target]=null;
        }
        if(Find(pet)is{Id:3302}&&action.SkillId is 3657 or 3658 or 3659
            &&_huntWindow.TryGetValue(pet,out uint until)&&_round<=until
            &&Team(pet.Uin)!.Any(s=>s.Index!=pet.Index&&_hp.GetValueOrDefault(new(pet.Uin,(byte)s.Index))>0&&BloodRules.HasAwakenedTalent(s,57)))
            _huntPresent[target]=true;
        if(Find(pet)is{Id:3266}&&_catalog?.Skill(action.SkillId)is{DamageType:1 or 2,PowerValue:>0})
            _huntPresent[target]=null; // 浮影可能消费已有狩猎；不借另一观察器的整帧末状态反推本次前值。
        else if(action.SkillId is not(3656 or 3657 or 3658 or 3659)&&_catalog?.Skill(action.SkillId)?.Description?.Contains("狩猎",StringComparison.Ordinal)==true)
            _huntPresent[target]=null;
    }
}
