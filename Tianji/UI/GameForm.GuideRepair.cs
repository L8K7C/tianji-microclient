using Tianji.Core.Net;

namespace Tianji.UI;

public partial class GameForm
{
    private bool _guideRepairBusy;
    private bool _loadGameGuideRepair;
    private int _activeGameLoadRequest;

    // 清理本身不要求登录；这里只判定能否附带重载，未知连接不能当成空闲。
    private bool CanRepairGuideCache(bool ignoreOwnLoad = false) =>
        !IsDisposed && !Disposing && !SnapshotMode && !_resourceClosePending && !_resourceCloseVerified
        && !_roomChangeInProgress && _ticket is not null && _flash is not null && _battle is { } battle
        && battle.MyUin != 0 && battle.SceneReady
        && !battle.InBattle && !battle.RoutineBattleLease && battle.MatchRequestAt == 0
        && !_routineBusy && !RoutineSettling && !Replaying && !battle.ReplayActive
        && (ignoreOwnLoad || _gameLoadsInProgress == 0);

    private async Task RepairGuideCacheAsync()
    {
        if (_guideRepairBusy) return;
        if (IsDisposed || Disposing || SnapshotMode || _resourceClosePending || _resourceCloseVerified) return;
        var battle = _battle;
        var player = _flash;
        var ticket = _ticket;
        uint account = battle?.MyUin ?? 0;
        long scene = battle?.SceneRevision ?? 0, started = battle?.BattleStartedAt ?? 0;
        int request = _loadGameRequest;
        bool SameGame() => !IsDisposed && !Disposing && ReferenceEquals(_battle, battle)
            && ReferenceEquals(_flash, player) && ReferenceEquals(_ticket, ticket) && _loadGameRequest == request
            && battle is not null && battle.MyUin == account && battle.SceneRevision == scene && battle.BattleStartedAt == started;
        _guideRepairBusy = true;
        try
        {
            SetStatus("一键修复：正在清理已知旧版指南坏缓存，未知或占用内容保留…");
            var report = await GuideResourceBlocker.RepairLegacyAsync(); // 不经过版本网络或登录判断。
            if (IsDisposed || Disposing) return;
            string summary = report.Summary;
            Trace("guide legacy repair: " + summary);
            if (!SameGame() || !CanRepairGuideCache())
            {
                SetStatus(summary + "；本次未重载游戏，可在登录并空闲后刷新");
                return;
            }
            SetStatus(summary + "；正在安全重新载入游戏");
            await LoadGameAsync(withScene: true, guideRepair: true);
        }
        catch (Exception ex)
        {
            if (!IsDisposed && !Disposing)
                SetStatus("一键修复未完成：" + ex.GetType().Name + "；当前游戏保留，请稍后重试");
        }
        finally { _guideRepairBusy = false; }
    }
}
