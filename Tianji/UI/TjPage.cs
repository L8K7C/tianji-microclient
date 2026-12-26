using System.Drawing;
using System.Drawing.Drawing2D;

namespace Tianji.UI;

/// <summary>
/// 自绘标签页的公共底子：和「基础设置」同一套外观 ——
/// 页面底色 <see cref="TjTheme.Pane"/>、面板 4px 圆角 + #DCDCDC 描边、标题在面板内左上、
/// 三行控件 Row1/Row2/Row3（30/65/100，行高 22），面板高 127 → 底下留 6px 再接分隔线。
/// 控件用基础设置页那几个自绘类（TjCheck / TjRadio / TjButton / TjSpin），保证几页看起来是一套。
/// 娱乐助手、查询助手都从这里派生。
/// </summary>
internal abstract class TjPage : UserControl
{
    protected const int Row1 = 30;
    protected const int Row2 = 65;
    protected const int Row3 = 100;
    protected const int PanelH = 127;

    protected float Ui = 1f;
    protected readonly Action<string>? Status;
    protected readonly Font LabelFont = UiFont.Pt("Microsoft YaHei UI", 9f);
    protected readonly Font TitleFont = UiFont.Pt("Microsoft YaHei UI", 9f, FontStyle.Bold);
    protected readonly Font SmallFont = UiFont.Pt("Microsoft YaHei UI", 8.5f);
    protected readonly ToolTip Tip = ClientToolTips.Attach(new() { InitialDelay = 200, AutoPopDelay = 15000 });

    private readonly List<(Rectangle Rect, string Title)> _panels = new();
    private readonly List<(Rectangle Box, string Text, Color Color, Font Font)> _labels = new();

    protected const string PendingTip = "社区版暂不支持此功能";

    protected TjPage(Action<string>? status)
    {
        Status = status;
        AutoScaleMode = AutoScaleMode.None;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
                 | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = TjTheme.Pane;
        ForeColor = Color.FromArgb(0x33, 0x33, 0x33);
        Font = LabelFont;
        Bounds = TjLayout.Content with { X = 0, Y = 0 };
    }

    public void SetUiScale(float scale)
    {
        Ui = UiScaling.ControlScale(scale);
        UiScaling.Apply(this, Ui);
        Invalidate();
    }

    // ---------------- 构件 ----------------

    protected Rectangle Panel(int x, int w, string title)
    {
        var r = new Rectangle(x, 0, w, PanelH);
        _panels.Add((r, title));
        return r;
    }

    protected void Caption(string text, int x, int y, int w, Color? color = null, Font? font = null) =>
        _labels.Add((new Rectangle(x, y, w, 22), text, color ?? Color.FromArgb(0x33, 0x33, 0x33), font ?? LabelFont));

    protected TjCheck Check(string text, int x, int y, int w, bool value, Action<bool>? set, string? tip = null)
    {
        var c = new TjCheck { Text = text, Left = x, Top = y, Width = w, Height = 22, Checked = value, Font = LabelFont };
        if (set is null) { c.Enabled = false; tip ??= PendingTip; }
        else c.CheckedChanged += (_, _) => set(c.Checked);
        if (tip is not null) Tip.SetToolTip(c, tip);
        Controls.Add(c);
        return c;
    }

    protected TjRadio Radio(string text, string group, int x, int y, int w, bool value, Action? set, string? tip = null)
    {
        var c = new TjRadio { Text = text, Group = group, Left = x, Top = y, Width = w, Height = 22, Checked = value, Font = LabelFont };
        if (set is null) { c.Enabled = false; tip ??= PendingTip; }
        else c.CheckedChanged += (_, _) => { if (c.Checked) set(); };
        if (tip is not null) Tip.SetToolTip(c, tip);
        Controls.Add(c);
        return c;
    }

    protected TjButton Btn(string text, int x, int y, int w, Action? click, string? tip = null)
    {
        var b = new TjButton
        {
            Text = text, Left = x, Top = y, Width = w, Height = 22, Font = LabelFont,
            Enabled = click is not null, Cursor = click is null ? Cursors.Default : Cursors.Hand,
        };
        if (click is not null) b.Click += (_, _) => click();
        else tip ??= PendingTip;
        if (tip is not null) Tip.SetToolTip(b, tip);
        Controls.Add(b);
        return b;
    }

    /// <summary>"敬请期待"占位按钮。</summary>
    protected TjButton Soon(int x, int y, int w) => Btn("敬请期待", x, y, w, null, "敬请期待");

    protected TjSpin Spin(int x, int y, int w, decimal min, decimal max, decimal value, string prefix, Action<decimal>? set)
    {
        var n = new TjSpin
        {
            Left = x, Top = y, Width = w, Height = 22, Font = LabelFont,
            Minimum = min, Maximum = max, Increment = 1, Prefix = prefix,
        };
        n.Value = Math.Clamp(value, min, max);
        if (set is null) { n.Enabled = false; Tip.SetToolTip(n, PendingTip); }
        else n.ValueChanged += (_, _) => set(n.Value);
        Controls.Add(n);
        return n;
    }

    // ---------------- 绘制 ----------------

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        var state = g.Save();
        if (Math.Abs(Ui - 1f) >= 0.001f) g.ScaleTransform(Ui, Ui);
        try
        {
            g.Clear(TjTheme.AF(BackColor));
            if (LiquidGlassTheme.Active) LiquidGlassTheme.Canvas(g, new Rectangle(0, 0, (int)Math.Ceiling(ClientSize.Width / Ui), (int)Math.Ceiling(ClientSize.Height / Ui)));
            g.SmoothingMode = SmoothingMode.None;
            foreach (var (r, title) in _panels)
            {
                if (LiquidGlassTheme.Active) LiquidGlassTheme.Material(g, r, LiquidGlassTheme.Panel, TjTheme.CardRadius);
                BasicSettingsPanel.RoundRect(g, r, BasicSettingsPanel.PanelRadius, BasicSettingsPanel.Edge);
                DrawText(g, title, TitleFont, new Rectangle(r.X + 4, r.Y + 2, r.Width - 8, 18), Color.FromArgb(0x33, 0x33, 0x33));
            }
            foreach (var (box, text, color, font) in _labels) DrawText(g, text, font, box, color);
            PaintExtra(g);
        }
        finally { g.Restore(state); }
    }

    /// <summary>派生页自己的额外绘制（逻辑坐标，已经套了缩放）。</summary>
    protected virtual void PaintExtra(Graphics g) { }

    protected void DrawText(Graphics g, string text, Font font, Rectangle box, Color color,
        TextFormatFlags extra = TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis)
    {
        var flags = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.Left | extra;
        if (Math.Abs(Ui - 1f) < 0.001f)
        {
            TextRenderer.DrawText(g, text, font, box, TjTheme.AT(color), flags);
            return;
        }
        // 缩放下 TextRenderer 不认 Graphics 变换：先撤掉变换，用物理坐标 + 放大字号画
        var state = g.Save();
        g.ResetTransform();
        using var scaled = new Font(font.FontFamily, font.Size * Ui, font.Style, font.Unit);
        var sb = new Rectangle((int)Math.Round(box.X * Ui), (int)Math.Round(box.Y * Ui),
            (int)Math.Round(box.Width * Ui), (int)Math.Round(box.Height * Ui));
        TextRenderer.DrawText(g, text, scaled, sb, TjTheme.AT(color), flags);
        g.Restore(state);
    }
}
