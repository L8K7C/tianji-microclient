using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using Tianji.Core.Behavior;

namespace Tianji.UI;

/// <summary>贴小图的统一入口：按 Graphics 当前的缩放变换选插值（见 Core/Behavior/ImageScalePolicy.cs）。</summary>
internal static class ImagePaint
{
    /// <summary>当前 Graphics 的设备缩放（ChromeSurface / 浮窗 / 面板都用 ScaleTransform 放大）。</summary>
    public static float DeviceScale(Graphics g)
    {
        try
        {
            using var m = g.Transform;
            var e = m.Elements;
            return Math.Max(Math.Abs(e[0]), Math.Abs(e[3]));
        }
        catch { return 1f; }
    }

    public static void Draw(Graphics g, Image img, Rectangle rect, ImageAttributes? attributes = null)
    {
        var f = ImageScalePolicy.Choose(img.Width, img.Height, rect.Width, rect.Height, DeviceScale(g));
        var oldMode = g.InterpolationMode;
        var oldOffset = g.PixelOffsetMode;
        g.InterpolationMode = f == ImageFilter.Bicubic ? InterpolationMode.HighQualityBicubic : InterpolationMode.NearestNeighbor;
        g.PixelOffsetMode = f == ImageFilter.Bicubic ? PixelOffsetMode.HighQuality : PixelOffsetMode.Half;
        if (attributes is null) g.DrawImage(img, rect);
        else g.DrawImage(img, rect, 0, 0, img.Width, img.Height, GraphicsUnit.Pixel, attributes);
        g.InterpolationMode = oldMode;
        g.PixelOffsetMode = oldOffset;
    }
}
