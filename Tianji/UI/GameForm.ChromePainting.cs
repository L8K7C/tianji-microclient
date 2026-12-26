using System.Drawing;
using System.Drawing.Drawing2D;

namespace Tianji.UI;

public sealed partial class GameForm
{
    /// <summary>客户区 959×765 的全部自绘（坐标与 TjLayout 一一对应）。</summary>
    private void PaintChrome(Graphics g)
    {
        // 缩放由 ChromeSurface 统一处理（先画到 959×765 的位图再缩，GDI 文字也跟着缩）
        g.SmoothingMode = SmoothingMode.None;
        g.PixelOffsetMode = PixelOffsetMode.Half;

        PaintToolbar(g);
        if (_flash is null) PaintGamePlaceholder(g);
        if (NingguangEnabled)
        {
            TjTheme.Fill(g, LiquidGlassTheme.Background, 0, NingDockY, TjLayout.WinW,
                Math.Max(0, (int)Math.Ceiling(ChromePixelHeight / _ui) - NingDockY));
            PaintStatus(g);
            return;
        }
        if (_compactUi) PaintCompactBar(g); else PaintTabs(g);   // 紧凑界面底栏（GameForm.Compact.cs）
        PaintPane(g);
        if (BadgeExtraHeight > 0)
            TjTheme.Fill(g, TjTheme.Pane, 0, TjLayout.StatusBar.Y, TjLayout.WinW, BadgeExtraHeight);
        if (WatcherPageVisible) _watcher.Paint(g, new Rectangle(TjLayout.Content.X, TjLayout.Content.Y, TjLayout.Content.Width, TjLayout.Content.Height + BadgeExtraHeight));
        else if (_activeTab is not (BasicTab or WatcherTab or BattleTab or PetTab)
            && _activeTab >= 0 && _activeTab < _tabs.Length
            && _tabs[_activeTab].Text is not ("回放助手" or "改模助手" or "娱乐助手" or "查询助手" or "外观助手"))
            PaintEmptyPage(g);
        PaintStatus(g);
        TjTheme.Fill(g, TjTheme.ToolbarLine, TjLayout.WinW - 1, 0, 1, TjLayout.WinH + BadgeExtraHeight);
    }

    private void PaintToolbar(Graphics g)
    {
        TjTheme.Fill(g, TjTheme.Bg, TjLayout.Toolbar);
        WinterSkin.PaintMotif(g, TjLayout.Toolbar);
        if (LiquidGlassTheme.Active) LiquidGlassTheme.Material(g, TjLayout.Toolbar, LiquidGlassTheme.Panel, 0);
        TjTheme.Fill(g, Color.White, 0, 0, TjLayout.WinW, 1);
        TjTheme.Fill(g, WinterSkin.ClientFrostScroll ? WinterSkin.Bronze : TjTheme.ToolbarLine,
            0, TjLayout.Toolbar.Height - 1, TjLayout.WinW, 1);

        var n = TjTheme.Nudge["toolbar"];
        int checkIndex = 0;
        for (int i = 0; i < TjLayout.Tools.Length; i++)
        {
            var t = TjLayout.Tools[i];
            if (_collapsed && IsExtArea(t)) continue;
            if (t.Hidden) continue;                     // 外观助手·工具栏项取消勾选
            var r = t.Rect.R;
            switch (t.Kind)
            {
                case "toolbutton":
                    if (_hoverTool == i) TjTheme.Fill(g, Color.FromArgb(0xE4, 0xE4, 0xE4), r);
                    TjTheme.Text(g, AppearanceTheme.Display(TextOf(i)), r, Color.Black, true, n.X, n.Y);   // 国风：收起拓展 → 韬光养晦
                    break;
                case "sep":
                    TjTheme.Fill(g, TjTheme.SepLine, r.X + 2, r.Y + 6, 1, 19);
                    break;
                case "check":
                {
                    var box = new Rectangle(r.X, r.Y + 3, 13, 13);
                    DrawCheckBox(g, box);
                    if (_checks[checkIndex])
                    {
                        using var p = new Pen(TjTheme.AL(Color.FromArgb(0x1A, 0x1A, 0x1A)), 1.6f);
                        g.SmoothingMode = SmoothingMode.AntiAlias;
                        g.DrawLines(p, new[] { new Point(box.X + 3, box.Y + 7), new Point(box.X + 5, box.Y + 9), new Point(box.X + 10, box.Y + 3) });
                        g.SmoothingMode = SmoothingMode.None;
                    }
                    TjTheme.Text(g, t.Text, new Rectangle(r.X + 18, r.Y, r.Width - 18, r.Height), Color.Black, false);
                    checkIndex++;
                    break;
                }
                case "push":
                {
                    DrawPushButton(g, r, _pressTool == i);
                    var nb = TjTheme.Nudge["btn"];
                    TjTheme.Text(g, TextOf(i), r, Color.Black, true, nb.X, nb.Y);
                    break;
                }
                case "combo":
                {
                    TjTheme.RoundBox(g, r, TjTheme.ComboFace, Color.FromArgb(0xDE, 0xDE, 0xDE),
                        TjTheme.ComboBorderBottom, TjTheme.BoxRadius);   // 3px 圆角
                    var er = t.EditRect.R;
                    TjTheme.Fill(g, Color.White, er);
                    // 数字由盖在上面的 _sceneEdit 画；这里再画一次会在 150%/175% 时出现重影。
                    // 右侧保留一个小箭头，点它打开场景列表（玩家可以参考编号）。
                    using (var pen = new Pen(TjTheme.AL(Color.FromArgb(0x44, 0x44, 0x44)), 1f))
                    {
                        int ax = r.Right - 12, ay = r.Y + 9;
                        g.SmoothingMode = SmoothingMode.AntiAlias;
                        g.DrawLines(pen, new[] { new Point(ax, ay), new Point(ax + 4, ay + 4), new Point(ax + 8, ay) });
                        g.SmoothingMode = SmoothingMode.None;
                    }
                    break;
                }
                case "line":
                    TjTheme.Fill(g, TjTheme.SepLine, r.X + 1, r.Y, 1, r.Height);
                    break;
            }
        }
    }

    /// <summary>勾选框：13x13、1px 硬边、四角半调 —— 与 Qt Fusion 的指示器一致。</summary>
    private static void DrawCheckBox(Graphics g, Rectangle box)
    {
        if (TjTheme.Dark) { using var cb = new SolidBrush(Color.FromArgb(0x78, 0x78, 0x79)); g.FillRectangle(cb, box); }
        else TjTheme.Fill(g, TjTheme.CheckBorder, box);
        TjTheme.Fill(g, TjTheme.CheckFace, box.X + 1, box.Y + 1, box.Width - 2, box.Height - 2);
        var corner = Color.FromArgb(0xA5, 0xA5, 0xA5);
        TjTheme.Fill(g, corner, box.X, box.Y, 1, 1);
        TjTheme.Fill(g, corner, box.X + box.Width - 1, box.Y, 1, 1);
        TjTheme.Fill(g, corner, box.X, box.Y + box.Height - 1, 1, 1);
        TjTheme.Fill(g, corner, box.X + box.Width - 1, box.Y + box.Height - 1, 1, 1);
    }

    /// <summary>QPushButton：视觉框比 UIA 矩形内缩 1px，上/左/右 #D0D0D0、下 #BABABA。</summary>
    private static void DrawPushButton(Graphics g, Rectangle rect, bool pressed)
    {
        // 3px 抗锯齿圆角（以前是直角 + 四角半调像素）
        var r = Rectangle.Inflate(rect, -1, -1);
        TjTheme.RoundBox(g, r, pressed ? Color.FromArgb(0xEC, 0xEC, 0xEC) : TjTheme.BtnFace,
            TjTheme.BtnBorder, TjTheme.BtnBorderBottom, TjTheme.BoxRadius);
    }

    private void PaintGamePlaceholder(Graphics g)
    {
        // 正常模式由 WebBrowser 子窗口覆盖；快照/离屏模式画一个深色占位，避免白块
        TjTheme.Fill(g, TjTheme.GamePlaceholder, TjLayout.GameArea);
        if (_chromeOnly)
        {
            TextRenderer.DrawText(g, "Flash 游戏区 959×559 · 占位（真实运行时由 Flash/IE 容器覆盖）", TjTheme.Ui,
                TjLayout.GameArea, Color.FromArgb(0x5C, 0x66, 0x70),
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }
    }

    private void PaintTabs(Graphics g)
    {
        // QTabBar 只有 936 宽，右侧 23px 是 QTabWidget 的圆角区（实测 #F0F0F0 + 一条渐隐阴影）
        TjTheme.Fill(g, TjTheme.Bg, 0, TjLayout.TabBar.Y, TjLayout.WinW, TjLayout.TabBar.Height);
        using (var lg = new LinearGradientBrush(new Rectangle(949, 589, 9, 23),
                   TjTheme.AF(Color.FromArgb(240, 240, 240)), TjTheme.AF(Color.FromArgb(232, 232, 232)), LinearGradientMode.Horizontal))
            g.FillRectangle(lg, 949, 589, 9, 23);

        // 先画未选中，再画选中（选中态 1px 外扩，盖住相邻边框）
        for (int i = 0; i < _tabs.Length; i++)
            if (i != _activeTab) DrawTab(g, i, false);
        if (_activeTab >= 0 && _activeTab < _tabs.Length) DrawTab(g, _activeTab, true);

        for (int i = 0; i < _tabs.Length; i++)
        {
            var t = _tabs[i];
            var r = t.Rect.R;
            bool active = i == _activeTab;
            var n = TjTheme.Nudge[active ? "tabActive" : "tab"];
            Color ink = active && WinterSkin.ClientFrostScroll ? WinterSkin.Gold : Color.Black;
            TjTheme.Text(g, AppearanceTheme.Display(t.Text), new Rectangle(r.X, r.Y, r.Width, 23), ink, true, n.X, n.Y);
        }
    }

    private void DrawTab(Graphics g, int i, bool active)
    {
        var r = _tabs[i].Rect.R;
        if (LiquidGlassTheme.Active)
        {
            var pill = new Rectangle(r.X + 1, r.Y + 1, r.Width - 2, 21);
            LiquidGlassTheme.Material(g, pill, active || _hoverTab == i ? LiquidGlassTheme.Selected : LiquidGlassTheme.Panel, TjTheme.BoxRadius);
            if (active) TjTheme.RoundEdge(g, LiquidGlassTheme.Accent, pill, TjTheme.BoxRadius);
            if (active && BottomHost is ChromeSurface surface) surface.PaintSelection(g, pill);
            return;
        }
        if (active)
        {
            // 标签页上两角 3px 抗锯齿圆角，下边贴面板
            var a = new Rectangle(r.X - 1, r.Y, r.Width + 2, 24);
            TabShape(g, a, WinterSkin.ClientFrostScroll ? WinterSkin.InkSelected : TjTheme.TabSel,
                WinterSkin.ClientFrostScroll ? WinterSkin.Gold : TjTheme.TabLine);
            return;
        }
        int bx = i == 0 ? r.X + 2 : r.X + 1;          // 首个 tab 在 QTabBar 里再缩 1px
        int bw = i == 0 ? r.Width - 3 : r.Width - 1;
        var box = new Rectangle(bx, r.Y + 2, bw, 21);
        TabShape(g, box, _hoverTab == i ? Color.FromArgb(0xF7, 0xF7, 0xF7) : TjTheme.TabFill, TjTheme.TabLine);
        TjTheme.Fill(g, TjTheme.TabLine, box.X, box.Y + box.Height - 1, box.Width, 1);
    }

    private static void TabShape(Graphics g, Rectangle r, Color face, Color edge)
    {
        var old = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var path = TjTheme.RoundedTop(r, TjTheme.BoxRadius))
        {
            using (var fillPath = (GraphicsPath)path.Clone())
            {
                fillPath.CloseFigure();
                using var b = new SolidBrush(TjTheme.AF(face));
                g.FillPath(b, fillPath);
            }
            using var p = new Pen(TjTheme.AL(edge));
            g.DrawPath(p, path);
        }
        g.SmoothingMode = old;
    }

    private void PaintPane(Graphics g)
    {
        TjTheme.Fill(g, TjTheme.Pane, 0, 612, TjLayout.WinW, 133);
        TjTheme.Fill(g, TjTheme.TabLine, 0, 745, TjLayout.WinW, 1);
        TjTheme.Fill(g, TjTheme.TabFill, 0, 746, TjLayout.WinW, 1);
    }

    private void PaintEmptyPage(Graphics g)
    {
        var name = _activeTab >= 0 && _activeTab < _tabs.Length ? _tabs[_activeTab].Text : "";
        using var f = UiFont.Pt("Microsoft YaHei UI", 9f);
        TextRenderer.DrawText(g, name + " · 页面待复刻（P5）", f,
            new Rectangle(0, 612, TjLayout.WinW, 133), TjTheme.AT(Color.FromArgb(0x88, 0x88, 0x88)),
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
    }
}
