namespace Tianji.UI;

/// <summary>
/// 主窗 959×765 的"客户区画布"：整套自绘坐标（TjLayout）都在这一层里，
/// 顶部 30px 的自绘标题栏留在 Form 上。这样加标题栏不用改任何布局常量，
/// 鼠标坐标也和原来的布局一一对应。
/// </summary>
internal sealed class ChromeSurface : Control
{
    /// <summary>整体缩放（&lt;1 时先按 959×765 画到位图再缩放贴上，GDI 文字也能一起缩）。</summary>
    public new float Scale { get; set; } = 1f;

    private System.Windows.Forms.Timer? _selectionTimer;
    private RectangleF _selectionFrom, _selectionTo;
    private long _selectionAt;
    private bool _hasSelection;
    private int _selectionRevision = -1;

    public void InvalidateTabStrip()
    {
        var strip = TjLayout.TabBar;
        // 两端向外取整，覆盖非整数倍率下的边线，以及收起标签后空出来的整行。
        Invalidate(Rectangle.FromLTRB(0, (int)Math.Floor(strip.Top * Scale),
            ClientSize.Width, (int)Math.Ceiling(strip.Bottom * Scale)));
    }

    /// <summary>只移动页签下沿的凝光提示，逻辑选页已经同步完成；命中区域不动。</summary>
    public void PaintSelection(Graphics g, Rectangle r)
    {
        if (!LiquidGlassTheme.Active) { _selectionTimer?.Stop(); _hasSelection = false; return; }
        if (_selectionRevision != LiquidGlassTheme.Revision)
        { _selectionRevision = LiquidGlassTheme.Revision; _hasSelection = false; _selectionTimer?.Stop(); }
        var target = new RectangleF(r.X + 8, r.Bottom - 3, Math.Max(4, r.Width - 16), 2);
        if (!_hasSelection) { _selectionFrom = _selectionTo = target; _hasSelection = true; }
        else if (_selectionTo != target)
        {
            _selectionFrom = SelectionNow(); _selectionTo = target; _selectionAt = Environment.TickCount64;
            if (LiquidGlassTheme.MotionMs > 0)
            {
                if (_selectionTimer is null)
                {
                    _selectionTimer = new System.Windows.Forms.Timer { Interval = 16 };
                    _selectionTimer.Tick += (_, _) =>
                    {
                        if (!LiquidGlassTheme.Active || !Visible || FindForm()?.WindowState == FormWindowState.Minimized ||
                            Environment.TickCount64 - _selectionAt >= LiquidGlassTheme.MotionMs) _selectionTimer.Stop();
                        var dirty = Rectangle.Ceiling(RectangleF.Union(_selectionFrom, _selectionTo));
                        Invalidate(new Rectangle((int)(dirty.X * Scale), (int)(dirty.Y * Scale),
                            (int)Math.Ceiling(dirty.Width * Scale) + 2, (int)Math.Ceiling(dirty.Height * Scale) + 2));
                    };
                }
                _selectionTimer.Start();
            }
        }
        using var brush = new SolidBrush(LiquidGlassTheme.Accent);
        g.FillRectangle(brush, SelectionNow());
    }
    private RectangleF SelectionNow()
    {
        float t = LiquidGlassTheme.MotionMs <= 0 ? 1 : Math.Clamp((Environment.TickCount64 - _selectionAt) / (float)LiquidGlassTheme.MotionMs, 0, 1);
        t = 1 - (1 - t) * (1 - t) * (1 - t);
        return new RectangleF(_selectionFrom.X + (_selectionTo.X - _selectionFrom.X) * t,
            _selectionTo.Y, _selectionFrom.Width + (_selectionTo.Width - _selectionFrom.Width) * t, _selectionTo.Height);
    }

    public Action<Graphics>? PaintHook;
    public Action<Point>? HoverHook;
    public Action<Point, MouseButtons>? DownHook;
    public Action<Point, MouseButtons>? UpHook;
    public Action? LeaveHook;

    public ChromeSurface()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
                 | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = Color.White;
    }

    protected override void WndProc(ref Message m)
    {
        if (!WindowPrintContext.IsPrintMessage(m.Msg)) { base.WndProc(ref m); return; }
        using var print = WindowPrintContext.Enter(this, m);
        if (!print.IsUsable) { m.Result = IntPtr.Zero; return; }
        base.WndProc(ref m);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var hook = PaintHook;
        if (hook is null) return;

        if (Math.Abs(Scale - 1f) < 0.001f || Width <= 0 || Height <= 0)
        {
            hook(e.Graphics);
            return;
        }

        // 直接按变换画（文字切到 GDI+ 一起缩），比"先画位图再压缩"清晰得多
        var g2 = e.Graphics;
        var state = g2.Save();
        bool oldGdiPlus = TjTheme.GdiPlus;
        float oldUiScale = TjTheme.UiScale;
        try
        {
            g2.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g2.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
            g2.TextRenderingHint = WindowPrintContext.Active
                ? System.Drawing.Text.TextRenderingHint.AntiAliasGridFit
                : System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            g2.ScaleTransform(Scale, Scale);
            TjTheme.GdiPlus = true;
            TjTheme.UiScale = Scale;
            hook(g2);
        }
        finally
        {
            TjTheme.GdiPlus = oldGdiPlus;
            TjTheme.UiScale = oldUiScale;
            g2.Restore(state);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _selectionTimer?.Dispose(); }
        base.Dispose(disposing);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        HoverHook?.Invoke(e.Location);
        base.OnMouseMove(e);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        DownHook?.Invoke(e.Location, e.Button);
        base.OnMouseDown(e);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        UpHook?.Invoke(e.Location, e.Button);
        base.OnMouseUp(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        LeaveHook?.Invoke();
        base.OnMouseLeave(e);
    }
}
