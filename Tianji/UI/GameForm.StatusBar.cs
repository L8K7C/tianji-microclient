using System.Drawing;
using System.Net.NetworkInformation;
using Tianji.Core.Behavior;

namespace Tianji.UI;

public sealed partial class GameForm
{
    public void SetStatus(string text)
    {
        // 对战模式的提示来自 Flash 的 socket 线程，必须回 UI 线程
        if (IsHandleCreated && InvokeRequired && !IsDisposed && !Disposing)
        {
            try { BeginInvoke(new Action(() => SetStatus(text))); } catch { }
            return;
        }
        CancelTransientStatusHint();
        _status = text;
        TrackEmergencyStatus(text);
        InvalidateChrome(new Rectangle(0, TjLayout.StatusBar.Y, TjLayout.WinW, TjLayout.StatusBar.Height));
    }

    private void OnNetworkAvailabilityChanged(object? sender, NetworkAvailabilityEventArgs e) =>
        Volatile.Write(ref _networkAvailable, e.IsAvailable ? 1 : 0);

    private void RefreshConnectionNotice()
    {
        var notice = GameConnectionNotice.None;
        long waitMs = 0;
        if (!_chromeOnly && !SnapshotMode && !_loginMode && !_roomChangeInProgress && _gameLoadsInProgress == 0 &&
            !Replaying && !_routineBusy && _battle is { SceneReady: true, ReplayActive: false, RoutineBattleLease: false } battle)
        {
            notice = battle.ReadConnectionNotice(Volatile.Read(ref _networkAvailable) == 0);
            if (notice is GameConnectionNotice.WaitingForResult or GameConnectionNotice.WaitingForResultLong)
                waitMs = battle.ConnectionWaitMs;
        }
        if (_connectionNotice == notice && _connectionWaitMs == waitMs) return;
        _connectionNotice = notice;
        _connectionWaitMs = waitMs;
        InvalidateChrome(TjLayout.StatusBar);
    }

    private void PaintStatus(Graphics g)
    {
        var s = TjLayout.StatusBar;
        int statusOffset = NingguangEnabled ? (int)Math.Round(NingStatusY / _ui) - s.Y : BadgeExtraHeight;
        s.Offset(0, statusOffset);
        TjTheme.Fill(g, TjTheme.Bg, s);

        var nm = TjTheme.Nudge["statusMsg"];
        var nl = TjTheme.Nudge["status"];
        int statusLeft = 6;
        int statusRight = 566;
        var frame = _battleDisplay;
        var state = frame?.Status ?? _feedState;
        string field = frame?.Field ?? "";
        string rivalSkill = frame?.RivalSkill ?? "";
        if (!SnapshotMode && field.Length > 0)
        {
            // 天气在守护兽格左侧，给暴击比和对手信息保留原有位置。
            const int fieldWidth = 176;
            int fieldX = TjLayout.StatusLabels[0].Rect.X - fieldWidth - 6;
            var fieldRect = new Rectangle(fieldX, s.Y, fieldWidth, s.Height);
            TjTheme.TextFit(g, field, fieldRect, Color.Black, false, nl.X, nl.Y);
            statusRight = fieldX - 6;
        }
        if (_connectionNotice != GameConnectionNotice.None && !SnapshotMode)
        {
            string message = _connectionNotice switch
            {
                GameConnectionNotice.LocalOffline => "本机网络已断开",
                GameConnectionNotice.GameDisconnected => "游戏连接已断开",
                GameConnectionNotice.WaitingForResultLong => $"已出招，等待服务器结算 {Math.Max(1, _connectionWaitMs / 1000)} 秒；可先导出诊断",
                _ => "已出招，等待服务器回应"
            };
            bool alert = _connectionNotice is not GameConnectionNotice.WaitingForResult;
            if (alert)
            {
                TjTheme.Fill(g, Color.FromArgb(255, 240, 237), 0, s.Y, statusRight, s.Height);
                TjTheme.Fill(g, Color.FromArgb(177, 42, 34), 0, s.Y, 3, s.Height);
            }
            TjTheme.TextFit(g, message, new Rectangle(statusLeft, s.Y, statusRight - statusLeft, s.Height),
                alert ? Color.FromArgb(166, 31, 28) : Color.Black, false, nm.X, nm.Y);
        }
        else
        {
            if (!SnapshotMode && rivalSkill.Length > 0)
            {
                int width = Math.Min(220, TextRenderer.MeasureText(rivalSkill, TjTheme.Ui, Size.Empty,
                    TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix).Width + 4);
                TjTheme.TextFit(g, rivalSkill, new Rectangle(statusLeft, s.Y, width, s.Height),
                    Color.Black, false, nm.X, nm.Y);
                statusLeft += width + 8;
            }
            // 战后恢复的异步回执可能在下一场开战后才到达。
            bool hideAutoRecovery = (_battle?.InBattle == true || Replaying && frame?.Snapshot.InBattle != false)
                && _status.StartsWith("自动回血：", StringComparison.Ordinal);
            if (!string.IsNullOrEmpty(_status) && !hideAutoRecovery)
                TjTheme.Text(g, _status, new Rectangle(statusLeft, s.Y, statusRight - statusLeft, s.Height),
                    Color.Black, false, nm.X, nm.Y);
        }

        string[] texts = SnapshotMode
            ? TjLayout.StatusLabels.Select(l => l.Text).ToArray()
            : new[] { state?.Weather ?? "", state?.Crit ?? "", state?.Rival ?? "" };
        for (int i = 0; i < TjLayout.StatusLabels.Length && i < texts.Length; i++)
        {
            var rect = TjLayout.StatusLabels[i].Rect.R;
            rect.Offset(0, statusOffset);
            // UIA 抓到的「暴击比」格只有 62px，9pt 微软雅黑实测 70px（会截掉末位）；向右借到 740 为止。
            if (i == 1) rect.Width = 70;
            if (i == 2 && !SnapshotMode)
                TjTheme.TextFit(g, texts[i], rect, Color.Black, false, nl.X, nl.Y);
            else
                TjTheme.Text(g, texts[i], rect, Color.Black, false, nl.X, nl.Y);
        }
    }

    private Panel? _toast;
    private Label? _toastLabel;
    private System.Windows.Forms.Timer? _toastTimer;

    private void ShowToast(string text)
    {
        if (_chrome is null) return;
        if (_toast is null)
        {
            _toast = new Panel { BackColor = Color.FromArgb(0x22, 0x22, 0x22), Visible = false };
            _toastLabel = new Label
            {
                ForeColor = Color.White,
                BackColor = Color.Transparent,
                TextAlign = ContentAlignment.MiddleCenter,
                Font = UiFont.Pt("Microsoft YaHei UI", 9.5f, FontStyle.Bold),
            };
            _toast.Controls.Add(_toastLabel);
            _chrome.Controls.Add(_toast);
            _toastTimer = new System.Windows.Forms.Timer { Interval = 2200 };
            _toastTimer.Tick += (_, _) => { _toast.Visible = false; _toastTimer.Stop(); };
        }
        _toastLabel!.Text = text;
        var size = TextRenderer.MeasureText(text, _toastLabel.Font);
        int w = Math.Min(size.Width + 28, 560), h = size.Height + 18;
        var f = _flash?.Bounds ?? new Rectangle(0, 30, 959, 559);
        _toast.Bounds = new Rectangle(f.Left + (f.Width - w) / 2, f.Top + 24, w, h);
        _toastLabel.Bounds = new Rectangle(0, 0, w, h);
        _toast.BringToFront();
        _toast.Visible = true;
        _toastTimer!.Stop();
        _toastTimer.Start();
    }
}
