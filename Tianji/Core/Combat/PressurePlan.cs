namespace Tianji.Core.Combat;

/// <summary>
/// 压血方案：勾选队伍里的若干只宠，各自压到同一个目标血量；目标值只在本机判断停手，不进包。
/// 帧：0x0B000F(T_SPIRIT_USE_ITEM) = u32 species | u8 位置+1 | u8 类型 | u32 itemID | u16 1。
/// </summary>
public sealed record PressurePlan(
    int TargetHp = 30,
    int[]? Slots = null,
    int MaxBattles = 6,
    int CastsPerBattle = 1,
    uint ItemId = 0x01010002,
    string? Script = null,
    string? TargetText = null,
    PressureMode Mode = PressureMode.Potions)
{
    public string Target => TargetText ?? TargetHp.ToString(System.Globalization.CultureInfo.InvariantCulture);

    public int TargetFor(int maxHp) => TargetSpec.Parse(Target, maxHp);

    /// <summary>勾选的槽位：去重、排序、夹到 1~6，非法值直接丢。</summary>
    public int[] NormalizedSlots()
    {
        if (Slots is null || Slots.Length == 0) return Array.Empty<int>();
        var seen = new bool[7];
        var list = new List<int>(Slots.Length);
        foreach (var s in Slots)
        {
            if (s < 1 || s > 6 || seen[s]) continue;
            seen[s] = true;
            list.Add(s);
        }
        list.Sort();
        return list.ToArray();
    }

    public override string ToString()
    {
        var slots = NormalizedSlots();
        return $"压血｜{(slots.Length == 0 ? "未选" : string.Join("/", slots) + " 号位")} → {Target}";
    }
}
