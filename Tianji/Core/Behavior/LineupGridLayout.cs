using System.Drawing;

namespace Tianji.Core.Behavior;

/// <summary>点兵沿用计数助手的原尺寸卡片；直播嵌入时按可用宽度换列，不拉伸卡面。</summary>
internal readonly record struct LineupGridLayout(int Width, int Columns, int ExtraHeight)
{
    internal const int CardWidth = 156, CardHeight = 128, Gap = 4, HeaderHeight = 22;
    private const int CardCount = 6, StandaloneMargin = 12, EmbeddedMargin = 2;
    internal int Rows => (CardCount + Columns - 1) / Columns;
    internal int Height => HeaderHeight + (CardHeight + ExtraHeight) * Rows + Gap * (Rows + 1);

    internal static LineupGridLayout Standalone(int extraHeight) =>
        new(CardWidth * 2 + Gap + StandaloneMargin * 2, 2, Math.Max(0, extraHeight));

    internal static LineupGridLayout Embedded(int pixelWidth, float scale, int extraHeight)
    {
        // 向下取整，保证缩放后的内容不超过宿主；窄到一张卡都放不下时由宿主滚动。
        int width = Math.Max(CardWidth + EmbeddedMargin * 2, (int)Math.Floor(pixelWidth / scale));
        int columns = Math.Clamp((width - EmbeddedMargin * 2 + Gap) / (CardWidth + Gap), 1, CardCount);
        return new(width, columns, Math.Max(0, extraHeight));
    }

    internal Size ScaledSize(float scale) => new((int)Math.Round(Width * scale), (int)Math.Round(Height * scale));

    internal Rectangle Cell(int index)
    {
        index = Math.Clamp(index, 0, CardCount - 1);
        int row = index / Columns, column = index % Columns;
        int margin = (Width - (Columns * CardWidth + (Columns - 1) * Gap)) / 2;
        return new(margin + column * (CardWidth + Gap),
            HeaderHeight + Gap + row * (CardHeight + ExtraHeight + Gap), CardWidth, CardHeight + ExtraHeight);
    }
}
