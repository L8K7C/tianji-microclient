using Tianji.Core.Combat;
using Tianji.Huiying;

namespace Tianji.UI;

public sealed partial class GameForm
{
    /// <summary>用户录制的光雪40血方案。复用自开NPC场与实例恢复单，不改技能、不牵连其他队友。</summary>
    private async Task<(string Message, bool Ok)> RunSnowFortyPressureAsync(CustomPveBattle fight,
        PressureDialog.Selection[] selected, CancellationToken ct)
    {
        var original = CustomPlanTeam();
        var goals = selected.Select(s => OneHpPetKey.Of(s.Pet)).ToArray();
        if (original.Length is < 1 or > 6 || original.Any(p => p.CatchTime == 0) || goals.Length == 0 ||
            goals.Distinct().Count() != goals.Length || goals.Any(k => !original.Any(p =>
                OneHpPetKey.Of(p) == k && SnowPressurePlan.IsTarget(p))))
            throw new InvalidOperationException("请刷新背包，并勾选需要压40血的光之雪莉。");

        var roster = new OneHpRoster(this, fight, original);
        var done = new HashSet<OneHpPetKey>();
        var refunded = new Dictionary<OneHpPetKey, TeamPet>();
        var ppNotes = new List<string>();
        string? failure = null;
        string SkillName(ushort id) => id switch
        {
            SnowPressurePlan.Blessing => "圣光祝福", SnowPressurePlan.Shadow => "残焰幻影",
            SnowPressurePlan.Emperor => "唯我独尊", SnowPressurePlan.Siphon => "灵魂虹吸", _ => "对应技能",
        };
        string ManualSkill(string pets) => pets +
            "\n请在游戏【宠物 → 技能配置】中手动配置对应技能，再重新执行；未到学习等级时请先升级或换一只辅助。";
        try
        {
            if (await roster.ResumeRecovery(ct))
                return ("已恢复上次中断任务的原阵容，请重新勾选光雪压90血。", false);
            var fresh = await roster.Read(ct);
            foreach (var goal in goals)
                if (fresh.Single(p => OneHpPetKey.Of(p) == goal).BagHp == SnowPressurePlan.TargetBagHp) done.Add(goal);

            ArchivePet[] pool = [];
            if (done.Count != goals.Length)
            {
                SetStatus("光雪压90血 · 正在收齐仓库，查找固定扣血辅助…");
                var warehouse = await roster.Warehouse(ct);
                pool = original.Select(p => new ArchivePet((uint)p.Species, CustomSpeciesLabel(p.Species), p.Level, Instance: p.CatchTime))
                    .Concat(warehouse).Where(p => p.Instance is > 0).DistinctBy(p => (p.Species, p.Instance)).ToArray();
            }
            OneHpPetKey Key(ArchivePet pet) => new((int)pet.Species, pet.Instance!.Value);
            OneHpPetKey? previousHelper = null;

            foreach (var goal in goals.Where(g => !done.Contains(g)))
            {
                ct.ThrowIfCancellationRequested();
                // 原背包满6只也能腾位；已压好的光雪和未勾选队友不参与后续场次。
                // 换下一只目标时保留刚才的辅助作过桥，先带出目标，避免临时把背包存空。
                if (previousHelper is { } bridge) await roster.Set([bridge, goal], ct);
                fight.TrackPlanRoster(await roster.Set([goal], ct));
                var target = (await roster.Read(ct)).Single(p => OneHpPetKey.Of(p) == goal);
                if (target.BagHp is null || target.BagMaxHp is null)
                    throw new InvalidOperationException("未读到光雪当前精力及上限，已停止。");
                if (target.BagHp != 0)
                {
                    if (!PressureOneHp.HasSkill(target, SnowPressurePlan.Blessing, 0))
                        throw new InvalidOperationException(ManualSkill("光之雪莉需要携带【圣光祝福】以执行录制的归零步骤。"));
                    target = await roster.EnsurePp(goal, SnowPressurePlan.Blessing, 1, ct, "光雪压90血")
                        ?? throw new InvalidOperationException("光雪【圣光祝福】PP不足，且没有可用的普通PP药，请先补好PP。");
                }

                SnowPressureHelper? helper = null;
                var missing = new HashSet<string>();
                var unavailable = new HashSet<string>();
                foreach (var candidate in pool.Where(p => SnowPressurePlan.CandidateSpecies.Contains((int)p.Species) && !goals.Contains(Key(p)))
                    .OrderBy(p => Array.IndexOf(SnowPressurePlan.CandidateSpecies.ToArray(), (int)p.Species))
                    .ThenByDescending(p => p.Level))
                {
                    var key = Key(candidate);
                    roster.Allow(key);
                    fight.TrackPlanRoster(await roster.Set([goal, key], ct));
                    var current = (await roster.Read(ct)).Single(p => OneHpPetKey.Of(p) == key);
                    var route = SnowPressurePlan.RouteFor(current, requirePp: false);
                    if (route is null)
                    {
                        missing.Add($"{CustomSpeciesLabel(key.Species)} →【{SkillName(SnowPressurePlan.ExpectedSkill(key.Species))}】");
                        continue;
                    }
                    if (!SnowPressurePlan.ValidateTarget(target, route, requirePreparationSkill: target.BagHp != 0))
                    {
                        unavailable.Add($"{route.Name}方案需要光雪精力上限至少{route.InitialBagHp}");
                        continue;
                    }
                    var prepared = await roster.EnsurePp(key, route.Skill, route.Casts, ct, "光雪压90血");
                    if (prepared is null)
                    {
                        unavailable.Add($"{CustomSpeciesLabel(key.Species)}【{route.Name}】需{route.Casts}PP，请补充普通PP药或手动补好PP");
                        continue;
                    }
                    if (prepared.BagHp is not { } helperHp || prepared.BagMaxHp is not { } helperMax ||
                        helperMax == 0 || helperHp > helperMax)
                    {
                        unavailable.Add($"未读到{CustomSpeciesLabel(key.Species)}当前精力");
                        continue;
                    }
                    if (prepared.BagHp == 0)
                    {
                        await EnsureSnowHpStockAsync(fight, [PressurePotions.ForTarget(30)![0]], ct);
                        await roster.ReviveTarget(key, ct);
                    }
                    helper = new SnowPressureHelper(prepared, route);
                    break;
                }
                if (helper is null)
                    throw new InvalidOperationException("未找到可用的固定扣血辅助。" +
                        (missing.Count == 0 ? "" : "\n" + ManualSkill(string.Join("\n", missing.Take(7)))) +
                        (unavailable.Count == 0 ? "" : "\n" + string.Join("\n", unavailable.Take(5))) +
                        (missing.Count + unavailable.Count == 0 ? "\n请准备西圣兽白鄂、元夕白鄂、西圣兽白虎、海皇波塞冬或冥焱炼狱犬等辅助。" : ""));

                var helperKey = OneHpPetKey.Of(helper.Pet);
                previousHelper = helperKey;
                var chosen = helper.Route;
                var potions = SnowPressurePlan.Potions(chosen);
                // 在压到0之前确认库存；只补购本次路线缺的普通HP药，未继续归零后才发现缺药。
                await EnsureSnowHpStockAsync(fight, potions, ct);
                fight.TrackPlanRoster(await roster.Set([goal, helperKey], ct));
                target = (await roster.Read(ct)).Single(p => OneHpPetKey.Of(p) == goal);
                TeamPet? beforeBlessing = null;
                if (target.BagHp != 0)
                {
                    beforeBlessing = target;
                    SetStatus("光雪压90血 · 执行录制的圣光祝福归零步骤…");
                    await fight.StartAsync(SnowPressurePlan.PrepBoss, ct);
                    // 圣光祝福不是自爆：只接受NPC实际结算为0，不靠技能名称推定死亡。
                    await fight.UseSkillAsync(1, goal.Species, SnowPressurePlan.Blessing, ct);
                    if (fight.Pet(1, goal.Species).Hp != 0)
                        throw new InvalidOperationException("本次NPC结算未将光雪归零，未继续用药或扣血。请检查录制方案及光雪状态。");
                    await fight.CloseOneHpAsync();
                }
                var zero = (await roster.Read(ct)).Single(p => OneHpPetKey.Of(p) == goal);
                if (!SnowPressurePlan.VerifyZeroBag(target, zero))
                    throw new InvalidOperationException("退战后未确认同一只光雪为0血，未继续用药。");
                foreach (var potion in potions)
                {
                    ct.ThrowIfCancellationRequested();
                    var before = (await roster.Read(ct)).Single(p => OneHpPetKey.Of(p) == goal);
                    SetStatus($"光雪压90血 · 准备{chosen.InitialBagHp}血，使用{potion.Name}…");
                    await fight.ApplyBagAsync(new PlanOp(PlanAction.BagItem, before.Slot, before.Species,
                        potion.ItemId, CatchTime: before.CatchTime), ct, expectedBagHp: before.BagHp);
                    var after = (await roster.Read(ct)).Single(p => OneHpPetKey.Of(p) == goal);
                    if (!SnowPressurePlan.VerifyPotion(before, after, potion))
                        throw new InvalidOperationException("用药回读与实际药效不符，已停止继续用药。");
                }
                var battleTeam = await roster.Set([helperKey, goal], ct);
                fight.TrackPlanRoster(battleTeam);
                target = battleTeam.Single(p => OneHpPetKey.Of(p) == goal);
                if (target.BagHp != chosen.InitialBagHp)
                    throw new InvalidOperationException("光雪准备血量不符，未开始扣血。");
                SetStatus($"光雪压90血 · {CustomSpeciesLabel(helperKey.Species)}【{chosen.Name}】固定扣血…");
                await fight.StartAsync(SnowPressurePlan.DrainBoss, ct);
                if (fight.State.MyGuardian != SnowPressurePlan.GuardianHp || fight.State.MySpirits.Count != 2 ||
                    fight.Pet(2, goal.Species).MaxHp != target.BagMaxHp + SnowPressurePlan.GuardianHp ||
                    !SnowPressurePlan.VerifyBattleHp(chosen, 0, fight.Pet(2, goal.Species).Hp))
                    throw new InvalidOperationException("入场精力或守护加成不是已验证的+50方案，已停止扣血。");
                for (int cast = 1; cast <= chosen.Casts; cast++)
                {
                    await fight.UseSkillAsync(1, helperKey.Species, chosen.Skill, ct);
                    if (!SnowPressurePlan.VerifyBattleHp(chosen, cast, fight.Pet(2, goal.Species).Hp))
                        throw new InvalidOperationException($"第{cast}次【{chosen.Name}】后精力与固定扣血预期不符，未追加出招。");
                }
                await fight.CloseOneHpAsync();
                var finalTarget = (await roster.Read(ct)).Single(p => OneHpPetKey.Of(p) == goal);
                if (!SnowPressurePlan.VerifyFinalBag(target, finalTarget))
                    throw new InvalidOperationException($"退战后光雪为{finalTarget.BagHp?.ToString() ?? "未知"}血，未通过裸40血验收。");
                if (beforeBlessing is not null)
                {
                    var note = await RefundSnowBlessingAsync(fight, roster, beforeBlessing, finalTarget, ct);
                    if (note is null) refunded[goal] = beforeBlessing;
                    else ppNotes.Add($"原背包{original.Single(p => OneHpPetKey.Of(p) == goal).Slot}号光雪：{note}");
                }
                done.Add(goal);
                SetStatus($"光雪压90血 · 已确认{done.Count}/{goals.Length}只，正在归还辅助…");
            }
        }
        catch (OperationCanceledException) { failure = "已停止光雪压90血。"; }
        catch (Exception error) { failure = error.Message; }
        finally
        {
            // 用户停止只取消业务步骤，清场和归还使用独立的清理时限；清场失败也要尝试安全归还。
            try { await fight.CloseOneHpAsync(); }
            catch (Exception error) { failure = (failure is null ? "" : failure + "\n") + "收尾未确认：" + error.Message; }
            try { await roster.Restore(); }
            catch (Exception error)
            {
                failure = (failure is null ? "" : failure + "\n") + "原阵容尚未恢复：" + error.Message +
                    "。恢复单已保留，下次执行【光雪压90血】会先恢复；请先核对背包。";
            }
        }
        if (failure is not null)
            return ($"已确认{done.Count}只裸40血。\n{string.Join("\n", ppNotes.Append(failure))}", false);
        using var verify = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var final = await roster.Read(verify.Token);
        if (!PressureOneHp.HasExactRoster(final, original.OrderBy(p => p.Slot).Select(OneHpPetKey.Of).ToArray()) ||
            done.Count != goals.Length || done.Any(key => !SnowPressurePlan.VerifyFinalBag(
                original.Single(p => OneHpPetKey.Of(p) == key), final.Single(p => OneHpPetKey.Of(p) == key))))
            return ("归还后精力或原队伍未通过最终核对，请检查背包。", false);
        if (refunded.Any(pair => !SnowPressurePlan.VerifyBlessingRefund(pair.Value,
            final.Single(p => OneHpPetKey.Of(p) == pair.Key))))
            return ("光雪已压到裸40血，归还后PP与出招前不符，请检查背包。", false);
        var completed = $"已完成{done.Count}只光雪压90血，已恢复原背包的宠物和顺序，并归还借出的辅助。";
        return ppNotes.Count == 0 ? (completed, true) : (completed + "\n" + string.Join("\n", ppNotes), false);
    }

    private async Task<string?> RefundSnowBlessingAsync(CustomPveBattle fight, OneHpRoster roster,
        TeamPet beforeCast, TeamPet afterPressure, CancellationToken ct)
    {
        if (SnowPressurePlan.VerifyBlessingRefund(beforeCast, afterPressure)) return null;
        var catalog = fight.Watcher.Catalog;
        if (!SnowPressurePlan.CanRefundBlessing(beforeCast, afterPressure, id => catalog?.Skill(id)?.PpMax ?? 0))
            return "无法确认PP药只会补回本次消耗的圣光祝福1点，已保留40血。";

        uint item = PressureOneHp.PpItem(await fight.ReadPressureInventoryAsync(ct));
        if (item == 0) return "没有普通PP药，圣光祝福少1点PP，已保留40血。";
        SetStatus("光雪压90血 · 补回圣光祝福1点PP…");
        await fight.ApplyBagAsync(new PlanOp(PlanAction.BagItem, afterPressure.Slot, afterPressure.Species,
            item, CatchTime: afterPressure.CatchTime), ct, expectedBagHp: SnowPressurePlan.TargetBagHp,
            expectedBagSkills: afterPressure.Skills);
        var after = (await roster.Read(ct)).Single(p => OneHpPetKey.Of(p) == OneHpPetKey.Of(afterPressure));
        if (!SnowPressurePlan.VerifyBlessingRefund(beforeCast, after))
            throw new InvalidOperationException("光雪补PP后血量或技能PP不符，请检查背包。");
        return null;
    }

    private async Task EnsureSnowHpStockAsync(CustomPveBattle fight, PressurePotion[] needed, CancellationToken ct)
    {
        uint account = fight.Watcher.MyUin;
        ushort scene = fight.Watcher.Scene;
        void Idle()
        {
            ct.ThrowIfCancellationRequested();
            if (account == 0 || !fight.Connected || !fight.CanManageBag || Replaying ||
                fight.Watcher.MyUin != account || fight.Watcher.Scene != scene)
                throw new InvalidOperationException("账号、场景或对局已变化，未继续购买药剂。");
        }
        Idle();
        var stock = await fight.ReadPressureInventoryAsync(ct);
        Idle();
        var missing = SnowPressurePlan.HpPurchases(needed, stock);
        if (missing.Count == 0) return;
        // 官方Purchase插件type=0使用buy_items、RoleDetailData.coin；绝不走钻石商城或限购接口。
        // 仅在确有缺额时创建HTTP会话，完成后释放；不保存或打印登录票据、请求URL和原始回包。
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        var client = SpiritClient(expectedUin: account, http: http)
            ?? throw new InvalidOperationException("未取得当前账号的游戏登录凭证，未购买药剂。");
        foreach (uint item in missing.Keys)
        {
            Idle();
            stock = await fight.ReadPressureInventoryAsync(ct);
            Idle();
            int quantity = SnowPressurePlan.HpPurchases(needed, stock).GetValueOrDefault(item);
            if (quantity == 0) continue;
            int before = stock.GetValueOrDefault(item);
            string name = needed.First(p => p.ItemId == item).Name;
            SetStatus($"光雪压90血 · 自动购买{name} ×{quantity}（洛克贝）…");
            Idle();
            try
            {
                // 每个缺额仅请求一次。超时、取消或库存未确认都停手，不盲目重发可能已扣款的GET。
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
                throw new InvalidOperationException($"{name}购买结果未确认，已停止且未重试。请检查药剂库存和洛克贝后再操作。", error);
            }
        }
        Idle();
        if (SnowPressurePlan.HpPurchases(needed, await fight.ReadPressureInventoryAsync(ct)).Count != 0)
            throw new InvalidOperationException("补购后所需药剂仍不足，已停止。");
        Idle();
    }
}
