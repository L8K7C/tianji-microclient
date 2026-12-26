namespace Tianji.Core.Combat;

/// <summary>本地宝典伤害计算器的纯数学层；输入必须是实际能力值，不以种族值替代面板。
/// 来源：unpacked/_subpages_function_/subpages/function/app-service.js 的 calcBaseHarm/calc。
/// 通用威力公式不包括宠物专属限伤、固伤、护盾和技能结算顺序。</summary>
public static class BattleDamageCalculator
{
    public readonly record struct DamageRange(int Min, int Max);
    public static double StageMultiplier(int stage) => stage >= 0 ? 1 + stage / 2d : 2d / (2 - stage);
    internal static double BasePower(int level, double power, double attack, double defense) =>
        (.4 * level + 2) * power * attack / defense / 50 + 2;

    public static DamageRange? Power(int level, double power, double attack, double defense,
        int attackStage = 0, int defenseStage = 0, double restraint = 1, double increase = 0, double reduction = 0)
    {
        if (level <= 0 || power <= 0 || attack <= 0 || defense <= 0 || attackStage is < -6 or > 6
            || defenseStage is < -6 or > 6 || restraint <= 0 || increase < -1 || reduction is < 0 or > 1
            || !double.IsFinite(power + attack + defense + restraint + increase + reduction)) return null;
        double effectiveAttack = attack * StageMultiplier(attackStage), effectiveDefense = defense * StageMultiplier(defenseStage);
        double basis = BasePower(level, power, effectiveAttack, effectiveDefense);
        double high = basis * restraint * (1 + increase) * (1 - reduction);
        if (!double.IsFinite(high) || high > int.MaxValue) return null;
        return new((int)(high * .8), (int)high);
    }

    /// <summary>只对已知百分比减伤+已知护盾的单段反求减免量；保留整数舍入与盾先后差异。
    /// 零净伤只能给上下界，不能当作没有伤害；调用方负责排除额外限伤、保命、多段合并。</summary>
    internal static DamageRange ReductionGain(int actual, int shield, int percent)
    {
        if (actual < 0 || shield < 0 || percent is <= 0 or >= 100) throw new ArgumentOutOfRangeException();
        int keep = 100 - percent;
        long retained = (long)actual + shield;
        // 净伤取整前至少为 actual-1。先还原这个下界再算减免，避免额外丢一层灵气。
        int low = (int)Math.Clamp(((long)actual - 1) * percent / keep, 0, int.MaxValue);
        // 减免量严格小于 (retained+1)*percent/keep，转灵气时逐段向下取整。
        int high = (int)Math.Min(int.MaxValue, ((retained + 1) * percent - 1) / keep);
        // 盾在减伤前结算时，减免量以扣盾后的伤害为基准；在后则包含被盾挡掉的部分。
        return new(low, high);
    }
}
