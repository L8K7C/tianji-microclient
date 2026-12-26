using System.Drawing;

namespace Tianji.Core.Behavior;

/// <summary>
/// 标记带的 16px 图标排版：176px 宽 → 9 列，两行 18 个槽位。
/// 纯几何，单测钉住"14 个标记两行放得下（9+5）"。
/// </summary>
public static class BadgeLayout
{
    public const int IconSize = 16;
    public const int GapX = 2;
    public const int GapY = 3;
    public const int Rows = 2;

    /// <summary>一行能放几个图标（176 / (16+2) → 9）。</summary>
    public static int Columns(int width, int gapX = GapX) =>
        Math.Max(1, (Math.Max(0, width) + gapX) / (IconSize + gapX));

    /// <summary>这个高度能放几行（36 / (16+3) → 2）。</summary>
    public static int RowsFor(int height, int gapY = GapY) =>
        Math.Max(1, (Math.Max(0, height) + gapY) / (IconSize + gapY));

    public static int Capacity(int width, int height, int gapX = GapX, int gapY = GapY) =>
        Columns(width, gapX) * RowsFor(height, gapY);

    public static Rectangle Slot(Rectangle area, int index, int gapX = GapX, int gapY = GapY)
    {
        int cols = Columns(area.Width, gapX);
        int row = index / cols;
        int col = index % cols;
        return new Rectangle(
            area.X + col * (IconSize + gapX),
            area.Y + row * (IconSize + gapY),
            IconSize, IconSize);
    }
}
