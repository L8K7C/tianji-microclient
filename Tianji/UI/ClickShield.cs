using System.Runtime.InteropServices;

namespace Tianji.UI;

/// <summary>
/// 盖在 Flash 上的透明点击盾：分层窗口 alpha=1，肉眼看不出，但鼠标会落在它身上。
/// </summary>
internal sealed class ClickShield : Control
{
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint colorKey, byte alpha, uint flags);

    private const int WS_EX_LAYERED = 0x00080000;
    private const uint LWA_ALPHA = 0x2;

    public event EventHandler? ShieldClick;

    public ClickShield()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
                 | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = Color.Black;
        TabStop = false;
        Cursor = Cursors.Default;
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= WS_EX_LAYERED;
            return cp;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        try { SetLayeredWindowAttributes(Handle, 0, 1, LWA_ALPHA); } catch { }
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        ShieldClick?.Invoke(this, EventArgs.Empty);
        base.OnMouseDown(e);
    }
}
