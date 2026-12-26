using System.Text.Json;

namespace Tianji.Core.Combat;

/// <summary>贪吃本性的饱食度只读展示。自身资源全局保留，不依赖诡诈血脉觉醒。</summary>
public sealed class SatietyMechanics(CombatModel model)
{
    public const uint Species=3406, Gluttony=3907, Tornado=3908, Belch=3909, Moon=1112;
    public const string DisplayKey="satiety/self", MarkKey="satiety";
    private readonly record struct Pet(uint Uin,byte Index);
    private readonly record struct Head(Pet Source,Pet Target,byte Type,uint Skill);
    private sealed class Own
    {
        public int Min,Max;
        public uint GuardEnd,MoonStart,MoonEnd;
        public bool Revealed,CapUncertain,HistoryGap;
        public Own Copy()=>(Own)MemberwiseClone();
    }
    private sealed class Use(Head head)
    {
        public readonly Head Head=head;
        public bool Miss,Executed,Hurt;
        public ushort OwnShield,OtherShield;
        public readonly List<AttackAffect> Affects=new();
        public readonly Dictionary<string,int> Occurrences=new(StringComparer.Ordinal);
    }
    private readonly Dictionary<Pet,Own> _states=new(),_base=new();
    private readonly Dictionary<Pet,int> _startHp=new(),_startShield=new();
    private readonly Dictionary<uint,byte> _field=new(),_startField=new();
    private readonly Dictionary<Pet,uint> _left=new(),_startLeft=new();
    private readonly Dictionary<(Head,int),Use> _uses=new();
    private readonly List<object> _events=new();
    private readonly HashSet<string> _buffs=new(StringComparer.Ordinal),_replacements=new(StringComparer.Ordinal);
    private readonly HashSet<Pet> _initialKnown=new();
    private readonly HashSet<(Pet,uint,uint)> _requests=new();
    private CombatCatalog? _catalog;
    private uint _round,_decision;
    private bool _begun,_fromStart;
    private bool Known(uint uid)=>uid!=0&&(uid==model.MyUin||uid==model.RivalUin);
    private SpiritState? Find(Pet p)=>!Known(p.Uin)?null:BattleState.Find(p.Uin==model.MyUin?model.MySpirits:model.RivalSpirits,p.Index);
    private IEnumerable<(Pet Pet,SpiritState Spirit)> Pets()=>model.MySpirits.Select(s=>(new Pet(model.MyUin,(byte)s.Index),s))
        .Concat(model.RivalSpirits.Select(s=>(new Pet(model.RivalUin,(byte)s.Index),s)));
    private static bool Relevant(SpiritState s)=>s.Id==Species||s.SkillIds.Any(n=>n is >=3907 and <=3909);
    private static bool RealHp(AttackAffect a)=>a.HasHpReceipt();
    private static bool Executed(AttackResInfo a)=>a.IsMiss||a.AttackAffects.Any(f=>RealHp(f)||f.HasAllHp
        ||!f.IsPp&&(f.BuffVars.Count>0||f.ImmunityVars.Count>0||f.ProVars!=new SpiritProps(0,0,0,0,0,0,0,0)));
    private Own Ensure(Dictionary<Pet,Own> states,Pet p)
    {
        if(!states.TryGetValue(p,out var s))states[p]=s=new(){Max=_fromStart&&_initialKnown.Contains(p)?0:10,HistoryGap=!_fromStart||!_initialKnown.Contains(p)};
        return s;
    }
    public void Reset()
    {
        ClearPublished();_states.Clear();_base.Clear();_startHp.Clear();_startShield.Clear();_field.Clear();_startField.Clear();
        _left.Clear();_startLeft.Clear();_uses.Clear();_events.Clear();_buffs.Clear();_replacements.Clear();_requests.Clear();_initialKnown.Clear();
        _round=_decision=0;_begun=_fromStart=false;_catalog=null;
    }
    public void Begin()
    {
        _begun=true;_fromStart=model.Round==0;
        _field[model.MyUin]=(byte)model.MyActiveIndex;_field[model.RivalUin]=(byte)model.RivalActiveIndex;
        foreach(var(p,sp)in Pets())
        {
            if(sp.Id>0&&sp.MaxHp>0)_initialKnown.Add(p);
            if(Relevant(sp))Ensure(_states,p);
        }
        Publish();
    }
    /// <summary>仅观察已发送请求，与实际同轮技能结果配对；此方法不发送任何帧。</summary>
    public void NoteRequestedUse(byte index,uint skill)
    {
        var p=new Pet(model.MyUin,index);
        if(Find(p) is {} sp&&Relevant(sp)&&index is >=1 and <=6&&skill>0)
            _requests.Add((p,model.Round+1,skill));
    }
    public void OnReplace(ReplaceSpirit c)
    {
        if(!_begun)Begin();
        if(!Known(c.Id)||c.NewIndex is <1 or >6)return;
        _requests.RemoveWhere(r=>r.Item1.Uin==c.Id);
        if(_round==0)Switch(_states,_field,_left,c.Id,c.NewIndex);
        else if(_replacements.Add($"{c.Id}/{c.OldIndex}/{c.NewIndex}/{_events.Count}"))
        {_events.Add(new ReplaceSpirit{Id=c.Id,OldIndex=c.OldIndex,NewIndex=c.NewIndex});Rebuild();}
        Publish();
    }
    private void Switch(Dictionary<Pet,Own> states,Dictionary<uint,byte> field,Dictionary<Pet,uint> left,uint uid,byte next)
    {
        if(!Known(uid)||next is <1 or >6||Find(new(uid,next)) is not {Id:>0})return;
        byte old=field.GetValueOrDefault(uid);if(old==next)return;
        var leaving=new Pet(uid,old);
        left[leaving]=_round+1;left.Remove(new(uid,next));
        if(states.TryGetValue(leaving,out var s)){s.GuardEnd=s.MoonStart=s.MoonEnd=0;} // 只清本次在场窗口，饱食度保留。
        field[uid]=next;
    }
    private void StartRound(uint round)
    {
        if(round>_round+1)foreach(var s in _states.Values){s.Max=10;s.HistoryGap=true;}
        _base.Clear();foreach(var(p,s)in _states)_base[p]=s.Copy();
        _startHp.Clear();_startShield.Clear();foreach(var(p,sp)in Pets()){_startHp[p]=sp.Hp;_startShield[p]=sp.Shield;}
        _startField.Clear();foreach(var pair in _field)_startField[pair.Key]=pair.Value;
        _startLeft.Clear();foreach(var pair in _left.Where(p=>p.Value>=round))_startLeft[pair.Key]=pair.Value;
        _uses.Clear();_events.Clear();_buffs.Clear();_replacements.Clear();_round=round;
        _requests.RemoveWhere(r=>r.Item2<round);
    }
    private static AttackAffect Copy(AttackAffect a)
    {
        var b=new AttackAffect{Id=a.Id,Index=a.Index,IsPp=a.IsPp,PpVar=(byte[])a.PpVar.Clone(),HpVar=a.HpVar,
            ProVars=a.ProVars,HasAllHp=a.HasAllHp,RestrainType=a.RestrainType};
        b.AllSpiritsHp.AddRange(a.AllSpiritsHp);b.BuffVars.AddRange(a.BuffVars);b.ImmunityVars.AddRange(a.ImmunityVars);return b;
    }
    public void ObserveRound(FightResult result,CombatCatalog? cat,Action<string>? trace=null)
    {
        if(result.Round<_round||result.Round<model.Round)return;
        if(!_begun)Begin();_catalog=cat??_catalog;
        if(_round!=result.Round)StartRound(result.Round);
        var occurrences=new Dictionary<Head,int>();
        void AddBuff(BuffAffect b)
        {
            if(_buffs.Add(JsonSerializer.Serialize(new{b.Id,b.Index,b.BuffId,b.HpVar,b.IsRemove})))
                _events.Add(new BuffAffect{Id=b.Id,Index=b.Index,BuffId=b.BuffId,HpVar=b.HpVar,IsRemove=b.IsRemove});
            if(b.Other is {} other)AddBuff(other);
        }
        foreach(var block in result.Blocks)
        {
            if(block.Value is BuffAffect b){AddBuff(b);continue;}
            if(block.Value is not AttackResInfo a||!Known(a.OffenseId))continue;
            var head=new Head(new(a.OffenseId,a.OffenseIndex),new(a.DefenseId,a.DefenseIndex),a.SkillType,a.SkillId);
            int ordinal=occurrences.GetValueOrDefault(head);occurrences[head]=ordinal+1;
            if(!_uses.TryGetValue((head,ordinal),out var use)){_uses[(head,ordinal)]=use=new(head);_events.Add(use);}
            if(Executed(a))
            {
                // 最初只有PP的通知不能提前占据主动结算位置；真实效果补到时再放到观察序列中。
                if(!use.Executed){_events.Remove(use);_events.Add(use);}
                use.Executed=true;use.Miss=a.IsMiss;use.Hurt=a.IsHurt;use.OwnShield=a.MyProxy;use.OtherShield=a.OtherProxy;
            }
            var counts=new Dictionary<string,int>(StringComparer.Ordinal);
            foreach(var affect in a.AttackAffects)
            {
                string signature=JsonSerializer.Serialize(affect);int n=counts.GetValueOrDefault(signature)+1;counts[signature]=n;
                if(n<=use.Occurrences.GetValueOrDefault(signature))continue;
                use.Occurrences[signature]=n;use.Affects.Add(Copy(affect));
            }
        }
        Rebuild();Publish();trace?.Invoke($"satiety round={_round} pets={_states.Count}");
    }
    private static void Add(Own s,int min,int max){s.Min=Math.Min(10,s.Min+min);s.Max=Math.Min(10,s.Max+max);}
    private void Rebuild()
    {
        var states=_base.ToDictionary(x=>x.Key,x=>x.Value.Copy());var hp=new Dictionary<Pet,int>(_startHp);
        var shield=new Dictionary<Pet,int>(_startShield);var field=new Dictionary<uint,byte>(_startField);var left=new Dictionary<Pet,uint>(_startLeft);
        var acted=new HashSet<uint>();var deltas=new HashSet<string>(StringComparer.Ordinal);
        bool Retired(Pet p)=>left.ContainsKey(p)&&field.GetValueOrDefault(p.Uin)!=p.Index;
        void Damage(Pet p,HpVar h,bool zeroDamage)
        {
            if(h.HpV>0||h.HpV==0&&!zeroDamage||hp.GetValueOrDefault(p)<=0||field.GetValueOrDefault(p.Uin)!=p.Index
                ||!states.TryGetValue(p,out var s)||s.GuardEnd<=_round)return;
            int actual=-(int)h.HpV,hits=Math.Max(1,(int)h.HitTimes),possible=0;
            if(shield.GetValueOrDefault(p)>0)possible=hits;
            else if(hits==1&&actual==200)possible=1;
            else if(hits>1)possible=Math.Min(hits,actual/200);
            if(possible>0){Add(s,0,possible);s.CapUncertain=true;}
        }
        void SetHp(Pet p,HpVar h,bool zeroDamage=false)
        {
            Damage(p,h,zeroDamage);hp[p]=h.HpLeft;
            if(h.HpLeft==0&&states.TryGetValue(p,out var s))s.GuardEnd=s.MoonStart=s.MoonEnd=0;
        }
        foreach(var entry in _events)
        {
            if(entry is ReplaceSpirit c){Switch(states,field,left,c.Id,c.NewIndex);continue;}
            if(entry is BuffAffect b){if(b.HasHpReceipt())SetHp(new(b.Id,b.Index),b.HpVar);continue;}
            var use=(Use)entry;var h=use.Head;var source=h.Source;
            if(Retired(source)&&h.Type!=2)continue;
            bool formal=h.Type is >=1 and <=4&&(h.Type!=1||use.Executed);
            bool primary=formal&&acted.Add(source.Uin)&&h.Type==1;
            if(formal)
            {
                if(!Retired(h.Target))Switch(states,field,left,h.Target.Uin,h.Target.Index);
                if(h.Type==2&&h.Skill is >=1 and <=6)Switch(states,field,left,source.Uin,(byte)h.Skill);
                else Switch(states,field,left,source.Uin,source.Index);
            }
            Own? own=null;
            if(Find(source) is {} sp&&(Relevant(sp)||h.Skill is Gluttony or Tornado or Belch))own=Ensure(states,source);
            bool active=primary,uncertainActive=false;
            if(own is not null&&primary)
            {
                bool requested=_requests.Contains((source,_round,h.Skill));
                if(h.Skill==Moon&&own.MoonStart<_round&&own.MoonEnd>=_round&&!requested)active=false;
                if(h.Skill==Belch&&!requested&&!use.Affects.Any(f=>f.Id==source.Uin&&f.Index==source.Index&&RealHp(f)))
                    uncertainActive=true; // 没有主动回复段的type1也可能是9999续段。
                if(active&&h.Skill==Moon){own.MoonStart=_round;own.MoonEnd=_round+1;}
                if(active&&h.Skill==Gluttony)own.Revealed=true;
            }
            if(own is not null&&use.Executed&&!use.Miss&&h.Skill==Gluttony&&h.Type is 1 or 5)
                own.GuardEnd=_round+6;
            var seen=new Dictionary<string,int>(StringComparer.Ordinal);
            foreach(var f in use.Affects)
            {
                string signature=JsonSerializer.Serialize(new{source,h.Skill,f.Id,f.Index,f.IsPp,f.HpVar,f.HasAllHp,f.AllSpiritsHp});
                int ordinal=seen.GetValueOrDefault(signature);seen[signature]=ordinal+1;
                if(!deltas.Add(signature+"/"+ordinal))continue;
                var p=new Pet(f.Id,f.Index);if(RealHp(f))SetHp(p,f.HpVar,use.Hurt&&f.Id!=source.Uin);
                if(f.HasAllHp)for(int i=0;i<Math.Min(6,f.AllSpiritsHp.Count);i++)
                {
                    var member=new Pet(f.Id,(byte)(i+1));hp[member]=f.AllSpiritsHp[i];
                    if(hp[member]==0&&states.TryGetValue(member,out var dead))dead.GuardEnd=dead.MoonStart=dead.MoonEnd=0;
                }
            }
            if(own is not null&&active&&Find(source) is {} caster&&hp.GetValueOrDefault(source)>0)
            {
                bool full=caster.MaxHp>0&&hp[source]==caster.MaxHp;
                bool carried=own.Revealed||caster.SkillIds.Contains((ushort)Gluttony);
                bool unknown=!carried&&caster.SkillIds.Any(n=>n==0);
                if((full||caster.MaxHp==0)&&(carried||unknown))Add(own,full&&carried&&!uncertainActive?2:0,2);
            }
            if(use.Executed)
            {shield[source]=use.OwnShield;if(Known(h.Target.Uin))shield[h.Target]=use.OtherShield;}
        }
        _states.Clear();foreach(var p in states)_states[p.Key]=p.Value;
        _field.Clear();foreach(var p in field)_field[p.Key]=p.Value;
        _left.Clear();foreach(var p in left)_left[p.Key]=p.Value;
    }
    private void ClearPublished(){foreach(var(_,s)in Pets())s.TalentDisplayMarks.Remove(DisplayKey);}
    private static string Range(int a,int b)=>a==b?a.ToString():$"{a}–{b}";
    private bool Publish()
    {
        string before=string.Join('|',Pets().Select(p=>p.Spirit.TalentDisplayMarks.GetValueOrDefault(DisplayKey)?.ToString()));
        ClearPublished();
        foreach(var(p,s)in _states)
        {
            if(Find(p) is not {Id:>0} sp)continue;
            string count=Range(s.Min,s.Max),heal=Range(2*s.Min,2*s.Max),power=Range(5*s.Min,5*s.Max);
            string tip=$"饱食度：{count}/10（全局有效，换下保留）\n精力回复效果＋{heal}%\n巨口龙卷威力＋{power}点（命中效果）\n贪吃本性期间阵亡：回复场下存活队友自身最大精力的{Range(20+2*s.Min,20+2*s.Max)}%。";
            uint now=Math.Max(_round,_decision);
            if(s.GuardEnd>now)tip+=$"\n贪吃限伤窗口还剩{s.GuardEnd-now}回合，触发限伤才获得1点。";
            if(s.CapUncertain)tip+="\n200点伤害或护盾不足以唯一证明触发限伤，保留范围。";
            if(s.HistoryGap)tip+="\n观察缺少历史回合，饱食度保留范围。";
            if(!s.Revealed&&!sp.SkillIds.Contains((ushort)Gluttony))tip+=sp.SkillIds.Any(n=>n==0)?"\n贪吃本性的携带尚未完整公开。":"\n本局未携带贪吃本性，不推断其满血被动。";
            sp.TalentDisplayMarks[DisplayKey]=new(MarkKey,tip,HoverOnly:true,Summary:$"饱食度{count}/10·巨口+{power}威力")
                { ResourceLayers = s.Min == s.Max ? s.Min : null };
        }
        string after=string.Join('|',Pets().Select(p=>p.Spirit.TalentDisplayMarks.GetValueOrDefault(DisplayKey)?.ToString()));return before!=after;
    }
    public bool BeginDecision(uint round){_decision=Math.Max(_decision,round);return Publish();}
    internal (int Min,int Max)? Read(uint uid,byte index)=>_states.TryGetValue(new(uid,index),out var s)?(s.Min,s.Max):null;
    internal byte FieldIndex(uint uid)=>_field.GetValueOrDefault(uid);
}
