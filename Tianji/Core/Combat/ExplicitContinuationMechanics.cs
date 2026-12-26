namespace Tianji.Core.Combat;

public sealed record ContinuationEffectNotice(uint Round, int AfterOrder, uint OwnerUin, byte SourceIndex,
    uint SkillId, int Phase, bool Permanent = false, bool IsGuard = false, bool IsExpiry = false,
    bool OnDeath = false, BroadcastContinuationKind Kind = BroadcastContinuationKind.ImplicitSettlement)
{
    // 回合末有效的禁锢结算在施加者阵亡后仍可交付。
    internal bool SettlesAfterKnockout { get; init; }
    internal BuffAffect? ReceiptBuff { get; init; }
    internal AttackResInfo? ObservedHead { get; init; }
    /// <summary>触发本结算的块/动作；与最终阵亡同块时仍允许播这一次。</summary>
    internal object? CutoffCause { get; init; }
    /// <summary>本窗口绑定的原目标；它在本块真正阵亡时允许播这一次。</summary>
    internal (uint Uin, byte Index)? CutoffTarget { get; init; }
    // 对手的动作可证明额外耗 PP 或减疗；显示时跟随施放者自己的主动招。
    internal bool TargetActionConfirmsEffect { get; init; }
    // 此效果必须等特定动作发生才可显示，例如对手用了被诱导的招。
    internal bool FollowsTrigger { get; init; }
}
/// <summary>装饰实收技能；圣光另发已确认窗口的持续说明，不补造技能事件或伤害。</summary>
public sealed class ExplicitContinuationMechanics(CombatModel model)
{
    private readonly record struct Pet(uint Uin, byte Index);
    private sealed record Cycle(uint Start, uint Last, int Phase);
    private readonly Dictionary<(Pet, uint), Cycle> _cycles = new();
    private ContinuationCutoff? _cutoff;
    private readonly Dictionary<uint, byte> _field = new();
    private readonly Dictionary<Pet, int> _hp = new();
    private readonly HashSet<uint> _actors = new();
    private readonly Dictionary<(int Order, Pet Pet, uint Skill), (int Phase, bool Carry, bool End)> _readouts = new();
    private sealed record HolyEffect(uint Start, bool Permanent = false, bool Notified = false, int LeaveOrder = 0,
        bool SwitchedOut = false);
    private readonly Dictionary<Pet,HolyEffect> _holyEffects = new();
    private readonly List<ContinuationEffectNotice> _effectNotices = new();
    private readonly HashSet<(Pet Pet,int Phase)> _holyShown = new();
    private readonly HashSet<(int Order,Pet Pet)> _suppressedHolyHeads = new();
    private int _frameOrder;
    private bool _observingRound;
    private uint _round;
    private static bool Supported(uint id) => id is 1097 or 1750 or 1693 or 2817;
    private static int Length(uint id) => id switch {1097=>5,1750=>6,_=>3};
    private bool Known(uint u) => u != 0 && (u == model.MyUin || u == model.RivalUin);
    public void Reset() { _cycles.Clear();_field.Clear();_hp.Clear();_actors.Clear();_readouts.Clear();_holyEffects.Clear();_effectNotices.Clear();_holyShown.Clear();_suppressedHolyHeads.Clear();_frameOrder=0;_round=0;_observingRound=false;_cutoff=null; }
    public void Begin()
    {
        _field[model.MyUin]=(byte)model.MyActiveIndex;_field[model.RivalUin]=(byte)model.RivalActiveIndex;
        foreach(var sp in model.MySpirits)_hp[new(model.MyUin,(byte)sp.Index)]=sp.Hp;
        foreach(var sp in model.RivalSpirits)_hp[new(model.RivalUin,(byte)sp.Index)]=sp.Hp;
    }
    private void Leave(Pet p, bool switchedOut)
    {
        foreach(var k in _cycles.Keys.Where(k=>k.Item1==p).ToArray())_cycles.Remove(k);
        if(_holyEffects.TryGetValue(p,out var effect)&&!effect.Permanent)
        {
            uint leavingRound=_observingRound?_round:Math.Max(_round,model.Round+1);
            if(leavingRound>=effect.Start&&leavingRound-effect.Start<5)
                _holyEffects[p]=effect with {Permanent=true,LeaveOrder=_frameOrder,SwitchedOut=switchedOut};
            else _holyEffects.Remove(p);
        }
    }
    private void Enter(uint uid,byte index)
    {
        if(!Known(uid)||index is <1 or >6)return;
        byte old=_field.GetValueOrDefault(uid);if(old==index)return;
        Leave(new(uid,old), switchedOut: true);_field[uid]=index;
    }
    public void OnReplace(ReplaceSpirit c) { Enter(c.Id,c.NewIndex); }
    private void Health(Pet pet, int value, object receipt, bool team = false)
    {
        if(!Known(pet.Uin))return;
        if (value == 0 && _cutoff?.Recovered(receipt, pet.Index, team) == true) return;
        _hp[pet]=value;if(value==0)Leave(pet, switchedOut: false);
    }
    private void Health(BuffAffect affect)
    {
        if(affect.HasHpReceipt())Health(new(affect.Id,affect.Index),affect.HpVar.HpLeft,affect);
        if(affect.Other is{} other)Health(other);
    }
    public void ObserveRound(FightResult result)
    {
        if(result.Round<_round||result.Round<model.Round)return;
        if(_field.Count==0)Begin();
        if(result.Round!=_round)
        {
            if (_cutoff?.Interrupted == true && result.Round == _round + 1)
                foreach (var (key, cycle) in _cycles.ToArray())
                    if (cycle.Last < _round && _round - cycle.Start < Length(key.Item2))
                    {
                        _cycles[key] = cycle with { Start = cycle.Start + 1, Last = cycle.Last + 1 };
                        if (key.Item2 == 1750 && _holyEffects.TryGetValue(key.Item1, out var holy) && !holy.Permanent)
                            _holyEffects[key.Item1] = holy with { Start = holy.Start + 1 };
                    }
            _round=result.Round;_actors.Clear();_holyShown.Clear();
        }
        _cutoff = result.ReportCutoff;
        _readouts.Clear();_effectNotices.Clear();_suppressedHolyHeads.Clear();_frameOrder=0;_observingRound=true;int order=0;
        var beforeHoly=new Dictionary<Pet,HolyEffect>(_holyEffects);
        var lastOrders=new Dictionary<Pet,int>();var actualHoly=new HashSet<Pet>();
        foreach(var block in result.Blocks)
        {
            if(block.Value is BuffAffect b)
            { Health(b);continue; }
            if(block.Value is not AttackResInfo a)continue;
            order++;_frameOrder=order;if(!Known(a.OffenseId))continue;
            if (_cutoff?.UnreachedHead(order) == true) continue;
            var pet=new Pet(a.OffenseId,a.OffenseIndex);
            bool pp=CombatModel.IsPpOnlySupplement(a);
            bool onField=_field.GetValueOrDefault(pet.Uin)==pet.Index;
            bool alive=_hp.GetValueOrDefault(pet,0)>0;
            // 冻结头到达时的来源状态；不能用整帧最终HP吞掉“先续段、后死亡”。
            bool dead=_hp.TryGetValue(pet,out int hp)&&hp==0;
            bool away=_field.TryGetValue(pet.Uin,out byte field)&&field is >=1 and <=6&&field!=pet.Index;
            if(a.SkillId==1750&&a.SkillType==5&&(away||dead&&!a.IsMiss&&a.AttackAffects.Count==0))
                _suppressedHolyHeads.Add((order,pet));
            // 持续说明的锚点不是施放证明；纯PP回执也能标定本侧的显示位置。
            if(onField&&alive&&a.SkillType is 1 or 3 or 5)lastOrders[pet]=order;
            // 旧位补头与阵亡残头不能抢占新宠主动名额；换宠、药剂、逃跑自身是动作边界。
            bool formal=!pp&&(a.SkillType is >=2 and <=4||a.SkillType==1&&onField&&alive);
            bool primary=formal&&_actors.Add(a.OffenseId)&&a.SkillType==1;
            if(a.SkillType==2&&a.SkillId is >=1 and <=6)Enter(a.OffenseId,(byte)a.SkillId);
            if(onField&&alive&&Supported(a.SkillId)&&a.SkillType is 1 or 5&&!pp)
            {
                var key=(pet,a.SkillId);_cycles.TryGetValue(key,out var cycle);
                bool actualPayload=a.IsMiss||a.AttackAffects.Any(f=>!f.IsPp||f.HpVar.HitTimes>0);
                // 1097/1750的空变化首段和1750空持续头有142434实录；其余空头不新建周期。
                bool start=primary&&(actualPayload||a.SkillId is 1097 or 1750);
                if(start&&(cycle is null||cycle.Last!=_round))
                {
                    cycle=new(_round,_round,1);_cycles[key]=cycle;
                    if(a.SkillId==1750&&!a.IsMiss)_holyEffects[pet]=new(_round);
                }
                else if(cycle is not null && _round>cycle.Last)
                {
                    int next=(int)(_round-cycle.Start)+1;
                    bool ended=next>Length(a.SkillId);
                    // 1693/2817药剂空过不暂停三轮时钟，只给实际续段标号。
                    if(ended)
                        _readouts[(order,pet,a.SkillId)]=(0,true,true);
                    else if(actualPayload||a.SkillId is 1750 or 1097)
                    { cycle=cycle with {Last=_round,Phase=next};_cycles[key]=cycle; }
                }
                if(!_readouts.ContainsKey((order,pet,a.SkillId))&&cycle is not null&&cycle.Last==_round)
                    _readouts[(order,pet,a.SkillId)]=(cycle.Phase,cycle.Phase>1||a.SkillType==5,false);
                if(a.SkillId==1750&&_readouts.ContainsKey((order,pet,a.SkillId)))actualHoly.Add(pet);
            }
            foreach(var f in a.AttackAffects)
            {
                if(f.HasHpReceipt())Health(new(f.Id,f.Index),f.HpVar.HpLeft,f);
                if(f.HasAllHp)for(int i=0;i<f.AllSpiritsHp.Count;i++)Health(new(f.Id,(byte)(i+1)),f.AllSpiritsHp[i],f,team:true);
            }
        }
        foreach(var(pet,effect)in _holyEffects.ToArray())
        {
            int phase=_round>=effect.Start?(int)(_round-effect.Start):0;
            bool wasPermanent=beforeHoly.GetValueOrDefault(pet)?.Permanent==true;
            bool sourcePresent=_field.GetValueOrDefault(pet.Uin)==pet.Index&&_hp.GetValueOrDefault(pet)>0;
            // 换宠后只提示永久化；实收头若在换出之前仍按其原位置播报。
            int afterOrder=lastOrders.GetValueOrDefault(pet,Math.Max(0,effect.LeaveOrder-1));
            var candidate=new ContinuationEffectNotice(_round,afterOrder,pet.Uin,pet.Index,1750,phase);
            // 阵亡当轮只按位置截断：致死块之前的第N次仍要播；致死块之后才停。
            if(!wasPermanent&&!effect.SwitchedOut&&phase is >=1 and <=5&&!actualHoly.Contains(pet)
                &&(sourcePresent||effect.Permanent)&&_cutoff?.AllowsNotice(candidate)!=false&&_holyShown.Add((pet,phase)))
                _effectNotices.Add(candidate);
            if(effect.Permanent&&!effect.Notified)
            {
                _effectNotices.Add(new(_round,effect.LeaveOrder,pet.Uin,pet.Index,1750,0,true));
                _holyEffects[pet]=effect with {Notified=true};
            }
            else if(!effect.Permanent&&phase>5)_holyEffects.Remove(pet);
        }
        _frameOrder=0;_observingRound=false;
    }
    public IEnumerable<ContinuationEffectNotice> EffectNotices(uint round) => _effectNotices.Where(n=>n.Round==round);
    public SkillCastEvent WithReadout(SkillCastEvent cast)
    {
        if(cast.Round!=_round)return cast;
        var pet=new Pet(cast.CasterUin,cast.CasterIndex);
        if(_suppressedHolyHeads.Contains((cast.Order,pet)))return cast with{SuppressContinuationCast=true};
        if(!_readouts.TryGetValue((cast.Order,pet,cast.SkillId),out var r))return cast;
        int phase=cast.SkillId==1750&&r.Carry&&!r.End?r.Phase-1:r.Phase;
        return cast with {ImplicitPhase=phase,ImplicitContinuation=r.Carry,IsImplicitExpiry=r.End,
            ShowActivePhase=cast.SkillId==1097};
    }
}
