namespace Tianji.Core.Combat;

public sealed partial class TimedTargetMechanics
{
    internal const string ElectronIcon = "crystal_electron";
    private const uint Crystal = 3300, Jump = 3650, Coupling = 3651, Rotation = 3652;
    [Flags]
    private enum Charge { Ground = 1, Excited = 2, UsedOnce = 4, Unknown = 7 }
    private sealed record Electron(Pet Source, uint Until, bool UntilSwitch = false);
    private readonly Dictionary<Pet, Charge> _crystals = new();
    private readonly Dictionary<Pet, Electron> _electrons = new();
    private readonly Dictionary<Pet, Electron> _rotationTargets = new();
    private readonly Dictionary<Pet, int> _crystalFoeMoves = new();
    private readonly HashSet<Pet> _crystalActors = new();
    private readonly HashSet<(Pet Source, uint Skill, bool Carry)> _crystalUses = new();
    private readonly HashSet<Pet> _crystalEntryUnknown = new();
    private CombatCatalog? _crystalCatalog;
    private uint _crystalRound;

    private static Charge Energize(Charge state) =>
        (state & ~Charge.Ground) | (state.HasFlag(Charge.Ground) ? Charge.Excited : 0);

    private void ResetCrystal()
    {
        _crystals.Clear();
        _electrons.Clear();
        _crystalEntryUnknown.Clear();
        _rotationTargets.Clear();
        _crystalFoeMoves.Clear();
        _crystalUses.Clear();
        _crystalActors.Clear();
        _crystalCatalog = null;
        _crystalRound = 0;
    }

    private void BeginCrystal(CombatCatalog? catalog)
    {
        ResetCrystal();
        _crystalCatalog = catalog;
        foreach (var uid in new[] { model.MyUin, model.RivalUin })
            foreach (var sp in uid == model.MyUin ? model.MySpirits : model.RivalSpirits)
                if (sp.Id == Crystal)
                {
                    var p = new Pet(uid, (byte)sp.Index);
                    _crystals[p] = model.Round == 0 ? Charge.Ground : Charge.Unknown;
                    if (InField(p)) CrystalEntry(p);
                }
        if (_crystals.Count > 0) PublishCrystal();
    }

    private void CrystalEntry(Pet pet)
    {
        if (!_crystals.TryGetValue(pet, out var state)) return;
        var team = pet.Uin == model.MyUin ? model.MySpirits : model.RivalSpirits;
        bool missing = false;
        foreach (var bench in team.Where(sp => sp.Index != pet.Index))
        {
            var elements = _crystalCatalog?.Spirit(bench.Id)?.Features;
            if (elements?.Any(e => e is 4 or 17) == true)
            {
                _crystals[pet] = Energize(state);
                _crystalEntryUnknown.Remove(pet);
                return;
            }
            missing |= elements is not { Length: > 0 } || elements.Any(e => e is < 1 or > 21);
        }
        if (missing) _crystalEntryUnknown.Add(pet);
        else _crystalEntryUnknown.Remove(pet);
    }

    private void CrystalSwitch(Pet leaving, Pet entering)
    {
        if (_crystals.Count == 0) return;
        uint now = Math.Max(_round, _decision);
        if (_electrons.TryGetValue(leaving, out var held) && held.UntilSwitch) _electrons.Remove(leaving);
        foreach (var (target, mark) in _electrons.ToArray())
            if (mark.Source == leaving && !mark.UntilSwitch && mark.Until > now)
                _electrons[target] = mark with { UntilSwitch = true };
        if (_crystalEntryUnknown.Remove(leaving) && _crystals.TryGetValue(leaving, out var state))
            _crystals[leaving] = state | Energize(state);
        CrystalEntry(entering);
    }

    private void CrystalRound(uint round, CombatCatalog? catalog)
    {
        if (_crystals.Count == 0) return;
        if (catalog is not null && _crystalCatalog != catalog)
        {
            _crystalCatalog = catalog;
            foreach (var p in _crystalEntryUnknown.ToArray()) CrystalEntry(p);
        }
        if (round <= _crystalRound) return;
        if (round > _crystalRound + 1)
        {
            foreach (var p in _crystals.Keys.ToArray()) _crystals[p] = Charge.Unknown;
            _electrons.Clear();
        }
        _crystalRound = round;
        _crystalUses.Clear();
        _crystalActors.Clear();
        _crystalFoeMoves.Clear();
        _rotationTargets.Clear();
        foreach (var (target, mark) in _electrons.ToArray())
            if (!mark.UntilSwitch && mark.Until <= round) _electrons.Remove(target);
        if (model.State.WeatherId is 4 or 15 && model.State.WeatherEndRound > round)
            foreach (var p in _crystals.Keys.Where(InField).ToArray())
            {
                _crystals[p] = Energize(_crystals[p]);
                _crystalEntryUnknown.Remove(p);
            }
    }

    private void ObserveCrystal(AttackResInfo a, Pet source, Pet target, bool actual, bool ppOnly, bool carry)
    {
        if (!InField(source)) return;
        if (a.SkillType is >= 2 and <= 4) { _crystalActors.Add(source); return; }
        if (a.SkillType is not (1 or 5) || !actual || ppOnly) return;
        bool primary = a.SkillType == 1 && !carry && _crystalActors.Add(source);
        var skill = _crystalCatalog?.Skill(a.SkillId);
        if (primary && skill is not null)
        {
            _crystalFoeMoves[source] = skill.DamageType;
            if (skill.DamageType == 3 && _rotationTargets.TryGetValue(source, out var pending)
                && _electrons.GetValueOrDefault(source) == pending) _electrons.Remove(source);
        }
        if (!_crystals.TryGetValue(source, out var state) || target.Uin != Enemy(source.Uin) || !InField(target)
            || !primary && !carry || !_crystalUses.Add((source, a.SkillId, carry))) return;
        if (_crystalEntryUnknown.Remove(source)) state |= Energize(state);
        // 电荷跃迁两种天气是该次实际形态的独立回执，无须由护盾或当前 PP 倒推。
        if (a.SkillId == Jump && primary && a.SkillBgFlag == 6)
        {
            if (a.Weather == 18) state = Charge.Ground;
            if (a.Weather == 4)
            {
                var charged = state & ~Charge.Ground;
                state = charged != 0 ? charged : Charge.Excited | Charge.UsedOnce;
            }
        }
        if (primary && a.SkillId == Coupling && !a.IsMiss && !state.HasFlag(Charge.Ground))
            _electrons.TryAdd(target, new(source, _round + 3));
        if (primary && a.SkillId == Rotation && !a.IsMiss && _electrons.TryGetValue(target, out var electron))
        {
            if (_crystalFoeMoves.GetValueOrDefault(target) == 3) _electrons.Remove(target);
            else _rotationTargets[target] = electron;
        }
        var pet = Find(source)!;
        if (skill?.Property is 4 or 17 && a.SkillId is not (1305 or 1431 or Jump)
            && (a.SkillId is 1198 or 1647 or 2349 or Rotation
                || a.AttackAffects.Any(f => f.Id == target.Uin && f.Index == target.Index
                    && (f.HpVar.HpV < 0 || f.BuffVars.Count > 0 || f.ImmunityVars.Count > 0))))
        {
            Charge next = state & Charge.Ground;
            if (state.HasFlag(Charge.UsedOnce)) next |= Charge.Ground;
            if (state.HasFlag(Charge.Excited)) next |= Charge.UsedOnce;
            if (BloodRules.HasAwakenedTalent(pet, 105)) state = next;
            else if (source.Uin == model.RivalUin && pet.TalentId == 0) state |= next;
        }
        _crystals[source] = state;
    }

    private void PublishCrystal()
    {
        foreach (var (p, state) in _crystals)
        {
            if (Find(p) is not { } sp) continue;
            Charge possible = _crystalEntryUnknown.Contains(p) ? state | Energize(state) : state;
            string text = possible == Charge.Ground ? "基态·电子0层" :
                !possible.HasFlag(Charge.Ground) ? "激发态·电子1层" : "";
            if (text.Length > 0)
                sp.TalentDisplayMarks[Prefix + "crystal-state"] = new("crystal_state", text,
                    HoverOnly: true, Summary: text);
        }
        foreach (var (target, mark) in _electrons)
            if (_hp.GetValueOrDefault(target) > 0 && Find(target) is { } sp)
            {
                string duration = mark.UntilSwitch ? "换下失效" : $"剩{mark.Until - _crystalRound}回合";
                sp.TalentDisplayMarks[Prefix + ElectronIcon] = new(ElectronIcon,
                    $"电子1层·{duration}\n使用技能额外消耗1PP，受到电或机械系宠物的伤害提升25%。",
                    "1", HoverOnly: false, Summary: $"电子1层·{duration}") { Origin = MarkOrigin.Enemy };
            }
    }
}
