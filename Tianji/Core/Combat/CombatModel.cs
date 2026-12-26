namespace Tianji.Core.Combat;

/// <summary>
/// 规则层（第一步保持数值逻辑不变）：把 T_RES_FIGHT 的 41 B 攻击头 + N 个 affect
/// 映射到双方队伍。判边靠 <c>affect.id == 某一方 uin</c>，落位靠 <c>affect.index</c>（1-based）。
///
/// 状态不再存在这个类里：全部落在 <see cref="State"/>（<see cref="BattleState"/>），本类只做写入与转发。
/// 展示层（播报 / 计数助手 / 本阵点兵 / 战况）只读 <see cref="State"/>，不许再从这里取 wire 结构。
/// </summary>
public sealed class CombatModel
{
    public const ushort RuinTalent = 33, PhoenixTalent = 40;
    internal const ushort MorpheusColorTalent = 114;
    private const ushort FeatherSkill = 2891, TransferFeathers = 2892, ClearHeavenFire = 2893;
    internal const ushort XijieSkill = 2434; // 析界成微
    private const ushort HolyBlessingSkill = 1750; // 圣光祝福
    private const ushort MingzhuDucaiSkill = 1978; // 冥主独裁
    private readonly PandoraMechanics _pandora = new();
    private readonly PurpleDustMechanics _purpleDust = new();
    internal ContinuationActionEvidence ContinuationActions { get; } = new();
    private readonly Dictionary<(uint Uin,int Old,int Next),uint> _confirmedSwaps = new();
    private readonly Dictionary<uint, (uint Round, RabbitStageTransfer Transfer)> _rabbitRetreatNotices = new();
    private readonly record struct ActionHead(uint Offense, byte Index, byte Type, uint Skill, uint Defense, byte Target);
    private readonly HashSet<ActionHead> _appliedActionHeads = new();
    private readonly HashSet<ActionHead> _holyResetHeads = new();
    private readonly Dictionary<ActionHead, HolyLockReadout> _holyReadouts = new();
    private readonly HashSet<ActionHead> _kuangSealHeads = new();
    private readonly HashSet<(uint Uin, byte Index, uint Skill)> _kuangActiveHeads = new(), _kuangTargetUses = new();
    private readonly Dictionary<(uint Uin, byte Index, uint Skill), bool> _piJiaEmpowered = new();
    private uint _mechanicFirstActor;
    private readonly HashSet<(uint Uin, byte Index)> _medeaDrainUses = new();
    private static ActionHead HeadOf(AttackResInfo a) => new(a.OffenseId, a.OffenseIndex,
        a.SkillType is 1 or 5 ? (byte)1 : a.SkillType, a.SkillId, a.DefenseId, a.DefenseIndex);

    /// <summary>战斗状态（唯一真相）：展示层只读这里；规则层写入，状态层不推断。</summary>
    public BattleState State { get; } = new();

    /// <summary>
    /// 阵亡去重（智能保护 → 阵亡去重，默认关）：同一只宠已经 0 血后，后续重复的伤害记录不再写血。
    /// 只作用于 AttackAffects 里的伤害记录；回血（BUFF）和 hasAllHp 完整快照不受影响。
    /// </summary>
    public bool DedupDeath { get; set; }

    /// <summary>PP 变化留痕（战斗排查用，挂到 BattleWatcher.Log）。</summary>
    public static Action<string>? PpTrace;

    /// <summary>能力等级变化留痕（排查"面板有、场上没有"的假减益）。</summary>
    public static Action<string>? StageTrace;

    /// <summary>精力变化留痕（排查"没死显示死了"：只记录归零/回血，量很小）。</summary>
    public static Action<string>? HpTrace;

    public uint MyUin { get => State.MyUin; private set => State.MyUin = value; }
    public uint RivalUin { get => State.RivalUin; private set => State.RivalUin = value; }
    public byte CombatType { get => State.CombatType; private set => State.CombatType = value; }

    /// <summary>指令条掩码原始字节（= 最近一次我方 0x0B0007 / 0x0B0004 tag3 的 canCombat）。</summary>
    public int CanCombat { get => State.CanCombat; private set => State.CanCombat = value; }

    /// <summary>把 <see cref="CanCombat"/> 解成可读的位（CombatStateUtil.as:16-75）。</summary>
    public CombatBar Bar { get => State.Bar; private set => State.Bar = value; }

    /// <summary>最近一次换宠通知（0x0B0007），对手换宠也会记，判边用 <see cref="IsMine"/>。</summary>
    public ReplaceSpirit? LastSpiritChange { get => State.LastSpiritChange; private set => State.LastSpiritChange = value; }
    public uint Round { get => State.Round; private set => State.Round = value; }
    public byte Finished { get => State.Finished; private set => State.Finished = value; }
    public int ResultType { get => State.ResultType; private set => State.ResultType = value; }
    public CombatResultInfo? Result { get => State.Result; private set => State.Result = value; }
    public string MyName { get => State.MyName; private set => State.MyName = value; }
    public string RivalName { get => State.RivalName; private set => State.RivalName = value; }

    public int MyGuardian { get => State.MyGuardian; set => State.MyGuardian = value; }      // 我方守护兽（帧里 guardian）
    public int RivalGuardian { get => State.RivalGuardian; set => State.RivalGuardian = value; }   // 对方守护兽（帧里 guardian）
    public DateTime StartedAt { get => State.StartedAt; set => State.StartedAt = value; }  // 开战时间

    /// <summary>我方队伍身上有灵芽（对方泷景触发）；灵露按宠物单独记。</summary>
    public bool MyLingYa { get => State.MyLingYa; private set => State.MyLingYa = value; }
    /// <summary>对方队伍身上有灵芽（我方泷景触发）。</summary>
    public bool RivalLingYa { get => State.RivalLingYa; private set => State.RivalLingYa = value; }
    public bool MyLingYaGiven { get => State.MyLingYaGiven; private set => State.MyLingYaGiven = value; }
    public bool RivalLingYaGiven { get => State.RivalLingYaGiven; private set => State.RivalLingYaGiven = value; }

    /// <summary>本回合第一个出手的一方（uin）。0 = 本回合还没有攻击块。</summary>
    public uint FirstActorUin { get => State.FirstActorUin; private set => State.FirstActorUin = value; }

    /// <summary>本回合第一次出手用的技能 id（先制度对账用，0 = 未知）。</summary>
    public uint FirstActorSkillId { get => State.FirstActorSkillId; private set => State.FirstActorSkillId = value; }

    /// <summary>本回合第二个出手的一方（uin）。0 = 只有一个攻击块（对方换宠/道具/阵亡）。</summary>
    public uint SecondActorUin { get => State.SecondActorUin; private set => State.SecondActorUin = value; }

    /// <summary>本回合第二个出手用的技能 id（0 = 未知）。两边都有技能才能判先制度差。</summary>
    public uint SecondActorSkillId { get => State.SecondActorSkillId; private set => State.SecondActorSkillId = value; }

    /// <summary>兼容旧读数，返回最近绑定且仍存活的舞伴位。分阵营读取使用 State.PartnersOf。</summary>
    public int MyPartnerIndex => State.MyPartnerIndex;
    public int RivalPartnerIndex => State.RivalPartnerIndex;

    /// <summary>刚换下场的宠物（高亮提示，下一回合开始清掉）。</summary>
    public uint HighlightUin { get => State.HighlightUin; set => State.HighlightUin = value; }
    public int HighlightIndex { get => State.HighlightIndex; set => State.HighlightIndex = value; }

    /// <summary>本局暴击数（帧里 attack.isShaut；原生状态栏「暴击比=%1:%2」= 我方:对方）。</summary>
    public int MyCrits { get => State.MyCrits; private set => State.MyCrits = value; }
    public int RivalCrits { get => State.RivalCrits; private set => State.RivalCrits = value; }

    /// <summary>技能是否「变化技能」。由数据表挂载时注入（BattleWatcher.AttachCatalog / BattleReplay.Catalog）。</summary>
    public Func<uint, bool>? IsChangeSkill { get; set; }

    /// <summary>技能是否威力技能（power > 0）。鏖斗的「受到威力伤害」判据。</summary>
    public Func<uint, bool>? IsPowerSkill { get; set; }

    /// <summary>来源表明确包含敌方场下波及的技能。仅用于潘多拉将波及转为抬血时的墟之气判断。</summary>
    public Func<uint, bool>? HasEnemyBenchDamage { get; set; } = BenchDamageKnowledge.MayDamageEnemyBench;

    private int _lastWeather;
    private sealed record CharmPresence(int Caster, int Target, uint EntryRound, bool Applied = false);
    private readonly Dictionary<bool, CharmPresence> _charmPresence = new();
    private uint _charmDecision;
    private uint _primaryMarkRound;
    private readonly Dictionary<(byte Index, int Slot), uint> _myPpAckRounds = new();
    private (SpiritState Pet, int Slot, uint Round)? _myPpPreview;
    private readonly uint[,,] _ppReportRounds = new uint[2, 7, 4];
    private readonly HashSet<uint> _ppActionSides = new();
    private readonly Dictionary<uint, (AttackResInfo Attack, int Order)> _wuShengRoundActions = new();
    private readonly Dictionary<(uint Owner, int Slot), (uint Round, uint OwnSkill)> _wuShengSurvivals = new();
    private readonly Dictionary<uint, (byte Index, uint Skill, byte Type)> _entryImmunityActions = new();
    private readonly HashSet<(uint Uin, byte Index)> _entryImmunityUsed = new();
    private readonly HashSet<(uint Uin, byte Index)> _entryImmunityBlocked = new();
    private uint _ruinObservedRound;
    private readonly Dictionary<uint, string> _ruinPrimaryHeads = new();
    private readonly HashSet<(string Head, uint Uin, int Index, ushort After)> _ruinHpSeen = new();

    public List<SpiritState> MySpirits => State.MySpirits;
    public List<SpiritState> RivalSpirits => State.RivalSpirits;
    public int MyActiveIndex { get => State.MyActiveIndex; private set => State.MyActiveIndex = value; }
    public int RivalActiveIndex { get => State.RivalActiveIndex; private set => State.RivalActiveIndex = value; }

    public SpiritState? MyActive => State.MyActive;
    public SpiritState? RivalActive => State.RivalActive;

    public static SpiritState? Find(List<SpiritState> list, int oneBased) => BattleState.Find(list, oneBased);

    public void ApplyStart(StartResponse start)
    {
        ContinuationActions.Reset();
        _myPpAckRounds.Clear();
        _myPpPreview = null;
        StartedAt = DateTime.Now;
        Round = 0;
        Finished = 0;
        ResultType = 0;
        Result = null;
        LastSpiritChange = null;
        FirstActorUin = FirstActorSkillId = SecondActorUin = SecondActorSkillId = 0;
        MyGuardian = start.MyInfo.Guardian?.Energy ?? 0;
        RivalGuardian = start.RivalInfo.Guardian?.Energy ?? 0;
        State.MyGuardianStats = start.MyInfo.Guardian;
        State.RivalGuardianStats = start.RivalInfo.Guardian;
        MyUin = start.MyInfo.Id;
        RivalUin = start.RivalInfo.Id;
        CombatType = start.CombatType;
        CanCombat = start.CanCombat;
        MyName = start.MyInfo.NickName;
        RivalName = start.RivalInfo.NickName;
        MyActiveIndex = start.MyInfo.CIndex;
        RivalActiveIndex = start.RivalInfo.CIndex;
        MyCrits = 0;
        RivalCrits = 0;
        State.LastRivalSkillId = 0;
        State.RivalTurnAction = new(1, RivalActionKind.None);
        State.WeatherId = 0;            // 天气：新一局清空
        State.HolyBlessingLock = false;
        State.WeatherEndRound = 0;
        MyLingYa = RivalLingYa = false;
        MyLingYaGiven = RivalLingYaGiven = false;
        _charmPresence.Clear();
        _charmDecision = 0;
        _primaryMarkRound = 0;
        Array.Clear(_ppReportRounds);
        _ppActionSides.Clear();
        _wuShengRoundActions.Clear();
        _wuShengSurvivals.Clear();
        _entryImmunityActions.Clear();
        _entryImmunityUsed.Clear();
        _entryImmunityBlocked.Clear();
        _ruinObservedRound = 0;
        _ruinPrimaryHeads.Clear();
        _ruinHpSeen.Clear();
        _pandora.Reset();
        _confirmedSwaps.Clear();
        _rabbitRetreatNotices.Clear();
        _appliedActionHeads.Clear();
        _holyResetHeads.Clear();
        _holyReadouts.Clear();
        _kuangSealHeads.Clear();
        _kuangActiveHeads.Clear(); _mechanicFirstActor = 0;
        _kuangTargetUses.Clear(); _piJiaEmpowered.Clear();
        _medeaDrainUses.Clear();
        State.CharmTurns = State.CharmTargetIndex = 0;
        // 舞伴：新一局清空（以前没清，上一局的舞伴位号会带进下一局）
        State.MyDancePartners = State.RivalDancePartners = default;
        State.MyDanceHits.Clear();
        State.RivalDanceHits.Clear();
        Bar = CombatBar.From(start.CanCombat);

        Load(MySpirits, start.MyInfo);
        Load(RivalSpirits, start.RivalInfo);
        _purpleDust.Begin(MyActive, RivalActive);
        if (MyActive is { } openingMine) openingMine.IsOpeningEntry = true;
        if (RivalActive is { } openingRival) openingRival.IsOpeningEntry = true;
        if (MyActive is { } mine && BloodRules.HasAwakenedTalent(mine, RuinTalent)) mine.RuinQi = 6;
        if (RivalActive is { } rival && BloodRules.HasAwakenedTalent(rival, RuinTalent)) rival.RuinQi = 6;
        ApplyOpeningPoisonStages(MyActive);
        ApplyOpeningPoisonStages(RivalActive);
        OnSpiritEnter(Find(MySpirits, MyActiveIndex));
        OnSpiritEnter(Find(RivalSpirits, RivalActiveIndex));
        BeginDecision(1);
    }

    private static void ApplyOpeningPoisonStages(SpiritState? pet)
    {
        // 开局无天气时，毒绞的物攻与速度在首招前已生效，开战回执没有强化字段。
        if (pet is not { Id: SandGoldMechanics.Species, Hp: > 0 }
            || !BloodRules.HasAwakenedTalent(pet, SandGoldMechanics.PoisonTalent)) return;
        AddStage(pet, 0, 1);
        AddStage(pet, 4, 1);
    }

    private static void Load(List<SpiritState> target, ObjCombatInfo info)
    {
        target.Clear();
        foreach (var s in info.Spirits)
        {
            var st = new SpiritState
            {
                Index = s.Index,
                Id = s.Id,
                SkinNumber = info.Skins.ElementAtOrDefault(s.Index - 1),
                Level = s.Level,
                Sex = s.Sex,
                Affiliation = s.Affiliation,
                Closeness = s.Closeness,
                Intimacy = s.Intimacy,
                TalentId = (ushort)(info.Talents.Count > s.Index - 1 ? info.Talents[s.Index - 1].Type : 0),
                TalentLevel = (ushort)(info.Talents.Count > s.Index - 1 ? info.Talents[s.Index - 1].Level : 0),
                Hp = s.CurHp,
                MaxHp = s.MaxHp,
            };
            for (int i = 0; i < 4 && i < s.Skills.Count; i++)
            {
                st.SkillIds[i] = s.Skills[i].Id;
                st.Pps[i] = s.Skills[i].PpLeft;
                if (s.Skills[i].Id == FeatherSkill) st.FeatherPp = s.Skills[i].PpLeft;
                if (s.Skills[i].PpLeft > 0) st.PpKnown = true;   // 全 0 视为"包内没数据"
            }
            foreach (var eq in s.Equips) st.Equips.Add(eq);   // 装备属性（暴击/命中/闪避/抗暴…）原样进状态层
            target.Add(st);
        }
    }

    /// <summary>
    /// 记录本轮请求。技能格先显示一次普通耗量，成功回执和结算数组覆盖读数。
    /// </summary>
    public void NoteSkillSent(uint skillId, byte spiritIndex = 0, bool playbackClick = false)
    {
        // 游戏内回放为推进动画而点击技能，这类动作不进入原录的选招和 PP 账。
        if (playbackClick || skillId == 0) return;
        // 请求帧里有 1-based 精灵位：换宠后的第一发也扣到正确的宠，而不是等 ack。
        var sp = spiritIndex > 0 ? Find(MySpirits, spiritIndex) : Find(MySpirits, MyActiveIndex);
        if (sp is null) return;
        for (int i = 0; i < 4; i++)
        {
            if (sp.SkillIds[i] != skillId) continue;
            uint decision = Math.Max(Round + 1, _charmDecision);
            ContinuationActions.Requested(decision, (byte)sp.Index, i, skillId);
            ClearMyPpPreview();
            // 同一请求重复观察只显示一次。已到的绝对 PP 不再预扣。
            if (_myPpAckRounds.GetValueOrDefault(((byte)sp.Index, i)) >= decision
                || (sp.Index is >= 1 and <= 6 && _ppReportRounds[0, sp.Index, i] == decision))
                return;
            _myPpPreview = (sp, i, decision);
            sp.PreviewPpUse(i);
            return;
        }
    }

    /// <summary>
    /// 出招 ack（0x0B0003 的 S2C：ReturnCode + reqType + spiritIndex + skillIndex + ppLeft）
    /// </summary>
    /// <summary>返回 true = 真的改了 PP（调用方据此立刻重绘，不要等下一帧）。</summary>
    public bool NoteActionAck(byte reqType, byte spiritIndex, byte skillIndex, byte ppLeft)
    {
        if (reqType != 1)
        {
            ContinuationActions.Acknowledged(Round,Math.Max(Round+1,_charmDecision),reqType,spiritIndex,-1,0);
            return false;                       // 1 = 用技能；2 = 换宠
        }
        var sp = Find(MySpirits, spiritIndex);
        // ack 里的 skillIndex 是 1-based（真机：slot0 → 1、slot3 → 4）；Pps 是 0-based。
        // 以前直接拿来索引，会把绝对值写到下一格，上一格永远等下一发才“结算”。
        int slot = skillIndex - 1;
        if (sp is null || slot is < 0 or >= 4) return false;
        uint decision = Math.Max(Round + 1, _charmDecision);
        ContinuationActions.Acknowledged(Round, decision, reqType, spiritIndex, slot, sp.SkillIds[slot]);
        _myPpAckRounds[(spiritIndex, slot)] = ContinuationActions.Matches(Round, spiritIndex, sp.SkillIds[slot])
            ? Round : decision;
        sp.RecordPp(slot, ppLeft);
        PpTrace?.Invoke($"ack id=0x{sp.Id:X} idx={sp.Index} ackSlot={skillIndex} slot={slot} ppLeft={ppLeft}");
        return true;
    }

    /// <summary>医院回血 / 单只恢复成功（0xB000F code=0）：把这只按"满精力"落地。</summary>
    public bool NotePetHealed(int species, int index)
    {
        SpiritState? hit = index > 0 ? Find(MySpirits, index) : null;
        if (hit is null && species > 0) hit = MySpirits.FirstOrDefault(s => s.Id == species);
        if (hit is null || hit.MaxHp == 0) return false;
        hit.Hp = hit.MaxHp;
        HpTrace?.Invoke($"heal id=0x{hit.Id:X} idx={hit.Index} -> {hit.Hp}/{hit.MaxHp}");
        return true;
    }

    /// <summary>全部恢复成功（0xB0018 code=0）：我方全队满精力。</summary>
    public int NoteAllHealed()
    {
        int n = 0;
        foreach (var s in MySpirits)
        {
            if (s.MaxHp == 0) continue;
            s.Hp = s.MaxHp;
            n++;
        }
        if (n > 0) HpTrace?.Invoke($"heal-all mine={n}");
        return n;
    }

    /// <summary>把一回合的 T_RES_FIGHT 落到模型上（HP/PP/buff/结算）。</summary>
    public void ApplyRound(FightResult result, CombatCatalog? catalog = null) => ApplyRound(result, catalog, null);

    internal void ApplyRound(FightResult result, CombatCatalog? catalog, Func<int, bool>? skipRepeatedSongSpeed,
        Func<AttackResInfo, int, bool>? ppNeutralContinuation = null,
        Func<AttackResInfo, int, bool>? confirmedContinuation = null,
        HashSet<(int Order, uint Owner, int Index)>? faintedOnField = null,
        Func<AttackResInfo, int, bool>? isPandoraFollowup = null,
        Func<AttackResInfo, int, bool>? isPandoraTorrentFinal = null)
    {
        _pandora.BeginFrame(result.Round);
        _purpleDust.BeginRound(result.Round);
        RivalTurnDisplay.ObserveRound(State, result);
        bool newRound = result.Round > Round;
        bool newPrimaryRound = result.Round > _primaryMarkRound;
        if (newPrimaryRound)
        {
            foreach (uint uid in _rabbitRetreatNotices.Where(p => p.Value.Round < result.Round).Select(p => p.Key).ToArray())
                _rabbitRetreatNotices.Remove(uid);
            _appliedActionHeads.Clear();
            _holyResetHeads.Clear();
            _holyReadouts.Clear();
            _kuangSealHeads.Clear();
            _kuangActiveHeads.Clear(); _mechanicFirstActor = 0;
            _kuangTargetUses.Clear(); _piJiaEmpowered.Clear();
            _medeaDrainUses.Clear();
            _primaryMarkRound = result.Round; _wuShengRoundActions.Clear(); _entryImmunityActions.Clear();
            _ppActionSides.Clear();
            _entryImmunityUsed.Clear(); _entryImmunityBlocked.Clear();
            // 保留本轮开始时的禁锢事实：TickSeals归零后的同轮补帧仍不代表本轮能主动出招。
            foreach (var pet in MySpirits.Where(p => p.SealTurns > 0)) _entryImmunityBlocked.Add((MyUin, (byte)pet.Index));
            foreach (var pet in RivalSpirits.Where(p => p.SealTurns > 0)) _entryImmunityBlocked.Add((RivalUin, (byte)pet.Index));
        }
        if (newRound) BeginDecision(result.Round);
        int myRoundStarter = MyActiveIndex;
        int rivalRoundStarter = RivalActiveIndex;
        bool rivalStartedWithExtraPp = RivalActive?.ExtraPp == true;
        Round = result.Round;
        // 同回合可另送一帧纯终局结果。该帧不应擦掉刚结算的先后手与治疗读数。
        if (newRound || result.Blocks.Any(block => block.Kind is FightBlockKind.Attack or FightBlockKind.Buff))
        {
            foreach (var s in MySpirits) s.Healed = 0;
            foreach (var s in RivalSpirits) s.Healed = 0;
            FirstActorUin = 0;
            FirstActorSkillId = 0;
            SecondActorUin = 0;
            SecondActorSkillId = 0;
        }

        int attackNo = 0;
        var acted = new HashSet<uint>();
        var damaged = new HashSet<(uint, int)>();
        var observedHp = new Dictionary<(uint, int), int>();
        foreach (var s in MySpirits) observedHp[(MyUin, s.Index)] = s.Hp;
        foreach (var s in RivalSpirits) observedHp[(RivalUin, s.Index)] = s.Hp;
        void ObserveDamage(uint uid, int index, HpVar hp, bool isPp = false)
        {
            bool realHp = hp.HitTimes > 0 || !isPp && hp.HpV != 0;
            if (!realHp) return; // PP专用HpV负数/0血是占位，不是黛山出手前实际受伤。
            var key = (uid, index);
            if (hp.HpV < 0 || observedHp.TryGetValue(key, out int before) && hp.HpLeft < before) damaged.Add(key);
            observedHp[key] = hp.HpLeft;
        }
        var acts = new List<SkillTraits.Act>();   // 叠嶂扶影格挡 / 南雁思归记录（技能详细里的威力提升）
        foreach (var block in result.Blocks)
        {
            switch (block.Value)
            {
                case AttackResInfo atk:
                    attackNo++;
                    // 播报取换下当刻的血量。后续场下伤害不能把主动换宠倒填成阵亡补位。
                    if (faintedOnField is not null)
                    {
                        if (MyActive is { Died: true } mine) faintedOnField.Add((attackNo, MyUin, mine.Index));
                        if (RivalActive is { Died: true } rival) faintedOnField.Add((attackNo, RivalUin, rival.Index));
                    }
                    bool formalAction = (atk.OffenseId == MyUin || atk.OffenseId == RivalUin) && atk.SkillType is >= 1 and <= 4;
                    if (formalAction)
                    {
                        _wuShengRoundActions.TryAdd(atk.OffenseId, (atk, _wuShengRoundActions.Count));
                        // 已证本招PP不变的续段不占本侧主动位，后到的真实出手仍要核对。
                        bool skill = atk.SkillType == CombatSession.SkillTypeSkill;
                        bool ownPpPlaceholder = skill && atk.OffenseId == MyUin && !atk.IsMiss
                            && (atk.AttackAffects.Count == 0 || IsPpOnlySupplement(atk));
                        if (!ownPpPlaceholder && (!skill || ppNeutralContinuation?.Invoke(atk, attackNo) != true)
                            && _ppActionSides.Add(atk.OffenseId) && skill)
                            ObserveUnconfirmedSkillPp(atk, result, newRound && attackNo == 1,
                                newRound && atk.OffenseId == RivalUin && confirmedContinuation?.Invoke(atk, attackNo) != true
                                    ? atk.OffenseIndex == rivalRoundStarter && rivalStartedWithExtraPp : null);
                    }
                    // 登场免控单独认实际主动动作；挂机空头、纯PP同步不能占掉本轮出招位置。
                    if ((atk.OffenseId == MyUin || atk.OffenseId == RivalUin)
                        && (atk.SkillType is >= 2 and <= 4 || HasEntryImmunityAction(atk)))
                        _entryImmunityActions.TryAdd(atk.OffenseId, (atk.OffenseIndex, atk.SkillId, atk.SkillType));
                    if (atk.OffenseId == MyUin || atk.OffenseId == RivalUin)
                        acts.Add(new SkillTraits.Act(atk.OffenseId == MyUin, atk.OffenseIndex, atk.SkillId));
                    bool primarySkill = formalAction && acted.Add(atk.OffenseId)
                        && atk.SkillType == CombatSession.SkillTypeSkill && atk.SkillId != 0;
                    // 潘多拉必须看到同轮补到的真实HP；其观察器自行按动作/真实HP签名去重。
                    _pandora.BeforeAttack(State, atk, result.Round,
                        _entryImmunityActions.TryGetValue(atk.OffenseId, out var action)
                            ? action == (atk.OffenseIndex, atk.SkillId, atk.SkillType) : primarySkill,
                        IsPowerSkill, AttackActiveIndex(atk, MyUin, MyActiveIndex), AttackActiveIndex(atk, RivalUin, RivalActiveIndex),
                        isPandoraFollowup, attackNo, isPandoraTorrentFinal?.Invoke(atk, attackNo) == true);
                    bool attackApplied = false;
                    try
                    {
                        ApplyAttack(atk, attackNo == 1, newRound, newPrimaryRound && primarySkill,
                            damaged.Contains((atk.OffenseId, atk.OffenseIndex)), newPrimaryRound, catalog,
                            skipRepeatedSongSpeed?.Invoke(attackNo) == true);
                        attackApplied = true;
                    }
                    finally { _pandora.AfterAttack(State, attackApplied); }
                    foreach (var affect in atk.AttackAffects)
                    {
                        ObserveDamage(affect.Id, affect.Index, affect.HpVar, affect.IsPp);
                        if (!affect.HasAllHp) continue;
                        for (int i = 0; i < affect.AllSpiritsHp.Count; i++)
                        {
                            var key = (affect.Id, i + 1);
                            if (observedHp.TryGetValue(key, out int before) && affect.AllSpiritsHp[i] < before) damaged.Add(key);
                            observedHp[key] = affect.AllSpiritsHp[i];
                        }
                    }
                    break;
                case BuffAffect buff:
                    ObserveDamage(buff.Id, buff.Index, buff.HpVar);
                    if (buff.Other is { } other) ObserveDamage(other.Id, other.Index, other.HpVar);
                    _pandora.BeforeBuff(State, buff, result.Round);
                    bool buffApplied = false;
                    try { ApplyBuff(buff, true); buffApplied = true; }
                    finally { _pandora.AfterAttack(State, buffApplied); }
                    break;
                case CombatResultInfo res:
                    Result = res;
                    Finished = res.Finished;
                    ResultType = res.Finished;
                    CanCombat = res.CanCombat;
                    Bar = CombatBar.From(res.CanCombat);
                    break;
            }
        }

        // 原版用结算尾部的绝对能力等级绘制角标，归零也必须覆盖增量累计。
        if (result.CombatResInfo is not null && result.Spirit0Uid != result.Spirit1Uid &&
            (attackNo > 0 || result.Blocks.Any(block => block.Kind == FightBlockKind.Buff)))
        {
            SyncActiveStages(result.Spirit0Uid, result.Spirit0Base);
            SyncActiveStages(result.Spirit1Uid, result.Spirit1Base);
        }
        if (newRound && attackNo > 0)
        {
            SettlePetMarks(MySpirits, MyActiveIndex, myRoundStarter);
            SettlePetMarks(RivalSpirits, RivalActiveIndex, rivalRoundStarter);
        }
        if (newPrimaryRound) SyncCharmPresence(Round);
        if (newRound) TickSeals(Round);
        if (_myPpPreview is { } preview && preview.Round <= result.Round
            && (_ppActionSides.Contains(MyUin) || result.CombatResInfo is { Finished: > 0 }))
            ClearMyPpPreview();
        SkillTraits.ApplyRound(acts, (mine, idx) => Find(mine ? MySpirits : RivalSpirits, idx),
            id => IsPowerSkill?.Invoke(id) == true);
    }

    private void ClearMyPpPreview()
    {
        _myPpPreview?.Pet.ClearPpPreview();
        _myPpPreview = null;
    }

    private void ObserveUnconfirmedSkillPp(AttackResInfo attack, FightResult result, bool firstAttackOfRound, bool? rivalExtraPpAtRoundStart)
    {
        // 析界和气蕴的已查续段可占本侧首个type1，仍按各自已证的回执更新路径处理。
        if (attack.OffenseId == 0 || attack.SkillId is 0 or XijieSkill or CombatRules.QiYunSkill or > ushort.MaxValue)
            return;
        bool mine = attack.OffenseId == MyUin;
        var caster = Find(mine ? MySpirits : RivalSpirits, attack.OffenseIndex);
        if (caster is null) return;
        int slot = Array.IndexOf(caster.SkillIds, (ushort)attack.SkillId);
        if (slot < 0) return;
        byte? before = caster.KnownPpAt(slot);
        if (before == 0 || !mine && before is null) return;
        // 只有入站结算的原录也会出现我方本招已执行、无绝对PP的情况。
        if (mine && _myPpAckRounds.GetValueOrDefault((attack.OffenseIndex, slot)) >= result.Round) return;
        if (result.Blocks.Any(block => block.Value is AttackResInfo action
            && action.AttackAffects.Any(affect => affect.IsPp && affect.Id == attack.OffenseId
                && affect.Index == attack.OffenseIndex && affect.PpVar.Length > slot))) return;
        int activeIndex = mine ? MyActiveIndex : RivalActiveIndex;
        int cost = attack.OffenseIndex == activeIndex ? ConfirmedSkillPpCost(caster, attack, firstAttackOfRound) : 0;
        if (cost == 0 && !mine && attack.OffenseIndex == activeIndex && rivalExtraPpAtRoundStart is bool startedWithExtraPp)
            cost = RivalPpFallbackCost(caster, attack, firstAttackOfRound, startedWithExtraPp);
        // 同轮早到的绝对数组也能包含本次费用。对方保留实值不盖已知余额。
        if ((mine || cost > 0) && result.Round > 0 && attack.OffenseIndex is >= 1 and <= 6
            && _ppReportRounds[mine ? 0 : 1, attack.OffenseIndex, slot] == result.Round)
        {
            // 2026-11-21：己方这格的绝对值若在本回合「出招之前」就到，它不含本次费用，
            // 不能当成出招后的余额。事实层标未知，显示层沿用上次数字（卡片不出现横线）。
            if (mine)
            {
                bool previewed = _myPpPreview is { } pendingMine && pendingMine.Round == result.Round
                    && pendingMine.Slot == slot && ReferenceEquals(pendingMine.Pet, caster);
                caster.RetainPpDisplay(slot, previewed);
            }
            return;
        }
        if (cost > 0 && before is > 0)
        {
            caster.RecordPp(slot, (byte)Math.Max(0, before.Value - cost));
            return;
        }
        // 278 的对手兜底在扣量不明时保留最近显示值，等本宠的下一次绝对数组更新。
        if (!mine) return;
        bool usedPreview = _myPpPreview is { } pending && pending.Round == result.Round && pending.Slot == slot
            && ReferenceEquals(pending.Pet, caster);
        caster.RetainPpDisplay(slot, usedPreview);
        if (before.HasValue)
            PpTrace?.Invoke($"round={Round} mine-use id=0x{caster.Id:X} idx={caster.Index} slot={slot} no-confirmed-pp");
    }

    private static int RivalPpFallbackCost(SpiritState caster, AttackResInfo attack, bool firstAttackOfRound, bool startedWithExtraPp)
    {
        // 有实收返PP迹象时保留旧值，等待绝对数组确认净变化。
        if (caster.Died
            || caster.Id == SpiritLureMechanics.Species && attack.SkillId == SpiritLureMechanics.Wither && HasTargetPoisonReceipt(attack)
            || caster.Id == FieldResourceMechanics.Rabbit && attack.SkillId == 3701 && HasResistedRabbitLight(attack))
            return 0;

        // 双凤 R25–26：两招首动用回合开始的双损，头里已经是技能结算后的状态。
        if (firstAttackOfRound && caster.Id == MirrorPhoenixMechanics.Species
            && attack.SkillId is MirrorPhoenixMechanics.Guard or MirrorPhoenixMechanics.Mirror)
            return startedWithExtraPp ? 2 : 1;

        bool extraPp = attack.MyUsePp != 0;
        if (!extraPp && !caster.ExtraPp) return 1;
        return startedWithExtraPp && extraPp && caster.ExtraPp ? 2 : 0;
    }

    private static int ConfirmedSkillPpCost(SpiritState caster, AttackResInfo attack, bool firstAttackOfRound)
    {
        if (caster.Hp <= 0 || attack.IsMiss) return 0;
        if (HasRabbitDoublePpCost(caster, attack)) return 2;
        if (caster.ExtraPp || attack.MyUsePp != 0 || attack.OtherUsePp != 0) return 0;

        // pp显示反复横跳 R4–6、R10–12。只补有实际动作回执且自身不返本招PP的分支。
        if (caster.Id == 3361 && attack is { SkillId: 3807, Weather: 18, SkillBgFlag: 6 })
            return HasOwnHealReceipt(attack) ? 1 : 0;

        // 先给没有同轮前段改写状态的实录包形扣量。上一轮和首头的双损都为零才适用。
        if (firstAttackOfRound)
        {
            // 195040、130044、160726、111934、153525 的实际回复，空尾没有这笔回复。
            bool healingCast = (caster.Id, attack.SkillId) switch
            {
                (CraneResonanceMechanics.Species, CraneResonanceMechanics.Float) => attack is { Weather: 14, SkillBgFlag: 6 },
                (FieldResourceMechanics.Deer, 2855) => attack is { Weather: 22, SkillBgFlag: 6 },
                (3362, 3810) => (attack.MyImbuff & 0x8000) != 0
                    && attack is { Weather: 0, SkillBgFlag: 0 } or { Weather: 20, SkillBgFlag: 6 },
                (3172, 3267) => attack is { Weather: 11, SkillBgFlag: 6 },
                (3407, 3910) => attack is { Weather: 0, SkillBgFlag: 0 } or { Weather: 24, SkillBgFlag: 6 },
                _ => false,
            };
            // 狩猎印记上限 8。小额提示性回复不足以归属主动恢复段。
            if (healingCast && HasOwnHealReceipt(attack, minimumHp: 9)) return 1;

            // 193416 R5 和 172908 R22。实际固伤、目标删PP、自身物攻提升齐备，且目标免疫剧毒。
            if (caster.Id == SpiritLureMechanics.Species && attack.SkillId == SpiritLureMechanics.Wither
                && (attack.OtherImbuff & 0x8000) != 0 && HasWitherWithoutPoison(attack)) return 1;
        }
        if (caster.Id != LieMarkMechanics.Species) return 0;
        if (attack.SkillId == LieMarkMechanics.Words)
            return HasOwnHealReceipt(attack) && attack.AttackAffects.Any(affect =>
                affect.Id == attack.DefenseId && affect.Index == attack.DefenseIndex && !affect.IsPp
                && affect.HpVar is { HitTimes: > 0, HpV: < 0 }) ? 1 : 0;

        // 剧幕首回执有本方魔攻提升和对手实收删PP；旧末段的附带回血不能证明新施放。
        if (attack.SkillId == LieMarkMechanics.Drama
            && attack.AttackAffects.Any(affect => affect.Id == attack.OffenseId && affect.Index == attack.OffenseIndex
                && !affect.IsPp && affect.ProVars.Ma > 0)
            && attack.AttackAffects.Any(affect => affect.Id == attack.DefenseId && affect.Index == attack.DefenseIndex && affect.IsPp))
            return 1;
        return 0;
    }

    private static bool HasOwnHealReceipt(AttackResInfo attack, short minimumHp = 1) =>
        attack.AttackAffects.Any(affect => affect.Id == attack.OffenseId && affect.Index == attack.OffenseIndex
            && !affect.IsPp && affect.HpVar.HitTimes > 0 && affect.HpVar.HpV >= minimumHp);

    private static bool HasWitherWithoutPoison(AttackResInfo attack)
    {
        bool IsTarget(AttackAffect affect) => affect.Id == attack.DefenseId && affect.Index == attack.DefenseIndex;
        return attack.AttackAffects.Any(affect => IsTarget(affect) && !affect.IsPp && affect.HpVar is { HitTimes: > 0, HpV: < 0 })
            && attack.AttackAffects.Any(affect => IsTarget(affect) && affect.IsPp)
            && !HasTargetPoisonReceipt(attack)
            && attack.AttackAffects.Any(affect => affect.Id == attack.OffenseId && affect.Index == attack.OffenseIndex
                && !affect.IsPp && affect.ProVars.Pa > 0);
    }

    private static bool HasTargetPoisonReceipt(AttackResInfo attack) =>
        attack.AttackAffects.Any(affect => affect.Id == attack.DefenseId && affect.Index == attack.DefenseIndex
            && affect.BuffVars.Any(buff => buff is { Id: 6, BuffType: 1 }));

    private static bool HasResistedRabbitLight(AttackResInfo attack) =>
        attack.AttackAffects.Any(affect => affect.Id == attack.DefenseId && affect.Index == attack.DefenseIndex
            && affect.RestrainType < 0);

    private static bool HasRabbitDoublePpCost(SpiritState caster, AttackResInfo attack)
    {
        // 154304 第二局 R5/12/14、R16–19。非首发觉醒流光转瞬，双损标志及真实主动均实收。
        if (caster is not { Id: FieldResourceMechanics.Rabbit, IsOpeningEntry: false }
            || !BloodRules.HasAwakenedTalent(caster, 109) || attack.MyUsePp != 1 || attack.OtherUsePp != 1) return false;
        if (attack.SkillId == TimedEffectBroadcastPolicy.RabbitMaze)
            return HasOwnHealReceipt(attack);
        if (attack.SkillId != 3701) return false;
        // 裁光被抵抗时，迷境续段可能返 PP。仅采用有实收伤害且没有抵抗的分支。
        return attack.AttackAffects.Any(affect => affect.Id == attack.DefenseId && affect.Index == attack.DefenseIndex
            && !affect.IsPp && affect.HpVar.HitTimes > 0 && affect.HpVar.HpV < 0)
            && !HasResistedRabbitLight(attack);
    }

    private static void AddStage(SpiritState sp, int i, short delta)
    {
        if (delta == 0) return;
        sp.Stages[i] = BattleStateReceipts.ClampStage(i, sp.Stages[i] + delta);
    }

    private void SyncActiveStages(uint uid, SpiritProps8 props)
    {
        if (uid == 0) return;
        var spirit = uid == MyUin ? MyActive : uid == RivalUin ? RivalActive : null;
        if (spirit is null) return;

        // SCombatResultState.setBaseBuff：命中下限 -12，暴击 1 为默认且不显示。
        Span<int> stages = stackalloc int[]
        {
            Math.Clamp((int)props.Pa, -6, 6), Math.Clamp((int)props.Pd, -6, 6),
            Math.Clamp((int)props.Ma, -6, 6), Math.Clamp((int)props.Md, -6, 6),
            Math.Clamp((int)props.Ve, -6, 6), Math.Clamp((int)props.Sp, -12, 6),
            Math.Clamp((int)props.Dp, -6, 6), props.Crit > 1 ? 2 : 0
        };
        if (stages.SequenceEqual(spirit.Stages)) return;
        stages.CopyTo(spirit.Stages);
        StageTrace?.Invoke($"round={Round} id=0x{spirit.Id:X} idx={spirit.Index} settled=[{string.Join(",", spirit.Stages)}]");
    }

    /// <summary>塞勒姆：天气变化/变化技能 → 旋律；天气被清除 → 吟唱；满阈值转吟唱。</summary>
    private void SalemTick(SpiritState sp, int weather, bool changeSkill)
    {
        // 阈值/上限来自规则库（塞勒姆：118 咏叹调阈值 3 / 119 宣叙调阈值 5）
        var rule = RuleOf(sp);
        int noWeatherTalent = rule?.P("noWeatherTalent", 119) ?? 119;
        int talentA = rule?.P("talentA", 118) ?? 118;
        int threshold = sp.TalentId == talentA
            ? rule?.P("thresholdA", 3) ?? 3
            : rule?.P("thresholdB", 5) ?? 5;
        int maxMelody = rule?.P("maxMelody", 6) ?? 6;
        int maxChorus = rule?.P("maxChorus", 3) ?? 3;

        if (weather != _lastWeather)
        {
            if (weather != 0) sp.Melody = Math.Min(maxMelody, sp.Melody + 1);
            else sp.Chorus = Math.Min(maxChorus, sp.Chorus + 1);
            _lastWeather = weather;
        }
        if (changeSkill && sp.TalentId == noWeatherTalent && weather == 0)
            sp.Melody = Math.Min(maxMelody, sp.Melody + 1);                      // 宣叙调：无天气时用变化技能

        while (sp.Melody >= threshold)
        {
            sp.Melody -= threshold;
            sp.Chorus = Math.Min(maxChorus, sp.Chorus + 1);
        }
    }

    /// <summary>选招边界刷新魅惑及兔子当轮登场保护提醒；不改服务端异常状态。</summary>
    public bool BeginDecision(uint decisionRound)
    {
        bool entryChanged = false;
        if (_myPpPreview is { } preview && preview.Round < decisionRound)
        {
            ClearMyPpPreview();
            entryChanged = true;
        }
        foreach (var pet in MySpirits.Concat(RivalSpirits))
            if (pet.RabbitEntryLastUseRound > 0 && pet.RabbitEntryLastUseRound < decisionRound)
            {
                pet.RabbitEntryLastUseRound = 0;
                entryChanged = true;
            }
        if (decisionRound <= _charmDecision) return entryChanged;
        var before = (State.CharmTurns, State.CharmTargetMine, State.CharmTargetIndex,
            MySpirits.Count(s => s.Charmed), RivalSpirits.Count(s => s.Charmed));
        SyncCharmPresence(decisionRound);
        _charmDecision = decisionRound;
        RefreshCharmProgress();
        ApplyCharmAtDecision(decisionRound);
        return entryChanged || before != (State.CharmTurns, State.CharmTargetMine, State.CharmTargetIndex,
            MySpirits.Count(s => s.Charmed), RivalSpirits.Count(s => s.Charmed));
    }

    private static bool IsCharmSource(SpiritState? sp, bool mine) =>
        BloodRules.HasAwakenedTalent(sp, 118) || BloodRules.HasAwakenedTalent(sp, 119)
        || (!mine && sp is { TalentId: 0 } && IsSalem(sp)); // 对方隐藏血脉仍按物种推断

    private void SyncCharmPresence(uint presenceRound, int? mineIndex = null, int? rivalIndex = null)
    {
        foreach (bool mine in new[] { true, false })
        {
            int my = mineIndex ?? MyActiveIndex, rival = rivalIndex ?? RivalActiveIndex;
            var caster = Find(mine ? MySpirits : RivalSpirits, mine ? my : rival);
            var target = Find(mine ? RivalSpirits : MySpirits, mine ? rival : my);
            if (!IsCharmSource(caster, mine) || caster!.Died || target is null || target.Died)
            {
                _charmPresence.Remove(mine);
                continue;
            }
            if (!_charmPresence.TryGetValue(mine, out var p) || p.Caster != caster.Index || p.Target != target.Index)
                _charmPresence[mine] = new CharmPresence(caster.Index, target.Index, presenceRound);
        }
        RefreshCharmProgress();
    }

    private void RefreshCharmProgress()
    {
        State.CharmTurns = 0;
        State.CharmTargetIndex = 0;
        foreach (bool mine in new[] { true, false })
        {
            if (!_charmPresence.TryGetValue(mine, out var p) || _charmDecision < p.EntryRound) continue;
            var caster = Find(mine ? MySpirits : RivalSpirits, p.Caster);
            var target = Find(mine ? RivalSpirits : MySpirits, p.Target);
            if (target is null || (p.Applied && !target.Charmed)) continue;
            int need = RuleP(caster, "charmedRounds", 3);
            int turns = (int)Math.Min(_charmDecision - p.EntryRound + 1, (uint)need);
            if (State.CharmTurns == 0)
            {
                State.CharmTurns = turns;
                State.CharmTargetMine = !mine;
                State.CharmTargetIndex = p.Target;
            }
        }
    }

    private void ApplyCharmAtDecision(uint decisionRound)
    {
        foreach (bool mine in new[] { true, false })
        {
            if (!_charmPresence.TryGetValue(mine, out var p) || p.Applied || decisionRound < p.EntryRound) continue;
            var caster = Find(mine ? MySpirits : RivalSpirits, p.Caster);
            if (!IsCharmSource(caster, mine) || caster!.Died
                || decisionRound - p.EntryRound + 1 < RuleP(caster, "charmedRounds", 3)) continue;
            var target = Find(mine ? RivalSpirits : MySpirits, p.Target);
            if (target is not { Died: false }) continue;
            target.Charmed = true;
            // 本段进度已触发。解除时另起一段累计，不沿用旧进度。
            _charmPresence[mine] = p with { Applied = true };
        }
    }

    internal void ReleaseCharm(bool casterMine, int casterIndex, SpiritState target, uint round)
    {
        target.Charmed = false;
        if (_charmPresence.TryGetValue(casterMine, out var p) && p.Caster == casterIndex && p.Target == target.Index)
            _charmPresence[casterMine] = p with { EntryRound = Math.Max(round, _charmDecision) + 1, Applied = false };
        RefreshCharmProgress();
    }

    /// <summary>
    /// 塞勒姆的 118 咏叹调和 119 宣叙调均可由双方开局帧给出。缺编号时按物种识别，不替实例指定血脉。
    /// </summary>
    public static bool IsSalem(SpiritState? sp) =>
        sp is not null && (RuleBook.Is(sp, PassiveKind.Salem)
            || (sp.TalentId == 0 && TalentCatalog.Candidates(sp.Id) is { Length: > 0 } c && c.Contains((ushort)118)));

    private static bool HasEntryImmunityAction(AttackResInfo atk) =>
        atk.SkillType == CombatSession.SkillTypeSkill && atk.SkillId != 0
        && (atk.IsMiss || atk.AttackAffects.Any(af => !af.IsPp || af.HpVar.HitTimes > 0))
        && !IsKuangShiAidSettlement(atk);

    // 实录 R4/R5/R7：絷药援反的全队回复可用 type1 头；主动伤害没有该全队快照形状。
    private static bool IsKuangShiAidSettlement(AttackResInfo atk) => atk.SkillId == 3225 && !atk.IsMiss
        && atk.AttackAffects.Any(af => af.Id == atk.OffenseId && af.Index == atk.OffenseIndex
            && af.HasAllHp && af.AllSpiritsHp.Count >= 6)
        && !atk.AttackAffects.Any(af => af.Id == atk.DefenseId && af.Index == atk.DefenseIndex
            && (af.HasHpReceipt()));

    // 162819 R9/13/14/27：鏖斗每层回1。只取最后一次目标受伤后本人首笔回血，
    // 排除招前回血、目标回血和后续大额回复。满血时 HpLeft 不变，仍有 HpV。
    private static bool KuangRecoveryMatches(AttackResInfo atk, int expected)
    {
        if (atk.IsMiss || atk.SkillType != 1 || atk.OffenseId == atk.DefenseId) return false;
        bool damaged = false;
        int? recovery = null;
        foreach (var af in atk.AttackAffects)
        {
            if (af.IsPp || af.HpVar.HitTimes != 1) continue;
            if (af.Id == atk.DefenseId && af.Index == atk.DefenseIndex && af.HpVar.HpV < 0)
            {
                damaged = true;
                recovery = null;
            }
            else if (damaged && af.Id == atk.OffenseId && af.Index == atk.OffenseIndex && af.HpVar.HpV > 0)
                recovery ??= af.HpVar.HpV;
        }
        return recovery == expected;
    }

    private bool KuangShiRestoredExtraPp(SpiritState caster, AttackResInfo atk)
    {
        foreach (var affect in atk.AttackAffects)
        {
            if (!affect.IsPp || affect.Id != atk.OffenseId || affect.Index != caster.Index) continue;
            for (int slot = 0; slot < caster.SkillIds.Length && slot < affect.PpVar.Length; slot++)
            {
                uint skill = caster.SkillIds[slot];
                if (skill != 0 && skill != atk.SkillId && caster.KnownPpAt(slot) == 0
                    && affect.PpVar[slot] == 2 && IsPowerSkill?.Invoke(skill) == true)
                    return true;
            }
        }
        return false;
    }

    internal static bool IsHolyFieldLock(AttackResInfo a) => a.SkillId == HolyBlessingSkill
        && a.SkillType == CombatSession.SkillTypeSkill && !a.IsMiss
        && (a.MyIntensify == byte.MaxValue || a.OtherIntensify == byte.MaxValue)
        && a.AttackAffects.Any(af => af.ProVars.Crit == 2);

    // 185713 R37：光之守护末头仍报 type1，空明细且只剩部分异常免疫。
    internal static bool IsLightGuardClosingHead(AttackResInfo a) =>
        a is { SkillId: 1097, SkillType: 1 or 5, MyImbuff: 640, IsMiss: false, IsHurt: false }
        && a.AttackAffects.Count == 0;

    private void ApplyAttack(AttackResInfo atk, bool isFirstAttack, bool updateMarks,
        bool primarySkill, bool damagedBeforeAction, bool observeCharm, CombatCatalog? catalog, bool skipRepeatedCasterSpeed)
    {
        atk.CoercionSealApplied = null;
        if (RivalUin != 0 && atk.OffenseId == RivalUin && atk.OffenseId != MyUin &&
            atk.SkillType == CombatSession.SkillTypeSkill && atk.SkillId != 0)
            State.LastRivalSkillId = atk.SkillId;

        // 本回合首动方：速度线/先手校准的唯一免费证据（同一回合第一个攻击块 = 先手）。
        if (isFirstAttack)
        {
            FirstActorUin = atk.OffenseId;
            FirstActorSkillId = atk.SkillId;
        }
        else if (SecondActorUin == 0)
        {
            SecondActorUin = atk.OffenseId;
            SecondActorSkillId = atk.SkillId;
        }

        // 暴击比：一次 attack 块 = 一次出手；isShaut 就是原版 ActionHitSegment 用的暴击标记。
        if (atk.IsShaut)
        {
            if (atk.OffenseId == MyUin) MyCrits++;
            else if (atk.OffenseId == RivalUin) RivalCrits++;
        }

        // 高亮的那只出手了 → 取消高亮
        if (HighlightUin != 0 && atk.OffenseId == HighlightUin && atk.OffenseIndex == HighlightIndex)
        {
            HighlightUin = 0;
            HighlightIndex = 0;
        }

        var atkSide = SideOf(atk.OffenseId);
        var attacker = atkSide is not null ? Find(atkSide, atk.OffenseIndex) : null;
        var defSide = SideOf(atk.DefenseId);
        var defender = defSide is not null ? Find(defSide, atk.DefenseIndex) : null;
        int mineOnField = AttackActiveIndex(atk, MyUin, MyActiveIndex);
        int rivalOnField = AttackActiveIndex(atk, RivalUin, RivalActiveIndex);
        atk.CarriedEntryBuffs = (mineOnField != MyActiveIndex ? EntryBuffSnapshot(Find(MySpirits, mineOnField)) : null,
            rivalOnField != RivalActiveIndex ? EntryBuffSnapshot(Find(RivalSpirits, rivalOnField)) : null);
        bool observedSegment = atk.SkillType is 1 or 5 && (atk.IsMiss
            || atk.AttackAffects.Any(af => !af.IsPp || af.HpVar.HitTimes > 0));
        if (_mechanicFirstActor == 0 && (atk.OffenseId == MyUin || atk.OffenseId == RivalUin)
            && (atk.SkillType is >= 2 and <= 4 || observedSegment
                || atk.SkillType == 1 && !IsPpOnlySupplement(atk) && IsChangeSkill?.Invoke(atk.SkillId) == true))
            _mechanicFirstActor = atk.OffenseId;
        var holyKey = new ActionHead(atk.OffenseId,atk.OffenseIndex,1,HolyBlessingSkill,0,0);
        if (atkSide is not null && IsHolyFieldLock(atk) && _holyResetHeads.Add(holyKey))
        {
            // Crit=2为圣光重置标记；单侧255只建立单侧永久锁，不把反弹结果扩成全场。
            byte resetSides = 0, lockSides = 0;
            foreach (bool mine in new[] { true, false })
            {
                uint uid = mine ? MyUin : RivalUin;
                byte post = uid == atk.OffenseId ? atk.MyIntensify : atk.OtherIntensify;
                if (uid == 0 || post != byte.MaxValue) continue;
                byte bit = mine ? (byte)1 : (byte)2; lockSides |= bit;
                bool priorHoly = State.HolyLocked(uid);
                var activePet = mine ? MyActive : RivalActive;
                // Crit=2确认本次圣光重置；双侧255是全场分支，旧的其他来源锁仍逐宠保护。
                bool resetEvidence = true;
                if (resetEvidence && (priorHoly || activePet is { StageLockTurns: 0, IntensifyLock: 0 })) resetSides |= bit;
                foreach (var sp in (mine ? MySpirits : RivalSpirits).Where(p => p.Id > 0))
                {
                    int priorMask = priorHoly ? 0 : sp.StageLockTurns > 0 ? 255 : sp.IntensifyLock;
                    if (resetEvidence)
                        for (int i = 0; i < sp.Stages.Length; i++) if ((priorMask & (1 << i)) == 0) sp.Stages[i] = 0;
                    sp.IntensifyLock = byte.MaxValue; ClearStageLock(sp);
                }
                if (mine) State.MyHolyBlessingLock = true; else State.RivalHolyBlessingLock = true;
            }
            _holyReadouts[holyKey] = new(resetSides, lockSides);
        }
        // 南陆祺光净化己方全体（官方20_spiritSkill_conf.xml:3111）。
        // 2026-11-11反馈R14：队友5号的迷惑移除被汇总到施法者2号affect，按index只删会残留。
        // 仅本回合成功主动施放时处理已知异常；后续affect仍按顺序应用，保留净化后新施加的状态。
        if (primarySkill && atk.SkillId == FeatherSkill && !atk.IsMiss && attacker is { Hp: > 0 } && atkSide is not null)
            foreach (var mate in atkSide) mate.Buffs.RemoveAll(buff => BuffNames.Status(buff.Id).Length > 0);
        int drainGain = MedeaMechanics.ConfirmedDrainGain(attacker, atkSide, atk, catalog);
        if (drainGain > 0 && _medeaDrainUses.Add((atk.OffenseId, atk.OffenseIndex))) attacker!.MedeaMarks += drainGain;
        bool attackerMine = atk.OffenseId == MyUin;
        bool attackerRival = atk.OffenseId == RivalUin;
        bool attackerHasLingYa = attackerMine ? MyLingYa : attackerRival && RivalLingYa;
        bool attackerIsKuang = attacker is not null && IsKuangShi(attacker);
        uint attackerEnemyUin = attackerMine ? RivalUin : attackerRival ? MyUin : 0;

        bool explicitSwap = atk.IsSwapHead();
        bool validSwapTarget = explicitSwap && atkSide is not null && Find(atkSide, (int)atk.SkillId) is { Id: > 0 };
        var mineRetreat = RabbitStageTransfer.Start(MyActive, Find(MySpirits, mineOnField));
        var rivalRetreat = RabbitStageTransfer.Start(RivalActive, Find(RivalSpirits, rivalOnField));
        var stageReceipt = validSwapTarget ? attackerMine ? mineRetreat : rivalRetreat : null;
        bool noticeFirst = validSwapTarget && stageReceipt is null
            && _rabbitRetreatNotices.TryGetValue(atk.OffenseId, out var retreatNotice)
            && retreatNotice.Round == Round
            && retreatNotice.Transfer.Entering.Index == atk.SkillId
            && (retreatNotice.Transfer.Leaving.Index == atk.OffenseIndex || atk.OffenseIndex == atk.SkillId)
            && (attackerMine ? MyActiveIndex : RivalActiveIndex) == atk.SkillId;
        if (noticeFirst) stageReceipt = _rabbitRetreatNotices[atk.OffenseId].Transfer;
        bool mineTransferAfter = validSwapTarget && attackerMine;
        bool rivalTransferAfter = validSwapTarget && attackerRival;
        if (!mineTransferAfter) mineRetreat?.Apply(State.HolyLocked(MyUin));
        if (!rivalTransferAfter) rivalRetreat?.Apply(State.HolyLocked(RivalUin));
        // 换宠动作在本回合结算内完成，新组合从下一决策回合开始计时，和0B0007一致。
        uint charmPresenceRound = atk.SkillType == CombatSession.SkillTypeChangeSpirit ? Round + 1 : Round;
        if (observeCharm)
        {
            // 在处理这一块前按真实出战位同步。对手第三回合先换上新宠，不能把旧宠进度带过去。
            SyncCharmPresence(charmPresenceRound, mineOnField, rivalOnField);
        }
        if (mineOnField != MyActiveIndex) ClearRuin(MyActive);
        if (rivalOnField != RivalActiveIndex) ClearRuin(RivalActive);
        if (updateMarks && atk.SkillType == CombatSession.SkillTypeSkill)
            ApplyPhoenixSkill(attacker, atk.DefenseId == attackerEnemyUin ? defender : null, atk.SkillId);
        int ruinHeal = 0, ruinHpBeforeHeal = 0;
        ObserveRuinHead(atk);

        // 希柯莉·妙舞凝睇（3615）被动 (3)：对敌方同一目标主动使用 3 次「作用目标为敌方」的技能 → 对方成为自身舞伴（新的取代旧的）。
        // 包头即使是妙舞凝睇也填对手；只计本侧首个主动技能，不能把自身防控、续段、换宠/道具计入。
        if (primarySkill && DanceTargetsEnemy(atk.SkillId) && attacker is { Hp: > 0 } && defender is { Hp: > 0 } &&
            RuleBook.Is(attacker, PassiveKind.Dance) &&
            attacker.SkillIds.Contains((ushort)RuleP(attacker, "danceSkill", 3615)) && attackerEnemyUin != 0 &&
            atk.DefenseId == attackerEnemyUin && atk.DefenseIndex > 0 &&
            (attackerMine ? mineOnField : rivalOnField) == attacker.Index &&
            (attackerMine ? rivalOnField : mineOnField) == defender.Index &&
            State.PartnersOf(attackerMine).Enemy != defender.Index)
        {
            var hits = attackerMine ? State.MyDanceHits : State.RivalDanceHits;
            hits.TryGetValue(defender.Index, out var n);
            n++;
            if (n >= RuleP(attacker, "hits", 3))
            {
                SetPartner(attackerMine, defender.Index, ownSide: false);
                hits.Remove(defender.Index);
            }
            else hits[defender.Index] = n;
        }

        // 共舞 (2) 赠礼消耗：烬羽 +20 威力 → 舞伴用过威力技能就算用掉；裁虹护盾 → 舞伴受击就算用掉（推断）
        if (attacker is not null && attacker.DanceGift == 2 && IsPowerSkill?.Invoke(atk.SkillId) == true) attacker.DanceGift = 0;
        if (defender is not null && defender.DanceGift == 1 && atk.IsHurt) defender.DanceGift = 0;

        // 鏖斗：狂狮受到威力伤害前，快照相邻队友 HP 与存活数（结算后加斗气/查队友阵亡）。
        List<(SpiritState Mate, ushort Hp)>? adjBefore = null;
        int adjAlive = 0;
        if (defender is not null && IsKuangShi(defender) && atk.IsHurt &&
            IsPowerSkill?.Invoke(atk.SkillId) == true)
        {
            adjBefore = Adjacent(defSide!, defender).Select(m => (m, m.Hp)).ToList();
            adjAlive = adjBefore.Count(x => x.Hp > 0);
        }

        // 披甲错戈：自身使用技能时相邻队友阵亡 +2 白堕。
        List<(SpiritState Mate, ushort Hp)>? adjAttackerBefore = null;
        var skillRule = RuleBook.Skill(atk.SkillId);
        bool knownLianYunContinuation = attacker is not null && atk.SkillId == 3226
            && (attacker.LianYunLastRound + 1 == Round && attacker.LianYunUses is 1 or 2
                || attacker.LianYunLastRound == Round && attacker.LianYunUses is 2 or 3);
        var kuangKey = (atk.OffenseId, atk.OffenseIndex, atk.SkillId);
        bool kuangAction = attackerIsKuang && attacker is { Hp: > 0 }
            && atk.OffenseIndex == (attackerMine ? mineOnField : rivalOnField)
            && HasEntryImmunityAction(atk) && !knownLianYunContinuation;
        bool kuangActive = kuangAction && _kuangActiveHeads.Add(kuangKey);
        // 自回复和对敌结算可分头到达。首个对敌头独立去重，不重复扣招式成本。
        bool firstKuangTarget = kuangAction && attackerEnemyUin != 0 && defender is not null
            && atk.DefenseId == attackerEnemyUin && _kuangTargetUses.Add(kuangKey);
        if (kuangActive && atk.SkillId == 3229)
        { _piJiaEmpowered[kuangKey] = attacker!.NextPiJiaUnconditional; attacker.NextPiJiaUnconditional = false; }
        bool empoweredPiJia = kuangAction && _piJiaEmpowered.GetValueOrDefault(kuangKey);
        if (kuangAction && skillRule?.Has(SkillEffectKind.KuangShiAdjacent) == true)
            adjAttackerBefore = Adjacent(atkSide!, attacker!).Select(m => (m, m.Hp)).ToList();

        int targetHpBefore = defender?.Hp ?? 0;
        bool mingzhuTookLife = false;

        // 泷景（3380）/ 灵芽（123）：
        //   本局第一次变化技能 → 对方全队灵芽；灵芽一方每次主动出招 +1 灵露（上限 3）；
        //   泷景已有灵能时，每次出招累计一次强化（满 4 次释放）。
        bool longJingTalent = attacker is not null && (BloodRules.HasAwakenedTalent(attacker, 123)
            || (attackerRival && attacker.TalentId == 0 && IsLongJing(attacker))); // 对方隐藏血脉：仍属推断
        // 收取资格看本次主动开始时：第4次强化刚清空，不能在同一招里收取下一轮灵能。
        bool collectLingNengAfterSkill = primarySkill && longJingTalent && attacker is { LingNeng: 0 };
        if (primarySkill && attacker is not null)
        {
            // 黛山专属第(5)段先清灵露，随后才到血脉转换；驱逐成功/失败都会先消费灵露。
            // 这里只覆盖技能阶段已无灵能的明确场景，不用NPC身份或免驱逐标志猜换宠是否成功。
            if (atk.SkillId == 3847 && !atk.IsMiss && !attacker.DaiShanExpelUsed && attacker.LingNeng == 0
                && attackerEnemyUin != 0 && atk.DefenseId == attackerEnemyUin && defender is { Id: > 0, LingLu: > 0 })
            {
                defender.LingLu = 0;
                attacker.DaiShanExpelUsed = true;
            }
            if (longJingTalent && IsChangeSkill?.Invoke(atk.SkillId) == true)
            {
                if (attackerMine && !MyLingYaGiven)
                {
                    MyLingYaGiven = true;
                    RivalLingYa = true;
                    attacker.LingYaGiven = true;
                }
                else if (attackerRival && !RivalLingYaGiven)
                {
                    RivalLingYaGiven = true;
                    MyLingYa = true;
                    attacker.LingYaGiven = true;
                }
            }

            if (attackerHasLingYa && attacker.LingLu < 3) attacker.LingLu++;
            if (longJingTalent && attacker.LingNeng > 0)
            {
                // 11-13用户实测：未受伤的黛山保留剩余强化次数；技能额外次数先于血脉消费，净消耗0。
                if (atk.SkillId != 3847 || damagedBeforeAction)
                    attacker.LingNengCount = Math.Min(4, attacker.LingNengCount + 1);
            }

            // 塞勒姆旋律 / 歌曲：由 BloodRules.OnRound 处理（要分天气 / 环境、按咏叹调 / 宣叙调各自的规则，
            // 旧 SalemTick 把「本攻击块 weather=0」当成天气被清除，每打一下就 +1 歌曲）。

            if (RuleBook.Is(attacker, PassiveKind.YinYang))   // 拂影游侠：阴阳制化，奇位得阳、偶位得阴
            {
                for (int i = 0; i < 4; i++)
                {
                    if (attacker.SkillIds[i] != (ushort)atk.SkillId) continue;
                    // 奇数位→阳，偶数位→阴，各上限 2 层
                    if ((i + 1) % 2 == 1) attacker.Yang = Math.Min(RuleP(attacker, "maxYang", 2), attacker.Yang + 1);
                    else attacker.Yin = Math.Min(RuleP(attacker, "maxYin", 2), attacker.Yin + 1);
                    // 阴阳平衡（且非 0）→ 消耗全部层数
                    if (attacker.Yang > 0 && attacker.Yang == attacker.Yin) { attacker.Yang = 0; attacker.Yin = 0; }
                    break;
                }
            }

        }
        if (attacker is not null) attacker.Proxy = atk.OffenseId == MyUin ? atk.MyProxy : atk.OtherProxy;

        // 鏖斗：白堕/斗气/禁锢的出手侧结算。
        if (attackerIsKuang)
        {
            var ks = attacker!;
            int maxBaiDuo = RuleP(ks, "maxBaiDuo", 5);
            bool sealReadyBeforeCast = ks.BaiDuo == maxBaiDuo;

            // 上场减伤（30+20×相邻阵亡）主动用 2 次技能后解除（只做显示）

            if (kuangActive && IsChangeSkill?.Invoke(atk.SkillId) == true)
            {
                // 171834 R25：阴谋把空PP的披甲错戈回到2PP，白堕2→1。本次只结算减层分支。
                if (ks.BaiDuo <= 1) ks.BaiDuo = Math.Min(maxBaiDuo, ks.BaiDuo + 1);
                else if (KuangShiRestoredExtraPp(ks, atk)) ks.BaiDuo--;
            }

            // 新目标：+1 白堕
            bool newKuangTarget = firstKuangTarget && ks.BaiDuoTargets.Add((defender!.Index, defender.Id));
            int beforeTarget = ks.BaiDuo;
            if (newKuangTarget)
                ks.BaiDuo = Math.Min(RuleP(ks, "maxBaiDuo", 5), ks.BaiDuo + 1);

            // 絷药援反：消耗 floor(白堕/2)
            if (kuangActive && skillRule?.Has(SkillEffectKind.KuangShiBaiDuoHalf) == true)
            {
                ks.BaiDuo -= ks.BaiDuo / 2;
                // 214309 R15、214438 R2：先扣半，再得新目标层。221840 R28 有不同读数，
                // 仅在伤后本人回复印证另一种顺序时校正，击杀奖励仍在下方单独结算。
                int afterCost = beforeTarget - beforeTarget / 2 + 1;
                if (newKuangTarget && afterCost > ks.BaiDuo && afterCost <= maxBaiDuo
                    && !atk.AttackAffects.Any(f => !f.IsPp && f.Id == atk.DefenseId && f.Index == atk.DefenseIndex
                        && f.HpVar is { HitTimes: > 0, HpV: < 0, HpLeft: 0 })
                    && KuangRecoveryMatches(atk, afterCost))
                    ks.BaiDuo = afterCost;
            }

            // 胁天怼灵：白堕满 5 → 消耗 2 层，禁锢目标 2 回合
            var sealFx = skillRule?.Effect(SkillEffectKind.KuangShiSeal);
            // 胁天仅命中后的真实主动执行；空type5是结束/同步通知，纯PP也不能消费或解除禁锢。
            // 不依赖newPrimaryRound：同轮先到PP、后到实际效果仍应只结算一次。
            if (sealFx is not null && atk.SkillType == 1 && !atk.IsMiss && defender is not null
                && atk.DefenseId == attackerEnemyUin && HasEntryImmunityAction(atk) && _kuangSealHeads.Add(HeadOf(atk)))
            {
                // 160046 R3：从4层开招，打新目标才叠到5；这次没有禁锢。
                atk.CoercionSealApplied = sealReadyBeforeCast;
                if (atk.CoercionSealApplied == true)
                {
                    ks.BaiDuo = Math.Max(0, maxBaiDuo - sealFx.Value);
                    // R14 满层开招先扣2，首次作用新目标的1层仍可保留。不能反过来补开招资格。
                    if (newKuangTarget && ks.BaiDuo < maxBaiDuo && KuangRecoveryMatches(atk, ks.BaiDuo + 1))
                        ks.BaiDuo++;
                    defender.SealTurns = sealFx.Value;
                    defender.SealStartRound = Round;
                    defender.SealSourceUin = atk.OffenseId;
                    defender.SealSourceIndex = atk.OffenseIndex;
                    defender.SealSourceSkill = atk.SkillId;
                }
                else if (defender.SealSourceUin == atk.OffenseId && defender.SealSourceIndex == atk.OffenseIndex
                    && defender.SealSourceSkill == atk.SkillId)
                    ClearSeal(defender); // 当前仍受本来源禁锢，重施但不满足5层时立即解除。
            }

            // 连云按真实回合段推进；同轮补包、纯PP和空结束头不推进，其他动作不清其独立周期。
            if (skillRule?.Has(SkillEffectKind.KuangShiLianYun) == true && observedSegment
                && ks.LianYunLastRound != Round)
            {
                bool continuing = ks.LianYunLastRound + 1 == Round && ks.LianYunUses is 1 or 2;
                if (continuing || atk.SkillType == 1)
                {
                    ks.LianYunUses = continuing ? ks.LianYunUses + 1 : 1;
                    ks.LianYunLastRound = Round;
                }
                if (ks.LianYunLastRound == Round && ks.LianYunUses == 3)
                {
                    if (_mechanicFirstActor == atk.OffenseId)
                    {
                        ks.BaiDuo = Math.Min(maxBaiDuo, ks.BaiDuo + (maxBaiDuo - ks.BaiDuo + 1) / 2);
                        ks.NextPiJiaUnconditional = true;
                    }
                    else
                        ks.DouQi = Math.Min(RuleP(ks, "maxDouQi", 100), ks.DouQi + 20);
                }
            }
        }

        if (defender is not null)
            defender.Proxy = atk.DefenseId == MyUin ? atk.MyProxy : atk.OtherProxy;

        // 只回收本轮主动威力技能的目标；其他技能带出的威光续段不触发主动血脉。
        // 威光首轮新挂的魔障必须留到之后的主动技能，同轮伤害和补帧不能立刻吞掉。
        if (atk.SkillType is CombatSession.SkillTypeSkill or 5 && atk.SkillId != 0 && !atk.IsMiss
            && RuleBook.Is(attacker, PassiveKind.WuSheng) && attackerEnemyUin != 0
            && _wuShengRoundActions.TryGetValue(atk.OffenseId, out var markAction)
            && markAction.Attack.SkillType == CombatSession.SkillTypeSkill && markAction.Attack.OffenseIndex == atk.OffenseIndex
            && markAction.Attack.SkillId == atk.SkillId
            && IsPowerSkill?.Invoke(atk.SkillId) == true
            && (atk.SkillType == CombatSession.SkillTypeSkill && atk.IsHurt
                || atk.AttackAffects.Any(af => af.Id == atk.DefenseId && af.Index == atk.DefenseIndex
                    && !af.IsPp && af.HpVar.HpV < 0)))
        {
            var markTarget = atk.DefenseId == attackerEnemyUin ? defender : null;
            if (atk.OffenseId == atk.DefenseId && atk.OffenseIndex == atk.DefenseIndex
                && IsReflectedWuShengAttack(atk, attacker!, attackerEnemyUin, attackerMine ? rivalOnField : mineOnField))
                markTarget = Find(attackerMine ? RivalSpirits : MySpirits, atk.OffenseIndex);

            if (markTarget is { WuShengMarked: true } && markTarget.WuShengGlowRound != Round
                && (markTarget.Index != atk.OffenseIndex || !_wuShengSurvivals.TryGetValue((atk.OffenseId, atk.OffenseIndex), out var survival)
                    || survival != (Round, atk.SkillId)))
            {
                markTarget.WuShengMarked = false;
                markTarget.WuShengSurvivalSourceIndex = 0;
                markTarget.WuShengGlowRound = 0;
            }
        }

        bool featherConsumed = false;
        foreach (var af in atk.AttackAffects)
        {
            var side = SideOf(af.Id);
            if (side is null) continue;
            var spirit = Find(side, af.Index);
            if (spirit is null) continue;

            // 一个精灵在同一回合会有多条 affect：PP 记录（isPP=1, hitTimes=0, hpLeft=0）
            // 与 HP 记录（hitTimes>0, hpLeft=真实血量）分开。旧代码无条件写 Hp，
            // 被 PP 记录的 0 覆盖 → 自动出招误判"血量 0"而整局灌药（live_out/live_20261025_223002.log）。
            // 对面宠"偶尔慢半拍才显示阵亡"——斩杀 / 固伤 / 秒杀这类不算"命中"的扣血，
            // 记录里 hitTimes=0 但 hpV≠0（血量确实变了），以前被当成 PP 记录跳过，要等下一回合的全队血量才落地。
            // PP 记录是 isPP=1 且 hpV=0，不会被这条误收。
            if (af.HasHpReceipt())
            {
                int before = spirit.Hp;
                // 阵亡去重（智能保护，默认关）：同一回合同一只已经 0 血后，后面的伤害记录不再写血。
                // 重复的 0 血记录本来就不会重复触发（下面都按 before>0 判断），这条主要防
                // 「陈旧的非 0 记录把已经阵亡的宠写活」，也把重复记录彻底挡在状态机外。
                // 只作用于伤害/0血记录；正回血（HpV>0）必须落地——170822 天梯 R38 武圣：
                // 同一攻击块先 hp0(-277) 再 hp132(+132)，服务端最终 132/656 存活；
                // 旧条件只看 HitTimes>0 把这条回血也挡掉，卡片就会一直显示阵亡。
                if (DedupDeath && before == 0 && af.HpVar.HitTimes > 0 && af.HpVar.HpV <= 0) { /* skip */ }
                else
                {
                if (BloodRules.HasAwakenedTalent(spirit, RuinTalent))
                {
                    int active = af.Id == MyUin ? mineOnField : rivalOnField;
                    ObserveRuinSplash(atk, af.Id, spirit, active, before, af.HpVar.HpLeft);
                    // 召唤草灵的固伤段有实际 HP 记录，技能头 IsHurt 仍为 false。
                    if (updateMarks && ReferenceEquals(spirit, defender) && atk.OffenseId != atk.DefenseId && !af.IsPp)
                        ObserveRuinLimit(spirit, before, af.HpVar, ref ruinHeal, ref ruinHpBeforeHeal);
                }
                spirit.Hp = af.HpVar.HpLeft;
                // 154423 R6：伊西希斯 219→0→0→225。保留本招击破首命的事实，最终血量仍按复活记录走。
                if (attackerIsKuang && atk.SkillId == MingzhuDucaiSkill && !atk.IsMiss &&
                    ReferenceEquals(spirit, defender) && !af.IsPp && af.HpVar.HpV < 0 &&
                    before > 0 && spirit.Hp == 0)
                    mingzhuTookLife = true;
                _pandora.HpChanged(State, af.Id, spirit, before, spirit.Hp);
                if (spirit.Hp == 0 && before > 0)
                    HpTrace?.Invoke($"died id=0x{spirit.Id:X} idx={spirit.Index} round={Round} via=affect hit={af.HpVar.HitTimes} hpV={af.HpVar.HpV}");
                if (spirit.Hp > before) spirit.Healed = spirit.Hp - before;   // 被治疗
                // 魔能由PandoraMechanics按已知厄影状态统一处理；普通阵亡仍保留舞伴联动。
                if (spirit.Hp == 0 && before > 0)
                    DanceOnDeath(side == MySpirits, spirit);
                if (spirit.Hp == 1 && before > 1 && af.HpVar.HpV < 0 && !af.IsPp
                    && af.Index == (af.Id == MyUin ? mineOnField : rivalOnField)
                    && RuleBook.Is(spirit, PassiveKind.WuSheng))
                {
                    bool enemyHit = af.Id == attackerEnemyUin && af.Id == atk.DefenseId && af.Index == atk.DefenseIndex
                        && atk.SkillType is CombatSession.SkillTypeSkill or 5 && atk.SkillId != 0 && !atk.IsMiss;
                    bool fieldHit = af.Id == atk.OffenseId && attackerEnemyUin != 0
                        && (atk.DefenseId == attackerEnemyUin || atk.SkillType == CombatSession.SkillTypeChangeSpirit)
                        && BloodRules.HasAwakenedTalent(spirit, 108) && IsLethalFieldTick(atk, af, before);
                    // 环境名刀按双方背包的同一槽位挂魔障，允许目标在场下。
                    if ((fieldHit || enemyHit && attacker is { Id: > 0 }) && _wuShengSurvivals.TryAdd((af.Id, spirit.Index),
                            (Round, fieldHit && atk.SkillType == CombatSession.SkillTypeSkill ? atk.SkillId : 0u)))
                    {
                        var target = fieldHit ? Find(attackerMine ? RivalSpirits : MySpirits, spirit.Index) : attacker;
                        if (target is { Id: > 0, WuShengMarked: false })
                        {
                            target.WuShengMarked = true;
                            target.WuShengSurvivalSourceIndex = spirit.Index;
                            target.WuShengGlowRound = 0;
                        }
                    }
                }
                }
            }
            // hasAllHp=1：这一侧 6 只的完整血量快照（阵亡、全场伤害都靠它落地）
            if (af.HasAllHp && af.AllSpiritsHp.Count >= 6)
            {
                bool repeatedFirstCastHp = _pandora.RepeatsFirstCastTeamHp(af.Id, af.AllSpiritsHp);
                for (int i = 0; i < 6; i++)
                {
                    var mate = Find(side, i + 1);
                    if (mate is null) continue;
                    var before = mate.Hp;
                    int active = af.Id == MyUin ? mineOnField : rivalOnField;
                    if (BloodRules.HasAwakenedTalent(mate, RuinTalent))
                        ObserveRuinSplash(atk, af.Id, mate, active, before, af.AllSpiritsHp[i]);
                    mate.Hp = af.AllSpiritsHp[i];
                    _pandora.HpChanged(State, af.Id, mate, before, mate.Hp, repeatedFirstCastHp);
                    if (mate.Hp == 0 && before > 0)
                    {
                        HpTrace?.Invoke($"died id=0x{mate.Id:X} idx={mate.Index} round={Round} via=allHp");
                        DanceOnDeath(side == MySpirits, mate);
                    }
                    if (mate.Hp > before) mate.Healed = mate.Hp - before;
                }
            }

            if (af.IsPp)
            {
                var before = string.Join(",", spirit.Pps);
                for (int i = 0; i < spirit.Pps.Length && i < af.PpVar.Length; i++)
                {
                    spirit.RecordPp(i, af.PpVar[i]);
                    if (af.Index is >= 1 and <= 6)
                        _ppReportRounds[af.Id == MyUin ? 0 : 1, af.Index, i] = Round;
                }
                if (updateMarks)
                {
                    int slot = Array.IndexOf(spirit.SkillIds, FeatherSkill);
                    if (slot >= 0 && slot < af.PpVar.Length)
                    {
                        int pp = af.PpVar[slot];
                        // 选招回执会先更新 Pps，火羽的基准单独取上次结算快照。
                        // 同一块的回满、重复 PP 快照不加层，其他技能删 PP 也不算火羽消耗。
                        if (!featherConsumed && spirit.FeatherStarted && ReferenceEquals(spirit, attacker) && !spirit.Died &&
                            atk.SkillType == CombatSession.SkillTypeSkill && atk.SkillId == FeatherSkill &&
                            BloodRules.HasAwakenedTalent(spirit, PhoenixTalent) && pp < spirit.FeatherPp)
                        {
                            spirit.FireFeathers = Math.Min(5, spirit.FireFeathers + 1);
                            featherConsumed = true;
                        }
                        spirit.FeatherPp = pp;
                    }
                }
                PpTrace?.Invoke($"round={Round} id=0x{spirit.Id:X} idx={spirit.Index} " +
                                $"skills=[{string.Join(",", spirit.SkillIds.Select(x => "0x" + x.ToString("X")))}] " +
                                $"{before} -> {string.Join(",", spirit.Pps)}");
            }

            // 强化/弱化：proVars 是本次的等级增量（正=提升，负=降低），钳到 ±6
            if (af.ProVars.Pa != 0 || af.ProVars.Pd != 0 || af.ProVars.Ma != 0 || af.ProVars.Md != 0 ||
                af.ProVars.Ve != 0 || af.ProVars.Sp != 0 || af.ProVars.Dp != 0 || af.ProVars.Crit != 0)
            {
                StageTrace?.Invoke($"round={Round} id=0x{spirit.Id:X} idx={spirit.Index} " +
                    $"d=[{af.ProVars.Pa},{af.ProVars.Pd},{af.ProVars.Ma},{af.ProVars.Md},{af.ProVars.Ve},{af.ProVars.Sp},{af.ProVars.Dp},{af.ProVars.Crit}] " +
                    $"now=[{string.Join(",", spirit.Stages)}]");
            }
            if (!State.HolyLocked(af.Id))
            {
                void ApplyStage(int index, short delta) => AddStage(spirit, index,
                    stageReceipt?.ReadDelta(spirit, index, delta, noticeFirst) ?? delta);
                ApplyStage(0, af.ProVars.Pa);
                ApplyStage(1, af.ProVars.Pd);
                ApplyStage(2, af.ProVars.Ma);
                ApplyStage(3, af.ProVars.Md);
                // 原版 SCombatResultState：ve=速度，sp=命中，dp=回避。
                if (!skipRepeatedCasterSpeed || af.Id != atk.OffenseId || af.Index != atk.OffenseIndex)
                    ApplyStage(4, af.ProVars.Ve);
                ApplyStage(5, af.ProVars.Sp);
                ApplyStage(6, af.ProVars.Dp);
                if (!(IsHolyFieldLock(atk) && af.ProVars.Crit == 2)) ApplyStage(7, af.ProVars.Crit);
            }
            // 圣光全场锁后被阻止的强化/弱化不模拟；回合尾绝对等级仍以服务端为准。

            foreach (var b in af.BuffVars)
            {
                if (b.BuffType == 1) spirit.Buffs.Add(b);                            // BUFF_ADD
                else if (b.BuffType == 2) spirit.Buffs.RemoveAll(x => x.Id == b.Id);  // BUFF_REMOVE
            }
        }

        // 鏖斗：狂狮受到威力伤害 → 加斗气；相邻队友阵亡 → +2 白堕。
        if (adjBefore is not null && defender is not null && defender.Hp > 0)
        {
            defender.DouQi = Math.Min(RuleP(defender, "maxDouQi", 100),
                defender.DouQi + RuleP(defender, "douQiPerAdjacent", 10) * adjAlive);
            foreach (var (mate, hp) in adjBefore)
                if (hp > 0 && mate.Hp == 0)
                {
                    defender.BaiDuo = Math.Min(RuleP(defender, "maxBaiDuo", 5), defender.BaiDuo + 2);
                    mate.YouHun = true;   // 被鏖斗的 50 固伤打死的相邻队友 → 游魂（胁天怼灵 PP 枯竭时复活它）
                }
        }

        // 披甲错戈：相邻队友阵亡 → 每次 +2 白堕。
        if (adjAttackerBefore is not null && attacker is not null)
        {
            foreach (var (mate, hp) in adjAttackerBefore)
                if (hp > 0 && mate.Hp == 0)
                {
                    attacker.BaiDuo = Math.Min(RuleP(attacker, "maxBaiDuo", 5), attacker.BaiDuo + 2);
                    mate.YouHun = true;
                }
            // 披甲错戈：相邻 2 名队友均阵亡 → 锁定对手强化等级 3 回合（锁强；，推断）
            if ((empoweredPiJia || adjAttackerBefore.Count == 2 && adjAttackerBefore.All(x => x.Mate.Hp == 0)) &&
                defender is { Hp: > 0 } && attackerEnemyUin != 0 && atk.DefenseId == attackerEnemyUin
                && atk.DefenseIndex == (attackerMine ? rivalOnField : mineOnField) && !atk.IsMiss)
            {
                defender.StageLockTurns = 3;
                defender.StageLockStartRound = Round;
                defender.StageLockSourceUin = atk.OffenseId;
                defender.StageLockSourceIndex = atk.OffenseIndex;
                defender.StageLockUntilTargetLeaves = false;
            }
        }

        // 鏖斗：通常击杀 +2 白堕，凌阵躐敌有额外奖励。按用户实战反馈，冥主独裁击杀直接满层。
        if (attackerIsKuang && defender is not null && attackerEnemyUin != 0 &&
            atk.DefenseId == attackerEnemyUin && targetHpBefore > 0 && (defender.Hp == 0 || mingzhuTookLife))
        {
            int maxBaiDuo = RuleP(attacker!, "maxBaiDuo", 5);
            int ordinary = Math.Min(maxBaiDuo, attacker!.BaiDuo + 2);
            // 153006 R10→11 为2→4，211037 R26→27 为1→3。只有最终阵亡且回复
            // 与独立推算的+2一致才采纳。击破首命又复活、缺读数时保留满层规则。
            bool ordinaryConfirmed = defender.Hp == 0 && firstKuangTarget && ordinary is 3 or 4 && ordinary < maxBaiDuo
                && atk.SkillId == MingzhuDucaiSkill && KuangRecoveryMatches(atk, ordinary);
            attacker.BaiDuo = atk.SkillId == MingzhuDucaiSkill && !atk.IsMiss && !ordinaryConfirmed
                ? maxBaiDuo : ordinary;
            var bonusFx = skillRule?.Effect(SkillEffectKind.KuangShiBonus);
            if (bonusFx is not null)
            {
                attacker.DouQi = Math.Min(RuleP(attacker, "maxDouQi", 100), attacker.DouQi + bonusFx.Value);
                attacker.BaiDuo = Math.Min(maxBaiDuo, attacker.BaiDuo + 2);
            }
        }

        // 絷药击杀或披甲命中后有满层回复证据才校正，避免普通减半及击杀+2覆盖实值。
        if (firstKuangTarget && defender is not null
            && (atk.SkillId == 3229 || (atk.SkillId == 3225 && targetHpBefore > 0 && defender.Hp == 0)))
        {
            int cap = RuleP(attacker!, "maxBaiDuo", 5);
            if (KuangRecoveryMatches(atk, cap)) attacker!.BaiDuo = cap;
        }

        // 灵能：第 4 次强化后释放（回复精力/PP 由帧里的 hpVar/ppVar 落地，这里只清标记）；
        // 出招前已无灵能时，作用目标为敌方的技能才收取灵露；收取当次不计强化。
        if (primarySkill && attacker is not null && longJingTalent)
        {
            if (attacker.LingNengCount >= 4)
            {
                attacker.LingNeng = 0;
                attacker.LingNengCount = 0;
            }

            uint enemyUin = attackerMine ? RivalUin : attackerRival ? MyUin : 0;
            if (collectLingNengAfterSkill && enemyUin != 0 && atk.DefenseId == enemyUin && atk.DefenseIndex > 0)
            {
                var enemySide = attackerMine ? RivalSpirits : MySpirits;
                var target = Find(enemySide, atk.DefenseIndex);
                if (target is not null && target.LingLu > 0 && attacker.LingNeng == 0)
                {
                    int cleared = target.LingLu;
                    target.LingLu = 0;
                    attacker.LingNeng = Math.Clamp(4 - cleared, 0, 3);
                }
            }
        }

        // 普通攻击按头部位号；换宠块的 skillID 是目标位，offenseIndex 仍可能是离场位。
        if (mineTransferAfter) mineRetreat?.Apply(State.HolyLocked(MyUin));
        if (rivalTransferAfter) rivalRetreat?.Apply(State.HolyLocked(RivalUin));
        MyActiveIndex = SwitchTo(MySpirits, MyActiveIndex, mineOnField, false, explicitSwap && attackerMine && mineOnField == atk.SkillId);
        RivalActiveIndex = SwitchTo(RivalSpirits, RivalActiveIndex, rivalOnField, true, explicitSwap && attackerRival && rivalOnField == atk.SkillId);
        atk.ActiveAfter = (MyActiveIndex, RivalActiveIndex);
        if (atk.SkillId == PurpleDustMechanics.Skill && atk.SkillType == CombatSession.SkillTypeSkill
            && attackerEnemyUin != 0 && atk.DefenseId == attackerEnemyUin && attacker is { Id: > 0 }
            && atk.OffenseIndex == (attackerMine ? MyActiveIndex : RivalActiveIndex))
            _purpleDust.ObserveHit(Round, attackerMine, defender, atk);

        // 先确认登场再消费：缺少0B0007时，首个主动攻击头本身也可能确认新宠入场。
        // 只扣本侧首个实际主动技能；空PP挂机、禁锢未行动、连段及同头补包都不扣。
        // IsHurt可出现在没有实际效果的空头，不能单独用它认出招；PP归零也不否定已执行的末次技能。
        if (attacker is { SealTurns: > 0 }) _entryImmunityBlocked.Add((atk.OffenseId, atk.OffenseIndex));
        if (attacker is not null && attacker.SealTurns == 0 && !knownLianYunContinuation && HasEntryImmunityAction(atk)
            && !_entryImmunityBlocked.Contains((atk.OffenseId, atk.OffenseIndex))
            && (attackerMine ? MyActiveIndex : RivalActiveIndex) == atk.OffenseIndex
            && _entryImmunityActions.TryGetValue(atk.OffenseId, out var entryAction)
            && entryAction == (atk.OffenseIndex, atk.SkillId, atk.SkillType)
            && _entryImmunityUsed.Add((atk.OffenseId, atk.OffenseIndex)))
        {
            if (attackerIsKuang && attacker.KsEntryUses > 0) attacker.KsEntryUses--;
            if (attacker.RabbitEntryUses > 0 && --attacker.RabbitEntryUses == 0)
                attacker.RabbitEntryLastUseRound = Round;
        }
        if (validSwapTarget && (attackerMine ? MyActiveIndex : RivalActiveIndex) == atk.SkillId)
        {
            _confirmedSwaps[(atk.OffenseId,atk.OffenseIndex,(int)atk.SkillId)]=Round+1;
            ApplyEntryStatuses(attackerMine ? MyActive : RivalActive, atk.UnaddressedEntryStatuses());
        }
        // 包括0B0007已先切到新宠、旧type2随后补到的情况；不能凭当前active是否改变决定归属。
        ApplyFieldStates(atk, skipOffenseSide: validSwapTarget);
        if (observeCharm) SyncCharmPresence(charmPresenceRound);
        if (atk.Weather != 0)
        {
            State.WeatherId = atk.Weather;
            State.WeatherEndRound = Round + atk.SkillBgFlag;
        }
        _appliedActionHeads.Add(HeadOf(atk));
    }

    private bool IsReflectedWuShengAttack(AttackResInfo attack, SpiritState warrior, uint opponent, int opponentSlot)
    {
        if (attack.OffenseIndex == opponentSlot || !_wuShengRoundActions.TryGetValue(opponent, out var opponentAction)
            || opponentAction.Order != 0) return false;
        var reflect = opponentAction.Attack;
        if (reflect.OffenseIndex != opponentSlot || reflect.SkillType != CombatSession.SkillTypeSkill
            || reflect.DefenseId != attack.OffenseId || reflect.DefenseIndex != attack.OffenseIndex) return false;

        // 化羽可能显示未命中，仍反弹后手攻击。其余条件反弹须结合实际改打自身的回执。
        // 114224 R78 单有混乱也会打自己，不能据此回收场下魔障。
        return reflect.SkillId == 1565 || (!reflect.IsMiss && warrior.Buffs.All(b => b.Id != 7)
            && reflect.SkillId is 1268 or 1324 or 1412 or 1445 or 1668 or 1989 or 2733);
    }

    private bool IsLethalFieldTick(AttackResInfo attack, AttackAffect affect, int hpBefore)
    {
        // 环境扣血附在行动末尾。自身消耗精力的借招及全队快照都不能证明名刀。
        if (affect.HpVar.HitTimes != 1 || affect.HpVar.HpV != 1 - hpBefore) return false;
        var lastHpChange = attack.AttackAffects.FindLast(a => a.HpVar.HpV != 0 && (!a.IsPp || a.HpVar.HitTimes > 0));
        if (!ReferenceEquals(lastHpChange, affect)) return false;
        bool nativeMove = attack.SkillType == CombatSession.SkillTypeSkill && attack.OffenseIndex == affect.Index
            && attack.SkillId is 156 or 167 or 559 or 1266 or 1433 or 1660 or 3194 or (>= 3694 and <= 3698);
        bool switchedIn = attack.SkillType == CombatSession.SkillTypeChangeSpirit && attack.SkillId == affect.Index;
        if (!nativeMove && !switchedIn) return false;

        // 本动作可以覆盖旧环境。正常扣满80/50点而恰余1血时，并未受到致命伤害。
        int weather = attack.Weather == 0 ? (State.WeatherLeft > 0 ? State.WeatherId : 0)
            : (attack.SkillBgFlag > 0 ? attack.Weather : 0);
        return weather switch { 14 => hpBefore <= 80, 19 => hpBefore <= 50, _ => false };
    }

    internal int AttackActiveIndex(AttackResInfo attack, uint uid, int fallback)
    {
        // 原版 VideoCombatProcessConverter.aChangeSpiritSegment 读取 spirits[skillID - 1]。
        // 仅接受本侧已有的1..6号宠，不能把普通技能ID或占位值解释成换宠目标。
        if (attack.OffenseId == uid && attack.IsSwapHead() && SideOf(uid) is { } side
            && Find(side, (int)attack.SkillId) is { Id: > 0 })
        {
            // A→B已被确认、随后又确认B→C后，旧A→B的异构补块不能把C拉回B。
            // OffenseIndex==SkillId是只报目标位的头，不能当成已知来源边界：
            // 女帝214437反复6→6、潘多拉214420 R16的2→2均是真实返场。
            // 真正再次从A换到B仍可执行；只拒来源明确且与当前位不相符的已见旧边界。
            if (BattleStateReceipts.StaleSwap(fallback, attack.OffenseIndex, (int)attack.SkillId,
                _confirmedSwaps.ContainsKey((uid,attack.OffenseIndex,(int)attack.SkillId))))
                return fallback;
            return (int)attack.SkillId;
        }
        // 纯PP补块沿用旧动作头，不足以推翻已经确认的在场位；真HP、状态/强化和全队HP仍按原路径确认。
        if (fallback is >= 1 and <= 6 && SideOf(uid) is { } currentSide && Find(currentSide, fallback) is { Id: > 0 }
            && attack.SkillType is 1 or 5 && IsPpOnlySupplement(attack)) return fallback;
        int named = attack.OffenseId == uid ? attack.OffenseIndex : attack.DefenseId == uid ? attack.DefenseIndex : 0;
        // 同轮已经应用的旧动作可再补真实HP/PP；这些数据仍落原宠，但不能推翻其后的明确换宠。
        // 新动作头、新自然轮、明确type2或0007返场不受此闸门影响。
        if (attack.SkillType is 1 or 5 && named > 0 && named != fallback && _appliedActionHeads.Contains(HeadOf(attack))
            && _confirmedSwaps.Any(p => p.Key.Uin == uid && p.Key.Old == named && p.Key.Next == fallback && Round <= p.Value))
            return fallback;
        return attack.OffenseId == uid && attack.OffenseIndex > 0 ? attack.OffenseIndex :
            attack.DefenseId == uid && attack.DefenseIndex > 0 ? attack.DefenseIndex : fallback;
    }

    internal static bool IsPpOnlySupplement(AttackResInfo attack) => attack.AttackAffects.Count > 0
        && attack.AttackAffects.All(a => a.IsPp && a.HpVar.HitTimes == 0 && !a.HasAllHp
            && a.BuffNum == 0 && a.BuffVars.Count == 0 && a.ImmunityNum == 0 && a.ImmunityVars.Count == 0
            && a.ProVars is { Pa: 0, Pd: 0, Ma: 0, Md: 0, Ve: 0, Sp: 0, Dp: 0, Crit: 0 });

    private void ClearRuin(SpiritState? spirit)
    {
        if (spirit is null) return;
        // 用户2026-11-13实测：真正换下先清旧气，再立即得到场下1层；换上不另外加层。
        spirit.RuinSplash = 0;
        spirit.RuinQi = !spirit.Died && BloodRules.HasAwakenedTalent(spirit, RuinTalent) ? 1 : 0;
    }

    private static void AddRuinSplash(SpiritState spirit, int layers)
    {
        // 4限制的是经波及获得的总层数；潘多拉的+2也占用2层额度。
        int gain = Math.Min(layers, Math.Min(4 - spirit.RuinSplash, 10 - spirit.RuinQi));
        if (gain <= 0) return;
        spirit.RuinSplash += gain;
        spirit.RuinQi += gain;
    }

    private static string RuinHead(AttackResInfo a) =>
        $"{a.OffenseId}/{a.OffenseIndex}/{a.DefenseId}/{a.DefenseIndex}/{a.SkillType}/{a.SkillId}";

    private void ObserveRuinHead(AttackResInfo attack)
    {
        if (Round != _ruinObservedRound)
        {
            _ruinObservedRound = Round;
            _ruinPrimaryHeads.Clear();
            _ruinHpSeen.Clear();
        }
        if ((attack.OffenseId == MyUin || attack.OffenseId == RivalUin)
            && attack.SkillType is >= 1 and <= 4
            && (attack.SkillType != 1 || attack.IsMiss || attack.AttackAffects.Any(af =>
                af.HasHpReceipt() || af.HasAllHp
                || af.BuffVars.Count > 0 || af.ImmunityVars.Count > 0
                || af.ProVars is not {Pa:0,Pd:0,Ma:0,Md:0,Ve:0,Sp:0,Dp:0,Crit:0})))
            _ruinPrimaryHeads.TryAdd(attack.OffenseId, RuinHead(attack));
    }

    private bool RuinPandora(SpiritState? sp, uint owner) => sp is { Id: 3407, Hp: > 0 }
        && (BloodRules.HasAwakenedTalent(sp, 127) || owner == RivalUin && sp.TalentId == 0);

    private void ObserveRuinSplash(AttackResInfo attack, uint owner, SpiritState spirit, int active,
        int before, ushort after)
    {
        // 同一动作的单体HP与AllHP同步、重复帧、同轮补帧只接受一次相同绝对读数。
        // 先记未变化的同步读数，重复包不能把动作开始快照误当成新的掉血/抬血。
        string head = RuinHead(attack);
        if (!_ruinHpSeen.Add((head, owner, spirit.Index, after)) || spirit.Index == active || before <= 0
            || before == after || attack.SkillType is not (1 or 5) || attack.IsMiss) return;
        var team = SideOf(owner);
        var pandora = team is null ? null : Find(team, active);
        bool ownPandora = RuinPandora(pandora, owner);
        bool adjacent = ownPandora && Math.Abs(spirit.Index - active) == 1;
        bool sameSide = owner == attack.OffenseId;
        if (after < before)
        {
            // 本机141838 R26、双凤pp异常 R12：3912同动作可出现两次40点相邻消耗。
            // 3911首段与主动威力的血脉消耗均须有实际不致死HP下降；续段本身不凭技能名加层。
            bool selfCost = sameSide && adjacent && after > 0 && before - after <= 40
                && attack.OffenseIndex == active && attack.SkillType == 1
                && _ruinPrimaryHeads.GetValueOrDefault(owner) == head
                && (attack.SkillId == 3911 || IsPowerSkill?.Invoke(attack.SkillId) == true);
            // 被敌方威力直伤时的相邻分摊在敌方动作AllHP中结算；必须同时看见潘多拉直伤。
            bool transferred = !sameSide && adjacent && after > 0 && attack.DefenseId == owner
                && attack.DefenseIndex == active && attack.IsHurt && IsPowerSkill?.Invoke(attack.SkillId) == true
                && attack.AttackAffects.Any(a => a.Id == owner && a.Index == active
                    && (a.HasHpReceipt()) && a.HpVar.HpV < 0);
            if (selfCost || transferred) AddRuinSplash(spirit, 2);
            else if (!sameSide) AddRuinSplash(spirit, 1);
        }
        else if (!sameSide && ownPandora && (HasEnemyBenchDamage?.Invoke(attack.SkillId) == true
            // 三项均已核完整宝典并在本机回放看见敌方波及转抬血，不泛化为任意回血。
            || attack.SkillId is 2713 or 2857 or 3674))
            AddRuinSplash(spirit, 1);
    }

    private void ObserveRuinLimit(SpiritState spirit, int hpBefore, HpVar hp,
        ref int pendingHeal, ref int hpBeforeHeal)
    {
        if (spirit.RuinSpentRound == Round || spirit.RuinQi <= 0) return;
        if (hp.HpV > 0)
        {
            pendingHeal = hp.HpV <= 8 ? hp.HpV : 0;
            hpBeforeHeal = hpBefore;
        }
        else if (hp.HpV < 0)
        {
            // 实战：限伤回血段先于受击，封顶值按回血前的精力算。
            int cap = Math.Max(110, (pendingHeal > 0 ? hpBeforeHeal : hpBefore) / 4);
            if (hp.HitTimes == 1 && hp.HpLeft < hpBefore && -hp.HpV == cap
                && (pendingHeal > 0 || spirit.RuinQi <= 2))
            {
                spirit.RuinQi = pendingHeal;
                spirit.RuinSpentRound = Round;
            }
            pendingHeal = 0;
        }
    }

    private void ApplyPhoenixSkill(SpiritState? caster, SpiritState? target, uint skill)
    {
        if (caster is null || !BloodRules.HasAwakenedTalent(caster, PhoenixTalent)) return;
        if (skill == FeatherSkill)
        {
            caster.FeatherStarted = true;
        }
        else if (skill == TransferFeathers && target is not null)
        {
            target.HeavenFire = Math.Min(5, target.HeavenFire + caster.FireFeathers);
            caster.FireFeathers = 0;
        }
        else if (skill == ClearHeavenFire && target is not null)
            target.HeavenFire = 0;
    }

    private void SettlePetMarks(List<SpiritState> side, int active, int roundStarter)
    {
        foreach (var spirit in side)
        {
            if (spirit.Died) continue;
            // 换下的1层已在真实离场边界结算；完整场下回合每轮另加1，换上不加。
            if (spirit.Index != active && spirit.Index != roundStarter && BloodRules.HasAwakenedTalent(spirit, RuinTalent))
                spirit.RuinQi = Math.Min(10, spirit.RuinQi + 1);
        }
    }

    /// <summary>
    /// 攻击头里的场上状态（锁定强化 / 免疫异常 / 免疫负面强化 / 额外耗 PP / 免疫驱逐 / 护盾）照抄到两边在场宠上。
    /// 游戏（VideoCombatProcessConverter）：offenseID == 我 → my* 给我方、other* 给对方；否则反过来。
    /// 合法换宠块的my*属于换前出场者，跳过它，保留新宠独立入场效果；未换的other侧仍刷新。
    /// </summary>
    private void ApplyFieldStates(AttackResInfo atk, bool skipOffenseSide = false)
    {
        bool offMine = atk.OffenseId == MyUin;
        if (!offMine && atk.OffenseId != RivalUin) return;
        var off = offMine ? Find(MySpirits, MyActiveIndex) : Find(RivalSpirits, RivalActiveIndex);
        var oth = offMine ? Find(RivalSpirits, RivalActiveIndex) : Find(MySpirits, MyActiveIndex);
        void Set(SpiritState? sp, uint uid, byte? lockMask, ushort imm, byte imDebuff, byte usePp, byte imExpel, ushort shield)
        {
            if (sp is null) return;
            // 服务端一旦确认锁强，旧的技能推断就不能在服务端解除后重新出现。
            if (State.HolyLocked(uid)) lockMask = byte.MaxValue;
            if (lockMask is byte confirmed)
            {
                if (sp.IntensifyLock != 0 || confirmed != 0) ClearStageLock(sp);
                sp.IntensifyLock = confirmed;
            }
            sp.ImmuneStatus = imm;
            sp.ImmuneDebuff = imDebuff != 0;
            sp.ExtraPp = usePp != 0;
            sp.ImmuneExpel = imExpel != 0;
            sp.FieldStatusKnown = true;
            sp.Shield = shield;
        }
        if (atk.FieldShield(true, skipOffenseSide) is ushort shieldValue)
            Set(off, atk.OffenseId, atk.MyIntensify, atk.MyImbuff, atk.MyImdebuff, atk.MyUsePp, atk.MyImexpel, shieldValue);
        Set(oth, offMine ? RivalUin : MyUin, atk.ConfirmedTargetLock, atk.OtherImbuff, atk.OtherImdebuff, atk.OtherUsePp, atk.OtherImexpel, atk.OtherProxy);
        // 原版 setDetreatByIndex 对每个攻击块（含PP尾块）读取当前回复系数，不按技能/NPC或miss猜减疗。
        // 合法type2的my*属于换前宠，不能套到换入宠。
        // 旧头即使补真实HP/强化，已离场位也不能把旧系数覆盖到新出战宠；HP/PP仍按affect原位更新。
        if (!skipOffenseSide && off is not null
            && (atk.OffenseIndex == 0 || atk.OffenseIndex == off.Index))
            off.HealingRate = atk.MyDetreat;
        uint otherUin = offMine ? RivalUin : MyUin;
        if (oth is not null && (atk.DefenseId != otherUin || atk.DefenseIndex == 0 || atk.DefenseIndex == oth.Index))
            oth.HealingRate = atk.OtherDetreat;
    }

    private void ApplyBuff(BuffAffect buff, bool updatePandora)
    {
        var side = SideOf(buff.Id);
        if (side is not null)
        {
            var spirit = Find(side, buff.Index);
            if (spirit is not null)
            {
                // 只认"真的改了精力"的那条：hitTimes=0 且 hpLeft=0 是"这段没带血"，不是"血量归零"。
                // 以前无条件写，会把活着的宠写成 0 血（玩家反馈的"没死显示死了"）。
                if (buff.HasHpReceipt())
                {
                    int before = spirit.Hp;
                    spirit.Hp = buff.HpVar.HpLeft;
                    if (updatePandora) _pandora.HpChanged(State, buff.Id, spirit, before, spirit.Hp);
                    if (spirit.Hp == 0 && before > 0)
                    {
                        HpTrace?.Invoke($"died id=0x{spirit.Id:X} idx={spirit.Index} round={Round} via=buff");
                        DanceOnDeath(side == MySpirits, spirit);
                    }
                }
                if (buff.IsRemove != 0) spirit.Buffs.RemoveAll(x => x.Id == buff.BuffId);
                else spirit.Buffs.Add(new BuffInfo(buff.BuffId, 1, 0));
            }
        }

        if (buff.Other is { } other)
        {
            var s2 = SideOf(other.Id);
            var sp2 = s2 is null ? null : Find(s2, other.Index);
            if (sp2 is not null && (other.HasHpReceipt()))
            {
                int before = sp2.Hp;
                sp2.Hp = other.HpVar.HpLeft;
                if (updatePandora) _pandora.HpChanged(State, other.Id, sp2, before, sp2.Hp);
                if (sp2.Hp == 0 && before > 0)
                {
                    DanceOnDeath(s2 == MySpirits, sp2);
                    HpTrace?.Invoke($"died id=0x{sp2.Id:X} idx={sp2.Index} round={Round} via=buff-other");
                }
            }
        }
    }

    /// <summary>位号变化 = 换宠：清斩业/灵露/灵能，并在对方武圣在场时给「换下的那只」挂魔障。</summary>
    private int SwitchTo(List<SpiritState> side, int active, int next, bool isRival, bool explicitSwap)
    {
        if (next == active || next <= 0) return active;
        var leaving = Find(side, active);
        if (leaving is not null)
        {
            leaving.ZhanYe = 0;   // 斩业之力：自身换下失效
            OnSpiritLeave(leaving);
            // 普通换宠保留能力等级。流光转瞬在真实的换宠边界单独结算。
            if ((isRival ? MyActive : RivalActive) is { Hp: > 0 } source
                && RuleBook.Is(source, PassiveKind.WuSheng)) MarkWuShengRetreat(leaving);
        }
        HighlightUin = isRival ? RivalUin : MyUin;   // 高亮换上来的那只
        HighlightIndex = next;
        var entering = Find(side, next);
        _purpleDust.SetActive(!isRival, entering, explicitSwap);
        OnSpiritEnter(entering, confirmedLeaving: explicitSwap ? leaving : null, entryFrom: leaving);
        DanceOnSwap(!isRival, leaving, entering);
        return next;
    }

    internal static BuffInfo[]? EntryBuffSnapshot(SpiritState? incoming) => incoming is { Buffs.Count: > 0 }
        ? incoming.Buffs.Where(b => b.BuffType == 1 && BuffNames.Status(b.Id).Length > 0).ToArray()
        : null;

    private sealed class RabbitStageTransfer(SpiritState leaving, SpiritState entering)
    {
        public SpiritState Leaving { get; } = leaving;
        public SpiritState Entering { get; } = entering;
        private readonly int[] _reset = leaving.Stages.Select(n => Math.Max(n, 0)).ToArray();
        private int _received, _added;

        public static RabbitStageTransfer? Start(SpiritState? leaving, SpiritState? entering) =>
            leaving is { Hp: > 0 } && BloodRules.HasAwakenedTalent(leaving, 109)
            && entering is { Id: > 0 } && !ReferenceEquals(leaving, entering)
            && leaving.Stages.Any(n => n > 0) ? new(leaving, entering) : null;

        public void Apply(bool locked)
        {
            for (int i = 0; i < _reset.Length; i++)
            {
                if (_reset[i] == 0) continue;
                Leaving.Stages[i] = Math.Min(Leaving.Stages[i], 0);
                if (locked || (_received & (1 << i)) != 0 || Entering.Stages[i] >= 6) continue;
                AddStage(Entering, i, 1);
                _added |= 1 << i;
            }
        }

        // 通知可能先把退场效果记入面板，随后同一换宠块带来正式增量。
        // 只抵扣已记过的同项增量，其余服务端增量照常应用。
        public short ReadDelta(SpiritState pet, int index, short delta, bool noticeFirst)
        {
            int bit = 1 << index;
            if (ReferenceEquals(pet, Entering) && delta > 0)
            {
                _received |= bit;
                if (noticeFirst && (_added & bit) != 0)
                {
                    _added &= ~bit;
                    return (short)(delta - 1);
                }
            }
            if (noticeFirst && ReferenceEquals(pet, Leaving) && delta < 0)
            {
                int applied = Math.Min(_reset[index], -delta);
                _reset[index] -= applied;
                return (short)(delta + applied);
            }
            return delta;
        }
    }

    private static void MarkWuShengRetreat(SpiritState target)
    {
        // 阵亡后的强制补位不是存活退场。否则武圣刚攻击回收的魔障会在0B0007被重新挂回，复活后残留。
        if (target.Hp <= 0) return;
        target.WuShengMarked = true;
        target.WuShengSurvivalSourceIndex = 0;
        target.WuShengGlowRound = 0;
    }

    private List<SpiritState>? SideOf(uint uin) => State.SideOf(uin);

    /// <summary>规则层：按物种/血脉查被动（条件在 RuleBook 的 PassiveRule 里，不在这里写死 id）。</summary>
    private static PassiveRule? RuleOf(SpiritState? sp) => RuleBook.PassiveFor(sp);

    private static int RuleP(SpiritState? sp, string key, int fallback) =>
        RuleOf(sp)?.P(key, fallback) ?? fallback;

    /// <summary>泷景/灵芽：规则库 PassiveKind.LingYa（species 3380 或 talent 123）。</summary>
    private static bool IsLongJing(SpiritState sp) => RuleBook.Is(sp, PassiveKind.LingYa);

    /// <summary>砾尊狂狮：规则库 PassiveKind.KuangShi（species 3159 变体或 talent 76）。</summary>
    private static bool IsKuangShi(SpiritState sp) => RuleBook.Is(sp, PassiveKind.KuangShi);

    /// <summary>阵容里相邻位置的两只（1-based，不环绕）。</summary>
    private static IEnumerable<SpiritState> Adjacent(List<SpiritState> side, SpiritState self)
    {
        var left = Find(side, self.Index - 1);
        var right = Find(side, self.Index + 1);
        if (left is not null) yield return left;
        if (right is not null) yield return right;
    }

    /// <summary>上场：鏖斗的上场减伤重新计 2 次技能。</summary>
    private void OnSpiritEnter(SpiritState? sp, bool changed = true, uint? entryRound = null, SpiritState? confirmedLeaving = null, SpiritState? entryFrom = null)
    {
        // 着色只在真实登场时给刚退场且存活的队友写生，旧攻击头位号不能建立写生。
        if (changed && confirmedLeaving is { Id: > 0, Hp: > 0, Died: false }
            && BloodRules.HasAwakenedTalent(sp, MorpheusColorTalent))
            sp!.MorpheusSketchIndex = confirmedLeaving.Index;

        if (changed && sp is not null)
        {
            sp.BoarForm = ForumTalentEffects.BoarOnEntry(sp);
            // 任一方真实换宠都会结束旧对位；下一次主动作用于该对手才取得新目标白堕。
            sp.BaiDuoTargets.Clear();
            var facing = MySpirits.Contains(sp) ? RivalActive : MyActive;
            facing?.BaiDuoTargets.Clear();
            if (IsKuangShi(sp)) sp.KsEntryUses = 2;
        }
        var previous = entryFrom ?? confirmedLeaving;
        if (changed && previous is not null && sp is not null
            && (BloodRules.HasAwakenedTalent(sp, 109) || RivalSpirits.Contains(sp) && sp.Id == 3317 && sp.TalentId == 0))
        {
            sp.RabbitEntryUses = previous.Died ? 2 : 1;
            sp.RabbitEntryLastUseRound = 0;
        }
    }

    /// <summary>换下：灵露/禁锢失效；泷景灵能清零；狂狮消耗一半斗气（白堕保留）。</summary>
    private void OnSpiritLeave(SpiritState sp, bool changed = true)
    {
        if (changed)
        {
            sp.IsOpeningEntry = false;
            sp.BoarForm = null;
        }
        if (changed) { sp.RabbitEntryUses = 0; sp.RabbitEntryLastUseRound = 0; sp.KsEntryUses = 0; }
        sp.LingLu = 0;
        if (changed) sp.DaiShanExpelUsed = false;
        ClearSeal(sp);
        if (changed)
        {
            uint uid = MySpirits.Contains(sp) ? MyUin : RivalUin;
            foreach (var target in MySpirits.Concat(RivalSpirits).Where(p => p.StageLockTurns > 0
                && p.StageLockSourceUin == uid && p.StageLockSourceIndex == sp.Index))
                target.StageLockUntilTargetLeaves = true;
        }
        ClearStageLock(sp);   // 被锁目标换下始终清除；来源先离场则冻结其目标的剩余寿命。
        sp.IntensifyLock = State.HolyLocked(MySpirits.Contains(sp) ? MyUin : RivalUin) ? byte.MaxValue : (byte)0;
        sp.ImmuneStatus = 0;
        sp.SummaryGuardReceipts = [];
        if (changed) sp.HealingRate = null;
        if (changed)
        {
            sp.CaptureLegacyGuard();
            foreach (var guard in sp.GuardEffects.Values.ToArray())
            {
                if (guard.SkillId == 2622 && guard.Active) guard.CountdownUnknown = true;
                if (!guard.Permanent && !(guard.CountdownUnknown && guard.SkillId is 2509 or 2104)
                    && !ControlGuard.KeepsGuardOnLeave(guard.SkillId)) guard.Clear();
            }
            sp.ProjectGuard();
        }
        sp.ImmuneDebuff = sp.ExtraPp = sp.ImmuneExpel = false;
        sp.FieldStatusKnown = false;
        sp.Shield = 0;
        sp.Buffs.RemoveAll(x => x.Id == 10);   // 诅咒：换下即解除（毒王实战确认）
        if (IsLongJing(sp))
        {
            sp.LingNeng = 0;
            sp.LingNengCount = 0;
        }
        if (IsKuangShi(sp))
        {
            sp.DouQi -= sp.DouQi / 2;
            sp.LianYunUses = 0;
            sp.LianYunLastRound = 0;
            sp.NextPiJiaUnconditional = false;
        }
    }

    /// <summary>禁锢回合递减：触发当回合不扣，之后每回合 -1。</summary>
    private void TickSeals(uint round)
    {
        foreach (var sp in MySpirits.Concat(RivalSpirits))
            if (!sp.SealManagedByRules && sp.SealTurns > 0 && round > sp.SealStartRound)
                sp.SealTurns--;
        foreach (var sp in MySpirits.Concat(RivalSpirits)) if (sp.SealTurns == 0) ClearSeal(sp);
        foreach (var sp in MySpirits.Concat(RivalSpirits))
        {
            if (sp.StageLockTurns > 0 && !sp.StageLockUntilTargetLeaves && round > sp.StageLockStartRound) sp.StageLockTurns--;
            if (sp.StageLockTurns == 0) ClearStageLock(sp);
        }
    }

    private static void ClearStageLock(SpiritState sp)
    {
        sp.StageLockTurns = 0; sp.StageLockStartRound = sp.StageLockSourceUin = 0;
        sp.StageLockSourceIndex = 0; sp.StageLockUntilTargetLeaves = false;
    }

    public SkillCastEvent WithLianYunReadout(SkillCastEvent cast)
    {
        if (cast.SkillId != 3226) return cast;
        var sp = SideOf(cast.CasterUin) is {} side ? Find(side, cast.CasterIndex) : null;
        if (sp is not null && sp.LianYunLastRound == cast.Round && sp.LianYunUses > 0)
            return cast with { ImplicitPhase = sp.LianYunUses, ImplicitContinuation = sp.LianYunUses > 1 || cast.SkillType == 5 };
        return cast.SkillType == 5 && !cast.HasAffects && !cast.IsMiss ? cast with { IsImplicitExpiry = true } : cast;
    }

    public SkillCastEvent WithHolyReadout(SkillCastEvent cast)
    {
        var key = new ActionHead(cast.CasterUin,cast.CasterIndex,1,HolyBlessingSkill,0,0);
        return cast.HolyFieldLock && _holyReadouts.TryGetValue(key,out var info) ? cast with { HolyLock=info } : cast;
    }

    internal static void ClearSeal(SpiritState sp)
    {
        sp.SealTurns = 0; sp.SealStartRound = 0; sp.SealManagedByRules = false;
        sp.SealSourceUin = sp.SealSourceSkill = 0; sp.SealSourceIndex = 0;
    }

    /// <summary>换宠判边：ReplaceSpirit.id == 我方 uin（CombatPlugin.as:331），与该包的 type 无关。</summary>
    public bool IsMine(uint uin) => uin == MyUin;

    /// <summary>
    /// 0x0B0007 落地。原版只有 <c>id == myInfo.id</c> 分支才把 canCombat 写进 BAR_CAN_COMBAT
    /// （CombatPlugin.as:331-343）；对手包的 canCombat 恒 0，照抄会把整条指令栏关掉（setHandlerEnabled(false)）。
    /// </summary>
    public void ApplyReplaceSpirit(ReplaceSpirit cs)
    {
        if((cs.Id==MyUin||cs.Id==RivalUin)&&cs.OldIndex!=cs.NewIndex&&SideOf(cs.Id)is{} knownSide&&Find(knownSide,cs.NewIndex)is{Id:>0})
            _confirmedSwaps[(cs.Id,cs.OldIndex,cs.NewIndex)]=Round+1;
        if (SideOf(cs.Id) is { } team && (IsMine(cs.Id) ? MyActiveIndex : RivalActiveIndex) == cs.OldIndex
            && RabbitStageTransfer.Start(Find(team, cs.OldIndex), Find(team, cs.NewIndex)) is { } transfer)
        {
            transfer.Apply(State.HolyLocked(cs.Id));
            _rabbitRetreatNotices[cs.Id] = (Round + 1, transfer);
        }
        RivalTurnDisplay.Replaced(State, cs);
        LastSpiritChange = cs;
        if (IsMine(cs.Id))
        {
            bool changed = cs.NewIndex != MyActiveIndex;
            _pandora.Switched(State, MyUin, MyActiveIndex, cs.NewIndex, explicitChange: true);
            var leaving = Find(MySpirits, MyActiveIndex);
            if (cs.NewIndex != MyActiveIndex) ClearRuin(leaving);
            var rivalActive = Find(RivalSpirits, RivalActiveIndex);
            if (leaving is not null)
            {
                leaving.ZhanYe = 0;
                OnSpiritLeave(leaving, changed);
            }
            // 对面武圣在场 → 我方换下的那只陷入魔障
            if (changed && leaving is not null && rivalActive is { Hp: > 0 }
                && RuleBook.Is(rivalActive, PassiveKind.WuSheng))
                MarkWuShengRetreat(leaving);
            MyActiveIndex = cs.NewIndex;
            _purpleDust.SetActive(true, MyActive, confirmedSwitch: true);
            OnSpiritEnter(Find(MySpirits, MyActiveIndex), changed, Round + 1, leaving);
            DanceOnSwap(true, leaving, Find(MySpirits, MyActiveIndex));
            CanCombat = cs.CanCombat;
            Bar = CombatBar.From(cs.CanCombat);
        }
        else
        {
            bool changed = cs.NewIndex != RivalActiveIndex;
            if (cs.Id == RivalUin) _pandora.Switched(State, RivalUin, RivalActiveIndex, cs.NewIndex, explicitChange: true);
            var leaving = Find(RivalSpirits, RivalActiveIndex);
            if (cs.NewIndex != RivalActiveIndex) ClearRuin(leaving);
            var myActive = Find(MySpirits, MyActiveIndex);
            if (leaving is not null)
            {
                leaving.ZhanYe = 0;
                OnSpiritLeave(leaving, changed);
            }
            // 我方武圣在场 → 对面换下的那只陷入魔障
            if (changed && cs.Id == RivalUin && leaving is not null && myActive is { Hp: > 0 }
                && RuleBook.Is(myActive, PassiveKind.WuSheng))
                MarkWuShengRetreat(leaving);
            RivalActiveIndex = cs.NewIndex;
            if (cs.Id == RivalUin) _purpleDust.SetActive(false, RivalActive, confirmedSwitch: true);
            OnSpiritEnter(Find(RivalSpirits, RivalActiveIndex), changed, Round + 1, cs.Id == RivalUin ? leaving : null);
            DanceOnSwap(false, leaving, Find(RivalSpirits, RivalActiveIndex));
        }
        // 换宠通知独立给出新上场宠携带的异常，可能早于第一帧回合结算。
        if (SideOf(cs.Id) is { } side) ApplyEntryStatuses(Find(side, cs.NewIndex), cs.BuffVars);
        SyncCharmPresence(Round + 1);
    }

    private static void ApplyEntryStatuses(SpiritState? incoming, IEnumerable<BuffInfo> statuses)
    {
        if (incoming is not { Id: > 0 }) return;
        foreach (var buff in statuses)
            if (buff.BuffType == 1 && BuffNames.Status(buff.Id).Length > 0
                && !incoming.Buffs.Any(previous => previous.Id == buff.Id))
                incoming.Buffs.Add(buff);
    }

    // ---------------- 希柯莉：舞伴（按官方妙舞凝睇 / 共舞说明） ----------------

    // 希柯莉已知可学技能中作用于敌方的技能。3616虽有免异效果，仍对敌追加固伤；
    // 3615妙舞凝睇、394冥想、1632玉殒作用自身，不按包头中的对手或变化/防控分类猜目标。
    private static bool DanceTargetsEnemy(uint skill) => skill is
        405 or 420 or 429 or 1834 or 2295 or 3616 or 3617 or 3618 or 3619;

    /// <summary>新舞伴只接替同一阵营的旧舞伴。</summary>
    private void SetPartner(bool mineDancer, int index, bool ownSide)
    {
        if (mineDancer) State.MyDancePartners = State.MyDancePartners.Bind(index, ownSide);
        else State.RivalDancePartners = State.RivalDancePartners.Bind(index, ownSide);
        HpTrace?.Invoke($"dance: {(mineDancer ? "my" : "rival")} partner -> idx={index} ownSide={ownSide} round={Round}");
    }

    /// <summary>妙舞凝睇当前 PP（-1 = 不带 / 不知道）：1 = 裁虹之姿，2 = 烬羽之姿。</summary>
    private static int DancePp(SpiritState sp)
    {
        int slot = Array.IndexOf(sp.SkillIds, (ushort)RuleP(sp, "danceSkill", 3615));
        return slot >= 0 && slot < sp.Pps.Length ? sp.Pps[slot] : -1;
    }

    /// <summary>
    /// 被动 (4)：希柯莉退场（阵亡退场不触发）→ 换上的我方队友成为舞伴。
    /// 共舞 (2)：裁虹之姿下退场 → 舞伴 100 护盾；烬羽之姿下退场 → 舞伴首次伤害 +20 威力（对方希柯莉血脉看不到，按共舞推算）。
    /// </summary>
    private void DanceOnSwap(bool mineSide, SpiritState? leaving, SpiritState? entering)
    {
        if (leaving is null || ReferenceEquals(leaving, entering)) return;
        (mineSide ? State.RivalDanceHits : State.MyDanceHits).Remove(leaving.Index);
        if (!RuleBook.Is(leaving, PassiveKind.Dance)) return;
        (mineSide ? State.MyDanceHits : State.RivalDanceHits).Clear();
        if (entering is null || leaving.Hp == 0) return;
        SetPartner(mineSide, entering.Index, ownSide: true);
        if (leaving.TalentId is 0 or 102)   // 102 = 共舞（TalentCatalog）；0 = 对方血脉未知
        {
            int pp = DancePp(leaving);
            entering.DanceGift = pp == 1 ? 1 : pp == 2 ? 2 : 0;
        }
    }

    /// <summary>相关宠物阵亡后不再视为舞伴：舞伴阵亡 / 希柯莉自己阵亡都清。</summary>
    private void DanceOnDeath(bool mineSide, SpiritState dead)
    {
        (mineSide ? State.RivalDanceHits : State.MyDanceHits).Remove(dead.Index);
        State.MyDancePartners = State.MyDancePartners.OnDeath(dead.Index, ally: mineSide);
        State.RivalDancePartners = State.RivalDancePartners.OnDeath(dead.Index, ally: !mineSide);
        if (RuleBook.Is(dead, PassiveKind.Dance))
        {
            if (mineSide) { State.MyDancePartners = default; State.MyDanceHits.Clear(); }
            else { State.RivalDancePartners = default; State.RivalDanceHits.Clear(); }
        }
        dead.DanceGift = 0;
    }


    /// <summary>技能描述里是否写明"防控/免疫控制"之类；返回持续回合（默认 3）。</summary>
    public static int GuardTurnsOf(string? desc)
    {
        if (string.IsNullOrEmpty(desc)) return 0;
        string[] keys = { "免疫控制", "防控", "不会被控制", "免疫异常" };
        bool hit = false;
        foreach (var k in keys) if (desc.Contains(k, StringComparison.Ordinal)) { hit = true; break; }
        if (!hit) return 0;
        // “暂时免疫异常/负面”没有写回合数：属于瞬时/待服务端 buff，不能按默认 3 回合硬算。
        if (desc.Contains("暂时免疫", StringComparison.Ordinal) &&
            !System.Text.RegularExpressions.Regex.IsMatch(desc, @"[0-9一二三四五六七八九]\s*回合")) return 0;
        // 条件触发的（若/如果/则/几率/当…时）不算：必须等真有 buff 才认
        string[] conditional = { "若", "如果", "则", "几率", "时，", "时," };
        foreach (var c in conditional) if (desc.Contains(c, StringComparison.Ordinal)) return 0;
        var m = System.Text.RegularExpressions.Regex.Match(desc, @"(\d+)\s*回合");
        return m.Success && int.TryParse(m.Groups[1].Value, out var n) && n is > 0 and <= 9 ? n : 3;
    }

    public IEnumerable<SpiritState> AliveMine => MySpirits.Where(s => !s.Died);
    public bool HasAlive => MySpirits.Any(s => !s.Died);
}
