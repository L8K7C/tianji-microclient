using System.Drawing;

namespace Tianji.Core.Behavior;

/// <summary>默认紧凑卡片；可见图标放不下时才扩展，最多三排十五格。</summary>
public static class CardBadgeLayout
{
    public const int Columns = 7, LowerColumns = 4, Rows = 3, Capacity = Columns + (Rows - 1) * LowerColumns;
    public const int IconSize = 18, PitchX = 18, PitchY = 19;
    public const int CompactIconSize = 16, CompactPitchY = 17, CompactCapacity = LowerColumns * 2;
    public const int DefaultExtraHeight = 0, TwoRowExtraHeight = 17, FullExtraHeight = 28;
    public const int SkillTop = 18, SkillPitch = 19, SkillRowHeight = 17;
    public const int EquipmentSize = 24, EquipmentGap = 2, EquipmentCount = 3, EquipmentColumns = 3;

    public static int ExtraHeight(int count, int cardWidth = 156, bool fixedExpanded = false) => fixedExpanded ? FullExtraHeight : count <= CompactCapacity ? 0
        : count <= Columns + LowerColumns ? TwoRowExtraHeight : FullExtraHeight;

    /// <summary>超过十五个时，第十五格用于 +N；其余名称和数值挂在该格的提示中。</summary>
    public static int DirectCount(int count) => Math.Clamp(count, 0, count > Capacity ? Capacity - 1 : Capacity);
    public static int HiddenCount(int count) => Math.Max(0, count - DirectCount(count));

    /// <summary>字号不变，仅统一四行技能 / PP 的行距，并用于同步提示命中区。</summary>
    public static Rectangle SkillRow(Rectangle card, Rectangle original, int row)
    {
        if ((uint)row >= 4) throw new ArgumentOutOfRangeException(nameof(row));
        return new(original.X, card.Y + SkillTop + row * SkillPitch, original.Width, SkillRowHeight);
    }

    /// <summary>三件24px装备在右下横向并排，保留固定顺序及统一底边。</summary>
    public static Rectangle EquipmentSlot(Rectangle card, Rectangle original, int column)
    {
        if ((uint)column >= EquipmentCount) throw new ArgumentOutOfRangeException(nameof(column));
        int width = EquipmentColumns * EquipmentSize + (EquipmentColumns - 1) * EquipmentGap;
        return new(card.Right - 3 - width + column * (EquipmentSize + EquipmentGap),
            card.Bottom - 4 - EquipmentSize,
            EquipmentSize, EquipmentSize);
    }

    /// <param name="card">已经包含按可见标记数量扩展高度的卡片矩形。</param>
    public static Rectangle Slot(Rectangle card, int index, int visibleCount = 0)
    {
        if ((uint)index >= Capacity) throw new ArgumentOutOfRangeException(nameof(index));
        if(card.Height < 128 + TwoRowExtraHeight)
        {
            if (visibleCount > LowerColumns)
            {
                if (index >= CompactCapacity) throw new ArgumentOutOfRangeException(nameof(index));
                return new(card.X + 2 + index % LowerColumns * PitchX,
                    card.Bottom - 2 - CompactIconSize - CompactPitchY + index / LowerColumns * CompactPitchY,
                    CompactIconSize, CompactIconSize);
            }
            if(index>=LowerColumns)throw new ArgumentOutOfRangeException(nameof(index),"紧凑卡片只容纳四个标记");
            return new(card.X+2+index*PitchX,card.Bottom-IconSize-2,IconSize,IconSize);
        }
        if(card.Height < 128 + FullExtraHeight)
        {
            if(index>=Columns+LowerColumns)throw new ArgumentOutOfRangeException(nameof(index),"两排卡片只容纳十一个标记");
            return index<Columns?new(card.X+2+index*PitchX,card.Y+98,IconSize,IconSize)
                :new(card.X+2+(index-Columns)*PitchX,card.Bottom-IconSize-2,IconSize,IconSize);
        }
        // 头像下方首排七格，下两排各四格靠左，给右下整排装备让位；十五格与优先顺序不变。
        int row = index < Columns ? 0 : 1 + (index - Columns) / LowerColumns;
        int column = index < Columns ? index : (index - Columns) % LowerColumns;
        return new(card.X + 2 + column * PitchX,
            card.Bottom - (Rows - 1) * PitchY - IconSize - 2 + row * PitchY, IconSize, IconSize);
    }

    /// <summary>斩业图案只占左半，右半是独立数牌；不扩大17px槽或挤相邻标记。</summary>
    public static Rectangle ZhanYeCountSlot(Rectangle slot)
    {
        int width = Math.Max(1, (int)Math.Round(slot.Width * 7f / 17f));
        int height = Math.Max(1, (int)Math.Round(slot.Height * 14f / 17f));
        return new(slot.Right - width, slot.Bottom - height, width, height);
    }
}
