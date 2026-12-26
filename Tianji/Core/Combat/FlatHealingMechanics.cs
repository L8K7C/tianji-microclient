
namespace Tianji.Core.Combat;

/// <summary>补充定额减疗的只读观察；已存在的平波/引雪/湮沦仍由原观察器负责。</summary>
public sealed class FlatHealingMechanics(CombatModel model, BudMechanics buds)
{
    private readonly record struct Pet(uint Uin, byte Index);
    private sealed record Reduction(Pet Source, Pet Target, uint Skill, int Amount, uint End,
        bool NextHeal=false, bool BothLeave=false, bool Certain=true, bool ActionWindow=false, bool PreviewHidden=false,
        int? FinalPenPhase=null);
    internal Func<uint, byte, uint, uint, int?>? RemainingSegments { get; set; }
    private ContinuationCutoff? _cutoff;
    private readonly Dictionary<string,Reduction> _effects=new(StringComparer.Ordinal);
    private readonly Dictionary<uint,byte> _field=new();
    private readonly Dictionary<Pet,uint> _retired=new(),_water=new();
    private readonly Dictionary<Pet,int[]> _stages=new();
    private readonly RoundHealth<Pet> _health = new();
    private Dictionary<Pet, int> _hp => _health.Current;
    internal int? ObservedHp(uint uid, byte index) => _hp.TryGetValue(new(uid,index), out int hp) ? hp : null;
    private readonly HashSet<string> _heads=new(StringComparer.Ordinal);
    private readonly RoundStatReceipts _stats = new();
    private readonly HashSet<uint> _acted=new();
    private readonly HashSet<uint> _formalActors=new();
    private readonly HashSet<(Pet,uint,Pet)> _uses=new();
    private readonly HashSet<(Pet Source,Pet Target,byte SkillType)> _hammerPpPending=new();
    private readonly HashSet<Pet> _actionWindowsSettled=new();
    private readonly Dictionary<Pet, ContinuationEffectNotice> _penEndings = new();
    private readonly Dictionary<(Pet,Pet),int> _resets=new();
    private uint _round,_decision;
    private int _weather;
    private uint _weatherEnd;
    private CombatCatalog? _catalog;
    /// <summary>资源观察器先于目标标记发布；同帧可能新加定额时，不用减疗后的回复反推自身资源。</summary>
    internal static bool MayChangeBeforeHealing(CombatModel state,FightResult? frame,AttackResInfo healing)
    {
        if(frame is null)return false;
        var before=frame.Blocks.Select(b=>b.Value).OfType<AttackResInfo>().TakeWhile(a=>!ReferenceEquals(a,healing)).ToArray();
        foreach(var a in before)
        {
            if(a.DefenseId!=healing.OffenseId||a.DefenseIndex!=healing.OffenseIndex||!Execution(a)||a.SkillType is not (1 or 5))continue;
            if(a.SkillId==3351)return true; // 威力miss不取消刻笔减疗。
            if(a.IsMiss)continue;
            if(a.SkillId is 3496 or 3630 or 3732 or 3755 or 3949 or 3404)return true;
            var source=a.OffenseId==state.MyUin?BattleState.Find(state.MySpirits,a.OffenseIndex)
                :a.OffenseId==state.RivalUin?BattleState.Find(state.RivalSpirits,a.OffenseIndex):null;
            if(source is null)continue;
            if((BloodRules.HasAwakenedTalent(source,99)||BloodRules.HasAwakenedTalent(source,100))
                &&(state.IsPowerSkill?.Invoke(a.SkillId)??true))return true;
            bool water=source.SkillIds.Contains((ushort)3931)||source.Guards.Any(g=>g.SkillId==3931&&g.Active)
                ||before.Any(p=>p.OffenseId==a.OffenseId&&p.OffenseIndex==a.OffenseIndex&&p.SkillId==3931&&!p.IsMiss&&Execution(p));
            if(water&&a.AttackAffects.Any(f=>f.Id==healing.OffenseId&&f.Index==healing.OffenseIndex&&RealHp(f)&&f.HpVar.HpV<0&&f.RestrainType is 2 or 3))return true;
        }
        return false;
    }
    private bool Known(uint u)=>u!=0&&(u==model.MyUin||u==model.RivalUin);
    private SpiritState? Find(Pet p)=>!Known(p.Uin)?null:BattleState.Find(p.Uin==model.MyUin?model.MySpirits:model.RivalSpirits,p.Index);
    private bool Retired(Pet p)=>_retired.GetValueOrDefault(p)>=_round&&_retired.ContainsKey(p)&&_field.GetValueOrDefault(p.Uin)!=p.Index;
    private static bool RealHp(AttackAffect a)=>a.HasHpReceipt();
    private static bool Execution(AttackResInfo a)=>a.IsMiss||a.AttackAffects.Any(af=>!af.IsPp||RealHp(af)||af.HasAllHp||af.BuffVars.Count>0||af.ProVars!=new SpiritProps(0,0,0,0,0,0,0,0));
    public void Reset()
    {
        ClearPublished();_effects.Clear();_field.Clear();_retired.Clear();_water.Clear();_stages.Clear();_health.Reset();
        _penEndings.Clear();
        _heads.Clear();_stats.BeginPacket(true);_acted.Clear();_formalActors.Clear();_uses.Clear();_hammerPpPending.Clear();_actionWindowsSettled.Clear();_resets.Clear();_round=_decision=0;_catalog=null;
    }
    public void Begin()
    {
        _field[model.MyUin]=(byte)model.MyActiveIndex;_field[model.RivalUin]=(byte)model.RivalActiveIndex;
        _weather=model.State.WeatherId;_weatherEnd=model.State.WeatherEndRound;
        Snapshot();
    }
    private void Snapshot()
    {
        foreach(var(uid,team)in new[]{(model.MyUin,model.MySpirits),(model.RivalUin,model.RivalSpirits)})
            foreach(var s in team){var p=new Pet(uid,(byte)s.Index);_hp[p]=s.Hp;_stages[p]=(int[])s.Stages.Clone();}
    }
    private void Enter(uint uid,byte index,bool explicitChange=false)
    {
        if(!Known(uid)||index is <1 or >6||Find(new(uid,index)) is not {Id:>0})return;
        byte old=_field.GetValueOrDefault(uid);if(old==index)return;var leaving=new Pet(uid,old);
        if(explicitChange){_retired[leaving]=Math.Max(_round,model.Round)+1;_retired.Remove(new(uid,index));}
        _water.Remove(leaving);
        _hammerPpPending.RemoveWhere(p=>p.Source==leaving||p.Target==leaving);
        foreach(var key in _effects.Keys.ToArray())
        {
            var e=_effects[key];if(e.Source!=leaving&&e.Target!=leaving)continue;
            if(e.BothLeave||e.ActionWindow&&e.Source==leaving)_effects.Remove(key);
            else _effects[key]=e with {Certain=false}; // 未注明退场存续的来源，不伪装成已确认。
        }
        _field[uid]=index;
    }
    public void OnReplace(ReplaceSpirit c){if(_field.Count==0)Begin();Enter(c.Id,c.NewIndex,true);Publish();}
    private void Give(Pet source,Pet target,uint skill,int amount,uint end=0,bool next=false,bool both=false,bool certain=true,bool action=false,
        int? finalPenPhase=null)
    {
        if(amount<=0||Find(target) is not {Id:>0}||_hp.GetValueOrDefault(target)<=0||Retired(target))return;
        string key=EffectKey(source,skill,target);
        _effects[key]=new(source,target,skill,amount,end,next,both,certain,action,FinalPenPhase:finalPenPhase);
    }
    private static string EffectKey(Pet source,uint skill,Pet target) =>
        $"flat-healing/{source.Uin}/{source.Index}/{skill}/{target.Uin}/{target.Index}";
    internal RecoverySource? ReadReduction(string key)
    {
        if (!_effects.TryGetValue(key, out var e) || !e.Certain) return null;
        uint now = Math.Max(_round, _decision);
        return new(e.Source.Uin, e.Source.Index, e.Skill, e.ActionWindow ? 1u : e.End > now ? e.End - now : null,
            flatDelta: -e.Amount, nextHeal: e.NextHeal ? true : null);
    }
    public bool BeginDecision(uint round){_decision=Math.Max(_decision,round);return Publish();}
    private bool Power(uint skill)=>_catalog?.Skill(skill) is {PowerValue:>0,DamageType:1 or 2};
    public void ObserveRound(FightResult result,CombatCatalog? cat,Action<string>? trace=null,
        Func<AttackResInfo,int,bool>? observedImplicit=null,Func<AttackResInfo,int,bool>? startsImplicit=null,
        Func<AttackResInfo,int,int?>? finalPenPhase=null)
    {
        if(result.Round<_round||result.Round<model.Round)return;
        if(_field.Count==0)Begin();_catalog=cat??_catalog;
        _health.BeginPacket(result.Round!=_round);
        _stats.BeginPacket(result.Round!=_round);
        if(result.Round!=_round)
        {
            _round=result.Round;_heads.Clear();_acted.Clear();_formalActors.Clear();_uses.Clear();_hammerPpPending.Clear();_actionWindowsSettled.Clear();_resets.Clear();Snapshot();
            _penEndings.Clear();
            _weather=model.State.WeatherId;_weatherEnd=model.State.WeatherEndRound;
        }
        _cutoff = result.ReportCutoff;
        int attackOrder=0;
        foreach(var block in result.Blocks)
        {
            if(block.Value is BuffAffect buff){HpBuff(buff);continue;}
            if(block.Value is not AttackResInfo a)continue;
            attackOrder++;
            if(!Known(a.OffenseId))continue;
            var source=new Pet(a.OffenseId,a.OffenseIndex);var target=new Pet(a.DefenseId,a.DefenseIndex);
            if(Retired(source) && !a.IsReturningSlot(_retired.GetValueOrDefault(source), _round))continue;
            bool executed=Execution(a)||observedImplicit?.Invoke(a,attackOrder)==true;
            string head=$"{source}/{a.SkillType}/{a.SkillId}/{target}";
            bool formal=a.SkillType is >=1 and <=4&&!CombatModel.IsPpOnlySupplement(a);
            if(formal&&_heads.Add(head))
            {
                if(!Retired(target))Enter(target.Uin,target.Index);
                if(a.SkillType==2&&a.SkillId is >=1 and <=6)Enter(source.Uin,(byte)a.SkillId,true);
                else Enter(source.Uin,source.Index);
            }
            bool first=!_acted.Contains(target.Uin);
            bool action=formal||executed&&a.SkillType==5&&a.SkillId is 3351 or 2436 or 3496;
            if(action)
                foreach(var key in _effects.Where(x=>x.Value.Skill==3351&&x.Value.Target==source
                    &&x.Value.End<=_round&&!_acted.Contains(x.Value.Source.Uin)).Select(x=>x.Key).ToArray())
                    _effects[key]=_effects[key] with {PreviewHidden=true};
            bool newImplicitPeriod=a.SkillId==3351&&startsImplicit?.Invoke(a,attackOrder)==true;
            if(action&&(_actionWindowsSettled.Add(source)||formal&&!_formalActors.Contains(source.Uin)&&(a.SkillId!=3351||newImplicitPeriod)))
                foreach(var key in _effects.Where(x=>x.Value.ActionWindow&&x.Value.Source==source).Select(x=>x.Key).ToArray())
                {
                    var prior = _effects[key];
                    if (prior is { Certain: true, FinalPenPhase: int phase } && prior.End == _round
                        && a.SkillType is 1 or 3 && (executed || a.SkillType == 3)
                        && _field.GetValueOrDefault(prior.Target.Uin) == prior.Target.Index
                        && _hp.GetValueOrDefault(source) > 0 && _hp.GetValueOrDefault(prior.Target) > 0)
                        _penEndings[source] = new(_round, attackOrder, source.Uin, source.Index, prior.Skill, phase, IsExpiry: true);
                    _effects.Remove(key);
                }
            // 同轮后到的旧刻笔仍是续段，前一段尚未收尾。
            if (a.SkillId == 3351 && observedImplicit?.Invoke(a, attackOrder) == true && !newImplicitPeriod)
                _penEndings.Remove(source);
            bool primary=formal&&_formalActors.Add(source.Uin)&&a.SkillType==1;
            if(formal)_acted.Add(source.Uin);
            if(executed&&a.SkillType==5&&a.SkillId is 3351 or 2436 or 3496)_acted.Add(source.Uin);
            bool sourceOnField=_field.GetValueOrDefault(source.Uin)==source.Index;
            if(!sourceOnField||Retired(target)&&a.SkillType!=2)continue;
            // 嘶风先倒置负面（再加1），按理论可减半等级计算；不能读取回包中已经减半的值。
            int windReduction=0;
            if(a.SkillId==3404&&first&&_stages.TryGetValue(source,out var windStages))
            {
                int BeforeHalf(int n)=>n<0?Math.Min(6,1-n):n;
                windReduction=Math.Min(90,30*Math.Max(BeforeHalf(windStages[0])/2,BeforeHalf(windStages[2])/2));
            }
            if(primary&&Power(a.SkillId)&&Find(source) is {} caster
                &&(BloodRules.HasAwakenedTalent(caster,99)||BloodRules.HasAwakenedTalent(caster,100))
                &&buds.Of(target.Uin==model.MyUin,target.Index).Harvested)
                Give(source,target,3490,50,both:true);
            if(executed&&a.SkillType is 1 or 5&&(_uses.Add((source,a.SkillId,target))||primary&&newImplicitPeriod))
            {
                // 刻笔效果必中；威力miss不取消40点减疗；空type5须由规则层确认有效周期。
                if(a.SkillId==3351&&first)Give(source,target,3351,40,_round+1,action:true,
                    finalPenPhase:finalPenPhase?.Invoke(a,attackOrder));
                if(!a.IsMiss)
                {
                    if(a.SkillId==3931&&primary)_water[source]=_round+6;
                    if(a.SkillId==3630&&_weatherEnd>_round&&(_catalog?.Weather(_weather)?.Tooltip??"").Split('：')[0].EndsWith("环境",StringComparison.Ordinal))
                        Give(source,target,3630,40,_weatherEnd);
                    if(a.SkillId==3949)
                    {
                        int? pp=AfterPp(source,a);
                        if(pp is null||pp.Value<6)Give(source,target,3949,80,next:true,certain:pp.HasValue);
                        if(pp is null&&_effects.ContainsKey(EffectKey(source,3949,target)))_hammerPpPending.Add((source,target,a.SkillType));
                    }
                    // 鸣音值并无协议独立字段：没有可归属的消费读数时仅发布条件候选，绝不当作已证80消费。
                    if(a.SkillId==3755)Give(source,target,3755,80,_round+1,certain:false);
                }
            }
            // 同轮PP补帧可明确原候选；只更新仍存在的标记，回复已经消费的效果不会重挂。
            if(a.SkillId==3949&&!a.IsMiss&&_hammerPpPending.Contains((source,target,a.SkillType))
                &&AfterPp(source,a) is {} hammerPp)
            {
                _hammerPpPending.Remove((source,target,a.SkillType));
                string key=EffectKey(source,3949,target);
                if(_effects.TryGetValue(key,out var candidate))
                {
                    if(hammerPp<6)_effects[key]=candidate with {Certain=true};
                    else _effects.Remove(key);
                }
            }
            foreach(var af in a.AttackAffects)
            {
                bool freshStages = _stats.Take(a,af);
                var p=new Pet(af.Id,af.Index);
                if(freshStages&&!a.IsMiss&&p==target&&_stages.TryGetValue(p,out var old)&&a.SkillId==3732)
                {
                    int n=(old[0]>0&&old[0]+af.ProVars.Pa<=0?old[0]:0)+(old[2]>0&&old[2]+af.ProVars.Ma<=0?old[2]:0);
                    if(n>0){int total=_resets.GetValueOrDefault((source,target))+n;_resets[(source,target)]=total;Give(source,target,3732,Math.Min(90,total*30),_round+1+(uint)total);}
                }
                if(_health.TakeHit(a,p,af))
                {
                    if(af.HpVar.HpV>0)ConsumeHeal(p);
                    if(!a.IsMiss&&p==target&&af.HpVar.HpV<0)
                    {
                        if(_water.GetValueOrDefault(source)>_round&&af.RestrainType is 2 or 3)Give(source,target,3931,100,next:true);
                        if(windReduction>0)Give(source,target,3404,windReduction,_round+1);
                    }
                    SetHp(p,af.HpVar.HpLeft,af);
                }
                if(freshStages&&_stages.TryGetValue(p,out var props))
                    BattleStateReceipts.ApplyStages(props, af.ProVars);
                if(_health.TakeTeam(a,af))for(int i=0;i<6;i++)SetHp(new(af.Id,(byte)(i+1)),af.AllSpiritsHp[i],af,team:true);
            }
            if(a.Weather!=0){_weather=a.Weather;_weatherEnd=_round+a.SkillBgFlag;}
        }
        foreach(var key in _effects.Where(x=>x.Value.ActionWindow&&_hp.GetValueOrDefault(x.Value.Source)<=0).Select(x=>x.Key).ToArray())_effects.Remove(key);
        Publish();trace?.Invoke($"flat-healing round={_round} effects={_effects.Count}");
    }
    internal IEnumerable<ContinuationEffectNotice> PenEndings(FightResult frame) =>
        frame.Round == _round && frame.CombatResInfo is { Finished: 0 } ? _penEndings.Values : [];
    private int? AfterPp(Pet p,AttackResInfo a)
    {
        var sp=Find(p);if(sp is null)return null;
        int slot=Array.IndexOf(sp.SkillIds,(ushort)a.SkillId);if(slot<0)return null;
        var pp=a.AttackAffects.LastOrDefault(af=>af.Id==p.Uin&&af.Index==p.Index&&af.IsPp)?.PpVar;
        // 只读本次结算后的快照；出招前的6不能当成出招后的6。
        // 未建立可信PP时，全零包可能是NPC占位；正数快照可以建立本次读数。
        return pp is {Length:>=4}&&(sp.PpKnown||pp.Any(n=>n>0))?pp[slot]:null;
    }
    private void ConsumeHeal(Pet p){foreach(var key in _effects.Where(x=>x.Value.Target==p&&x.Value.NextHeal).Select(x=>x.Key).ToArray())_effects.Remove(key);}
    private void SetHp(Pet p,int hp, object receipt, bool team = false)
    {
        if (hp == 0 && _cutoff?.Recovered(receipt, p.Index, team) == true) return;
        _hp[p]=hp;
        if(hp==0)
        {
            _water.Remove(p);
            foreach(var key in _effects.Where(x=>x.Value.Target==p||x.Value.Source==p&&x.Value.BothLeave).Select(x=>x.Key).ToArray())_effects.Remove(key);
        }
    }
    private void HpBuff(BuffAffect b)
    {
        var p=new Pet(b.Id,b.Index);
        if(_health.TakeBuff(p,b))
        {if(b.HpVar.HpV>0)ConsumeHeal(p);SetHp(p,b.HpVar.HpLeft,b);}
        if(b.Other is {} other)HpBuff(other);
    }
    private void ClearPublished()
    {
        foreach(var s in model.MySpirits.Concat(model.RivalSpirits))
            foreach(var key in s.TalentDisplayMarks.Keys.Where(k=>k.StartsWith("flat-healing/",StringComparison.Ordinal)).ToArray())s.TalentDisplayMarks.Remove(key);
    }
    private bool Publish()
    {
        uint now=Math.Max(_round,_decision);
        foreach(var key in _effects.Where(x=>!x.Value.ActionWindow&&x.Value.End>0&&x.Value.End<=now).Select(x=>x.Key).ToArray())_effects.Remove(key);
        string before=string.Join('|',model.MySpirits.Concat(model.RivalSpirits).SelectMany(s=>s.TalentDisplayMarks.Where(x=>x.Key.StartsWith("flat-healing/",StringComparison.Ordinal))).Select(x=>x.Value.ToString()));
        ClearPublished();
        foreach(var(key,e)in _effects)
        {
            var sp=Find(e.Target);if(sp is null)continue;
            string duration=e.ActionWindow?"持续1回合；至施放方下次实际行动结算，先手续段续上":e.NextHeal?"下一次回复":e.BothLeave?"任一方换下失效":$"剩余{e.End-now}回合";
            string name=e.Skill==3490?"生息/采撷·已采花":_catalog?.Skill(e.Skill)?.Name??e.Skill.ToString();
            string tip=$"定额减疗：回复精力减少{e.Amount}点\n{duration}\n来源：{name}"+(e.Certain?"":"\n条件或退场存续未确认，保留候选。");
            sp.TalentDisplayMarks[key]=new("healing_down",tip,e.Certain?(e.ActionWindow?"1":e.End>0?(e.End-now).ToString():e.NextHeal?"1":null):"?",HoverOnly:false,
                Summary:$"回复-{e.Amount}点·{(e.Certain?e.ActionWindow?"1回合":duration:"?")}")
                {FlatHealingReduction=true,HealingSourceUin=e.Source.Uin,HealingSourceIndex=e.Source.Index,
                    HealingExpiresAfterSourceAction=e.ActionWindow?e.End:0,
                    HealingPreviewHidden=e.PreviewHidden,HealingPreviewName=e.Skill==3351?"刻笔鸣弦":null,
                    HealingPreviewCount=e.Skill==3351?(RemainingSegments?.Invoke(e.Source.Uin,e.Source.Index,e.Skill,e.End-1) is {} left?(left+1).ToString():"?"):null};
        }
        string after=string.Join('|',model.MySpirits.Concat(model.RivalSpirits).SelectMany(s=>s.TalentDisplayMarks.Where(x=>x.Key.StartsWith("flat-healing/",StringComparison.Ordinal))).Select(x=>x.Value.ToString()));
        return before!=after;
    }
}
