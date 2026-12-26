using Tianji.Core.Diag;

namespace Tianji.UI;

public sealed partial class GameForm
{
    private void HideTransientOverlays(string reason)
    {
        if (IsDisposed || Disposing) return;
        bool badgeTracked = _badgeTip?.TrackedHost is not null;
        if (_badgeTip?.TrackedHost is { } host) _badgeTip.Hide(host);
        bool rifeVisible = _rifeOverlay is { IsDisposed: false, Visible: true };
        if (rifeVisible)
        {
            // 只撤呈现窗口，不在失活事件里等待补帧worker；原有轮询负责暂停/恢复流水线。
            _rifeOverlay!.Hide();
            UpdateRifeFps(false, default, 0);
        }
        if (badgeTracked || rifeVisible)
            ClientDiagnostics.Record("overlay_hidden", new { reason, badgeTracked, rifeVisible,
                ownerEnabled = Enabled, ownerVisible = Visible });
    }

    protected override void OnDeactivate(EventArgs e)
    {
        HideTransientOverlays("deactivated");
        base.OnDeactivate(e);
    }

    protected override void OnEnabledChanged(EventArgs e)
    {
        if (!Enabled) HideTransientOverlays("owner_disabled");
        base.OnEnabledChanged(e);
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        if (!Visible) HideTransientOverlays("owner_hidden");
        base.OnVisibleChanged(e);
    }
}
