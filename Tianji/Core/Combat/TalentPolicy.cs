namespace Tianji.Core.Combat;

/// <summary>
/// 血脉显示口径（纯函数）：帧里的 talents[i].type 最准；为 0 时退回按物种记录的表。
/// 本局实收的装备编号优先。200 是卸下的占位，0 时才允许查物种资料。
/// </summary>
public static class TalentPolicy
{
    internal const ushort Unequipped = 200;
    internal static bool IsCarriedId(ushort id) => id is not (0 or Unequipped);

    /// <summary>选血脉 id：本局帧优先，其次按物种记录（0 = 都没有）。</summary>
    public static ushort Resolve(ushort fromFrame, ushort fromSpecies)
    {
        ushort id = fromFrame == 0 ? fromSpecies : fromFrame;
        return IsCarriedId(id) ? id : (ushort)0;
    }

    /// <summary>
    /// 选候选血脉：本局装备编号优先。明确卸下时无候选，字段为 0 时可按物种查资料。
    /// </summary>
    public static ushort[] ResolveCandidates(ushort fromFrame, IReadOnlyList<ushort>? fromSpecies)
    {
        if (fromFrame == Unequipped) return Array.Empty<ushort>();
        if (IsCarriedId(fromFrame)) return new[] { fromFrame };
        if (fromSpecies is null || fromSpecies.Count == 0) return Array.Empty<ushort>();
        return fromSpecies.Where(IsCarriedId).ToArray();
    }

    /// <summary>
    /// 帧里有值 → 用帧里的（服务器标准答案优先）；
    /// 帧里是 0 → 查物种表：宝典有血脉就显示，明确没有/没收录就不显示（双方一致）。
    /// </summary>
    public static ushort[] ResolveForSide(ushort fromFrame, IReadOnlyList<ushort>? fromSpecies, bool ownSide) =>
        ResolveCandidates(fromFrame, fromSpecies);

    /// <summary>多血脉悬停："血脉：咏叹调 / 宣叙调（可选其一，按物种记录）"。</summary>
    public static string MultiTip(IReadOnlyList<ushort> ids, Func<ushort, string?> nameOf, bool fromFrame)
    {
        if (ids.Count == 0) return "";
        if (ids.Count == 1) return Tip(ids[0], nameOf(ids[0]), fromFrame);
        var names = ids.Select(id =>
        {
            var n = nameOf(id);
            return string.IsNullOrWhiteSpace(n) ? "#" + id : n!;
        });
        return "血脉：" + string.Join(" / ", names) + (fromFrame ? "" : "（可选其一，按物种记录）");
    }

    /// <summary>悬停文案："血脉：噬元械龙" / "血脉：噬元械龙（按物种记录）"；0 → 空。</summary>
    public static string Tip(ushort talentId, string? name, bool fromFrame)
    {
        if (talentId == 0) return "";
        var label = string.IsNullOrWhiteSpace(name) ? "#" + talentId : name!;
        return "血脉：" + label + (fromFrame ? "" : "（按物种记录）");
    }

    /// <summary>图标没下下来时画的首字（"血" 兜底，别整块空着）。</summary>
    public static string FallbackChar(string? name) =>
        string.IsNullOrEmpty(name) ? "血" : name!.Substring(0, 1);
}
