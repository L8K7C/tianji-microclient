using System.Drawing;
using System.Drawing.Drawing2D;
using Tianji.Core.Behavior;
using Tianji.Core.Combat;

namespace Tianji.UI;

/// <summary>
/// 仅为受抓瞎的技能追加红色后缀：次数型 (n)、回合型 (n回合)。两段一起适配原技能名槽，
/// 绝不借用PP、头像或相邻技能行。未受影响技能由调用处继续走原绘制路径，名字/提示/点击技能ID均不改。
/// </summary>
internal static class SkillBlindPaint
{
    private static readonly Color CountInk = Color.FromArgb(0xCF, 0x30, 0x30);
    private static readonly Font BoldUi = new(TjTheme.Ui, TjTheme.Ui.Style | FontStyle.Bold);
    private static readonly Dictionary<(Font Base, int QuarterPx), Font> Fonts = new();
    private const TextFormatFlags Flags = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix
        | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.Left
        | TextFormatFlags.PreserveGraphicsClipping;
    private static readonly StringFormat Format = new(StringFormat.GenericTypographic)
    {
        Alignment = StringAlignment.Near,
        LineAlignment = StringAlignment.Center,
        FormatFlags = StringFormatFlags.NoWrap | StringFormatFlags.MeasureTrailingSpaces,
    };

    public static void Draw(Graphics g, string name, int remaining, Rectangle rect, Color ink,
        int dx = 0, int dy = 0, bool bold = false, SkillBlindKind kind = SkillBlindKind.Uses)
    {
        var original = bold ? BoldUi : TjTheme.Ui;
        dy += TjTheme.TextDy;
        if (name.Length == 0 || remaining == 0 || rect.Width <= 0 || rect.Height <= 0) return;
        string count = SkillBlindDisplay.Suffix(remaining, kind);
        bool transformed = TjTheme.GdiPlus || TjTheme.TransformText || WindowPrintContext.Active;
        float scale = transformed ? 1f : TjTheme.UiScale;
        // 高差和字体微调仍沿用主题；右边界锁在原技能名槽内，不影响相邻PP列。
        var box = new Rectangle(
            (int)Math.Round((rect.X + dx) * scale), (int)Math.Round((rect.Y + dy) * scale),
            Math.Max(1, (int)Math.Round(Math.Max(1, rect.Width - Math.Max(0, dx)) * scale)),
            Math.Max(1, (int)Math.Round(rect.Height * scale)));
        float basePx = (original.Unit == GraphicsUnit.Pixel ? original.Size : original.SizeInPoints * g.DpiY / 72f) * scale;
        float room = Math.Max(1, box.Width - 1);
        int ticks = Math.Max(1, (int)Math.Floor(basePx * 4f));
        Font nameFont, countFont;
        float nameWidth, countWidth;
        while (true)
        {
            nameFont = FontAt(original, ticks);
            countFont = FontAt(original, Math.Max(1, ticks * 5 / 6));
            nameWidth = Measure(g, name, nameFont, transformed);
            countWidth = Measure(g, count, countFont, transformed);
            if (nameWidth + countWidth <= room || ticks <= 1) break;
            ticks = Math.Max(1, Math.Min(ticks - 1, (int)Math.Floor(ticks * room / (nameWidth + countWidth))));
        }

        if (transformed)
        {
            var saved = g.Save();
            try
            {
                g.SetClip(box, CombineMode.Intersect);
                using var nameBrush = new SolidBrush(TjTheme.AT(ink));
                using var countBrush = new SolidBrush(TjTheme.AT(CountInk));
                g.DrawString(name, nameFont, nameBrush,
                    new RectangleF(box.X, box.Y, nameWidth + 1, box.Height), Format);
                g.DrawString(count, countFont, countBrush,
                    new RectangleF(box.X + nameWidth, box.Y, Math.Max(1, box.Width - nameWidth), box.Height), Format);
            }
            finally { g.Restore(saved); }
            return;
        }

        int namePixels = Math.Min(box.Width, (int)Math.Ceiling(nameWidth));
        TextRenderer.DrawText(g, name, nameFont,
            new Rectangle(box.X, box.Y, namePixels, box.Height), TjTheme.AT(ink), Flags);
        int suffixRoom = box.Width - namePixels;
        if (suffixRoom > 0)
            TextRenderer.DrawText(g, count, countFont,
                new Rectangle(box.X + namePixels, box.Y, suffixRoom, box.Height), TjTheme.AT(CountInk), Flags);
    }

    private static float Measure(Graphics g, string text, Font font, bool transformed) =>
        transformed ? g.MeasureString(text, font, int.MaxValue, Format).Width
            : TextRenderer.MeasureText(text, font, Size.Empty, Flags).Width;

    private static Font FontAt(Font original, int quarterPx)
    {
        var key = (original, quarterPx);
        if (!Fonts.TryGetValue(key, out var font))
            Fonts[key] = font = new Font(original.FontFamily, quarterPx / 4f, original.Style, GraphicsUnit.Pixel);
        return font;
    }
}
