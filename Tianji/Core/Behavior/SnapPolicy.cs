using System.Drawing;

namespace Tianji.Core.Behavior;

[Flags]
public enum SnapEdges
{
    None = 0,
    Left = 1,
    Right = 2,
    Top = 4,
    Bottom = 8,
}

public readonly record struct SnapResult(Point Location, SnapEdges Edges)
{
    public bool Snapped => Edges != SnapEdges.None;
}

/// <summary>
/// 窗口贴边（基础设置 → 微端设置 → 窗口贴边）。
/// 纯几何：给窗口矩形 + 工作区，返回吸附后的位置与贴了哪几条边。
/// </summary>
public static class SnapPolicy
{
    public const int DefaultThreshold = 12;

    public static SnapResult Evaluate(Rectangle window, Rectangle work, int threshold = DefaultThreshold)
    {
        if (threshold < 0) threshold = 0;
        var edges = SnapEdges.None;
        int x = window.X, y = window.Y;

        // 窗口比工作区还大（或刚好相等）时不做吸附：贴哪条边都会把另一边推出屏幕。
        if (window.Width < work.Width)
        {
            if (Math.Abs(window.Left - work.Left) <= threshold) { x = work.Left; edges |= SnapEdges.Left; }
            else if (Math.Abs(window.Right - work.Right) <= threshold) { x = work.Right - window.Width; edges |= SnapEdges.Right; }
        }

        if (window.Height < work.Height)
        {
            if (Math.Abs(window.Top - work.Top) <= threshold) { y = work.Top; edges |= SnapEdges.Top; }
            else if (Math.Abs(window.Bottom - work.Bottom) <= threshold) { y = work.Bottom - window.Height; edges |= SnapEdges.Bottom; }
        }

        return new SnapResult(new Point(x, y), edges);
    }

    public static string Describe(SnapEdges edges)
    {
        if (edges == SnapEdges.None) return "";
        var parts = new List<string>(4);
        if (edges.HasFlag(SnapEdges.Left)) parts.Add("左");
        if (edges.HasFlag(SnapEdges.Right)) parts.Add("右");
        if (edges.HasFlag(SnapEdges.Top)) parts.Add("上");
        if (edges.HasFlag(SnapEdges.Bottom)) parts.Add("下");
        return "已贴边：" + string.Join("", parts);
    }
}
