using System.Drawing;
using System.Text.RegularExpressions;

namespace Tianji.Core.Behavior;

[Flags]
internal enum ReportResizeEdges
{
    None = 0, Left = 1, Right = 2, Top = 4, Bottom = 8,
    TopLeft = Left | Top, TopRight = Right | Top,
    BottomLeft = Left | Bottom, BottomRight = Right | Bottom,
}

/// <summary>播报窗口的纯布局计算；不接触战斗状态或封包。</summary>
internal static class BattleReportLayout
{
    internal const int DefaultWidth = 340;
    internal const int HeaderHeight = 16;
    internal const int MinimumWidth = 220;
    internal const int MinimumHeight = 160;
    internal const float DefaultFontPt = 10.5f;

    internal static float FontPt(float value) => float.IsFinite(value) ? Math.Clamp(value, 6f, 18f) : DefaultFontPt;

    // 首选字号只作上限；长行独立适配，不能把其它短行也压成小字。
    internal static float FitFontPixels(float preferred, float measuredWidth, float availableWidth) =>
        preferred * Math.Min(1f, Math.Max(1f, availableWidth) / Math.Max(1f, measuredWidth));

    private static readonly Regex ActiveSkillRx = new(
        @"^(?:我方|对方)(?:[1-6]宠“[^”]*”|""[^""]*""|“[^”]*”)(?:先手|后手)(?:使用[\[【]|发动)",
        RegexOptions.CultureInvariant);

    internal static bool IsActiveSkill(string line) => ActiveSkillRx.IsMatch(line);

    private static readonly Regex ActiveSwitchRx = new(@"^(?:我方|对方)[1-6]宠(?:先手|后手)切换为[1-6]宠“",
        RegexOptions.CultureInvariant);

    private static readonly Regex ActiveItemRx = new(@"^(?:我方|对方)[1-6]宠“[^”]*”(?:先手|后手)使用道具【",
        RegexOptions.CultureInvariant);

    internal static bool IsActiveAction(string line) => IsActiveSkill(line) || ActiveSwitchRx.IsMatch(line) || ActiveItemRx.IsMatch(line);

    internal static ReportResizeEdges HitEdges(Point point, Size size, int grip)
    {
        if (point.X < 0 || point.Y < 0 || point.X >= size.Width || point.Y >= size.Height)
            return ReportResizeEdges.None;
        grip = Math.Max(1, grip);
        var edges = ReportResizeEdges.None;
        if (point.X < grip) edges |= ReportResizeEdges.Left;
        else if (point.X >= size.Width - grip) edges |= ReportResizeEdges.Right;
        if (point.Y < grip) edges |= ReportResizeEdges.Top;
        else if (point.Y >= size.Height - grip) edges |= ReportResizeEdges.Bottom;
        return edges;
    }

    internal static Rectangle Resize(Rectangle original, Point delta, ReportResizeEdges edges, Size minimum)
    {
        int left = original.Left, top = original.Top, right = original.Right, bottom = original.Bottom;
        int minWidth = Math.Max(1, minimum.Width), minHeight = Math.Max(1, minimum.Height);
        if ((edges & ReportResizeEdges.Left) != 0) left = Math.Min(left + delta.X, right - minWidth);
        else if ((edges & ReportResizeEdges.Right) != 0) right = Math.Max(right + delta.X, left + minWidth);
        if ((edges & ReportResizeEdges.Top) != 0) top = Math.Min(top + delta.Y, bottom - minHeight);
        else if ((edges & ReportResizeEdges.Bottom) != 0) bottom = Math.Max(bottom + delta.Y, top + minHeight);
        return Rectangle.FromLTRB(left, top, right, bottom);
    }

    internal static int ReportHeight(int wanted, int totalHeight, int minReport, int minLineup, int divider)
    {
        int max = Math.Max(0, totalHeight - Math.Max(0, minLineup) - Math.Max(0, divider));
        return Math.Clamp(wanted, Math.Min(Math.Max(0, minReport), max), max);
    }

    // 保留窗口重建时，删除的前缀不应把仍存活的选区/阅读位置推到别处。
    internal static int RebaseTextIndex(int index, int removed, int insertedPrefix, int textLength) =>
        Math.Clamp(index < removed ? 0 : index - removed + insertedPrefix, 0, Math.Max(0, textLength));

    private const string ContinuationPrefix = @"^(?:\[Round-[0-9]+\] )?(?:我方|对方)(?:先手|后手|（(?:先手|后手)）)?";
    private static readonly Regex SegmentRx = new(ContinuationPrefix + @"带出技能“[^”]*”第(?<number>[0-9]+)回合", RegexOptions.CultureInvariant);
    private static readonly Regex HitsRx = new(@"(?:\]|】|段|回合|”)×(?<number>[0-9]+) 段", RegexOptions.CultureInvariant);
    private static readonly Regex TriggerRx = new(ContinuationPrefix + @"技能“[^”]*”(?:先手|后手)?(?:防控)?触发第(?<number>[0-9]+)次隐式结算", RegexOptions.CultureInvariant);
    private static readonly Regex DelayedRx = new(ContinuationPrefix + @"带出技能“[^”]*”延迟结算（第(?<number>[0-9]+)次发动）", RegexOptions.CultureInvariant);

    internal static IEnumerable<(int Start, int Length)> SegmentNumbers(string line)
    {
        foreach (var regex in new[] { SegmentRx, HitsRx, TriggerRx, DelayedRx })
            foreach (Match match in regex.Matches(line))
            {
                var number = match.Groups["number"];
                yield return (number.Index, number.Length);
            }
    }
}
