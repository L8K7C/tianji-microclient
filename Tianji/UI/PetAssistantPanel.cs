using System.Drawing;
using System.Windows.Forms;
using Tianji.Core.Combat;
using Tianji.Core.Pet;

namespace Tianji.UI;

public sealed record PetOption(int Id, string Name, int Slot = 0, uint CatchTime = 0)
{
    public string SlotLabel => Slot > 0 ? $"{Slot}. {Name}" : Name;
    public override string ToString() => Id > 0 ? $"{Id}. {Name}" : Name;
}

/// <summary>宠物助手：亲密培养面板（先做 UI，协议由 SpiritTrainClient 接）。</summary>
internal sealed class PetAssistantPanel : UserControl
{
    private float _ui = 1f;
    private readonly ComboBox _pet = new();
    private readonly Button _get = new();
    private readonly CheckBox _autoForget = new();
    private readonly CheckBox _autoBuy = new();
    private readonly Button _forget = new();
    private readonly Button _start = new();
    private readonly Button _stop = new();

    private readonly ComboBox _foodType = new();
    private readonly ComboBox _foodItem = new();
    private readonly NumericUpDown _foodCount = new();
    private readonly ComboBox _healthType = new();
    private readonly ComboBox _healthItem = new();
    private readonly NumericUpDown _healthCount = new();
    private readonly ComboBox _activityType = new();
    private readonly ComboBox _activityItem = new();
    private readonly NumericUpDown _activityCount = new();

    private readonly ComboBox _target = new();
    private readonly CheckBox _recommend = new();
    private readonly ComboBox _atk = new();
    private readonly ComboBox _ma = new();
    private readonly ComboBox _hp = new();
    private readonly ComboBox _def = new();
    private readonly ComboBox _md = new();
    private static readonly string[] StatValues = { "0", "10", "20" };

    private readonly List<PetOption> _petOptions = new();
    private readonly List<Button> _subTabs = new();

    public event Action? GetRequested;
    public event Action? StartRequested;
    public event Action? StopRequested;
    public event Action? ForgetRequested;
    public event Action? TalentStartRequested;
    public event Action? TalentBagRequested;
    public event Action? TalentStopRequested;
    public event Action? TalentPetChanged;

    public PetOption? SelectedPet => _pet.SelectedItem as PetOption;
    public int TargetIndex => Math.Max(0, _target.SelectedIndex);
    public int FoodCount => (int)_foodCount.Value;
    public int HealthCount => (int)_healthCount.Value;
    public int ActivityCount => (int)_activityCount.Value;
    public bool AutoBuy => _autoBuy.Checked;
    public bool AutoForget => _autoForget.Checked;
    public string? FoodItemName => _foodItem.SelectedItem as string;
    public string? HealthItemName => HealthItemIndex == 2 ? _healthItem.SelectedItem as string : null;
    public string? ActivityItemName => ActivityItemIndex == 2 ? _activityItem.SelectedItem as string : null;
    public long FoodItemId => ItemId(FoodItemName);
    public long HealthItemId => ItemId(HealthItemName);
    public long ActivityItemId => ItemId(ActivityItemName);
    public int FoodItemIndex => ItemIndex(FoodItemName);
    public int HealthItemIndex => _healthType.SelectedIndex;
    public int ActivityItemIndex => _activityType.SelectedIndex;
    /// <summary>cmd=1 的 type。表里没有的道具返回 -1（未实测，不发送）。</summary>
    public int FoodItemType => ItemType(FoodItemName);
    public int HealthItemType => ItemType(HealthItemName);
    public int ActivityItemType => ItemType(ActivityItemName);
    private static int StatOf(ComboBox box) => box.SelectedIndex switch { 1 => 10, 2 => 20, _ => 0 };
    private static void SetStat(ComboBox box, int value)
    {
        // ApplyRecommendation 可能在 BuildTarget 之前被触发（勾选框事件），此时下拉还没有项。
        if (box.Items.Count == 0) box.Items.AddRange(StatValues);
        box.SelectedIndex = value >= 20 ? 2 : value >= 10 ? 1 : 0;
    }

    public int Atk => StatOf(_atk);
    public int Ma => StatOf(_ma);
    public int Hp => StatOf(_hp);
    public int Def => StatOf(_def);
    public int Md => StatOf(_md);

    // ---- 天赋改造 ----
    public PetOption? TalentPet => _talentPet.SelectedItem as PetOption;
    public string? TalentItemName => _talentItem.SelectedItem as string;
    public int TalentLimit => (int)_talentLimit.Value;
    public int TalentCooldown => (int)_talentCool.Value;
    public int[] TalentLo => _talentLo.Select(n => (int)n.Value).ToArray();
    public int[] TalentHi => _talentHi.Select(n => (int)n.Value).ToArray();

    // id / index / type 全部来自 SpiritTrainClient.Items（真机实测表），这里不再抄第二份。
    private static long ItemId(string? name) => SpiritTrainClient.ItemByName(name)?.Id ?? 0;
    private static int ItemIndex(string? name) => SpiritTrainClient.ItemByName(name)?.Index ?? 0;
    private static int ItemType(string? name) => SpiritTrainClient.ItemByName(name)?.Type ?? -1;
    private readonly ComboBox _talentPet = new();
    private readonly ComboBox _talentItem = new();
    private readonly NumericUpDown _talentLimit = new();
    private readonly NumericUpDown _talentCool = new();
    private readonly NumericUpDown[] _talentLo = new NumericUpDown[6];
    private readonly NumericUpDown[] _talentHi = new NumericUpDown[6];
    private readonly Label[] _talentNow = new Label[6];
    private const int HappyBeanTalentDefault = 10;
    private readonly bool[] _talentCustomLo = new bool[6];
    private bool _updatingTalentDefaults;
    // 界面按行排列。索引仍对应改造目标和游戏回执使用的顺序。
    private static readonly (int Index, string Name)[] TalentDisplayStats =
        { (5, "精力"), (0, "物攻"), (1, "物抗"), (2, "魔攻"), (3, "魔抗"), (4, "速度") };
    private readonly Button _talentStart = new();
    private readonly Button _talentStop = new();
    private readonly ComboBox _effortPet = new();
    private readonly Button _effortApply = new();
    private readonly Button _effortRefresh = new();
    private readonly TextBox[] _effortNow = new TextBox[6];
    private readonly NumericUpDown[] _effortTarget = new NumericUpDown[6];
    private Label? _effortPreview;
    private TeamPet? _effortCurrent;
    private bool _effortBusy, _updatingEffort, _bindingEffortPets;
    private bool _effortBagReading;
    private string _effortBagStatus = "请先刷新背包";

    public event Action? EffortShown;
    public event Action? EffortBagRequested;
    public event Action? EffortPetChanged;
    public event Action? EffortApplyRequested;
    public PetOption? EffortPet => _effortPet.SelectedItem as PetOption;
    public bool EffortVisible => Visible && !_teamMode && _lastSub == 2;
    public int[] EffortTargets => _effortTarget.Select(n => (int)n.Value).ToArray();
    private readonly List<GroupBox> _intimacyGroups = new();
    private readonly List<GroupBox> _talentGroups = new();
    private readonly List<GroupBox> _effortGroups = new();
    private readonly Label _placeholder = new();

    private Button? _secPoint, _secTeam;
    private readonly List<GroupBox> _teamGroups = new();
    private readonly ComboBox _teamPlan = new();
    private readonly TextBox _teamName = new();
    private readonly CheckBox _teamEquip = new();
    private TeamStrip _teamStrip = null!;   // 当前阵容：可拖动调整顺序 + 入库 / 带宠动画
    private readonly Label[] _teamPreview = new Label[6];
    private readonly List<Button> _teamButtons = new();
    private readonly List<Button> _teamPlanButtons = new();
    private readonly ToolTip _teamTip = ClientToolTips.Attach(new());
    private bool _teamBusy;
    private bool _teamMode;

    public event Action? TeamShown;
    public event Action<string>? TeamPlanSelected;
    public event Action<string>? TeamCarryRequested;
    public event Action<string>? TeamSaveRequested;
    public event Action<string, string>? TeamRenameRequested;
    public event Action<string>? TeamDeleteRequested;
    public event Action? TeamStoreAllRequested;
    public event Action? TeamRefreshRequested;
    /// <summary>阵容操作 → 装备管理（2026-11-02）。</summary>
    public event Action? EquipManagerRequested;
    /// <summary>当前阵容被拖动调整了顺序：新顺序（第 i 格放原来第 order[i] 只）。</summary>
    public event Action<int[]>? TeamReorderRequested;

    public string? SelectedTeamPlan => _teamPlan.SelectedItem as string;

    /// <summary>阵容管理「记录装备」勾选（存方案时连装备一起记）。</summary>
    public bool TeamRecordEquip
    {
        get => _teamEquip.Checked;
        set => _teamEquip.Checked = value;
    }
    public event Action<bool>? TeamRecordEquipChanged;
    private static readonly string[] SubNames = { "亲密培养", "天赋改造", "努力分配" };

    public PetAssistantPanel()
    {
        Disposed += (_, _) => _sectionMotion.Dispose();
        AutoScaleMode = AutoScaleMode.None;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
                 | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = TjTheme.Pane;   // 页面底色统一 #F9F9F9
        Font = UiFont.Pt("Microsoft YaHei UI", 9f);
        Bounds = TjLayout.Content;

        BuildSideTabs();
        BuildBackpack();
        BuildPlan();
        BuildTarget();
        BuildTalent();
        BuildEffort();
        BuildTeam();
        ApplyRecommendation();
        _placeholder.Left = 120; _placeholder.Top = 46; _placeholder.Width = 500; _placeholder.Height = 24;
        _placeholder.Font = UiFont.Pt("Microsoft YaHei UI", 9f);
        _placeholder.ForeColor = Color.FromArgb(0x88, 0x88, 0x88);
        _placeholder.Visible = false;
        Controls.Add(_placeholder);
        SelectSub(0);
        RoundUi.Apply(this);   // 分组框 / Flat 按钮改圆角
    }

    private static Font Small => UiFont.Pt("Microsoft YaHei UI", 8.5f);
    private static Font Tiny => UiFont.Pt("Microsoft YaHei UI", 8f);

    private void BuildSideTabs()
    {
        const int navWidth = 82, navHeight = 26, navRight = 91, rowStep = 31;
        // 顶层板块：加点管理
        var section = new Button
        {
            Text = "★ 加点管理", Left = 4, Top = 4, Width = navWidth, Height = navHeight,
            FlatStyle = FlatStyle.Flat, TextAlign = ContentAlignment.MiddleLeft,
            Font = UiFont.Pt("Microsoft YaHei UI", 8.5f, FontStyle.Bold),
            BackColor = Color.White, ForeColor = Color.FromArgb(0x1A, 0x1A, 0x1A),
            Cursor = Cursors.Hand,
        };
        section.FlatAppearance.BorderColor = Color.FromArgb(0xC8, 0xC8, 0xC8);
        section.Click += (_, _) => SelectSection(false);
        Controls.Add(section);
        _secPoint = section;

        var team = new Button
        {
            Text = "☆ 阵容管理", Left = 4, Top = 4 + rowStep, Width = navWidth, Height = navHeight,
            FlatStyle = FlatStyle.Flat, TextAlign = ContentAlignment.MiddleLeft,
            Font = UiFont.Pt("Microsoft YaHei UI", 8.5f),
            BackColor = Color.FromArgb(0xEC, 0xEC, 0xEC), ForeColor = Color.FromArgb(0x66, 0x66, 0x66),
            Cursor = Cursors.Hand,
        };
        team.FlatAppearance.BorderColor = Color.FromArgb(0xC8, 0xC8, 0xC8);
        team.Click += (_, _) => SelectSection(true);
        Controls.Add(team);
        _secTeam = team;

        // 加点管理下的三个子页
        for (int i = 0; i < SubNames.Length; i++)
        {
            var b = new Button
            {
                Text = "☆ " + SubNames[i], Left = navRight, Top = 4 + i * rowStep, Width = navWidth, Height = navHeight,
                FlatStyle = FlatStyle.Flat, TextAlign = ContentAlignment.MiddleLeft,
                Font = Small, BackColor = Color.FromArgb(0xEC, 0xEC, 0xEC),
                Cursor = Cursors.Hand,
            };
            b.FlatAppearance.BorderColor = Color.FromArgb(0xC8, 0xC8, 0xC8);
            int idx = i;
            b.Click += (_, _) => SelectSub(idx);
            _subTabs.Add(b);
            Controls.Add(b);
        }
    }

    /// <summary>左侧两个顶层板块：加点管理（三个子页）/ 阵容管理。</summary>
    private readonly ClientTransition _sectionMotion = new();

    private void SelectSection(bool team)
    {
        bool changed = team != _teamMode;
        _sectionMotion.Stop(complete: true);
        _teamMode = team;
        void Style(Button? b, bool on, string name)
        {
            if (b is null) return;
            b.Text = (on ? "★ " : "☆ ") + name;
            b.BackColor = on ? Color.White : Color.FromArgb(0xEC, 0xEC, 0xEC);
            b.ForeColor = on ? Color.FromArgb(0x1A, 0x1A, 0x1A) : Color.FromArgb(0x66, 0x66, 0x66);
            b.Font = UiFont.Pt("Microsoft YaHei UI", 8.5f * 1f, on ? FontStyle.Bold : FontStyle.Regular);
            if (Math.Abs(_ui - 1f) >= 0.001f) b.Font = new Font(b.Font.FontFamily, b.Font.Size * _ui, b.Font.Style, b.Font.Unit);
        }
        Style(_secPoint, !team, "加点管理");
        Style(_secTeam, team, "阵容管理");
        foreach (var t in _subTabs) t.Visible = !team;
        foreach (var g in _teamGroups) g.Visible = team;
        if (team)
        {
            foreach (var g in _intimacyGroups) g.Visible = false;
            foreach (var g in _talentGroups) g.Visible = false;
            foreach (var g in _effortGroups) g.Visible = false;
            _placeholder.Visible = false;
            TeamShown?.Invoke();
        }
        else SelectSub(_lastSub);
        if (changed && !IsDisposed)
        {
            var groups = team ? _teamGroups : _lastSub == 0 ? _intimacyGroups : _lastSub == 1 ? _talentGroups : _effortGroups;
            _sectionMotion.Reveal(this, groups);
        }
    }

    private int _lastSub;

    private void SelectSub(int index)
    {
        bool changed = index != _lastSub;
        _sectionMotion.Stop(complete: true);
        _lastSub = index;
        if (_teamMode) return;
        for (int i = 0; i < _subTabs.Count; i++)
        {
            bool on = i == index;
            _subTabs[i].Text = (on ? "★ " : "☆ ") + SubNames[i];
            _subTabs[i].BackColor = on ? Color.White : Color.FromArgb(0xEC, 0xEC, 0xEC);
            _subTabs[i].ForeColor = on ? Color.FromArgb(0x1A, 0x1A, 0x1A) : Color.FromArgb(0x66, 0x66, 0x66);
        }
        var active = index switch
        {
            0 => _intimacyGroups,
            1 => _talentGroups,
            _ => _effortGroups,
        };
        foreach (var g in _intimacyGroups) g.Visible = index == 0;
        foreach (var g in _talentGroups) g.Visible = index == 1;
        foreach (var g in _effortGroups) g.Visible = index == 2;
        _placeholder.Visible = active.Count == 0;
        if (index == 2) EffortShown?.Invoke();
        if (changed) _sectionMotion.Reveal(this, active);
    }

    private GroupBox Group(string text, int left, int width, List<GroupBox> page)
    {
        var g = new GroupBox
        {
            Text = text, Left = left, Top = 2, Width = width, Height = 126,
            Font = Tiny, ForeColor = Color.FromArgb(0x44, 0x44, 0x44),
            BackColor = Color.Transparent,
        };
        Controls.Add(g);
        page.Add(g);
        return g;
    }

    private static ComboBox Combo(Control parent, int x, int y, int w, string[] items)
    {
        var c = new ComboBox
        {
            Left = x, Top = y, Width = w, Height = 23, DropDownStyle = ComboBoxStyle.DropDownList,
            Font = Small,
        };
        c.Items.AddRange(items);
        if (c.Items.Count > 0) c.SelectedIndex = 0;
        parent.Controls.Add(c);
        return c;
    }

    private static Label L(Control parent, string text, int x, int y, int w = 44)
    {
        var l = new Label { Text = text, Left = x, Top = y, Width = w, Height = 18, Font = Tiny, ForeColor = Color.FromArgb(0x44, 0x44, 0x44) };
        parent.Controls.Add(l);
        return l;
    }

    private static NumericUpDown Num(Control parent, int x, int y, int w = 46, int max = 999)
    {
        var n = new NumericUpDown
        {
            Left = x, Top = y, Width = w, Height = 23, Font = Small,
            Minimum = 0, Maximum = max, Value = 0,
        };
        parent.Controls.Add(n);
        return n;
    }

    private void BuildBackpack()
    {
        var g = Group("背包宠物", 178, 226, _intimacyGroups);

        _pet.Left = 8; _pet.Top = 21; _pet.Width = 144; _pet.Height = 23;
        _pet.DropDownStyle = ComboBoxStyle.DropDownList; _pet.Font = Small;
        g.Controls.Add(_pet);

        _get.Text = "获取"; _get.Left = 158; _get.Top = 20; _get.Width = 60; _get.Height = 24;
        _get.FlatStyle = FlatStyle.System; _get.Font = Small;
        _get.Click += (_, _) => GetRequested?.Invoke();
        g.Controls.Add(_get);

        _autoForget.Text = "自动遗忘"; _autoForget.Bounds = new Rectangle(8, 50, 100, 24);
        _autoForget.Font = Small; g.Controls.Add(_autoForget);
        _autoBuy.Text = "自动购买"; _autoBuy.Bounds = new Rectangle(118, 50, 100, 24);
        _autoBuy.Font = Small; _autoBuy.Checked = true; g.Controls.Add(_autoBuy);

        _forget.Text = "遗忘"; _forget.Bounds = new Rectangle(164, 81, 54, 26);
        _forget.FlatStyle = FlatStyle.System; _forget.Font = Small;
        _forget.Click += (_, _) => ForgetRequested?.Invoke();
        g.Controls.Add(_forget);

        _start.Text = "开始培养"; _start.Bounds = new Rectangle(8, 81, 72, 26);
        _start.FlatStyle = FlatStyle.System; _start.Font = Small;
        _start.Click += (_, _) => StartRequested?.Invoke();
        g.Controls.Add(_start);

        _stop.Text = "停止培养"; _stop.Bounds = new Rectangle(86, 81, 72, 26);
        _stop.FlatStyle = FlatStyle.System; _stop.Font = Small; _stop.Enabled = false;
        _stop.Click += (_, _) => StopRequested?.Invoke();
        g.Controls.Add(_stop);
    }

    private void BuildPlan()
    {
        var g = Group("培养方案", 410, 264, _intimacyGroups);

        const int labelLeft = 8, labelWidth = 32;
        const int typeLeft = 44, typeWidth = 66, itemLeft = 116, itemWidth = 94, countLeft = 216, countWidth = 40;

        void PlaceRow(string caption, int top, ComboBox type, ComboBox item, NumericUpDown count)
        {
            foreach (var (box, left, width) in new[] { (type, typeLeft, typeWidth), (item, itemLeft, itemWidth) })
            {
                box.Font = Small;
                box.DropDownStyle = ComboBoxStyle.DropDownList;
                box.SetBounds(left, top, width, box.PreferredHeight);
                g.Controls.Add(box);
            }

            var label = L(g, caption, labelLeft, top, labelWidth);
            label.Height = type.Height;
            label.TextAlign = ContentAlignment.MiddleLeft;
            count.Font = Small;
            count.Width = countWidth;
            count.Location = new Point(countLeft, top + (type.Height - count.Height) / 2);
        }
        string[] kinds = { "零食", "正餐", "补品" };
        string[] healths = { "休息", "运动", "治疗" };
        string[] healthItems = { "圣水" };
        string[] acts = { "称赞", "游玩", "礼物" };
        string[] actItems = { "海洋之心" };

        PlaceRow("饮食:", 21, _foodType, _foodItem, _foodCount);
        _foodType.Items.AddRange(kinds); _foodType.SelectedIndex = 0;
        _foodType.SelectedIndexChanged += (_, _) => LoadFoodItems();
        LoadFoodItems();
        _foodCount.Minimum = 0; _foodCount.Maximum = 99; _foodCount.Value = 3; g.Controls.Add(_foodCount);

        PlaceRow("健康:", 49, _healthType, _healthItem, _healthCount);
        _healthType.Items.AddRange(healths); _healthType.SelectedIndex = 2;
        _healthItem.Items.AddRange(healthItems); _healthItem.SelectedIndex = 0;
        _healthCount.Minimum = 0; _healthCount.Maximum = 99; _healthCount.Value = 3; g.Controls.Add(_healthCount);
        _healthType.SelectedIndexChanged += (_, _) =>
        {
            _healthItem.Enabled = HealthItemIndex == 2;
            _healthItem.SelectedIndex = _healthItem.Enabled ? 0 : -1;
        };

        PlaceRow("活力:", 77, _activityType, _activityItem, _activityCount);
        _activityType.Items.AddRange(acts); _activityType.SelectedIndex = 2;
        _activityItem.Items.AddRange(actItems); _activityItem.SelectedIndex = 0;
        _activityType.SelectedIndexChanged += (_, _) =>
        {
            _activityItem.Enabled = ActivityItemIndex == 2;
            _activityItem.SelectedIndex = _activityItem.Enabled ? 0 : -1;
        };
        _recommend.CheckedChanged += (_, _) => { if (_recommend.Checked) ApplyRecommendation(); };
        _target.SelectedIndexChanged += (_, _) => { if (_recommend.Checked) ApplyRecommendation(); };
        _activityCount.Minimum = 0; _activityCount.Maximum = 99; _activityCount.Value = 3; g.Controls.Add(_activityCount);
    }

    private void LoadFoodItems()
    {
        _foodItem.Items.Clear();
        _foodItem.Items.AddRange(SpiritTrainClient.Items.Where(item => item.Type == 0 &&
            item.Index == _foodType.SelectedIndex).Select(item => item.Name).ToArray());
        if (_foodItem.Items.Count > 0) _foodItem.SelectedIndex = 0;
    }

    private void ApplyRecommendation()
    {
        if (_target.SelectedIndex is < 0 or > 3) return;
        var s = _target.SelectedIndex switch
        {
            0 => new Scheme("零食", "云朵棉花糖", 3, "治疗", "圣水", 3, "礼物", "海洋之心", 3, 0, 0, 20, 20, 10),
            1 => new Scheme("补品", "金豌豆", 4, "治疗", "圣水", 3, "礼物", "海洋之心", 3, 0, 0, 20, 10, 20),
            2 => new Scheme("正餐", "火花便当", 3, "治疗", "圣水", 3, "礼物", "海洋之心", 3, 20, 0, 20, 10, 0),
            _ => new Scheme("补品", "金豌豆", 4, "休息", "", 18, "礼物", "海洋之心", 3, 0, 20, 20, 0, 10),
        };
        SelectText(_foodType, s.FoodType); SelectText(_foodItem, s.FoodItem); _foodCount.Value = s.FoodCount;
        SelectText(_healthType, s.HealthType); SelectText(_healthItem, s.HealthItem); _healthCount.Value = s.HealthCount;
        SelectText(_activityType, s.ActivityType); SelectText(_activityItem, s.ActivityItem); _activityCount.Value = s.ActivityCount;
        SetStat(_atk, s.Atk); SetStat(_ma, s.Ma); SetStat(_hp, s.Hp); SetStat(_def, s.Def); SetStat(_md, s.Md);
    }

    private readonly record struct Scheme(string FoodType, string FoodItem, int FoodCount,
        string HealthType, string HealthItem, int HealthCount,
        string ActivityType, string ActivityItem, int ActivityCount,
        int Atk, int Ma, int Hp, int Def, int Md);

    private static void SelectText(ComboBox box, string text)
    {
        for (int i = 0; i < box.Items.Count; i++)
            if (string.Equals(box.Items[i] as string, text, StringComparison.Ordinal)) { box.SelectedIndex = i; return; }
    }

    private void BuildTarget()
    {
        var g = Group("培养目标", 680, 270, _intimacyGroups);

        L(g, "目标关系:", 8, 24, 60);
        _target.Left = 72; _target.Top = 21; _target.Width = 190; _target.DropDownStyle = ComboBoxStyle.DropDownList; _target.Font = Small;
        _target.Items.AddRange(new[] { "亲密 (精力+10,防御+10)", "不弃 (精力+10,魔抗+10)", "形影 (精力+10,攻击+10)", "灵犀 (精力+10,魔攻+10)", "友好 (无增益)" });
        _target.SelectedIndex = 0; g.Controls.Add(_target);

        _recommend.Text = "自动推荐"; _recommend.Left = 8; _recommend.Top = 50; _recommend.Width = 82; _recommend.Font = Tiny;
        g.Controls.Add(_recommend);

        // 五个数值框同宽，按列排布，保留标签与箭头之间的留白。
        const int statWidth = 48, statColumn = 86, statLabelWidth = 34;
        void AddStat(ComboBox box, string label, int column, int top, int defaultIndex)
        {
            int left = 8 + column * statColumn;
            L(g, label, left, top + 3, statLabelWidth);
            box.SetBounds(left + statLabelWidth, top, statWidth, 23);
            box.DropDownStyle = ComboBoxStyle.DropDownList;
            box.Font = Small;
            box.Items.AddRange(StatValues);
            box.SelectedIndex = defaultIndex;
            g.Controls.Add(box);
        }
        AddStat(_atk, "攻击:", 1, 49, 0);
        AddStat(_ma, "魔攻:", 2, 49, 0);
        AddStat(_hp, "精力:", 0, 77, 2);
        AddStat(_def, "防御:", 1, 77, 2);
        AddStat(_md, "魔抗:", 2, 77, 1);

        // 放到最后：Checked=true 会立刻触发 ApplyRecommendation，必须等所有下拉就位
        _recommend.Checked = true;
    }

    private void BuildTalent()
    {
        var bag = Group("背包宠物", 176, 180, _talentGroups);
        L(bag, "宠物:", 8, 24, 36);
        _talentPet.Left = 44; _talentPet.Top = 21; _talentPet.Width = 128; _talentPet.Height = 23;
        _talentPet.DropDownStyle = ComboBoxStyle.DropDownList; _talentPet.Font = Small;
        _talentPet.SelectionChangeCommitted += (_, _) => TalentPetChanged?.Invoke();
        bag.Controls.Add(_talentPet);

        L(bag, "道具:", 8, 52, 36);
        _talentItem.Left = 44; _talentItem.Top = 49; _talentItem.Width = 128; _talentItem.Height = 23;
        _talentItem.DropDownStyle = ComboBoxStyle.DropDownList; _talentItem.Font = Small;
        _talentItem.Items.AddRange(new[] { "开心豆", "果儿糖", "黄金果儿糖", "蜂王蜜" });
        _talentItem.SelectedIndex = 0;
        bag.Controls.Add(_talentItem);

        _talentStart.Text = "开始改造"; _talentStart.Left = 6; _talentStart.Top = 82; _talentStart.Width = 54;
        _talentStart.Height = 26; _talentStart.FlatStyle = FlatStyle.System; _talentStart.Font = Small;
        _talentStart.Click += (_, _) => TalentStartRequested?.Invoke();
        bag.Controls.Add(_talentStart);

        _talentStop.Text = "停止改造"; _talentStop.Left = 63; _talentStop.Top = 82; _talentStop.Width = 54;
        _talentStop.Height = 26; _talentStop.FlatStyle = FlatStyle.System; _talentStop.Font = Small;
        _talentStop.Enabled = false;
        _talentStop.Click += (_, _) => TalentStopRequested?.Invoke();
        bag.Controls.Add(_talentStop);

        var get = new Button { Text = "获取背包", Left = 120, Top = 82, Width = 54, Height = 26, FlatStyle = FlatStyle.System, Font = Small };
        get.Click += (_, _) => TalentBagRequested?.Invoke();
        bag.Controls.Add(get);

        var exec = Group("执行设置", 362, 120, _talentGroups);
        L(exec, "上限次数:", 8, 20, 70);
        _talentLimit.Left = 8; _talentLimit.Top = 38; _talentLimit.Width = 90; _talentLimit.Height = 23;
        _talentLimit.Minimum = 1; _talentLimit.Maximum = 9999; _talentLimit.Value = 999; _talentLimit.Font = Small;
        exec.Controls.Add(_talentLimit);
        L(exec, "冷却时间:", 8, 66, 70);
        _talentCool.Left = 8; _talentCool.Top = 84; _talentCool.Width = 90; _talentCool.Height = 23;
        _talentCool.Minimum = 0; _talentCool.Maximum = 99999; _talentCool.Value = 1000; _talentCool.Font = Small;
        exec.Controls.Add(_talentCool);
        L(exec, "ms", 98, 87, 21);

        var range = Group("目标范围", 488, 330, _talentGroups);
        for (int i = 0; i < TalentDisplayStats.Length; i++)
        {
            var (stat, name) = TalentDisplayStats[i];
            int col = i % 2, row = i / 2;
            int x = 8 + col * 162, y = 20 + row * 30;
            L(range, name + ":", x, y, 38);
            _talentLo[stat] = new NumericUpDown
            {
                Left = x + 40, Top = y - 3, Width = 44, Height = 23,
                Minimum = 0, Maximum = 31, Value = HappyBeanTalentDefault, Font = Small,
            };
            _talentLo[stat].ValueChanged += (_, _) =>
            {
                if (!_updatingTalentDefaults) _talentCustomLo[stat] = true;
            };
            range.Controls.Add(_talentLo[stat]);
            L(range, "~", x + 86, y, 10);
            _talentHi[stat] = new NumericUpDown
            {
                Left = x + 100, Top = y - 3, Width = 44, Height = 23,
                Minimum = 0, Maximum = 31, Value = 31, Font = Small,
            };
            range.Controls.Add(_talentHi[stat]);
        }
        _talentItem.SelectedIndexChanged += (_, _) => UpdateTalentLowerDefaults();

        var now = Group("当前天赋", 824, 125, _talentGroups);
        var currentTalentFont = UiFont.PtCapped(UiFont.DefaultFamily, 9f, 13f, FontStyle.Bold);
        for (int i = 0; i < TalentDisplayStats.Length; i++)
        {
            int col = i % 2, row = i / 2;
            int x = 7 + col * 58, y = 15 + row * 30;
            var cell = L(now, TalentDisplayStats[i].Name + " --", x, y, 56);
            cell.Height = 28;
            cell.Font = currentTalentFont;
            cell.ForeColor = Color.FromArgb(0x22, 0x22, 0x22);
            cell.TextAlign = ContentAlignment.MiddleLeft;
            _talentNow[i] = cell;
        }
    }

    private void UpdateTalentLowerDefaults()
    {
        int? lower = TalentItemName switch
        {
            "开心豆" => HappyBeanTalentDefault,
            "果儿糖" => 0,
            _ => null,
        };
        if (lower is not int minimum) return;

        _updatingTalentDefaults = true;
        try
        {
            for (int i = 0; i < _talentLo.Length; i++)
                if (!_talentCustomLo[i]) _talentLo[i].Value = minimum;
        }
        finally { _updatingTalentDefaults = false; }
    }

    public void SetTalentNow(IReadOnlyList<ushort> six)
    {
        for (int i = 0; i < _talentNow.Length; i++)
        {
            if (_talentNow[i] is null) continue;
            var (index, name) = TalentDisplayStats[i];
            _talentNow[i].Text = $"{name} {TalentValue(six, index)}";
        }
    }

    internal static string FormatTalentValues(IReadOnlyList<ushort> six) =>
        string.Join("/", TalentDisplayStats.Select(stat => TalentValue(six, stat.Index)));

    private static string TalentValue(IReadOnlyList<ushort> six, int index) =>
        index < six.Count ? six[index].ToString() : "--";

    public void SetTalentRunning(bool running, bool stopping = false)
    {
        _talentStart.Enabled = !running;
        _talentStop.Enabled = running && !stopping;
        _talentPet.Enabled = !running;
        _talentItem.Enabled = !running;
    }

    private void BuildEffort()
    {
        var cur = Group("当前努力", 176, 310, _effortGroups);
        _effortPet.SetBounds(8, 22, 146, 23);
        _effortPet.DropDownStyle = ComboBoxStyle.DropDownList;
        _effortPet.DisplayMember = nameof(PetOption.SlotLabel);
        _effortPet.Font = Small;
        _effortPet.SelectedIndexChanged += (_, _) => { if (!_bindingEffortPets) EffortPetChanged?.Invoke(); };
        cur.Controls.Add(_effortPet);
        _effortApply.Text = "分配";
        _effortApply.SetBounds(240, 21, 62, 24);
        _effortApply.FlatStyle = FlatStyle.System;
        _effortApply.Font = Small;
        cur.Controls.Add(_effortApply);
        _effortApply.Click += (_, _) => EffortApplyRequested?.Invoke();
        _effortRefresh.Text = "刷新背包";
        _effortRefresh.SetBounds(160, 21, 74, 24);
        _effortRefresh.FlatStyle = FlatStyle.System;
        _effortRefresh.Font = Small;
        _effortRefresh.Click += (_, _) => EffortBagRequested?.Invoke();
        cur.Controls.Add(_effortRefresh);

        string[] stats = { "精力", "攻击", "防御", "魔攻", "魔抗", "速度" };
        int[] order = { 5, 0, 1, 2, 3, 4 };
        var target = Group("目标数值", 492, 250, _effortGroups);
        for (int i = 0; i < stats.Length; i++)
        {
            int stat = order[i];
            int x = 8 + i % 3 * 100, y = 52 + i / 3 * 25;
            L(cur, stats[i] + ":", x, y, 44);
            var readout = new TextBox { Text = "--", Font = Small, ReadOnly = true, TabStop = false,
                TextAlign = HorizontalAlignment.Center, BorderStyle = BorderStyle.FixedSingle };
            readout.SetBounds(x + 46, y - 3, 38, 21);
            cur.Controls.Add(readout);
            _effortNow[stat] = readout;

            int tx = 8 + i % 2 * 120, ty = 20 + i / 2 * 30;
            L(target, stats[i] + ":", tx, ty, 36);
            var input = Num(target, tx + 38, ty - 3, 58, EffortAllocation.MaxPerStat);
            input.ValueChanged += (_, _) => UpdateEffortPreview();
            _effortTarget[stat] = input;
        }
        _effortPreview = L(cur, "请先刷新背包", 8, 102, 292);
        UpdateEffortPreview();
    }

    public void SetEffortCurrent(TeamPet? pet, bool keepDraft = true)
    {
        var old = _effortCurrent;
        _effortCurrent = pet?.Efforts.Count == 6 ? pet : null;
        bool samePet = old is { CatchTime: not 0 } && _effortCurrent is { } current &&
            old.CatchTime == current.CatchTime && old.Species == current.Species;
        bool preserveDraft = keepDraft && samePet &&
            _effortTarget.Where((input, i) => input.Value != old!.Efforts[i]).Any();
        _updatingEffort = true;
        try
        {
            for (int i = 0; i < _effortTarget.Length; i++)
            {
                var value = _effortCurrent?.Efforts[i];
                _effortNow[i].Text = value?.ToString() ?? "--";
                if (!preserveDraft) _effortTarget[i].Value = value ?? 0;
            }
        }
        finally { _updatingEffort = false; }
        UpdateEffortPreview();
    }

    public void SetEffortBusy(bool busy)
    {
        _effortBusy = busy;
        UpdateEffortPreview();
    }

    public void SetEffortBagStatus(string status, bool reading = false)
    {
        if (_effortBagStatus == status && _effortBagReading == reading) return;
        _effortBagStatus = status;
        _effortBagReading = reading;
        UpdateEffortPreview();
    }

    private void UpdateEffortPreview()
    {
        if (_updatingEffort || _effortPreview is null) return;
        bool busy = _effortBusy || _effortBagReading;
        _effortRefresh.Enabled = !busy;
        _effortPet.Enabled = !busy && _effortPet.Items.Count > 0;
        foreach (var input in _effortTarget) input.Enabled = !busy && _effortCurrent?.EffortAvailable is not null;
        _effortApply.Enabled = false;
        if (_effortBusy) { _effortPreview.Text = "正在与服务端核对努力值…"; return; }
        if (_effortBagReading || _effortCurrent?.EffortAvailable is not { } available)
        {
            _effortPreview.Text = _effortBagStatus;
            return;
        }
        var target = EffortTargets;
        string? problem = EffortAllocation.Prepare(_effortCurrent, target, out var plan);
        _effortApply.Enabled = plan is not null;
        _effortPreview.Text = target.SequenceEqual(_effortCurrent.Efforts.Select(value => (int)value))
            ? $"已分配 {target.Sum()}/{EffortAllocation.MaxTotal} 点 · 剩余 {available} 点" : plan is null ? problem :
            plan.Reset ? $"重分 · 遗忘果实 1 个 · 损失 {plan.ResetLoss} 点 · 属性果实 {plan.Fruits.Sum(f => f.Count)} 个" :
            $"剩余 {available} 点 · 分配 {plan.FromSurplus.Sum()} 点 · 属性果实 {plan.Fruits.Sum(f => f.Count)} 个";
    }

    private void BuildTeam()
    {
        var pick = Group("阵容选择", 92, 290, _teamGroups);
        L(pick, "方案:", 8, 24, 40);
        _teamPlan.Left = 48; _teamPlan.Top = 21; _teamPlan.Width = 150; _teamPlan.Height = 23;
        _teamPlan.DropDownStyle = ComboBoxStyle.DropDownList; _teamPlan.Font = Small;
        _teamPlan.SelectedIndexChanged += (_, _) =>
        {
            if (SelectedTeamPlan is { } n) { _teamName.Text = n; TeamPlanSelected?.Invoke(n); }
            UpdateTeamButtons();
        };
        pick.Controls.Add(_teamPlan);
        TeamButton(pick, "确认带宠", 204, 20, () => { if (SelectedTeamPlan is { } n) TeamCarryRequested?.Invoke(n); }, needsPlan: true);

        L(pick, "名称:", 8, 52, 40);
        _teamName.Left = 48; _teamName.Top = 49; _teamName.Width = 150; _teamName.Height = 23; _teamName.Font = Small;
        pick.Controls.Add(_teamName);
        TeamButton(pick, "重新命名", 204, 48, () => { if (SelectedTeamPlan is { } n) TeamRenameRequested?.Invoke(n, _teamName.Text); }, needsPlan: true);

        L(pick, "选项:", 8, 82, 40);
        _teamEquip.Text = "记录装备"; _teamEquip.Left = 48; _teamEquip.Top = 80; _teamEquip.Width = 76; _teamEquip.Font = Tiny;
        // 2026-11-02：穿 / 卸 / 列表三条装备协议已核对（Core/Pet/EquipManager.cs），开放「记录装备」：
        // 勾上再「储存方案」= 连同每只宠物身上的装备一起记；「确认带宠」带完自动按方案穿回去。
        _teamTip.SetToolTip(_teamEquip, "勾上再点「储存方案」：同时记下每只宠物穿的装备；以后「确认带宠」带完会自动穿好");
        _teamEquip.CheckedChanged += (_, _) => TeamRecordEquipChanged?.Invoke(_teamEquip.Checked);
        pick.Controls.Add(_teamEquip);
        TeamButton(pick, "储存方案", 126, 76, () => TeamSaveRequested?.Invoke(_teamName.Text));
        TeamButton(pick, "删除方案", 204, 76, () => { if (SelectedTeamPlan is { } n) TeamDeleteRequested?.Invoke(n); }, needsPlan: true);

        var preview = Group("阵容预览", 388, 300, _teamGroups);
        L(preview, "当前\n阵容", 6, 26, 32).Height = 34;
        L(preview, "方案\n预览", 6, 74, 32).Height = 34;
        _teamStrip = new TeamStrip { Left = 40, Top = 17, Font = UiFont.Pt("Microsoft YaHei UI", 7f) };
        _teamStrip.Reordered += order => TeamReorderRequested?.Invoke(order);
        preview.Controls.Add(_teamStrip);
        for (int i = 0; i < 6; i++)
            _teamPreview[i] = PetBox(preview, 40 + i * 43, 66);

        var ops = Group("阵容操作", 694, 200, _teamGroups);
        TeamButton(ops, "一键入库", 8, 22, () => TeamStoreAllRequested?.Invoke(), 88);
        TeamButton(ops, "刷新背包", 102, 22, () => TeamRefreshRequested?.Invoke(), 88);
        TeamButton(ops, "装备管理", 8, 54, () => EquipManagerRequested?.Invoke(), 182);

        foreach (var g in _teamGroups) g.Visible = false;
        UpdateTeamButtons();
    }

    private void TeamButton(Control parent, string text, int x, int y, Action click, int w = 76, bool needsPlan = false)
    {
        var b = new Button { Text = text, Left = x, Top = y, Width = w, Height = 25, FlatStyle = FlatStyle.System, Font = Small };
        b.Click += (_, _) => click();
        parent.Controls.Add(b);
        _teamButtons.Add(b);
        if (needsPlan) _teamPlanButtons.Add(b);
    }

    private void UpdateTeamButtons()
    {
        bool hasPlan = SelectedTeamPlan is not null;
        foreach (var b in _teamButtons) b.Enabled = !_teamBusy && (!_teamPlanButtons.Contains(b) || hasPlan);
        _teamPlan.Enabled = !_teamBusy;
    }

    private static Label PetBox(Control parent, int x, int y)
    {
        var l = new Label
        {
            Left = x, Top = y, Width = 40, Height = 40, BorderStyle = BorderStyle.FixedSingle,
            TextAlign = ContentAlignment.MiddleCenter, ImageAlign = ContentAlignment.MiddleCenter,
            Font = UiFont.Pt("Microsoft YaHei UI", 7f),
            BackColor = Color.White, ForeColor = Color.FromArgb(0x33, 0x33, 0x33), AutoEllipsis = true,
        };
        parent.Controls.Add(l);
        return l;
    }

    private static readonly Dictionary<(string, int), Image> AvatarCache = new();

    /// <summary>头像缩到格子大小（高质量双三次；读进内存再缩，不锁文件）。读不了返回 null。</summary>
    internal static Image? Avatar(string? file, int size)
    {
        if (string.IsNullOrEmpty(file) || size <= 4) return null;
        if (AvatarCache.TryGetValue((file, size), out var hit)) return hit;
        try
        {
            using var ms = new MemoryStream(File.ReadAllBytes(file));
            using var src = Image.FromStream(ms);
            var bmp = new Bitmap(size, size);
            using (var g = Graphics.FromImage(bmp))
            {
                g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
                g.DrawImage(src, new Rectangle(0, 0, size, size));
            }
            AvatarCache[(file, size)] = bmp;
            return bmp;
        }
        catch { return null; }
    }

    /// <summary>方案下拉：保留当前选中（或选 <paramref name="select"/>）。</summary>
    internal void ClearTeamDisplay()
    {
        _teamStrip.ClearDisplay();
        SetTeamPlans(Array.Empty<string>());
    }

    public void SetTeamPlans(IReadOnlyList<string> names, string? select = null)
    {
        var keep = select ?? SelectedTeamPlan;
        _teamPlan.Items.Clear();
        foreach (var n in names) _teamPlan.Items.Add(n);
        int idx = keep is null ? -1 : _teamPlan.Items.IndexOf(keep);
        _teamPlan.SelectedIndex = idx;
        if (idx < 0) { _teamName.Text = ""; SetTeamPreview(Array.Empty<(string, string?)>()); }
        UpdateTeamButtons();
    }

    /// <summary>当前阵容：(名字, 头像文件)。有头像画头像，名字放悬停提示；没头像退回名字。</summary>
    public bool SetTeamNow(IReadOnlyList<(string Name, string? Icon)> pets) =>
        _teamStrip.SetPets(pets.Select(p => (p.Name, Avatar(p.Icon, StripAvatarSize))).ToList());

    private int StripAvatarSize => (int)Math.Round(38 * _ui);

    /// <summary>入库一只的动画（1 号位飞出，后面补位）。</summary>
    public void AnimateTeamStore() => _teamStrip.AnimateStoreFirst();

    /// <summary>带出一只的动画（下一个空格弹出来）。</summary>
    public void AnimateTeamCarry(string name, string? icon) => _teamStrip.AnimateCarry(name, Avatar(icon, StripAvatarSize));
    public void SetTeamPreview(IReadOnlyList<(string Name, string? Icon)> pets) => FillBoxes(_teamPreview, pets);

    private void FillBoxes(Label[] boxes, IReadOnlyList<(string Name, string? Icon)> pets)
    {
        for (int i = 0; i < boxes.Length; i++)
        {
            var box = boxes[i];
            if (box is null) continue;
            var (name, icon) = i < pets.Count ? pets[i] : ("", null);
            var img = Avatar(icon, Math.Min(box.ClientSize.Width, box.ClientSize.Height) - 2);
            box.Image = img;
            box.Text = img is null ? name : "";
            _teamTip.SetToolTip(box, name);
        }
    }

    public void SetTeamBusy(bool busy)
    {
        _teamBusy = busy;
        _teamStrip.Busy = busy;
        UpdateTeamButtons();
    }

    public void SetUiScale(float scale)
    {
        _ui = UiScaling.ControlScale(scale);
        UiScaling.Apply(this, _ui);
        ReflowIntimacyRows();
        Invalidate();
    }

    /// <summary>
    /// 50%/75% 缩放下 ComboBox 仍有一个最小高度，按 100% 行距等比缩完会压到下一行。
    /// 按控件实际高度排两项自动选项和底部按钮，并为各行留出间距。
    /// </summary>
    private void ReflowIntimacyRows()
    {
        if (_autoBuy.Parent is not { } bag) return;
        int gap = Math.Max(2, (int)Math.Round(5 * _ui));
        // 「获取」按钮在同一行右侧，放大后它比下拉框更靠下，取两者底部。
        int autoTop = Math.Max(_pet.Bottom, _get.Bottom) + gap;
        _autoForget.Top = autoTop;
        _autoBuy.Top = autoTop;
        int buttonTop = Math.Max(_autoForget.Bottom, _autoBuy.Bottom) + gap;
        foreach (var button in new[] { _start, _stop, _forget }) button.Top = buttonTop;
        int needed = buttonTop + _start.Height + Math.Max(2, (int)Math.Round(6 * _ui));
        if (bag.Height < needed) bag.Height = needed;
    }

    public void SelectPage(int index) => SelectSub(index);

    public void SetPets(IEnumerable<string> names) =>
        SetPets(names.Select(n => new PetOption(0, n)));

    public void SetPets(IEnumerable<PetOption> pets)
    {
        var options = pets.ToArray();
        if (_petOptions.SequenceEqual(options)) return;
        _petOptions.Clear();
        _petOptions.AddRange(options);
        SetPetOptions(_pet, options, preserveInstance: true);
        SetPetOptions(_talentPet, options);
        _bindingEffortPets = true;
        try { SetPetOptions(_effortPet, options, preserveInstance: true); }
        finally { _bindingEffortPets = false; }
        if (options.Length == 0) SetEffortCurrent(null);
    }

    private static void SetPetOptions(ComboBox combo, PetOption[] options, bool preserveInstance = false)
    {
        var keep = combo.SelectedItem as PetOption;
        combo.BeginUpdate();
        try
        {
            combo.Items.Clear();
            combo.Items.AddRange(options);
            if (options.Length == 0) return;
            int index = Array.IndexOf(options, keep);
            if (index < 0 && preserveInstance && keep is { CatchTime: not 0 })
                index = Array.FindIndex(options, p => p.Id == keep.Id && p.CatchTime == keep.CatchTime);
            if (index < 0 && keep is not null && (!preserveInstance || keep.CatchTime == 0))
                index = Array.FindIndex(options, p => p.Id == keep.Id);
            combo.SelectedIndex = Math.Max(0, index);
        }
        finally { combo.EndUpdate(); }
    }

    public void SetRunning(bool running)
    {
        _pet.Enabled = _get.Enabled = _forget.Enabled = _autoForget.Enabled = _autoBuy.Enabled = !running;
        // 第一个分组含开始和停止按钮，其余两个是方案和目标。
        foreach (var group in _intimacyGroups.Skip(1)) group.Enabled = !running;
        _start.Enabled = !running;
        _stop.Enabled = running;
    }
}
