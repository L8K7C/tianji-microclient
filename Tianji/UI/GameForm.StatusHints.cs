using Tianji.Core.Behavior;

namespace Tianji.UI;

public sealed partial class GameForm
{
    // 只登记明确选择的自动软提示；不是按文字匹配，更不吞失败、人工操作或恢复中消息。
    private static readonly HashSet<string> StatusHintsShown = new(StringComparer.Ordinal);
    private readonly TransientStatusNotice _transientStatusNotice = new(StatusHintsShown);

    private void ShowStatusHintOnce(string category, string text, int lifetimeMs = TransientStatusNotice.DefaultLifetimeMs)
    {
        if (IsDisposed || Disposing) return;
        if (IsHandleCreated && InvokeRequired)
        {
            try { BeginInvoke(new Action(() => ShowStatusHintOnce(category, text, lifetimeMs))); } catch { }
            return;
        }
        // 先让正在显示的等待和应急提示走完自己的生命周期，不抢占也不消耗本次提示机会。
        if ((_readyWaitHintText.Length > 0 && _status == _readyWaitHintText)
            || (_emergencyStatusText is not null && _status == _emergencyStatusText)) return;
        if (!_transientStatusNotice.TryClaim(category)) return;
        SetStatus(text);
        _transientStatusNotice.Arm(text, Environment.TickCount64, lifetimeMs);
    }

    // SetStatus在UI线程正式写入前调用；即使新消息文案相同，也属于后续消息，不可清除。
    private void CancelTransientStatusHint() => _transientStatusNotice.Cancel();

    // 由GameForm既有_tick调用；过期只清普通状态文字，不动天气、守护、对手和实时计数。
    private void ExpireStatusHints()
    {
        if (IsDisposed || Disposing) return;
        if (_transientStatusNotice.TryExpire(_status, Environment.TickCount64)) SetStatus("");
    }
}
