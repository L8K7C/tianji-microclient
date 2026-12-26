using System.Drawing;
using System.Drawing.Drawing2D;

namespace Tianji.UI;

/// <summary>
/// 阵容管理「当前阵容」一排 6 格。
///   - 拖动：按住头像左右拖，其它格子顺滑让位，松手 = <see cref="Reordered"/>（新顺序 → 原下标）；忙的时候不让拖。
///   - 入库动画 <see cref="AnimateStoreFirst"/>：第一格往右上飞出淡掉，后面的依次左移补位（游戏入库就是收 1 号位，后面前移）。
///   - 带宠动画 <see cref="AnimateCarry"/>：新宠物在下一个空格从小弹到原大。
/// 纯显示控件：不发包；发包在 GameForm.Team.cs（TeamCarryRunner，战斗中拒绝）。
/// </summary>
internal sealed class TeamStrip : Control, IUiScaledControl
{
    public const int Slots = 6;
    private const int Cell = 40, Gap = 3;

    private sealed class Pet
    {
        public string Name = "";
        public Image? Image;
        public float X;            // 当前画的位置（逻辑像素，动画插值）
        public float Scale = 1f;
        public float Alpha = 1f;
        public float Dy;
        public bool Leaving;       // 入库中：飞出后移除
    }

    private readonly List<Pet> _pets = new();
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 15 };
    private readonly ToolTip _tip = ClientToolTips.Attach(new() { InitialDelay = 300 });
    private float _ui = 1f;

    private Pet? _drag;
    private int _dragFrom = -1;
    private float _dragGrab;       // 按下时鼠标在格子里的 x 偏移
    private Point _downAt;
    private bool _dragging;
    private string _tipText = "";

    /// <summary>拖完松手：新顺序（第 i 格放原来第 order[i] 只）。</summary>
    public event Action<int[]>? Reordered;

    /// <summary>正在入库 / 带宠：不让拖。</summary>
    public bool Busy { get; set; }

    public TeamStrip()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
                 | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Width = Slots * Cell + (Slots - 1) * Gap;
        Height = Cell + 2;
        _timer.Tick += (_, _) => Step();
    }

    public float UiScale { set { _ui = UiScaling.ControlScale(value); Invalidate(); } }

    private static float SlotX(int i) => i * (Cell + Gap);

    // 账号切换不能走 SetPets 的同名复用或拖动保护，否则旧头像可能一直留到鼠标松开。
    internal void ClearDisplay()
    {
        _timer.Stop();
        _drag = null;
        _dragFrom = -1;
        _dragging = false;
        if (IsHandleCreated && Capture) Capture = false;
        _pets.Clear();
        _tipText = "";
        _tip.SetToolTip(this, "");
        Cursor = Cursors.Default;
        Invalidate();
    }

    /// <summary>直接换成这几只（不播动画；刷新背包 / 操作结束后用）。</summary>
    public bool SetPets(IReadOnlyList<(string Name, Image? Image)> pets)
    {
        if (_drag is not null) return false;
        // 和现在显示的一样就不动（免得动画刚播完又闪一下）
        if (pets.Count == _pets.Count(p => !p.Leaving) &&
            pets.Select(p => p.Name).SequenceEqual(_pets.Where(p => !p.Leaving).Select(p => p.Name)))
        {
            var live = _pets.Where(p => !p.Leaving).ToList();
            for (int i = 0; i < live.Count; i++) live[i].Image = pets[i].Image ?? live[i].Image;
            Invalidate();
            return true;
        }
        _pets.Clear();
        for (int i = 0; i < pets.Count && i < Slots; i++)
            _pets.Add(new Pet { Name = pets[i].Name, Image = pets[i].Image, X = SlotX(i) });
        Invalidate();
        return true;
    }

    /// <summary>入库一只：1 号位飞出，后面左移补位。</summary>
    public void AnimateStoreFirst()
    {
        var first = _pets.FirstOrDefault(p => !p.Leaving);
        if (first is null) return;
        first.Leaving = true;
        _timer.Start();
    }

    /// <summary>带出一只：放在最后一个空格，从小弹到原大。</summary>
    public void AnimateCarry(string name, Image? image)
    {
        int live = _pets.Count(p => !p.Leaving);
        if (live >= Slots) return;
        _pets.Add(new Pet { Name = name, Image = image, X = SlotX(live), Scale = 0.2f, Alpha = 0f, Dy = 6 });
        _timer.Start();
    }

    // ---------------- 动画 ----------------

    private void Step()
    {
        bool moving = false;
        int slot = 0;
        foreach (var p in _pets.ToList())
        {
            if (p.Leaving)
            {
                // 往右上飞、变小、淡出
                p.X += 4f; p.Dy -= 2.2f; p.Scale = Math.Max(0.3f, p.Scale - 0.045f); p.Alpha -= 0.07f;
                if (p.Alpha <= 0f) _pets.Remove(p); else moving = true;
                continue;
            }
            if (!ReferenceEquals(p, _drag))
            {
                float target = SlotX(slot);
                float d = target - p.X;
                if (Math.Abs(d) > 0.4f) { p.X += d * 0.28f; moving = true; } else p.X = target;
            }
            if (p.Scale < 1f) { p.Scale = Math.Min(1.08f, p.Scale + 0.09f); moving = true; }
            else if (p.Scale > 1f) { p.Scale = Math.Max(1f, p.Scale - 0.02f); moving = true; }
            if (p.Alpha < 1f) { p.Alpha = Math.Min(1f, p.Alpha + 0.1f); moving = true; }
            if (Math.Abs(p.Dy) > 0.3f && !ReferenceEquals(p, _drag)) { p.Dy *= 0.7f; moving = true; } else if (!ReferenceEquals(p, _drag)) p.Dy = 0;
            slot++;
        }
        Invalidate();
        if (!moving && !_dragging) _timer.Stop();
    }

    // ---------------- 拖动 ----------------

    private PointF Logical(Point p) => new(p.X / _ui, p.Y / _ui);

    private int HitSlot(float x)
    {
        int i = (int)Math.Floor((x + Gap / 2f) / (Cell + Gap));
        return Math.Clamp(i, 0, Slots - 1);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left || Busy) return;
        var lp = Logical(e.Location);
        int i = HitSlot(lp.X);
        var live = _pets.Where(p => !p.Leaving).ToList();
        if (i >= live.Count || live.Count < 2) return;
        _drag = live[i];
        _dragFrom = i;
        _dragGrab = lp.X - _drag.X;
        _downAt = e.Location;
        _dragging = false;
        Capture = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var lp = Logical(e.Location);
        if (_drag is null)
        {
            var live = _pets.Where(p => !p.Leaving).ToList();
            int i = HitSlot(lp.X);
            string t = i < live.Count ? live[i].Name + (Busy ? "" : "（按住左右拖动可调整出战顺序）") : "";
            Cursor = i < live.Count && !Busy && live.Count > 1 ? Cursors.SizeWE : Cursors.Default;
            if (t != _tipText) { _tipText = t; _tip.SetToolTip(this, t); }
            return;
        }
        if (!_dragging && Math.Abs(e.X - _downAt.X) < 4) return;
        _dragging = true;
        _drag.X = Math.Clamp(lp.X - _dragGrab, 0, SlotX(Slots - 1));
        _drag.Dy = -4;                               // 拎起来一点
        // 按拖动位置重排列表（被拖的那只插到新位置，别的由动画滑过去）
        var list = _pets.Where(p => !p.Leaving).ToList();
        int to = Math.Clamp(HitSlot(_drag.X + Cell / 2f - Gap / 2f), 0, list.Count - 1);
        int from = list.IndexOf(_drag);
        if (to != from)
        {
            _pets.Remove(_drag);
            var after = _pets.Where(p => !p.Leaving).ToList();
            int insertAt = to < after.Count ? _pets.IndexOf(after[to]) : _pets.Count;
            _pets.Insert(insertAt, _drag);
        }
        _timer.Start();
    }

    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        if (!Capture && _drag is { } drag)
        {
            // 窗口切换或弹窗抢走捕获时不会再有 MouseUp。撤回预览顺序，不触发 Reordered。
            _drag = null;
            _dragging = false;
            drag.Dy = 0;
            if (_dragFrom >= 0 && !drag.Leaving && _pets.Remove(drag))
            {
                var next = _pets.Where(p => !p.Leaving).Skip(_dragFrom).FirstOrDefault();
                _pets.Insert(next is null ? _pets.Count : _pets.IndexOf(next), drag);
            }
            _dragFrom = -1;
            if (!IsDisposed && !Disposing) _timer.Start();
        }
        base.OnMouseCaptureChanged(e);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        var drag = _drag;
        bool was = _dragging;
        _drag = null;
        _dragging = false;
        Capture = false;
        if (drag is null) return;
        drag.Dy = 0;
        _timer.Start();
        if (!was) return;
        int to = _pets.Where(p => !p.Leaving).ToList().IndexOf(drag);
        if (to == _dragFrom || to < 0) return;
        // 新顺序 → 原下标：被拖的那只从 _dragFrom 挪到 to
        int n = _pets.Count(p => !p.Leaving);
        var order = Enumerable.Range(0, n).ToList();
        order.RemoveAt(_dragFrom);
        order.Insert(to, _dragFrom);
        Reordered?.Invoke(order.ToArray());
    }

    // ---------------- 绘制 ----------------

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        TjTheme.Fill(g, RoundUi.BackOf(this), ClientRectangle);
        // 和方案预览的 FixedSingle 一样，按实际像素画一条细边。
        int cell = (int)Math.Round(Cell * _ui);
        int top = (int)Math.Round(_ui);
        for (int i = 0; i < Slots; i++)
        {
            var bounds = new Rectangle((int)Math.Round(SlotX(i) * _ui), top, cell, cell);
            TjTheme.Fill(g, Color.White, bounds);
            TjTheme.Border(g, SystemColors.WindowFrame, bounds);
        }

        var st = g.Save();
        if (Math.Abs(_ui - 1f) > 0.001f) g.ScaleTransform(_ui, _ui);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;

        // 宠物（被拖的最后画，盖在上面）
        foreach (var p in _pets.Where(x => !ReferenceEquals(x, _drag)).Concat(_drag is null ? Array.Empty<Pet>() : new[] { _drag }))
            DrawPet(g, p);
        g.Restore(st);
    }

    private void DrawPet(Graphics g, Pet p)
    {
        float s = p.Scale;
        float w = (Cell - 2) * s;
        var r = new RectangleF(p.X + 1 + (Cell - 2 - w) / 2, 2 + p.Dy + (Cell - 2 - w) / 2, w, w);
        if (ReferenceEquals(p, _drag) && _dragging)
        {
            using var sh = new SolidBrush(Color.FromArgb(60, 0, 0, 0));
            g.FillRectangle(sh, r.X + 2, r.Y + 3, r.Width, r.Height);
        }
        if (p.Image is { } img)
        {
            if (p.Alpha >= 0.99f) g.DrawImage(img, r);
            else
            {
                using var ia = new System.Drawing.Imaging.ImageAttributes();
                var cm = new System.Drawing.Imaging.ColorMatrix { Matrix33 = Math.Clamp(p.Alpha, 0f, 1f) };
                ia.SetColorMatrix(cm);
                g.DrawImage(img, Rectangle.Round(r), 0, 0, img.Width, img.Height, GraphicsUnit.Pixel, ia);
            }
        }
        else
        {
            var c = TjTheme.AT(Color.FromArgb((int)(255 * Math.Clamp(p.Alpha, 0f, 1f)), 0x33, 0x33, 0x33));
            TextRenderer.DrawText(g, p.Name, Font, Rectangle.Round(r), c,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak | TextFormatFlags.EndEllipsis);
        }
        if (ReferenceEquals(p, _drag) && _dragging)
        {
            using var hl = new Pen(Color.FromArgb(0x0A, 0x84, 0xFF));
            g.DrawRectangle(hl, r.X, r.Y, r.Width, r.Height);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _timer.Dispose(); _tip.Dispose(); }
        base.Dispose(disposing);
    }
}
