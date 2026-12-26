using Tianji.Core.Combat;

namespace Tianji.Core.Behavior;

internal sealed record BattleSummaryCategory(string Key, string Name)
{
    public override string ToString() => Name;
}

/// <summary>播报上方摘要按内容类别排序，与卡片图标和血脉悬停排序独立。</summary>
internal static class BattleSummaryOrder
{
    internal const string Guard = "guard", Self = "self", Ally = "ally", Enemy = "enemy", Healing = "healing";
    internal static string MarkText(string? key, string tip, string? count, string? summary) => key switch
    {
        "bud" => "滋养1层",
        "bud_2" => "滋养2层",
        "bud_3" => "滋养3层",
        "bud_done" => "已采撷",
        "time_wheel" when summary is not null && !summary.StartsWith("时轮值", StringComparison.Ordinal)
            => CompactMarkText.JoinSummary(new[] { "时轮", CompactMarkText.ForSummary(key, tip, count, summary) }),
        "healing_down" or "pandora_healing_flat" or "healing_rate_up" or "healing_rate_down"
            => HealingText(CompactMarkText.ForSummary(key, tip, count, summary)),
        _ => CompactMarkText.ForSummary(key, tip, count, summary),
    };

    private static string HealingText(string text)
    {
        if (text == "回复-80点下一次回复") return "减疗80点1次";
        if (text.StartsWith("回复-", StringComparison.Ordinal))
            return "减疗" + text["回复-".Length..]
                .Replace("点任一方换下失效", "点", StringComparison.Ordinal)
                .Replace("点剩余", "点", StringComparison.Ordinal);
        if (text.EndsWith('%') && (text.StartsWith("增疗", StringComparison.Ordinal) || text.StartsWith("减疗", StringComparison.Ordinal)))
            return "回复" + text[2..];
        return text;
    }

    internal static readonly BattleSummaryCategory[] Categories =
    [new(Guard, "防控回合提醒"), new(Self, "自身标记"), new(Ally, "队友来源标记"),
     new(Enemy, "敌方来源标记"), new(Healing, "精力回复")];

    internal static string[] Normalize(IEnumerable<string>? order) => (order ?? Array.Empty<string>())
        .Where(key => Categories.Any(c => c.Key == key)).Concat(Categories.Select(c => c.Key))
        .Distinct(StringComparer.Ordinal).ToArray();

    // 分类相对于摘要所显示的这只宠物，两侧使用同一规则；不按玩家“我方/对方”文字猜来源。
    internal static string? Category(string? key, bool hoverOnly, uint species, MarkOrigin origin = MarkOrigin.Unspecified)
    {
        if (key is "guard_permanent" or "a101_guard" or "entry_immunity") return Guard;
        if (key is "healing_block" or "healing_down" or "pandora_healing_flat" or "healing_rate_down"
            or "healing_rate_up" or "healing_invert" or "healing_rate_window") return Healing;
        if (origin != MarkOrigin.Unspecified) return origin switch
        { MarkOrigin.Self => Self, MarkOrigin.Ally => Ally, MarkOrigin.Enemy => Enemy, _ => null };
        if (key == "pandora_shadow" && !hoverOnly) return species == 3407 ? Self : Ally;
        if (FixedTargetSource(key) is { } source) return source;
        if (key == "qingfu") return hoverOnly ? Self : Enemy;
        if (key == "dance" && !hoverOnly) return null; // 舞伴可能由两侧施加，由建卡分支明确。
        if (key == "phoenix_link") return null; // 同一链接跨两侧，由发布者明确。
        return hoverOnly || BattleMarkOrder.IsBloodline(key) || MarkDisplayPolicy.IsSelfResource(key) ? Self : null;
    }

    internal static string? FixedTargetSource(string? key) => key switch
    {
        "morpheus_sketch" or "youhun" or BraveSeedMarks.Key => Ally,
        XiaoyuOutfitMarks.Hat or XiaoyuOutfitMarks.Coat or XiaoyuOutfitMarks.Shoes => Enemy,
        "heaven_fire" or "demon" or "orpheus_scale" or "orpheus_concerto" or "layer"
            or "charm" or "crane_hunt" or "ice_mark" or "rewound" or "time_weather" or "time_departure" or TimedTargetMechanics.FuyingIcon
            or "bright_light" or "spirit_lure" or "linglu" or "morpheus_color" or "soul_ghost" or "ileana_lock"
            or "slaughter_shadow" or "seal" or "gangqi_b" or "gangqi_b_2" or "frost_sword_qi"
            or "bud" or "bud_2" or "bud_3" or "bud_done" => Enemy,
        _ => null,
    };

    internal static bool Enabled(string? category, IReadOnlyDictionary<string, bool>? visibility) =>
        category is null || !Categories.Any(c => c.Key == category)
        || visibility is null || !visibility.TryGetValue(category, out bool enabled) || enabled;

    internal static string Join(IEnumerable<(string? Category, string Text)> parts, IEnumerable<string>? order,
        IReadOnlyDictionary<string, bool>? visibility = null)
    {
        var normalized = Normalize(order);
        // 新增或尚无来源的项目保留在末尾，不能因排序丢掉，也不虚构敌我关系。
        int Priority(string? key) => key is not null && Array.IndexOf(normalized, key) >= 0
            ? Array.IndexOf(normalized, key) : normalized.Length;
        return CompactMarkText.JoinSummary(parts.Where(p => Enabled(p.Category, visibility))
            .OrderBy(p => Priority(p.Category)).Select(p => p.Text));
    }
}
