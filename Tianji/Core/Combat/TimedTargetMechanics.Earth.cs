namespace Tianji.Core.Combat;

public sealed partial class TimedTargetMechanics
{
    internal const string HatredIcon = "earth_hatred";
    private const uint MoonKing = 2559, SunKing = 2560, StarMoon = 2034, HolyFlame = 2040;
    private readonly Dictionary<Pet, uint> _starMoonStarts = new();
    private readonly Dictionary<Pet, int[]> _moonStages = new();
    private readonly HashSet<Pet> _earthActed = new();
    private Pet? _firstHatredTarget;
    private bool _hasHatred, _unknownFirstHatred, _watchEarth;

    private void ResetEarth()
    {
        _starMoonStarts.Clear();
        _moonStages.Clear();
        _earthActed.Clear();
        _firstHatredTarget = null;
        _hasHatred = _unknownFirstHatred = false;
        _watchEarth = false;
    }

    private void BeginEarth()
    {
        foreach (uint uid in new[] { model.MyUin, model.RivalUin })
            foreach (var sp in uid == model.MyUin ? model.MySpirits : model.RivalSpirits)
                if (sp.Id == MoonKing) _moonStages[new(uid, (byte)sp.Index)] = (int[])sp.Stages.Clone();
        _watchEarth = _moonStages.Count > 0;
    }

    private void ObserveEarth(AttackResInfo a, Pet source, Pet target)
    {
        bool sourceOnField = InField(source);
        bool targetOnField = target.Uin == Enemy(source.Uin) && InField(target);
        bool first = a.SkillType == 1 && sourceOnField && Actual(a) && !CombatModel.IsPpOnlySupplement(a)
            && _earthActed.Add(source);
        if (sourceOnField && targetOnField && a.SkillId == HolyFlame && a.SkillType == 1 && !a.IsMiss
            && Find(source)?.Id == SunKing && _firstHatredTarget == target && _hasHatred
            && a.AttackAffects.Any(f => f.Id == target.Uin && f.Index == target.Index && !f.IsPp && f.HpVar.HitTimes > 0))
            _hasHatred = false;

        bool moon = sourceOnField && Find(source)?.Id == MoonKing && a.SkillId == StarMoon
            && a.SkillType is 1 or 5 && !a.IsMiss;
        bool inWindow = _starMoonStarts.TryGetValue(source, out uint start)
            && _round > start && _round - start < 5;
        bool manual = a.SkillType == 1 && source.Uin == model.MyUin
            && model.ContinuationActions.Matches(_round, source.Index, StarMoon);
        bool selfReceipt = moon && a.AttackAffects.Any(f => f.Id == source.Uin && f.Index == source.Index
            && (f.HpVar.HitTimes > 0 || f.BuffVars.Count > 0 || f.ImmunityVars.Count > 0));
        // 193408 R34 的 type1 是同一回合另一招之后的次段回血，不能再次开启五回合窗口。
        bool opening = selfReceipt && a.SkillType == 1 && (a.MyImbuff & 0x8000) != 0
            && (manual || first && !inWindow);
        if (opening) _starMoonStarts[source] = _round;
        bool cleansed = false;
        foreach (var f in a.AttackAffects)
        {
            var pet = new Pet(f.Id, f.Index);
            if (UpdateMoonStages(pet, f.ProVars) && pet == source) cleansed = true;
        }
        if (moon && inWindow && !opening && targetOnField && cleansed && !_unknownFirstHatred)
        {
            _firstHatredTarget ??= target;
            if (_firstHatredTarget == target) _hasHatred = true;
        }
    }

    private bool UpdateMoonStages(Pet pet, SpiritProps delta)
    {
        if (!_moonStages.TryGetValue(pet, out var stages) || model.State.HolyLocked(pet.Uin)) return false;
        ReadOnlySpan<int> changes = [delta.Pa, delta.Pd, delta.Ma, delta.Md, delta.Ve, delta.Sp, delta.Dp];
        bool cleared = false;
        for (int i = 0; i < changes.Length; i++)
        {
            int before = stages[i];
            stages[i] = Math.Clamp(before + changes[i], i == 5 ? -12 : -6, 6);
            cleared |= before < 0 && stages[i] == 0;
        }
        return cleared;
    }

    private void EarthBuff(BuffAffect b)
    {
        UpdateMoonStages(new(b.Id, b.Index), b.ProVars);
        if (b.Other is { } other) UpdateMoonStages(new(other.Id, other.Index), other.ProVars);
    }

    private void SyncEarthStages(FightResult f)
    {
        if (f.CombatResInfo is null || f.Spirit0Uid == f.Spirit1Uid
            || !f.Blocks.Any(b => b.Value is AttackResInfo or BuffAffect)) return;
        Set(f.Spirit0Uid, f.Spirit0Base);
        Set(f.Spirit1Uid, f.Spirit1Base);
        void Set(uint uid, SpiritProps8 p)
        {
            var pet = new Pet(uid, _field.GetValueOrDefault(uid));
            if (Find(pet)?.Id == MoonKing) _moonStages[pet] = [p.Pa, p.Pd, p.Ma, p.Md, p.Ve, p.Sp, p.Dp];
        }
    }

    private void PublishHatred()
    {
        if (_hasHatred && _firstHatredTarget is { } pet && _hp.GetValueOrDefault(pet) > 0 && Find(pet) is { } sp)
            sp.TalentDisplayMarks[Prefix + HatredIcon] = new(HatredIcon,
                "仇恨\n全场仅一个，绑定首次中标的宠物。圣辉地焰对它触发仇恨斩杀并消耗标记。",
                HoverOnly: false, Summary: "仇恨") { Origin = MarkOrigin.Enemy };
    }
}
