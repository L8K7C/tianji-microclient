namespace Tianji.UI;

public sealed partial class GameForm
{
    private bool WatcherPageVisible => NingguangEnabled || _activeTab == WatcherTab
        && !(_compactUi && _compactPage == "其他功能");
    private int BadgeExtraHeight => WatcherPageVisible ? _watcher.ExtraHeight : 0;
    private int _appliedBadgeExtraHeight = -1;

    private void SyncBadgeExpansion()
    {
        int extra = WatcherView.RequiredExtraHeight(_watcher.Items);
        bool cardsChanged = extra != _watcher.ExtraHeight;
        _watcher.ExtraHeight = extra;
        // 卡片保留固定高度；只有当前计数页使用这段空间。切页不能因卡高没变而跳过重排。
        if (_appliedBadgeExtraHeight != BadgeExtraHeight) ApplyToolbarFold();
        if (cardsChanged)
        {
            _chrome.Invalidate();
            _extSurface?.Invalidate();
        }
    }

    private void ResizeBadgeSurfaces()
    {
        _appliedBadgeExtraHeight = BadgeExtraHeight;
        _chrome.Height = ChromePixelHeight;
        ResizeParallelSurface();
    }
}
