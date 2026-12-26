using System.Text;
using System.Text.RegularExpressions;

namespace Tianji.Core.Combat;

/// <summary>
/// 技能特征：计数助手 / 本阵点兵用的「强控标红」「技能详细」「威力提升」。
/// </summary>
public static class SkillTraits
{
    private const string DescriptionPrefix = "\n描述: ";
    private static readonly Regex ControlStatusRx = new("睡眠|沉睡|麻醉|冰冻|混乱|恐惧|迷惑|魅惑|束缚|石化|眩晕",
        RegexOptions.Compiled);

    /// <summary>
    /// 强控 = 让对手「无法行动」的异常：睡眠 / 冰冻 / 恐惧 / 沉睡 / 石化 / 眩晕（状态表 10001/10004/10008 描述都是"无法行动"）。
    /// 麻醉 / 迷惑 / 混乱 只是"概率"不行动，束缚只是减速 —— 不算强控。
    /// 只认「施加给对手」的写法；"免疫恐惧""解除冰冻""处于睡眠状态的对手"不算。
    /// </summary>
    private static readonly Regex HardControlRx = new(
        @"(?:(?<![免疫解除])(?:冰冻|睡眠|恐惧|沉睡|石化|眩晕)对手" +
        // 2026-11-28：补「使对手进入冰冻/恐惧状态」这类写法（气蕴沧溟等，随机两种控制）。
        @"|[令使让]对手(?:陷入|进入)?(?:冰冻|睡眠|恐惧|沉睡|石化|眩晕)" +
        @"|[令使]对手.{0,8}无法行动" +
        @"|对手.{0,4}(?:陷入|进入)(?:冰冻|睡眠|恐惧|沉睡|石化|眩晕))",
        RegexOptions.Compiled);

    private static readonly HashSet<uint> ConfirmedHardControlSkills =
    [
        // 简述可确认，但原有句式未覆盖。包含实证为禁止主动行动的禁锢。
        143, 152, 369, 383, 384, 527, 957, 1093, 1249, 1254,
        1274, 1311, 1359, 1403, 1423, 1502, 1559, 1607, 1664, 1723,
        1837, 1848, 1851, 1880, 2118, 2120, 2275, 2278, 2399, 2404,
        2591, 2614, 3068, 3143, 3228, 3423, 3569, 3570, 3581, 3791,
        3867, 3873, 3944,
        // 简述缺少具体异常，按宝典详解核对国服技能编号。
        105, 1239, 1376, 1390, 1405, 1419, 1587, 1626, 1639, 1666,
        1680, 1882, 1928, 1990, 2106, 2595, 2792, 2879, 3199, 3304,
        3883,
    ];

    public static bool IsHardControl(uint skillId, string? description) => skillId switch
    {
        // 轻飞翼舞同招打醒目标；噩梦只对已经睡着的目标扣精力。
        2744 or 10012 => false,
        _ => ConfirmedHardControlSkills.Contains(skillId) || IsHardControl(description),
    };

    public static bool IsHardControl(string? description) =>
        !string.IsNullOrEmpty(description) && HardControlRx.IsMatch(description);

    /// <summary>只找技能说明里的控制异常名称，技能名和属性行沿用原样式。</summary>
    public static IEnumerable<(int Start, int Length)> TipControlHighlights(string tip)
    {
        int description = tip.IndexOf(DescriptionPrefix, StringComparison.Ordinal);
        if (description < 0) yield break;
        foreach (Match match in ControlStatusRx.Matches(tip, description + DescriptionPrefix.Length))
            yield return (match.Index, match.Length);
    }

    /// <summary>属性名（技能 property，1 起：1 普通 … 21 神水；protocol/attr_official.json 顺序）。没收录的新属性返回空。</summary>
    private static readonly string[] Elements =
    {
        "", "普通", "火", "水", "电", "草", "冰", "武", "毒", "土", "翼", "萌", "虫", "石", "幽灵", "龙", "恶魔", "机械", "光",
        "神火", "神草", "神水",
    };

    public static string ElementName(int property) =>
        property > 0 && property < Elements.Length ? Elements[property] : "";

    /// <summary>「类型」一行：神水系魔法 / 火系物理 / 变化（damageType 1 物理、2 魔法、3 变化；叠嶂扶影 3016 = 2 且描述写"魔法伤害"）。</summary>
    public static string KindText(int property, int damageType)
    {
        var el = ElementName(property);
        var kind = damageType switch { 1 => "物理", 2 => "魔法", 3 => "变化", _ => "" };
        if (el.Length == 0) return kind;
        return el + "系" + kind;
    }

    // ---------------- 威力提升（只做"按抓到的技能定威力"的这几招） ----------------

    /// <summary>叠嶂扶影：本回合格挡成功 → 下次使用本技能按"格挡到的威力"造成伤害。</summary>
    public const uint DieZhang = 3016;
    /// <summary>南雁思归：记录对手本回合使用的技能（记录挂在对手那只身上）。</summary>
    public const uint NanYan = 3352;
    /// <summary>流徵揄袂：据对手被记录的技能威力值提升本技能威力。</summary>
    public const uint LiuZhi = 3454;
    /// <summary>黏黏反击：根据对手本回合技能威力提升威力（出招前不知道，只能提示）。</summary>
    public const uint NianNian = 3419;

    /// <summary>本回合一次出手（按 0xB0004 攻击块顺序）。</summary>
    public readonly record struct Act(bool Mine, int Index, uint SkillId);

    /// <summary>
    /// 一回合结算完后更新"抓到的技能"：
    /// · 叠嶂扶影：用了就先清掉旧记录（这次已经按旧记录打出去了）；同回合在它**之后**出手的对方用的是威力技能 = 格挡成功 → 记下那招。
    /// · 南雁思归：同回合对方用的技能记到**对方那只**身上（被记录的是对手）。
    /// </summary>
    public static void ApplyRound(IReadOnlyList<Act> acts, Func<bool, int, SpiritState?> find, Func<uint, bool> isPower)
    {
        for (int i = 0; i < acts.Count; i++)
        {
            var a = acts[i];
            if (a.SkillId == DieZhang && find(a.Mine, a.Index) is { } self)
            {
                self.BlockedSkillId = 0;
                for (int j = i + 1; j < acts.Count; j++)
                {
                    var b = acts[j];
                    if (b.Mine == a.Mine || b.SkillId == 0) continue;
                    if (isPower(b.SkillId)) self.BlockedSkillId = b.SkillId;
                    break;
                }
            }
            else if (a.SkillId == NanYan)
            {
                for (int j = 0; j < acts.Count; j++)
                {
                    var b = acts[j];
                    if (b.Mine == a.Mine || b.SkillId == 0) continue;
                    if (find(b.Mine, b.Index) is { } rival) rival.RecordedSkillId = b.SkillId;
                    break;
                }
            }
        }
    }

    /// <summary>威力一行（含提升）：没有提升就是原威力；返回 (显示文本, 提升后的威力或 null)。</summary>
    public static (string Text, int? Boosted) PowerLine(uint skillId, int basePower, SpiritState? self, SpiritState? rivalActive,
        Func<uint, (string Name, int Power)?> lookup)
    {
        string baseText = basePower > 0 ? basePower.ToString() : "--";
        if (skillId == DieZhang && self is { BlockedSkillId: > 0 } && lookup(self.BlockedSkillId) is { } blk && blk.Power > 0)
            return ($"{baseText} → {blk.Power}（格挡了「{blk.Name}」）", blk.Power);
        if (skillId == LiuZhi && rivalActive is { RecordedSkillId: > 0 } && lookup(rivalActive.RecordedSkillId) is { } rec)
            return ($"{baseText}（对手被记录「{rec.Name}」威力 {(rec.Power > 0 ? rec.Power.ToString() : "--")}，据此提升）", null);
        if (skillId == NianNian)
            return ($"{baseText}（随对手本回合技能威力提升）", null);
        return (baseText, null);
    }

    internal static string DisplayDescription(string text) => text.Replace("威力增幅", "增威", StringComparison.Ordinal);

    /// <summary>
    /// 【天河夜转】 / PP: 12 / 速度: 10 / 威力: 120 / 类型: 神水系魔法 / 描述: …
    /// </summary>
    public static string Tip(string name, int ppMax, int speed, string powerLine, string kind, string? description, bool hardControl)
    {
        var sb = new StringBuilder();
        sb.Append('【').Append(name).Append('】');
        if (hardControl) sb.Append("  强控");
        sb.Append("\nPP: ").Append(ppMax > 0 ? ppMax.ToString() : "--");
        sb.Append("\n速度: ").Append(speed);
        sb.Append("\n威力: ").Append(powerLine);
        if (kind.Length > 0) sb.Append("\n类型: ").Append(kind);
        if (!string.IsNullOrWhiteSpace(description)) sb.Append(DescriptionPrefix).Append(DisplayDescription(description.Trim()));
        if (name == "含英游仙")
            sb.Append("\n即使打空，对手剩余精力达到70%也会回复皓彩泽芳1PP；达到50%时，下次主动威力技能无视对手魔防正面强化。");
        return sb.ToString();
    }
}
