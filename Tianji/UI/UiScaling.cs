using System.Drawing;

namespace Tianji.UI;

/// <summary>
/// 自绘控件里不随 Bounds/Font 变化的固定尺寸（勾选框、箭头、内边距）跟着缩放。
/// 这些控件在 100% 时 UiScale 保持 1，绘制代码走回原常量，像素不变。
/// </summary>
internal interface IUiScaledControl
{
    float UiScale { set; }
}

/// <summary>把固定逻辑坐标的自绘面板/子控件整体乘一个比例，供高 DPI 使用。</summary>
internal static class UiScaling
{
    // 主窗旧版基准为 0.6～2 倍，外观助手可在该基准上再选 75%～200%。
    internal static float ControlScale(float scale) => Math.Clamp(scale, 0.45f, 4f);

    internal static bool IsWindowScaleReset(Keys keys) =>
        keys == (Keys.Control | Keys.D0) || keys == (Keys.Control | Keys.NumPad0);

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Control, Original> PageOriginals = new();
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Font, Dictionary<float, Font>> ScaledFonts = new();
    /// <summary>主窗当前缩放（GameForm.ComputeUiScale 写入）；对话框创建时按它放大一次。</summary>
    public static float Current = 1f;

    public static void Apply(Control root, float scale)
    {
        if (root is null || (scale == 1f && !PageScales.TryGetValue(root, out _))) return;
        var originals = Capture(root, page: true);
        PageScales.GetValue(root, _ => new object());
        foreach (Control child in root.Controls) Scale(child, scale, originals);
    }

    /// <summary>
    /// 一次性把对话框的客户区和所有子控件按 scale 放大。100% 直接返回，保证像素不变。
    /// 调用方必须在 Show 之前调用；先把 AutoScaleMode 关掉，避免 WinForms 再按 DPI 放大一遍。
    /// </summary>
    public static void ApplyForm(Form form, float scale)
    {
        if (form is null || Math.Abs(scale - 1f) < 0.001f) return;
        scale = Math.Max(0.45f, scale);
        var originals = Capture(form);
        form.SuspendLayout();
        try
        {
            form.AutoScaleMode = AutoScaleMode.None;
            form.ClientSize = new Size(
                (int)Math.Round(form.ClientSize.Width * scale),
                (int)Math.Round(form.ClientSize.Height * scale));
            foreach (Control child in form.Controls) Scale(child, scale, originals);
        }
        finally { form.ResumeLayout(true); }
    }

    private sealed record Original(Rectangle Bounds, Font Font, Size Maximum, int DropDownWidth);
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Control, object> PageScales = new();
    private static Original ReadOriginal(Control c) => new(c.Bounds, c.Font, c.MaximumSize,
        c is ComboBox combo ? combo.DropDownWidth : 0);

    private static Dictionary<Control, Original> Capture(Control root, bool page = false)
    {
        var result = new Dictionary<Control, Original>();
        void Visit(Control parent)
        {
            foreach (Control child in parent.Controls)
            {
                result[child] = page ? PageOriginals.GetValue(child, ReadOriginal) : ReadOriginal(child);
                if (child is not UpDownBase) Visit(child);
            }
        }
        Visit(root);
        return result;
    }
    private static void Scale(Control c, float scale, IReadOnlyDictionary<Control, Original> originals)
    {
        // 在修改父字体前冻结整棵树，避免 Tab→Page→UserControl→Label 继承后反复乘倍率。
        var original = originals[c];
        if (c is ContainerControl container) container.AutoScaleMode = AutoScaleMode.None;
        c.Bounds = new Rectangle(
            (int)Math.Round(original.Bounds.Left * scale), (int)Math.Round(original.Bounds.Top * scale),
            (int)Math.Round(original.Bounds.Width * scale), (int)Math.Round(original.Bounds.Height * scale));
        try
        {
            var f = original.Font;
            if (scale == 1f) c.Font = f;
            else
            {
                var fonts = ScaledFonts.GetValue(f, _ => new Dictionary<float, Font>());
                if (!fonts.TryGetValue(scale, out var scaled))
                    fonts[scale] = scaled = new Font(f.FontFamily, f.Size * scale, f.Style, f.Unit);
                c.Font = scaled;
            }
        }
        catch { /* 个别系统字体不支持缩放就保持原样 */ }

        // 复合控件的内部子控件（NumericUpDown 的 UpDownEdit / UpDownButtons）字体是从父控件继承的，
        // 递归再乘一次就变成 scale²：175% 时 21px 的输入框句子被撑到 36px，字被上下裁掉。
        // 这些内部子控件不归我们排，跳过去，让它们继续继承已经乘过一次的父字体。
        if (c is UpDownBase) return;

        // 自绘控件的固定图元（14px 勾选框、3px 箭头、20px 文字缩进）不在 Bounds 里，
        // 不通知它们就只剩文字在放大，框和箭头还是 100% 的大小。
        if (c is IUiScaledControl glyphs) glyphs.UiScale = scale;

        // 下面这些"逻辑尺寸"不在 Bounds 里，不跟着乘就会在高 DPI 下露馅：
        // 下拉列表比输入框还窄（长宠物名被截）、提示标签按未放大的宽度提前折行。
        if (c is ComboBox combo)
        {
            // ComboBox 的高度由字体 PreferredHeight 决定；缩放后不重设就会停在 100% 的高度，
            // 50%/75% 时会盖住下一行控件（亲密培养 购买勾选）。
            combo.Height = combo.PreferredHeight;
        }
        if (c is ComboBox combo2 && original.DropDownWidth > 0)
            combo2.DropDownWidth = (int)Math.Round(original.DropDownWidth * scale);
        if (c is Label label && label.MaximumSize.Width > 0)
        {
            var max = original.Maximum;
            label.MaximumSize = new Size(
                (int)Math.Round(max.Width * scale),
                max.Height > 0 ? (int)Math.Round(max.Height * scale) : 0);
        }

        foreach (Control child in c.Controls) Scale(child, scale, originals);
    }
}
