using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;

namespace Tianji.UI;

/// <summary>
/// 启动器视觉系统：墨夜底 + 星图 + 紫微盘 + 玻璃拟态浮卡。
/// 所有尺寸都是 1080×680 虚拟像素，绘制前统一 ScaleTransform。
/// </summary>
internal static class LauncherTheme
{
    // ---- 色板 ----
    public static Color Night0 => LiquidGlassTheme.Active ? LiquidGlassTheme.Background : Color.FromArgb(0x07, 0x0A, 0x10);
    public static Color Night1 => LiquidGlassTheme.Active ? LiquidGlassTheme.Panel : Color.FromArgb(0x0D, 0x12, 0x20);
    public static Color Night2 => LiquidGlassTheme.Active ? LiquidGlassTheme.Selected : Color.FromArgb(0x15, 0x1C, 0x2C);
    public static Color Gold => LiquidGlassTheme.Active ? LiquidGlassTheme.Accent : Color.FromArgb(0xD8, 0xB3, 0x6A);
    public static Color GoldHi => LiquidGlassTheme.Active ? LiquidGlassTheme.Text : Color.FromArgb(0xF0, 0xDC, 0xA8);
    public static Color GoldDim => LiquidGlassTheme.Active ? LiquidGlassTheme.Muted : Color.FromArgb(0x8C, 0x73, 0x40);
    public static readonly Color Cinnabar = Color.FromArgb(0xB3, 0x40, 0x2F);
    public static readonly Color CinnabarHi = Color.FromArgb(0xC9, 0x50, 0x3C);
    public static readonly Color Jade = Color.FromArgb(0x74, 0xB7, 0x9B);
    public static Color Paper => LiquidGlassTheme.Active ? LiquidGlassTheme.Text : Color.FromArgb(0xF2, 0xEA, 0xDA);
    public static Color PaperMid => LiquidGlassTheme.Active ? LiquidGlassTheme.Muted : Color.FromArgb(0xC8, 0xC2, 0xB4);
    public static Color Mute => LiquidGlassTheme.Active ? LiquidGlassTheme.Muted : Color.FromArgb(0x7C, 0x84, 0x94);
    public static Color CardBase => LiquidGlassTheme.Active ? LiquidGlassTheme.Card : Color.FromArgb(0x14, 0x19, 0x22);
    public static Color OnBackdropText => LiquidGlassTheme.Active ? Color.FromArgb(235, 244, 255) : Paper;
    public static Color OnBackdropMuted => LiquidGlassTheme.Active ? Color.FromArgb(198, 215, 239) : PaperMid;
    public static Color OnBackdropAccent => LiquidGlassTheme.Active ? Color.FromArgb(166, 202, 255) : Gold;
    public static Color PositiveInk => TjTheme.Dark ? Color.FromArgb(131, 218, 177) : Color.FromArgb(27, 116, 76);
    public static Color WarningInk => TjTheme.Dark ? Color.FromArgb(255, 171, 162) : Color.FromArgb(184, 61, 42);

    public static void BackdropText(Graphics g, string text, Font font, Color color, float x, float y, float spacing = 0)
    {
        if (LiquidGlassTheme.Active) Text(g, text, font, Color.FromArgb(170, Color.Black), x, y + 1, spacing);
        Text(g, text, font, color, x, y, spacing);
    }
    public static void BackdropText(Graphics g, string text, Font font, Brush brush, float x, float y, float spacing = 0)
    {
        if (LiquidGlassTheme.Active) Text(g, text, font, Color.FromArgb(170, Color.Black), x, y + 1, spacing);
        Text(g, text, font, brush, x, y, spacing);
    }

    private static readonly Dictionary<(string, float, FontStyle), Font> Fonts = new();

    public static Font Serif(float px, FontStyle style = FontStyle.Regular) => Get("Noto Serif SC", px, style);
    public static Font Sans(float px, FontStyle style = FontStyle.Regular) => Get("Noto Sans SC", px, style);
    public static Font Mono(float px) => Get("Cascadia Mono", px);

    public static Font Get(string family, float px, FontStyle style = FontStyle.Regular)
    {
        var key = (family, px, style);
        if (Fonts.TryGetValue(key, out var f)) return f;
        try { f = new Font(family, px, style, GraphicsUnit.Pixel); }
        catch { f = new Font("Microsoft YaHei UI", px, style, GraphicsUnit.Pixel); }
        Fonts[key] = f;
        return f;
    }

    public static Color Alpha(Color c, int a) => Color.FromArgb(Math.Clamp(a, 0, 255), c.R, c.G, c.B);

    /// <summary>星云光斑：径向渐变椭圆，边缘完全透明。</summary>
    public static void Nebula(Graphics g, PointF c, float rx, float ry, Color color, int alpha)
    {
        if (rx <= 0 || ry <= 0) return;
        using var path = new GraphicsPath();
        path.AddEllipse(c.X - rx, c.Y - ry, rx * 2, ry * 2);
        using var brush = new PathGradientBrush(path)
        {
            CenterPoint = c,
            CenterColor = Color.FromArgb(Math.Clamp(alpha, 0, 255), color),
            SurroundColors = new[] { Color.FromArgb(0, color) },
        };
        g.FillPath(brush, path);
    }

    /// <summary>右下角的星球：球体渐变 + 一圈细环。</summary>
    public static void Planet(Graphics g, PointF c, float radius)
    {
        var body = new RectangleF(c.X - radius, c.Y - radius, radius * 2, radius * 2);
        using (var path = new GraphicsPath())
        {
            path.AddEllipse(body);
            using var brush = new PathGradientBrush(path)
            {
                CenterPoint = new PointF(c.X - radius * 0.35f, c.Y - radius * 0.35f),
                CenterColor = Color.FromArgb(205, 38, 52, 78),
                SurroundColors = new[] { Color.FromArgb(255, 6, 9, 15) },
            };
            g.FillPath(brush, path);
        }
        using (var rim = new Pen(Alpha(Color.FromArgb(0xD8, 0xB3, 0x6A), 70), 1f))
            g.DrawArc(rim, body, 150, 120);
        using var ring = new Pen(Alpha(Color.FromArgb(0xD8, 0xB3, 0x6A), 30), 1f);
        g.DrawEllipse(ring, c.X - radius * 1.45f, c.Y - radius * 0.32f, radius * 2.9f, radius * 0.64f);
    }

    // ---- 路径 ----

    public static GraphicsPath Round(RectangleF r, float radius)
    {
        var p = new GraphicsPath();
        float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
        if (d <= 0.5f) { p.AddRectangle(r); return p; }
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    // ---- 玻璃浮卡 ----

    /// <summary>柔和投影：多层半透明圆角矩形，避免真实模糊（GDI+ 没有背景模糊）。</summary>
    public static void Shadow(Graphics g, RectangleF r, float radius, int strength = 18)
    {
        // 两层就够：贴边一层、外扩一层极淡。多层叠影在深色底上会变成"黑边"。
        using (var b = new SolidBrush(Color.FromArgb(Math.Clamp(strength, 0, 40), 0, 0, 0)))
        using (var p = Round(RectangleF.Inflate(r, 1.5f, 1.5f), radius + 1.5f))
            g.FillPath(b, p);
        using (var b = new SolidBrush(Color.FromArgb(Math.Clamp(strength / 3, 0, 16), 0, 0, 0)))
        using (var p = Round(RectangleF.Inflate(r, 5f, 5f), radius + 5f))
            g.FillPath(b, p);
    }

    public static void Glass(Graphics g, RectangleF r, float radius, int lift = 0, Color? accent = null, Bitmap? frost = null)
    {
        if (LiquidGlassTheme.Active)
        {
            // 原壁纸保持原样，自有浮卡使用与客户端相同的材质和角色色。
            Shadow(g, r, radius);
            LiquidGlassTheme.Material(g, Rectangle.Round(r), LiquidGlassTheme.Panel, Math.Max(1, (int)Math.Round(radius)));
            return;
        }
        Shadow(g, r, radius);

        if (frost is not null)
        {
            using var restore = g.Clip;                 // Region 要释放
            using (var path = Round(r, radius))
                g.SetClip(path, CombineMode.Intersect);
            using var attr = new System.Drawing.Imaging.ImageAttributes();
            attr.SetColorMatrix(FrostMatrix);
            g.DrawImage(frost, new Rectangle(0, 0, frost.Width, frost.Height),
                0, 0, frost.Width, frost.Height, GraphicsUnit.Pixel, attr);
            g.SetClip(restore, CombineMode.Replace);
        }
        using (var fill = new LinearGradientBrush(
                   new RectangleF(r.X, r.Y, Math.Max(1, r.Width), Math.Max(1, r.Height)),
                   Color.FromArgb(17 + lift * 5, 0xF6, 0xEF, 0xE2),
                   Color.FromArgb(5 + lift * 2, 0xD9, 0xE2, 0xEE),
                   LinearGradientMode.Vertical))
        using (var path = Round(r, radius))
            g.FillPath(fill, path);

        // 内侧顶部高光（只压住上沿一带，不要糊住整张卡）
        float band = Math.Min(r.Height * 0.55f, 84f);
        using (var hi = new LinearGradientBrush(
                   new RectangleF(r.X, r.Y, Math.Max(1, r.Width), Math.Max(1, band)),
                   Color.FromArgb(18 + lift * 6, 255, 255, 255),
                   Color.FromArgb(0, 255, 255, 255),
                   LinearGradientMode.Vertical))
        using (var path = Round(new RectangleF(r.X, r.Y, r.Width, band), radius))
            g.FillPath(hi, path);

        var edge = accent ?? Color.FromArgb(86 + lift * 26, 0xD8, 0xB3, 0x6A);
        using (var p = new Pen(edge, 1f))
        using (var path = Round(RectangleF.Inflate(r, -0.5f, -0.5f), radius))
            g.DrawPath(p, path);
    }

    // ---- 文字 ----

    public static float Measure(Graphics g, string s, Font f, float spacing)
    {
        if (string.IsNullOrEmpty(s)) return 0;
        float w = 0;
        foreach (var ch in s)
            w += g.MeasureString(ch.ToString(), f, PointF.Empty, StringFormat.GenericTypographic).Width + spacing;
        return Math.Max(0, w - spacing);
    }

    public static void Text(Graphics g, string s, Font f, Color c, float x, float y, float spacing = 0)
    {
        using var brush = new SolidBrush(c);
        Text(g, s, f, brush, x, y, spacing);
    }

    public static void Text(Graphics g, string s, Font f, Brush brush, float x, float y, float spacing = 0)
    {
        if (string.IsNullOrEmpty(s)) return;
        float cx = x;
        foreach (var ch in s)
        {
            var one = ch.ToString();
            g.DrawString(one, f, brush, cx, y, StringFormat.GenericTypographic);
            cx += g.MeasureString(one, f, PointF.Empty, StringFormat.GenericTypographic).Width + spacing;
        }
    }

    public static void TextCenter(Graphics g, string s, Font f, Color c, RectangleF r, float spacing = 0)
    {
        var w = Measure(g, s, f, spacing);
        float y = r.Y + (r.Height - f.GetHeight(g)) / 2f;
        Text(g, s, f, c, r.X + (r.Width - w) / 2f, y, spacing);
    }

    public static void Label(Graphics g, string s, Font f, Color c, float x, float y, float spacing = 1.2f)
        => Text(g, s, f, c, x, y, spacing);

    public static void HLine(Graphics g, float x, float y, float w, Color c)
    {
        using var p = new Pen(c, 1f);
        g.DrawLine(p, x, y + 0.5f, x + w, y + 0.5f);
    }

    public static void Border(Graphics g, RectangleF r, Color c)
    {
        using var p = new Pen(c, 1f);
        g.DrawRectangle(p, r.X + 0.5f, r.Y + 0.5f, r.Width - 1, r.Height - 1);
    }

    public static void VLine(Graphics g, float x, float y, float h, Color c)
    {
        using var p = new Pen(c, 1f);
        g.DrawLine(p, x + 0.5f, y, x + 0.5f, y + h);
    }

    /// <summary>四角回纹短线：给浮卡加一点"装裱"的细节。</summary>
    public static void Corners(Graphics g, RectangleF r, Color c, float len = 12f, float inset = 6f)
    {
        using var p = new Pen(c, 1f);
        float l = r.X + inset, t = r.Y + inset, rr = r.Right - inset, bb = r.Bottom - inset;
        g.DrawLine(p, l, t, l + len, t);
        g.DrawLine(p, l, t, l, t + len);
        g.DrawLine(p, rr - len, t, rr, t);
        g.DrawLine(p, rr, t, rr, t + len);
        g.DrawLine(p, l, bb - len, l, bb);
        g.DrawLine(p, l, bb, l + len, bb);
        g.DrawLine(p, rr - len, bb, rr, bb);
        g.DrawLine(p, rr, bb - len, rr, bb);
    }

    // ---- 星野背景（缓存） ----

    private static Bitmap? _stars;
    private static (int W, int H) _starKey;

    public static Bitmap Starfield(int w, int h)
    {
        if (_stars is not null && _starKey == (w, h)) return _stars;
        var bmp = new Bitmap(w, h);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;

            // 1) 夜底：上偏蓝、下偏墨
            using (var bg = new LinearGradientBrush(new Rectangle(0, 0, w, h), Color.FromArgb(0x15, 0x1C, 0x2C),
                Color.FromArgb(0x07, 0x0A, 0x10), LinearGradientMode.Vertical))
                g.FillRectangle(bg, 0, 0, w, h);

            // 2) 盘中辉光
            using (var glow = new GraphicsPath())
            {
                glow.AddEllipse(700 - 380, 330 - 380, 760, 760);
                using var gb = new PathGradientBrush(glow)
                {
                    CenterColor = Color.FromArgb(24, 0x9C, 0x7E, 0x46),
                    SurroundColors = new[] { Color.FromArgb(0, 0x9C, 0x7E, 0x46) },
                };
                g.FillPath(gb, glow);
            }

            // 3) 星点：固定种子，避免每次重绘都在跳
            var rnd = new Random(20261027);
            for (int i = 0; i < 260; i++)
            {
                float x = (float)(rnd.NextDouble() * w);
                float y = (float)(rnd.NextDouble() * h);
                int a = 14 + rnd.Next(52);
                float sz = (float)(0.7 + rnd.NextDouble() * 1.5);
                var warm = rnd.Next(4) == 0;
                using var b = new SolidBrush(warm ? Color.FromArgb(a, 0xF0, 0xD8, 0xA8) : Color.FromArgb(a, 0xDC, 0xE6, 0xF2));
                g.FillEllipse(b, x, y, sz, sz);
            }

            // 4) 几颗主星带十字光芒
            foreach (var (sx, sy, len) in new[] { (188f, 92f, 9f), (826f, 148f, 11f), (980f, 470f, 7f), (302f, 604f, 8f), (612f, 74f, 6f) })
            {
                using var core = new SolidBrush(Color.FromArgb(120, 0xF4, 0xE4, 0xC0));
                g.FillEllipse(core, sx - 1.2f, sy - 1.2f, 2.4f, 2.4f);
                using var ray = new Pen(Color.FromArgb(38, 0xF4, 0xE4, 0xC0), 0.9f);
                g.DrawLine(ray, sx - len, sy, sx + len, sy);
                g.DrawLine(ray, sx, sy - len, sx, sy + len);
            }

            // 5) 细网格（奇门式的九宫暗格）
            for (int i = 1; i < 9; i++)
            {
                using var pen = new Pen(Color.FromArgb(7, 0xD8, 0xB3, 0x6A), 1f);
                g.DrawLine(pen, 0, i * h / 9f, w, i * h / 9f);
                g.DrawLine(pen, i * w / 12f, 0, i * w / 12f, h);
            }

            // 6) 暗角
            using (var vig = new GraphicsPath())
            {
                vig.AddRectangle(new Rectangle(0, 0, w, h));
                using var vb = new PathGradientBrush(vig)
                {
                    CenterColor = Color.FromArgb(0, 0, 0, 0),
                    SurroundColors = new[] { Color.FromArgb(150, 0, 0, 0) },
                };
                g.FillPath(vb, vig);
            }
        }
        _stars?.Dispose();
        _stars = bmp;
        _starKey = (w, h);
        return bmp;
    }

    // ---- 宣纸颗粒 ----

    private static Bitmap? _grain;

    /// <summary>极淡的颗粒层：让大块墨色不"塑料"，也给玻璃一点可折射的细节。</summary>
    public static Bitmap Grain(int w, int h)
    {
        if (_grain is not null && _grain.Width == w && _grain.Height == h) return _grain;
        var bmp = new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        var rnd = new Random(90210);
        var data = bmp.LockBits(new Rectangle(0, 0, w, h),
            System.Drawing.Imaging.ImageLockMode.WriteOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        try
        {
            var buf = new byte[Math.Abs(data.Stride) * h];
            int step = data.Stride / 4;
            int count = w * h;
            for (int i = 0; i < count / 6; i++)
            {
                int idx = rnd.Next(count);
                int x = idx % w, y = idx / w;
                int a = 3 + rnd.Next(7);
                int p = y * step + x * 4;
                byte v = (byte)(180 + rnd.Next(60));
                buf[p] = v; buf[p + 1] = v; buf[p + 2] = (byte)(v - 10); buf[p + 3] = (byte)a;
            }
            System.Runtime.InteropServices.Marshal.Copy(buf, 0, data.Scan0, buf.Length);
        }
        finally { bmp.UnlockBits(data); }
        _grain?.Dispose();
        _grain = bmp;
        return bmp;
    }

    // ---- 毛玻璃 ----

    private static Bitmap? _frost;
    private static int _frostVersion = -1;

    /// <summary>
    /// 背景层（星野 + 盘 + 星弧）的模糊副本，按版本缓存。
    /// 卡片裁切后叠这一层 —— 玻璃里看到的是"糊过的盘"，不是一道锐线。
    /// </summary>
    public static Bitmap FrostLayer(Bitmap backdrop, int version)
    {
        if (_frost is not null && _frostVersion == version
            && _frost.Width == backdrop.Width && _frost.Height == backdrop.Height) return _frost;

        int w = backdrop.Width, h = backdrop.Height;
        using var small = new Bitmap(Math.Max(1, w / 6), Math.Max(1, h / 6));
        using (var g = Graphics.FromImage(small))
        {
            g.InterpolationMode = InterpolationMode.HighQualityBilinear;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.DrawImage(backdrop, 0, 0, small.Width, small.Height);
        }
        var big = new Bitmap(w, h);
        using (var g = Graphics.FromImage(big))
        {
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.DrawImage(small, 0, 0, w, h);
        }
        _frost?.Dispose();
        _frost = big;
        _frostVersion = version;
        return big;
    }

    private static readonly System.Drawing.Imaging.ColorMatrix FrostMatrix = new(new[]
    {
        new[] { 1f, 0f, 0f, 0f, 0f },
        new[] { 0f, 1f, 0f, 0f, 0f },
        new[] { 0f, 0f, 1f, 0f, 0f },
        new[] { 0f, 0f, 0f, 0.62f, 0f },
        new[] { 0.02f, 0.02f, 0.02f, 0f, 1f },
    });

    // ---- 紫微盘 ----

    private static readonly string[] Palaces = { "命宫", "兄弟", "夫妻", "子女", "财帛", "疾厄", "迁移", "交友", "官禄", "田宅", "福德", "父母" };
    private static readonly string[] CardinalStars = { "紫微", "天机", "太阳", "太阴" };

    /// <summary>八卦：1 = 阳爻实线，0 = 阴爻断线；从初爻到上爻。</summary>
    private static readonly int[][] Trigrams =
    {
        new[] { 1, 1, 1 }, new[] { 1, 1, 0 }, new[] { 1, 0, 1 }, new[] { 1, 0, 0 },
        new[] { 0, 1, 1 }, new[] { 0, 1, 0 }, new[] { 0, 0, 1 }, new[] { 0, 0, 0 },
    };

    /// <summary>右侧大弧：给玻璃卡一点"背后的东西"，不然玻璃感起不来。</summary>
    public static void BackArc(Graphics g, PointF c, float radius, bool lit)
    {
        int a = lit ? 52 : 34;
        using (var p = new Pen(Color.FromArgb(a, 0xD8, 0xB3, 0x6A), 1f))
        {
            g.DrawArc(p, c.X - radius, c.Y - radius, radius * 2, radius * 2, 96, 168);
            g.DrawArc(p, c.X - radius + 14, c.Y - radius + 14, (radius - 14) * 2, (radius - 14) * 2, 100, 160);
        }
        var rnd = new Random(7717);
        for (int i = 0; i < 26; i++)
        {
            double ang = (96 + i * 6.4) * Math.PI / 180.0;
            float rr = radius - 14 + (float)(rnd.NextDouble() * 26 - 13);
            float x = c.X + (float)Math.Cos(ang) * rr;
            float y = c.Y + (float)Math.Sin(ang) * rr;
            using var b = new SolidBrush(Color.FromArgb(a + 26, 0xF0, 0xDA, 0xAC));
            g.FillEllipse(b, x, y, 1.6f, 1.6f);
        }
    }

    /// <summary>启动卡底下的暗红辉光（已授权时）。</summary>
    public static void Ember(Graphics g, PointF c, float rx, float ry)
    {
        using var path = new GraphicsPath();
        path.AddEllipse(c.X - rx, c.Y - ry, rx * 2, ry * 2);
        using var b = new PathGradientBrush(path)
        {
            CenterColor = Color.FromArgb(30, 0xB3, 0x40, 0x2F),
            SurroundColors = new[] { Color.FromArgb(0, 0xB3, 0x40, 0x2F) },
        };
        g.FillPath(b, path);
    }

    public static void Plate(Graphics g, PointF c, float radius, bool lit)
    {
        var gold = Color.FromArgb(lit ? 96 : 58, 0xD8, 0xB3, 0x6A);
        var faint = Color.FromArgb(lit ? 44 : 26, 0xD8, 0xB3, 0x6A);

        // 三圈：外框 / 星曜带 / 内框
        using (var p = new Pen(faint, 1f)) g.DrawEllipse(p, c.X - radius, c.Y - radius, radius * 2, radius * 2);
        using (var p = new Pen(gold, 1f)) g.DrawEllipse(p, c.X - radius + 8, c.Y - radius + 8, (radius - 8) * 2, (radius - 8) * 2);
        using (var p = new Pen(faint, 1f))
            g.DrawEllipse(p, c.X - radius * 0.62f, c.Y - radius * 0.62f, radius * 1.24f, radius * 1.24f);

        var nameFont = Serif(11.5f);
        var branchFont = Serif(9.5f);
        var starFont = Serif(10f);

        // 十二宫：界 / 宫名（内） / 地支（外）
        for (int i = 0; i < 12; i++)
        {
            double a = (i * 30 - 90) * Math.PI / 180.0;
            float cos = (float)Math.Cos(a), sin = (float)Math.Sin(a);
            using (var p = new Pen(Color.FromArgb(lit ? 54 : 32, 0xD8, 0xB3, 0x6A), 1f))
                g.DrawLine(p, c.X + cos * (radius - 10), c.Y + sin * (radius - 10),
                    c.X + cos * (radius - 58), c.Y + sin * (radius - 58));

            var palace = Palaces[i];
            float pw = Measure(g, palace, nameFont, 1.2f);
            Text(g, palace, nameFont, Color.FromArgb(lit ? 205 : 140, 0xD8, 0xC6, 0xA2),
                c.X + cos * (radius - 44) - pw / 2f, c.Y + sin * (radius - 44) - 6f, 1.2f);

            // 地支：只留刻度，不再写 12 个汉字（会糊成一团）
            using (var p = new Pen(Color.FromArgb(lit ? 96 : 60, 0xE2, 0xC8, 0x96), 1.4f))
                g.DrawLine(p, c.X + cos * (radius - 11), c.Y + sin * (radius - 11),
                    c.X + cos * (radius - 19), c.Y + sin * (radius - 19));
        }

        // 四主星：宫名内侧 12px，四个斜角各一颗（紫微 / 天机 / 太阳 / 太阴）
        var cardFont = Serif(10f);
        for (int i = 0; i < CardinalStars.Length; i++)
        {
            double a = (i * 90 + 45) * Math.PI / 180.0;
            float cos = (float)Math.Cos(a), sin = (float)Math.Sin(a);
            float rr = radius - 56;
            float w = Measure(g, CardinalStars[i], cardFont, 1.2f);
            Text(g, CardinalStars[i], cardFont, Color.FromArgb(lit ? 128 : 84, 0xDA, 0xC4, 0x94),
                c.X + cos * rr - w / 2f, c.Y + sin * rr - 5f, 1.2f);
        }

        // 二十八宿：内圈点阵
        for (int i = 0; i < 28; i++)
        {
            double a = (i * (360.0 / 28) - 90) * Math.PI / 180.0;
            float cos = (float)Math.Cos(a), sin = (float)Math.Sin(a);
            float rr = radius - 80;
            using var b = new SolidBrush(Color.FromArgb(lit ? 66 : 40, 0xEE, 0xE2, 0xC4));
            g.FillEllipse(b, c.X + cos * rr - 1f, c.Y + sin * rr - 1f, 2f, 2f);
        }

        // 八卦
        for (int i = 0; i < 8; i++)
        {
            double a = (i * 45 - 90) * Math.PI / 180.0;
            float cx = c.X + (float)Math.Cos(a) * (radius + 24);
            float cy = c.Y + (float)Math.Sin(a) * (radius + 24);
            DrawTrigram(g, new PointF(cx, cy), Trigrams[i], lit ? 80 : 44);
        }

        // 中心：十字 + 圆点
        using (var p = new Pen(Color.FromArgb(lit ? 54 : 30, 0xD8, 0xB3, 0x6A), 1f))
        {
            g.DrawLine(p, c.X - 22, c.Y, c.X + 22, c.Y);
            g.DrawLine(p, c.X, c.Y - 22, c.X, c.Y + 22);
        }
        using (var b = new SolidBrush(Color.FromArgb(lit ? 150 : 90, 0xE8, 0xCE, 0x92)))
            g.FillEllipse(b, c.X - 2.4f, c.Y - 2.4f, 4.8f, 4.8f);
    }

    private static void DrawTrigram(Graphics g, PointF c, int[] lines, int alpha)
    {
        const float w = 18f, gap = 5.4f, thick = 1.7f;
        using var pen = new Pen(Color.FromArgb(alpha, 0xD8, 0xB3, 0x6A), thick);
        for (int i = 0; i < 3; i++)
        {
            float y = c.Y - gap + i * gap;
            if (lines[i] == 1)
            {
                g.DrawLine(pen, c.X - w / 2, y, c.X + w / 2, y);
            }
            else
            {
                g.DrawLine(pen, c.X - w / 2, y, c.X - 2.4f, y);
                g.DrawLine(pen, c.X + 2.4f, y, c.X + w / 2, y);
            }
        }
    }

    // ---- 印 ----

    public static void Seal(Graphics g, RectangleF r, string text, bool jade = false)
    {
        using (var b = new SolidBrush(jade ? Color.FromArgb(232, 0x3C, 0x6E, 0x5C) : Color.FromArgb(232, Cinnabar)))
        using (var p = Round(r, 3f))
            g.FillPath(b, p);
        using (var p = new Pen(Color.FromArgb(120, 0xFF, 0xEC, 0xD0), 1f))
        using (var path = Round(RectangleF.Inflate(r, -2.2f, -2.2f), 2f))
            g.DrawPath(p, path);

        var f = Serif(r.Height * 0.52f);
        var w = Measure(g, text, f, 2.5f);
        Text(g, text, f, Color.FromArgb(235, 0xFF, 0xF4, 0xE2), r.X + (r.Width - w) / 2f, r.Y + r.Height * 0.19f, 2.5f);
    }
}
