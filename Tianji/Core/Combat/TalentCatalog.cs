namespace Tianji.Core.Combat;

/// <summary>
/// 物种 → 血脉表（"数据库"）：数据由「洛克宝典」生成（见 TalentCatalog.g.cs / tools/lkb_talent_map.mjs），
/// 本局有实收编号时以该实例为准。仅在编号未公开时回落到物种资料，多血脉保持完整目录顺序。
///
/// 注意：血脉是按宠物实例下的（塞勒姆就有 118 咏叹调 / 119 宣叙调 两种），
/// 这里只放"实战里确认过、且同物种稳定"的条目；帧里带值永远优先（见 TalentPolicy.Resolve）。
/// </summary>
public static class TalentCatalog
{
    /// <summary>单血脉：物种 id → talent id（宝典生成，178 条）。</summary>
    public static IReadOnlyDictionary<uint, ushort> Seeds() => TalentCatalogData.Single;

    /// <summary>
    /// 物种可能携带的血脉 id 列表：多血脉返回全部候选（宝典 multi_bloodline_ids），单血脉 1 条，无/未知 0 条。
    /// 帧里带的值永远优先（见 <see cref="TalentPolicy.ResolveCandidates"/>）。
    /// </summary>
    public static ushort[] Candidates(uint speciesId)
    {
        if (TalentCatalogData.Multi.TryGetValue(speciesId, out var multi)) return (ushort[])multi.Clone();
        if (TalentCatalogData.Single.TryGetValue(speciesId, out var single)) return new[] { single };
        return Array.Empty<ushort>();
    }

    // 历史缓存每物种只容纳一个编号。双血脉、三血脉都不能用最近出场的实例覆盖物种候选。
    internal static bool CanLearnSingle(uint speciesId, ushort talentId) =>
        speciesId != 0 && TalentPolicy.IsCarriedId(talentId) && !TalentCatalogData.Multi.ContainsKey(speciesId);

    internal static ushort[] DisplayCandidates(uint speciesId, ushort learnedId) =>
        CanLearnSingle(speciesId, learnedId) ? new[] { learnedId } : Candidates(speciesId);

    /// <summary>查表（取第一个候选）；没有返回 0。</summary>
    public static ushort Known(uint speciesId)
    {
        var c = Candidates(speciesId);
        return c.Length > 0 ? c[0] : (ushort)0;
    }

    public static bool HasBloodline(uint speciesId) =>
        TalentCatalogData.Single.ContainsKey(speciesId) || TalentCatalogData.Multi.ContainsKey(speciesId);

    /// <summary>宝典收录且明确"没有血脉"（用于区分"无血脉"和"还没数据"）。</summary>
    public static bool KnownNone(uint speciesId) => TalentCatalogData.None.Contains(speciesId);

    public static int SingleCount => TalentCatalogData.Single.Count;
    public static int MultiCount => TalentCatalogData.Multi.Count;
    public static int SpeciesWithBloodline => SingleCount + MultiCount;
    public static int NoneCount => TalentCatalogData.None.Count;
}
