using System.Drawing;

namespace Tianji.UI;

/// <summary>
/// 应急操作小面板。
/// 游戏区右下角「应急」按钮点开；卡秒 / 卡匹配时也自动弹（替代原来的系统对话框）。
/// 纯界面：动作回调 GameForm 的 EmergencySkillNow / ForceEnterMatch（人工兜底通道，见 AGENTS.md §1）。
/// </summary>
internal sealed class EmergencyPopup : ClientSurfaceForm
{
    private static readonly Color Accent = Color.FromArgb(36, 91, 154);
    private static readonly Color Danger = Color.FromArgb(0xC0, 0x39, 0x2B);

    private readonly Func<(IReadOnlyList<EmergencyPet> Pets, int Active, IReadOnlySet<int> Dead, bool CanSwap)> _data;
    private readonly Action<int, ushort> _skill;
    private readonly Action<int, ushort> _reserveSkill;
    private readonly Action<int, int> _reserveSwap;
    private readonly CheckBox _reserve = new() { Text = "预约执行", AutoSize = true };
    private readonly Button _swap;
    private readonly Button _enter;
    private readonly Label _title = new() { AutoSize = false, TextAlign = ContentAlignment.MiddleLeft };
    private readonly TableLayoutPanel _pets = new ClientGlassTablePanel() { ColumnCount = 2, RowCount = 3 };
    private readonly TableLayoutPanel _skills = new ClientGlassTablePanel() { ColumnCount = 2, RowCount = 2 };
    private readonly Label _feedback = new() { AutoSize = false, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
    private float _scale;
    private readonly TableLayoutPanel _layout;
    private int _petIndex;
    private bool _followActive = true, _returnToBattle, _hasLiveData;
    private EmergencyPet[] _lastPets = Array.Empty<EmergencyPet>();
    private readonly HashSet<int> _lastDead = new();
    private int _lastActive, _lastSelection;
    private bool _lastCanSwap, _lastReserve;
    private readonly ToolTip _tip = ClientToolTips.Attach(new());
    private Font? _popupFont, _boldFont;
    private int S(int value) => (int)Math.Round(value * _scale);

    public EmergencyPopup(Func<(IReadOnlyList<EmergencyPet>, int, IReadOnlySet<int>, bool)> data, Action<int, ushort> skill,
        Action<int> swap, Action enterMatch,
        Action<int, ushort> reserveSkill, Action<int, int> reserveSwap, Action cancelReservation)
    {
        _data = data;
        _skill = skill;
        _reserveSkill = reserveSkill;
        _reserveSwap = reserveSwap;
        Text = "天机 · 应急操作";
        FormBorderStyle = FormBorderStyle.FixedToolWindow;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        TopMost = true;
        AutoScaleMode = AutoScaleMode.None;
        var layout = _layout = new ClientGlassTablePanel
        {
            ColumnCount = 1, Margin = Padding.Empty,
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int i = 0; i < 2; i++)
        {
            _pets.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            _skills.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            _skills.RowStyles.Add(new RowStyle(SizeType.Absolute));
        }
        for (int i = 0; i < 3; i++) _pets.RowStyles.Add(new RowStyle(SizeType.Absolute));
        _swap = Big("换宠", Accent, () => ClickSwap(swap));
        _swap.AutoEllipsis = true;
        _tip.SetToolTip(_reserve, "勾选后点一个技能，或选后排宠物再点“下回合换上”。每次只预约一个行动，取消勾选可撤销。");
        _reserve.CheckedChanged += (_, _) => RefreshLiveData();
        _reserve.Click += (_, _) =>
        {
            if (_reserve.Checked) SetFeedback("请选择技能，或选后排宠物再点“下回合换上”。");
            else cancelReservation();
        };

        _enter = Big("强进对局", SystemColors.Control, () =>
        {
            if (_returnToBattle)
            {
                Hide();
                return;
            }
            SetFeedback("正在提交进入对局请求……");
            enterMatch();
        });
        _enter.ForeColor = SystemColors.ControlText;
        _enter.FlatAppearance.BorderSize = 1;
        _enter.FlatAppearance.BorderColor = SystemColors.ControlDark;
        foreach (var control in new Control[] { _title, _pets, _swap, _skills, _reserve, _feedback, _enter })
        {
            control.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            int row = layout.RowCount++;
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.Controls.Add(control, 0, row);
        }
        _reserve.Anchor = AnchorStyles.Left;
        var viewport = new ClientGlassPanel { Dock = DockStyle.Fill, AutoScroll = true };
        viewport.Controls.Add(layout);
        Controls.Add(viewport);
        SetUiScale(UiScaling.Current);
        SetMatchState(inBattle: false, canForceEnter: false);
        TjTheme.DarkForm(this);
        KeyPreview = true;
        KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape) Hide(); };
    }

    /// <summary>刷新并显示在 anchor（屏幕坐标）上方；reason 非空时标题写原因（卡秒 / 卡匹配）。</summary>
    public void ShowAt(Point anchor, IWin32Window owner, string? reason)
    {
        _title.Text = string.IsNullOrEmpty(reason) ? "出战阵容" : $"出战阵容 · 检测到{reason}";
        _title.ForeColor = string.IsNullOrEmpty(reason) ? ForeColor : Danger;
        SetFeedback("");
        RefreshLiveData();
        var wa = Screen.FromPoint(anchor).WorkingArea;
        FitContents(wa);
        PlaceInWorkArea(new Point(anchor.X, anchor.Y - Height), wa);
        if (!Visible) Show(owner);
        Activate();
    }

    /// <summary>UI线程刷新：只读实时数据；相关显示值未变时保留现有按钮。换局时重置选宠与反馈。</summary>
    public void RefreshLiveData(bool resetSelection = false)
    {
        if (IsDisposed) return;
        var (pets, active, dead, canSwap) = _data();
        ApplyLiveData(pets, active, dead, canSwap, resetSelection);
    }

    public void ResetReservation() => _reserve.Checked = false;

    internal void SetUiScale(float scale)
    {
        scale = UiScaling.ControlScale(scale);
        if (Math.Abs(scale - _scale) < .001f) return;
        _scale = scale;
        var previous = _popupFont;
        var previousBold = _boldFont;
        // 主窗比例已计入系统 DPI；像素字号和控件只随这一个比例缩放。
        Font = _popupFont = UiFont.Pt(UiFont.DefaultFamily, Math.Max(6f, 9f * scale));
        _boldFont = new Font(Font, FontStyle.Bold);
        _title.Font = _skills.Font = _swap.Font = _enter.Font = _boldFont;
        _layout.Padding = new Padding(S(6));
        int gap = Math.Max(1, S(1));
        foreach (Control row in _layout.Controls) row.Margin = new Padding(0, gap, 0, gap);
        foreach (Control cell in _pets.Controls) cell.Margin = new Padding(S(2));
        foreach (Control cell in _skills.Controls) cell.Margin = new Padding(S(2));
        previousBold?.Dispose();
        previous?.Dispose();
        if (Visible) FitContents(Screen.FromControl(this).WorkingArea);
    }

    private void PlaceInWorkArea(Point location, Rectangle area) => Location = new Point(
        Math.Clamp(location.X, area.Left, Math.Max(area.Left, area.Right - Width)),
        Math.Clamp(location.Y, area.Top, Math.Max(area.Top, area.Bottom - Height)));

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        // 跟随主窗的像素比例。切屏后只重测控件和可用区域，避免 WinForms 对同一布局再缩一次。
        e.Cancel = true;
        base.OnDpiChanged(e);
        if (Visible) FitContents(Screen.FromRectangle(e.SuggestedRectangle).WorkingArea);
    }

    private void FitContents(Rectangle workArea)
    {
        // 平面按钮实际需要的空间还包括边框及文字内边距，不能只量一个汉字的字高。
        int GridWidth(TableLayoutPanel grid)
        {
            int cellWidth = 0, rowHeight = S(26);
            foreach (Control cell in grid.Controls)
            {
                var size = cell.GetPreferredSize(Size.Empty) + cell.Margin.Size;
                cellWidth = Math.Max(cellWidth, size.Width);
                rowHeight = Math.Max(rowHeight, size.Height);
            }
            foreach (RowStyle row in grid.RowStyles) row.Height = rowHeight;
            grid.Height = grid.RowCount * rowHeight;
            return grid.ColumnCount * cellWidth;
        }
        int required = Math.Max(GridWidth(_pets), GridWidth(_skills));
        foreach (Control row in new Control[] { _title, _swap, _reserve, _enter })
            required = Math.Max(required, row.GetPreferredSize(Size.Empty).Width);
        _title.Height = _title.GetPreferredSize(Size.Empty).Height + S(4);
        bool hasFeedback = _feedback.Text.Length > 0;
        _feedback.Margin = hasFeedback ? _title.Margin : Padding.Empty;
        _feedback.Height = hasFeedback ? Font.Height + S(4) : 0;
        _swap.Height = Math.Max(S(26), _swap.GetPreferredSize(Size.Empty).Height);
        _enter.Height = Math.Max(S(26), _enter.GetPreferredSize(Size.Empty).Height);
        int width = Math.Max(S(310), required + _layout.Padding.Horizontal);
        var content = new Size(width, _layout.GetPreferredSize(new Size(width, 0)).Height);
        _layout.Size = content;

        Size limit = workArea.Size - (Size - ClientSize);
        ClientSize = new Size(
            Math.Clamp(width + (content.Height > limit.Height ? SystemInformation.VerticalScrollBarWidth : 0), 1, Math.Max(1, limit.Width)),
            Math.Clamp(content.Height + (width > limit.Width ? SystemInformation.HorizontalScrollBarHeight : 0), 1, Math.Max(1, limit.Height)));
        if (Visible) PlaceInWorkArea(Location, workArea);
    }

    public void SetFeedback(string text)
    {
        if (IsDisposed) return;
        bool hadFeedback = _feedback.Text.Length > 0;
        _feedback.Text = text ?? "";
        bool hasFeedback = _feedback.Text.Length > 0;
        _tip.SetToolTip(_feedback, _feedback.Text);
        if (Visible && hadFeedback != hasFeedback) FitContents(Screen.FromControl(this).WorkingArea);
    }

    public void SetMatchState(bool inBattle, bool canForceEnter)
    {
        if (IsDisposed) return;
        _returnToBattle = inBattle;
        _enter.Enabled = inBattle || canForceEnter;
        _enter.Text = inBattle ? "返回对局" : "强进对局";
        _tip.SetToolTip(_enter, inBattle ? "收起应急窗口，回到游戏画面。" : "卡在匹配时，点击尝试进入对局。");
    }

    private void ApplyLiveData(IReadOnlyList<EmergencyPet> pets, int active, IReadOnlySet<int> dead, bool canSwap, bool resetSelection = false)
    {
        _reserve.Enabled = active > 0 && !dead.Contains(active);
        if (resetSelection) { _followActive = true; _petIndex = 0; SetFeedback(""); }
        bool SelectedAlive(int index) => index > 0 && !dead.Contains(index) && pets.Any(p => p.Index == index);
        // 手选后排只保留到数据确认其上场；随后恢复跟随，避免强制换宠后仍停在旧宠。
        if (!_followActive && _petIndex == active) _followActive = true;
        if (_followActive || !SelectedAlive(_petIndex))
        {
            _followActive = true;
            _petIndex = SelectedAlive(active) ? active : pets.FirstOrDefault(p => !dead.Contains(p.Index))?.Index ?? 0;
        }
        bool same = _hasLiveData && active == _lastActive && _petIndex == _lastSelection
            && canSwap == _lastCanSwap && _reserve.Checked == _lastReserve && pets.Count == _lastPets.Length
            && _lastDead.SetEquals(dead);
        for (int i = 0; same && i < pets.Count; i++)
        {
            var a = pets[i]; var b = _lastPets[i];
            same = a.Index == b.Index && a.Name == b.Name && a.Skills.Count == b.Skills.Count;
            for (int j = 0; same && j < a.Skills.Count; j++)
                same = a.Skills[j].Id == b.Skills[j].Id && a.Skills[j].Name == b.Skills[j].Name;
        }
        if (same) return;
        Rebuild(pets, active, dead, canSwap);
        // 拷贝技能列表，避免提供者原地改列表时连缓存一起变化而漏掉刷新。
        _lastPets = pets.Select(p => p with { Skills = p.Skills.ToArray() }).ToArray();
        _lastDead.Clear(); _lastDead.UnionWith(dead);
        _lastActive = active; _lastSelection = _petIndex; _lastCanSwap = canSwap;
        _lastReserve = _reserve.Checked;
        _hasLiveData = true;
        if (Visible) FitContents(Screen.FromControl(this).WorkingArea);
    }

    private void SelectPet(int index)
    {
        var (pets, active, dead, canSwap) = _data();
        if (!dead.Contains(index) && pets.Any(p => p.Index == index))
        {
            _petIndex = index;
            _followActive = index == active;
        }
        ApplyLiveData(pets, active, dead, canSwap);
    }

    private void ClickSkill(int displayedPet, int slot, ushort displayedSkill)
    {
        var (pets, active, dead, canSwap) = _data();
        ApplyLiveData(pets, active, dead, canSwap);
        var pet = pets.FirstOrDefault(p => p.Index == _petIndex);
        var skill = pet is not null && slot < pet.Skills.Count ? pet.Skills[slot] : null;
        if (pet is null || dead.Contains(pet.Index) || pet.Index != displayedPet
            || skill is null || skill.Id == 0 || skill.Id != displayedSkill)
        {
            SetFeedback("宠物或技能已变化，请确认当前列表后重新点击。");
            return;
        }
        if (_reserve.Checked)
        {
            _reserveSkill(pet.Index, skill.Id);
            return;
        }
        SetFeedback("正在提交技能请求……");
        _skill(pet.Index, skill.Id);
    }

    private void ClickSwap(Action<int> swap)
    {
        int selected = _petIndex;
        var (pets, active, dead, canSwap) = _data();
        ApplyLiveData(pets, active, dead, canSwap);
        if ((_reserve.Checked ? !_reserve.Enabled : !canSwap) || _petIndex != selected || selected == active
            || dead.Contains(selected) || !pets.Any(p => p.Index == selected))
        {
            SetFeedback("当前无法换上所选宠物，请确认出战位和存活状态。");
            return;
        }
        if (_reserve.Checked)
        {
            _reserveSwap(active, selected);
            return;
        }
        SetFeedback("正在提交换宠请求……");
        swap(selected);
    }

    private void Rebuild(IReadOnlyList<EmergencyPet> pets, int active, IReadOnlySet<int> dead, bool canSwap)
    {
        _pets.SuspendLayout();
        foreach (Control c in _pets.Controls.Cast<Control>().ToList()) c.Dispose();
        _pets.Controls.Clear();
        for (int slot = 1; slot <= 6; slot++)
        {
            var p = pets.FirstOrDefault(candidate => candidate.Index == slot);
            if (p is null)
            {
                _pets.Controls.Add(new Label { Dock = DockStyle.Fill, Margin = new Padding(S(2)), Text = $"{slot} · —",
                    ForeColor = SystemColors.GrayText, TextAlign = ContentAlignment.MiddleCenter }, (slot - 1) % 2, (slot - 1) / 2);
                continue;
            }
            bool isDead = dead.Contains(p.Index);
            var tag = p.Index == active ? "★ " : "";
            var btn = new Button
            {
                Text = $"{tag}{slot} · {p.Name}", Dock = DockStyle.Fill, Margin = new Padding(S(2)),
                UseMnemonic = false, AutoEllipsis = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                FlatStyle = FlatStyle.Flat, Enabled = !isDead,
                BackColor = p.Index == _petIndex ? Accent : SystemColors.Control,
                ForeColor = p.Index == _petIndex ? Color.White : isDead ? SystemColors.GrayText : SystemColors.ControlText,
            };
            btn.FlatAppearance.BorderColor = p.Index == _petIndex ? Accent : SystemColors.ControlDark;
            int idx = p.Index;
            btn.Click += (_, _) => SelectPet(idx);
            _tip.SetToolTip(btn, $"{p.Index} 号 {p.Name}{(isDead ? "（已阵亡）" : p.Index == active ? "（当前出战）" : "")}");
            _pets.Controls.Add(btn, (slot - 1) % 2, (slot - 1) / 2);
        }
        _pets.ResumeLayout();

        _skills.SuspendLayout();
        foreach (Control c in _skills.Controls.Cast<Control>().ToList()) c.Dispose();
        _skills.Controls.Clear();
        var pet = pets.FirstOrDefault(p => p.Index == _petIndex);
        bool can = pet is not null && !dead.Contains(_petIndex);
        string swapLabel = _reserve.Checked ? "下回合换上" : "换上";
        _swap.Text = pet is not null && _petIndex != active ? $"{swapLabel} {pet.Index} 号 · {pet.Name}" : "换宠";
        _swap.Enabled = can && (_reserve.Checked ? _reserve.Enabled : canSwap) && _petIndex != active;
        _swap.BackColor = _swap.Enabled ? Accent : TjTheme.AF(SystemColors.Control);
        _swap.ForeColor = _swap.Enabled ? Color.White : TjTheme.AT(SystemColors.GrayText);
        for (int i = 0; i < 4; i++)
        {
            var sk = pet is not null && i < pet.Skills.Count ? pet.Skills[i] : null;
            var b = new Button
            {
                Dock = DockStyle.Fill, Margin = new Padding(S(2)), FlatStyle = FlatStyle.Flat,
                Text = sk is { Id: not 0 } ? (sk.Name.Length > 0 ? sk.Name : "#" + sk.Id) : "—",
                Enabled = can && sk is { Id: not 0 },
                UseMnemonic = false, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            };
            b.FlatAppearance.BorderColor = SystemColors.ControlDark;
            if (sk is { Id: not 0 })
            {
                ushort id = sk.Id;
                int idx = _petIndex;
                int slot = i;
                b.Click += (_, _) => ClickSkill(idx, slot, id);
            }
            _skills.Controls.Add(b, i % 2, i / 2);
        }
        _skills.ResumeLayout();
        TjTheme.DarkControls(_pets);
        TjTheme.DarkControls(_skills);
    }

    private Button Big(string text, Color color, Action click)
    {
        var b = new Button
        {
            Text = text, FlatStyle = FlatStyle.Flat, BackColor = color, ForeColor = Color.White,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
        };
        b.FlatAppearance.BorderSize = 0;
        b.Click += (_, _) => click();
        return b;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _tip.Dispose();
        base.Dispose(disposing);
        if (disposing) { _boldFont?.Dispose(); _popupFont?.Dispose(); }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        // 关闭 = 收起，下次点「应急」直接再显示
        if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); return; }
        base.OnFormClosing(e);
    }
}
