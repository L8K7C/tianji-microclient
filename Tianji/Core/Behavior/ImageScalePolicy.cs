namespace Tianji.Core.Behavior;

/// <summary>小图标/头像/装备图贴到界面时用哪种插值（纯逻辑，单测可测；UI 层映射到 GDI+ 的 InterpolationMode）。</summary>
public enum ImageFilter
{
    Nearest,   // 最近邻 + 半像素偏移：1:1 或放大时像素硬边（100% 缩放下的旧行为）
    Bicubic,   // 高质量双三次 + 高质量偏移：缩小，或高 DPI 非整数放大
}

/// <summary>
/// 高 DPI 第 4 步（2026-10-31）：以前只看逻辑尺寸判断"是不是缩小"。缩放兼容下 Graphics 带 ScaleTransform（1.25/1.5…），
/// 逻辑 24→24 实际是 24→30，被当成 1:1 用最近邻 → 图标边缘一格宽一格窄、锯齿。
/// 现在按"实际落到屏幕的像素尺寸"判断：
/// - 设备缩放 = 1：和以前一模一样（缩小 → Bicubic，否则 Nearest），保证 100% 下 0 像素差异；
/// - 设备缩放 ≠ 1：一律 Bicubic（非整数倍放大用最近邻必然锯齿，原图分辨率低，目标是不发虚、不锯齿）。
/// </summary>
public static class ImageScalePolicy
{
    public static ImageFilter Choose(int srcW, int srcH, int dstW, int dstH, float deviceScale)
    {
        if (Math.Abs(deviceScale - 1f) >= 0.001f) return ImageFilter.Bicubic;
        return srcW > dstW || srcH > dstH ? ImageFilter.Bicubic : ImageFilter.Nearest;
    }
}
