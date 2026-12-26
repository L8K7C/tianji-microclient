namespace Tianji.Core.Combat;

internal static class MicroSkillPolicy
{
    public static bool IsXikeliDance(int species, ushort skill) => species == 3285 && skill == 3615;

    public static int MaxCasts(int species, ushort skill, int pp) =>
        pp == 0 ? 1 : IsXikeliDance(species, skill) ? 3 : pp < 0 ? 10 : pp;

    public static int? SettledPp(FightResult? result, uint account, int petSlot, int skillIndex)
    {
        if (result is null || skillIndex < 0) return null;
        return result.Blocks.Select(block => block.Value).OfType<AttackResInfo>()
            .SelectMany(attack => attack.AttackAffects)
            .LastOrDefault(affect => affect.IsPp && affect.Id == account && affect.Index == petSlot
                && skillIndex < affect.PpVar.Length)?.PpVar[skillIndex];
    }
}
