using System.Text.Json;

namespace Tianji.Core.Combat;

/// <summary>携带被动、一次施放永久免疫与丰稔的下一登场队友。只维护展示状态。</summary>
public sealed class GuardLifecycleMechanics(CombatModel model)
{
    // 本地来源命名空间；与主动2436的一回合窗口分离，不对应任何可发送技能ID。
    public const uint EarthEntrySource=0x80000000u|2436u;
    public const uint SoulPassiveSource=0x80000000u|3993u;
    public const uint BarrierEntrySource=0x80010000u|126u;
    private readonly record struct Pet(uint Uin, byte Index);
    private sealed record Permanent(uint Skill, string Scope);
    private sealed record Entry(byte From, byte To, uint Round, int? Count);
    private sealed record Grant(uint Source, uint AppliedRound, int Turns=1);
    private sealed record Window(uint First,uint Last);
    private sealed record BarrierEntry(uint Last, bool TimingUnknown);
    private readonly Dictionary<Pet, Permanent> _permanent = new();
    private readonly Dictionary<Pet, int?> _celebrations = new();
    private readonly Dictionary<uint, Pet> _pending = new();
    private readonly Dictionary<Pet, Grant> _grants = new();
    private readonly Dictionary<uint, Entry> _entries = new();
    private readonly Dictionary<uint, byte> _field = new();
    private readonly Dictionary<Pet, int> _hp = new();
    private readonly Dictionary<Pet,byte[]> _serverPps = new();
    private readonly Dictionary<Pet,int?> _shadeBefore = new();
    private readonly Dictionary<Pet,uint> _uncertainPermanent = new();
    private readonly Dictionary<(Pet Pet,uint Skill),Window> _windows = new();
    private readonly HashSet<Pet> _swordUsed = new(),_swordKnown = new();
    private readonly HashSet<Pet> _earthEntryProtection = new();
    private readonly HashSet<Pet> _soulPassives = new();
    private readonly Dictionary<Pet,BarrierEntry> _barrierEntries = new();
    private readonly HashSet<uint> _actors = new();
    private readonly HashSet<string> _seen = new(StringComparer.Ordinal);
    private uint _round, _decision;
    private bool _complete;
    private int _weather;
    public Func<uint,int,uint,bool>? ConfirmedPrimary { get; set; }
    public Func<uint,int,uint,bool>? ConfirmedPrimaryAttempt { get; set; }
    public Func<uint,bool?>? FirstActor { get; set; }

    private List<SpiritState>? Team(uint uid) => uid == model.MyUin ? model.MySpirits : uid == model.RivalUin ? model.RivalSpirits : null;
    private SpiritState? Find(Pet pet) => Team(pet.Uin) is { } team ? BattleState.Find(team, pet.Index) : null;
    private IEnumerable<(Pet Pet, SpiritState Spirit)> Pets()
    {
        foreach(var sp in model.MySpirits)yield return(new(model.MyUin,(byte)sp.Index),sp);
        foreach(var sp in model.RivalSpirits)yield return(new(model.RivalUin,(byte)sp.Index),sp);
    }
    private static string? Passive(uint skill) => skill switch
    {
        1406 or 1419 or 2134 or 2557 or 3001 => "AllAbnormal", 2061 or 2416 or 3309 => "ControlOnly", 1914 => "ControlExceptConfusion", _ => null,
    };
    private static bool ActivePermanent(uint skill) => skill is 1760 or 1894 or 2039 or 2070 or 2217 or 2331;
    private static bool Execution(AttackResInfo a) => a.IsMiss || a.SuperformType != 0 || a.AttackAffects.Any(f =>
        f.HasHpReceipt() || f.BuffVars.Count > 0 || f.ImmunityVars.Count > 0
        || f.ProVars is not {Pa:0,Pd:0,Ma:0,Md:0,Ve:0,Sp:0,Dp:0,Crit:0});
    public void Reset()
    {
        foreach(var pet in _soulPassives)Find(pet)?.RemoveGuard(SoulPassiveSource);
        foreach(var pet in _barrierEntries.Keys)Find(pet)?.RemoveGuard(BarrierEntrySource);
        _soulPassives.Clear();_barrierEntries.Clear();
        foreach(var pet in _earthEntryProtection)Find(pet)?.RemoveGuard(EarthEntrySource);
        _earthEntryProtection.Clear();
        _permanent.Clear();_celebrations.Clear();_pending.Clear();_grants.Clear();_entries.Clear();_field.Clear();_hp.Clear();_actors.Clear();_seen.Clear();
        _serverPps.Clear();_shadeBefore.Clear();_uncertainPermanent.Clear();_windows.Clear();_swordUsed.Clear();_swordKnown.Clear();
        _round=_decision=0;_complete=model.Round==0&&model.StartedAt!=default;
        _weather=model.State.WeatherId;
        _field[model.MyUin]=(byte)model.MyActiveIndex;_field[model.RivalUin]=(byte)model.RivalActiveIndex;
        foreach(var(pet,sp)in Pets())
        {
            _hp[pet]=sp.Hp;
            if(_complete)_swordKnown.Add(pet);
            if(model.Round==0&&sp.PpKnown)_serverPps[pet]=(byte[])sp.Pps.Clone();
            if(sp.SkillIds.Contains((ushort)3774))_celebrations[pet]=_complete?0:null;
            if(sp.SkillIds.Contains((ushort)3993))_soulPassives.Add(pet);
            foreach(uint skill in sp.SkillIds)
                if(Passive(skill)is{} scope && (!_permanent.TryGetValue(pet,out var old)||scope=="AllAbnormal"))_permanent[pet]=new(skill,scope);
            UpdateBerserk(pet);
        }
        // 完整首发也是一次上场；中途接入不能借当前低血量倒推入场时低于半血。
        if(_complete)foreach(var uid in new[]{model.MyUin,model.RivalUin})
            RecordBarrier(new(uid,_field.GetValueOrDefault(uid)),1,false);
    }
    public void OnReplace(ReplaceSpirit change)
    {
        var entering=new Pet(change.Id,change.NewIndex);
        if(Find(entering)is{} sp)_hp[entering]=sp.Hp;
        bool deathReplacement=Find(new(change.Id,change.OldIndex)) is {Died:true};
        Switch(change.Id,change.OldIndex,change.NewIndex,Math.Max(_round,model.Round),explicitChange:true,
            barrierRound:Math.Max(1,model.Round+1),barrierTimingUnknown:deathReplacement);
    }
    private void RecordBarrier(Pet pet,uint round,bool timingUnknown)
    {
        if(Find(pet)is not{} sp||!BloodRules.HasAwakenedTalent(sp,126)||sp.MaxHp==0
            ||!_hp.TryGetValue(pet,out int hp)||hp<=0||2*hp>=sp.MaxHp)return;
        _barrierEntries[pet]=new(round,timingUnknown);
    }
    private void Switch(uint uid,byte oldIndex,byte next,uint round,bool explicitChange=false,
        uint? barrierRound=null,bool barrierTimingUnknown=false)
    {
        if(oldIndex==next||Find(new(uid,next))is not {Id:>0})return;
        if(_field.GetValueOrDefault(uid)==next)
        {
            // 只有后续正式换宠动作能把补位候选定位到本轮；重复通知不刷新。
            var same=new Pet(uid,next);
            if(!explicitChange&&_barrierEntries.TryGetValue(same,out var pending)&&pending.TimingUnknown)
                _barrierEntries[same]=new(round,false);
            return;
        }
        if(!explicitChange&&_field.GetValueOrDefault(uid)!=oldIndex&&_entries.TryGetValue(uid,out var known)
            &&known.To==_field.GetValueOrDefault(uid)&&known.Round+1>=round)return;
        var leaving=new Pet(uid,oldIndex);var entering=new Pet(uid,next);
        _barrierEntries.Remove(leaving);Find(leaving)?.RemoveGuard(BarrierEntrySource);
        _entries[uid]=new(oldIndex,next,round,_celebrations.TryGetValue(leaving,out var prior)?prior:_complete?0:null);
        _celebrations[leaving]=0;_field[uid]=next;
        RecordBarrier(entering,barrierRound??round,barrierTimingUnknown);
        // 入场当时冻结已知PP。未知不是0，随后被删至2也不能倒补入场触发。
        if(Find(entering)is{} earth&&BloodRules.HasAwakenedTalent(earth,24)
            &&earth.SkillIds.Contains((ushort)2436)&&earth.SkillIds.Contains((ushort)2433)
            &&Pp(entering,2433)is <=2)_earthEntryProtection.Add(entering);
        _swordKnown.Add(entering);_swordUsed.Remove(entering);
        foreach(var key in _windows.Keys.Where(k=>k.Pet==leaving).ToArray())_windows.Remove(key);
        _grants.Remove(leaving);
        if(_pending.TryGetValue(uid,out var source)&&source.Index!=next)
        { _grants[entering]=new(3774,round);_pending.Remove(uid); }
    }
    public void ObserveRound(FightResult result,CombatCatalog? cat,Action<string>? trace=null)
    {
        if(result.Round<_round||result.Round<model.Round)return;
        if(result.Round!=_round)
        {
            if(result.Round>_round+1)
            {
                foreach(var pet in _earthEntryProtection)Find(pet)?.RemoveGuard(EarthEntrySource);
                _earthEntryProtection.Clear(); // 漏轮期间可能主动解除，不能保留确定的永久提示。
                _complete=false;foreach(var pet in _celebrations.Keys.ToArray())_celebrations[pet]=null;_pending.Clear();_swordKnown.Clear();_serverPps.Clear();
                foreach(var pet in _permanent.Where(p=>p.Value.Skill==2682).Select(p=>p.Key).ToArray())
                {
                    _permanent.Remove(pet);_uncertainPermanent[pet]=2682;
                    if(Find(pet)is{} sp){var guard=sp.GuardFor(2682);guard.Permanent=false;guard.CountdownUnknown=true;}
                }
            }
            _round=result.Round;_actors.Clear();_seen.Clear();
            _shadeBefore.Clear();_weather=model.State.WeatherId;
            foreach(var(pet,sp)in Pets())_hp[pet]=sp.Hp;
        }
        foreach(var block in result.Blocks)
        {
            if(block.Value is BuffAffect buff)
            {ObserveHp(buff);if(buff.Other is{} other)ObserveHp(other);continue;}
            if(block.Value is not AttackResInfo a||Team(a.OffenseId)is null||!_seen.Add(JsonSerializer.Serialize(a)))continue;
            var pet=new Pet(a.OffenseId,a.OffenseIndex);
            if(a.SkillType==1&&a.SkillId is 2434 or 2435 or 2437&&Execution(a)&&!CombatModel.IsPpOnlySupplement(a)
                &&_field.GetValueOrDefault(pet.Uin)==pet.Index&&_hp.GetValueOrDefault(pet)>0
                &&ConfirmedPrimaryAttempt?.Invoke(pet.Uin,pet.Index,a.SkillId)==true)
            {
                _earthEntryProtection.Remove(pet);Find(pet)?.RemoveGuard(EarthEntrySource);
            }
            // 举棋的六回合是免负面/记录伤害窗口，七控是携带被动；两者不能合成全异常六回合。
            if (a.SkillId == 3309 && (!_permanent.TryGetValue(pet,out var carried) || carried.Scope != "AllAbnormal"))
                _permanent[pet] = new(3309,"ControlOnly");
            int queenSlot = Find(pet) is { } queenPet ? Array.IndexOf(queenPet.SkillIds,(ushort)3309) : -1;
            bool queenSpent = Pp(pet,3309) is { } queenBefore && queenSlot >= 0
                && a.AttackAffects.Any(f => f.Id == pet.Uin && f.Index == pet.Index && f.IsPp
                    && f.PpVar.Length > queenSlot && f.PpVar[queenSlot] < queenBefore);
            bool queenOpening = a.AttackAffects.Any(f => f.Id == pet.Uin && f.Index == pet.Index
                && f.ProVars.Pd > 0) && a.AttackAffects.Any(f => f.Id == pet.Uin && f.Index == pet.Index && f.ProVars.Md > 0);
            bool queenUse = a.SkillId == 3309 && a.SkillType == 1 && !a.IsMiss && (queenSpent || queenOpening)
                && _field.GetValueOrDefault(pet.Uin) == pet.Index && !_actors.Contains(pet.Uin);
            // 末轮回血（包括type1头）不是再次主动使用；必须有扣PP或首段双防提升证据。
            if (queenUse) _windows[(pet,3309)] = new(_round,_round+5);
            if(a.SkillType==1&&a.SkillId==2373&&!_shadeBefore.ContainsKey(pet)
                &&ConfirmedPrimary?.Invoke(pet.Uin,pet.Index,2373)==true)_shadeBefore[pet]=Pp(pet,2373);
            bool departed=_field.TryGetValue(pet.Uin,out byte current)&&current!=pet.Index;
            bool lateEntry=_entries.TryGetValue(pet.Uin,out var entry)&&entry.From==pet.Index&&entry.Round+1>=_round;
            if(a.SkillType==1&&(a.SkillId!=3309||queenUse)&&Execution(a)&&(!a.IsMiss||ReviewedGuardRules.DespiteMiss(a.SkillId))&&(!departed||lateEntry)&&_actors.Add(pet.Uin))
            {
                if(ActivePermanent(a.SkillId))_permanent[pet]=new(a.SkillId,"AllAbnormal");
                if(a.SkillId==3887&&ConfirmedPrimary?.Invoke(pet.Uin,pet.Index,3887)==true&&AllBenchDead(pet)==true)_permanent[pet]=new(3887,"AllAbnormal");
                if(ConfirmedPrimary?.Invoke(pet.Uin,pet.Index,a.SkillId)==true)
                {
                    if(a.SkillId==2373)
                    {_uncertainPermanent[pet]=2373;}
                    if(a.SkillId is 3227 or 3424)
                        _windows[(pet,a.SkillId)]=new(_round,_round+(a.SkillId==3227?3u:4u));
                    if(a.SkillId==2683)
                        _windows[(pet,a.SkillId)]=new(_round,_round+2);
                    if(a.SkillId==3732)
                    {
                        if(_swordKnown.Contains(pet)&&!_swordUsed.Contains(pet)&&Find(pet)is{} sword&&BloodRules.HasAwakenedTalent(sword,111))
                            _windows[(pet,3732)]=new(_round,_round+3);
                        _swordUsed.Add(pet);
                    }
                }
                if(a.SkillId==3774)
                {
                    int? prior=departed&&lateEntry?entry!.Count:_celebrations.TryGetValue(pet,out var count)?count:_complete?0:null;
                    int? next=prior+1;
                    if(!departed)_celebrations[pet]=next;
                    if(next>=2)
                    {
                        if(departed&&lateEntry&&entry!.To!=pet.Index)_grants[new(pet.Uin,entry.To)]=new(3774,_round);
                        else _pending[pet.Uin]=pet;
                    }
                }
            }
            if(a.SkillType==2&&a.SkillId is >=1 and <=6)
            {_actors.Add(pet.Uin);Switch(a.OffenseId,_field.GetValueOrDefault(a.OffenseId,a.OffenseIndex),(byte)a.SkillId,_round);}
            if(a.SkillType is 1 or 5&&Execution(a)&&(!a.IsMiss||ReviewedGuardRules.DespiteMiss(a.SkillId))&&!departed)
            {
                if(a.SkillId is 3424 or 3732 or 2683 && _windows.TryGetValue((pet,a.SkillId),out var musical)
                    && _round<=musical.Last && (a.SkillId!=3732||_round>musical.First) && FirstActor?.Invoke(pet.Uin)==true)
                    _grants[pet]=new(a.SkillId,_round);
                if(a.SkillId==3227&&_windows.TryGetValue((pet,3227),out var dream)&&_round==dream.Last)
                {
                    bool success=_weather!=7&&a.Weather==7&&a.SkillBgFlag==6;
                    if(success)_grants[pet]=new(3227,_round,2);
                }
            }
            foreach(var f in a.AttackAffects)
            {
                if(f.HasHpReceipt())_hp[new(f.Id,f.Index)]=f.HpVar.HpLeft;
                if(f.HasAllHp)for(byte i=1;i<=f.AllSpiritsHp.Count&&i<=6;i++)_hp[new(f.Id,i)]=f.AllSpiritsHp[i-1];
                if(f.IsPp&&f.PpVar.Length>=4&&Find(new(f.Id,f.Index))is not null)
                {_serverPps[new(f.Id,f.Index)]=(byte[])f.PpVar.Clone();UpdateBerserk(new(f.Id,f.Index));}
            }
            if(a.SkillId==2373&&_shadeBefore.TryGetValue(pet,out int? before)&&ConfirmedPrimary?.Invoke(pet.Uin,pet.Index,2373)==true)
            {
                int? after=Pp(pet,2373);
                bool hasPost=a.AttackAffects.Any(f=>f.Id==pet.Uin&&f.Index==pet.Index&&f.IsPp&&f.PpVar.Length>=4);
                if(hasPost&&after>0)_uncertainPermanent.Remove(pet);
                if(hasPost&&before>1&&after==0)
                {_permanent[pet]=new(2373,"AllAbnormal");_uncertainPermanent.Remove(pet);}
            }
            if(a.Weather!=0)_weather=a.Weather;
        }
        if(result.CombatResInfo is {Finished: not 0})
        {
            foreach(var pet in _barrierEntries.Keys)Find(pet)?.RemoveGuard(BarrierEntrySource);
            _barrierEntries.Clear();
        }
    }
    private void ObserveHp(BuffAffect b)
    {if(b.HasHpReceipt())_hp[new(b.Id,b.Index)]=b.HpVar.HpLeft;}
    private int? Pp(Pet pet,uint skill)
    {
        if(Find(pet)is not{} sp||!_serverPps.TryGetValue(pet,out var pp))return null;
        int slot=Array.FindIndex(sp.SkillIds,id=>id==skill);
        return slot>=0&&slot<pp.Length?pp[slot]:null;
    }
    private void UpdateBerserk(Pet pet)
    {
        int? pp=Pp(pet,2682);
        if(pp.HasValue&&_uncertainPermanent.GetValueOrDefault(pet)==2682)
        {
            _uncertainPermanent.Remove(pet);
            if(pp>0&&Find(pet)is{} uncertain&&uncertain.GuardFor(2682) is {CountdownUnknown:true} guard)
            {guard.MinimumTurns=0;guard.MaximumTurns=6;guard.LastSettledRound=_round;}
        }
        if(pp==0)_permanent[pet]=new(2682,"AllAbnormal");
        else if(pp>0&&_permanent.TryGetValue(pet,out var old)&&old.Skill==2682)
        {_permanent.Remove(pet);if(Find(pet)is{} sp&&sp.GuardFor(2682).Permanent)sp.RemoveGuard(2682);}
    }
    private bool? AllBenchDead(Pet pet)
    {
        var team=Team(pet.Uin);
        if(!_complete||team is null||team.Count==0||team.Any(s=>s.Id==0||s.MaxHp==0))return null;
        return team.Where(s=>s.Index!=pet.Index).All(s=>_hp.TryGetValue(new(pet.Uin,(byte)s.Index),out int hp)&&hp==0);
    }
    public bool BeginDecision(uint round)
    {
        if (round <= Math.Max(_round,_decision)) return false;
        _decision = round;
        bool barrierChanged=PublishBarrier();
        return PublishQueen()||barrierChanged;
    }
    private bool PublishBarrier()
    {
        bool changed=false;uint now=Math.Max(_round,_decision);
        foreach(var (pet,entry) in _barrierEntries.ToArray())
        {
            var sp=Find(pet);
            if(sp is null||sp.Died||_field.GetValueOrDefault(pet.Uin)!=pet.Index||now>entry.Last)
            {_barrierEntries.Remove(pet);sp?.RemoveGuard(BarrierEntrySource);changed=true;continue;}
            var guard=sp.GuardFor(BarrierEntrySource);
            changed|=guard.Turns!=(entry.TimingUnknown?0:1)||guard.CountdownUnknown!=entry.TimingUnknown;
            guard.SkillId=BarrierEntrySource;guard.Skill="屏障·入场保护";guard.Scope="AllAbnormal";
            guard.Permanent=false;guard.CountdownUnknown=entry.TimingUnknown;guard.Turns=entry.TimingUnknown?0:1;
            guard.MinimumTurns=0;guard.MaximumTurns=entry.TimingUnknown?1:0;
            guard.LastSettledRound=entry.Last;guard.Source=GuardSource.Inferred;
            sp.ProjectGuard();
        }
        return changed;
    }
    private bool PublishQueen()
    {
        bool changed = false;
        uint now = Math.Max(_round,_decision);
        foreach (var (pet,sp) in Pets())
        {
            var previous = sp.TalentDisplayMarks.GetValueOrDefault("guard/queen-window");
            sp.TalentDisplayMarks.Remove("guard/queen-window");
            if (!sp.Died && _windows.TryGetValue((pet,3309),out var queen) && now <= queen.Last)
            {
                int left = (int)(queen.Last - now + 1);
                sp.TalentDisplayMarks["guard/queen-window"] = new("guard_permanent",
                    $"举棋若定：免疫负面及记录伤害剩{left}回合。\n末回合回复全体存活宠物累计所受伤害的35%；重新主动使用重置记录。\n携带时七种控制异常免疫独立生效。",
                    HoverOnly:true, Summary: $"举棋 {left}回合" + (left == 1 ? " · 末轮抬血" : ""));
            }
            changed |= previous != sp.TalentDisplayMarks.GetValueOrDefault("guard/queen-window");
        }
        return changed;
    }
    public void Apply(CombatCatalog? cat)
    {
        PublishQueen();
        PublishBarrier();
        // 携带免疫与主动五回合全异常免疫使用不同来源，不能互相顶掉时长或范围。
        foreach(var pet in _soulPassives)
        {
            if(Find(pet)is not{} sp)continue;
            var passive=sp.GuardFor(SoulPassiveSource);
            passive.SkillId=SoulPassiveSource;passive.Skill="招魂引魄·携带";passive.Scope="ConfusionAndCurse";
            passive.Permanent=true;passive.Turns=0;passive.CountdownUnknown=false;
            passive.MinimumTurns=passive.MaximumTurns=0;passive.Source=GuardSource.Inferred;
        }
        foreach(var pet in _earthEntryProtection)
        {
            if(Find(pet)is not{} sp||sp.Died||_field.GetValueOrDefault(pet.Uin)!=pet.Index)continue;
            var entry=sp.GuardFor(EarthEntrySource);
            entry.SkillId=EarthEntrySource;entry.Skill="天动地坼·入场保护";entry.Scope="AllAbnormal";
            entry.Turns=0;entry.Permanent=true;entry.CountdownUnknown=false;entry.MinimumTurns=entry.MaximumTurns=0;
            entry.Source=GuardSource.Inferred;
        }
        foreach(var(pet,permanent)in _permanent)
        {
            var sp=Find(pet);if(sp is null)continue;
            // 携带被动独立保存，由投影选择覆盖范围；不删除另一技能的有限窗口。
            var guard=sp.GuardFor(permanent.Skill);
            guard.Turns=0;guard.Permanent=true;guard.CountdownUnknown=false;
            guard.MinimumTurns=guard.MaximumTurns=0;
            guard.SkillId=permanent.Skill;guard.Skill=cat?.Skill(permanent.Skill)?.Name??RuleBook.Skill(permanent.Skill)?.Name??"技能被动";
            guard.Source=GuardSource.Inferred;guard.Scope=permanent.Scope;
        }
        foreach(var(pet,grant)in _grants)
        {
            int remaining=grant.Turns-(int)(_round-grant.AppliedRound);
            var sp=Find(pet);if(sp is null||sp.Died||remaining<=0)continue;
            var guard=sp.GuardFor(grant.Source);
            if(guard.Permanent||guard.Turns>remaining)continue;
            guard.Turns=remaining;guard.Permanent=false;guard.CountdownUnknown=false;guard.SkillId=grant.Source;
            guard.MinimumTurns=guard.MaximumTurns=0;
            guard.Skill=cat?.Skill(grant.Source)?.Name??(grant.Source switch{3774=>"丰稔庆典",3227=>"疏云唤梦",3424=>"音域共鸣",3732=>"礼剑",_=>"条件防控"});
            guard.Scope="AllAbnormal";guard.Source=GuardSource.Inferred;
            guard.LastSettledRound=_round;
            // 条件授予免疫不是再次施放来源技能，不伪造该技能的结算第几轮。
        }
        foreach(var(pet,skill)in _uncertainPermanent)
            if(Find(pet)is{} sp&&!sp.Died&&!sp.GuardFor(skill).Permanent)
            {
                var guard=sp.GuardFor(skill);
                guard.Turns=0;guard.CountdownUnknown=true;guard.MinimumTurns=guard.MaximumTurns=0;
                guard.SkillId=skill;guard.Skill=cat?.Skill(skill)?.Name??(skill==2682?"乾明四至":"遮云蔽日");guard.Scope="AllAbnormal";guard.Source=GuardSource.Inferred;
            }
        foreach(var(_,sp)in Pets())sp.ProjectGuard();
    }
    internal int? Celebration(uint uid,byte index)=>_celebrations.GetValueOrDefault(new(uid,index));
}
