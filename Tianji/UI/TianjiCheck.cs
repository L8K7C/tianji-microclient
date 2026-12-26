using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace Tianji.UI;

/// <summary>深色设置面板里的勾选框：14px 方框 + 纸色勾，避开系统蓝色。</summary>
internal sealed class TianjiCheck : CheckBox
{
    private bool _hover;

    public TianjiCheck()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
                 | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Appearance = Appearance.Normal;
        FlatStyle = FlatStyle.Flat;
        AutoSize = false;
        Height = 24;
        BackColor = TianjiBrand.Ink;
        ForeColor = TianjiBrand.Paper;
        Font = TianjiBrand.Sans(11);
        Cursor = Cursors.Hand;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(LiquidGlassTheme.Active ? LiquidGlassTheme.Panel : BackColor);
        if (LiquidGlassTheme.Active) LiquidGlassTheme.Material(g, ClientRectangle, LiquidGlassTheme.Panel, TjTheme.BoxRadius);
        g.SmoothingMode = SmoothingMode.None;

        var box = new Rectangle(0, (Height - 14) / 2, 14, 14);
        using (var p = new Pen(LiquidGlassTheme.Active ? Checked || _hover ? LiquidGlassTheme.Accent : LiquidGlassTheme.Edge : Checked || _hover ? TianjiBrand.Paper : TianjiBrand.Line2, 1f))
            g.DrawRectangle(p, box.X + 0.5f, box.Y + 0.5f, box.Width - 1, box.Height - 1);

        if (Checked)
        {
            using var cp = new Pen(LiquidGlassTheme.Active ? LiquidGlassTheme.Text : TianjiBrand.Paper, 1.6f);
            g.DrawLine(cp, box.X + 3, box.Y + 7, box.X + 6, box.Y + 10);
            g.DrawLine(cp, box.X + 6, box.Y + 10, box.X + 11, box.Y + 3);
        }

        TextRenderer.DrawText(g, Text, Font, new Rectangle(22, 0, Width - 22, Height), LiquidGlassTheme.Active ? LiquidGlassTheme.Text : ForeColor,
            TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter
            | TextFormatFlags.Left | TextFormatFlags.SingleLine);
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        _hover = true;
        Invalidate();
        base.OnMouseEnter(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        _hover = false;
        Invalidate();
        base.OnMouseLeave(e);
    }
}
