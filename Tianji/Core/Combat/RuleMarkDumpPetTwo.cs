namespace Tianji.Core.Combat;

internal static class RuleMarkDumpPetTwo
{
    // Read the same structured state as the client. Keep open intervals out of the corpus.
    internal static Dictionary<string, object>? Read(CombatRules rules, uint owner, SpiritState pet,
        string key, TalentDisplayMark mark)
    {
        var fields = new Dictionary<string, object>();
        switch (key)
        {
            case PanlongMechanics.Key when mark.Panlong is { } resource:
                if (resource.AttackMin == resource.AttackMax) fields["attackLayers"] = resource.AttackMin;
                if (resource.DefenseMin == resource.DefenseMax) fields["defenseLayers"] = resource.DefenseMin;
                if (resource.AttackStageMin == resource.AttackStageMax) fields["attackStage"] = resource.AttackStageMin;
                break;
            case "panlong/seal" when rules.Panlong.HasSeal(owner, (byte)pet.Index) is bool seal:
                fields["sealed"] = seal;
                break;
            case FieldResourceMechanics.RabbitKey when mark.TimeWheel is { } wheel && wheel.Max == wheel.Min:
                fields["wheel"] = wheel.Min;
                break;
            case FieldResourceMechanics.DeerKey when BloodRules.HasAwakenedTalent(pet, 36)
                && rules.FieldResources.Read(owner, (byte)pet.Index) is { } aura && aura.Min == aura.Max:
                fields["aura"] = aura.Min;
                break;
            case "computation/self" when rules.Computation.ExactCount(owner, (byte)pet.Index) is int count:
                fields["count"] = count;
                break;
            case "time_rewind/self":
                var counters = rules.TimeRewind.ExactCounters(owner, (byte)pet.Index);
                if (counters.Left is int left) fields["rewindsLeft"] = left;
                if (counters.Harmony is int harmony) fields["harmony"] = harmony;
                break;
            case "twin/self" when rules.TwinIce.Read(owner, (byte)pet.Index) is { } twin:
                if (twin.Min == twin.Max) fields["crystals"] = twin.Min;
                fields["iceTargets"] = twin.Ice;
                break;
            case "refraction/self" when rules.Refraction.Read(owner, (byte)pet.Index) is { } light:
                if (light.GlowMin == light.GlowMax && light.GlowMin >= 0) fields["glow"] = light.GlowMin;
                if (light.TimesMin == light.TimesMax) fields["refractions"] = light.TimesMin;
                break;
            case SatietyMechanics.DisplayKey when rules.Satiety.Read(owner, (byte)pet.Index) is { } satiety && satiety.Min == satiety.Max:
                fields["satiety"] = satiety.Min;
                break;
            case MirrorPhoenixMechanics.SelfKey when rules.MirrorPhoenix.Read(owner, (byte)pet.Index) is { } phoenix:
                if (phoenix.RevivedMin == phoenix.RevivedMax) fields["revivals"] = phoenix.RevivedMin;
                break;
            case FieldResourceMechanics.FoxKey when BloodRules.HasAwakenedTalent(pet, 47)
                && rules.FieldResources.Read(owner, (byte)pet.Index) is { } fox && fox.Min == fox.Max:
                fields["tails"] = fox.Min;
                break;
            case FieldResourceMechanics.GoldKey when rules.FieldResources.Read(owner, (byte)pet.Index) is { } gold && gold.Min == gold.Max:
                fields["spirit"] = gold.Min;
                break;
            case FieldResourceMechanics.SlyKey when rules.FieldResources.ExactSly(owner, (byte)pet.Index) is int layers:
                fields["layers"] = layers;
                break;
        }
        return fields.Count == 0 ? null : fields;
    }
}

public sealed partial class FieldResourceMechanics
{
    internal int? ExactSly(uint owner, byte index) =>
        _resources.TryGetValue(new(owner, index), out var s) && s.Sly is { Entered: true } sly && sly.Min == sly.Max
            ? sly.Min : null;
}
