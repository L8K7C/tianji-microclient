using Tianji.Core.Combat;

namespace Tianji.Core.Behavior;

/// <summary>同一稳定顺序用于状态图标与文本；未知目标标记保留在目标组，不依中文提示猜分类。</summary>
public static class BattleBadgeOrder
{
    public static int Priority(string? key,bool actualStatus=false)
    {
        if(actualStatus)return 0;
        if(key is "seal" or "suoqiang" or "healing_block" or "healing_down" or "healing_rate_down" or "healing_stop" or "healing_invert" or "status_extra_pp")return 100;
        if(key is "status_immune" or "status_immune_debuff" or "status_immune_expel" or "status_shield")return 200;
        return key switch
        {
            XiaoyuOutfitMarks.Hat => 301, XiaoyuOutfitMarks.Coat => 302, XiaoyuOutfitMarks.Shoes => 303,
            "stat_atk"=>400,"stat_def"=>401,"stat_spa"=>402,"stat_spd"=>403,
            "stat_spe"=>404,"stat_hit"=>405,"stat_eva"=>406,"stat_crit"=>407,
            _=>300,
        };
    }
}
