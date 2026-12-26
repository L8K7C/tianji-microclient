using System.Globalization;
using System.Text.RegularExpressions;

namespace Tianji.Core.Combat;

public enum PlanAction { Start = 1, Swap, Skill, Item, Hp, Escape, Finish, BagSwap, BagItem, Equip, Unequip, Blood, BagSkill }

/// <summary>方案操作。Slot 始终是实际背包位，Species 用于执行前核对。</summary>
public sealed record PlanOp(PlanAction Action, int Slot = 0, int Species = 0, uint Value = 0,
    uint Extra = 0, uint CatchTime = 0, ushort Count = 1, uint OtherCatchTime = 0,
    byte SkillSlot = 0, ushort ExpectedSkill = 0, int ExpectedPp = -1)
{
    public const uint SmallHpPotion = 0x01010002;
    public bool IsBag => Action is PlanAction.BagSwap or PlanAction.BagItem or PlanAction.Equip or PlanAction.Unequip or PlanAction.Blood or PlanAction.BagSkill;

    public string Kind => Action switch
    {
        PlanAction.Start => "开战",
        PlanAction.Swap => "换宠",
        PlanAction.Skill => "技能",
        PlanAction.Item => "回合用药",
        PlanAction.Hp => "判血",
        PlanAction.Escape => "逃跑",
        PlanAction.Finish => "战斗结算",
        PlanAction.BagSwap => "背包换位",
        PlanAction.BagSkill => "背包换技能",
        PlanAction.BagItem => "背包用药",
        PlanAction.Equip => "穿装备",
        PlanAction.Unequip => "卸装备",
        PlanAction.Blood => Value == 4 ? "卸血脉" : "携带血脉",
        _ => "未知",
    };

    public PlanStep ToStep(string detail) => new(Kind, detail, this);

    public static bool IsMedicine(uint id) =>
        id is >= 0x01010002 and <= 0x0101000B or 0x0101000D
            or >= 0x01010015 and <= 0x01010017 or >= 0x01020002 and <= 0x01020004
            or >= 0x01020006 and <= 0x01020008;

    public static PlanOp? Read(PlanStep step, uint boss)
    {
        if (step.Operation is not null) return step.Operation;
        // 旧版只保存了显示文字。只迁移能明确恢复参数的行。
        var detail = step.Detail ?? "";
        return step.Kind switch
        {
            "开战" or "开始战斗" when Number(detail, @"^开战：BOSS\s+(\d+)$") is var id && id > 0
                => new(PlanAction.Start, Value: id),
            "开战" or "开始战斗" when detail.Length == 0 => new(PlanAction.Start, Value: boss),
            "换宠" when Number(detail, @"^换宠\s*→\s*([1-6])\s*号位$") is var slot && slot <= 6
                => new(PlanAction.Swap, (int)slot),
            "技能" when Number(detail, @"^技能 0x[0-9a-fA-F]+（([1-6])\s*号位）$") is var slot && slot <= 6
                => new(PlanAction.Skill, (int)slot, Value: Number(detail, @"^技能 0x([0-9a-fA-F]+)（", hex: true)),
            "判血" when Number(detail, @"^判血：≤\s*(\d+)\s*就停$") is var hp && hp != uint.MaxValue
                => new(PlanAction.Hp, 1, Value: hp),
            "逃跑" => new(PlanAction.Escape),
            _ => null,
        };
    }

    private static uint Number(string text, string pattern, bool hex = false)
    {
        var match = Regex.Match(text, pattern);
        return match.Success && uint.TryParse(match.Groups[1].Value,
            hex ? NumberStyles.HexNumber : NumberStyles.None, CultureInfo.InvariantCulture, out var value)
            ? value : uint.MaxValue;
    }

    public static int[] RequiredSpecies(IEnumerable<PlanStep> steps, uint boss)
    {
        var required = new int[6];
        var initialSlots = Enumerable.Range(0, 6).ToArray();
        foreach (var step in steps)
        {
            if (step is null || Read(step, boss) is not { Slot: >= 1 and <= 6 } op) continue;
            int slot = op.Slot - 1;
            if (op.Species > 0 && required[initialSlots[slot]] == 0) required[initialSlots[slot]] = op.Species;
            if (op.Action != PlanAction.BagSwap || op.Value is < 1 or > 6) continue;
            int other = (int)op.Value - 1;
            if (op.Extra is > 0 and <= int.MaxValue && required[initialSlots[other]] == 0)
                required[initialSlots[other]] = (int)op.Extra;
            (initialSlots[slot], initialSlots[other]) = (initialSlots[other], initialSlots[slot]);
        }
        return required;
    }

    public static bool HasCompleteBattles(IEnumerable<PlanStep> steps, uint boss)
    {
        bool open = false;
        foreach (var step in steps)
        {
            var action = Read(step, boss)?.Action;
            if (action == PlanAction.Start)
            {
                if (open) return false;
                open = true;
            }
            else if (action is PlanAction.Finish or PlanAction.Escape)
            {
                if (!open) return false;
                open = false;
            }
        }
        return !open;
    }

    public static string AlignTeam(CustomPlan plan, IReadOnlyList<TeamPet> team,
        out TeamPet[] arranged, out PlanOp[] operations)
    {
        arranged = team.OrderBy(p => p.Slot).ToArray();
        var error = Validate(plan, arranged, out operations);
        if (error.Length == 0 || arranged.Length is < 2 or > 6) return error;
        var original = arranged;
        if (original.Any(p => p.CatchTime == 0) ||
            original.Select(p => (p.Species, p.CatchTime)).Distinct().Count() != original.Length)
            return error + "。无法确认换位所需的宠物实例";

        var candidate = new TeamPet[original.Length];
        var used = new bool[original.Length];
        TeamPet[]? best = null;
        PlanOp[]? bestOperations = null;
        int bestMoves = original.Length + 1;
        Search(0, 0);
        if (best is null) return error;
        arranged = best;
        operations = bestOperations!;
        return "";

        void Search(int index, int moved)
        {
            if (moved >= bestMoves) return;
            if (index == candidate.Length)
            {
                if (Validate(plan, candidate, out var parsed).Length != 0) return;
                best = (TeamPet[])candidate.Clone();
                bestOperations = parsed;
                bestMoves = moved;
                return;
            }
            for (int i = 0; i < original.Length; i++)
            {
                if (used[i]) continue;
                used[i] = true;
                candidate[index] = original[i] with { Slot = index + 1 };
                Search(index + 1, moved + (original[i].Slot == index + 1 ? 0 : 1));
                used[i] = false;
            }
        }
    }

    public static string Validate(CustomPlan plan, IReadOnlyList<TeamPet> team, out PlanOp[] operations)
    {
        operations = Array.Empty<PlanOp>();
        if (plan.Steps is not { Length: > 0 } steps) return "先录一段游戏操作";
        var missing = plan.Verify(team.Select(p => (uint)p.Species));
        if (missing.Length > 0) return missing;
        var result = new List<PlanOp>(steps.Length);
        var roster = team.ToDictionary(p => p.Slot);
        bool inBattle = false;
        for (int i = 0; i < steps.Length; i++)
        {
            string prefix = $"第 {i + 1} 步 ";
            var op = steps[i] is { } step ? Read(step, plan.BossId) : null;
            if (op is null || !Enum.IsDefined(op.Action)) return prefix + "旧操作无法识别，请用游戏内操作重录";
            if (op.Action == PlanAction.Start)
            {
                if (inBattle || op.Value is 0 or uint.MaxValue) return prefix + "开战顺序或 BOSS 编号有误";
                inBattle = true;
            }
            else if (op.Action is PlanAction.Escape or PlanAction.Finish)
            {
                if (!inBattle) return prefix + "缺少对应的开战";
                inBattle = false;
            }
            else
            {
                if (op.IsBag == inBattle) return prefix + (inBattle ? "背包操作需在脱战后进行" : "缺少对应的开战");
                if (!roster.TryGetValue(op.Slot, out var pet) || (op.Species != 0 && op.Species != pet.Species))
                    return prefix + $"请检查 {op.Slot} 号位的宠物";
                if (op.CatchTime != 0 && op.CatchTime != pet.CatchTime)
                    return prefix + $"{op.Slot} 号位需要录制时的宠物实例";
                if (op.Action == PlanAction.Skill && (op.Value == 0 || !pet.Skills.Any(s => s.Id == op.Value)))
                    return prefix + $"{op.Slot} 号位没有装备所需技能";
                if (op.Action == PlanAction.BagSkill)
                {
                    if (!BagSkillWire.MatchesBefore(op, pet) ||
                        (op.ExpectedSkill == 0 ? op.ExpectedPp != -1 :
                            op.ExpectedPp is < 0 or > 255 || !pet.Skills.Any(s => s.Id == op.ExpectedSkill)))
                        return prefix + "换技能需要原宠物实例、技能位置及原技能一致";
                    // 只模拟装备关系；新技能的PP必须由执行后的背包快照确认。
                    roster[op.Slot] = pet with { Skills = pet.Skills.Select((s, n) => n + 1 == op.SkillSlot
                        ? new TeamSkill((ushort)op.Value, -1) : s).ToArray() };
                }
                if (op.Action is PlanAction.Item or PlanAction.BagItem && (!IsMedicine(op.Value) || op.Count == 0))
                    return prefix + "药剂或数量有误";
                if (op.Action == PlanAction.Hp && op.Value > ushort.MaxValue)
                    return prefix + "血量阈值有误";
                if (op.Action == PlanAction.Blood && (!BloodGiftWire.ValidIndex(op.Value) || op.CatchTime == 0 || op.CatchTime != pet.CatchTime))
                    return prefix + "血脉步骤需要录制时的那只宠物";
                if (op.Action is PlanAction.Equip or PlanAction.Unequip &&
                    (op.Value == 0 || op.Extra == 0 || op.CatchTime == 0 || op.CatchTime != pet.CatchTime))
                    return prefix + "装备操作需要录制时的那只宠物和装备实例";
                if (op.Action == PlanAction.BagSwap)
                {
                    if (op.Value is < 1 or > 6 || op.Value == op.Slot || !roster.TryGetValue((int)op.Value, out var other) ||
                        op.Extra != other.Species || (op.OtherCatchTime != 0 && op.OtherCatchTime != other.CatchTime))
                        return prefix + "背包换位的目标宠物不符";
                    roster[op.Slot] = other with { Slot = op.Slot };
                    roster[(int)op.Value] = pet with { Slot = (int)op.Value };
                }
            }
            result.Add(op);
        }
        if (inBattle) return "请录到本场战斗结算后再保存";
        operations = result.ToArray();
        return "";
    }
}
