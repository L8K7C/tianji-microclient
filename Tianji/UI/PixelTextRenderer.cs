global using TextRenderer = Tianji.UI.PixelTextRenderer;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using WinFormsText = System.Windows.Forms.TextRenderer;

namespace Tianji.UI;

/// <summary>布局已给出物理像素字号。让 GDI 量字和画字时使用同一个像素高度。</summary>
internal static class PixelTextRenderer
{
    private static readonly ConditionalWeakTable<Font, Font> GdiFonts = new();
    internal static int SystemDpi { get; }
    internal static bool NeedsCorrection { get; }

    static PixelTextRenderer()
    {
        SystemDpi = ReadSystemDpi();
        NeedsCorrection = ProbePixelFont();
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern uint GetDpiForSystem();

    [DllImport("gdi32.dll", ExactSpelling = true)]
    private static extern int GetDeviceCaps(IntPtr dc, int index);

    // 与 .NET 8 WinForms 创建 GDI 字体时所用的系统 DPI 一致，包括不感知模式。
    private static int ReadSystemDpi()
    {
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 14393))
            return (int)GetDpiForSystem();
        using var screen = Graphics.FromHwnd(IntPtr.Zero);
        var dc = screen.GetHdc();
        try { return GetDeviceCaps(dc, 88); } // LOGPIXELSX
        finally { screen.ReleaseHdc(dc); }
    }

    private static bool ProbePixelFont()
    {
        if (SystemDpi <= 0) return false;
        using var pixel = new Font(UiFont.DefaultFamily, 32f, GraphicsUnit.Pixel);
        using var points = ForGdi(pixel, SystemDpi);
        const TextFormatFlags flags = TextFormatFlags.NoPadding | TextFormatFlags.SingleLine;
        const string sample = "刷新重登";
        Size original = WinFormsText.MeasureText(sample, pixel, Size.Empty, flags);
        Size calibrated = WinFormsText.MeasureText(sample, points, Size.Empty, flags);
        // 单字取整相差一个像素时保留原来的字体栅格和控件布局。
        return Math.Abs(original.Width - calibrated.Width) > sample.Length
            || Math.Abs(original.Height - calibrated.Height) > 2;
    }

    // GDI 使用 ceil(系统 DPI × 磅数 / 72)。直接由目标像素换算，避免经过桌面 DC 的 DPI。
    internal static Font ForGdi(Font pixel, int dpi) =>
        new(pixel.FontFamily, pixel.Size * 72f / dpi, pixel.Style, GraphicsUnit.Point, pixel.GdiCharSet, pixel.GdiVerticalFont);

    private static Font? DrawingFont(Font? font) =>
        NeedsCorrection && font?.Unit == GraphicsUnit.Pixel
            ? GdiFonts.GetValue(font, static f => ForGdi(f, SystemDpi)) : font;

    internal static void DrawText(IDeviceContext dc, string? text, Font? font, Rectangle bounds, Color color) =>
        WinFormsText.DrawText(dc, text, DrawingFont(font), bounds, color);

    internal static void DrawText(IDeviceContext dc, string? text, Font? font, Rectangle bounds, Color color, TextFormatFlags flags) =>
        WinFormsText.DrawText(dc, text, DrawingFont(font), bounds, color, flags);

    internal static void DrawText(IDeviceContext dc, string? text, Font? font, Point location, Color color, TextFormatFlags flags) =>
        WinFormsText.DrawText(dc, text, DrawingFont(font), location, color, flags);

    internal static Size MeasureText(string? text, Font? font) =>
        WinFormsText.MeasureText(text, DrawingFont(font));

    internal static Size MeasureText(string? text, Font? font, Size bounds, TextFormatFlags flags) =>
        WinFormsText.MeasureText(text, DrawingFont(font), bounds, flags);

    internal static Size MeasureText(IDeviceContext dc, string? text, Font? font, Size bounds, TextFormatFlags flags) =>
        WinFormsText.MeasureText(dc, text, DrawingFont(font), bounds, flags);
}
