using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using Tianji.Core.Combat;
using Tianji.Core.Behavior;

namespace Tianji.UI;

/// <summary>
/// 标记图标的统一画法：原色图标、右下角层数、缺图退单字。
/// 本阵点兵与计数助手共用，保证两边看起来是同一套标记。
/// </summary>
internal static class BadgePaint
{
    private static readonly Color Fallback = Color.FromArgb(0x8A, 0x4B, 0x08);
    private static readonly Point[] CentralCountOffsets = { new(-1, 0), new(1, 0), new(0, -1), new(0, 1), Point.Empty };

    public static string TipOf(BadgeVm badge) => badge.Key is HealingDisplay.RateDown or HealingDisplay.RateUp or HealingBlockMechanics.Icon
        ? CompactMarkText.ConfirmedTooltip(badge.Tip) : CompactMarkText.ForBadgeTip(badge.Key,
        !string.IsNullOrEmpty(badge.Tip) ? badge.Tip : badge.Text, badge.Count, badge.Summary);

    public static void Draw(Graphics g, Rectangle slot, BadgeVm badge, Image? icon)
    {
        if (!badge.ShowIcon) return;
        if (icon is not null)
            ImagePaint.Draw(g, icon, slot);
        else
        {
            var back = badge.Back.A > 0 ? badge.Back : LiquidGlassTheme.Active ? LiquidGlassTheme.Accent : Fallback;
            if (LiquidGlassTheme.Active) LiquidGlassTheme.SemanticPill(g, slot, back);
            else TjTheme.Fill(g, back, slot);
            string tip = TipOf(badge);
            var fallback = MarkIcons.FallbackText(tip.Length > 0 ? tip : "标记");
            if (TjTheme.TransformText || TjTheme.GdiPlus || WindowPrintContext.Active)
                TjTheme.TextTransformed(g, fallback, TjTheme.UiSmall, slot, Color.White, centerX: true);
            else
                TextRenderer.DrawText(g, fallback, TjTheme.UiSmall, slot, Color.White,
                    TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine
                    | TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter
                    | TextFormatFlags.PreserveGraphicsClipping);
        }

        if (!string.IsNullOrEmpty(badge.Count))
        {
            var countSlot = slot;
            if (badge.Key == "zhanye")
            {
                countSlot = CardBadgeLayout.ZhanYeCountSlot(slot);
                if (LiquidGlassTheme.Active) LiquidGlassTheme.SemanticPill(g, countSlot, LiquidGlassTheme.Accent, 2);
                else TjTheme.RoundFill(g, Color.FromArgb(0x24, 0x31, 0x40), countSlot, 2);
            }
            DrawCount(g, countSlot, badge.Count!, badge.CountColor ?? Color.White, tight: badge.Key == "zhanye");
        }
    }

    /// <summary>放不下时的 +N 槽位：浅灰底 + 1px 边，避免和卡片底色混在一起。</summary>
    public static void DrawOverflow(Graphics g, Rectangle slot, int count)
    {
        var face = Color.FromArgb(0xE9, 0xE9, 0xE9);
        var edge = Color.FromArgb(0xBF, 0xBF, 0xBF);
        if (LiquidGlassTheme.Active)
        {
            LiquidGlassTheme.Material(g, slot, LiquidGlassTheme.Selected, 4);
            TjTheme.TextFit(g, "+" + count, slot, LiquidGlassTheme.Text, centerX: true);
            return;
        }
        TjTheme.Fill(g, face, slot);
        TjTheme.Fill(g, edge, slot.X, slot.Y, slot.Width, 1);
        TjTheme.Fill(g, edge, slot.X, slot.Bottom - 1, slot.Width, 1);
        TjTheme.Fill(g, edge, slot.X, slot.Y, 1, slot.Height);
        TjTheme.Fill(g, edge, slot.Right - 1, slot.Y, 1, slot.Height);
        TjTheme.TextFit(g, "+" + count, slot, Color.FromArgb(0x44, 0x44, 0x44), centerX: true);
    }

    /// <summary>
    /// 右下角层数与描边跟随主窗缩放和浮窗平移。
    /// </summary>
    internal static void DrawCount(Graphics g, Rectangle slot, string text, Color color, bool tight = false)
    {
        var font = TjTheme.BadgeCount;
        using var format = StringFormat.GenericTypographic;
        var size = g.MeasureString(text, font, PointF.Empty, format);
        if (size.IsEmpty) return;

        // 多位数和分数按可用宽高缩小，给符号和描边留出像素。
        float inset = tight ? 0f : 2f;
        float scale = Math.Min(1f, Math.Min((slot.Width - inset) / size.Width, (slot.Height - inset) / size.Height));
        using var outline = new SolidBrush(Color.FromArgb(0xEE, 0x10, 0x12, 0x16));
        using var ink = new SolidBrush(color);
        var state = g.Save();
        try
        {
            g.SetClip(slot, CombineMode.Intersect);
            g.TranslateTransform(tight ? slot.Left + (slot.Width - size.Width * scale) / 2f : slot.Right - 1 - size.Width * scale,
                tight ? slot.Top + (slot.Height - size.Height * scale) / 2f : slot.Bottom - size.Height * scale);
            g.ScaleTransform(scale, scale);
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            if (tight) g.DrawString(text, font, ink, PointF.Empty, format);
            else foreach (var offset in CentralCountOffsets)
                g.DrawString(text, font, offset.IsEmpty ? ink : outline, new PointF(offset.X, offset.Y), format);
        }
        finally { g.Restore(state); }
    }
}
