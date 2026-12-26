using System.Drawing;
using System.Windows.Forms;

namespace Tianji.UI;

/// <summary>
/// 平行视界—— 主窗只留标题栏 + 工具栏 + 游戏画面，
/// 下面的标签栏 / 计数区 / 各助手页 / 状态栏拆成一个独立的「拓展功能」窗口，贴在主窗正下方跟着走。
/// 好处：主窗只剩游戏画面（录屏、插帧软件只抓游戏），下面的功能区可以单独挪开。
///
/// 做法和「折叠顶栏」一样不动任何布局坐标：拓展窗里放第二块整幅画布 _extSurface（959×765 设计像素，
/// 上移 589 只露出下半截），用同一个 PaintChrome / 鼠标钩子；下半截的子控件（各助手页）原坐标搬过去。
/// 主画布 _chrome 每次重画都同步通知 _extSurface（Invalidated 事件），所以原来所有 Invalidate 调用都不用改。
/// </summary>
public sealed partial class GameForm
{
    private const int SplitY = 589;               // TjLayout.TabBar.Y：标签栏起往下都归拓展窗
    private Form? _ext;
    private Panel? _extHost;
    private ChromeSurface? _extSurface;
    private bool _parallel;

    /// <summary>平行视界开着时主窗少掉的设计像素高度。</summary>
    private int ParallelCut => _parallel ? TjLayout.WinH + BadgeExtraHeight - SplitY : 0;

    /// <summary>下半截（标签栏 / 各助手页）的宿主：平行视界开着是拓展窗画布，否则主画布。</summary>
    private Control BottomHost => _parallel && _extSurface is not null ? _extSurface : _chrome;

    /// <summary>按逻辑 Y 选画布（提示框定位用）。</summary>
    private Control SurfaceAt(int logicalY) => logicalY >= SplitY
        ? NingguangEnabled && WatcherPageVisible && _ningCounterSurface is { Visible: true } counter ? counter : BottomHost
        : _chrome;

    /// <summary>构造里调一次：挂事件，窗口显示出来后按配置打开。</summary>
    private void InitParallel()
    {
        if (_chromeOnly) return;
        _chrome.Invalidated += (_, e) =>
        {
            if (_parallel && _extSurface is { IsDisposed: false } s) s.Invalidate(e.InvalidRect);
        };
        Shown += (_, _) => ApplyParallel();
        Move += (_, _) => PlaceExt();
        VisibleChanged += (_, _) =>
        {
            if (_parallel && _ext is { IsDisposed: false } x) x.Visible = Visible;   // 托盘 / 快捷隐藏：一起藏
        };
    }

    /// <summary>设置变了（基础设置「平行视界」）：按配置开 / 关。</summary>
    private void ApplyParallel()
    {
        if (_chromeOnly || SnapshotMode) return;
        bool want = Program.Config.ParallelView;
        if (want != _parallel) SetParallel(want);
    }

    private void SetParallel(bool on)
    {
        ResetChromePointer();
        bool wasNingguang = NingguangEnabled;
        if (on)
        {
            if (wasNingguang) SuspendNingguangWorkspace();
            EnsureExt();
            _parallel = true;
            foreach (Control c in _chrome.Controls.Cast<Control>().ToList())
            {
                if (ReferenceEquals(c, _flash) || ReferenceEquals(c, _sceneEdit) || ReferenceEquals(c, _theaterCurtain)
                    || ReferenceEquals(c, _failPanel) || ReferenceEquals(c, _toast)) continue;
                if (c.Top < (int)Math.Round(SplitY * _ui) - 2) continue;
                _chrome.Controls.Remove(c);
                _extSurface!.Controls.Add(c);
            }
        }
        else
        {
            _parallel = false;
            if (_extSurface is not null)
                foreach (Control c in _extSurface.Controls.Cast<Control>().ToList())
                {
                    _extSurface.Controls.Remove(c);
                    _chrome.Controls.Add(c);
                }
        }

        ApplyToolbarFold();          // 主窗高度（FoldDesign / ParallelCut）
        PlaceSceneEditor();          // 紧凑界面的场景号框在底栏：跟着去拓展窗
        if (!on) SyncNingguangSkin();
        // 当前页重新置顶（搬家会打乱 Z 序）
        if (_activeTab >= 0 && _activeTab < _tabs.Length) SwitchTab(_activeTab);
        if (_compactUi) ShowCompactPage(_compactPage.Length > 0 ? _compactPage : "对战细节");
        if (on && wasNingguang)
        {
            BindFloating();
            if (Program.Config.IsBroadcastExpanded) OpenBroadcast();
        }

        if (_ext is not null)
        {
            if (on)
            {
                PlaceExt();
                if (!_ext.Visible) _ext.Show(this);
                TjTheme.DarkControls(_extSurface!);
                AppearanceTheme.ApplyTitleBar(_ext, TjTheme.Dark);
            }
            else _ext.Hide();
        }
        _chrome.Invalidate();
        _extSurface?.Invalidate();
        SetStatus(on ? "平行视界：已开启（下方功能区拆成「拓展功能」窗口；关掉它或取消勾选就合回来）"
                     : "平行视界：已关闭");
    }

    // 剪口与画布先各自对齐物理像素。直接对差值取整会在两行标记时差一个像素。
    private static (Rectangle Canvas, Size Client) ParallelGeometry(float scale, int extraHeight)
    {
        var canvas = new Rectangle(0, -(int)Math.Round(SplitY * scale),
            (int)Math.Round(TjLayout.WinW * scale), (int)Math.Round((TjLayout.WinH + extraHeight) * scale));
        return (canvas, new Size(canvas.Width, canvas.Bottom));
    }

    private void ResizeParallelSurface()
    {
        if (!_parallel || _ext is not { IsDisposed: false } || _extHost is null || _extSurface is null) return;
        var (canvas, client) = ParallelGeometry(_ui, BadgeExtraHeight);
        _extSurface.Scale = _ui;
        _extSurface.Bounds = canvas;
        _extHost.Size = client;
        _ext.ClientSize = client;
        PlaceExt();
    }

    private void EnsureExt()
    {
        if (_ext is { IsDisposed: false }) return;
        var (canvas, client) = ParallelGeometry(_ui, BadgeExtraHeight);
        _ext = new ClientSurfaceForm
        {
            Text = "拓展功能 - 天机微端",
            FormBorderStyle = FormBorderStyle.FixedSingle,
            MaximizeBox = false,
            MinimizeBox = false,
            ShowInTaskbar = false,
            StartPosition = FormStartPosition.Manual,
            AutoScaleMode = AutoScaleMode.None,
            BackColor = TjTheme.Bg,
            ClientSize = client,
            Icon = Icon,
            KeyPreview = true,
        };
        _ext.KeyDown += WindowScaleKeyDown;
        _extHost = new Panel { Bounds = new Rectangle(Point.Empty, client), BackColor = TjTheme.Bg };
        _extSurface = new ChromeSurface
        {
            Bounds = canvas,
            Scale = _ui,
            PaintHook = PaintChrome,
            HoverHook = ChromeHover,
            DownHook = ChromeDown,
            UpHook = ChromeUp,
            LeaveHook = ChromeLeave,
        };
        _extSurface.MouseCaptureChanged += ChromeCaptureChanged;
        _extHost.Controls.Add(_extSurface);
        _ext.Controls.Add(_extHost);
        // 点拓展窗的 ×：= 关掉平行视界（合回主窗），不是销毁
        _ext.FormClosing += (_, e) =>
        {
            if (e.CloseReason != CloseReason.UserClosing) return;
            e.Cancel = true;
            Program.Config.ParallelView = false;
            try { Program.Config.Save(); } catch { }
            _basicSettings.SyncParallel(false);
            SetParallel(false);
        };
    }

    /// <summary>拓展窗贴在主窗正下方、左边对齐（主窗挪 → 跟着挪）。</summary>
    private void PlaceExt()
    {
        if (!_parallel || _ext is not { IsDisposed: false } x) return;
        if (WindowState == FormWindowState.Minimized || Left <= -10000) return;
        x.Location = new Point(Left, Bottom);
    }
}
