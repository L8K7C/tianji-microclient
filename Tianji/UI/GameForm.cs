using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using Tianji.Core;
using Tianji.Core.Behavior;
using Tianji.Core.Combat;
using Tianji.Core.Net;
using Tianji.Core.Sniff;

namespace Tianji.UI;

/// <summary>
/// 主窗口：天机辅助的客户区（959x765，对齐原版 4.6.6，无系统标题栏）。
/// 结构 = 工具栏 30px / 游戏区 559px / tab 栏 23px / 内容区 134px / 状态栏 18px。
/// 所有几何来自 TjLayout.g.cs（UIA 抓取），颜色来自参考截图采样。
/// 这里保留窗口构造、生命周期和标题栏。BattleSetup 绑定观察器，BattleRefresh 应用快照，
/// BattleCards 组装卡片，BattleWindows 管理播报与点兵窗口。
/// </summary>
public sealed partial class GameForm : ClientSurfaceForm
{
    private const int BasicTab = 0;                 // 基础设置
    private const int WatcherTab = 1;               // 计数助手
    private const int BattleTab = 2;                // 对战助手
    private const int PetTab = 3;                   // 宠物助手

    /// <summary>自绘标题栏高度：客户区 959×765 之上，整窗 959×795。</summary>
    public const int TitleBarH = 30;

    /// <summary>用户选择的整窗比例，默认 100%。</summary>
    private float _ui = 1f;

    /// <summary>截图/测试用：强制缩放（0 = 使用整窗比例）。</summary>
    public float ScaleOverride { get; set; }

    private void ComputeUiScale()
    {
        _ui = Program.Config.WindowScalePercent / 100f;
        if (!Program.Config.UiAutoScale) return;
        var env = Environment.GetEnvironmentVariable("TIANJI_UI_SCALE");
        if (float.TryParse(env, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var forced) && forced > 0.4f)
        {
            _ui = Math.Clamp(forced, 0.5f, 2f);
            return;
        }
        if (ScaleOverride > 0.4f) { _ui = Math.Clamp(ScaleOverride, 0.5f, 2f); return; }
        var screen = IsHandleCreated ? Screen.FromControl(this) : Screen.FromPoint(Cursor.Position);
        using var desktop = Graphics.FromHwnd(IntPtr.Zero);
        float desktopDpi = desktop.DpiX;
        int systemDpi = PixelTextRenderer.SystemDpi;
        var mode = Application.HighDpiMode;
        float layoutDpi = WindowLayoutDpi(mode, systemDpi, desktopDpi);
        _ui = WindowFactor(layoutDpi / 96f, screen.WorkingArea.Size, Program.Config.WindowScalePercent);
        Trace($"window-scale-input mode={mode} system-dpi={systemDpi} desktop-dpi={desktopDpi} layout-dpi={layoutDpi} ui={_ui:0.###}");
    }

    // 系统 DPI 感知模式下，桌面 Graphics 可能只返回 96，而 Windows 已按 144 或 168 DPI 运行。
    internal static float WindowLayoutDpi(HighDpiMode mode, int systemDpi, float desktopDpi) =>
        mode == HighDpiMode.SystemAware && systemDpi > 0 ? systemDpi : desktopDpi;

    internal static float WindowFactor(float dpi, Size work, int percent)
    {
        float fit = Math.Min((work.Width - 16f) / TjLayout.WinW, (work.Height - 16f) / (TjLayout.WinH + TitleBarH));
        float baseline = Math.Clamp(Math.Min(dpi, fit), 0.6f, 2f);
        if (baseline > 0.97f && baseline < 1.03f) baseline = 1f;
        return baseline * (percent / 100f);
    }

    /// <summary>逻辑坐标 → 当前缩放的屏幕坐标。</summary>
    private Rectangle S(Rectangle r) => new(
        (int)Math.Round(r.X * _ui), (int)Math.Round(r.Y * _ui),
        (int)Math.Round(r.Width * _ui), (int)Math.Round(r.Height * _ui));

    /// <summary>控件像素坐标 → 逻辑坐标（鼠标事件用）。</summary>
    private Point L(Point p) => Math.Abs(_ui - 1f) < 0.001f ? p
        : new Point((int)Math.Round(p.X / _ui), (int)Math.Round(p.Y / _ui));

    /// <summary>按逻辑矩形重绘（缩放后必须换算，否则会留下残影）。</summary>
    private void InvalidateChrome(Rectangle logical)
    {
        if (_chrome is null) return;
        if (NingguangEnabled && logical.Bottom >= TjLayout.Content.Y - 1)
        {
            InvalidateNingguangCounter();
            _chrome.Invalidate(new Rectangle(0, NingDockBottom, _chrome.Width, Math.Max(0, _chrome.Height - NingDockBottom)));
        }
        if (logical.Bottom >= TjLayout.StatusBar.Y) logical.Height += BadgeExtraHeight;
        _chrome.Invalidate(Math.Abs(_ui - 1f) < 0.001f ? logical : S(logical));
    }
    private const int TitleBtnMin = 0;
    private const int TitleBtnClose = 1;
    private const int TitleBtnW = 40;
    private const int WM_NCLBUTTONDOWN = 0xA1;
    private const int HTCAPTION = 2;

    [DllImport("user32.dll")] private static extern bool ReleaseCapture();
    [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    private LoginTicket? _ticket;
    private readonly bool _chromeOnly;
    private bool _loginMode;
    private int _networkAvailable = -1;
    private bool _networkEventsSubscribed;
    private GameConnectionNotice _connectionNotice;
    private long _connectionWaitMs;
    private FlashHost? _flash;
    private WatcherFeed? _feed;
    private DateTime _battleStartShown;
    private BattleWatcher? _battle;
    private bool _showMine;   // 右键切换：看自己的实时宠物
    private readonly BadgeTooltip _badgeTip = new();
    private readonly WatcherView _watcher = new();
    private readonly CardHoldPreview _watcherHold;
    private readonly ChromeSurface _chrome;
    private readonly BasicSettingsPanel _basicSettings;
    private readonly AppearancePanel _appearance;
    private NotifyIcon? _trayIcon;
    private int _titleHover = -1;
    private Image? _titleIcon;
    private readonly BattleAssistPanel _battleAssist;
    private readonly PetAssistantPanel _petAssistant;
    private CancellationTokenSource? _talentCts;
    private readonly ClickGuard _guard = new();
    private readonly System.Windows.Forms.Timer _tick = new() { Interval = 1000 };
    private long _tickDiagAt;
    private SettingsRuntime? _runtime;
    private FloatingWatcher? _floating;
    private bool _floatWanted;

    /// <summary>本阵点兵只在"开关打开 + 有我方队伍数据"时显示；空 6 格不弹。</summary>
    private bool FloatWanted => !LiveMode && !NingguangEnabled && _floatWanted && _battleDisplay?.Mine is { Length: > 0 };

    // 无边框窗口拿不到系统最小化动画，这里用快照浮层复刻：
    // 截图 → 真窗移出屏幕 → 浮层缩向"点击的那个任务栏图标"。
    private readonly System.Windows.Forms.Timer _animTimer = new() { Interval = 15 };
    private readonly Stopwatch _animClock = new();
    private Bitmap? _animBitmap;
    private AnimOverlay? _animOverlay;
    private Rectangle _animFrom, _animTo, _animRestore, _animSmall;
    private bool _animating, _animMinimizing;
    private bool _broadcastWasVisible;
    private Point _taskbarPoint;
    private Point _sideAnchor;          // 上一次主窗位置：右侧两个浮窗按位移量跟随
    private bool _sideAnchorSet;
    private const int AnimMs = 220;
    private BattleSnapshot? _snap;         // 刷新泵正在应用的快照，展示数据见 _battleDisplay
    private BattleRefreshPump? _pump;      // 战斗 UI 的唯一刷新入口（节流 + 只应用最新一份）
    private readonly System.Windows.Forms.Timer _battleFlush = new();
    private const int BattleUiDeferred = 1;
    private const int BattleUiImmediate = 2;
    private int _battleUiRequest;
    private int _battleAssetRefreshQueued;
    private int _battleIconRefreshQueued;
    private static readonly bool BattleTrace = Environment.GetEnvironmentVariable("TIANJI_BATTLE_TRACE") == "1";
    private decimal _speedFactor = 1.00m;
    private int? _configuredSceneFrameRate;
    private decimal? _appliedSpeed;
    private decimal? _configuredBattleSpeed;
    private FlashPlaybackState? _playbackState;
    private string? _playbackTraceState;
    private long _playbackLastTrace;
    private (int Value, long At)? _lastGameFps;
    // 标题栏每秒采样一次，允许短暂漏读；超时后不再显示旧读数。
    private int? GameFps => _lastGameFps is { } sample && Environment.TickCount64 - sample.At <= 3000
        ? sample.Value : null;
    private bool _battleSpeedLocked;
    private FlashPlaybackMovie? _playbackMovie;
    private Task _retiredSceneCleanup = Task.CompletedTask;
    private bool _officialGuideFallback;
    private bool _extremeFallbackHold;
    private bool _fallbackRequestedExtreme;
    private string _guideFallbackReason = "";
    private bool EffectiveExtremeSmooth => _playbackMovie?.ExtremeSmooth
        ?? (!_officialGuideFallback && Program.Config.ExtremeSmooth);
    private bool _loadGameWithScene;
    private int _loadGameRequest;
    private bool _roomChangeInProgress;
    private System.Threading.Timer? _blacklistSyncTimer;

    private int _activeTab = WatcherTab;
    private TjTab[] _tabs = TjLayout.Tabs;      // 简洁模式下是过滤后的子集
    private int _hoverTool = -1;
    private int _pressTool = -1;
    private int _hoverTab = -1;
    private int _hoverCard = -1;
    private readonly bool[] _checks = new bool[2];
    private const ushort TheaterSceneId = 144;          // 大剧院：游戏时长暂停
    private readonly System.Windows.Forms.Timer _theater = new() { Interval = 5000 };
    private bool _theaterFree;
    private long _lastTheaterJump;
    private readonly HashSet<ushort> _blacklistSceneToasted = new();
    private int _theaterFails;
    // 例程从 144 静默切到 446 时画面仍停在 144。
    // 为 true 期间，回剧院也必须静默（不把 144 到达帧交给 Flash），否则游戏会就地重载大剧院场景，
    // 刚好撞上天梯开局 → 战斗场景没建起来（stuck-184428 / stuck2-191124 / stuck3-194007 三场全中）。
    private bool _theaterHeldOnScreen;
    private Panel? _theaterCurtain;
    // ---- 对战模式「新闻」点击拦截（子类化 Flash 窗口）----
    private const uint WM_LBUTTONDOWN = 0x0201, WM_LBUTTONUP = 0x0202;

    /// <summary>游戏里洛克新闻按钮的矩形（Flash 客户区坐标）。</summary>
    private static readonly Rectangle NewsRect = new(4, 0, 62, 48);
    private IntPtr _flashHooked;
    private SubclassProc? _flashProc;

    private delegate IntPtr SubclassProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, UIntPtr id, UIntPtr data);

    [System.Runtime.InteropServices.DllImport("comctl32.dll", SetLastError = true)]
    private static extern bool SetWindowSubclass(IntPtr hWnd, SubclassProc proc, UIntPtr id, UIntPtr data);

    [System.Runtime.InteropServices.DllImport("comctl32.dll")]
    private static extern IntPtr DefSubclassProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hWnd, System.Text.StringBuilder name, int max);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string? cls, string? title);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool GetClientRect(IntPtr hWnd, out RECT rect);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left = 0, Top = 0, Right = 0, Bottom = 0;
        public RECT() { }
    }
    private ushort _theaterReturnScene;
    private ushort _theaterReturnSceneVersion;
    private int _manualTheaterExit;
    private bool _routineBusyFlag;
    /// <summary>例程在跑。2026-11-01 用户：例程（压防控 / 压精力 / 战前微操…）跑完才能操作游戏 —— 置位时盖点击盾（GameForm.RoutineShield.cs）。</summary>
    private bool _routineBusy
    {
        get => _routineBusyFlag;
        set
        {
            if (_routineBusyFlag == value) return;
            _routineBusyFlag = value;
            if (value) CaptureRoutineStart();
            if (!_customRoutineOwnsMute) _battle?.MuteRoutineBattle(value);
            if (!value) OnRoutineEnded();   // 已确认静默返回时只等静音尾窗；实际重载保留缓冲。
            if (!value && _theaterHeldOnScreen) _ = RestoreHeldTheaterAsync();
            UpdateRoutineShield();
        }
    }
    private CancellationTokenSource? _routineCts;
    private long _matchLoggedAt;        // 卡匹配监测处理过的 MatchRequestAt
    private string _matchReport = "";   // 最近一次卡匹配证据（复制用）
    private long _emergencyPopupAt;    // 应急弹窗冷却
    private CancellationTokenSource? _intimacyCts;
    private LoginTicket? _intimacyTeamPending;
    private bool _intimacyTeamRefreshing;
    private DateTime _onlineFrom = DateTime.Now;
    private bool _theaterBlocked;
    private readonly Dictionary<int, string> _textOverride = new();
    private string _status = TjLayout.StatusMessage;
    private bool _muteApplied;
    private bool _collapsed;
    private readonly System.Windows.Forms.Timer _probe = new() { Interval = 1500 };
    private int _probeCount;
    private Panel? _failPanel;

    // 集中保留带初始值的成员，避免分部类文件的编译顺序改变初始化顺序。
    // ---------------- 自绘标题栏（天机微端） ----------------

    // 标题栏与工具栏同一套浅色，别在顶上压一条深色
    private static readonly Color TitleInk = Color.FromArgb(0xF2, 0xF2, 0xF2);
    private static readonly Color TitleInk2 = Color.FromArgb(0xE9, 0xE9, 0xE9);
    private static readonly Color TitleLine = Color.FromArgb(0xB9, 0xB9, 0xB9);
    private static readonly Color TitleText = Color.FromArgb(0x33, 0x33, 0x33);
    private static readonly Color TitleGold = Color.FromArgb(0xC0, 0x9A, 0x55);

    private int _titlePress = -1;

    private static readonly System.Drawing.Color CountUp = System.Drawing.Color.FromArgb(0x8A, 0xF0, 0x96);
    // ---------------- 希柯莉 / 舞伴标记 ----------------
    // 三种图标：dance = 舞伴（数字 = 共舞下一次追加的固伤，或敌方「已被点 n/3」）；
    //           caihong / jinyu = 希柯莉自己的裁虹 / 烬羽之姿（数字 = 妙舞凝睇 PP）。
    // 舞伴可以是敌方（同一目标被用 3 次）也可以是己方（希柯莉非阵亡退场换上的队友），每个希柯莉只有一名。

    private static readonly System.Drawing.Color DanceAlly = System.Drawing.Color.FromArgb(0xFF, 0xD0, 0x60);
    private static readonly System.Drawing.Color DanceFoe = System.Drawing.Color.FromArgb(0xFF, 0x9A, 0xC8);
    private static readonly System.Drawing.Color DanceDim = System.Drawing.Color.FromArgb(0xC8, 0xC8, 0xC8);

    private static readonly System.Drawing.Color CountDown = System.Drawing.Color.FromArgb(0xFF, 0xA0, 0xA0);
    private static readonly System.Drawing.Color BadgeStatus = System.Drawing.Color.FromArgb(0xD9, 0x53, 0x4F);
    private static readonly System.Drawing.Color KsFull = System.Drawing.Color.FromArgb(0xFF, 0xD6, 0x40);   // 斗气满 / 白堕≥2：金色

    private static readonly string[] StageNames = { "攻", "防", "魔", "抗", "速", "中", "闪", "暴" };
    private static readonly string[] StatKeys =
    {
        "stat_atk", "stat_def", "stat_spa", "stat_spd", "stat_spe",
        "stat_hit", "stat_eva", "stat_crit",
    };

    /// <summary>嗅探到的战斗状态变了：把对方 6 只映射到卡片。</summary>
    private readonly HashSet<uint> _talentMissLogged = new();
    private readonly HashSet<(uint, bool)> _bloodLogged = new();


    public bool SnapshotMode { get; private set; }

    public GameForm(LoginTicket ticket, bool chromeOnly = false) : this(ticket, chromeOnly, false) { }


    /// <summary>单窗口模式：直接开主窗口，登录页嵌在游戏区里，登录成功后原地换成 Flash。</summary>
    public static GameForm ForLogin() => new(null, false, true);

    private GameForm(LoginTicket? ticket, bool chromeOnly, bool loginMode)
    {
        chromeOnly |= ticket is null;
        _ticket = ticket;
        _loginMode = false;
        _chromeOnly = chromeOnly;

        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
                 | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        FormBorderStyle = FormBorderStyle.None;
        AutoScaleMode = AutoScaleMode.None;
        StartPosition = FormStartPosition.CenterScreen;
        InitializeWindowScale();
        var winW = (int)Math.Round(TjLayout.WinW * _ui);
        var winH = (int)Math.Round((TjLayout.WinH + TitleBarH) * _ui);
        ClientSize = new Size(winW, winH);
        MinimumSize = new Size(winW, winH);
        MaximumSize = new Size(winW, winH);
        Trace($"ui-scale={_ui:0.###} client={winW}x{winH} screen={SystemInformation.WorkingArea.Width}x{SystemInformation.WorkingArea.Height}");
        BackColor = TjTheme.Bg;
        Text = "天机辅助";
        try { Icon = System.Drawing.Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
        KeyPreview = true;

        // 启动不恢复「剧院免时」勾选：避免一开辅助就自动跳剧院（用户反馈的 bug）
        Program.Config.TheaterFree = false;
        Program.Config.Save();
        _checks[0] = false;                            // 剧院免时
        _checks[1] = Program.Config.IsAutoRecovery;    // PVE 恢复
        InitializeTheaterSelection();

        // 直接 Dispose（例如窗口重建）不一定经过 OnFormClosed。
        Disposed += (_, _) =>
        {
            StopWindowRefresh();
            _theater.Dispose();
            _probe.Dispose();
            _toastTimer?.Dispose();
            _battleQualityRecheck?.Dispose();
        };
        _theater.Tick += (_, _) => { ApplyTheaterFree(); CheckVipHint(); };
        _theater.Start();
        if (!SnapshotMode && !_chromeOnly) Tianji.Core.Net.LegacyLadderUiCleanup.StartInBackground();
        // 模仿会员：御风术 / 避水咒 / 扫帚飞行 客户端对非会员直接禁用（连包都不发），
        // 只能本地伪造服务器那句「xxx施法成功。」—— 纯显示，服务器不知道（见 Core/Combat/SpellForge.cs）。
        Tianji.Core.Combat.SpellForge.Enabled = Program.Config.VipImitation;

        _chrome = new ChromeSurface
        {
            Bounds = S(new Rectangle(0, TitleBarH, TjLayout.WinW, TjLayout.WinH)),
            Scale = _ui
        };
        _chrome.PaintHook = PaintChrome;
        _chrome.HoverHook = ChromeHover;
        _chrome.DownHook = ChromeDown;
        _chrome.UpHook = ChromeUp;
        _chrome.LeaveHook = ChromeLeave;
        _watcherHold = new CardHoldPreview(index =>
        {
            _watcher.PercentIndex = index;
            _chrome.Invalidate();
            InvalidateNingguangCounter();
        });
        Disposed += (_, _) => _watcherHold.Dispose();
        _chrome.MouseCaptureChanged += ChromeCaptureChanged;
        Controls.Add(_chrome);
        InitChromeHost();   // 折叠顶栏要把画布套进裁剪容器（GameForm.TopTabs.cs）
        InitLiveMode();
        EnsureSceneEditor();
        try { _titleIcon = Image.FromFile(Path.Combine(AppContext.BaseDirectory, "assets", "tianji", "logo_icon.png")); } catch { }
        Tianji.Core.SceneCatalog.Load(Path.Combine(AppContext.BaseDirectory, "assets", "scene_conf.xml"));
        RebuildTabs();                                  // 简洁模式下先裁剪标签页

        AppearanceTheme.Apply(Program.Config);           // 外观助手：色彩 / 国风 / 高差（字体在 UiFont 静态构造里读）
        RelayoutToolbar();                              // 外观助手·工具栏项：隐藏的按钮不占位
        _appearance = new AppearancePanel(SetStatus)
        {
            Bounds = S(new Rectangle(0, 612, TjLayout.WinW, 133)),
            HasBattleArtworkBridge = () => _playbackMovie is { PlaybackEnabled: true },
            Visible = false
        };
        _appearance.SetUiScale(_ui);
        _appearance.Changed += OnAppearanceChanged;
        _appearance.WindowScaleChanged += ApplyWindowScale;
        _appearance.DarkModeChanged += OnDarkModeChanged;
        _appearance.TrayChanged += SetTrayIcon;
        _appearance.HelpClicked += ShowHelp;

        _basicSettings = new BasicSettingsPanel(SetStatus, ChangePlaybackSpeed, SelectGamePresentationRate,
            OpenGamePictureSettings, RepairGuideCacheAsync)
        {
            Bounds = S(new Rectangle(0, 612, TjLayout.WinW, 133)),
            Visible = false
        };
        RefreshRifeComponentAvailability(Environment.TickCount64);
        _basicSettings.SetUiScale(_ui);
        _theaterCurtain = new Panel { BackColor = Color.Black, Visible = false };
        _chrome.Controls.Add(_theaterCurtain);


        _chrome.Controls.Add(_basicSettings);
        _chrome.Controls.Add(_appearance);

        _battleAssist = new BattleAssistPanel(SetStatus, ShowRoutineDialog, OnHospitalHeal, ToggleBroadcast, OnBattleChanged, OnFloatingChanged, () => _matchReport,
            null, ForceEnterMatch, EmergencyPets, EmergencySkillNow, OpenNonDeletableForm, ActivateTool)
        {
            Bounds = S(new Rectangle(0, 612, TjLayout.WinW, 133)),
            Visible = false
        };
        WireBattleAssist();

        _chrome.Controls.Add(_battleAssist);


        _petAssistant = new PetAssistantPanel
        {
            Bounds = S(TjLayout.Content),
            Visible = false
        };

        _petAssistant.SetUiScale(_ui);
        _chrome.Controls.Add(_petAssistant);
        WirePetAssistant();
        WireEffortPanel();
        WireTeamPanel();                                   // 阵容管理（GameForm.Team.cs）
        InitCompactUi();                                   // 经典 / 紧凑两套界面（GameForm.Compact.cs）
        InitParallel();                                    // 平行视界（GameForm.Parallel.cs）
        InitNingguangWorkspace();
        InitTianjiChat();

        // 基础设置的底层执行体：内存自动优化 / 重绘节流 / 热键 / 贴边
        _runtime = new SettingsRuntime(Program.Config, SetStatus);
        InitPerformanceDiagnostics();
        _basicSettings.Changed += OnSettingsChanged;

        // 战斗刷新泵：唯一入口 = ApplyBattleSnapshot。节流跟随"渲染策略"的 33/16/0ms；
        // 被节流的快照和失败后的单次重试共用 Pending，由原计时器继续处理。
        _pump = new BattleRefreshPump(ApplyBattleSnapshot, () => _runtime?.Now ?? Environment.TickCount64, 33);
        SyncBattleThrottle();
        _battleFlush.Tick += (_, _) => FlushBattle(immediate: false);
        if (!_chromeOnly && !SnapshotMode)
        {
            try
            {
                NetworkChange.NetworkAvailabilityChanged += OnNetworkAvailabilityChanged;
                _networkEventsSubscribed = true;
                Interlocked.CompareExchange(ref _networkAvailable, NetworkInterface.GetIsNetworkAvailable() ? 1 : 0, -1);
            }
            catch (Exception ex) when (ex is NetworkInformationException or System.Net.Sockets.SocketException
                or PlatformNotSupportedException) { } // 无法读取时保留未知状态。
        }
        StartMaintenanceTimer();
        _animTimer.Tick += (_, _) => AnimTick();
        Move += (_, _) => FollowSideWindows();   // 战斗播报 / 本阵点兵 跟着主窗走（2026-10-31 用户要求）

        _probe.Tick += (_, _) => ProbeFlash();

        // 计数助手数据源一：被动嗅探游戏 socket（打野怪/PVP 自动出对方 6 只）
        if (!chromeOnly) InitializeBattleWatcher();

        // 数据源二：watcher.json（外部脚本写入；嗅探不可用时兜底）
        _feed = new WatcherFeed();
        _feed.Changed += OnFeedChanged;
        _feed.Start();

        if (loginMode)
        {
            InitLogin();                    // 登录页嵌在游戏区
        }
        else if (!chromeOnly)
        {
            // 直接托管 Flash ActiveX（与原版 QAxWidget 同一条路线），不再经过 IE
            var initialPlayer = MountFlashPlayer();
            Load += (_, _) =>
            {
                if (_windowRefreshStopped || !ReferenceEquals(initialPlayer, _flash) || initialPlayer.IsDisposed) return;
                initialPlayer.CreateControl();
                LoadGame();
            };
        }

        // 右键不再弹菜单（重载/最小化/退出）：右键直接切换 对方/我方 视图
    }

    // ---------------- 基础设置 → 底层行为 ----------------

    /// <summary>
    /// 无边框窗口默认没有 WS_MINIMIZEBOX，任务栏会把点击当成“不可最小化”，
    /// 连 SC_MINIMIZE 都不发。CreateParams 里补 MINIMIZEBOX + SYSMENU，
    /// 任务栏单击/双击才会真正走最小化（WndProc 再兜一层 SC_MINIMIZE）。
    /// </summary>
    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.Style |= 0x00020000;   // WS_MINIMIZEBOX
            cp.Style |= 0x00080000;   // WS_SYSMENU
            return cp;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        _runtime?.AttachWindow(Handle);
        Interlocked.Exchange(ref _feedRefreshQueued, 0);
        OnFeedChanged();
    }

    protected override void WndProc(ref Message m)
    {
        const int WM_ENTERSIZEMOVE = 0x0231;
        const int WM_EXITSIZEMOVE = 0x0232;
        const int WM_HOTKEY = 0x0312;
        const int WM_SYSCOMMAND = 0x0112;
        const int SC_MINIMIZE = 0xF020;
        const int SC_RESTORE = 0xF120;

        if (m.Msg == WM_HOTKEY && m.WParam.ToInt32() == SettingsRuntime.QuickHideHotkeyId)
        {
            ToggleQuickHide();
            return;
        }
        if (m.Msg == WM_HOTKEY && m.WParam.ToInt32() == SettingsRuntime.SpellHotkeyId)
        {
            FireSpellFly();      // 模仿会员：本地伪造「御风术施法成功。」（Ctrl+Alt+Y）
            return;
        }
        if (m.Msg == WM_SYSCOMMAND)
        {
            // 无边框窗口系统不给最小化动画（抓帧确认是瞬间消失），
            int cmd = (int)(m.WParam.ToInt64() & 0xFFF0);
            if (cmd == SC_MINIMIZE)
            {
                _taskbarPoint = Cursor.Position;
                BeginMinimizeTransition();
                return;
            }
            if (cmd == SC_RESTORE && WindowState == FormWindowState.Minimized)
            {
                _taskbarPoint = Cursor.Position;
                BeginRestoreTransition();
                return;
            }
        }
        if (m.Msg == WM_ENTERSIZEMOVE) SetRifeWindowMoving(true);
        base.WndProc(ref m);
        if (m.Msg == WM_EXITSIZEMOVE)
        {
            ApplySnap();   // 拖动结束才吸附，拖的过程中不抢鼠标
            SetRifeWindowMoving(false);
        }
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (_animating) return;
        if (_floating is not { IsDisposed: false, Disposing: false }) return;
        if (WindowState == FormWindowState.Minimized)
        {
            _floating.Hide();               // 主窗最小化：浮窗一起收掉，别留在桌面上
        }
        else if (FloatWanted)
        {
            RestoreFloatingWindow();
        }
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        if (!SnapshotMode && !_chromeOnly) SocketTap.ObserveUiReadTiming(this);
        if (!SnapshotMode)
            Trace($"window-scale version={Application.ProductVersion} percent={_appliedWindowPercent} auto={Program.Config.UiAutoScale} mode={Application.HighDpiMode} dpi={DeviceDpi} ui={_ui:0.###} game-width={_chrome.Width} work={Screen.FromControl(this).WorkingArea.Size} text-dpi={PixelTextRenderer.SystemDpi} text-corrected={PixelTextRenderer.NeedsCorrection}");
        if (!SnapshotMode && !_chromeOnly) _ = WarmTalentCacheAsync();
#if TIANJI_FLASH_PROBE
        if (!SnapshotMode) AddVisualProbeButton();
#endif
        if (!SnapshotMode) RefreshRifeTimer();
        if (Program.Config.ThemeDark) AppearanceTheme.ApplyTitleBars(true);   // 外观助手·深色适配
        if (Program.Config.TrayIcon) SetTrayIcon(true);                      // 外观助手·托盘图标
        if (!_chromeOnly && !SnapshotMode && Program.Config.LiveModeEnabled) SetLiveMode(true);
        BindFloating();     // 主窗第一次显示时补一次（构造期 Visible 还是 false）
        if (!SnapshotMode && Program.Config.IsBroadcastExpanded) OpenBroadcast();
        ArmBattleFlush();   // 登录/建链期间攒下的快照，这时补画
        QueueFirstRunHelp();
        StartMotorcadeStatus();
    }

    private async Task WarmTalentCacheAsync()
    {
        using var closing = new CancellationTokenSource();
        void StopWaiting(object? sender, FormClosedEventArgs args) => closing.Cancel();
        FormClosed += StopWaiting;
        try
        {
            if (await TalentStore.EnsureLoadedAsync(closing.Token)
                && !IsDisposed && !Disposing && _battle is { InBattle: true } battle)
                battle.Republish();
        }
        catch (OperationCanceledException) when (closing.IsCancellationRequested) { }
        finally { FormClosed -= StopWaiting; }
    }

    // ---------------- 绘制 ----------------

    private volatile bool _windowRefreshStopped;

    private void DetachWatcherFeed()
    {
        var feed = _feed;
        _feed = null;
        if (feed is null) return;
        feed.Changed -= OnFeedChanged;
        try { feed.Dispose(); } catch (Exception ex) { Trace("feed dispose " + ex.GetType().Name); }
    }

    // 直接 Dispose 不保证先走 FormClosed。两个入口只清理一次，先禁止回调再释放来源。
    private void StopWindowRefresh()
    {
        if (_windowRefreshStopped) return;
        _windowRefreshStopped = true;
        ResetWindowRenewalState();
        InvalidateLoginAttempt();
        CancelTeamOperation();
        DetachWatcherFeed();
        DisposeShieldTimer();
        _battleFlush.Dispose();
        _tick.Dispose();
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        if (_networkEventsSubscribed) NetworkChange.NetworkAvailabilityChanged -= OnNetworkAvailabilityChanged;
        StopWindowRefresh();
        StopTianjiChat("form-closed");
        DisposeNingguangWorkspace();
        SetBlacklistSync(false);
        StopMotorcadeStatus();
        _intimacyCts?.Cancel();
        DisposePerformanceDiagnostics();
        DisposeRifePresentation();
        try { _badgeTip.Dispose(); } catch { }
        try { if (_trayIcon is not null) { _trayIcon.Visible = false; _trayIcon.Dispose(); } } catch { }
        try { _animTimer.Stop(); _animTimer.Dispose(); } catch { }
        try { _animOverlay?.Close(); _animOverlay?.Dispose(); } catch { }
        try { _animBitmap?.Dispose(); } catch { }
        try { _runtime?.Dispose(); } catch { }
        try { _floating?.Close(); _floating?.Dispose(); } catch { }
        try { _broadcastForm?.Dispose(); } catch { }
        try { _liveSidebar?.Dispose(); } catch { }
        ReleaseFlashPlayer();
        try { _playbackMovie?.Dispose(); } catch { }
        // 保留旧场景清理顺序，单个缓存清理失败也不能中断后续窗口和连接释放。
        try { _retiredSceneCleanup.GetAwaiter().GetResult(); }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex.GetType().Name); }
        EndSharedDataSession();
        _battle?.QueryData.ResetConnection();
        try { _battle?.Dispose(); } catch { }
        base.OnFormClosed(e);
        // 标题栏 ✕ / Alt+F4 都是直接退出：不再退回启动器（那是多一步的交互）
        if (Program.QuitOnGameClose) Application.Exit();
    }

    protected override void OnPaintBackground(PaintEventArgs e) { /* 全部自绘 */ }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        if (WindowPrintContext.Active)
        {
            using var background = new SolidBrush(TjTheme.AF(TjTheme.Bg));
            g.FillRectangle(background, ClientRectangle);
        }
        else g.Clear(TjTheme.AF(TjTheme.Bg));
        if (Math.Abs(_ui - 1f) < 0.001f)
        {
            DrawTitleBar(g);
            return;
        }

        var state = g.Save();
        bool previousGdiPlus = TjTheme.GdiPlus;
        try
        {
            g.ScaleTransform(_ui, _ui);
            TjTheme.GdiPlus = true;
            DrawTitleBar(g, WindowPrintContext.Active ? 1f : _ui);
        }
        finally
        {
            TjTheme.GdiPlus = previousGdiPlus;
            g.Restore(state);
        }
    }

    // 绘制用逻辑坐标（外面已经 ScaleTransform），命中区用缩放后的屏幕像素
    private int TitleDesignWidth => LiveMode || NingguangEnabled ? (int)Math.Round(ClientSize.Width / _ui) : TjLayout.WinW;
    private Rectangle TitleMinRectDraw => new(TitleDesignWidth - TitleBtnW * 2, 0, TitleBtnW, TitleBarH);
    private Rectangle TitleCloseRectDraw => new(TitleDesignWidth - TitleBtnW, 0, TitleBtnW, TitleBarH);

    private Rectangle TitleMinRect => new(
        ClientSize.Width - (int)Math.Round(TitleBtnW * _ui * 2), 0,
        (int)Math.Round(TitleBtnW * _ui), (int)Math.Round(TitleBarH * _ui));
    private Rectangle TitleCloseRect => new(
        ClientSize.Width - (int)Math.Round(TitleBtnW * _ui), 0,
        (int)Math.Round(TitleBtnW * _ui), (int)Math.Round(TitleBarH * _ui));

    /// <summary>标题栏在客户区里的物理矩形（WinForms 的 Invalidate/鼠标 e.Location 都是物理像素）。</summary>
    private Rectangle TitleBarClientRect => new(
        0, 0, ClientSize.Width, (int)Math.Round(TitleBarH * _ui));

    private void DrawTitleBar(Graphics g, float textScale = 1f)
    {
        int X(float v) => (int)Math.Round(v * textScale);
        Rectangle R(Rectangle r) => new(X(r.X), X(r.Y), X(r.Width), X(r.Height));
        void DrawLeft(string text, Font font, int x, int y, Color color)
        {
            const TextFormatFlags flags = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;
            if (WindowPrintContext.Active)
                WindowPrintContext.DrawText(g, text, font, new Rectangle(x, y, Math.Max(0, TitleDesignWidth - x), TitleBarH - y),
                    color, flags | TextFormatFlags.EndEllipsis);
            else TextRenderer.DrawText(g, text, font, new Point(x, y), color, flags);
        }
        using (var bg = new LinearGradientBrush(new Rectangle(0, 0, TitleDesignWidth, TitleBarH),
                   TjTheme.AF(TitleInk), TjTheme.AF(TitleInk2), LinearGradientMode.Vertical))
            g.FillRectangle(bg, 0, 0, TitleDesignWidth, TitleBarH);
        WinterSkin.PaintMotif(g, new Rectangle(0, 0, TitleDesignWidth, TitleBarH));
        if (LiquidGlassTheme.Active) LiquidGlassTheme.Material(g,
            new Rectangle(0, 0, TitleDesignWidth, TitleBarH), LiquidGlassTheme.Panel, 0);
        g.SmoothingMode = SmoothingMode.None;
        TjTheme.Fill(g, WinterSkin.ClientFrostScroll ? WinterSkin.Bronze : TitleLine, 0, TitleBarH - 1, TitleDesignWidth, 1);

        if (_titleIcon is not null)
        {
            var old = g.InterpolationMode;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.DrawImage(_titleIcon, new Rectangle(10, 7, 16, 16));
            g.InterpolationMode = old;
        }
        else
        {
            using var seal = new SolidBrush(Color.FromArgb(0xB3, 0x40, 0x2F));
            g.FillRectangle(seal, 10, 8, 14, 14);
        }

        using var nameFont = new Font("Noto Sans SC", 13.5f * textScale, FontStyle.Bold, GraphicsUnit.Pixel);
        using var verFont = new Font("Cascadia Mono", 11f * textScale, FontStyle.Regular, GraphicsUnit.Pixel);
        const string titleText = "天机微端";
        DrawLeft(titleText, nameFont, X(34), X(6), TjTheme.AT(TitleText));
        int titleW = WindowPrintContext.MeasureWidth(g, titleText, nameFont);

        // 「先行版」小签：与启动器顶栏同一套语言；尺寸走逻辑坐标，文字用物理字号
        int titleLogicalW = (int)Math.Ceiling(titleW / textScale);
        var pill = new Rectangle(34 + titleLogicalW + 12, 6, 56, 18);
        using (var b = new SolidBrush(Color.FromArgb(0xFF, 0xF8, 0xE6)))
            g.FillRectangle(b, pill);
        using (var pen = new Pen(TitleGold, 1f))
            g.DrawRectangle(pen, pill.X, pill.Y, pill.Width - 1, pill.Height - 1);
        using var pillFont = new Font("Noto Sans SC", 10.5f * textScale, FontStyle.Bold, GraphicsUnit.Pixel);
        WindowPrintContext.DrawText(g, "先行版", pillFont, R(pill), Color.FromArgb(0x8A, 0x6A, 0x2F),
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);

        // ProductVersion 在 git 仓库里会变成 1.1.53+<commit>，标题只显示数字版本
        var cleanVersion = Application.ProductVersion.Split('+')[0];
        var parts = cleanVersion.Split('.');
        var ver = parts.Length >= 3 ? parts[0] + "." + parts[1] + "." + parts[2] : cleanVersion;
        DrawLeft("v" + ver, verFont, X(pill.Right + 12), X(7), TjTheme.AT(Color.FromArgb(0x77, 0x77, 0x77)));
        int verW = WindowPrintContext.MeasureWidth(g, "v" + ver, verFont);
        string brand = LiquidGlassTheme.Active ? "凝光" : WinterSkin.ClientFrostScroll ? "霜华卷" : "TIANJI · MICRO CLIENT";
        var brandFont = LiquidGlassTheme.Active || WinterSkin.ClientFrostScroll ? nameFont : verFont;
        DrawLeft(brand, brandFont, X(pill.Right + 12) + verW + X(12), X(7),
            WinterSkin.ClientFrostScroll ? WinterSkin.Gold : TjTheme.AT(Color.FromArgb(0x9A, 0x9A, 0x9A)));

        int brandWidth = WindowPrintContext.MeasureWidth(g, brand, brandFont);
        using var infoFont = new Font("Noto Sans SC", 13f * textScale, FontStyle.Regular, GraphicsUnit.Pixel);
        int infoLimit = _chatPeerFound ? ChatEntryRect.Left : TitleToolsLeft;
        var fpsRect = new Rectangle(infoLimit - 76, 6, 68, 18);
        int infoX = X(pill.Right + 12) + verW + X(12) + brandWidth + X(18);
        int infoEnd = Program.Config.ShowGameFps ? fpsRect.Left : infoLimit;
        int infoRight = X(infoEnd - 6);
        WindowPrintContext.DrawText(g, BuildTitleInfo(), infoFont, new Rectangle(infoX, X(6), Math.Max(0, infoRight - infoX), X(18)),
            TjTheme.AT(Color.FromArgb(0x55, 0x55, 0x55)), TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix
            | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
        if (Program.Config.ShowGameFps)
        {
            var fill = TjTheme.Dark ? Color.FromArgb(0x49, 0x38, 0x23) : Color.FromArgb(0xFF, 0xF8, 0xE6);
            var ink = TjTheme.Dark ? Color.FromArgb(0xF2, 0xDA, 0xAD) : Color.FromArgb(0x7E, 0x5D, 0x29);
            TjTheme.RoundFill(g, fill, fpsRect, 4);
            WindowPrintContext.DrawText(g, VisibleGameFps is { } fps ? $"{fps} FPS" : "— FPS", verFont, R(fpsRect), ink,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
        }

        DrawTitleButton(g, TitleMinRectDraw, TitleBtnMin);
        DrawTitleButton(g, TitleCloseRectDraw, TitleBtnClose);
    }

    private string BuildTitleInfo()
    {
        uint myUin = Tianji.Core.LiveProto.ParseUin(_ticket?.Uin ?? "");
        var nick = _battle?.NicknameOf(myUin);
        if (string.IsNullOrWhiteSpace(nick)) nick = _battle?.MyNickname;
        if (string.IsNullOrWhiteSpace(nick))
            nick = myUin != 0 ? myUin.ToString() : "—";
        int room = _battle?.Room ?? 0;
        int scene = _battle?.Scene ?? 0;
        var span = DateTime.Now - _onlineFrom;
        if (span < TimeSpan.Zero) span = TimeSpan.Zero;
        var online = $"{(int)span.TotalHours:D2}:{span.Minutes:D2}";
        return $"【{nick}】[房间:{room} | 场景:{scene}] - 在线{online}";
    }

    private void DrawTitleButton(Graphics g, Rectangle r, int id)
    {
        bool hover = _titleHover == id || _titlePress == id;
        if (hover)
        {
            var fill = id == TitleBtnClose ? Color.FromArgb(0xC4, 0x2B, 0x1C) : Color.FromArgb(0xE2, 0xE2, 0xE2);
            TjTheme.Fill(g, fill, r);
        }
        var c = id == TitleBtnClose && hover ? Color.White : TjTheme.AT(TitleText);
        int cx = r.X + r.Width / 2, cy = r.Y + r.Height / 2;
        using var pen = new Pen(c, 1.2f);
        if (id == TitleBtnMin)
        {
            g.DrawLine(pen, cx - 5, cy + 1, cx + 5, cy + 1);
        }
        else
        {
            g.DrawLine(pen, cx - 4, cy - 4, cx + 4, cy + 4);
            g.DrawLine(pen, cx + 4, cy - 4, cx - 4, cy + 4);
        }
    }

    private int TitleHit(Point p)
    {
        if (TitleMinRect.Contains(p)) return TitleBtnMin;
        if (TitleCloseRect.Contains(p)) return TitleBtnClose;
        return -1;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        int hit = TitleHit(e.Location);
        if (hit != _titleHover)
        {
            _titleHover = hit;
            Invalidate(TitleBarClientRect);
        }
        Cursor = hit >= 0 ? Cursors.Hand : e.Y < TitleBarClientRect.Height ? Cursors.SizeAll : Cursors.Default;
        base.OnMouseMove(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        if (_titleHover != -1)
        {
            _titleHover = -1;
            Invalidate(TitleBarClientRect);
        }
        _titlePress = -1;   // 在窗口外松手不再触发
        base.OnMouseLeave(e);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left) return;      // 右键/中键不碰窗口按钮
        var hit = TitleHit(e.Location);
        if (hit >= 0)
        {
            _titlePress = hit;
            Invalidate(TitleBarClientRect);
            return;
        }
        if (e.Y < TitleBarClientRect.Height)
        {
            ReleaseCapture();
            SendMessage(Handle, WM_NCLBUTTONDOWN, (IntPtr)HTCAPTION, IntPtr.Zero);
        }
        base.OnMouseDown(e);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left && _titlePress >= 0)
        {
            var press = _titlePress;
            _titlePress = -1;
            if (TitleHit(e.Location) == press)
            {
                if (press == TitleBtnClose) Close();
                else WindowState = FormWindowState.Minimized;
            }
            Invalidate(TitleBarClientRect);
        }
        base.OnMouseUp(e);
    }
}

/// <summary>JS -> C# 桥（对应原版 GameWindow 的 recvEvent/sendEvent）。</summary>
[System.Runtime.InteropServices.ComVisible(true)]
public sealed class JsBridge
{
    private readonly GameForm _form;
    public JsBridge(GameForm form) => _form = form;

    public void TjLog(string message) => System.Diagnostics.Trace.WriteLine("[js] " + message);
    public void TjReady() => _form.ExecScript("window.__mx_speed=window.__mx_speed||1;");
    public double TjSpeed() => (double)Program.Config.SpeedFactor;
}
