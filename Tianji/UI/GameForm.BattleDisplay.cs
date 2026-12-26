using Tianji.Core.Combat;
using Tianji.Core.Diag;

namespace Tianji.UI;

public sealed partial class GameForm
{
    // _snap 供刷新泵和业务逻辑使用。绘制、浮窗重显和迟到的段位回调只读同一组展示数据。
    private BattleDisplayFrame? _battleDisplay;
    private WatcherState? _feedState;

    private sealed record BattleDisplayFrame(BattleSnapshot Snapshot, bool ShowMine, CardVm[] Mine, CardVm[]? Rival)
    {
        public WatcherState? Status { get; init; }
        public string Field { get; init; } = "";
        public string RivalSkill { get; init; } = "";
        public string MineMarks { get; init; } = "";
        public string RivalMarks { get; init; } = "";
        public TimeWheelProgress? MineWheel { get; init; }
        public TimeWheelProgress? RivalWheel { get; init; }
        public CardVm[]? Counter => (ShowMine ? Mine : Rival) is { Length: > 0 } cards ? cards : null;
        public bool HasRoster => Status is not null;
    }

    private BattleDisplayFrame BuildBattleDisplay(BattleSnapshot snapshot, bool showMine)
    {
        var cardView = snapshot.CardView;
        var m = cardView.State;
        var cat = _battle?.Catalog;
        var rivalSkill = RivalTurnDisplay.Format(m, cat, snapshot.InBattle);
        string field = "";
        int fieldRounds = m.WeatherLeft;
        if (snapshot.InBattle && fieldRounds > 0 && m.WeatherId != 100) // 100 = 无天气环境（weathers.json）
        {
            var name = cat?.Weather(m.WeatherId)?.Tooltip.Split('：', ':')[0].Trim();
            if (string.IsNullOrEmpty(name)) name = $"场地#{m.WeatherId}";
            field = $"{name} · 剩{fieldRounds}回合";
        }
        foreach (var sp in m.MySpirits) PetSkillStore.Learn(sp.Id, sp.SkillIds);   // 战前微操的宠物→技能表
        if (BattleTrace)
        {
            var list = showMine ? m.MySpirits : m.RivalSpirits;
            // 排查口径：按技能(local-use) → 这里(apply) → ack；三个时间点能分清"模型没动"还是"UI 没画"。
            var lag = Environment.TickCount64 - snapshot.CapturedAtMs;
            Trace($"battle v={snapshot.Version} apply showMine={showMine} spirits={list.Count} round={m.Round} " +
                  $"inBattle={snapshot.InBattle} lag={lag}ms pending={_pump?.Pending?.Version.ToString() ?? "-"} " +
                  $"coalesced={_pump?.Coalesced ?? 0}");
            try
            {
                ClientTraceFiles.Pp(
                    DateTime.Now.ToString("HH:mm:ss.fff") + $" apply v={snapshot.Version} round={m.Round} " +
                    $"mine={snapshot.PpLine(true)} rival={snapshot.PpLine(false)} lag={lag}ms" +
                    Environment.NewLine);
            }
            catch { }
        }

        // 当前查看的一侧缺席时只留空这一侧，另一侧仍要保留点兵、战况和在场摘要。
        if (m.MySpirits.Count == 0 && m.RivalSpirits.Count == 0)
            return new BattleDisplayFrame(snapshot, showMine, Array.Empty<CardVm>(), null)
                { Field = field, RivalSkill = rivalSkill };

        var mine = BuildBattleCards(cardView, cat, snapshot.InBattle, mine: true);
        CardVm[]? rivalCards = null;
        if (!showMine) rivalCards = BuildBattleCards(cardView, cat, snapshot.InBattle, mine: false);
        var myActive = mine.FirstOrDefault(c => c.SlotIndex == m.MyActiveIndex);
        // 查看我方时，对方只构造在场卡供摘要使用。
        var rivalActive = (rivalCards ?? BuildBattleCards(cardView, cat, snapshot.InBattle, mine: false, activeOnly: true))
            .FirstOrDefault(c => c.SlotIndex == m.RivalActiveIndex);
        int guardian = showMine ? m.MyGuardian : m.RivalGuardian;
        return new BattleDisplayFrame(snapshot, showMine, mine, rivalCards)
        {
            Field = field,
            RivalSkill = rivalSkill,
            MineMarks = ActiveMarkText("我方", myActive),
            RivalMarks = ActiveMarkText("对方", rivalActive),
            MineWheel = myActive?.TimeWheel,
            RivalWheel = rivalActive?.TimeWheel,
            Status = new WatcherState
            {
                Rival = BattlePlayerStatus(snapshot, showMine),
                Crit = "暴击比=" + m.MyCrits + ":" + m.RivalCrits,
                Weather = guardian > 0 ? "守护兽:+" + guardian : "",
            }
        };
    }


    private void BindExternalDisplay(WatcherState? st)
    {
        _feedState = st;
        _watcher.Items = st is { Cards.Count: > 0 } ? st.Cards.ToArray() : null;
        BindFloating();
        if (_runtime is null) InvalidateBattleCards();
        else _runtime.RequestRepaint(InvalidateBattleCards);
    }
    // 只在登录或连接重置时丢弃展示。正常终盘及其后的自动恢复仍使用 CardView。
    private void ResetBattleDisplay()
    {
        _postBattle.ResetNotice();
        CancelTeamOperation();
        if (_loginMode) ResetTeamForLogin();
        ResetBattleSnapshotBoundary();
        _watcherHold.Cancel();
        HideWatcherTips();
        _battleDisplay = null;
        _feedState = null;
        _watcher.Items = null;
        _battleStartShown = default;
        _boundBattleUiVersion = 0;
        RestoreBattleSurfaces(null, BattleInsight.Empty);
        ClearInactiveBattleWindows();
    }

    private void RestoreBattleSurfaces(BattleDisplayFrame? previous, BattleInsight previousInsight)
    {
        // 只回填控件数据，不重新开窗、执行应急动作或倒放播报正文。原错误交刷新泵重试。
        try { _battleAssist.Bind(previousInsight); }
        catch (Exception ex) { Trace($"battle-assist restore failed error={ex.GetType().Name}"); }
        try { SyncBadgeExpansion(); InvalidateBattleCards(); }
        catch (Exception ex) { Trace($"battle-card layout restore failed error={ex.GetType().Name}"); }
        try
        {
            if (ActiveBattleLineup is { IsDisposed: false, Disposing: false } lineup) BindLineup(lineup);
        }
        catch (Exception ex) { Trace($"battle-lineup restore failed error={ex.GetType().Name}"); }
        try
        {
            if (ActiveBattleReport is { IsDisposed: false, Disposing: false } report)
                BindReportSummary(report, previous);
        }
        catch (Exception ex) { Trace($"battle-summary restore failed error={ex.GetType().Name}"); }
    }

    private void BindBattleDisplay(BattleDisplayFrame next)
    {
        var previous = _battleDisplay;
        var previousItems = _watcher.Items; // 首帧之前可能是外部数据
        var previousInsight = _battleAssist.Insight;
        var snapshot = next.Snapshot;
        try
        {
            _battleDisplay = next;
            _watcher.Items = next.Counter;
            _battleAssist.Bind(next.HasRoster ? snapshot.Insight : BattleInsight.Empty);
            BindFloating();
            if (!ReferenceEquals(_battleDisplay, next)) return;
            RefreshEmergencyPopup(snapshot);
            if (!ReferenceEquals(_battleDisplay, next)) return;
            if (ActiveBattleReport is { IsDisposed: false, Visible: true } broadcast)
                BindBattleReport(broadcast, next);
            InvalidateBattleCards();
            var startedAt = snapshot.CardView.State.StartedAt;
            if (next.HasRoster && startedAt != default && startedAt != _battleStartShown)
            {
                SetStatus("开战[" + startedAt.ToString("HH:mm:ss") + "]");
                _battleStartShown = startedAt;
            }
        }
        catch
        {
            // 弹窗重入可能已完成换号。此时旧界面的回滚也必须作废。
            if (!ReferenceEquals(_battleDisplay, next)) throw;
            _battleDisplay = previous;
            _watcher.Items = previousItems;
            RestoreBattleSurfaces(previous, previousInsight);
            throw;
        }
        if (!ReferenceEquals(_battleDisplay, next)) return;
        _feedState = null;
        _boundBattleUiVersion = snapshot.Version;
    }
}
