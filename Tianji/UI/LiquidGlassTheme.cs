using System.Drawing;
using System.Drawing.Drawing2D;
using Tianji.Core;

namespace Tianji.UI;

/// <summary>客户端材质。只绘制自己的色面；不截图、不模糊、不调用 Flash 或场景 API。</summary>
internal static class LiquidGlassTheme
{
    private static ClientUiSkin? _skin;
    private static bool _dark;
    private static Color _accent, _background, _panel, _card, _selected, _text, _muted, _edge;
    public static bool Active => _skin is not null;
    public static bool CardWorkspace { get; private set; }
    public static int Revision { get; private set; }
    public static int Radius => _skin?.Radius ?? 4;
    public static int MotionMs => _skin is { ReducedMotion: false } s ? s.MotionMs : 0;
    public static void Apply(ClientUiSkin? skin, bool cardWorkspace)
    {
        var valid = skin is not null && skin.IsValid() ? skin : null;
        bool workspace = valid is not null && cardWorkspace;
        if (Equals(valid, _skin) && _dark == TjTheme.Dark && CardWorkspace == workspace) return;
        _skin = valid;
        CardWorkspace = workspace;
        _dark = TjTheme.Dark;
        if (valid is { } p)
        {
            _accent = ColorOf(p.Accent);
            _background = _dark ? Color.FromArgb(23, 30, 43) : ColorOf(p.Background);
            _panel = _dark ? Color.FromArgb(32, 41, 57) : ColorOf(p.Panel);
            _card = _dark ? Color.FromArgb(38, 49, 67) : ColorOf(p.Card);
            _selected = _dark ? Color.FromArgb(49, 68, 98) : ColorOf(p.Selected);
            _text = _dark ? Color.FromArgb(232, 239, 252) : ColorOf(p.Text);
            _muted = _dark ? Color.FromArgb(181, 196, 220) : ColorOf(p.Muted);
            _edge = _dark ? Color.FromArgb(80, 99, 127) : ColorOf(p.Edge);
        }
        Revision++;
        UiMotion.StopAll();
        ClientToolTips.RefreshAll();
    }
    private static Color ColorOf(string value) => AppearanceTheme.Parse(value, Color.Black);
    public static Color Accent => _accent;
    public static Color Background => _background;
    public static Color Panel => _panel;
    public static Color Card => _card;
    public static Color Selected => _selected;
    public static Color Text => _text;
    public static Color Muted => _muted;
    public static Color Edge => _edge;
    private static int Spread(Color c) => Math.Max(c.R, Math.Max(c.G, c.B)) - Math.Min(c.R, Math.Min(c.G, c.B));
    private static int Lum(Color c) => (c.R + c.G + c.B) / 3;
    private static bool IsPalette(Color c) => c.ToArgb() == Background.ToArgb() || c.ToArgb() == Panel.ToArgb()
        || c.ToArgb() == Card.ToArgb() || c.ToArgb() == Selected.ToArgb() || c.ToArgb() == Text.ToArgb()
        || c.ToArgb() == Muted.ToArgb() || c.ToArgb() == Edge.ToArgb();
    public static bool IsSurface(Color c) => c.A == 255 &&
        (c.ToArgb() == Background.ToArgb() || c.ToArgb() == Panel.ToArgb() || c.ToArgb() == Card.ToArgb()
        || c.ToArgb() == Selected.ToArgb() || Lum(c) >= 144 && Spread(c) < 60);
    public static Color Surface(Color c)
    {
        if (c.A == 0 || IsPalette(c)) return c;
        int v = Lum(c), spread = Spread(c);
        if (v < 144 || spread >= 60) return c; // HP/PP、技能、警告等语义颜色保留。
        var target = spread >= 12 ? Selected : v >= 248 ? Card : v >= 243 ? Panel : Background;
        return Color.FromArgb(c.A, target);
    }
    public static Color Ink(Color c)
    {
        if (c.A == 0 || IsPalette(c)) return c;
        if (Spread(c) >= 12)
            return TjTheme.Dark && Lum(c) < 128 ? Color.FromArgb(c.A, (c.R + 255) / 2, (c.G + 255) / 2, (c.B + 255) / 2) : c;
        int v = Lum(c);
        return v < 80 ? Color.FromArgb(c.A, Text) : v < 170 ? Color.FromArgb(c.A, Muted) : c;
    }
    public static Color Border(Color c) => c.A != 0 && Spread(c) < 12 ? Color.FromArgb(c.A, Edge) : c;
    public static Color ControlBackground(Control c, Color original)
    {
        if (original.A != 255) return original;
        if (c is Form) return Background;
        if (Spread(original) < 60 && c is (ClientGlassPanel or ClientGlassFlowPanel or ClientGlassTablePanel
            or TextBoxBase or ListBox or ListView or TreeView or ComboBox or TabControl or UpDownBase or ButtonBase)) return Card;
        return Surface(original);
    }
    public static Color ControlForeground(Color original, Color background) =>
        Spread(original) < 60 && Lum(original) >= 180 && IsSurface(background)
            ? Lum(original) >= 220 ? Text : Muted : Ink(original);
    public static Color Blend(Color a, Color b, float t) => Color.FromArgb(
        (int)(a.A + (b.A - a.A) * t), (int)(a.R + (b.R - a.R) * t),
        (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));

    public static void Material(Graphics g, Rectangle r, Color baseColor, int radius)
    {
        if (r.Width <= 1 || r.Height <= 1) return;
        var old = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        radius = Math.Clamp(radius, 0, Math.Min(r.Width, r.Height) / 2);
        using var path = TjTheme.Rounded(r, radius);
        using var brush = new LinearGradientBrush(r, baseColor, baseColor, LinearGradientMode.Vertical)
        {
            InterpolationColors = new ColorBlend(4)
            {
                Positions = new[] { 0f, .20f, .65f, 1f },
                Colors = new[] { Blend(baseColor, Color.White, TjTheme.Dark ? .10f : .45f),
                    Blend(baseColor, Color.White, TjTheme.Dark ? .035f : .16f), baseColor,
                    Blend(baseColor, Accent, TjTheme.Dark ? .07f : .045f) },
            },
        };
        g.FillPath(brush, path);
        using var rim = new Pen(Blend(Edge, Color.White, TjTheme.Dark ? .12f : .55f));
        g.DrawPath(rim, path);
        if (r.Width > 8 && r.Height > 8)
        {
            var inner = Rectangle.Inflate(r, -1, -1);
            using var sheen = new Pen(Color.FromArgb(TjTheme.Dark ? 28 : 150, Color.White));
            using var innerPath = TjTheme.Rounded(inner, Math.Clamp(radius - 1, 0, Math.Min(inner.Width, inner.Height) / 2));
            g.DrawPath(sheen, innerPath);
        }
        g.SmoothingMode = old;
    }

    public static void Canvas(Graphics g, Rectangle r)
    {
        if (r.Width <= 1 || r.Height <= 1) return;
        using var b = new LinearGradientBrush(r, Blend(Background, Card, .55f),
            Blend(Background, Accent, TjTheme.Dark ? .07f : .035f), LinearGradientMode.ForwardDiagonal);
        g.FillRectangle(b, r);
    }

    public static void Clear(Graphics g, Rectangle r, Color fallback)
    {
        if (Active && IsSurface(fallback)) Canvas(g, r);
        else g.Clear(fallback);
    }

    public static void SemanticPill(Graphics g, Rectangle r, Color color, int radius = 3)
    {
        if (r.Width <= 1 || r.Height <= 1) return;
        var old = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var path = TjTheme.Rounded(r, Math.Min(radius, Math.Min(r.Width, r.Height) / 2));
        using var b = new LinearGradientBrush(r, Blend(color, Color.White, .04f), Blend(color, Color.Black, .08f), LinearGradientMode.Vertical);
        g.FillPath(b, path);
        using var rim = new Pen(Color.FromArgb(80, Color.White));
        g.DrawPath(rim, path);
        g.SmoothingMode = old;
    }

    public static void Hook(Control c)
    {
        // 事件仅作绘制反馈，不重绑Click/选中/命中区域。
        UiMotion.Hook(c);
    }
}
