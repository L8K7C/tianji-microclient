using Tianji.Core.Behavior;
using Tianji.Core.Diag;

namespace Tianji.UI;

public sealed partial class GameForm
{
    // 主窗口已有的维护时钟。先完成事件绑定，再启动同一个定时器。
    private void StartMaintenanceTimer()
    {
        _tick.Tick += (_, _) =>
        {
            using var measure = _performanceWork?.Measure(UiWorkKind.MaintenanceTick) ?? default;
            ExpireStatusHints();
            UpdateRoutineShield(); // 匹配等待期间可能还没有新战斗快照。
            RefreshConnectionNotice();
            TryApplyExtremeSmooth();
            TryReturnExtremeToTheater();
            UpdateEffortBag();
            SyncOfficialSession();
            RecordBridgeContract(); // 进场稳定后按加载实例记录一次，只读。
            _ = MaintainIdleLoginAsync();
            _battleAssist.RefreshMicroCheck();
            if (Program.Config.ElementAutoManagement && _battle is { } current)
                _battleAssist.SyncElementLadderLock(current.ElementLock.Observed(current.MyUin));
            if (RefreshRifeComponentAvailability(Environment.TickCount64)) RefreshRifeTimer();
            UpdateFlashPlayback();
            if (!IsDisposed) Invalidate(TitleBarClientRect);   // 物理像素：高 DPI 下标题栏比 TitleBarH 高
            UpdateEmergencyButton();                // 战斗中显示游戏区右下角「应急」按钮（GameForm.Emergency.cs）
            var plan = _runtime?.Tick(hold: HoldAutomaticMemoryTrim());
            if (plan is { Trim: true }) ShowStatusHintOnce("memory_trim", MemoryPolicy.Describe(plan.Value) + "（内存自动优化）");
            if (!Replaying)                         // 回放助手播放中：这三个会发包/判卡，全部暂停
            {
                TryAutoRecover();
                TryAntiBanFlow();                   // 天梯后防禁赛：自动去宠物园、打完回原场景
                UpdateDelayStatus();
                UpdateReadyWaitHint();
                _battle?.DumpVisibleMarks();     // 目标印记变化写 %TEMP%mx_marks.log（核对图标有没有出来）
                TryAutoWatcherTab();                // 进天梯 / 系别等 PVP 对战：自动切到计数助手
                TryMatchGuard();                    // 匹配尚无有效回执时只记录等待
                // 诊断：每 10 秒记一次 tick 视角（_battle 是否为空、是否在战斗），排查补查不跑的问题。
                if (Environment.TickCount64 - _tickDiagAt >= 10_000)
                {
                    _tickDiagAt = Environment.TickCount64;
                    try
                    {
                        ClientTraceFiles.Tick(
                            $"{DateTime.Now:HH:mm:ss.fff} battle={(_battle is null ? "null" : "ok")} " +
                            $"inBattle={_battle?.InBattle} replay={Replaying} routine={_routineBusy} " +
                            $"scene={_battle?.Scene} ready={_battle?.SceneReady}{Environment.NewLine}");
                    }
                    catch { }
                }
                if (_battle is { InBattle: false } queryBattle)
                {
                    // 登录进场景后空闲预取本人战绩（0x0B0514）：拿到当前赛季/本人段位并交给采集器上传。
                    if (!_routineBusy) _ = queryBattle.PrewarmOwnProfileAsync();
                    queryBattle.QueryData.TrySend();
                }
            }
            TryGameRecorder();                      // 对局录屏（默认关；回放重播也录，GameForm.Video.cs）

            RetryPendingMute();
        };
        _tick.Start();
    }
}
