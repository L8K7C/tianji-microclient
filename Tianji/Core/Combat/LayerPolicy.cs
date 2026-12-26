namespace Tianji.Core.Combat;

/// <summary>
/// 层岚标记（层岚风切 2483）：每次命中给对手 +1 层，上限 3；≥2 层威力 +15，3 层删 PP。
/// 多只宠都带这个技能，所以按技能 id 判定、按被打的那只宠物记层。
/// </summary>
public static class LayerPolicy
{
    public const int Max = 3;
    public const int SkillId = 2483;

    public static int Add(int current) => Math.Min(Max, current + 1);

    public static string Label(int layers) => layers <= 0 ? "" : "层岚" + layers + "/" + Max;
}
