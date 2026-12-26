namespace Tianji.Core.Combat;

// 论坛 2681041。功力属于宠物，换下保留。瘴气只说明达到门槛，不能据此判满。
internal sealed class TigerPowerMechanics
{
    internal const string Key = "tiger_power";
    private sealed class Counter
    {
        internal int? Layers;
        internal uint RateUntil;
        internal uint Round;
        internal readonly HashSet<uint> Seen = new();
    }
    private readonly Dictionary<(uint, byte), Counter> _pets = new();
    internal void Reset() => _pets.Clear();
    internal void Leave(uint owner, byte slot)
    {
        if (_pets.TryGetValue((owner, slot), out var state)) state.RateUntil = 0;
    }

    internal static int AfterPalm(int layers, bool missed) =>
        missed ? Math.Min(12, layers + 1) : layers == 12 ? 0 : layers / 2;

    internal void Observe(CombatModel model, CombatRules rules, FightResult frame)
    {
        int order = 0;
        foreach (var block in frame.Blocks)
        {
            if (block.Value is not AttackResInfo a) continue;
            ++order;
            if (a.SkillId is < 3485 or > 3488 || a.SkillType != 1 ||
                frame.ReportCutoff?.UnreachedHead(order) == true || (!a.IsMiss && a.AttackAffects.Count == 0)) continue;
            var pet = a.OffenseId == model.MyUin ? BattleState.Find(model.MySpirits, a.OffenseIndex)
                : a.OffenseId == model.RivalUin ? BattleState.Find(model.RivalSpirits, a.OffenseIndex) : null;
            if (pet?.Id != 3261) continue;
            var id = (a.OffenseId, a.OffenseIndex);
            if (!_pets.TryGetValue(id, out var state)) _pets[id] = state = new();
            if (frame.Round < state.Round) continue;
            if (frame.Round != state.Round) { state.Round = frame.Round; state.Seen.Clear(); }
            bool own(AttackAffect f) => f.Id == a.OffenseId && f.Index == a.OffenseIndex;
            bool target(AttackAffect f) => f.Id == a.DefenseId && f.Index == a.DefenseIndex;
            if (!a.IsMiss && a.AttackAffects.All(f => f.IsPp && f.HpVar.HpV == 0)) continue;
            bool powerHit = a.AttackAffects.Any(f => target(f) && f.HpVar.HpV < 0);
            if (a.SkillId == 3488 && !a.IsMiss && !powerHit) continue;
            if (a.SkillId == 3487 && !powerHit) continue;
            if (!state.Seen.Add(a.SkillId)) continue;
            if (a.SkillId == 3485 && !a.IsMiss && !rules.Continuations.IsConfirmedContinuation(a, order)
                && (a.MyImbuff & 0x8000) != 0 && a.AttackAffects.Any(f => own(f) && f.HpVar.HpV > 0))
                state.RateUntil = frame.Round + 5;

            int? n = state.Layers;
            // 20261129/082948 R8 124%，R9 煞掌后归零，掏心同帧续段后 104%，R10 106%。
            // 只取吸星窗口内本人的结算后系数。0 也可能表示无系数，不能直接算成零层。
            int? rate = frame.Round < state.RateUntil && (a.MyImbuff & 0x8000) != 0
                && a.MyDetreat is >= 102 and <= 124 && a.MyDetreat % 2 == 0
                ? (a.MyDetreat - 100) / 2 : null;
            if (a.SkillId == 3488)
            {
                bool full = !a.IsMiss && a.AttackAffects.Count(f => target(f) && f.IsPp) >= 2
                    && a.AttackAffects.Any(f => own(f) && f.IsPp);
                if (full) n = 12;
                n = n.HasValue ? AfterPalm(n.Value, a.IsMiss) : null;
                if (powerHit && a.AttackAffects.Any(f => target(f) && f.HpVar is { HpV: < 0, HpLeft: 0 }))
                    n = null; // 击败可能另获功力，等本人系数确认。
                if (!full && rate.HasValue) n = rate;
            }
            else if (rate.HasValue) n = rate;
            else if (a.SkillId == 3487)
            {
                var distinct = a.AttackAffects.Where(f => own(f) && f.HpVar.HpV is >= 45 and <= 100
                    && f.HpVar.HpV % 5 == 0 && a.AttackAffects.Any(t => target(t) && t.HpVar.HpV == -f.HpVar.HpV))
                    .Select(f => (f.HpVar.HpV - 40) / 5).Distinct().ToArray();
                n = distinct.Length == 1 && (rules.Continuations.IsConfirmedOpening(a, order)
                    || a.AttackAffects.Any(f => own(f) && f.HpVar.HpV < 0 && a.AttackAffects.Any(p => own(p) && p.IsPp)))
                    ? distinct[0] : null;
            }
            else if (a.SkillId == 3486 || powerHit && a.AttackAffects.Any(f => target(f) && f.HpVar is { HpV: < 0, HpLeft: 0 }))
                n = null;
            state.Layers = n;
            if (n is int value)
                pet.TalentDisplayMarks[Key] = new(Key, $"功力：{value}/12层，换下保留。\n黑心煞掌命中后满层全耗，未满消耗一半（向上取整）。",
                    Summary: $"功力 {value}/12") { ResourceLayers = value };
            else pet.TalentDisplayMarks.Remove(Key);
        }
    }
}
