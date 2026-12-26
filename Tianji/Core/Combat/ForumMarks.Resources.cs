using D = Tianji.Core.Combat.PetMarkDefinition;

namespace Tianji.Core.Combat;

internal sealed partial class ForumMarks
{
    private void ExtendedAction(AttackResInfo a, SpiritState p, SpiritState t)
    {
        var x = _extra!;
        var id = a.SkillId;
        var skill = x.Catalog?.Skill(id);
        bool later = _actions.TryGetValue(t, out uint other);
        bool power = skill?.DamageType is 1 or 2;
        if (power) Remove(p, D.OrchidSeal);
        if (x.Bound.TryGetValue(p, out var caster) && Has(p, D.DuetLaw)) AddLaw(caster, p, 3313);
        if (p.Id is 2402 or 3036 && BloodRules.HasAwakenedTalent(p, 18)) Blaze(t, a.DefenseId);
        if (p.Id == 3330 && BloodRules.HasAwakenedTalent(p, 112) && !_incomplete)
        {
            int n = Layers(p, D.StrategyCount);
            if (power && n >= 2 && !a.IsMiss && a.AttackAffects.FirstOrDefault(f =>
                f.Id == a.DefenseId && f.Index == t.Index && !f.IsPp && f.HasHpReceipt() && f.RestrainType != 0)
                is { RestrainType: 2 or 3, HpVar.HpV: < 0 }) n--;
            Value(p, D.StrategyCount, Math.Min(3, n + (_hurt.Contains(p) ? 0 : 1)));
        }
        if (p.Id == 3117 && id == 3120 && !_incomplete)
        {
            if (x.Edict.Remove(p, out uint last) && last + 1 == _round) Gain(p, D.EdictCount, 3);
            else x.Edict[p] = _round;
        }
        if (p.Id == 3181)
        {
            bool consecutive = x.BoneAction.TryGetValue(p, out uint last) && last + 1 == _round;
            x.BoneAction[p] = _round;
            bool hurt = x.SinceBone.Remove(p);
            if (id != 3292 && consecutive && !hurt && _boneUntil.GetValueOrDefault(p) > _round && Layers(p, D.Bone) > 0)
            {
                if (x.Pending.TryGetValue(a.DefenseId, out var old)) Remove(old, D.CorrosionWait);
                x.Pending[a.DefenseId] = p;
                Put(p, D.CorrosionWait, D.CorrosionWait.Description);
            }
            if (id == 3293 && later && !a.IsMiss) Remove(t, D.Corrosion);
        }
        if (p.Id == 3257)
        {
            int slot = p.PanelSkillSlot(id);
            x.LastChoice[p] = (_round, slot, p.KnownPpAt(slot));
        }

        if (!a.IsMiss)
        {
            uint duration = (p.Id, id) switch
            {
                (2667, 2409) or (3251, 3467) or (3257, 3473) => 5u,
                (3122, 3103) or (3175, 3286) or (2941, 2635) or (3375, 3840) => 6u,
                _ => 0u
            };
            if (duration > 0) x.Until[p] = _round + duration;
            if (p.Id == 3233 && id == 3424)
            {
                x.Tone.Add(p);
                Value(p, D.Pitch, later ? 2 : 1, later ? "低音" : "高音");
            }
        }
        if (later && x.Catalog?.Skill(other) is { } second)
        {
            if (skill != null)
            {
                void Pair(SpiritState slot)
                {
                    if (skill.Speed == second.Speed && x.Tone.Contains(slot)) Put(slot, D.Chord, D.Chord.Description);
                    if (slot.Id != 3175 || x.Until.GetValueOrDefault(slot) <= _round) return;
                    int n = (power == (second.DamageType is 1 or 2) ? 1 : 0)
                        + (skill.Speed == second.Speed ? 1 : 0) + (skill.Property == second.Property ? 1 : 0);
                    if (n > 0) Gain(slot, D.OrderSigil, 3, n);
                }
                Pair(p); Pair(t);
            }
            if (x.Cleanse.Contains(t)) DewPair(t, skill, true);
        }
        if (p.Id == 2150 && id == 1437)
            foreach (var q in Side(t).Where(q => q.Hp > 0)) Time(p, q, D.Pox, 3);
        if (a.IsMiss)
        {
            if (p.Id == 2941 && id == 2637) Gain(p, D.BlueFlame, int.MaxValue, 2);
            return;
        }
        switch (p.Id, id)
        {
            case (2392, 1730):
                x.Cover[p] = p;
                Value(p, D.DanceCover, 1, "尬舞待换下");
                break;
            case (2471, 2019 or 2021):
                Stack(p, D.WinterPower, 3, D.WinterPower.Description, consume: true);
                break;
            case (2629, 2332) when ConfirmedPp(p, 2331, 0) == 1:
                Put(t, D.DawnScorch, D.DawnScorch.Description);
                break;
            case (2742, 2317):
                Stack(t, D.MagicOrbit, 3, D.MagicOrbit.Description, consume: true);
                break;
            case (2864, 2535) when x.Attackers.Contains((t, p)):
                Put(t, D.GriefChain, D.GriefChain.Description, 1);
                break;
            case (2928, 2648):
                Backlash(a, p);
                break;
            case (2941, 2635):
                int slot = p.PanelSkillSlot(id);
                if (slot >= 0 && p.Hp * 4 < p.MaxHp && a.AttackAffects.Any(f => f.Id == a.OffenseId &&
                    f.Index == p.Index && f.IsPp && slot < f.PpVar.Length && f.PpVar[slot] == 0))
                    Remove(p, D.BlueFlame);
                break;
            case (2941, 2637) when t.Hp >= 300 && a.AttackAffects.Any(f => f.HasHpReceipt() &&
                    (f.Id == a.OffenseId && f.Index == p.Index && f.HpVar.HpV > 0 ||
                     p.Hp == p.MaxHp && p.MaxHp > 0 && f.Id == a.DefenseId && f.Index == t.Index &&
                     f.HpVar.HpV is < 0 and not -999)):
                Gain(p, D.BlueFlame, int.MaxValue);
                break;
            case (3049, 2933): Gain(t, D.WhiteDaisy, 6); break;
            case (3049, 2935) when Known(t, D.WhiteDaisy) && !Has(t, D.WhiteDaisy):
                // 挟香含花仅在无菊时尝试烧伤。必须有目标单项免疫，不能由未见烧伤反推。
                if (a.AttackAffects.Any(f => f.Id == a.DefenseId && f.Index == t.Index
                    && f.ImmunityVars.Any(i => i.ImmunityType == 2 && i.TypeId == 3)))
                    Gain(t, D.WhiteDaisy, 6);
                break;
            case (3087, 3001): Orchid(t, x.Catalog); break;
            case (3122, 3104 or 3105): ChangeShell(p, id); break;
            case (3129, 3159): Time(p, p, D.CurseEntry, 6); break;
            case (3171, 3264): Time(p, p, D.SummerSeed, 5); break;
            case (3175, 3287 or 3288):
                Value(p, D.OrderSigil, 0);
                if (id == 3288) Value(p, D.Provocation, 0);
                break;
            case (3195, 3332):
                RefreshForm(p, x.Catalog);
                if (Has(p, D.RingForm)) SetRing(p, Layers(p, D.RingForm) == 2);
                else Unknown(p, D.RingForm);
                break;
            case (3225, 3400) when Known(t, D.SolarBrand) && !Has(t, D.SolarBrand):
            case (3225, 3401):
                Stack(t, D.SolarBrand, 2, D.SolarBrand.Description, consume: true);
                break;
            case (3228, 3407):
                if (later) Gain(p, D.StarGlint, 2);
                else Remove(p, D.StarGlint);
                break;
            case (3233, 3425):
                if (Layers(p, D.Pitch) == 1) Put(t, D.PitchExposed, D.PitchExposed.Description);
                if (Has(p, D.Chord))
                {
                    x.Tax[t] = p;
                    Put(t, D.ChordTax, D.ChordTax.Description);
                }
                break;
            case (3251, 3467): Value(p, D.JusticePower, 0); break;
            case (3257, 3473): StartSugar(a, p); break;
            case (3257, 3475) when _hurt.Contains(p): SpendSugar(p, Layers(p, D.Candy) / 2); break;
            case (3313, 3690): Time(p, p, D.DuetDomain, 5); break;
            case (3314, 3691):
                x.Bound[t] = p;
                if (!Has(t, D.DuetLaw)) Gain(t, D.DuetLaw, 5);
                break;
            case (3349, 3772): ReadFestival(a, p); break;
            case (3349, 3774) when Known(p, D.Festival):
                int points = Math.Min(3, Layers(p, D.Festival) + 1);
                Value(p, D.Festival, points, $"庆典{points}点");
                if (points >= 2)
                {
                    x.Party[a.OffenseId] = (p, points);
                    Value(p, D.FestivalNext, points, points == 3 ? "接替免疫·单属性庆典" : "接替免疫");
                }
                break;
            case (3368, 3820 or 3822): LotusReceipt(a, p, t); break;
            case (3368, 3821):
                x.Cleanse.Add(p);
                Remove(p, D.LotusSpeed);
                var foe = a.AttackAffects.Where(f => f.Id == a.DefenseId && f.Index == t.Index);
                if (foe.Any(f => f.IsPp))
                {
                    // 仅有 PP 包不能证明净化的负面项数。三项明确解除才可确定封顶。
                    int cleared = foe.SelectMany(f => f.BuffVars).Where(b => b.BuffType == 2 && b.Id is >= 1 and <= 13)
                        .Select(b => b.Id).Distinct().Count();
                    if (cleared >= 3) Value(p, D.LotusDew, 3);
                    else Unknown(p, D.LotusDew);
                }
                if (later) DewPair(p, x.Catalog?.Skill(other), false);
                break;
        }
        if (p.Id == 3375 && !_incomplete)
        {
            if (id == 3841 && Layers(t, D.Butterfly) == 6) Remove(t, D.Butterfly);
            if (x.Until.GetValueOrDefault(p) > _round)
            {
                int hits = a.AttackAffects.Where(f => f.Id == a.DefenseId && f.Index == t.Index &&
                    !f.IsPp && f.HpVar.HpV < 0).Sum(f => (int)f.HpVar.HitTimes);
                if (hits > 0) Gain(t, D.Butterfly, 6, hits);
            }
        }
    }

    private void ObserveTail(AttackResInfo a, SpiritState p, SpiritState t)
    {
        if (_actions.GetValueOrDefault(p) == a.SkillId) return;
        switch (p.Id, a.SkillId)
        {
            case (3049, 2933): Gain(t, D.WhiteDaisy, 6); break;
            case (3122, 3104): ChangeShell(p, 3104); break;
            case (3349, 3772): ReadFestival(a, p); break;
            case (3368, 3820): LotusReceipt(a, p, t, tail: true); break;
            case (3257, 3473) when a.AttackAffects.Any(f => f.Id == a.OffenseId && f.Index == p.Index && f.HasAllHp):
                if (_extra!.PriorChoice.TryGetValue(p, out var choice) && choice.Round + 1 == _round)
                {
                    int? lost = choice.Before - p.KnownPpAt(choice.Slot);
                    if (lost is not (0 or 1)) SpendSugar(p, lost is >= 2 ? lost : null);
                }
                break;
        }
    }

    private void ChangeShell(SpiritState p, uint id)
    {
        if (!Known(p, D.PearlShell)) return;
        int n = Layers(p, D.PearlShell);
        Value(p, D.PearlShell, id == 3105 ? n - n / 2 : n == 0 ? 2 : n - 1);
    }

    private void Backlash(AttackResInfo a, SpiritState p)
    {
        if (!a.AttackAffects.Any(f => f.Id == a.OffenseId && f.Index != p.Index && f.IsPp &&
            _slots.GetValueOrDefault((f.Id, f.Index)) is { Died: true } && f.PpVar.Length == 4 && f.PpVar.All(v => v == 0))) return;
        var hints = a.AttackAffects.Where(f => f.Id == a.OffenseId && f.Index == p.Index && !f.IsPp &&
            f.HpVar.HpV is >= 1 and <= 3).ToArray();
        if (hints.Length == 1) Gain(p, D.MedeaBacklash, int.MaxValue, hints[0].HpVar.HpV);
        else Unknown(p, D.MedeaBacklash);
    }

    private void StartSugar(AttackResInfo a, SpiritState p)
    {
        var x = _extra!;
        int total = 0;
        foreach (ushort skill in p.SkillIds)
        {
            if (x.Catalog?.Skill(skill) is not { PpMax: > 0 } data) return;
            total += data.PpMax;
        }
        bool refill = a.AttackAffects.Where(f => f.Id == a.OffenseId && f.Index == p.Index && !f.IsPp && f.HasHpReceipt())
            .Skip(1).Any(f => f.HpVar.HpV == total);
        if (!refill && (!Known(p, D.Candy) || x.Sweets.TryGetValue(p, out var previous) && previous.Left != 0)) return;
        x.Sweets[p] = (total, total);
        SpendSugar(p, 0);
    }

    private void SpendSugar(SpiritState p, int? amount)
    {
        var x = _extra!;
        if (!x.Sweets.TryGetValue(p, out var sugar)) return;
        if (amount is not int spent)
        {
            x.Sweets.Remove(p); Unknown(p, D.Candy); Unknown(p, D.BombCandy);
            return;
        }
        int left = Math.Max(0, sugar.Left - spent);
        x.Sweets[p] = (sugar.Total, left);
        Value(p, D.Candy, left, $"糖果{left}");
        Value(p, D.BombCandy, sugar.Total - left, $"炸弹糖{sugar.Total - left}");
    }

    private void ReadFestival(AttackResInfo a, SpiritState p)
    {
        int stage = p.Stages[0];
        bool team = false, changed = false;
        foreach (var f in a.AttackAffects.Where(f => f.Id == a.OffenseId && f.Index == p.Index && !f.IsPp))
        {
            team |= f.AllSpiritsHp.Count != 0;
            changed |= team && f.ProVars.Pa != 0;
            stage = Math.Clamp(stage + f.ProVars.Pa, -6, 6);
        }
        if (!team) return;
        if (changed && stage is >= 0 and <= 3) Value(p, D.Festival, stage, $"庆典{stage}点");
        else Unknown(p, D.Festival);
    }

    private void DewPair(SpiritState p, CombatSkill? other, bool first)
    {
        if (other == null) { if (first) Unknown(p, D.LotusDew); return; }
        Value(p, D.LotusSpeed, other.Speed, $"记录先手{other.Speed}");
        if (!first || !Known(p, D.LotusDew)) return;
        int n = Layers(p, D.LotusDew);
        if (other.DamageType == 3) Value(p, D.LotusDew, Math.Min(3, n + 1));
        else if (other.DamageType is 1 or 2) Value(p, D.LotusDew, Math.Max(0, n - 1));
    }

    private void LotusReceipt(AttackResInfo a, SpiritState p, SpiritState t, bool tail = false)
    {
        if (a.SkillId == 3820)
        {
            var own = a.AttackAffects.Where(f => f.Id == a.OffenseId && f.Index == p.Index && !f.IsPp);
            bool relic = Has(p, D.LotusRelic);
            if (own.Any(f => f.ProVars.Ma == 2))
            {
                if (relic) return;
                Put(p, D.LotusRelic, D.LotusRelic.Description);
                Value(p, D.LotusDew, 0);
                return;
            }
            // 只从单笔未补满、无治疗修正的续段收窄。60 可能是三滴或法宝两滴。
            if (!tail || _incomplete && !relic || ResourceHealingEvidence.StablePercent(a.MyDetreat, p.HealingRate) != 100
                || ResourceHealingEvidence.FlatReduction(p) != 0 || p.TalentDisplayMarks.Values.Any(m => m.Key == "healing_down")) return;
            var heals = own.Where(f => f.HpVar.HitTimes == 1 && f.HpVar.HpV > 0).ToArray();
            if (heals.Length != 1 || heals[0].HpVar.HpLeft >= p.MaxHp) return;
            int amount = heals[0].HpVar.HpV, unit = relic ? 30 : 20;
            if (amount % unit == 0 && amount <= 3 * unit && (relic || amount < 60))
                Value(p, D.LotusDew, amount / unit);
            return;
        }
        var loss = a.AttackAffects.Where(f => f.Id == a.DefenseId && f.Index == t.Index &&
            !f.IsPp && f.HpVar.HpV < 0).Select(f => -f.HpVar.HpV).ToArray();
        if (loss.Length == 2 && loss[1] == Math.Min(150, loss[0] / 4) &&
            a.AttackAffects.Any(f => f.Id == a.OffenseId && f.Index != p.Index && f.ProVars.Ma == 1))
            Put(p, D.LotusRelic, D.LotusRelic.Description);
    }
}
