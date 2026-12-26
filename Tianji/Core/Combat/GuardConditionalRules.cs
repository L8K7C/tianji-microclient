namespace Tianji.Core.Combat;

/// <summary>有完整队伍资料时解析已明确的队伍计数防控；不把未知宠物、属性或缺失资料当成0。</summary>
public static class GuardConditionalRules
{
    /// <summary>
    /// 3121 电磁感应：min(7, 4 + 我方场下电系宠物数)。
    /// 3303 导体感应：min(8, 5 + 我方武系宠物数)，防控段没有“场下”限制。
    /// 来源：protocol/lkb_skills.json#/3032/formula_text、#/3251/formula_text，第2段。
    /// 两条均未限定存活，因此不按HP过滤；主副属性命中同一系只计一只。
    /// </summary>
    public static int? ResolveTeamDuration(uint skillId, CombatModel model, CombatCatalog? cat,
        uint casterUin, int casterIndex)
    {
        if (skillId is not (3121 or 3303) || model is null || cat is null || model.StartedAt == default
            || casterUin == 0 || casterIndex is < 1 or > 6) return null;
        var team = casterUin == model.MyUin ? model.MySpirits
            : casterUin == model.RivalUin ? model.RivalSpirits : null;
        if (team is null || team.Count is < 1 or > 6 || team.Any(sp => sp.Id == 0)) return null;

        // ReadObjCombatInfo按wire中的n读取1..n号，Load原样保留；单只NPC就是1条，不能补成六只。
        // 不接受零物种占位、缺中间位号或重复位号的部分队伍。
        for (int index = 1; index <= team.Count; index++)
            if (team.Count(sp => sp.Index == index) != 1) return null;
        if (!team.Any(sp => sp.Index == casterIndex)) return null;

        // SkillTraits/attr_official.json：4=电，7=武。Features同时保存主副属性。
        int element = skillId == 3121 ? 4 : 7;
        int count = 0;
        foreach (var sp in team)
        {
            if (skillId == 3121 && sp.Index == casterIndex) continue;
            var features = cat.Spirit(sp.Id)?.Features;
            if (features is null || features.Length is < 1 or > 2 || features.Any(x => x is < 1 or > 21))
                return null;
            if (features.Contains(element)) count++;
        }
        return skillId == 3121 ? Math.Min(7, 4 + count) : Math.Min(8, 5 + count);
    }
}
