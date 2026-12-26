namespace Tianji.Core.Combat;

// EndsAt 是本条证据能保证的区间终点。只有 Exact 时才显示剩余回合数。
internal readonly record struct SummaryGuardReceipt(uint Skill, uint EndsAt, bool Exact, bool FromThoughtModel = false);

internal static class GuardSummaryEvidence
{
    private static bool Full(ushort mask) => mask == 8191 || (mask & 0x8000) != 0;
    internal readonly record struct OpeningField(int Weather, int MySlot, ushort? MyMask, int RivalSlot, ushort? RivalMask);

    internal static OpeningField Capture(BattleState state, uint round)
    {
        var my = state.ActiveOf(true);
        var rival = state.ActiveOf(false);
        return new(state.WeatherEndRound > round ? state.WeatherId : 0, state.MyActiveIndex,
            state.Round < round && my?.FieldStatusKnown == true ? my.ImmuneStatus : null, state.RivalActiveIndex,
            state.Round < round && rival?.FieldStatusKnown == true ? rival.ImmuneStatus : null);
    }

    internal static string? Label(SpiritState pet)
    {
        if (pet.Died || !pet.FieldStatusKnown || !Full(pet.ImmuneStatus) || pet.SummaryGuardReceipts.Length == 0)
            return null;
        var receipts = pet.SummaryGuardReceipts;
        if (receipts.Any(r => !r.Exact)) return "防控";
        return $"防控{receipts.Max(r => r.EndsAt) - pet.SummaryGuardRound}回合";
    }

    internal static void Observe(FightResult frame, CombatModel model, CombatRules rules,
        BattleBroadcast broadcast, OpeningField before)
    {
        if (frame.Round == 0) return;
        var my = model.State.ActiveOf(true);
        var rival = model.State.ActiveOf(false);
        bool myThought = HadThoughtReceipt(my), rivalThought = HadThoughtReceipt(rival);
        Refresh(my, model.MyUin);
        Refresh(rival, model.RivalUin);

        int order = 0;
        int fieldBefore = before.Weather;
        ushort? myMask = before.MySlot == my?.Index ? before.MyMask : null;
        ushort? rivalMask = before.RivalSlot == rival?.Index ? before.RivalMask : null;
        bool myObserved = false, rivalObserved = false;
        foreach (var block in frame.Blocks)
        {
            if (block.Value is not AttackResInfo a) continue;
            order++;
            bool reached = frame.ReportCutoff?.UnreachedHead(order) != true;
            bool mine = a.OffenseId == model.MyUin;
            if (!mine && a.OffenseId != model.RivalUin) continue;
            var pet = mine ? my : rival;
            var other = mine ? rival : my;
            ushort? previousMask = mine ? myMask : rivalMask;
            int field = fieldBefore;
            if (a.Weather != 0) fieldBefore = a.Weather;
            if (other?.Index == a.DefenseIndex)
            {
                if (mine) rivalObserved = reached; else myObserved = reached;
                if (mine) rivalMask = a.OtherImbuff; else myMask = a.OtherImbuff;
            }
            if (pet is null || pet.Index != a.OffenseIndex) continue;
            if (mine) myObserved = reached; else rivalObserved = reached;
            if (a.SkillType == 2 && a.SkillId is >= 1 and <= 6 && a.SkillId != pet.Index)
                pet.SummaryGuardReceipts = [];
            if (mine) myMask = a.MyImbuff; else rivalMask = a.MyImbuff;
            if (a.SkillType != 1 || pet.Died || !Full(a.MyImbuff) || !Full(pet.ImmuneStatus)
                || !reached) continue;

            bool ownHeal = a.AttackAffects.Any(f => f.Id == a.OffenseId && f.Index == a.OffenseIndex
                && f.HpVar is { HitTimes: > 0, HpV: > 0 });
            bool selected = mine && model.ContinuationActions.Matches(frame.Round, a.OffenseIndex, a.SkillId);
            bool opening = rules.Continuations.IsConfirmedOpening(a, order);
            bool gainedFull = previousMask is ushort prior && !Full(prior);
            bool priorThought = (mine ? myThought : rivalThought) && a.SkillId == DataComputationMechanics.Thought;
            bool foxOpening = a is { SkillId: 3962, IsMiss: false } && ownHeal
                && a.AttackAffects.Any(f => f.Id == a.OffenseId && f.Index == pet.Index && f.ProVars.Ve > 0);
            int turns = a.SkillId switch
            {
                // 地爆连续五段，只有首段赋予三轮防控。云涛首段才赋予五轮免疫。
                2041 when (opening || selected || gainedFull) && ownHeal => 3,
                2103 when (opening || selected || gainedFull || a is { Weather: 22, SkillBgFlag: 6 })
                    && (ownHeal || a.AttackAffects.Any(f => f.Id == a.OffenseId && f.Index == pet.Index
                        && f.BuffVars.Any(b => b.BuffType == 2 && b.Id is >= 1 and <= 13))) => 5,
                2797 when selected || opening => rules.GuardFormula.ConfirmedSummaryTurns(a),
                3746 when ownHeal && a.AttackAffects.Any(f => f.Id == a.OffenseId && f.HasAllHp)
                    => !a.IsMiss && previousMask is ushort oldMask && !Full(oldMask) ? 3 : rules.GuardFormula.ConfirmedSummaryTurns(a),
                2479 when field is > 0 and not (21 or 100) && a.Weather == 100
                    && a.AttackAffects.Any(f => f.Id == a.OffenseId && f.Index == a.OffenseIndex && f.ProVars.Ma > 0) => 3,
                // 九尾的宝典明确防控与暴晒同长；只读本招成功召唤的实际长度。
                3962 when a is { Weather: 1, SkillBgFlag: 6 or 8 } && ownHeal => a.SkillBgFlag,
                3962 when foxOpening => rules.GuardFormula.ConfirmedSummaryTurns(a),
                3044 when ownHeal && (selected || broadcast.IsTimedStart(frame.Round, order, a)
                    || a is { Weather: 19, SkillBgFlag: 6 }) => 6,
                2228 when ownHeal && (selected || rules.GuardFormula.IsConfirmedPrimaryAttempt(a.OffenseId, a.OffenseIndex, a.SkillId)
                    || previousMask is ushort prev && !Full(prev)) => 6,
                // 上一块仍是部分免疫，本招尝试召唤后场上仍非迷雾，且自身在本块变为全免。
                2432 when previousMask is ushort old && !Full(old) && field is > 0 and not (17 or 100)
                    && a.Weather == 0 && !a.IsMiss => 1,
                2024 when field is > 0 and not (21 or 100) && !a.IsMiss
                    && a.AttackAffects.Any(f => f.Id == a.DefenseId && f.IsPp) => 2,
                // 172553 R4：前一轮同源仍在，本次实收双攻各升一级和自身四格回复，额外防控两轮。
                DataComputationMechanics.Thought when priorThought && !a.IsMiss
                    && a.AttackAffects.Any(f => f.Id == a.OffenseId && f.Index == pet.Index && f.ProVars.Pa == 1)
                    && a.AttackAffects.Any(f => f.Id == a.OffenseId && f.Index == pet.Index && f.ProVars.Ma == 1)
                    && a.AttackAffects.Any(f => f.Id == a.OffenseId && f.Index == pet.Index && f.IsPp) => 2,
                _ => 0,
            };
            if (turns > 0) Set(pet, a.SkillId, frame.Round + (uint)turns, true);
            else if (foxOpening)
                // 120126 R17：升速、回血与全免俱在。缺暴晒长度和明确的半PP判定时，两种分支都保证前六轮。
                Set(pet, a.SkillId, frame.Round + 6, false);
            else if (a is { SkillId: A101GuardMechanics.Skill, SuperformType: 1 or 3, MyImdebuff: > 0 }
                && pet.Id == A101GuardMechanics.Species && gainedFull && ownHeal)
                // 111346 R11：本块实收变身、回血、全异常与负面免疫。三轮和四轮分支未分清时只显示防控。
                Set(pet, a.SkillId, frame.Round + 3, false);
            else if (a.SkillId == DataComputationMechanics.Thought && ownHeal && (gainedFull || priorThought)
                && !rules.Computation.HasThoughtGuardForSummary(a.OffenseId, a.OffenseIndex))
                // 172553 R1：对方闪避，但本块确实回血且自身从零变全免。努力值未定时只显示存在。
                Set(pet, a.SkillId, frame.Round + (gainedFull ? 2u : 1u), false);
        }

        ConfirmCurrent(my, myObserved, myMask);
        ConfirmCurrent(rival, rivalObserved, rivalMask);

        // 172553 R3：EV 未知且基础保证窗口已过，末次实收仍全免。
        // 只补本轮摘要，不认定施放来源，也不参与下一轮思维末段判定。
        void ConfirmCurrent(SpiritState? pet, bool observed, ushort? mask)
        {
            if (!observed || mask is not ushort current || !Full(current)
                || pet is not { Id: DataComputationMechanics.Species, Died: false, FieldStatusKnown: true }
                || !Full(pet.ImmuneStatus) || pet.SummaryGuardRound != frame.Round
                || pet.SummaryGuardReceipts.Length != 0) return;
            Set(pet, 0, frame.Round + 1, false);
        }

        bool HadThoughtReceipt(SpiritState? pet) => pet != null && pet.SummaryGuardRound + 1 == frame.Round
            && pet.SummaryGuardReceipts.Any(r => r.Skill == DataComputationMechanics.Thought
                && !r.FromThoughtModel && r.EndsAt >= frame.Round);

        void Refresh(SpiritState? pet, uint owner)
        {
            if (pet is null) return;
            if (pet.SummaryGuardRound > frame.Round) return;
            // 对方战败只截断未执行的动作。仍在场且继续实收全免的一方保留原到期回合。
            bool defeated = frame.ReportCutoff?.Defeats.Any(d => d.OnField && d.Uin == owner && d.Index == pet.Index) == true;
            if (pet.Died || !pet.FieldStatusKnown || !Full(pet.ImmuneStatus)
                || frame.Round - pet.SummaryGuardRound > 1 || defeated)
                pet.SummaryGuardReceipts = [];
            else if (pet.SummaryGuardReceipts.Any(r => r.EndsAt <= frame.Round))
                pet.SummaryGuardReceipts = pet.SummaryGuardReceipts.Where(r => r.EndsAt > frame.Round).ToArray();
            pet.SummaryGuardRound = frame.Round;
            if (!pet.Died && Full(pet.ImmuneStatus) && rules.Computation.HasThoughtGuardForSummary(owner, (byte)pet.Index))
            {
                int? known = rules.Computation.ThoughtGuardRemaining(owner, (byte)pet.Index);
                Set(pet, DataComputationMechanics.Thought, frame.Round + (uint)(known ?? 1), known.HasValue, fromThoughtModel: true);
            }
            else if (pet.SummaryGuardReceipts.Any(r => r.FromThoughtModel))
                pet.SummaryGuardReceipts = pet.SummaryGuardReceipts.Where(r => !r.FromThoughtModel).ToArray();
        }
    }

    private static void Set(SpiritState pet, uint skill, uint end, bool exact, bool fromThoughtModel = false)
    {
        var receipt = new SummaryGuardReceipt(skill, end, exact, fromThoughtModel);
        if (pet.SummaryGuardReceipts.Contains(receipt)) return;
        pet.SummaryGuardReceipts = [.. pet.SummaryGuardReceipts.Where(r => r.Skill != skill), receipt];
    }
}
