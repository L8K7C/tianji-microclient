using System.Text.Json;

namespace Tianji.Core.Combat;

/// <summary>
/// 乾坤武圣斩业展示推断。规则依据：2026-11-06 用户提供的涤尘/般若/一默解析，
/// 威光首回合消耗见本地 lkb_skills。未知的被动携带、PP、同块得层/消耗顺序保留候选值。
/// 不写实际HP/PP，不发送封包。
/// </summary>
public sealed class WuShengMechanics
{
    private readonly CombatModel _model;
    public WuShengMechanics(CombatModel model) => _model = model;
    private readonly record struct Counter(int Layers, int Actions, int Resists, int Weak, bool Expelled, bool Passive);
    private readonly Dictionary<(bool, int), HashSet<Counter>> _states = new();
    private readonly Dictionary<uint, AttackResInfo> _roundChoices = new();
    private readonly HashSet<uint> _roundActors = new();
    private readonly HashSet<string> _roundHeads = new(StringComparer.Ordinal), _roundDamage = new(StringComparer.Ordinal);
    private readonly HashSet<(uint Uin, int Index, uint TargetUin, int Target, uint Skill)> _singlePowerDamage = new();
    private readonly Dictionary<(uint, int), byte[]> _roundPps = new();
    private readonly Dictionary<(bool, int), Counter[]> _beforeActions = new();
    private readonly Dictionary<(bool, int), bool> _enemyBeforeActions = new();
    private readonly Dictionary<(bool, int), AttackResInfo> _actionHeaders = new();
    private readonly Dictionary<(bool, int), byte[]?> _actionTargetPps = new();
    private readonly Dictionary<(bool, int), (string Hp, bool TargetAlive)> _actionTargetPowerHp = new();
    private readonly Dictionary<(bool, int), List<(int[] Counts, bool Resisted)>> _afterActions = new();
    private sealed record GlowGrant(SpiritState Target, bool Marked, int SurvivalSource, uint GlowRound);
    private readonly Dictionary<(bool, int), GlowGrant> _glowGrants = new();
    private readonly Dictionary<(bool, int), (bool Damaged, int? Percent)> _glowHealing = new();
    private readonly HashSet<(bool, int)> _retired = new();
    private readonly HashSet<(uint Uin, int Index, uint Species)> _positivePpSources = new();
    private readonly Dictionary<(bool, int), (uint Uin, int Index, uint Species)> _actionPositivePpSources = new();
    private readonly record struct WanxiangEntry(uint Species, int? Uses);
    private readonly Dictionary<(bool, int), WanxiangEntry> _wanxiangEntries = new();
    private readonly Dictionary<(uint Uin, byte Index, byte Type), int?> _wanxiangActions = new();
    private bool _rivalNpc, _rivalPlayer;
    private int _mine, _rival;
    private uint _round;

    public void Reset()
    {
        _states.Clear(); _retired.Clear(); _positivePpSources.Clear(); _rivalNpc = _rivalPlayer = false;
        _wanxiangEntries.Clear();
        _mine = _rival = 0; _round = 0;
        ClearRound();
        foreach (var sp in _model.MySpirits.Concat(_model.RivalSpirits)) ClearProgress(sp);
    }
    public void SyncActive() => Sync(ObservedIndex(true, _model.MyActiveIndex), ObservedIndex(false, _model.RivalActiveIndex));
    private SpiritState? Find(bool mine, int index) => BattleState.Find(mine ? _model.MySpirits : _model.RivalSpirits, index);

    public void OnReplace(ReplaceSpirit change)
    {
        bool mine = change.Id == _model.MyUin;
        if ((!mine && change.Id != _model.RivalUin) || change.OldIndex == change.NewIndex
            || Find(mine, change.NewIndex) is not { Id: > 0 }) return;
        ExplicitEnter(mine, change.NewIndex, change.OldIndex, confirmedEntry: true);
    }

    private void ExplicitEnter(bool mine, int next, int old, bool confirmedEntry = false)
    {
        int current = mine ? _mine : _rival;
        if (confirmedEntry && current != next && Find(mine, next) is { Id: > 0 } entering)
            _wanxiangEntries[(mine, next)] = new(entering.Id, 0);
        if (old is >= 1 and <= 6 && old != next) _retired.Add((mine, old));
        if (current is >= 1 and <= 6 && current != next) _retired.Add((mine, current));
        _retired.Remove((mine, next)); // 合法type2或0007明确返场，重新开始自身三项进度。
        Sync(mine ? next : _mine, mine ? _rival : next);
    }

    private int ObservedIndex(bool mine, int next) => _retired.Contains((mine, next)) ? (mine ? _mine : _rival) : next;
    private bool RetiredCaster(AttackResInfo a) => a.SkillType is 1 or 5
        && CombatModel.IsPpOnlySupplement(a) && _retired.Contains((a.OffenseId == _model.MyUin, (int)a.OffenseIndex));

    private int ObserveIndex(bool mine, int next, bool realHead)
    {
        int current = mine ? _mine : _rival;
        // 真HP/状态/全队HP以及原本允许的空头仍能确认返场；退场保护只防纯PP旧头。
        if (realHead && next != current && Find(mine, next) is { Id: > 0 }) ExplicitEnter(mine, next, current);
        return ObservedIndex(mine, next);
    }

    private void Sync(int mine, int rival)
    {
        foreach (var (side, before, after) in new[] { (true, _mine, mine), (false, _rival, rival) })
        {
            if (before != after)
            {
                _wanxiangEntries.Remove((side, before));
                _states.Remove((side, before));
                _beforeActions.Remove((side, before)); _enemyBeforeActions.Remove((side, before));
                _actionHeaders.Remove((side, before)); _actionTargetPps.Remove((side, before));
                _actionTargetPowerHp.Remove((side, before)); _actionPositivePpSources.Remove((side, before));
                _afterActions.Remove((side, before));
                _glowHealing.Remove((side, before));
                if (Find(side, before) is { } leaving)
                {
                    leaving.ZhanYeStates = 0; leaving.ZhanYe = leaving.ZhanActions = 0;
                    ClearProgress(leaving);
                }
            }
            var sp = Find(side, after);
            if (sp is { Id: > 0 } && (!_wanxiangEntries.TryGetValue((side, after), out var entry) || entry.Species != sp.Id))
                _wanxiangEntries[(side, after)] = new(sp.Id,
                    before == 0 && _model.Round == 0 && _model.StartedAt != default ? 0 : null);
            if (!RuleBook.Is(sp, PassiveKind.WuSheng) || _states.ContainsKey((side, after))) continue;
            bool known = sp!.SkillIds.Contains((ushort)3694);
            var options = new HashSet<Counter> { new(0, 0, 0, 0, false, known) };
            if (!known && sp.SkillIds.Any(id => id == 0)) options.Add(new(0, 0, 0, 0, false, true));
            _states[(side, after)] = options;
        }
        _mine = mine; _rival = rival;
        Refresh();
    }

    public void Refresh()
    {
        foreach (var (key, states) in _states)
        {
            if (Find(key.Item1, key.Item2) is not { } sp) continue;
            sp.ZhanYeStates = states.Aggregate(0, (mask, s) => mask | (1 << s.Layers));
            sp.ZhanYe = Enumerable.Range(0, 5).First(n => (sp.ZhanYeStates & (1 << n)) != 0);
            sp.ZhanActions = states.Min(s => s.Actions);
            sp.ZhanPassiveStates = states.Aggregate(0, (mask, s) => mask | (s.Passive ? 2 : 1));
            // 这里只投影私有候选，不把三种余数合并，也不把未携带候选的0冒充已确认进度。
            var carried = states.Where(s => s.Passive).ToArray();
            sp.ZhanActionProgressStates = carried.Aggregate(0, (mask, s) => mask | (1 << s.Actions));
            sp.ZhanResistProgressStates = carried.Aggregate(0, (mask, s) => mask | (1 << s.Resists));
            sp.ZhanWeakProgressStates = carried.Aggregate(0, (mask, s) => mask | (1 << s.Weak));
        }
    }

    private static void ClearProgress(SpiritState sp)
    {
        sp.ZhanActionProgressStates = sp.ZhanResistProgressStates = sp.ZhanWeakProgressStates = sp.ZhanPassiveStates = 0;
    }

    private void Map((bool, int) key, Func<Counter, IEnumerable<Counter>> change)
    {
        if (_states.TryGetValue(key, out var states)) _states[key] = states.SelectMany(change).ToHashSet();
    }
    private static Counter GainAction(Counter s) => !s.Passive ? s : s with
    {
        Actions = (s.Actions + 1) % 2, Layers = Math.Min(4, s.Layers + (s.Actions == 1 ? 1 : 0)),
    };

    /// <summary>在状态层之前按 wire 顺序读取本回合；PP前缀也可开始正式动作，重复补块不再计次。</summary>
    public void ObserveRound(FightResult result, CombatCatalog? cat)
    {
        if (result.Round < _round) return;
        if (result.Round > _round)
        {
            // 没有观察到的自然轮可能用过万象；不能把缺帧前的精确次数继续当完整累计。
            if (result.Round - _round > 1)
                foreach (var key in _wanxiangEntries.Keys.ToArray())
                    _wanxiangEntries[key] = _wanxiangEntries[key] with { Uses = null };
            _round = result.Round; ClearRound();
            foreach (var (uid, team) in new[] { (_model.MyUin, _model.MySpirits), (_model.RivalUin, _model.RivalSpirits) })
                foreach (var sp in team.Where(s => s.PpKnown)) _roundPps[(uid, sp.Index)] = (byte[])sp.Pps.Clone();
        }
        SyncActive();
        ObservePpSourceContext(result, cat);
        var learnedChoices = new HashSet<uint>();
        foreach (var block in result.Blocks)
        {
            if (block.Value is not AttackResInfo a || a.SkillType is not (>= 1 and <= 4) || RetiredCaster(a)
                || a.OffenseId != _model.MyUin && a.OffenseId != _model.RivalUin) continue;
            if (_roundChoices.TryAdd(a.OffenseId, a)) learnedChoices.Add(a.OffenseId);
            else if (!_roundActors.Contains(a.OffenseId) && _roundChoices[a.OffenseId] is { SkillType: 1 } prior
                && a.SkillType == 1 && a.OffenseIndex == prior.OffenseIndex && !SameAction(a, prior)
                && CombatModel.IsPpOnlySupplement(prior) && !CombatModel.IsPpOnlySupplement(a))
            {
                // 同包尚未结算时才排除不同技能的纯PP旧头；不能把合法PP首帧整体丢掉。
                // 同技能PP/HP仍共享首帧基线，已结算动作也不能被后到另一招倒改。
                _roundChoices[a.OffenseId] = a;
                learnedChoices.Add(a.OffenseId);
            }
        }
        // 后到的对手正式招式可排除旧消费候选；只重算已冻结的行动基线，不改当时的敌我先后。
        foreach (var key in _actionHeaders.Where(p => learnedChoices.Contains(p.Value.DefenseId)).Select(p => p.Key).ToArray())
            RebuildAction(key, cat);
        foreach (var block in result.Blocks)
        {
            if (block.Value is not AttackResInfo a) continue;
            bool mine = a.OffenseId == _model.MyUin;
            if (!mine && a.OffenseId != _model.RivalUin) continue;
            if (RetiredCaster(a)) continue;
            // type2的offenseIndex仍可能是离场位，skillId才是换入目标；先按目标同步，
            // 避免0007先到时临时退回旧宠、清掉新宠已建立的候选。
            int swappedIn = a.SkillType == CombatSession.SkillTypeChangeSpirit && a.SkillId is >= 1 and <= 6 &&
                Find(mine, (int)a.SkillId) is { Id: > 0 } ? (int)a.SkillId : 0;
            int offenseIndex = swappedIn > 0 ? swappedIn : a.OffenseIndex;
            if (swappedIn > 0) ExplicitEnter(mine, swappedIn, a.OffenseIndex, confirmedEntry: true);
            bool realHead = a.SkillType is 1 or 5 && !CombatModel.IsPpOnlySupplement(a);
            int my = ObserveIndex(true, _model.AttackActiveIndex(a, _model.MyUin, _mine), realHead);
            int rival = ObserveIndex(false, _model.AttackActiveIndex(a, _model.RivalUin, _rival), realHead);
            // 同一动作的PP/HP补块不能再次解释旧位号并清掉已经换上的宠物进度。
            if (_roundHeads.Add(JsonSerializer.Serialize(new { a.OffenseId, a.OffenseIndex, a.DefenseId, a.DefenseIndex, a.SkillType, a.SkillId })))
                Sync(my > 0 ? my : _mine, rival > 0 ? rival : _rival);
            bool active = _roundChoices.TryGetValue(a.OffenseId, out var chosen) && SameAction(a, chosen);
            bool newAction = active && _roundActors.Add(a.OffenseId);
            uint enemy = mine ? _model.RivalUin : _model.MyUin;
            bool enemyBefore = _roundActors.Contains(enemy);
            var key = (mine, offenseIndex);
            ObserveWanxiang(a, key, newAction);
            // 观察到涤尘实际使用，才能把原先隐藏技能的“未携带”候选排除。
            if (a.SkillId == 3694 && (a.SkillType is 1 or 5) && _states.TryGetValue(key, out var old))
            {
                _states[key] = old.Select(s => s with { Passive = true }).ToHashSet();
                if (_beforeActions.TryGetValue(key, out var prior)) _beforeActions[key] = prior.Select(s => s with { Passive = true }).ToArray();
            }

            foreach (var affect in a.AttackAffects)
                if (affect.IsPp) _roundPps[(affect.Id, affect.Index)] = (byte[])affect.PpVar.Clone();

            if (newAction && _states.TryGetValue(key, out var beforeStates))
            {
                _beforeActions[key] = beforeStates.ToArray(); _enemyBeforeActions[key] = enemyBefore;
                _afterActions[key] = new();
                // 一默需本次删PP后的技能阶段读数；旧施放前基线不能证明删后空槽数量。
                _actionTargetPps[key] = a.SkillId != 3698 && _roundPps.TryGetValue((enemy, a.DefenseIndex), out var initialPp)
                    ? (byte[])initialPp.Clone() : null;
                var ppSource = PpSource(enemy, a.DefenseIndex);
                if (_positivePpSources.Contains(ppSource)) _actionPositivePpSources[key] = ppSource;
                else _actionPositivePpSources.Remove(key);
            }
            if (active && _beforeActions.ContainsKey(key))
            {
                if (!_actionHeaders.TryGetValue(key, out var action))
                    _actionHeaders[key] = action = new AttackResInfo { OffenseId = a.OffenseId, OffenseIndex = a.OffenseIndex,
                        DefenseId = a.DefenseId, DefenseIndex = a.DefenseIndex, OffenseType = a.OffenseType, DefenseType = a.DefenseType,
                        SkillType = a.SkillType, SkillId = a.SkillId, IsMiss = a.IsMiss };
                // PP尾块的默认false不能抹掉已明确的miss；只更新私有动作头，不修改原封包对象。
                action.IsMiss |= a.IsMiss;
                if (action.DefenseIndex == 0 && a.DefenseIndex > 0) { action.DefenseId = a.DefenseId; action.DefenseIndex = a.DefenseIndex; }
                // 只用本动作携带的敌方绝对PP细化消费，不能拿随后另一个动作的PP来倒改本次结算。
                if (action.SkillId == 3698) ObserveYimoPps(key, a, action, enemy);
                else
                {
                    var targetPp = a.AttackAffects.LastOrDefault(af => af.Id == enemy && af.Index == action.DefenseIndex && af.IsPp);
                    if (targetPp is not null) _actionTargetPps[key] = (byte[])targetPp.PpVar.Clone();
                }
                ObserveGlowHealing(key, a);
                RebuildAction(key, cat);
            }

            // 当前块中位于技能阶段之后的非零PP只供后续动作作为来源证据，不能反证先前全零前缀。
            foreach (var af in a.AttackAffects)
                if (af.IsPp) RememberPositivePp(af.Id, af.Index, af.PpVar);

            // RestrainType 的枚举来自原版 ActionHitSegment.createHPNumber：-3/-2抵抗，2/3克制。
            if (!active || a.SkillType != 1 || cat?.Skill(a.SkillId) is not { PowerValue: > 0 } || a.IsMiss) continue;
            foreach (var affect in a.AttackAffects)
            {
                if (affect.Id != enemy || affect.Index != a.DefenseIndex || affect.HpVar.HitTimes == 0
                    || (affect.HpVar.HpV >= 0 && !a.IsHurt)) continue;
                // 11-12 18:47实录R40：万象先-230威力、再-83固伤，两条都带抵抗码；
                // R41涤尘回血343校准为1层，不能把附加固伤再算一次抵抗。一默同为先威力后固伤。
                // 按动作而非包块记首条，PP头/回血不占位；首条中性或0伤命中也占位，尾块不冒充威力。
                // 威光同为单威力段；回收魔障不额外赠送斩业，也不把附带段再计抵抗。
                if (a.SkillId is 3695 or 3696 or 3698 && (affect.HpVar.HpV > 0
                    || !_singlePowerDamage.Add((a.OffenseId, a.OffenseIndex, a.DefenseId, a.DefenseIndex, a.SkillId)))) continue;
                if (!_roundDamage.Add(JsonSerializer.Serialize(new { a.OffenseId, a.OffenseIndex, a.SkillType, a.SkillId,
                    a.DefenseId, a.DefenseIndex, affect.Id, affect.Index, affect.HpVar, affect.RestrainType }))) continue;
                // 排除独立附加固伤不等于证明首条聚合HP只有一次触发；HitTimes>1仍保留原候选。
                var counts = affect.HpVar.HitTimes > 1
                    ? new[] { 1, (int)affect.HpVar.HitTimes } : new[] { 1 };
                if (affect.RestrainType is -3 or -2) AddDamage(key, counts, resisted: true, cat: cat);
                if (affect.RestrainType is 2 or 3) AddDamage((!mine, (int)affect.Index), counts, resisted: false, cat: cat);
            }
        }
        Refresh();
    }

    private void ObserveWanxiang(AttackResInfo action, (bool Mine, int Index) key, bool newAction)
    {
        if (action.SkillId != 3696 || action.SkillType is not (1 or 5)) return;
        int? uses = _wanxiangEntries.TryGetValue(key, out var entry) && Find(key.Mine, key.Index)?.Id == entry.Species
            ? entry.Uses : null;
        if (newAction && action.SkillType == 1)
        {
            uses = uses is { } known ? known + 1 : null; // 累计效果必中，miss也使用了一次。
            if (Find(key.Mine, key.Index) is { Id: > 0 } caster)
                _wanxiangEntries[key] = new(caster.Id, uses);
        }
        // 冻结动作时的数值：随后同包换下会清本次在场次数，但不能倒改已经发生的出招。
        _wanxiangActions.TryAdd((action.OffenseId, action.OffenseIndex, action.SkillType), uses);
    }

    public SkillCastEvent WithWanxiangReadout(SkillCastEvent cast) => cast.SkillId != 3696 ? cast : cast with
    {
        WanxiangUses = cast.Round == _round && _wanxiangActions.TryGetValue((cast.CasterUin, cast.CasterIndex, cast.SkillType), out var uses)
            ? uses : null,
    };

    private void ClearRound()
    {
        _roundChoices.Clear(); _roundActors.Clear(); _roundHeads.Clear(); _roundDamage.Clear(); _roundPps.Clear();
        _singlePowerDamage.Clear();
        _beforeActions.Clear(); _enemyBeforeActions.Clear(); _actionHeaders.Clear(); _actionTargetPps.Clear();
        _actionTargetPowerHp.Clear(); _afterActions.Clear();
        _glowGrants.Clear();
        _glowHealing.Clear();
        _actionPositivePpSources.Clear();
        _wanxiangActions.Clear();
    }

    private void ObserveYimoPps((bool, int) key, AttackResInfo chunk, AttackResInfo action, uint enemy)
    {
        bool seenFirst = _actionTargetPowerHp.TryGetValue(key, out var firstHp);
        int boundary = -1;
        for (int i = 0; i < chunk.AttackAffects.Count; i++)
        {
            var af = chunk.AttackAffects[i];
            if (af.Id != enemy || af.Index != action.DefenseIndex || af.HpVar.HitTimes == 0
                || af.HpVar.HpV > 0 || af.HpVar.HpV == 0 && !chunk.IsHurt) continue;
            string hp = JsonSerializer.Serialize(af.HpVar);
            if (!seenFirst) _actionTargetPowerHp[key] = (hp, af.HpVar.HpLeft > 0);
            // 首HP已到后，只接受带同一首HP的完整重放前缀；另一条固伤或纯后PP不能倒灌。
            // 致死后主伤/固伤可能同为同额0血，不能以相同HP签名背书后到PP的阶段。
            if (!seenFirst || firstHp.TargetAlive && firstHp.Hp == hp) boundary = i;
            break;
        }
        int through = boundary >= 0 ? boundary + 1 : _actionTargetPowerHp.ContainsKey(key) ? 0 : chunk.AttackAffects.Count;
        for (int i = 0; i < through; i++)
        {
            var af = chunk.AttackAffects[i];
            if (af.Id == enemy && af.Index == action.DefenseIndex && af.IsPp)
            {
                RememberPositivePp(af.Id, af.Index, af.PpVar);
                if (af.PpVar.Length >= 4 && af.PpVar.Take(4).Any(n => n > 0))
                    _actionPositivePpSources[key] = PpSource(af.Id, af.Index);
                // NPC/Boss未公开真实PP时可能始终给四个0；IsPp本身不足以证明存在四个枯竭槽。
                bool placeholderRisk = af.Id == _model.RivalUin && (_rivalNpc || !_rivalPlayer)
                    && !HasActionPositivePpSource(key, af.Id, af.Index);
                _actionTargetPps[key] = af.PpVar.Length >= 4 && !placeholderRisk ? (byte[])af.PpVar.Clone() : null;
            }
        }
        // 18:47实录R74：主HP前仅1空槽；主HP后血脉回收全-2PP变3空，不能拿末尾状态反推技能消费。
    }

    private (uint Uin, int Index, uint Species) PpSource(uint uin, int index)
        => (uin, index, Find(uin == _model.MyUin, index)?.Id ?? 0);

    private bool HasActionPositivePpSource((bool, int) key, uint uin, int index)
        => _actionPositivePpSources.TryGetValue(key, out var source) && source == PpSource(uin, index);

    private void RememberPositivePp(uint uin, int index, byte[] pp)
    {
        if ((uin == _model.MyUin || uin == _model.RivalUin) && pp.Length >= 4 && pp.Take(4).Any(n => n > 0))
            _positivePpSources.Add(PpSource(uin, index));
    }

    private void ObservePpSourceContext(FightResult result, CombatCatalog? cat)
    {
        // 仅来源于已收到的开局/回包模型；PpKnown=true而四项仍为0，不视为非占位证据。
        foreach (var (uin, team) in new[] { (_model.MyUin, _model.MySpirits), (_model.RivalUin, _model.RivalSpirits) })
            foreach (var sp in team.Where(s => s.PpKnown)) RememberPositivePp(uin, sp.Index, sp.Pps);
        _rivalNpc |= _model.CombatType is 1 or 2 || result.Blocks.Any(block => block.Value is AttackResInfo a
            && (a.OffenseId == _model.RivalUin && a.OffenseType == 2
                || a.DefenseId == _model.RivalUin && a.DefenseType == 2
                || a.AttackAffects.Any(af => af.Id == _model.RivalUin && af.Type == 2)));
        _rivalPlayer |= _model.CombatType is 3 or 17 or 21 or 23 || result.Blocks.Any(block => block.Value is AttackResInfo a
            && (a.OffenseId == _model.RivalUin && a.OffenseType == 3
                || a.DefenseId == _model.RivalUin && a.DefenseType == 3
                || a.AttackAffects.Any(af => af.Id == _model.RivalUin && af.Type == 3)));
        if (_rivalPlayer && !_rivalNpc) return;
        // NPC身份晚到时从原行动基线重算：NPC/Boss不触发一默斩杀，真实PP也不能使其消费斩业。
        foreach (var (key, action) in _actionHeaders.ToArray())
        {
            if (action.SkillId != 3698 || action.DefenseId != _model.RivalUin) continue;
            if (_rivalNpc) { RebuildAction(key, cat); continue; }
            if (!HasActionPositivePpSource(key, action.DefenseId, action.DefenseIndex)
                && _actionTargetPps.GetValueOrDefault(key) is { Length: >= 4 } pp && pp.Take(4).All(n => n == 0))
            { _actionTargetPps[key] = null; RebuildAction(key, cat); }
        }
    }
    private static bool SameAction(AttackResInfo a, AttackResInfo b) => a.OffenseId == b.OffenseId
        && a.OffenseIndex == b.OffenseIndex && a.SkillType == b.SkillType && a.SkillId == b.SkillId;

    private void AddDamage((bool, int) key, int[] counts, bool resisted, CombatCatalog? cat)
    {
        if (_beforeActions.ContainsKey(key) && _afterActions.TryGetValue(key, out var after) && _actionHeaders.ContainsKey(key))
        { after.Add((counts, resisted)); RebuildAction(key, cat); }
        else Map(key, s => DamageOutcomes(s, counts, resisted));
    }

    private void ObserveGlowHealing((bool, int) key, AttackResInfo chunk)
    {
        if (chunk.SkillId != 3695 || chunk.SkillType != 1) return;
        var evidence = _glowHealing.GetValueOrDefault(key);
        foreach (var af in chunk.AttackAffects)
        {
            if (af.HpVar.HitTimes == 0 || af.IsPp) continue;
            if (af.Id == chunk.DefenseId && af.Index == chunk.DefenseIndex && af.HpVar.HpV < 0) evidence.Damaged = true;
            if (evidence.Damaged && af.Id == chunk.OffenseId && af.Index == chunk.OffenseIndex && af.HpVar.HpV == 80)
                evidence.Percent = chunk.MyDetreat == 0 ? 100 : chunk.MyDetreat;
        }
        _glowHealing[key] = evidence;
    }

    /// <summary>同轮新资料只从原行动基线重算一次；重复补帧不再次加行动，也不沿用已被新PP排除的消费候选。</summary>
    private void RebuildAction((bool Mine, int Index) key, CombatCatalog? cat)
    {
        if (!_states.ContainsKey(key) || !_beforeActions.TryGetValue(key, out var before)
            || !_actionHeaders.TryGetValue(key, out var action) || !_afterActions.TryGetValue(key, out var damage)) return;
        uint enemy = key.Mine ? _model.RivalUin : _model.MyUin;
        _roundChoices.TryGetValue(enemy, out var enemyAction);
        var caster = Find(key.Mine, key.Index); var target = Find(!key.Mine, action.DefenseIndex);
        var pps = _actionTargetPps.GetValueOrDefault(key);
        bool npcTarget = _rivalNpc && action.DefenseId == _model.RivalUin;
        bool observedGlow = false;
        // 22:25实录R11：NPC改用变化技1002，但服务器仍给出转魔障80回血，随后回复系数归100%。
        // 只在NPC、招前确定满4、技能槽完整且无般若混合回血时采用这一交叉证据；不改技能表类型。
        if (npcTarget && action.SkillId == 3695 && action.SkillType == 1 && !action.IsMiss
            && before.Length > 0 && before.All(s => s.Layers == 4) && caster is not null
            && caster.SkillIds.All(id => id != 0) && !caster.SkillIds.Contains((ushort)3697)
            && _glowHealing.TryGetValue(key, out var proof) && proof.Percent is { } percent)
        {
            IEnumerable<Counter> converted = before.Select(s => GainAction(s with { Layers = 0 })).ToArray();
            foreach (var hit in damage) converted = converted.SelectMany(s => DamageOutcomes(s, hit.Counts, hit.Resisted)).ToArray();
            observedGlow = converted.All(s => 100 + 5 * s.Layers == percent);
        }
        bool countsAction = action.SkillType == 2 && action.SkillId is >= 1 and <= 6 && Find(key.Mine, (int)action.SkillId) is { Id: > 0 }
            || action.SkillType == 3 || action.SkillType == 1 && action.SkillId != 0;
        IEnumerable<Counter> Act(IEnumerable<Counter> states) => countsAction
            ? states.SelectMany(s => ActiveOutcome(s, action, enemyAction, _enemyBeforeActions.GetValueOrDefault(key), caster, target, pps, cat, npcTarget, observedGlow)) : states;
        IEnumerable<Counter> normal = Act(before).ToArray();
        foreach (var hit in damage) normal = normal.SelectMany(s => DamageOutcomes(s, hit.Counts, hit.Resisted)).ToArray();
        var result = normal.ToHashSet();
        if (action.SkillId == 3697 && damage.Any(d => d.Resisted))
        {
            IEnumerable<Counter> bonusFirst = before;
            foreach (var hit in damage.Where(d => d.Resisted))
                bonusFirst = bonusFirst.SelectMany(s => DamageOutcomes(s, hit.Counts, resisted: true)).ToArray();
            bonusFirst = Act(bonusFirst).ToArray();
            foreach (var hit in damage.Where(d => !d.Resisted))
                bonusFirst = bonusFirst.SelectMany(s => DamageOutcomes(s, hit.Counts, resisted: false)).ToArray();
            result.UnionWith(bonusFirst);
        }
        _states[key] = result;
        UpdateGlowMark(key, before, action, enemyAction, target, cat, observedGlow);
    }

    private void UpdateGlowMark((bool, int) key, Counter[] before, AttackResInfo action,
        AttackResInfo? enemy, SpiritState? target, CombatCatalog? cat, bool observedGlow)
    {
        if (action.SkillId != 3695 || target is null) return;
        // 完整原文：命中后的首轮、招前4层、双方同类主动技能。不能用本轮新得的第4层反推。
        bool granted = action.SkillType == 1 && !action.IsMiss && action.DefenseId != action.OffenseId
            && action.DefenseId == (key.Item1 ? _model.RivalUin : _model.MyUin) && action.DefenseIndex > 0
            && before.Length > 0 && before.All(s => s.Layers == 4) && (observedGlow || SameSkillKind(action, enemy, cat) == true);
        if (granted)
        {
            if (!_glowGrants.ContainsKey(key))
                _glowGrants[key] = new(target, target.WuShengMarked, target.WuShengSurvivalSourceIndex, target.WuShengGlowRound);
            target.WuShengMarked = true;
            target.WuShengSurvivalSourceIndex = 0;
            target.WuShengGlowRound = _round;
        }
        else if (_glowGrants.TryGetValue(key, out var previous) && ReferenceEquals(target, previous.Target)
            && target.WuShengGlowRound == _round)
        {
            // 晚到的miss撤回本次推断；独立退场/保命标记会重置来源，不能随本次推断被抹掉。
            target.WuShengMarked = previous.Marked;
            target.WuShengSurvivalSourceIndex = previous.SurvivalSource;
            target.WuShengGlowRound = previous.GlowRound;
            _glowGrants.Remove(key);
        }
    }

    private static bool? SameSkillKind(AttackResInfo action, AttackResInfo? enemy, CombatCatalog? cat)
    {
        if (enemy is { SkillType: not 1 }) return false;
        if (enemy is null || enemy.OffenseId != action.DefenseId || enemy.OffenseIndex != action.DefenseIndex) return null;
        int? ownKind = cat?.Skill(action.SkillId)?.DamageType, enemyKind = cat?.Skill(enemy.SkillId)?.DamageType;
        return ownKind is not (1 or 2 or 3) || enemyKind is not (1 or 2 or 3) ? null
            : (ownKind == 3) == (enemyKind == 3); // 物理与魔法同属威力。
    }

    private static IEnumerable<Counter> DamageOutcomes(Counter s, int[] counts, bool resisted)
    {
        if (!s.Passive) return new[] { s };
        return counts.Select(n => resisted
            ? s with { Layers = Math.Min(4, s.Layers + (s.Resists + n) / 2), Resists = (s.Resists + n) % 2 }
            : s with { Layers = Math.Min(4, s.Layers + (s.Weak + n) / 2), Weak = (s.Weak + n) % 2 });
    }

    private static IEnumerable<Counter> ActiveOutcome(Counter s, AttackResInfo a, AttackResInfo? enemy,
        bool enemyBefore, SpiritState? caster, SpiritState? target, byte[]? targetPps, CombatCatalog? cat, bool npcTarget, bool observedGlow)
    {
        // 18:47实录R67本招行动/抵抗才凑满4层，R68回血392确认未在R67反向消费。
        // 一默及用户11-14确认的威光：先按招前层数消费，再取得本次行动/伤害奖励。
        if (a.SkillId is 3698 or 3695)
        {
            foreach (var end in Consume(s, a, enemy, enemyBefore, caster, target, targetPps, cat, npcTarget, observedGlow)) yield return GainAction(end);
            yield break;
        }
        var gained = GainAction(s);
        foreach (var end in Consume(gained, a, enemy, enemyBefore, caster, target, targetPps, cat, npcTarget)) yield return end;
        // 同一个技能块恰逢第二次行动：尚无层数字段证明得层与消耗先后，两种顺序都保留。
        if (gained.Layers != s.Layers && a.SkillId == 3697)
            foreach (var end in Consume(s, a, enemy, enemyBefore, caster, target, targetPps, cat, npcTarget)) yield return GainAction(end);
    }

    private static IEnumerable<Counter> Consume(Counter s, AttackResInfo a, AttackResInfo? enemy,
        bool enemyBefore, SpiritState? caster, SpiritState? target, byte[]? targetPps, CombatCatalog? cat, bool npcTarget, bool observedGlow = false)
    {
        if (a.SkillType != 1 || a.IsMiss || a.DefenseId == a.OffenseId || a.DefenseIndex == 0)
        { yield return s; yield break; }
        bool sameTarget = enemy is not null && enemy.OffenseId == a.DefenseId && enemy.OffenseIndex == a.DefenseIndex;
        int? enemyKind = sameTarget && enemy?.SkillType == 1 ? cat?.Skill(enemy.SkillId)?.DamageType : null;
        if (a.SkillId == 3697 && enemyBefore && sameTarget && enemy?.SkillType == 1 && !s.Expelled && s.Layers > 0
            && (enemyKind == 3 || enemyKind is null))
        {
            yield return s with { Layers = s.Layers - 1, Expelled = true };
            if (enemyKind is null) yield return s;
            yield break;
        }
        if (a.SkillId == 3698 && s.Layers == 4)
        {
            if (npcTarget) { yield return s; yield break; }
            // 按首威力HP前本招删PP的绝对读数判定；末尾血脉回收不能倒灌，对方技能/阶段不全时保留候选。
            bool? enough = target is not null && target.SkillIds.All(id => id != 0) && targetPps is { Length: >= 4 }
                ? targetPps.Take(4).Count(pp => pp == 0) >= 2 : null;
            if (enough != false) yield return s with { Layers = 2 };
            if (enough != true) yield return s;
            yield break;
        }
        if (a.SkillId == 3695 && s.Layers == 4)
        {
            bool? same = observedGlow ? true : SameSkillKind(a, enemy, cat);
            if (same != false) yield return s with { Layers = 0 };
            if (same != true) yield return s;
            yield break;
        }
        yield return s;
    }

    public sealed record Readout(string Count, string Tip, string? Summary = null);
    public static Readout? Describe(SpiritState sp)
    {
        if (!RuleBook.Is(sp, PassiveKind.WuSheng)) return null;
        int mask = sp.ZhanYeStates & 31;
        var values = Enumerable.Range(0, 5).Where(n => (mask & (1 << n)) != 0).ToArray();
        string count = CounterValueText.Set(values);
        string detail = values.Length == 0 ? "未知（等待完整开战/动作信息）"
            : (values.Length == 1 ? values[0] + "/4" : "可能为 " + string.Join("/", values) + " 层")
                + "（按已收到的主动行动与伤害推断）";
        int passive = sp.ZhanPassiveStates & 3;
        string carry = passive switch
        {
            1 => "涤尘净心：确认未携带，三项不累计。",
            2 => "涤尘净心：已确认携带。",
            3 => "涤尘净心：携带状态未知，以下为携带时的进度候选。",
            _ => "涤尘净心：携带状态未知，等待完整技能信息。",
        };
        string Progress(int states) => passive == 1 ? "不累计" : (states & 3) switch
        {
            1 => "0", 2 => "1", 3 => "未知（0或1）", _ => "未知",
        };
        string NumericProgress(int states) => CounterValueText.Set(Enumerable.Range(0, 2).Where(n => (states & (1 << n)) != 0));
        string summary = "斩业" + CounterValueText.Fraction(values, 4);
        if (passive != 1) summary += (passive != 2 ? "·携带时" : "")
            + "·行动" + NumericProgress(sp.ZhanActionProgressStates)
            + "·克制" + NumericProgress(sp.ZhanWeakProgressStates)
            + "·抵抗" + NumericProgress(sp.ZhanResistProgressStates);
        return new(count, "斩业之力\n当前斩业：" + detail + "\n" + carry
            + "\n行动次数：" + Progress(sp.ZhanActionProgressStates)
            + "\n受克制：" + Progress(sp.ZhanWeakProgressStates)
            + "\n造成抵抗：" + Progress(sp.ZhanResistProgressStates)
            + "\n三项分别每满2次各得1层，各自保留余数，不合并为0.5层；换下清空。"
            + "\n次数只记0或1；某项为1时，该条件再触发一次才加层，不是下回合自动加层。"
            + "\n主动行动包括主动换上、主动技能和使用道具；仅补位通知不计次数。"
            + (values.Length > 1 ? "\n技能/PP或同块得层与消耗时序不足，保留候选值。" : ""), summary);
    }
}
