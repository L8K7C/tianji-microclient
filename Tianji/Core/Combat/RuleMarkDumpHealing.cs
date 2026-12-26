namespace Tianji.Core.Combat;

internal static class RuleMarkDumpHealing
{
    internal static object? Read(CombatRules rules, uint owner, SpiritState pet, string key)
    {
        if (key == FlightDanceMechanics.DanceKey && rules.FlightDance.ReadDance(owner, (byte)pet.Index) is { Known: true } dance)
            return new { layers = dance.Layers };
        if (key.StartsWith("moon/healing/", StringComparison.Ordinal)) return rules.MoonFlux.ReadReduction(key);
        if (key == "permanent-target/earth-healing") return rules.PermanentTargets.ReadReduction(owner, pet.Index);
        if (key.StartsWith(PercentageHealingMechanics.Prefix, StringComparison.Ordinal))
            return rules.PercentageHealing.ReadReduction(owner, pet.Index, key);
        if (key.StartsWith(HealingBlockMechanics.Prefix, StringComparison.Ordinal)) return rules.HealingBlock.ReadReduction(key);
        if (key.StartsWith("flat-healing/", StringComparison.Ordinal)) return rules.FlatHealing.ReadReduction(key);
        return null;
    }

    // Maximum HP gain allowed by a confirmed effect. Zero is a confirmed prohibition.
    // The server's coefficient byte is not a cap, including when its raw value is zero.
    internal static uint? ReadCap(CombatRules rules, uint owner, SpiritState pet) =>
        rules.HealingBlock.ConfirmedBlock(owner, pet.Index) ? 0u : null;
}

// A reduction applies to the named recipient in the enclosing pet record. Effects
// from different casters remain independent even when the server reports one total rate.
internal sealed record RecoverySource(uint source, byte sourceIndex, uint skill,
    uint? remaining = null, int? flatDelta = null, int? percentDelta = null,
    uint? starts = null, uint? cap = null, bool? nextHeal = null);
