using System.Drawing;
using System.Drawing.Drawing2D;
using Tianji.Core.Combat;

namespace Tianji.UI;

/// <summary>
/// 洛克征召 BP 窗口按红蓝双方展示头像，常用宠物优先排列。
/// 按比赛顺序、魔力赛制及参赛限制置灰不可选项，悬停显示原因。
/// 纯界面：不直接发包，走一步就回调 Move（GameForm 决定发不发私聊）。
/// 左红（A = 发起方 / 单机红方）右蓝（B）；轮到哪边哪边高亮，另一边压暗。
/// 单机：自己替两边走；联机：只能在轮到自己时走，对方的步子由 GameForm 调 ApplyRemote 塞进来。
/// 每步 60 秒，到点自动取消。
/// </summary>
internal sealed class RecruitForm : ClientSurfaceForm
{
    private static readonly Color Red = Color.FromArgb(0xC0, 0x39, 0x2B);
    private static readonly Color Blue = Color.FromArgb(0x2C, 0x6F, 0xAF);
    private const int Slot = 48, SlotGap = 6, SideW = 3 * Slot + 2 * SlotGap + 24;   // 每段 6 格 = 3 列 × 2 行

    private readonly RecruitBoard _board;
    private readonly ToolTip _tip = ClientToolTips.Attach(new());
    private int _tipIndex = -1;
    private readonly bool _solo, _meIsA;
    private readonly IReadOnlyList<(int Id, string Name)> _pool;
    private readonly Dictionary<int, string> _names;
    private readonly Func<int, Action, string?> _iconPath;
    private readonly Dictionary<string, Image?> _images = new();

    private readonly TextBox _search = new() { PlaceholderText = "搜名字或编号" };
    private readonly ListBox _list = new() { DrawMode = DrawMode.OwnerDrawFixed, ItemHeight = 40, IntegralHeight = false, BorderStyle = BorderStyle.FixedSingle };
    private readonly Button _ok = new() { Height = 34, FlatStyle = FlatStyle.Flat };
    private readonly Button _quit = new() { Text = "取消 BP", Height = 34, FlatStyle = FlatStyle.Flat };
    private readonly System.Windows.Forms.Timer _tick = new() { Interval = 1000 };
    private long _stepStartedAt;
    private bool _closingByCode;
    private string _notice = "";
    private readonly Font _bold, _head, _sideFont, _tiny, _idFont, _badgeFont;

    /// <summary>本方走了一步（kind, id）。联机时 GameForm 发私聊；返回 false 表示没发出去，这步作废。</summary>
    public new Func<RecruitMsg, int, bool>? Move;
    /// <summary>玩家主动取消 / 超时取消（reason）。</summary>
    public event Action<string>? Cancelled;
    /// <summary>BP 完成：本方选到的 6 只编号。</summary>
    public event Action<IReadOnlyList<int>>? Finished;

    public RecruitBoard Board => _board;

    /// <param name="iconPath">(编号, 下载好了回调) → 本地头像路径；没有就 null（IconStore 会后台下载，好了再回调）。</param>
    public RecruitForm(IReadOnlyList<(int Id, string Name)> pool, bool solo, bool meIsA, string title, Func<int, Action, string?> iconPath,
        bool magicMode = false)
    {
        _board = new RecruitBoard { MagicMode = magicMode };
        _pool = pool;
        _names = pool.GroupBy(p => p.Id).ToDictionary(g => g.Key, g => g.First().Name);
        _solo = solo;
        _meIsA = meIsA;
        _iconPath = iconPath;
        Text = title;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        Font = new Font("Microsoft YaHei UI", 9f);
        _bold = new Font(Font, FontStyle.Bold);
        _head = new Font(Font.FontFamily, 12f, FontStyle.Bold);
        _sideFont = new Font(Font.FontFamily, 11f, FontStyle.Bold);
        _tiny = new Font(Font.FontFamily, 7.5f);
        _idFont = new Font(Font.FontFamily, 7f);
        _badgeFont = new Font(Font.FontFamily, 9.5f, FontStyle.Bold);
        DoubleBuffered = true;
        ClientSize = new Size(SideW * 2 + 300 + 4 * 16, 552);

        int midX = 16 + SideW + 16;
        _search.SetBounds(midX, 56, 300, 26);
        _list.SetBounds(midX, 88, 300, 404);
        _ok.SetBounds(midX, 504, 146, 34);
        _quit.SetBounds(midX + 154, 504, 146, 34);
        Controls.AddRange(new Control[] { _search, _list, _ok, _quit });

        _search.TextChanged += (_, _) => FillList();
        _list.DrawItem += DrawPoolItem;
        _list.DoubleClick += (_, _) => Commit();
        _list.MouseMove += (_, e) =>
        {
            // 置灰的候选悬停说原因（魔力超限 / 不可同时参赛 / 已禁选）
            int i = _list.IndexFromPoint(e.Location);
            if (i == _tipIndex) return;
            _tipIndex = i;
            var why = i >= 0 && _list.Items[i] is PoolItem { Header: false } it ? Blocked(it.Id) : null;
            _tip.SetToolTip(_list, why ?? "");
        };
        _ok.Click += (_, _) => Commit();
        _quit.Click += (_, _) => CancelBp("你取消了 BP");
        _tick.Tick += (_, _) => OnTick();
        FormClosing += (_, _) =>
        {
            if (_closingByCode || _board.Done) return;
            CancelBp("你关闭了 BP 窗口", closeForm: false);
        };

        UiScaling.ApplyForm(this, UiScaling.Current);
        TjTheme.DarkForm(this);
        _stepStartedAt = Environment.TickCount64;
        _tick.Start();
        AfterBoardChanged();
    }

    /// <summary>对方（联机）走了一步。不合法返回原因（GameForm 记日志并取消）。</summary>
    public string? ApplyRemote(RecruitMsg kind, int id)
    {
        var err = _board.Apply(!_meIsA, kind, id);
        if (err is null) AfterStep();
        return err;
    }

    /// <summary>外部要求关窗（对方取消 / 掉线 / 发送失败）。原因由 GameForm 写状态栏。</summary>
    public void CloseBy(string reason)
    {
        _tick.Stop();
        _closingByCode = true;
        _notice = reason;
        if (!IsDisposed) Close();
    }

    private bool MyTurn => !_board.Done && (_solo || _board.TurnIsA == _meIsA);

    /// <summary>当前行动方这一步能不能走 id（不能 = 原因）。列表置灰、悬停、确定按钮共用 RecruitBoard.Check。</summary>
    private string? Blocked(int id) => _board.Done ? "BP 已经结束" : _board.Check(_board.TurnIsA, id);

    private void Commit()
    {
        if (!MyTurn || _list.SelectedItem is not PoolItem { Header: false } it) return;
        if (Blocked(it.Id) is { } why) { _notice = why; Invalidate(); return; }
        var kind = _board.IsBanPhase ? RecruitMsg.Ban : RecruitMsg.Pick;
        bool sideA = _solo ? _board.TurnIsA : _meIsA;
        var err = _board.Apply(sideA, kind, it.Id);
        if (err is not null) { _notice = err; Invalidate(); return; }
        if (!_solo && Move?.Invoke(kind, it.Id) == false)
        {
            CancelBp("暗号没发出去（不在场景里或正在对战），BP 已取消");
            return;
        }
        AfterStep();
    }

    private void AfterStep()
    {
        _stepStartedAt = Environment.TickCount64;
        _notice = "";
        AfterBoardChanged();
        if (!_board.Done) return;
        _tick.Stop();
        var mine = _solo ? _board.PickA : (_meIsA ? _board.PickA : _board.PickB);
        Finished?.Invoke(mine.ToList());
    }

    private void AfterBoardChanged()
    {
        _ok.Enabled = MyTurn;
        _ok.Text = _board.Done ? "已完成" : _board.IsBanPhase ? "禁用" : "选择";
        var c = _board.Done ? Color.Gray : _board.TurnIsA ? Red : Blue;
        _ok.BackColor = MyTurn ? c : SystemColors.Control;
        _ok.ForeColor = MyTurn ? Color.White : SystemColors.GrayText;
        FillList();
        Invalidate();
    }

    private void OnTick()
    {
        if (SecondsLeft <= 0) { CancelBp("这一步超过 60 秒，BP 自动取消"); return; }
        Invalidate(new Rectangle(0, 0, ClientSize.Width, 48));
    }

    private int SecondsLeft => RecruitBoard.StepSeconds - (int)((Environment.TickCount64 - _stepStartedAt) / 1000);

    private void CancelBp(string reason, bool closeForm = true)
    {
        if (_closingByCode) return;
        _tick.Stop();
        _closingByCode = true;
        Cancelled?.Invoke(reason);
        if (closeForm && !IsDisposed) Close();
    }

    // ---------------- 候选列表：常用（天梯常见）打头，再列全部 ----------------

    private void FillList()
    {
        var q = _search.Text.Trim();
        bool Match(int id, string name) =>
            !_board.Used(id) && (q.Length == 0 || name.Contains(q, StringComparison.OrdinalIgnoreCase) || id.ToString().Contains(q));
        var keep = (_list.SelectedItem as PoolItem)?.Id;
        var common = RecruitBoard.Common.Where(_names.ContainsKey).Where(id => Match(id, _names[id])).ToList();
        var commonSet = common.ToHashSet();
        var rest = _pool.Where(p => !commonSet.Contains(p.Id) && Match(p.Id, p.Name)).ToList();

        _list.BeginUpdate();
        _list.Items.Clear();
        if (common.Count > 0)
        {
            _list.Items.Add(new PoolItem(0, $"常用（天梯常见 {common.Count} 只）" + (_board.MagicMode ? "　· 色块数字 = 魔力" : ""), true));
            foreach (var id in common) _list.Items.Add(new PoolItem(id, _names[id], false));
        }
        if (rest.Count > 0)
        {
            _list.Items.Add(new PoolItem(0, $"全部（编号 {RecruitBoard.MinId}~{RecruitBoard.MaxId}）", true));
            foreach (var p in rest) _list.Items.Add(new PoolItem(p.Id, p.Name, false));
        }
        foreach (var o in _list.Items)
            if (o is PoolItem { Header: false } pi && pi.Id == keep) { _list.SelectedItem = pi; break; }
        _list.EndUpdate();
    }

    private void DrawPoolItem(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0 || _list.Items[e.Index] is not PoolItem it) return;
        var g = e.Graphics;
        var r = e.Bounds;
        bool dark = TjTheme.Dark;
        var bg = dark ? Color.FromArgb(0x2B, 0x2B, 0x2B) : Color.White;
        var fg = dark ? Color.FromArgb(0xEE, 0xEE, 0xEE) : Color.FromArgb(0x22, 0x22, 0x22);
        var sub = Color.FromArgb(0x99, 0x99, 0x99);
        if (LiquidGlassTheme.Active)
        { bg = LiquidGlassTheme.Card; fg = LiquidGlassTheme.Text; sub = LiquidGlassTheme.Muted; }
        if (it.Header)
        {
            if (LiquidGlassTheme.Active) LiquidGlassTheme.Material(g, r, LiquidGlassTheme.Panel, 0);
            else
            {
                using var hb = new SolidBrush(dark ? Color.FromArgb(0x3A, 0x3A, 0x3A) : Color.FromArgb(0xF0, 0xF0, 0xF0));
                g.FillRectangle(hb, r);
            }
            TextRenderer.DrawText(g, it.Name, _bold, new Rectangle(r.X + 8, r.Y, r.Width - 8, r.Height), fg,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left);
            return;
        }
        bool sel = (e.State & DrawItemState.Selected) != 0;
        bool blocked = Blocked(it.Id) is not null;
        var turn = _board.Done ? Color.Gray : _board.TurnIsA ? Red : Blue;
        if (LiquidGlassTheme.Active)
            LiquidGlassTheme.Material(g, r, sel ? LiquidGlassTheme.Selected : LiquidGlassTheme.Card, 0);
        else using (var b = new SolidBrush(sel ? Color.FromArgb(dark ? 90 : 40, turn) : bg)) g.FillRectangle(b, r);
        var icon = new Rectangle(r.X + 6, r.Y + 4, 32, 32);
        DrawIcon(g, it.Id, icon);
        if (blocked)
        {
            // 这一步选不了：头像蒙一层底色 + 文字变灰（悬停看原因）
            using var veil = new SolidBrush(Color.FromArgb(170, bg));
            g.FillRectangle(veil, icon);
        }
        var nameInk = blocked ? sub : fg;
        int reserve = _board.MagicMode ? (int)Math.Round(102 * DeviceDpi / 96f) : 70;   // 右侧留给魔力牌 + 编号
        TextRenderer.DrawText(g, it.Name, Font, new Rectangle(r.X + 46, r.Y, Math.Max(40, r.Width - 46 - reserve), r.Height), nameInk,
            TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis);
        if (_board.MagicMode)
        {
            // 魔力值小牌（11-02 用户：太糊）：只写一个加粗数字，牌子按 DPI 等比放大，深色实底 + 白字。
            // 以前 34×18 写死像素里塞「魔3」+ 7.5 号字，125%/150% 缩放下字放大、牌子没放大，挤成一团。
            int m = RecruitBoard.Magic(it.Id);
            var mc = m switch
            {
                >= 5 => Color.FromArgb(0xC9, 0xA2, 0x27),
                4 => Color.FromArgb(0xA6, 0x7C, 0x00),
                3 => Color.FromArgb(0x7B, 0x4F, 0xC9),
                2 => Color.FromArgb(0x2C, 0x6F, 0xAF),
                _ => Color.FromArgb(0x5A, 0x64, 0x72),
            };
            float k = DeviceDpi / 96f;
            int bw = (int)Math.Round(24 * k), bh = (int)Math.Round(20 * k);
            var badge = new Rectangle(r.Right - (int)Math.Round(70 * k) - bw, r.Y + (r.Height - bh) / 2, bw, bh);
            var oldSm = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var path = new GraphicsPath())
            {
                int rad = (int)Math.Round(5 * k);
                path.AddArc(badge.X, badge.Y, rad * 2, rad * 2, 180, 90);
                path.AddArc(badge.Right - rad * 2, badge.Y, rad * 2, rad * 2, 270, 90);
                path.AddArc(badge.Right - rad * 2, badge.Bottom - rad * 2, rad * 2, rad * 2, 0, 90);
                path.AddArc(badge.X, badge.Bottom - rad * 2, rad * 2, rad * 2, 90, 90);
                path.CloseFigure();
                using var bb = new SolidBrush(Color.FromArgb(blocked ? 90 : 255, mc));
                g.FillPath(bb, path);
            }
            g.SmoothingMode = oldSm;
            TextRenderer.DrawText(g, m.ToString(), _badgeFont, badge, Color.FromArgb(blocked ? 200 : 255, 255, 255, 255),
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }
        TextRenderer.DrawText(g, it.Id.ToString(), Font, new Rectangle(r.Right - 64, r.Y, 58, r.Height), sub,
            TextFormatFlags.VerticalCenter | TextFormatFlags.Right);
    }

    // ---------------- 红蓝两栏 + 标题 ----------------

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        bool dark = TjTheme.Dark;
        var fg = dark ? Color.FromArgb(0xEE, 0xEE, 0xEE) : Color.FromArgb(0x22, 0x22, 0x22);

        // 标题：Step x/12 · 禁用/选择 · 谁行动 · 剩 N 秒（按当前行动方染色）
        var turnColor = _board.Done ? Color.SeaGreen : _board.TurnIsA ? Red : Blue;
        string head;
        if (_notice.Length > 0) head = _notice;
        else if (_board.Done) head = "BP 完成";
        else head = _board.StepText(_meIsA, _solo) + $" · 剩 {Math.Max(0, SecondsLeft)} 秒";
        if (LiquidGlassTheme.Active)
            LiquidGlassTheme.Material(g, new Rectangle(0, 0, ClientSize.Width, 44), LiquidGlassTheme.Panel, LiquidGlassTheme.Radius);
        else using (var hb = new SolidBrush(Color.FromArgb(dark ? 70 : 28, turnColor)))
                g.FillRectangle(hb, 0, 0, ClientSize.Width, 44);
        TextRenderer.DrawText(g, head, _head, new Rectangle(0, 0, ClientSize.Width, 44), _notice.Length > 0 ? fg : turnColor,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        // 左上角：阶段进度；右上角：赛制
        string phase = _board.Done ? "已完成" : _board.IsBanPhase ? "① 禁用（红先）  ② 选择" : "① 禁用  ② 选择（蓝先）";
        TextRenderer.DrawText(g, phase, _tiny, new Rectangle(10, 0, 180, 44), Color.FromArgb(0x88, 0x88, 0x88),
            TextFormatFlags.VerticalCenter | TextFormatFlags.Left);
        TextRenderer.DrawText(g, _board.MagicMode ? $"魔力赛制 · 每队 ≤ {RecruitBoard.MagicCap}" : "标准赛制", _tiny,
            new Rectangle(ClientSize.Width - 190, 0, 180, 44), Color.FromArgb(0x88, 0x88, 0x88),
            TextFormatFlags.VerticalCenter | TextFormatFlags.Right);

        DrawSide(g, new Rectangle(16, 56, SideW, 400), sideA: true, fg);
        DrawSide(g, new Rectangle(ClientSize.Width - 16 - SideW, 56, SideW, 400), sideA: false, fg);
    }

    private void DrawSide(Graphics g, Rectangle box, bool sideA, Color fg)
    {
        var c = sideA ? Red : Blue;
        bool active = !_board.Done && _board.TurnIsA == sideA;
        bool dim = !_board.Done && !active;
        if (LiquidGlassTheme.Active)
        {
            LiquidGlassTheme.Material(g, box, active ? LiquidGlassTheme.Selected : LiquidGlassTheme.Card, LiquidGlassTheme.Radius);
            TjTheme.RoundEdge(g, Color.FromArgb(dim ? 90 : 255, c), box, LiquidGlassTheme.Radius, active ? 2 : 1);
        }
        else
        {
            using (var fill = new SolidBrush(Color.FromArgb(active ? 36 : 12, c))) g.FillRectangle(fill, box);
            using (var pen = new Pen(Color.FromArgb(dim ? 90 : 255, c), active ? 3f : 1f)) g.DrawRectangle(pen, box);
        }

        string name = sideA ? "红方" : "蓝方";
        if (!_solo) name += sideA == _meIsA ? "（你）" : "（对方）";
        TextRenderer.DrawText(g, name, _sideFont, new Rectangle(box.X, box.Y + 6, box.Width, 24), Color.FromArgb(dim ? 140 : 255, c),
                TextFormatFlags.HorizontalCenter);

        var bans = sideA ? _board.BanA : _board.BanB;
        var picks = sideA ? _board.PickA : _board.PickB;
        int y = box.Y + 40;
        y = DrawSlots(g, box, y, "禁用", bans, c, dim, fg, banned: true);
        var pickLabel = _board.MagicMode ? $"选择 · 魔力 {_board.TeamMagic(sideA)}/{RecruitBoard.MagicCap}" : "选择";
        DrawSlots(g, box, y + 10, pickLabel, picks, c, dim, fg, banned: false);
    }

    private int DrawSlots(Graphics g, Rectangle box, int y, string label, List<int> ids, Color c, bool dim, Color fg, bool banned)
    {
        TextRenderer.DrawText(g, label, Font, new Rectangle(box.X + 12, y, box.Width - 24, 18), Color.FromArgb(dim ? 140 : 255, fg));
        y += 22;
        int x0 = box.X + (box.Width - (3 * Slot + 2 * SlotGap)) / 2;
        for (int i = 0; i < RecruitBoard.PerSide; i++)
        {
            var r = new Rectangle(x0 + (i % 3) * (Slot + SlotGap), y + (i / 3) * (Slot + 16 + SlotGap), Slot, Slot);
            if (LiquidGlassTheme.Active) LiquidGlassTheme.Material(g, r, LiquidGlassTheme.Panel, 6);
            using (var pen = new Pen(Color.FromArgb(dim ? 70 : 160, c)) { DashStyle = i < ids.Count ? DashStyle.Solid : DashStyle.Dash })
                g.DrawRectangle(pen, r);
            if (i >= ids.Count) continue;
            DrawIcon(g, ids[i], Rectangle.Inflate(r, -3, -3));
            if (banned)
            {
                using var slash = new Pen(Color.FromArgb(200, 0x55, 0x55, 0x55), 3f);
                g.DrawLine(slash, r.Left + 4, r.Bottom - 4, r.Right - 4, r.Top + 4);
            }
            var nm = _names.TryGetValue(ids[i], out var n) ? n : "#" + ids[i];
            TextRenderer.DrawText(g, nm, _tiny, new Rectangle(r.X - 4, r.Bottom + 1, r.Width + 8, 14),
                Color.FromArgb(dim ? 140 : 255, fg), TextFormatFlags.HorizontalCenter | TextFormatFlags.EndEllipsis);
        }
        return y + 2 * (Slot + 16 + SlotGap);
    }

    private void DrawIcon(Graphics g, int id, Rectangle r)
    {
        var p = _iconPath(id, () => { try { BeginInvoke(new Action(() => { _list.Invalidate(); Invalidate(); })); } catch { } });
        Image? img = null;
        if (p is not null && !_images.TryGetValue(p, out img))
        {
            try { img = Image.FromFile(p); } catch { img = null; }
            _images[p] = img;
        }
        if (img is not null) { ImagePaint.Draw(g, img, r); return; }
        using var b = new SolidBrush(Color.FromArgb(0x30, 0x88, 0x88, 0x88));
        g.FillRectangle(b, r);
        TextRenderer.DrawText(g, id.ToString(), _idFont, r, Color.Gray,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
    }

    private sealed record PoolItem(int Id, string Name, bool Header)
    {
        public override string ToString() => Header ? Name : $"{Name} ({Id})";
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _tick.Dispose();
            _tip.Dispose();
            _bold.Dispose(); _head.Dispose(); _sideFont.Dispose(); _tiny.Dispose(); _idFont.Dispose(); _badgeFont.Dispose();
            foreach (var im in _images.Values) im?.Dispose();
            _images.Clear();
        }
        base.Dispose(disposing);
    }
}
