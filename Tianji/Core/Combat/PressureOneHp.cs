using System.Reflection;

namespace Tianji.Core.Combat;

public enum PressureMode { Potions, OneHp, SnowForty }
public enum OneHpHealKind { Spring, Chord }
[Obfuscation(Exclude = true, ApplyToMembers = true)]
public readonly record struct OneHpPetKey(int Species, uint CatchTime)
{
    public static OneHpPetKey Of(TeamPet pet) => new(pet.Species, pet.CatchTime);
}
public sealed record OneHpHealer(TeamPet Pet, ushort Skill, OneHpHealKind Kind);

/// <summary>只规划已装备技能的实例。数值必须再经本局结算和退战背包确认。</summary>
public static class PressureOneHp
{
    public const ushort Drain = 1449, Armor = 1734, Spring = 1710, Chord = 3453;
    public const uint Boss = CustomPlanWire.SkyDragonBoss;
    public const int GuardianHp = 50;
    public static readonly int[] DrainSpecies = [2831, 2830, 2166, 2213, 2330, 2604];
    // 当前learnset只用来缩小取宠范围；取出后仍检查实际技能和PP。
    public static readonly int[] HealerSpecies = [2344, 2445, 2746, 2747, 2804, 2816, 2823,
        2892, 2893, 2991, 3040, 3243, 3283, 3312, 3380, 3382, 3244];

    public static bool HasSkill(TeamPet pet, ushort skill, int pp = 1) => pet.Skills.Any(s => s.Id == skill && s.Pp >= pp);
    /// <summary>普通PP泉水和巫医药均可；优先小瓶，不使用彩虹棒棒糖等其他道具。</summary>
    public static uint PpItem(IReadOnlyDictionary<uint, int> inventory) =>
        new uint[] { 0x01020002, 0x01020006, 0x01020003, 0x01020007, 0x01020004, 0x01020008 }
            .FirstOrDefault(id => inventory.TryGetValue(id, out int count) && count > 0);
    public static ushort DrainSkill(TeamPet pet, int minimumPp = 3) => HasSkill(pet, Armor, minimumPp) ? Armor : HasSkill(pet, Drain, minimumPp) ? Drain : (ushort)0;
    public static bool IsGrass(int[]? features) => features is null || features.Length == 0 || features.Any(f => f is 5 or 20);

    public static OneHpHealer? SelectHealer(TeamPet pet, IReadOnlyList<TeamPet> roster, Func<int, int[]?> features)
    {
        if (pet.BagHp is not > 0 || roster.Count != 4 || roster.Select(OneHpPetKey.Of).Distinct().Count() != 4) return null;
        var bench = roster.Where(p => OneHpPetKey.Of(p) != OneHpPetKey.Of(pet)).ToArray();
        if (HasSkill(pet, Spring) && bench.All(p => !IsGrass(features(p.Species)))) return new(pet, Spring, OneHpHealKind.Spring);
        // 引商按施术者最大HP的15%回复；只接按整数截断可得50的实例，结算仍须严格验证。
        if (pet.Species == 3244 && HasSkill(pet, Chord) && pet.BagMaxHp is { } max && ChordAmount(max + GuardianHp) == 50)
            return new(pet, Chord, OneHpHealKind.Chord);
        return null;
    }

    public static int ChordAmount(int battleMaxHp) => battleMaxHp * 15 / 100;
    public static int NextDrainSlot(ushort skill, IReadOnlyList<(int Slot, int Hp)> bench) =>
        (skill == Drain ? bench.Where(p => p.Hp > 1).OrderBy(p => p.Hp).ThenBy(p => p.Slot)
            : skill == Armor ? bench.Where(p => p.Hp > 1).OrderByDescending(p => p.Hp).ThenBy(p => p.Slot)
            : Enumerable.Empty<(int Slot, int Hp)>()).Select(p => p.Slot).FirstOrDefault();

    public static bool HasExactRoster(IReadOnlyList<TeamPet> actual, IReadOnlyList<OneHpPetKey> desired) =>
        actual.Count == desired.Count && actual.OrderBy(p => p.Slot).Select(OneHpPetKey.Of).SequenceEqual(desired);

    internal static async Task<ushort?> ReadSettledHpAsync(OneHpPetKey goal, OneHpPetKey[] roster,
        Func<CancellationToken, Task<TeamPet[]>> read, CancellationToken ct)
    {
        async Task<ushort?> ReadHp()
        {
            var team = await read(ct);
            if (!HasExactRoster(team, roster))
                throw new InvalidOperationException("脱战后队伍已变化，请核对背包。");
            return team.Single(p => OneHpPetKey.Of(p) == goal).BagHp;
        }
        var hp = await ReadHp();
        if (hp == 1) return hp;
        // 退战头和背包可能先后更新。只读同一阵容一次，不再开战或用药。
        await Task.Delay(300, ct);
        return await ReadHp();
    }
}
