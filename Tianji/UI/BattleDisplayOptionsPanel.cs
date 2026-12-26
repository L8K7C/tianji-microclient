using System.Drawing;
using System.Windows.Forms;
using Tianji.Core;
using Tianji.Core.Behavior;

namespace Tianji.UI;

/// <summary>四个直接可见的分类；行高按实际字体测量，分类内部滚动，不撑高主窗。</summary>
internal sealed class BattleDisplayOptionsPanel : UserControl
{
    private readonly AppConfig _config;
    private readonly Action _changed;
    private readonly Panel _options = new ClientGlassPanel() { AutoScroll = true, TabIndex = 4 };
    private readonly List<CategoryTab> _tabs = new();
    private readonly List<TjCheck> _checks = new();
    private readonly ToolTip _tips = ClientToolTips.Attach(new());
    private readonly Font _baseFont;
    private Font? _scaledFont;
    private BattleDisplayCategory _category = BattleDisplayCategory.Counters;
    private float _scale = 1f;
    private bool _binding, _placing;

    internal BattleDisplayOptionsPanel(AppConfig config, Action changed, Font font)
    {
        _config = config; _changed = changed;
        _baseFont = (Font)font.Clone(); Font = _baseFont;
        AutoScaleMode = AutoScaleMode.None;
        AutoScroll = true;
        BackColor = TjTheme.Pane;
        _options.BackColor = BackColor;
        Controls.Add(_options);
        foreach (var category in BattleDisplayOptions.Categories)
        {
            var tab = new CategoryTab { Text = BattleDisplayOptions.CategoryName(category), Font = Font,
                Checked = category == _category, Tag = category, TabIndex = _tabs.Count };
            tab.CheckedChanged += (_, _) =>
            {
                if (!tab.Checked || _category == category) return;
                _category = category;
                BuildOptions();
            };
            _tips.SetToolTip(tab, category == BattleDisplayCategory.Bloodline
                ? "本宠自身资源与血脉记录；施加给目标的印记在天机计数。" : tab.Text);
            _tabs.Add(tab); Controls.Add(tab);
        }
        SizeChanged += (_, _) => Arrange();
        VisibleChanged += (_, _) => { if (Visible) Arrange(); };
        _options.SizeChanged += (_, _) => Arrange();
        Size = new Size(446, 108);
        BuildOptions();
    }

    internal void SetUiScale(float scale)
    {
        scale = UiScaling.ControlScale(scale);
        Font? old = null;
        if (_scaledFont is null || Math.Abs(scale - _scale) > .001f)
        {
            old = _scaledFont;
            // UiFont返回Pixel字体。必须保留单位，否则会把像素重新当成磅，额外放大4/3。
            _scaledFont = new Font(_baseFont.FontFamily, _baseFont.Size * scale, _baseFont.Style, _baseFont.Unit);
        }
        _scale = scale;
        Font = _scaledFont; _options.Font = Font;
        foreach (var tab in _tabs) { tab.Font = Font; tab.UiScale = scale; }
        foreach (var check in _checks) { check.Font = Font; check.UiScale = scale; }
        old?.Dispose();
        Arrange();
    }

    private void BuildOptions()
    {
        _binding = true;
        _options.SuspendLayout();
        try
        {
            foreach (var check in _checks) { _tips.SetToolTip(check, null); check.Dispose(); }
            _checks.Clear();
            _options.AutoScrollPosition = Point.Empty;
            foreach (var option in BattleDisplayOptions.Filter(_category, null))
            {
                var check = new TjCheck { Text = option.Name, Tag = option, Font = Font, UiScale = _scale,
                    Checked = BattleMarkVisibilityPolicy.EffectiveRead(_config, option), TabIndex = _checks.Count };
                check.CheckedChanged += (_, _) =>
                {
                    if (_binding) return;
                    bool enabled = check.Checked;
                    var groups = enabled ? BattleMarkVisibilityPolicy.RevealGroups(option, _config.MarkGroupVisibility) : null;
                    option.Write(_config, enabled);
                    if (groups is not null) _config.MarkGroupVisibility = groups;
                    RefreshChecks(); // 解除组隐藏后，同组其它成员按各自原偏好同步，不触发写回。
                    _config.Save(); _changed();
                };
                check.Enter += (_, _) => _options.ScrollControlIntoView(check);
                _tips.SetToolTip(check, option.Name + "\n" + option.Tip);
                _checks.Add(check); _options.Controls.Add(check);
            }
        }
        finally { _options.ResumeLayout(false); _binding = false; }
        Arrange();
    }

    internal void RefreshChecks()
    {
        _binding = true;
        try { foreach (var check in _checks) if (check.Tag is BattleDisplayOption option) check.Checked = BattleMarkVisibilityPolicy.EffectiveRead(_config, option); }
        finally { _binding = false; }
    }

    private int S(int value) => Math.Max(1, (int)Math.Round(value * _scale));
    private Size Measure(string text) => TextRenderer.MeasureText(text, Font, Size.Empty,
        TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);

    private void Arrange()
    {
        if (_placing || _tabs.Count == 0 || ClientSize.Width <= 0) return;
        _placing = true;
        var scrollPosition = new Point(-_options.AutoScrollPosition.X, -_options.AutoScrollPosition.Y);
        SuspendLayout(); _options.SuspendLayout();
        try
        {
            int width = ClientSize.Width;
            int line = Measure(BattleDisplayOptions.CategoryName(BattleDisplayCategory.OriginalIcons) + "Ag").Height;
            int tabHeight = Math.Max(S(24), line + S(6));
            int tabColumns = _tabs.Max(tab => Measure(tab.Text).Width) + S(6) <= width / 4 ? 4 : 2;
            int tabRows = (_tabs.Count + tabColumns - 1) / tabColumns;
            int tabTop = AutoScrollPosition.Y;
            for (int i = 0; i < _tabs.Count; i++)
            {
                int x = i % tabColumns * width / tabColumns;
                int right = (i % tabColumns + 1) * width / tabColumns;
                _tabs[i].SetBounds(x, tabTop + i / tabColumns * tabHeight, right - x, tabHeight);
            }
            int rowHeight = Math.Max(S(22), line + S(6));
            int top = tabRows * tabHeight + S(4);
            int bodyHeight = Math.Max(rowHeight + S(2), ClientSize.Height - top);
            // 极端自定义大字体至少保留一整行；只滚动此控件，不扩大对战助手或其他页面。
            AutoScrollMinSize = new Size(0, top + bodyHeight);
            _options.SetBounds(0, tabTop + top, width, bodyHeight);
            // 滚动条出现后ClientSize已扣过条宽；按控件外宽只预留一次，避免重复排版不断减列。
            int available = Math.Max(1, _options.Width - SystemInformation.VerticalScrollBarWidth - S(2));
            int longest = _checks.Count == 0 ? 0 : _checks.Max(check => Measure(check.Text).Width);
            int desired = Math.Max(S(92), longest + S(28));
            int columns = Math.Clamp(available / Math.Max(1, desired), 1, 6);
            var ordered = _checks;
            if (_category == BattleDisplayCategory.Broadcast)
            {
                columns = columns >= 4 ? 4 : columns >= 2 ? 2 : 1;
                if (columns < 4 && _checks.Find(c => c.Tag is BattleDisplayOption { Id: "my_report_summary" }) is { } summary)
                {
                    // 对方摘要排在最后；缩窄时把我方摘要排在它正上方。
                    ordered = new List<TjCheck>(_checks);
                    ordered.Remove(summary);
                    ordered.Insert(ordered.Count - columns, summary);
                }
            }
            int pitch = rowHeight + S(2);
            _options.AutoScrollPosition = Point.Empty;
            for (int i = 0; i < ordered.Count; i++)
            {
                int x = i % columns * available / columns;
                int right = (i % columns + 1) * available / columns;
                ordered[i].TabIndex = i;
                ordered[i].SetBounds(x, i / columns * pitch, right - x, rowHeight);
            }
            _options.AutoScrollMinSize = new Size(0, ((_checks.Count + columns - 1) / columns) * pitch);
        }
        finally
        {
            // AutoScrollMinSize在SuspendLayout期间只挂起布局；必须执行布局才会创建/刷新原生滚动条。
            // 先按原点排完控件，再恢复当前位置。仅切分类时由BuildOptions主动回到顶部。
            _options.ResumeLayout(true);
            _options.AutoScrollPosition = scrollPosition;
            ResumeLayout(true);
            _placing = false;
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _tips.Dispose(); _scaledFont?.Dispose(); _baseFont.Dispose(); }
        base.Dispose(disposing);
    }

    private sealed class CategoryTab : RadioButton
    {
        internal float UiScale = 1f;
        internal CategoryTab()
        {
            AutoSize = false; AutoCheck = true; Cursor = Cursors.Hand;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(TjTheme.AF(Parent?.BackColor ?? Color.White));
            var area = new Rectangle(0, 0, Width, Math.Max(1, Height - (int)Math.Round(3 * UiScale)));
            if (LiquidGlassTheme.Active) LiquidGlassTheme.Material(e.Graphics, area,
                Checked ? LiquidGlassTheme.Selected : LiquidGlassTheme.Panel, TjTheme.BoxRadius);
            TextRenderer.DrawText(e.Graphics, Text, Font, area,
                TjTheme.AT(Checked ? Color.FromArgb(0x0A, 0x84, 0xFF) : Color.FromArgb(0x44, 0x44, 0x44)),
                TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            if (Checked)
            {
                using var pen = new Pen(Color.FromArgb(0x0A, 0x84, 0xFF), Math.Max(1, 2 * UiScale));
                e.Graphics.DrawLine(pen, 4, Height - 2, Width - 4, Height - 2);
            }
            if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(e.Graphics, area);
        }
    }
}
