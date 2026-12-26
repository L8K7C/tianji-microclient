namespace Tianji.Core.Combat;

/// <summary>厄影改造及专属技能的魔能推断；只读服务器动作/精力事件，不发送任何数据。</summary>
public sealed class PandoraMechanics
{
    private const uint Torrent = 3911, Vortex = 3912, Joy = 3913, Nightmare = 3914;
    private const ushort Talent = 127;
    private struct Chain { public uint Round; public int Phase, Length; }
    private readonly Chain[,] _torrent = new Chain[2, 7], _joy = new Chain[2, 7];
    private readonly bool[] _selfCost = new bool[2];
    private readonly int[] _active = new int[2], _aliveBefore = new int[2], _field = new int[2];
    private bool _observing;
    private bool _sawFirstCastTeamHp;
    private SpiritState? _gain;
    private readonly record struct ShadowCost(int Side, int Index, int OwnerIndex, int Before, int After, int Maximum);
    private sealed class Observation
    {
        public bool Primary, CasterInitialized, PowerCharged, GainGranted, TorrentStart, TorrentContinuation, JoyStart;
        public Chain TorrentBefore, JoyBefore;
        public readonly bool[] SelfCost = new bool[2];
        public readonly bool[] ShadowEnabled = new bool[2];
        public uint FirstCastUin;
        public List<ushort[]>? FirstCastTeamHp;
        public readonly int[] Active = new int[2], AliveBefore = new int[2];
        public readonly int[,] DeferredDeaths = new int[2, 7];
        public readonly HashSet<ShadowCost> ShadowCosts = new();
    }
    private uint _round;
    private readonly Dictionary<string, Observation> _observations = new(StringComparer.Ordinal);
    private readonly Dictionary<uint, string> _firstHeads = new();
    private readonly Dictionary<(string Head, uint Uin, int Index, int After), int> _hpOccurrences = new();
    private readonly HashSet<(string Head, uint Uin, int Index, int After, int Occurrence)> _hpSeen = new();
    private readonly Dictionary<(uint Uin, int Index), uint> _retired = new();
    private readonly HashSet<(uint Uin, int Index)> _revivedOwners = new();
    private Observation? _current;
    private string _head = "";

    public void Reset()
    {
        Array.Clear(_torrent); Array.Clear(_joy);
        Array.Clear(_field);
        _observing = false; _gain = null;
        _round = 0; _observations.Clear(); _firstHeads.Clear(); _hpOccurrences.Clear(); _hpSeen.Clear(); _retired.Clear(); _revivedOwners.Clear(); _current = null; _head = "";
    }

    internal static bool Eligible(SpiritState? sp, bool mine) => sp is { Id: 3407 }
        && (BloodRules.HasAwakenedTalent(sp, Talent) || (!mine && sp.TalentId == 0));
    private static bool Power(uint id, Func<uint, bool>? lookup) =>
        id is Vortex or Joy or Nightmare || lookup?.Invoke(id) == true;
    private static void Add(SpiritState sp) => sp.Demon = Math.Min(4, sp.Demon + 1);
    private static List<SpiritState> Side(BattleState state, int side) => side == 0 ? state.MySpirits : state.RivalSpirits;
    private static uint Uin(BattleState state, int side) => side == 0 ? state.MyUin : state.RivalUin;
    private static int SideIndex(BattleState state, uint uid) => uid == state.MyUin ? 0 : uid == state.RivalUin ? 1 : -1;

    private bool EnterRound(uint round)
    {
        _observing = false; _current = null; _gain = null;
        if (round < _round) return false;
        if (round > _round)
        {
            _round = round; _observations.Clear(); _firstHeads.Clear(); _hpSeen.Clear(); _hpOccurrences.Clear();
            foreach (var key in _retired.Where(p => p.Value < round).Select(p => p.Key).ToArray()) _retired.Remove(key);
        }
        return true;
    }

    /// <summary>真实HP签名序号以一帧FightResult为边界，同帧多块同头不得重新从0计数。</summary>
    public void BeginFrame(uint round)
    { EnterRound(round); _hpOccurrences.Clear(); }

    private bool Retired(uint uid, int index) => _retired.TryGetValue((uid, index), out uint until) && until >= _round;
    private void ConfirmSelfCost(BattleState state, Observation observation, int side, AttackResInfo attack)
    {
        if (!observation.ShadowEnabled[side]) return;
        observation.SelfCost[side] = _selfCost[side] = true;
        foreach (var cost in observation.ShadowCosts)
            if (cost.Side == side && cost.OwnerIndex == observation.Active[side]
                && BattleState.Find(Side(state, side), cost.Index) is { } mate) mate.PandoraShadow = true;

        // 已到不致死下限时不再掉血，独立的速度-1回执仍能证明厄影。
        // 首次出招会先回满邻宠，不能用回满前的1血配对后面的回执。
        uint uid = Uin(state, side);
        int owner = observation.Active[side];
        if (observation.FirstCastUin == uid || attack.OffenseId == uid && attack.OffenseIndex != owner) return;
        foreach (var mate in Side(state, side))
            if (mate is { Hp: 1, MaxHp: > 1, Died: false }
                && Math.Abs(mate.Index - owner) == 1 && HasShadowSpeedReceipt(attack, uid, mate.Index))
                mate.PandoraShadow = true;
    }

    private static bool HasShadowSpeedReceipt(AttackResInfo attack, uint uid, int index) =>
        attack.AttackAffects.Count(f => f.Id == uid && f.Index == index
            && !f.IsPp && f.HpVar is { HitTimes: 0, HpV: 0, HpLeft: 0 } && !f.HasAllHp
            && f.ProVars == new SpiritProps(0, 0, 0, 0, -1, 0, 0, 0)
            && f.BuffVars.Count == 0 && f.ImmunityVars.Count == 0) == 1;

    private Observation Open(BattleState state, string head, bool primary)
    {
        if (!_observations.TryGetValue(head, out var observation))
        {
            observation = new Observation { Primary = primary };
            for (int side = 0; side < 2; side++)
            {
                observation.Active[side] = _field[side];
                observation.ShadowEnabled[side] = BattleState.Find(Side(state, side), _field[side])?.PandoraShadowUnlocked == true;
                foreach (var sp in Side(state, side))
                    if (!sp.Died && sp.Index is >= 1 and <= 6) observation.AliveBefore[side] |= 1 << sp.Index;
            }
            _observations.Add(head, observation);
        }
        _head = head; _current = observation; _observing = true; _gain = null;
        _sawFirstCastTeamHp = false;
        _revivedOwners.Clear();
        Array.Copy(observation.Active, _active, 2); Array.Copy(observation.AliveBefore, _aliveBefore, 2);
        Array.Copy(observation.SelfCost, _selfCost, 2);
        return observation;
    }

    public void BeforeBuff(BattleState state, BuffAffect buff, uint round)
    {
        if (!EnterRound(round)) return;
        Open(state, $"buff/{buff.Id}/{buff.Index}/{buff.BuffId}/{buff.IsRemove}", false);
    }

    /// <summary>真正换到相邻队友时回收其负面；按一次上场加1，并非按负面项数加层。</summary>
    public void Switched(BattleState state, uint uid, int from, int to, bool explicitChange = false)
    {
        int side = SideIndex(state, uid);
        if (side < 0 || to is < 1 or > 6) return;
        int previous = _field[side] > 0 ? _field[side] : from;
        if (explicitChange && previous != to) _retired[(uid, previous)] = Math.Max(_round, state.Round) + 1;
        _retired.Remove((uid, to));
        if (previous == to) { _field[side] = to; return; }
        var team = Side(state, side);
        var entered = BattleState.Find(team, to);
        if (entered is not { Id: > 0 }) return;
        _field[side] = to;
        if (previous is >= 1 and <= 6) { _torrent[side, previous] = default; _joy[side, previous] = default; }
        if (entered.Died || !entered.Stages.Any(x => x < 0)) return;
        bool collected = false;
        foreach (var sp in team)
        {
            if (!sp.Died && Eligible(sp, side == 0) && Math.Abs(sp.Index - to) == 1)
            {
                Add(sp);
                collected = true;
            }
        }
        if (collected)
            for (int i = 0; i < entered.Stages.Length; i++)
                if (entered.Stages[i] < 0) entered.Stages[i] = 0;
    }

    public void BeforeAttack(BattleState state, AttackResInfo attack, uint round, bool activeSkill,
        Func<uint, bool>? power, int mineActive, int rivalActive,
        Func<AttackResInfo, int, bool>? isFollowup = null, int order = 0, bool confirmedTorrentFinal = false)
    {
        if (!EnterRound(round)) return;
        string head = $"attack/{attack.OffenseId}/{attack.OffenseIndex}/{attack.SkillType}/{attack.SkillId}/{attack.DefenseId}/{attack.DefenseIndex}";
        if (_field[0] == 0) _field[0] = state.MyActiveIndex;
        if (_field[1] == 0) _field[1] = state.RivalActiveIndex;
        // type5是持续/结算，即使带PP或HP也不能作为新入场；同一动作补帧也不重复推断换宠。
        if (!_observations.ContainsKey(head) && attack.SkillType is >= 1 and <= 4)
        {
            if (!Retired(state.MyUin, mineActive) || attack.SkillType == CombatSession.SkillTypeChangeSpirit && attack.OffenseId == state.MyUin)
                Switched(state, state.MyUin, _field[0], mineActive);
            if (!Retired(state.RivalUin, rivalActive) || attack.SkillType == CombatSession.SkillTypeChangeSpirit && attack.OffenseId == state.RivalUin)
                Switched(state, state.RivalUin, _field[1], rivalActive);
        }
        bool formal = attack.SkillType is >= 1 and <= 4 && (attack.SkillType == CombatSession.SkillTypeChangeSpirit
            || !Retired(attack.OffenseId, attack.OffenseIndex));
        if (formal && !_firstHeads.ContainsKey(attack.OffenseId)) _firstHeads[attack.OffenseId] = head;
        bool primary = formal && attack.SkillType == CombatSession.SkillTypeSkill && attack.SkillId != 0
            && _firstHeads.GetValueOrDefault(attack.OffenseId) == head;
        var observation = Open(state, head, primary);
        primary = observation.Primary;
        for (int side = 0; side < 2; side++)
        {
            var team = Side(state, side);
            var active = BattleState.Find(team, _active[side]);
            if (!Eligible(active, side == 0) || active!.Died) continue;
            // 仅潘多拉自身消耗/承受威力伤害的转移上下文；普通敌方场下波及不建立厄影。
            if (attack.DefenseId == Uin(state, side) && attack.DefenseIndex == active.Index
                && attack.OffenseId == Uin(state, 1 - side) && Power(attack.SkillId, power) && attack.IsHurt
                && DirectDamage(attack, Uin(state, side), active))
                ConfirmSelfCost(state, observation, side, attack);

            // 本机实录 R6：瑶光启明不降低对方速度；在潘多拉换下前，只有两名在半血内的
            // 邻宠各收到独立速度-1块，HP未随块下发。这是厄影的伴随回执，不回填精力。
            if (observation.ShadowEnabled[side] && attack is { SkillId: 2551, SkillType: 1, IsMiss: false }
                && attack.OffenseId == Uin(state, 1 - side) && attack.DefenseId == Uin(state, side)
                && attack.DefenseIndex == active.Index)
            {
                var left = BattleState.Find(team, active.Index - 1);
                var right = BattleState.Find(team, active.Index + 1);
                bool Receipt(SpiritState? mate) => mate is { Hp: > 0, MaxHp: > 0 }
                    && mate.Hp * 2 <= mate.MaxHp
                    && HasShadowSpeedReceipt(attack, Uin(state, side), mate.Index);
                if (Receipt(left) && Receipt(right)) left!.PandoraShadow = right!.PandoraShadow = true;
            }
        }

        int casterSide = SideIndex(state, attack.OffenseId);
        if (casterSide < 0 || attack.OffenseIndex is < 1 or > 6) return;
        var caster = BattleState.Find(Side(state, casterSide), attack.OffenseIndex);
        if (!Eligible(caster, casterSide == 0) || caster!.Died) return;
        if (!observation.CasterInitialized)
        {
            observation.CasterInitialized = true;
            observation.TorrentBefore = _torrent[casterSide, caster.Index];
            observation.JoyBefore = _joy[casterSide, caster.Index];
        }
        var torrent = observation.TorrentBefore;
        var joy = observation.JoyBefore;
        // 本侧首个type1既可能是重新点击，也可能是自动续段，不能只因同技能相邻回合就推进。
        // 3911重施重新开始三回合；没有续段效果证据的正式动作按新首段处理，避免第三次连点虚构魔能。
        if (primary && attack.SkillId == Torrent && Pending(torrent, round))
        {
            observation.TorrentContinuation |= ObservedTorrentContinuation(state, attack, casterSide, torrent.Phase, out bool starts);
            observation.TorrentStart |= starts;
            if (!observation.TorrentContinuation || observation.TorrentStart) torrent = default;
        }
        if (primary && attack.SkillId == Joy && Pending(joy, round))
        {
            observation.JoyStart |= ObservedJoyStart(attack, caster.Index);
            if (observation.JoyStart) joy = default;
        }
        bool continuation = attack.SkillId == Joy && Pending(joy, round) || attack.SkillId == Torrent && Pending(torrent, round);
        // 11 月 26 日改版：同一只潘多拉本局亲自出过招，才可能使队友进入厄影。
        if (!caster.PandoraShadowUnlocked && activeSkill && formal && attack.SkillType == 1
            && attack.SkillId != 0 && _active[casterSide] == caster.Index && !continuation
            && (GuardFormulaObserver.Execution(attack) || attack.AttackAffects.Any(af => af.HasAllHp))
            && isFollowup?.Invoke(attack, order) != true)
        {
            observation.ShadowEnabled[casterSide] = caster.PandoraShadowUnlocked = true;
            observation.FirstCastUin = attack.OffenseId;
            observation.FirstCastTeamHp = new();
        }
        // 血脉在“主动使用”时消耗旧层；miss仍是使用，续段和空通知不再扣。
        if (primary && !continuation && Power(attack.SkillId, power))
        {
            if (!observation.PowerCharged)
            { if (caster.Demon > 0) caster.Demon--; observation.PowerCharged = true; }
            ConfirmSelfCost(state, observation, casterSide, attack);
        }
        if (attack.SkillType is not (1 or 5)) return;
        if (attack.SkillType == 5 && attack.AttackAffects.Count == 0) return; // 不沿用通知携带的旧miss/hurt位。
        bool execution = primary || attack.AttackAffects.Count > 0 || attack.IsMiss;
        if (!execution) return;
        if (attack.SkillId == Torrent)
        {
            ref var currentTorrent = ref _torrent[casterSide, caster.Index];
            if (currentTorrent.Round == round && currentTorrent.Phase == 3) return;
            // 对手阵亡先截断该回合，真正末段在替补登场后才打出。沿用已证段号，不能按日历重开。
            if (confirmedTorrentFinal && _field[casterSide] == caster.Index)
            {
                torrent = new Chain { Round = round, Phase = 3, Length = 3 };
                _gain = caster;
            }
            else if (Step(ref torrent, round, primary, 3))
            {
                if (torrent.Phase == 1) ConfirmSelfCost(state, observation, casterSide, attack);
                if (torrent.Phase == 3 && !observation.GainGranted) _gain = caster;
            }
            currentTorrent = torrent;
        }
        else if (attack.SkillId == Joy)
        {
            var team = Side(state, casterSide);
            // 先结算血脉40点不致死消耗，再判技能首段的“相邻精力是否大于1”。
            int length = team.Any(x => Math.Abs(x.Index - caster.Index) == 1 && x.Hp > 41) ? 2 : 3;
            if (Step(ref joy, round, primary, length) && joy.Phase == 1)
            {
                ConfirmSelfCost(state, observation, casterSide, attack);
                if (!observation.GainGranted && team.Any(x => x.Index != caster.Index && x.PandoraShadow && x.Died)) _gain = caster;
            }
            _joy[casterSide, caster.Index] = joy;
        }
    }

    private static bool Pending(Chain chain, uint round) => chain.Phase > 0
        && chain.Phase < chain.Length && chain.Round + 1 == round;

    internal static bool ObservedTorrentContinuation(BattleState state, AttackResInfo attack, int side, int phase, out bool starts)
    {
        starts = false;
        bool damagedEnemy = false, healedCaster = false, loweredAdjacentEvasion = false;
        var team = Side(state, side);
        var enemy = Side(state, 1 - side);
        foreach (var affect in attack.AttackAffects)
        {
            if (affect.Id == Uin(state, side))
            {
                if ((!affect.IsPp || affect.HpVar.HitTimes > 0) && Math.Abs(affect.Index - attack.OffenseIndex) == 1)
                {
                    // 3911首段消耗相邻精力；有首段证据时，即使同块还有回血也不能当上一招末段。
                    var adjacent = BattleState.Find(team, affect.Index);
                    if (affect.HpVar.HpV < 0 || adjacent is not null && affect.HpVar.HitTimes > 0
                        && affect.HpVar.HpLeft < adjacent.Hp) { starts = true; return false; }
                    if (affect.ProVars.Dp < 0) loweredAdjacentEvasion = true;
                }
                if (affect.HasAllHp)
                    foreach (int index in new[] { attack.OffenseIndex - 1, attack.OffenseIndex + 1 })
                        if (index is >= 1 and <= 6 && affect.AllSpiritsHp.Count >= index
                            && BattleState.Find(team, index) is { } mate && affect.AllSpiritsHp[index - 1] < mate.Hp)
                            { starts = true; return false; }
                if ((!affect.IsPp || affect.HpVar.HitTimes > 0) && affect.Index == attack.OffenseIndex && affect.HpVar.HpV > 0) healedCaster = true;
            }
            else if ((!affect.IsPp || affect.HpVar.HitTimes > 0) && affect.Id == Uin(state, 1 - side) && affect.Index == attack.DefenseIndex)
            {
                var target = BattleState.Find(enemy, affect.Index);
                if (affect.HpVar.HpV < 0 || target is not null && affect.HpVar.HitTimes > 0
                    && affect.HpVar.HpLeft < target.Hp) damagedEnemy = true;
            }
        }
        // 完整解析：续段固伤并等额回血；末段另降低相邻队友闪避。缺少这些证据不猜续段。
        return damagedEnemy && healedCaster || phase == 2 && loweredAdjacentEvasion;
    }

    internal static bool ObservedJoyStart(AttackResInfo attack, int casterIndex)
    {
        // 续段返所用技能 PP。首段有同侧全队精力快照，并可见自身回复或相邻宠的非致死消耗。
        List<ushort>? lastHp = null;
        bool firstEffect = false;
        foreach (var affect in attack.AttackAffects)
        {
            if (affect.Id != attack.OffenseId) continue;
            if (affect.Index == casterIndex)
            {
                if ((!affect.IsPp || affect.HpVar.HitTimes > 0) && affect.HpVar.HpV > 0) firstEffect = true;
            }
            if (!affect.HasAllHp || affect.AllSpiritsHp.Count < 6) continue;
            if (lastHp is not null)
            {
                foreach (int adjacent in new[] { casterIndex - 1, casterIndex + 1 })
                {
                    if (adjacent is < 1 or > 6) continue;
                    int hp = affect.AllSpiritsHp[adjacent - 1];
                    if (hp > 0 && lastHp[adjacent - 1] - hp is > 0 and <= 40) firstEffect = true;
                }
            }
            lastHp = affect.AllSpiritsHp;
        }
        return lastHp is not null && firstEffect;
    }

    private static bool DirectDamage(AttackResInfo attack, uint uid, SpiritState target)
    {
        foreach (var affect in attack.AttackAffects)
        {
            if (affect.Id != uid) continue;
            if (affect.Index == target.Index && (!affect.IsPp || affect.HpVar.HitTimes > 0)
                && (affect.HpVar.HpV < 0 || (affect.HpVar.HitTimes > 0 && affect.HpVar.HpLeft < target.Hp))) return true;
            if (affect.HasAllHp && affect.AllSpiritsHp.Count >= target.Index
                && affect.AllSpiritsHp[target.Index - 1] < target.Hp) return true;
        }
        return false;
    }

    private static bool Step(ref Chain chain, uint round, bool primary, int length)
    {
        if (chain.Phase > 0 && chain.Round == round) return false;
        if (chain.Phase > 0 && chain.Phase < chain.Length && chain.Round + 1 == round)
        {
            chain.Round = round; chain.Phase++;
            return true;
        }
        chain = default;
        if (!primary) return false; // 没见首段时，不把孤立续段猜成一次新施放。
        chain = new Chain { Round = round, Phase = 1, Length = length };
        return true;
    }

    public void AfterAttack(BattleState state, bool completed)
    {
        if (completed && _observing && _current is { } pending)
            for (int side = 0; side < 2; side++)
                foreach (var owner in Side(state, side))
                    if (!owner.Died && owner.Index is >= 1 and <= 6 && _revivedOwners.Contains((Uin(state, side), owner.Index)))
                    {
                        // 延期属于同一动作，跨块保留；只在该动作真正把本人从0恢复后消费一次。
                        int count = pending.DeferredDeaths[side, owner.Index];
                        pending.DeferredDeaths[side, owner.Index] = 0;
                        for (int i = 0; i < count; i++) Add(owner);
                    }
        if (completed && _observing && _gain is { } sp && _current is { GainGranted: false } observation)
        { Add(sp); observation.GainGranted = true; }
        _revivedOwners.Clear(); _gain = null; _observing = false;
    }

    // 首招会分两步回满左右队友。重收时，首张旧快照不能拿来和整招结束后的血量比较。
    // 同一块内后续的快照仍按顺序比较，保留回满后真正发生的消耗。
    internal bool RepeatsFirstCastTeamHp(uint uid, List<ushort> hp)
    {
        if (_current?.FirstCastTeamHp is not { } samples || uid != _current.FirstCastUin) return false;
        bool first = !_sawFirstCastTeamHp;
        _sawFirstCastTeamHp = true;
        if (samples.Any(sample => hp.SequenceEqual(sample))) return first;
        samples.Add(hp.ToArray());
        return false;
    }

    /// <summary>在每次真实HP落地后调用，统一单体、全队快照与Buff，并捕获块内先死后回血。</summary>
    public void HpChanged(BattleState state, uint uid, SpiritState sp, int before, int after, bool repeatedFirstCastHp = false)
    {
        if (!_observing) return;
        if (before == after) return; // 同值同步不占真实变化序号。
        // 只排除重收首张快照造成的假降血，不占用稍后真实消耗到同一血量的序号。
        if (repeatedFirstCastHp && before > after && after > 0 && after * 2 <= sp.MaxHp) return;
        var signature = (_head, uid, sp.Index, after);
        int occurrence = _hpOccurrences.GetValueOrDefault(signature);
        _hpOccurrences[signature] = occurrence + 1;
        if (!_hpSeen.Add((_head, uid, sp.Index, after, occurrence))) return;
        int side = SideIndex(state, uid);
        if (side < 0) return;
        var team = Side(state, side);
        if (before <= 0 && after > 0 && Eligible(sp, side == 0)) _revivedOwners.Add((uid, sp.Index));
        if (_current is { } observation && observation.ShadowEnabled[side] && before > after && after > 0 && sp.MaxHp > 0
            && after * 2 <= sp.MaxHp && Math.Abs(sp.Index - observation.Active[side]) == 1)
        {
            int ownerIndex = observation.Active[side];
            var owner = BattleState.Find(team, ownerIndex);
            if (Eligible(owner, side == 0) && ownerIndex is >= 1 and <= 6
                && (observation.AliveBefore[side] & (1 << ownerIndex)) != 0)
            {
                // 同动作先收到邻宠快照、后补本人直伤时，仅补标，不重放死亡或魔能结算。
                observation.ShadowCosts.Add(new(side, sp.Index, ownerIndex, before, after, sp.MaxHp));
                if (observation.SelfCost[side]) sp.PandoraShadow = true;
            }
        }
        if (before <= 0 || after != 0 || !sp.PandoraShadow) return;
        foreach (var owner in team)
        {
            if (owner.Index == sp.Index || !Eligible(owner, side == 0)) continue;
            if (!owner.Died) Add(owner);
            else if (_observing && owner.Index is >= 1 and <= 6
                && (_aliveBefore[side] & (1 << owner.Index)) != 0 && _current is { } pending)
                pending.DeferredDeaths[side, owner.Index]++; // 第二命可跨多个同头块暂时0血，待同动作真正复起。
        }
    }
}
