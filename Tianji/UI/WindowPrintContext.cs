using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace Tianji.UI;

/// <summary>只在调用方主动打印窗口时启用；不改变正常 WM_PAINT 或调用方的坐标映射。</summary>
internal static class WindowPrintContext
{
    internal const int WmPrint = 0x0317;
    internal const int WmPrintClient = 0x0318;
    internal const int PrfCheckVisible = 0x0001;
    internal const int PrfNonClient = 0x0002;
    internal const int PrfClient = 0x0004;
    internal static TextFormatFlags TextFlags => Active ? TextFormatFlags.PreserveGraphicsClipping
        | TextFormatFlags.PreserveGraphicsTranslateTransform : 0;

    // 窗口捕获与屏幕绘制的 DC 可能有不同的映射；打印文字与形状共用 Graphics 变换。
    internal static void DrawText(Graphics g, string text, Font font, Rectangle bounds, Color color,
        TextFormatFlags flags)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0 || string.IsNullOrEmpty(text)) return;
        if (!Active)
        {
            TextRenderer.DrawText(g, text, font, bounds, color, flags);
            return;
        }
        using var format = new StringFormat(StringFormat.GenericTypographic)
        {
            Alignment = (flags & TextFormatFlags.HorizontalCenter) != 0 ? StringAlignment.Center
                : (flags & TextFormatFlags.Right) != 0 ? StringAlignment.Far : StringAlignment.Near,
            LineAlignment = (flags & TextFormatFlags.VerticalCenter) != 0 ? StringAlignment.Center : StringAlignment.Near,
            FormatFlags = StringFormatFlags.NoWrap,
            Trimming = (flags & TextFormatFlags.EndEllipsis) != 0 ? StringTrimming.EllipsisCharacter : StringTrimming.Character,
        };
        using var brush = new SolidBrush(color);
        DrawClippedString(g, text, font, brush, bounds, format);
    }

    internal static void DrawClippedString(Graphics g, string text, Font font, Brush brush, RectangleF bounds,
        StringFormat format)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0 || text.Length == 0) return;
        var state = g.Save();
        try
        {
            g.SetClip(bounds, CombineMode.Intersect);
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            g.DrawString(text, font, brush, bounds, format);
        }
        finally { g.Restore(state); }
    }

    internal static int MeasureWidth(Graphics g, string text, Font font) =>
        Active ? (int)Math.Ceiling(g.MeasureString(text, font, int.MaxValue, StringFormat.GenericTypographic).Width)
            : TextRenderer.MeasureText(text, font, Size.Empty, TextFormatFlags.NoPadding).Width;

    [ThreadStatic] private static int _depth;
    internal static bool Active => _depth > 0;
    internal static bool IsPrintMessage(int message) => message is WmPrint or WmPrintClient;
    internal static bool RequestsClient(in Message message) => message.Msg == WmPrintClient
        || message.Msg == WmPrint && (message.LParam.ToInt64() & PrfClient) != 0;

    /// <summary>使用自己的像素 DC 合成完整客户区，再按捕获方已有的裁剪和偏移一次复制。</summary>
    internal static unsafe bool PrintOpaqueClient(IntPtr target, Rectangle rect, Func<Graphics, bool> paint)
    {
        if (target == IntPtr.Zero || rect.Width <= 0 || rect.Height <= 0 || (long)rect.Width * rect.Height > 8_388_608)
            return false;
        var info = new BitmapInfoHeader
        {
            Size = Marshal.SizeOf<BitmapInfoHeader>(), Width = rect.Width, Height = -rect.Height,
            Planes = 1, BitCount = 32,
        };
        var dc = CreateCompatibleDC(IntPtr.Zero);
        if (dc == IntPtr.Zero) return false;
        IntPtr bitmap = IntPtr.Zero, previous = IntPtr.Zero;
        try
        {
            bitmap = CreateDIBSection(dc, ref info, 0, out var bits, IntPtr.Zero, 0);
            if (bitmap == IntPtr.Zero || bits == IntPtr.Zero) return false;
            previous = SelectObject(dc, bitmap);
            if (previous == IntPtr.Zero || previous == new IntPtr(-1)) return false;
            using (var graphics = Graphics.FromHdc(dc))
            {
                graphics.PageUnit = GraphicsUnit.Pixel;
                graphics.SetClip(new Rectangle(Point.Empty, rect.Size));
                if (!paint(graphics)) return false;
            }
            // 原生 RichEdit 和 GDI 可能只写 BGR，捕获端读到的第四字节也必须不透明。
            GdiFlush();
            var pixels = (uint*)bits;
            for (int i = 0, count = rect.Width * rect.Height; i < count; i++) pixels[i] |= 0xFF000000u;
            return BitBlt(target, rect.X, rect.Y, rect.Width, rect.Height, dc, 0, 0, 0x00CC0020);
        }
        catch (ExternalException)
        {
            return false; // 内存画布失败时，继续走原来的打印消息。
        }
        finally
        {
            if (previous != IntPtr.Zero && previous != new IntPtr(-1)) SelectObject(dc, previous);
            if (bitmap != IntPtr.Zero) DeleteObject(bitmap);
            DeleteDC(dc);
        }
    }

    internal static bool PaintChildClient(Graphics graphics, Rectangle bounds, Func<Graphics, bool> paint)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0) return true;
        IntPtr hdc = IntPtr.Zero;
        try
        {
            hdc = graphics.GetHdc();
            // RichEdit 也使用从零起算的 DC，子窗偏移只在最终复制时应用。
            return PrintOpaqueClient(hdc, bounds, paint);
        }
        catch (ExternalException) { return false; }
        finally { if (hdc != IntPtr.Zero) graphics.ReleaseHdc(hdc); }
    }

    internal static Scope Enter(Control control, in Message message)
    {
        var hdc = message.WParam;
        int saved = hdc != IntPtr.Zero ? SaveDC(hdc) : 0;
        bool usable = saved != 0;
        // WM_PRINT 可能还要画非客户区/子窗；只给 PRINTCLIENT 收紧本窗的客户区。
        // 保存或裁剪失败时拒绝本次打印，不把无界 DC 当作可用绘制目标。
        if (usable && message.Msg == WmPrintClient)
        {
            var r = control.ClientRectangle;
            usable = IntersectClipRect(hdc, r.Left, r.Top, r.Right, r.Bottom) != 0;
        }
        if (!usable && saved != 0) { RestoreDC(hdc, saved); saved = 0; }
        var scope = new Scope(hdc, saved, _depth, usable);
        if (usable) _depth++;
        return scope;
    }

    internal sealed class Scope : IDisposable
    {
        private readonly IntPtr _hdc;
        private readonly int _saved, _previousDepth;
        private bool _disposed;
        internal bool IsUsable { get; }
        internal Scope(IntPtr hdc, int saved, int previousDepth, bool usable)
        { _hdc = hdc; _saved = saved; _previousDepth = previousDepth; IsUsable = usable; }
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try { if (_saved != 0) RestoreDC(_hdc, _saved); }
            finally { _depth = _previousDepth; }
        }
    }

    [DllImport("gdi32.dll", ExactSpelling = true)]
    private static extern int SaveDC(IntPtr hdc);
    [DllImport("gdi32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RestoreDC(IntPtr hdc, int saved);
    [DllImport("gdi32.dll", ExactSpelling = true)]
    private static extern int IntersectClipRect(IntPtr hdc, int left, int top, int right, int bottom);

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        public int Size, Width, Height;
        public ushort Planes, BitCount;
        public int Compression, SizeImage, XPelsPerMeter, YPelsPerMeter, ClrUsed, ClrImportant;
    }

    [DllImport("gdi32.dll", ExactSpelling = true)]
    private static extern IntPtr CreateCompatibleDC(IntPtr hdc);
    [DllImport("gdi32.dll", ExactSpelling = true)]
    private static extern IntPtr CreateDIBSection(IntPtr hdc, ref BitmapInfoHeader info, uint usage, out IntPtr bits, IntPtr section, uint offset);
    [DllImport("gdi32.dll", ExactSpelling = true)]
    private static extern IntPtr SelectObject(IntPtr hdc, IntPtr handle);
    [DllImport("gdi32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(IntPtr handle);
    [DllImport("gdi32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteDC(IntPtr hdc);
    [DllImport("gdi32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool BitBlt(IntPtr target, int x, int y, int width, int height, IntPtr source, int sourceX, int sourceY, int operation);
    [DllImport("gdi32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GdiFlush();
}
