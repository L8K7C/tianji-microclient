using System.Runtime.InteropServices;

namespace Tianji.UI;

/// <summary>
/// 无边框小窗（本阵点兵 / 战斗播报 / 技能提示）的窗口圆角。
/// Win11：DWM 画系统小圆角（抗锯齿、带细边，和系统窗口一个观感）；Win10 没有这个属性，调用失败就保持直角，不做 Region 裁剪
/// （Region 是锯齿边，比直角更难看）。
/// </summary>
internal static class WinCorners
{
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWCP_ROUNDSMALL = 3;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    public static void Small(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        try
        {
            int v = DWMWCP_ROUNDSMALL;
            DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref v, sizeof(int));
        }
        catch { }   // Win10 / 没有 dwmapi：保持直角
    }
}
