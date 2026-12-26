using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace Tianji.UI;

/// <summary>头像绘制：裁掉源图外围的白边/透明边，再铺满黑框，避免头像和框之间留白。</summary>
internal static class AvatarPaint
{
    private static readonly Dictionary<string, Rectangle> TrimCache = new();

    /// <summary>阵亡的宠物头像画成灰色（计数助手 / 本阵点兵共用）。</summary>
    public static void Draw(Graphics g, Rectangle rect, string file, Image bmp, bool gray)
    {
        if (!gray) { Draw(g, rect, file, bmp); return; }
        var src = Trim(file, bmp);
        var oldMode = g.InterpolationMode;
        var oldOffset = g.PixelOffsetMode;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        using (var ia = new ImageAttributes())
        {
            ia.SetColorMatrix(GrayMatrix);
            g.DrawImage(bmp, rect, src.X, src.Y, src.Width, src.Height, GraphicsUnit.Pixel, ia);
        }
        g.InterpolationMode = oldMode;
        g.PixelOffsetMode = oldOffset;
    }

    // 亮度 = 0.299R + 0.587G + 0.114B，透明度不变
    private static readonly ColorMatrix GrayMatrix = new(new[]
    {
        new[] { 0.299f, 0.299f, 0.299f, 0f, 0f },
        new[] { 0.587f, 0.587f, 0.587f, 0f, 0f },
        new[] { 0.114f, 0.114f, 0.114f, 0f, 0f },
        new[] { 0f, 0f, 0f, 1f, 0f },
        new[] { 0f, 0f, 0f, 0f, 1f },
    });

    public static void Draw(Graphics g, Rectangle rect, string file, Image bmp)
    {
        var src = Trim(file, bmp);
        var oldMode = g.InterpolationMode;
        var oldOffset = g.PixelOffsetMode;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.DrawImage(bmp, rect, src, GraphicsUnit.Pixel);
        g.InterpolationMode = oldMode;
        g.PixelOffsetMode = oldOffset;
    }

    private static Rectangle Trim(string file, Image img)
    {
        if (TrimCache.TryGetValue(file, out var cached)) return cached;
        int w = img.Width, h = img.Height;
        var full = new Rectangle(0, 0, w, h);
        if (img is not Bitmap bmp) { TrimCache[file] = full; return full; }

        int minX = w, minY = h, maxX = -1, maxY = -1;
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            var c = bmp.GetPixel(x, y);
            if (c.A <= 8) continue;
            // 外围白边 / 淡蓝底（部分头像源图自带 4px 背景）
            if (c.R >= 246 && c.G >= 246 && c.B >= 246) continue;
            if (c.R >= 220 && c.G >= 225 && c.B >= 240) continue;
            if (x < minX) minX = x;
            if (x > maxX) maxX = x;
            if (y < minY) minY = y;
            if (y > maxY) maxY = y;
        }
        var r = maxX < 0 ? full : Rectangle.FromLTRB(minX, minY, maxX + 1, maxY + 1);
        TrimCache[file] = r;
        return r;
    }
}
