namespace Tianji.Core.Pet;

/// <summary>一档培养方案：食物 / 健康 / 活力。ItemName 为空表示这一档没有道具（如「休息」）。</summary>
public sealed record SpiritTrainPlanSlot(string Slot, string? ItemName, int Type, int Index, long ItemId, int Count);

public sealed record SpiritTrainRunResult(
    bool Ok,
    string Summary,
    int Used,
    int Skipped,
    int Failed,
    SpiritTrainState? Before,
    SpiritTrainState? After,
    SpiritTrainResult? Commit,
    int Rounds = 1,
    bool RelationMatched = false,
    int TargetType = 0)
{
    public static SpiritTrainRunResult Fail(string why, SpiritTrainState? before = null) =>
        new(false, why, 0, 0, 0, before, null, null);
}

/// <summary>一轮培养的执行选项。</summary>
public sealed record SpiritTrainOptions(
    bool AutoBuy = true,
    bool AutoForget = false,
    int AddType = SpiritTrainRunner.DefaultAddType,
    int TargetType = 0,          // 0 = 不校验关系
    int? MaxRounds = 1,         // null = 自动模式按目标和服务器结果结束
    long ExpectedCatchTime = 0);

/// <summary>
/// 亲密培养一轮完整流程（手册 3.4 / 3.6）：
/// cmd=0 → 按档使用（缺货才查库存和补买）→ cmd=6 / cmd=4 → 按需复查。
/// GUI 和命令行共用这一份，避免两套逻辑分叉。
/// </summary>
public static class SpiritTrainRunner
{
    public const int DefaultAddType = 41;
    /// <summary>三项培养值的上限（实测：252 之后不再涨）。</summary>
    public const int AttrCap = 252;
    /// <summary>亲密度上限（实测满值 100）。</summary>
    public const int IntimacyCap = 100;
    private const int QuickStateRetryMs = 180;
    private const int LastStateRetryMs = 900;

    /// <summary>
    /// 完整培养：一轮或多轮。每轮结束后按 PetInfo/type 判定是否达成目标关系；
    /// 未达成且勾了自动遗忘，就 cmd=8 重置再培养下一轮。
    /// TargetType = 0 表示不校验关系，只跑一轮。
    /// </summary>
    public static async Task<SpiritTrainRunResult> RunAsync(
        SpiritTrainClient client, int petId, IReadOnlyList<SpiritTrainPlanSlot> slots,
        SpiritTrainOptions options, Action<string>? log = null, CancellationToken ct = default,
        Action<string>? report = null, Action? beforePetMutation = null,
        Func<Task<SpiritTrainClient?>>? renewLogin = null, bool loginJustConfirmed = false)
    {
        void L(string s) => log?.Invoke(s);
        bool repeat = options.AutoForget && options.TargetType > 0;
        int? maxRounds = repeat ? options.MaxRounds : 1;
        bool requireQuota = maxRounds is null;
        int used = 0, skipped = 0, failed = 0, rounds = 0;
        // 窗口的续签回调在其 UI 线程上核对账号、地图和宠物。只恢复尚未写入任何数据的首次查询。
        var first = await ReadStateAsync(client, petId, options.ExpectedCatchTime, log, ct).ConfigureAwait(renewLogin != null);
        static bool SignatureExpired(SpiritTrainState s) => !s.Ok &&
            s.Message.Contains("签名校验失败") && s.Message.Contains("时间戳超时");
        if (!loginJustConfirmed && renewLogin != null && SignatureExpired(first))
        {
            ct.ThrowIfCancellationRequested();
            var renewed = await renewLogin();
            ct.ThrowIfCancellationRequested();
            if (renewed == null || !client.UsesSameAccountAs(renewed))
                return SpiritTrainRunResult.Fail("培养已停止，本窗口未取得可用的新登录。查询宠物时游戏提示：" + first.Message, first);
            client = renewed;
            loginJustConfirmed = true;
            first = await ReadStateAsync(client, petId, options.ExpectedCatchTime, log, ct).ConfigureAwait(false);
        }
        if (loginJustConfirmed && SignatureExpired(first))
            return SpiritTrainRunResult.Fail("培养已停止，本窗口续签成功，查询宠物仍被游戏拒绝：" + first.Message
                + "。请在本窗口刷新重登。", first);
        var state = first;
        long catchTime = options.ExpectedCatchTime > 0 ? options.ExpectedCatchTime : first.CatchTime;
        SpiritTrainResult? commit = null;

        SpiritTrainRunResult Finish(bool ok, string message, bool matched = false) =>
            new(ok, message, used, skipped, failed, first, state, commit, rounds, matched, options.TargetType);

        while (true)
        {
            ct.ThrowIfCancellationRequested();
            if (ValidateState(state, petId, catchTime) is { } error)
                return Finish(false, error);
            if (options.TargetType > 0 && state.Type == options.TargetType)
            {
                string relation = SpiritRelation.NameOf(state.Type);
                return Finish(true, rounds == 0
                    ? $"当前已是「{relation}」关系。重分加点请先点「遗忘」再培养"
                    : $"已达成「{relation}」关系", matched: true);
            }
            if (requireQuota && state.Limit <= 0)
                return Finish(false, "培养已停止，游戏未返回今日培养次数上限");
            if (RemainingUses(state) == 0)
                return Finish(false, "培养已停止，今日培养次数已用完");
            if (maxRounds is { } limit && rounds >= Math.Max(1, limit))
                return Finish(false, state.Type == SpiritRelation.Friendly ? "培养失败，当前亲密度为友好"
                    : $"培养未达成「{SpiritRelation.NameOf(options.TargetType)}」，当前亲密度为{SpiritRelation.NameOf(state.Type)}");

            // A confirmed non-target relationship must be forgotten before training this pet again.
            if (repeat && state.Type != SpiritRelation.None)
            {
                report?.Invoke($"当前亲密度为{SpiritRelation.NameOf(state.Type)}，正在遗忘并继续培养");
                beforePetMutation?.Invoke();
                var reset = await client.ResetAsync(petId, catchTime, ct).ConfigureAwait(false);
                L("cmd=8 遗忘 → ok=" + reset.Ok + " msg=" + reset.Message);
                if (!reset.Ok) return Finish(false, "培养已停止，自动遗忘失败：" + reset.Message);
                var resetState = await ReadStateAsync(client, petId, catchTime, log, ct).ConfigureAwait(false);
                if (ValidateState(resetState, petId, catchTime) is { } resetError)
                    return Finish(false, resetError);
                if (resetState.Type == state.Type)
                {
                    resetState = await RetryStateAsync(client, petId, catchTime, SpiritRelation.None, log, ct).ConfigureAwait(false);
                    if (ValidateState(resetState, petId, catchTime) is { } retryError)
                        return Finish(false, retryError);
                }
                if (resetState.Type != SpiritRelation.None)
                    return Finish(false, "培养已停止，游戏尚未确认遗忘结果");
                state = resetState;
                if (requireQuota && state.Limit <= 0)
                    return Finish(false, "培养已停止，游戏未返回今日培养次数上限");
                if (RemainingUses(state) == 0) return Finish(false, "培养已停止，今日培养次数已用完");
            }

            rounds++;
            L("===== 第 " + rounds + " 轮 =====");
            report?.Invoke($"正在培养，目标为{SpiritRelation.NameOf(options.TargetType)}");
            var before = state;
            var one = await RunRoundAsync(client, petId, slots, options, before, log, ct, beforePetMutation)
                .ConfigureAwait(false);
            used += one.Used; skipped += one.Skipped; failed += one.Failed;
            commit = one.Commit;
            if (one.RelationMatched)
                return new(true, one.Summary, used, skipped, failed, first, one.After, commit, rounds, true, options.TargetType);
            state = one.After ?? state;
            if (!one.Ok) return Finish(false, one.Summary);
            if (options.TargetType <= 0) return Finish(true, one.Summary);
            if (!repeat && one.Commit is null && state.Intimacy < IntimacyCap)
                return Finish(false, one.Summary);
            if (repeat && one.Used > 0 && state.Type != options.TargetType && state.Times <= before.Times)
                return Finish(false, "培养已停止，游戏未更新今日培养次数");
            if (repeat && state.Type == SpiritRelation.None && RemainingUses(state) > 0 &&
                state.Intimacy <= before.Intimacy && !state.Attrs.Where((value, i) =>
                    i < before.Attrs.Count && value > before.Attrs[i]).Any())
                return Finish(false, "培养已停止，游戏未确认培养有进展");
        }
    }

    private static string? ValidateState(SpiritTrainState state, int petId, long catchTime)
    {
        if (!state.Ok) return "培养已停止，查询宠物失败：" + state.Message;
        if (catchTime <= 0 || state.PetId != petId || state.CatchTime != catchTime)
            return "培养已停止，无法确认是所选宠物，请重新获取背包";
        if (state.Type is < SpiritRelation.None or > SpiritRelation.Friendly)
            return "培养已停止，游戏返回了未知的亲密关系";
        return null;
    }

    private static int RemainingUses(SpiritTrainState state) =>
        state.Limit > 0 ? Math.Max(0, state.Limit - state.Times) : int.MaxValue;

    private static async Task<SpiritTrainState> ReadStateAsync(
        SpiritTrainClient client, int petId, long catchTime, Action<string>? log, CancellationToken ct)
    {
        var state = await client.QueryAsync(petId, 0, ct, catchTime).ConfigureAwait(false);
        log?.Invoke("cmd=0 → " + state.Describe());
        return state;
    }

    private static async Task<SpiritTrainState> RetryStateAsync(SpiritTrainClient client, int petId,
        long catchTime, int expectedRelation, Action<string>? log, CancellationToken ct)
    {
        // 先读取已经同步的关系。服务器较慢时仍等到原有的复查时间，只查询状态。
        long deadline = Environment.TickCount64 + LastStateRetryMs;
        await Task.Delay(QuickStateRetryMs, ct).ConfigureAwait(false);
        var state = await ReadStateAsync(client, petId, catchTime, log, ct).ConfigureAwait(false);
        if (state.Ok && (state.Type == expectedRelation || ValidateState(state, petId, catchTime) is not null))
            return state;

        int remaining = (int)Math.Clamp(deadline - Environment.TickCount64, 0, LastStateRetryMs);
        await Task.Delay(remaining, ct).ConfigureAwait(false);
        return await ReadStateAsync(client, petId, catchTime, log, ct).ConfigureAwait(false);
    }

    private static async Task<SpiritTrainRunResult> RunRoundAsync(
        SpiritTrainClient client,
        int petId,
        IReadOnlyList<SpiritTrainPlanSlot> slots,
        SpiritTrainOptions options,
        SpiritTrainState before,
        Action<string>? log,
        CancellationToken ct,
        Action? beforePetMutation)
    {
        void L(string s) => log?.Invoke(s);
        int used = 0, skipped = 0, items = 0;
        int allowance = RemainingUses(before);
        int intimacy = before.Intimacy;
        SpiritTrainRunResult Stop(string reason, SpiritTrainState? after = null) =>
            new(false, reason, used, skipped, 1, before, after, null);
        foreach (var slot in slots)
        {
            ct.ThrowIfCancellationRequested();
            if (items >= allowance || intimacy >= IntimacyCap) break;
            if (slot.Count <= 0) { L(slot.Slot + "：数量 0，跳过"); skipped++; continue; }
            if (slot.Type >= 0 && slot.Type < before.Attrs.Count && before.Attrs[slot.Type] >= AttrCap)
            {
                skipped++;
                continue;
            }
            bool noItem = string.IsNullOrEmpty(slot.ItemName);   // 「休息」等无道具档
            if (!noItem && slot.ItemId <= 0)
            {
                L(slot.Slot + "：道具「" + slot.ItemName + "」没有实测 id，跳过（禁止猜）");
                skipped++;
                continue;
            }
            if (noItem) L(slot.Slot + "：无道具档，道具编号为 0");

            // 回包只确认部分用量时，本档余量改为逐次，下一档仍可尝试批量。
            bool allowBatch = true;
            for (int i = 0; i < slot.Count && items < allowance;)
            {
                ct.ThrowIfCancellationRequested();
                int remaining = Math.Min(slot.Count - i, allowance - items);
                int requested = allowBatch && !noItem ? remaining : 1;
                beforePetMutation?.Invoke();
                var use = await client.UseItemExAsync(petId, before.CatchTime, slot.Type, slot.Index,
                    slot.ItemId, requested, ct).ConfigureAwait(false);
                if (!use.Ok && !noItem && use.Message.Trim() == "道具数量不足")
                {
                    if (!options.AutoBuy && requested == 1) { skipped++; break; }
                    int? stock = await client.QueryInventoryCountAsync(slot.ItemId, slot.Type + slot.Index, ct)
                        .ConfigureAwait(false);
                    if (stock is null)
                    {
                        var hasItem = await client.HasItemAsync(slot.ItemId, 0, ct).ConfigureAwait(false);
                        if (hasItem is null) return Stop("培养已停止，无法确认道具库存");
                        if (hasItem.Value)
                        {
                            requested = 1;
                            allowBatch = false;
                        }
                        else stock = 0;
                    }
                    if (!options.AutoBuy && stock is { } available)
                        requested = Math.Min(requested, available);
                    if (requested == 0) { skipped++; break; }
                    int needed = options.AutoBuy && stock is { } count ? Math.Max(0, remaining - count) : 0;
                    if (needed > 0)
                    {
                        ct.ThrowIfCancellationRequested();
                        var buy = await client.BuyItemsAsync(slot.ItemId, needed, ct).ConfigureAwait(false);
                        L(slot.Slot + "：buy_items " + slot.ItemId + " ×" + needed + " → ok=" + buy.Ok + " msg=" + buy.Message);
                        if (!buy.Ok) return Stop("培养已停止，自动购买失败：" + buy.Message);
                    }
                    ct.ThrowIfCancellationRequested();
                    // 已收到明确的缺货拒绝。只在库存核对或补购后补发这一次。
                    use = await client.UseItemExAsync(petId, before.CatchTime, slot.Type, slot.Index,
                        slot.ItemId, requested, ct).ConfigureAwait(false);
                }
                var attrIdx = slot.Type is >= 0 and < 3 ? slot.Type : -1;
                var attrNow = attrIdx >= 0 && use.Attrs.Count > attrIdx ? use.Attrs[attrIdx] : -1;
                L(slot.Slot + "：cmd=1 " + slot.ItemName + " type=" + slot.Type + " index=" + slot.Index +
                  " itemid=" + slot.ItemId + " num=" + requested + " [" + (i + 1) + "/" + slot.Count + "]" +
                  " → ok=" + use.Ok + " msg=" + use.Message +
                  " score=" + use.Score + " intimacy=" + use.Intimacy +
                  " attr=" + string.Join(",", use.Attrs) + " srvNum=" + use.Num +
                  (use.Ok ? "" : " raw=" + use.Raw));
                if (!use.Ok && use.Message.Trim() == "该属性已达上限") { skipped++; break; }
                if (!use.Ok) return Stop("培养已停止，道具使用失败：" + use.Message);
                if (use.Num > requested || (requested > 1 && use.Num <= 0))
                    return Stop("培养已停止，游戏未确认本次实际培养数量");
                int consumed = requested == 1 ? 1 : use.Num;
                if (consumed < requested) allowBatch = false;
                if (i == 0) used++;
                i += consumed;
                items += consumed;
                if (use.Intimacy >= 0) intimacy = use.Intimacy;

                if (attrNow >= AttrCap)
                {
                    L(slot.Slot + "：attr[" + attrIdx + "]=" + attrNow + " 已到上限 " + AttrCap + "，本档停止");
                    break;
                }
                if (use.Intimacy >= IntimacyCap)
                {
                    L(slot.Slot + "：intimacy=" + use.Intimacy + " 已满 " + IntimacyCap + "，本档停止");
                    break;
                }
            }
        }

        if (used == 0 && (before.Type != SpiritRelation.None || before.Intimacy < IntimacyCap))
            return Stop("培养已停止，本方案没有可用的培养道具");

        // 亲密度满值才分配属性。道具回包未显示满值时，先查服务端状态。
        if (intimacy < IntimacyCap)
        {
            var progress = await ReadStateAsync(client, petId, before.CatchTime, log, ct).ConfigureAwait(false);
            if (ValidateState(progress, petId, before.CatchTime) is { } progressError) return Stop(progressError, progress);
            if (progress.Intimacy < IntimacyCap)
                return new(true, $"当前亲密度 {progress.Intimacy}/{IntimacyCap}，尚未达到分配条件",
                    used, skipped, 0, before, progress, null);
        }

        ct.ThrowIfCancellationRequested();
        beforePetMutation?.Invoke();
        var commit = await client.CommitAsync(petId, before.CatchTime, options.AddType, ct).ConfigureAwait(false);
        L("cmd=6 addtype=" + options.AddType + " → ok=" + commit.Ok + " msg=" + commit.Message + " raw=" + commit.Raw);
        if (!commit.Ok) return Stop("培养已停止，亲密属性分配失败：" + commit.Message) with { Commit = commit };

        ct.ThrowIfCancellationRequested();
        var confirm = await client.ConfirmAsync(petId, before.CatchTime, ct).ConfigureAwait(false);
        L("cmd=4 确认 → ok=" + confirm.Ok + " msg=" + confirm.Message + " raw=" + confirm.Raw);
        if (!confirm.Ok) return Stop("培养已停止，关系确认失败：" + confirm.Message) with { Commit = commit };
        if (options.TargetType > 0 && confirm.RelationType == options.TargetType)
            return new(true, $"已达成「{SpiritRelation.NameOf(options.TargetType)}」关系", used, skipped, 0, before,
                null, commit, RelationMatched: true, TargetType: options.TargetType);

        var after = await ReadStateAsync(client, petId, before.CatchTime, log, ct).ConfigureAwait(false);
        if (ValidateState(after, petId, before.CatchTime) is { } error) return Stop(error, after);
        if (confirm.RelationType is { } confirmedType && after.Type != confirmedType)
        {
            after = await RetryStateAsync(client, petId, before.CatchTime, confirmedType, log, ct).ConfigureAwait(false);
            if (ValidateState(after, petId, before.CatchTime) is { } retryError) return Stop(retryError, after);
            if (after.Type != confirmedType) return Stop("培养已停止，游戏尚未同步确认的亲密关系", after);
        }
        if (after.Times <= before.Times)
            L("警告：复查 times 没有增加（" + before.Times + "→" + after.Times + "），cmd=1 可能未真正生效");

        var summary = used + "档/" + items + "次 跳" + skipped +
                      " 亲密度" + after.Intimacy + "/" + IntimacyCap +
                      " 培养值" + string.Join(",", after.Attrs) +
                      " type=" + after.Type;
        L(summary);
        return new SpiritTrainRunResult(true, summary, used, skipped, 0, before, after, commit);
    }
}
