using System.Runtime.CompilerServices;

namespace Tianji.UI;

/// <summary>保留原ToolTip组件、延迟和文字，仅为普通自有提示接绘制；无需额外计时器。</summary>
internal static class ClientToolTips
{
    private sealed class State
    {
        public bool OwnerDraw, Animate, Fade, Disposed;
    }
    private static readonly ConditionalWeakTable<ToolTip, State> States = new();
    private static readonly List<WeakReference<ToolTip>> Tips = new();
    public static ToolTip Attach(ToolTip tip)
    {
        if (States.TryGetValue(tip, out _) || tip.OwnerDraw) return tip;
        if (Tips.Count >= 32) Tips.RemoveAll(w => !w.TryGetTarget(out var alive)
            || !States.TryGetValue(alive, out var saved) || saved.Disposed);
        var state = new State { OwnerDraw = tip.OwnerDraw, Animate = tip.UseAnimation, Fade = tip.UseFading };
        States.Add(tip, state); Tips.Add(new(tip));
        tip.Disposed += (_, _) => state.Disposed = true;
        tip.Popup += (_, e) =>
        {
            if (LiquidGlassTheme.Active && !tip.IsBalloon && tip.ToolTipTitle.Length == 0 && tip.ToolTipIcon == ToolTipIcon.None)
                e.ToolTipSize = new Size(e.ToolTipSize.Width + 10, e.ToolTipSize.Height + 6);
        };
        tip.Draw += (_, e) =>
        {
            if (!LiquidGlassTheme.Active || tip.ToolTipTitle.Length > 0 || tip.ToolTipIcon != ToolTipIcon.None)
            { e.DrawBackground(); e.DrawBorder(); e.DrawText(); return; }
            using (var background = new SolidBrush(LiquidGlassTheme.Card)) e.Graphics.FillRectangle(background, e.Bounds);
            LiquidGlassTheme.Material(e.Graphics, e.Bounds, LiquidGlassTheme.Card, LiquidGlassTheme.Radius);
            TextRenderer.DrawText(e.Graphics, e.ToolTipText, e.Font, Rectangle.Inflate(e.Bounds, -5, -3),
                TjTheme.AT(tip.ForeColor), TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.WordBreak);
        };
        Apply(tip, state);
        return tip;
    }
    private static void Apply(ToolTip tip, State state)
    {
        tip.OwnerDraw = LiquidGlassTheme.Active ? !tip.IsBalloon && tip.ToolTipTitle.Length == 0 && tip.ToolTipIcon == ToolTipIcon.None : state.OwnerDraw;
        tip.UseAnimation = state.Animate && (!LiquidGlassTheme.Active || LiquidGlassTheme.MotionMs > 0);
        tip.UseFading = state.Fade && (!LiquidGlassTheme.Active || LiquidGlassTheme.MotionMs > 0);
    }
    public static void RefreshAll()
    {
        for (int i = Tips.Count - 1; i >= 0; i--)
        {
            if (!Tips[i].TryGetTarget(out var tip) || !States.TryGetValue(tip, out var state) || state.Disposed)
            { Tips.RemoveAt(i); continue; }
            Apply(tip, state);
        }
    }
}
