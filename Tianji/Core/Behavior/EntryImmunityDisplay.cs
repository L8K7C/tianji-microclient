using Tianji.Core.Combat;

namespace Tianji.Core.Behavior;

/// <summary>登场保护只做提醒；防控已覆盖时隐藏，不替代服务端异常/免疫状态。</summary>
internal static class EntryImmunityDisplay
{
    internal static TalentDisplayMark? For(SpiritState pet, bool onField)
    {
        if (!onField || pet.Died || pet.Guard.Active || pet.GuardEffects.Values.Any(g => g.Active)) return null;
        if (pet.KsEntryUses > 0)
            return new("entry_immunity", "鏖斗登场保护：主动使用两次技能后立即解除；第二次出手后可被本回合后手控制。只按实际主动出招扣次数；空PP挂机、禁锢未出招不扣。",
                HoverOnly: true, Summary: "免控剩" + pet.KsEntryUses + "招");
        string rabbitTip = "流光转瞬登场保护：普通换入可用1次技能，队友阵亡后补位可用2次；最后一次出手后仍挡本回合后手控制。空PP挂机、禁锢未出招不扣次数。海市蜃楼仍可使其睡眠。";
        if (pet.RabbitEntryUses > 0)
            return new("entry_immunity", rabbitTip, HoverOnly: true, Summary: "免控剩" + pet.RabbitEntryUses + "招");
        if (pet.RabbitEntryLastUseRound > 0)
            return new("entry_immunity", rabbitTip, HoverOnly: true, Summary: "本回合免控");
        return null;
    }
}
