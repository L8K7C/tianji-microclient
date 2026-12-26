namespace Tianji.Core.Combat;

/// <summary>
/// 俄尔普斯的音阶 / 协奏与自身移调 / 转调，只写展示字段，不改实际 HP、PP 或出招。
/// 0～7 表示音阶，8 表示全局协奏；用九位集合保留缺失信息下的可能状态，避免伪造精确层数。
/// </summary>
public sealed class OrpheusMechanics
{
    public const ushort Talent = 95;
    public const uint Species = 3244, FlowSkill = 3454;
    public const uint TuneSkill = 3452, ChordSkill = 3453;
    public const byte NoMode = 1, ShiftMode = 2, TransposeMode = 4;
    public const ushort ConcertoState = 1 << 8;
    private const ushort AllStates = (1 << 9) - 1;
    private readonly CombatModel _model;
    private uint _lastRound;
    private int _mine, _rival;
    private sealed class ModeEvidence
    {
        public required SpiritState Caster;
        public required AttackResInfo Head;
        public byte Before;
        public int Shield, Magic, MagicDelta, MaxProxy;
        public readonly HashSet<string> Effects = new(StringComparer.Ordinal);
    }
    private readonly Dictionary<uint, AttackResInfo> _roundChoices = new();
    private readonly Dictionary<(uint Uin, byte Index, uint Skill), ModeEvidence> _modeEvidence = new();

    public OrpheusMechanics(CombatModel model) => _model = model;

    public void Reset()
    {
        _lastRound = 0;
        _mine = _rival = 0;
        _roundChoices.Clear(); _modeEvidence.Clear();
        foreach (var spirit in _model.MySpirits.Concat(_model.RivalSpirits))
        {
            spirit.OrpheusStates = 0;
            spirit.OrpheusTalentAssumed = false;
            spirit.OrpheusModeStates = 0;
        }
    }

    public void Begin()
    {
        _mine = _model.MyActiveIndex;
        _rival = _model.RivalActiveIndex;
    }

    /// <summary>状态层已处理 0xB0007 后调用；重复同位通知不能清掉音阶。</summary>
    public void OnReplace() => SyncActive(_model.MyActiveIndex, _model.RivalActiveIndex);

    private void SyncActive(int mine, int rival)
    {
        // 形态属于施法者本次在场：只清换下的一方，对手换宠不能清形态。
        if (_mine > 0 && mine != _mine && BattleState.Find(_model.MySpirits, _mine) is { } myLeaving)
            myLeaving.OrpheusModeStates = 0;
        if (_rival > 0 && rival != _rival && BattleState.Find(_model.RivalSpirits, _rival) is { } rivalLeaving)
            rivalLeaving.OrpheusModeStates = 0;
        if ((_mine > 0 && mine != _mine) || (_rival > 0 && rival != _rival))
        {
            foreach (var spirit in _model.MySpirits.Concat(_model.RivalSpirits))
            {
                // 任意一方换下：临时音阶消失；已经形成的协奏永久保留。
                // 若此前只能确定“音阶或协奏”，换下后仍保留“无标记或协奏”的不确定性。
                ushort before = spirit.OrpheusStates;
                spirit.OrpheusStates = (before & ConcertoState) == 0 ? (ushort)0
                    : before == ConcertoState ? ConcertoState : (ushort)(1 | ConcertoState);
                if (spirit.OrpheusStates == 0) spirit.OrpheusTalentAssumed = false;
            }
        }
        _mine = mine;
        _rival = rival;
    }

    /// <summary>
    /// 必须在 CombatModel.ApplyRound 之前读：保留回合内换宠、受伤与主动技的真实先后。
    /// 同侧第一项正式动作才是主动技；后续 type=1 / type=5 追加块不重复触发血脉。
    /// </summary>
    public void ObserveRound(FightResult result, CombatCatalog? catalog, Action<string>? trace = null)
    {
        if (result.Round < _lastRound) return;
        bool supplement = result.Round == _lastRound;
        if (!supplement) { _roundChoices.Clear(); _modeEvidence.Clear(); }
        foreach (var a in result.Blocks.Select(b => b.Value).OfType<AttackResInfo>())
            if (a.SkillType is >= 1 and <= 4 && (a.OffenseId == _model.MyUin || a.OffenseId == _model.RivalUin)
                && !IsFlowPpSupplement(a))
                _roundChoices.TryAdd(a.OffenseId, a);
        if (supplement)
        {
            // 同轮后到的护盾、魔攻和对方动作能把形态候选收敛；不能整帧直接丢弃。
            foreach (var a in result.Blocks.Select(b => b.Value).OfType<AttackResInfo>())
            {
                var team = a.OffenseId == _model.MyUin ? _model.MySpirits : _model.RivalSpirits;
                var caster = BattleState.Find(team, a.OffenseIndex);
                if (caster is not null && _modeEvidence.ContainsKey((a.OffenseId, a.OffenseIndex, a.SkillId)))
                    RecordMode(caster, a, catalog, caster.Shield, caster.Stages[2], result.Round, trace);
            }
            RefreshModes(catalog, result.Round, trace);
            return;
        }
        _lastRound = result.Round;
        SyncActive(_model.MyActiveIndex, _model.RivalActiveIndex);
        var primary = _roundChoices;

        var damaged = new HashSet<(uint, int)>();
        var hp = new Dictionary<(uint, int), int>();
        var shields = new Dictionary<(uint, int), int>();
        var magic = new Dictionary<(uint, int), int>();
        foreach (var spirit in _model.MySpirits) hp[(_model.MyUin, spirit.Index)] = spirit.Hp;
        foreach (var spirit in _model.RivalSpirits) hp[(_model.RivalUin, spirit.Index)] = spirit.Hp;
        foreach (var (uid, team) in new[] { (_model.MyUin, _model.MySpirits), (_model.RivalUin, _model.RivalSpirits) })
            foreach (var spirit in team)
            {
                shields[(uid, spirit.Index)] = spirit.Shield;
                magic[(uid, spirit.Index)] = spirit.Stages[2];
            }
        void ObserveMagic(uint uid, int index, int delta)
        {
            var key = (uid, index);
            magic.TryGetValue(key, out int before);
            magic[key] = Math.Clamp(before + delta, -6, 6);
        }
        void ObserveHp(uint uid, int index, HpVar change)
        {
            if (change.HpV < 0) damaged.Add((uid, index));
            hp[(uid, index)] = change.HpLeft;
        }

        foreach (var block in result.Blocks)
        {
            if (block.Value is BuffAffect buff)
            {
                if (buff.HasHpReceipt()) ObserveHp(buff.Id, buff.Index, buff.HpVar);
                ObserveMagic(buff.Id, buff.Index, buff.ProVars.Ma);
                if (buff.Other is { } other)
                {
                    if (other.HasHpReceipt()) ObserveHp(other.Id, other.Index, other.HpVar);
                    ObserveMagic(other.Id, other.Index, other.ProVars.Ma);
                }
                continue;
            }
            if (block.Value is not AttackResInfo attack) continue;
            SyncActive(_model.AttackActiveIndex(attack, _model.MyUin, _mine),
                _model.AttackActiveIndex(attack, _model.RivalUin, _rival));
            bool mine = attack.OffenseId == _model.MyUin;
            bool knownSide = mine || attack.OffenseId == _model.RivalUin;
            var caster = knownSide ? BattleState.Find(mine ? _model.MySpirits : _model.RivalSpirits, attack.OffenseIndex) : null;
            var target = knownSide ? BattleState.Find(mine ? _model.RivalSpirits : _model.MySpirits, mine ? _rival : _mine) : null;
            bool activeSkill = primary.TryGetValue(attack.OffenseId, out var chosen) &&
                ReferenceEquals(chosen, attack) && attack.SkillType == CombatSession.SkillTypeSkill;
            if (caster is not null && (attack.SkillType is 1 or 5) && (activeSkill || attack.AttackAffects.Count > 0))
            {
                var key = (attack.OffenseId, (int)attack.OffenseIndex);
                shields.TryGetValue(key, out int shieldBefore);
                magic.TryGetValue(key, out int magicBefore);
                uint enemyUid = mine ? _model.RivalUin : _model.MyUin;
                primary.TryGetValue(enemyUid, out var enemyAction);
                RecordMode(caster, attack, catalog, shieldBefore, magicBefore, result.Round, trace);
            }
            if (knownSide)
            {
                bool swap = attack.IsSwapHead() && BattleState.Find(mine ? _model.MySpirits : _model.RivalSpirits,
                    (int)attack.SkillId) is { Id: > 0 };
                if (attack.FieldShield(true, swap) is ushort shield)
                    shields[(attack.OffenseId, attack.OffenseIndex)] = shield;
                if (target is not null) shields[(mine ? _model.RivalUin : _model.MyUin, target.Index)] = attack.OtherProxy;
            }
            bool assumedTalent = caster is { TalentId: 0 } && !mine && caster.Id == Species;
            bool blood = activeSkill && (BloodRules.HasAwakenedTalent(caster, Talent) || assumedTalent);
            // 流徵揄袂本体也会赋音阶，不以血脉觉醒为前提。空的追加结算只是通知，不当作再次施法。
            bool flow = attack.SkillId == FlowSkill && (attack.SkillType == CombatSession.SkillTypeSkill || attack.SkillType == 5) &&
                (activeSkill || attack.AttackAffects.Count > 0) &&
                !IsFlowPpSupplement(attack) &&
                !damaged.Contains((attack.OffenseId, (int)attack.OffenseIndex));
            if (caster is not null && target is not null && (blood || flow))
            {
                int? bonus = 0;
                if (blood)
                {
                    uint enemyUid = mine ? _model.RivalUin : _model.MyUin;
                    var ownSkill = catalog?.Skill(attack.SkillId);
                    bool hasEnemyAction = primary.TryGetValue(enemyUid, out var enemy);
                    var enemySkill = hasEnemyAction && enemy!.SkillType == CombatSession.SkillTypeSkill
                        ? catalog?.Skill(enemy.SkillId) : null;
                    bonus = hasEnemyAction && enemy!.SkillType != CombatSession.SkillTypeSkill ? 0
                        : ownSkill is null || enemySkill is null ? null
                        : Math.Abs(ownSkill.Speed - enemySkill.Speed) switch { 0 => 2, 1 => 1, _ => 0 };
                }
                ushort before = target.OrpheusStates;
                target.OrpheusStates = Advance(before, target.Index, blood, bonus, flow, attack.IsMiss);
                if (blood && assumedTalent) target.OrpheusTalentAssumed = true;
                trace?.Invoke($"orpheus round={result.Round} side={(mine ? "my" : "rival")} target={target.Index} " +
                    $"skill={attack.SkillId} states={before:X3}->{target.OrpheusStates:X3} bonus={bonus?.ToString() ?? "unknown"}");
            }
            foreach (var affect in attack.AttackAffects)
            {
                if (affect.HasHpReceipt()) ObserveHp(affect.Id, affect.Index, affect.HpVar);
                ObserveMagic(affect.Id, affect.Index, affect.ProVars.Ma);
                if (!affect.HasAllHp) continue;
                for (int i = 0; i < affect.AllSpiritsHp.Count && i < 6; i++)
                {
                    var key = (affect.Id, i + 1);
                    if (hp.TryGetValue(key, out int before) && affect.AllSpiritsHp[i] < before) damaged.Add(key);
                    hp[key] = affect.AllSpiritsHp[i];
                }
            }
        }
    }

    // 流徵的 PP 明细可与伤害分开到达。纯 PP 既不产生音阶，也不占用主动动作的位置。
    private static bool IsFlowPpSupplement(AttackResInfo attack) => attack.SkillId == FlowSkill && !attack.IsMiss
        && CombatModel.IsPpOnlySupplement(attack);

    private void RecordMode(SpiritState caster, AttackResInfo attack, CombatCatalog? cat,
        int shield, int magic, uint round, Action<string>? trace)
    {
        if (attack.SkillId is not (TuneSkill or ChordSkill) || attack.SkillType is not (1 or 5)) return;
        if (attack.OffenseIndex != (attack.OffenseId == _model.MyUin ? _mine : _rival)) return;
        var key = (attack.OffenseId, attack.OffenseIndex, attack.SkillId);
        if (!_modeEvidence.TryGetValue(key, out var evidence))
            _modeEvidence[key] = evidence = new() { Caster = caster, Head = attack,
                Before = caster.OrpheusModeStates, Shield = shield, Magic = magic, MaxProxy = shield };
        evidence.MaxProxy = Math.Max(evidence.MaxProxy, attack.MyProxy);
        foreach (var affect in attack.AttackAffects.Where(a => a.Id == attack.OffenseId && a.Index == attack.OffenseIndex))
            if (evidence.Effects.Add(System.Text.Json.JsonSerializer.Serialize(new { affect.Id, affect.Index, affect.ProVars })))
                evidence.MagicDelta += affect.ProVars.Ma;
        RefreshModes(cat, round, trace);
    }

    private void RefreshModes(CombatCatalog? cat, uint round, Action<string>? trace)
    {
        foreach (var e in _modeEvidence.Values)
        {
            var a = e.Head;
            if (a.OffenseIndex != (a.OffenseId == _model.MyUin ? _mine : _rival)) continue;
            var combined = new AttackResInfo { OffenseId = a.OffenseId, OffenseIndex = a.OffenseIndex,
                SkillId = a.SkillId, SkillType = a.SkillType, MyProxy = (ushort)e.MaxProxy, IsMiss = a.IsMiss };
            if (e.Effects.Count > 0) combined.AttackAffects.Add(new AttackAffect { Id = a.OffenseId,
                Index = a.OffenseIndex, ProVars = new(0, 0, (sbyte)Math.Clamp(e.MagicDelta, -12, 12), 0, 0, 0, 0, 0) });
            e.Caster.OrpheusModeStates = e.Before;
            _roundChoices.TryGetValue(a.OffenseId == _model.MyUin ? _model.RivalUin : _model.MyUin, out var enemy);
            ObserveMode(e.Caster, combined, enemy, cat, e.Shield, e.Magic, round, trace);
        }
    }

    private static void ObserveMode(SpiritState caster, AttackResInfo attack, AttackResInfo? enemy,
        CombatCatalog? catalog, int shieldBefore, int magicBefore, uint round, Action<string>? trace)
    {
        if (attack.SkillId is not (TuneSkill or ChordSkill)) return;
        byte before = (byte)(caster.OrpheusModeStates & 7);
        byte states = before == 0 ? NoMode : before, next = 0;
        if (attack.SkillId == TuneSkill)
        {
            int delta = attack.AttackAffects.Where(a => a.Id == attack.OffenseId && a.Index == attack.OffenseIndex)
                .Sum(a => (int)a.ProVars.Ma);
            // 净化负面造成的 +1 等增量不是进入转调；必须看净化到 0 后是否还有额外提升。
            bool addsMagic = Math.Clamp(magicBefore + delta, -6, 6) > Math.Max(0, magicBefore);
            bool addsShield = attack.MyProxy - shieldBefore >= 100;
            byte entered = addsShield && !addsMagic ? ShiftMode : addsMagic && !addsShield ? TransposeMode
                : (byte)(ShiftMode | TransposeMode);
            if (attack.AttackAffects.Count == 0 && !addsShield && !addsMagic) entered |= NoMode;
            next = (byte)(states & (ShiftMode | TransposeMode)); // 已有形态再次使用不切换
            if ((states & NoMode) != 0) next |= entered;
        }
        else
        {
            // 对手正式动作不是技能时没有类型可触发退出；缺失技能 / 数据表则保留两种可能。
            int? type = enemy is not null && enemy.SkillType != CombatSession.SkillTypeSkill ? 0
                : enemy is null ? null : catalog?.Skill(enemy.SkillId)?.DamageType;
            next = (byte)(states & NoMode);
            foreach (byte mode in new[] { ShiftMode, TransposeMode })
            {
                if ((states & mode) == 0) continue;
                if (type is null) next |= (byte)(NoMode | mode);
                else
                {
                    bool exits = mode == ShiftMode && type == 2 || mode == TransposeMode && type == 1;
                    next |= exits ? NoMode : mode;
                }
            }
        }
        if (attack.IsMiss) next |= states;
        caster.OrpheusModeStates = next == NoMode ? (byte)0 : next;
        // 完整解析 /3422 第7段：通过引商和弦真正退出形态时，吐羽吟风以上效果立即失效。
        // 仅采用原先唯一确定的形态；包含“无形态”的候选不冒充已经成功退出。
        if (attack.SkillId == ChordSkill && !attack.IsMiss && before is ShiftMode or TransposeMode
            && caster.OrpheusModeStates == 0)
        {
            caster.RemoveGuard(TuneSkill);
            trace?.Invoke($"guard-terminated skill={TuneSkill} by={ChordSkill} round={round} caster={caster.Index}");
        }
        if (caster.OrpheusModeStates != before)
            trace?.Invoke($"orpheus-mode round={round} caster={caster.Index} skill={attack.SkillId} states={before}->{caster.OrpheusModeStates}");
    }

    public static Readout? DescribeMode(SpiritState spirit)
    {
        byte states = (byte)(spirit.OrpheusModeStates & 7);
        if (states is 0 or NoMode) return null;
        if (states == ShiftMode)
            return new("yidiao", "", "移调（推算）\n本次在场保持，对手换宠不清除。\n引商和弦对上魔法技能时退出；自身换下也会清除。\n吐羽吟风的6回合物防加成窗口另算，不把形态按6回合自动清除。", false);
        if (states == TransposeMode)
            return new("zhuandiao", "", "转调（推算）\n本次在场保持，对手换宠不清除。\n引商和弦对上物理技能时退出；自身换下也会清除。\n吐羽吟风的6回合魔防加成窗口另算，不把形态按6回合自动清除。", false);
        var names = new List<string>();
        if ((states & NoMode) != 0) names.Add("无形态");
        if ((states & ShiftMode) != 0) names.Add("移调");
        if ((states & TransposeMode) != 0) names.Add("转调");
        return new((states & ShiftMode) != 0 ? "yidiao" : "zhuandiao", "?",
            "移调 / 转调待确认（推算）\n可能为：" + string.Join("、", names) + "。\n形态互斥，结算未能区分时保留可能状态。", false);
    }

    private static int AddFlow(int scale, int firstSlotLayers)
    {
        if (scale >= 8) return 8;
        scale++;
        // 官方详细说明：先赋 1 层，再检查当前音阶是否 <=5，满足时额外赋 1 层。
        // 首次面对6号位已有6层站位音阶，流徵只加一层。5号位仍可加两层。
        return scale <= 5 && firstSlotLayers <= 5 ? scale + 1 : scale;
    }

    private static ushort Advance(ushort states, int index, bool blood, int? bonus, bool flow, bool missed)
    {
        states = (ushort)(states & AllStates);
        if (states == 0) states = 1;
        ushort next = 0;
        void Add(int value) => next |= (ushort)(1 << Math.Clamp(value, 0, 8));
        for (int scale = 0; scale <= 8; scale++)
        {
            if ((states & (1 << scale)) == 0) continue;
            if (scale == 8) { Add(8); continue; }
            for (int delta = bonus ?? 0; delta <= (bonus ?? 2); delta++)
            {
                // 血脉按出招前的音阶判断是否补站位层。流徵也按原层数加层，然后合计。
                // 125318 首次打 4 号位为 2+4 层；203446 已有 4 层时为 4+2+1 层。
                int slotLayers = blood && scale == 0 ? index : 0;
                int bloodLayers = blood ? slotLayers + delta : 0;
                if (!flow || missed) Add(scale + bloodLayers);
                if (flow) Add(AddFlow(scale, slotLayers) + bloodLayers);
            }
        }
        return next == 1 ? (ushort)0 : next;
    }

    public sealed record Readout(string Key, string Count, string Tip, bool NearLimit, string? Summary = null);

    public static Readout? Describe(SpiritState spirit)
    {
        ushort states = (ushort)(spirit.OrpheusStates & AllStates);
        if (states is 0 or 1) return null;
        string source = spirit.OrpheusTalentAssumed ? "\n敌方血脉未公开，按羽换宫移已觉醒推算。" : "";
        if (states == ConcertoState)
            return new("orpheus_concerto", "✓", "协奏（推算）\n已由满 8 层音阶转化，本局换宠后仍保留。" +
                "\n觉醒羽换宫移的俄尔普斯与此目标对战：精力回复效果 +10%，威力伤害 +50%。" +
                "\n使用对敌主动技能时，删除对手全技能各 1PP，回复自身其他技能各 1PP。" + source, false);
        var scales = Enumerable.Range(0, 8).Where(n => (states & (1 << n)) != 0).ToArray();
        if ((states & ConcertoState) == 0 && scales.Length == 1)
        {
            int count = scales[0];
            return new("orpheus_scale", count.ToString(), $"音阶 {count}/8（推算）\n再叠 {8 - count} 层转为协奏；任意一方换下会清除音阶。" +
                "\n双方主动技能基础先手差 0 / 1 时，血脉额外赋予 2 / 1 层；流徵揄袂还可另行加层。" + source, count >= 6);
        }
        var possibilities = scales.Select(n => n == 0 ? "无音阶" : $"音阶 {n} 层").ToList();
        if ((states & ConcertoState) != 0) possibilities.Add("协奏");
        string pending = (states & ConcertoState) != 0 ? "音阶 / 协奏待确认" : "音阶层数待确认";
        string numeric = CounterValueText.Set(scales);
        string summary = (scales.Length == 0 ? "" : "音阶" + CounterValueText.Fraction(scales, 8))
            + ((states & ConcertoState) != 0 ? (scales.Length == 0 ? "" : "或") + "协奏" : "");
        return new("orpheus_scale", numeric + ((states & ConcertoState) != 0 ? "或协奏" : ""), pending + "（推算）\n可能为：" + string.Join("、", possibilities) +
            "。\n结算信息不足时保留可能状态，不显示确定层数。" + source, false, summary);
    }
}
