namespace Tianji.Core.Combat;

/// <summary>远信遗音的阵亡队友 PP 筛选与服务器提示性回复。</summary>
public static class MedeaMechanics
{
    public const ushort DrainSkill = 2648;
    public static bool IsMedea(uint species) => species is 2928 or 12582 or 12583;
    private static bool Protected(uint skill) => PpImmunity.Contains(skill) || NonDeletableStore.Contains((int)skill);

    private static bool RestoresLamentPp(int remain, int max) => remain > 0 && max > 0 && remain >= max / 2;

    public static bool Backlash(SpiritState caster, int totalDeaths) =>
        caster.MedeaMarks >= 1 && (caster.MedeaMarks >= 6 || caster.MedeaMarks >= totalDeaths);

    public static (int Remain, int Max) DrainablePp(SpiritState spirit, CombatCatalog? catalog)
    {
        int remain = 0, max = 0;
        for (int i = 0; i < spirit.SkillIds.Length && i < spirit.Pps.Length; i++)
        {
            var skill = catalog?.Skill(spirit.SkillIds[i]);
            if (skill is null || skill.PpMax <= 0 || Protected(skill.Id))
                continue;
            remain += Math.Min(spirit.Pps[i], skill.PpMax);
            max += skill.PpMax;
        }
        return (remain, max);
    }

    /// <summary>阵亡卡蓝条的化奶余量。只有可汲取技能的读数会影响结果。</summary>
    public static int? CorpseDrainPercent(SpiritState spirit, CombatCatalog? catalog)
    {
        if (!spirit.Died) return null;
        for (int slot = 0; slot < spirit.SkillIds.Length; slot++)
        {
            ushort id = spirit.SkillIds[slot];
            if (id == 0) return null; // 未揭示的技能可能改变分母。
            if (!Protected(id) && (spirit.KnownPpAt(slot) is null || catalog?.Skill(id) is not { PpMax: > 0 }))
                return null;
        }
        var (remain, max) = DrainablePp(spirit, catalog);
        return max > 0 ? 100 * remain / max : 0;
    }

    /// <summary>返回本方唯一确认的汲取目标中能回复怅语别吟 PP 的队列下标。</summary>
    public static int PickConversionCorpse(BattleState state, CombatCatalog? catalog, bool mine = true)
    {
        var team = state.SpiritsOf(mine);
        int deaths = state.MySpirits.Count(s => s.Died) + state.RivalSpirits.Count(s => s.Died);
        bool usable = team.Any(s => IsMedea(s.Id) && !s.Died && !Backlash(s, deaths)
            && s.KnownPpAt(Array.IndexOf(s.SkillIds, DrainSkill)) > 0);
        if (!usable) return -1;
        var candidates = new List<(int Index, int Minimum, int Maximum, int? Capacity)>();
        for (int i = 0; i < team.Count; i++)
        {
            var spirit = team[i];
            if (!spirit.Died || spirit.Index == state.ActiveIndexOf(mine)) continue;
            int minimum = 0, maximum = 0;
            int? capacity = 0;
            for (int slot = 0; slot < spirit.SkillIds.Length; slot++)
            {
                ushort id = spirit.SkillIds[slot];
                if (id != 0 && Protected(id)) continue;
                byte? pp = spirit.KnownPpAt(slot);
                if (id != 0 && catalog?.Skill(id) is { PpMax: > 0 } skill)
                {
                    minimum += Math.Min(pp ?? 0, skill.PpMax);
                    maximum += Math.Min(pp ?? byte.MaxValue, skill.PpMax);
                    capacity += skill.PpMax;
                }
                else
                {
                    // 未揭示的技能可能免删，余量只用于排除竞争目标。
                    maximum += pp ?? byte.MaxValue;
                    capacity = null;
                }
            }
            if (maximum > 0) candidates.Add((i, minimum, maximum, capacity));
        }
        foreach (var candidate in candidates)
            if (candidate.Capacity is int max && RestoresLamentPp(candidate.Minimum, max) && candidates.All(other =>
                other.Index == candidate.Index || candidate.Minimum > other.Maximum))
                return candidate.Index;
        return -1;
    }

    public static void ObserveDrain(SpiritState? caster, List<SpiritState>? side, AttackResInfo attack)
    {
        int gain = ConfirmedDrainGain(caster, side, attack);
        if (caster is not null) caster.MedeaMarks += gain;
    }

    /// <summary>只返回本块正面汲取证据；实际动作去重由持有回合身份的CombatModel负责。</summary>
    public static int ConfirmedDrainGain(SpiritState? caster, List<SpiritState>? side, AttackResInfo attack,
        CombatCatalog? catalog = null)
    {
        if (caster is null || side is null || !IsMedea(caster.Id) || attack.SkillId != DrainSkill ||
            attack.SkillType != CombatSession.SkillTypeSkill) return 0;

        SpiritState? consumed = null;
        bool multipleCorpses = false;
        foreach (var affect in attack.AttackAffects)
        {
            if (affect.Id != attack.OffenseId || affect.Index == caster.Index || !affect.IsPp ||
                BattleState.Find(side, affect.Index) is not { Died: true } corpse ||
                !corpse.SkillIds.Any(id => id != 0 && !Protected(id)) ||
                corpse.SkillIds.Select((id, slot) => (id, slot)).Any(item =>
                    item.id != 0 && !Protected(item.id) &&
                    (item.slot >= affect.PpVar.Length || affect.PpVar[item.slot] != 0))) continue;

            multipleCorpses |= consumed is not null && consumed != corpse;
            consumed = corpse;
        }
        if (consumed is null) return 0;
        // 实包的提示性回复即使满血仍为 1/2/3，换下也不会清掉累计标记。
        var heal = attack.AttackAffects.FirstOrDefault(affect =>
            affect.Id == attack.OffenseId && affect.Index == caster.Index && affect.HpVar.HpV is >= 1 and <= 3
            && (affect.HpVar.HitTimes > 0 || !affect.IsPp));
        if (heal is not null) return heal.HpVar.HpV;

        // 实录 R25 禁疗时没有提示性回复。按清空前该尸体的已知 PP 计算触发档位。
        if (multipleCorpses || !consumed.PpKnown || catalog is null ||
            consumed.SkillIds.Any(id => id == 0 || !Protected(id) && catalog.Skill(id) is not { PpMax: > 0 }))
            return 0;

        var (remain, max) = DrainablePp(consumed, catalog);
        if (remain <= 0) return 0;
        int gain = 1;
        if (remain >= max / 5) gain++;
        if (RestoresLamentPp(remain, max)) gain++;
        return gain;
    }
}
