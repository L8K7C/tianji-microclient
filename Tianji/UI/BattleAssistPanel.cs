using System.Drawing;
using System.Drawing.Drawing2D;
using System.Text;
using Tianji.Core.Behavior;
using Tianji.Core.Combat;

namespace Tianji.UI;

internal sealed record EmergencySkill(ushort Id, string Name)
{
    public override string ToString() => Name.Length > 0 ? Name : $"0x{Id:X}";
}

internal sealed record EmergencyPet(int Index, string Name, IReadOnlyList<EmergencySkill> Skills)
{
    public override string ToString() => $"{Index}. {Name}";
}

/// <summary>
/// 对战助手页（959×133）。数据全部来自 <see cref="BattleInsight"/>（CombatModel 的投影），
/// 不复刻原版的具体控件，只把"现在这局到底什么情况"摆出来：
/// 战况 / 存活与精力 / 指令条掩码 / 暴击比 / 快捷操作。
/// </summary>
internal sealed partial class BattleAssistPanel : UserControl
{
    private float _ui = 1f;
    private bool _battleOut;
    private Control? _battleIcon;
    private BattleDisplayOptionsPanel? _markOptions;

    private Rectangle[] LayoutPanels() => _mode != 0
        ? new[] { new Rectangle(86, 0, 867, 132) }
        : _battleOut
            ? new[] { new Rectangle(86, 0, 662, 132), new Rectangle(754, 0, 199, 132) }
            : new[] { new Rectangle(86, 0, 190, 132), new Rectangle(282, 0, 466, 132), new Rectangle(754, 0, 199, 132) };

    private string[] LayoutTitles() => _mode switch
    {
        1 => new[] { "智能保护" },
        2 => new[] { "高级拓展" },
        _ => _battleOut ? new[] { "战斗显示", "快捷" } : new[] { "战况", "战斗显示", "快捷" },
    };

    private readonly Font _label = UiFont.Pt("Microsoft YaHei UI", 9f);
    private readonly Font _title = UiFont.Pt("Microsoft YaHei UI", 9f, FontStyle.Bold);
    private readonly Font _small = UiFont.Pt("Microsoft YaHei UI", 8.5f);
    private readonly Action<string>? _status;
    private void SavePanelSetting()
    {
        if (!Program.Config.TrySave())
            _status?.Invoke("设置未保存，仅本次有效。请检查配置目录是否可写。");
    }
    private readonly ToolTip _tip = ClientToolTips.Attach(new());
    private readonly Action? _onPreBattle;
    private readonly Action? _onHospital;
    private readonly Action<bool?>? _onBroadcast;
    private readonly Action? _onMarksChanged;
    public Action? MarkBarLayoutChanged;
    private readonly Action? _onFloatChanged;
    private readonly Func<string?>? _onMatchReport;
    private readonly Action? _onEmergencySchedule;
    private readonly Action? _onForceEnter;
    private readonly Func<IReadOnlyList<EmergencyPet>>? _onEmergencyPets;
    private readonly Action<int, ushort>? _onEmergencySkill;
    private readonly Action? _onLoadNonDeletable;
    private TjButton? _scheduleButton;
    private readonly Action<string>? _onCommand;
    private ComboBox? _petCombo;
    private ComboBox? _skillCombo;
    private TjCheck? _floatCheck;
    private TjCheck? _stuckCheck;
    private TjCheck? _matchCheck;
    private TjCheck? _probeCheck;

    /// <summary>卡秒监测勾选变化（立即应用到当前对局）。</summary>
    public Action<bool>? StuckMonitorChanged;

    /// <summary>卡模探针勾选变化（立即应用）。</summary>
    public Action<bool>? ProbeChanged;

    /// <summary>卡模预案勾选变化（立即应用）。</summary>
    public Action<bool>? SwapFixChanged;

    /// <summary>防禁赛勾选变化（立即生效）。</summary>
    public Action<bool>? AntiBanChanged;
    /// <summary>手动触发「天梯后防禁赛」流程：跳到宠物园，玩家打完野怪自动回原场景。</summary>
    public Action? AntiBanNow;

    /// <summary>阵亡去重勾选变化（运行时生效）。</summary>
    public Action<bool>? DeathDedupChanged;
    public Action<bool>? ResistChanged;
    public Action<bool, bool>? ElementLadderChanged;
    private TjCheck? _elementLadderLock;
    private bool _syncElementLadder;

    /// <summary>拒接卡加载挑战勾选变化（立即生效）。</summary>
    public Action<bool>? RejectStallChanged;
    public Action? OpenReports;
    public Action? OpenChallengeRoster;
    internal Func<(string Summary, string Details)>? InspectMicroPreparation { get; set; }
    internal Func<Tianji.Core.Combat.TeamPet[]?>? ReadMarkOrderTeam { get; set; }
    private Label? _microCheckResult;
    private readonly List<Control> _advancedControls = new();
    private readonly List<Control> _quickButtons = new();
    private readonly List<SideTab> _tabs = new();
    private int _mode;   // 0=基础功能 1=进阶设置 2=Pro 高级拓展

    private BattleInsight _insight = BattleInsight.Empty;

    public BattleAssistPanel(Action<string>? status = null, Action? onPreBattle = null,
        Action? onHospital = null, Action<bool?>? onBroadcast = null, Action? onMarksChanged = null,
        Action? onFloatChanged = null, Func<string?>? onMatchReport = null,
        Action? onEmergencySchedule = null, Action? onForceEnter = null,
        Func<IReadOnlyList<EmergencyPet>>? onEmergencyPets = null, Action<int, ushort>? onEmergencySkill = null,
        Action? onLoadNonDeletable = null, Action<string>? onCommand = null)
    {
        AutoScaleMode = AutoScaleMode.None;
        _status = status;
        _onPreBattle = onPreBattle;
        _onHospital = onHospital;
        _onBroadcast = onBroadcast;
        _onMarksChanged = onMarksChanged;
        _onFloatChanged = onFloatChanged;
        _onMatchReport = onMatchReport;
        _onEmergencySchedule = onEmergencySchedule;
        _onForceEnter = onForceEnter;
        _onEmergencyPets = onEmergencyPets;
        _onEmergencySkill = onEmergencySkill;
        _onLoadNonDeletable = onLoadNonDeletable;
        _onCommand = onCommand;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
                 | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = TjTheme.Pane;
        ForeColor = Color.FromArgb(0x33, 0x33, 0x33);
        Font = _label;

        Buttons();
        MarkToggles();
        FloatToggle();
        AdvancedProtection();
        SetAdvancedVisible(false);
        SideTabs();
    }


    /// <summary>战斗播报、通用图标、天机计数、血脉标记四类，分类内滚动。</summary>
    private void MarkToggles()
    {
        _markOptions = new BattleDisplayOptionsPanel(Program.Config, () =>
        {
            bool delayEnabled = Program.Config.IsStuckMonitor;
            if (_stuckCheck is { } advanced && advanced.Checked != delayEnabled)
            {
                advanced.Checked = delayEnabled;
                StuckMonitorChanged?.Invoke(delayEnabled);
            }
            _onMarksChanged?.Invoke();
            Invalidate();
        }, _small);
        Controls.Add(_markOptions);
        LayoutMarks();
    }

    private void LayoutMarks()
    {
        if (_markOptions is null) return;
        int S(int value) => (int)Math.Round(value * _ui);
        _markOptions.SetUiScale(_ui);
        _markOptions.SetBounds(S(_battleOut ? 96 : 292), S(21), S((_battleOut ? 662 : 466) - 20), S(108));
    }

    private void SetMarksVisible(bool visible)
    {
        if (_markOptions is null) return;
        _markOptions.Visible = visible;
        if (visible) _markOptions.RefreshChecks();
    }

    private void ShowMarkOrder()
    {
        using var dialog = new BattleMarkOrderForm(Program.Config, ReadMarkOrderTeam);
        if (dialog.ShowDialog(FindForm()) != DialogResult.OK) return;
        // 不再提供整库血脉排序页；保存旧悬停偏好，避免图标快排改变其历史相对顺序。
        Program.Config.BloodlineMarkDisplayOrder ??= Program.Config.MarkDisplayOrder?.Where(BattleMarkOrder.IsBloodline).ToList() ?? new();
        Program.Config.MarkDisplayOrder = dialog.ResultOrder;
        Program.Config.MarkGroupDisplayOrder = dialog.ResultGroupOrder;
        Program.Config.MarkGroupVisibility = dialog.ResultGroupVisibility;
        Program.Config.TianjiCounterDisplayOrder = dialog.ResultCounterOrder;
        Program.Config.BattleSummaryOrder = dialog.ResultSummaryOrder;
        Program.Config.BattleSummaryVisibility = dialog.ResultSummaryVisibility;
        SavePanelSetting();
        _markOptions?.RefreshChecks();
        _onMarksChanged?.Invoke();
    }

    /// <summary>快捷区：本阵点兵开关（原来在基础设置 → 微端设置）。</summary>
    private void FloatToggle()
    {
        var cfg = Program.Config;
        _floatCheck = new TjCheck
        {
            Text = "本阵点兵", Left = 762, Top = 24, Width = 92, Height = 22, Font = _small,
            Checked = cfg.IsDetectionFloating
        };
        _floatCheck.CheckedChanged += (_, _) =>
        {
            if (_syncWorkspaceVisibility) return;
            if (_workspaceVisibility)
            {
                WorkspaceVisibilityChanged?.Invoke(_floatCheck.Checked, _broadcastCheck?.Checked == true);
                return;
            }
            cfg.IsDetectionFloating = _floatCheck.Checked;
            SavePanelSetting();
            _onFloatChanged?.Invoke();
        };
        Controls.Add(_floatCheck);

        // 2026-11-07 用户：战斗播报也放一个快捷开关，就在本阵点兵旁边。
        _broadcastCheck = new TjCheck
        {
            Text = "战斗播报", Left = 858, Top = 24, Width = 80, Height = 22, Font = _small,
            Checked = cfg.IsBroadcastExpanded
        };
        _broadcastCheck.CheckedChanged += (_, _) =>
        {
            if (_syncWorkspaceVisibility) return;
            if (_workspaceVisibility)
            {
                WorkspaceVisibilityChanged?.Invoke(_floatCheck?.Checked == true, _broadcastCheck.Checked);
                return;
            }
            _onBroadcast?.Invoke(_broadcastCheck.Checked);
        };
        Controls.Add(_broadcastCheck);
    }

    private TjCheck? _broadcastCheck;
    private bool _workspaceVisibility, _syncWorkspaceVisibility;
    internal event Action<bool, bool>? WorkspaceVisibilityChanged;

    internal void SyncWorkspaceVisibility(bool active, bool lineup, bool report)
    {
        _workspaceVisibility = active;
        _syncWorkspaceVisibility = true;
        try
        {
            if (_floatCheck is not null) _floatCheck.Checked = lineup;
            if (_broadcastCheck is not null) _broadcastCheck.Checked = report;
        }
        finally { _syncWorkspaceVisibility = false; }
    }

    internal void SetLiveViewActive(bool active)
    {
        if (_floatCheck is not null) _floatCheck.Enabled = !active;
        if (_broadcastCheck is not null) _broadcastCheck.Enabled = !active;
    }

    /// <summary>外部关掉播报窗时同步勾选状态（不重复触发）。</summary>
    public void SyncBroadcastChecked(bool on)
    {
        if (_broadcastCheck is null || _broadcastCheck.Checked == on) return;
        if (_workspaceVisibility) return;
        _syncWorkspaceVisibility = true;
        try { _broadcastCheck.Checked = on; }
        finally { _syncWorkspaceVisibility = false; }
    }

    /// <summary>进阶设置 → 智能保护：卡秒 / 卡匹配 / 卡模探针 + 复制证据。</summary>
    private void AdvancedProtection()
    {
        var cfg = Program.Config;
        TjCheck Add(string text, int left, int top, int width,
            Func<bool> get, Action<bool> set, string? on, string? off, string? tip, bool routeOption = false)
        {
            var c = new TjCheck { Text = text, Left = left, Top = top, Width = width, Height = 22, Font = _small, Checked = get() };
            c.CheckedChanged += (_, _) =>
            {
                if (c.Checked == get()) return; // 配置同步只回填控件，避免重复保存及应用。
                set(c.Checked);
                bool saved = cfg.TrySave();
                if (routeOption)
                {
                    var route = cfg.ProtectionChannelRequested
                        ? "新连接将尝试使用保护通道"
                        : "新连接将直连";
                    _status?.Invoke($"{(c.Checked ? on : off)}，{route}。当前连接不变，战后可更换房间重连。"
                        + (saved ? "" : "设置未保存，仅本次有效。"));
                }
                else if (!saved) _status?.Invoke("设置未保存，仅本次有效。请检查配置目录是否可写。");
                else if ((c.Checked ? on : off) is { } notice) _status?.Invoke(notice);
                _onMarksChanged?.Invoke();
            };
            if (tip is not null) _tip.SetToolTip(c, tip);
            _advancedControls.Add(c);
            Controls.Add(c);
            return c;
        }

        // 两列四行（2026-11-03 加「防禁赛」后 7 项）；行距 28，整体压在 132 高以内。
        _stuckCheck = Add("卡秒监测", 100, 20, 96,
            () => cfg.IsStuckMonitor, v =>
            {
                cfg.IsStuckMonitor = v;
                _markOptions?.RefreshChecks();
                StuckMonitorChanged?.Invoke(v);
            },
            "卡秒监测：已开启（每回合独立计时，结算后判定，只提醒）", "卡秒监测：已关闭",
            "每回合独立计时：结算后超过 9 秒才计一次，只提醒，不脱战");
        _matchCheck = Add("卡匹配监测", 100, 48, 96,
            () => cfg.IsMatchGuard, v => cfg.IsMatchGuard = v,
            "卡匹配监测：已开启（等待回执时记录时长）", "卡匹配监测：已关闭",
            "匹配或开战请求发出 5 秒后还没有有效回执，记录等待时长并继续匹配");
        _probeCheck = Add("卡模探针", 100, 76, 96,
            () => cfg.IsCardModelProbe, v => { cfg.IsCardModelProbe = v; ProbeChanged?.Invoke(v); },
            "卡模探针：已开启（只记录 0xB0003，不改包）", "卡模探针：已关闭",
            "只记录 Flash 发出的 0xB0003 位置和技能，不改包");
        Add("防禁赛", 100, 104, 96,
            () => cfg.AntiBanAfterLadder, v => { cfg.AntiBanAfterLadder = v; AntiBanChanged?.Invoke(v); },
            "防禁赛：已开启（打完天梯会问是否去宠物园打野怪）", "防禁赛：已关闭",
            "打完天梯弹窗询问：要不要去宠物园打一只野怪再匹配，打完自动回大剧院");
        Add("卡模预案", 200, 20, 90,
            () => cfg.IsSwapFix, v => { cfg.IsSwapFix = v; SwapFixChanged?.Invoke(v); },
            "卡模预案：已开启（换宠后画面卡住时，出招自动对准实际出战精灵）", "卡模预案：已关闭",
            "换宠卡模预案：发招前先核对出战位，位置/技能/目标不对就地改正");
        Add("防卡换刷", 200, 48, 90,
            () => cfg.ResistSwapRefresh, v => { cfg.ResistSwapRefresh = v; ResistChanged?.Invoke(v); },
            "防卡换刷已开启", "防卡换刷已关闭",
            "天梯或系别换宠后立即结算时，保护期为换宠后 3 秒。两项都关闭后，新连接直连，无需重启。", routeOption: true);
        Add("0回合拦截", 300, 48, 104,
            () => cfg.InterceptRoundZero, v => cfg.InterceptRoundZero = v,
            "0 回合拦截已开启", "0 回合拦截已关闭",
            "处理玩家对战第 0 回合判负。两项都关闭后，新连接直连，无需重启。", routeOption: true);
        Add("阵亡去重", 200, 76, 90,
            () => cfg.IsDedupDeath, v => { cfg.IsDedupDeath = v; DeathDedupChanged?.Invoke(v); },
            "阵亡去重：已开启（同一只宠阵亡后，同回合重复的伤害记录不再写血）", "阵亡去重：已关闭",
            "同一回合里同一只宠已经 0 血后，后面重复的伤害记录不再写血、不再触发阵亡规则；回血不受影响");
        Add("黑名单提醒", 300, 20, 104,
            () => cfg.RejectStallChallenges,
            v => { cfg.RejectStallChallenges = v; RejectStallChanged?.Invoke(v); },
            null, null, null);
        var report = new TjButton
        {
            Text = "举报反馈", Left = 524, Top = 94, Width = 96, Height = 22, Font = _small, Cursor = Cursors.Hand
        };
        report.Click += (_, _) => OpenReports?.Invoke();
        _tip.SetToolTip(report, "举报卡秒或查看卡加载证据");
        _advancedControls.Add(report);
        Controls.Add(report);

        var rosterEdit = new TjButton
        {
            Text = "屏蔽名单", Left = 418, Top = 94, Width = 96, Height = 22, Font = _small, Cursor = Cursors.Hand
        };
        rosterEdit.Click += (_, _) => OpenChallengeRoster?.Invoke();
        _tip.SetToolTip(rosterEdit, "查看当前同步的共享屏蔽名单");
        _advancedControls.Add(rosterEdit);
        Controls.Add(rosterEdit);

        var matchCopy = new TjButton
        {
            Text = "复制卡匹配证据", Left = 618, Top = 48, Width = 150, Height = 22, Font = _small, Cursor = Cursors.Hand
        };
        matchCopy.Click += (_, _) =>
        {
            var s = _onMatchReport?.Invoke();
            if (string.IsNullOrEmpty(s)) { _status?.Invoke("暂无卡匹配证据"); return; }
            try { Clipboard.SetText(s); _status?.Invoke("卡匹配证据已复制"); } catch { _status?.Invoke("复制失败"); }
        };

        var antiBan = new TjButton
        {
            Text = "防禁赛", Left = 774, Top = 48, Width = 112, Height = 22, Font = _small, Cursor = Cursors.Hand
        };
        antiBan.Click += (_, _) => AntiBanNow?.Invoke();
        _tip.SetToolTip(antiBan, "跳到宠物园打一只野怪，打完自动回原场景（天梯后防禁赛用）");

        _petCombo = new ComboBox
        {
            Left = 300, Top = 20, Width = 130, Height = 22, Font = _small,
            DropDownStyle = ComboBoxStyle.DropDownList
        };
        _skillCombo = new ComboBox
        {
            Left = 436, Top = 20, Width = 160, Height = 22, Font = _small,
            DropDownStyle = ComboBoxStyle.DropDownList
        };
        _petCombo.SelectedIndexChanged += (_, _) => FillSkills();

        _scheduleButton = new TjButton
        {
            Text = "仅手动执行",
            Left = 696, Top = 20, Width = 100, Height = 22, Font = _small,
            Enabled = false
        };

        var now = new TjButton
        {
            Text = "立即执行", Left = 300, Top = 48, Width = 100, Height = 22, Font = _small, Cursor = Cursors.Hand,
            Enabled = _onEmergencySkill is not null
        };
        now.Click += (_, _) =>
        {
            if (_petCombo?.SelectedItem is not EmergencyPet pet || _skillCombo?.SelectedItem is not EmergencySkill sk)
            { _status?.Invoke("应急操作：先选宠物和技能"); return; }
            _onEmergencySkill?.Invoke(pet.Index, sk.Id);
        };

        var force = new TjButton
        {
            Text = "强进对局", Left = 406, Top = 48, Width = 100, Height = 22, Font = _small, Cursor = Cursors.Hand,
            Enabled = _onForceEnter is not null
        };
        force.Click += (_, _) => _onForceEnter?.Invoke();

        var loadKey = new TjButton
        {
            Text = "免删库技能统计", Left = 418, Top = 20, Width = 136, Height = 22, Font = _small, Cursor = Cursors.Hand,
            Enabled = _onLoadNonDeletable is not null
        };
        loadKey.Click += (_, _) => _onLoadNonDeletable?.Invoke();
        var hitStats = new TjButton
        {
            Text = "必中／非必中技能统计", Left = 564, Top = 20, Width = 146, Height = 22,
            Font = _small, Cursor = Cursors.Hand
        };
        hitStats.Click += (_, _) =>
        {
            using var dialog = new SkillHitStatsForm();
            dialog.ShowDialog(FindForm());
        };

        // 旧应急操作控件不随进阶设置切页显示，战斗中的应急浮窗有独立入口。
        Control[] hiddenEmergency = [matchCopy, antiBan, _petCombo, _skillCombo, now, _scheduleButton, force];
        foreach (var control in hiddenEmergency) control.Visible = false;
        Controls.AddRange(hiddenEmergency);
        _advancedControls.AddRange([loadKey, hitStats]);
        Controls.AddRange([loadKey, hitStats]);
        AddMicroCheck();
        AddElementLadderControls();
    }

    private void AddElementLadderControls()
    {
        var cfg = Program.Config;
        var label = new Label
        {
            Text = "系别模式", Left = 418, Top = 56, Width = 64, Height = 22,
            Font = _small, TextAlign = ContentAlignment.MiddleLeft,
        };
        var locked = new TjCheck
        {
            Text = "锁定天梯", Left = 484, Top = 56, Width = 82, Height = 22, Font = _small,
            Checked = !cfg.ElementAutoManagement && cfg.LockLadderInElementMode,
        };
        _elementLadderLock = locked;
        locked.CheckedChanged += (_, _) =>
        {
            if (!_syncElementLadder && !cfg.ElementAutoManagement) ElementLadderChanged?.Invoke(false, locked.Checked);
        };
        var auto = new TjRadio
        {
            Text = "自动管理", Left = 568, Top = 56, Width = 84, Height = 22, Font = _small,
            Group = "ElementLadder", Checked = cfg.ElementAutoManagement,
        };
        var manual = new TjRadio
        {
            Text = "手动管理", Left = 654, Top = 56, Width = 84, Height = 22, Font = _small,
            Group = "ElementLadder", Checked = !cfg.ElementAutoManagement,
        };
        auto.Click += (_, _) => ElementLadderChanged?.Invoke(true, locked.Checked);
        manual.Click += (_, _) => ElementLadderChanged?.Invoke(false, cfg.LockLadderInElementMode);
        _tip.SetToolTip(locked, "拦住新的普通天梯匹配，系别匹配照常。");
        _tip.SetToolTip(auto, "按当前房间返回的系别阵容管理普通天梯，未收到时不锁定。");
        _tip.SetToolTip(manual, "恢复上次手动选择，由你决定何时锁定或解除。");
        Control[] controls = [label, locked, auto, manual];
        _advancedControls.AddRange(controls);
        Controls.AddRange(controls);
        SyncElementLadderLock(null);
    }

    internal void SyncElementLadderLock(bool? observed)
    {
        if (_elementLadderLock is not { } check) return;
        var cfg = Program.Config;
        bool auto = cfg.ElementAutoManagement;
        bool value = auto ? observed == true : cfg.LockLadderInElementMode;
        string text = auto && !observed.HasValue ? "等待阵容" : "锁定天梯";
        if (check.Checked == value && check.Enabled == !auto && check.Text == text) return;
        _syncElementLadder = true;
        try
        {
            check.Text = text;
            check.Enabled = !auto;
            check.Checked = value;
        }
        finally { _syncElementLadder = false; }
    }

    private void AddMicroCheck()
    {
        var cfg = Program.Config;
        var check = new TjCheck
        {
            Text = "微操检查", Left = 632, Top = 94, Width = 84, Height = 22,
            Font = _small, Checked = cfg.MicroPreparationCheck,
        };
        var result = new Label
        {
            Left = 720, Top = 94, Width = 228, Height = 22, Font = _small,
            TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true, Visible = false,
        };
        _microCheckResult = result;
        _tip.SetToolTip(check, "只读最近一次背包快照，核对阵容、技能和剩余 PP。将鼠标移到结果上查看详情。");
        check.CheckedChanged += (_, _) =>
        {
            cfg.MicroPreparationCheck = check.Checked;
            SavePanelSetting();
            result.Visible = check.Checked && _mode == 1;
        };
        result.VisibleChanged += (_, _) => RefreshMicroCheck();
        _advancedControls.Add(check);
        Controls.AddRange([check, result]);
    }

    internal void RefreshMicroCheck()
    {
        if (_microCheckResult is not { Visible: true } result || InspectMicroPreparation is not { } inspect) return;
        var (summary, details) = inspect();
        if (result.Text != summary) result.Text = summary;
        if (_tip.GetToolTip(result) != details) _tip.SetToolTip(result, details);
    }

    private void FillSkills()
    {
        if (_skillCombo is null) return;
        _skillCombo.Items.Clear();
        if (_petCombo?.SelectedItem is EmergencyPet p)
            foreach (var s in p.Skills) _skillCombo.Items.Add(s);
        if (_skillCombo.Items.Count > 0) _skillCombo.SelectedIndex = 0;
    }

    private void RefreshEmergencyPets()
    {
        if (_petCombo is null) return;
        var keep = (_petCombo.SelectedItem as EmergencyPet)?.Index ?? 0;
        _petCombo.Items.Clear();
        var pets = _onEmergencyPets?.Invoke();
        if (pets is not null)
            foreach (var p in pets) _petCombo.Items.Add(p);
        if (_petCombo.Items.Count > 0)
        {
            int idx = 0;
            for (int i = 0; i < _petCombo.Items.Count; i++)
                if (_petCombo.Items[i] is EmergencyPet p && p.Index == keep) { idx = i; break; }
            _petCombo.SelectedIndex = idx;
        }
        FillSkills();
    }

    /// <summary>外部（本阵点兵右上角关闭）同步勾选状态，不重复保存。</summary>
    public void SetFloatChecked(bool value)
    {
        if (_floatCheck is null || _floatCheck.Checked == value) return;
        _floatCheck.Checked = value;
    }

    /// <summary>左侧基础功能与进阶设置。</summary>
    private void SideTabs()
    {
        string[] names =
        [
            "基础功能", "进阶设置",
        ];
        for (int i = 0; i < names.Length; i++)
        {
            var t = new SideTab
            {
                Text = names[i], Left = 10, Top = 8 + i * 36, Width = 66, Height = 30,
                Font = _small, Selected = i == 0, Tag = i
            };
            t.Click += (_, _) => SelectMode((int)t.Tag!);
            _tabs.Add(t);
            Controls.Add(t);
        }
    }

    /// <summary>自动/手动打开应急操作：切到进阶设置并刷新宠物、技能下拉框。</summary>
    public void ShowEmergency()
    {
        SelectMode(1);
        RefreshEmergencyPets();
    }

    /// <summary>截图预览：没有战斗数据时也塞一只美狄亚，检查下拉框和按钮版面。</summary>
    public void ShowEmergencyPreview()
    {
        SelectMode(1);
        _petCombo!.Items.Clear();
        _petCombo.Items.Add(new EmergencyPet(1, "美狄亚", new[]
        {
            new EmergencySkill(0x0A56, "黯月凝风"),
            new EmergencySkill(0x0A57, "怅语别吟"),
            new EmergencySkill(0x0A58, "远信遗音"),
            new EmergencySkill(0x0A59, "鸩羽长锋"),
        }));
        _petCombo.SelectedIndex = 0;
        FillSkills();
    }

    private readonly ClientTransition _modeMotion = new();

    private void SelectMode(int mode)
    {
        bool changed = _mode != mode;
        _modeMotion.Stop(complete: true);
        _mode = mode;
        for (int i = 0; i < _tabs.Count; i++)
        {
            _tabs[i].Selected = i == mode;
            _tabs[i].Invalidate();
        }
        SetBaseVisible(mode == 0);
        SetAdvancedVisible(mode == 1);
        if (mode == 1) RefreshEmergencyPets();
        if (changed && mode is 0 or 1) _modeMotion.Reveal(this, mode == 0 ? _quickButtons : _advancedControls);
        Invalidate();
    }

    private void SetBaseVisible(bool v)
    {
        SetMarksVisible(v);
        if (_floatCheck is not null) _floatCheck.Visible = v;
        if (_broadcastCheck is not null) _broadcastCheck.Visible = v;
        foreach (var b in _quickButtons) b.Visible = v;
        if (_battleIcon is not null) _battleIcon.Visible = v && !_battleOut;
    }

    private void SetAdvancedVisible(bool v)
    {
        foreach (var c in _advancedControls) c.Visible = v;
        if (_microCheckResult is not null) _microCheckResult.Visible = v && Program.Config.MicroPreparationCheck;
    }

    /// <summary>战况展开到右侧播报窗：收起战况面板，战斗显示区随之加宽。</summary>
    public void SetBattleOut(bool expanded)
    {
        if (_battleOut == expanded) return;
        _battleOut = expanded;
        if (expanded) SelectMode(0);
        // 左侧子选项独立于战况面板。
        SetBaseVisible(_mode == 0);
        SetAdvancedVisible(_mode == 1);
        LayoutMarks();
        Invalidate();
    }

    private void Buttons()
    {
        // 快捷区按两列排：标签和左列按钮同起点，下拉框和右列按钮同起点。
        const int leftColumn = 762, rightColumn = 854, columnWidth = 84, buttonHeight = 22;
        var heightLabel = new Label
        {
            Text = "状态栏高度：", Left = leftColumn, Top = 50, Width = columnWidth, Height = 22, Font = _small,
            TextAlign = ContentAlignment.MiddleLeft
        };
        var heightMode = new ComboBox
        {
            Left = rightColumn, Top = 50, Width = columnWidth, Height = 22, Font = _small,
            DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "状态栏高度"
        };
        // 原生/主题下拉框的实际高度由字体决定；标签随它居中，缩放或重建句柄后也不留旧22px。
        void AlignHeightRow()
        {
            int itemHeight = Math.Max(1, heightMode.Font.Height);
            if (heightMode.DrawMode == DrawMode.OwnerDrawFixed && heightMode.ItemHeight != itemHeight)
                heightMode.ItemHeight = itemHeight;
            heightLabel.Font = heightMode.Font;
            heightLabel.SetBounds(heightLabel.Left, heightMode.Top, heightLabel.Width, heightMode.Height);
        }
        heightMode.FontChanged += (_, _) => AlignHeightRow();
        heightMode.SizeChanged += (_, _) => AlignHeightRow();
        heightMode.LocationChanged += (_, _) => AlignHeightRow();
        heightMode.HandleCreated += (_, _) => AlignHeightRow();
        AlignHeightRow();
        heightMode.Items.AddRange(new object[] { "自动展开", "固定展开" });
        heightMode.SelectedIndex = Program.Config.FixedMarkBarHeight ? 1 : 0;
        heightMode.SelectedIndexChanged += (_, _) =>
        {
            bool expanded = heightMode.SelectedIndex == 1;
            if (Program.Config.FixedMarkBarHeight == expanded) return;
            Program.Config.FixedMarkBarHeight = expanded;
            SavePanelSetting();
            MarkBarLayoutChanged?.Invoke();
        };
        const string heightHelp = "自动展开：标记多时增加高度。固定展开：始终预留完整标记区，避免对局中突然增高。";
        _tip.SetToolTip(heightLabel, heightHelp);
        _tip.SetToolTip(heightMode, heightHelp);

        var hospital = new TjButton
        {
            Text = "医院回血", Left = rightColumn, Top = 78, Width = columnWidth, Height = buttonHeight, Font = _small, Cursor = Cursors.Hand,
            Enabled = _onHospital is not null
        };
        hospital.Click += (_, _) => _onHospital?.Invoke();

        // 战况面板右上角：只有一个「弹出小窗」图标（不带文字）。
        if (_onBroadcast is not null)
        {
            var broadcast = new PopupIcon { Left = 244, Top = 1, Width = 20, Height = 20 };
            broadcast.Click += (_, _) => _onBroadcast.Invoke(null);
            _tip.SetToolTip(broadcast, "战斗播报（贴在主窗右侧）");
            _battleIcon = broadcast;
            Controls.Add(broadcast);
        }

        // 压血统一由顶栏“压精力”打开，快捷区用于玩家自定义标记顺序。
        var order = new TjButton
        {
            Text = "标记排序", Left = leftColumn, Top = 105, Width = columnWidth, Height = buttonHeight, Font = _small, Cursor = Cursors.Hand
        };
        order.Click += (_, _) => ShowMarkOrder();
        _tip.SetToolTip(order, "图标类型、天机计数和摘要分别排序；计数页可按本队筛选目标标记。");

        var plan = new TjButton
        {
            Text = "自定义方案", Left = leftColumn, Top = 78, Width = columnWidth, Height = buttonHeight, Font = _small, Cursor = Cursors.Hand,
            Enabled = _onCommand is not null
        };
        plan.Click += (_, _) => _onCommand?.Invoke("执行方案");

        Control[] buttons = { heightLabel, heightMode, plan, hospital, order };
        Controls.AddRange(buttons);
        _quickButtons.AddRange(buttons);
    }

    public void Bind(BattleInsight? insight)
    {
        _insight = insight ?? BattleInsight.Empty;
        if (!Visible) return;
        Invalidate();
    }

    public BattleInsight Insight => _insight;

    /// <summary>「复制战报」用的纯文本摘要（贴给队友看的那种）。</summary>
    public string Report()
    {
        var i = _insight;
        var sb = new StringBuilder();
        sb.Append("天机对战助手 · ").Append(i.RoundText).Append(' ').Append(i.Verdict).AppendLine();
        sb.Append("我方 ").Append(i.Mine.AliveText).Append("  精力 ").Append(i.Mine.HpPercent).Append("%  PP ")
          .Append(i.Mine.PpLeft).Append("（空槽 ").Append(i.Mine.PpEmpty).Append("）").AppendLine();
        sb.Append("对方 ").Append(i.Rival.AliveText).Append("  精力 ").Append(i.Rival.HpPercent).Append("%  PP ")
          .Append(i.Rival.PpLeft).Append("（空槽 ").Append(i.Rival.PpEmpty).Append("）").AppendLine();
        sb.Append("暴击 ").Append(i.MyCrits).Append(':').Append(i.RivalCrits)
          .Append("  指令条 ").Append(i.Bar.ToString()).Append(" canCombat=0x").Append(i.CanCombat.ToString("X2"));
        return sb.ToString();
    }

    public void SetUiScale(float scale)
    {
        _ui = UiScaling.ControlScale(scale);
        UiScaling.Apply(this, _ui);
        LayoutMarks();
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var stateSave = e.Graphics.Save();
        if (Math.Abs(_ui - 1f) >= 0.001f) e.Graphics.ScaleTransform(_ui, _ui);
        try {
        var g = e.Graphics;
        g.Clear(TjTheme.AF(BackColor));
        if (LiquidGlassTheme.Active) LiquidGlassTheme.Canvas(g, new Rectangle(0, 0, (int)Math.Ceiling(ClientSize.Width / _ui), (int)Math.Ceiling(ClientSize.Height / _ui)));
        g.SmoothingMode = SmoothingMode.None;
        var panels = LayoutPanels();
        var titles = LayoutTitles();
        using var border = new Pen(TjTheme.AL(BasicSettingsPanel.Edge), 1f);
        for (int i = 0; i < panels.Length; i++)
        {
            var p = panels[i];
            if (LiquidGlassTheme.Active) LiquidGlassTheme.Material(g, p, LiquidGlassTheme.Panel, TjTheme.CardRadius);
            TjTheme.RoundEdge(g, border.Color, p, TjTheme.CardRadius);   // 4px 圆角
            DrawText(g, titles[i], _title, new Rectangle(p.X + 4, p.Y + 2, p.Width - 8, 18),
                Color.FromArgb(0x33, 0x33, 0x33));
        }

        if (_mode == 0)
        {
            TjTheme.RoundEdge(g, border.Color, new Rectangle(6, 0, 74, 132), TjTheme.CardRadius);   // 左侧子选项栏始终在
            if (!_battleOut) PaintBattle(g);          // 战况已展开到右侧时，本页不再画战况
            var display = panels[^2];
            g.DrawLine(border, display.X + 9, 44, display.Right - 9, 44);
        }
        else if (_mode == 1)
        {
            g.DrawLine(border, 408, 4, 408, 128);
        }
        }
        finally { e.Graphics.Restore(stateSave); }
    }

    private void PaintBattle(Graphics g)
    {
        var i = _insight;
        const int x = 92;   // 86 + 6：左侧让出「基础功能 / 进阶 / 高级」子选项栏
        if (!i.InBattle)
        {
            DrawLabel(g, "等待战斗…", x, 36, Color.FromArgb(0x88, 0x88, 0x88));
            DrawLabel(g, "进战斗后自动读取", x, 58, Color.FromArgb(0xA0, 0xA0, 0xA0), _small);
            DrawLabel(g, "0x0B0001 / 0x0B0004", x, 78, Color.FromArgb(0xA0, 0xA0, 0xA0), _small);
            return;
        }

        DrawLabel(g, i.RoundText, x, 24, Color.FromArgb(0x33, 0x33, 0x33));
        var verdict = i.Verdict;
        var vc = verdict == "优势" ? Color.FromArgb(0x2E, 0x7D, 0x32)
               : verdict == "劣势" ? Color.FromArgb(0xC6, 0x28, 0x28)
               : Color.FromArgb(0x6B, 0x6B, 0x6B);
        DrawLabel(g, "局面 " + verdict, x + 98, 24, vc);

        DrawLabel(g, "我方 " + i.Mine.AliveText + "   对方 " + i.Rival.AliveText, x, 47, Color.FromArgb(0x33, 0x33, 0x33));
        DrawLabel(g, "强化 " + i.Mine.Up + " 弱化 " + i.Mine.Down + " 异常 " + i.Mine.Buffs, x, 70,
            Color.FromArgb(0x55, 0x55, 0x55), _small);
        var state = i.Finished != 0 ? "已结算" : "进行中";
        DrawLabel(g, state + " · 上场 #" + i.MyActiveIndex + " / #" + i.RivalActiveIndex, x, 92,
            Color.FromArgb(0x55, 0x55, 0x55), _small);

        if (Program.Config.MarkGuardReadouts ?? Program.Config.MarkGuard)
        {
            var guard = $"防控 对方{i.RivalControlLabel} · 我方{i.MyControlLabel}";
            DrawLabel(g, guard, x, 112, i.RivalControlLabel != "无" ? Color.FromArgb(0xC6, 0x28, 0x28) : Color.FromArgb(0x2E, 0x7D, 0x32), _small);
        }
    }

    private void DrawText(Graphics g, string text, Font font, Rectangle box, Color color) =>
        TjTheme.DrawPanelText(g, text, font, box, color, _ui);

    private void DrawLabel(Graphics g, string text, int x, int y, Color color, Font? font = null)
    {
        DrawText(g, text, font ?? _label, new Rectangle(x, y, 400, 18), color);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _modeMotion.Dispose();
        base.Dispose(disposing);
        if (disposing)
        {
            _label.Dispose();
            _title.Dispose();
            _small.Dispose();
            _tip.Dispose();
        }
    }

    /// <summary>左侧子选项：白底细边，选中时蓝边 + 实心星。</summary>
    private sealed class SideTab : Control
    {
        public bool Selected { get; set; }

        public SideTab()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
                     | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Color.White;
            Cursor = Cursors.Hand;
            Height = 30;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(TjTheme.AF(Color.White));
            if (LiquidGlassTheme.Active) LiquidGlassTheme.Material(g, ClientRectangle,
                Selected ? LiquidGlassTheme.Selected : LiquidGlassTheme.Panel, TjTheme.BoxRadius);
            g.SmoothingMode = SmoothingMode.None;
            TjTheme.RoundEdge(g, Selected ? Color.FromArgb(0x0A, 0x84, 0xFF) : Color.FromArgb(0xC8, 0xC8, 0xC8),
                new Rectangle(0, 0, Width, Height), TjTheme.BoxRadius);   // 3px 圆角
            var text = (Selected ? "★ " : "☆ ") + Text;
            TextRenderer.DrawText(g, text, Font, new Rectangle(0, 0, Width, Height),
                TjTheme.AT(Selected ? Color.FromArgb(0x0A, 0x60, 0xC0) : Color.FromArgb(0x33, 0x33, 0x33)),
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter
                | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
        }
    }

    /// <summary>战况右上角的「弹出小窗」图标：一个带标题栏的小窗 + 向外箭头；悬停变灰。</summary>
    private sealed class PopupIcon : Control
    {
        private bool _hover;

        public PopupIcon()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
                     | ControlStyles.OptimizedDoubleBuffer, true);
            Cursor = Cursors.Hand;
            BackColor = Color.White;
        }

        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            var back = _hover ? Color.FromArgb(0xE4, 0xE4, 0xE4) : Color.White;
            g.Clear(TjTheme.AF(back));
            if (LiquidGlassTheme.Active) LiquidGlassTheme.Material(g, ClientRectangle,
                _hover ? LiquidGlassTheme.Selected : LiquidGlassTheme.Card, 5);
            using var pen = new Pen(TjTheme.AL(Color.FromArgb(0x55, 0x55, 0x55)), 1f);
            // 后面的小窗（只露右上角）
            g.DrawRectangle(pen, 8, 2, 9, 7);
            g.DrawLine(pen, 8, 4, 16, 4);
            // 前面的小窗盖住重叠部分
            using (var brush = new SolidBrush(TjTheme.AF(back)))
                g.FillRectangle(brush, 3, 6, 11, 10);
            g.DrawRectangle(pen, 3, 6, 10, 9);
            g.DrawLine(pen, 3, 8, 12, 8);
        }
    }
}
