using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using Tianji.Core.Behavior;

namespace Tianji.UI;

public sealed partial class GameForm
{
    /// <summary>外观助手·托盘图标：双击还原主窗，右键 显示 / 退出。</summary>
    private void SetTrayIcon(bool on)
    {
        if (!on)
        {
            if (_inTray) RestoreFromTray();   // 藏在托盘里时关掉托盘：先把窗口放出来，免得找不回
            if (_trayIcon is not null) { _trayIcon.Visible = false; _trayIcon.Dispose(); _trayIcon = null; }
            return;
        }
        if (_trayIcon is not null) { _trayIcon.Visible = true; return; }
        var menu = new ThemedContextMenuStrip();
        menu.Items.Add("显示天机", null, (_, _) => RestoreFromTray());
        menu.Items.Add("退出", null, (_, _) => Close());
        _trayIcon = new NotifyIcon
        {
            Icon = Icon ?? SystemIcons.Application,
            Text = "天机微端",
            ContextMenuStrip = menu,
            Visible = true,
        };
        _trayIcon.DoubleClick += (_, _) => RestoreFromTray();
    }

    private bool _inTray;
    private bool _restoringFloating;

    /// <summary>恢复路径可能被Resize/VisibleChanged重入；不能对已显示或被模态窗口禁用的浮窗重复Show(owner)。</summary>
    private void RestoreFloatingWindow()
    {
        if (_restoringFloating || !FloatWanted || !Visible || !Enabled || IsDisposed || Disposing ||
            WindowState == FormWindowState.Minimized ||
            _floating is not { IsDisposed: false, Disposing: false, Enabled: true, TopLevel: true, Modal: false } lineup) return;
        _restoringFloating = true;
        try
        {
            if (!lineup.Visible) lineup.Show(this);
            lineup.Reattach();
        }
        finally { _restoringFloating = false; }
    }

    private void HideSideWindowsForMinimize()
    {
        _broadcastWasVisible = _broadcastForm is { Visible: true };
        _broadcastForm?.Hide();
        _floating?.Hide();
    }

    /// <summary>
    /// 托盘图标开着时点最小化：整窗（连同本阵点兵 / 战斗播报）藏进托盘，任务栏不留按钮，
    /// 弹系统通知「已为您最小化为托盘图标咯~」。双击托盘图标 / 右键「显示天机」还原。
    /// </summary>
    private void MinimizeToTray()
    {
        HideSideWindowsForMinimize();
        Hide();
        _inTray = true;
        try { _trayIcon?.ShowBalloonTip(2500, "天机微端", "已为您最小化为托盘图标咯~", ToolTipIcon.Info); } catch { }
    }

    private void RestoreFromTray()
    {
        if (!Visible) Show();
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Activate();
        if (!_inTray) return;
        _inTray = false;
        if (FloatWanted)
        {
            RestoreFloatingWindow();
        }
        if (_broadcastWasVisible) _broadcastForm?.Show();
    }

    /// <summary>窗口贴边：离屏幕工作区边缘 12px 内自动吸附。</summary>
    private void ApplySnap()
    {
        if (_runtime is null || !Program.Config.WindowSnap) return;
        if (WindowState != FormWindowState.Normal) return;
        var snap = _runtime.SnapTo(Bounds);
        if (!snap.Snapped) return;
        Location = snap.Location;
        SetStatus(SnapPolicy.Describe(snap.Edges));
    }

    /// <summary>快捷隐藏（Ctrl+Alt+H）：整窗藏起来，再按一次回来。</summary>
    private void ToggleQuickHide()
    {
        if (Visible)
        {
            _floating?.Hide();
            Hide();
            return;
        }
        Show();
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Activate();
        if (FloatWanted && _floating is not null)
        {
            RestoreFloatingWindow();
        }
        SetStatus("已恢复窗口");
    }

    /// <summary>以鼠标点击的任务栏图标为中心，算一个 160×100 的小块。</summary>
    private static Rectangle SmallRectAt(Point p)
    {
        var screen = Screen.FromPoint(p).WorkingArea;
        const int w = 160, h = 100;
        int x = Math.Max(screen.Left, Math.Min(p.X - w / 2, screen.Right - w));
        int y = Math.Max(screen.Top, Math.Min(p.Y - h / 2, screen.Bottom - h));
        return new Rectangle(x, y, w, h);
    }

    /// <summary>最小化：截图 → 真窗移出屏幕 → 浮层从原尺寸缩向任务栏图标。</summary>
    private void BeginMinimizeTransition()
    {
        if (_animating || WindowState != FormWindowState.Normal) return;
        if (Program.Config.TrayIcon && _trayIcon is not null) { MinimizeToTray(); return; }
        _animRestore = Bounds;
        _animBitmap?.Dispose();
        _animBitmap = CaptureWindow();
        if (_animBitmap is null)
        {
            _floating?.Hide();
            WindowState = FormWindowState.Minimized;
            return;
        }

        HideSideWindowsForMinimize();
        LayoutSideWindows();

        _animSmall = _taskbarPoint.IsEmpty
            ? new Rectangle(Screen.FromControl(this).WorkingArea.Left + 460, Screen.FromControl(this).WorkingArea.Bottom - 130, 160, 100)
            : SmallRectAt(_taskbarPoint);
        _animFrom = Bounds;
        _animTo = _animSmall;
        _animMinimizing = true;
        ShowAnimOverlay();
        _animating = true;
        Location = new Point(-32000, -32000);
        _animClock.Restart();
        _animTimer.Start();
    }

    /// <summary>还原：浮层从任务栏图标长回原尺寸，再换回真窗。</summary>
    private void BeginRestoreTransition()
    {
        if (_animating || WindowState != FormWindowState.Minimized) return;
        if (_animBitmap is null)
        {
            WindowState = FormWindowState.Normal;
            Activate();
            return;
        }

        _animSmall = _taskbarPoint.IsEmpty ? _animSmall : SmallRectAt(_taskbarPoint);
        _animFrom = _animSmall;
        _animTo = _animRestore;
        _animMinimizing = false;
        ShowAnimOverlay();
        _animating = true;
        Bounds = new Rectangle(-32000, -32000, _animRestore.Width, _animRestore.Height);
        WindowState = FormWindowState.Normal;
        _animClock.Restart();
        _animTimer.Start();
    }

    private void ShowAnimOverlay()
    {
        if (_animBitmap is null) return;
        _animOverlay?.Close();
        _animOverlay?.Dispose();
        _animOverlay = new AnimOverlay(_animBitmap, _animFrom)
        {
            Opacity = _animMinimizing ? 1.0 : 0.85
        };
        _animOverlay.Show();
    }

    private void AnimTick()
    {
        if (!_animating) return;
        double t = Math.Min(1.0, _animClock.Elapsed.TotalMilliseconds / AnimMs);
        double e = t * t * (3 - 2 * t);          // smoothstep：起手就有位移，不会先愣一下
        if (_animOverlay is not null)
        {
            _animOverlay.Bounds = new Rectangle(
                Lerp(_animFrom.X, _animTo.X, e),
                Lerp(_animFrom.Y, _animTo.Y, e),
                Lerp(_animFrom.Width, _animTo.Width, e),
                Lerp(_animFrom.Height, _animTo.Height, e));
            _animOverlay.Opacity = _animMinimizing ? 1 - 0.15 * e : 0.85 + 0.15 * e;
        }
        if (t >= 1) FinishAnim();
    }

    private void FinishAnim()
    {
        _animTimer.Stop();
        _animating = false;
        var overlay = _animOverlay;
        _animOverlay = null;
        try { overlay?.Close(); } catch { }
        overlay?.Dispose();

        if (_animMinimizing)
        {
            WindowState = FormWindowState.Minimized;
            Bounds = _animRestore;
        }
        else
        {
            Bounds = _animRestore;
            Activate();
            if (FloatWanted)
            {
                _floating?.Show();
                _floating?.Reattach();
            }
            if (_broadcastWasVisible) _broadcastForm?.Show();
            _animBitmap?.Dispose();
            _animBitmap = null;
        }
    }

    private Bitmap? CaptureWindow()
    {
        try
        {
            var b = Bounds;
            if (b.Width <= 0 || b.Height <= 0) return null;
            // 用 24bpp（无 alpha）：CopyFromScreen 到 32bpp 时 alpha=0，
            // 叠到分层窗上会整块透明，背景字会透出来。
            var bmp = new Bitmap(b.Width, b.Height, PixelFormat.Format24bppRgb);
            using var g = Graphics.FromImage(bmp);
            g.CopyFromScreen(b.Location, Point.Empty, b.Size, CopyPixelOperation.SourceCopy);
            return bmp;
        }
        catch { return null; }
    }

    private static int Lerp(int a, int b, double t) => (int)Math.Round(a + (b - a) * t);

    /// <summary>动画浮层：只有一张截图，缩放不触发任何布局。</summary>
    private sealed class AnimOverlay : Form, IClientGameSurface
    {
        private readonly Bitmap _bmp;

        public AnimOverlay(Bitmap bmp, Rectangle bounds)
        {
            _bmp = bmp;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
                StartPosition = FormStartPosition.Manual;
            Bounds = bounds;
            BackColor = Color.Black;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
                     | ControlStyles.OptimizedDoubleBuffer, true);
        }

        protected override bool ShowWithoutActivation => true;

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.InterpolationMode = InterpolationMode.HighQualityBilinear;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.DrawImage(_bmp, ClientRectangle);
        }
    }
}
