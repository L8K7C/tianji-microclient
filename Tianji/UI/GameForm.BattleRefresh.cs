using System.Drawing;
using Tianji.Core.Behavior;
using Tianji.Core.Combat;
using Tianji.Core.Diag;
using Tianji.Core.Sniff;

namespace Tianji.UI;

public sealed partial class GameForm
{
    /// <summary>阵亡去重勾选变化：直接改战斗模型的去重开关。</summary>
    private void OnDeathDedupChanged(bool enabled)
    {
        _battle?.SetDeathDedup(enabled);
        SetStatus(enabled ? "阵亡去重：已开启（同回合重复的伤害记录不再写血）" : "阵亡去重：已关闭");
    }

    private bool _presenceInBattle;
    // ResetScene 也会发布包含上局队伍的新版本。只有新开局才会推进播报代次。
    private int _retiredBattleGeneration = -1;
    private static bool CanPresentBattle(bool loginMode, int retiredGeneration, int generation) =>
        !loginMode && generation > retiredGeneration;

    private int _displayEpoch;

    private void ResetBattleSnapshotBoundary()
    {
        ResetWindowRenewalState();
        _displayEpoch++;
        _retiredBattleGeneration = _battle?.Snapshot?.BroadcastGeneration ?? _battleDisplay?.Snapshot.BroadcastGeneration ?? -1;
        _snap = null;
        _feed?.TryTake(out _);
    }

    private int _qqMismatchHandled;

    /// <summary>游戏账号和授权 QQ 不是同一个人：提示后强制退出，防串号。</summary>
    private void OnQqMismatch(uint gameUin, string licensedQq)
    {
        if (Interlocked.Exchange(ref _qqMismatchHandled, 1) == 1) return;
        LogB($"qq-mismatch game={gameUin} license={licensedQq}");
        try
        {
            ClientMessageBox.Show(this,
                $"检测到登录的 QQ 与授权 QQ 不一致。\n\n授权 QQ：{licensedQq}\n游戏 QQ：{gameUin}\n\n请用授权时的 QQ 登录游戏，程序将退出。",
                "天机微端 · QQ 不一致", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        catch { }
        try { Program.Config.LastUin = ""; Program.Config.Save(); } catch { }
        Environment.Exit(2);
    }

    // ---------------- 战斗 UI：一个快照 + 一个刷新入口 ----------------

    /// <summary>
    /// socket 线程来了新快照：入队后由 UI 线程画。
    /// 开战 / 回合结算 / 换宠 / 出招（<see cref="BattleSnapshot.Urgent"/>）走"当拍"通道，
    /// 不等 33ms 合并窗口——玩家点完技能、回合刚结算的那一刻就该看到结果。
    /// </summary>
    private void OnBattleSnapshot(BattleSnapshot snapshot)
    {
        if (_windowRefreshStopped || IsDisposed || SnapshotMode) return;
        _pump?.Post(snapshot);
        if (!IsHandleCreated) return;
        int request = snapshot.Urgent || LiveMode ? BattleUiImmediate : BattleUiDeferred;
        if (Interlocked.Or(ref _battleUiRequest, request) != 0) return;
        try
        {
            // Flash 也可能在 UI 线程收包。退出收包回调后再画，一批通知只排一次。
            BeginInvoke(new Action(() =>
            {
                int queued = Interlocked.Exchange(ref _battleUiRequest, 0);
                if ((queued & BattleUiImmediate) != 0 || LiveMode) FlushBattleNow();
                else ArmBattleFlush();
            }));
        }
        catch (InvalidOperationException) { Interlocked.Exchange(ref _battleUiRequest, 0); }
    }

    /// <summary>急件通道：回到 UI 线程立刻应用一份（节流窗口对这类帧不生效）。</summary>
    private void FlushBattleNow() => FlushBattle(immediate: true);

    private void FlushBattle(bool immediate)
    {
        if (_windowRefreshStopped) return;
        if (IsDisposed || Disposing || _pump is not { } pump || !IsHandleCreated || SnapshotMode)
        {
            _battleFlush.Stop();
            return;
        }
        bool applied = false;
        int epoch = _displayEpoch;
        var previous = _snap;
        try
        {
            applied = immediate ? pump.FlushNow() : pump.TryFlush();
        }
        catch (Exception ex)
        {
            var failed = _snap;
            if (epoch == _displayEpoch) _snap = previous;
            var next = pump.Pending;
            Trace($"battle-apply failed v={failed?.Version} round={failed?.State.Round} " +
                $"pending={next?.Version} failures={pump.FailedAttempts} error={ex.GetType().Name}");
        }
        if (_windowRefreshStopped || IsDisposed || Disposing) return;
        // 直播急件也只在下一拍补画，不能从失败回调再递归 FlushNow。
        if (pump.HasPending) StartBattleFlushTimer(pump);
        else _battleFlush.Stop();
        if (applied) PaintBattleNow();
    }

    /// <summary>
    /// 关键战斗事件需要在状态更新后及时重绘卡片。
    /// 卡片数据其实当拍就更新了，但 Invalidate 只是登记「要重画」，WM_PAINT 是消息队列里优先级最低的 ——
    /// Flash 放招式动画时一直往同一条 UI 线程塞消息，我们的重画要等动画放完、队列空了才轮到。
    /// 急件（出招 / 回合结算 / 换宠 / 开战）应用完立刻 Update()，同步把脏区域画出来，不排队。
    /// </summary>
    private void PaintBattleNow()
    {
        try
        {
            using var measure = _performanceWork?.Measure(UiWorkKind.BattlePaint) ?? default;
            _chrome?.Update();
            _extSurface?.Update();                                   // 平行视界：计数区在拓展窗
            PaintNingguangCounterNow();
            var lineup = ActiveBattleLineup;
            if (lineup is { IsDisposed: false, Visible: true }) lineup.Update();
            if (ActiveBattleReport is { IsDisposed: false, Visible: true } bf) bf.PaintNow();
            RecordBattlePresentation();
            if (lineup is { IsDisposed: false, Visible: true }) lineup.RefreshBadgeTip();
            if (WatcherPageVisible && _badgeTip.TrackedHost is { IsDisposed: false, Visible: true } host)
                _badgeTip.Track(host, _watcher.TipAt(L(host.PointToClient(Cursor.Position))), _ui);
        }
        catch (Exception ex)
        {
            // 数据已经绑定。同步绘制失败只请求常规重绘，不重新结算、绑定或同步聊天。
            Trace($"battle-paint failed v={_boundBattleUiVersion} error={ex.GetType().Name}");
            if (IsDisposed || Disposing || !IsHandleCreated) return;
            InvalidateBattleCards();
            if (_extSurface is { IsDisposed: false, Visible: true } ext) ext.Invalidate();
            if (ActiveBattleLineup is { IsDisposed: false, Visible: true } cards) cards.Invalidate();
            if (ActiveBattleReport is { IsDisposed: false, Visible: true } report) report.Invalidate();
        }
    }

    /// <summary>把刷新计时器拉起来；节流计时器在跑就什么都不做。</summary>
    private void ArmBattleFlush()
    {
        if (_windowRefreshStopped || IsDisposed || _pump is null || !_pump.HasPending || !IsHandleCreated) return;
        if (LiveMode) { FlushBattleNow(); return; }
        StartBattleFlushTimer(_pump);
    }

    private void StartBattleFlushTimer(BattleRefreshPump pump)
    {
        _battleFlush.Interval = Math.Clamp(pump.ThrottleMs, 10, 40);
        if (!_battleFlush.Enabled) _battleFlush.Start();
    }

    /// <summary>渲染策略变了（33/16/0ms）：刷新泵跟着走，不要两套节流叠在一起。</summary>
    private void SyncBattleThrottle()
    {
        if (_pump is null) return;
        _pump.ThrottleMs = _runtime?.RepaintMs ?? 33;
        if (_pump.HasPending) ArmBattleFlush();
    }

    /// <summary>
    /// 战斗 UI 的"立刻刷新"：换边（右键）/标记开关/截图前。重新捕获一份快照并当场应用，
    /// 不走节流——这几处都是用户刚点完就要看到结果。
    /// </summary>
    private bool _wasInBattle;

    private void OnBattleIconReady()
    {
        if (SnapshotMode || IsDisposed || !IsHandleCreated ||
            Interlocked.Exchange(ref _battleIconRefreshQueued, 1) != 0) return;
        try
        {
            BeginInvoke(new Action(() =>
            {
                Interlocked.Exchange(ref _battleIconRefreshQueued, 0);
                if (IsDisposed || Disposing) return;
                InvalidateBattleCards();
                if (ActiveBattleLineup is { IsDisposed: false, Visible: true } lineup) lineup.Invalidate();
                if (ClientDiagnostics.Enabled && _battleDisplay is { HasRoster: true } frame &&
                    frame.Snapshot.Version == _boundBattleUiVersion)
                    RecordCardDiagnostics(frame.Snapshot.CardView, frame.Mine, frame.Rival);
            }));
        }
        catch (InvalidOperationException) { Interlocked.Exchange(ref _battleIconRefreshQueued, 0); }
    }

    private void InvalidateBattleCards() => InvalidateChrome(new Rectangle(0, 612, TjLayout.WinW, TjLayout.WinH - 612));

    private void ToggleWatcherSide()
    {
        _watcherHold.Cancel();
        HideWatcherTips();
        _showMine = !_showMine;
        OnBattleChanged();
    }

    private void OnBattleChanged()
    {
        if (SnapshotMode || IsDisposed || !IsHandleCreated) return;
        if (InvokeRequired)
        {
            if (Interlocked.Exchange(ref _battleAssetRefreshQueued, 1) != 0) return;
            try
            {
                BeginInvoke(new Action(() =>
                {
                    Interlocked.Exchange(ref _battleAssetRefreshQueued, 0);
                    OnBattleChanged();
                }));
            }
            catch (InvalidOperationException) { Interlocked.Exchange(ref _battleAssetRefreshQueued, 0); }
            return;
        }
        // 模仿会员：擂台/战斗结束后客户端会清掉飞行状态（非 VIP 又飞不起来）→ 出战斗后补一次
        var inBattleNow = _battle?.InBattle == true;
        if (_wasInBattle && !inBattleNow && Program.Config.VipImitation)
            _ = ReflyAfterBattleAsync();
        else if (!_wasInBattle && inBattleNow && Program.Config.VipImitation)
            _ = ForgeFlyInBattleAsync();
        _wasInBattle = inBattleNow;
        _battle?.Republish();                       // 标记开关只影响展示，不改状态；照样生成新版本
        if (_battle?.Snapshot is { } snap) _pump?.Post(snap);
        FlushBattleNow();
    }

    /// <summary>
    /// 唯一应用入口：一份冻结快照 → 卡片 / 本阵点兵 / 战况 / 播报 → 一次重绘。
    /// 只读 <see cref="BattleSnapshot"/>，不再碰 socket 线程正在改的 <see cref="BattleState"/>。
    /// </summary>
    private void ApplyBattleSnapshot(BattleSnapshot snapshot)
    {
        using var measure = _performanceWork?.Measure(UiWorkKind.SnapshotApply) ?? default;
        if (_windowRefreshStopped || SnapshotMode || IsDisposed || Disposing) return;
        bool present = CanPresentBattle(_loginMode, _retiredBattleGeneration, snapshot.BroadcastGeneration);
        if (!present && snapshot.InBattle) return;
        _snap = snapshot;
        UpdateRoutineShield(); // 开局急件当次就撤掉旧遮罩，不等下一秒维护。
        if (_battle is not null) ApplyWatcherDisplayOptions(_battle);
        bool restoreRenderQuality = _flashRenderBudget.SetBattle(snapshot.InBattle ? _battle?.BattleStartedAt ?? 0 : 0);
        if (snapshot.InBattle != _presenceInBattle)
        {
            _presenceInBattle = snapshot.InBattle;
            RefreshBattlePlaybackLock();
            if (_speedFactor > 1m && _playbackMovie is { PlaybackEnabled: true } && _configuredBattleSpeed != WantedBattleSpeed)
            {
                SetSpeed(_speedFactor);
                RefreshBattlePlaybackLock();
            }
            Tianji.Core.Server.TianjiPresence.BeatNow();       // 开战/脱战立刻上报
            ApplyBattleQuality();                                // 战斗降质：开战降、脱战恢复
        }
        else if (restoreRenderQuality) ApplyBattleQuality();      // 新局即使没经过脱战快照，也不能沿用旧局临时档。
        if (SnapshotMode || IsDisposed || Disposing || _windowRefreshStopped) return;
        // 重置帧仍需通知脱战及清理附属面板，不能再把前一个账号的终盘绑定回来。
        if (present && CanPresentBattle(_loginMode, _retiredBattleGeneration, snapshot.BroadcastGeneration))
        {
            var next = BuildBattleDisplay(snapshot, _showMine);
            BindBattleDisplay(next);
            if (!ReferenceEquals(_battleDisplay, next)) return;
            if (next.HasRoster) RecordCardDiagnostics(snapshot.CardView, next.Mine, next.Rival);
        }
        else _snap = null;

        // 附属面板失败不能把已经绑定的卡片判成失败，也不能重做另一个面板的同步。
        try { SyncTianjiChat(snapshot); }
        catch (Exception ex) { Trace($"battle-chat sync failed v={snapshot.Version} error={ex.GetType().Name}"); }
    }

    private int _feedRefreshQueued;

    // 文件事件可能早于首次创建句柄。只排一次 UI 回调，句柄创建后补取尚未消费的最新值。
    private void OnFeedChanged()
    {
        if (SnapshotMode || IsDisposed || Disposing || !IsHandleCreated || _feed is not { HasPending: true }) return;
        if (Interlocked.Exchange(ref _feedRefreshQueued, 1) != 0) return;
        try { BeginInvoke(new Action(ApplyPendingFeed)); }
        catch (InvalidOperationException) { Interlocked.Exchange(ref _feedRefreshQueued, 0); }
    }

    private void ApplyPendingFeed()
    {
        Interlocked.Exchange(ref _feedRefreshQueued, 0);
        if (SnapshotMode || IsDisposed || Disposing || !IsHandleCreated || _feed is not { } feed ||
            !feed.TryTake(out var st)) return;
        // 内置解析有任一侧的卡片时，丢弃外部更新，不能延迟到下一局显示。
        if (_loginMode || _battle is { InBattle: true } || _battleDisplay is { HasRoster: true }) return;
        BindExternalDisplay(st);
    }
}
