namespace Tianji.Core.Behavior;

/// <summary>复选框读取实际图标显隐；保留成员偏好与组隐藏两层配置。无保存或UI副作用。</summary>
internal static class BattleMarkVisibilityPolicy
{
    private static bool UsesIconGroups(BattleDisplayOption option) =>
        option.Category is not (BattleDisplayCategory.Broadcast or BattleDisplayCategory.Bloodline);

    internal static bool EffectiveRead(AppConfig config, BattleDisplayOption option) => option.Read(config)
        && (!UsesIconGroups(option) || option.Keys.All(key => BattleMarkGroups.IconVisible(key, config.MarkGroupVisibility)));

    /// <summary>开启成员时产生新的组配置；不改成员、输入字典或其它组的既有显隐。</summary>
    internal static Dictionary<string, bool>? RevealGroups(BattleDisplayOption option,
        IReadOnlyDictionary<string, bool>? previous)
    {
        if (!UsesIconGroups(option)) return null;
        var groups = option.Keys.Where(key => !string.IsNullOrEmpty(key) && !BattleMarkOrder.IsBloodline(key))
            .Select(BattleMarkGroups.GroupOf).Distinct(StringComparer.Ordinal).ToArray();
        if (groups.Length == 0) return null;
        // 先冻结缺省锁强对旧stages隐藏的继承，再改变所需组，避免顺带打开锁强。
        var result = BattleMarkGroups.CopyVisibility(previous);
        foreach (string group in groups) result[group] = true;
        return result;
    }
}
