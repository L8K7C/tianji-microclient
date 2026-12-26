using Tianji.Core.Combat;

namespace Tianji.UI;

public sealed partial class GameForm
{
    private async Task EnsurePressureHpStockAsync(CustomPveBattle fight, PressurePotion[] needed, CancellationToken ct)
    {
        if (needed.Length == 0) return;
        uint account = fight.Watcher.MyUin;
        ushort scene = fight.Watcher.Scene;
        void Idle()
        {
            ct.ThrowIfCancellationRequested();
            if (account == 0 || !fight.Connected || !fight.CanManageBag || Replaying ||
                fight.Watcher.MyUin != account || fight.Watcher.Scene != scene)
                throw new InvalidOperationException("账号、场景或对局已变化，未继续购买药剂");
        }
        Idle();
        var stock = await fight.ReadPressureInventoryAsync(ct);
        Idle();
        var missing = PressurePotions.Purchases(needed, stock);
        if (missing.Count == 0) return;
        // 复用光雪模式已核实的官方洛克贝buy_items通道；不保存或记录登录凭证及完整请求。
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        var client = SpiritClient(expectedUin: account, http: http)
            ?? throw new InvalidOperationException("未取得当前账号的游戏登录凭证，未购买药剂");
        foreach (uint item in missing.Keys)
        {
            Idle();
            stock = await fight.ReadPressureInventoryAsync(ct);
            Idle();
            int quantity = PressurePotions.Purchases(needed, stock).GetValueOrDefault(item);
            if (quantity == 0) continue;
            int before = stock.GetValueOrDefault(item);
            string name = needed.First(p => p.ItemId == item).Name;
            SetStatus($"自定义压血 · 自动购买{name} ×{quantity}（洛克贝）…");
            try
            {
                Idle();
                var result = await client.BuyItemsAsync(item, quantity, ct);
                Idle();
                if (!result.Ok) throw new InvalidOperationException("未收到购买成功回执");
                stock = await fight.ReadPressureInventoryAsync(ct);
                Idle();
                if (stock.GetValueOrDefault(item) != before + quantity)
                    throw new InvalidOperationException("库存增加量与购买数量不符");
            }
            catch (Exception error)
            {
                throw new InvalidOperationException($"{name}购买结果未确认，已停止且未重试。请检查库存和洛克贝。", error);
            }
        }
        Idle();
        if (PressurePotions.Purchases(needed, await fight.ReadPressureInventoryAsync(ct)).Count != 0)
            throw new InvalidOperationException("补购后药剂仍不足，已停止");
        Idle();
    }
}
