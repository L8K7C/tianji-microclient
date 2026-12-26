namespace Tianji.Core.Combat;

public sealed partial class TimedTargetMechanics
{
    internal const string GarbleIcon = "garbled_code";
    private readonly Dictionary<(Pet Source, Pet Target), int> _garble = new();
    private readonly HashSet<Pet> _garbleMissing = new();

    private void ClearGarbleSource(Pet source)
    {
        _garbleMissing.Remove(source);
        if (_garble.Count == 0) return;
        foreach (var key in _garble.Keys.Where(k => k.Source == source).ToArray()) _garble.Remove(key);
    }

    private void ObserveGarble(AttackResInfo a, Pet source, Pet target, bool actual, bool ppOnly)
    {
        if (a.SkillType is not (1 or 5) || a.IsMiss || !actual || ppOnly
            || Find(source)?.Id != 3410 || !InField(source) || !InField(target) || target.Uin != Enemy(source.Uin)
            || !_uses.Add((source, a.SkillId))) return;
        if (a.SkillId == 3921)
        {
            var key = (source, target);
            _garble[key] = Math.Min(5, _garble.GetValueOrDefault(key) + 1);
        }
        else
        {
            foreach (var key in _garble.Keys.Where(k => k.Target.Uin == target.Uin && k.Target != target).ToArray())
                _garble.Remove(key);
        }
    }

    private void PublishGarble()
    {
        foreach (var (key, layers) in _garble)
        {
            if (Find(key.Target) is not { } sp || _hp.GetValueOrDefault(key.Target) <= 0) continue;
            string? count = !_garbleMissing.Contains(key.Source) || layers == 5 ? layers.ToString() : null;
            string summary = count is null ? "乱码" : $"乱码{count}段";
            sp.TalentDisplayMarks[Prefix + GarbleIcon] = new(GarbleIcon,
                summary + "\n艾拉换下或阵亡后清除。像素过山车命中时清除场下对手的乱码。",
                count, HoverOnly: false, Summary: summary) { Origin = MarkOrigin.Enemy, ResourceLayers = count is null ? null : layers };
        }
    }
}
