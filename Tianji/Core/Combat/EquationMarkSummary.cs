namespace Tianji.Core.Combat;

/// <summary>只缩短属性方程的既有展示字段，不推进火力、获取属性或相克计数。</summary>
public static class EquationMarkSummary
{
    public const uint EnergySkill = 3148;
    private const string AcquiredPrefix = "能源倾泻已获取：";

    /// <summary>
    /// 属性列表尚未有结构化快照字段，严格读取BloodRules当前输出的已获取行。
    /// 能源倾泻基础威力120，每种已获取属性增加25，最终威力上限300；调用方可传技能表中的基础威力。
    /// 属性修正只缩短既有EquationNote，不推断技能的强制克制条件或对手血脉例外。
    /// </summary>
    public static string Build(SpiritState spirit, int energyBasePower = 120)
    {
        if (spirit is { TalentId: BloodRules.TalentEquation, TalentLevel: 0 }) return "";
        if (spirit.BloodKey != "equation" && !RuleBook.IsEquation(spirit)) return "";
        string fire = spirit.BloodKey == "equation" && spirit.BloodCount >= 0
            ? spirit.BloodCount.ToString() : "待确认";
        bool acquiredKnown = TryReadAcquiredAttributes(spirit.BloodTip, out var acquired);
        bool carriesEnergy = spirit.SkillIds.Contains((ushort)EnergySkill);
        if (!carriesEnergy)
            return $"火力{fire}·属性{(acquiredKnown ? acquired.Length.ToString() : "待确认")}";
        string attributes = acquiredKnown
            ? acquired.Length == 0 ? "无" : string.Join("、", acquired.Select(AttrChart.Name))
            : "待确认";
        string bonus = acquiredKnown && (energyBasePower > 0 || acquired.Length == 0)
            ? $"{Math.Min(acquired.Length * 25, Math.Max(0, 300 - energyBasePower))}点"
            : "待确认";
        return $"火力{fire}·能源增威{bonus}·属性[{attributes}]·修正{ReadRelation(spirit.EquationNote)}";
    }

    internal static bool TryReadAcquiredAttributes(string tip, out int[] acquired)
    {
        acquired = Array.Empty<int>();
        string? line = tip.Split('\n').Select(x => x.Trim()).FirstOrDefault(x => x.StartsWith(AcquiredPrefix, StringComparison.Ordinal));
        if (line is null) return false;
        string value = line[AcquiredPrefix.Length..].Trim();
        if (value is "无（只有机械系）" or "无") return true;
        if (value.Length == 0) return false;
        var attributes = new List<int>();
        foreach (string name in value.Split('、'))
        {
            int index = Array.IndexOf(AttrChart.Names, name.Trim());
            if (index is < 0 or >= 18) return false; // 未识别文本/神系不冒充已获取的非神属性。
            if (!attributes.Contains(index + 1)) attributes.Add(index + 1);
        }
        acquired = attributes.ToArray();
        return true;
    }

    private static string ReadRelation(string note)
    {
        int colon = note.LastIndexOf('：');
        if (colon < 0) return "待确认";
        return note[(colon + 1)..].Trim() switch
        {
            "不克制不抵抗(0)" => "(0)",
            "克制(+1)" => "克制(+1)",
            "双重克制(+2)" => "克制(+2)",
            "抵抗(-1)" => "抵抗(-1)",
            "强力抵抗(-2)" => "抵抗(-2)",
            _ => "待确认",
        };
    }
}
