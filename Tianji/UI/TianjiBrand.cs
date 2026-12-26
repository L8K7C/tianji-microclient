using System.Drawing;

namespace Tianji.UI;

/// <summary>
/// 设置对话框和启动器输入框仍在使用的配色与像素字体。
/// </summary>
internal static class TianjiBrand
{
    public static readonly Color Ink = Color.FromArgb(0x2F, 0x28, 0x22);
    public static readonly Color Ink2 = Color.FromArgb(0x3E, 0x35, 0x2D);
    public static readonly Color Paper = Color.FromArgb(0xF4, 0xED, 0xDE);
    public static readonly Color Line = Color.FromArgb(0x63, 0x54, 0x47);
    public static readonly Color Line2 = Color.FromArgb(0x78, 0x66, 0x57);
    public static readonly Color Hover = Color.FromArgb(0x3E, 0x35, 0x2D);
    public static readonly Color CoverInk = Color.FromArgb(0x08, 0x0D, 0x11);

    private static readonly Dictionary<float, Font> Fonts = new();

    public static Font Sans(float px)
    {
        if (!Fonts.TryGetValue(px, out var font))
            Fonts[px] = font = new Font("Microsoft YaHei", px, FontStyle.Regular, GraphicsUnit.Pixel);
        return font;
    }
}
