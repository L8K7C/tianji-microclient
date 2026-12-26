using Tianji.Core.Combat;

namespace Tianji.UI;

internal sealed class PlanEditorDialog : ClientSurfaceForm
{
    private readonly GameForm _host;
    private readonly ListView _steps = new() { View = View.Details, FullRowSelect = true, MultiSelect = false, HideSelection = false };
    private readonly ListBox _saved = new();
    private readonly TextBox _name = new();
    private readonly NumericUpDown _boss = new() { Minimum = 1, Maximum = uint.MaxValue - 1, Value = 800501 };
    private readonly CheckBox _bossOn = new() { Text = "生效" };
    private readonly CheckBox _record = new() { Text = "记录操作" };
    private readonly CheckBox _recordBag = new() { Text = "记录背包操作", Checked = true };
    private readonly Label _status = new() { AutoEllipsis = true };
    private readonly PictureBox[] _required = new PictureBox[6];
    private readonly ToolTip _petTip = ClientToolTips.Attach(new());
    private readonly HashSet<int> _requestedPortraits = new();
    private readonly System.Windows.Forms.Timer _portraitPoll = new() { Interval = 250 };
    private int[] _requiredSpecies = new int[6];
    private long _portraitPollUntil;
    private readonly float _layoutScale;
    private readonly Font _layoutFont;
    private readonly Button _run;
    private readonly System.Windows.Forms.Timer _poll = new() { Interval = 125 };
    private LivePlanRecorder? _recorder;
    private CustomPlan? _loaded;
    private bool _pending;
    private bool _openingRecorder;
    private bool _busy;

    public PlanEditorDialog(GameForm host, float preferredScale, Size workingArea)
    {
        _host = host;
        const int width = 796, height = 397;
        _layoutScale = Math.Clamp(Math.Min(preferredScale, Math.Min(
            (workingArea.Width - 24f) / width, (workingArea.Height - 64f) / height)), 0.5f, 2f);
        _layoutFont = new Font(TjTheme.Ui.FontFamily, TjTheme.Ui.SizeInPoints * 96f / 72f * _layoutScale,
            TjTheme.Ui.Style, GraphicsUnit.Pixel);
        Text = "天机 · 自定义方案制作";
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        AutoScaleMode = AutoScaleMode.None;
        ShowInTaskbar = false;
        MaximizeBox = false;
        MinimizeBox = false;
        ClientSize = new Size(Px(width), Px(height));
        Font = _layoutFont;
        BackColor = TjTheme.Pane;

        Place(_steps, 12, 12, 413, 280);
        _steps.Columns.Add("操作类型", Px(98));
        _steps.Columns.Add("具体内容", Px(295));
        var stepMenu = new ThemedContextMenuStrip();
        stepMenu.Items.Add("删除该操作", null, (_, _) =>
        {
            if (_pending || _busy || _steps.SelectedItems.Count == 0) return;
            _steps.SelectedItems[0].Remove();
            ShowRequirements();
        });
        stepMenu.Items.Add(new ToolStripSeparator());
        for (int i = 1; i <= 6; i++)
        {
            int slot = i;
            var petMenu = new ToolStripMenuItem($"{slot} 号宠物");
            petMenu.DropDownItems.Add("卸血脉", null, (_, _) => AddBloodStep(slot, 4));
            petMenu.DropDownItems.Add("脱装备", null, async (_, _) => await AddUnequipStepsAsync(slot));
            stepMenu.Items.Add(petMenu);
        }
        _steps.ContextMenuStrip = stepMenu;

        Caption("小火龙模拟 BOSS", 440, 12, 167);
        Caption("BOSS 编号", 440, 42, 74);
        Place(_boss, 518, 37, 91, 26);
        Place(_bossOn, 440, 69, 62, 24);
        AddButton("去天空城", 509, 66, 100, _host.JumpToSkyCity);
        Place(_record, 440, 110, 165, 24);
        Place(_recordBag, 440, 137, 165, 24);
        _boss.ValueChanged += (_, _) => { if (_bossOn.Checked) ApplyBoss(); };
        _bossOn.CheckedChanged += (_, _) => ApplyBoss();
        _record.CheckedChanged += async (_, _) => await ChangeRecordingAsync();
        _recordBag.CheckedChanged += (_, _) => { if (_recorder is not null) _recorder.RecordBag = _recordBag.Checked; };

        Caption("方案命名", 440, 175, 165);
        Place(_name, 440, 197, 169, 26);
        AddButton("清空操作", 440, 231, 81, ClearSteps);
        AddButton("保存方案", 528, 231, 81, SavePlan);
        var refresh = AddButton("刷新背包", 440, 265, 169, () => { });
        refresh.Click += async (_, _) =>
        {
            bool ok = await _host.RefreshCustomPlanTeamAsync() is not null;
            if (IsDisposed) return;
            _status.Text = ok ? "已刷新背包。" : "未收到背包数据，先回到游戏场景。";
            ShowRequirements();
        };

        Caption("现有方案", 624, 12, 158);
        _saved.IntegralHeight = false;
        Place(_saved, 624, 35, 160, 258);
        _saved.SelectedIndexChanged += (_, _) => ShowRequirements();
        _saved.DoubleClick += (_, _) => LoadSelected();
        var plansMenu = new ThemedContextMenuStrip();
        plansMenu.Items.Add("载入方案", null, (_, _) => LoadSelected());
        plansMenu.Items.Add("删除方案", null, (_, _) => DeletePlan());
        _saved.ContextMenuStrip = plansMenu;

        Caption("方案所需宠物", 12, 320, 92);
        for (int i = 0; i < _required.Length; i++)
        {
            int slot = i + 1;
            var bloodMenu = new ThemedContextMenuStrip();
            bloodMenu.Items.Add("加入卸血脉步骤", null, (_, _) => AddBloodStep(slot, 4));
            for (uint blood = 0; blood < 3; blood++)
            {
                uint index = blood;
                bloodMenu.Items.Add($"加入携带血脉 {blood + 1} 步骤", null, (_, _) => AddBloodStep(slot, index));
            }
            _required[i] = new PictureBox
            {
                BorderStyle = BorderStyle.FixedSingle, SizeMode = PictureBoxSizeMode.Zoom, ContextMenuStrip = bloodMenu,
            };
            FormClosed += (_, _) => bloodMenu.Dispose();
            Place(_required[i], 107 + i * 69, 310, 44, 44);
        }
        var verify = AddButton("校验阵容", 536, 317, 110, () => { });
        verify.Click += async (_, _) => await VerifyAsync();
        _run = AddButton("执行所选方案", 652, 317, 132, () => { });
        _run.Click += async (_, _) => await ExecuteAsync();
        Place(_status, 12, 366, 770, 22);

        _poll.Tick += (_, _) => ReadRecording();
        _portraitPoll.Tick += (_, _) => RefreshPortraits();
        FormClosing += (_, e) =>
        {
            ReadRecording();
            if (e.CloseReason == CloseReason.UserClosing && _busy) { e.Cancel = true; return; }
            if (e.CloseReason == CloseReason.UserClosing && !ConfirmDiscard()) e.Cancel = true;
        };
        FormClosed += (_, _) =>
        {
            _poll.Dispose();
            _recorder?.Dispose();
            _host.SetPlanBoss(0);
            stepMenu.Dispose();
            plansMenu.Dispose();
        };
        ReloadSaved();
        ShowRequirements();
        _status.Text = "选好 BOSS 并勾选生效，然后去天空城点小火龙。";
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        // 尺寸和像素字体在创建窗口时已一起换算，跨屏时保持布局。
        e.Cancel = true;
        base.OnDpiChanged(e);
    }

    private int Px(int value) => (int)Math.Round(value * _layoutScale);

    private void Place(Control control, int x, int y, int w, int h)
    {
        control.SetBounds(Px(x), Px(y), Px(x + w) - Px(x), Px(y + h) - Px(y));
        Controls.Add(control);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _portraitPoll.Dispose();
            _petTip.Dispose();
        }
        base.Dispose(disposing);
        if (disposing) _layoutFont.Dispose();
    }

    private void Caption(string text, int x, int y, int width) =>
        Place(new Label { Text = text }, x, y, width, 21);

    private Button AddButton(string text, int x, int y, int width, Action click)
    {
        var button = new Button { Text = text };
        button.Click += (_, _) => click();
        Place(button, x, y, width, 28);
        return button;
    }

    private void ApplyBoss()
    {
        if (!_bossOn.Checked) { _host.SetPlanBoss(0); return; }
        if (!_host.SetPlanBoss((uint)_boss.Value))
        {
            _bossOn.Checked = false;
            _status.Text = "请在非战斗场景操作，并先关闭娱乐助手的模拟对战。";
            return;
        }
        _status.Text = $"已设置 BOSS {(uint)_boss.Value}。去天空城点小火龙。";
    }

    internal void ResetBoss()
    {
        if (!_bossOn.Checked) return;
        _bossOn.Checked = false;
        _status.Text = "游戏连接已切换。请重新勾选 BOSS 生效。";
    }

    private async Task ChangeRecordingAsync()
    {
        if (!_record.Checked)
        {
            ReadRecording();
            if (_recorder is not null && _pending)
            {
                _record.Checked = true;
                _status.Text = "等待本场结算或背包回执后再停止录制。";
                return;
            }
            _recorder?.Dispose();
            _recorder = null;
            _pending = false;
            _poll.Stop();
            return;
        }
        if (_openingRecorder || _recorder is not null) return;
        _openingRecorder = true;
        _record.Enabled = false;
        _status.Text = "正在读取背包…";
        LivePlanRecorder? recorder = null;
        try
        {
            recorder = await _host.BeginPlanRecordingAsync(this, _recordBag.Checked);
            if (IsDisposed || !_record.Checked) { recorder?.Dispose(); return; }
            if (recorder is null)
            {
                _record.Checked = false;
                _status.Text = "请在脱战并收到背包数据后开始录制。";
                return;
            }
            _recorder = recorder;
            recorder.RecordBag = _recordBag.Checked;
            _poll.Start();
            _status.Text = recorder.CanObserveBlood ? "正在录制。回到游戏操作即可。"
                : "正在录制。血脉网页未挂接，可右键宠物槽加入血脉步骤。";
        }
        finally
        {
            _openingRecorder = false;
            if (!IsDisposed) _record.Enabled = true;
        }
    }

    private void ReadRecording()
    {
        if (_recorder is not { } recorder) return;
        var (rows, status, pending) = recorder.Drain();
        foreach (var row in rows) AddStep(row);
        _pending = pending;
        if (rows.Length != 0) ShowRequirements();
        if (status is not null) _status.Text = status;
        if (!recorder.Connected)
        {
            _recorder = null;
            recorder.Dispose();
            _record.Checked = false;
            _status.Text = "连接或账号已变化，录制已停止。";
        }
    }

    private PlanStep[] Steps() => _steps.Items.Cast<ListViewItem>().Select(row => (PlanStep)row.Tag!).ToArray();

    private void AddStep(PlanStep step)
    {
        var row = new ListViewItem(new[] { step.Kind, step.Detail }) { Tag = step };
        _steps.Items.Add(row);
        row.EnsureVisible();
    }

    private void AddBloodStep(int slot, uint index)
    {
        ReadRecording();
        if (ResolveStepPet(slot) is not { } pet) return;
        BeginEditingSelectedPlan();
        var op = new PlanOp(PlanAction.Blood, slot, pet.Species, index, CatchTime: pet.CatchTime);
        AddStep(op.ToStep($"【{_host.CustomSpeciesLabel(pet.Species)}】{op.Kind}" + (index == 4 ? "" : $" {index + 1}")));
        ShowRequirements();
    }

    private TeamPet? ResolveStepPet(int slot)
    {
        if (_busy || _pending) { _status.Text = "请先等当前操作结束。"; return null; }
        var actual = _host.CustomPlanTeam();
        var rows = Steps();
        var plan = rows.Length > 0
            ? new CustomPlan(_name.Text, (uint)_boss.Value, Pets: _loaded?.Pets, Steps: rows)
            : SelectedPlan();
        TeamPet? target;
        if (plan?.Steps is { Length: > 0 })
        {
            string error = PlanOp.AlignTeam(plan, actual, out var roster, out var operations);
            if (error.Length > 0) { _status.Text = error; return null; }
            foreach (var op in operations.Where(op => op.Action == PlanAction.BagSwap))
                (roster[op.Slot - 1], roster[(int)op.Value - 1]) = (roster[(int)op.Value - 1], roster[op.Slot - 1]);
            target = roster.ElementAtOrDefault(slot - 1);
        }
        else target = actual.FirstOrDefault(p => p.Slot == slot);
        var current = target is null ? null : actual.FirstOrDefault(p =>
            p.Species == target.Species && p.CatchTime != 0 && p.CatchTime == target.CatchTime);
        if (current is not null && _host.CustomBloodStepPet(current.Slot) is { } checkedPet &&
            checkedPet.Species == current.Species && checkedPet.CatchTime == current.CatchTime) return checkedPet;
        _status.Text = "请在脱战后刷新背包，确认该槽位的宠物。";
        return null;
    }

    private void BeginEditingSelectedPlan()
    {
        if (_steps.Items.Count != 0 || SelectedPlan() is not { } plan) return;
        _loaded = plan;
        if (string.IsNullOrWhiteSpace(_name.Text)) _name.Text = plan.Name;
        foreach (var step in plan.Steps ?? Array.Empty<PlanStep>())
            if (step is not null) AddStep(step);
    }

    private async Task AddUnequipStepsAsync(int slot)
    {
        ReadRecording();
        if (ResolveStepPet(slot) is not { } pet) return;
        var basis = Steps();
        var selected = _saved.SelectedItem as string;
        _status.Text = "正在读取这只宠物的装备…";
        var items = await _host.ReadCustomPlanEquipsAsync(pet);
        if (IsDisposed) return;
        ReadRecording();
        if (!basis.SequenceEqual(Steps()) || selected != (_saved.SelectedItem as string) ||
            ResolveStepPet(slot) is not { } current || current.Species != pet.Species || current.CatchTime != pet.CatchTime)
        {
            _status.Text = "方案或背包已变化，请重新选择宠物。";
            return;
        }
        if (items is not { Length: > 0 })
        {
            _status.Text = items is null ? "未能确认装备清单。" : "这只宠物当前没有穿戴装备。";
            return;
        }
        BeginEditingSelectedPlan();
        foreach (var item in items)
        {
            var op = new PlanOp(PlanAction.Unequip, slot, pet.Species, item.ServerId, item.Uid, pet.CatchTime);
            AddStep(op.ToStep($"【{_host.CustomSpeciesLabel(pet.Species)}】卸下【{item.Name}】"));
        }
        ShowRequirements();
        _status.Text = $"已加入 {items.Length} 条脱装备步骤。";
    }

    private void ShowRequirements()
    {
        if (IsDisposed || Disposing) return;
        var steps = Steps();
        var plan = steps.Length == 0 ? SelectedPlan() : null;
        _requiredSpecies = PlanOp.RequiredSpecies(steps.Length == 0 ? plan?.Steps ?? Array.Empty<PlanStep>() : steps,
            plan?.BossId ?? (uint)_boss.Value);
        for (int i = 0; i < _required.Length; i++)
        {
            int species = _requiredSpecies[i];
            var box = _required[i];
            if (box.Tag is not int prior || prior != species) box.Image = null;
            box.Tag = species;
            _petTip.SetToolTip(box, species > 0 ? $"{i + 1} 号位 · {_host.CustomSpeciesLabel(species)}" : $"{i + 1} 号位 · 随意");
            if (species > 0 && _requestedPortraits.Add(species))
            {
                _host.CustomPlanPortrait(species, fetch: true);
                _portraitPollUntil = Environment.TickCount64 + 13_000;
            }
        }
        RefreshPortraits();
    }

    private void RefreshPortraits()
    {
        bool missing = false;
        for (int i = 0; i < _required.Length; i++)
        {
            int species = _requiredSpecies[i];
            var box = _required[i];
            if (species <= 0 || box.Image is not null) continue;
            string? file = _host.CustomPlanPortrait(species, fetch: false);
            box.Image = PetAssistantPanel.Avatar(file, Math.Min(box.ClientSize.Width, box.ClientSize.Height) - 2);
            missing |= box.Image is null;
        }
        _portraitPoll.Enabled = missing && Environment.TickCount64 < _portraitPollUntil;
    }

    private bool ConfirmDiscard() => _steps.Items.Count == 0 ||
        ClientMessageBox.Show(this, "放弃当前操作列表？", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question,
            MessageBoxDefaultButton.Button2) == DialogResult.Yes;

    private void ClearSteps()
    {
        ReadRecording();
        if (_pending) { _status.Text = "等本场和背包回包结束后再清空。"; return; }
        if (!ConfirmDiscard()) return;
        _steps.Items.Clear();
        _loaded = null;
        ShowRequirements();
        _status.Text = "已清空操作。";
    }

    private CustomPlan? SelectedPlan() =>
        _saved.SelectedItem is string name ? CustomPlan.Load(name) : null;

    private void ReloadSaved(string? selected = null)
    {
        _saved.Items.Clear();
        _saved.Items.AddRange(CustomPlan.List());
        if (selected is not null) _saved.SelectedItem = selected;
    }

    private void LoadSelected()
    {
        ReadRecording();
        if (_pending || _busy) { _status.Text = "请先等当前操作结束。"; return; }
        if (SelectedPlan() is not { } plan || !ConfirmDiscard()) return;
        _record.Checked = false;
        _steps.Items.Clear();
        _loaded = plan;
        _name.Text = plan.Name;
        foreach (var step in plan.Steps ?? Array.Empty<PlanStep>())
            if (step is not null) AddStep(step);
        ShowRequirements();
        _status.Text = $"已载入方案「{plan.Name}」。";
    }

    private void SavePlan()
    {
        ReadRecording();
        if (_pending) { _status.Text = "等本场和背包回包结束后再保存。"; return; }
        var steps = Steps();
        if (steps.Length == 0) { _status.Text = "先在游戏里录制操作。"; return; }
        var name = _name.Text.Trim();
        if (!string.Equals(name, _loaded?.Name, StringComparison.OrdinalIgnoreCase) &&
            CustomPlan.List().Contains(name, StringComparer.OrdinalIgnoreCase) &&
            ClientMessageBox.Show(this, "覆盖同名方案？", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question,
                MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        uint boss = steps.Select(step => PlanOp.Read(step, (uint)_boss.Value)).FirstOrDefault(op => op?.Action == PlanAction.Start)?.Value
            ?? (uint)_boss.Value;
        if (!PlanOp.HasCompleteBattles(steps, boss))
        {
            _status.Text = "有对局未录到结算，请重录或删除未完成的对局。";
            return;
        }
        var plan = new CustomPlan(name, boss, _bossOn.Checked, _record.Checked, _recordBag.Checked, _loaded?.Pets, steps);
        string error = plan.Save();
        if (error.Length != 0) { _status.Text = error; return; }
        _steps.Items.Clear();
        _name.Clear();
        _loaded = null;
        ReloadSaved(name);
        ShowRequirements();
        _status.Text = $"方案「{name}」保存成功。";
    }

    private void DeletePlan()
    {
        if (_saved.SelectedItem is not string name || ClientMessageBox.Show(this, $"删除「{name}」？", Text,
            MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        string error = CustomPlan.Delete(name);
        ReloadSaved();
        ShowRequirements();
        _status.Text = error.Length == 0 ? $"已删除「{name}」。" : error;
    }

    private async Task VerifyAsync()
    {
        if (SelectedPlan() is not { } plan) { _status.Text = "先从右边选择方案。"; return; }
        var team = await _host.RefreshCustomPlanTeamAsync();
        if (IsDisposed || _busy || !string.Equals(_saved.SelectedItem as string, plan.Name, StringComparison.OrdinalIgnoreCase)) return;
        if (team is null) { _status.Text = "未收到背包数据。"; return; }
        string error = PlanOp.AlignTeam(plan, team, out var arranged, out _);
        _status.Text = error.Length > 0 ? error : GameForm.SamePlanRoster(team, arranged) ? "阵容和技能校验通过。"
            : "阵容校验通过。执行时会调整站位，结束后归位。";
    }

    private async Task ExecuteAsync()
    {
        if (_busy) { _host.StopCustomRoutine(); _status.Text = "正在收尾…"; return; }
        ReadRecording();
        if (_pending || _openingRecorder) { _status.Text = "请先等当前操作结束。"; return; }
        if (SelectedPlan() is not { } plan) { _status.Text = "先从右边选择方案。"; return; }
        _record.Checked = false;
        _busy = true;
        var disabled = Controls.Cast<Control>().Where(control => control.Enabled && control != _run && control != _status).ToArray();
        foreach (var control in disabled) control.Enabled = false;
        _run.Text = "停止执行";
        _status.Text = "正在核对背包并执行…";
        try
        {
            var result = await _host.RunCustomPlanAsync(plan);
            if (!IsDisposed) _status.Text = result;
        }
        finally
        {
            _busy = false;
            if (!IsDisposed)
            {
                foreach (var control in disabled) control.Enabled = true;
                _run.Text = "执行所选方案";
            }
        }
    }
}
