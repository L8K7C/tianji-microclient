namespace Tianji.Core.Combat;

/// <summary>性格 id(1..25) 的展示名与增减项；与官方 PropertyDes 的 TEMPERS 顺序一致。</summary>
internal static class NatureLabel
{
    private static readonly string[] Names =
    [
        "孤僻", "固执", "调皮", "勇敢", "大胆", "淘气", "无虑", "悠闲", "保守", "稳重", "马虎", "冷静",
        "沉着", "温顺", "慎重", "狂妄", "胆小", "急躁", "开朗", "天真", "坦率", "害羞", "认真", "实干", "浮躁"
    ];
    private static readonly string[] Stats = ["物攻", "物防", "魔攻", "魔防", "速度", "精力"];

    internal static string? Describe(byte? id)
    {
        if (id is not (>= 1 and <= 25)) return null;
        int index = id.Value - 1;
        if (index >= 20) return Names[index] + "（属性不变）";
        int raised = index / 4, lowered = index % 4;
        if (lowered >= raised) lowered++;
        return $"{Names[index]}（{Stats[raised]}↑、{Stats[lowered]}↓）";
    }
}
