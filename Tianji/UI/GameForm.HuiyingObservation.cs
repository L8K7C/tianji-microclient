using Tianji.Core.Replay;
using Tianji.Core.Sniff;

namespace Tianji.UI;

public sealed partial class GameForm
{
    // 只保留本人资料观察：压血/仓库读取和资料查询依赖它；回影网站与档案同步已下线。
    private readonly HuiyingObservation _huiyingObserved = new();

    private void ResetHuiyingObservation() => _huiyingObserved.Reset(CurrentGameAccount());

    private void ObserveHuiying(BattleWatcher watcher)
    {
        watcher.FrameIn += frame =>
        {
            if (watcher.ReplayActive || !watcher.SceneReady || frame.Head.Uin == 0 || frame.Head.Uin != watcher.MyUin) return;
            _huiyingObserved.Received(frame.Head.Uin, frame.Head.CmdId, frame.Body, watcher.Catalog, watcher.InBattle, frame.Head.Serial);
        };
        watcher.Tap.FrameSent += frame =>
        {
            if (watcher.ReplayActive || !watcher.SceneReady || frame.Head.Uin == 0 || frame.Head.Uin != watcher.MyUin) return;
            _huiyingObserved.Sent(frame.Head.Uin, frame.Head.CmdId, frame.Body, frame.Head.Serial);
        };
    }
}
