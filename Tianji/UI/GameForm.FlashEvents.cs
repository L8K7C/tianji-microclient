using Tianji.Core.Behavior;

namespace Tianji.UI;

public sealed partial class GameForm
{
    private bool _legacyCombatUiPending;

    private bool SetLegacyCombatUiPending(bool pending)
    {
        bool previous = _legacyCombatUiPending;
        _legacyCombatUiPending = pending;
        return previous;
    }

    private int _matchOptionGeneration = 1;
    private string HandleFlashExternalCall(string request)
    {
        if (!FlashExternalCall.TryParse(request, out var call) || call is null) return FlashExternalCall.NullResult;
        if (call.Method == FlashExternalCall.PlatformMethod)
            return FlashExternalCall.PlatformResult;
        if (call.Method == FlashExternalCall.LegacyCombatUiFallback)
        {
            if (!IsDisposed && IsHandleCreated && Program.Config.LegacyCombatUi48)
                SetStatus("旧版战斗界面加载失败，本次使用默认界面");
            return FlashExternalCall.NullResult;
        }
        if (call.Method == FlashExternalCall.LegacyCombatUi)
        {
            if (!SetLegacyCombatUiPending(false)) return FlashExternalCall.NullResult;
            using var file = typeof(GameForm).Assembly.GetManifestResourceStream("Tianji.LegacyCombatUi48");
            if (file is null) return FlashExternalCall.NullResult;
            var bytes = new byte[checked((int)file.Length)];
            file.ReadExactly(bytes);
            return "<string>" + Convert.ToBase64String(bytes) + "</string>";
        }
        if (call.Method == FlashExternalCall.MatchPermission)
        {
            // 0 仅停自续。只有明确的负值才取消本次按钮点击，旧桥仍按 <=0 停自续。
            if (IsDisposed || Disposing || !IsHandleCreated || SnapshotMode || Replaying ||
                _roomChangeInProgress || _resourceClosePending || _battle is not { } watcher ||
                watcher.ReplayActive || watcher.MyUin != call.Account) return "<number>0</number>";
            var config = Program.Config;
            if (watcher.ElementLock.Blocks(call.Mode, call.Account,
                config.ElementAutoManagement, config.LockLadderInElementMode))
            {
                PostStatusSafe("系别模式已锁定普通天梯，可在对战助手的进阶设置中解除。");
                return "<number>-1</number>";
            }
            if (watcher.Protection.CoolingDown(Environment.TickCount64))
            {
                PostStatusSafe("防卡换刷保护中，请稍后再匹配。");
                return "<number>-1</number>";
            }
            return config.AutoContinueMatch && !_routineBusy && watcher.CanUseMatchButtons(call.Account)
                ? $"<number>{_matchOptionGeneration}</number>" : "<number>0</number>";
        }
        if (IsDisposed || Disposing || !IsHandleCreated) return FlashExternalCall.NullResult;
        // 活动直购需要会话票据拼收银台 URL：只在 UI 线程里用一次，不保存、不写日志。
        MiniPayLink.Fields? payFields = null;
        if (call.PaymentType == 2) MiniPayLink.TryReadPayment(request, out payFields);
        try
        {
            BeginInvoke((Action)(() =>
            {
                if (IsDisposed || Disposing) return;
                // 2026-12-02：钻石/VIP 充值一律直接开官方收银台——只是打开网页，不碰战斗请求，
                // 不再受「对战模式」影响（旧逻辑默认 IsCombatMode=true，商城点充值会被拦成只出一条状态文字）。
                if (call.PaymentType == 2)
                {
                    // 活动直购：用游戏给的会话票据拼官方米大师收银台（pay.qq.com/midas/.../goods.shtml），
                    // 在内嵌 WebView2 里直接弹和网页版一样的支付窗；拼不出来才退回充值中心。
                    // 对战模式会拦截活动请求，所以直购仍要求先关闭对战模式。
                    if (Program.Config.IsCombatMode)
                    {
                        SetStatus("活动直购需要先关闭「对战模式」：基础设置里取消勾选，并重进游戏后再试。");
                        return;
                    }
                    if (MiniPayLink.TryBuildGoodsUrl(payFields, out var goodsUrl))
                        OpenInAppPayment(goodsUrl, "天机 · 活动直购", NotifyActivityPurchaseMaybeCompleted);
                    else
                        OpenInAppPayment(FlashExternalCall.DiamondRechargeUrl, "天机 · 充值中心（活动礼包请用网页版）");
                    return;
                }
                // type=0 洛克钻（商城「充值钻石」）/ type=1 VIP，两个项目在腾讯充值中心是不同入口。
                if (call.PaymentType == 1)
                    OpenInAppPayment(FlashExternalCall.VipRechargeUrl, "天机 · VIP 开通");
                else
                    OpenInAppPayment(FlashExternalCall.DiamondRechargeUrl, "天机 · 充值中心");
                return;
            }));
        }
        catch (InvalidOperationException) { }
        return FlashExternalCall.NullResult;
    }

    /// <summary>直购窗口关闭后刷新活动状态：只调用游戏自己注册的 purchaseCallBack，没有支付/票据逻辑。</summary>
    private void NotifyActivityPurchaseMaybeCompleted()
    {
        if (IsDisposed || Disposing) return;
        try
        {
            _flash?.Call("purchaseCallBack");
            SetStatus("活动直购窗口已关闭，已刷新活动状态；没到账可重进活动页看看。");
        }
        catch { }
    }
}
