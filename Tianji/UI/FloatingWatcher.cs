using System.Drawing;
using System.Drawing.Drawing2D;
using Tianji.Core.Behavior;

namespace Tianji.UI;

/// <summary>
/// 本阵点兵（原「平行视界」；对战助手 → 快捷）：独立浮窗2×3，直播嵌入按宽度换列。
/// 可拖到任意位置；靠近主窗左右边缘 26px 内自动磁吸，吸住后跟随主窗移动；
/// 与计数助手共用卡片和悬停命中表，主窗最小化时一起隐藏。
/// </summary>
internal sealed class FloatingWatcher : ClientSurfaceForm
{
    private CardVm[]? _cards;
    private string _header = "我方 · 等待战斗";
    private readonly BadgeTooltip _tooltip = new();
    private readonly CardHoldPreview _cardHold;
    private readonly bool _embedded;
    private Rectangle _closeHit;
    private bool _closePressed;

    public event Action? CloseRequested;
    public event Action? DragStarted;
    public Func<bool>? SnapToBroadcast { get; set; }

    // 拖动与磁吸
    private Form? _owner;
    private bool _attached;

    /// <summary>自己会跟着主窗吸附（吸住且没叠放）；否则（拖离主窗 / 叠放中）由主窗按位移量平移（GameForm.FollowSideWindows）。</summary>
    public bool FollowsSelf => !Stacked && _attached;
    private int _side = 1;                 // +1 贴主窗右侧，-1 贴左侧
    private int _offsetY;
    private bool _dragging, _moved;
    private Point _dragStart, _dragOrigin;
    private int _expandedH;

    public FloatingWatcher(bool embedded = false)
    {
        _embedded = embedded;
        if (embedded) TopLevel = false;
        // 独立窗口：有标题栏/任务栏按钮，别的软件盖住后能从任务栏点回来。
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.None;   // 无系统边框：和战斗播报拼成一列时不留双标题栏
        Text = "本阵点兵 · 天机微端";
        ShowInTaskbar = !embedded;
        MaximizeBox = false;
        MinimizeBox = true;
        StartPosition = FormStartPosition.Manual;
        TopMost = false;   // 跟随主窗层级：切到别的软件时允许被盖住
        BackColor = TjTheme.Pane;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
                 | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        // 卡片用「计数助手」原尺寸 156×128（不放大，保证像素一致），2 列 × 3 行
        ClientSize = new Size(BaseW, BaseH);   // 340 宽，和战斗播报同列
        _expandedH = BaseH;
        _cardHold = new CardHoldPreview(index =>
        {
            _stripView.PercentIndex = index;
            Invalidate();
        });
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        if (!_embedded) WinCorners.Small(Handle);   // Win11 窗口小圆角
    }

    private float _scale = 1f;
    private int _embeddedWidth;

    /// <summary>主窗按 DPI 缩放时，浮窗跟着放大（绘制用 ScaleTransform，命中坐标再换回逻辑坐标）。</summary>
    public void SetUiScale(float scale)
    {
        scale = UiScaling.ControlScale(scale);
        if (Math.Abs(scale - _scale) < 0.001f) return;
        _scale = scale;
        ResizeContent();
    }

    /// <summary>只供直播侧栏调用，宽度是扣除垂直滚动条后的可视像素宽度。</summary>
    internal void SetEmbeddedWidth(int width)
    {
        if (!_embedded || _embeddedWidth == width) return;
        _embeddedWidth = width;
        ResizeContent();
    }

    internal Size MeasureEmbedded(int width) =>
        LineupGridLayout.Embedded(width, _scale, _badgeExtraHeight).ScaledSize(_scale);

    private void ResizeContent()
    {
        _tooltip.Hide(this);
        _cardHold.Cancel();
        ClientSize = Grid.ScaledSize(_scale);
        _expandedH = ClientSize.Height;
        Invalidate();
    }

    private Rectangle ScaleRect(Rectangle r) => new(
        (int)Math.Round(r.X * _scale), (int)Math.Round(r.Y * _scale),
        (int)Math.Round(r.Width * _scale), (int)Math.Round(r.Height * _scale));

    private Font ScaledFont(Font f) => new(f.FontFamily, f.Size * _scale, f.Style, f.Unit);

    private Point ToLogical(Point p) => Math.Abs(_scale - 1f) < 0.001f ? p
        : new Point((int)Math.Round(p.X / _scale), (int)Math.Round(p.Y / _scale));

    /// <summary>绑定主窗：贴右侧起步；之后跟手拖动，靠近主窗四边 26px 内自动吸住。</summary>
    public void Attach(Form owner)
    {
        if (ReferenceEquals(_owner, owner)) return;
        DetachOwner();
        _owner = owner;
        owner.Move += OwnerBoundsChanged;
        owner.Resize += OwnerBoundsChanged;
        _attached = true;          // 默认就贴右侧；拖走后松手没靠近就脱开
        _side = 1;
        _offsetY = 34;             // 从主窗标题栏下方开始，别盖住拖动区
        FollowAttached();
    }

    private void OwnerBoundsChanged(object? sender, EventArgs e) => FollowAttached();

    private void DetachOwner()
    {
        if (_owner is null) return;
        _owner.Move -= OwnerBoundsChanged;
        _owner.Resize -= OwnerBoundsChanged;
        _owner = null;
        _attached = false;
    }

    /// <summary>外部（主窗最小化后恢复）重新贴一下。</summary>
    public void Reattach()
    {
        if (_attached) FollowAttached();
    }

    /// <summary>由主窗统一排版（和战斗播报上下叠放）时，自己不再跟随吸附。</summary>
    public bool Stacked { get; set; }

    private void FollowAttached()
    {
        if (Stacked) return;
        if (!_attached || _owner is null || _owner.IsDisposed) return;
        var screen = Screen.FromControl(_owner).WorkingArea;
        int x = _side > 0 ? _owner.Right + 1 : _owner.Left - Width - 1;
        bool overlapsOwner = x < _owner.Right && x + Width > _owner.Left;
        if (x + Width > screen.Right) x = screen.Right - Width;
        if (x < screen.Left) x = screen.Left;
        overlapsOwner |= x < _owner.Right && x + Width > _owner.Left;
        int y = _owner.Top + _offsetY;
        if (overlapsOwner) y = Math.Max(y, _owner.Top + 34);   // 绝不盖主窗标题栏
        y = Math.Max(screen.Top, Math.Min(y, screen.Bottom - Height));
        Location = new Point(x, y);
    }

    private void TrySnap()
    {
        if (_owner is null) return;
        const int gap = 26;
        bool vOverlap = Top < _owner.Bottom && Bottom > _owner.Top;
        if (!vOverlap) { _attached = false; return; }

        int dRight = Math.Abs(Left - (_owner.Right + 1));
        int dLeft = Math.Abs((_owner.Left - Width - 1) - Left);
        if (dRight <= gap && dRight <= dLeft)
        {
            _attached = true; _side = 1;
            _offsetY = Top - _owner.Top;
            FollowAttached();
        }
        else if (dLeft <= gap)
        {
            _attached = true; _side = -1;
            _offsetY = Top - _owner.Top;
            FollowAttached();
        }
        else _attached = false;
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        var point = ToLogical(e.Location);
        _closePressed = !_embedded && _closeHit.Contains(point);
        if (_closePressed) { Capture = true; return; }
        _tooltip.Hide(this);
        if (!_embedded)
        {
            _dragging = true;
            _moved = false;
            _dragStart = PointToScreen(e.Location);
            _dragOrigin = Location;
        }
        Capture = true;
        for (int i = 0; i < 6; i++)
        {
            if (!CellAt(i).Contains(point)) continue;
            _cardHold.Begin(_cards, i);
            break;
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!_dragging || !Capture)
        {
            _tooltip.Track(this, BadgeTipAt(e.Location), _scale);
            return;
        }
        _tooltip.Hide(this);
        if (_cardHold.Visible) return;
        var now = PointToScreen(e.Location);
        int dx = now.X - _dragStart.X;
        int dy = now.Y - _dragStart.Y;
        if (!_moved && Math.Abs(dx) + Math.Abs(dy) <= 3) return;
        _cardHold.Cancel();
        if (!_moved)
        {
            _moved = true;
            _attached = false;
            DragStarted?.Invoke();
        }
        Location = new Point(_dragOrigin.X + dx, _dragOrigin.Y + dy);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        _tooltip.Hide(this);
        base.OnMouseLeave(e);
    }

    /// <summary>把客户区坐标映射回计数助手的卡片坐标，复用本次绘制的命中表。</summary>
    private string? BadgeTipAt(Point p)
    {
        p = ToLogical(p);
        for (int i = 0; i < 6; i++)
        {
            var dst = CellAt(i);
            if (!dst.Contains(p)) continue;
            var src = TjLayout.Cards[i].Rect.R;
            var local = new Point(src.X + (p.X - dst.X), src.Y + (p.Y - dst.Y));
            return _stripView.TipAt(local);
        }
        return null;
    }

    internal void RefreshBadgeTip()
    {
        if (_tooltip.TrackedHost == this)
            _tooltip.Track(this, BadgeTipAt(PointToClient(Cursor.Position)), _scale);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button != MouseButtons.Left) return;
        _cardHold.Cancel();
        if (_closePressed)
        {
            _closePressed = false;
            Capture = false;
            CloseRequested?.Invoke();
            return;
        }
        if (!_dragging)
        {
            if (_embedded) Capture = false;
            return;
        }
        _dragging = false;
        Capture = false;
        if (!_moved) return;
        if (SnapToBroadcast?.Invoke() != true) TrySnap();
    }

    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        if (!Capture) _cardHold?.Cancel();
        base.OnMouseCaptureChanged(e);
    }

    /// <summary>从叠放或隐藏状态恢复时保留全部卡片的高度。</summary>
    public void RestoreExpanded()
    {
        if (Height < _expandedH) Height = _expandedH;
    }

    /// <summary>全部卡片的完整客户区高度（含自绘标题，不含系统边框）。</summary>
    public int ContentHeight => _expandedH;
    internal Size ContentSize => new((int)Math.Round(BaseW * _scale), _expandedH);
    internal int DesignHeight => BaseH;

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            if (_embedded) return cp;
            cp.ExStyle |= 0x00000080;   // WS_EX_TOOLWINDOW
            cp.ExStyle |= 0x08000000;   // WS_EX_NOACTIVATE
            return cp;
        }
    }

    public void Bind(CardVm[]? cards, string header)
    {
        _cards = cards is { Length: > 0 } ? cards : null;
        _header = header;
        int extra = WatcherView.RequiredExtraHeight(_cards);
        if (extra != _badgeExtraHeight)
        {
            _badgeExtraHeight = extra;
            ResizeContent();
        }
        if (Visible) Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        using (var background = new SolidBrush(TjTheme.AF(TjTheme.Pane))) g.FillRectangle(background, ClientRectangle);
        if (LiquidGlassTheme.Active) LiquidGlassTheme.Canvas(g, ClientRectangle);
        g.SmoothingMode = SmoothingMode.None;

        bool scaled = Math.Abs(_scale - 1f) >= 0.001f;
        bool scaleTextManually = scaled && !WindowPrintContext.Active;
        var paintState = g.Save();
        var oldTransformText = TjTheme.TransformText;
        if (scaled)
        {
            g.ScaleTransform(_scale, _scale);
            TjTheme.TransformText = true;
        }
        try
        {
            // 头部：和主窗工具栏同色，底边一条 #B9B9B9
            var head = new Rectangle(0, 0, BaseW, HeaderH);
            TjTheme.Fill(g, TjTheme.Bg, head);
            TjTheme.Fill(g, TjTheme.ToolbarLine, 0, head.Bottom - 1, head.Width, 1);
            // 右上角只留关闭（折叠功能已去掉）
            _closeHit = new Rectangle(head.Width - 22, 3, 18, 18);
            if (!_embedded)
            {
                if (LiquidGlassTheme.Active)
                    LiquidGlassTheme.Material(g, _closeHit, LiquidGlassTheme.Card, 5);
                using var closeFont = scaleTextManually ? ScaledFont(TjTheme.Ui) : null;
                WindowPrintContext.DrawText(g, "×", closeFont ?? TjTheme.Ui, scaleTextManually ? ScaleRect(_closeHit) : _closeHit,
                    TjTheme.AT(Color.FromArgb(0x33, 0x33, 0x33)), TextFormatFlags.HorizontalCenter
                    | TextFormatFlags.VerticalCenter);
            }

            var headerRect = new Rectangle(6, 0, head.Width - 48, head.Height);
            using (var headerFont = scaleTextManually ? ScaledFont(TjTheme.Ui) : null)
            {
                WindowPrintContext.DrawText(g, _header, headerFont ?? TjTheme.Ui, scaleTextManually ? ScaleRect(headerRect) : headerRect,
                    TjTheme.AT(Color.FromArgb(0x33, 0x33, 0x33)),
                    TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter
                    | TextFormatFlags.Left | TextFormatFlags.EndEllipsis);
            }

            // 卡面直接用「计数助手」那套渲染，仅改变各卡片位置。
            PaintStrip(g);
        }
        finally
        {
            TjTheme.TransformText = oldTransformText;
            g.Restore(paintState);
        }
    }

    private const int HeaderH = LineupGridLayout.HeaderHeight;
    private int _badgeExtraHeight = CardBadgeLayout.DefaultExtraHeight;
    private LineupGridLayout Grid => _embedded && _embeddedWidth > 0
        ? LineupGridLayout.Embedded(_embeddedWidth, _scale, _badgeExtraHeight)
        : LineupGridLayout.Standalone(_badgeExtraHeight);
    private int BaseW => Grid.Width;
    private int BaseH => Grid.Height;

    /// <summary>绘制、长按与提示命中共用同一套卡片位置。</summary>
    private Rectangle CellAt(int i) => Grid.Cell(i);

    private readonly WatcherView _stripView = new();

    private void PaintStrip(Graphics g)
    {
        // 直接画在窗口上（不经过位图），文字才会走系统的 ClearType，和计数助手一致
        _stripView.Items = _cards;
        _stripView.ExtraHeight = _badgeExtraHeight;
        _stripView.UseSpecHover = false;
        _stripView.HoverIndex = -1;

        _stripView.BeginPaint();
        var old = g.TextRenderingHint;
        bool oldGdiPlus = TjTheme.GdiPlus;
        g.TextRenderingHint = WindowPrintContext.Active
            ? System.Drawing.Text.TextRenderingHint.AntiAliasGridFit
            : System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        TjTheme.GdiPlus = true;
        try
        {
            for (int i = 0; i < 6; i++)
            {
                var src = TjLayout.Cards[i].Rect.R;
                var dst = CellAt(i);
                var state = g.Save();
                g.TranslateTransform(dst.X - src.X, dst.Y - src.Y);
                _stripView.PaintCardAt(g, i);
                g.Restore(state);
            }
        }
        finally
        {
            TjTheme.GdiPlus = oldGdiPlus;
            g.TextRenderingHint = old;
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) DetachOwner();
        base.Dispose(disposing);
        if (disposing)
        {
            _tooltip.Dispose();
            _cardHold.Dispose();
        }
    }
}
