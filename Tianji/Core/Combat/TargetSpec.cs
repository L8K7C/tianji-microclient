using System.Globalization;

namespace Tianji.Core.Combat;

/// <summary>
/// 「目标值或百分比」的解析。
/// 支持 "120" / "30%" / "30 %"；百分比按这只宠的当前上限换算。纯函数，便于单测。
/// </summary>
public static class TargetSpec
{
    /// <summary>解析成绝对值；maxHp 用于百分比。返回 -1 = 非法（调用方提示重填）。</summary>
    public static int Parse(string? text, int maxHp)
    {
        if (string.IsNullOrWhiteSpace(text)) return -1;
        var t = text.Trim();
        var pct = t.EndsWith("%", StringComparison.Ordinal);
        if (pct) t = t[..^1].Trim();
        if (t.Length == 0) return -1;
        if (!double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) return -1;
        if (!double.IsFinite(v) || v < 0) return -1;
        if (!pct) return Math.Round(v) <= int.MaxValue ? (int)Math.Round(v) : -1;
        if (maxHp <= 0) return -1;
        return (int)Math.Round(maxHp * (Math.Min(v, 100) / 100.0));
    }

    /// <summary>回显用：<c>300／1234（24.3%）</c>。</summary>
    public static string Describe(int value, int maxHp) =>
        maxHp > 0 ? value + "／" + maxHp + "（" + (value * 100.0 / maxHp).ToString("0.#", CultureInfo.InvariantCulture) + "%）"
                  : value.ToString(CultureInfo.InvariantCulture);
}
