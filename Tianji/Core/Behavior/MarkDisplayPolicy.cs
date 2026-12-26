using Tianji.Core.Combat;

namespace Tianji.Core.Behavior;

/// <summary>
/// 自身资源只在血脉悬停中显示，施加给目标的标记继续画图。
/// qingfu和dance同时用于本体与目标，必须由建卡分支显式决定，不能仅按key收起。
/// </summary>
internal static class MarkDisplayPolicy
{
    // 只显示当前资源，不能把登场档位、持续回合当作剩余层数。
    internal static string TalentCorner(TalentDisplayMark mark) => mark.Key switch
    {
        "sand_gold" when mark.ResourceLayers is int gold and >= 0 and <= 5 => gold.ToString(),
        "frost_pact" when mark.ResourceLayers is int frost and >= 0 and <= 15 => frost.ToString(),
        "tiger_power" when mark.ResourceLayers is int power and >= 0 and <= 12 => power.ToString(),
        "data_computation" or "crane_resonance" or "moon_flux" or "shadow_rewind" or "dragon_soul"
            or "red_jade_energy" or "fairytale_petals" or "jade_deer" or "thunder_tail" or "twin_sonata"
            or "sea_fury" or "yak_rage" or "morpheus_energy"
            when mark.HoverOnly && mark.ResourceLayers is int layers and >= 0 => layers.ToString(),
        _ => ""
    };

    // 阵亡不是解除控制的回执；仍记录的控制保留，非控制异常维持原死亡过滤。
    internal static bool ShowStatus(bool died,byte buffId,bool showControl,bool showOther)=>
        Tianji.Core.Combat.BuffNames.IsControl(buffId)?showControl:!died&&showOther;
    internal static bool IsSelfResource(string? key) => PetMarkDefinition.IsSelfResource(key) || key is
        "tiger_power" or
        "zhanye" or "shiyuan" or "equation" or "chongneng" or "salem" or "xuanlv" or
        "douqi" or "baiduo" or "lingneng" or "lingneng_count" or "lingya" or "yinyang" or
        "demon_energy" or "caihong" or "jinyu" or "yidiao" or "zhuandiao" or "medea" or "gangqi" or "gangqi_cunjin" or
        "photography" or "data_computation" or "crane_resonance" or "fairytale_petals" or "red_jade_energy" or "veil_fog" or "veil_blade" or "sea_fury" or "twin_sonata" or "thunder_tail" or "jade_deer" or "time_wheel" or
        "yak_rage" or "morpheus_energy" or "dragon_soul" or "a101_guard" or "guard_permanent" or "time_rewind" or "shadow_rewind" or "thunder_angel" or "refraction" or "moon_flux" or "entry_immunity" or "blood_inheritance" or "lies" or "soul_chain" or "satiety" or "immortal_seals" or "feitian" or "qiwu" or "mirror_phoenix" or "youling" or "garuru_missiles" or "diana_eclipse";

    internal static TalentDisplayMark? YinYang(SpiritState spirit, BloodlineIconState bloodline, bool onField, bool mine)
    {
        if (spirit.Died || !RuleBook.Is(spirit, PassiveKind.YinYang)) return null;
        bool awakened = bloodline == BloodlineIconState.Recorded && spirit.TalentId == 122;
        bool hasLayers = spirit.Yang > 0 || spirit.Yin > 0;
        if (!awakened && bloodline != BloodlineIconState.Unpublished) return null;
        if (!hasLayers && !(awakened && onField && (mine || spirit.SkillIds.All(id => id != 0)))) return null;
        return new("yinyang", $"阴阳：阳 {spirit.Yang} · 阴 {spirit.Yin}",
            Summary: $"阳{spirit.Yang}·阴{spirit.Yin}") { Origin = MarkOrigin.Self };
    }

    internal static bool ShowTalentAnchor(bool knownNone, bool hasTalent, bool hasResources) =>
        hasResources || !knownNone && hasTalent;

    internal static string HoverText(string header, IEnumerable<string?> details)
    {
        var marks = details.Where(tip => !string.IsNullOrWhiteSpace(tip))
            .Select(tip => tip!.Trim()).Distinct(StringComparer.Ordinal).ToArray();
        return header + "\n\n标记\n" +
            (marks.Length == 0 ? "暂无已显示的标记。" : string.Join("\n\n", marks));
    }
}
