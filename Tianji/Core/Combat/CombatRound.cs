namespace Tianji.Core.Combat;

/// <summary>
/// 一个回合的编排：把「规则层推进状态 → 采集层出事件 → 展示层渲染」这三步固定成一条路径。
/// BattleWatcher（在线）和 <see cref="BattleReplay"/>（离线回归）都走这里，避免两份顺序漂移。
///
/// 顺序是硬约定（和重构前的 BattleWatcher 逐行一致）：
///   0. 音阶观察器读取回合前状态，只写独立的展示标记
///   1. ApplyRound（规则层写状态）
///   2. 回合内推断（花蕾/层岚/罡气/战况防控）
///   3. 采集层事件（只翻译）
///   4. 播报：动作行按 wire 顺序；本侧已结算的防控带出放在该侧动作之后
///   5. 回合尾推断（播报防控）+ 防控/状态两行
/// </summary>
public static class CombatRound
{
    private sealed record EntryNotice(uint Round, ReplaceSpirit Change, BuffInfo[]? CarriedBuffs)
    {
        public bool Pending;
        public bool Matches(AttackResInfo swap) => Change.Id == swap.OffenseId && Change.NewIndex == swap.SkillId &&
            (Change.OldIndex == swap.OffenseIndex || Change.NewIndex == swap.OffenseIndex);
    }

    private readonly record struct Entry(int Order, bool Mine, int OldIndex, int NewIndex,
        IReadOnlyList<BuffInfo>? Buffs = null, EntryAction Action = EntryAction.Unknown, bool ResetOnly = false,
        // 离场位同帧确实被对方击倒后的换位，才是击倒后仍然生效的驱逐；自伤阵亡只能算替补登场。
        bool Expelled = false);

    // 主动换宠的结算头报换入位；驱逐结算报离场位，两者的 skillId 都是换入位。
    private static EntryAction SwitchAction(AttackResInfo block, int leaving) =>
        block.OffenseIndex == block.SkillId ? EntryAction.Active :
        block.OffenseIndex == leaving ? EntryAction.Passive : EntryAction.Unknown;

    private static int ObservedSlot(AttackResInfo block, uint owner)
    {
        if (block.OffenseId != owner) return block.DefenseId == owner ? block.DefenseIndex : 0;
        if (block.SkillType != CombatSession.SkillTypeChangeSpirit) return block.OffenseIndex;
        return block.SkillId is >= 1 and <= 6 ? (int)block.SkillId : 0;
    }

    // 独立通知确认位号；存活宠等本轮动作块到齐再写先后手。
    private sealed class EntryNoticeHistory
    {
        public int Generation = -1;
        public readonly List<EntryNotice> Notices = new();
        public readonly HashSet<(uint Round, uint Uin, byte OldIndex, byte NewIndex)> HandledBoundaries = new();
    }
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<BattleBroadcast, EntryNoticeHistory>
        EntryNotices = new();

    /// <summary>开战：状态落地 + 播报清屏 + 规则层重置。</summary>
    public static void Start(CombatModel model, CombatRules rules, BattleBroadcast broadcast, StartResponse start,
        CombatCatalog? catalog = null)
    {
        PendingKnockouts.Remove(broadcast);
        EntryNotices.Remove(broadcast);
        model.ApplyStart(start);
        broadcast.Begin(start);
        rules.Reset();
        rules.OnBattleStart(catalog);
        rules.GuardFormula.RefreshPrisonFlame();
        rules.Delay.Begin(start.CombatType > 2 && Tianji.Core.Behavior.RecordPolicy.IsPlayer(start.CombatType, start.RivalInfo.Id));
        rules.Blood.OnBattleStart(null);   // 开战帧里没带数据表：首回合结算时再按表补全
    }

    private static bool ConfirmRoundContinuations(CombatModel model, CombatRules rules, BattleBroadcast broadcast, CombatCatalog? cat)
    {
        var counts = new SkillBlindMechanics.CountFrame();
        foreach (var carry in rules.Panlong.ConfirmContinuations())
        {
            if (!broadcast.AllowsCast(carry)) continue;
            rules.Blindness.ConfirmCarry(counts, carry.Round, carry.Order, carry.CasterUin, carry.CasterIndex,
                carry.SkillId, carry.ImplicitPhase ?? 0, cat);
            broadcast.Render(carry, model.State, cat);
        }
        foreach (var notice in rules.Continuations.ConfirmFarCloudEndings())
        {
            if (!broadcast.AllowsSettlement(notice)) continue;
            rules.Blindness.ConfirmCarry(counts, notice.Round, notice.AfterOrder, notice.OwnerUin, notice.SourceIndex,
                notice.SkillId, notice.Phase, cat);
            broadcast.RenderContinuationEffect(notice, model.State, cat);
        }
        var changes = counts.Finish();
        foreach (var change in changes) broadcast.Render(change, model.State, cat);
        var seal = rules.Seals.FinishRound(model.Round);
        if (seal is not null)
        {
            foreach (var notice in seal.Settlements)
                broadcast.RenderSealSettlement(notice, model.State, cat);
            foreach (var status in seal.Statuses)
                broadcast.QueueSealStatus(model.Round, status, model.State);
        }
        return changes.Count > 0 || seal is not null;
    }

    public static bool Ready(CombatModel model, CombatRules rules, BattleBroadcast broadcast,
        CombatCatalog? cat, long now)
    {
        bool finalized = FinishPendingKnockout(model, rules, broadcast, cat);
        broadcast.FinishPartialReport(model.State, cat);
        rules.Delay.Ready(now);
        bool blindChanged = ConfirmRoundContinuations(model, rules, broadcast, cat);
        finalized |= broadcast.FlushRoundTail();
        finalized |= broadcast.FinishInaction(model.State, cat);
        bool changed = RivalTurnDisplay.BeginRound(model.State, model.Round + 1) || finalized || blindChanged;
        bool charmChanged = model.BeginDecision(model.Round + 1);
        if (charmChanged) rules.Blood.RefreshDisplay(cat);
        changed |= charmChanged;
        // 力场到期会改变计数提示，即使本回合没有魅惑变化也必须推进并通知刷新。
        changed |= rules.Blood.BeginDecision(model.Round + 1, cat);
        changed |= rules.Photography.BeginDecision(model.Round + 1);
        changed |= rules.Computation.BeginDecision(model.Round + 1);
        changed |= rules.Crane.BeginDecision(model.Round + 1);
        changed |= rules.Garuru.BeginDecision(model.Round + 1);
        changed |= rules.Forum.BeginDecision(model.Round + 1);
        changed |= rules.Diana.BeginDecision(model.Round + 1);
        changed |= rules.FlatHealing.BeginDecision(model.Round + 1);
        changed |= rules.HealingBlock.BeginDecision(model.Round + 1);
        changed |= rules.TimedTargets.BeginDecision(model.Round + 1, cat);
        changed |= rules.HealingRateWindow.BeginDecision(model.Round + 1);
        changed |= rules.PercentageHealing.BeginDecision(model.Round + 1);
        changed |= rules.SoulChain.BeginDecision(model.Round + 1);
        changed |= rules.ImmortalSeals.BeginDecision(model.Round + 1);
        changed |= rules.FlightDance.BeginDecision(model.Round + 1);
        changed |= rules.PermanentTargets.BeginDecision(model.Round + 1);
        changed |= rules.Sea.BeginDecision(model.Round + 1);
        changed |= rules.GuardLifecycle.BeginDecision(model.Round + 1);
        changed |= rules.TwinIce.BeginDecision(model.Round + 1);
        changed |= rules.YakRage.BeginDecision(model.Round + 1);
        changed |= rules.Morpheus.Refresh(cat);
        changed |= rules.DragonSoul.Refresh(cat);
        changed |= rules.CrownGuard.BeginDecision(model.Round + 1);
        changed |= rules.TimeRewind.BeginDecision(model.Round + 1);
        changed |= rules.ShadowRewind.BeginDecision(model.Round + 1);
        changed |= rules.SandGold.BeginDecision(model.Round + 1);
        changed |= rules.ThunderAngel.BeginDecision(model.Round + 1);
        changed |= rules.Refraction.BeginDecision(model.Round + 1);
        changed |= rules.MoonFlux.BeginDecision(model.Round + 1);
        changed |= rules.FieldResources.BeginDecision(model.Round + 1);
        changed |= rules.Panlong.Refresh();
        changed |= rules.Satiety.BeginDecision(model.Round + 1);
        changed |= rules.PandoraTorrent.BeginDecision(model.Round + 1);
        changed |= rules.NightKing.RefreshDisplay(cat, model.Round + 1);
        // 入场短免疫在Ready到期时，投影可能已回退到携带被动；摘要同步，不等下一次出招。
        rules.RefreshGuardUnknownMarks();
        return changed;
    }

    /// <summary>换宠（0x0B0007）：状态落地 + 规则层联动 + 播报一行。</summary>
    public static void Switch(CombatModel model, CombatRules rules, BattleBroadcast broadcast,
        ReplaceSpirit cs, CombatCatalog? cat, long? receivedAtMs = null)
    {
        FinishPendingKnockout(model, rules, broadcast, cat);
        // 补位行属于下一轮。先交付阵亡轮的禁锢结算及状态，避免收尾被推到替补登场之后。
        if (cs.OldIndex != cs.NewIndex && rules.Seals.HasPendingRound(model.Round)
            && model.State.SideOf(cs.Id) is { } team && CombatModel.Find(team, cs.OldIndex) is { Died: true })
        {
            broadcast.FinishPartialReport(model.State, cat);
            ConfirmRoundContinuations(model, rules, broadcast, cat);
            broadcast.FlushRoundTail();
            broadcast.FinishInaction(model.State, cat);
        }
        if (cs.Id == model.MyUin && rules.Delay.MyReplacement(receivedAtMs ?? Environment.TickCount64))
            broadcast.DelayNotice(model.Round + 1, rules.Delay.Count);
        model.ApplyReplaceSpirit(cs);
        rules.OnReplace(cs);
        rules.Blood.OnReplace(cs, cat);   // 血脉标记（女帝收下场队友属性 / 充能机甲登场回合）
        bool deferText = false;
        BuffInfo[]? carriedBuffs = null;
        if (cs.OldIndex is >= 1 and <= 6 && cs.NewIndex is >= 1 and <= 6 && cs.OldIndex != cs.NewIndex &&
            (cs.Id == model.MyUin || cs.Id == model.RivalUin))
        {
            var history = EntryNotices.GetValue(broadcast, _ => new EntryNoticeHistory());
            if (history.Generation != broadcast.Generation)
            {
                history.Notices.Clear();
                history.HandledBoundaries.Clear();
                history.Generation = broadcast.Generation;
            }
            var notices = history.Notices;
            notices.RemoveAll(n => !n.Pending && n.Round < model.Round + 1);
            history.HandledBoundaries.RemoveWhere(n => n.Round < model.Round + 1);
            // 新的已确认补位有自己的边界；同一通知后重复补到type2则不能再清新宠段数。
            history.HandledBoundaries.Remove((model.Round + 1, cs.Id, cs.OldIndex, cs.NewIndex));
            var side = cs.Id == model.MyUin ? model.MySpirits : model.RivalSpirits;
            carriedBuffs = CombatModel.EntryBuffSnapshot(CombatModel.Find(side, cs.NewIndex));
            deferText = CombatModel.Find(side, cs.OldIndex) is { Id: > 0, Hp: > 0 }
                && CombatModel.Find(side, cs.NewIndex) is { Id: > 0 };
            notices.RemoveAll(n => n.Round == model.Round + 1 && n.Change.Id == cs.Id &&
                n.Change.OldIndex == cs.OldIndex && n.Change.NewIndex == cs.NewIndex);
            notices.Add(new(model.Round + 1, cs, carriedBuffs) { Pending = deferText });
        }
        broadcast.RenderSwitch(new SpiritSwitchedEvent(model.Round, cs), model.State, cat, deferText, carriedBuffs);
        foreach (var notice in rules.Blindness.OnReplace(cs, model.Round + 1))
            broadcast.Render(notice, model.State, cat);
    }

    private sealed record PendingFight(FightResult Frame, Action<string>? Trace, long? Time);
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<BattleBroadcast, PendingFight> PendingKnockouts = new();

    private static bool FinishPendingKnockout(CombatModel model, CombatRules rules, BattleBroadcast broadcast, CombatCatalog? cat)
    {
        if (!PendingKnockouts.TryGetValue(broadcast, out var pending)) return false;
        PendingKnockouts.Remove(broadcast);
        return Settle(model, rules, broadcast, pending.Frame, cat, pending.Trace, pending.Time);
    }

    // 零血后可能在同轮回满。等结算尾、换宠、决策或下一轮再确认战败。
    internal static bool Receive(CombatModel model, CombatRules rules, BattleBroadcast broadcast,
        FightResult frame, CombatCatalog? cat, Action<string>? trace, long? receivedAtMs = null)
    {
        if (frame.Round < model.Round) return false;
        if (PendingKnockouts.TryGetValue(broadcast, out var pending))
        {
            if (frame.Round < pending.Frame.Round) return false;
            if (frame.Round == pending.Frame.Round)
            {
                PendingKnockouts.Remove(broadcast);
                frame = MergePending(pending.Frame, frame);
                if (frame.CombatResInfo is null)
                {
                    PendingKnockouts.Add(broadcast, pending with { Frame = frame });
                    return true;
                }
                return Settle(model, rules, broadcast, frame, cat, trace, pending.Time);
            }
            FinishPendingKnockout(model, rules, broadcast, cat);
        }
        if (frame.CombatResInfo is null)
        {
            var cutoff = ContinuationCutoff.Read(model.State, frame, model);
            if (cutoff.Interrupted || broadcast.ShowExtras && cutoff.Defeats.Count != 0)
            {
                PendingKnockouts.Add(broadcast, new(frame, trace, receivedAtMs ?? Environment.TickCount64));
                return true;
            }
        }
        return Settle(model, rules, broadcast, frame, cat, trace, receivedAtMs, partialReport: frame.CombatResInfo is null);
    }

    private static FightResult MergePending(FightResult previous, FightResult incoming)
    {
        // 补包可能重带前包尾部。保留同包等值块的重数，只拼接两个片段的重合边界。
        static string Signature(FightBlock b) => System.Text.Json.JsonSerializer.Serialize(b);
        var left = previous.Blocks.Select(Signature).ToArray();
        var right = incoming.Blocks.Select(Signature).ToArray();
        int common = Math.Min(left.Length, right.Length);
        while (common > 0 && !left.AsSpan(left.Length - common).SequenceEqual(right.AsSpan(0, common))) common--;
        var merged = incoming.CopyMetadata();
        merged.Blocks.AddRange(previous.Blocks.Take(left.Length - common));
        merged.Blocks.AddRange(incoming.Blocks);
        return merged;
    }

    /// <summary>已对齐边界的回合结算：状态、推断与播报。</summary>
    public static bool Settle(CombatModel model, CombatRules rules, BattleBroadcast broadcast,
        FightResult result, CombatCatalog? cat, Action<string>? trace, long? receivedAtMs = null, bool partialReport = false)
    {
        // 较旧的结算不能覆盖已经应用的 HP、PP 和印记。同回合的补充结算仍然有效。
        if (result.Round < model.Round) return false;
        if (result.Round > model.Round)
        {
            broadcast.FinishPartialReport(model.State, cat);
            ConfirmRoundContinuations(model, rules, broadcast, cat);
            broadcast.FlushRoundTail();
            broadcast.FinishInaction(model.State, cat);
        }

        // ① 先用回合前 HP / 出战位逐块计算展示状态，再把服务端结算应用到模型。
        bool delayed = rules.Delay.Settle(receivedAtMs ?? Environment.TickCount64);
        int myBefore = model.MyActiveIndex, rivalBefore = model.RivalActiveIndex;
        EntryNotices.TryGetValue(broadcast, out var entryHistory);
        if (entryHistory is not null && entryHistory.Generation != broadcast.Generation)
        {
            EntryNotices.Remove(broadcast);
            entryHistory = null;
        }
        void RenderUnconfirmed(EntryNotice notice)
        {
            var cs = notice.Change;
            broadcast.RenderEntry(model.State, cs.Id == model.MyUin, cs.OldIndex, cs.NewIndex,
                notice.Round, cat, notice.CarriedBuffs ?? cs.BuffVars.ToArray(), EntryAction.Unknown, wasDead: false);
            notice.Pending = false;
        }
        if (entryHistory is not null)
            foreach (var notice in entryHistory.Notices.Where(n => n.Pending && n.Round < result.Round))
                RenderUnconfirmed(notice);
        entryHistory?.Notices.RemoveAll(n => n.Round < result.Round);
        entryHistory?.HandledBoundaries.RemoveWhere(n => n.Round < result.Round);
        var continuationFrame = broadcast.ContinuationFrame(model, result);
        broadcast.CollectStatusReceipts(model.State, result, cat);
        var summaryOpeningField = GuardSummaryEvidence.Capture(model.State, result.Round);
        rules.Continuations.ResumeAfterKnockout(result.Round);
        // 播报截断按“最终阵亡”（同包归零复活不算）；防控自身停表仍按任一次在场归零，
        // 否则同包 0→复活会被当成正常回合把镇狱/入场防控扣掉。
        HashSet<uint> interruptedGuards = continuationFrame.ReportCutoff!.Interrupted ? [model.MyUin, model.RivalUin] : [];
        var guardPauseOwners = ControlGuard.InterruptedOwners(model.State, result);
        rules.ObserveGangQiRound(result, cat);
        rules.NightKing.ObserveRound(result, cat, trace);
        rules.A101Guard.ObserveRound(result, cat, trace);
        rules.GuardFormula.ObserveRound(result, cat, trace);
        var control = rules.Continuations.ControlEvidence;
        control.Observe(continuationFrame);
        broadcast.ObserveTimedEffects(continuationFrame, model, cat,
            action => rules.Continuations.HasPriorContinuation(action, result.Round, continuationFrame), rules.NightKing.FlameLayersAt,
            interruptedGuards, rules.A101Guard.IsConfirmedPrimary, rules.GuardFormula, control);
        broadcast.CaptureGuardSources(model.State, result.Round);
        var blindFrame = rules.Blindness.PrepareRound(continuationFrame, cat, trace, control);
        rules.Photography.ObserveRound(result, cat, trace);
        rules.Computation.ObserveRound(result, cat, trace);
        rules.TigerPower.Observe(model, rules, result);
        rules.Sea.ObserveRound(result, cat, trace);
        rules.TwinIce.ObserveRound(result, cat, trace);
        rules.YakRage.ObserveRound(result, cat, trace);
        rules.Morpheus.ObserveRound(result, cat, trace);
        rules.DragonSoul.ObserveRound(result, cat, trace);
        rules.DessertGuard.ObserveRound(result, cat, trace);
        rules.CrownGuard.ObserveRound(result, cat, trace);
        rules.DawnGuard.ObserveRound(result, cat, trace);
        rules.GuardLifecycle.ObserveRound(result, cat, trace);
        rules.TimeRewind.ObserveRound(result, cat, trace);
        rules.ShadowRewind.ObserveRound(result, cat, trace);
        rules.SandGold.ObserveRound(result, cat, trace);
        rules.ThunderAngel.ObserveRound(result, cat, trace);
        rules.MoonFlux.ObserveRound(result, cat, trace);
        rules.FieldResources.ObserveRound(result, cat, trace);
        rules.Panlong.ObserveRound(continuationFrame, cat, trace);
        rules.ExplicitContinuations.ObserveRound(continuationFrame);
        rules.Continuations.ObserveRound(continuationFrame, cat,
            (action, order) => broadcast.IsTimedContinuation(result.Round, order, action),
            (action, order) => broadcast.IsTimedStart(result.Round, order, action), rules.QiYunLengthAt);
        rules.Refraction.ObserveRound(result, cat, trace, rules.Continuations.IsConfirmedContinuation);
        rules.FlightDance.ObserveRound(result, trace);
        rules.MirrorPhoenix.ObserveRound(result,
            (a, order) => rules.Blindness.HasImplicitUse(result.Round, order, a) && !rules.Blindness.StartsImplicitCycle(result.Round, order, a), trace);
        // 回血反校先读取上一轮的平波窗口，再由鹤按本轮实际行动续上或解除。
        rules.Crane.ObserveRound(continuationFrame, cat, trace,
            (a, order) => rules.Blindness.HasImplicitUse(result.Round, order, a));
        rules.Youling.ObserveRound(result, cat, trace,
            (a, order) => rules.Blindness.HasImplicitUse(result.Round, order, a)
                && !rules.Blindness.StartsImplicitCycle(result.Round, order, a));
        rules.Garuru.ObserveRound(result, cat, trace,
            (a, order) => rules.Continuations.IsConfirmedContinuation(a, order)
                || broadcast.IsTimedContinuation(result.Round, order, a)
                || rules.Blindness.HasImplicitUse(result.Round, order, a)
                && !rules.Blindness.StartsImplicitCycle(result.Round, order, a));
        rules.Diana.ObserveRound(result, cat, trace);
        rules.Satiety.ObserveRound(result, cat, trace);
        rules.SpiritLure.ObserveRound(result, cat, trace);
        rules.PandoraTorrent.ObserveRound(continuationFrame, cat, trace);
        rules.Lies.ObserveRound(result, cat, trace);
        rules.Orpheus.ObserveRound(result, cat, trace);
        rules.WuSheng.ObserveRound(result, cat);
        rules.Buds.ObserveRound(result, cat, IsCarry);
        rules.FlatHealing.ObserveRound(result, cat, trace,
            (a, order) => rules.Blindness.HasImplicitUse(result.Round, order, a),
            (a, order) => rules.Blindness.StartsImplicitCycle(result.Round, order, a), rules.Blindness.FinalPenPhase);
        rules.HealingBlock.ObserveRound(result, cat, trace,
            (a,order)=>rules.Continuations.IsConfirmedContinuation(a,order)
                ||rules.Blindness.HasImplicitUse(result.Round,order,a)&&!rules.Blindness.StartsImplicitCycle(result.Round,order,a));
        var targetMarkNotices = rules.TimedTargets.ObserveRound(result, cat, rules.Continuations.IsConfirmedContinuation);
        rules.Petals.ObserveRound(result);
        rules.Veils.ObserveRound(result, cat);
        bool IsCarry(AttackResInfo attack, int order) => rules.Continuations.IsConfirmedContinuation(attack, order)
            || broadcast.IsTimedContinuation(result.Round, order, attack);
        bool IsPriorEffect(AttackResInfo a, int order) => IsCarry(a, order)
            || rules.Blindness.HasImplicitUse(result.Round, order, a) && !rules.Blindness.StartsImplicitCycle(result.Round, order, a);
        rules.XiaoyuOutfits.ObserveRound(result, IsPriorEffect);
        rules.BraveSeeds.ObserveRound(result, cat, IsPriorEffect);
        rules.Forum.ObserveRound(result, cat, IsPriorEffect);
        rules.RedJade.ObserveRound(result, IsCarry);
        rules.Jinyao.ObserveRound(result, IsCarry);
        rules.PercentageHealing.ObserveRound(result,
            (a, order) => rules.Continuations.IsConfirmedContinuation(a, order));
        rules.HealingRateWindow.ObserveRound(result,
            (a, order) => rules.Blindness.HasImplicitUse(result.Round, order, a), broadcast.FlameReductionAt);
        rules.SoulChain.ObserveRound(result, cat, trace);
        rules.ImmortalSeals.ObserveRound(result, cat, trace);
        rules.PermanentTargets.ObserveRound(result, cat, trace,
            (a, order) => rules.Blindness.HasImplicitUse(result.Round, order, a));
        rules.Reversal.ObserveRound(result);
        var faintedOnField = new HashSet<(int Order, uint Owner, int Index)>();
        model.ApplyRound(result, cat, rules.Continuations.SkipRepeatedSongSpeed, rules.Continuations.IsPpNeutralContinuation,
            rules.Continuations.IsConfirmedContinuation, faintedOnField,
            (a, order) => IsCarry(a, order) || a.OffenseId == model.MyUin
                && model.ContinuationActions.ConfirmedOtherSkill(result.Round, a.OffenseIndex, a.SkillId)
                || rules.Blindness.HasImplicitUse(result.Round, order, a)
                && !rules.Blindness.StartsImplicitCycle(result.Round, order, a),
            rules.Continuations.IsConfirmedTorrentFinal);
        broadcast.ConfirmCoercionSeals(result);
        rules.Seals.ObserveRound(result);
        rules.Veils.Publish();
        rules.OnRound(result, cat, trace);
        rules.MoonFlux.RefreshDisplay();
        rules.Panlong.Refresh();
        rules.GuardFormula.RefreshPrisonFlame();
        rules.HealingRateWindow.Refresh();
        rules.NightKing.RefreshDisplay(cat);
        // 先结算每个防控来源，使被动带出与回合尾提示读取同一来源的实际轮次。
        rules.UpdateGuards(continuationFrame, cat, trace, guardPauseOwners);
        GuardSummaryEvidence.Observe(continuationFrame, model, rules, broadcast, summaryOpeningField);
        rules.Crane.RefreshDisplay();
        rules.Youling.RefreshDisplay();
        rules.Garuru.RefreshDisplay();
        rules.Diana.RefreshDisplay();

        // ② 采集层：本回合帧 → 事件流（只翻译）
        var events = CombatEventCollector.FromRound(result);
        bool escapedBeforeAction = result.CombatResInfo is { Finished: not 0 }
            && result.Blocks.Select(b => b.Value).OfType<AttackResInfo>()
                .FirstOrDefault(a => a.SkillType is >= 1 and <= 4)
                is { SkillType: CombatSession.SkillTypeEscape };

        // ③ 展示层：换宠行也按实际攻击块的位置插入，不能把我方登场统一提前到对方先手之前。
        var entries = new List<Entry>();
        var attacks = result.Blocks.Select(b => b.Value).OfType<AttackResInfo>().ToArray();
        bool StillBeforeNotice(EntryNotice notice)
        {
            if (notice.Round != result.Round || result.CombatResInfo is { Finished: not 0 }) return false;
            var cs = notice.Change;
            return attacks.Select(a => ObservedSlot(a, cs.Id)).All(slot => slot == 0 || slot == cs.OldIndex);
        }
        // 本帧已有能确认这条通知的主动换宠块：交给 CollectEntries 按块位置输出先后手，不能再预渲染一条无先后手的行。
        bool FrameConfirmsNotice(EntryNotice notice) => attacks.Any(a =>
            a.OffenseId == notice.Change.Id && a.SkillType == CombatSession.SkillTypeChangeSpirit && notice.Matches(a));
        // 只有本帧真的在换入位看到新宠（受招/出招位号已是新位）才预渲染登场；
        // 仍停在旧位的分包（例如先到旧位受招、换宠确认在下一包）继续等确认，避免无先后手的重复行。
        bool FrameShowsNewSlot(EntryNotice notice) => attacks.Any(a => ObservedSlot(a, notice.Change.Id) == notice.Change.NewIndex);
        if (!escapedBeforeAction)
        {
            CollectEntries(true, model.MyUin, myBefore, model.MyActiveIndex);
            CollectEntries(false, model.RivalUin, rivalBefore, model.RivalActiveIndex);
        }
        if (entryHistory is not null)
            foreach (var notice in entryHistory.Notices.Where(n => n.Pending && n.Round == result.Round
                         && !StillBeforeNotice(n) && FrameShowsNewSlot(n)).ToArray())
            {
                // 同一通知可能已被动作块消费；未被消费但本帧已由动作块推导出同侧登场行（或存在可确认的换宠块）时，
                // 不再补一条“普通切换”的重复行。0007 与换宠确认分包时只报一次带先后手的切换。
                if (FrameConfirmsNotice(notice) || entries.Any(e => e.Mine == (notice.Change.Id == model.MyUin)))
                {
                    notice.Pending = false;
                    continue;
                }
                RenderUnconfirmed(notice);
            }
        var orderedEntries = entries.OrderBy(e => e.Order).ToArray();
        int nextEntry = 0;
        int nextBlindNotice = 0;
        IReadOnlyList<SkillBlindChangedEvent> blindNotices;
        void RenderBlindThrough(int order)
        {
            while (nextBlindNotice < blindNotices.Count && blindNotices[nextBlindNotice].Order <= order)
                broadcast.Render(blindNotices[nextBlindNotice++], model.State, cat);
        }
        void CollectEntries(bool mine, uint uin, int oldIndex, int finalIndex)
        {
            if (uin == 0 || oldIndex <= 0) return;
            var spirits = mine ? model.MySpirits : model.RivalSpirits;
            EntryNotice? NoticeFor(AttackResInfo swap) =>
                entryHistory?.Notices.LastOrDefault(n => n.Round == result.Round && n.Matches(swap));
            // 通知比结算早到，当前补包仍全在旧位时，不能编造一次反向换宠。
            if (entryHistory?.Notices.Any(n => n.Pending && n.Change.Id == uin && StillBeforeNotice(n)) == true) return;
            int alreadyShownThrough = 0;
            for (int i = 0; i < attacks.Length; i++)
            {
                var swap = attacks[i];
                if (swap.OffenseId == uin && swap.SkillType == CombatSession.SkillTypeChangeSpirit &&
                    NoticeFor(swap) is { } notice && (swap.SkillId == oldIndex || notice.Pending))
                    alreadyShownThrough = i + 1;
            }
            int current = oldIndex;
            // 同帧对方攻击把离场位打到 0 才可能是击倒后的驱逐；自伤阵亡或普通补位不算。
            bool KilledByOpponent(int slot) => attacks.Any(x => x.OffenseId != 0 && x.OffenseId != uin
                && x.AttackAffects.Any(f => f.Id == uin && f.Index == slot && !f.IsPp
                    && (f.HpVar is { HitTimes: > 0, HpV: < 0, HpLeft: 0 }
                        || f.HasAllHp && slot >= 1 && slot <= f.AllSpiritsHp.Count && f.AllSpiritsHp[slot - 1] == 0)));
            // 已由待确认通知转成带先后手登场的换宠块下标：第二个按槽位推导的循环不能再从同一块推导一次。
            var noticeEntries = new Dictionary<int, int>();
            // 已播通知之前的旧位头不重播，但type2仍须在其wire位置清掉旧宠连段。
            for (int i = 0; i < alreadyShownThrough; i++)
            {
                var swap = attacks[i];
                if (swap.OffenseId == uin && swap.SkillType == CombatSession.SkillTypeChangeSpirit &&
                    swap.SkillId is >= 1 and <= 6 && CombatModel.Find(spirits, (int)swap.SkillId) is { Id: > 0 })
                {
                    var notice = NoticeFor(swap);
                    if (notice is { Pending: true })
                    {
                        entries.Add(new(i + 1, mine, notice.Change.OldIndex, (int)swap.SkillId,
                            IncomingBuffs(swap, notice.CarriedBuffs ?? notice.Change.BuffVars.ToArray()),
                            SwitchAction(swap, notice.Change.OldIndex)));
                        noticeEntries[i] = entries.Count - 1;
                        notice.Pending = false;
                        entryHistory!.HandledBoundaries.Add((result.Round, uin, notice.Change.OldIndex, notice.Change.NewIndex));
                    }
                    else entries.Add(new(i + 1, mine, notice?.Change.OldIndex ?? swap.OffenseIndex, (int)swap.SkillId,
                        ResetOnly: true));
                }
            }
            static BuffInfo[] IncomingBuffs(AttackResInfo swap, IEnumerable<BuffInfo>? notified = null) =>
                swap.AttackAffects.Where(a => a.Id == swap.OffenseId && a.Index == swap.SkillId)
                    .SelectMany(a => a.BuffVars).Concat(swap.UnaddressedEntryStatuses())
                    .Concat(notified ?? Enumerable.Empty<BuffInfo>()).ToArray();
            int lastEntry = -1;
            for (int i = alreadyShownThrough; i < attacks.Length; i++)
            {
                var attack = attacks[i];
                int observed = ObservedSlot(attack, uin);
                if (observed <= 0 || CombatModel.Find(spirits, observed) is not { Id: > 0 }) continue;
                // 这一块已经由待确认通知生成带先后手的登场行，只推进当前位，不再二次推导。
                if (noticeEntries.TryGetValue(i, out int shownEntry))
                {
                    current = observed;
                    lastEntry = shownEntry;
                    continue;
                }
                var carried = mine ? attack.CarriedEntryBuffs.Mine : attack.CarriedEntryBuffs.Rival;
                BuffInfo[]? incomingBuffs = carried;
                EntryAction action = EntryAction.Unknown;
                if (attack.OffenseId == uin && attack.SkillType == CombatSession.SkillTypeChangeSpirit)
                {
                    incomingBuffs = IncomingBuffs(attack, carried);
                    action = SwitchAction(attack, current);
                    // 先在受招位见到新宠，随后才给同一换宠块：在它首次登场的位置补全性质。
                    if (current == observed && lastEntry >= 0 && entries[lastEntry] is { Action: EntryAction.Unknown } inferred
                        && inferred.NewIndex == observed)
                    {
                        var inferredAction = SwitchAction(attack, inferred.OldIndex);
                        entries[lastEntry] = inferred with { Buffs = IncomingBuffs(attack, inferred.Buffs), Action = inferredAction,
                            Expelled = inferredAction == EntryAction.Passive && KilledByOpponent(inferred.OldIndex) };
                    }
                }
                if (current == observed) continue;
                lastEntry = entries.Count;
                entries.Add(new(i + 1, mine, current, observed, incomingBuffs, action,
                    Expelled: action == EntryAction.Passive && KilledByOpponent(current)));
                current = observed;
            }
            // 若只在最终状态看到变化，未知位置的补行放动作尾、终局行之前。
            if (finalIndex > 0 && current != finalIndex)
                entries.Add(new(int.MaxValue, mine, current, finalIndex));
        }
        var resolvedCasts = new Dictionary<int, SkillCastEvent>();
        if (!escapedBeforeAction)
        {
            foreach (var cast in events.OfType<SkillCastEvent>()) resolvedCasts.Add(cast.Order, ResolveCast(cast));
            broadcast.ConfirmReportActions(result, model.State, resolvedCasts.Values, partialReport, rules.Continuations);
        }
        else broadcast.FinishPartialReport();
        var cutoff = continuationFrame.ReportCutoff!;
        ContinuationEffectNotice[] lastingNotices=escapedBeforeAction ? [] : rules.ExplicitContinuations.EffectNotices(result.Round)
            .Concat(rules.Continuations.EffectNotices(result.Round))
            .Concat(targetMarkNotices)
            .Concat(rules.FlatHealing.PenEndings(result))
            .Concat(rules.GuardSettlementNotices(result.Round))
            .Concat(broadcast.TimedEffectNotices(result.Round))
            .Concat(rules.PandoraTorrent.EffectNotices(result.Round))
            .Concat(rules.MoonFlux.EffectNotices(result.Round).Where(n => n.SkillId != MoonFluxMechanics.Oath
                || !attacks.Where((a, i) => a.SkillId == n.SkillId && a.OffenseId == n.OwnerUin && a.OffenseIndex == n.SourceIndex
                    && broadcast.IsTimedContinuation(result.Round, i + 1, a)).Any()))
            .Concat(rules.Crane.EffectNotices(result.Round))
            .Concat(rules.Garuru.EffectNotices(result.Round)).Where(broadcast.AllowsSettlement)
            .Select(MatchSettlementReceipt).OrderBy(n=>n.AfterOrder).ToArray();
        ContinuationEffectNotice MatchSettlementReceipt(ContinuationEffectNotice notice)
        {
            if (notice.ObservedHead is not null || notice.SkillId != TimeRewindMechanics.PassiveSkill
                && !(notice.SkillId == 2997 && notice.Phase == TimedEffectBroadcastPolicy.FoxBellImplicitSettlements)) return notice;
            // 184257 R8 和 221730 R26：通知和同宠独立效果头是同一次结算，保留该头的闪避或暴击。
            var heads = attacks.Where((a, i) => a.SkillType == 5 && a.SkillId == notice.SkillId
                && a.OffenseId == notice.OwnerUin && a.OffenseIndex == notice.SourceIndex
                && cutoff.AllowsCast(i + 1, a.OffenseId, a.OffenseIndex, a.SkillId)).Take(2).ToArray();
            return heads.Length == 1 ? notice with { ObservedHead = heads[0] } : notice;
        }
        broadcast.ConfirmComboNotices(lastingNotices);
        int nextLasting=0;
        SkillCastEvent ResolveCast(SkillCastEvent cast)
        {
            var skill = rules.Blindness.WithImplicitReadout(rules.WuSheng.WithWanxiangReadout(cast));
            bool mine = cast.CasterUin == model.MyUin;
            if (cast.SkillType == 1 && cast.TargetLock == byte.MaxValue
                && cast.TargetUin == (mine ? model.RivalUin : model.MyUin)
                && (mine || cast.CasterUin == model.RivalUin)
                && BloodRules.HasAwakenedTalent(BattleState.Find(mine ? model.MySpirits : model.RivalSpirits, cast.CasterIndex), 99)
                && cat?.Skill(cast.SkillId) is { DamageType: 1 or 2 }
                && rules.BudOf(!mine, cast.TargetIndex).Harvested)
                skill = skill with { CynthiaLocksTarget = true };
            skill = rules.ExplicitContinuations.WithReadout(rules.Panlong.WithReadout(skill));
            skill = rules.Continuations.WithReadout(model.WithHolyReadout(model.WithLianYunReadout(skill)));
            return cast is { SkillId: SealMechanics.EvilWail or SealMechanics.SandTomb, SkillType: 5, HasAffects: false }
                ? skill with { SuppressContinuationCast = true }
                : skill;
        }
        if (!escapedBeforeAction)
        {
            foreach (var cast in events.OfType<SkillCastEvent>())
            {
                var resolved = resolvedCasts[cast.Order];
                if (!continuationFrame.ReportCutoff!.AllowsCast(cast.Order, cast.CasterUin, cast.CasterIndex, cast.SkillId)) continue;
                var timed = broadcast.TimedCarryPhase(resolved, model.State, out bool suppressed);
                if (suppressed || timed is null && (resolved.IsImplicitExpiry || resolved.SuppressContinuationCast
                    || TimedEffectBroadcastPolicy.IsUnnumberedSnapshot(resolved)))
                {
                    if (cast.SkillId is not (2436 or 3351))
                        blindFrame.ClassifiedHeads.Add((cast.Order, cast.CasterUin, cast.CasterIndex, cast.SkillId));
                    continue;
                }
                int phase = timed ?? (resolved.ImplicitContinuation ? resolved.ImplicitPhase ?? 0 : 0);
                rules.Blindness.ConfirmCarry(blindFrame, cast.Round, cast.Order, cast.CasterUin, cast.CasterIndex,
                    cast.SkillId, phase, cat, head: true);
            }
            foreach (var notice in lastingNotices)
                if (!notice.Permanent && !(notice.IsGuard && notice.SkillId == CombatRules.QiYunSkill))
                    rules.Blindness.ConfirmCarry(blindFrame, notice.Round, notice.AfterOrder, notice.OwnerUin,
                        notice.SourceIndex, notice.SkillId, notice.Phase, cat);
            foreach (var folded in rules.Panlong.FoldedSettlements(result.Round))
                if (cutoff.AllowsCast(folded.Order, folded.CasterUin, folded.CasterIndex, folded.SkillId))
                    rules.Blindness.ConfirmCarry(blindFrame, folded.Round, folded.Order, folded.CasterUin,
                        folded.CasterIndex, folded.SkillId, folded.ImplicitPhase ?? 0, cat);
            foreach (bool mine in new[] { true, false })
            {
                if (model.State.ActiveOf(mine) is not { Died: false } pet) continue;
                uint owner = mine ? model.MyUin : model.RivalUin;
                foreach (var guard in pet.Guards)
                {
                    if (guard.Permanent || guard.SkillId is 2997 or CombatRules.QiYunSkill
                        || guard.StartedAtRound == 0 || guard.StartedAtRound >= result.Round
                        || guard.LastSettledRound != result.Round) continue;
                    int phase = TimedEffectBroadcastPolicy.GuardPhase(guard);
                    int anchor = Array.FindLastIndex(attacks, a => a.OffenseId == owner
                        && a.OffenseIndex == pet.Index && a.SkillType is 1 or 5);
                    int order = anchor < 0 ? attacks.Length : anchor + 1;
                    if (phase > 0 && continuationFrame.ReportCutoff!.AllowsCast(order, owner, (byte)pet.Index, guard.SkillId))
                        rules.Blindness.ConfirmCarry(blindFrame, result.Round, order, owner, (byte)pet.Index,
                            guard.SkillId, phase, cat, guardFallback: true);
                }
            }
        }
        blindNotices = blindFrame.Finish();
        var defeats = cutoff.Defeats;
        var effectsOnDefeat = defeats.Count == 0 ? null : lastingNotices.Where(n => n.OnDeath)
            .ToLookup(n => (n.AfterOrder, n.OwnerUin, n.SourceIndex));
        if (effectsOnDefeat is { Count: > 0 })
            lastingNotices = lastingNotices.Where(n => !n.OnDeath).ToArray();
        lastingNotices = broadcast.OrderNoticesForDisplay(result, lastingNotices);
        void RenderLastingThrough(int order)
        {
            while(nextLasting<lastingNotices.Length&&lastingNotices[nextLasting].AfterOrder<=order)
            {
                var notice = lastingNotices[nextLasting++];
                bool ownAction = notice.AfterOrder > 0 && notice.AfterOrder <= attacks.Length
                    && attacks[notice.AfterOrder - 1] is { SkillType: 1 or 5 } anchor
                    && anchor.OffenseId == notice.OwnerUin && anchor.OffenseIndex == notice.SourceIndex;
                broadcast.RenderContinuationEffect(notice, model.State, cat, ownAction);
            }
        }
        int nextDefeat = 0;
        void RenderDefeatsThrough(int order)
        {
            while (nextDefeat < defeats.Count && defeats[nextDefeat].Order <= order)
            {
                // 全灭的战败行统一在末尾交付，让最后一条战败紧接对局结束。
                if (order != int.MaxValue && defeats[nextDefeat].Order >= cutoff.TeamDefeatOrder) break;
                var defeat = defeats[nextDefeat++];
                RenderLastingThrough(defeat.Order);
                broadcast.RenderDefeat(result.Round, defeat, model.State, cat);
                if (effectsOnDefeat is { Count: > 0 })
                    foreach (var notice in effectsOnDefeat[(defeat.Order, defeat.Uin, defeat.Index)])
                        broadcast.RenderContinuationEffect(notice, model.State, cat);
            }
        }
        void RenderEntriesThrough(int order)
        {
            while (nextEntry < orderedEntries.Length && orderedEntries[nextEntry].Order <= order)
            {
                var entry = orderedEntries[nextEntry++];
                if (entry.Order > cutoff.TeamDefeatOrder) continue;
                RenderDefeatsThrough(entry.Order - 1);
                RenderLastingThrough(entry.Order - 1);
                if (entry.ResetOnly)
                {
                    uint uin = entry.Mine ? model.MyUin : model.RivalUin;
                    var boundary = (result.Round, uin, (byte)entry.OldIndex, (byte)entry.NewIndex);
                    // 在真实wire边界只处理一次；同回合补帧重带旧type2时保留新宠已建立的连段。
                    if (entryHistory is null || entryHistory.HandledBoundaries.Add(boundary))
                        broadcast.ResetEntryContinuation(uin);
                }
                else broadcast.RenderEntry(model.State, entry.Mine, entry.OldIndex, entry.NewIndex,
                    result.Round, cat, entry.Buffs, entry.Action, entry.Order == int.MaxValue ? null :
                    faintedOnField.Contains((entry.Order, entry.Mine ? model.MyUin : model.RivalUin, entry.OldIndex)),
                    entry.Expelled);
            }
        }
        using var panelOrder = broadcast.BeginPanelOrder();
        foreach (var ev in events)
            if (!escapedBeforeAction && ev is not RoundEndedEvent)
            {
                int order = ev switch { SkillCastEvent skillHead => skillHead.Order, BattleItemUsedEvent item => item.Order, _ => 0 };
                if (order > 0)
                {
                    RenderEntriesThrough(order);
                    RenderDefeatsThrough(order - 1);
                    RenderLastingThrough(order - 1);
                    RenderBlindThrough(order - 1);
                }
                if (ev is SkillCastEvent cast)
                {
                    var skill = resolvedCasts[cast.Order];
                    // 214902：披甲同一招打倒相邻队友并锁强，先交付这次新阵亡的队友。
                    bool lockAfterAllyDefeat = skill is { SkillId: TimedEffectBroadcastPolicy.LionArmor, SkillType: 1, TargetLock: byte.MaxValue }
                        && defeats.Any(d => d.Order == cast.Order && d.Uin == cast.CasterUin && !d.OnField
                            && Math.Abs(d.Index - cast.CasterIndex) == 1);
                    broadcast.Render(rules.Garuru.WithAxeLimitReadout(skill), model.State, cat,
                        lockAfterAllyDefeat ? RenderDefeatsThrough : null);
                    broadcast.QueueSkillReleases(cast);
                    foreach (var folded in rules.Blindness.FoldedSettlements(result.Round, cast.Order))
                        broadcast.Render(folded, model.State, cat);
                    RenderBlindThrough(cast.Order);
                }
                else broadcast.Render(ev, model.State, cat);
            }
        if (!escapedBeforeAction) RenderEntriesThrough(int.MaxValue);
        if (!escapedBeforeAction)
        {
            RenderLastingThrough(int.MaxValue);
            RenderBlindThrough(int.MaxValue);
            foreach (var folded in rules.Panlong.FoldedSettlements(result.Round))
                broadcast.Render(folded, model.State, cat);
        }
        bool teamDefeated = continuationFrame.ReportCutoff!.TeamDefeated;
        bool finished = broadcast.ObserveInaction(model.State, result);
        // 战败行要等同一出手的面板结算按技能位排好再追加；否则先落的战败会把队列提前冲掉。
        if (!teamDefeated) broadcast.FinishPanelAction(model.State, cat);
        else broadcast.FinishInaction(model.State, cat); // 存活一方的异常先交付，致死异常仍紧贴对应战败。
        RenderDefeatsThrough(int.MaxValue);
        if (delayed && !teamDefeated) broadcast.DelayNotice(result.Round, rules.Delay.Count);
        // ④ 回合尾：防控/状态两行
        // 主动逃跑不产生新的在线带出；基础回放仍输出已结算的防控读数。
        if (!teamDefeated && (!escapedBeforeAction || !broadcast.ShowExtras))
            broadcast.RenderRoundTail(model.State, cat, immediateConfirmed: true);
        if (finished && !teamDefeated) broadcast.FinishInaction(model.State, cat);
        foreach (var ev in events)
            if (ev is RoundEndedEvent)
                broadcast.Render(ev, model.State, cat);
        if (result.CombatResInfo is { Finished: not 0 })
        {
            if (rules.Delay.Snapshot.Active && rules.Delay.Count > 0)
                broadcast.DelaySummary(rules.Delay.Count);
            rules.Delay.Stop();
        }
        rules.SettlementObserver?.Invoke(result);
        return true;
    }
}
