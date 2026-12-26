using Tianji.Core.Behavior;

namespace Tianji.UI;

/// <summary>同一个面板在客户区内浮出和归位，保留下面原控件的句柄和状态。</summary>
internal sealed class NingguangCard : ClientGlassPanel
{
    private readonly ClientTransition _transition = new();
    private readonly Panel _heading;
    private readonly Label _title;
    private readonly Button _placement;
    private readonly Button? _close;
    private int _buttonWidth, _headerReserve, _dragDistance;
    private Rectangle _home, _workspace;
    private Point _mouseStart, _dragOrigin;
    private bool _dragging, _dragMoved, _wanted;

    internal Panel Body { get; } = new ClientGlassPanel { Dock = DockStyle.Fill };
    internal bool Floating { get; private set; }
    internal bool RequestedVisible => _wanted;
    internal string Title { set => _title.Text = value; }
    internal Button? HeaderAction { get; private set; }
    internal event Action? ReturnedHome;

    internal NingguangCard(string title, int headerHeight, float scale, Action? placement = null,
        Action? close = null, string? alternateAction = null, Action? alternate = null, int headerReserve = 0)
    {
        Visible = false;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        _heading = new ClientGlassPanel { Dock = DockStyle.Top };
        _title = new Label
        {
            Text = title, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true,
        };
        _heading.Controls.Add(_title);
        _close = close is not null ? MakeButton("关闭", close) : null;
        _placement = MakeButton(placement is null ? "浮出" : "固定", placement ?? TogglePlacement);
        HeaderAction = alternate is not null && alternateAction is not null ? MakeButton(alternateAction, alternate) : null;
        _heading.Resize += (_, _) => ArrangeHeading();
        Controls.Add(Body);
        Controls.Add(_heading);
        SetHeaderScale(headerHeight, scale, headerReserve);

        if (placement is null)
        {
            foreach (var grip in new Control[] { _heading, _title })
            {
                grip.Cursor = Cursors.SizeAll;
                grip.MouseDown += StartDrag;
                grip.MouseMove += Drag;
                grip.MouseUp += FinishDrag;
                grip.MouseCaptureChanged += (_, _) => { if (!grip.Capture) _dragging = false; };
            }
        }
    }

    internal void SetHeaderScale(int headerHeight, float scale, int headerReserve)
    {
        _buttonWidth = Math.Max(36, (int)Math.Round(68 * scale));
        _dragDistance = Math.Max(4, (int)Math.Round(5 * scale));
        _headerReserve = headerReserve;
        _heading.Height = headerHeight;
        _title.Font = UiFont.Pt(UiFont.DefaultFamily, 10 * scale, FontStyle.Bold);
        ArrangeHeading();
    }

    private void ArrangeHeading()
    {
        int width = !Floating && _headerReserve > 0 ? Math.Min(_heading.Width, _headerReserve) : _heading.Width;
        int right = width - 3;
        foreach (var button in new[] { _close, _placement, HeaderAction })
        {
            if (button is null) continue;
            right -= _buttonWidth + 2;
            button.Bounds = new Rectangle(right, 3, _buttonWidth, Math.Max(1, _heading.Height - 6));
        }
        _title.Bounds = new Rectangle(8, 0, Math.Max(0, right - 12), _heading.Height);
    }

    private Button MakeButton(string text, Action click)
    {
        var button = new TjButton { Text = text, AccessibleName = text, Margin = Padding.Empty };
        button.Click += (_, _) => click();
        _heading.Controls.Add(button);
        return button;
    }

    internal void SetPlacementText(string text)
    {
        _placement.Text = text;
        _placement.AccessibleName = text;
    }

    internal void ApplySkin()
    {
        BackColor = Body.BackColor = _heading.BackColor = LiquidGlassTheme.Panel;
        _title.ForeColor = LiquidGlassTheme.Text;
        foreach (var button in _heading.Controls.OfType<Button>())
        {
            button.BackColor = LiquidGlassTheme.Card;
            button.ForeColor = LiquidGlassTheme.Text;
            UiMotion.Hook(button);
        }
    }

    internal void Arrange(Rectangle home, Rectangle workspace)
    {
        if (_home == home && _workspace == workspace) return;
        _transition.Stop(complete: !_wanted);
        _home = home;
        _workspace = workspace;
        Bounds = Floating
            ? new Rectangle(WorkspaceCardLayout.ClampCard(Location, home.Size, workspace), home.Size)
            : home;
        if (!_wanted) Hide();
    }

    internal void SetShown(bool visible, bool animate = false, Action? completed = null)
    {
        if (_wanted == visible && (Visible == visible || _transition.Running)) return;
        _wanted = visible;
        _transition.Stop();
        if (visible)
        {
            bool opening = !Visible;
            if (opening) { Show(); BringToFront(); }
            if (animate && opening)
            {
                var resting = Floating ? Location : _home.Location;
                Slide(new Point(resting.X, resting.Y + _dragDistance * 2), resting);
            }
            else if (!Floating) Bounds = _home;
        }
        else if (animate && Visible)
        {
            var from = Location;
            var to = new Point(from.X, from.Y + _dragDistance * 2);
            _transition.Begin(this, t => Location = Interpolate(from, to, t), () =>
            {
                Hide();
                Location = Floating ? from : _home.Location;
                completed?.Invoke();
            }, closing: true);
        }
        else
        {
            Hide();
            completed?.Invoke();
        }
    }

    internal void Suspend()
    {
        _transition.Stop();
        _dragging = _dragMoved = _wanted = false;
        Hide();
        if (!Floating) Bounds = _home;
    }

    private void TogglePlacement()
    {
        if (Floating) { ReturnHome(); return; }
        var from = Location;
        Floating = true;
        ArrangeHeading();
        SetPlacementText("归位");
        BringToFront();
        var placed = new Point(from.X >= _workspace.Left + 22 ? from.X - 22 : from.X + 22, from.Y - 18);
        Slide(from, WorkspaceCardLayout.ClampCard(placed, Size, _workspace));
    }

    internal void ReturnHome()
    {
        if (!Floating) return;
        Floating = false;
        ArrangeHeading();
        SetPlacementText("浮出");
        _transition.Stop();
        if (Visible) Slide(Location, _home.Location);
        else Bounds = _home;
        ReturnedHome?.Invoke();
    }

    private void StartDrag(object? sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left || sender is not Control grip) return;
        _transition.Stop();
        _mouseStart = grip.PointToScreen(e.Location);
        _dragOrigin = Location;
        _dragging = true;
        _dragMoved = false;
        grip.Capture = true;
    }

    private void Drag(object? sender, MouseEventArgs e)
    {
        if (!_dragging || sender is not Control { Capture: true } grip) return;
        var now = grip.PointToScreen(e.Location);
        int dx = now.X - _mouseStart.X, dy = now.Y - _mouseStart.Y;
        if (!_dragMoved && Math.Abs(dx) + Math.Abs(dy) < _dragDistance) return;
        if (!_dragMoved)
        {
            Floating = _dragMoved = true;
            ArrangeHeading();
            SetPlacementText("归位");
            BringToFront();
        }
        Location = WorkspaceCardLayout.ClampCard(new Point(_dragOrigin.X + dx, _dragOrigin.Y + dy), Size, _workspace);
    }

    private void FinishDrag(object? sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left || sender is not Control grip) return;
        bool moved = _dragging && _dragMoved;
        _dragging = _dragMoved = false;
        grip.Capture = false;
        if (moved && WorkspaceCardLayout.IsNearDock(Bounds, _home, _dragDistance * 4)) ReturnHome();
    }

    private void Slide(Point from, Point target) =>
        _transition.Begin(this, t => Location = Interpolate(from, target, t));

    private static Point Interpolate(Point from, Point target, double t) =>
        new((int)Math.Round(from.X + (target.X - from.X) * t), (int)Math.Round(from.Y + (target.Y - from.Y) * t));

    protected override void Dispose(bool disposing)
    {
        if (disposing) _transition.Dispose();
        base.Dispose(disposing);
    }
}
