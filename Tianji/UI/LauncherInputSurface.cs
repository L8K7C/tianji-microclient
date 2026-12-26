using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Windows.Forms;

namespace Tianji.UI;

/// <summary>启动器自绘输入框共用外框、缩放和光标生命周期。各控件自行处理文本。</summary>
internal abstract class LauncherInputSurface : Control
{
    private readonly System.Windows.Forms.Timer _blink = new() { Interval = 530 };
    private float _scale = 1f;
    protected bool CaretOn { get; set; }
    public bool ErrorState { get; set; }

    protected LauncherInputSurface()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
                 | ControlStyles.OptimizedDoubleBuffer | ControlStyles.Selectable
                 | ControlStyles.ResizeRedraw, true);
        TabStop = true;
        Cursor = Cursors.IBeam;
        _blink.Tick += (_, _) =>
        {
            if (!Focused) return;
            CaretOn = !CaretOn;
            Invalidate();
        };
    }

    public float UiScale
    {
        get => _scale;
        set
        {
            if (value <= 0 || !float.IsFinite(value)) return;
            _scale = value;
            Invalidate();
        }
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        using var path = LauncherTheme.Round(new RectangleF(0, 0, Width, Height), 8f * _scale);
        Region = new Region(path);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(LiquidGlassTheme.Active ? LiquidGlassTheme.Panel : BackColor);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        g.ScaleTransform(_scale, _scale);

        float w = Width / _scale;
        float h = Height / _scale;
        var box = new RectangleF(0.5f, 0.5f, w - 1f, h - 1f);
        if (LiquidGlassTheme.Active) LiquidGlassTheme.Material(g, Rectangle.Round(box), LiquidGlassTheme.Card, 8);
        else using (var b = new SolidBrush(Color.FromArgb(70, 0, 0, 0)))
        using (var p = LauncherTheme.Round(box, 8f))
            g.FillPath(b, p);
        var edge = ErrorState ? LauncherTheme.Alpha(LauncherTheme.CinnabarHi, 225)
            : LiquidGlassTheme.Active ? (Focused ? LiquidGlassTheme.Accent : LiquidGlassTheme.Edge)
            : Focused ? LauncherTheme.Alpha(LauncherTheme.GoldHi, 215)
            : LauncherTheme.Alpha(LauncherTheme.Gold, 70);
        using (var pen = new Pen(edge, 1f))
        using (var p = LauncherTheme.Round(box, 8f))
            g.DrawPath(pen, p);

        PaintValue(g, h);
    }

    protected abstract void PaintValue(Graphics g, float h);

    protected override void OnMouseDown(MouseEventArgs e)
    {
        Focus();
        CaretOn = true;
        Invalidate();
        base.OnMouseDown(e);
    }

    protected override void OnGotFocus(EventArgs e)
    {
        base.OnGotFocus(e);
        CaretOn = true;
        _blink.Start();
        Invalidate();
    }

    protected override void OnLostFocus(EventArgs e)
    {
        base.OnLostFocus(e);
        CaretOn = false;
        _blink.Stop();
        Invalidate();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _blink.Dispose();
        base.Dispose(disposing);
    }
}
