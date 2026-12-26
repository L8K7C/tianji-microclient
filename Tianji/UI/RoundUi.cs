using System.Drawing;
using System.Drawing.Drawing2D;

namespace Tianji.UI;

/// <summary>
/// 标准 WinForms 控件的圆角。
/// 宠物助手 / 回放助手是 GroupBox + Flat 按钮拼的，系统画的是直角；这里接管它们的边框绘制：
///   - GroupBox：4px 抗锯齿圆角框 + 标题（不改布局、不改子控件）；
///   - FlatStyle.Flat 按钮：3px 圆角描边，四角用父容器底色补掉。
/// FlatStyle.System 的按钮是系统主题按钮（Win10/11 本来就带圆角），不动。
/// 用法：面板构造末尾 <c>RoundUi.Apply(this)</c>；之后再加进来的控件也会自动接上（ControlAdded）。
/// </summary>
internal static class RoundUi
{
    private static readonly Color FrameEdge = Color.FromArgb(0xDC, 0xDC, 0xDC);

    public static void Apply(Control root)
    {
        if (TjTheme.IsGameSurface(root)) return;
        LiquidGlassTheme.Hook(root);
        Hook(root);
        if (!Watched.TryGetValue(root, out _))
        {
            Watched.Add(root, Mark);
            root.ControlAdded += (_, e) =>
            {
                if (e.Control is not { } c) return;
                if (LiquidGlassTheme.Active && root.IsHandleCreated) TjTheme.DarkControlTree(c);
                Apply(c);
            };
        }
        foreach (Control c in root.Controls) Apply(c);
    }

    private static void Hook(Control c)
    {
        if (Hooked.TryGetValue(c, out _)) return;   // 只接一次（不占用 Tag，别的代码在用）
        switch (c)
        {
            case GroupBox gb:
                Hooked.Add(c, Mark);
                gb.Paint += PaintGroup;
                gb.Invalidate();
                break;
            case Button { FlatStyle: FlatStyle.Flat } b:
                Hooked.Add(c, Mark);
                b.Paint += PaintFlatButton;
                b.Invalidate();
                break;
        }
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Control, object> Hooked = new();
    private static readonly object Mark = new();
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Control, object> Watched = new();

    internal static Color BackOf(Control c)
    {
        for (var p = c.Parent; p is not null; p = p.Parent)
            if (p.BackColor.A == 255) return p.BackColor;
        return SystemColors.Control;
    }

    /// <summary>GroupBox 自己画完直角框后（Paint 事件在 OnPaint 末尾触发）整块盖掉，重画圆角框和标题。</summary>
    private static void PaintGroup(object? sender, PaintEventArgs e)
    {
        if (sender is not GroupBox gb) return;
        var g = e.Graphics;
        var back = gb.BackColor.A == 255 ? gb.BackColor : BackOf(gb);
        g.Clear(TjTheme.AF(back));

        var text = gb.Text ?? "";
        var flags = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.Left;
        var ts = string.IsNullOrEmpty(text) ? Size.Empty : TextRenderer.MeasureText(g, text, gb.Font, Size.Empty, flags);
        int top = Math.Max(0, ts.Height / 2);
        var frame = new Rectangle(0, top, gb.Width - 1, gb.Height - top - 1);
        if (LiquidGlassTheme.Active) LiquidGlassTheme.Material(g, frame, LiquidGlassTheme.Panel, TjTheme.CardRadius);
        TjTheme.RoundEdge(g, FrameEdge, frame, TjTheme.CardRadius);

        if (ts.Width > 0)
        {
            var tr = new Rectangle(8, 0, ts.Width + 4, ts.Height);
            using (var b = new SolidBrush(TjTheme.AF(back))) g.FillRectangle(b, tr);
            TextRenderer.DrawText(g, text, gb.Font, new Rectangle(tr.X + 2, 0, ts.Width + 2, ts.Height),
                TjTheme.AT(gb.Enabled ? gb.ForeColor : SystemColors.GrayText), flags);
        }
    }

    /// <summary>Flat 按钮：去掉系统直角边框后，补四角 + 画 3px 圆角描边（颜色沿用 FlatAppearance.BorderColor）。</summary>
    private static void PaintFlatButton(object? sender, PaintEventArgs e)
    {
        if (sender is not Button b) return;
        var g = e.Graphics;
        var r = new Rectangle(0, 0, b.Width, b.Height);
        var edge = b.FlatAppearance.BorderColor.IsEmpty || b.FlatAppearance.BorderColor.A == 0
            ? FrameEdge : b.FlatAppearance.BorderColor;
        // ① 盖掉系统画的 1px 直角边 ② 四角补父容器底色 ③ 描圆角边
        var old = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.None;
        using (var face = new Pen(b.BackColor))   // 按钮面色就是 BackColor（深色时 DarkControls 已换过），别再换
            g.DrawRectangle(face, 0, 0, b.Width - 1, b.Height - 1);
        g.SmoothingMode = old;
        using (var path = TjTheme.Rounded(new Rectangle(0, 0, b.Width + 1, b.Height + 1), TjTheme.BoxRadius))
        using (var outside = new Region(r))
        {
            outside.Exclude(path);
            using var bb = new SolidBrush(TjTheme.AF(BackOf(b)));
            g.FillRegion(bb, outside);
        }
        TjTheme.RoundEdge(g, edge, r, TjTheme.BoxRadius);
        if (LiquidGlassTheme.Active && b.Width > 10 && b.Height > 8)
        {
            using var sheen = new Pen(Color.FromArgb(TjTheme.Dark ? 35 : 160, Color.White));
            g.DrawLine(sheen, TjTheme.BoxRadius, 2, b.Width - TjTheme.BoxRadius - 1, 2);
        }
    }
}
