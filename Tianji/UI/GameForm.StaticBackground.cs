using Tianji.Core.Net;

namespace Tianji.UI;

public sealed partial class GameForm
{
    private FlashPlaybackMovie? _staticBackgroundMovie;
    private string? _staticBackgroundRequested;
    private string? _staticBackgroundPendingUrl;
    private bool _staticBackgroundSent, _staticBackgroundAccepted, _staticBackgroundStatusPending;
    private int _staticBackgroundEpoch;
    private long _staticBackgroundRetryUntil;
    private long _staticBackgroundSceneRevision = -1;

    // 维护tick只比较身份／提交已有URL；图片解码、读盘和私有缓存全部在后台一次完成。
    private void SyncStaticBackground(bool force = false)
    {
        if (_flash is null || _playbackMovie is not { ExtremeSmooth: true, PlaybackEnabled: true } movie) return;
        string id = Program.Config.ExtremeBackgroundImageId ?? "";
        if (force || !ReferenceEquals(movie, _staticBackgroundMovie) || id != _staticBackgroundRequested)
        {
            bool needsClear = ReferenceEquals(movie, _staticBackgroundMovie) && !string.IsNullOrEmpty(_staticBackgroundRequested);
            _staticBackgroundMovie = movie; _staticBackgroundRequested = id;
            _staticBackgroundPendingUrl = null; _staticBackgroundSent = _staticBackgroundAccepted = _staticBackgroundStatusPending = false;
            int epoch = ++_staticBackgroundEpoch;
            if (id.Length == 0 && !needsClear)
            { _staticBackgroundSent = true; if (force) SetStatus("已恢复默认背景"); return; }
            _staticBackgroundRetryUntil = Environment.TickCount64 + 15_000;
            _ = PrepareStaticBackgroundAsync(movie, id, epoch);
            return;
        }
        if (!_staticBackgroundSent && _staticBackgroundPendingUrl is { } url && _flash.TrySetStaticBackground(url))
        { _staticBackgroundSent = _staticBackgroundAccepted = true; _staticBackgroundStatusPending = true; }
        if (_staticBackgroundAccepted && id.Length > 0 && _battle is { } battle
            && battle.SceneRevision != _staticBackgroundSceneRevision)
        { _staticBackgroundSceneRevision = battle.SceneRevision; _staticBackgroundStatusPending = true; }
        if (!_staticBackgroundSent && _staticBackgroundPendingUrl is not null && Environment.TickCount64 >= _staticBackgroundRetryUntil)
        { _staticBackgroundSent = true; SetStatus("静态背景接口未就绪，请刷新重登后重试"); }
        if (_staticBackgroundStatusPending && _battle?.InBattle != true && _battle?.Scene != 10009
            && _flash.ReadStaticBackgroundStatus() is double status && status != 0)
        {
            _staticBackgroundStatusPending = false;
            if (status < 0) SetStatus(status == -2 ? "此场景暂不支持自定义背景，已保留原背景" : "静态背景加载失败，已保留原背景");
            else SetStatus(id.Length == 0 ? "已恢复默认背景" : "静态背景已应用");
        }
    }
    private Task PrepareStaticBackgroundAsync(FlashPlaybackMovie movie, string id, int epoch)
    {
        SetStatus("社区版不替换游戏背景");
        return Task.CompletedTask;
    }
}
