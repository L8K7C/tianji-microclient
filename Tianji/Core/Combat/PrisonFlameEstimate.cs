namespace Tianji.Core.Combat;

/// <summary>2026-11-15用户约定的原焰入场比较。对手能力是估算；不将估算写回能力或伤害。</summary>
public static class PrisonFlameEstimate
{
    public const string Key="prison-flame/self";
    public static int Equipment(SpiritState pet, byte stat) => pet.Equips.Sum(e =>
        (e.BaseAttr==stat?e.BaseValue:0)+(e.SpecialAttr==stat?e.SpecialValue:0));
    internal static int NeutralPanel(double race,int level,int effort) =>
        (int)Math.Floor((2*race+31+effort/4)*level/100.0+5);
    public static (bool? Greater,string Basis) Compare(CombatModel model,CombatCatalog? cat,uint uid,SpiritState source,SpiritState target)
    {
        bool mine=uid==model.MyUin;
        var ownGuardian=mine?model.State.MyGuardianStats:model.State.RivalGuardianStats;
        var foeGuardian=mine?model.State.RivalGuardianStats:model.State.MyGuardianStats;
        if(ownGuardian is null||foeGuardian is null)return(null,"守护兽能力未收到");
        int attack;
        string attackBasis;
        if(mine)
        {
            if(source.OwnPanelEvidence is not{} panel)return(null,"未收到可配对的本人物攻面板");
            attack=panel.Attack+ownGuardian.Attack+Equipment(source,1);
            attackBasis=$"本人面板{panel.Attack}+守护{ownGuardian.Attack}+装备{Equipment(source,1)}={attack}（按用户约定相加）";
        }
        else
        {
            double race=cat?.Spirit(source.Id)?.Stats.Atk??0;
            if(race<=0||source.Level==0)return(null,"对方物攻种族或等级未确认");
            attack=NeutralPanel(race,source.Level,255)+ownGuardian.Attack+Equipment(source,1);
            attackBasis=$"对方中性性格、31天赋、满物攻估算{attack}（亲密额外分配未计）";
        }
        int defenseEquip=Equipment(target,2),magicDefenseEquip=Equipment(target,4);
        if(defenseEquip>0&&target.Affiliation==1)return(false,attackBasis+"；对手物抗装+亲密，按约定不满足");
        double defenseRace=cat?.Spirit(target.Id)?.Stats.Def??0;
        if(defenseRace<=0||target.Level==0)return(null,attackBasis+"；目标物防种族或等级未确认");
        if(defenseEquip>0&&magicDefenseEquip==0)
        {
            int defense=NeutralPanel(defenseRace,target.Level,128)+foeGuardian.Defend+defenseEquip;
            return(attack>defense,attackBasis+$"；对手中性性格、31天赋、128物抗、亲密分配0，物防估算{defense}");
        }
        if(magicDefenseEquip>0&&defenseEquip==0)
        {
            int maximum=(int)Math.Floor(NeutralPanel(defenseRace,target.Level,255)*11/10.0)+foeGuardian.Defend;
            // 不猜“乌龟”物种白名单：用极限物防是否足以达到我方物攻来覆盖高物防例外。
            return(attack>maximum,attackBasis+$"；魔抗装按极限物防{maximum}复核（未计未知亲密额外分配）");
        }
        return(null,attackBasis+"；无可识别单一防御配装，比较条件未确认");
    }
}
