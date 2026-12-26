namespace Tianji.Core.Behavior;

/// <summary>进程 DPI 模式（和 WinForms HighDpiMode 一一对应；这里不引用 WinForms，单测能直接测）。</summary>
public enum DpiChoice
{
    Unaware,          // 不感知：Windows 把整窗按 125%/150% 位图拉伸 → 布局绝不错位，但字是糊的（改之前的行为）
    UnawareGdiScaled, // 不感知 + GDI 缩放：布局和 Unaware 完全一样，但 GDI 画的文字/线条由 Windows 按真实分辨率重画 → 字清楚
    System,           // 系统感知：默认；布局/浮窗/播报/对话框按 _ui 放大一次，图片和 Flash 也按真实像素
    PerMonitor,       // 每显示器 V2：同上，外加拖到别的 DPI 屏时 WinForms 二次缩放子控件 → 只给排查用
}

/// <summary>
/// 字发糊（「缩放兼容」）—— 2026-10-30：
/// - 之前 app.manifest 写死 <c>dpiAware=false</c>。系统缩放 ≠ 100% 时，Windows 把整个
///   959×795 窗口当成一张位图拉伸，所以所有字都糊。100% 缩放下不糊，这就是"有时候糊"。
/// - 2026-10-31 第 2 步：字体已经统一 Pixel（UI/UiFont.cs）；布局、自绘、浮窗、播报和对话框都按 _ui 放大一次，
///   WinForms 自身的 AutoScale 在自绘面板/对话框里已关掉，避免放大两次。
/// - 现在：勾「缩放兼容」（默认）→ System：所有界面按 DPI 放大，图片和 Flash 按真实像素渲染。
///   不勾 → UnawareGdiScaled（2026-10-31 用户反馈不勾"好糊"）：布局和改之前一样，文字/线条由 Windows 按真实分辨率重画；
///   图片和 Flash 仍是拉伸的。真要旧行为用 TIANJI_DPI=unaware。
///   已知限制：多显示器不同缩放还没做 PerMonitor；少数第三方控件（WebView2/Flash）在 125% 下的清晰度仍需实机确认。
/// - <c>TIANJI_DPI=unaware|gdi|system|pm</c> 环境变量可以临时覆盖，排查用。
/// DPI 模式只能在进程创建第一个窗口之前定，所以改了要**重启**才生效。
/// </summary>
public static class DpiPolicy
{
    public static DpiChoice Resolve(bool uiAutoScale, string? envOverride)
    {
        switch (envOverride?.Trim().ToLowerInvariant())
        {
            case "unaware": return DpiChoice.Unaware;
            case "gdi":
            case "gdiscaled": return DpiChoice.UnawareGdiScaled;
            case "system": return DpiChoice.System;
            case "pm":
            case "permonitor":
            case "permonitorv2": return DpiChoice.PerMonitor;
        }
        // 不勾也用 GDI 缩放：布局和旧版一模一样（不会错位），但字由 Windows 按真实分辨率重画，不再整窗位图拉糊。
        return uiAutoScale ? DpiChoice.System : DpiChoice.UnawareGdiScaled;
    }
}
