using System.Drawing;
using System.Drawing.Drawing2D;
using Tianji.Core;
using Tianji.Core.Behavior;

namespace Tianji.UI;

/// <summary>
/// 五个白底细边面板 + Qt 风格控件；全部自绘，避免原生控件在离屏截图里发黑/丢文字。
/// </summary>
internal sealed class BasicSettingsPanel : UserControl
{
    // 以前面板底边贴着最后 1px 白色再接灰线，用户说"底下白色多余、衔接不好"。
    private const int Row1 = 30;
    private const int Row2 = 65;
    private const int Row3 = 100;
    private const int PlaybackSpeedRow = 24;
    private const int PlaybackQualityRow = 50;
    private const int PlaybackRenderRow = 76;
    private const int PlaybackFpsRow = 102;
    private static readonly string[] NativePresentationRates = ["24 帧 · 原画"];
    private static readonly string[] InterpolatedPresentationRates = ["24 帧 · 原画", "48 帧", "60 帧"];

    // 五块面板铺满整行（左右各留 6px、块间统一 6px），以前右边空出 35px、间距 7px，
    // 面板方角 + 控件方角/圆角混用 → 看着"边缘角角的、凹凸不平"。现在面板与控件统一 3~4px 圆角、同一描边色。
    private static readonly Rectangle[] Panels =
    {
        new(6, 0, 305, 127),
        new(317, 0, 228, 127),
        new(551, 0, 93, 127),
        new(650, 0, 171, 127),
        new(827, 0, 126, 127),
    };

    /// <summary>面板/输入框统一描边色与圆角。</summary>
    internal static readonly Color Edge = Color.FromArgb(0xDC, 0xDC, 0xDC);
    internal static int PanelRadius => TjTheme.CardRadius;
    internal static int BoxRadius => TjTheme.BoxRadius;

    /// <summary>抗锯齿圆角描边（只在小图元上开 AA）。</summary>
    internal static void RoundRect(Graphics g, Rectangle r, int radius, Color edge, Color? fill = null)
    {
        var old = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var path = TjTheme.Rounded(r, radius))
        {
            if (fill is { } f)
            {
                if (LiquidGlassTheme.Active) LiquidGlassTheme.Material(g, r, TjTheme.AF(f), radius);
                else { using var b = new SolidBrush(TjTheme.AF(f)); g.FillPath(b, path); }
            }
            using var p = new Pen(TjTheme.AL(edge));
            g.DrawPath(p, path);
        }
        g.SmoothingMode = old;
    }

    private static readonly string[] Titles = { "游戏选项", "播放控制", "模式选择", "微端设置", "其它操作" };

    private readonly AppConfig _cfg;
    private float _ui = 1f;
    private readonly Action<string>? _status;
    private readonly Action<decimal>? _speed;
    private readonly Func<Task>? _repairGuide;
    private TjSpin _speedSpin = null!;
    private TjCombo _presentationRate = null!;
    private TjButton _pictureSettings = null!;
    private bool _syncPresentationRate;
    private bool _syncSpeed;
    private bool _inBattle;


    /// <summary>任一控件改值并落盘后触发：由主窗把设置推到 Flash / 运行时 / 浮窗。</summary>
    public event Action? Changed;
    public event Action? TianjiChatChanged;
    private TjCheck? _tianjiChatCheck;
    internal void EnableTianjiChat()
    {
        if (_tianjiChatCheck is not null) _tianjiChatCheck.Checked = true;
    }
    private readonly Font _label = UiFont.Pt("Microsoft YaHei UI", 9f);
    private readonly Font _title = UiFont.Pt("Microsoft YaHei UI", 9f, FontStyle.Bold);
    private readonly Font _small = UiFont.Pt("Microsoft YaHei UI", 8.5f);
    private readonly Font _tiny = UiFont.Pt("Microsoft YaHei UI", 8f);

    // 数据状态两行绘制：第一行是基础状态，第二行是后台更新提示。
    // 颜色只表达「数据能不能用」，不把「离线/更新失败」误画成数据库坏了。
    private static readonly Color StatusOk = Color.FromArgb(0x2E, 0x9E, 0x4F);
    private static readonly Color StatusFail = Color.FromArgb(0xC0, 0x39, 0x2B);
    private static readonly Color StatusInfo = Color.FromArgb(0x0A, 0x84, 0xFF);
    private static readonly Color StatusWarn = Color.FromArgb(0xB2, 0x6A, 0x00);

    /// <summary>整体缩放：面板本身按逻辑坐标画，子控件同步换字号/坐标。</summary>
    public void SetUiScale(float scale)
    {
        _ui = UiScaling.ControlScale(scale);
        UiScaling.Apply(this, _ui);
        Invalidate();
    }

    public BasicSettingsPanel(Action<string>? status = null, Action<decimal>? speed = null,
        Action<int>? presentation = null, Action? pictureSettings = null, Func<Task>? repairGuide = null)
    {
        _status = status;
        _speed = speed;
        _repairGuide = repairGuide;
        _cfg = Program.Config;
        GameData.EnsureInitialized();
        // 后台更新只改 GameData 的文本；面板收到通知后自己重画，不重新加载数据。
        GameData.Changed += OnGameDataChanged;
        AutoScaleMode = AutoScaleMode.None;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
                 | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = TjTheme.Pane;
        ForeColor = Color.FromArgb(0x33, 0x33, 0x33);
        Font = _label;
        Build();
        _presentationRate.Enabled = presentation is not null;
        _pictureSettings.Enabled = pictureSettings is not null;
        _pictureSettings.Click += (_, _) => pictureSettings?.Invoke();
        _presentationRate.SelectedIndexChanged += (_, _) =>
        {
            if (!_syncPresentationRate)
                presentation?.Invoke(_presentationRate.SelectedIndex switch { 1 => 48, 2 => 60, _ => 24 });
        };
    }

    private void Build()
    {
        // ---------------- 游戏选项 ----------------
        Check("自动优化", 74, Row1, 80, _cfg.IsAutoManagement, v =>
        {
            _cfg.IsAutoManagement = v;
            Save();
        });

        Spin(158, Row1, 68, 0, 4096, 100, _cfg.IdealWorkingSize, 0, ">", "MB", false, v =>
        {
            _cfg.IdealWorkingSize = (int)v;
            Save();
        });

        Spin(240, Row1, 62, 0, 3599, 1, Math.Clamp(_cfg.OptimizationCycle / 1000, 0, 3599), 0, "", "", true, v =>
        {
            _cfg.OptimizationCycle = (int)v * 1000;
            Save();
        });

        Check("快速提示", 74, Row2, 80, _cfg.IsQuickTooltip, v =>
        {
            _cfg.IsQuickTooltip = v;
            Save();
        });
        Radio("默认", "theater", 74, Row3, 46, _cfg.TheaterMode == 0, () =>
        {
            _cfg.TheaterMode = 0;
            Save();
        });
        Radio("就地", "theater", 122, Row3, 46, _cfg.TheaterMode == 1, () =>
        {
            _cfg.TheaterMode = 1;
            Save();
        });

        // ---------------- 播放控制 ----------------
        _speedSpin = Spin(396, PlaybackSpeedRow, 72, 1, 4, 0.10m, _cfg.SpeedFactor, 2, "", "x", false, v =>
        {
            if (_syncSpeed) return;
            _cfg.SpeedFactor = v;
            Save();
            _speed?.Invoke(v);
        });
        _speedSpin.AccessibleName = "游戏变速";
        Check("仅回放时", 375, 1, 77, _cfg.ReplayOnly, v =>
        {
            _cfg.ReplayOnly = v;
            Save();
        });

        var quality = Combo(396, PlaybackQualityRow, 72, new[] { "低品质", "中品质", "高品质" }, QualityIndex());
        quality.SelectedIndexChanged += (_, _) =>
        {
            _cfg.DefaultQuality = TheaterPolicy.QualityValue(quality.SelectedIndex);
            Save();
        };
        // 战斗降质：战斗中高画质→中画质，出战斗恢复；为了战斗稳定 24 帧
        Check("战斗降质", 470, PlaybackQualityRow, 70, _cfg.BattleLowerQuality, v =>
        {
            _cfg.BattleLowerQuality = v;
            Save();
        });
        // 这里原来还有一个「缩放兼容」绑 _cfg.Scale，但全工程没人读它（死开关），已移除；
        // 真正的窗口自适应开关在「微端设置」里（_cfg.UiAutoScale）。

        Radio("标准", "render", 386, PlaybackRenderRow, 50, _cfg.FrameRateMode == 0, () =>
        {
            _cfg.FrameRateMode = 0;
            Save();
        });
        Radio("丝滑", "render", 440, PlaybackRenderRow, 50, _cfg.FrameRateMode == 1, () =>
        {
            _cfg.FrameRateMode = 1;
            Save();
        });
        Radio("极限", "render", 492, PlaybackRenderRow, 48, _cfg.FrameRateMode == 2, () =>
        {
            _cfg.FrameRateMode = 2;
            Save();
        });
        Check("显示 FPS", 457, 1, 78, _cfg.ShowGameFps, v =>
        {
            _cfg.ShowGameFps = v;
            Save();
        });
        _presentationRate = Combo(326, PlaybackFpsRow, 108, NativePresentationRates, 0);
        _presentationRate.AccessibleName = "目标帧率";
        _pictureSettings = Button("画面设置…", 444, PlaybackFpsRow, 90, false);

        // ---------------- 模式选择 ----------------
        Check("对战模式", 560, Row1, 76, _cfg.IsCombatMode, v =>
        {
            _cfg.IsCombatMode = v;
            Save();
        });
        Check("简洁模式", 560, Row2, 76, _cfg.ConciseState != 0, v =>
        {
            _cfg.ConciseState = v ? 1 : 0;
            Save();
        });
        var settingsTip = ClientToolTips.Attach(new ToolTip());
        Disposed += (_, _) => settingsTip.Dispose();

        // ---------------- 微端设置 ----------------
        _tianjiChatCheck = Check("天机聊天", 659, Row3, 72, _cfg.TianjiChatEnabled, v =>
        {
            _cfg.TianjiChatEnabled = v;
            Save();
            TianjiChatChanged?.Invoke();
        });
        var chatSettings = new ThemedContextMenuStrip();
        chatSettings.Items.Add("编辑快捷短语…", null, (_, _) => TianjiChatPhrasesDialog.Edit(this, _cfg));
        _tianjiChatCheck!.ContextMenuStrip = chatSettings;
        settingsTip.SetToolTip(_tianjiChatCheck, "开启后可在标题栏收发对局消息。右键可编辑快捷短语。");
        Disposed += (_, _) => chatSettings.Dispose();

        // 窗口贴边的功能还在（配置键 WindowSnap），只是不再给界面入口。
        _parallelCheck = Check("平行视界", 659, Row1, 72, _cfg.ParallelView, v =>
        {
            _cfg.ParallelView = v;
            Save();
        });
        Check("误点保护", 737, Row1, 72, _cfg.MisclickGuard, v =>
        {
            _cfg.MisclickGuard = v;
            Save();
        });
        Check("屏蔽报错", 659, Row2, 72, _cfg.SuppressErrors, v =>
        {
            _cfg.SuppressErrors = v;
            Save();
        });
        // 资源本地旁路（默认开）：进图/切图时把客户端已经缓存过的资源改成「不过期」，
        // 同一张图第二次进就不再回源（实测 144 → 王国城堡 343ms → 65~89ms）。
        // 这个位置原来放「快捷隐藏」（Ctrl+Alt+H 全局热键的开关）：热键代码还在（config 键 QuickHide 默认 false），
        // 只是不再给界面入口 —— 2026-10-31 用户要求用这个开关顶掉它。

        // 「模仿会员」不再在这里重复出现（2026-11-18 用户要求）：娱乐助手已有同一开关（FunPanel.VipImitationChanged），
        // 这里只保留配置读写，界面入口交给娱乐助手。
        // 缩放兼容（重启生效）：勾上 = 系统感知，界面按 DPI 放大一次、字和图片按真实像素画；不勾 = 交给 Windows 拉伸（旧行为）
        Check("缩放兼容", 737, Row3, 82, _cfg.UiAutoScale, v =>
        {
            _cfg.UiAutoScale = v;
            _cfg.UiScale = 0;          // 回到自动，不再记固定比例
            Save();
        });

        // 「强制QQ一致」已从界面移除（2026-10-29 用户要求：选项太杂、扰乱界面；功能默认仍按配置走）。
        // 需要时用配置文件 EnforceQqMatch 字段控制，不再画到面板上。

        // ---------------- 其它操作 ----------------
        var faq = Button("常见问题", 840, 22, 100, false);
        faq.Click += (_, _) => ClientMessageBox.Show(this,
            "常见问题：\n" +
            "· 卡密在启动器输入，验证后进入登录页。\n" +
            "· 计数助手需要先进入战斗，再右键切换对方/我方。\n" +
            "· 字发糊：勾选「缩放兼容」后重启；勾选后若显示异常，取消勾选再重启即恢复原样。",
            "天机 · 常见问题", MessageBoxButtons.OK, MessageBoxIcon.Information);

        var repair = Button("一键修复", 840, 48, 100, false);
        repair.AccessibleName = "一键修复旧版指南缓存";
        repair.AccessibleDescription = "无需登录，定向清理已知旧版指南坏缓存；未知或占用内容保留，不清账号、其他辅助目录或设置。仅确认当前游戏空闲时重新载入。";
        repair.Enabled = _repairGuide is not null;
        repair.Click += async (_, _) =>
        {
            if (_repairGuide is null) return;
            repair.Enabled = false;
            try { await _repairGuide(); }
            finally { if (!repair.IsDisposed) repair.Enabled = true; }
        };

        var diagnostics = Button("导出诊断", 840, 74, 100, false);
        diagnostics.Click += async (_, _) => await DiagnosticsExportDialog.ShowAsync((IWin32Window?)FindForm() ?? this);

        var delete = Button("删除资源", 840, Row3, 100, false);
        delete.Click += (_, _) =>
        {
            if (ClientMessageBox.Show(this, "删除本地缓存资源？\n（不会删除账号与卡密）", "天机 · 删除资源",
                    MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) != DialogResult.OK) return;
            var report = AssetCleaner.CleanDefault();
            var n = Tianji.Core.Net.ResPrefetch.ClearInjected();   // WinINet 缓存条目（不在上面那些目录里）
            _status?.Invoke(CleanPolicy.Describe(report) + (n > 0 ? " · 缓存条目 " + n + " 条" : ""));
        };
    }

    private TjCheck? _parallelCheck;

    /// <summary>拓展窗被关掉（= 关平行视界）：勾选跟着去掉。</summary>
    public void SyncParallel(bool on)
    {
        if (_parallelCheck is not null && _parallelCheck.Checked != on) _parallelCheck.Checked = on;
    }

    private int QualityIndex() => TheaterPolicy.QualityIndex(_cfg.DefaultQuality);
    public void SyncPresentationRate(bool componentAvailable)
    {
        int rate = PlaybackPolicy.EffectivePresentationRate(_cfg.GamePresentationRate, componentAvailable);
        _syncPresentationRate = true;
        _presentationRate.Items = componentAvailable ? InterpolatedPresentationRates : NativePresentationRates;
        _presentationRate.SelectedIndex = rate switch { 48 => 1, 60 => 2, _ => 0 };
        _syncPresentationRate = false;
        _presentationRate.Invalidate();
    }


    public void SetBattleSpeedState(bool inBattle, bool connected = false)
    {
        // 控件显示玩家选择的倍率。选招时恢复原速不能覆盖下一段招式的设置。
        bool canSetSpeed = !inBattle || connected;
        if (_inBattle == inBattle && _speedSpin.Enabled == canSetSpeed && _speedSpin.Value == _cfg.SpeedFactor) return;
        _inBattle = inBattle;
        _syncSpeed = true;
        try { _speedSpin.Value = _cfg.SpeedFactor; }
        finally { _syncSpeed = false; }
        _speedSpin.Enabled = canSetSpeed;
        _speedSpin.Visible = canSetSpeed;
        Invalidate();
    }

    private void Save()
    {
        _cfg.Save();
        Changed?.Invoke();
    }

    private TjCheck Check(string text, int x, int y, int w, bool value, Action<bool> set)
    {
        var c = new TjCheck { Text = text, Left = x, Top = y, Width = w, Height = 22, Checked = value, Font = _label };
        c.CheckedChanged += (_, _) => set(c.Checked);
        Controls.Add(c);
        return c;
    }

    private TjRadio Radio(string text, string group, int x, int y, int w, bool value, Action set)
    {
        var c = new TjRadio { Text = text, Group = group, Left = x, Top = y, Width = w, Height = 22, Checked = value, Font = _label };
        c.CheckedChanged += (_, _) =>
        {
            if (c.Checked) set();
        };
        Controls.Add(c);
        return c;
    }


    private TjSpin Spin(int x, int y, int w, decimal min, decimal max, decimal step, decimal value,
        int decimals, string prefix, string suffix, bool timeMode, Action<decimal> set)
    {
        var n = new TjSpin
        {
            Left = x, Top = y, Width = w, Height = 22, Font = _label,
            Minimum = min, Maximum = max, Increment = step, Decimals = decimals,
            Prefix = prefix, Suffix = suffix, TimeMode = timeMode
        };
        n.Value = Math.Clamp(value, min, max);
        n.ValueChanged += (_, _) => set(n.Value);
        Controls.Add(n);
        return n;
    }

    private TjCombo Combo(int x, int y, int w, string[] items, int selected)
    {
        var c = new TjCombo { Left = x, Top = y, Width = w, Height = 22, Font = _label, Items = items };
        c.SelectedIndex = Math.Clamp(selected, 0, items.Length - 1);
        Controls.Add(c);
        return c;
    }

    private TjButton Button(string text, int x, int y, int w, bool disabled)
    {
        var b = new TjButton
        {
            Text = text, Left = x, Top = y, Width = w, Height = 22, Font = _label,
            Enabled = !disabled, Cursor = disabled ? Cursors.Default : Cursors.Hand
        };
        Controls.Add(b);
        return b;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        var state = g.Save();
        if (Math.Abs(_ui - 1f) >= 0.001f) g.ScaleTransform(_ui, _ui);
        try
        {
            g.Clear(TjTheme.AF(BackColor));
            if (LiquidGlassTheme.Active) LiquidGlassTheme.Canvas(g, new Rectangle(0, 0, (int)Math.Ceiling(ClientSize.Width / _ui), (int)Math.Ceiling(ClientSize.Height / _ui)));
            g.SmoothingMode = SmoothingMode.None;
            for (int i = 0; i < Panels.Length; i++)
            {
                var p = Panels[i];
                if (LiquidGlassTheme.Active) LiquidGlassTheme.Material(g,
                    new Rectangle(p.X, p.Y, p.Width, p.Height), LiquidGlassTheme.Panel, PanelRadius);
                RoundRect(g, new Rectangle(p.X, p.Y, p.Width, p.Height), PanelRadius, Edge);
                DrawText(g, Titles[i], _title, new Rectangle(p.X + 4, p.Y + 2, p.Width - 8, 18),
                    Color.FromArgb(0x33, 0x33, 0x33));
            }

            DrawLabel(g, "内存管理:", 13, Row1 + 3);
            DrawLabel(g, "游戏数据:", 13, Row2 + 3);
            DrawLabel(g, "剧院背景:", 13, Row3 + 3);
            DrawLabel(g, "游戏变速:", 326, PlaybackSpeedRow + 3);
            if (_inBattle)
            {
                if (!_speedSpin.Enabled) DrawLabel(g, "未接通", 396, PlaybackSpeedRow + 3);
                DrawLabel(g, "战斗中", 476, PlaybackSpeedRow + 3);
            }
            DrawLabel(g, "默认画质:", 326, PlaybackQualityRow + 3);
            DrawLabel(g, "渲染策略:", 326, PlaybackRenderRow + 3);

            DrawGameData(g);
        }
        finally { g.Restore(state); }
    }

    private void DrawText(Graphics g, string text, Font font, Rectangle box, Color color) =>
        TjTheme.DrawPanelText(g, text, font, box, color, _ui);

    /// <summary>
    /// 「游戏数据」状态：基础状态固定在第一行，后台更新提示另起一行。
    /// 第一行只反映加载结果（绿=可用，红=不可用）；第二行才表达待重启 / 离线 / 更新失败 / 需升级。
    /// 两行都裁到第一个面板内（x=158..308），不压到右侧「播放控制」。
    /// </summary>
    private void DrawGameData(Graphics g)
    {
        DrawText(g, GameData.BaseShort, _small,
            new Rectangle(158, Row2 + 2, 150, 18),
            GameData.Ready ? StatusOk : StatusFail);

        var note = GameData.UpdateNote;
        if (string.IsNullOrWhiteSpace(note)) return;

        var (text, color) = DescribeUpdateNote(note);
        DrawText(g, text, _tiny,
            new Rectangle(158, Row2 + 21, 150, 15), color);
    }

    /// <summary>
    /// 把 UpdateService 的短提示翻译成玩家能读懂的一行；只改文案和颜色，不改更新流程。
    /// 颜色规则：蓝=新数据等重启，橙=沿用旧数据，红=客户端需要升级。
    /// </summary>
    private static (string Text, Color Color) DescribeUpdateNote(string note)
    {
        static bool Has(string value, string part) => value.Contains(part, StringComparison.Ordinal);

        var pending = Has(note, "数据待重启");
        var offline = Has(note, "离线");
        var failed = Has(note, "更新失败");

        if (Has(note, "请更新天机"))
            return ("数据版本不兼容 · 请更新天机", StatusFail);
        if (pending && (offline || failed))
            return ((failed ? "更新失败" : "离线") + " · 新数据待重启", StatusWarn);
        if (pending)
            return ("新数据已下载 · 重启后生效", StatusInfo);
        if (failed)
            return ("更新失败 · 沿用旧数据", StatusWarn);
        if (offline)
            return ("离线 · 沿用旧数据", StatusWarn);
        return (note, StatusWarn);
    }

    /// <summary>后台线程改状态文本后，回到 UI 线程只失效状态区域。</summary>
    private void OnGameDataChanged()
    {
        if (IsDisposed || Disposing) return;
        if (IsHandleCreated && InvokeRequired)
        {
            try { BeginInvoke(new Action(OnGameDataChanged)); }
            catch (InvalidOperationException) { /* 句柄已销毁：下一次 OnPaint 会取到最新文本 */ }
            return;
        }
        Invalidate(new Rectangle(0, Row2, Panels[0].Width, Row3 - Row2));
    }

    private void DrawLabel(Graphics g, string text, int x, int y)
    {
        DrawText(g, text, _label, new Rectangle(x, y, 120, 18), Color.FromArgb(0x33, 0x33, 0x33));
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            GameData.Changed -= OnGameDataChanged;
            _label.Dispose();
            _title.Dispose();
            _small.Dispose();
            _tiny.Dispose();
        }
        base.Dispose(disposing);
    }
}

/// <summary>Qt 风格勾选框：14px 方框，选中蓝底白勾。</summary>
internal sealed class TjCheck : CheckBox, IUiScaledControl
{
    private float _glyph = 1f;

    /// <summary>高 DPI：14px 方框、勾、20px 文字缩进按比例放大；100% 时全走原常量。</summary>
    public float UiScale
    {
        set { _glyph = UiScaling.ControlScale(value); Invalidate(); }
    }

    private int S(float v) => Math.Max(1, (int)Math.Round(v * _glyph));

    public TjCheck()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
                 | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        AutoSize = false;
        Height = 22;
        BackColor = Color.Transparent;
        Cursor = Cursors.Hand;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(TjTheme.AF(Parent?.BackColor ?? Color.White));
        g.SmoothingMode = SmoothingMode.None;
        int box = S(14);
        int left = S(1);
        int y = (Height - box) / 2;
        using var border = new Pen(TjTheme.AL(Color.FromArgb(0x9A, 0x9A, 0x9A)));
        if (Checked)
        {
            using var fill = new SolidBrush(TjTheme.AF(Color.FromArgb(0x0A, 0x84, 0xFF)));
            g.FillRectangle(fill, left, y, box, box);
        }
        else
        {
            using var face = new SolidBrush(TjTheme.AF(Color.White));
            g.FillRectangle(face, left, y, box, box);
        }
        g.DrawRectangle(border, left, y, box, box);
        if (Checked)
        {
            using var check = new Pen(Color.White, Math.Max(1f, 2f * _glyph));
            g.DrawLines(check, new[]
            {
                new PointF(S(4), y + S(7)), new PointF(S(7), y + S(10)), new PointF(S(12), y + S(4)),
            });
        }
        TextRenderer.DrawText(g, Text, Font, new Rectangle(S(20), 0, Math.Max(1, Width - S(20)), Height),
            TjTheme.AT(Enabled ? ForeColor : SystemColors.GrayText),
            TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter
            | TextFormatFlags.Left | TextFormatFlags.SingleLine);
    }
}

/// <summary>Qt 风格单选框：14px 圆圈，选中蓝底白点；Group 手动分组。</summary>
internal sealed class TjRadio : RadioButton, IUiScaledControl
{
    public string Group = "";

    private float _glyph = 1f;

    /// <summary>高 DPI：14px 圆圈、白点、20px 文字缩进按比例放大；100% 时全走原常量。</summary>
    public float UiScale
    {
        set { _glyph = UiScaling.ControlScale(value); Invalidate(); }
    }

    private int S(float v) => Math.Max(1, (int)Math.Round(v * _glyph));

    public TjRadio()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
                 | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        AutoSize = false;
        AutoCheck = false;
        Height = 22;
        BackColor = Color.Transparent;
        Cursor = Cursors.Hand;
    }

    protected override void OnClick(EventArgs e)
    {
        if (!Checked)
        {
            if (Parent is not null)
                foreach (Control c in Parent.Controls)
                    if (c is TjRadio r && !ReferenceEquals(r, this) && r.Group == Group) r.Checked = false;
            Checked = true;
        }
        base.OnClick(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(TjTheme.AF(Parent?.BackColor ?? Color.White));
        g.SmoothingMode = SmoothingMode.AntiAlias;
        int box = S(14);
        int left = S(1);
        int y = (Height - box) / 2;
        using var border = new Pen(TjTheme.AL(Color.FromArgb(0x9A, 0x9A, 0x9A)));
        using var white = new SolidBrush(TjTheme.AF(Color.White));
        g.FillEllipse(white, left, y, box, box);
        g.DrawEllipse(border, left, y, box, box);
        if (Checked)
        {
            using var blue = new SolidBrush(TjTheme.AF(Color.FromArgb(0x0A, 0x84, 0xFF)));
            g.FillEllipse(blue, left, y, box, box);
            using var dot = new SolidBrush(Color.White);
            g.FillEllipse(dot, S(5), y + S(4), S(6), S(6));
        }
        TextRenderer.DrawText(g, Text, Font, new Rectangle(S(20), 0, Math.Max(1, Width - S(20)), Height),
            TjTheme.AT(Enabled ? ForeColor : SystemColors.GrayText),
            TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter
            | TextFormatFlags.Left | TextFormatFlags.SingleLine);
    }
}

/// <summary>Qt 风格数字框：左侧文本 + 右侧上下箭头。</summary>
internal sealed class TjSpin : Control, IUiScaledControl
{
    private decimal _value;
    private float _glyph = 1f;

    /// <summary>高 DPI：箭头大小、文字缩进、右端点击区按比例放大；100% 时全走原常量。</summary>
    public float UiScale
    {
        set { _glyph = UiScaling.ControlScale(value); Invalidate(); }
    }

    private int S(float v) => Math.Max(1, (int)Math.Round(v * _glyph));

    public decimal Minimum { get; set; }
    public decimal Maximum { get; set; } = 100;
    public decimal Increment { get; set; } = 1;
    public int Decimals { get; set; }
    public string Prefix { get; set; } = "";
    public string Suffix { get; set; } = "";
    public bool TimeMode { get; set; }

    public event EventHandler? ValueChanged;

    /// <summary>点数字区域（不是上下箭头）时触发，用于打开选择框。</summary>
    public event EventHandler? TextClicked;

    public decimal Value
    {
        get => _value;
        set
        {
            var v = Math.Clamp(value, Minimum, Maximum);
            if (v == _value) return;
            _value = v;
            Invalidate();
            ValueChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public TjSpin()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
                 | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Height = 22;
        BackColor = Color.White;
        Cursor = Cursors.Hand;
    }

    private string Display()
    {
        if (TimeMode)
        {
            int m = (int)_value;
            return $"每{(int)_value / 60:00}:{(int)_value % 60:00}";
        }
        return Prefix + _value.ToString("F" + Decimals) + Suffix;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(TjTheme.AF(Parent?.BackColor ?? Color.White));
        BasicSettingsPanel.RoundRect(g, new Rectangle(0, 0, Width, Height), BasicSettingsPanel.BoxRadius,
            BasicSettingsPanel.Edge, Color.White);
        g.SmoothingMode = SmoothingMode.None;
        using (var sep = new Pen(TjTheme.AL(Color.FromArgb(0xE2, 0xE2, 0xE2))))
            g.DrawLine(sep, Width - S(16), 3, Width - S(16), Height - 4);   // 上下箭头区与数字区分隔
        TextRenderer.DrawText(g, Display(), Font, new Rectangle(S(4), 0, Math.Max(1, Width - S(18)), Height),
            TjTheme.AT(Color.FromArgb(0x33, 0x33, 0x33)),
            TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter
            | TextFormatFlags.Left | TextFormatFlags.SingleLine);
        using var brush = new SolidBrush(TjTheme.AL(Color.FromArgb(0x66, 0x66, 0x66)));
        int cx = Width - S(8), half = S(3);
        g.FillPolygon(brush, new[] { new Point(cx - half, S(7)), new Point(cx + half, S(7)), new Point(cx, S(3)) });
        g.FillPolygon(brush, new[] { new Point(cx - half, Height - S(7)), new Point(cx + half, Height - S(7)), new Point(cx, Height - S(3)) });
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.X >= Width - S(16))
        {
            Value += e.Y < Height / 2 ? Increment : -Increment;
        }
        else
        {
            TextClicked?.Invoke(this, EventArgs.Empty);
        }
        base.OnMouseDown(e);
    }
}

/// <summary>Qt 风格下拉框：点击弹出 ContextMenuStrip，自绘选中文字和箭头。</summary>
internal sealed class TjCombo : Control, IUiScaledControl
{
    private int _selected;
    private float _glyph = 1f;

    /// <summary>高 DPI：箭头大小和文字缩进按比例放大；100% 时全走原常量。</summary>
    public float UiScale
    {
        set { _glyph = UiScaling.ControlScale(value); Invalidate(); }
    }

    private int S(float v) => Math.Max(1, (int)Math.Round(v * _glyph));

    public string[] Items { get; set; } = Array.Empty<string>();

    public int SelectedIndex
    {
        get => _selected;
        set
        {
            var v = Math.Clamp(value, 0, Math.Max(0, Items.Length - 1));
            if (v == _selected) return;
            _selected = v;
            Invalidate();
            SelectedIndexChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public event EventHandler? SelectedIndexChanged;

    public TjCombo()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
                 | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Height = 22;
        BackColor = Color.White;
        Cursor = Cursors.Hand;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(TjTheme.AF(Parent?.BackColor ?? Color.White));
        BasicSettingsPanel.RoundRect(g, new Rectangle(0, 0, Width, Height), BasicSettingsPanel.BoxRadius,
            BasicSettingsPanel.Edge, Enabled ? Color.White : TjTheme.Pane);
        g.SmoothingMode = SmoothingMode.None;
        var text = Items.Length == 0 ? "" : Items[Math.Clamp(_selected, 0, Items.Length - 1)];
        TextRenderer.DrawText(g, text, Font, new Rectangle(S(4), 0, Math.Max(1, Width - S(22)), Height),
            TjTheme.AT(Enabled ? Color.FromArgb(0x33, 0x33, 0x33) : Color.Gray),
            TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter
            | TextFormatFlags.Left | TextFormatFlags.SingleLine);
        using var brush = new SolidBrush(TjTheme.AL(Enabled ? Color.FromArgb(0x66, 0x66, 0x66) : Color.Gray));
        int cx = Width - S(10), half = S(3);
        g.FillPolygon(brush, new[] { new Point(cx - half, S(9)), new Point(cx + half, S(9)), new Point(cx, S(13)) });
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        var menu = new ThemedContextMenuStrip { Font = Font, ShowImageMargin = false };
        for (int i = 0; i < Items.Length; i++)
        {
            int index = i;
            var item = new ToolStripMenuItem(Items[i]) { Checked = i == _selected };
            item.Click += (_, _) => SelectedIndex = index;
            menu.Items.Add(item);
        }
        menu.Show(this, new Point(0, Height));
        base.OnMouseDown(e);
    }
}

/// <summary>Qt 风格按钮：白底细边，禁用灰字。</summary>
internal sealed class TjButton : Button
{
    public TjButton()
    {
        UiMotion.Hook(this);
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
                 | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    }

    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(TjTheme.AF(Parent?.BackColor ?? Color.White));
        bool hot = Enabled && ClientRectangle.Contains(PointToClient(Cursor.Position));
        BasicSettingsPanel.RoundRect(g, new Rectangle(0, 0, Width, Height), BasicSettingsPanel.BoxRadius,
            hot ? Color.FromArgb(0x0A, 0x84, 0xFF) : BasicSettingsPanel.Edge,
            hot ? Color.FromArgb(0xF2, 0xF8, 0xFF) : Color.FromArgb(0xFD, 0xFD, 0xFD));
        g.SmoothingMode = SmoothingMode.None;
        TextRenderer.DrawText(g, Text, Font, new Rectangle(0, 0, Width, Height),
            TjTheme.AT(Enabled ? Color.FromArgb(0x33, 0x33, 0x33) : Color.FromArgb(0xA0, 0xA0, 0xA0)),
            TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.HorizontalCenter
            | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
        UiMotion.PaintFeedback(this, g);
    }
}
/// <summary>剧院背景选择框：场景号 + sceneVer（同一 id 的老图/新图）。</summary>
internal sealed class TheaterPicker : ClientSurfaceForm
{
    public int SceneId { get; private set; }
    public int SceneVer { get; private set; }

    public TheaterPicker(int sceneId, int sceneVer)
    {
        Text = "剧院背景";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(380, 176);
        Font = UiFont.Pt("Microsoft YaHei UI", 9f);

        var idLabel = new Label { Text = "场景号", Left = 16, Top = 20, Width = 54 };
        var idBox = new NumericUpDown
        {
            Left = 74, Top = 16, Width = 90,
            Minimum = 0, Maximum = 9999,
            Value = Math.Clamp(sceneId, 0, 9999)
        };

        var verLabel = new Label { Text = "版本", Left = 180, Top = 20, Width = 38 };
        var verBox = new ComboBox { Left = 220, Top = 16, Width = 140, DropDownStyle = ComboBoxStyle.DropDownList };
        verBox.Items.Add("自动（最新版）");
        for (int i = 1; i <= 9; i++) verBox.Items.Add("v" + i);
        verBox.SelectedIndex = Math.Clamp(sceneVer, 0, 9);

        var info = new Label { Left = 16, Top = 56, Width = 348, Height = 64, ForeColor = Color.DimGray };

        void Refresh_()
        {
            int id = (int)idBox.Value;
            int ver = verBox.SelectedIndex;
            int eff = ver > 0 ? ver : SceneCatalog.VerOf(id);
            string dir = eff > 1 ? $"/res/scene/{id}.{eff}/" : $"/res/scene/{id}/";
            string name = SceneCatalog.NameOf(id, eff);
            var known = SceneCatalog.VersionsOf(id);
            string all = known.Count <= 1 ? "" : "可选版本：" + string.Join("，", known.Select(x => "v" + x.Ver + " " + x.Name));
            info.Text = $"{id} {name}\r\n资源目录：{dir}" + (all.Length > 0 ? "\r\n" + all : "");
        }

        idBox.ValueChanged += (_, _) => Refresh_();
        verBox.SelectedIndexChanged += (_, _) => Refresh_();
        Refresh_();

        var ok = new Button { Text = "确定", Left = 216, Top = 132, Width = 72, DialogResult = DialogResult.OK };
        var cancel = new Button { Text = "取消", Left = 296, Top = 132, Width = 68, DialogResult = DialogResult.Cancel };
        ok.Click += (_, _) =>
        {
            SceneId = (int)idBox.Value;
            SceneVer = verBox.SelectedIndex;
        };

        Controls.AddRange(new Control[] { idLabel, idBox, verLabel, verBox, info, ok, cancel });
        AcceptButton = ok;
        CancelButton = cancel;
    }
}
