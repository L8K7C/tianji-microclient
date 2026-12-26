namespace Tianji.Core.Combat;

/// <summary>种子属于队友。种子之链每次登场重新发种，主动出威力招时按背包顺序拔一颗。</summary>
internal sealed class BraveSeedMarks(CombatModel model)
{
    internal const string Key = "brave_seed";
    internal const ushort Talent = 103;
    private static readonly TalentDisplayMark Seed = PetMarkDefinition.BraveSeed.Create(
        "勇猛种子\n这只宠物登场时，随机提升1级物攻或魔攻。\n种子之链的持有者主动使用威力技能后，从左到右拔掉一颗，吸取该队友80点精力（不致死）。",
        "勇猛种子", origin: MarkOrigin.Ally);

    private sealed class Team(SpiritState[] slots)
    {
        public SpiritState[] Slots { get; } = slots;
        public SpiritState? Active;
        public int ActiveIndex => Active?.Index ?? 0;
        public uint? ActedRound;

        public void ClearSeeds()
        {
            foreach (var pet in Slots) pet.TalentDisplayMarks.Remove(Key);
        }
    }

    private readonly Dictionary<uint, Team> _teams = new();
    private readonly MarkRoundReceipts _receipts = new();
    private uint _round;

    internal void Reset()
    {
        foreach (var team in _teams.Values) team.ClearSeeds();
        _teams.Clear();
        _receipts.Reset();
        _round = 0;
    }

    internal void Begin()
    {
        Track(model.MyUin, model.MySpirits, model.MyActiveIndex);
        Track(model.RivalUin, model.RivalSpirits, model.RivalActiveIndex);
    }

    private void Track(uint uid, List<SpiritState> pets, int active)
    {
        if (!pets.Any(p => BloodRules.HasAwakenedTalent(p, Talent))) return;
        var team = new Team(pets.Where(p => p.Id > 0 && p.Index is >= 1 and <= 6).OrderBy(p => p.Index).ToArray());
        _teams[uid] = team;
        Enter(team, active);
    }

    private static void Enter(Team team, int index)
    {
        if (team.ActiveIndex == index || team.Slots.FirstOrDefault(p => p.Index == index) is not { } next) return;
        team.Active = next;
        if (!BloodRules.HasAwakenedTalent(next, Talent)) return;
        // 101035 R26、R29：两只已阵亡的队友也各占一次拔种顺序。
        foreach (var ally in team.Slots)
            if (ally.Index != index) ally.TalentDisplayMarks[Key] = Seed;
    }

    internal void OnReplace(ReplaceSpirit change)
    {
        if (_teams.TryGetValue(change.Id, out var team)) Enter(team, change.NewIndex);
    }

    internal void ObserveRound(FightResult frame, CombatCatalog? catalog, Func<AttackResInfo, int, bool> isCarry)
    {
        if (_teams.Count == 0 || frame.Round < _round || frame.Round < model.Round) return;
        if (frame.Round - _round > 1)
            foreach (var team in _teams.Values) team.ClearSeeds();
        _round = frame.Round;
        foreach (var (block, order) in _receipts.Read(frame))
        {
            if (block.Value is not AttackResInfo a) continue;
            _teams.TryGetValue(a.OffenseId, out var acting);
            if (a.SkillType == CombatSession.SkillTypeChangeSpirit)
            {
                if (acting is null || a.SkillId is < 1 or > 6) continue;
                Enter(acting, model.AttackActiveIndex(a, a.OffenseId, acting.ActiveIndex));
                if (a.OffenseIndex == a.SkillId) acting.ActedRound = frame.Round;
                continue;
            }
            if (a.SkillType == CombatSession.SkillTypeUseItem)
            {
                if (acting is not null) acting.ActedRound = frame.Round;
                continue;
            }
            if (a.SkillType != CombatSession.SkillTypeSkill || a.SkillId == 0 || isCarry(a, order)
                || frame.ReportCutoff?.AllowsCast(order, a.OffenseId, a.OffenseIndex, a.SkillId) == false
                || a.OffenseId == model.MyUin && model.ContinuationActions.ConfirmedOtherSkill(frame.Round, a.OffenseIndex, a.SkillId)
                || !(GuardFormulaObserver.Execution(a) || a.AttackAffects.Any(f => f.HasAllHp))) continue;

            if (a.DefenseId != a.OffenseId && _teams.TryGetValue(a.DefenseId, out var defending))
                Enter(defending, model.AttackActiveIndex(a, a.DefenseId, defending.ActiveIndex));
            if (acting is null || acting.ActedRound == frame.Round) continue;
            Enter(acting, model.AttackActiveIndex(a, a.OffenseId, acting.ActiveIndex));
            if (acting.Active is null || acting.ActiveIndex != a.OffenseIndex) continue;
            acting.ActedRound = frame.Round;
            if (!BloodRules.HasAwakenedTalent(acting.Active, Talent)) continue;
            if (catalog?.Skill(a.SkillId) is not { } skill)
            {
                acting.ClearSeeds();
                continue;
            }
            if (skill.DamageType is not (1 or 2)) continue;
            var first = acting.Slots.FirstOrDefault(p => p != acting.Active && p.TalentDisplayMarks.ContainsKey(Key));
            first?.TalentDisplayMarks.Remove(Key);
        }
    }
}
