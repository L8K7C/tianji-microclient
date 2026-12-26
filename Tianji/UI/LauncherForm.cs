using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Forms;
using CheckBoxState = System.Windows.Forms.VisualStyles.CheckBoxState;
using Tianji.Core;
using Tianji.Core.Behavior;
using Tianji.Core.Diag;
using Tianji.Core.Server;

namespace Tianji.UI;

/// <summary>
/// 天机启动器 v2：墨夜星图 + 紫微盘 + 玻璃浮卡。
/// 版式：左品牌（天机 / 奇门遁甲·紫微斗数）、右三张浮卡（授权 / 启动 / 提示），底部版本行。
/// 虚拟画布 1080×680，统一 ScaleTransform，无系统边框。
/// </summary>
public sealed class LauncherForm : ClientSurfaceForm
{
    private const int VW = 1080;
    private const int VH = 680;
    private const int DragH = 64;

    private const int HNone = -1;
    private const int HMin = 1;
    private const int HMax = 2;
    private const int HClose = 3;
    private const int HVerify = 4;
    private const int HReveal = 5;
    private const int HStart = 10;
    private const int HCaptcha = 12;
    private const int HNotes = 13;

    private const int WM_NCLBUTTONDOWN = 0xA1;
    private const int HTCAPTION = 2;

    [DllImport("user32.dll")] private static extern bool ReleaseCapture();
    [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    // ---- 版式（虚拟像素） ----
    private static readonly PointF PlateCenter = new(300, 318);
    private const float PlateRadius = 206;

    private static readonly RectangleF CardLicense = new(576, 112, 460, 152);
    private static readonly RectangleF InputRect = new(600, 166, 316, 48);
    private static readonly RectangleF CardStatus = new(576, 282, 460, 98);
    private static readonly RectangleF CardStart = new(576, 398, 460, 150);
    // 第二行：QQ 号 + 验证码（卡密卡片的空白区，高度没变）
    // 卡密去掉后：第一行整行 QQ，第二行验证码 + 验证码图
    private static readonly RectangleF QqRect = new(600, 166, 232, 48);
    private static readonly RectangleF CaptchaRect = new(600, 222, 168, 34);
    private static readonly RectangleF CaptchaImgRect = new(776, 222, 236, 34);
    private static readonly RectangleF NotesRect = new(744, 46, 108, 22);
    private static readonly RectangleF BtnMin = new(996, 30, 30, 30);
    private static readonly RectangleF BtnClose = new(1032, 30, 30, 30);
    private static readonly RectangleF StatusPill = new(842, 31, 142, 28);
    private static readonly RectangleF DiagnosticsRect = new(630, 31, 94, 28);
    private static readonly RectangleF BackgroundRect = new(524, 31, 94, 28);
    private static readonly RectangleF RevealRect = new(972, 128, 40, 22);

    private readonly TianjiInput _input = new();
    private readonly Label _officialLogin = new()
    {
        Text = "✓ 官网",
        AccessibleName = "官网",
        TextAlign = ContentAlignment.MiddleCenter,
        BackColor = Color.FromArgb(0xF0, 0xDC, 0xA8),
        ForeColor = Color.FromArgb(0x30, 0x25, 0x19),
        AutoSize = false
    };
    private readonly NoticeCheckBox _hideUserNotice = new()
    {
        Text = "用户须知",
        AccessibleDescription = "勾选后，启动时不再显示用户须知。",
        BackColor = Color.Transparent,
        Cursor = Cursors.Hand
    };
    private sealed class NoticeCheckBox : CheckBox
    {
        private const TextFormatFlags CaptionFlags = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine
            | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;
        private Bitmap? _wallpaperArea;

        public int MeasureContentWidth()
        {
            using var g = CreateGraphics();
            int glyph = CheckBoxRenderer.GetGlyphSize(g, CheckBoxState.UncheckedNormal).Width;
            int caption = TextRenderer.MeasureText(g, Text, Font, Size.Empty, CaptionFlags).Width;
            return glyph + LogicalToDeviceUnits(3) + caption;
        }

        private void PaintWallpaperBehindNotice(PaintEventArgs e)
        {
            if (Parent is not LauncherForm launcher || ClientSize.Width <= 0 || ClientSize.Height <= 0)
            {
                base.OnPaintBackground(e);
                return;
            }
            if (_wallpaperArea is null || _wallpaperArea.Size != ClientSize)
            {
                _wallpaperArea?.Dispose();
                _wallpaperArea = new Bitmap(ClientSize.Width, ClientSize.Height);
            }
            using (var g = Graphics.FromImage(_wallpaperArea))
            {
                g.TranslateTransform(-Left, -Top);
                launcher.PaintWallpaper(g);
            }
            e.Graphics.DrawImageUnscaled(_wallpaperArea, 0, 0);
        }

        private Color CaptionColor(Rectangle label)
        {
            if (_wallpaperArea is not { } area || label.Width <= 0) return SystemColors.ControlText;
            int brightness = 0;
            for (int i = 1; i <= 5; i += 2)
            {
                var pixel = area.GetPixel(label.Left + label.Width * i / 6, label.Height / 2);
                brightness += (299 * pixel.R + 587 * pixel.G + 114 * pixel.B) / 1000;
            }
            return brightness >= 3 * 128 ? Color.Black : Color.White;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            // WinForms 的 CheckBox 默认是 Opaque，可能跳过 OnPaintBackground。
            PaintWallpaperBehindNotice(e);
            bool hot = ClientRectangle.Contains(PointToClient(MousePosition));
            bool pressed = hot && Capture && MouseButtons == MouseButtons.Left;
            var state = Checked
                ? (pressed ? CheckBoxState.CheckedPressed : hot ? CheckBoxState.CheckedHot : CheckBoxState.CheckedNormal)
                : (pressed ? CheckBoxState.UncheckedPressed : hot ? CheckBoxState.UncheckedHot : CheckBoxState.UncheckedNormal);
            if (!Enabled) state = Checked ? CheckBoxState.CheckedDisabled : CheckBoxState.UncheckedDisabled;
            var glyph = CheckBoxRenderer.GetGlyphSize(e.Graphics, state);
            CheckBoxRenderer.DrawCheckBox(e.Graphics, new Point(0, (Height - glyph.Height) / 2), state);

            int gap = LogicalToDeviceUnits(3);
            var label = Rectangle.FromLTRB(glyph.Width + gap, 0, Width, Height);
            TextRenderer.DrawText(e.Graphics, Text, Font, label, CaptionColor(label), CaptionFlags);
            if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(e.Graphics, label);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _wallpaperArea?.Dispose();
            base.Dispose(disposing);
        }
    }

    private readonly LauncherToolbarButton _diagnostics = new()
    {
        Text = "导出诊断",
        AccessibleDescription = "导出诊断文件（Ctrl+D）",
        TabStop = false
    };
    private sealed class LauncherToolbarButton : Button
    {
        public LauncherToolbarButton()
        {
            FlatStyle = FlatStyle.Flat;
            BackColor = Color.FromArgb(0xF0, 0xDC, 0xA8);
            ForeColor = Color.FromArgb(0x30, 0x25, 0x19);
            FlatAppearance.MouseOverBackColor = Color.FromArgb(0xFF, 0xF4, 0xD9);
            FlatAppearance.MouseDownBackColor = Color.FromArgb(0xDA, 0xC1, 0x8A);
            Cursor = Cursors.Hand;
            UseVisualStyleBackColor = false;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (Enabled)
            {
                base.OnPaint(e);
                return;
            }

            // 选择图片期间暂停交互，保留按钮原有的文字对比度。
            e.Graphics.Clear(BackColor);
            if (Width < 2 || Height < 2) return;
            using var border = new Pen(FlatAppearance.BorderColor);
            e.Graphics.DrawRectangle(border, 0, 0, Width - 1, Height - 1);
            TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, ForeColor,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
        }
    }

    private readonly LauncherToolbarButton _backgroundButton = new() { Text = "启动器设置" };
    private readonly ContextMenuStrip _backgroundMenu = new ThemedContextMenuStrip();
    private readonly ToolStripMenuItem _restoreBackground = new("恢复默认雪景");
    private readonly TianjiLine _qq = new() { MaxLength = 12, AllowLetters = false, Placeholder = "QQ 号" };
    private readonly TianjiLine _captcha = new() { MaxLength = 4, AllowLetters = true, Placeholder = "验证码" };
    private string _captchaCode = "";
    private string _notesText = "";
    private bool _notesLoading;
    private readonly System.Windows.Forms.Timer _toastTimer = new() { Interval = 3600 };
    private readonly System.Windows.Forms.Timer _verifyTimer = new() { Interval = 140 };

    private TianjiLicense _license = null!;
    private string _version = "1.1.71";
    private bool _updateRequired;
    private string _updateMin = "";
    private string _updateHint = "";
    private string _latestVersion = "";
    private readonly System.Windows.Forms.Timer _versionPoll = new() { Interval = 1500 };
    private float _scale = 1f;
    private DateTime _expiry;
    private int _days;
    private string _device = "未绑定";
    private bool _verified;
    private bool _authError;
    private string _authReason = "";
    private bool _starting;
    private Task<bool>? _startupVerification;
    private Task<string>? _loadingData;
    private string? _databaseStatus;
    private bool _startWhenReady;
    private Bitmap? _backdrop;
    private Bitmap? _wallpaper;
    private LauncherWallpaper? _customWallpaper;
    private LauncherVideoWallpaper? _videoWallpaper;
    private int _backgroundBrightness = LauncherBackgroundSettings.DefaultBrightness;
    private bool _backgroundBusy;
    private readonly CancellationTokenSource _wallpaperImport = new();
    private int _videoRedrawQueued;
    private readonly System.Windows.Forms.Timer _backgroundTimer = new() { Interval = 16 };
    private readonly System.Diagnostics.Stopwatch _snowClock = new();
    private bool _backdropLit;
    private int _backdropVersion = -1;
    private int _hover = HNone;
    private int _pressed = HNone;
    private string? _toast;
    private bool _toastError;
    private bool _revealKey;

    internal float ScaleOverride { get; set; }
    internal string? DebugState { get; set; }

    public LauncherForm() : this(null, null) { }

    internal LauncherForm(Task<bool>? startupVerification, Task<string>? loadingData)
    {
        _startupVerification = startupVerification;
        _loadingData = loadingData;
        AppearanceTheme.Apply(Program.Config);
        _input.ForeColor = LauncherTheme.GoldHi;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
                 | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = LauncherTheme.Night0;
        Text = "天机微端（先行版）";
        try { Icon = System.Drawing.Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
        KeyPreview = true;
        DoubleBuffered = true;

        _hideUserNotice.Checked = LauncherUserNotice.Hidden;
        _hideUserNotice.Click += (_, _) =>
        {
            if (LauncherUserNotice.TrySetHidden(_hideUserNotice.Checked)) return;
            _hideUserNotice.Checked = LauncherUserNotice.Hidden;
            Toast("未能保存用户须知设置", true);
        };
        Controls.Add(_hideUserNotice);
        Controls.Add(_officialLogin);

        _diagnostics.FlatAppearance.BorderColor = _backgroundButton.FlatAppearance.BorderColor = LauncherTheme.GoldDim;
        _diagnostics.Click += async (_, _) => await DiagnosticsExportDialog.ShowAsync(this);
        Controls.Add(_diagnostics);

        _backgroundButton.Click += (_, _) => _backgroundMenu.Show(_backgroundButton,
            new Point(0, _backgroundButton.Height));
        _backgroundMenu.Items.Add("更换背景图片…", null, (_, _) => ChooseBackground());
        _backgroundMenu.Items.Add("从 Wallpaper Engine 选择…", null, async (_, _) => await ChooseWallpaperEngineAsync());
        _backgroundMenu.Items.Add(new ToolStripSeparator());
        _backgroundMenu.Items.Add("调整背景亮度…", null, (_, _) => ChooseBackgroundBrightness());
        _backgroundMenu.Items.Add(_restoreBackground);
        _backgroundMenu.Items.Add(new ToolStripSeparator());
        _backgroundMenu.Items.Add("群绑定状态与解绑…", null, async (_, _) => await ManageGroupBindingAsync());
        _backgroundMenu.Opening += (_, _) => _restoreBackground.Enabled =
            File.Exists(BackgroundPath) || File.Exists(LegacyBackgroundPath) || File.Exists(WallpaperEnginePath);
        _restoreBackground.Click += (_, _) => RestoreBackground();
        Controls.Add(_backgroundButton);

        try { SetBackgroundBrightness(LauncherBackgroundSettings.LoadBrightness(BackgroundSettingsPath)); }
        catch (Exception ex) when (IsBackgroundError(ex) || ex is JsonException)
        { ClientDiagnostics.RecordException(ex, "launcher_background_brightness_load", fatal: false); }
        LoadLauncherWallpaper();
        string savedBackground = File.Exists(BackgroundPath) ? BackgroundPath : LegacyBackgroundPath;
        if (File.Exists(savedBackground))
        {
            try { _customWallpaper = LauncherWallpaper.Load(savedBackground); }
            catch (Exception ex) when (IsBackgroundError(ex)) { }
        }
        _backgroundTimer.Tick += (_, _) => AdvanceBackground();

        var asm = Assembly.GetExecutingAssembly().GetName().Version ?? new Version(1, 0, 5, 0);
        _version = asm.Major + "." + asm.Minor + "." + asm.Build;
        // 接服务端授权（内置地址+公钥）时不许本地自动发证：删掉 license.json 就该重新激活。
        _license = TianjiServerLicense.Enabled
            ? TianjiLicense.LoadOrCreate(allowCreate: false)
            : TianjiLicense.LoadOrCreate();
        // 服务端授权：打包时内置地址+公钥（LicenseKeys.g.cs）或环境变量才启用；否则保留原来的本地占位行为。
        if (TianjiServerLicense.Enabled)
        {
            TianjiIdentity.SetQq(Program.Config.LastUin);
            TianjiServerLicense.TryApplyCached(_license, _version);
            TianjiPresence.NoticesReceived += OnServerNotices;
        }
        _expiry = _license.Expires;
        _days = _license.DaysLeft;
        _verified = _license.IsValid;
        _device = _license.IsValid ? "已绑定" : "未绑定";
        if (TianjiServerLicense.Enabled && !TianjiServerLicense.IsClientSupported(_version))
        {
            // 2026-11-02 用户要求：版本过低不再让你继续用；2026-11-18 改成「立即更新 / 退出」，
            // 点「立即更新」走 Core/Update/AutoUpdate.cs 的下载→校验→替换→重启。
            // 构造期不能 await/弹模态框，这里只记状态，等窗口显示后再弹（见 OnShown/ShowUpdateRequired）。
            // 注意：服务端不可达时 IsClientSupported 返回 true，不会走到这里（不能因为网络问题把人锁死）。
            _updateRequired = true;
            _updateMin = TianjiServerLicense.MinClientVersion
                         ?? TianjiServerLicense.Load()?.MinClientVersion
                         ?? "最新版";   // 冷启动时静态字段为空：回落到缓存（服务端 403 里带的 minClient 已存进缓存）
            _updateHint = TianjiServerLicense.DownloadHint ?? TianjiServerLicense.Load()?.DownloadHint ?? "";
        }
        _latestVersion = TianjiServerLicense.MinClientVersion
                        ?? TianjiServerLicense.Load()?.MinClientVersion
                        ?? (_updateMin is { Length: > 0 } and not "最新版" ? _updateMin : "");
        if (_latestVersion == "0.0.0") _latestVersion = "";
        if (Version.TryParse(_latestVersion, out var lv) && Version.TryParse(_version, out var cv) && lv < cv)
            _latestVersion = _version;   // 服务端下限低于当前版本时，卡片展示当前版本，避免出现「最新 < 当前」
        _versionPoll.Tick += (_, _) => RefreshLatestVersion();
        _versionPoll.Start();
        FormClosed += (_, _) => _versionPoll.Dispose();
        if (_verified) _input.SetKey(_license.Key);
        _input.BackColor = LauncherTheme.CardBase;

        // 卡密输入已下线：内测只凭 QQ + 验证码，控件保留但不上界面
        // Controls.Add(_input);
        // 手动填 QQ + 验证码、扫码登录都已下线；只保留启动 + 自动登记
        _qq.UiScale = 1f;
        _qq.Visible = false;   // QQ 登记卡已换成版本检测卡
        _captcha.UiScale = 1f;
        _qq.ValueChanged += (_, _) => { _authError = false; Invalidate(); };
        _captcha.ValueChanged += (_, _) => { _authError = false; Invalidate(); };
        _input.KeyChanged += (_, _) =>
        {
            _authError = false;
            // 卡密框内容变了：授权态与状态卡一起重算，避免"顶栏未验证但还写着已绑定 30 天"
            var same = string.Equals(TianjiLicense.Normalize(_input.Raw),
                TianjiLicense.Normalize(_license.Key), StringComparison.Ordinal);
            _verified = _license.IsValid && same;
            _expiry = _license.Expires;
            _days = _license.DaysLeft;
            _device = _verified ? "已绑定" : "未绑定";
            SyncInputState();
        };
        _input.MouseEnter += (_, _) => { _hover = HNone; Invalidate(); };
        _input.GotFocus += (_, _) => Invalidate();
        _input.LostFocus += (_, _) => Invalidate();

        _toastTimer.Tick += (_, _) =>
        {
            _toastTimer.Stop();
            _toast = null;
            _toastError = false;
            Invalidate();
        };
        _verifyTimer.Tick += (_, _) => VerifyTick();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        ApplyScale();
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        ApplyScale();
        CenterOnWorkArea();   // CenterScreen 是按放大前的小尺寸算的位置，放大后要重新居中
        ApplyDebugState();
        if (DebugState is null) ActiveControl = null;   // 没有输入框了，直接启动
    }

    protected override async void OnShown(EventArgs e)
    {
        base.OnShown(e);
        if (DebugState is null && !DisclaimerForm.EnsureAgreed(this)) { Close(); return; }
        if (DebugState is null) _input.Focus();
        UpdateBackgroundPlayback();
        if (_startupVerification is { } verification)
        {
            bool accepted;
            try { accepted = (await verification) || VerifyGate.HasValidLocal(Program.Config); }
            catch (Exception ex)
            {
                ClientDiagnostics.RecordException(ex, "launcher_verification", fatal: false);
                accepted = VerifyGate.HasValidLocal(Program.Config);
            }
            if (IsDisposed || Disposing) return;
            if (!accepted)
            {
                try
                {
                    Toast("社区版已移除私有验证。");
                    
                }
                catch (Exception ex)
                {
                    Program.ShowStartupFailure("打开群验证窗口", ex);
                    Close();
                    return;
                }
            }
            _startupVerification = null;
            Invalidate();
        }
        if (_loadingData is { } loading)
        {
            try { _databaseStatus = await loading; }
            catch (Exception ex)
            {
                if (IsDisposed || Disposing) return;
                Program.ShowStartupFailure("加载游戏资料", ex);
                Close();
                return;
            }
            if (IsDisposed || Disposing) return;
            _loadingData = null;
            Invalidate();
        }
        if (TianjiServerLicense.Enabled) TianjiPresence.Start();
        if (_updateRequired)
        {
            // 等启动器画完第一帧再弹，避免出现「窗口没出来就退出」；版本过低时也不去拉更新公告。
            BeginInvoke(new Action(ShowUpdateRequired));
            return;
        }
        if (DebugState is null) BeginAutoRegister();
        if (_startWhenReady)
        {
            _startWhenReady = false;
            StartGame();
            if (IsDisposed || Disposing || _starting) return;
        }
        if (DebugState is null) _ = RestoreWallpaperEngineBackgroundAsync();
        _ = ShowUpdatePromptAsync();   // 只弹更新说明/公告，不检查、不下载、不替换
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        UpdateBackgroundPlayback();
    }

    protected override void OnActivated(EventArgs e)
    {
        base.OnActivated(e);
        _hideUserNotice.Checked = LauncherUserNotice.Hidden;
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        UpdateBackgroundPlayback();
    }

    private void UpdateBackgroundPlayback()
    {
        // Form 的基类构造期也可能触发这些回调，此时字段尚未初始化。
        if (_backgroundTimer is null || _snowClock is null || Disposing || IsDisposed) return;
        bool visible = !_starting && IsHandleCreated && Visible
            && WindowState != FormWindowState.Minimized && DebugState is null;
        _videoWallpaper?.SetVisible(visible);
        bool play = visible && _videoWallpaper is null && (_customWallpaper?.IsAnimated ?? (_wallpaper is not null));
        if (play) _backgroundTimer.Interval = _customWallpaper?.Delay ?? 16;
        _backgroundTimer.Enabled = play;
        if (play && _customWallpaper is null) _snowClock.Start(); else _snowClock.Stop();
    }

    private static string BackgroundPath => AppConfig.OwnPath("launcher-background.image");
    private static string LegacyBackgroundPath => AppConfig.OwnPath("launcher-background.gif");
    private static string WallpaperEnginePath => AppConfig.OwnPath("launcher-wallpaper-engine.json");
    private static string BackgroundSettingsPath => AppConfig.OwnPath("launcher-background-settings.json");

    private void SetBackgroundBrightness(int value)
    {
        _backgroundBrightness = LauncherBackgroundSettings.Normalize(value);
        Invalidate();
    }

    private void ChooseBackgroundBrightness()
    {
        if (_backgroundBusy) return;
        int previous = _backgroundBrightness;
        using var dialog = new LauncherBrightnessDialog(previous, SetBackgroundBrightness);
        var result = dialog.ShowDialog(this);
        if (IsDisposed || Disposing) return;
        if (result != DialogResult.OK) { SetBackgroundBrightness(previous); return; }
        try
        {
            LauncherBackgroundSettings.SaveBrightness(BackgroundSettingsPath, _backgroundBrightness);
            Toast($"背景亮度已保存：{_backgroundBrightness}%");
        }
        catch (Exception ex) when (IsBackgroundError(ex))
        {
            SetBackgroundBrightness(previous);
            ClientDiagnostics.RecordException(ex, "launcher_background_brightness_save", fatal: false);
            Toast("亮度未能保存，已恢复原设置。", true);
        }
    }

    internal static bool IsBackgroundError(Exception ex) =>
        ex is InvalidDataException or IOException or UnauthorizedAccessException
            or ArgumentException or ExternalException or OutOfMemoryException or NotSupportedException;

    private async Task ChooseWallpaperEngineAsync()
    {
        if (_backgroundBusy) return;
        LauncherWallpaperEntry? entry;
        using (var picker = new LauncherWallpaperPicker())
        {
            if (picker.ShowDialog(this) != DialogResult.OK) return;
            entry = picker.Selection;
        }
        if (entry is null) return;
        var previous = ReadWallpaperForCleanup();
        _backgroundBusy = true;
        _backgroundButton.Enabled = false;
        Toast("正在保存壁纸，请稍候…");
        var cancellation = _wallpaperImport.Token;
        try
        {
            var saved = await Task.Run(() => LauncherWallpaperLibrary.CacheSelection(WallpaperEnginePath,
                ValidateWallpaperSelection(entry), cancellation), cancellation);
            if (IsDisposed || Disposing) return;
            if (ApplyWallpaperEngineBackground(saved, showSaved: true))
                LauncherWallpaperLibrary.DeleteCachedFiles(WallpaperEnginePath, previous, saved);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception ex) when (IsBackgroundError(ex))
        {
            ClientDiagnostics.RecordException(ex, "launcher_wallpaper_save", fatal: false);
            if (!IsDisposed && !Disposing) Toast("壁纸未能保存，已保留原设置。请检查文件和磁盘空间。", true);
        }
        finally { _backgroundBusy = false; if (!IsDisposed && !Disposing) _backgroundButton.Enabled = !_starting; }
    }

    private static LauncherWallpaperEntry ValidateWallpaperSelection(LauncherWallpaperEntry entry)
    {
        entry = LauncherWallpaperLibrary.ResolveSelection(entry);
        bool preview = false;
        if (entry.Preview is { } image && LauncherWallpaperLibrary.IsLocalPath(image))
        {
            try { using var loaded = LauncherWallpaper.Load(image); preview = true; }
            catch (Exception ex) when (IsBackgroundError(ex)) { }
        }
        bool video = entry.Video is { } path && LauncherWallpaperLibrary.IsLocalPath(path)
            && string.Equals(Path.GetExtension(path), ".mp4", StringComparison.OrdinalIgnoreCase) && File.Exists(path);
        if (!preview && !video) throw new InvalidDataException("壁纸文件无法读取，请重新选择。");
        return entry with { Preview = preview ? entry.Preview : null };
    }

    private static LauncherWallpaperEntry? ReadWallpaperForCleanup()
    {
        try { return LauncherWallpaperLibrary.ReadSelection(WallpaperEnginePath); }
        catch (Exception ex) when (IsBackgroundError(ex) || ex is JsonException) { return null; }
    }

    private async Task RestoreWallpaperEngineBackgroundAsync()
    {
        if (_backgroundBusy || !File.Exists(WallpaperEnginePath)) return;
        _backgroundBusy = true;
        _backgroundButton.Enabled = false;
        var cancellation = _wallpaperImport.Token;
        try
        {
            var stored = LauncherWallpaperLibrary.ReadSelection(WallpaperEnginePath);
            if (stored is null) throw new InvalidDataException("壁纸设置格式无法识别。");
            var entry = LauncherWallpaperLibrary.ResolveSelection(stored);
            if (!ApplyWallpaperEngineBackground(entry, showSaved: false)) return;
            if (!LauncherWallpaperLibrary.IsCachedSelection(WallpaperEnginePath, entry))
            {
                // 老版本只存外部路径：先正常显示，再后台迁移，磁盘暂不可用时不覆盖旧选择。
                var cached = await Task.Run(() => LauncherWallpaperLibrary.CacheSelection(WallpaperEnginePath,
                    ValidateWallpaperSelection(entry), cancellation), cancellation);
                if (IsDisposed || Disposing) return;
                ApplyWallpaperEngineBackground(cached, showSaved: false);
                LauncherWallpaperLibrary.DeleteCachedFiles(WallpaperEnginePath, stored, cached);
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception ex) when (IsBackgroundError(ex) || ex is JsonException)
        {
            ClientDiagnostics.RecordException(ex, "launcher_wallpaper_restore", fatal: false);
            if (!IsDisposed && !Disposing) Toast("壁纸未能完整恢复，请重新选择一次。", true);
        }
        finally { _backgroundBusy = false; if (!IsDisposed && !Disposing) _backgroundButton.Enabled = !_starting; }
    }

    private bool ApplyWallpaperEngineBackground(LauncherWallpaperEntry entry, bool showSaved)
    {
        LauncherWallpaper? preview = null;
        try
        {
            if (entry.Preview is { } path && LauncherWallpaperLibrary.IsLocalPath(path) && File.Exists(path))
            {
                try { preview = LauncherWallpaper.Load(path); }
                catch (Exception ex) when (IsBackgroundError(ex)) { }
            }
            string? videoPath = entry.Video;
            if (videoPath is not null && (!LauncherWallpaperLibrary.IsLocalPath(videoPath)
                || !string.Equals(Path.GetExtension(videoPath), ".mp4", StringComparison.OrdinalIgnoreCase)
                || !File.Exists(videoPath))) videoPath = null;
            if (videoPath is null && preview is null)
            {
                ClientDiagnostics.RecordException(new FileNotFoundException("保存的壁纸文件无法读取。"), "launcher_wallpaper_restore", fatal: false);
                Toast("壁纸文件无法读取，请重新选择一次。", true);
                return false;
            }
            // 视频首帧独立解码，慢首帧也能在后台继续加载。
            SetVideoWallpaper(null);
            if (preview is not null)
            {
                _customWallpaper?.Dispose();
                _customWallpaper = preview;
                preview = null;
            }
            if (videoPath is not null)
            {
                try { SetVideoWallpaper(new LauncherVideoWallpaper(videoPath)); }
                catch (Exception ex) when (IsBackgroundError(ex) || ex is ThreadStateException)
                {
                    ClientDiagnostics.RecordException(ex, "launcher_wallpaper_video", fatal: false);
                }
            }
            UpdateBackgroundPlayback();
            if (_videoWallpaper is null && entry.Video is not null) Toast("视频无法播放，已显示备用背景。", true);
            else if (showSaved) Toast(_videoWallpaper is not null ? "视频壁纸已保存，重启后保留" : "壁纸预览已保存，重启后保留");
            RefreshVideoBackground();
            Invalidate();
            return true;
        }
        finally { preview?.Dispose(); }
    }

    private void ChooseBackground()
    {
        if (_backgroundBusy) return;
        using var picker = new OpenFileDialog
        {
            Title = "选择启动器背景",
            Filter = "背景图片 (*.jpg;*.jpeg;*.png;*.gif)|*.jpg;*.jpeg;*.png;*.gif|静态图片 (*.jpg;*.jpeg;*.png)|*.jpg;*.jpeg;*.png|GIF 图片 (*.gif)|*.gif",
            CheckFileExists = true,
            RestoreDirectory = true
        };
        if (picker.ShowDialog(this) != DialogResult.OK) return;

        try { ImportBackground(picker.FileName); }
        catch (InvalidDataException ex) { Toast(ex.Message, true); }
        catch (Exception ex) when (IsBackgroundError(ex))
        {
            Toast("无法使用这张图片，请检查文件或另选一张。", true);
        }
    }

    private void ImportBackground(string path)
    {
        var previous = ReadWallpaperForCleanup();
        var wallpaper = LauncherWallpaper.Load(path);
        try { SaveImageBackground(wallpaper); }
        catch { wallpaper.Dispose(); throw; }
        SetCustomBackground(wallpaper);
        LauncherWallpaperLibrary.DeleteCachedFiles(WallpaperEnginePath, previous);
        Toast("背景已更换");
    }

    private static void SaveImageBackground(LauncherWallpaper wallpaper)
    {
        wallpaper.Save(BackgroundPath);
        File.Delete(WallpaperEnginePath);
    }

    private void RestoreBackground()
    {
        if (_backgroundBusy) return;
        var previous = ReadWallpaperForCleanup();
        try
        {
            File.Delete(LegacyBackgroundPath);
            File.Delete(BackgroundPath);
            File.Delete(WallpaperEnginePath);
        }
        catch (Exception ex) when (IsBackgroundError(ex))
        {
            Toast("暂时无法恢复默认背景，请稍后重试。", true);
            return;
        }
        SetCustomBackground(null);
        LauncherWallpaperLibrary.DeleteCachedFiles(WallpaperEnginePath, previous);
        Toast("已恢复默认雪景");
    }

    private void SetCustomBackground(LauncherWallpaper? wallpaper)
    {
        SetVideoWallpaper(null);
        _customWallpaper?.Dispose();
        _customWallpaper = wallpaper;
        UpdateBackgroundPlayback();
        Invalidate();
    }

    private void SetVideoWallpaper(LauncherVideoWallpaper? video)
    {
        if (_videoWallpaper is { } previous)
        {
            previous.Updated -= QueueVideoRedraw;
            previous.Dispose();
        }
        _videoWallpaper = video;
        if (video is not null) video.Updated += QueueVideoRedraw;
    }

    private void QueueVideoRedraw()
    {
        if (Interlocked.Exchange(ref _videoRedrawQueued, 1) != 0) return;
        try { BeginInvoke((Action)ProcessVideoRedraw); }
        catch (InvalidOperationException) { Interlocked.Exchange(ref _videoRedrawQueued, 0); }
    }

    private void ProcessVideoRedraw()
    {
        Interlocked.Exchange(ref _videoRedrawQueued, 0);
        RefreshVideoBackground();
    }

    private void RefreshVideoBackground()
    {
        if (_starting || IsDisposed || Disposing || _videoWallpaper is not { } video) return;
        if (video.Failed)
        {
            SetVideoWallpaper(null);
            UpdateBackgroundPlayback();
            Toast("视频已停止，已切换到备用背景。", true);
        }
        if (Visible && WindowState != FormWindowState.Minimized) Invalidate();
    }

    private void AdvanceBackground()
    {
        if (_customWallpaper is { IsAnimated: true })
        {
            try
            {
                _customWallpaper.Advance();
                _backgroundTimer.Interval = _customWallpaper.Delay;
            }
            catch (Exception ex) when (IsBackgroundError(ex))
            {
                SetCustomBackground(null);
                Toast("背景读取失败，已恢复默认雪景。", true);
            }
        }
        Invalidate();
    }

    private void LoadLauncherWallpaper()
    {
        try
        {
            using var stream = typeof(LauncherForm).Assembly.GetManifestResourceStream("Tianji.LauncherSnowBackground");
            if (stream is null) return;
            using var source = Image.FromStream(stream);
            _wallpaper = new Bitmap(source);   // 复制后释放资源流，不占用外部壁纸文件。
        }
        catch { _wallpaper = null; }           // 资源缺失时沿用星图背景。
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        ApplyScale();
        Invalidate();
    }

    private void ApplyDebugState()
    {
        // 调试态也可能改 _authError，统一在末尾同步
        ApplyDebugStateCore();
        SyncInputState();
    }

    private void ApplyDebugStateCore()
    {
        switch (DebugState)
        {
            case "verify":
                _verified = true;
                _authError = false;
                _input.SetKey("DEMO-DEMO-DEMO-DEMO");   // 截图固定样例；占位符，不是可用卡密
                _expiry = DateTime.Now.AddDays(30);
                _days = 30;
                _device = "已绑定";
                _toast = null;                     // 已验证就显示常态副行，别再挂"验证成功"
                _toastError = false;
                break;
            case "error":
                _verified = false;
                _authError = true;
                _input.SetKey("0000-0000-0000-0000");
                _expiry = DateTime.Now.AddDays(-1);
                _days = 0;
                _device = "未绑定";
                _toast = null;                     // 副行由状态推导，不再写死
                _toastError = true;
                _authReason = "卡密已过期，请重新验证";
                break;
            case "unverified":
                _verified = false;
                _authError = false;
                _input.SetKey("");
                _expiry = DateTime.Now.AddDays(-1);
                _days = 0;
                _device = "未绑定";
                break;
            case "hover":
                _verified = true;
                _expiry = DateTime.Now.AddDays(30);
                _days = 30;
                _device = "已绑定";
                _hover = HStart;
                break;
            case "starting":
                _verified = true;
                _expiry = DateTime.Now.AddDays(30);
                _days = 30;
                _device = "已绑定";
                _starting = true;
                break;
        }
    }

    /// <summary>
    /// StartPosition=CenterScreen 定位时窗口还是初始尺寸，
    /// 随后 ApplyScale 按 DPI 放大 ClientSize，左上角不动 → 整窗往右下长出去。放大完按工作区重新居中（任务栏不算）。
    /// </summary>
    private void CenterOnWorkArea()
    {
        var wa = Screen.FromControl(this).WorkingArea;   // 和 ApplyScale 算缩放用同一块屏
        Location = new Point(wa.X + Math.Max(0, (wa.Width - Width) / 2), wa.Y + Math.Max(0, (wa.Height - Height) / 2));
    }

    private void ApplyScale()
    {
        _scale = ScaleOverride > 0 ? ScaleOverride :
            WindowFactor(DeviceDpi / 96f, Screen.FromControl(this).WorkingArea.Size, Program.Config.WindowScalePercent);
        // 固定尺寸窗口会把 ClientSize 钉死，切换 DPI 时尺寸改不动 → 先清空再设。
        MinimumSize = Size.Empty;
        MaximumSize = Size.Empty;
        ClientSize = new Size((int)Math.Round(VW * _scale), (int)Math.Round(VH * _scale));
        MinimumSize = MaximumSize = Size;
        _input.UiScale = _scale;
        _qq.UiScale = _scale;
        _captcha.UiScale = _scale;
        LayoutInput();
    }

    internal static float WindowFactor(float dpi, Size work, int percent)
    {
        float fit = Math.Min((work.Width - 48f) / VW, (work.Height - 48f) / VH);
        float baseline = Math.Max(0.72f, Math.Min(dpi, fit > 0 ? fit : 1f));
        return baseline * (percent / 100f);
    }

    /// <summary>把状态同步给输入控件（错误边框）并重绘它。</summary>
    private void SyncInputState()
    {
        _input.ErrorState = _authError;
        _input.Invalidate();
        Invalidate();
    }

    private void LayoutInput()
    {
        if (_scale <= 0) return;
        Rectangle Map(RectangleF r) => new(
            (int)Math.Round(r.X * _scale), (int)Math.Round(r.Y * _scale),
            (int)Math.Round(r.Width * _scale), (int)Math.Round(r.Height * _scale));
        _input.Bounds = Map(InputRect);      // 已隐藏，保留控件只为兼容旧逻辑
        _qq.Bounds = Map(QqRect);
        _captcha.Bounds = Map(CaptchaRect);
        _diagnostics.Bounds = Map(DiagnosticsRect);
        _diagnostics.Font = LauncherTheme.Sans(11f * _scale);
        _backgroundButton.Bounds = Map(BackgroundRect);
        _backgroundButton.Font = _diagnostics.Font;
        _officialLogin.Bounds = Map(new RectangleF(CardStart.Left, CardStart.Bottom + 10, 90, 30));
        _officialLogin.Font = _diagnostics.Font;
        _hideUserNotice.Font = _diagnostics.Font;
        int noticeWidth = _hideUserNotice.MeasureContentWidth();
        _hideUserNotice.SetBounds((int)Math.Round(CardStart.Right * _scale) - noticeWidth,
            (int)Math.Round((CardStart.Bottom + 10) * _scale), noticeWidth, (int)Math.Round(30 * _scale));
    }

    // ================= 绘制 =================

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        PaintWallpaper(g);
        DrawBrand(g);
        DrawTopBar(g);
        DrawLicenseCard(g);
        DrawStatusCard(g);
        DrawStartCard(g);
        DrawFooter(g);
        DrawFrame(g);
    }

    private void PaintWallpaper(Graphics g)
    {
        g.Clear(LauncherTheme.Night0);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.ScaleTransform(_scale, _scale);

        DrawBackground(g);
    }

    private void DrawBackground(Graphics g)
    {
        bool drawn = false;
        try
        {
            drawn = _videoWallpaper?.Draw(g, VW, VH) == true;
            if (!drawn && _customWallpaper is not null)
            {
                _customWallpaper.Draw(g, VW, VH);
                drawn = true;
            }
        }
        catch (Exception ex) when (IsBackgroundError(ex))
        {
            SetCustomBackground(null);
            Toast("背景读取失败，已恢复默认雪景。", true);
        }

        if (!drawn)
        {
            LauncherWallpaper.DrawCover(g, Backdrop(), VW, VH);
            if (_wallpaper is not null) LauncherSnow.Paint(g, VW, VH, _snowClock.Elapsed.TotalSeconds);
        }
        // 图片、GIF、视频统一从原图调暗；在画文字和卡片之前覆盖，100% 完全跳过。
        int alpha = LauncherBackgroundSettings.DimmingAlpha(_backgroundBrightness);
        if (alpha > 0)
        {
            using var shade = new SolidBrush(Color.FromArgb(alpha, Color.Black));
            g.FillRectangle(shade, 0, 0, VW, VH);
        }
    }

    /// <summary>背景层：星野 + 颗粒 + 星弧 + 紫微盘（+ 余烬）。卡片里看到的是它的模糊版。</summary>
    private Bitmap Backdrop()
    {
        if (_backdrop is not null && _backdropLit == _verified) return _backdrop;
        _backdrop?.Dispose();
        var bmp = new Bitmap(VW, VH);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            if (_wallpaper is not null)
            {
                float fit = Math.Max(VW / (float)_wallpaper.Width, VH / (float)_wallpaper.Height);
                float width = _wallpaper.Width * fit, height = _wallpaper.Height * fit;
                g.DrawImage(_wallpaper, new RectangleF((VW - width) / 2f, (VH - height) / 2f, width, height));
            }
            else
            {
                g.DrawImage(LauncherTheme.Starfield(VW, VH), new Rectangle(0, 0, VW, VH));
                // 星云与远景星球：参考图的空间层次
                LauncherTheme.Nebula(g, new PointF(760, 90), 420, 240, Color.FromArgb(0x4A, 0x35, 0x78), 58);
                LauncherTheme.Nebula(g, new PointF(220, 640), 360, 200, Color.FromArgb(0x1E, 0x3A, 0x62), 44);
                LauncherTheme.Planet(g, new PointF(1048, 650), 68);
                g.DrawImage(LauncherTheme.Grain(VW, VH), new Rectangle(0, 0, VW, VH));
                LauncherTheme.BackArc(g, new PointF(1090, 330), 430, _verified);
                LauncherTheme.Plate(g, PlateCenter, PlateRadius, _verified);
                if (_verified) LauncherTheme.Ember(g, new PointF(784, 470), 250, 120);
            }
        }
        _backdrop = bmp;
        _backdropLit = _verified;
        _backdropVersion++;
        return bmp;
    }

    private Bitmap? Frost() => !LiquidGlassTheme.Active && _customWallpaper is null && _videoWallpaper is null ? LauncherTheme.FrostLayer(Backdrop(), _backdropVersion) : null;

    private void DrawBrand(Graphics g)
    {
        LauncherTheme.Nebula(g, new PointF(PlateCenter.X, 292), 200, 104, LauncherTheme.OnBackdropAccent, 26);
        var titleFont = LauncherTheme.Serif(86f);
        const string title = "天机";
        float tw = LauncherTheme.Measure(g, title, titleFont, 12f);
        float tx = PlateCenter.X - tw / 2f + 4;

        using (var grad = new LinearGradientBrush(
                   new RectangleF(tx, 214, 1, 94),
                   LauncherTheme.OnBackdropText, LiquidGlassTheme.Active ? LauncherTheme.OnBackdropAccent : Color.FromArgb(0xA8, 0x83, 0x45), LinearGradientMode.Vertical))
            LauncherTheme.BackdropText(g, title, titleFont, grad, tx, 210, 12f);

        var sub = LauncherTheme.Serif(15f);
        const string subText = "奇门遁甲 · 紫微斗数";
        float sw = LauncherTheme.Measure(g, subText, sub, 4.4f);
        LauncherTheme.BackdropText(g, subText, sub, LauncherTheme.Alpha(LauncherTheme.OnBackdropAccent, 200),
            PlateCenter.X - sw / 2f, 328, 4.4f);

        LauncherTheme.HLine(g, PlateCenter.X - 96, 358, 192, LauncherTheme.Alpha(LauncherTheme.OnBackdropAccent, 64));

        const string line = "计数 · 对战 · 本阵点兵 · 回放";
        var body = LauncherTheme.Serif(12.5f);
        float bw = LauncherTheme.Measure(g, line, body, 2.6f);
        LauncherTheme.BackdropText(g, line, body, Color.FromArgb(0xC6, 0xC0, 0xB1), PlateCenter.X - bw / 2f, 370, 2.6f);

        var foot = LauncherTheme.Serif(10.5f);
        const string footText = "观 星 台";
        float fw = LauncherTheme.Measure(g, footText, foot, 6f);
        LauncherTheme.BackdropText(g, footText, foot, LauncherTheme.Alpha(LauncherTheme.OnBackdropAccent, 96),
            PlateCenter.X - fw / 2f, 568, 6f);
    }

    private void DrawTopBar(Graphics g)
    {
        var c = new PointF(60, 30);
        using (var p = new Pen(LauncherTheme.Alpha(LauncherTheme.OnBackdropAccent, 120), 1f))
        {
            g.DrawEllipse(p, c.X - 7, c.Y - 7, 14, 14);
            g.DrawEllipse(p, c.X - 2.6f, c.Y - 2.6f, 5.2f, 5.2f);
        }
        LauncherTheme.BackdropText(g, "TIANJI LAUNCHER", LauncherTheme.Mono(10f),
            LauncherTheme.Alpha(LauncherTheme.OnBackdropMuted, 225), 78, 23, 1.8f);
        LauncherTheme.BackdropText(g, "先行版", LauncherTheme.Sans(10f),
            LauncherTheme.Alpha(LauncherTheme.OnBackdropAccent, 170), 216, 23.5f, 1.2f);

        LauncherTheme.Glass(g, StatusPill, 12, 0, null, Frost());
        var dot = _authError ? LauncherTheme.CinnabarHi : _verified ? LauncherTheme.Jade : LauncherTheme.Alpha(LauncherTheme.Mute, 220);
        using (var b = new SolidBrush(dot))
            g.FillEllipse(b, StatusPill.X + 14, StatusPill.Y + 11.5f, 5, 5);
        var pillText = _authError ? "登记失败" : _verified ? "已登记" : "社区版";
        var pillColor = LiquidGlassTheme.Active ? (_authError ? LauncherTheme.WarningInk : _verified ? LauncherTheme.PositiveInk : LiquidGlassTheme.Muted) : _authError ? Color.FromArgb(0xE8, 0x9C, 0x86)
            : _verified ? Color.FromArgb(0xCF, 0xE8, 0xDC) : LauncherTheme.PaperMid;
        LauncherTheme.Text(g, pillText, LauncherTheme.Sans(11f), pillColor, StatusPill.X + 26, StatusPill.Y + 7, 1.2f);
        LauncherTheme.Text(g, "v" + _version, LauncherTheme.Mono(9.5f), LauncherTheme.Mute,
            StatusPill.Right - 46, StatusPill.Y + 8.5f, 0.4f);

        DrawWinButton(g, BtnMin, HMin, false);
        DrawWinButton(g, BtnClose, HClose, true);
    }

    private void DrawWinButton(Graphics g, RectangleF r, int id, bool close)
    {
        bool hov = _hover == id;
        if (hov)
        {
            using var b = new SolidBrush(close ? LauncherTheme.Cinnabar : Color.FromArgb(36, 255, 255, 255));
            using var p = LauncherTheme.Round(r, 6);
            g.FillPath(b, p);
        }
        var col = hov ? Color.White : LauncherTheme.Alpha(LauncherTheme.OnBackdropMuted, 190);
        using var pen = new Pen(col, 1.2f);
        float cx = r.X + r.Width / 2f, cy = r.Y + r.Height / 2f;
        if (close)
        {
            g.DrawLine(pen, cx - 4.5f, cy - 4.5f, cx + 4.5f, cy + 4.5f);
            g.DrawLine(pen, cx + 4.5f, cy - 4.5f, cx - 4.5f, cy + 4.5f);
        }
        else
        {
            g.DrawLine(pen, cx - 5f, cy + 1f, cx + 5f, cy + 1f);
        }
    }

    private void DrawLicenseCard(Graphics g)
    {
        var frost = Frost();
        LauncherTheme.Glass(g, CardLicense, 14, 0, _authError ? LauncherTheme.Alpha(LauncherTheme.CinnabarHi, 120) : null, frost);
        LauncherTheme.Border(g, CardLicense, LauncherTheme.Alpha(LauncherTheme.Gold, 76));
        LauncherTheme.Corners(g, RectangleF.Inflate(CardLicense, -6, -6), LauncherTheme.Alpha(LauncherTheme.Gold, 110), 14f, 0f);
        // 背景壁纸很亮时卡片太透明，先铺一层深色底再写版本信息。
        using (var path = LauncherTheme.Round(CardLicense, 14f))
        using (var fill = new SolidBrush(Color.FromArgb(172, 8, 12, 16)))
            g.FillPath(fill, path);

        using (var p = new Pen(LauncherTheme.Alpha(LauncherTheme.Gold, 150), 1.1f))
        {
            g.DrawEllipse(p, CardLicense.X + 14, CardLicense.Y + 15, 8, 8);
            g.DrawLine(p, CardLicense.X + 22, CardLicense.Y + 19, CardLicense.X + 27, CardLicense.Y + 19);
        }
        LauncherTheme.Text(g, "版 本 检 测", LauncherTheme.Sans(12.5f),
            LauncherTheme.GoldHi, CardLicense.X + 34, CardLicense.Y + 11, 2.0f);

        bool outdated = IsOutdated();
        var panel = new RectangleF(CardLicense.X + 20, CardLicense.Y + 42, CardLicense.Width - 40, CardLicense.Height - 56);
        using (var path = LauncherTheme.Round(panel, 12))
        using (var fill = new SolidBrush(Color.FromArgb(150, 6, 10, 14)))
            g.FillPath(fill, path);
        using (var pen = new Pen(LauncherTheme.Alpha(LauncherTheme.Gold, 95), 1f))
        using (var path = LauncherTheme.Round(panel, 12))
            g.DrawPath(pen, path);

        var labelFont = LauncherTheme.Sans(12f);
        var valueFont = LauncherTheme.Mono(15f);
        float rowX = panel.X + 18, valueX = panel.X + 122;
        float row1 = panel.Y + 16, row2 = row1 + 40;
        var labelColor = LauncherTheme.Alpha(LauncherTheme.Paper, 248);

        LauncherTheme.Text(g, "当前版本", labelFont, labelColor, rowX, row1, 0.8f);
        LauncherTheme.Text(g, _version, valueFont, LauncherTheme.Paper, valueX, row1 - 2, 0.4f);

        LauncherTheme.Text(g, "运行状态", labelFont, labelColor, rowX, row2, 0.8f);
        var latestRaw = string.IsNullOrWhiteSpace(_latestVersion) || _latestVersion == "0.0.0" ? "" : _latestVersion;
        var latest = "社区版";
        var latestColor = outdated ? LauncherTheme.CinnabarHi : LauncherTheme.Jade;
        LauncherTheme.Text(g, latest, valueFont, latestColor, valueX, row2 - 2, 0.4f);

        var note = outdated
            ? (string.IsNullOrWhiteSpace(_updateHint) ? "版本过旧，请到群文件下载最新版" : _updateHint)
            : "游戏资源和数据库由使用者提供";
        LauncherTheme.Text(g, note, LauncherTheme.Sans(10.5f),
            outdated ? LauncherTheme.CinnabarHi : LauncherTheme.Alpha(LauncherTheme.Jade, 255), rowX, row2 + 32, 0.4f);

        DrawNotesLink(g);
    }

    private void DrawNotesLink(Graphics g)
    {
        var hv = _hover == HNotes;
        var f = LauncherTheme.Sans(10f);
        var text = _notesLoading ? "载入中…" : "更新说明 ›";
        float w = LauncherTheme.Measure(g, text, f, 0.6f);
        LauncherTheme.Text(g, text, f,
            hv ? LauncherTheme.GoldHi : LauncherTheme.Alpha(LauncherTheme.Gold, 195),
            NotesRect.Right - w, NotesRect.Y + 3, 0.6f);
        using var pen = new Pen(LauncherTheme.Alpha(LauncherTheme.Gold, hv ? 170 : 80), 1f);
        g.DrawLine(pen, NotesRect.Right - w, NotesRect.Y + 19, NotesRect.Right, NotesRect.Y + 19);
    }

    private void NewCaptcha()
    {
        const string alphabet = "23456789ABCDEFGHJKLMNPQRSTUVWXYZ";
        var chars = new char[4];
        for (var i = 0; i < chars.Length; i++) chars[i] = alphabet[Random.Shared.Next(alphabet.Length)];
        _captchaCode = new string(chars);
        _captcha.Value = "";
        Invalidate();
    }

    /// <summary>
    /// 版本过低：弹「立即更新 / 退出」。点立即更新后由 UpdateRequiredForm 完成
    /// 拉清单→验签→下载→SHA-256→交给新 exe 的 --apply-update；本进程只在 updater 已经起来后退出。
    /// </summary>
    private void ShowUpdateRequired()
    {
        if (IsDisposed || Disposing) return;
        try
        {
            using var dlg = new UpdateRequiredForm(_version, _updateMin, _updateHint);
            UiScaling.ApplyForm(dlg, _scale);
            dlg.ShowDialog(this);
        }
        catch (Exception ex)
        {
            // 弹窗自身出问题时，至少保留原来「给下载地址」的兜底，不能让用户无路可走。
            ClientDiagnostics.RecordException(ex, "launcher_update_required", fatal: false);
            var hint = _updateHint.Length > 0 ? _updateHint : Tianji.Core.Update.AutoUpdate.FallbackManualUrl();
            try
            {
                ClientMessageBox.Show(this,
                    "天机版本过低，无法使用。\n\n当前版本：" + _version + "\n最低版本：" + _updateMin +
                    "\n\n请手动下载新版本后重新打开：\n" + hint,
                    "天机微端 · 需要更新", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            catch { }
        }

        // 两种结果都要退出：用户点了退出；或点立即更新且 updater 已启动（必须让出 exe 文件锁）。
        // 下载/校验失败时对话框会留在界面上显示手动下载地址，不会走到这里。
        Environment.Exit(0);
    }

    /// <summary>
    /// 打开启动器时检查服务端最新版：比本机新才弹，同一个版本只弹一次。
    /// 内容 = 发版时写的更新说明（几行）+ 加群反馈，不掺别的。
    /// </summary>
    private async Task ShowUpdatePromptAsync()
    {
        try
        {
            // 2026-12-04 用户要求：删掉自动更新——不检查版本、不下载、不替换；
            // 这里只保留「更新说明 / 公告」弹窗，更新包统一由群文件手动下载。
            var built = await Tianji.Core.Server.TianjiUpdatePrompt.TryBuildAsync(_version).ConfigureAwait(true);
            if (built is null || IsDisposed) return;
            using var dlg = new UpdateNotesForm(built.Value.Text, built.Value.Title);
            UiScaling.ApplyForm(dlg, _scale);
            dlg.ShowDialog(this);
        }
        catch
        {
            // 弹窗出问题不影响启动
        }
    }

    private async Task ShowNotesAsync()
    {
        if (_notesLoading) return;
        _notesLoading = true;
        Invalidate();
        try
        {
            var text = await Tianji.Core.Server.TianjiNotesClient.LoadAsync(_version).ConfigureAwait(true);
            _notesText = text;
            using var dlg = new UpdateNotesForm(text);
            UiScaling.ApplyForm(dlg, _scale);
            dlg.ShowDialog(this);
        }
        catch (Exception ex)
        {
            Toast("更新说明拉取失败：" + ex.Message, true);
        }
        finally
        {
            _notesLoading = false;
            Invalidate();
        }
    }

    private void DrawStatusCard(Graphics g)
    {
        LauncherTheme.Glass(g, CardStatus, 14, 0, null, Frost());
        LauncherTheme.Border(g, CardStatus, LauncherTheme.Alpha(LauncherTheme.Gold, 60));
        LauncherTheme.Corners(g, RectangleF.Inflate(CardStatus, -6, -6), LauncherTheme.Alpha(LauncherTheme.Gold, 88), 12f, 0f);

        var bound = _verified;   // 没授权就别摆日期，避免像假数据
        IconCalendar(g, CardStatus.X + 12, CardStatus.Y + 22);
        Stat(g, CardStatus.X + 24, CardStatus.Y + 22, "授权", "已移除", false);
        Divider(g, CardStatus.X + 165, CardStatus.Y + 22, 62);
        IconClock(g, CardStatus.X + 177, CardStatus.Y + 22);
        Stat(g, CardStatus.X + 189, CardStatus.Y + 22, "账号", "未登录", false);
        Divider(g, CardStatus.X + 318, CardStatus.Y + 22, 62);
        IconDevice(g, CardStatus.X + 330, CardStatus.Y + 22);
        Stat(g, CardStatus.X + 342, CardStatus.Y + 22, "私有服务", "未接入", false);
    }

    private void Divider(Graphics g, float x, float y, float h)
        => LauncherTheme.VLine(g, x, y + 4, h, LauncherTheme.Alpha(LauncherTheme.Gold, 40));

    private void Stat(Graphics g, float x, float y, string label, string value, bool warn)
    {
        LauncherTheme.Text(g, label, LauncherTheme.Sans(10f), LiquidGlassTheme.Active ? LiquidGlassTheme.Muted : Color.FromArgb(0xC2, 0xCB, 0xD8), x, y, 1.4f);
        LauncherTheme.Text(g, value, LauncherTheme.Mono(12.5f),
            warn ? (LiquidGlassTheme.Active ? LauncherTheme.WarningInk : Color.FromArgb(0xE2, 0x8C, 0x74)) : LauncherTheme.Paper, x, y + 20, 0.4f);
    }

    private void DrawStartCard(Graphics g)
    {
        var r = CardStart;
        bool hv = _hover == HStart;
        const bool active = true;   // 不拦授权：直接打开，QQ 进游戏后自动登记

        if (LiquidGlassTheme.Active)
            LiquidGlassTheme.Material(g, Rectangle.Round(r), hv ? LiquidGlassTheme.Selected : LiquidGlassTheme.Panel, 14);
        else
        {
            // 原朱砂卡仅在旧皮肤使用；凝光角色文字必须配同系卡面。
            var top = hv ? Color.FromArgb(0xC7, 0x4A, 0x38) : Color.FromArgb(0xB3, 0x40, 0x2F);
            var bottom = hv ? Color.FromArgb(0x7A, 0x24, 0x18) : Color.FromArgb(0x6E, 0x20, 0x18);
            using (var b = new LinearGradientBrush(r, top, bottom, LinearGradientMode.Vertical))
            using (var p = LauncherTheme.Round(r, 14))
                g.FillPath(b, p);

            // 顶部高光只占 1/3，且是渐变到透明的软过渡
            using (var sheen = new LinearGradientBrush(
                       new RectangleF(r.X, r.Y, r.Width, r.Height * 0.42f),
                       Color.FromArgb(26, 255, 236, 200), Color.FromArgb(0, 255, 236, 200),
                       LinearGradientMode.Vertical))
            using (var p = LauncherTheme.Round(new RectangleF(r.X, r.Y, r.Width, r.Height * 0.42f), 14))
                g.FillPath(sheen, p);

            LauncherTheme.Shadow(g, r, 14, 22);
            using (var pen = new Pen(LauncherTheme.Alpha(LauncherTheme.GoldHi, hv ? 190 : 120), 1f))
            using (var p = LauncherTheme.Round(RectangleF.Inflate(r, -0.5f, -0.5f), 14))
                g.DrawPath(pen, p);
            LauncherTheme.Border(g, RectangleF.Inflate(r, -8, -8), LauncherTheme.Alpha(LauncherTheme.GoldHi, 55));
            LauncherTheme.Corners(g, RectangleF.Inflate(r, -12, -12), LauncherTheme.Alpha(LauncherTheme.GoldHi, 155), 22f, 0f);
            Diamond(g, new PointF(r.X + r.Width / 2f, r.Y + 7), 4f, LauncherTheme.Alpha(LauncherTheme.GoldHi, 120));
            Diamond(g, new PointF(r.X + r.Width / 2f, r.Bottom - 7), 4f, LauncherTheme.Alpha(LauncherTheme.GoldHi, 120));
        }

        var c = new PointF(r.Right - 66, r.Y + 66);
        {
            using (var p = new Pen(LauncherTheme.Alpha(LauncherTheme.GoldHi, hv ? 200 : 170), 1f))
            {
                g.DrawEllipse(p, c.X - 30, c.Y - 30, 60, 60);
                g.DrawEllipse(p, c.X - 21, c.Y - 21, 42, 42);
            }
            for (int i = 0; i < 8; i++)
            {
                double a = (i * 45 - 90) * Math.PI / 180.0;
                float cos = (float)Math.Cos(a), sin = (float)Math.Sin(a);
                using var p = new Pen(LauncherTheme.Alpha(LauncherTheme.GoldHi, 90), 1f);
                g.DrawLine(p, c.X + cos * 30, c.Y + sin * 30, c.X + cos * 35, c.Y + sin * 35);
            }
            using (var b = new SolidBrush(LauncherTheme.GoldHi))
                g.FillPolygon(b, new[]
                {
                    new PointF(c.X, c.Y - 15), new PointF(c.X + 4.2f, c.Y), new PointF(c.X - 4.2f, c.Y),
                });
            using (var b = new SolidBrush(Color.FromArgb(120, 0, 0, 0)))
                g.FillPolygon(b, new[]
                {
                    new PointF(c.X, c.Y + 15), new PointF(c.X + 4.2f, c.Y), new PointF(c.X - 4.2f, c.Y),
                });
        }

        var title = _starting ? "启 动 中" : "启 动";
        LauncherTheme.Text(g, title, LauncherTheme.Serif(38f),
            active ? LauncherTheme.Paper : LauncherTheme.Alpha(LauncherTheme.PaperMid, 190),
            r.X + 32, r.Y + 34, 8f);

        var subText = _startupVerification is not null ? "正在核对群验证…"
            : _loadingData is not null ? (_startWhenReady ? "正在同步数据库，完成后自动进入…" : "正在同步游戏数据库…")
            : _toast ?? (_starting ? "正在打开登录窗口…"
                : _databaseStatus ?? (_verified ? "ENTER · 进入天机微端" : "启动原版界面 · 登录认证已移除"));
        var subColor = LiquidGlassTheme.Active ? (_toastError ? LauncherTheme.WarningInk : LiquidGlassTheme.Muted) : _toastError ? Color.FromArgb(0xF2, 0xB2, 0x9C)
            : active ? LauncherTheme.Alpha(LauncherTheme.GoldHi, 200) : LauncherTheme.Alpha(LauncherTheme.PaperMid, 200);
        LauncherTheme.Text(g, subText, LauncherTheme.Sans(10.5f), subColor, r.X + 35, r.Y + 98, 1.1f);
    }

    private void DrawFooter(Graphics g)
    {
        LauncherTheme.HLine(g, 42, 600, VW - 84, LauncherTheme.Alpha(LauncherTheme.OnBackdropAccent, 30));
        LauncherTheme.BackdropText(g, "T I A N J I   ·   天机微端（先行版）", LauncherTheme.Sans(10f),
            LiquidGlassTheme.Active ? LauncherTheme.OnBackdropMuted : Color.FromArgb(0xC9, 0xC3, 0xB4), 44, 612, 1.2f);

        var hint = "ENTER 启动   ·   ESC 退出";
        var hf = LauncherTheme.Sans(10f);
        float hw = LauncherTheme.Measure(g, hint, hf, 1.0f);
        LauncherTheme.BackdropText(g, hint, hf, LiquidGlassTheme.Active ? LauncherTheme.OnBackdropMuted : Color.FromArgb(0xC2, 0xCA, 0xD4), 300, 612, 1.0f);

        var right = "v" + _version + " · 先行版";
        var vf = LauncherTheme.Mono(10.5f);
        float rw = LauncherTheme.Measure(g, right, vf, 0.4f);
        LauncherTheme.BackdropText(g, right, vf, LiquidGlassTheme.Active ? LauncherTheme.OnBackdropMuted : Color.FromArgb(0xD2, 0xCC, 0xBC), CardStart.Right - rw, 610, 0.4f);
    }

    private static void IconCalendar(Graphics g, float x, float y)
    {
        using var p = new Pen(LauncherTheme.Alpha(LauncherTheme.Gold, 150), 1f);
        g.DrawRectangle(p, x, y + 1, 9, 9);
        g.DrawLine(p, x, y + 4, x + 9, y + 4);
        g.DrawLine(p, x + 3, y - 1, x + 3, y + 1);
        g.DrawLine(p, x + 6, y - 1, x + 6, y + 1);
    }

    private static void IconClock(Graphics g, float x, float y)
    {
        using var p = new Pen(LauncherTheme.Alpha(LauncherTheme.Gold, 150), 1f);
        g.DrawEllipse(p, x, y, 10, 10);
        g.DrawLine(p, x + 5, y + 2.5f, x + 5, y + 5.5f);
        g.DrawLine(p, x + 5, y + 5.5f, x + 7.5f, y + 6.5f);
    }

    private static void IconDevice(Graphics g, float x, float y)
    {
        using var p = new Pen(LauncherTheme.Alpha(LauncherTheme.Gold, 150), 1f);
        g.DrawRectangle(p, x, y, 10, 7);
        g.DrawLine(p, x + 3, y + 8, x + 7, y + 8);
        g.DrawLine(p, x + 5, y + 7, x + 5, y + 8);
    }

    private static void Diamond(Graphics g, PointF c, float r, Color color)
    {
        using var b = new SolidBrush(color);
        g.FillPolygon(b, new[]
        {
            new PointF(c.X, c.Y - r), new PointF(c.X + r, c.Y),
            new PointF(c.X, c.Y + r), new PointF(c.X - r, c.Y),
        });
    }

    /// <summary>卷轴式内框：双细线 + 四角回纹。</summary>
    private void DrawFrame(Graphics g)
    {
        var outer = new RectangleF(18, 18, VW - 36, 618);
        var inner = new RectangleF(24, 24, VW - 48, 606);
        LauncherTheme.Border(g, outer, LauncherTheme.Alpha(LauncherTheme.OnBackdropAccent, 82));
        LauncherTheme.Border(g, new RectangleF(21, 21, VW - 42, 612), LauncherTheme.Alpha(LauncherTheme.OnBackdropAccent, 38));
        LauncherTheme.Border(g, inner, LauncherTheme.Alpha(LauncherTheme.OnBackdropAccent, 30));
        LauncherTheme.Corners(g, outer, LauncherTheme.Alpha(LauncherTheme.OnBackdropAccent, 160), 30f, 0f);
        LauncherTheme.Corners(g, inner, LauncherTheme.Alpha(LauncherTheme.OnBackdropAccent, 54), 14f, 0f);
        foreach (var p in new[] { new PointF(18, 18), new PointF(VW - 18, 18), new PointF(18, 636), new PointF(VW - 18, 636) })
            Diamond(g, p, 5f, LauncherTheme.Alpha(LauncherTheme.OnBackdropText, 150));
        Diamond(g, new PointF(VW / 2f, 18), 4f, LauncherTheme.Alpha(LauncherTheme.OnBackdropAccent, 110));
        Diamond(g, new PointF(VW / 2f, 636), 4f, LauncherTheme.Alpha(LauncherTheme.OnBackdropAccent, 110));
    }

    // ================= 交互 =================

    private PointF ToVirtual(Point p) => new(p.X / _scale, p.Y / _scale);

    private int HitTest(PointF p)
    {
        if (BtnMin.Contains(p)) return HMin;
        if (BtnClose.Contains(p)) return HClose;
        if (CaptchaImgRect.Contains(p)) return HCaptcha;
        if (NotesRect.Contains(p)) return HNotes;
        if (_input.Raw.Length > 0 && RevealRect.Contains(p)) return HReveal;
        if (CardStart.Contains(p)) return HStart;
        return HNone;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var v = ToVirtual(e.Location);
        var id = HitTest(v);
        if (id != _hover)
        {
            _hover = id;
            Invalidate();
        }
        Cursor = id == HNone ? (v.Y < DragH ? Cursors.SizeAll : Cursors.Default) : Cursors.Hand;
        base.OnMouseMove(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        _hover = HNone;
        Cursor = Cursors.Default;
        Invalidate();
        base.OnMouseLeave(e);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        var v = ToVirtual(e.Location);
        var id = HitTest(v);
        if (id != HNone)
        {
            _pressed = id;
            Invalidate();
            return;
        }
        if (v.Y < DragH)
        {
            ReleaseCapture();
            SendMessage(Handle, WM_NCLBUTTONDOWN, HTCAPTION, IntPtr.Zero);
        }
        base.OnMouseDown(e);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        var v = ToVirtual(e.Location);
        var id = HitTest(v);
        if (_pressed != HNone && _pressed == id && id != HStart) DoClick(id);
        else if (_pressed == HStart && id == HStart) DoClick(id);
        _pressed = HNone;
        Invalidate();
        base.OnMouseUp(e);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (UiScaling.IsWindowScaleReset(e.KeyData))
        {
            if (Program.Config.WindowScalePercent != 100)
            {
                Program.Config.WindowScalePercent = 100;
                ApplyScale();
                CenterOnWorkArea();
                Program.Config.Save();
            }
            e.SuppressKeyPress = true;
            return;
        }
        if (e.KeyData == (Keys.Control | Keys.D))
        {
            _diagnostics.PerformClick();
            e.Handled = true;
            e.SuppressKeyPress = true;
            return;
        }
        if (e.KeyCode == Keys.Escape)
        {
            Close();
            e.Handled = true;
            return;
        }
        if (e.KeyCode == Keys.Enter)
        {
            StartGame();
            e.Handled = true;
            e.SuppressKeyPress = true;
            return;
        }
        base.OnKeyDown(e);
    }

    private void DoClick(int id)
    {
        switch (id)
        {
            case HMin: WindowState = FormWindowState.Minimized; break;
            case HMax: Toast("启动器为固定尺寸 1080×680"); break;
            case HClose: Close(); break;
            case HVerify: BeginVerify(); break;
            case HReveal:
                _revealKey = !_revealKey;
                _input.Masked = !_revealKey;
                SyncInputState();
                break;
            case HStart: StartGame(); break;
            case HCaptcha: NewCaptcha(); break;
            case HNotes: _ = ShowNotesAsync(); break;
        }
    }


    /// <summary>
    /// 不再扫码：启动器从缓存/游戏登录里识别 QQ，识别到就自动开 30 天试玩。
    /// 没识别到也允许直接启动，进游戏后 TianjiPresence 会在 QQ 出现时补登记。
    /// </summary>
    private void BeginAutoRegister()
    { Toast("社区版已移除私有授权服务。"); }

    /// <summary>把服务端授权结果套到界面（扫码/试玩共用）。</summary>
    private void ApplyServerResult(ServerLicenseResult result)
    {
        if (result.State is not { } state)
        {
            _verified = false;
            _authError = true;
            _authReason = ReasonText(result.Reason, result.Message);
            Toast(_authReason, true);
            SyncInputState();
            return;
        }
        _verified = true;
        _authError = false;
        _expiry = state.LicenseExpiresAt.LocalDateTime;
        _days = Math.Max(1, (int)Math.Ceiling((_expiry - DateTime.Now).TotalDays));
        _device = "QQ " + (TianjiIdentity.Qq ?? "") + "（试玩）";
        _input.SetKey("");
        Toast($"授权成功，{_days} 天内可用（QQ {TianjiIdentity.Qq}）");
        var ns = TianjiServerLicense.TakeNewNotices();
        if (ns.Count > 0) OnServerNotices(ns);
        SyncInputState();
        Invalidate();
    }

    private void BeginVerify()
    { Toast("社区版已移除私有授权服务。"); }

    private void VerifyTick()
    { Toast("社区版已移除私有授权服务。"); }

    /// <summary>
    /// 服务端激活。成功时把 token 里的到期时间套回本地 TianjiLicense，
    /// UI 只认 Key/Expires/IsValid/Device，所以别处不用改。
    /// </summary>
    private Task VerifyWithServerAsync()
    { Toast("社区版已移除私有授权服务。"); return Task.CompletedTask; }

    /// <summary>服务端通知（更新/维护/公告）：后台心跳线程回调，切回 UI 线程再提示。</summary>
    private void OnServerNotices(IReadOnlyList<ServerNotice> notices)
    {
        if (IsDisposed || !IsHandleCreated) return;
        if (InvokeRequired)
        {
            BeginInvoke(new Action(() => OnServerNotices(notices)));
            return;
        }

        var notice = notices.FirstOrDefault();
        if (notice is null) return;
        var prefix = notice.Severity == "critical" ? "【重要】" : notice.Mandatory ? "【必读】" : "";
        Toast(prefix + notice.Title, notice.Severity != "info");
    }

    private static string ReasonText(string reason, string message) => reason switch
    {
        "KEY_NOT_FOUND" => "卡密不存在",
        "KEY_REVOKED" => "卡密已吊销",
        "KEY_EXPIRED" => "卡密已过期",
        "DEVICE_MISMATCH" => "该卡密已绑定其它设备",
        "INVALID_KEY_FORMAT" => "卡密格式应为 16 位字母或数字",
        "ACTIVATION_LIMIT" => "该卡密激活次数已用完",
        "TOKEN_EPOCH_STALE" => "授权已变更，请重新激活",
        "OFFLINE" => "服务端不可达，请检查网络",
        "BLACKLISTED" => "该 QQ 已被禁用",
        "CLIENT_TOO_OLD" => "请更新客户端后再登录",
        _ => string.IsNullOrWhiteSpace(message) ? "卡密无效，请核对后重试" : message,
    };

    private Task ManageGroupBindingAsync()
    { Toast("社区版已移除私有授权服务。"); return Task.CompletedTask; }

    private void StartGame()
    {
        if (DebugState is not null) return;
        if (_startupVerification is not null || _loadingData is not null)
        {
            _startWhenReady = true;
            Invalidate();
            return;
        }
        // 2026-11-23 用户要求：版本过低时不能进游戏。
        // 启动器构造时判过一次，这里再判一次，防止「弹窗还没出来就点了启动」或策略在构造后才生效。
        if (BlockedByUpdate()) { ShowUpdateRequired(); return; }
        if (_starting) return;
        bool confirmed = false;
        _starting = true;
        try
        {
            confirmed = LauncherUserNotice.ConfirmStart(this);
        }
        finally
        {
            _starting = confirmed;
            _hideUserNotice.Checked = LauncherUserNotice.Hidden;
        }
        if (!confirmed) return;
        _backgroundButton.Enabled = false;
        UpdateBackgroundPlayback();
        Refresh();
        Launch();
    }

    /// <summary>
    /// 版本低于服务端策略时拦截：关掉更新提示窗也不能进入游戏（退出后重开仍会被拦）。
    /// 服务端不可达且本地没有强制策略时不拦，避免网络故障把所有人锁死。
    /// </summary>
    /// <summary>服务端授权状态异步到达后刷新「最新版本」，拿到就停表。</summary>
    private void RefreshLatestVersion()
    {
        if (IsDisposed || Disposing) { _versionPoll.Stop(); return; }
        var latest = TianjiServerLicense.MinClientVersion ?? TianjiServerLicense.Load()?.MinClientVersion;
        if (string.IsNullOrWhiteSpace(latest) || latest == "0.0.0") return;
        _versionPoll.Stop();
        _latestVersion = latest;
        if (Version.TryParse(latest, out var lv) && Version.TryParse(_version, out var cv) && lv < cv)
            _latestVersion = _version;
        _updateMin = latest;
        _updateHint = TianjiServerLicense.DownloadHint ?? TianjiServerLicense.Load()?.DownloadHint ?? _updateHint;
        if (IsOutdated()) _updateRequired = true;
        Invalidate();
    }

    private bool IsOutdated()
    {
        if (string.IsNullOrWhiteSpace(_latestVersion)) return false;
        return Version.TryParse(_version, out var current) &&
               Version.TryParse(_latestVersion, out var latest) &&
               current < latest;
    }

    private bool BlockedByUpdate()
    {
        if (!TianjiServerLicense.Enabled || TianjiServerLicense.IsClientSupported(_version)) return false;
        _updateRequired = true;
        _updateMin = TianjiServerLicense.MinClientVersion
                     ?? TianjiServerLicense.Load()?.MinClientVersion ?? _updateMin;
        _updateHint = TianjiServerLicense.DownloadHint
                      ?? TianjiServerLicense.Load()?.DownloadHint ?? _updateHint;
        var latest = TianjiServerLicense.MinClientVersion ?? TianjiServerLicense.Load()?.MinClientVersion;
        if (!string.IsNullOrWhiteSpace(latest) && latest != "0.0.0") _latestVersion = latest;
        return true;
    }

    private void Launch()
    {
        
        if (BlockedByUpdate())
        {
            _starting = false;
            _backgroundButton.Enabled = true;
            UpdateBackgroundPlayback();
            ShowUpdateRequired();
            return;
        }
        try
        {
            Program.QuitOnGameClose = true;   // 关游戏窗 = 退出程序，不回启动器
            Program.GameSessionActive = true;  // 进游戏后禁止启动器静默自更新（会打断天梯）
            var game = GameForm.ForLogin();
            game.Show();
            Close();                          // 启动器彻底关掉：任务栏只留主窗一个按钮
        }
        catch (Exception ex)
        {
            ClientDiagnostics.RecordException(ex, "launcher_launch", fatal: false);
            Program.QuitOnGameClose = false;
            Program.GameSessionActive = false;
            _starting = false;
            _backgroundButton.Enabled = true;
            Show();
            UpdateBackgroundPlayback();
            RefreshVideoBackground();
            Toast("启动失败：" + ex.Message, true);
        }
    }

    private void Toast(string message, bool error = false)
    {
        if (message.Length > 40) message = message[..40] + "…";
        _toast = message;
        _toastError = error;
        _toastTimer.Stop();
        _toastTimer.Start();
        Invalidate();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            TianjiPresence.NoticesReceived -= OnServerNotices;
            _backgroundTimer.Stop();
            if (!_wallpaperImport.IsCancellationRequested) _wallpaperImport.Cancel();
            _wallpaperImport.Dispose();
            _backgroundTimer.Dispose();
            _backgroundMenu.Dispose();
            _snowClock.Stop();
            SetVideoWallpaper(null);
            _customWallpaper?.Dispose();
            _wallpaper?.Dispose();
            _backdrop?.Dispose();
            _toastTimer.Dispose();
            _verifyTimer.Dispose();
            _input.Dispose();
        }
        base.Dispose(disposing);
    }
}




















































