namespace Tianji.Core.Combat;

/// <summary>奥德诺压防控的选目标及原队友血量验收；不发包、不回血、不改技能。</summary>
public static class AodenuoSuppression
{
    public const int Species = 3220;
    public const ushort Skill = 0x0D37; // 震引明光
    public const uint PpBoss = 0xC4340;

    /// <summary>保持旧压防控的顺序：先按队伍位，再按每只的受支持技能优先级。</summary>
    public static TeamPet? SelectedTarget(IEnumerable<TeamPet> team) => team.OrderBy(p => p.Slot)
        .FirstOrDefault(p => p.Skills.Any(s => s.Id is 0x0A7A or Skill or 0x0981));

    public static bool NeedsIsolation(TeamPet pet) =>
        !pet.Skills.Any(s => s.Id == 0x0A7A) && pet.Skills.Any(s => s.Id == Skill);

    public static int Pp(TeamPet pet) => pet.Skills.FirstOrDefault(s => s.Id == Skill) is { Id: Skill } skill ? skill.Pp : -1;

    public static RoutineGate CheckTeam(IReadOnlyList<TeamPet> team, OneHpPetKey target)
    {
        if (team.Count is < 1 or > 6 || team.Any(p => p.CatchTime == 0 || p.Species <= 0) ||
            team.Select(OneHpPetKey.Of).Distinct().Count() != team.Count ||
            !team.OrderBy(p => p.Slot).Select(p => p.Slot).SequenceEqual(Enumerable.Range(1, team.Count)))
            return RoutineGate.Block("背包实例或队伍顺序不完整，请刷新后再压防控。");
        if (team.Any(p => p.BagHp is null || p.BagMaxHp is null or 0 || p.BagHp > p.BagMaxHp))
            return RoutineGate.Block("未读到全部队友的有效精力，未执行压防控，请刷新背包。");
        var pet = team.SingleOrDefault(p => OneHpPetKey.Of(p) == target);
        if (pet is null || !NeedsIsolation(pet) || Pp(pet) < 0)
            return RoutineGate.Block("奥德诺实例或【震引明光】已变化，请手动配置技能并刷新后重试。");
        return RoutineGate.Pass;
    }

    /// <summary>原队伍逐只归位；只允许目标精力变化，其他宠包括原本非满血者都须保持原值。</summary>
    public static bool TeammatesUnchanged(IReadOnlyList<TeamPet> before, IReadOnlyList<TeamPet> after, OneHpPetKey target)
    {
        if (CheckTeam(before, target).Blocked || CheckTeam(after, target).Blocked || !PressureOneHp.HasExactRoster(after,
                before.OrderBy(p => p.Slot).Select(OneHpPetKey.Of).ToArray())) return false;
        return before.Where(p => OneHpPetKey.Of(p) != target).All(p =>
        {
            var current = after.Single(pet => OneHpPetKey.Of(pet) == OneHpPetKey.Of(p));
            return current.BagHp == p.BagHp && current.BagMaxHp == p.BagMaxHp;
        });
    }

    public static bool UsedOnce(TeamPet before, TeamPet after) => before.CatchTime != 0 &&
        OneHpPetKey.Of(before) == OneHpPetKey.Of(after) && Pp(before) > 0 && Pp(after) == Pp(before) - 1;
}
