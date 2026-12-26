namespace Tianji.Core.Combat;

internal static class RuleMarkDumpPetOne
{
    internal static Dictionary<string, object>? Read(CombatRules rules, uint owner, SpiritState pet, string key)
    {
        var fields = new Dictionary<string, object>();
        var index = (byte)pet.Index;
        switch (key)
        {
            case "morpheus/self" when rules.Morpheus.Read(owner, index) is { } state:
                if (state.Min == state.Max) fields["colors"] = state.Min;
                if (state.Energy is int energy) fields["energy"] = energy;
                break;
            case "yak/self" when rules.YakRage.Read(owner, index) is { } rage:
                if (rage.Min == rage.Max) fields["rage"] = rage.Min;
                if (rage.FlamesMin == rage.FlamesMax) fields["flames"] = rage.FlamesMin;
                break;
            case "sand_gold/self" when rules.SandGold.ConfirmedGold(owner, index) is int gold:
                fields["gold"] = gold;
                break;
        }
        return fields.Count > 0 ? fields : null;
    }
}
