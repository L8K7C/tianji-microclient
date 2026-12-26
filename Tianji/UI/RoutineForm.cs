using Tianji.Core.Combat;

namespace Tianji.UI;

/// <summary>
/// 「战前微操」面板：选择宠物、技能和施放次数。
/// 执行 = 开战 0xC4340 → 换到该槽 → 技能×N（等 ack）→ 逃跑。
/// 「取消血脉」在 ADF 上无痕，只做本地开关。
/// </summary>
internal sealed class RoutineForm : ClientSurfaceForm
{
    private readonly Func<IReadOnlyList<RoutinePet>> _load;
    private readonly Func<RoutineForm, Task> _execute;
    private readonly Func<Task<bool>>? _requestRefresh;
    private readonly TabControl _tabs = new() { Bounds = new Rectangle(10, 10, 460, 300) };
    private readonly SpecialRoutinePanel _specialPanel;
    private readonly ComboBox _pet = new();
    private readonly ComboBox _skill = new();
    private readonly NumericUpDown _count = new() { Minimum = 1, Maximum = 1, TextAlign = HorizontalAlignment.Center };
    private readonly CheckBox _cancelBlood = new();
    private readonly Label _pp = new();
    private readonly Label _hint = new();
    private readonly Button _run = new();
    private readonly ToolTip _tip = ClientToolTips.Attach(new());
    private int _loading;
    private bool _refreshing;
    private CommonRoutineChoice? _commonChoice;
    public RoutinePreferences Preferences { get; private set; }

    public int Slot { get; private set; } = 1;
    public int Species { get; private set; }
    public ushort Skill { get; private set; }
    public int Rounds { get; private set; } = 1;
    public bool CancelBloodline { get; private set; }
    public SpecialRoutineSelection? SpecialSelection { get; private set; }

    public RoutineForm(Func<IReadOnlyList<RoutinePet>> load, Func<Task<bool>>? requestRefresh,
        RoutinePreferences? remembered, Func<RoutineForm, Task> execute)
    {
        _load = load;
        _execute = execute;
        _requestRefresh = requestRefresh;
        Preferences = remembered ?? new();
        _commonChoice = Preferences.Common is { Species: > 0, CatchTime: > 0, Skill: > 0 } choice ? choice : null;
        Text = "微操助手";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        ClientSize = new Size(480, 320);
        BackColor = Color.FromArgb(0xF9, 0xF9, 0xF9);
        // 固定尺寸面板：字号封顶，避免外观助手放大后文字互相压住
        AutoScaleMode = AutoScaleMode.None;
        Font = UiFont.PtCapped(UiFont.DefaultFamily, 9f, 15f);
        KeyPreview = true;
        KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape) Close(); };

        Label Caption(string text, int x, int y, int width, int height) => new()
        {
            Text = text, Bounds = new Rectangle(x, y, width, height),
            TextAlign = ContentAlignment.MiddleLeft, ForeColor = Color.FromArgb(0x33, 0x33, 0x33), Font = Font
        };

        var heading = Caption("通用技能 PP", 20, 12, 240, 26);
        heading.Font = UiFont.PtCapped(UiFont.DefaultFamily, 13f, 22f, FontStyle.Bold);
        var intro = Caption("选定出战宠物与技能，再设定施放次数。", 20, 41, 420, 20);
        intro.ForeColor = Color.FromArgb(0x66, 0x66, 0x66);

        var fields = new ClientGlassPanel
        {
            Bounds = new Rectangle(20, 73, 420, 130),
            BackColor = Color.FromArgb(0xEE, 0xEE, 0xEE)
        };

        _pet.SetBounds(88, 13, 206, 25);
        _pet.Font = Font;
        _pet.AccessibleName = "出战宠物";
        _pet.DropDownStyle = ComboBoxStyle.DropDownList;
        _pet.DropDownWidth = 320;

        var refresh = new TjButton
        {
            Text = "刷新队伍", Bounds = new Rectangle(306, 11, 98, 29), Cursor = Cursors.Hand, Font = Font
        };

        _skill.SetBounds(88, 52, 206, 25);
        _skill.Font = Font;
        _skill.AccessibleName = "施放技能";
        _skill.DropDownStyle = ComboBoxStyle.DropDownList;
        _skill.DropDownWidth = 320;

        _cancelBlood.SetBounds(306, 52, 98, 25);
        _cancelBlood.Text = "取消血脉";
        _cancelBlood.Font = Font;
        _cancelBlood.ForeColor = Color.FromArgb(0x33, 0x33, 0x33);
        _tip.SetToolTip(_cancelBlood, "仅对本次微操生效。");

        _count.SetBounds(88, 91, 80, 25);
        _count.Font = Font;
        _count.AccessibleName = "施放次数";
        _pp.SetBounds(182, 91, 220, 25);
        _pp.Font = Font;
        _pp.TextAlign = ContentAlignment.MiddleLeft;
        _pp.ForeColor = Color.FromArgb(0x66, 0x66, 0x66);

        _run.Text = "开始执行";
        _run.SetBounds(330, 218, 110, 34);
        _run.Cursor = Cursors.Hand;
        _run.Font = Font;
        _run.FlatStyle = FlatStyle.Flat;
        _run.FlatAppearance.BorderColor = Color.FromArgb(0xB2, 0x8B, 0x45);
        _run.BackColor = TjTheme.Dark ? Color.FromArgb(0x4F, 0x3D, 0x24) : Color.FromArgb(0xD8, 0xB3, 0x6A);
        _run.ForeColor = TjTheme.Dark ? Color.FromArgb(0xF3, 0xDC, 0xAE) : Color.FromArgb(0x30, 0x24, 0x13);
        _run.UseVisualStyleBackColor = false;

        _hint.SetBounds(20, 212, 296, 46);
        _hint.TextAlign = ContentAlignment.MiddleLeft;
        _hint.ForeColor = Color.FromArgb(0x66, 0x66, 0x66);
        _hint.Font = UiFont.Pt("Microsoft YaHei UI", 8.5f);

        fields.Controls.AddRange(new Control[]
        {
            Caption("出战宠物", 14, 13, 70, 25), _pet, refresh,
            Caption("施放技能", 14, 52, 70, 25), _skill, _cancelBlood,
            Caption("施放次数", 14, 91, 70, 25), _count, _pp
        });
        Controls.AddRange(new Control[] { heading, intro, fields, _hint, _run });

        _pet.SelectedIndexChanged += (_, _) =>
        {
            if (_loading != 0) return;
            _commonChoice = null;
            _count.Value = 1;
            _cancelBlood.Checked = false;
            FillSkills();
        };
        _skill.SelectedIndexChanged += (_, _) => { if (_loading == 0) ApplySkill(); };
        refresh.Click += async (_, _) => await RefreshTeamAsync();
        _run.Click += async (_, _) => await ExecuteAsync();

        var common = new TabPage("通用技能 PP") { BackColor = BackColor };
        common.Controls.AddRange(Controls.Cast<Control>().ToArray());
        var special = new TabPage("特殊宠物防控 PP") { BackColor = BackColor };
        _specialPanel = new SpecialRoutinePanel(load, RefreshTeamAsync, async selection =>
        {
            SpecialSelection = selection;
            Preferences = Preferences with { SpecialTab = true, Special = new(selection.Option.Kind, selection.Pet.CatchTime) };
            await RunSelectionAsync();
        }, Preferences.Special);
        special.Controls.Add(_specialPanel);
        _tabs.TabPages.AddRange([common, special]);
        _tabs.SelectedIndexChanged += (_, _) =>
        {
            if (_tabs.SelectedTab == special) _specialPanel.ReloadPets();
            else Reload();
        };
        ClientTransition.HookTabs(_tabs);
        Controls.Add(_tabs);
        Reload();
        if (Preferences.SpecialTab) _tabs.SelectedTab = special;
    }

    internal async Task RefreshTeamAsync()
    {
        if (_requestRefresh is null || _refreshing || !_tabs.Enabled || IsDisposed || Disposing) return;
        _refreshing = true;
        _tabs.Enabled = false;
        const string waiting = "正在刷新队伍…";
        _hint.Text = waiting;
        _specialPanel.ShowRefreshStatus(waiting);
        bool fresh = false;
        string failure = "未收到背包更新，请稍后点「刷新队伍」。";
        try { fresh = await _requestRefresh(); }
        catch (Exception ex) { failure = "刷新队伍失败：" + ex.Message; }
        finally
        {
            _refreshing = false;
            if (!IsDisposed && !Disposing)
            {
                _tabs.Enabled = true;
                Reload(fresh ? "队伍已刷新。" : failure);
                _specialPanel.ReloadPets();
                if (!fresh)
                {
                    _hint.Text = failure;
                    _specialPanel.ShowRefreshStatus(failure);
                }
            }
        }
    }

    private void Reload(string? note = null)
    {
        var current = _pet.SelectedItem as RoutinePet;
        if (current is not null && _skill.SelectedItem is RoutineSkill currentSkill)
            _commonChoice = new(current.Species, current.CatchTime, currentSkill.Id, (int)_count.Value, _cancelBlood.Checked);
        var pets = _load() ?? Array.Empty<RoutinePet>();
        _loading++;
        try
        {
            _pet.BeginUpdate();
            _pet.Items.Clear();
            foreach (var p in pets) _pet.Items.Add(p);
            _pet.EndUpdate();

            if (pets.Count == 0)
            {
                _skill.Items.Clear();
                ClearSkillState("当前没有队伍数据，请点「刷新队伍」。");
                return;
            }

            if (_commonChoice is { } saved)
            {
                var match = saved.CatchTime == 0 && current is not null
                    ? pets.FirstOrDefault(p => p.Slot == current.Slot && p.Species == current.Species)
                    : RoutinePet.FindInstance(pets, saved.Species, saved.CatchTime);
                _pet.SelectedItem = match;
                if (match is null)
                {
                    _skill.Items.Clear();
                    _cancelBlood.Checked = false;
                    ClearSkillState("上次选择的宠物不在当前队伍，请重新选择。");
                    return;
                }
            }
            else _pet.SelectedIndex = 0;
        }
        finally { _loading--; }

        FillSkills(_commonChoice?.Skill ?? 0);
        if (_commonChoice is { } restored && _skill.SelectedItem is RoutineSkill)
        {
            _count.Value = Math.Clamp(restored.Count, 1, (int)_count.Maximum);
            _cancelBlood.Checked = restored.CancelBloodline;
        }
        if (note is not null && _run.Enabled) _hint.Text = note;
    }

    private void FillSkills(ushort keep = 0)
    {
        _loading++;
        try
        {
            _skill.BeginUpdate();
            _skill.Items.Clear();
            var pet = _pet.SelectedItem as RoutinePet;
            if (pet is not null)
                foreach (var s in pet.Skills) _skill.Items.Add(s);
            _skill.EndUpdate();

            if (_skill.Items.Count == 0)
            {
                ClearSkillState("当前宠物暂无可选技能，请更换宠物或刷新队伍。");
                return;
            }

            int idx = keep == 0 ? 0 : -1;
            if (keep != 0)
                for (int i = 0; i < _skill.Items.Count; i++)
                    if (((RoutineSkill)_skill.Items[i]!).Id == keep) { idx = i; break; }
            _skill.SelectedIndex = idx;
            if (idx < 0)
            {
                ClearSkillState("上次选择的技能已更换，请重新选择技能。");
                _skill.Enabled = true;
                _cancelBlood.Checked = false;
                return;
            }
        }
        finally { _loading--; }

        ApplySkill();
    }

    private void ApplySkill()
    {
        if (_skill.SelectedItem is not RoutineSkill s) return;
        int species = (_pet.SelectedItem as RoutinePet)?.Species ?? 0;
        _skill.Enabled = true;
        _count.Enabled = _run.Enabled = s.Pp != 0;
        _count.Maximum = MicroSkillPolicy.MaxCasts(species, s.Id, s.Pp);
        _pp.Text = s.Pp < 0 ? "剩余 PP 未知"
            : s.PpMax > 0 ? $"剩余 PP  {s.Pp} / {s.PpMax}" : $"剩余 PP  {s.Pp}";
        _hint.Text = s.Pp == 0 ? "当前技能 PP 已耗尽，请选择其他技能。"
            : MicroSkillPolicy.IsXikeliDance(species, s.Id) ? "妙舞凝睇可连用 3 次，按回合结算核对 PP。"
            : "请在对局开始前执行。";
    }

    private void ClearSkillState(string hint)
    {
        _skill.Enabled = _count.Enabled = _run.Enabled = false;
        _count.Maximum = 1;
        _pp.Text = "剩余 PP  —";
        _hint.Text = hint;
    }

    private async Task ExecuteAsync()
    {
        if (_pet.SelectedItem is not RoutinePet p || _skill.SelectedItem is not RoutineSkill s || s.Pp == 0) return;
        SpecialSelection = null;
        Slot = p.Slot;
        Species = p.Species;
        Skill = s.Id;
        Rounds = (int)_count.Value;
        CancelBloodline = _cancelBlood.Checked;
        Preferences = Preferences with { SpecialTab = false, Common = p.CatchTime == 0 ? null
            : new(p.Species, p.CatchTime, s.Id, Rounds, CancelBloodline) };
        await RunSelectionAsync();
    }

    private async Task RunSelectionAsync()
    {
        string title = Text;
        Text = title + " · 执行中";
        _tabs.Enabled = false;
        try { await _execute(this); }
        finally
        {
            if (!IsDisposed && !Disposing)
            {
                Text = title;
                _tabs.Enabled = true;
                Reload();
                _specialPanel.ReloadPets();
            }
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _tip.Dispose();
        base.Dispose(disposing);
    }
}
