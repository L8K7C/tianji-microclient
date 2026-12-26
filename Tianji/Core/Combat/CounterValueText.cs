namespace Tianji.Core.Combat;

/// <summary>只格式化观察器已有数值，不推导新状态；离散候选不填补中间值。</summary>
internal static class CounterValueText
{
    public static string Set(IEnumerable<int> values)
    {
        var a = values.Distinct().Order().ToArray();
        if (a.Length == 0) return "?";
        if (a.Length == 1) return a[0].ToString();
        return (long)a[^1] - a[0] + 1 == a.Length ? a[0] + "～" + a[^1] : string.Join("或", a);
    }
    public static string Bounds(int min, int max) => min > max ? "?" : min == max ? min.ToString() : min + "～" + max;
    public static string Fraction(IEnumerable<int> values, int max)
    {
        string text = Set(values);
        return (text.Contains('或') ? "(" + text + ")" : text) + "/" + max;
    }
}
