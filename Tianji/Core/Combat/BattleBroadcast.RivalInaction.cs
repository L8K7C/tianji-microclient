namespace Tianji.Core.Combat;

public sealed partial class BattleBroadcast
{
    private sealed class InactionSide(int openingSlot, bool wasSealed)
    {
        internal readonly int OpeningSlot = openingSlot;
        internal readonly bool WasSealed = wasSealed;
        internal bool HasAction;
        internal int BeforeOpponent, SealRemaining;
        internal byte NewSealSlot;
        internal bool OpeningPetStillActive, UsedItem, Defeated;
        internal SpiritState? ShirleyUsingItem;
    }

    [Flags]
    private enum StatusReceipt { Applied = 1, Tick = 2, Released = 4 }
    private readonly record struct SkillStatusRelease(string Release, string? Application);

    private sealed class RoundInaction(uint round, BattleState state)
    {
        internal readonly uint Round = round;
        internal readonly InactionSide Mine = new(state.MyActiveIndex, HasGenericSeal(state.MyActive));
        internal readonly InactionSide Rival = new(state.RivalActiveIndex, HasGenericSeal(state.RivalActive));
        internal readonly Dictionary<(bool Mine, byte Slot, byte Buff), StatusReceipt> Statuses = [];
        internal readonly Dictionary<(bool Mine, byte Slot, byte Buff), bool> Sources = [];
        internal readonly List<((bool Mine, byte Slot, byte Buff) Target, bool AppliedByMine)> InstantStatusReleases = [];
        internal readonly HashSet<(bool Mine, byte Slot, byte Buff)> Removed = [];
        internal readonly Dictionary<int, List<SkillStatusRelease>> ReleasesByOrder = [];
        internal readonly List<(SettlementSource Skill, SkillStatusRelease Status)> PendingReleases = [];
        internal readonly Dictionary<SettlementSource, int> SkillLines = [];
        internal List<(int Slot, string Text, TextRange Count, TextRange StatusSuffix, OrderSlot Order)>? ItemSettlements;
        internal InactionSide Source((bool Mine, byte Slot, byte Buff) key) =>
            Sources.GetValueOrDefault(key, !key.Mine) ? Mine : Rival;
        internal readonly HashSet<(bool Mine, byte Slot)> Fallen = [];
        internal readonly List<SealMechanics.Status> SealStatuses = [];
        internal bool EmptyPpOnly = state.RivalActive is { PpKnown: true } rival && rival.Pps.All(pp => pp == 0) && !HasBlockingStatus(rival);
        internal bool ObservedTurn, Escaped, Closed;
    }

    private RoundInaction? _roundInaction;
    private readonly Dictionary<(bool Mine, byte Slot, byte Buff), bool> _statusAppliers = [];

    // 束缚只减速。其余控制异常可能阻止出招，不能断定只是空 PP 挂机。
    internal static bool HasBlockingStatus(SpiritState? pet) =>
        pet?.Buffs.Any(b => b.Id != 13 && BuffNames.IsControl(b.Id)) == true;

    private static bool HasGenericSeal(SpiritState? pet) =>
        pet is { SealTurns: > 0, SealManagedByRules: false };

    private static bool HardControl(byte id) => id is 1 or 4 or 8;
    private static bool SoftControl(byte id) => id is 2 or 11;
    private static string DamageStatus(byte id) => id switch
    {
        3 => "烧伤了", 5 => "中毒了", 6 => "中了剧毒", 10 => "被诅咒了", _ => ""
    };
    private static string ConfirmedStatus(byte id, StatusReceipt receipt)
    {
        if (receipt.HasFlag(StatusReceipt.Applied))
            return DamageStatus(id) is { Length: > 0 } damage ? damage : $"陷入[{BuffNames.Status(id)}]状态";
        if (receipt.HasFlag(StatusReceipt.Released)) return BuffNames.Status(id) + "状态解除。";
        return DamageStatus(id);
    }

    // 读结算前的存活状态；同一帧内用致死块的位置区分致死的异常和死后的空回执。
    internal void CollectStatusReceipts(BattleState state, FightResult frame, CombatCatalog? cat)
    {
        if (!ShowExtras || frame.Round == 0 || state.RivalUin == 0 || state.RivalUin == state.MyUin) return;
        if (_roundInaction?.Round != frame.Round)
        {
            _roundInaction = new(frame.Round, state);
            foreach (var key in _statusAppliers.Keys.ToArray())
                if (BattleState.Find(key.Mine ? state.MySpirits : state.RivalSpirits, key.Slot) is not { Died: false } pet ||
                    !pet.Buffs.Any(b => b.Id == key.Buff))
                    _statusAppliers.Remove(key);
        }
        var turn = _roundInaction;
        if (turn.Closed) return;
        turn.ReleasesByOrder.Clear();
        int blockNumber = 0, attackOrder = 0;
        void Record(uint owner, byte slot, byte id, StatusReceipt receipt, uint? caster = null)
        {
            bool mine = owner == state.MyUin;
            if ((!mine && owner != state.RivalUin) || owner == 0 || slot is < 1 or > 6) return;
            var pet = BattleState.Find(mine ? state.MySpirits : state.RivalSpirits, slot);
            if (pet is not { Id: > 0, Died: false } || frame.ReportCutoff?.Defeats.Any(d =>
                d.Uin == owner && d.Index == slot && (d.Block < blockNumber ||
                    d.Block == blockNumber && receipt != StatusReceipt.Tick)) == true) return;
            var key = (mine, slot, id);
            if (receipt == StatusReceipt.Applied && caster.HasValue)
            {
                turn.Removed.Remove(key);
                _statusAppliers[key] = caster.Value == state.MyUin;
            }
            var previous = turn.Statuses.GetValueOrDefault(key);
            bool alreadyApplied = previous.HasFlag(StatusReceipt.Applied);
            if (receipt == StatusReceipt.Released && alreadyApplied)
            {
                // 已收到同一只宠的施加和解除。留住两条，后续重新施加时也能照常播报。
                bool appliedByMine = turn.Sources[key];
                turn.Statuses.Remove(key);
                previous = 0;
                if (!caster.HasValue || appliedByMine == (caster.Value == state.MyUin))
                {
                    turn.InstantStatusReleases.Add((key, appliedByMine));
                    turn.Removed.Add(key);
                    _statusAppliers.Remove(key);
                    return;
                }
            }
            if (receipt == StatusReceipt.Released && caster.HasValue)
            {
                if (!turn.Removed.Add(key)) return;
                if (!turn.ReleasesByOrder.TryGetValue(attackOrder, out var messages))
                    turn.ReleasesByOrder.Add(attackOrder, messages = []);
                var team = mine ? state.MySpirits : state.RivalSpirits;
                string who = $"{(mine ? "我方" : "对方")}{slot}宠“{PetName(team, slot, cat)}”";
                messages.Add(new(who + ConfirmedStatus(id, StatusReceipt.Released),
                    alreadyApplied ? who + ConfirmedStatus(id, StatusReceipt.Applied) : null));
                if (DamageStatus(id).Length == 0) previous &= ~StatusReceipt.Tick;
                previous &= ~StatusReceipt.Released;
                if (previous == 0) turn.Statuses.Remove(key);
                else turn.Statuses[key] = previous;
                _statusAppliers.Remove(key);
                return;
            }
            if (turn.Removed.Contains(key)) return;
            turn.Sources[key] = _statusAppliers.GetValueOrDefault(key, !mine);
            turn.Statuses[key] = previous | receipt;
        }
        foreach (var block in frame.Blocks)
        {
            blockNumber++;
            if (block.Value is AttackResInfo or BuffAffect) turn.ObservedTurn = true;
            // 道具和逃跑单独记录，异常来源仍从技能和换宠块读取。
            if (block.Value is AttackResInfo a)
            {
                attackOrder++;
                if (a.SkillType == CombatSession.SkillTypeEscape) turn.Escaped = true;
                if (a.SkillType == CombatSession.SkillTypeUseItem)
                {
                    turn.Mine.UsedItem |= a.OffenseId == state.MyUin;
                    turn.Rival.UsedItem |= a.OffenseId == state.RivalUin;
                    bool itemMine = a.OffenseId == state.MyUin;
                    if ((itemMine || a.OffenseId == state.RivalUin)
                        && BattleState.Find(itemMine ? state.MySpirits : state.RivalSpirits, a.OffenseIndex) is { Id: A101GuardMechanics.Species } shirley)
                        (itemMine ? turn.Mine : turn.Rival).ShirleyUsingItem = shirley;
                }
                bool skill = a.SkillType is 1 or 5;
                bool swap = a.SkillType == CombatSession.SkillTypeChangeSpirit && a.SkillId is >= 1 and <= 6;
                if ((skill || swap) && (a.OffenseId == state.MyUin || a.OffenseId == state.RivalUin)
                    && frame.ReportCutoff?.AllowsCast(attackOrder, a.OffenseId, a.OffenseIndex, a.SkillId) != false)
                    foreach (var affect in a.AttackAffects)
                    foreach (var buff in affect.BuffVars)
                    {
                        if (BuffNames.Status(buff.Id).Length == 0) continue;
                        if (buff.BuffType == 1) Record(affect.Id, affect.Index, buff.Id, StatusReceipt.Applied, a.OffenseId);
                        // 换宠块能挂上入场异常，解除另以技能或独立状态结算确认。
                        if (buff.BuffType != 2 || !skill) continue;
                        // 南陆祺光会把队友的 REMOVE 汇总在施法位。霞明川静等技能则直接给出各目标位。
                        if (a.SkillId == 2891 && a.SkillType == 1 && !a.IsMiss &&
                            affect.Id == a.OffenseId && affect.Index == a.OffenseIndex)
                        {
                            bool mine = affect.Id == state.MyUin;
                            foreach (var mate in mine ? state.MySpirits : state.RivalSpirits)
                                if (!mate.Died && (mate.Buffs.Any(b => b.Id == buff.Id) ||
                                    _statusAppliers.ContainsKey((mine, (byte)mate.Index, buff.Id))))
                                    Record(affect.Id, (byte)mate.Index, buff.Id, StatusReceipt.Released, a.OffenseId);
                        }
                        else Record(affect.Id, affect.Index, buff.Id, StatusReceipt.Released, a.OffenseId);
                    }
            }
            // Other 只携带关联宠物的数值，不能把主目标的异常再报给它。
            if (block.Value is not BuffAffect b || BuffNames.Status(b.BuffId).Length == 0) continue;
            var key = (Mine: b.Id == state.MyUin, b.Index, b.BuffId);
            bool damage = DamageStatus(b.BuffId).Length > 0;
            if (b.IsRemove == 0)
            {
                if (damage || HardControl(b.BuffId) || SoftControl(b.BuffId) || b.Id == state.RivalUin)
                    Record(b.Id, b.Index, b.BuffId, StatusReceipt.Tick);
                continue;
            }
            if (damage && b.HpVar.HpV < 0)
                Record(b.Id, b.Index, b.BuffId, StatusReceipt.Tick);
            if (HardControl(b.BuffId) || turn.Statuses.GetValueOrDefault(key).HasFlag(StatusReceipt.Applied))
                Record(b.Id, b.Index, b.BuffId, StatusReceipt.Released);
            if (key.Mine || b.Id == state.RivalUin) _statusAppliers.Remove(key);
        }
    }

    // 解除回执与产生它的技能同一攻击块。先按实际动作确认，再用已经排好面板顺序的技能行定位。
    internal void QueueSkillReleases(SkillCastEvent cast)
    {
        if (_roundInaction is not { } turn || turn.Round != cast.Round ||
            !turn.ReleasesByOrder.Remove(cast.Order, out var messages)) return;
        foreach (var status in messages)
            turn.PendingReleases.Add((new(cast.CasterUin, cast.CasterIndex, cast.SkillId), status));
    }

    private void FlushSkillReleases(bool finish = false)
    {
        if (_roundInaction is not { } turn || turn.PendingReleases.Count == 0) return;
        FlushItemSettlements();
        foreach (var release in turn.PendingReleases.ToArray())
        {
            int anchor = turn.SkillLines.GetValueOrDefault(release.Skill);
            if (anchor == 0 && !finish) continue;
            turn.PendingReleases.Remove(release);
            if (release.Status.Application is { } application)
                AppendConfirmed((int)turn.Round, application, true, BattleReportContent.Status, default, default,
                    false, null, statusBefore: anchor);
            AppendConfirmed((int)turn.Round, release.Status.Release, true, BattleReportContent.Status, default, default,
                false, null, statusAfter: anchor);
        }
    }

    internal bool ObserveInaction(BattleState state, FightResult frame)
    {
        if (_roundInaction is not { Closed: false } turn || turn.Round != frame.Round) return false;
        void ObserveSide(bool mine, InactionSide side)
        {
            var pet = state.ActiveOf(mine);
            side.OpeningPetStillActive = pet is { Id: > 0, Died: false } && pet.Index == side.OpeningSlot;
            side.SealRemaining = HasGenericSeal(pet) ? pet!.SealTurns : 0;
            if (side.SealRemaining > 0 && pet!.SealStartRound == turn.Round) side.NewSealSlot = (byte)pet.Index;
            if (!mine && (HasBlockingStatus(pet) || pet?.SealTurns > 0 || !side.OpeningPetStillActive))
                turn.EmptyPpOnly = false;
            if (side.OpeningPetStillActive)
                foreach (var buff in pet!.Buffs.Where(b => HardControl(b.Id)))
                {
                    var key = (mine, (byte)pet.Index, buff.Id);
                    if (!turn.Removed.Contains(key) && turn.Statuses.TryAdd(key, StatusReceipt.Tick))
                        turn.Sources[key] = _statusAppliers.GetValueOrDefault(key, !mine);
                }
        }
        ObserveSide(true, turn.Mine);
        ObserveSide(false, turn.Rival);
        if (frame.ReportCutoff is { } cutoff)
            foreach (var defeat in cutoff.Defeats)
            {
                if (!defeat.OnField) continue;
                turn.EmptyPpOnly = false;
                turn.Mine.Defeated |= defeat.Uin == state.MyUin;
                turn.Rival.Defeated |= defeat.Uin == state.RivalUin;
            }
        // 通常等到决策或跨回合，连同分包和最后确认的带出一起判。
        var result = frame.CombatResInfo ?? frame.Blocks.Select(b => b.Value).OfType<CombatResultInfo>().FirstOrDefault();
        if (result is { Finished: 0 }) turn.ObservedTurn = true;
        if (result is not { Finished: not 0 }) return false;
        turn.EmptyPpOnly = false;
        return true;
    }

    internal void QueueSealStatus(uint round, SealMechanics.Status status, BattleState state)
    {
        if (_roundInaction is not { Closed: false } turn || turn.Round != round) return;
        turn.SealStatuses.Add(status);
        if (status.Owner == state.RivalUin) turn.EmptyPpOnly = false;
    }

    private void RenderSealStatus(uint round, SealMechanics.Status status, BattleState state, CombatCatalog? cat)
    {
        bool mine = status.Owner == state.MyUin;
        var team = mine ? state.MySpirits : state.RivalSpirits;
        if (BattleState.Find(team, status.Index) is not { Died: false }) return;
        string who = $"{(mine ? "我方" : "对方")}{status.Index}宠“{PetName(team, status.Index, cat)}”";
        string text = status.Applied ? "陷入[禁锢]状态" : $"禁锢状态剩余{status.Remaining}回合";
        AppendConfirmed((int)round, who + text, true, BattleReportContent.Status, default, default, false, null);
    }

    private void RenderInstantStatusRelease(uint round, string who, byte buff, InactionSide applier)
    {
        AppendConfirmed((int)round, who + ConfirmedStatus(buff, StatusReceipt.Applied), true, BattleReportContent.Status,
            default, default, false, null, statusBefore: applier.BeforeOpponent);
        AppendConfirmed((int)round, who + ConfirmedStatus(buff, StatusReceipt.Released), true, BattleReportContent.Status,
            default, default, false, null, statusBefore: applier.BeforeOpponent);
    }

    internal void RenderDefeat(uint round, ContinuationCutoff.Death defeat, BattleState state, CombatCatalog? cat)
    {
        if (!ShowExtras) return;
        bool mine = defeat.Uin == state.MyUin;
        var team = mine ? state.MySpirits : state.RivalSpirits;
        EnsureRound(round);
        string who = $"{(mine ? "我方" : "对方")}{defeat.Index}宠“{PetName(team, defeat.Index, cat)}”";
        if (_roundInaction is { } turn && turn.Round == round && turn.Fallen.Add((mine, defeat.Index)))
        {
            _panelOrder?.Flush();
            FlushItemSettlements();
            FlushSkillReleases();
            foreach (var (key, appliedByMine) in turn.InstantStatusReleases)
                if (key.Mine == mine && key.Slot == defeat.Index)
                    RenderInstantStatusRelease(round, who, key.Buff, appliedByMine ? turn.Mine : turn.Rival);
            foreach (var key in turn.Statuses.Keys.Where(k => k.Mine == mine && k.Slot == defeat.Index)
                         .OrderBy(k => k.Buff == defeat.Buff?.BuffId))
            {
                string message = ConfirmedStatus(key.Buff, turn.Statuses[key]);
                if (message.Length == 0) continue;
                AppendConfirmed((int)round, who + message, true, BattleReportContent.Status, default, default, false, null,
                    statusBefore: key.Buff == defeat.Buff?.BuffId ? 0 : turn.Source(key).BeforeOpponent);
            }
        }
        Add(who + "战败了！", section: BattleReportContent.Defeat);
    }

    internal bool FinishInaction(BattleState state, CombatCatalog? cat)
    {
        if (_roundInaction is not { Closed: false } turn) return false;
        _panelOrder?.Flush();
        FlushItemSettlements();
        FlushSkillReleases(finish: true);
        turn.Closed = true;
        if (!turn.ObservedTurn || turn.Escaped) return false;
        bool mineReported = ReportInactionSide(turn, true, state, cat);
        bool rivalReported = ReportInactionSide(turn, false, state, cat);
        foreach (var seal in turn.SealStatuses)
            RenderSealStatus(turn.Round, seal, state, cat);
        return mineReported || rivalReported || turn.SealStatuses.Count > 0;
    }

    private bool ReportInactionSide(RoundInaction turn, bool mine, BattleState state, CombatCatalog? cat)
    {
        var side = mine ? turn.Mine : turn.Rival;
        var source = mine ? turn.Rival : turn.Mine;
        var team = mine ? state.MySpirits : state.RivalSpirits;
        bool terminal = _cutoff?.TeamDefeated == true;
        bool idle = !terminal && !side.Defeated && !side.UsedItem && side.OpeningPetStillActive
            && !_activeOrderRows.Contains(((int)turn.Round, mine));
        bool reported = false;
        string Who(byte slot) => $"{(mine ? "我方" : "对方")}{slot}宠“{PetName(team, slot, cat)}”";
        bool Fallen(byte slot) => turn.Fallen.Contains((mine, slot)) || terminal && BattleState.Find(team, slot)?.Died == true;
        void Say(byte slot, string message, InactionSide applier)
        {
            EnsureRound(turn.Round);
            AppendConfirmed((int)turn.Round, Who(slot) + message, true, BattleReportContent.Status,
                default, default, false, null, statusBefore: applier.BeforeOpponent);
            reported = true;
        }
        // 分包时等到回合收齐。持续的掉血异常按回合显示，若本轮先净化，不能提前补一次结算。
        if (!terminal && side.OpeningPetStillActive && state.ActiveOf(mine) is { Died: false } active)
        {
            foreach (var buff in active.Buffs.Where(b => DamageStatus(b.Id).Length > 0))
            {
                var key = (mine, (byte)active.Index, buff.Id);
                if (!turn.Removed.Contains(key) && turn.Statuses.TryAdd(key, StatusReceipt.Tick))
                    turn.Sources[key] = _statusAppliers.GetValueOrDefault(key, !mine);
            }
        }
        foreach (var (key, appliedByMine) in turn.InstantStatusReleases)
        {
            if (key.Mine != mine || Fallen(key.Slot)) continue;
            RenderInstantStatusRelease(turn.Round, Who(key.Slot), key.Buff, appliedByMine ? turn.Mine : turn.Rival);
            reported = true;
        }
        foreach (var (key, receipt) in turn.Statuses)
        {
            if (key.Mine != mine || Fallen(key.Slot)) continue;
            string name = BuffNames.Status(key.Buff);
            if (ConfirmedStatus(key.Buff, receipt) is { Length: > 0 } message) Say(key.Slot, message, turn.Source(key));
            else if (idle && key.Slot == side.OpeningSlot)
                Say(key.Slot, HardControl(key.Buff) || SoftControl(key.Buff) ? name + "状态生效。" : $"[{name}]状态生效。", turn.Source(key));
        }
        if (side.NewSealSlot != 0 && !Fallen(side.NewSealSlot))
            Say(side.NewSealSlot, "陷入[禁锢]状态", source);
        else if (side.OpeningPetStillActive && (side.SealRemaining > 0 || side.WasSealed))
            Say((byte)side.OpeningSlot, $"禁锢状态剩余{side.SealRemaining}回合", source);
        if (reported || mine || !idle || !turn.EmptyPpOnly
            || _fallbackOrderRows.Contains(((int)turn.Round, mine))) return reported;
        EnsureRound(turn.Round);
        Add(Who((byte)side.OpeningSlot) + "本回合未行动");
        return true;
    }
}
