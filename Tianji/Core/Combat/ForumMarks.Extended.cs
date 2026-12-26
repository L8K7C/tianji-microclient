using D = Tianji.Core.Combat.PetMarkDefinition;

namespace Tianji.Core.Combat;

// 共用 ForumMarks 的动作顺序、重复块过滤与槽位。血量、强化和 PP 只读。
internal sealed partial class ForumMarks
{
    private sealed class Extra
    {
        internal CombatCatalog? Catalog;
        internal readonly Dictionary<SpiritState, uint> Until = new(), Edict = new(), BoneAction = new();
        internal readonly Dictionary<SpiritState, SpiritState> Bound = new(), Cover = new(), Tax = new();
        internal readonly Dictionary<uint, SpiritState> Pending = new();
        internal readonly Dictionary<uint, (SpiritState Pet, int Value)> Party = new();
        internal readonly HashSet<uint> RandomSeal = new();
        internal readonly HashSet<SpiritState> SinceBone = new(), UncertainLaw = new();
        internal readonly HashSet<(SpiritState, D)> Unknown = new();
        internal readonly Dictionary<SpiritState, (int Total, int Left)> Sweets = new();
        internal readonly Dictionary<SpiritState, (uint Round, int Slot, byte? Before)> LastChoice = new();
        internal readonly Dictionary<SpiritState, (uint Round, int Slot, byte? Before)> PriorChoice = new();
        internal readonly HashSet<(SpiritState, SpiritState)> Attackers = new();
        internal readonly HashSet<(SpiritState, uint)> Tails = new();
        internal readonly HashSet<(SpiritState, bool)> Justice = new();
        internal readonly HashSet<SpiritState> Burned = new(), Cleanse = new(), Tone = new();
        internal void NewRound()
        {
            PriorChoice.Clear();
            foreach (var (p, choice) in LastChoice) PriorChoice[p] = choice;
            LastChoice.Clear();
            Attackers.Clear(); Tails.Clear(); Justice.Clear(); Burned.Clear(); Cleanse.Clear(); Tone.Clear();
        }
    }

    private Extra? _extra;
    private static bool ExtendedSpecies(uint id) => id is
        2150 or 2392 or 2402 or 2471 or 2629 or 2667 or 2742 or 2864 or 2928 or 2941 or 2962 or 3036
        or 3049 or 3087 or 3117 or 3122 or 3129 or 3171 or 3175 or 3181 or 3195 or 3225 or 3228
        or 3233 or 3251 or 3257 or 3313 or 3314 or 3330 or 3349 or 3368 or 3375;

    private static bool Persists(D d) => d == D.Butterfly || d == D.Pox || d == D.LotusDew
        || d == D.LotusRelic || d == D.CorrosionWait || d == D.DawnScorch || d == D.GriefChain
        || d == D.OrchidSeal || d == D.EdictCount || d == D.StrategyCount || d == D.BlazeSeal
        || d == D.MedeaBacklash || d == D.DawnMode || d == D.Rationality
        // 瑞泽在归墟末段清空，再登场的被动应在原余额上增加。
        || d == D.RidgeBlessing;

    private bool Has(SpiritState p, D d) => _published.Contains((p, d));
    private bool Known(SpiritState p, D d) => !_extra!.Unknown.Contains((p, d)) &&
        (!_incomplete || (!Persists(d) && _leftSinceGap.Contains(p)) || Has(p, d) && p.TalentDisplayMarks.GetValueOrDefault(d.Key)?.ResourceLayers != null);

    private void Unknown(SpiritState p, D d)
    {
        _extra!.Unknown.Add((p, d));
        Remove(p, d);
    }

    private void Value(SpiritState p, D d, int n, string? label = null, MarkOrigin origin = MarkOrigin.Unspecified)
    {
        _extra!.Unknown.Remove((p, d));
        if (n <= 0 && label is null) { Remove(p, d); return; }
        string display = label ?? d.Name + n + "层";
        if (origin == MarkOrigin.Unspecified) origin = d.SelfResource ? MarkOrigin.Self : MarkOrigin.Enemy;
        p.TalentDisplayMarks[d.Key] = d.Create(display + "\n" + d.Description, display,
            label == null ? n.ToString() : null, origin) with { ResourceLayers = n };
        _published.Add((p, d));
    }

    private void Gain(SpiritState p, D d, int cap, int amount = 1)
    {
        if (Known(p, d)) Value(p, d, Math.Min(cap, Layers(p, d) + amount));
        else Put(p, d, d.Description);
    }

    private static int? ConfirmedPp(SpiritState p, uint skill, int missing)
    {
        int slot = p.PanelSkillSlot(skill);
        if (slot >= 0) return p.KnownPpAt(slot);
        if (p.SkillIds.All(id => id > 0 && id != skill)) return missing;
        return null;
    }

    // 在开局与基础状态结算后读取，不读预扣和卡片兜底 PP。
    internal void RefreshPanelResources(CombatCatalog? cat)
    {
        if (_extra is not { } x) return;
        x.Catalog ??= cat;
        foreach (var p in _slots.Values)
        {
            if (p.Id == 2962)
            {
                if (BloodRules.HasAwakenedTalent(p, 34) && ConfirmedPp(p, 2682, 4) is int n && n <= 4)
                    Value(p, D.Rationality, n, n == 0 ? "狂暴" : $"理智{n}");
                else Remove(p, D.Rationality);
            }
            if (p.Id == 2629)
            {
                if (ConfirmedPp(p, 2331, 0) is int pp && pp <= 1)
                    Value(p, D.DawnMode, pp + 1, pp == 1 ? "晨曦形态" : "初阳形态");
                else Remove(p, D.DawnMode);
            }
        }
        foreach (var p in _active.Values) RefreshForm(p, x.Catalog);
    }

    private void RefreshForm(SpiritState p, CombatCatalog? cat)
    {
        if (p.Id != 3195 || Has(p, D.RingForm) || !Known(p, D.RingForm) || p.Died) return;
        if (cat?.Skill(p.SkillIds[0]) is { DamageType: >= 1 and <= 3 } first)
            SetRing(p, first.DamageType == 2);
    }
    private void SetRing(SpiritState p, bool fan) => Value(p, D.RingForm, fan ? 1 : 2, fan ? "折扇" : "水剑");

    private void Transfer(uint uid, SpiritState old, SpiritState next, bool nextDecision)
    {
        var x = _extra!;
        x.Bound.Remove(old); x.Until.Remove(old); x.Edict.Remove(old); x.LastChoice.Remove(old); x.PriorChoice.Remove(old);
        x.Sweets.Remove(old); x.BoneAction.Remove(old); x.SinceBone.Remove(old);
        x.UncertainLaw.Remove(old);
        x.Unknown.RemoveWhere(k => k.Item1 == old && !Persists(k.Item2));
        foreach (var (recipient, source) in x.Tax.ToArray())
            if (old == recipient || old == source) { Remove(recipient, D.ChordTax); x.Tax.Remove(recipient); }
        if (x.Cover.Remove(old, out var dancer) && dancer != next && !dancer.Died)
        {
            x.Cover[next] = dancer;
            Value(next, D.DanceCover, 1, "尬舞代受", MarkOrigin.Ally);
        }
        if (_active.TryGetValue(uid == Battle.MyUin ? Battle.RivalUin : Battle.MyUin, out var foe))
            Remove(foe, D.SummerSeed);
        if (x.Pending.Remove(uid, out var sourcePet))
        {
            Remove(sourcePet, D.CorrosionWait);
            Put(next, D.Corrosion, D.Corrosion.Description);
        }
        if (x.Party.Remove(uid, out var party))
        {
            Remove(party.Pet, D.FestivalNext);
            // 明确换宠从下一选择轮起算，命中目标补认在场则从当前轮起算。
            uint first = Math.Max(_decision, nextDecision ? _round + 1 : _round);
            Time(next, next, D.FestivalGuard, first - _round + 1);
            if (party.Value == 3 && x.Catalog?.Spirit(next.Id)?.Features is { Length: > 0 } attrs
                && attrs[0] > 0 && attrs.Skip(1).All(v => v == 0))
                Value(next, D.FestivalState, 1, "庆典状态", MarkOrigin.Ally);
        }
    }

    private void Defeated(SpiritState fallen)
    {
        var x = _extra!;
        Remove(fallen, D.MedeaBacklash);
        x.Unknown.Remove((fallen, D.MedeaBacklash));
        foreach (var (recipient, dancer) in x.Cover.ToArray())
            if (fallen == dancer) { Remove(recipient, D.DanceCover); x.Cover.Remove(recipient); }
    }

    private void OnDamage(SpiritState p, HpVar hp)
    {
        var x = _extra!;
        if (p.Id == 3181) x.SinceBone.Add(p);
        if (x.Until.GetValueOrDefault(p) <= _round) return;
        var (d, cap) = p.Id switch
        {
            2667 => (D.SunSigil, int.MaxValue), 3122 => (D.PearlShell, 6),
            3175 => (D.Provocation, 5), _ => ((D?)null, 0)
        };
        if (d != null)
        {
            if (hp.HitTimes > 1) { Unknown(p, d); Put(p, d, d.Description); }
            else Gain(p, d, cap);
        }
        if (p.Id == 2941 && x.Burned.Add(p)) Gain(p, D.BlueFlame, int.MaxValue);
        if (p.Id == 3257) SpendSugar(p, hp.HitTimes == 1 ? 2 : null);
    }

    private void AttackDamage(SpiritState p, SpiritState t, HpVar hp, bool passive)
    {
        var x = _extra!;
        x.Attackers.Add((p, t));
        void Justice(SpiritState pet, bool dealt)
        {
            if (pet.Id != 3251 || !x.Until.TryGetValue(pet, out uint end) || end <= _round || end == _round + 5) return;
            if (hp.HitTimes != 1) { Unknown(pet, D.JusticePower); return; }
            if ((dealt ? hp.HpV >= -100 : hp.HpV <= -200) && x.Justice.Add((pet, dealt)))
                Gain(pet, D.JusticePower, 8);
        }
        Justice(p, true); Justice(t, false);
        if (!Has(t, D.DuetDomain)) return;
        if (BloodRules.HasAwakenedTalent(t, 53) || passive && hp.HitTimes > 1)
        {
            x.UncertainLaw.Add(p);
            if (passive || Has(p, D.DuetLaw)) Put(p, D.DuetLaw, D.DuetLaw.Description);
        }
        else if (passive) AddLaw(t, p, 3314);
    }

    private IEnumerable<SpiritState> Side(SpiritState pet) =>
        Battle.MySpirits.Contains(pet) ? Battle.MySpirits : Battle.RivalSpirits;

    private void AddLaw(SpiritState source, SpiritState t, uint partner)
    {
        if (_extra!.UncertainLaw.Contains(t)) Put(t, D.DuetLaw, D.DuetLaw.Description);
        else Gain(t, D.DuetLaw, 5, Side(source).Any(p => p.Id == partner) ? 2 : 1);
    }

    private void Orchid(SpiritState t, CombatCatalog? cat)
    {
        var side = Side(t);
        if (side.Any(p => p.Id == 0 || p.MaxHp == 0)) return;
        var bench = side.Where(p => p != t && !p.Died).OrderByDescending(p => p.Hp).ToArray();
        if (bench.Length == 0) return;
        var best = bench[0];
        if (bench.Length > 1 && bench[1].Hp == best.Hp)
        {
            foreach (var q in bench.Where(p => p.Hp == best.Hp)) Unknown(q, D.OrchidSeal);
            return;
        }
        if (cat?.Spirit(t.Id)?.Features is { Length: > 0 } attrs && attrs[0] > 0)
            Gain(best, D.OrchidSeal, int.MaxValue, attrs.Contains(9) || attrs.Contains(11) ? 2 : 1);
        else { Unknown(best, D.OrchidSeal); Put(best, D.OrchidSeal, D.OrchidSeal.Description); }
    }

    private void Blaze(SpiritState t, uint uid)
    {
        if (_incomplete || _extra!.RandomSeal.Contains(uid)) return;
        var team = Side(t);
        if (team.Any(q => q.MaxHp == 0 || q.Id == 0)) return;
        var alive = team.Where(q => !q.Died).ToArray();
        var candidates = alive.Where(q => !Has(q, D.BlazeSeal)).ToArray();
        if (!Has(t, D.BlazeSeal)) Put(t, D.BlazeSeal, D.BlazeSeal.Description);
        else if (candidates.Length == 1) Put(candidates[0], D.BlazeSeal, D.BlazeSeal.Description);
        else if (candidates.Length > 1)
        {
            _extra.RandomSeal.Add(uid);
            // 四只以上存活时后续可能整队引爆。随机分配后已无法判断清除时点。
            if (alive.Length >= 4)
                foreach (var q in alive) Remove(q, D.BlazeSeal);
            return;
        }
        if (alive.Length >= 4 && alive.All(q => Has(q, D.BlazeSeal)))
            foreach (var q in team) Remove(q, D.BlazeSeal);
    }
}
