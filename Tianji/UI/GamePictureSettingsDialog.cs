using Tianji.Core.Behavior;

namespace Tianji.UI;

internal sealed class GamePictureSettingsDialog : ClientSurfaceForm
{
    private static readonly Font HeadingFont = UiFont.Pt("Microsoft YaHei UI", 9f, FontStyle.Bold);
    private readonly TjRadio _reduced;
    private readonly TjCombo _load;
    private readonly TjCombo _backend;
    private readonly TjCombo _battleUi;
    private readonly Label _targetRate;
    private readonly Label _componentStatus;
    private readonly TjButton _importComponent, _removeComponent;
    private bool _componentBusy;
    private readonly Label _staticBackgroundStatus;
    private readonly TjButton _chooseStaticBackground;
    private readonly TjButton _applySettings, _resetStaticBackground;
    public byte[]? SelectedStaticBackground { get; private set; }
    public bool ClearStaticBackground { get; private set; }
    public bool StaticBackgroundChanged => SelectedStaticBackground is not null || ClearStaticBackground;

    public bool ReducedInference => _reduced.Checked;
    public RifeLoadProfile LoadProfile => (RifeLoadProfile)_load.SelectedIndex;
    public GameFrameBackend Backend => (GameFrameBackend)_backend.SelectedIndex;
    public bool LegacyCombatUi48 => _battleUi.SelectedIndex == 1;
    public event EventHandler? ImportComponentRequested;
    public event EventHandler? RemoveComponentRequested;
    public event EventHandler? ChooseStaticBackgroundRequested;

    public GamePictureSettingsDialog(int targetRate, bool reduced, RifeLoadProfile load,
        GameFrameBackend backend, bool hasLite, bool componentInstalled, bool componentBundled,
        bool hasStaticBackground = false, bool legacyCombatUi48 = false)
    {
        Text = "天机 · 画面设置";
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        AutoScaleMode = AutoScaleMode.None;
        ShowInTaskbar = false;
        MaximizeBox = false;
        MinimizeBox = false;
        ClientSize = new Size(440, 560);
        Font = TjTheme.Ui;
        BackColor = Color.FromArgb(0xF0, 0xF0, 0xF0);
        ForeColor = Color.FromArgb(0x33, 0x33, 0x33);

        _targetRate = new Label
        {
            Bounds = new Rectangle(16, 15, 180, 24), Font = HeadingFont,
        };
        UpdatePresentationRate(targetRate);
        var rateHint = Detail("在「播放控制」中修改", 248, 15, 176, 24);
        rateHint.TextAlign = ContentAlignment.TopRight;

        var strategy = new ClientGlassPanel { Bounds = new Rectangle(16, 48, 408, 111), BackColor = Color.White };
        strategy.Controls.Add(new ClientGlassPanel
        {
            Bounds = new Rectangle(14, 11, 3, 15), BackColor = Color.FromArgb(0xCB, 0xA3, 0x60),
        });
        strategy.Controls.Add(new Label { Text = "画面策略", Bounds = new Rectangle(24, 9, 114, 20), Font = HeadingFont });
        var full = new TjRadio
        {
            Text = "画质优先", Group = "strategy", Bounds = new Rectangle(14, 32, 112, 22),
            Checked = !reduced, Font = TjTheme.Ui,
        };
        _reduced = new TjRadio
        {
            Text = "流畅优先", Group = "strategy", Bounds = new Rectangle(14, 70, 112, 22),
            Checked = reduced, Font = TjTheme.Ui,
        };
        strategy.Controls.AddRange(new Control[]
        {
            full, _reduced,
            Detail("全尺寸处理，保留更多特效细节。", 136, 34, 255, 24),
            Detail("缩小处理尺寸，血条和技能栏保持清晰。", 136, 72, 255, 28),
        });

        var budget = new ClientGlassPanel { Bounds = new Rectangle(16, 167, 408, 64), BackColor = Color.White };
        budget.Controls.Add(new Label { Text = "处理预算", Bounds = new Rectangle(14, 11, 112, 22), Font = HeadingFont });
        _load = new TjCombo
        {
            AccessibleName = "处理预算",
            Bounds = new Rectangle(136, 8, 255, 24),
            Font = TjTheme.Ui,
            Items = new[] { "节能 · 最高 48 帧", "均衡", "性能", "最高预算" },
            SelectedIndex = Enum.IsDefined(load) ? (int)load : (int)RifeLoadProfile.Balanced,
        };
        budget.Controls.Add(_load);
        budget.Controls.Add(Detail("预算越高，客户端越积极地处理画面。", 14, 39, 377, 20));

        var engine = new ClientGlassPanel { Bounds = new Rectangle(16, 239, 408, 64), BackColor = Color.White };
        engine.Controls.Add(new Label { Text = "画面引擎", Bounds = new Rectangle(14, 11, 112, 22), Font = HeadingFont });
        _backend = new TjCombo
        {
            AccessibleName = "画面引擎",
            Bounds = new Rectangle(136, 8, 255, 24),
            Font = TjTheme.Ui,
        };
        engine.Controls.Add(_backend);
        engine.Controls.Add(Detail("实验引擎遇到兼容问题时自动切回经典引擎。", 14, 39, 377, 20));

        var component = new ClientGlassPanel { Bounds = new Rectangle(16, 311, 408, 44), BackColor = Color.White };
        _componentStatus = Detail("", 14, 13, 178, 20);
        _importComponent = new TjButton { Text = "导入组件…", Bounds = new Rectangle(203, 9, 94, 26), Font = TjTheme.Ui };
        _removeComponent = new TjButton { Text = "移除组件", Bounds = new Rectangle(305, 9, 87, 26), Font = TjTheme.Ui };
        _importComponent.Click += (_, e) => ImportComponentRequested?.Invoke(this, e);
        _removeComponent.Click += (_, e) => RemoveComponentRequested?.Invoke(this, e);
        component.Controls.AddRange(new Control[] { _componentStatus, _importComponent, _removeComponent });
        UpdateComponent(componentInstalled, componentBundled, hasLite, backend);

        var staticBackground = new ClientGlassPanel { Bounds = new Rectangle(16, 363, 408, 76), BackColor = Color.White };
        _staticBackgroundStatus = Detail(hasStaticBackground ? "本机静态图片 · 极限流畅时生效" : "默认163背景 · 极限流畅时生效", 14, 8, 380, 20);
        _chooseStaticBackground = new TjButton { Text = "选择本机图片…", Bounds = new Rectangle(14, 36, 176, 26), Font = TjTheme.Ui };
        var resetBackground = new TjButton { Text = "恢复163背景", Bounds = new Rectangle(204, 36, 188, 26), Font = TjTheme.Ui };
        _resetStaticBackground = resetBackground;
        _chooseStaticBackground.Click += (_, e) => ChooseStaticBackgroundRequested?.Invoke(this, e);
        resetBackground.Click += (_, _) => { SelectedStaticBackground = null; ClearStaticBackground = true; _staticBackgroundStatus.Text = "默认163背景 · 点击应用保存"; };
        staticBackground.Controls.AddRange(new Control[] { _staticBackgroundStatus, _chooseStaticBackground, resetBackground });

        var battleUi = new ClientGlassPanel { Bounds = new Rectangle(16, 447, 408, 55), BackColor = Color.White };
        battleUi.Controls.Add(new Label { Text = "战斗界面", Bounds = new Rectangle(14, 8, 112, 22), Font = HeadingFont });
        _battleUi = new TjCombo
        {
            AccessibleName = "战斗界面", Bounds = new Rectangle(136, 5, 255, 24), Font = TjTheme.Ui,
            Items = new[] { "当前战斗界面（默认）", "旧版战斗界面（48帧）" }, SelectedIndex = legacyCombatUi48 ? 1 : 0,
        };
        battleUi.Controls.Add(_battleUi);
        battleUi.Controls.Add(Detail("切换后，刷新重登生效。", 136, 32, 255, 20));

        var cancel = new TjButton
        {
            Text = "取消", DialogResult = DialogResult.Cancel, Bounds = new Rectangle(248, 518, 82, 26), Font = TjTheme.Ui,
        };
        var apply = new TjButton
        {
            Text = "应用", DialogResult = DialogResult.OK, Bounds = new Rectangle(342, 518, 82, 26), Font = TjTheme.Ui,
        };
        _applySettings = apply;
        Controls.AddRange(new Control[] { _targetRate, rateHint, strategy, budget, engine, component, staticBackground, battleUi, cancel, apply });
        AcceptButton = apply;
        CancelButton = cancel;
    }

    internal void UpdatePresentationRate(int rate) =>
        _targetRate.Text = rate is 48 or 60 ? $"目标帧率　{rate} 帧" : "目标帧率　24 帧 · 原画";

    internal void SetComponentBusy()
    {
        _componentBusy = true;
        _componentStatus.Text = "正在处理插帧组件…";
        _importComponent.Enabled = _removeComponent.Enabled = false;
    }

    internal void SetStaticBackgroundBusy(bool busy)
    {
        _chooseStaticBackground.Enabled = !busy;
        _applySettings.Enabled = _resetStaticBackground.Enabled = !busy;
        if (busy) _staticBackgroundStatus.Text = "正在准备静态图片…";
    }
    internal void SetStaticBackground(byte[] image)
    {
        SelectedStaticBackground = image; ClearStaticBackground = false;
        _staticBackgroundStatus.Text = "本机静态图片已选择 · 点击应用保存";
    }
    internal void StaticBackgroundFailed() => _staticBackgroundStatus.Text = "图片未应用，请重新选择";

    internal void UpdateComponent(bool installed, bool bundled, bool hasLite, GameFrameBackend backend)
    {
        _componentBusy = false;
        _componentStatus.Text = bundled ? "插帧组件 · 已内置" : installed ? "插帧组件 · 已安装" : "插帧组件 · 未安装";
        _importComponent.Enabled = !bundled;
        _removeComponent.Enabled = installed && !bundled;
        string[] backends = { "经典引擎", "NVIDIA 光流 · 实验", "GPU 块匹配 · 实验", "Lite 模型 · 实验" };
        _backend.Items = hasLite ? backends : backends[..^1];
        _backend.SelectedIndex = (uint)backend < _backend.Items.Length ? (int)backend : (int)GameFrameBackend.Standard;
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        base.OnFormClosing(e);
        if (_componentBusy && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            DialogResult = DialogResult.None;
        }
    }

    protected override bool UseWindowTransition => !_componentBusy && base.UseWindowTransition;

    private static Label Detail(string text, int x, int y, int width, int height) => new()
    {
        Text = text, Bounds = new Rectangle(x, y, width, height), ForeColor = Color.DimGray, Font = TjTheme.Ui,
    };
}
