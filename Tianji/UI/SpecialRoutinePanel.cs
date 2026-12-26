namespace Tianji.UI;

/// <summary>特殊压 PP 选择页；只返回选择，实际执行仍由主窗的现有例程负责。</summary>
internal sealed class SpecialRoutinePanel : UserControl
{
    private readonly Func<IReadOnlyList<RoutinePet>> _load;
    private readonly Action<SpecialRoutineSelection> _execute;
    private readonly ComboBox _mode = new() { Name = "specialMode", DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly ComboBox _pet = new() { Name = "specialPet", DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly Label _description = new();
    private readonly Label _hint = new() { Name = "specialHint" };
    private readonly Button _run = new() { Name = "specialRun", Text = "开始执行" };
    private readonly Button _reload = new() { Text = "刷新队伍" };
    private bool _loading;
    private SpecialRoutineChoice? _preferred;

    internal SpecialRoutinePanel(Func<IReadOnlyList<RoutinePet>> load, Func<Task> refresh,
        Action<SpecialRoutineSelection> execute, SpecialRoutineChoice? remembered = null)
    {
        _load = load;
        _execute = execute;
        _preferred = remembered;
        Dock = DockStyle.Fill;
        AutoScroll = true;              // 字号被放大时允许滚动，不挤压
        var title = new Label { Text = "选择专用流程和目标宠物，再开始执行。", Bounds = new(20, 15, 420, 26) };
        var modeLabel = new Label { Text = "专用流程", Bounds = new(20, 57, 70, 25), TextAlign = ContentAlignment.MiddleLeft };
        var petLabel = new Label { Text = "目标宠物", Bounds = new(20, 99, 70, 25), TextAlign = ContentAlignment.MiddleLeft };
        _mode.SetBounds(100, 57, 340, 25);
        _pet.SetBounds(100, 99, 224, 25);
        _reload.SetBounds(334, 97, 106, 29);
        _description.SetBounds(20, 141, 420, 62);
        _hint.SetBounds(20, 211, 296, 52);
        _run.SetBounds(330, 218, 110, 34);
        _description.ForeColor = _hint.ForeColor = SystemColors.GrayText;
        _mode.AccessibleName = "专用压 PP 流程";
        _pet.AccessibleName = "特殊流程目标宠物";
        Controls.AddRange([title, modeLabel, petLabel, _mode, _pet, _reload, _description, _hint, _run]);
        _mode.Items.AddRange(SpecialRoutineOption.All);
        _mode.SelectedIndexChanged += (_, _) => ReloadPets();
        _pet.SelectedIndexChanged += (_, _) =>
        {
            if (_loading) return;
            if (_mode.SelectedItem is SpecialRoutineOption opt && _pet.SelectedItem is RoutinePet pet)
                _preferred = new(opt.Kind, pet.CatchTime);
            UpdateState();
        };
        _reload.Click += async (_, _) => await refresh();
        _run.Click += (_, _) =>
        {
            if (_mode.SelectedItem is SpecialRoutineOption option && _pet.SelectedItem is RoutinePet pet &&
                option.BlockReason(pet) is null)
                _execute(new(option, pet));
        };
        _mode.SelectedItem = SpecialRoutineOption.All.FirstOrDefault(o => o.Kind == remembered?.Kind) ?? SpecialRoutineOption.All[0];
    }

    internal void ShowRefreshStatus(string message)
    {
        _hint.Text = message;
        _run.Enabled = false;
    }

    internal void ReloadPets()
    {
        if (_mode.SelectedItem is not SpecialRoutineOption option) return;
        var keep = _pet.SelectedItem as RoutinePet;
        _loading = true;
        _pet.BeginUpdate();
        try
        {
            _pet.Items.Clear();
            foreach (var pet in _load().Where(option.Matches)) _pet.Items.Add(pet);
            // 刷新按实例保留选择；同一实例挪槽也不切到另一只同名宠物。
            uint? wanted = keep?.Species == option.Species ? keep.CatchTime
                : _preferred?.Kind == option.Kind ? _preferred.CatchTime : null;
            var match = RoutinePet.FindInstance(_pet.Items.Cast<RoutinePet>(), option.Species, wanted ?? 0);
            _pet.SelectedIndex = match is not null ? _pet.Items.IndexOf(match)
                : _pet.Items.Count == 1 && !wanted.HasValue ? 0 : -1;
        }
        finally { _pet.EndUpdate(); _loading = false; }
        _description.Text = option.Description;
        UpdateState();
    }

    private void UpdateState()
    {
        _run.Enabled = false;
        if (_mode.SelectedItem is not SpecialRoutineOption option) return;
        if (_pet.SelectedItem is not RoutinePet pet)
        {
            _hint.Text = _pet.Items.Count == 0 ? "队伍中没有对应宠物，请刷新队伍。" : "请选择要操作的那只宠物。";
            return;
        }
        var reason = option.BlockReason(pet);
        _run.Enabled = reason is null;
        _hint.Text = reason ?? $"当前防控 PP：{pet.Skills.First(s => s.Id == option.Skill).Pp}。请在对局开始前执行。";
    }
}
