using Tianji.Core.Behavior;
using Tianji.Core.Sniff;

namespace Tianji.UI;

public sealed partial class GameForm
{
    private readonly PostBattleState _postBattle = new();
    private long _vipHealFor => _postBattle.Pending?.EndedAt ?? 0;
    private long _vipHealSentAt => _postBattle.Pending?.SentAt ?? 0;

    private void OnBattleSettledForRecovery(BattleWatcher b)
    {
    }

    /// <summary>收包线程里更新状态栏：切回 UI 线程，窗口没了就丢。</summary>
    private void PostSettlementNotice(BattleWatcher battle, string status)
    {
        int generation = battle.Broadcast.Generation;
        long ended = battle.BattleEndedAt;
        PostStatusSafe(status, () => ReferenceEquals(_battle, battle) && !battle.InBattle &&
            battle.Broadcast.Generation == generation && battle.BattleEndedAt == ended);
    }

    private void PostStatusSafe(string status, Func<bool>? stillCurrent = null)
    {
        int login = _loginAttemptGeneration;
        int load = _loadGameRequest;
        try
        {
            if (!IsDisposed && IsHandleCreated) BeginInvoke(() =>
            {
                if (IsDisposed || Disposing || _windowRefreshStopped || _loginMode ||
                    login != _loginAttemptGeneration || load != _loadGameRequest || stillCurrent?.Invoke() == false) return;
                SetStatus(status);
            });
        }
        catch (InvalidOperationException) { }
    }

    private const string AutoRecoveryEnabledText = "社区版不提供会员战后自动恢复。";

    private void TryAutoRecover()
    {
    }

    private void OnVipHealRejected(BattleWatcher b)
    {
    }

    private void FinishVipHeal(BattleWatcher b)
    {
    }

    /// <summary>原地逐只发 0xB000F type=2（VIP 免费恢复 / 否则洛克贝）。「宠物恢复」按钮调用。</summary>
    private void HealTeamNow(string prefix = "宠物恢复")
    {
        if (_battle is null) return;
        if (_routineBusy || _battle.RoutineBattleLease) { SetStatus(prefix + "：请等例程结束"); return; }
        if (_battle.InBattle) { SetStatus(prefix + "：战斗中不能回血"); return; }
        var team = _battle.TeamSnapshot();
        if (team.Length == 0)
        {
            SetStatus(prefix + "：还没拿到队伍数据（重进游戏或进一次战斗）");
            return;
        }
        int sent = 0;
        foreach (var (idx, species) in team)
            if (_battle.HealPet(species, idx)) sent++;
        if (sent == 0)
        {
            SetStatus(prefix + "：发送失败（" + _battle.InjectDiag + "）");
            return;
        }
        SetStatus($"{prefix}：已请求恢复 {sent} 只（type=2）…");
        int login = _loginAttemptGeneration, load = _loadGameRequest;
        int generation = _battle.Broadcast.Generation;
        var waitingFor = _status;
        var wait = new System.Windows.Forms.Timer { Interval = 1600 };
        void CancelHealNotice(object? sender, EventArgs args)
        {
            Disposed -= CancelHealNotice;
            wait.Dispose();
        }
        Disposed += CancelHealNotice;
        wait.Tick += (_, _) =>
        {
            CancelHealNotice(this, EventArgs.Empty);
            if (IsDisposed || Disposing || _windowRefreshStopped || _loginMode || _battle is null ||
                login != _loginAttemptGeneration || load != _loadGameRequest || generation != _battle.Broadcast.Generation ||
                _battle.InBattle || _status != waitingFor) return;
            SetStatus(_battle.HealOkAt > Environment.TickCount64 - 1700
                ? prefix + "：已恢复"
                : prefix + "：失败（非 VIP 或洛克贝不足）");
        };
        wait.Start();
    }

    private void OnHospitalHeal() => _ = RunHospitalHeal();

    /// <summary>
    /// 医院回血：不在医院就先切 57（复用客户端自己的切图帧），到了再逐只发 0xB000F type=2。
    /// </summary>
    private async Task RunHospitalHeal()
    {
        var b = _battle;
        if (b is null) return;
        if (_routineBusy) { SetStatus("医院回血：已有例程在跑"); return; }

        var step = RecoveryPolicy.PlanHospital(b.InBattle, b.SceneReady, b.Scene);
        if (step == RecoveryPolicy.HospitalStep.InBattle) { SetStatus("医院回血：战斗中不能回血"); return; }
        if (step == RecoveryPolicy.HospitalStep.NoScene) { SetStatus("医院回血：还没进场景（先进一次地图）"); return; }

        _routineBusy = true;
        try
        {
            if (step == RecoveryPolicy.HospitalStep.Jump)
            {
                SetStatus($"医院回血：正在前往宠物医院（{RecoveryPolicy.HospitalScene}）…");
                if (!b.JumpRaw(RecoveryPolicy.HospitalScene))
                {
                    SetStatus("医院回血：切场景失败（客户端还没发过切图帧）");
                    return;
                }
                for (int i = 0; i < 80 && b.Scene != RecoveryPolicy.HospitalScene; i++) await Task.Delay(100);
                if (b.Scene != RecoveryPolicy.HospitalScene)
                {
                    SetStatus($"医院回血：还没到医院（当前场景 {b.Scene}）");
                    return;
                }
            }

            var team = b.TeamSnapshot();
            if (team.Length == 0)
            {
                SetStatus("医院回血：还没拿到队伍数据（重进游戏或进一次战斗）");
                return;
            }
            int sent = 0;
            foreach (var (idx, species) in team)
                if (b.HealPet(species, idx)) sent++;
            if (sent == 0)
            {
                SetStatus("医院回血：发送失败（" + b.InjectDiag + "）");
                return;
            }
            SetStatus($"医院回血：已请求恢复 {sent} 只（0xB000F type=2）…");
            await Task.Delay(1600);
            SetStatus(b.HealOkAt > Environment.TickCount64 - 1700
                ? "医院回血：已恢复"
                : "医院回血：失败（非 VIP 或洛克贝不足）");
        }
        catch (Exception ex) { SetStatus("医院回血：异常 " + ex.Message); }
        finally { _routineBusy = false; }
    }
}
