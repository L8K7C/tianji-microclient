namespace Tianji.Core.Combat;

/// <summary>一条可自动选择的 WPE 方案。</summary>
public sealed record RoutinePreset(
    string Name,
    string File,
    bool Pp,
    uint Species,
    ushort[] Skills,
    string Note = "");

/// <summary>
/// 方案选择器：只看首发 species + 技能 ID + 队伍数量，不靠名字。
/// 匹配不到就回退通用 1/2/1+2 宠压血；压防控没有匹配则返回 null（走旧逻辑）。
/// </summary>
public static class RoutinePresets
{
    public static readonly RoutinePreset[] All =
    {
        new("诺格佩勒 0PP", "诺格佩勒0PP(嗑药)V2.0.0.txt", true, 2962, new ushort[] { 0x0A7A }),
        new("诺格佩勒 1PP", "诺格佩勒1PP(嗑药)V2.0.0.txt", true, 2962, new ushort[] { 0x0A7C }),
        new("阿尔戈斯 压防控", "阿尔戈斯压防控(无损HP)V2.0.0.txt", true, 2544, new ushort[] { 0x07E6 }),
        new("阿尔戈斯 空格子", "阿尔戈斯空格子(无损HP)V2.0.0.txt", true, 2544, new ushort[] { 0x07E7 }),
        new("蒂洛洛 压PP", "蒂洛洛(嗑药)V2.0.0.txt", true, 3044, new ushort[] { 0x0B68 }),
        new("暗雪莉 无损HP", "暗雪莉·彼岸花(无损HP)V2.0.0.txt", true, 2896, new ushort[] { 0x09F2 }),
        new("革凡普王 无损HP", "革凡普王(无损HP)V2.0.0.txt", true, 2689, new ushort[] { 0x08B7 }),
        new("权天使 嗑药", "权天使&权天使·肆意(嗑药)V2.0.0.txt", true, 2384, new ushort[] { 0x0683, 0x0AAC }),
        new("星灵北辰 无损HP", "星灵北辰(无损HP)V2.0.0.txt", true, 2707, new ushort[] { 0x08DD, 0x052C }),
        new("雪莉再生机 嗑药", "雪莉再生机(嗑药)V2.0.0.txt", true, 2930, new ushort[] { 0x0A3E }),
        new("黯灭之弓 嗑药", "黯灭之弓(嗑药)V2.0.0.txt", true, 2831, new ushort[] { 0x01F4, 0x05A9 }),
        new("伊瑟拉 保留银心", "伊瑟拉保留银心(嗑药)(AI)V2.0.0.txt", true, 2920, new ushort[] { 0x0A27, 0x0A26, 0x08B1, 0x06C7 }),
        new("伊瑟拉 自然之力", "伊瑟拉压自然之力(嗑药)V2.0.0.txt", true, 2920, new ushort[] { 0x06C7 }),
        new("通用 1 宠压血", "通用1宠压血(嗑药)(AI)V2.0.0.txt", false, 0, Array.Empty<ushort>()),
        new("通用 2 宠压血", "通用2宠压血(嗑药)(AI)V2.0.0.txt", false, 0, Array.Empty<ushort>()),
        new("通用 1+2 宠压血", "通用1+2宠压血(嗑药)(AI)V2.0.0.txt", false, 0, Array.Empty<ushort>()),
        new("通用 全体压血", "通用全体压血V2.0.0.txt", false, 0, Array.Empty<ushort>()),
    };

    private static SpiritState? Lead(CombatModel m) =>
        m.MyActive ?? m.MySpirits.OrderBy(s => s.Index).FirstOrDefault();

    public static RoutinePreset? SelectPp(CombatModel m)
    {
        var lead = Lead(m);
        if (lead is null) return null;
        var skills = lead.SkillIds ?? Array.Empty<ushort>();
        RoutinePreset? best = null;
        int bestScore = 0;
        foreach (var p in All)
        {
            if (!p.Pp) continue;
            if (p.Species != lead.Id) continue;
            int score = 100;
            foreach (var s in p.Skills)
                if (Array.IndexOf(skills, s) >= 0) { score += 10; break; }
            if (score > bestScore) { best = p; bestScore = score; }
        }
        return bestScore >= 110 ? best : null;
    }

    public static RoutinePreset SelectHp(CombatModel m)
    {
        // 压精力只压首发一只；队伍里再多宠也不换目标。
        return All.First(p => p.Name.Contains("1 宠"));
    }

    public static string PathOf(RoutinePreset p) =>
        Path.Combine(AppContext.BaseDirectory, "data", "wpe", p.File);
}
