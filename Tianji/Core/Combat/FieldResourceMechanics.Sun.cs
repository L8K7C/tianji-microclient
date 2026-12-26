namespace Tianji.Core.Combat;

public sealed partial class FieldResourceMechanics
{
    private const uint SunDragon = 3353, DragonScales = 3782, MountainStrike = 3783;
    internal const string SunKey = "field-resource/sun";

    private sealed class SunState
    {
        public uint GuardEnd, ExtraStart, ExtraEnd;
        public readonly HashSet<byte> Abnormal = new();
        public readonly HashSet<(Pet Actor, uint Skill, byte Effect)> Seen = new();
        public void BeginRound(SpiritState pet)
        {
            Seen.Clear();
            Abnormal.Clear();
            foreach (var b in pet.Buffs)
                if (BuffNames.Status(b.Id).Length != 0) Abnormal.Add(b.Id);
        }
    }
    private readonly Dictionary<Pet, SunState> _sun = new();
    private SunState Sun(Pet p)
    {
        if (!_sun.TryGetValue(p, out var s))
        {
            _sun[p] = s = new();
            if (Find(p) is { } sp) s.BeginRound(sp);
        }
        return s;
    }

    private static bool Bleed(ushort id) => id is 3 or 5 or 6 or 9 or 10;
    private static void GainSun(Resource r, int min, int max)
    {
        r.Min = Math.Min(3, r.Min + min);
        r.Max = Math.Min(3, r.Max + max);
    }

    private void ObserveSun(AttackResInfo a, Pet source, Pet target, bool active, bool executed)
    {
        if (_field.GetValueOrDefault(source.Uin) != source.Index || source.Uin == target.Uin) return;
        bool ownDragon = Find(source)?.Id == SunDragon;
        if (!ownDragon && Find(target)?.Id != SunDragon) return;
        if (_field.GetValueOrDefault(target.Uin) != target.Index) return;
        if (ownDragon && executed)
        {
            ObserveDragonAction(a, source, target, active);
            if (Sun(source).GuardEnd > _round && _hp.GetValueOrDefault(target) > 0
                && a.AttackAffects.Any(f => f.Id == target.Uin && f.Index == target.Index
                    && f.HpVar is { HitTimes: > 0, HpV: < 0, HpLeft: 0 }))
            {
                var resource = Ensure(source)!;
                resource.Min = resource.Max = 3;
            }
        }
        if (Find(target)?.Id == SunDragon && executed) ObserveDragonControl(a, source, target, active);
        foreach (var f in a.AttackAffects)
            if (_sun.TryGetValue(new(f.Id, f.Index), out var s))
                foreach (var b in f.BuffVars.Where(b => BuffNames.Status(b.Id).Length != 0))
                    if (b.BuffType == 1) s.Abnormal.Add(b.Id);
                    else if (b.BuffType == 2) s.Abnormal.Remove(b.Id);
    }

    private void ObserveDragonAction(AttackResInfo a, Pet source, Pet target, bool active)
    {
        var s = Sun(source);
        var r = Ensure(source)!;
        if (active && a.SkillId == DragonScales) s.GuardEnd = _round + 5;
        if (a.SkillId != MountainStrike || a.IsMiss) return;
        bool extraReceipt = a.AttackAffects.Where(f => f.Id == source.Uin && f.Index == source.Index)
            .Any(f => f.BuffVars.Any(b => b.BuffType == 1 && Bleed(b.Id))
                || f.ImmunityVars.Any(i => i.ImmunityType == 2 && Bleed(i.TypeId)));
        bool extra = extraReceipt || s.ExtraStart < _round && s.ExtraEnd >= _round && !active;
        if (extra && s.Abnormal.Count == 0 && s.Seen.Add((source, MountainStrike, 0)))
            GainSun(r, 1, 1);
        else if (active && !extra && _actors.Contains(target.Uin))
        {
            s.ExtraStart = _round;
            s.ExtraEnd = _round + (uint)(1 + r.Max / 2);
        }
        // 131332 R38/R42 各有独立的20点自疗。只采一笔归属明确、系数稳定且未被截断的回血。
        var heals = a.AttackAffects.Where(f => f.Id == source.Uin && f.Index == source.Index
            && f.HpVar is { HitTimes: 1, HpV: > 0 }).ToArray();
        var pet = Find(source)!;
        if (heals.Length == 1 && a.AttackAffects.Any(f => f.Id == target.Uin && f.Index == target.Index && f.HpVar.HitTimes > 0)
            && ResourceHealingEvidence.HasUnclippedAmount(_hp.GetValueOrDefault(source), pet.MaxHp, heals[0].HpVar)
            && ResourceHealingEvidence.StablePercent(a.MyDetreat, pet.HealingRate) is int percent
            && ResourceHealingEvidence.FlatReduction(pet, _healingFrame, a) == 0
            && !FlatHealingMechanics.MayChangeBeforeHealing(model, _healingFrame, a))
        {
            var exact = Enumerable.Range(1, 3).Where(n => 20 * n * percent / 100 == heals[0].HpVar.HpV).ToArray();
            if (exact.Length == 1) r.Min = r.Max = exact[0];
        }
    }

    private void ObserveDragonControl(AttackResInfo a, Pet source, Pet target, bool active)
    {
        var s = Sun(target);
        if (s.GuardEnd <= _round) return;
        var r = Ensure(target)!;
        var receipts = a.AttackAffects.Where(f => f.Id == target.Uin && f.Index == target.Index).ToArray();
        var controls = receipts.SelectMany(f => f.ImmunityVars)
            .Where(i => i.ImmunityType == 2 && i.TypeId <= byte.MaxValue && BuffNames.IsControl((byte)i.TypeId))
            .Select(i => (byte)i.TypeId).Distinct().ToArray();
        foreach (byte id in controls)
            if (s.Seen.Add((source, a.SkillId, id))) GainSun(r, 1, 1);
        if (controls.Length != 0 || a.IsMiss || !active) return;
        // 有些控制直接转换，没有单独的免疫回执。已核两招的首段必尝试控制。
        if (a.SkillId is 3676 or 3814)
        {
            byte control = a.SkillId == 3676 ? (byte)11 : (byte)4;
            if (s.Seen.Add((source, a.SkillId, control))) GainSun(r, 1, 1);
            return;
        }
        string description = _catalog?.Skill(a.SkillId)?.Description ?? "";
        bool converted = receipts.Any(f => f.BuffVars.Any(b => b.BuffType == 1 && Bleed(b.Id)));
        if (a.SkillId == 3493 && converted)
        {
            // 沉睡失败后再恐惧，转化时可能依次替换两种掉血状态。
            int added = receipts.Sum(f => f.BuffVars.Count(b => b.BuffType == 1 && Bleed(b.Id)));
            if (s.Seen.Add((source, a.SkillId, 0))) GainSun(r, Math.Min(2, added), 2);
        }
        else if (description.Length > 0 && System.Text.RegularExpressions.Regex.IsMatch(description,
            @"(?:沉睡|睡眠|麻醉|冰冻|混乱|恐惧|迷惑|束缚)对手|(?:令|使|让)对手.{0,8}(?:沉睡|睡眠|麻醉|冰冻|混乱|恐惧|迷惑|束缚)")
            && s.Seen.Add((source, a.SkillId, 0)))
        {
            // 条件控制及本身可直接施加掉血异常的技能，单凭技能名或新增中毒不足以判实。
            GainSun(r, 0, 3);
        }
    }

}
