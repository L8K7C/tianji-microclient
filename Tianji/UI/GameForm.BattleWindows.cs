using System.Drawing;
using Tianji.Core.Combat;

namespace Tianji.UI;

public sealed partial class GameForm
{
    // 直播侧栏优先。切换布局时隐藏的窗口可能仍然存在，不能凭非空引用选错目标。
    private FloatingWatcher? ActiveBattleLineup => _liveLineup ?? (NingguangEnabled ? _ningLineup : _floating);
    private BroadcastForm? ActiveBattleReport => _liveBroadcast ?? (NingguangEnabled ? _ningReport : _broadcastForm);

    // 切换布局后，旧窗口可能只是隐藏。换号时不能等它再次显示才清空。
    private void ClearInactiveBattleWindows()
    {
        foreach (var lineup in new[] { _floating, _liveLineup, _ningLineup })
        {
            if (lineup is not { IsDisposed: false, Disposing: false } || ReferenceEquals(lineup, ActiveBattleLineup)) continue;
            try { BindLineup(lineup); }
            catch (Exception ex) { Trace("lineup reset " + ex.GetType().Name); }
        }
        foreach (var report in new[] { _broadcastForm, _liveBroadcast, _ningReport })
        {
            if (report is not { IsDisposed: false, Disposing: false }) continue;
            try { report.ClearSnapshotDisplay(); }
            catch (Exception ex) { Trace("report reset " + ex.GetType().Name); }
        }
    }

    /// <summary>玩家打开本阵点兵时，询问是否同时打开战斗播报；自动刷新不提示。</summary>
    private void OnFloatingChanged()
    {
        BindFloating();
        if (LiveMode || !Program.Config.IsDetectionFloating || SnapshotMode
            || _floating is not { IsDisposed: false, Visible: true }
            || _broadcastForm is { IsDisposed: false, Visible: true }) return;

        if (GameDialog.Show(this, GameArea, "本阵点兵已打开，是否同时开启战斗播报？",
            "天机 · 战斗播报", MessageBoxButtons.YesNo) == DialogResult.Yes)
            ToggleBroadcast(true);
    }

    /// <summary>本阵点兵固定显示我方，独立于计数助手当前查看的一侧。</summary>
    private void BindFloating()
    {
        SyncBadgeExpansion();
        _floatWanted = Program.Config.IsDetectionFloating;
        if (_liveLineup is { } live)
        {
            int oldHeight = live.DesignHeight;
            BindLineup(live);
            if (live.DesignHeight != oldHeight) ApplyToolbarFold();
            return;
        }
        if (NingguangEnabled)
        {
            _floating?.Hide();
            BindNingguangLineup();
            return;
        }
        if (!_floatWanted)
        {
            _floating?.Hide();
            return;
        }
        // 最小化和快捷隐藏期间不弹窗，但已有窗口必须收到最后一份数据。
        if (!Visible || WindowState == FormWindowState.Minimized)
        {
            if (_floating is { IsDisposed: false, Disposing: false } hidden) BindLineup(hidden);
            return;
        }
        // 没队伍数据也显示空窗（勾了本阵点兵就应该看到窗口），不因我方数据为空而隐藏。
        if (_floating is null || _floating.IsDisposed)
        {
            _floating = new FloatingWatcher();
            _floating.SetUiScale(_ui);
            _floating.Attach(this);
            _floating.CloseRequested += () =>
            {
                Program.Config.IsDetectionFloating = false;
                SaveInteractiveSetting();
                _battleAssist?.SetFloatChecked(false);
                _floating?.RestoreExpanded();
                _floating?.Hide();
                SetStatus("本阵点兵已关闭，可在对战助手 → 快捷重新打开");
            };
            _floating.DragStarted += SeparateSideWindows;
            _floating.SnapToBroadcast = TryStackSideWindows;
            _floating.VisibleChanged += (_, _) => LayoutSideWindows();
        }
        _floating.SetUiScale(_ui);          // 主窗 DPI/缩放变了，浮窗跟着变（100% 时是 no-op）
        BindLineup(_floating);
        if (!_floating.Stacked) _floating.RestoreExpanded();
        if (!_floating.Visible) _floating.Show(this);
        LayoutSideWindows();
    }

    private void BindLineup(FloatingWatcher lineup)
    {
        // 表头也读同一份快照：以前这里现读 live 状态，浮窗标题的回合/精力可能比卡片新一帧。
        var frame = _battleDisplay;
        var ins = frame?.Snapshot.CardView.Insight ?? BattleInsight.Empty;
        var header = frame?.Mine is { Length: > 0 }
            ? "我方 " + ins.Mine.AliveText + " · 精力 " + ins.Mine.HpPercent + "% · 第 " + ins.Round + " 回合"
              + (!frame.Snapshot.InBattle ? (frame.Snapshot.InterceptedZeroLoss
                    ? "（0 回合判负·已跳过战后联动）" : "（上一把·已结束）") : "")
            : "我方 · 等待战斗";
        lineup.Bind(frame?.Mine is { Length: > 0 } mine ? mine : null, header);
    }

    private BroadcastForm? _broadcastForm;
    private bool _sideWindowsSeparated;

    private void SeparateSideWindows()
    {
        if (_broadcastForm is not { Visible: true } broadcast || _floating is not { Visible: true } floating) return;
        _sideWindowsSeparated = true;
        UnstackSideWindows(broadcast, floating);
    }

    private static bool UnstackSideWindows(BroadcastForm broadcast, FloatingWatcher floating)
    {
        if (!broadcast.Stacked && !floating.Stacked) return false;
        broadcast.Stacked = floating.Stacked = false;
        broadcast.ExpandStandalone();
        floating.RestoreExpanded();
        return true;
    }

    private bool TryStackSideWindows()
    {
        if (_broadcastForm is not { Visible: true } broadcast || _floating is not { Visible: true } floating) return false;
        if (broadcast.UserSized) return false;
        int gap = (int)Math.Round(26 * _ui);
        var (column, height) = SideStackBounds(broadcast, floating);
        // 拆开后播报变长，点兵可吸回原来分界附近，也可贴到加长后的播报底边。
        if (Math.Abs(floating.Left - broadcast.Left) > gap
            || Math.Min(Math.Abs(floating.Top - (column.Top + height)), Math.Abs(floating.Top - broadcast.Bottom)) > gap)
            return false;

        _sideWindowsSeparated = false;
        LayoutSideWindows();
        return true;
    }

    /// <summary>
    /// 两窗初始上下相邻；本阵点兵始终取原尺寸，播报可独立调整宽高。
    /// 只开一个就各走各的吸附逻辑。
    /// </summary>
    private void LayoutSideWindows()
    {
        if (LiveMode) return;
        // 旧的共用列宽会留下600宽空白；播报关闭、拖离或手调后也要恢复点兵原尺寸。
        if (_floating is { IsDisposed: false } lineup)
        {
            var natural = lineup.ContentSize;
            if (lineup.ClientSize != natural) lineup.ClientSize = natural;
        }
        if (_broadcastForm is not { IsDisposed: false } broadcast || _floating is not { IsDisposed: false } floating) return;

        if (!broadcast.Visible || !floating.Visible)
        {
            // 仅隐藏其中一窗时，仍显示的点兵需要重新吸附；手动拖离时不吸回。
            if (UnstackSideWindows(broadcast, floating) && floating.Visible) floating.Reattach();
            return;
        }

        if (_sideWindowsSeparated || broadcast.UserSized) return;
        var (column, height) = SideStackBounds(broadcast, floating);
        broadcast.Stacked = floating.Stacked = true;
        broadcast.SetBounds(column.X, column.Y, column.Width, height);
        floating.Location = new Point(column.X, broadcast.Bottom);
    }

    private (Rectangle Column, int BroadcastHeight) SideStackBounds(BroadcastForm broadcast, FloatingWatcher floating)
    {
        var screen = Screen.FromControl(broadcast.UserPlaced ? broadcast : this).WorkingArea;
        int width = Math.Max(broadcast.Width, floating.Width);
        int x = broadcast.UserPlaced ? broadcast.Left : Right;
        if (!broadcast.UserPlaced && x + width > screen.Right) x = Left - width - 1;
        x = Math.Clamp(x, screen.Left, Math.Max(screen.Left, screen.Right - width));

        int minBroadcast = Math.Max(180, broadcast.MinimumSize.Height);
        int minTotal = minBroadcast + floating.ContentHeight;
        int top = Math.Clamp(broadcast.UserPlaced ? broadcast.Top : Top, screen.Top, Math.Max(screen.Top, screen.Bottom - minTotal));
        int total = Math.Max(minTotal, Math.Min(Height, screen.Bottom - top));
        int height = Math.Max(minBroadcast, total - floating.ContentHeight);
        return (new Rectangle(x, top, width, total), height);
    }

    /// <summary>
    /// 主窗移动时，战斗播报 / 本阵点兵 一起跟着走（2026-10-31 用户：「跟随主窗口移动，不要原地不动」）。
    /// 以前只有"贴边吸附"的那一种会跟：两个窗叠成一列（Stacked）后各自的跟随都关掉了，主窗这边又没人管；
    /// 本阵点兵被拖离主窗后也会脱开。现在：
    ///  - 两个都叠放 → 重新排一列（LayoutSideWindows）；
    ///  - 其余自己不跟的（拖到别处的播报、脱开的点兵、单独叠放的一个）→ 按主窗位移量平移，保持相对位置；
    ///  - 自己会跟的（贴边的播报 / 吸住的点兵）→ 不动，避免移两次。
    /// 最小化动画会把主窗挪到 -32000，这段不跟、也不更新锚点。
    /// </summary>
    private void FollowSideWindows()
    {
        if (WindowState == FormWindowState.Minimized || _animating || Left <= -10000) return;
        var now = Location;
        if (!_sideAnchorSet) { _sideAnchor = now; _sideAnchorSet = true; return; }
        int dx = now.X - _sideAnchor.X, dy = now.Y - _sideAnchor.Y;
        _sideAnchor = now;
        if (dx == 0 && dy == 0) return;
        var bf = _broadcastForm is { IsDisposed: false, Visible: true } ? _broadcastForm : null;
        var fw = _floating is { IsDisposed: false, Visible: true } ? _floating : null;
        if (bf is not null && fw is not null && bf.Stacked && fw.Stacked)
        {
            if (bf.UserPlaced) bf.Location = new Point(bf.Left + dx, bf.Top + dy);
            LayoutSideWindows();
            return;
        }
        if (bf is not null && !bf.FollowsSelf) bf.Location = new Point(bf.Left + dx, bf.Top + dy);
        if (fw is not null && !fw.FollowsSelf) fw.Location = new Point(fw.Left + dx, fw.Top + dy);
    }

    /// <summary>勾选框传入所选状态，弹窗图标按当前可见性切换。</summary>
    private void ToggleBroadcast(bool? requested)
    {
        if (LiveMode) return;
        if (NingguangEnabled) { ToggleNingguangSide("战斗播报"); return; }
        bool open = requested ?? !(_broadcastForm is { IsDisposed: false, Visible: true });
        SaveBroadcastVisibility(open);
        if (open) OpenBroadcast();
        else
        {
            _broadcastForm?.Hide();
            SetStatus("战斗播报：已关闭");
        }
        _battleAssist.SyncBroadcastChecked(_broadcastForm is { IsDisposed: false, Visible: true });
    }

    private void SaveBroadcastVisibility(bool expanded)
    {
        if (SnapshotMode || Program.Config.IsBroadcastExpanded == expanded && Program.Config.IsBroadcastFloating == expanded) return;
        Program.Config.IsBroadcastExpanded = expanded;
        Program.Config.IsBroadcastFloating = expanded;
        SaveInteractiveSetting();
    }

    private void OpenBroadcast()
    {
        if (LiveMode || NingguangEnabled) return;
        if (_broadcastForm is { IsDisposed: false })
        {
            if (_broadcastForm.Visible) return;
            _broadcastForm.SetUiScale(_ui);
            _broadcastForm.Show(this);
            if (!_broadcastForm.Stacked) _broadcastForm.ExpandStandalone();
            _broadcastForm.BringToFront();
            LayoutSideWindows();
            return;
        }

        _broadcastForm = CreateBattleBroadcast(embedded: false);
        _broadcastForm.SetUiScale(_ui);
        _broadcastForm.DragStarted += SeparateSideWindows;
        _broadcastForm.DragFinished += () =>
        {
            if (!TryStackSideWindows()) _broadcastForm?.ExpandStandalone();
        };
        TjTheme.DarkForm(_broadcastForm);   // 深色适配
        _broadcastForm.RefreshAppearance();
        _broadcastForm.VisibleChanged += (_, _) =>
        {
            // 播报窗在 = 战况已展开到右侧：本页收起战况；关掉/收起再还原
            if (_broadcastForm is { IsDisposed: false })
            {
                _battleAssist.SetBattleOut(_broadcastForm.Visible);
                _battleAssist.SyncBroadcastChecked(_broadcastForm.Visible);
            }
            LayoutSideWindows();
        };
        _broadcastForm.FormClosed += (_, _) =>
        {
            if (_floating is { IsDisposed: false, Stacked: true } floating)
            {
                floating.Stacked = false;
                floating.RestoreExpanded();
                floating.Reattach();
            }
            _broadcastForm = null;
            _battleAssist.SetBattleOut(false);
            _battleAssist.SyncBroadcastChecked(false);
        };
        _broadcastForm.FormClosing += (_, e) =>
        {
            if (e.CloseReason == CloseReason.UserClosing) SaveBroadcastVisibility(false);
        };
        _broadcastForm.DockTo(this);
        _broadcastForm.Show(this);
        _battleAssist.SetBattleOut(true);
        LayoutSideWindows();
        SetStatus("战斗播报：已贴到主窗右侧");
    }

    private static string BattleDelayText(BattleSnapshot? snapshot) =>
        snapshot is { InBattle: true } ? snapshot.Delay.Status(Environment.TickCount64) : "";

    private static void BindReportSummary(BroadcastForm form, BattleDisplayFrame? frame)
    {
        form.SetActiveMarks(frame?.MineMarks ?? "", frame?.RivalMarks ?? "", frame?.MineWheel, frame?.RivalWheel);
        form.SetDelayStatus(BattleDelayText(frame?.Snapshot));
    }

    private static void BindBattleReport(BroadcastForm form, BattleDisplayFrame frame)
    {
        BindReportSummary(form, frame);
        form.Sync(frame.Snapshot);
    }

    private BroadcastForm CreateBattleBroadcast(bool embedded)
    {
        var form = new BroadcastForm(_battle?.Broadcast ?? new BattleBroadcast(), embedded, syncFromSnapshot: true,
            fontSizePt: Program.Config.BroadcastFontPt);
        form.PreferredFontSizeChanged += points =>
        {
            Program.Config.BroadcastFontPt = points;
            SaveInteractiveSetting();
            if (_broadcastForm is { IsDisposed: false } standalone && !ReferenceEquals(standalone, form))
                standalone.SetPreferredFontSize(points);
            if (_liveBroadcast is { IsDisposed: false } live && !ReferenceEquals(live, form))
                live.SetPreferredFontSize(points);
            if (_ningReport is { IsDisposed: false } card && !ReferenceEquals(card, form))
                card.SetPreferredFontSize(points);
        };
        form.VisibleChanged += (_, _) =>
        {
            if (form.IsDisposed || form.Disposing || !form.Visible || _battleDisplay is not { } frame) return;
            BindBattleReport(form, frame);
            form.PaintNow();
        };
        return form;
    }
}
