using System.Drawing;

namespace Tianji.Core.Behavior;

internal enum WorkspaceCardPlacement { Closed, Floating, Bottom }

/// <summary>只排客户端界面。全部输入为物理像素，游戏区尺寸是固定预算。</summary>
internal readonly record struct WorkspaceCardLayout(WorkspaceCardPlacement Placement, int RailWidth, int BottomHeight)
{
    internal static WorkspaceCardLayout Plan(bool open, bool pinned, bool live, int workWidth, int gameWidth,
        int gap, int minimumRailWidth, int preferredRailWidth, int cardHeight, int availableBelow)
    {
        int side = Math.Max(0, workWidth - gameWidth - gap);
        int rail = !live && side >= minimumRailWidth ? Math.Min(side, preferredRailWidth) : 0;
        if (!open) return new(WorkspaceCardPlacement.Closed, rail, 0);
        // 右栏由播报和本阵独立占用。固定的助手承接在计数条下面。
        if (!pinned || availableBelow <= 0) return new(WorkspaceCardPlacement.Floating, rail, 0);
        return new(WorkspaceCardPlacement.Bottom, rail, Math.Min(cardHeight, availableBelow));
    }

    internal static Point ClampCard(Point position, Size card, Rectangle workspace) => new(
        Math.Clamp(position.X, workspace.Left, Math.Max(workspace.Left, workspace.Right - card.Width)),
        Math.Clamp(position.Y, workspace.Top, Math.Max(workspace.Top, workspace.Bottom - card.Height)));

    internal static bool IsNearDock(Rectangle card, Rectangle dock, int distance) =>
        Math.Abs(card.Left - dock.Left) <= distance && Math.Abs(card.Top - dock.Top) <= distance;

    internal static int ReportHeight(int available, int wantedLineup, int minimumReport, int minimumLineup)
    {
        int minimum = Math.Min(available, minimumReport);
        return Math.Clamp(available - wantedLineup, minimum, Math.Max(minimum, available - minimumLineup));
    }
}
