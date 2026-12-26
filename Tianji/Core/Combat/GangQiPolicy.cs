namespace Tianji.Core.Combat;

/// <summary>
/// 巴哈姆特（3172）罡气：
/// - A = 自身罡气，开局已觉醒血脉登记为 6 层，每次打入消耗 1；
/// - B = 被打入的罡气，按对手宠物记；彻甲（talent 78）单个上限 2，寸劲（79）上限 1。
/// A/B 都不在 0xB0004 显式字段里，按"技能属性与目标一致"或"对同一目标累计第 2 次攻击"推算。
/// </summary>
public static class GangQiPolicy
{
    public const int StartA = 6;
    public const int TotalB = 6;

    public static int QiYunLength(int opposingLayers) => Math.Clamp(2 + opposingLayers, 2, 5);

    public static int CapForTalent(ushort talent) => talent == 79 ? 1 : 2;   // 78 彻甲=2 / 79 寸劲=1

    public static bool CanApply(int a, int b, int cap) => a > 0 && b < cap;

    /// <summary>
    /// 技能系别和对手某个属性"相同"：同编号；或水 / 火 / 草系技能对神水 / 神火 / 神草（说明 4-①）。
    /// 属性编号：2 火 / 3 水 / 5 草 / 19 神火 / 20 神草 / 21 神水（AttrChart）。
    /// </summary>
    public static bool SameElement(int skillProperty, int attr) =>
        attr != 0 && (skillProperty == attr
            || (skillProperty == 2 && attr == 19)
            || (skillProperty == 3 && attr == 21)
            || (skillProperty == 5 && attr == 20));

    public static string Label(int b, int cap) => b <= 0 ? "" : "罡气" + b + "/" + cap;
}
