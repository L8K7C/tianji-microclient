using System.Drawing;
using Tianji.Core.Behavior;
using Tianji.Core.Combat;

namespace Tianji.UI;

public sealed partial class GameForm
{
    private const int LiveToggleWidth = 84;
    private const int LiveSidebarWidth = BattleReportLayout.DefaultWidth;
    private const int LiveBroadcastMinHeight = 160;
    private const int LiveGripSize = 6;
    private TjButton? _liveToggle;
    private Panel? _liveSidebar;
    private Panel? _liveLineupHost;
    private Control? _liveWidthGrip, _liveHeightGrip;
    private BroadcastForm? _liveBroadcast;
    private FloatingWatcher? _liveLineup;
    private bool _restoreBroadcastAfterLive;
    private string _titleBeforeLive = "";
    private float _liveReportWidth = LiveSidebarWidth;
    private float _liveReportHeight = -1;
    private int _liveDragKind;
    private long _liveDragLastTick;
    private Point _liveDragPointer;
    private Size _liveDragSize;
    private Rectangle _liveWorkArea;
    private bool _liveScreenRelayout;

    private bool LiveMode => _liveSidebar is not null;
    private float LiveScale => UiScaling.ControlScale(_ui);
    private int LiveGapPixels => Math.Max(1, (int)Math.Round(2 * _ui));
    private int LiveGripPixels => Math.Max(4, (int)Math.Round(LiveGripSize * LiveScale));
    private Rectangle LiveToggleRect => new(TitleMinRectDraw.Left - LiveToggleWidth - 6, 4, LiveToggleWidth, 22);

    private void InitLiveMode()
    {
        _liveToggle = new TjButton { Text = "直播模式", Font = UiFont.Pt("Microsoft YaHei UI", 8.5f * _ui) };
        _liveToggle.Click += (_, _) => SetLiveMode(!LiveMode);
        Controls.Add(_liveToggle);
        PlaceLiveModeButton();
        Move += (_, _) =>
        {
            if (!LiveMode || _liveScreenRelayout) return;
            var area = Screen.FromControl(this).WorkingArea;
            if (area == _liveWorkArea) return;
            _liveWorkArea = area;
            _liveScreenRelayout = true;
            try { ApplyToolbarFold(); }
            finally { _liveScreenRelayout = false; }
        };
    }

    private void PlaceLiveModeButton()
    {
        if (_liveToggle is not null) _liveToggle.Bounds = S(LiveToggleRect);
    }

    private void SetLiveMode(bool enabled)
    {
        if (enabled == LiveMode) return;
        if (enabled)
        {
            int available = Screen.FromControl(this).WorkingArea.Width - S(new Rectangle(0, 0, TjLayout.WinW, 0)).Width - LiveGapPixels;
            if (available < (int)Math.Round(BattleReportLayout.MinimumWidth * LiveScale) + LiveGripPixels)
            {
                SetStatus("直播模式：当前屏幕宽度不足以并排显示游戏和直播侧栏。");
                return;
            }

            _restoreBroadcastAfterLive = _broadcastForm?.Visible ?? Program.Config.IsBroadcastExpanded;
            _titleBeforeLive = Text;
            _liveSidebar = new ClientGlassPanel { BackColor = TjTheme.Pane };
            _liveLineupHost = new ClientGlassPanel { AutoScroll = true, BackColor = TjTheme.Pane };
            _liveBroadcast = CreateBattleBroadcast(embedded: true);
            _liveLineup = new FloatingWatcher(embedded: true) { Margin = Padding.Empty };
            _liveWidthGrip = CreateLiveResizeGrip(width: true);
            _liveHeightGrip = CreateLiveResizeGrip(width: false);
            _liveSidebar.Controls.Add(_liveBroadcast);
            _liveSidebar.Controls.Add(_liveLineupHost);
            _liveLineupHost.Controls.Add(_liveLineup);
            _liveSidebar.Controls.Add(_liveWidthGrip);
            _liveSidebar.Controls.Add(_liveHeightGrip);
            Controls.Add(_liveSidebar);
            _broadcastForm?.Hide();
            _floating?.Hide();
            _liveBroadcast.Show();
            _liveLineup.Show();
            BindLineup(_liveLineup);
            _battleAssist.SetLiveViewActive(true);
            Text = "天机微端 · 直播模式";
            TjTheme.DarkControls(_liveSidebar);
            _liveBroadcast.RefreshAppearance();
            UpdateDelayStatus();
        }
        else
        {
            _liveDragKind = 0;
            _liveSidebar?.Dispose();
            _liveSidebar = null;
            _liveLineupHost = null;
            _liveWidthGrip = _liveHeightGrip = null;
            _liveBroadcast = null;
            _liveLineup = null;
            _battleAssist.SetLiveViewActive(false);
            Text = _titleBeforeLive;
        }

        if (_liveToggle is not null) _liveToggle.Text = enabled ? "退出直播" : "直播模式";
        ApplyToolbarFold();
        if (enabled)
        {
            var area = Screen.FromControl(this).WorkingArea;
            Location = new Point(
                Math.Clamp(Left, area.Left, Math.Max(area.Left, area.Right - Width)),
                Math.Clamp(Top, area.Top, Math.Max(area.Top, area.Bottom - Height)));
            SetStatus("直播模式已开启，直播或共享时选择「天机微端 · 直播模式」窗口。");
        }
        else
        {
            BindFloating();
            if (_restoreBroadcastAfterLive) OpenBroadcast();
            SetStatus("直播模式已关闭。");
        }

        if (!_chromeOnly && !SnapshotMode && Program.Config.LiveModeEnabled != enabled)
        {
            Program.Config.LiveModeEnabled = enabled;
            Program.Config.Save();
        }
    }

    private Control CreateLiveResizeGrip(bool width)
    {
        var grip = new ClientGlassPanel { BackColor = TjTheme.Pane, Cursor = width ? Cursors.SizeWE : Cursors.SizeNS };
        int kind = width ? 1 : 2;
        grip.Paint += (_, e) =>
        {
            using var pen = new Pen(TjTheme.AL(TjTheme.ToolbarLine));
            if (width) e.Graphics.DrawLine(pen, grip.Width / 2, 0, grip.Width / 2, grip.Height);
            else e.Graphics.DrawLine(pen, 0, grip.Height / 2, grip.Width, grip.Height / 2);
        };
        grip.MouseDown += (_, e) =>
        {
            if (e.Button != MouseButtons.Left || _liveBroadcast is null) return;
            _liveDragKind = kind;
            _liveDragPointer = Cursor.Position;
            _liveDragSize = _liveBroadcast.Size;
            grip.Capture = true;
        };
        grip.MouseMove += (_, _) =>
        {
            if (!grip.Capture || _liveDragKind != kind || _liveBroadcast is null) return;
            var pointer = Cursor.Position;
            float scale = LiveScale;
            if (width)
            {
                int gameWidth = (int)Math.Round(TjLayout.WinW * _ui);
                int max = Math.Max(_liveBroadcast.MinimumSize.Width,
                    Screen.FromControl(this).WorkingArea.Width - gameWidth - LiveGapPixels - LiveGripPixels);
                int wanted = Math.Clamp(_liveDragSize.Width + pointer.X - _liveDragPointer.X,
                    _liveBroadcast.MinimumSize.Width, max);
                if (wanted == _liveBroadcast.Width) return;
                _liveReportWidth = wanted / scale;
            }
            else
            {
                int wanted = BattleReportLayout.ReportHeight(_liveDragSize.Height + pointer.Y - _liveDragPointer.Y,
                    _liveSidebar?.Height ?? 0, _liveBroadcast.MinimumSize.Height,
                    (int)Math.Round(96 * scale), LiveGripPixels);
                if (wanted == _liveBroadcast.Height) return;
                _liveReportHeight = wanted / scale;
            }
            // 2026-11-18 用户反馈拖动卡顿：这里原来每个鼠标事件都整窗重排。
            // 现在按 30ms 节流，并且位移不到 2px 直接跳过。
            long now = Environment.TickCount64;
            if (now - _liveDragLastTick < 30) return;
            _liveDragLastTick = now;
            ApplyToolbarFold();
            if (width)
            {
                var area = Screen.FromControl(this).WorkingArea;
                Left = Math.Clamp(Left, area.Left, Math.Max(area.Left, area.Right - Width));
            }
        };
        grip.MouseUp += (_, e) => { if (e.Button == MouseButtons.Left) grip.Capture = false; };
        grip.MouseCaptureChanged += (_, _) => { if (!grip.Capture && _liveDragKind == kind) _liveDragKind = 0; };
        return grip;
    }

    // The game host keeps its existing dimensions and coordinates.
    private int LayoutLiveSidebar(int gameWidth, int windowHeight, int titleHeight)
    {
        if (_liveSidebar is null || _liveBroadcast is null || _liveLineup is null ||
            _liveLineupHost is null || _liveWidthGrip is null || _liveHeightGrip is null) return 0;
        var scroll = _liveLineupHost.AutoScrollPosition;
        int gap = LiveGapPixels;
        _liveWorkArea = Screen.FromControl(this).WorkingArea;
        int available = _liveWorkArea.Width - gameWidth - gap;
        int height = windowHeight - titleHeight;
        float scale = LiveScale; // 不再因剩余宽高缩小播报文字或点兵卡片。
        _liveBroadcast.SetUiScale(scale);
        _liveLineup.SetUiScale(scale);
        int grip = LiveGripPixels;
        int minWidth = _liveBroadcast.MinimumSize.Width;
        if (available < minWidth + grip)
        {
            if (_liveSidebar.Visible) SetStatus("直播模式：当前屏幕宽度不足以并排显示，请移动到更宽的屏幕或退出直播模式。");
            _liveSidebar.Hide();
            return 0;
        }
        _liveSidebar.Show();
        int contentWidth = Math.Clamp((int)Math.Round(_liveReportWidth * scale), minWidth, available - grip);
        int width = contentWidth + grip;
        // 上下共用整列宽度；点兵只换列，不拉伸原卡面和文字。
        var lineupSize = _liveLineup.MeasureEmbedded(contentWidth);
        int wantedHeight = _liveReportHeight < 0 ? height - lineupSize.Height - grip
            : (int)Math.Round(_liveReportHeight * scale);
        int broadcastHeight = BattleReportLayout.ReportHeight(wantedHeight, height,
            (int)Math.Round(LiveBroadcastMinHeight * scale), (int)Math.Round(96 * scale), grip);
        // 2026-11-18 用户要求：本阵点兵固定显示完整的六只，不能因为拖动变矮被裁成四只。
        // 空间不够时先压战斗播报，本阵保持自然高度。
        int minLineupHeight = lineupSize.Height;
        if (height - broadcastHeight - grip < minLineupHeight)
            broadcastHeight = Math.Max((int)Math.Round(LiveBroadcastMinHeight * scale), height - minLineupHeight - grip);
        _liveSidebar.SetBounds(gameWidth + gap, titleHeight, width, height);
        _liveBroadcast.SetBounds(0, 0, contentWidth, broadcastHeight);
        _liveHeightGrip.SetBounds(0, broadcastHeight, contentWidth, grip);
        _liveWidthGrip.SetBounds(contentWidth, 0, grip, height);
        int lineupHeight = Math.Max(0, height - broadcastHeight - grip);
        // 滚动条会占宽：先扣除再排，避免列数阈值处出现横向滚动或末列被挡。
        int lineupWidth = lineupHeight < lineupSize.Height
            ? Math.Max(1, contentWidth - SystemInformation.VerticalScrollBarWidth) : contentWidth;
        _liveLineup.SetEmbeddedWidth(lineupWidth);
        lineupSize = _liveLineup.ContentSize;
        _liveLineupHost.SetBounds(0, broadcastHeight + grip, contentWidth, lineupHeight);
        _liveLineupHost.AutoScrollMinSize = lineupSize;
        if (_liveLineup.ClientSize != lineupSize) _liveLineup.ClientSize = lineupSize;
        _liveLineupHost.AutoScrollPosition = new Point(-scroll.X, -scroll.Y);
        return gap + width;
    }
}
