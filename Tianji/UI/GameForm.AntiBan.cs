using Tianji.Core.Behavior;
using Tianji.Core.Diag;
using Tianji.Core.Sniff;

namespace Tianji.UI;

/// <summary>
/// 天梯后防禁赛的场景导航。玩家在宠物园手动开始野怪战，同一场确认结算后才安排返回。
/// </summary>
public sealed partial class GameForm
{
    private enum AntiBanPhase { Idle, PendingJump, WaitingForGarden, Arrived, Fighting, PendingBack, WaitingForReturn }

    private const int AntiBanSceneTimeoutMs = 8000;
    private const int AntiBanWildWaitMs = 300000;

    private AntiBanPhase _antiBanPhase;
    private BattleWatcher? _antiBanWatcher;
    private BattleNavigationState _antiBanAnchor;
    private long _antiBanDue;
    private ushort _antiBanReturn;
    private ushort _antiBanGarden;
    private long _antiBanAskedBattle;

    private void ResetAntiBanFlow()
    {
        _antiBanPhase = AntiBanPhase.Idle;
        _antiBanWatcher = null;
        _antiBanAnchor = default;
        _antiBanDue = 0;
        _antiBanReturn = _antiBanGarden = 0;
        // 保留 _antiBanAskedBattle，关闭再开启不重复询问同一局。
    }

    private void TryAntiBanFlow()
    {
        var cfg = Program.Config;
        var b = _battle;
        if (!cfg.AntiBanAfterLadder || b is null || Replaying || _routineBusy)
        {
            ResetAntiBanFlow();
            return;
        }

        var state = b.CaptureBattleNavigation();
        if (_antiBanPhase != AntiBanPhase.Idle &&
            (!ReferenceEquals(b, _antiBanWatcher) || !state.SameSession(_antiBanAnchor) || state.Scene == 0))
        {
            EndAntiBan(state, "session_changed");
            return;
        }

        long now = Environment.TickCount64;
        switch (_antiBanPhase)
        {
            case AntiBanPhase.Idle:
            {
                if (b.Protection.BlockAfterBattle(now)) return;
                if (!state.Settled || !state.CanNavigate || state.Scene == cfg.AntiBanWildScene ||
                    !RecoveryPolicy.IsLadderOrFree(b.LastCombatType, b.LastRivalId, b.LastBattleByRoutine)) return;
                if (b.BattleStartedAt != 0 && b.BattleStartedAt == _antiBanAskedBattle) return;
                // 别在胜利/结算界面上弹：等玩家点完「恢复/知道了」、客户端重新收到场景帧之后再问。
                if (b.BattleEndedAt == 0 || now - b.BattleEndedAt < 2000) return;
                if (b.LastSceneFrameAt <= b.BattleEndedAt) return;
                _antiBanAskedBattle = b.BattleStartedAt;
                // 2026-11-20 用户要求：加「本次不再提醒」，下次重开天机恢复提醒。
                if (_antiBanMutedThisRun) return;
                var ask = GameDialog.ShowChoice(this, GameArea,
                    "久坐不出，易被视作怠战。\n" +
                    "往宠物园觅一野怪，可解此虑；\n" +
                    "归途自便，不再迁往剧场。",
                    "天机 · 防禁赛",
                    [("前往", DialogResult.Yes), ("稍后", DialogResult.No), ("本次不再提醒", DialogResult.Ignore)]);
                if (ask == DialogResult.Ignore)
                {
                    _antiBanMutedThisRun = true;
                    SetStatus("防禁赛：本次已不再提醒（重开天机后恢复）");
                    return;
                }
                if (ask != DialogResult.Yes)
                {
                    SetStatus("防禁赛：已跳过（下次打完天梯再提醒）");
                    return;
                }
                // 对话框有消息循环，关闭时可能已切图或开始了另一场。
                if (ReferenceEquals(b, _battle) && _antiBanPhase == AntiBanPhase.Idle && cfg.AntiBanAfterLadder &&
                    !Replaying && !_routineBusy && b.CaptureBattleNavigation().CanNavigateFrom(state))
                    BeginAntiBan(b, state, cfg.AntiBanWildScene, Environment.TickCount64 + 800);
                break;
            }
            case AntiBanPhase.PendingJump:
                SendAntiBanJump(b, state, _antiBanGarden, AntiBanPhase.WaitingForGarden, now);
                break;
            case AntiBanPhase.WaitingForGarden:
            {
                if (state.SceneReady && state.Scene == _antiBanGarden)
                {
                    _antiBanPhase = AntiBanPhase.Arrived;
                    _antiBanDue = now + AntiBanWildWaitMs;
                    RecordAntiBan(state, "garden_arrived");
                    if (!state.InBattle && !state.OpeningPending) SetStatus("已到宠物园：点一只野怪开战，最多等 5 分钟");
                    goto case AntiBanPhase.Arrived;
                }
                WaitForAntiBanScene(state, now);
                return;
            }
            case AntiBanPhase.Arrived:
            {
                if (state.IsNewWildBattle(_antiBanAnchor, _antiBanGarden))
                {
                    _antiBanAnchor = state;
                    _antiBanPhase = AntiBanPhase.Fighting;
                    RecordAntiBan(state, "wild_started");
                    goto case AntiBanPhase.Fighting;
                }
                if (state.Scene != _antiBanGarden || state.InBattle || !state.SameBattle(_antiBanAnchor))
                    EndAntiBan(state, "garden_context_changed");
                else if (now >= _antiBanDue)
                {
                    // 等玩家点怪期间可能恰好有开战请求，超时也不能和它抢场景。
                    _antiBanAnchor = state;
                    _antiBanPhase = AntiBanPhase.PendingBack;
                    _antiBanDue = now;
                    goto case AntiBanPhase.PendingBack;
                }
                break;
            }
            case AntiBanPhase.Fighting:
            {
                if (!state.IsSameWildBattle(_antiBanAnchor))
                {
                    EndAntiBan(state, "wild_interrupted");
                    return;
                }
                if (state.InBattle) return;
                _antiBanPhase = AntiBanPhase.PendingBack;
                _antiBanDue = now + 5000;
                RecordAntiBan(state, "wild_settled");
                break;
            }
            case AntiBanPhase.PendingBack:
                if (state.CanNavigateFrom(_antiBanAnchor) && state.Scene == _antiBanReturn)
                    EndAntiBan(state, "already_home");
                else if (_antiBanReturn == TheaterSceneId)
                    // 2026-11-20 用户要求：打完野怪不再自动切回大剧院，就地结束，玩家自己决定去哪。
                    EndAntiBan(state, "return_skipped_theater", "防禁赛：已完成，不再自动切回大剧院");
                else
                    SendAntiBanJump(b, state, _antiBanReturn, AntiBanPhase.WaitingForReturn, now);
                break;
            case AntiBanPhase.WaitingForReturn:
            {
                if (state.SceneReady && state.Scene == _antiBanReturn)
                {
                    bool sameBattle = state.SameBattle(_antiBanAnchor) && state.CanNavigate;
                    EndAntiBan(state, sameBattle ? "return_arrived" : "return_arrived_after_opening",
                        sameBattle ? "已回到原场景" : null);
                }
                else
                    WaitForAntiBanScene(state, now);
                break;
            }
        }
    }

    /// <summary>本次运行不再提醒防禁赛；重开客户端自动恢复（不落盘）。</summary>
    private bool _antiBanMutedThisRun;

    private void StartAntiBanNow()
    {
        var b = _battle;
        if (b is null) { SetStatus("请先进入游戏场景"); return; }
        var state = b.CaptureBattleNavigation();
        if (state.InBattle || state.OpeningPending) { SetStatus("当前正在匹配或战斗，暂缓切场景"); return; }
        if (!state.CanNavigate) { SetStatus("请先进入游戏场景"); return; }
        if (Replaying || _routineBusy || _antiBanPhase != AntiBanPhase.Idle) return;
        BeginAntiBan(b, state, Program.Config.AntiBanWildScene, Environment.TickCount64);
    }

    private void BeginAntiBan(BattleWatcher watcher, BattleNavigationState state, ushort garden, long due)
    {
        _antiBanWatcher = watcher;
        _antiBanAnchor = state;
        _antiBanReturn = state.Scene;
        _antiBanGarden = garden;
        bool alreadyThere = state.Scene == garden;
        _antiBanPhase = alreadyThere ? AntiBanPhase.Arrived : AntiBanPhase.PendingJump;
        _antiBanDue = alreadyThere ? due + AntiBanWildWaitMs : due;
        RecordAntiBan(state, "started");
        SetStatus(alreadyThere ? "已在宠物园：点一只野怪开战" : "防禁赛：正在去宠物园…");
    }

    private void SendAntiBanJump(BattleWatcher watcher, BattleNavigationState state, ushort destination,
        AntiBanPhase waiting, long now)
    {
        if (!state.CanNavigateFrom(_antiBanAnchor))
        {
            EndAntiBan(state, "jump_cancelled");
            return;
        }
        if (now < _antiBanDue) return;
        if (now >= _antiBanDue + AntiBanSceneTimeoutMs)
        {
            EndAntiBan(state, "jump_timed_out", "场景切换等待超时，可手动切图");
            return;
        }
        if (!watcher.IdleForInject) return;
        if (!watcher.TryJumpForAntiBan(_antiBanAnchor, destination))
        {
            var latest = watcher.CaptureBattleNavigation();
            EndAntiBan(latest, "jump_refused", latest.CanNavigateFrom(_antiBanAnchor) ? "切换场景失败，可手动切图" : null);
            return;
        }
        _antiBanPhase = waiting;
        _antiBanDue = now + AntiBanSceneTimeoutMs;
        RecordAntiBan(state, "jump_sent");
        if (waiting == AntiBanPhase.WaitingForReturn) SetStatus("正在返回原场景，等待确认…");
    }

    private void WaitForAntiBanScene(BattleNavigationState state, long now)
    {
        if (!state.CanNavigateFrom(_antiBanAnchor)) EndAntiBan(state, "arrival_cancelled");
        else if (now >= _antiBanDue) EndAntiBan(state, "arrival_timed_out", "场景切换未确认，可手动切图");
    }

    private void EndAntiBan(BattleNavigationState state, string reason, string? status = null)
    {
        RecordAntiBan(state, reason);
        ResetAntiBanFlow();
        if (status is not null) SetStatus(status);
    }

    private void RecordAntiBan(BattleNavigationState state, string step) =>
        ClientDiagnostics.Record("anti_ban_flow", ClientDiagnostics.Fields(("step", step), ("phase", _antiBanPhase.ToString()),
            ("scene", state.Scene), ("garden", _antiBanGarden), ("returnScene", _antiBanReturn),
            ("generation", state.Generation), ("expectedGeneration", _antiBanAnchor.Generation),
            ("inBattle", state.InBattle), ("openingPending", state.OpeningPending), ("settled", state.Settled)));
}
