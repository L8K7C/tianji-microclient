using Tianji.Core.Behavior;
using Tianji.Core.Combat;
using Tianji.Core.Diag;

namespace Tianji.UI;

public sealed partial class GameForm
{
    private void WireBattleAssist()
    {
        _battleAssist.OpenReports = OpenStallReports;
        _battleAssist.OpenChallengeRoster = OpenChallengeRoster;
        _battleAssist.InspectMicroPreparation = InspectMicroPreparation;
        _battleAssist.ReadMarkOrderTeam = () => _battle is { MyUin: > 10000 } battle
            && CurrentGameAccount() == battle.MyUin && !Replaying && !battle.ReplayActive
            ? battle.ObservedTeamPets(battle.MyUin) : null;
        _battleAssist.MarkBarLayoutChanged = BindFloating;
        _battleAssist.SetUiScale(_ui);
        _battleAssist.DeathDedupChanged = OnDeathDedupChanged;   // 阵亡去重：勾选立即生效
        _battleAssist.RejectStallChanged = on =>
        {
            if (_battle is not { } battle) return;
            battle.Tap.RejectStallChallenges = on;
            SetBlacklistSync(on);
        };
        _battleAssist.StuckMonitorChanged = on =>
        {
            UpdateDelayStatus();
            SetStatus(on ? "卡秒检测已开启" : "卡秒检测已关闭");
        };
        _battleAssist.ProbeChanged = on =>
        {
            if (_battle is { } bp) bp.CardProbeEnabled = on;
            SetStatus(on ? "卡模探针：已开启（只记录 0xB0003，不改包）" : "卡模探针：已关闭");
        };
        _battleAssist.AntiBanNow = StartAntiBanNow;      // 应急操作「防禁赛」：跳到宠物园打野怪
        _battleAssist.ResistChanged = on => _battle?.SetSwapProtection(on);
        _battleAssist.ElementLadderChanged = (automatic, locked) =>
        {
            var cfg = Program.Config;
            cfg.ElementAutoManagement = automatic;
            if (!automatic) cfg.LockLadderInElementMode = locked;
            SaveInteractiveSetting();
            _matchOptionGeneration++;
            bool? observed = _battle is { } b ? b.ElementLock.Observed(b.MyUin) : null;
            _battleAssist.SyncElementLadderLock(observed);
            SetStatus(automatic && !observed.HasValue ? "等待本房间的系别阵容，当前不锁天梯"
                : (automatic ? observed == true : locked) ? "已锁定普通天梯，系别匹配可用" : "普通天梯已解锁");
        };
        _battleAssist.AntiBanChanged = on =>
        {
            if (!on) ResetAntiBanFlow();
            SetStatus(on ? "防禁赛：已开启（打完天梯会问是否去宠物园）" : "防禁赛：已关闭");
        };
        _battleAssist.SwapFixChanged = on =>
        {
            if (_battle is { } bs) bs.SwapFixEnabled = on;
            SetStatus(on ? "卡模预案：已开启（出招前核对出战位）" : "卡模预案：已关闭");
        };
    }

    private void OpenChallengeRoster()
    {
        var account = CurrentGameAccount();
        var permit = Tianji.Core.Replay.SharedDataConsent.Capture(Program.Config, account, Tianji.Core.Replay.SharedDataAccess.QueryLookup);
        string? LocalName(uint uin)
        {
            if (_battle is not { } battle || Replaying || account == 0 || CurrentGameAccount() != account) return null;
            var name = battle.Mark(uin)?.Nickname;
            return !string.IsNullOrWhiteSpace(name) ? name : battle.QueryData.LocalLadder.FirstOrDefault(row => row.Uin == uin).Nickname;
        }
        using var form = new ChallengeRosterForm(permit, LocalName);
        form.ShowDialog(this);
    }

    private void OpenStallReports()
    {
        uint account = CurrentGameAccount();
        var reports = _battle?.DelayReportsFor(account) ?? Array.Empty<Tianji.Core.Diag.DelayReport>();
        using var form = new StallReportForm(reports, report =>
            account != 0 && CurrentGameAccount() == account
                ? Tianji.Core.Server.SharedBlacklist.ReportDelayAsync(report.Opponent, report.Count)
                : Task.FromResult(Tianji.Core.Server.DelayReportResult.Failed));
        form.ShowDialog(this);
    }

    private void SetBlacklistSync(bool enabled)
    {
        if (enabled)
        {
            _blacklistSyncTimer ??= new System.Threading.Timer(static _ =>
            {
                Tianji.Core.Server.SharedBlacklist.RefreshAsync(CancellationToken.None);
            }, null, TimeSpan.Zero, TimeSpan.FromMinutes(1));
            return;
        }

        _blacklistSyncTimer?.Dispose();
        _blacklistSyncTimer = null;
    }

    /// <summary>
    /// 自动回血：野怪 / NPC / 天梯等任意对局结束后，按 0xB061A 的队伍快照逐只走 0xB000F type=2。
    /// 同一场只补一次（用 BattleEndedAt 当场次 id）；发送失败也记账，避免每秒重刷。
    /// </summary>
    /// <summary>匹配或开战请求未收到有效回执时记录等待；匹配队列仍可能在找人。</summary>
    private void TryMatchGuard()
    {
        if (!Program.Config.IsMatchGuard) return;
        var b = _battle;
        if (b is null) return;
        long req = b.MatchRequestAt;
        long now = Environment.TickCount64;
        if (!MatchGuardPolicy.ShouldReport(now, req, _matchLoggedAt, b.LastStartReplyAt,
            Math.Max(b.BattleEndedAt, b.ServerBattleClosedAt), b.InBattle,
            _routineBusy || b.CurrentBattleByRoutine || b.RoutineBattleLease, Replaying)) return;
        _matchLoggedAt = req;
        var t = DateTime.Now;
        _matchReport =
            "【卡匹配证据】" + Environment.NewLine +
            "时间：" + t.ToString("yyyy-MM-dd HH:mm:ss") + Environment.NewLine +
            "我方 uin：" + b.MyUin + Environment.NewLine +
            "房间：" + b.Room + "  场景：" + b.Scene + Environment.NewLine +
            "请求后 " + (now - req) + "ms 未收到有效回执" + Environment.NewLine +
            "最后战斗帧：" + b.LastBattleAt + "  最后注入：" + b.LastInjectAt + Environment.NewLine +
            "本次对手尚未确认，继续等待匹配回执。";
        LogB($"match-stall room={b.Room} scene={b.Scene} my={b.MyUin} dt={now - req}");
        SetStatus("正在等待匹配回执");
    }

    // 卡秒由战斗内核按真实回包逐回合判定；UI 只更新等待状态。
    private long _autoTabBattle;   // 已经自动切过页签的那一场（BattleStartedAt）

    /// <summary>
    /// 2026-11-02 用户：进入天梯 / 系别等对战时自动跳到计数助手。只看 PVP（野怪、例程、回放都不切）；
    /// 每场只切一次——切过之后玩家手动换到别的页，不会再被拽回来。
    /// </summary>
    private void TryAutoWatcherTab()
    {
        var b = _battle;
        if (b is null || !b.InBattle || b.BattleStartedAt == 0 || b.BattleStartedAt == _autoTabBattle) return;
        if (b.LastBattleWild || b.CurrentBattleByRoutine || _routineBusy || Replaying) return;
        _autoTabBattle = b.BattleStartedAt;
        if (_activeTab == WatcherTab) return;
        LogB($"auto-tab watcher (was {_activeTab}) combatType={b.LastCombatType}");
        SwitchTab(WatcherTab);
    }

    private void UpdateDelayStatus()
    {
        _battle?.SetDelayDetection(Program.Config.IsStuckMonitor && !Replaying && !_routineBusy);
        if (ActiveBattleReport is { IsDisposed: false, Visible: true } report)
            report.SetDelayStatus(BattleDelayText(_battleDisplay?.Snapshot));
    }
}
