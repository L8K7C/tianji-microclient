using System.Drawing;
using System.Drawing.Drawing2D;
using System.Text;

namespace Tianji.UI;

/// <summary>由厄影队友名单中的内部阵亡后缀生成显示文本和名字样式，不修改真实状态。</summary>
internal static class MarkTipStyle
{
    private const string AllyPrefix = "厄影队友：";
    private const string DeadSuffix = "（已阵亡）";

    internal readonly record struct PreparedText(string CleanText, CharacterRange[] StrikeRanges);

    internal static PreparedText Prepare(string raw)
    {
        var (clean, strikes) = Tianji.Core.Behavior.MarkTipParser.Parse(raw);
        if (strikes.Length == 0) return new PreparedText(clean, Array.Empty<CharacterRange>());
        var ranges = new CharacterRange[strikes.Length];
        for (int i = 0; i < strikes.Length; i++) ranges[i] = new CharacterRange(strikes[i].Start, strikes[i].Length);
        return new PreparedText(clean, ranges);
    }

    /// <summary>所有字体按相同显示文本/折行位置绘制；删除线仅裁剪到名字。</summary>
    internal static void Draw(Graphics graphics, string text, Font font, Color ink, RectangleF bounds,
        CharacterRange[] strikeNames, CharacterRange[]? redHighlights = null)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0) return;
        using var format = StringFormat.GenericDefault;
        using var strikes = MeasureRanges(graphics, text, font, bounds, format, strikeNames);
        using var red = MeasureRanges(graphics, text, font, bounds, format,
            redHighlights ?? Array.Empty<CharacterRange>());
        using var normal = new Region(bounds);
        normal.Exclude(red);
        normal.Exclude(strikes);
        using var normalStrike = strikes.Clone();
        normalStrike.Exclude(red);
        using var redPlain = red.Clone();
        redPlain.Exclude(strikes);
        using var redStrike = red.Clone();
        redStrike.Intersect(strikes);
        using var strikeFont = new Font(font, font.Style | FontStyle.Strikeout);
        using var normalInk = new SolidBrush(ink);
        using var redInk = new SolidBrush(Color.FromArgb(0xC5, 0x16, 0x20));
        Paint(normal, font, normalInk);
        Paint(normalStrike, strikeFont, normalInk);
        Paint(redPlain, font, redInk, bold: true);
        Paint(redStrike, strikeFont, redInk, bold: true);

        void Paint(Region clip, Font face, Brush brush, bool bold = false)
        {
            var state = graphics.Save();
            graphics.SetClip(clip, CombineMode.Intersect);
            graphics.DrawString(text, face, brush, bounds, format);
            if (bold)
                graphics.DrawString(text, face, brush,
                    new RectangleF(bounds.X + 0.8f, bounds.Y, bounds.Width, bounds.Height), format);
            graphics.Restore(state);
        }
    }

    private static Region MeasureRanges(Graphics graphics, string text, Font font, RectangleF bounds,
        StringFormat format, CharacterRange[] ranges)
    {
        var result = new Region();
        result.MakeEmpty();
        foreach (var batch in ranges.Chunk(32))
        {
            format.SetMeasurableCharacterRanges(batch);
            foreach (var measured in graphics.MeasureCharacterRanges(text, font, bounds, format))
            {
                using (measured) result.Union(measured);
            }
        }
        return result;
    }
}