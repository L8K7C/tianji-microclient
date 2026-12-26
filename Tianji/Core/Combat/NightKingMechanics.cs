using System.Text.Json;

namespace Tianji.Core.Combat;

/// <summary>寂夜魔王·血之传承的自身资源观察器。只写展示记录，不改HP、PP或实际技能效果。</summary>
public sealed class NightKingMechanics(CombatModel model)
{
    public const uint Species = 2980, Guard = 2710, Flame = 2711, Bone = 2712, Star = 2713;
    public const ushort Talent = 35;
    private const string Key = "night_king/self";
    private const string ExecuteKey = "night_king/execute";
    private readonly record struct Pet(uint Uin, byte Index);
    private sealed class Blood
    {
        public HashSet<int> Layers = new() { 0 };
        public bool Entered;
        public readonly HashSet<(uint Skill, Pet Target)> HitTargets = new();
    }
    private sealed class Use
    {
        public required Blood Blood;
        public required int[] Before;
        public required Pet Target;
        public uint Skill;
        public bool NewTarget, Hit, Miss;
        public readonly HashSet<int> HpCandidates = new();
        public int MaxHp, Weather;
        public readonly HashSet<string> Effects = new(StringComparer.Ordinal);
    }
    private readonly Dictionary<Pet, Blood> _blood = new();
    private readonly Dictionary<uint, byte> _active = new();
    private readonly Dictionary<uint, (byte Index, uint Skill, byte Type)> _choices = new();
    private readonly Dictionary<Pet, Use> _uses = new();
    private readonly Dictionary<AttackResInfo, int> _flameLayers = new();
    private readonly Dictionary<Pet, uint> _retired = new();
    private readonly HashSet<(uint Uin, byte Index, uint Skill, byte Type)> _placements = new();
    private uint _round;
    private uint _displayRound;
    private bool _begun;
    private CombatCatalog? _catalog;
    private bool Known(uint uid) => uid != 0 && (uid == model.MyUin || uid == model.RivalUin);
    private uint Enemy(uint uid) => uid == model.MyUin ? model.RivalUin : model.MyUin;
    private SpiritState? Find(Pet p) => Known(p.Uin) ? BattleState.Find(p.Uin == model.MyUin ? model.MySpirits : model.RivalSpirits, p.Index) : null;
    private bool Eligible(Pet p) => Find(p) is { } sp && (BloodRules.HasAwakenedTalent(sp, Talent)
        || p.Uin == model.RivalUin && sp.Id == Species && sp.TalentId == 0);
    private Blood? Ensure(Pet p)
    {
        if (!Eligible(p)) return null;
        if (!_blood.TryGetValue(p, out var b)) _blood[p] = b = new();
        return b;
    }
    public void Reset()
    {
        _blood.Clear(); _active.Clear(); _choices.Clear(); _uses.Clear(); _retired.Clear(); _placements.Clear();
        _flameLayers.Clear();
        _round = _displayRound = 0; _begun = false; _catalog = null;
        foreach (var sp in model.MySpirits.Concat(model.RivalSpirits))
        {
            sp.TalentDisplayMarks.Remove(Key);
            sp.TalentDisplayMarks.Remove(ExecuteKey);
        }
    }
    public void Begin()
    {
        _begun = true;
        _active[model.MyUin] = (byte)model.MyActiveIndex; _active[model.RivalUin] = (byte)model.RivalActiveIndex;
        foreach (var (uid, team) in new[] { (model.MyUin, model.MySpirits), (model.RivalUin, model.RivalSpirits) })
            foreach (var sp in team)
                if (Ensure(new(uid, (byte)sp.Index)) is { } blood && _active.GetValueOrDefault(uid) == sp.Index) blood.Entered = true;
        Publish();
    }
    private void Switch(uint uid, byte next, uint round, bool explicitChange = false)
    {
        if (!Known(uid) || next is < 1 or > 6 || Find(new(uid, next)) is not { Id: > 0 }) return;
        byte old = _active.GetValueOrDefault(uid);
        if (old == next) return;
        if (!explicitChange && _retired.GetValueOrDefault(new(uid, next)) >= round && round > 0) return;
        _retired.Remove(new(uid, next));
        if (old > 0)
        {
            var leaving = new Pet(uid, old);
            _retired[leaving] = round;
            if (_blood.TryGetValue(leaving, out var b)) b.Layers = b.Layers.Select(n => n - n / 2).ToHashSet();
            _uses.Remove(leaving);
        }
        _active[uid] = next;
        if (Ensure(new(uid, next)) is { } incoming)
        {
            incoming.Layers = new() { incoming.Entered ? 2 : 0 };
            incoming.Entered = true;
        }
    }
    public void OnReplace(ReplaceSpirit cs)
    {
        if (!_begun) Begin();
        Switch(cs.Id, cs.NewIndex, Math.Max(_round, model.Round) + 1, explicitChange: true);
        Publish();
    }
    public void ObserveRound(FightResult result, CombatCatalog? catalog, Action<string>? trace = null)
    {
        _flameLayers.Clear();
        if (!_begun) Begin();
        if (_blood.Count == 0 || result.Round < _round || result.Round < model.Round) return;
        _catalog = catalog ?? _catalog;
        if (result.Round != _round)
        {
            _round = result.Round; _choices.Clear(); _uses.Clear(); _placements.Clear();
        }
        foreach (var a in result.Blocks.Select(b => b.Value).OfType<AttackResInfo>())
        {
            if (!Known(a.OffenseId)) continue;
            if (a.SkillType is >= 1 and <= 4) _choices.TryAdd(a.OffenseId, (a.OffenseIndex, a.SkillId, a.SkillType));
            bool placement = a.SkillType is >= 1 and <= 4
                && _placements.Add((a.OffenseId, a.OffenseIndex, a.SkillId, a.SkillType));
            if (placement)
            {
                if (a.SkillType == CombatSession.SkillTypeChangeSpirit)
                {
                    if (a.SkillId is >= 1 and <= 6) Switch(a.OffenseId, (byte)a.SkillId, result.Round, explicitChange: true);
                }
                else Switch(a.OffenseId, a.OffenseIndex, result.Round);
                Switch(a.DefenseId, a.DefenseIndex, result.Round);
            }
            var pet = new Pet(a.OffenseId, a.OffenseIndex);
            if (_active.GetValueOrDefault(pet.Uin) != pet.Index) continue;
            bool primary = a.SkillType == 1 && _choices.GetValueOrDefault(a.OffenseId) == (a.OffenseIndex, a.SkillId, a.SkillType);
            if (primary && a.SkillId == Flame && _blood.TryGetValue(pet, out var inheritance) && inheritance.Layers.Count == 1)
                _flameLayers[a] = inheritance.Layers.Single();
            bool power = a.SkillId is Bone or Star || _catalog?.Skill(a.SkillId) is { DamageType: 1 or 2 };
            bool supplement = a.SkillType == 5 && _uses.TryGetValue(pet, out var prior) && prior.Skill == a.SkillId;
            if ((!primary && !supplement) || !power || Ensure(pet) is not { } blood) continue;
            var target = new Pet(Enemy(pet.Uin), _active.GetValueOrDefault(Enemy(pet.Uin)));
            if (Find(target) is not { } foe) continue;
            if (!_uses.TryGetValue(pet, out var use)) _uses[pet] = use = new()
            {
                Blood = blood, Before = blood.Layers.ToArray(), Target = target, Skill = a.SkillId,
                NewTarget = a.SkillId is Bone or Star && !blood.HitTargets.Contains((a.SkillId, target)),
                MaxHp = foe.MaxHp, Weather = a.Weather != 0 ? a.Weather
                    : model.State.WeatherEndRound > result.Round ? model.State.WeatherId : 0,
            };
            if (use.Skill != a.SkillId || use.Target != target) continue;
            use.Miss |= a.IsMiss;
            if (a.Weather != 0) use.Weather = a.Weather;
            foreach (var af in a.AttackAffects.Where(f => f.Id == target.Uin && f.Index == target.Index))
            {
                if (!use.Effects.Add(JsonSerializer.Serialize(new { af.Id, af.Index, af.IsPp, af.HpVar }))) continue;
                if (af.HpVar.HitTimes == 0 && (af.IsPp || af.HpVar.HpV == 0)) continue;
                if (af.HpVar.HpV < 0)
                {
                    use.Hit = true;
                    use.HpCandidates.Add(af.HpVar.HpLeft);
                }
            }
            if (!use.Hit || use.Miss) continue;
            if (use.NewTarget) blood.HitTargets.Add((use.Skill, target));
            var next = new HashSet<int>();
            foreach (int old in use.Before)
            {
                int n = Math.Min(5, old + (use.NewTarget ? 1 : 0));
                // 帧未注明威力/追加固伤的阶段。各候选都套原公式；跨斩杀线时保留分支，
                // 不能把最后一段（可能已是斩杀）的血量当成血脉判定前血量。
                if (use.HpCandidates.Count > 0 && use.MaxHp > 0)
                {
                    int percent = 10 + n + (FavouredWeather(use.Weather) ? 5 : 0);
                    foreach (int hp in use.HpCandidates)
                        next.Add(100L * hp < (long)use.MaxHp * percent ? n - n / 2 : Math.Min(5, n + 1));
                }
                else { next.Add(n - n / 2); next.Add(Math.Min(5, n + 1)); }
            }
            blood.Layers = next;
            trace?.Invoke($"night-king round={result.Round} index={pet.Index} inheritance={string.Join('/', next.Order())}");
        }
        Publish();
    }
    internal int? FlameLayersAt(AttackResInfo action) =>
        _flameLayers.TryGetValue(action, out int layers) ? layers : null;
    internal int? ConfirmedLayers(uint owner, byte index) =>
        _blood.TryGetValue(new(owner, index), out var blood) && blood.Layers.Count == 1 ? blood.Layers.Single() : null;
    private bool FavouredWeather(int weather)
    {
        string name = (_catalog?.Weather(weather)?.Tooltip ?? "").Split('：')[0];
        return name.Contains("血月", StringComparison.Ordinal) || name.Contains("暗黑城", StringComparison.Ordinal);
    }
    /// <summary>状态落地/进入选招后刷新血线；不推进血之传承或实际战斗效果。</summary>
    public bool RefreshDisplay(CombatCatalog? catalog, uint? decisionRound = null)
    {
        _catalog = catalog ?? _catalog;
        // Ready后补到旧轮次或换宠通知，不能把已经到期的天气又显示为生效。
        _displayRound = Math.Max(_displayRound, decisionRound ?? model.Round);
        return Publish();
    }
    private static string ExecuteLine(int maxHp, int[] percentages)
    {
        if (maxHp <= 0)
            return percentages.Length == 1 ? $"斩杀<{percentages[0]}%"
                : $"斩杀线{percentages[0]}%～{percentages[^1]}%";
        // HP为整数且原文是“低于”，恰好百分比边界不能算可斩杀。
        int low = (int)(((long)maxHp * percentages[0] - 1) / 100);
        int high = (int)(((long)maxHp * percentages[^1] - 1) / 100);
        return low == high ? $"斩杀≤{low}血" : $"斩杀线{low}～{high}血";
    }
    private TalentDisplayMark? ExecuteMark(Pet pet, Blood blood, SpiritState source)
    {
        if (model.Finished != 0 || source.Died || _active.GetValueOrDefault(pet.Uin) != pet.Index) return null;
        var target = new Pet(Enemy(pet.Uin), _active.GetValueOrDefault(Enemy(pet.Uin)));
        if (Find(target) is not { Id: > 0, Died: false } foe) return null;
        uint atRound = Math.Max(_displayRound, Math.Max(_round, model.Round));
        bool favoured = model.State.WeatherEndRound > atRound && FavouredWeather(model.State.WeatherId);
        int[] Percents(int extra, bool boosted) => blood.Layers.Select(n => 10 + Math.Min(5, n + extra)
            + (boosted ? 5 : 0)).Distinct().Order().ToArray();
        string line = ExecuteLine(foe.MaxHp, Percents(0, favoured));
        string tip = "当前" + line + $"；目标#{target.Index}，最大精力" + (foe.MaxHp > 0 ? foe.MaxHp.ToString() : "未知")
            + "。\n按当前血之传承与天气计算；主动威力技能造成伤害后，剩余精力严格低于最大精力的(10+n)%才触发，血月或暗黑城再加5个百分点（不叠加）。"
            + "\n范围表示血之传承层数尚未确定；各候选血线均取严格低于百分比的最大整数。";
        foreach (var (skill, name) in new[] { (Bone, "漆骨生花"), (Star, "呼星唤魅") })
        {
            if (!source.SkillIds.Contains((ushort)skill)) continue;
            int extra = blood.HitTargets.Contains((skill, target)) ? 0 : 1;
            tip += "\n" + name + "：" + ExecuteLine(foe.MaxHp, Percents(extra, skill == Bone || favoured))
                + (extra == 1 ? "（命中新目标先加1层，上限5" : "（已命中过此目标")
                + (skill == Bone ? "；以本招命中且血月生效为前提）。" : "；按当前天气，命中并造成威力伤害后判定）。");
        }
        return new("blood_inheritance", tip, HoverOnly: true, Summary: line);
    }
    private bool Publish()
    {
        bool changed = false;
        foreach (var (pet, blood) in _blood)
        {
            if (Find(pet) is not { } sp) continue;
            string count = blood.Layers.Count == 1 ? blood.Layers.Single().ToString()
                : blood.Layers.Min() + "～" + blood.Layers.Max();
            var resource = new TalentDisplayMark("blood_inheritance",
                "血之传承：" + count + "/5\n首次登场0层，再次登场置2层；换下或触发斩杀损失一半，损失量向下取整。"
                + "\n漆骨/呼星命中新目标先额外加1层；主动威力伤害后未达斩杀线再加1层。"
                + "\n斩杀线为最大精力的(10+n)%，血月或暗黑城再加5%；严格低于该值才斩杀。"
                + "\n寂愁期间减伤(25+2n)%；堕魂未受先手伤害时减疗(15+5n)%。",
                HoverOnly: true, Summary: "血之传承" + count + "/5")
                { ResourceLayers = blood.Layers.Count == 1 ? blood.Layers.Single() : null };
            if (sp.TalentDisplayMarks.GetValueOrDefault(Key) != resource)
            {
                sp.TalentDisplayMarks[Key] = resource;
                changed = true;
            }
            if (ExecuteMark(pet, blood, sp) is { } execute)
            {
                if (sp.TalentDisplayMarks.GetValueOrDefault(ExecuteKey) != execute)
                {
                    sp.TalentDisplayMarks[ExecuteKey] = execute;
                    changed = true;
                }
            }
            else changed |= sp.TalentDisplayMarks.Remove(ExecuteKey);
        }
        return changed;
    }
}
