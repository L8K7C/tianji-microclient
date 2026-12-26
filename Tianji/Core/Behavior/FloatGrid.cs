using System.Drawing;

namespace Tianji.Core.Behavior;

/// <summary>
/// 本阵点兵浮窗的几何：2 列 × 3 行、每张卡 184×152。
/// 精力百分比改成独立色牌，精力条/头像/装备各占各的位，不再挤标题行。
/// </summary>
public static class FloatGrid
{
    public const int Columns = 2;
    public const int Rows = 3;
    public const int CardW = 184;
    public const int CardH = 152;
    public const int GapX = 4;
    public const int GapY = 4;
    public const int MarginX = 4;
    public const int HeaderH = 22;
    public const int BottomPad = 4;
    public const int Cards = Columns * Rows;

    public static Size WindowSize => new(
        Columns * CardW + (Columns - 1) * GapX + MarginX * 2,
        HeaderH + Rows * CardH + (Rows - 1) * GapY + BottomPad);

    public static Rectangle Header => new(0, 0, WindowSize.Width, HeaderH);

    /// <summary>index 0 是左上角，按"先填一行"排列（与截图一致）。</summary>
    public static Rectangle Cell(int index)
    {
        if (index < 0) index = 0;
        if (index >= Cards) index = Cards - 1;
        int col = index % Columns;
        int row = index / Columns;
        return new Rectangle(
            MarginX + col * (CardW + GapX),
            HeaderH + row * (CardH + GapY),
            CardW, CardH);
    }
}

/// <summary>卡片内部的固定格位（相对整窗坐标，卡片矩形由 FloatGrid.Cell 给）。</summary>
public static class FloatCard
{
    public const int TitleH = 15;
    public const int SkillTop = 20;
    public const int SkillPitch = 17;
    public const int MarksTop = 112;
    public const int MarksH = 36;

    public static Rectangle Title(Rectangle card, int reservedRight = 0) =>
        new(card.X + 4, card.Y + 2, Math.Max(58, card.Width - 8 - reservedRight), TitleH);

    /// <summary>标题下的浅色带，只铺在标题行。</summary>
    public static Rectangle TitleBand(Rectangle card) => new(card.X + 1, card.Y + 1, card.Width - 2, 17);

    /// <summary>左列：技能名（4 行），PP 紧跟其后，不再贴卡片右缘。</summary>
    public static Rectangle SkillName(Rectangle card, int slot) =>
        new(card.X + 4, card.Y + SkillTop + slot * SkillPitch, 84, 16);

    public static Rectangle SkillPp(Rectangle card, int slot) =>
        new(card.X + 88, card.Y + SkillTop + slot * SkillPitch, 40, 16);

    /// <summary>右列：百分比色牌 → 精力数值 → 头像。</summary>
    public static Rectangle Percent(Rectangle card) => new(card.X + 132, card.Y + SkillTop, 48, 18);

    public static Rectangle HpText(Rectangle card) => new(card.X + 132, card.Y + SkillTop + 20, 48, 18);

    public static Rectangle Icon(Rectangle card) => new(card.X + 148, card.Y + SkillTop + 42, 32, 32);

    /// <summary>左下 3 个装备格：技能区下面、标记分隔线上方。</summary>
    public static Rectangle Equip(Rectangle card, int i) => new(card.X + 4 + i * 24, card.Y + 88, 20, 20);

    /// <summary>最下面整条：异常 / 强化 / 弱化 / 血脉，两行。</summary>
    public static Rectangle Badges(Rectangle card) =>
        new(card.X + 4, card.Y + MarksTop, card.Width - 8, MarksH);

    /// <summary>技能区与标记区之间的分隔线。</summary>
    public static Rectangle MarksRule(Rectangle card) => new(card.X + 4, card.Y + MarksTop - 2, card.Width - 8, 1);
}

public enum PpLevel
{
    Unknown,
    Empty,
    Low,
    Full,
}

/// <summary>PP 文本（"3/6" / "12" / ""）的解析与告警分级，浮窗配色用。</summary>
public static class PpReadout
{
    public static (int Cur, int Max) Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return (0, 0);
        var s = text.Trim();
        int slash = s.IndexOf('/');
        if (slash < 0) return (int.TryParse(s, out var only) ? only : 0, 0);
        int cur = int.TryParse(s.AsSpan(0, slash), out var c) ? c : 0;
        int max = int.TryParse(s.AsSpan(slash + 1), out var m) ? m : 0;
        return (cur, max);
    }

    public static PpLevel Classify(string? text)
    {
        var (cur, max) = Parse(text);
        if (max <= 0) return cur > 0 ? PpLevel.Full : PpLevel.Unknown;
        if (cur <= 0) return PpLevel.Empty;
        if (cur < max) return PpLevel.Low;
        return PpLevel.Full;
    }

    public static string Describe(string? text) => Classify(text) switch
    {
        PpLevel.Empty => "PP 耗尽",
        PpLevel.Low => "PP 偏低",
        PpLevel.Full => "PP 充足",
        _ => "无 PP 数据",
    };
}
