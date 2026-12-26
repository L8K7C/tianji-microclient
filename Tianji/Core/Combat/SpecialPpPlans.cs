namespace Tianji.Core.Combat;

/// <summary>微操助手中的专用方案。来自本机诺格压1七步方案及2026-11-15换技回包证据。</summary>
public static class SpecialPpPlans
{
    public static CustomPlan NogeOne(TeamPet target)
    {
        if (target.Species != 2962 || target.CatchTime == 0)
            throw new InvalidOperationException("请刷新并选择诺格佩勒。");
        var guard = target.Skills.FirstOrDefault(s => s.Id == 2682);
        if (guard.Id == 0 || guard.Pp != 4)
            throw new InvalidOperationException("诺格压1需要乾明四至当前为4PP，请恢复后重试。");
        int position = -1;
        for (int i = 0; i < target.Skills.Count; i++)
            if (target.Skills[i].Id == 2684) { position = i; break; }
        if (position is < 0 or > 3 || target.Skills.Any(s => s.Id == 2670))
            throw new InvalidOperationException("诺格压1需要携带若木凰仪，且未携带萤光业焰。");

        // 原录是目标首发；交给原有AlignTeam按实例换至首位并在结束时还原，不套用另一只同名宠。
        var replace = new PlanOp(PlanAction.BagSkill, 1, 2962, 2670, 2684, target.CatchTime,
            SkillSlot: (byte)(position + 1), ExpectedSkill: 2682, ExpectedPp: 4);
        var use = new PlanOp(PlanAction.Skill, 1, 2962, 2670, CatchTime: target.CatchTime);
        var restore = replace with { Value = 2684, Extra = 2670, ExpectedPp = 1 };
        return new CustomPlan("诺格佩勒压1", BossId: 803648, Steps:
        [
            replace.ToStep("若木凰仪→萤光业焰；核对乾明四至4PP"),
            new PlanOp(PlanAction.Start, Value: 803648).ToStep("开战"),
            use.ToStep("萤光业焰"), use.ToStep("萤光业焰"), use.ToStep("萤光业焰"),
            new PlanOp(PlanAction.Escape).ToStep("逃跑"),
            restore.ToStep("还原若木凰仪；核对乾明四至实际1PP")
        ]);
    }
}
