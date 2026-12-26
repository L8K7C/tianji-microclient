using System.Drawing;

namespace Tianji.UI;

/// <summary>
/// 界面字体统一用**像素**单位（"同款高 DPI"第 1 步，2026-10-30）。
///
/// 为什么：以前字体都是"磅"（GraphicsUnit.Point，WinForms 默认）。进程一旦 DPI 感知，Windows 会先按 DPI
/// 把磅换成更多像素（150% 时 9pt = 18px），我们自己的缩放（GameForm._ui / UiScaling / TjTheme.ScaledUi）
/// 又会再乘一次 → 字放大两次、撑框错位。改成像素后，字号只由我们自己的缩放决定，只放大一次。
///
/// 现在进程是 DPI 不感知（96 DPI），1pt = 96/72 px，所以 <see cref="Pt"/> 换出来的像素字号和原来的磅字号
/// 渲染结果完全一致 —— 这一步在任何缩放下都**不会改变显示**，只是为下一步打开 DPI 感知铺路。
/// 新写的字体请一律用 <see cref="Pt"/>（按设计稿的磅值写），不要再直接 new Font("…", 9f)。
/// </summary>
internal static class UiFont
{
    /// <summary>96 DPI 下 1 磅 = 96/72 像素（9pt = 12px，7.5pt = 10px）。</summary>
    public const float PxPerPt = 96f / 72f;

    /// <summary>界面默认字族；外观助手换字体只替换写成这个名字的字体（其它特意指定的字体不动）。</summary>
    public const string DefaultFamily = "Microsoft YaHei UI";

    // ---- 外观助手：字体 / 字号 / 比例，启动时从配置读一次；改了要重启天机才全部生效 ----
    private static string _family = "";
    private static float _scale = 1f;
    private static System.Drawing.Text.PrivateFontCollection? _pfc;
    private static FontFamily? _private;

    [System.Runtime.InteropServices.DllImport("gdi32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int AddFontResourceEx(string name, uint fl, IntPtr res);

    static UiFont()
    {
        try
        {
            var cfg = Program.Config;
            // 2026-11-16 用户反馈：外观助手放到最大时，固定尺寸面板会文字重叠。
            // 这里给整体缩放开个上限（1.5 倍 ≈ 原 13.5pt），再大就靠各面板自己的滚动/封顶。
            float raw = Math.Clamp(cfg.UiFontScale, 80, 130) / 100f * Math.Clamp(cfg.UiFontSize <= 0 ? 9f : cfg.UiFontSize, 6f, 16f) / 9f;
            _scale = Math.Clamp(raw, 1f, 1.5f);
            if (!string.IsNullOrWhiteSpace(cfg.UiFontFile) && File.Exists(cfg.UiFontFile))
            {
                AddFontResourceEx(cfg.UiFontFile, 0x10 /* FR_PRIVATE */, IntPtr.Zero);   // GDI（TextRenderer）也能按名字找到
                _pfc = new System.Drawing.Text.PrivateFontCollection();
                _pfc.AddFontFile(cfg.UiFontFile);
                if (_pfc.Families.Length > 0) _private = _pfc.Families[0];
            }
            if (_private is null && !string.IsNullOrWhiteSpace(cfg.UiFontFamily)) _family = cfg.UiFontFamily.Trim();
        }
        catch { _private = null; _family = ""; _scale = 1f; }
    }

    /// <summary>当前生效的界面字族名（外观助手显示用）。</summary>
    public static string CurrentFamily => _private?.Name ?? (_family.Length > 0 ? _family : DefaultFamily);

    /// <summary>
    /// 小对话框专用：按磅算像素，但**封顶**。
    /// 外观助手把字号/比例调大后，固定尺寸的小面板会出现文字互相压住（2026-11-16 用户截图），
    /// 这类面板宁可牺牲"跟随大字号"，也要保证不重叠。
    /// </summary>
    public static Font PtCapped(string family, float pt, float maxPx, FontStyle style = FontStyle.Regular)
    {
        float px = pt * PxPerPt * (family == DefaultFamily ? _scale : 1f);
        if (px > maxPx) px = maxPx;
        if (_private is { } pf)
        {
            try { return new Font(pf, px, style, GraphicsUnit.Pixel); }
            catch { }
        }
        return new(_family.Length > 0 ? _family : family, px, style, GraphicsUnit.Pixel);
    }

    /// <summary>按"磅"写，生成同样大小的像素字体（默认字族会换成外观助手里选的字体，字号乘比例）。</summary>
    public static Font Pt(string family, float pt, FontStyle style = FontStyle.Regular)
    {
        if (family != DefaultFamily) return new(family, pt * PxPerPt, style, GraphicsUnit.Pixel);
        float px = pt * PxPerPt * _scale;
        if (_private is { } pf)
        {
            try { return new Font(pf, px, style, GraphicsUnit.Pixel); }
            catch { /* 字体文件不含这个样式（比如没有粗体）：退回系统字体 */ }
        }
        return new(_family.Length > 0 ? _family : family, px, style, GraphicsUnit.Pixel);
    }
}