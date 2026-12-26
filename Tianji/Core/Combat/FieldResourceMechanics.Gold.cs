namespace Tianji.Core.Combat;

public sealed partial class FieldResourceMechanics
{
    public const uint Gold = 3332;
    public const string GoldKey = "field-resource/gold";
    private const uint GoldGuard = 3735, GoldFlower = 3736, GoldRainbow = 3737, GoldValley = 3738;
    private int _goldWeather;
    private bool _hasGold;

    private static void GainGold(Resource s, int low, int high)
    {
        s.Min = Math.Min(700, s.Min + low);
        s.Max = Math.Min(700, s.Max + high);
    }

    private void GoldWeather(AttackResInfo a)
    {
        if (a.Weather != 0 && _effects.Add($"gold-weather/{a.OffenseId}/{a.OffenseIndex}/{a.SkillId}/{a.Weather}/{a.SkillBgFlag}"))
            _goldWeather = a.SkillBgFlag == 0 ? 0 : a.Weather;
    }

    private void GoldCast(Pet p, AttackResInfo a)
    {
        var s = Ensure(p)!;
        var sp = Find(p)!;
        int hp = _hp.GetValueOrDefault(p);
        if (a.SkillId == GoldGuard && !a.IsMiss) s.GoldGuardUntil = _round + 6;
        if (a.SkillId == GoldValley && (a.Weather == 9 || !a.IsMiss && hp > 0 && hp == sp.MaxHp))
            GainGold(s, 100, 100);
        if (a.SkillId != GoldFlower || a.IsMiss) return;
        int other = _hp.GetValueOrDefault(new(a.DefenseId, a.DefenseIndex));
        if (hp <= 0 || other <= 0) GainGold(s, 0, 100);
        else if (hp < other) GainGold(s, 100, 100);

        // 花影先按分支加灵力，再回60+灵力/5。芬芳环境本身的回血在本招固伤之后。
        var heal = a.AttackAffects.TakeWhile(f => !(f.Id == a.DefenseId && f.Index == a.DefenseIndex && f.HpVar.HpV < 0))
            .FirstOrDefault(f => f.Id == p.Uin && f.Index == p.Index && f.HpVar.HitTimes > 0 && f.HpVar.HpV > 0);
        if (heal == null || !ResourceHealingEvidence.HasUnclippedAmount(hp, sp.MaxHp, heal.HpVar)
            || FlatHealingMechanics.MayChangeBeforeHealing(model, _healingFrame, a)
            || ResourceHealingEvidence.StablePercent(a.MyDetreat, sp.HealingRate) is not int rate
            || ResourceHealingEvidence.FlatReduction(sp, _healingFrame, a) is not int flat) return;
        if (ResourceHealingEvidence.ResourceBounds(heal.HpVar.HpV, 700, 5, 60, rate, flat) is { } bound
            && bound.Min <= s.Max && s.Min <= bound.Max)
        {
            s.Min = Math.Max(s.Min, bound.Min);
            s.Max = Math.Min(s.Max, bound.Max);
        }
    }

    private void GoldDamage(Pet actor, Pet target, AttackResInfo a, AttackAffect af)
    {
        GoldSpend(target, af.HpVar);
        if (actor.Uin == target.Uin || target != new Pet(a.DefenseId, a.DefenseIndex) || a.SkillType is not (1 or 5)
            || a.IsMiss || af.HpVar is not { HpV: < 0, HitTimes: > 0 } || Find(actor)?.Id != Gold
            || Blood(actor, 113) == 0 || !_resources.TryGetValue(actor, out var s)) return;
        var kind = ClassifyWheelHit(target, _resources.GetValueOrDefault(target), a, af);
        if (a.SkillId is GoldGuard or GoldFlower) return;
        var hits = a.AttackAffects.Where(f => f.Id == target.Uin && f.Index == target.Index
            && f.HpVar is { HitTimes: > 0, HpV: <= 0 }).ToArray();
        if (a.SkillId == GoldValley)
            kind = hits[0] == af ? WheelHit.Power : WheelHit.Fixed; // 灵曜追加固伤在主段之后
        else if (a.SkillId == GoldRainbow)
        {
            // 翠海自身的前置固伤与灵曜后置固伤都至多200，不能把两者算成威力段。
            var main = hits.Where(f => f.HpVar.HpV < -200 && f.HpVar.HitTimes == 1).ToArray();
            kind = main.Length == 1 ? (main[0] == af ? WheelHit.Power : WheelHit.Fixed)
                : hits.Length == 1 && af.HpVar.HpLeft > 0 ? WheelHit.Power : WheelHit.Unknown;
        }
        else if (kind == WheelHit.Power && hits.Length > 1)
            kind = WheelHit.Unknown;
        if (kind == WheelHit.Fixed) return;
        int damage = -(int)af.HpVar.HpV;
        int gain = damage * (_goldWeather == 16 ? 60 : 30) / 100;
        bool exact = kind == WheelHit.Power && Blood(actor, 113) == 2 && af.HpVar.HitTimes == 1;
        GainGold(s, exact ? Math.Min(200, gain) : 0, Math.Min(200 * af.HpVar.HitTimes, gain));
    }

    private void GoldSpend(Pet p, HpVar hit)
    {
        if (hit is not { HpV: < 0, HpLeft: > 0 } || Find(p) is not { Id: Gold, MaxHp: > 0 } sp
            || hit.HpLeft * 2 > sp.MaxHp || _field.GetValueOrDefault(p.Uin) != p.Index
            || !_resources.TryGetValue(p, out var s) || s.GoldGuardUntil < _round || s.GoldGuardUntil == 0) return;
        int cost = sp.MaxHp - hit.HpLeft;
        s.Min = hit.HitTimes > 1 ? 0 : Math.Max(0, s.Min - cost);
        s.Max = Math.Max(0, s.Max - cost);
    }

    private void GoldEndRound()
    {
        foreach (var (p, s) in _resources)
        {
            if (s.GoldGuardUntil < _round || s.GoldGuardUntil == 0 || _field.GetValueOrDefault(p.Uin) != p.Index
                || _hp.GetValueOrDefault(p) <= 0 || !_effects.Add($"gold-end/{p}")) continue;
            string? name = _catalog?.Weather(_goldWeather)?.Tooltip.Split('：')[0];
            if (_goldWeather is 0 or 21 or 100 || name?.EndsWith("天气", StringComparison.Ordinal) == true)
                GainGold(s, 100, 100);
            else if (_goldWeather != 16 && _goldWeather != 9 && name?.EndsWith("环境", StringComparison.Ordinal) != true)
                GainGold(s, 0, 100);
        }
    }
}
