namespace Tianji.Core.Combat;

public sealed partial class FieldResourceMechanics
{
    internal const ushort SlyTalent = 70;
    internal const string SlyKey = "field-resource/sly";
    private bool _hasSly;

    private sealed class SlyState
    {
        public int Min, Max;
        public bool Entered, MayHaveEntered;
        public AttackAffect? PairedHit;
        public int Heal;

        public void Enter()
        {
            if (Entered) return;
            Entered = true;
            Min = MayHaveEntered ? 0 : 3;
            Max = 3;
        }
    }

    private void ObserveSly(Pet actor, Pet recipient, AttackResInfo a, AttackAffect af)
    {
        if (a.SkillType is not (1 or 5) || a.IsMiss || af.HpVar.HitTimes == 0
            || actor.Uin == a.DefenseId) return;
        var target = new Pet(a.DefenseId, a.DefenseIndex);
        if (_field.GetValueOrDefault(target.Uin) != target.Index) return;
        var attacker = _resources.GetValueOrDefault(actor)?.Sly;
        var defender = _resources.GetValueOrDefault(target)?.Sly;
        if (attacker == null && defender == null) return;
        if (af.HpVar.HpV > 0)
        {
            // 211041、130114：这几招的血脉小额回血紧挨着抵抗威力段，技能自身回血在其后。
            var owner = recipient == actor ? attacker : recipient == target ? defender : null;
            if (owner == null || af.HpVar.HpV > 3 || a.SkillId is not (1452 or 2542 or 3243 or 3676)
                || Find(recipient) is not { } sp || !ResourceHealingEvidence.HasUnclippedAmount(_hp.GetValueOrDefault(recipient), sp.MaxHp, af.HpVar)
                || ResourceHealingEvidence.StablePercent(recipient == actor ? a.MyDetreat : a.OtherDetreat, sp.HealingRate) != 100
                || ResourceHealingEvidence.FlatReduction(sp, _healingFrame, a) != 0
                || FlatHealingMechanics.MayChangeBeforeHealing(model, _healingFrame, a)) return;
            owner.PairedHit = a.AttackAffects.SkipWhile(f => !ReferenceEquals(f, af)).Skip(1)
                .FirstOrDefault(f => f.HpVar.HitTimes > 0);
            owner.Heal = af.HpVar.HpV;
            return;
        }
        if (recipient != target || af.RestrainType is not (-3 or -2 or 2 or 3)) return;
        var kind = ClassifyWheelHit(target, _resources.GetValueOrDefault(target), a, af);
        if (a.SkillId is 2542 or 3230 or 3243 or 3676)
        {
            var hits = a.AttackAffects.Where(f => f.Id == target.Uin && f.Index == target.Index && f.HpVar is { HitTimes: > 0, HpV: <= 0 }).ToArray();
            // 物换与凌阵先威力再追加固伤，岩雷只波及场下，设伏先天气固伤再威力。
            kind = ReferenceEquals(a.SkillId == 3243 ? hits[^1] : hits[0], af)
                ? (a.SkillId == 3243 && hits.Length == 1 && af.HpVar.HpLeft == 0 ? WheelHit.Unknown : WheelHit.Power)
                : WheelHit.Fixed;
        }
        if (kind == WheelHit.Fixed) return;
        if (af.RestrainType < 0)
        {
            GainSly(attacker, af, kind);
            GainSly(defender, af, kind);
        }
        else if (defender != null && kind == WheelHit.Power && af.HpVar is { HitTimes:1, HpV: < -100 }
            && a.SkillId is 602 or 1452 or 2413 or 2542 or 3243 or 3676)
        {
            // 这几招的正常威力段没有无视限伤；打穿100说明这一段结算时已经无印记。
            defender.Min = defender.Max = 0;
        }
        else if (defender != null && (af.HpVar.HpV == -100
            || af.HpVar.HpV is <= 0 and > -100 && (af.HpVar.HpLeft == 0 || Find(target)?.Shield > 0 || a.OtherProxy > 0)
            || af.HpVar.HitTimes > 1))
        {
            defender.Min = Math.Max(0, defender.Min - af.HpVar.HitTimes);
            // 按实际受击飘字计数：单段克制威力伤害 -100 当场扣一层。
            if (kind == WheelHit.Power && af.HpVar is { HitTimes: 1, HpV: -100 })
                defender.Max = Math.Max(0, defender.Max - 1);
        }
    }

    private static void GainSly(SlyState? s, AttackAffect af, WheelHit kind)
    {
        if (s == null) return;
        if (kind == WheelHit.Power) s.Min = Math.Min(3, s.Min + 1);
        s.Max = Math.Min(3, s.Max + af.HpVar.HitTimes);
        if (ReferenceEquals(s.PairedHit, af) && s.Heal >= s.Min && s.Heal <= s.Max && af.HpVar.HitTimes == 1)
            s.Min = s.Max = s.Heal;
        s.PairedHit = null;
    }
}
