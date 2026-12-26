namespace Tianji.Core.Combat;

/// <summary>力释惊天自资源与蟠龙各自独立的持续周期。只观察展示，不写HP/PP或发送动作。</summary>
public sealed class PanlongMechanics(CombatModel model)
{
    public const string Key = "panlong/resource";
    private readonly record struct Pet(uint Uin, byte Index);
    private sealed class Layers { public int AttackMin, AttackMax, DefenseMin, DefenseMax; }
    private sealed record Cycle(Pet Source, byte Type, Pet Target, uint Skill, uint Start, int Length);
    public sealed record Readout(int AttackMin, int AttackMax, int DefenseMin, int DefenseMax,
        int AttackStageMin, int AttackStageMax)
    {
        public int NextPowerMin => Math.Min(80, 30 * AttackMin);
        public int NextPowerMax => Math.Min(80, 30 * AttackMax);
        public int DefenseRateMin => Math.Min(80, 30 * DefenseMin);
        public int DefenseRateMax => Math.Min(80, 30 * DefenseMax);
    }
    private readonly Dictionary<Pet, Layers> _layers = new();
    private readonly Dictionary<(Pet Source, uint Skill), Cycle> _cycles = new();
    private readonly Dictionary<uint, byte> _field = new();
    private readonly Dictionary<Pet, uint> _retired = new();
    private readonly Dictionary<Pet, int> _hp = new();
    private readonly Dictionary<Pet,int> _shields = new();
    private readonly Dictionary<Pet,byte[]> _pps = new();
    private readonly Dictionary<Pet,bool?> _seals = new();
    private readonly HashSet<Pet> _acted = new(), _formalActors = new();
    private readonly Dictionary<Pet, HashSet<byte>> _controls = new();
    private readonly HashSet<string> _deltas = new(StringComparer.Ordinal);
    private readonly Dictionary<(uint Uin, byte Old, byte Next), uint> _swaps = new();
    private readonly HashSet<(Pet, uint)> _reported = new();
    private readonly HashSet<(int, Pet, uint)> _expiry = new(), _confirmedExpiry = new();
    private readonly Dictionary<(int, Pet, uint), int> _phases = new();
    private readonly Dictionary<(Pet, uint), (int Min, int Max)> _beforePower = new();
    private readonly List<SkillCastEvent> _folded = new();
    private readonly List<SkillCastEvent> _pending = new();
    private readonly HashSet<(Pet Target, Pet Source)> _ppTargets = new();
    private readonly HashSet<(Pet Target, Pet Source)> _ppSourceReceipts = new();
    private readonly HashSet<(Pet Target, Pet Source)> _ppExpired = new();
    private uint _round;
    private bool _interrupted;
    private bool _begun, _finished;
    private bool Known(uint u) => u != 0 && (u == model.MyUin || u == model.RivalUin);
    private SpiritState? Find(Pet p) => !Known(p.Uin) ? null : BattleState.Find(p.Uin == model.MyUin ? model.MySpirits : model.RivalSpirits, p.Index);
    private bool Relevant(Pet p) => Find(p) is { Id: 2768, TalentId: 23, TalentLevel: > 0 };
    private bool Active(Pet p) => _field.GetValueOrDefault(p.Uin) == p.Index;
    private bool Alive(Pet p) => _hp.GetValueOrDefault(p, Find(p)?.Hp ?? 0) > 0;
    private bool Retired(Pet p) => _retired.ContainsKey(p) && !Active(p);
    private static bool Executed(AttackResInfo a) => a.IsMiss || a.AttackAffects.Any(f => f.HasHpReceipt() || f.HasAllHp || f.BuffVars.Count > 0 || f.ImmunityVars.Count > 0
        || f.ProVars != new SpiritProps(0, 0, 0, 0, 0, 0, 0, 0));
    public void Reset()
    {
        foreach (var sp in model.MySpirits.Concat(model.RivalSpirits)) {sp.TalentDisplayMarks.Remove(Key);sp.TalentDisplayMarks.Remove("panlong/seal");}
        _shields.Clear();_pps.Clear();_seals.Clear();
        _layers.Clear(); _cycles.Clear(); _field.Clear(); _retired.Clear(); _hp.Clear(); _acted.Clear(); _formalActors.Clear(); _controls.Clear(); _deltas.Clear(); _swaps.Clear();
        _reported.Clear(); _expiry.Clear(); _confirmedExpiry.Clear(); _phases.Clear(); _beforePower.Clear(); _folded.Clear(); _pending.Clear(); _ppTargets.Clear(); _ppSourceReceipts.Clear(); _ppExpired.Clear();
        _round = 0; _begun = _finished = _interrupted = false;
    }
    public void Begin()
    {
        _begun = true;
        _field[model.MyUin] = (byte)model.MyActiveIndex; _field[model.RivalUin] = (byte)model.RivalActiveIndex;
        foreach (var (uid, team) in new[] { (model.MyUin, model.MySpirits), (model.RivalUin, model.RivalSpirits) })
            foreach (var sp in team)
            {
                var p = new Pet(uid, (byte)sp.Index); _hp[p] = sp.Hp;
                _shields[p]=sp.Shield;if(sp.PpKnown)_pps[p]=(byte[])sp.Pps.Clone();
                if(sp.Id==2768)_seals[p]=model.Round==0?false:null;
                if (Relevant(p)) _layers[p] = new() { AttackMax = model.Round > 0 && Active(p) ? 3 : 0,
                    DefenseMax = model.Round > 0 && Active(p) ? 3 : 0 };
            }
        Refresh();
    }
    private void Leave(Pet p)
    {
        if (_layers.TryGetValue(p, out var s)) s.AttackMin = s.AttackMax = s.DefenseMin = s.DefenseMax = 0;
        StopCycles(p);
    }
    private void StopCycles(Pet p)
    {
        foreach (var key in _cycles.Where(x => x.Value.Source == p || x.Value.Skill == 2415 && x.Value.Target == p).Select(x => x.Key).ToArray()) _cycles.Remove(key);
    }
    private void Enter(uint uid, byte index, bool explicitChange = false)
    {
        var p = new Pet(uid, index);
        if (Find(p) is not { Id: > 0 } || index is < 1 or > 6) return;
        byte old = _field.GetValueOrDefault(uid); if (old == index) return;
        if (old > 0) { var leaving = new Pet(uid, old); Leave(leaving); _retired[leaving] = _round; }
        _field[uid] = index;
        if (explicitChange) _retired.Remove(p);
        if (Relevant(p)) _layers[p] = new();
    }
    public void OnReplace(ReplaceSpirit change)
    {
        if (!_begun) Begin();
        _swaps[(change.Id,change.OldIndex,change.NewIndex)] = Math.Max(_round,model.Round)+1;
        Enter(change.Id,change.NewIndex,true); Refresh();
    }
    public void ObserveRound(FightResult result, CombatCatalog? cat, Action<string>? trace = null)
    {
        if (result.Round < _round || result.Round < model.Round || _finished) return;
        if (!_begun) Begin();
        _folded.Clear(); _expiry.Clear(); _confirmedExpiry.Clear(); _phases.Clear();
        if (result.Round != _round)
        {
            if (_interrupted && result.Round == _round + 1)
                foreach (var (key, cycle) in _cycles.ToArray())
                    if (cycle.Start < _round && _round - cycle.Start <= cycle.Length && !_reported.Contains(key))
                        _cycles[key] = cycle with { Start = cycle.Start + 1 };
            if (_round != 0 && result.Round > _round + 1)
            {
                foreach (var (p,s) in _layers) if (Active(p))
                {s.AttackMin=s.DefenseMin=0;s.AttackMax=s.DefenseMax=3;}
                foreach(var p in _seals.Keys.ToArray())if(_seals[p]==false)_seals[p]=null;
                _cycles.Clear();
            }
            _round = result.Round; _acted.Clear(); _formalActors.Clear(); _reported.Clear(); _beforePower.Clear(); _controls.Clear(); _ppTargets.Clear(); _ppSourceReceipts.Clear(); _ppExpired.Clear(); _deltas.Clear(); _pending.Clear();
            foreach (var (uid,team) in new[] { (model.MyUin,model.MySpirits),(model.RivalUin,model.RivalSpirits) })
                foreach (var sp in team) _controls[new(uid,(byte)sp.Index)] = sp.Buffs.Where(b=>BuffNames.IsControl(b.Id)).Select(b=>b.Id).ToHashSet();
            foreach(var key in _swaps.Where(x=>x.Value<_round).Select(x=>x.Key).ToArray())_swaps.Remove(key);
            foreach (var p in _retired.Where(x => x.Value + 1 < _round).Select(x => x.Key).ToArray()) _retired.Remove(p);
        }
        _interrupted = result.ReportCutoff?.Interrupted == true;
        int order = 0;
        foreach (var block in result.Blocks)
        {
            if (block.Value is BuffAffect b) { ObserveBuff(b); continue; }
            if (block.Value is not AttackResInfo a) continue;
            order++;
            if (result.ReportCutoff?.UnreachedHead(order) == true) continue;
            var source = new Pet(a.OffenseId,a.OffenseIndex); var target = new Pet(a.DefenseId,a.DefenseIndex);
            if (!Known(source.Uin)) continue;
            bool actual = a.SkillType is >= 1 and <= 4 && !CombatModel.IsPpOnlySupplement(a);
            if (a.SkillType == 2 && a.SkillId is >= 1 and <= 6)
            {
                var swap=(source.Uin,source.Index,(byte)a.SkillId);
                if(_swaps.TryGetValue(swap,out uint seen)&&seen>=_round)continue;
                _swaps[swap]=_round; Enter(source.Uin,(byte)a.SkillId,true);
            }
            else if (Retired(source)) continue;
            else if (actual) Enter(source.Uin,source.Index);
            if (actual && Known(target.Uin) && !Retired(target)) Enter(target.Uin,target.Index);
            bool execution = Executed(a);
            var cycleKey = (source,a.SkillId);
            bool continuing = _cycles.TryGetValue(cycleKey,out var cycle) && _round > cycle.Start && _round-cycle.Start < cycle.Length;
            // 180733 R9–R11：睁眉没有自身技能槽明细，独立选招与成功回执仍能确认重施。
            bool accepted = actual && a.SkillType == 1 && source.Uin == model.MyUin
                && model.ContinuationActions.Matches(_round, source.Index, a.SkillId)
                && result.Blocks.Count(b => b.Value is AttackResInfo other && other.SkillType == 1
                    && other.OffenseId == source.Uin && other.OffenseIndex == source.Index && other.SkillId == a.SkillId) == 1;
            int ownSlot=Find(source)is{} own?Array.FindIndex(own.SkillIds,id=>id==a.SkillId):-1;
            bool paidRecast=a.SkillType==1&&a.MyUsePp==0&&ownSlot>=0&&_pps.TryGetValue(source,out var beforePps)
                &&a.AttackAffects.Any(f=>f.Id==source.Uin&&f.Index==source.Index&&f.IsPp&&ownSlot<f.PpVar.Length&&f.PpVar[ownSlot]<beforePps[ownSlot]);
            bool knownCarry=continuing&&!paidRecast&&!accepted;
            if(actual&&!knownCarry)_formalActors.Add(source);
            bool primary = a.SkillType == 1 && execution && !knownCarry && Active(source) && Alive(source) && _acted.Add(source);
            if (primary && Find(source)?.Id == 2768)
            {
                if (accepted && a.SkillId != 2415 && a.OtherUsePp == 1)
                    _ppSourceReceipts.Add((target, source));
                if (a.SkillId is 2412 or 2414 or 2415 && (a.SkillId == 2415 ? a.OtherUsePp == 1 : !a.IsMiss))
                    _cycles[cycleKey] = new(source,a.OffenseType,target,a.SkillId,_round,a.SkillId==2412?6:3);
                if (Relevant(source))
                {
                    if (!_layers.TryGetValue(source,out var s)) _layers[source] = s = new() { AttackMax=3,DefenseMax=3 };
                    _beforePower[(source,a.SkillId)] = (Math.Min(80,30*s.AttackMin),Math.Min(80,30*s.AttackMax));
                    int? kind = cat?.Skill(a.SkillId)?.DamageType;
                    if (kind is 1 or 2) { s.AttackMin=Math.Min(3,s.AttackMin+1);s.AttackMax=Math.Min(3,s.AttackMax+1); }
                    else if (kind == 3) { s.DefenseMin=Math.Min(3,s.DefenseMin+1);s.DefenseMax=Math.Min(3,s.DefenseMax+1); }
                }
            }
            bool matched = _cycles.TryGetValue(cycleKey,out cycle) && cycle is not null && (a.SkillId!=2415||cycle.Target==target)
                && Active(source)&&Alive(source)&&Active(target)&&Alive(target);
            bool shieldSettlement=matched&&a.SkillId==2412&&a.MyProxy>0&&_shields.TryGetValue(source,out int oldShield)&&a.MyProxy!=oldShield;
            bool ppSettlement=matched&&a.SkillId==2415&&a.OtherUsePp==1;
            // 220942 R10 原目标先额外耗PP；180733 R11 我方已确认的主动头先见效果仍在。
            // 两者都要和原对象的同轮龙吟归零头配对，单独收到归零不报结算。
            bool ppBeforeExpiry = matched && a.SkillId == 2415 && a.SkillType == 5 && a.OtherUsePp == 0
                && _round == cycle!.Start + cycle.Length && !_ppExpired.Contains((target, source))
                && (_ppTargets.Contains((target, source)) || _ppSourceReceipts.Contains((target, source)));
            if (matched && cycle is not null && a.SkillType == 5 && a.AttackAffects.Count == 0 && !a.IsMiss
                && _round >= cycle.Start+cycle.Length && (a.SkillId != 2415 || a.OtherUsePp == 0))
            {
                if (ppBeforeExpiry && !_reported.Contains((source, a.SkillId)))
                {
                    _phases[(order, source, a.SkillId)] = cycle.Length + 1;
                    _confirmedExpiry.Add((order, source, a.SkillId));
                    _reported.Add((source, a.SkillId));
                }
                else if (!_phases.ContainsKey((order, source, a.SkillId)))
                    _expiry.Add((order, source, a.SkillId));
                if (a.SkillId == 2415) _ppExpired.Add((target, source));
            }
            else if (matched && (execution||shieldSettlement||ppSettlement) && a.SkillType is 1 or 5 && cycle is not null && _round >= cycle.Start
                && (_round-cycle.Start < cycle.Length || ppSettlement && a.SkillType==5 && _round-cycle.Start==cycle.Length))
            {
                _phases[(order,source,a.SkillId)] = (int)(_round-cycle.Start)+1;
                _reported.Add((source,a.SkillId));
                if(a.SkillId==2412&&!a.IsMiss)_seals[source]=true;
            }
            if(actual||execution||shieldSettlement||ppSettlement)
            {
                if(Active(source))_shields[source]=a.MyProxy;
                if(Known(target.Uin)&&Active(target))_shields[target]=a.OtherProxy;
            }
            if (actual && a.SkillType == 1 && a.MyUsePp == 1) _ppTargets.Add((source,target));
            else if (actual && a.MyUsePp == 0)
            {
                _ppTargets.Remove((source, target));
                _ppSourceReceipts.Remove((source, target));
            }
            var occurrences=new Dictionary<string,int>(StringComparer.Ordinal);
            foreach (var f in a.AttackAffects)
            {
                // 同一HP/状态事实的PP补充不重新落地；包内同值多段仍按出现序号分别保留。
                string signature=System.Text.Json.JsonSerializer.Serialize(new {a.OffenseId,a.OffenseIndex,a.SkillId,
                    f.Id,f.Index,f.HpVar,f.BuffVars,f.ImmunityVars,f.ProVars,f.HasAllHp,f.AllSpiritsHp});
                int count=occurrences.GetValueOrDefault(signature);occurrences[signature]=count+1;
                f.RecordPp(_pps, new Pet(f.Id,f.Index));
                if(!_deltas.Add(signature+"/"+count))continue;
                if (f.HasHpReceipt()) SetHp(new(f.Id,f.Index),f.HpVar.HpLeft);
                foreach(var status in f.BuffVars) Control(new(f.Id,f.Index),status.Id,status.BuffType==2);
                if (f.HasAllHp) for(int i=0;i<Math.Min(6,f.AllSpiritsHp.Count);i++) SetHp(new(f.Id,(byte)(i+1)),f.AllSpiritsHp[i]);
            }
        }
        // 用户确认受控仍8速带出所有有效周期。推断仅用于显示，绝不重放主动效果或给资源加层。
        // 先落本包HP，死亡/逃跑截断后不虚构持续结算。2415另要求当前目标额外PP的正面证据。
        if (_interrupted) _pending.Clear();
        if (!_interrupted && result.CombatResInfo is { Finished: 0 })
        {
            _pending.Clear();
            foreach (var c in _cycles.Values)
            {
                var target = c.Skill==2415?c.Target:new Pet(c.Target.Uin,_field.GetValueOrDefault(c.Target.Uin));
                if (_round<=c.Start || _round-c.Start>=c.Length || !Active(c.Source) || !Alive(c.Source) || !Active(target) || !Alive(target)) continue;
                bool controlled = _controls.GetValueOrDefault(c.Source)?.Count>0 && !_formalActors.Contains(c.Source);
                bool ppEvidence = c.Skill==2415 && _ppTargets.Contains((target,c.Source));
                if (!(c.Skill==2415?ppEvidence:controlled) || _reported.Contains((c.Source,c.Skill))) continue;
                var carry = new SkillCastEvent(_round,order,c.Source.Uin,c.Type,c.Source.Index,c.Skill,5,target.Uin,target.Index,false,false,false,0,0)
                    { ImplicitPhase=(int)(_round-c.Start)+1,ImplicitContinuation=true,ContinuationSpeed=controlled?8:null };
                // 缺主动头的判断等Ready/下一轮边界；同轮后补实际动作或解控可撤销候选。
                if(controlled)_pending.Add(carry);
                else { _reported.Add((c.Source,c.Skill));_folded.Add(carry); }
            }
        }
        // 原文只规定攻防层换下清除；包内0→复活不是换下。最终死亡截断播报周期，不擅清资源。
        foreach (var p in _hp.Where(x=>x.Value<=0).Select(x=>x.Key).ToArray()) StopCycles(p);
        if (result.CombatResInfo is { Finished: not 0 }) { _finished=true;_cycles.Clear();_folded.Clear();_pending.Clear(); }
        Refresh(); trace?.Invoke($"panlong round={_round} resources={_layers.Count}");
    }
    private void SetHp(Pet p,int hp) { _hp[p]=hp; }
    private void Control(Pet p,byte id,bool remove)
    {
        if(!BuffNames.IsControl(id))return;
        if(!_controls.TryGetValue(p,out var set))_controls[p]=set=new();
        if(remove)set.Remove(id);else set.Add(id);
    }
    private void ObserveBuff(BuffAffect b)
    {
        if(_deltas.Add("buff/"+System.Text.Json.JsonSerializer.Serialize(b)))
        { var p=new Pet(b.Id,b.Index);if(b.HasHpReceipt())SetHp(p,b.HpVar.HpLeft);Control(p,b.BuffId,b.IsRemove!=0); }
        if(b.Other is {} other)ObserveBuff(other);
    }
    public SkillCastEvent WithReadout(SkillCastEvent c)
    {
        var key=(c.Order,new Pet(c.CasterUin,c.CasterIndex),c.SkillId);
        if(c.Round!=_round)return c;
        if(_expiry.Contains(key))return c with {IsImplicitExpiry=true};
        if (!_phases.TryGetValue(key, out int phase)) return c;
        // 152103 R5：龙吟归零空头的暴击位并非实际命中，不标到额外耗 PP 结算上。
        return c with { ImplicitPhase = phase, ImplicitContinuation = phase > 1 || c.SkillType == 5,
            IsShaut = c.IsShaut && !_confirmedExpiry.Contains(key) };
    }
    public IEnumerable<SkillCastEvent> FoldedSettlements(uint round)=>_folded.Where(c=>c.Round==round);
    public IReadOnlyList<SkillCastEvent> ConfirmContinuations()
    {
        var confirmed = _pending.Where(c => Active(new(c.CasterUin,c.CasterIndex)) && Alive(new(c.CasterUin,c.CasterIndex))
            && Active(new(c.TargetUin,c.TargetIndex)) && Alive(new(c.TargetUin,c.TargetIndex))
            && !_formalActors.Contains(new(c.CasterUin,c.CasterIndex))
            && _controls.GetValueOrDefault(new(c.CasterUin,c.CasterIndex))?.Count > 0
            && _cycles.TryGetValue((new(c.CasterUin,c.CasterIndex),c.SkillId),out var cycle)
            && c.Round >= cycle.Start && c.Round-cycle.Start < cycle.Length
            && c.ImplicitPhase == (int)(c.Round-cycle.Start)+1
            && _reported.Add((new(c.CasterUin,c.CasterIndex),c.SkillId))).ToArray();
        _pending.Clear();return confirmed;
    }
    public (int Min,int Max)? BeforePower(uint round,uint uid,byte index,uint skill)=>round==_round&&_beforePower.TryGetValue((new(uid,index),skill),out var v)?v:null;
    public bool? HasSeal(uint uid,byte index)=>_seals.GetValueOrDefault(new(uid,index));
    public Readout? Read(uint uid,byte index)
    {
        var p=new Pet(uid,index);if(!Relevant(p)||!_layers.TryGetValue(p,out var s))return null;
        int min=0,max=0;
        foreach(uint u in new[]{model.MyUin,model.RivalUin})
        {
            var sp=Find(new(u,_field.GetValueOrDefault(u)));if(sp is null){max+=4;continue;}
            for(int i=0;i<sp.SkillIds.Length;i++)
                if(sp.SkillIds[i]==0||!sp.PpKnown||i>=sp.Pps.Length)max++;
                else if(sp.Pps[i]==0){min++;max++;}
        }
        return new(s.AttackMin,s.AttackMax,s.DefenseMin,s.DefenseMax,Math.Min(3,1+min),Math.Min(3,1+max));
    }
    private static string Range(int min,int max)=>min==max?min.ToString():$"{min}～{max}";
    public bool Refresh()
    {
        bool changed=false;
        foreach(var(uid,team)in new[]{(model.MyUin,model.MySpirits),(model.RivalUin,model.RivalSpirits)})foreach(var sp in team)
        {
            if(sp.Id==2768)
            {
                bool? seal=HasSeal(uid,(byte)sp.Index);
                var sealMark=new TalentDisplayMark("panlong-seal",seal==true?"封印标记：已有。戕钺后续改为刷新护盾；全局有效，换下保留。":seal==false?
                    "封印标记：无。戕钺无封印分支反弹威力伤害1回合并获得封印。":"封印标记：历史未确认；不能据此推断仍可反弹。",
                    Summary:seal==true?"封印√":seal==false?"封印×":"封印?");
                if(!sp.TalentDisplayMarks.TryGetValue("panlong/seal",out var oldSeal)||oldSeal!=sealMark){sp.TalentDisplayMarks["panlong/seal"]=sealMark;changed=true;}
            }
            if(Read(uid,(byte)sp.Index) is not {} r){changed|=sp.TalentDisplayMarks.Remove(Key);continue;}
            string summary=$"攻{Range(r.AttackMin,r.AttackMax)}/3·防{Range(r.DefenseMin,r.DefenseMax)}/3";
            var mark=new TalentDisplayMark("panlong",summary+$"\n下次主动威力+{Range(r.NextPowerMin,r.NextPowerMax)}；本招先读层数后加层。"
                +$"\n当前空PP对应物攻等级：{Range(r.AttackStageMin,r.AttackStageMax)}；非本招中途删/回PP之前的读数。"
                +$"\n双防及任意伤害分别降低{Range(r.DefenseRateMin,r.DefenseRateMax)}%；原始伤害相关反伤/波及不能抵消省略。"
                +"\n攻防增益换下清零；带出不加主动层数。",HoverOnly:true,Summary:summary){Panlong=r};
            if(!sp.TalentDisplayMarks.TryGetValue(Key,out var old)||old!=mark){sp.TalentDisplayMarks[Key]=mark;changed=true;}
        }
        return changed;
    }
}
