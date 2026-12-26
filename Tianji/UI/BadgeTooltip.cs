using Tianji.Core.Combat;

namespace Tianji.UI;

/// <summary>计数助手和本阵点兵共用的悬停提示。浮层透传鼠标，避免提示抢走悬停命中。</summary>
internal sealed class BadgeTooltip : IDisposable
{
    private readonly System.Windows.Forms.Timer _delay = new() { Interval = 180 };
    private Control? _host;
    private string? _text;
    private float _scale;
    private Rectangle _workingArea;
    private TipWindow? _window;

    public Control? TrackedHost => _host;

    public BadgeTooltip() => _delay.Tick += (_, _) =>
    {
        _delay.Stop();
        ShowTip();
    };

    public void Track(Control host, string? text, float scale)
    {
        if (string.IsNullOrEmpty(text))
        {
            Hide(host);
            return;
        }
        if (ReferenceEquals(_host, host) && _text == text && _scale == scale &&
            (_window is not { Visible: true } || _workingArea.Contains(Cursor.Position))) return;
        if (!ReferenceEquals(_host, host)) _window?.Hide();
        _host = host;
        _text = text;
        _scale = scale;
        if (_window is { Visible: true }) ShowTip();
        else
        {
            _delay.Stop();
            _delay.Start();
        }
    }

    private void ShowTip()
    {
        var pointer = Cursor.Position;
        if (_host is not { IsDisposed: false, Visible: true } host || _text is null) return;
        if (!host.RectangleToScreen(host.ClientRectangle).Contains(pointer) || host.FindForm() is not { Visible: true } owner)
        {
            Hide(host);
            return;
        }
        if (_window is null || _window.IsDisposed)
        {
            var tip = _window = new TipWindow();
            tip.DpiChanged += (_, _) => tip.BeginInvoke(new Action(() =>
            {
                if (!tip.IsDisposed && tip.Visible) ShowTip();
            }));
        }
        _workingArea = Screen.FromPoint(pointer).WorkingArea;
        _window.SetText(_text, _workingArea.Size, _scale);
        _window.Location = Place(_workingArea, pointer, _window.Size);
        if (!_window.Visible) _window.Show(owner);
    }

    private static Point Place(Rectangle area, Point pointer, Size popup)
    {
        const int gap = 12;
        int x = Math.Clamp(pointer.X + gap, area.Left, area.Right - popup.Width);
        int y = pointer.Y + 20;
        if (y + popup.Height > area.Bottom) y = pointer.Y - popup.Height - gap;
        if (y < area.Top)
        {
            y = Math.Clamp(pointer.Y, area.Top, area.Bottom - popup.Height);
            if (pointer.X + gap + popup.Width <= area.Right) x = pointer.X + gap;
            else if (pointer.X - gap - popup.Width >= area.Left) x = pointer.X - gap - popup.Width;
        }
        return new Point(x, Math.Clamp(y, area.Top, area.Bottom - popup.Height));
    }

    public void Hide(Control host)
    {
        if (!ReferenceEquals(_host, host)) return;
        _delay.Stop();
        _window?.Hide();
        _host = null;
        _text = null;
    }

    public void Dispose()
    {
        _delay.Dispose();
        _window?.Dispose();
    }

    private sealed class TipWindow : ClientSurfaceForm
    {
        private Font _bodyFont = TjTheme.FitFont(12);
        private string _content = "";
        private CharacterRange[] _highlights = Array.Empty<CharacterRange>();
        private CharacterRange[] _strikeNames = Array.Empty<CharacterRange>();

        public TipWindow()
        {
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            BackColor = SystemColors.Info;
            ForeColor = SystemColors.InfoText;
            DoubleBuffered = true;
            Opacity = 0.998; // 分层窗口与 WS_EX_TRANSPARENT 配合，让鼠标继续命中下方技能。
        }

        protected override bool ShowWithoutActivation => true;
        protected override CreateParams CreateParams
        {
            get
            {
                var p = base.CreateParams;
                p.ExStyle |= 0x20 | 0x08000000; // WS_EX_TRANSPARENT | WS_EX_NOACTIVATE
                return p;
            }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x84) // WM_NCHITTEST
            {
                m.Result = new IntPtr(-1); // HTTRANSPARENT
                return;
            }
            base.WndProc(ref m);
        }

        public void SetText(string text, Size available, float scale)
        {
            var prepared = MarkTipStyle.Prepare(text);
            _content = prepared.CleanText;
            _highlights = SkillTraits.TipControlHighlights(_content).Select(span => new CharacterRange(span.Start, span.Length)).ToArray();
            _strikeNames = prepared.StrikeRanges;
            // 卡片已经算过系统 DPI 和整窗比例。测量与绘制都使用同一份像素字体和原文。
            _bodyFont = TjTheme.FitFont(Math.Clamp(12f * scale, 10f, 18f));
            using var graphics = CreateGraphics();
            graphics.PageUnit = GraphicsUnit.Pixel;
            using var format = StringFormat.GenericDefault;
            int maxWidth = Math.Max(1, available.Width - 16);
            int maxHeight = Math.Max(1, available.Height - 12);
            int preferred = Math.Min(maxWidth, (int)Math.Ceiling(_bodyFont.Size * 25));
            int width = Math.Clamp((int)Math.Ceiling(graphics.MeasureString(_content, _bodyFont, preferred, format).Width) + 1, 1, preferred);
            int HeightAt(int w) => (int)Math.Ceiling(graphics.MeasureString(_content, _bodyFont, w, format).Height) + 1;
            int height = HeightAt(width);
            if (height > maxHeight)
            {
                width = maxWidth;
                height = HeightAt(width);
                while (height > maxHeight && _bodyFont.Size > 9)
                {
                    _bodyFont = TjTheme.FitFont(_bodyFont.Size - 0.5f);
                    height = HeightAt(width);
                }
            }
            ClientSize = new Size(Math.Min(available.Width, width + 16), Math.Min(available.Height, height + 12));
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var graphics = e.Graphics;
            graphics.PageUnit = GraphicsUnit.Pixel;
            if (LiquidGlassTheme.Active)
                LiquidGlassTheme.Material(graphics, ClientRectangle, LiquidGlassTheme.Card, LiquidGlassTheme.Radius);
            else ControlPaint.DrawBorder(graphics, ClientRectangle, SystemColors.ControlDark, ButtonBorderStyle.Solid);
            var bounds = Rectangle.Inflate(ClientRectangle, -8, -6);
            if (bounds.Width <= 0 || bounds.Height <= 0) return;
            if (_strikeNames.Length > 0 || _highlights.Length > 0)
            {
                MarkTipStyle.Draw(graphics, _content, _bodyFont, ForeColor, bounds, _strikeNames, _highlights);
                return;
            }
            using var format = StringFormat.GenericDefault;
            using var ink = new SolidBrush(ForeColor);
            graphics.DrawString(_content, _bodyFont, ink, bounds, format);
        }
    }
}
