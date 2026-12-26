namespace Tianji.Core.Combat;

/// <summary>反刍消费按原怒火的25%计算，上限120；不读取目标实际受到的固伤。</summary>
internal static class YakRageEvidence
{
    internal static (int Min, int Max) AfterRepeat(int min, int max)
    {
        min = Math.Max(0, min);
        max = Math.Max(min, max);
        // 用户确认连点消费也按公式算到个位；先取整数消费，各端点分别扣除，不交叉相减。
        return (min - Math.Min(120, min / 4), max - Math.Min(120, max / 4));
    }
}
