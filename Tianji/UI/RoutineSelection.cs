namespace Tianji.UI;

/// <summary>Slot 是背包位；CatchTime 用于区分同物种的不同宠物。</summary>
internal sealed record RoutinePet(int Slot, string Name, IReadOnlyList<RoutineSkill> Skills, int Species = 0, uint CatchTime = 0)
{
    public override string ToString() => $"{Slot}. {Name}";

    internal static RoutinePet? FindInstance(IEnumerable<RoutinePet> pets, int species, uint catchTime)
    {
        if (species <= 0 || catchTime == 0) return null;
        var matches = pets.Where(p => p.Species == species && p.CatchTime == catchTime).Take(2).ToArray();
        return matches.Length == 1 ? matches[0] : null;
    }
}

[System.Reflection.Obfuscation(Exclude = true, ApplyToMembers = true)]
internal sealed record CommonRoutineChoice(int Species, uint CatchTime, ushort Skill, int Count, bool CancelBloodline);
[System.Reflection.Obfuscation(Exclude = true, ApplyToMembers = true)]
internal sealed record SpecialRoutineChoice(SpecialRoutineKind Kind, uint CatchTime);
[System.Reflection.Obfuscation(Exclude = true, ApplyToMembers = true)]
internal sealed record RoutinePreferences(bool SpecialTab = false, CommonRoutineChoice? Common = null, SpecialRoutineChoice? Special = null);

internal sealed record RoutineSkill(ushort Id, string Name, int Pp, int PpMax)
{
    public override string ToString() => Name;
}

internal enum SpecialRoutineKind { NogeOne, NogeZero, Aodenuo, Elena }
internal sealed record SpecialRoutineSelection(SpecialRoutineOption Option, RoutinePet Pet);

internal sealed record SpecialRoutineOption(SpecialRoutineKind Kind, string Name, int Species, ushort Skill, string Description)
{
    internal static readonly SpecialRoutineOption[] All =
    [
        new(SpecialRoutineKind.NogeOne, "诺格佩勒 · 压 1 PP", 2962, 2682,
            "暂换萤光业焰，执行后还原技能，并核对乾明四至为 1 PP。需要时自动调整首位，结束后还原队伍。"),
        new(SpecialRoutineKind.NogeZero, "诺格佩勒 · 压 0 PP", 2962, 2682,
            "执行原来的乾明四至压 PP 流程，每次施放 3 次；若仍有剩余 PP，结束时会提示。"),
        new(SpecialRoutineKind.Aodenuo, "钧霆奥德诺 · 防控 PP", 3220, 3383,
            "执行原来的震引明光专用流程，临时隔离队友，完成后恢复队伍。"),
        new(SpecialRoutineKind.Elena, "圣湮伊莱娜 · 防控 PP", 2810, 2433,
            "把选中的伊莱娜临时换到 1 号位，压壁立长云的 PP，结束后换回原位。")
    ];

    public override string ToString() => Name;
    internal bool Matches(RoutinePet pet) => pet.Species == Species;
    internal string? BlockReason(RoutinePet pet)
    {
        if (!Matches(pet)) return "请选择对应宠物。";
        if (pet.CatchTime == 0) return "请刷新队伍，确认当前宠物。";
        var skill = pet.Skills.FirstOrDefault(s => s.Id == Skill);
        if (skill is null) return $"所选宠物未携带需要的防控技能，请更换技能后刷新。";
        if (skill.Pp < 0) return "当前 PP 未知，请刷新队伍。";
        if (Kind == SpecialRoutineKind.NogeOne)
        {
            if (skill.Pp == 1) return "乾明四至已是 1 PP，无需再压。";
            if (skill.Pp != 4) return "请先将乾明四至恢复到 4 PP，再执行压 1。";
            if (!pet.Skills.Any(s => s.Id == 2684)) return "压 1 需要携带若木凰仪，请更换技能后刷新。";
            if (pet.Skills.Any(s => s.Id == 2670)) return "已携带萤光业焰，请恢复原技能配置后再执行压 1。";
        }
        return skill.Pp == 0 ? "当前防控技能已是 0 PP，无需再压。" : null;
    }
}
