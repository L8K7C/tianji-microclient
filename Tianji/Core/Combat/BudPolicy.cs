namespace Tianji.Core.Combat;

/// <summary>一只宠身上的花蕾状态（辛西娅3262「生息/采撷」体系）。</summary>
public struct BudState
{
    public bool Present;     // 已赋予花蕾，滋养0次时仍与未赋予区分
    public int Nourish;      // 滋养次数 0..3
    public bool Harvested;   // 已采撷：之后不会再被滋养
    public int Harvests;     // 本宠实际采到的花蕾数，供施放者自己的摘要读取
}

/// <summary>
/// 花蕾·滋养规则（0xB0004 没有显式字段，只能按技能行为推）：
/// - 生息/采撷首次登场赋予对手全体花蕾（滋养0次），攻击滋养场下存活宠物，与星临苏物无前置关系。
/// - 星临苏物滋养尚未滋养的场上目标和未满的存活后排；翠芽扶疏第三段滋养场上目标。
/// - 两种血脉攻击已滋养3次的当前目标时采撷，星临还能采撷已滋养的场下阵亡目标。
/// </summary>
public static class BudPolicy
{
    public const int MaxNourish = 3;
    public const int StarSkill = 3490;
    public const int SproutSkill = 3491;

    public static BudState Nourish(BudState s)
    {
        s.Present = true;
        if (s.Harvested) return s;
        s.Nourish = Math.Min(MaxNourish, s.Nourish + 1);
        return s;
    }

    public static BudState Harvest(BudState s)
    {
        if (s.Nourish >= MaxNourish)
        {
            s.Present = true;
            s.Harvested = true;
        }
        return s;
    }

    public static string Label(BudState s) =>
        s.Harvested ? "花蕾已采" : s.Present || s.Nourish > 0 ? "花蕾" + s.Nourish + "/" + MaxNourish : "";
}
