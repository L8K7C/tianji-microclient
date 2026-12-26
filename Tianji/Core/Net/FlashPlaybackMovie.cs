namespace Tianji.Core.Net;

// 保留窗口状态检查使用的只读契约。社区版没有修改版影片加载器。
internal interface FlashPlaybackMovie : IDisposable
{
    string PreparedSha256 { get; }
    bool PlaybackEnabled { get; }
    bool ExtremeSmooth { get; }
    Task RetireAsync();
}
