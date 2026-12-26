using Tianji.Core.Sniff;
namespace Tianji.UI;
public sealed partial class GameForm
{
    // 例程不再查询或改动会员自动恢复设置。
    private sealed class RoutineVipPause
    {
        public RoutineVipPause(GameForm host, BattleWatcher battle) { }
        public Task PauseAsync() => Task.CompletedTask;
        public Task<string?> RestoreAsync() => Task.FromResult<string?>(null);
    }
}
