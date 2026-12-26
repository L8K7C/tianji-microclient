using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;

namespace Tianji.UI;

/// <summary>
/// 绘制全部走 GDI+/TextRenderer，保证 12px 微软雅黑在 96dpi 下与 Qt 版逐像素接近。
/// </summary>
internal static class TjTheme
{
    public static Color Bg = Color.FromArgb(0xF0, 0xF0, 0xF0);
    public static readonly Color White = Color.White;
    public static readonly Color ToolbarLine = Color.FromArgb(0xB9, 0xB9, 0xB9);
    public static readonly Color SepLine = Color.FromArgb(0xD3, 0xD3, 0xD3);
    public static readonly Color TabFill = Color.FromArgb(0xF3, 0xF3, 0xF3);
    public static readonly Color TabSel = Color.FromArgb(0xF9, 0xF9, 0xF9);
    public static readonly Color TabLine = Color.FromArgb(0xE5, 0xE5, 0xE5);
    public static Color Pane = Color.FromArgb(0xF9, 0xF9, 0xF9);

    public static Color Card = Color.FromArgb(0xF8, 0xF8, 0xF8);
    public static readonly Color CardBorder = Color.FromArgb(0xA5, 0xA5, 0xA5);
    public static Color CardHover = Color.FromArgb(0xE8, 0xF0, 0xFF);
    public static Color CardActive = Color.FromArgb(0xFF, 0xF8, 0xDC);
    public static readonly Color CardHoverBorder = Color.FromArgb(0x9B, 0xA0, 0xAA);

    /// <summary>奶位高亮的名字色。</summary>
    public static Color MilkName = Color.FromArgb(0x00, 0x00, 0xFF);

    /// <summary>强控技能名（计数助手 / 本阵点兵；2026-10-31 用户要求标红）。</summary>
    public static readonly Color HardControl = Color.FromArgb(0xE0, 0x10, 0x10);

    public static readonly Color Hp = Color.FromArgb(0x00, 0x88, 0xFF);
    public static readonly Color PpLow = Color.FromArgb(0xFF, 0x00, 0x00);
    public static readonly Color BarTrack = Color.FromArgb(0xE6, 0xE6, 0xE6);
    public static readonly Color BarBorder = Color.FromArgb(0xBC, 0xBC, 0xBC);
    public static readonly Color BarA = Color.FromArgb(0xFF, 0x22, 0x66);
    public static readonly Color BarB = Color.FromArgb(0xFF, 0x22, 0x8E);

    public static readonly Color BtnFace = Color.FromArgb(0xFD, 0xFD, 0xFD);
    public static readonly Color BtnBorder = Color.FromArgb(0xD0, 0xD0, 0xD0);
    public static readonly Color BtnBorderBottom = Color.FromArgb(0xBA, 0xBA, 0xBA);
    public static readonly Color ComboFace = Color.FromArgb(0xFE, 0xFE, 0xFE);
    public static readonly Color ComboBorderBottom = Color.FromArgb(0x83, 0x83, 0x83);
    public static readonly Color CheckBorder = Color.FromArgb(0x66, 0x66, 0x66);
    public static readonly Color CheckFace = Color.FromArgb(0xF3, 0xF3, 0xF3);
    public static readonly Color GamePlaceholder = Color.FromArgb(0x14, 0x18, 0x1C);

    public static readonly Font Ui = UiFont.Pt("Microsoft YaHei UI", 9f, FontStyle.Regular);
    private static readonly Font UiBold = UiFont.Pt("Microsoft YaHei UI", 9f, FontStyle.Bold);
    public static readonly Font UiSmall = UiFont.Pt("Microsoft YaHei UI", 7.5f, FontStyle.Regular);
    public static readonly Font BadgeCount = UiFont.Pt("Microsoft YaHei UI", 7.5f, FontStyle.Bold);

    // 做法：所有颜色仍按「浅色」写，画的那一刻按用途换成深色 —— 这样浅色模式 0 像素变化，也不用给每个控件配两套色。
    //   AT = 文字色：黑/深灰 → 白/浅灰，浅色文字（彩条上的白字）不动；
    // 有颜色的（血条粉、精力蓝、强控红、奶位蓝…）一律不动。

    /// <summary>深色适配开关（AppearanceTheme.Apply 按配置写）。</summary>
    public static bool Dark;

    private static readonly (int L, int D)[] SurfaceMap =
        { (0x90, 0x82), (0xA5, 0x78), (0xB9, 0x68), (0xD0, 0x55), (0xE5, 0x3C), (0xEC, 0x30), (0xF0, 0x1E), (0xF9, 0x29), (0xFF, 0x2D) };
    private static readonly (int L, int D)[] TextMap =
        { (0x00, 0xFF), (0x1A, 0xF2), (0x33, 0xE6), (0x44, 0xD8), (0x66, 0xB8), (0x88, 0x9C), (0x90, 0x98) };

    private static int Lerp(int v, (int L, int D)[] map)
    {
        if (v <= map[0].L) return map[0].D;
        for (int i = 1; i < map.Length; i++)
            if (v <= map[i].L)
            {
                var (l0, d0) = map[i - 1];
                var (l1, d1) = map[i];
                return d0 + (d1 - d0) * (v - l0) / Math.Max(1, l1 - l0);
            }
        return map[^1].D;
    }

    /// <summary>灰度色（三通道差 &lt; 12）/ 浅色带一点色调（差 &lt; 60，比如悬停卡片的淡蓝）/ 彩色。</summary>
    private static int Spread(Color c) => Math.Max(c.R, Math.Max(c.G, c.B)) - Math.Min(c.R, Math.Min(c.G, c.B));
    private static int Lum(Color c) => (c.R + c.G + c.B) / 3;

    private static Color Gray(Color c, int v) => Color.FromArgb(c.A, v, v, v);

    /// <summary>填充色。</summary>
    public static Color AF(Color c)
    {
        if (LiquidGlassTheme.Active) return LiquidGlassTheme.Surface(c);
        if (!Dark) return WinterSkin.Surface(c);
        if (c.A == 0) return c;
        int sp = Spread(c), v = Lum(c);
        if (v < 0x90) return c;
        if (sp < 12)
        {
            if (WinterSkin.FrostScroll)
            {
                Color surface = v >= 0xF9 ? WinterSkin.InkPanel
                    : v >= 0xEF ? WinterSkin.Night : WinterSkin.InkSelected;
                return Color.FromArgb(c.A, surface);
            }
            return Gray(c, Lerp(v, SurfaceMap));
        }
        if (sp < 60 && v >= 0xC0)
        {
            int b = Lerp(v, SurfaceMap) + 0x16;   // 淡色调高亮（悬停卡片等）：深底上提亮一档，保留色调
            return Color.FromArgb(c.A, Math.Clamp(b + (c.R - v) * 6 / 10, 0, 255),
                Math.Clamp(b + (c.G - v) * 6 / 10, 0, 255), Math.Clamp(b + (c.B - v) * 6 / 10, 0, 255));
        }
        return c;
    }

    /// <summary>文字色。</summary>
    public static Color AT(Color c)
    {
        if (LiquidGlassTheme.Active) return LiquidGlassTheme.Ink(c);
        if (!Dark || c.A == 0) return c;
        int v = Lum(c);
        if (Spread(c) >= 12)
        {
            // 深色字（技能名的深红 / 深蓝、强控红…）在深底上看不清：往白里调一半，色相不变
            if (v >= 0x80) return c;
            return Color.FromArgb(c.A, (c.R + 0xFF) / 2, (c.G + 0xFF) / 2, (c.B + 0xFF) / 2);
        }
        return v < 0x90 ? Gray(c, Lerp(v, TextMap)) : c;
    }

    /// <summary>按「线条」换色的实心矩形。</summary>
    public static void Line(Graphics g, Color c, int x, int y, int w, int h)
    {
        if (w <= 0 || h <= 0) return;
        using var b = new SolidBrush(AL(c));
        g.FillRectangle(b, x, y, w, h);
    }

    /// <summary>线条 / 边框色。</summary>
    public static Color AL(Color c)
    {
        if (LiquidGlassTheme.Active) return LiquidGlassTheme.Border(c);
        if (!Dark) return WinterSkin.Edge(c);
        if (c.A == 0 || Spread(c) >= 12) return c;
        int v = Lum(c);
        if (WinterSkin.FrostScroll && v >= 0x90) return Color.FromArgb(c.A, WinterSkin.Bronze);
        return v < 0x90 ? Gray(c, Lerp(v, TextMap)) : Gray(c, Math.Min(0x80, Lerp(v, SurfaceMap) + 0x30));
    }

    private sealed class Orig { public Color? Back, Fore; public Color Border; public FlatStyle? Flat; public BorderStyle? Box; public bool OwnerDraw, FrostScroll, Dark; public int Revision; public DrawMode? Draw; public TabDrawMode? TabDraw; }
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Control, Orig> Origs = new();
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Control, object> Hooks = new();

    /// <summary>
    /// 控件的 Back/ForeColor 跟着深色适配换（开 → 记下原色再换深；关 → 还原）。
    /// 自绘控件画的时候也会再按 AF/AT 换一次 —— 两个函数对已经换过的颜色不再变（深底不再变、浅字不再变），所以重复调用安全。
    /// 游戏区（Flash / WebView2）和本来就是深色的东西（幕布、启动失败面板）不碰。
    /// </summary>
    public static void DarkControls(Control root)
    {
        foreach (Control c in root.Controls) DarkControlTree(c);
    }

    internal static bool IsGameSurface(Control c) => c is FlashHost or IClientGameSurface
        || (c.GetType().Namespace ?? "").StartsWith("Microsoft.Web.WebView2", StringComparison.Ordinal);

    internal static void DarkControlTree(Control c, bool deferHidden = false)
    {
        if (IsGameSurface(c) || c is RichTextBox && c.Parent is BroadcastForm) return;
        if (deferHidden && !c.Visible)
        {
            // 一个隐藏页只挂一次；真正显示时读取当时的配色，连续切换不会重放过期颜色。
            c.VisibleChanged -= ApplyThemeWhenVisible;
            c.VisibleChanged += ApplyThemeWhenVisible;
            return;
        }
        DarkOne(c, c.GetType().Namespace == typeof(Control).Namespace);
        if (c.HasChildren)
            foreach (Control child in c.Controls) DarkControlTree(child, deferHidden);
        if (deferHidden && c is BroadcastForm report) report.RefreshAppearance();
        c.Invalidate();
    }

    private static void ApplyThemeWhenVisible(object? sender, EventArgs e)
    {
        if (sender is not Control { Visible: true, IsDisposed: false, Disposing: false } c) return;
        c.VisibleChanged -= ApplyThemeWhenVisible;
        DarkControlTree(c, deferHidden: true);
    }

    /// <summary>独立弹窗（战前微操等）：窗体本身 + 里面的控件一起换。</summary>
    public static void DarkForm(Form f)
    {
        if (IsGameSurface(f)) return;
        DarkOne(f, false);
        DarkControls(f);
        if (LiquidGlassTheme.Active) RoundUi.Apply(f);
    }

    private static void DarkOne(Control c, bool standard)
    {
        if (Origs.TryGetValue(c, out var saved))
        {
            if ((Dark || LiquidGlassTheme.Active) && saved.Dark == Dark && saved.Revision == LiquidGlassTheme.Revision && saved.FrostScroll == WinterSkin.FrostScroll) return;
            RestoreControlAppearance(c, saved);
        }
        if (Dark || LiquidGlassTheme.Active)
        {
            // A child may already be inheriting the parent's dark colors.
            // Preserve local overrides so inherited colors can follow the parent again.
            var colors = TypeDescriptor.GetProperties(c);
            Color back = c.BackColor, fore = c.ForeColor;
            var o = new Orig
            {
                Back = colors[nameof(Control.BackColor)]!.ShouldSerializeValue(c) ? back : null,
                Fore = colors[nameof(Control.ForeColor)]!.ShouldSerializeValue(c) ? fore : null,
                FrostScroll = WinterSkin.FrostScroll,
                Dark = Dark, Revision = LiquidGlassTheme.Revision,
            };
            if (c is ButtonBase b0) { o.Flat = b0.FlatStyle; o.Border = b0.FlatAppearance.BorderColor; }
            if (c is ComboBox k0) { o.Flat = k0.FlatStyle; o.Draw = k0.DrawMode; }
            if (c is TextBoxBase t0) o.Box = t0.BorderStyle;
            if (c is UpDownBase u0) o.Box = u0.BorderStyle;
            if (c is ListView l0) { o.OwnerDraw = l0.OwnerDraw; o.Box = l0.BorderStyle; }
            if (c is ListBox lb0) o.Box = lb0.BorderStyle;
            if (c is TreeView tv0) o.Box = tv0.BorderStyle;
            if (c is TabControl tc0) o.TabDraw = tc0.DrawMode;
            Origs.Add(c, o);
            c.BackColor = LiquidGlassTheme.Active ? LiquidGlassTheme.ControlBackground(c, back) : AF(back);
            c.ForeColor = LiquidGlassTheme.Active ? LiquidGlassTheme.ControlForeground(fore, c.BackColor) : AT(fore);
            LiquidGlassTheme.Hook(c);
            // 下拉框 / 数字框不论是不是派生类（RoutineForm.CountBox 等）都按系统控件处理：它们的外观是系统主题画的
            if (c is ComboBox dc)
            {
                dc.FlatStyle = FlatStyle.Flat;
                if (dc.DropDownStyle == ComboBoxStyle.DropDownList)
                {
                    // 系统主题负责绘制 DropDownList 显示区，仅改 FlatStyle 无法保证已有控件采用深色背景。
                    // 改成自绘（设 DrawMode 会自动重建句柄），显示区和下拉列表都按 BackColor / ForeColor 画。
                    HookCombo(dc);
                    dc.DrawMode = DrawMode.OwnerDrawFixed;
                }
            }
            if (c is UpDownBase ud && ud.BorderStyle == BorderStyle.Fixed3D) ud.BorderStyle = BorderStyle.FixedSingle;
            if (LiquidGlassTheme.Active)
            {
                if (c is ListBox lb && lb.BorderStyle == BorderStyle.Fixed3D) lb.BorderStyle = BorderStyle.FixedSingle;
                if (c is ListView list && list.BorderStyle == BorderStyle.Fixed3D) list.BorderStyle = BorderStyle.FixedSingle;
                if (c is TreeView tree && tree.BorderStyle == BorderStyle.Fixed3D) tree.BorderStyle = BorderStyle.FixedSingle;
                if (c.GetType() == typeof(TabControl) && c is TabControl tab && tab.DrawMode == TabDrawMode.Normal)
                { HookTabs(tab); tab.DrawMode = TabDrawMode.OwnerDrawFixed; }
            }
            if (!standard) return;
            // 系统主题样式不认颜色（按钮 / 下拉框 / 3D 输入框 / 列表表头）：换成平面或自绘
            if (c is ButtonBase bb)
            {
                if (bb.FlatStyle is FlatStyle.System or FlatStyle.Standard)
                {
                    bb.FlatStyle = FlatStyle.Flat;
                    bb.BackColor = AF(Color.FromArgb(0xFD, 0xFD, 0xFD));
                    bb.FlatAppearance.BorderColor = AL(Color.FromArgb(0xD0, 0xD0, 0xD0));
                }
                HookDisabledText(bb);
            }
            if (c is TextBoxBase tb && tb.BorderStyle == BorderStyle.Fixed3D) tb.BorderStyle = BorderStyle.FixedSingle;
            if (c is ListView lv) { HookListView(lv); lv.OwnerDraw = true; }
        }
    }

    private static void RestoreControlAppearance(Control c, Orig saved)
    {
        Origs.Remove(c);
        if (saved.Back is { } backColor) c.BackColor = backColor;
        else c.ResetBackColor();
        if (saved.Fore is { } foreColor) c.ForeColor = foreColor;
        else c.ResetForeColor();
        if (c is ButtonBase rb && saved.Flat is { } fs) { rb.FlatStyle = fs; rb.FlatAppearance.BorderColor = saved.Border; }
        if (c is ComboBox rc)
        {
            if (saved.Flat is { } cs) rc.FlatStyle = cs;
            if (saved.Draw is { } dm) rc.DrawMode = dm;
        }
        if (c is UpDownBase ru && saved.Box is { } ubs) ru.BorderStyle = ubs;
        if (c is TextBoxBase rt && saved.Box is { } bs) rt.BorderStyle = bs;
        if (c is ListView rl) { rl.OwnerDraw = saved.OwnerDraw; if (saved.Box is { } box) rl.BorderStyle = box; }
        if (c is ListBox rlb && saved.Box is { } lbs) rlb.BorderStyle = lbs;
        if (c is TreeView rtv && saved.Box is { } tbs) rtv.BorderStyle = tbs;
        if (c is TabControl rtc && saved.TabDraw is { } tdm) rtc.DrawMode = tdm;
    }

    private static void HookTabs(TabControl tabs)
    {
        if (Hooks.TryGetValue(tabs, out _)) return;
        Hooks.Add(tabs, tabs);
        tabs.DrawItem += (_, e) =>
        {
            if (!LiquidGlassTheme.Active || e.Index < 0 || e.Index >= tabs.TabPages.Count) return;
            var page = tabs.TabPages[e.Index];
            var r = Rectangle.Inflate(e.Bounds, -1, -1);
            LiquidGlassTheme.Material(e.Graphics, r, e.Index == tabs.SelectedIndex ? LiquidGlassTheme.Selected : LiquidGlassTheme.Panel, 6);
            int inset = 4;
            if (tabs.ImageList is { } images)
            {
                int index = string.IsNullOrEmpty(page.ImageKey) ? page.ImageIndex : images.Images.IndexOfKey(page.ImageKey);
                if (index >= 0 && index < images.Images.Count)
                {
                    var icon = images.Images[index];
                    e.Graphics.DrawImage(icon, r.X + 4, r.Y + (r.Height - icon.Height) / 2, icon.Width, icon.Height);
                    inset += icon.Width + 3;
                }
            }
            TextRenderer.DrawText(e.Graphics, page.Text, tabs.Font,
                new Rectangle(r.X + inset, r.Y, Math.Max(0, r.Width - inset - 4), r.Height), LiquidGlassTheme.Text,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            if ((e.State & DrawItemState.Focus) != 0) e.DrawFocusRectangle();
        };
    }

    /// <summary>深色主题下提高禁用按钮文字的亮度，避免系统默认灰色与背景对比不足。</summary>
    private static void HookDisabledText(ButtonBase b)
    {
        if (Hooks.TryGetValue(b, out _)) return;
        Hooks.Add(b, b);
        b.Paint += (_, e) =>
        {
            if (!Dark || b.Enabled || b is not Button) return;
            var r = Rectangle.Inflate(b.ClientRectangle, -2, -2);
            using (var face = new SolidBrush(b.BackColor)) e.Graphics.FillRectangle(face, r);
            TextRenderer.DrawText(e.Graphics, b.Text, b.Font, b.ClientRectangle, Color.FromArgb(0x8C, 0x8C, 0x8C),
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine
                | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
        };
    }

    /// <summary>深色下拉框自绘：显示区和列表项都用控件的 BackColor / ForeColor，选中项蓝灰底。</summary>
    private static void HookCombo(ComboBox cb)
    {
        if (Hooks.TryGetValue(cb, out _)) return;
        Hooks.Add(cb, cb);
        cb.DrawItem += (_, e) =>
        {
            bool edit = (e.State & DrawItemState.ComboBoxEdit) != 0;
            bool sel = !edit && (e.State & DrawItemState.Selected) != 0;
            var back = sel ? Color.FromArgb(0x3C, 0x5A, 0x80) : cb.BackColor;
            using (var b = new SolidBrush(back)) e.Graphics.FillRectangle(b, e.Bounds);
            string text = e.Index >= 0 && e.Index < cb.Items.Count ? cb.GetItemText(cb.Items[e.Index]) ?? "" : edit ? cb.Text : "";
            var fore = cb.Enabled ? cb.ForeColor : Color.FromArgb(0x8C, 0x8C, 0x8C);
            TextRenderer.DrawText(e.Graphics, text, e.Font ?? cb.Font, new Rectangle(e.Bounds.X + 2, e.Bounds.Y, e.Bounds.Width - 2, e.Bounds.Height),
                sel ? Color.White : fore,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
        };
    }

    /// <summary>列表表头系统画（不认颜色）：深色下自绘表头，行照常画（DrawDefault，用已换深的 BackColor）。</summary>
    private static void HookListView(ListView lv)
    {
        if (Hooks.TryGetValue(lv, out _)) return;
        Hooks.Add(lv, lv);
        lv.DrawColumnHeader += (_, e) =>
        {
            if (!Dark && !LiquidGlassTheme.Active) { e.DrawDefault = true; return; }
            using (var bg = new SolidBrush(LiquidGlassTheme.Active ? LiquidGlassTheme.Panel : Color.FromArgb(0x33, 0x33, 0x34))) e.Graphics.FillRectangle(bg, e.Bounds);
            using (var line = new Pen(LiquidGlassTheme.Active ? LiquidGlassTheme.Edge : Color.FromArgb(0x55, 0x55, 0x56)))
            {
                e.Graphics.DrawLine(line, e.Bounds.Right - 1, e.Bounds.Top, e.Bounds.Right - 1, e.Bounds.Bottom - 1);
                e.Graphics.DrawLine(line, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right - 1, e.Bounds.Bottom - 1);
            }
            var tr = new Rectangle(e.Bounds.X + 4, e.Bounds.Y, e.Bounds.Width - 6, e.Bounds.Height);
            TextRenderer.DrawText(e.Graphics, e.Header?.Text ?? "", e.Font ?? lv.Font, tr, LiquidGlassTheme.Active ? LiquidGlassTheme.Text : Color.FromArgb(0xE6, 0xE6, 0xE6),
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
        };
        lv.DrawItem += (_, e) => e.DrawDefault = true;
        lv.DrawSubItem += (_, e) => e.DrawDefault = true;
    }

    public static void Fill(Graphics g, Color c, Rectangle r)
    {
        if (r.Width <= 0 || r.Height <= 0) return;
        if (LiquidGlassTheme.Active && r.Width >= 24 && r.Height >= 18 && LiquidGlassTheme.IsSurface(AF(c)))
        { LiquidGlassTheme.Material(g, r, AF(c), BoxRadius); return; }
        using var b = new SolidBrush(AF(c));
        g.FillRectangle(b, r);
    }

    public static void Fill(Graphics g, Color c, int x, int y, int w, int h) => Fill(g, c, new Rectangle(x, y, w, h));

    public static void Border(Graphics g, Color c, Rectangle r)
    {
        Fill(g, c, r.X, r.Y, r.Width, 1);
        Fill(g, c, r.X, r.Y + r.Height - 1, r.Width, 1);
        Fill(g, c, r.X, r.Y, 1, r.Height);
        Fill(g, c, r.X + r.Width - 1, r.Y, 1, r.Height);
    }

    /// <summary>宠物卡的槽位随画布缩放，边框贴在槽内最外侧的一个设备像素上。</summary>
    public static void SlotBorder(Graphics g, Rectangle slot, Color ink, int cornerSize = 0)
    {
        Point[] points = [slot.Location, new(slot.Right, slot.Bottom),
            new(slot.Right - cornerSize, slot.Bottom - cornerSize)];
        g.TransformPoints(CoordinateSpace.Device, CoordinateSpace.World, points);
        var topLeft = points[0];
        int right = points[1].X - 1, bottom = points[1].Y - 1;
        if (right <= topLeft.X || bottom <= topLeft.Y) return;
        var state = g.Save();
        try
        {
            g.ResetTransform();
            g.PageUnit = GraphicsUnit.Pixel;
            g.PageScale = 1f;
            g.SmoothingMode = SmoothingMode.None;
            g.PixelOffsetMode = PixelOffsetMode.None;
            using var pen = new Pen(ink, 1f);
            g.DrawRectangle(pen, topLeft.X, topLeft.Y, right - topLeft.X, bottom - topLeft.Y);
            if (cornerSize > 0)
            {
                // 小格的右、下两条边和头像共用，只画内侧的折线。
                var corner = points[2];
                g.DrawLine(pen, corner.X, corner.Y, right - 1, corner.Y);
                g.DrawLine(pen, corner.X, corner.Y + 1, corner.X, bottom - 1);
            }
        }
        finally { g.Restore(state); }
    }

    /// <summary>Qt Fusion 风格按钮：圆角 + 上浅下深。GDI+ 抗锯齿只在这类小图元上开。</summary>
    public static void RoundBox(Graphics g, Rectangle r, Color face, Color border, Color borderBottom, int radius)
    {
        if (LiquidGlassTheme.Active)
        {
            LiquidGlassTheme.Material(g, r, AF(face), BoxRadius);
            RoundEdge(g, border, r, BoxRadius);
            return;
        }
        var old = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var path = Rounded(r, radius))
        {
            using var b = new SolidBrush(AF(face));
            g.FillPath(b, path);
            using var p = new Pen(AL(border));
            g.DrawPath(p, path);
        }
        // 下边框压深一档（参考图第 25 行是 #BABABA）
        using (var p2 = new Pen(AL(borderBottom)))
            g.DrawLine(p2, r.X + 2, r.Y + r.Height - 1, r.X + r.Width - 3, r.Y + r.Height - 1);
        g.SmoothingMode = old;
    }

    /// <summary>
    /// 统一圆角：卡片、面板、浮窗、播报窗 4px，
    /// 按钮、输入框、标签页 3px。基础设置页（BasicSettingsPanel.PanelRadius/BoxRadius）是同一套数。
    /// </summary>
    public static int CardRadius => LiquidGlassTheme.Active ? LiquidGlassTheme.Radius : 4;
    public static int BoxRadius => LiquidGlassTheme.Active ? Math.Min(8, LiquidGlassTheme.Radius) : 3;

    /// <summary>抗锯齿圆角填充。</summary>
    public static void RoundFill(Graphics g, Color c, Rectangle r, int radius, bool applyTheme = true)
    {
        if (r.Width <= 0 || r.Height <= 0) return;
        if (LiquidGlassTheme.Active && applyTheme && LiquidGlassTheme.IsSurface(AF(c)))
        { LiquidGlassTheme.Material(g, r, AF(c), radius); return; }
        var old = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var fill = applyTheme ? AF(c) : c;
        using (var path = Rounded(r, radius))
        using (var b = new SolidBrush(fill))
        using (var pen = new Pen(fill, 1f))
        {
            g.FillPath(b, path);
            g.DrawPath(pen, path);   // 填充路径右/下各少半像素，描一圈同色补齐
        }
        g.SmoothingMode = old;
    }

    /// <summary>抗锯齿圆角描边（宽 <paramref name="width"/>，向内收，不画出 r 外）。</summary>
    public static void RoundEdge(Graphics g, Color c, Rectangle r, int radius, int width = 1)
    {
        if (r.Width <= 0 || r.Height <= 0) return;
        var old = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var p = new Pen(AL(c), 1f))
            for (int i = 0; i < width; i++)
            {
                var ri = Rectangle.Inflate(r, -i, -i);
                if (ri.Width <= 0 || ri.Height <= 0) break;
                using var path = Rounded(ri, Math.Max(0, radius - i));
                g.DrawPath(p, path);
            }
        g.SmoothingMode = old;
    }

    /// <summary>只圆上面两个角（标签页：下边贴着面板）。</summary>
    public static GraphicsPath RoundedTop(Rectangle r, int radius)
    {
        var p = new GraphicsPath();
        int d = radius * 2;
        if (d <= 0) { p.AddRectangle(r); return p; }
        p.AddLine(r.X, r.Bottom, r.X, r.Y + radius);
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d - 1, r.Y, d, d, 270, 90);
        p.AddLine(r.Right - 1, r.Y + radius, r.Right - 1, r.Bottom);
        return p;
    }

    public static GraphicsPath Rounded(Rectangle r, int radius)
    {
        var p = new GraphicsPath();
        int d = radius * 2;
        if (d <= 0) { p.AddRectangle(r); return p; }
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d - 1, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d - 1, r.Bottom - d - 1, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d - 1, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    /// <summary>
    /// 缩放渲染开关：GDI 的 TextRenderer 不认 Graphics 变换，缩放后文字会糊/错位；
    /// 打开这个开关时改走 GDI+ DrawString（认变换、抗锯齿），只在"整体等比缩放"时启用。
    /// </summary>
    public static bool GdiPlus;

    /// <summary>
    /// 浮窗整体 ScaleTransform 时为 true：BadgePaint 里的 GDI 文字不认 Graphics 变换，
    /// 这时改走 DrawString，让文字跟着卡片一起放大。主窗/浮窗 100% 时保持 false，像素不变。
    /// </summary>
    public static bool TransformText;

    /// <summary>ChromeSurface 等比缩放时设置；文字改走物理字号的 GDI，避免 DrawString 在变换下发糊。</summary>
    public static float UiScale = 1f;

    private static Font? _scaledUi;
    private static Font? _scaledUiBold;
    private static float _scaledUiAt;

    private static Font ScaledUi(bool bold = false)
    {
        if (_scaledUi is null || Math.Abs(_scaledUiAt - UiScale) > 0.001f)
        {
            _scaledUi?.Dispose();
            _scaledUiBold?.Dispose();
            _scaledUiBold = null;
            _scaledUi = new Font(Ui.FontFamily, Ui.Size * UiScale, Ui.Style, Ui.Unit);
            _scaledUiAt = UiScale;
        }
        return bold ? _scaledUiBold ??= new Font(UiBold.FontFamily, UiBold.Size * UiScale, UiBold.Style, UiBold.Unit) : _scaledUi;
    }

    private static Rectangle ScaleRect(Rectangle r, int dx, int dy) => new(
        (int)Math.Round((r.X + dx) * UiScale), (int)Math.Round((r.Y + dy) * UiScale),
        (int)Math.Round(r.Width * UiScale), (int)Math.Round(r.Height * UiScale));

    private static readonly StringFormat SfLeft = new(StringFormat.GenericTypographic)
    {
        Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center,
        FormatFlags = StringFormatFlags.NoWrap | StringFormatFlags.NoClip,
    };

    private static readonly StringFormat SfCenter = new(StringFormat.GenericTypographic)
    {
        Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center,
        FormatFlags = StringFormatFlags.NoWrap | StringFormatFlags.NoClip,
    };

    /// <summary>外观助手·高差：所有卡片/工具栏文字整体上下挪几像素（换字体后基线偏了用）。</summary>
    public static int TextDy;

    // 面板的 TextRenderer 不跟随 Graphics.ScaleTransform，文字与矩形只按面板比例缩放一次。
    internal static void DrawPanelText(Graphics g, string text, Font font, Rectangle box, Color color, float scale)
    {
        const TextFormatFlags flags = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine
            | TextFormatFlags.VerticalCenter | TextFormatFlags.Left;
        if (Math.Abs(scale - 1f) < 0.001f)
        {
            TextRenderer.DrawText(g, text, font, box, AT(color), flags);
            return;
        }
        using var scaledFont = new Font(font.FontFamily, font.Size * scale, font.Style, font.Unit);
        var scaledBox = new Rectangle(
            (int)Math.Round(box.X * scale), (int)Math.Round(box.Y * scale),
            (int)Math.Round(box.Width * scale), (int)Math.Round(box.Height * scale));
        TextRenderer.DrawText(g, text, scaledFont, scaledBox, AT(color), flags);
    }

    public static void Text(Graphics g, string s, Rectangle r, Color c, bool centerX, int dx = 0, int dy = 0,
        bool bold = false)
    {
        if (string.IsNullOrEmpty(s)) return;
        c = AT(c);
        dy += TextDy;
        if (WindowPrintContext.Active)
        {
            using var brush = new SolidBrush(c);
            WindowPrintContext.DrawClippedString(g, s, bold ? UiBold : Ui, brush,
                new RectangleF(r.X + dx, r.Y + dy, r.Width, r.Height), centerX ? SfCenter : SfLeft);
            return;
        }
        if (Math.Abs(UiScale - 1f) >= 0.001f)
        {
            var flags0 = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine
                         | TextFormatFlags.VerticalCenter;
            flags0 |= centerX ? TextFormatFlags.HorizontalCenter : TextFormatFlags.Left;
            TextRenderer.DrawText(g, s, ScaledUi(bold), ScaleRect(r, dx, dy), c, flags0);
            return;
        }
        var box = new RectangleF(r.X + dx, r.Y + dy, r.Width, r.Height);
        if (GdiPlus)
        {
            using var brush = new SolidBrush(c);
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            g.DrawString(s, bold ? UiBold : Ui, brush, box, centerX ? SfCenter : SfLeft);
            return;
        }
        var flags = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine
                    | TextFormatFlags.VerticalCenter | TextFormatFlags.PreserveGraphicsClipping;
        flags |= centerX ? TextFormatFlags.HorizontalCenter : TextFormatFlags.Left;
        TextRenderer.DrawText(g, s, bold ? UiBold : Ui, new Rectangle(r.X + dx, r.Y + dy, r.Width, r.Height), c, flags);
    }

    private static readonly Dictionary<int, Font> FitFonts = new();

    /// <summary>
    /// 放不下就缩字（2026-10-31：血量"732/732"在 40px 的蓝框里两头被裁）。
    /// 放得下 → 和 <see cref="Text"/> 完全一样（100% 下原有内容 0 像素差异）；放不下 → 按比例缩小字号（最小 7px）再画。
    /// </summary>
    public static void TextFit(Graphics g, string s, Rectangle r, Color c, bool centerX, int dx = 0, int dy = 0)
    {
        if (string.IsNullOrEmpty(s)) return;
        int w = WindowPrintContext.Active
            ? (int)Math.Ceiling(g.MeasureString(s, Ui, int.MaxValue, SfLeft).Width)
            : TextRenderer.MeasureText(s, Ui, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix).Width;
        int room = r.Width - 2;
        if (w <= room || room <= 0) { Text(g, s, r, c, centerX, dx, dy); return; }
        c = AT(c);   // 上面那条走 Text，它自己换；这里只管缩字分支
        dy += TextDy;   // 放得下的分支走 Text（它自己加高差），这里只管缩字分支
        float px = Math.Max(7f, (float)Math.Floor(Ui.Size * room / w * 2f) / 2f);   // 0.5px 一档，缓存复用
        var f = FitFont(px);
        if (WindowPrintContext.Active)
        {
            using var brush = new SolidBrush(c);
            WindowPrintContext.DrawClippedString(g, s, f, brush, new RectangleF(r.X + dx, r.Y + dy, r.Width, r.Height),
                centerX ? SfCenter : SfLeft);
            return;
        }
        var flags = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine
                    | TextFormatFlags.VerticalCenter | (centerX ? TextFormatFlags.HorizontalCenter : TextFormatFlags.Left);
        if (Math.Abs(UiScale - 1f) >= 0.001f)
        {
            var sf = FitFont(px * UiScale);
            TextRenderer.DrawText(g, s, sf, ScaleRect(r, dx, dy), c, flags);
            return;
        }
        if (GdiPlus)
        {
            using var brush = new SolidBrush(c);
            g.DrawString(s, f, brush, new RectangleF(r.X + dx, r.Y + dy, r.Width, r.Height), centerX ? SfCenter : SfLeft);
            return;
        }
        TextRenderer.DrawText(g, s, f, new Rectangle(r.X + dx, r.Y + dy, r.Width, r.Height), c, flags | TextFormatFlags.PreserveGraphicsClipping);
    }

    /// <summary>同字族像素字体，按 0.5px 档缓存（只在 UI 线程画图时用）。</summary>
    public static Font FitFont(float px)
    {
        int key = (int)Math.Round(px * 2f);
        if (!FitFonts.TryGetValue(key, out var f))
            FitFonts[key] = f = new Font(Ui.FontFamily, key / 2f, Ui.Style, GraphicsUnit.Pixel);
        return f;
    }

    /// <summary>
    /// ScaleTransform 下的文字：GDI 的 TextRenderer 不认变换，必须走 DrawString。
    /// 只在 <see cref="TransformText"/> 为 true 时由 BadgePaint 调用；100% 路径不走这里。
    /// </summary>
    public static void TextTransformed(Graphics g, string s, Font f, Rectangle r, Color c, bool centerX)
    {
        if (string.IsNullOrEmpty(s)) return;
        c = AT(c);
        using var brush = new SolidBrush(c);
        if (WindowPrintContext.Active)
            WindowPrintContext.DrawClippedString(g, s, f, brush, r, centerX ? SfCenter : SfLeft);
        else g.DrawString(s, f, brush, r, centerX ? SfCenter : SfLeft);
    }

    /// <summary>两段文字同一行：前缀用 c1、名字用 c2；centerX 时按整行宽度居中。</summary>
    public static void TextPair(Graphics g, string prefix, string name, Rectangle r,
        Color c1, Color c2, bool centerX, int dx = 0, int dy = 0)
    {
        if (string.IsNullOrEmpty(name))
        {
            Text(g, prefix, r, c1, centerX, dx, dy);
            return;
        }
        c1 = AT(c1);
        c2 = AT(c2);
        dy += TextDy;
        const TextFormatFlags flags = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix
            | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter
            | TextFormatFlags.PreserveGraphicsClipping | TextFormatFlags.Left;
        // 变换画布（紧凑模式折叠后也在用）上的双色标题跟随 Graphics 绘制，
        // 复用浮窗路径，避免物理坐标 GDI 与窗口裁剪/平移混用导致标题消失。
        if (Math.Abs(UiScale - 1f) >= 0.001f && !GdiPlus && !WindowPrintContext.Active)
        {
            var fnt = ScaledUi();
            int w1s = string.IsNullOrEmpty(prefix) ? 0
                : TextRenderer.MeasureText(g, prefix, fnt, new Size(int.MaxValue, (int)Math.Round(r.Height * UiScale)), flags).Width;
            int w2s = TextRenderer.MeasureText(g, name, fnt, new Size(int.MaxValue, (int)Math.Round(r.Height * UiScale)), flags).Width;
            int xs = (int)Math.Round((r.X + dx) * UiScale) + (centerX ? Math.Max(0, (int)Math.Round(r.Width * UiScale) - w1s - w2s) / 2 : 0);
            int ys = (int)Math.Round((r.Y + dy) * UiScale);
            int hs = (int)Math.Round(r.Height * UiScale);
            if (w1s > 0) TextRenderer.DrawText(g, prefix, fnt, new Rectangle(xs, ys, w1s + 1, hs), c1, flags);
            TextRenderer.DrawText(g, name, fnt, new Rectangle(xs + w1s, ys, (int)Math.Round(r.Width * UiScale) - w1s, hs), c2, flags);
            return;
        }
        if (GdiPlus || WindowPrintContext.Active)
        {
            // 缩放/平移渲染时必须走同一套 GDI+ 测量与绘制，否则 GDI 会画到变换之外的坐标上
            using var brush1 = new SolidBrush(c1);
            using var brush2 = new SolidBrush(c2);
            var s1 = string.IsNullOrEmpty(prefix) ? SizeF.Empty : g.MeasureString(prefix, Ui, int.MaxValue, SfLeft);
            var s2 = g.MeasureString(name, Ui, int.MaxValue, SfLeft);
            float x2 = r.X + dx + (centerX ? Math.Max(0, (r.Width - s1.Width - s2.Width) / 2) : 0);
            var nameRect = new RectangleF(x2 + s1.Width, r.Y + dy, r.Right - (x2 + s1.Width), r.Height);
            if (WindowPrintContext.Active)
            {
                if (s1.Width > 0)
                    WindowPrintContext.DrawClippedString(g, prefix, Ui, brush1,
                        new RectangleF(x2, r.Y + dy, Math.Min(s1.Width, r.Right - x2), r.Height), SfLeft);
                WindowPrintContext.DrawClippedString(g, name, Ui, brush2, nameRect, SfLeft);
            }
            else
            {
                if (s1.Width > 0)
                    g.DrawString(prefix, Ui, brush1, new RectangleF(x2, r.Y + dy, s1.Width + 2, r.Height), SfLeft);
                g.DrawString(name, Ui, brush2, nameRect, SfLeft);
            }
            return;
        }
        int w1 = string.IsNullOrEmpty(prefix) ? 0
            : TextRenderer.MeasureText(g, prefix, Ui, new Size(int.MaxValue, r.Height), flags).Width;
        int w2 = TextRenderer.MeasureText(g, name, Ui, new Size(int.MaxValue, r.Height), flags).Width;
        int x = r.X + dx + (centerX ? Math.Max(0, (r.Width - w1 - w2) / 2) : 0);
        if (w1 > 0)
            TextRenderer.DrawText(g, prefix, Ui, new Rectangle(x, r.Y + dy, w1 + 1, r.Height), c1, flags);
        TextRenderer.DrawText(g, name, Ui, new Rectangle(x + w1, r.Y + dy, r.Right - (x + w1), r.Height), c2, flags);
    }

    /// <summary>标签的内边距补偿：TextRenderer 的 NoPadding 与 Qt 仍有 1px 级差异，集中在这里调。</summary>
    public static readonly Dictionary<string, Point> Nudge = new()
    {
        ["toolbar"] = new Point(0, 0),
        ["tab"] = new Point(0, 1),
        ["tabActive"] = new Point(0, 0),
        ["btn"] = new Point(0, 1),
        ["check"] = new Point(0, 0),
        ["combo"] = new Point(0, 0),
        ["cardTitle"] = new Point(0, 0),
        ["skill"] = new Point(0, 0),
        ["pp"] = new Point(0, 0),
        ["hp"] = new Point(0, 0),
        ["bar"] = new Point(0, 0),
        ["status"] = new Point(0, 0),
        ["statusMsg"] = new Point(0, 1),
    };
}
