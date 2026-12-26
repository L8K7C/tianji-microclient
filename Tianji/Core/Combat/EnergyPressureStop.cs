namespace Tianji.Core.Combat;

/// <summary>压精力的保守停止条件；不修改精灵血量或推断通用免死机制。</summary>
internal static class EnergyPressureStop
{
    // 用户实测反馈该压法不能压倒织魇帅帅；在开局前拒绝，避免换替补后继续反复尝试。
    internal static bool Unsupported(int species) => species == 3306;

    internal static bool HasBaseline(int? hp, int? maxHp) => hp is >= 0 && maxHp is > 0 && hp <= maxHp;

    internal static bool NoProgress(int? before, int after) => before.HasValue && after > 0 && after >= before.Value;
}
