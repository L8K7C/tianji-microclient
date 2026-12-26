using System.ComponentModel;

namespace Tianji.UI;

/// <summary>每次展开才取当前配色；系统菜单行为、快捷键与选项不变。</summary>
internal sealed class ThemedContextMenuStrip : ContextMenuStrip
{
    private readonly ToolStripRenderer _original;
    private readonly ClientTransition _motion = new();
    private bool _restingTransparency;
    private static readonly ToolStripRenderer Glass = new GlassRenderer();
    public ThemedContextMenuStrip() => _original = Renderer;
    protected override void OnOpening(CancelEventArgs e)
    {
        Renderer = LiquidGlassTheme.Active ? Glass : _original;
        BackColor = LiquidGlassTheme.Active ? LiquidGlassTheme.Card : SystemColors.Menu;
        ForeColor = LiquidGlassTheme.Active ? LiquidGlassTheme.Text : SystemColors.MenuText;
        SetChildren(Items);
        base.OnOpening(e);
    }
    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        if (ClientTransition.Enabled)
        {
            _restingTransparency = AllowTransparency;
            _motion.Begin(this, progress => Opacity = .52 + .48 * progress, RestoreVisuals);
        }
    }
    protected override void OnClosed(ToolStripDropDownClosedEventArgs e)
    {
        if (_motion.Running) _motion.Stop(complete: true);
        base.OnClosed(e);
    }
    private void RestoreVisuals()
    {
        if (AllowTransparency != _restingTransparency) AllowTransparency = _restingTransparency;
    }
    protected override void Dispose(bool disposing)
    {
        if (disposing) _motion.Dispose();
        base.Dispose(disposing);
    }
    private void SetChildren(ToolStripItemCollection items)
    {
        foreach (ToolStripItem item in items)
            if (item is ToolStripDropDownItem dd && dd.HasDropDownItems)
            {
                dd.DropDown.Renderer = Renderer;
                dd.DropDown.BackColor = BackColor; dd.DropDown.ForeColor = ForeColor;
                SetChildren(dd.DropDownItems);
            }
    }
    private sealed class GlassRenderer : ToolStripProfessionalRenderer
    {
        public GlassRenderer() : base(new GlassColors()) { }
        protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
        {
            if (!LiquidGlassTheme.Active) { base.OnRenderToolStripBackground(e); return; }
            LiquidGlassTheme.Material(e.Graphics, e.ToolStrip.ClientRectangle, LiquidGlassTheme.Card, LiquidGlassTheme.Radius);
        }
        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            if (!LiquidGlassTheme.Active) { base.OnRenderMenuItemBackground(e); return; }
            if (e.Item.Selected && e.Item.Enabled)
                LiquidGlassTheme.Material(e.Graphics, new Rectangle(2, 1, Math.Max(1, e.Item.Width - 4), Math.Max(1, e.Item.Height - 2)),
                    LiquidGlassTheme.Selected, 5);
        }
        protected override void OnRenderImageMargin(ToolStripRenderEventArgs e)
        {
            if (!LiquidGlassTheme.Active) base.OnRenderImageMargin(e);
        }
        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
        {
            if (!LiquidGlassTheme.Active) { base.OnRenderToolStripBorder(e); return; }
            TjTheme.RoundEdge(e.Graphics, LiquidGlassTheme.Edge, Rectangle.Inflate(e.ToolStrip.ClientRectangle, -1, -1), LiquidGlassTheme.Radius);
        }
    }
    private sealed class GlassColors : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground => LiquidGlassTheme.Card;
        public override Color ImageMarginGradientBegin => LiquidGlassTheme.Panel;
        public override Color ImageMarginGradientMiddle => LiquidGlassTheme.Panel;
        public override Color ImageMarginGradientEnd => LiquidGlassTheme.Panel;
        public override Color MenuItemSelected => LiquidGlassTheme.Selected;
        public override Color MenuItemBorder => LiquidGlassTheme.Edge;
        public override Color MenuBorder => LiquidGlassTheme.Edge;
        public override Color SeparatorDark => LiquidGlassTheme.Edge;
        public override Color SeparatorLight => LiquidGlassTheme.Card;
        public override Color CheckBackground => LiquidGlassTheme.Selected;
        public override Color CheckSelectedBackground => LiquidGlassTheme.Selected;
        public override Color MenuItemSelectedGradientBegin => LiquidGlassTheme.Selected;
        public override Color MenuItemSelectedGradientEnd => LiquidGlassTheme.Selected;
    }
}
