using System.Text.Json;

namespace Tianji.Core.Combat;

/// <summary>仅补充已知百分比回复效果的期限；系数仍由服务端字段决定。</summary>
public sealed class HealingRateWindowMechanics(CombatModel model)
{
    public const string Key = "healing_rate_window", StorageKey = "healing-rate/window";
    private readonly record struct Pet(uint Uin, byte Index);
    private readonly record struct Reduction(uint End, int Percent = 0);
    private readonly Dictionary<(Pet Source, Pet Target, uint Skill), Reduction> _reductions = new();
    private readonly Dictionary<Pet, uint> _daylight = new();
    private sealed record Preview(uint Applied, uint Remaining, bool Hidden, bool Exclusive);
    private readonly Dictionary<(Pet Source, Pet Target), Preview> _previews = new();
    private readonly Dictionary<Pet, byte?> _rates = new();
    private readonly Dictionary<uint, byte> _field = new();
    private readonly Dictionary<Pet, uint> _left = new();
    private readonly HashSet<string> _seen = new(StringComparer.Ordinal);
    private readonly HashSet<Pet> _acted = new();
    private uint _round, _decision, _miasmaEnd, _firstActor;
    private bool Known(uint uid) => uid != 0 && (uid == model.MyUin || uid == model.RivalUin);
    private SpiritState? Find(Pet p) => !Known(p.Uin) ? null : BattleState.Find(p.Uin == model.MyUin ? model.MySpirits : model.RivalSpirits, p.Index);
    private bool Retired(Pet p) => _left.TryGetValue(p, out uint end) && end >= _round && _field.GetValueOrDefault(p.Uin) != p.Index;
    private void Enter(uint uid, byte next)
    {
        if (Find(new(uid, next)) is not { Id: > 0 }) return;
        byte old = _field.GetValueOrDefault(uid);
        if (old == next) return;
        if (old > 0)
        {
            var leaving = new Pet(uid, old); _daylight.Remove(leaving);
            foreach (var key in _previews.Keys.Where(k => k.Source == leaving || k.Target == leaving).ToArray()) _previews.Remove(key);
            foreach (var key in _reductions.Keys.Where(k => k.Target == leaving
                || k.Skill is (2855 or NightKingMechanics.Flame) && k.Source == leaving).ToArray()) _reductions.Remove(key);
            _left[leaving] = Math.Max(_round, model.Round) + 1;
        }
        _field[uid] = next; _left.Remove(new(uid, next));
    }
    public void Reset()
    {
        _reductions.Clear(); _daylight.Clear(); _previews.Clear(); _rates.Clear(); _field.Clear(); _left.Clear(); _seen.Clear(); _acted.Clear();
        _round = _decision = _miasmaEnd = _firstActor = 0;
        foreach (var sp in model.MySpirits.Concat(model.RivalSpirits))
            foreach (var key in sp.TalentDisplayMarks.Keys.Where(k => k.StartsWith("healing-rate/", StringComparison.Ordinal)).ToArray()) sp.TalentDisplayMarks.Remove(key);
    }
    public void Begin()
    {
        _field[model.MyUin] = (byte)model.MyActiveIndex; _field[model.RivalUin] = (byte)model.RivalActiveIndex;
        _miasmaEnd = model.State.WeatherId == 8 ? model.State.WeatherEndRound : 0;
        foreach (var (uid, team) in new[] { (model.MyUin, model.MySpirits), (model.RivalUin, model.RivalSpirits) })
            foreach (var sp in team) _rates[new(uid, (byte)sp.Index)] = sp.HealingRate;
        Publish();
    }
    public void OnReplace(ReplaceSpirit change) { Enter(change.Id, change.NewIndex); Publish(); }
    public bool BeginDecision(uint round) { _decision = Math.Max(_decision, round); return Publish(); }
    private static bool Executed(AttackResInfo a) => a.AttackAffects.Any(f => f.HasHpReceipt() || f.HasAllHp || f.BuffVars.Count > 0 || f.ImmunityVars.Count > 0
        || f.ProVars != new SpiritProps(0, 0, 0, 0, 0, 0, 0, 0));
    public void ObserveRound(FightResult frame, Func<AttackResInfo, int, bool>? implicitUse = null,
        Func<AttackResInfo, (int Percent, uint Start)?>? flameReductionAt = null)
    {
        if (frame.Round < _round || frame.Round < model.Round) return;
        if (_field.Count == 0) Begin();
        if (frame.Round > _round) { _round = frame.Round; _seen.Clear(); _acted.Clear(); _firstActor = 0; }
        int order = 0;
        foreach (var a in frame.Blocks.Select(b => b.Value).OfType<AttackResInfo>())
        {
            order++;
            if (!Known(a.OffenseId) || !_seen.Add(JsonSerializer.Serialize(a))) continue;
            var source = new Pet(a.OffenseId, a.OffenseIndex); var target = new Pet(a.DefenseId, a.DefenseIndex);
            if (a.SkillType != 2 && Retired(source)) continue;
            byte? beforeRate = _rates.GetValueOrDefault(target);
            if (!CombatModel.IsPpOnlySupplement(a))
            {
                RecordRate(source, a.MyDetreat);
                RecordRate(target, a.OtherDetreat);
            }
            // 140541的NPC1002为空效果真实变化招；跨包保留首个行动方，纯PP不能抢先手。
            bool formal = a.SkillType is >= 1 and <= 4 && !CombatModel.IsPpOnlySupplement(a) && !Retired(source);
            bool actual = formal || a.SkillType == 5 && (a.SkillId == 3496 && Executed(a)
                || a.SkillId == 3351 && implicitUse?.Invoke(a, order) == true);
            if (actual && _firstActor == 0) _firstActor = source.Uin;
            bool first = _firstActor == source.Uin;
            if (a.SkillType == 2 && a.SkillId is >= 1 and <= 6) Enter(a.OffenseId, (byte)a.SkillId);
            else if (a.SkillType == 1 && Executed(a) && !Retired(source)) Enter(source.Uin, source.Index);
            if (a.SkillType != 5 && Executed(a) && !Retired(target)) Enter(target.Uin, target.Index);
            bool active = formal && _acted.Add(source);
            if (actual)
                foreach (var key in _previews.Keys.Where(k => _previews[k].Applied < _round
                    && (k.Target == source && first || k.Source == source)).ToArray())
                    _previews[key] = _previews[key] with { Hidden = true };
            // 103558实录R3：来源主动头仍为70%，随后的法天type5才归0。
            // Ready不删除末轮；以到期结算/来源行动后的服务端系数确认解除。
            foreach (var key in _reductions.Keys.Where(k => _reductions[k].End <= _round).ToArray())
                if (key.Skill == 2855 && key.Source == source && active || (key.Skill is 2136 or 3814)
                    && (key.Source == source && (key.Skill == 2136 || key.Target == target) && a.SkillId == key.Skill && a.SkillType == 5
                        || (active || Executed(a)) && (key.Target == source && a.MyDetreat is 0 or 100
                            || key.Target == target && a.OtherDetreat is 0 or 100))
                    || key.Skill == NightKingMechanics.Flame && key.Source == source && key.Target == target
                        && a.SkillId == key.Skill && a.SkillType == 5
                        && (a.OtherDetreat == 0 || a.OtherDetreat > beforeRate))
                    _reductions.Remove(key);
            // 221607/223713 R14：已知增疗105%/115%时，法天象地实收整数系数73%/80%。
            if (a.SkillId == 2136 && active && a.SkillType == 1 && !a.IsMiss && Executed(a) && a.OtherDetreat > 0
                && !Retired(source) && !Retired(target) && source.Uin != target.Uin && Find(target) is { Hp: > 0 })
            {
                var key = (source, target, a.SkillId);
                int previousRate = beforeRate is > 0 ? beforeRate.GetValueOrDefault() : 100;
                bool repeated = a.OtherDetreat == beforeRate && _reductions.TryGetValue(key, out var existing)
                    && existing.End >= _round;
                bool fearApplied = a.AttackAffects.Any(f => f.Id == target.Uin && f.Index == target.Index
                    && f.BuffVars.Any(b => b is { Id: 8, BuffType: 1 }));
                if (!fearApplied && (a.OtherDetreat == previousRate * 70 / 100 || repeated))
                    _reductions[key] = new(_round + 2);
            }
            // 宣叙实录由中性系数跳至75%，也有115%变86%的叠加分支。
            // 叠加需已知魅惑及相符的变化；已有本来源时，已知魅惑与同一系数支持重施。
            if (a.SkillId == 3814 && active && a.SkillType == 1 && !a.IsMiss && Executed(a)
                && !Retired(target) && source.Uin != target.Uin && Find(target) is { Hp: > 0 } victim
                && ((beforeRate is 0 or 100) && a.OtherDetreat == 75
                    || victim.Charmed && beforeRate is byte rateBefore && a.OtherDetreat > 0
                        && (Math.Abs(4 * a.OtherDetreat - 3 * rateBefore) <= 3
                            || a.OtherDetreat == rateBefore && _reductions.ContainsKey((source, target, 3814)))))
                _reductions[(source, target, 3814)] = new(_round + 3);
            if (a.SkillId == NightKingMechanics.Flame && !Retired(target)
                && flameReductionAt?.Invoke(a) is { } reduction)
            {
                var flameKey = (source, target, NightKingMechanics.Flame);
                if (reduction.Percent == 0) _reductions.Remove(flameKey);
                else _reductions[flameKey] = new(reduction.Start + 3, reduction.Percent);
            }
            if (active && a.SkillType == 1 && a.SkillId == 2855 && !a.IsMiss && (Executed(a) || a.OtherDetreat == 70))
                _daylight[source] = _round + 6;
            // 日月窗口每轮重新判断先手，不只看2855的首段。上一轮的1回合覆盖下轮对手先手。
            if (active && a.SkillType == 1 && _daylight.GetValueOrDefault(source) > _round
                && first && !Retired(target)
                && Find(target) is { Hp: > 0 } && a.OtherDetreat == 70)
            {
                _reductions[(source, target, 2855)] = new(_round + 1);
                bool exclusive = beforeRate is 0 or 100
                    || _previews.TryGetValue((source, target), out var prior) && prior.Exclusive;
                _previews[(source, target)] = new(_round, _daylight[source] - _round, false, exclusive);
            }
            if (a.Weather != 0) _miasmaEnd = a.Weather == 8 ? _round + a.SkillBgFlag : 0;
        }
        Publish();
    }
    private void RecordRate(Pet pet, byte rate)
    {
        if (!Known(pet.Uin)) return;
        _rates[pet] = rate;
        foreach (var key in _previews.Keys.Where(k => k.Target == pet).ToArray())
            if (rate != 70) _previews.Remove(key);
            else if (_daylight.GetValueOrDefault(key.Source) <= _round)
                _previews[key] = _previews[key] with { Exclusive = false };
    }
    public bool Refresh() => Publish();

    // Offline reference. A mark can have more than one simultaneous source; the
    // countdown shown for an elapsed window remains one until the source acts.
    internal IEnumerable<object> ReadWindows(uint owner, int index)
    {
        var pet = new Pet(owner, (byte)index);
        if (_field.GetValueOrDefault(owner) != index || Find(pet) is not { } spirit) yield break;
        uint now = Math.Max(_round, _decision);
        if (spirit.Hp > 0)
        {
            foreach (var (key, reduction) in _reductions.Where(k => k.Key.Target == pet
                && k.Key.Skill is 2136 or 3814 or NightKingMechanics.Flame)
                .OrderBy(k => k.Key.Skill).ThenBy(k => k.Key.Source.Uin).ThenBy(k => k.Key.Source.Index))
                yield return new { skill = key.Skill, source = key.Source.Uin, sourceIndex = key.Source.Index,
                    remaining = reduction.End > now ? reduction.End - now : 1u,
                    percent = key.Skill switch { 2136 => 30, 3814 => 25, _ => reduction.Percent } };
        }
        uint weatherRound = model.Finished != 0 ? model.Round : now;
        if (_miasmaEnd > weatherRound && (spirit.Hp > 0 || model.Finished != 0 && spirit.HealingRate is > 0 and not 100))
            yield return new { weather = 8, remaining = _miasmaEnd - weatherRound };
    }

    private bool Publish()
    {
        uint now = Math.Max(_round, _decision); bool changed = false;
        // 终局仍保留实收回复系数，按结束回合冻结对应的剩余场地时间。
        uint miasmaRound = model.Finished != 0 ? model.Round : now;
        foreach (var source in _daylight.Keys.Where(p => Find(p) is not { Hp: > 0 }).ToArray()) _daylight.Remove(source);
        foreach (var key in _reductions.Keys.Where(k => Find(k.Target) is not { Hp: > 0 }
            || k.Skill is (2855 or NightKingMechanics.Flame) && Find(k.Source) is not { Hp: > 0 }
            || k.Skill == NightKingMechanics.Flame && _reductions[k].End < now).ToArray()) _reductions.Remove(key);
        foreach (var key in _previews.Keys.Where(k => Find(k.Target) is not { Hp: > 0 } || Find(k.Source) is not { Hp: > 0 }).ToArray()) _previews.Remove(key);
        foreach (var (uid, team) in new[] { (model.MyUin, model.MySpirits), (model.RivalUin, model.RivalSpirits) })
        foreach (var sp in team)
        {
            var parts = new List<string>(); var p = new Pet(uid, (byte)sp.Index);
            bool active = _field.GetValueOrDefault(uid) == sp.Index;
            if (sp.Hp > 0 && active)
            {
                foreach (var (key, reduction) in _reductions.Where(k => k.Key.Target == p))
                    if (key.Skill is 2136 or 3814 or NightKingMechanics.Flame)
                    {
                        string source = key.Skill switch
                        {
                            NightKingMechanics.Flame => $"堕魂冥焰：回复降低{reduction.Percent}%",
                            3814 => "宣叙凝华：回复降低25%",
                            _ => "法天象地",
                        };
                        parts.Add(reduction.End > now ? $"{source}：剩余{reduction.End - now}回合"
                            : $"{source}：剩余1回合（施放方本回合行动结算后解除）");
                    }
            }
            if (active && _miasmaEnd > miasmaRound
                && (sp.Hp > 0 || model.Finished != 0 && sp.HealingRate is > 0 and not 100))
                parts.Add($"瘴气环境：剩余{_miasmaEnd - miasmaRound}回合");
            foreach (var key in sp.TalentDisplayMarks.Keys.Where(k => k.StartsWith("healing-rate/daylight/", StringComparison.Ordinal)).ToArray())
                changed |= sp.TalentDisplayMarks.Remove(key);
            foreach (var (key, preview) in _previews.Where(k => k.Key.Target == p))
            {
                string name = $"healing-rate/daylight/{key.Source.Uin}/{key.Source.Index}";
                sp.TalentDisplayMarks[name] = new(Key,
                    $"日月齐光：减疗预告{preview.Remaining}回合\n实际减疗为一次行动窗口，包含对手本轮后手及下轮先手；预告隐藏不改变回复系数。")
                { HealingPreviewName = "日月齐光", HealingPreviewCount = preview.Remaining.ToString(),
                    HealingPreviewHidden = preview.Hidden, ExclusiveDaylightRate = preview.Exclusive,
                    HealingSourceUin = key.Source.Uin, HealingSourceIndex = key.Source.Index,
                    HealingExpiresAfterSourceAction = preview.Applied + 1 };
                changed = true;
            }
            if (parts.Count == 0) { changed |= sp.TalentDisplayMarks.Remove(StorageKey); continue; }
            var mark = new TalentDisplayMark(Key, string.Join("\n", parts));
            if (!sp.TalentDisplayMarks.TryGetValue(StorageKey, out var old) || old != mark)
            { sp.TalentDisplayMarks[StorageKey] = mark; changed = true; }
        }
        return changed;
    }
}
