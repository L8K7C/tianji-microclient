using Tianji.Core.Combat;

namespace Tianji.Core.Behavior;

/// <summary>
/// 技能状态栏统一的抓瞎后缀和提示；次数/回合读数都来自战斗规则共享存储。
/// 次数型按实际执行消耗一次；回合型每经过一个回合初减 1，两者可同时挂在同一个技能上。
/// </summary>
public static class SkillBlindDisplay
{
    /// <summary>计数助手和本阵点兵按战报使用的命中分类显示抓瞎，只展示已确认的正数。</summary>
    internal static (int Uses, int Rounds) CardCounts(uint skillId, int uses, int rounds) =>
        SkillBlindAccuracy.HideBlindReport(skillId) ? default : (Math.Max(0, uses), Math.Max(0, rounds));

    /// <summary>卡片/浮窗名字槽里的短后缀：次数型 (N)，回合型 (N回合)。</summary>
    public static string Suffix(int remaining) => Suffix(remaining, SkillBlindKind.Uses);

    public static string Suffix(int remaining, SkillBlindKind kind) => remaining <= 0 ? ""
        : kind == SkillBlindKind.Rounds ? $"({remaining}回合)" : $"({remaining})";

    public static string Tip(int remaining) => Tip(remaining, SkillBlindKind.Uses);

    public static string Tip(int remaining, SkillBlindKind kind) => remaining <= 0 ? ""
        : kind == SkillBlindKind.Rounds
            ? $"抓瞎剩余{remaining}回合（每回合初减1，到0或任一方换下时解除）"
            : $"抓瞎剩余次数：{remaining}（双方换下均保留。主动、带出连段或触发隐式结算各消耗一次，条件必中时也消耗）";

    /// <summary>同一技能可能同时有次数型与回合型；悬停合并两条，都没有时返回空。</summary>
    public static string Tip(int remainingUses, int remainingRounds)
    {
        string uses = Tip(remainingUses), rounds = Tip(remainingRounds, SkillBlindKind.Rounds);
        return uses.Length == 0 ? rounds : rounds.Length == 0 ? uses : uses + "\n" + rounds;
    }
}
