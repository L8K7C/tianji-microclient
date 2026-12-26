using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace Tianji.UI;

/// <summary>正常 RichEdit 原样工作；窗口打印时使用原生富文本排版，保留可见阅读位置。</summary>
internal sealed class PrintableRichTextBox : RichTextBox
{
    private const int EmGetRect = 0x00B2;
    private const int EmLineIndex = 0x00BB;
    private const int EmGetFirstVisibleLine = 0x00CE;
    private const int EmFormatRange = 0x0439;
    private const int LogPixelsX = 88, LogPixelsY = 90;
    private const int WmVScroll = 0x0115, WmMouseWheel = 0x020A, WmKeyDown = 0x0100;
    private const int WmMouseMove = 0x0200, WmLButtonUp = 0x0202, SbBottom = 7, SbEndScroll = 8;

    internal bool FollowingLatest { get; private set; } = true;

    internal void FollowLatest()
    {
        FollowingLatest = true;
        if (!IsHandleCreated || ClientSize.Height <= 0) return;
        SendMessage(Handle, WmVScroll, new IntPtr(SbBottom), IntPtr.Zero);
        // 摘要变高把正文区压小时，RichEdit 的滚动范围还没按新高度重算，
        // 只发 SB_BOTTOM 会停在旧的底部（最后一条被挤出可视区）。
        // 把插入点移到末尾再 ScrollToCaret，让它在重排后重新定位到底部。
        if (TextLength == 0) return;
        SelectionStart = TextLength;
        SelectionLength = 0;
        ScrollToCaret();
    }

    protected override void OnClientSizeChanged(EventArgs e)
    {
        base.OnClientSizeChanged(e);
        if (!FollowingLatest || !IsHandleCreated || ClientSize.Height <= 0) return;
        FollowLatest();
        // RichEdit 的重排是惰性的：尺寸刚变时滚动范围还是旧的，直接 ScrollToCaret 会被丢掉。
        // 主动补一次 WM_SIZE 让它按新高度重算滚动范围，再跟一次。
        if (IsDisposed || !IsHandleCreated) return;
        var size = ClientSize;
        SendMessage(Handle, 0x0005 /*WM_SIZE*/, IntPtr.Zero,
            new IntPtr((size.Height << 16) | (size.Width & 0xFFFF)));
        FollowLatest();
    }

    private bool AtBottom()
    {
        var scroll = new ScrollInfo { Size = (uint)Marshal.SizeOf<ScrollInfo>(), Mask = 7 }; // range, page, pos
        if (GetScrollInfo(Handle, 1, ref scroll) && scroll.Page > 0 && scroll.Pos + (long)scroll.Page >= scroll.Max)
            return true;
        var corner = new Point(ClientSize.Width - 1, ClientSize.Height - 1);
        return TextLength == 0 || corner.X >= 0 && corner.Y >= 0 && GetCharIndexFromPosition(corner) >= TextLength - 1;
    }

    protected override void WndProc(ref Message m)
    {
        if (!WindowPrintContext.RequestsClient(m) || m.WParam == IntPtr.Zero)
        {
            int command = m.Msg == WmVScroll ? (int)(m.WParam.ToInt64() & 0xffff) : -1;
            bool selectionInput = m.Msg == WmLButtonUp || m.Msg == WmMouseMove && (m.WParam.ToInt64() & 1) != 0;
            var key = m.Msg == WmKeyDown ? (Keys)m.WParam.ToInt32() : Keys.None;
            bool keyNavigation = key is Keys.Up or Keys.Down or Keys.Left or Keys.Right or Keys.Home or Keys.End or Keys.PageUp or Keys.PageDown
                || key == Keys.A && (ModifierKeys & Keys.Control) != 0;
            base.WndProc(ref m);
            // 只在读者滚动、导航或选字后判断；正文重排、摘要变高、旧行回收都不会关闭跟随。
            if (command == SbBottom) FollowingLatest = true;
            else if (IsHandleCreated && (m.Msg == WmMouseWheel || command >= 0 && command != SbEndScroll || selectionInput || keyNavigation))
                FollowingLatest = (!(selectionInput || keyNavigation) || SelectionLength == 0) && AtBottom();
            return;
        }
        if ((m.LParam.ToInt64() & WindowPrintContext.PrfCheckVisible) != 0 && !Visible)
        { m.Result = IntPtr.Zero; return; }

        using var print = WindowPrintContext.Enter(this, m);
        if (!print.IsUsable) { m.Result = IntPtr.Zero; return; }
        if (m.Msg == WindowPrintContext.WmPrint && (m.LParam.ToInt64() & WindowPrintContext.PrfNonClient) != 0)
        {
            // 垂直滚动条仍交给原生窗口；客户区由下面的富文本入口负责，不重复画字。
            var flags = m.LParam;
            try { m.LParam = new IntPtr(WindowPrintContext.PrfNonClient); base.WndProc(ref m); }
            finally { m.LParam = flags; }
        }
        if (!WindowPrintContext.PrintOpaqueClient(m.WParam, ClientRectangle, PrintClientSurface))
            TryPrintVisibleClient(m.WParam);
        m.Result = IntPtr.Zero;
    }

    private bool PrintClientSurface(Graphics graphics)
    {
        var hdc = graphics.GetHdc();
        try { return TryPrintVisibleClient(hdc); }
        finally { graphics.ReleaseHdc(hdc); }
    }

    internal bool PrintOnReportSurface(Graphics graphics)
    {
        using (var background = new SolidBrush(BackColor))
            graphics.FillRectangle(background, new Rectangle(Point.Empty, Size));
        if (!IsHandleCreated || IsDisposed) return true;
        var hdc = graphics.GetHdc();
        try
        {
            // 只走一次自己的客户区打印；在内存 DC 上保留原生滚动条。
            SendMessage(Handle, WindowPrintContext.WmPrint, hdc, new IntPtr(WindowPrintContext.PrfNonClient));
            return TryPrintVisibleClient(hdc);
        }
        finally { graphics.ReleaseHdc(hdc); }
    }

    private bool TryPrintVisibleClient(IntPtr hdc)
    {
        var client = ClientRectangle;
        if (client.Width <= 0 || client.Height <= 0) return true;
        int saved = SaveDC(hdc);
        if (saved == 0) return false;
        try
        {
            // 先确认裁剪可用，再填背景和扩高排版区域；失败时不碰调用方画面。
            if (IntersectClipRect(hdc, client.Left, client.Top, client.Right, client.Bottom) == 0) return false;
            using (var g = Graphics.FromHdc(hdc))
            using (var background = new SolidBrush(BackColor)) g.FillRectangle(background, client);
            int count = TextLength;
            if (count == 0) return true;

            int firstLine = FirstVisibleLine();
            int first = SendMessage(Handle, EmLineIndex, new IntPtr(firstLine), IntPtr.Zero).ToInt32();
            first = Math.Clamp(first, 0, count);
            if (first == count) return true;
            var firstPosition = GetPositionFromCharIndex(first);
            int bottomChar = GetCharIndexFromPosition(new Point(client.Right - 1, client.Bottom - 1));
            int nextLine = GetLineFromCharIndex(bottomChar) + 1;
            int next = GetFirstCharIndexFromLine(nextLine);
            int last = next > first ? Math.Min(next, count) : count;

            var nativeRect = new NativeRect();
            SendRectMessage(Handle, EmGetRect, IntPtr.Zero, ref nativeRect);
            var textRect = Rectangle.FromLTRB(nativeRect.Left, nativeRect.Top, nativeRect.Right, nativeRect.Bottom);
            if (textRect.Width <= 0 || textRect.Height <= 0) textRect = client;
            // 保留原格式宽度，只平移首行位置：支持横向阅读偏移及顶部半行。
            textRect.X = firstPosition.X;
            textRect.Y = firstPosition.Y;
            textRect.Height = Math.Max(1, client.Bottom - textRect.Top + Math.Max(1, Font.Height * 2));
            int dpiX = GetDeviceCaps(hdc, LogPixelsX), dpiY = GetDeviceCaps(hdc, LogPixelsY);
            if (dpiX <= 0) dpiX = DeviceDpi;
            if (dpiY <= 0) dpiY = DeviceDpi;
            var format = new FormatRange
            {
                Hdc = hdc, HdcTarget = hdc,
                Area = ToTwips(textRect, dpiX, dpiY), Page = ToTwips(client, dpiX, dpiY),
                Range = new CharRange { Min = first, Max = last },
            };
            if (SendFormatMessage(Handle, EmFormatRange, new IntPtr(1), ref format).ToInt64() <= first)
            {
                using var graphics = Graphics.FromHdc(hdc);
                using var background = new SolidBrush(BackColor);
                graphics.FillRectangle(background, client);
                DrawVisibleLines(graphics, client, firstLine, last);
            }
            return true;
        }
        finally
        {
            try { SendMessage(Handle, EmFormatRange, IntPtr.Zero, IntPtr.Zero); } // 释放 RichEdit 排版缓存。
            finally { if (saved != 0) RestoreDC(hdc, saved); }
        }
    }

    // 子画布不可用时仍沿用控件的滚动位置。只在目标画布内写正文。
    internal void PaintCaptureFallback(Graphics graphics, Point location)
    {
        var client = new Rectangle(location, ClientSize);
        var state = graphics.Save();
        try
        {
            using var background = new SolidBrush(BackColor);
            graphics.FillRectangle(background, client);
            if (!IsHandleCreated || IsDisposed || TextLength == 0) return;
            graphics.SetClip(client, CombineMode.Intersect);
            DrawVisibleLines(graphics, client, FirstVisibleLine(), TextLength);
        }
        finally { graphics.Restore(state); }
    }

    private int FirstVisibleLine() =>
        Math.Max(0, SendMessage(Handle, EmGetFirstVisibleLine, IntPtr.Zero, IntPtr.Zero).ToInt32());

    private void DrawVisibleLines(Graphics graphics, Rectangle client, int firstLine, int last)
    {
        string text = Text;
        int end = Math.Min(last, text.Length);
        using var ink = new SolidBrush(ForeColor);
        using var format = new StringFormat(StringFormat.GenericTypographic) { FormatFlags = StringFormatFlags.NoWrap };
        for (int line = firstLine; ; line++)
        {
            int start = GetFirstCharIndexFromLine(line);
            if (start < 0 || start >= end) break;
            var point = GetPositionFromCharIndex(start);
            if (point.Y >= client.Height) break;
            int next = GetFirstCharIndexFromLine(line + 1);
            int lineEnd = next > start ? Math.Min(next, end) : end;
            int height = next > start && next <= TextLength
                ? Math.Max(1, GetPositionFromCharIndex(next).Y - point.Y) : Font.Height;
            WindowPrintContext.DrawClippedString(graphics, text[start..lineEnd].TrimEnd('\r', '\n'), Font, ink,
                new Rectangle(client.X + point.X, client.Y + point.Y, client.Width - point.X, height), format);
        }
    }

    private static NativeRect ToTwips(Rectangle r, int dpiX, int dpiY) => new()
    {
        Left = (int)Math.Round(r.Left * 1440d / dpiX), Top = (int)Math.Round(r.Top * 1440d / dpiY),
        Right = (int)Math.Round(r.Right * 1440d / dpiX), Bottom = (int)Math.Round(r.Bottom * 1440d / dpiY),
    };
    [StructLayout(LayoutKind.Sequential)] private struct NativeRect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct ScrollInfo
    {
        public uint Size, Mask;
        public int Min, Max;
        public uint Page;
        public int Pos, TrackPos;
    }
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool GetScrollInfo(IntPtr hwnd, int bar, ref ScrollInfo info);
    [StructLayout(LayoutKind.Sequential)] private struct CharRange { public int Min, Max; }
    [StructLayout(LayoutKind.Sequential)] private struct FormatRange
    { public IntPtr Hdc, HdcTarget; public NativeRect Area, Page; public CharRange Range; }
    [DllImport("user32.dll", EntryPoint = "SendMessageW", ExactSpelling = true)]
    private static extern IntPtr SendMessage(IntPtr hwnd, int message, IntPtr wparam, IntPtr lparam);
    [DllImport("user32.dll", EntryPoint = "SendMessageW", ExactSpelling = true)]
    private static extern IntPtr SendRectMessage(IntPtr hwnd, int message, IntPtr wparam, ref NativeRect rect);
    [DllImport("user32.dll", EntryPoint = "SendMessageW", ExactSpelling = true)]
    private static extern IntPtr SendFormatMessage(IntPtr hwnd, int message, IntPtr wparam, ref FormatRange format);
    [DllImport("gdi32.dll", ExactSpelling = true)] private static extern int GetDeviceCaps(IntPtr hdc, int index);
    [DllImport("gdi32.dll", ExactSpelling = true)] private static extern int SaveDC(IntPtr hdc);
    [DllImport("gdi32.dll", ExactSpelling = true)] private static extern int IntersectClipRect(IntPtr hdc, int left, int top, int right, int bottom);
    [DllImport("gdi32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool RestoreDC(IntPtr hdc, int saved);
}
