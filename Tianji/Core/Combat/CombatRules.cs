namespace Tianji.Core.Combat;

/// <summary>
/// 规则层（第一步的收敛点）：把原来散在 BattleWatcher 里的推断搬到这里。
/// 这些推断的"条目不透明"是下一步要换成技能库的（条件/目标/效果/持续/来源），
/// 现在只做搬家 + 挂来源标记，不改任何数值与文本。
///
/// 分工：
///   - 采集层 <see cref="CombatEventCollector"/>：帧 → 事件，只翻译；
///   - 状态层 <see cref="BattleState"/> / <see cref="SpiritState"/>：唯一真相；
///   - 本层：事件/回合结果 → 状态变化（含 inferred 推断）；
///   - 展示层 <see cref="BattleBroadcast"/>：只读状态出文本。
/// </summary>
public sealed class CombatRules
{
    private const uint GangQiYunSkill = 3268; // 气蕴沧溟是罡气规则里可计入的变化技能。
    private const uint GangQiGuardSource = 0x80010000u | 79u;
    private readonly CombatModel _m;

    public CombatRules(CombatModel model)
    {
        _m = model;
        Blood = new BloodRules(model);
        Orpheus = new OrpheusMechanics(model);
        WuSheng = new WuShengMechanics(model);
        Buds = new BudMechanics(model);
        FlatHealing = new FlatHealingMechanics(model, Buds);
        HealingBlock = new HealingBlockMechanics(model);
        PercentageHealing = new PercentageHealingMechanics(model);
        HealingRateWindow = new HealingRateWindowMechanics(model);
        SoulChain = new SoulChainMechanics(model);
        ImmortalSeals = new ImmortalSealMechanics(model);
        Seals = new SealMechanics(model);
        PermanentTargets = new PermanentTargetMarkMechanics(model);
        Reversal = new XuanwuReversalMarks(model);
        XiaoyuOutfits = new XiaoyuOutfitMarks(model);
        BraveSeeds = new BraveSeedMarks(model);
        Forum = new ForumMarks(model);
        Blindness = new SkillBlindMechanics(model);
        FlatHealing.RemainingSegments = Blindness.RemainingImplicitSegments;
        Photography = new PhotographyMechanics(model);
        Computation = new DataComputationMechanics(model);
        Crane = new CraneResonanceMechanics(model);
        Petals = new FairytalePetals(model);
        Veils = new VeilBloodlineMarks(model);
        RedJade = new RedJadeEnergy(model);
        Jinyao = new JinyaoSleepMarks(model);
        Youling = new YoulingMechanics(model);
        Garuru = new GaruruMissileMechanics(model);
        Diana = new DianaMoonEclipseMechanics(model);
        Sea = new SeaMomentumMechanics(model);
        TwinIce = new TwinIceMechanics(model);
        YakRage = new YakRageMechanics(model, Buds);
        Morpheus = new MorpheusMechanics(model);
        DragonSoul = new DragonSoulMechanics(model);
        GuardFormula = new GuardFormulaObserver(model);
        TimedTargets = new TimedTargetMechanics(model, GuardFormula);
        A101Guard = new A101GuardMechanics(model);
        DessertGuard = new DessertGuardMechanics(model);
        CrownGuard = new CrownGuardMechanics(model);
        DawnGuard = new DawnGuardMechanics(model);
        GuardLifecycle = new GuardLifecycleMechanics(model) { ConfirmedPrimary = GuardFormula.IsConfirmedPrimary,
            ConfirmedPrimaryAttempt=GuardFormula.IsConfirmedPrimaryAttempt, FirstActor = GuardFormula.IsFirstActor };
        TimeRewind = new TimeRewindMechanics(model);
        ShadowRewind = new ShadowRewindMechanics(model);
        SandGold = new SandGoldMechanics(model);
        ThunderAngel = new ThunderAngelMechanics(model);
        Refraction = new RefractionMechanics(model);
        MoonFlux = new MoonFluxMechanics(model);
        FieldResources = new FieldResourceMechanics(model);
        Panlong = new PanlongMechanics(model);
        ExplicitContinuations = new ExplicitContinuationMechanics(model);
        Continuations = new ContinuationMechanics(model);
        FlightDance = new FlightDanceMechanics(model, Continuations);
        MirrorPhoenix = new MirrorPhoenixMechanics(model, Continuations);
        Satiety = new SatietyMechanics(model);
        SpiritLure = new SpiritLureMechanics(model);
        PandoraTorrent = new PandoraTorrentMechanics(model, Continuations);
        NightKing = new NightKingMechanics(model);
        Lies = new LieMarkMechanics(model);
    }

    /// <summary>血脉标记推断：噬元械龙 / 属性方程 / 充能机甲 / 鬻财。</summary>
    public BloodRules Blood { get; }
    public OrpheusMechanics Orpheus { get; }
    public WuShengMechanics WuSheng { get; }
    public BudMechanics Buds { get; }
    public FlatHealingMechanics FlatHealing { get; }
    public HealingBlockMechanics HealingBlock { get; }
    public TimedTargetMechanics TimedTargets { get; }
    public PercentageHealingMechanics PercentageHealing { get; }
    public HealingRateWindowMechanics HealingRateWindow { get; }
    public SoulChainMechanics SoulChain { get; }
    public ImmortalSealMechanics ImmortalSeals { get; }
    internal SealMechanics Seals { get; }
    public PermanentTargetMarkMechanics PermanentTargets { get; }
    internal XuanwuReversalMarks Reversal { get; }
    internal XiaoyuOutfitMarks XiaoyuOutfits { get; }
    internal BraveSeedMarks BraveSeeds { get; }
    internal ForumMarks Forum { get; }
    public SkillBlindMechanics Blindness { get; }
    public PhotographyMechanics Photography { get; }
    public DataComputationMechanics Computation { get; }
    internal TigerPowerMechanics TigerPower { get; } = new();
    public CraneResonanceMechanics Crane { get; }
    internal FairytalePetals Petals { get; }
    internal VeilBloodlineMarks Veils { get; }
    internal RedJadeEnergy RedJade { get; }
    internal JinyaoSleepMarks Jinyao { get; }
    public YoulingMechanics Youling { get; }
    public GaruruMissileMechanics Garuru { get; }
    public DianaMoonEclipseMechanics Diana { get; }
    public SeaMomentumMechanics Sea { get; }
    public TwinIceMechanics TwinIce { get; }
    public YakRageMechanics YakRage { get; }
    public MorpheusMechanics Morpheus { get; }
    public DragonSoulMechanics DragonSoul { get; }
    public GuardFormulaObserver GuardFormula { get; }
    public A101GuardMechanics A101Guard { get; }
    public DessertGuardMechanics DessertGuard { get; }
    public CrownGuardMechanics CrownGuard { get; }
    public DawnGuardMechanics DawnGuard { get; }
    public GuardLifecycleMechanics GuardLifecycle { get; }
    public TimeRewindMechanics TimeRewind { get; }
    public ShadowRewindMechanics ShadowRewind { get; }
    public SandGoldMechanics SandGold { get; }
    public ThunderAngelMechanics ThunderAngel { get; }
    public RefractionMechanics Refraction { get; }
    public MoonFluxMechanics MoonFlux { get; }
    public FieldResourceMechanics FieldResources { get; }
    public PanlongMechanics Panlong { get; }
    public ExplicitContinuationMechanics ExplicitContinuations { get; }
    public ContinuationMechanics Continuations { get; }
    // Offline observers receive the merged result that actually advanced the model.
    internal Action<FightResult>? SettlementObserver { get; set; }
    public FlightDanceMechanics FlightDance { get; }
    public MirrorPhoenixMechanics MirrorPhoenix { get; }
    public SatietyMechanics Satiety { get; }
    public SpiritLureMechanics SpiritLure { get; }
    public PandoraTorrentMechanics PandoraTorrent { get; }
    public NightKingMechanics NightKing { get; }
    public LieMarkMechanics Lies { get; }
    public RoundDelayMonitor Delay { get; } = new();

    // ---- 推断态（不在 wire 里，按宠物记）----

    private readonly Dictionary<(bool Mine, int Index), int> _gangA = new();
    private readonly Dictionary<(bool Mine, int Index), int> _gangB = new();
    private readonly Dictionary<(bool Mine, int Index), int> _gangCap = new();
    private readonly HashSet<(bool Mine, int Owner, int Target)> _gangOddCasts = new();
    private readonly HashSet<uint> _gangActors = new();
    private readonly HashSet<(bool Mine, int Index)> _gangGuardThisRound = new();
    private readonly HashSet<(bool Mine, int Index)> _gangMoonRevived = new();
    private uint? _gangRound;
    private readonly Dictionary<AttackResInfo, int> _qiYunLengths = new();
    private bool _gangHistoryComplete;

    private readonly Dictionary<(bool Mine, int Index), int> _layers = new();
    private readonly HashSet<(uint Owner, byte From, byte Target, uint Skill)> _layerUses = new();
    private uint _layerRound;
    private readonly HashSet<uint> _guardActors = new();
    private readonly Dictionary<(uint Owner, byte Index, uint Skill), int> _guardFormulaApplied = new();
    private readonly HashSet<(uint Owner,byte Index,uint Skill)> _guardCreatedThisRound = new();
    private readonly HashSet<uint> _guardInterruptedOwners = new();
    private readonly HashSet<(uint Owner, int Index)> _guardMissedSpirits = new();
    private readonly List<ContinuationEffectNotice> _guardSettlementNotices = new();
    private uint? _lastGuardRound;
    private readonly List<byte[]> _settledFrames = new();
    private uint? _settledFrameRound;

    // 只去重同回合已成功处理的完整包体，不把内容不同的补充结算当重复帧。
    internal bool HasSettledFrame(uint round, byte[] body) =>
        _settledFrameRound == round && _settledFrames.Any(seen => seen.AsSpan().SequenceEqual(body));

    internal void RememberSettledFrame(uint round, byte[] body)
    {
        if (_settledFrameRound != round)
        {
            _settledFrames.Clear();
            _settledFrameRound = round;
        }
        _settledFrames.Add((byte[])body.Clone());
    }


    /// <summary>开战：清掉上一局的推断态。</summary>
    public void Reset()
    {
        Buds.Reset();
        FlatHealing.Reset();
        HealingBlock.Reset();
        TimedTargets.Reset();
        PercentageHealing.Reset();
        HealingRateWindow.Reset();
        SoulChain.Reset();
        ImmortalSeals.Reset();
        Seals.Reset();
        PermanentTargets.Reset();
        Reversal.Reset();
        XiaoyuOutfits.Reset();
        BraveSeeds.Reset();
        Forum.Reset();
        Blindness.Reset();
        Photography.Reset();
        Computation.Reset();
        TigerPower.Reset();
        Crane.Reset();
        Petals.Reset();
        Veils.Reset();
        RedJade.Reset();
        Jinyao.Reset();
        Youling.Reset();
        Garuru.Reset();
        Diana.Reset();
        Sea.Reset();
        TwinIce.Reset();
        YakRage.Reset();
        Morpheus.Reset();
        DragonSoul.Reset();
        GuardFormula.Reset();
        A101Guard.Reset();
        DessertGuard.Reset();
        CrownGuard.Reset();
        DawnGuard.Reset();
        GuardLifecycle.Reset();
        TimeRewind.Reset();
        ShadowRewind.Reset();
        SandGold.Reset();
        ThunderAngel.Reset();
        Refraction.Reset();
        MoonFlux.Reset();
        FieldResources.Reset();
        Panlong.Reset();
        ExplicitContinuations.Reset();
        Continuations.Reset();
        FlightDance.Reset();
        MirrorPhoenix.Reset();
        Satiety.Reset();
        SpiritLure.Reset();
        PandoraTorrent.Reset();
        NightKing.Reset();
        Lies.Reset();
        _gangA.Clear();
        _gangB.Clear();
        _gangCap.Clear();
        _gangOddCasts.Clear();
        _gangActors.Clear();
        _gangGuardThisRound.Clear();
        _gangMoonRevived.Clear();
        _gangRound = null;
        _qiYunLengths.Clear();
        _gangHistoryComplete = false;
        _layers.Clear();
        _layerUses.Clear();
        _layerRound = 0;
        _guardActors.Clear();
        _guardFormulaApplied.Clear();
        _guardCreatedThisRound.Clear();
        _guardInterruptedOwners.Clear();
        _guardMissedSpirits.Clear();
        _guardSettlementNotices.Clear();
        _lastGuardRound = null;
        _settledFrames.Clear();
        _settledFrameRound = null;
        foreach (var sp in _m.MySpirits.Concat(_m.RivalSpirits))
        { sp.GuardEffects.Clear(); sp.Guard.Clear(); sp.TalentDisplayMarks.Remove("a101/guard-timing"); sp.TalentDisplayMarks.Remove("guard/permanent"); }
        Blood.Reset();
        Orpheus.Reset();
        WuSheng.Reset();
    }

    public BudState BudOf(bool mine, int index) =>
        Buds.Of(mine, index);

    public int LayerOf(bool mine, int index) =>
        _layers.TryGetValue((mine, index), out var n) ? n : 0;

    public string GangQiLabel(bool mine, int index) =>
        _gangB.TryGetValue((mine, index), out var b) && b > 0
            ? GangQiPolicy.Label(b, _gangCap.TryGetValue((mine, index), out var c) ? c : 2)
            : "";

    /// <summary>开战帧：登记双方队伍里已觉醒罡气血脉的宠物，初始 A=6。</summary>
    public void OnBattleStart(CombatCatalog? catalog = null)
    {
        Photography.Begin();
        FlatHealing.Begin();
        HealingBlock.Begin();
        TimedTargets.Begin(catalog);
        PercentageHealing.Begin();
        HealingRateWindow.Begin();
        SoulChain.Begin();
        ImmortalSeals.Begin();
        PermanentTargets.Begin();
        Reversal.Begin();
        XiaoyuOutfits.Begin();
        BraveSeeds.Begin();
        Forum.Begin(catalog);
        Computation.Begin();
        TigerPower.Reset();
        Crane.Begin();
        Petals.Begin();
        Veils.Begin();
        RedJade.Begin();
        Jinyao.Begin();
        Youling.Begin();
        Garuru.Begin();
        Diana.Begin();
        Sea.Begin();
        TwinIce.Begin();
        YakRage.Begin();
        Morpheus.Begin();
        DragonSoul.Begin();
        DessertGuard.Begin();
        CrownGuard.Begin();
        TimeRewind.Begin();
        ShadowRewind.Begin();
        SandGold.Begin();
        ThunderAngel.Begin();
        Refraction.Begin();
        MoonFlux.Begin();
        FieldResources.Begin();
        Panlong.Begin();
        ExplicitContinuations.Begin();
        Continuations.Begin();
        FlightDance.Begin();
        MirrorPhoenix.Begin();
        Satiety.Begin();
        SpiritLure.Begin();
        PandoraTorrent.Begin();
        NightKing.Begin();
        Lies.Begin();
        Orpheus.Begin();
        WuSheng.SyncActive();
        Buds.SyncActive();
        foreach (var (mine, team) in new[] { (true, _m.MySpirits), (false, _m.RivalSpirits) })
            foreach (var sp in team)
                if (BloodRules.HasAwakenedTalent(sp, 78) || BloodRules.HasAwakenedTalent(sp, 79))
                    _gangA[(mine, sp.Index)] = GangQiPolicy.StartA;
        _gangHistoryComplete = true;
        RefreshGang(null);
        GuardLifecycle.Apply(null);
        RefreshGuardUnknownMarks();
    }

    /// <summary>换宠通知：只清离场者本次登场的出招进度，保留目标身上的罡气。</summary>
    public void OnReplace(ReplaceSpirit cs)
    {
        Photography.OnReplace(cs);
        FlatHealing.OnReplace(cs);
        HealingBlock.OnReplace(cs);
        TimedTargets.OnReplace(cs);
        PercentageHealing.OnReplace(cs);
        HealingRateWindow.OnReplace(cs);
        SoulChain.OnReplace(cs);
        ImmortalSeals.OnReplace(cs);
        Seals.OnReplace(cs);
        PermanentTargets.OnReplace(cs);
        Computation.OnReplace(cs);
        if (cs.OldIndex != cs.NewIndex) TigerPower.Leave(cs.Id, cs.OldIndex);
        Crane.OnReplace(cs);
        Petals.OnReplace(cs);
        Veils.OnReplace(cs);
        BraveSeeds.OnReplace(cs);
        Forum.OnReplace(cs);
        RedJade.OnReplace(cs);
        Jinyao.OnReplace(cs);
        Youling.OnReplace(cs);
        Garuru.OnReplace(cs);
        Diana.OnReplace(cs);
        Sea.OnReplace(cs);
        TwinIce.OnReplace(cs);
        YakRage.OnReplace(cs);
        Morpheus.OnReplace(cs);
        DragonSoul.OnReplace(cs);
        GuardFormula.OnReplace(cs);
        A101Guard.OnReplace(cs);
        DessertGuard.OnReplace(cs);
        CrownGuard.OnReplace(cs);
        DawnGuard.OnReplace(cs);
        GuardLifecycle.OnReplace(cs);
        TimeRewind.OnReplace(cs);
        ShadowRewind.OnReplace(cs);
        SandGold.OnReplace(cs);
        ThunderAngel.OnReplace(cs);
        Refraction.OnReplace(cs);
        MoonFlux.OnReplace(cs);
        FieldResources.OnReplace(cs);
        Panlong.OnReplace(cs);
        ExplicitContinuations.OnReplace(cs);
        Continuations.OnReplace(cs);
        if (cs.OldIndex != cs.NewIndex && (cs.Id == _m.MyUin || cs.Id == _m.RivalUin)
            && BattleState.Find(cs.Id == _m.MyUin ? _m.MySpirits : _m.RivalSpirits, cs.OldIndex) is { } leaving)
            leaving.QiYunTurns = 0;
        FlightDance.OnReplace(cs);
        MirrorPhoenix.OnReplace(cs);
        Satiety.OnReplace(cs);
        SpiritLure.OnReplace(cs);
        PandoraTorrent.OnReplace(cs);
        NightKing.OnReplace(cs);
        Lies.OnReplace(cs);
        Orpheus.OnReplace();
        WuSheng.OnReplace(cs);
        Buds.SyncActive();
        bool mineSide = cs.Id == _m.MyUin;
        if ((mineSide || cs.Id == _m.RivalUin) && cs.OldIndex != cs.NewIndex)
            ClearGangHits(mineSide, cs.OldIndex);
        RefreshGang(null);
        UpdatePermanentGuards(null);
        GuardLifecycle.Apply(null);
        RefreshGuardUnknownMarks();
    }

    /// <summary>
    /// 回合内的推断：花蕾 / 层岚 / 罡气 / 战况面板的防控读数。
    /// 顺序与历史实现一致（先 Control，再 Bud/Layer/GangQi），文本输出在播报层。
    /// </summary>
    public void OnRound(FightResult res, CombatCatalog? cat, Action<string>? trace)
    {
        Forum.RefreshPanelResources(cat);
        WuSheng.SyncActive();
        UpdateLayer(res);
        RefreshGang(cat);
        foreach (var (owner, team) in new[] { (_m.MyUin, _m.MySpirits), (_m.RivalUin, _m.RivalSpirits) })
            foreach (var sp in team)
                sp.QiYunTurns = !sp.Died && sp.Index == (owner == _m.MyUin ? _m.MyActiveIndex : _m.RivalActiveIndex)
                    ? Continuations.RemainingQiYun(owner, (byte)sp.Index) : 0;
        Blood.Trace = trace;
        Blood.OnRound(res, cat, Continuations);
        Morpheus.Refresh(cat);
        DragonSoul.Refresh(cat);
    }

    /// <summary>气蕴沧溟。</summary>
    public const uint QiYunSkill = 3268;

    /// <summary>对面（相对 <paramref name="casterMine"/>）全体已被打入的罡气 B 层数。</summary>
    public int FoeGangB(bool casterMine)
    {
        int total = 0;
        foreach (var kv in _gangB) if (kv.Key.Mine == !casterMine) total += kv.Value;
        return total;
    }

    internal int? QiYunLengthAt(AttackResInfo attack) =>
        _qiYunLengths.TryGetValue(attack, out int length) ? length : null;

    /// <summary>层岚：按实际攻击目标累计（上限 3），正式攻击未命中也计入。</summary>
    private void UpdateLayer(FightResult res)
    {
        if (res.Round < _layerRound) return;
        if (res.Round != _layerRound)
        {
            _layerUses.Clear();
            _layerRound = res.Round;
        }
        foreach (var block in res.Blocks)
        {
            if (block.Value is not AttackResInfo atk) continue;
            if (RuleBook.Skill(atk.SkillId)?.Has(SkillEffectKind.Layer) != true) continue;
            if (atk.OffenseId == atk.DefenseId || (atk.OffenseId != _m.MyUin && atk.OffenseId != _m.RivalUin)) continue;
            bool defMine = atk.DefenseId == _m.MyUin;
            if (!defMine && atk.DefenseId != _m.RivalUin) continue;
            if (BattleState.Find(defMine ? _m.MySpirits : _m.RivalSpirits, atk.DefenseIndex) is not { Id: > 0 }) continue;
            // 追加通知只有携带实际目标结算时才能计数，不能只看沿用的技能 ID 和位号。
            if (atk.SkillType != CombatSession.SkillTypeSkill && (atk.SkillType != 5 ||
                !atk.AttackAffects.Any(affect => affect.Id == atk.DefenseId && affect.Index == atk.DefenseIndex))) continue;
            // 同轮补发 HP 或 PP 仍是原来的主动招。独立追加结算沿用原判据。
            if (atk.SkillType == CombatSession.SkillTypeSkill &&
                !_layerUses.Add((atk.OffenseId, atk.OffenseIndex, atk.DefenseIndex, atk.SkillId))) continue;
            var key = (defMine, atk.DefenseIndex);
            _layers[key] = LayerPolicy.Add(LayerOf(defMine, atk.DefenseIndex));
        }
    }

    private void ClearGangHits(bool mine, int owner)
    {
        _gangOddCasts.RemoveWhere(key => key.Mine == mine && key.Owner == owner);
        _gangGuardThisRound.Remove((mine, owner));
    }

    /// <summary>在 ApplyRound 前按原包顺序观察罡气，阵亡回收归该攻击块的出手者。</summary>
    public void ObserveGangQiRound(FightResult res, CombatCatalog? cat)
    {
        _qiYunLengths.Clear();
        if (_gangRound is { } prior && res.Round < prior) return;
        if (_gangRound != res.Round)
        {
            if (res.Round > (_gangRound ?? 0) + 1) _gangHistoryComplete = false;
            _gangRound = res.Round;
            _gangActors.Clear();
            _gangGuardThisRound.Clear();
        }
        if (_gangA.Count == 0 && !res.Blocks.Any(block => block.Value is AttackResInfo { SkillId: QiYunSkill })) return;

        int myActive = _m.MyActiveIndex, rivalActive = _m.RivalActiveIndex;
        var hp = new Dictionary<(bool Mine, int Index), ushort>();
        foreach (var (mine, team) in new[] { (true, _m.MySpirits), (false, _m.RivalSpirits) })
            foreach (var sp in team)
                hp[(mine, sp.Index)] = sp.Hp;

        bool TrySide(uint uid, out bool mine)
        {
            mine = uid == _m.MyUin;
            return mine || uid == _m.RivalUin;
        }

        void ObserveBuffHp(BuffAffect buff)
        {
            if (TrySide(buff.Id, out var mine) && (buff.HasHpReceipt()))
                hp[(mine, buff.Index)] = buff.HpVar.HpLeft;
        }

        void ObserveActive(bool mine, int next)
        {
            ref int active = ref (mine ? ref myActive : ref rivalActive);
            var team = mine ? _m.MySpirits : _m.RivalSpirits;
            if (next == active || BattleState.Find(team, next) is not { Id: > 0 }) return;
            ClearGangHits(mine, active);
            active = next;
        }

        foreach (var block in res.Blocks)
        {
            if (block.Value is BuffAffect buff)
            {
                ObserveBuffHp(buff);
                if (buff.Other is { } other) ObserveBuffHp(other);
                continue;
            }
            if (block.Value is not AttackResInfo atk) continue;

            bool known = TrySide(atk.OffenseId, out var mine);
            if (known)
            {
                // 有些换宠只在 0B0004 里出现，offenseIndex 可能已经是换入位。
                if (atk.SkillType == CombatSession.SkillTypeChangeSpirit && atk.SkillId is >= 1 and <= 6)
                    ObserveActive(mine, (int)atk.SkillId);
                else if (atk.SkillType == CombatSession.SkillTypeSkill)
                {
                    // 无独立换宠帧时，从实际出手/受击位确认出战宠。type5 可携带旧位。
                    ObserveActive(true, _m.AttackActiveIndex(atk, _m.MyUin, myActive));
                    ObserveActive(false, _m.AttackActiveIndex(atk, _m.RivalUin, rivalActive));
                }
            }

            // 同侧的首项正式动作才是主动动作。
            bool qiYun = known && atk is { SkillType: CombatSession.SkillTypeSkill, SkillId: QiYunSkill };
            // 在本次出招引发打入或击杀回收前冻结，用整轮最终B会把194552 R4误算为三段。
            if (qiYun && _gangHistoryComplete && (res.Round == 1 || mine
                || !_m.RivalSpirits.Any(sp => sp.Id == 3172 && sp.TalentId == 0)))
                _qiYunLengths.TryAdd(atk, GangQiPolicy.QiYunLength(FoeGangB(mine)));
            // 095522 R25：同轮有气蕴和沐日两个 type1。仅使用本轮、本槽位成功回执；
            // 即使旧段先到或被拆到另一个结算包，也不能抢走已确认主动的唯一计数位。
            bool otherConfirmed = known && mine && atk.SkillType == CombatSession.SkillTypeSkill &&
                _m.ContinuationActions.ConfirmedOtherSkill(res.Round, atk.OffenseIndex, atk.SkillId);
            bool priorSegment = known && atk.SkillType == CombatSession.SkillTypeSkill &&
                _gangA.ContainsKey((mine, (int)atk.OffenseIndex)) &&
                Continuations.HasPriorContinuation(atk, res.Round, res);
            bool primary = known && atk.SkillType is >= 1 and <= 4 && !otherConfirmed && !priorSegment
                && _gangActors.Add(atk.OffenseId);
            uint foeUin = mine ? _m.RivalUin : _m.MyUin;
            var aKey = (mine, (int)atk.OffenseIndex);
            var bKey = (!mine, (int)atk.DefenseIndex);
            bool targetWasAlive = known && atk.DefenseId == foeUin && hp.GetValueOrDefault(bKey) > 0;
            if (primary && targetWasAlive && atk.SkillType == CombatSession.SkillTypeSkill && _gangA.ContainsKey(aKey))
            {
                ApplyGangAttack(mine, atk, cat);
                // 先记录本招打入的罡气，再判断免疫；之后即使击倒目标、回收了罡气也算本回合已触发。
                if (atk.OffenseIndex == (mine ? myActive : rivalActive) && _gangB.GetValueOrDefault(bKey) > 0
                    && atk.DefenseIndex == (mine ? rivalActive : myActive)
                    && GangGuardTargetsEnemy(atk, cat)
                    && (atk.IsHurt || atk.IsMiss || atk.AttackAffects.Count > 0)
                    && !CombatModel.IsPpOnlySupplement(atk))
                    _gangGuardThisRound.Add(aKey);
            }

            // 只认已登记出手者本次技能对包头目标的真实致命HP变化，不把全队快照0归因给他。
            // 变化技固伤、type5技能续段同样可以击杀；纯PP负占位、换宠/道具块均不是击杀证据。
            bool killedByGangSkill = targetWasAlive && atk.SkillId != 0
                && (atk.SkillType == CombatSession.SkillTypeSkill || atk.SkillType == 5)
                && _gangA.ContainsKey(aKey)
                && atk.AttackAffects.Any(affect => affect.Id == foeUin && affect.Index == atk.DefenseIndex
                    && affect.HpVar.HpV < 0 && affect.HpVar.HpLeft == 0
                    && (affect.HpVar.HitTimes > 0 || !affect.IsPp));

            bool targetUsedFirstLife = false;
            for (int i = 0; i < atk.AttackAffects.Count; i++)
            {
                var affect = atk.AttackAffects[i];
                if (!TrySide(affect.Id, out var affectedMine)) continue;
                var key = (affectedMine, (int)affect.Index);
                if (!hp.TryGetValue(key, out var beforeHp)) continue;
                if (beforeHp > 0 && affect.HpVar is { HpV: < 0, HpLeft: 0 }
                    && (affect.HpVar.HitTimes > 0 || !affect.IsPp) && !_gangMoonRevived.Contains(key))
                {
                    var victim = BattleState.Find(affectedMine ? _m.MySpirits : _m.RivalSpirits, affect.Index);
                    if (victim?.Id == MoonFluxMechanics.Species && BloodRules.HasAwakenedTalent(victim, MoonFluxMechanics.Talent)
                        && MoonRevivalCurseIndex(atk.AttackAffects, i) >= 0)
                    {
                        _gangMoonRevived.Add(key);
                        if (key == bKey) targetUsedFirstLife = true;
                    }
                }
                // 与 CombatModel 同口径：阵亡去重只挡伤害/0血记录；正回血（HpV>0）仍要更新影血量，
                // 不能把 170822 R38 武圣那种“同块先到0再回132”的中间 0 当成阵亡定格。
                if ((affect.HpVar.HitTimes > 0 || (!affect.IsPp && affect.HpVar.HpV != 0))
                    && (!_m.DedupDeath || hp[key] != 0 || affect.HpVar.HitTimes == 0 || affect.HpVar.HpV > 0))
                    hp[key] = affect.HpVar.HpLeft;
                if (affect.HasAllHp && affect.AllSpiritsHp.Count >= 6)
                    for (int slot = 0; slot < 6; slot++)
                        hp[(affectedMine, slot + 1)] = affect.AllSpiritsHp[slot];
            }

            if (killedByGangSkill && (hp[bKey] == 0 || targetUsedFirstLife) && _gangA.TryGetValue(aKey, out var a)
                && _gangB.Remove(bKey, out var recovered))
            {
                // 自身罡气上限 6 层：回收被打入罡气也不能顶穿。
                _gangA[aKey] = Math.Min(GangQiPolicy.StartA, a + recovered);
                _gangCap.Remove(bKey);
            }
        }
    }

    // 伊西希斯首次阵亡的回执：同一只宠从零复起，随即收到血脉的诅咒。
    internal static int MoonRevivalCurseIndex(List<AttackAffect> effects, int fatalIndex)
    {
        var fatal = effects[fatalIndex];
        bool roseFromZero = false;
        for (int i = fatalIndex + 1; i < effects.Count; i++)
        {
            var effect = effects[i];
            if (effect.Id != fatal.Id || effect.Index != fatal.Index) continue;
            var hp = effect.HpVar;
            if (hp.HitTimes > 0 || (!effect.IsPp && hp.HpV != 0))
            {
                // 飞霰流虹等多段技能可在目标已归零时继续报伤害，之后才发首次复起。
                if (!roseFromZero && hp is { HpV: <= 0, HpLeft: 0 }) continue;
                if (roseFromZero || hp.HpV <= 0 || hp.HpLeft != hp.HpV) return -1;
                roseFromZero = true;
            }
            if (roseFromZero && effect.BuffVars.Any(b => b is { Id: 10, BuffType: 1, Cause: 1 })) return i;
        }
        return -1;
    }

    private void ApplyGangAttack(bool mine, AttackResInfo atk, CombatCatalog? cat)
    {
        var sk = cat?.Skill(atk.SkillId);
        if (sk is null || sk.DamageType == 3 && atk.SkillId != GangQiYunSkill) return;
        var caster = BattleState.Find(mine ? _m.MySpirits : _m.RivalSpirits, atk.OffenseIndex);
        var target = BattleState.Find(mine ? _m.RivalSpirits : _m.MySpirits, atk.DefenseIndex);
        if (caster is null || target is null) return;

        int cap = GangQiPolicy.CapForTalent(caster.TalentId);
        var bKey = (!mine, (int)atk.DefenseIndex);
        int b = _gangB.GetValueOrDefault(bKey);
        // 敌方全体被打入罡气总层数上限 6；已满时不能再转移。
        if (FoeGangB(mine) >= GangQiPolicy.TotalB) return;

        var hitKey = (mine, (int)atk.OffenseIndex, (int)atk.DefenseIndex);
        var (main, sub) = AttrsOf(target, cat);
        bool sameElement = GangQiPolicy.SameElement(sk.Property, main) || GangQiPolicy.SameElement(sk.Property, sub);
        // 同系出招直接尝试打入一层，保留已有的半次进度。异系主动出招两次才尝试打入一层。
        if (!sameElement && !_gangOddCasts.Remove(hitKey))
        {
            _gangOddCasts.Add(hitKey);
            return;
        }

        var aKey = (mine, (int)atk.OffenseIndex);
        int a = _gangA[aKey];
        if (!GangQiPolicy.CanApply(a, b, cap)) return;
        _gangA[aKey] = a - 1;
        _gangB[bKey] = b + 1;
        _gangCap[bKey] = cap;
    }

    private static bool GangGuardTargetsEnemy(AttackResInfo attack, CombatCatalog? catalog) =>
        catalog?.Skill(attack.SkillId)?.DamageType is 1 or 2
        || attack.AttackAffects.Any(affect => affect.Id == attack.DefenseId && affect.Index == attack.DefenseIndex
            && (affect.HpVar.HpV < 0 && (affect.HpVar.HitTimes > 0 || !affect.IsPp)
                || affect.BuffVars.Any(buff => buff.BuffType == 1 && BuffNames.Status(buff.Id).Length > 0)));

    private static (int Main, int Sub) AttrsOf(SpiritState? sp, CombatCatalog? cat)
    {
        var f = sp is null ? null : cat?.Spirit(sp.Id)?.Features;
        if (f is null || f.Length == 0) return (0, 0);
        return (f[0], f.Length > 1 ? f[1] : 0);
    }

    /// <summary>
    /// 把罡气写到每只宠的展示字段（快照 / 卡片读这个）：巴哈姆特 GangA + 悬停；被打入的那只 GangB / GangCap。
    /// </summary>
    public void RefreshGang(CombatCatalog? cat)
    {
        foreach (bool mine in new[] { true, false })
        {
            var list = mine ? _m.MySpirits : _m.RivalSpirits;
            var foeActive = BattleState.Find(mine ? _m.RivalSpirits : _m.MySpirits, mine ? _m.RivalActiveIndex : _m.MyActiveIndex);
            int foeTotal = 0;
            foreach (var kv in _gangB) if (kv.Key.Mine == !mine) foeTotal += kv.Value;
            foreach (var sp in list)
            {
                sp.GangB = _gangB.TryGetValue((mine, sp.Index), out var b) ? b : 0;
                sp.GangCap = _gangCap.TryGetValue((mine, sp.Index), out var c) ? c : 2;
                sp.GangA = -1;
                sp.GangTip = "";
                if (!_gangA.TryGetValue((mine, sp.Index), out var a)) continue;
                int cap = GangQiPolicy.CapForTalent(sp.TalentId);
                sp.GangA = a;
                var sb = new System.Text.StringBuilder();
                sb.Append("剩余罡气：").Append(a).Append(" 层\n");
                sb.Append("罡气·").Append(cap == 1 ? "寸劲" : "彻甲").Append('\n');
                sb.Append("对手全体标记B ").Append(foeTotal).Append("（单只上限 ").Append(cap).Append("）\n");
                sb.Append("精力回复 +").Append(a * 5).Append("%｜护盾上限 ").Append(a * 7).Append("% 最大精力");
                if (foeActive is not null)
                {
                    int fb = _gangB.TryGetValue((!mine, foeActive.Index), out var x) ? x : 0;
                    int hits = _gangOddCasts.Contains((mine, sp.Index, foeActive.Index)) ? 1 : 0;
                    sb.Append("\n当前对手 ").Append(cat?.Spirit(foeActive.Id)?.Name ?? "#" + foeActive.Id)
                      .Append("：B=").Append(fb).Append("/").Append(cap).Append("，累计 ").Append(hits).Append("/2 次");
                    if (fb > 0) sb.Append("\n威力技能 +").Append(fb * 50).Append("% 伤害、免疫异常 1 回合、无视双攻双防强化");
                    if (cap == 2 && fb >= 2) sb.Append("\n彻甲：对手已满 2 层 → 威力技能后回复 40 精力，对手打不出克制 / 抵抗伤害");
                }
                sp.GangTip = sb.ToString();
            }
        }
    }

    /// <summary>
    /// 防控唯一口径（播报 + 战况共用）：
    ///   ① 技能库 Guard 效果 → Guard{回合,来源}；
    ///   ② 仅正式主动施放建立/刷新；有回放证据的防控在后续被击杀/未命中截断时暂停；
    ///   ③ BuffInfo.Cause 的时长含义未经证实，不能当作防控回合。
    /// </summary>
    public void UpdateGuards(FightResult res, CombatCatalog? cat, Action<string>? trace,
        IReadOnlySet<uint>? interruptedOwners = null)
    {
        _guardSettlementNotices.Clear();
        if (_lastGuardRound is { } previous && res.Round < previous) return;
        foreach (var spirit in _m.MySpirits.Concat(_m.RivalSpirits)) spirit.CaptureLegacyGuard();
        uint elapsed = _lastGuardRound is { } last ? res.Round - last : 1;
        if (elapsed > 0)
        {
            _lastGuardRound = res.Round;
            _guardActors.Clear();
            _guardFormulaApplied.Clear();
            _guardCreatedThisRound.Clear();
            _guardInterruptedOwners.Clear();
            _guardMissedSpirits.Clear();
        }
        if (interruptedOwners is not null) _guardInterruptedOwners.UnionWith(interruptedOwners);

        // ① 技能侧：这回合用了防控技能 → 记候选回合数；本回合刚上的防控不在回合尾自减，
        // 否则 5 回合会显示成 4（下一回合开始才走 5/4/3…）。
        var setThisRound = new HashSet<GuardState>();
        var settledThisFrame = new HashSet<GuardState>();
        int lastAttackOrder = 0;
        foreach (var block in res.Blocks)
        {
            if (block.Value is not AttackResInfo atk) continue;
            lastAttackOrder++;
            if (res.ReportCutoff?.UnreachedHead(lastAttackOrder) == true) continue;
            var side = atk.OffenseId == _m.MyUin ? _m.MySpirits
                     : atk.OffenseId == _m.RivalUin ? _m.RivalSpirits : null;
            if (side is null) continue;
            int active = atk.OffenseId == _m.MyUin ? _m.MyActiveIndex : _m.RivalActiveIndex;
            var caster = BattleState.Find(side, atk.OffenseIndex);
            var palaceName = caster?.Id is 3457 or 3468 ? ForumMarks.PalaceName(caster.Id, cat, atk.SkillId) : null;
            var palaceTurns = ForumMarks.PalaceGuard(caster?.Id, palaceName);
            var forumTurns = palaceTurns ?? ReviewedGuardRules.ForumTurns(caster?.Id ?? 0, atk.SkillId);
            if (palaceTurns.HasValue && (atk.IsMiss || !GuardFormulaObserver.Execution(atk))) continue;
            // 四招实际施放均有本体明细，单纯同步 PP 不得占主动位或重开计时。
            if (forumTurns.HasValue && atk.SkillType == 1 && !atk.IsMiss && CombatModel.IsPpOnlySupplement(atk))
                continue;
            var currentGuard = caster?.GuardEffects.GetValueOrDefault(atk.SkillId);
            // 160055 R24、132026 R6、225022 R14：中断暂停会留下旧余量。本招已到
            // 自然期限且实收 type5 归零，终止这一来源。不把空的同步头或其他防控当结束。
            if (atk is { SkillType: 5, IsHurt: true, IsMiss: false, MyImbuff: 0 }
                && caster is not null && caster.Index == active
                && currentGuard is { Active: true, Permanent: false, CountdownUnknown: false, StartedAtRound: > 0 }
                && (caster.Id, atk.SkillId) is (2985, 2732) or (3029, 2881) or (2689, 2228)
                && res.Round >= currentGuard.StartedAtRound + (atk.SkillId == 2732 ? 8u : atk.SkillId == 2881 ? 5u : 6u))
            {
                caster.RemoveGuard(atk.SkillId);
                continue;
            }
            // 225101 R16：霞姿月韵是该方唯一 type1，但只回自身 PP，原防控来自 R11。
            bool moonlitRefund = atk is { SkillId: 3044, SkillType: 1, IsMiss: false, Weather: 0, SkillBgFlag: 0 }
                && (currentGuard is { Active: true } && currentGuard.StartedAtRound < res.Round && currentGuard.Turns > elapsed
                    || caster?.SummaryGuardReceipts.Any(r => r.Skill == 3044 && r.Exact && r.EndsAt > res.Round) == true)
                && CombatModel.IsPpOnlySupplement(atk)
                && atk.AttackAffects.All(f => f.Id == atk.OffenseId && f.Index == atk.OffenseIndex);
            if ((CombatModel.IsLightGuardClosingHead(atk) || moonlitRefund)
                && !(atk.SkillType == 1 && atk.OffenseId == _m.MyUin
                    && _m.ContinuationActions.Matches(res.Round, atk.OffenseIndex, atk.SkillId)))
            {
                if (currentGuard is { Active: true }) settledThisFrame.Add(currentGuard);
                continue;
            }
            int? formulaTurns = GuardFormula.Resolve(atk.OffenseId, atk.OffenseIndex, atk.SkillId);
            bool formulaPrimary = GuardFormula.IsConfirmedPrimary(atk.OffenseId, atk.OffenseIndex, atk.SkillId);
            if (atk.SkillId == A101GuardMechanics.Skill)
            { formulaTurns = A101Guard.Resolve(atk.OffenseId, atk.OffenseIndex); formulaPrimary = A101Guard.IsConfirmedPrimary(atk.OffenseId, atk.OffenseIndex); }
            else if(atk.SkillId==CrownGuardMechanics.Crown)
            { formulaTurns=CrownGuard.ResolveDuration(atk.OffenseId,atk.OffenseIndex);formulaPrimary=CrownGuard.IsConfirmedPrimary(atk.OffenseId,atk.OffenseIndex); }
            else if(atk.SkillId is DawnGuardMechanics.Cloud or DawnGuardMechanics.Dawn)
            { formulaTurns=DawnGuard.ResolveDuration(atk.OffenseId,atk.OffenseIndex,atk.SkillId);formulaPrimary=DawnGuard.IsConfirmedPrimary(atk.OffenseId,atk.OffenseIndex,atk.SkillId); }
            bool persistentCaster = (atk.SkillId is 3383 or A101GuardMechanics.Skill) && formulaPrimary;
            var formulaKey = (atk.OffenseId, atk.OffenseIndex, atk.SkillId);
            bool formulaRefinement = formulaPrimary && formulaTurns.HasValue
                && (!_guardFormulaApplied.TryGetValue(formulaKey, out int previousFormula) || previousFormula != formulaTurns.Value);
            // 换宠、道具、逃跑同样占用主动动作，之后的type1持续块不能冒领为主动刷新。
            // 已离场宠的旧type1不能先占账号名额，否则当前宠随后真正重施防控会被漏掉。
            // 换宠块头仍可能是旧宠位：不能用最终在场位过滤type2/3/4。
            bool firstAction = atk.SkillType is >= 1 and <= 4
                && (atk.SkillType != CombatSession.SkillTypeSkill || atk.OffenseIndex == active || persistentCaster)
                && _guardActors.Add(atk.OffenseId);
            if (atk.SkillType is not (CombatSession.SkillTypeSkill or 5)) continue;
            if (atk.IsMiss) _guardMissedSpirits.Add((atk.OffenseId, atk.OffenseIndex));
            // 同一方后续的 type=1 也可能是持续效果的追加结算（如魔神现世），
            // 播报已将其标作连段；只有本回合首个普通技能块可建立/刷新防控。
            // 必须在检查技能是否带防控之前记下出手，否则普通攻击后的防控连段仍会重置计时。
            bool primary = atk.SkillType == CombatSession.SkillTypeSkill
                && (firstAction || formulaRefinement || formulaPrimary && !formulaTurns.HasValue);
            if (!primary)
            {
                // 多只宠的持续块既有type5也有后续type1；空affect同样可以是真实结算。
                var spirit = side.FirstOrDefault(s => s.Index == atk.OffenseIndex);
                if (spirit?.GuardEffects.GetValueOrDefault(atk.SkillId) is { Active: true } guard) settledThisFrame.Add(guard);
                continue;
            }
            var guardingSpirit = caster is { Died: false } && (caster.Index == active || persistentCaster) ? caster : null;
            if (guardingSpirit is not null)
            {
                // 互斥技能也要终止只存在于摘要的旧来源，避免原防控在新招结束后重新出现。
                if (!atk.IsMiss && GuardFormulaObserver.Execution(atk) && guardingSpirit.SummaryGuardReceipts.Length != 0
                    && guardingSpirit.SummaryGuardReceipts.Any(r => ControlGuard.ReplacesGuard(atk.SkillId, r.Skill)))
                    guardingSpirit.SummaryGuardReceipts = guardingSpirit.SummaryGuardReceipts
                        .Where(r => !ControlGuard.ReplacesGuard(atk.SkillId, r.Skill)).ToArray();
                foreach (uint previousSkill in guardingSpirit.GuardEffects.Keys.Where(id => ControlGuard.ReplacesGuard(atk.SkillId,id)).ToArray())
                {
                    trace?.Invoke($"guard-replaced old=0x{previousSkill:X} by=0x{atk.SkillId:X} round={res.Round}");
                    guardingSpirit.RemoveGuard(previousSkill);
                }
            }
            var sk = cat?.Skill(atk.SkillId);
            var rule = RuleBook.Skill(atk.SkillId);
            int variableTurns = ControlGuard.KnownVariableTurns(atk.SkillId, guardingSpirit);
            int? teamTurns = GuardConditionalRules.ResolveTeamDuration(atk.SkillId, _m, cat, atk.OffenseId, atk.OffenseIndex);
            bool confirmed = rule is { GuardTurns: > 0, Source: SourceMark.Verified or SourceMark.Server }
                && rule.GuardKnowledgeSource.Length == 0;
            bool fullAnalysis = rule is { GuardTurns: > 0, GuardKnowledgeSource.Length: > 0 };
            int turns = variableTurns > 0 ? variableTurns : confirmed || fullAnalysis ? rule!.GuardTurns
                : GuardKnowledgeData.RequiresSpecialRule(atk.SkillId) ? 0 : ControlGuard.SpecifiedTurns(sk?.Description);
            // 队伍公式及非首发镇狱缺证据时，不借短描述或旧基础数字冒充完整时长。
            if (atk.SkillId is 3121 or 3303) turns = teamTurns ?? 0;
            else if (atk.SkillId == 2393) turns = formulaTurns ?? variableTurns;
            else if (atk.SkillId == DataComputationMechanics.Thought)
                turns = Computation.ThoughtGuardRemaining(atk.OffenseId, atk.OffenseIndex) ?? 0;
            else if (GuardFormulaObserver.Supports(atk.SkillId) || atk.SkillId == A101GuardMechanics.Skill) turns = formulaTurns ?? 0;
            else if(atk.SkillId is CrownGuardMechanics.Crown or DawnGuardMechanics.Cloud or DawnGuardMechanics.Dawn) turns=formulaTurns??0;
            if (palaceTurns.HasValue) turns = palaceTurns.Value;
            if (turns <= 0)
            {
                // 惊雷阿布的冰凝霜天先后手互斥。确认本次后手施放时，上一轮的先手免疫也终止。
                // 未命中、续段、单纯同步PP或先后手不明都不能撤销；风雷万象是独立来源。
                if (atk.SkillId == 1907 && guardingSpirit is { Id: 2484 } && formulaPrimary
                    && formulaTurns == 0 && GuardFormula.IsFirstActor(atk.OffenseId) == false)
                {
                    _guardCreatedThisRound.Remove(formulaKey);
                    guardingSpirit.RemoveGuard(atk.SkillId);
                }
                else if(formulaPrimary&&formulaTurns==0&&_guardCreatedThisRound.Remove(formulaKey))
                    guardingSpirit?.RemoveGuard(atk.SkillId);
                // 已证本次施放而时长未知，不能沿用同来源上次的3/4或9继续倒数。
                // 其他独立来源仍有已知时长时保留它，不冒称新技能已经结束旧效果。
                if (formulaPrimary && !formulaTurns.HasValue && atk.SkillId == TimedEffectBroadcastPolicy.PurpleBarrier)
                    guardingSpirit?.RemoveGuard(atk.SkillId); // 场地不明时，本次是否获得异常免疫也未知。
                else if (formulaPrimary && !formulaTurns.HasValue && guardingSpirit is { } uncertain)
                {
                    var uncertainGuard = uncertain.GuardFor(atk.SkillId);
                    uncertainGuard.StartedAtRound = res.Round; uncertainGuard.ElapsedTurns = 1;
                    uncertainGuard.Turns = 0; uncertainGuard.CountdownUnknown = true;
                    var bounds=GuardFormula.ResolveRange(atk.OffenseId,atk.OffenseIndex,atk.SkillId);
                    uncertainGuard.MinimumTurns=bounds?.Min??0;uncertainGuard.MaximumTurns=bounds?.Max??0;
                    uncertainGuard.Permanent = false;
                    uncertainGuard.SkillId = atk.SkillId; uncertainGuard.Skill = sk?.Name ?? rule?.Name ?? "";
                    uncertainGuard.Source = GuardSource.Inferred; uncertainGuard.Scope = GuardFormulaObserver.Supports(atk.SkillId) ? GuardFormulaObserver.Scope(atk.SkillId) : rule?.GuardKnowledgeScope ?? "AllAbnormal";
                    _guardFormulaApplied.Remove(formulaKey); setThisRound.Add(uncertainGuard);
                    _guardCreatedThisRound.Add(formulaKey);
                    uncertainGuard.LastSettledRound=res.Round;
                }
                continue;
            }
            SourceMark ruleSource = formulaTurns.HasValue || teamTurns.HasValue ? SourceMark.Inferred
                : variableTurns > 0 ? SourceMark.Verified : confirmed ? rule!.Source : SourceMark.Inferred;
            if (atk.OffenseIndex != active && !persistentCaster) continue;
            string skill = palaceName ?? sk?.Name ?? rule?.Name ?? "";
            foreach (var s in side)
                if (s.Index == atk.OffenseIndex && !s.Died)
                {
                    int applied = turns;
                    var guardFx = rule?.Effect(SkillEffectKind.Guard);
                    if (!GuardFormulaObserver.Supports(atk.SkillId) && atk.SkillId != A101GuardMechanics.Skill
                        && atk.SkillId is not (CrownGuardMechanics.Crown or DawnGuardMechanics.Cloud or DawnGuardMechanics.Dawn)
                        && guardFx is { Value: > 0 } && s.PpKnown)
                    {
                        int slot = Array.IndexOf(s.SkillIds, (ushort)atk.SkillId);
                        if (slot >= 0 && s.Pps[slot] == 0) applied = guardFx.Value;
                    }
                    // 最后一发 PP 归零时也用同一时长，避免又退回宝典数字。
                    if (forumTurns.HasValue && !confirmed) applied = forumTurns.Value;
                    var guard = s.GuardFor(atk.SkillId);
                    guard.StartedAtRound = res.Round; guard.ElapsedTurns = 1;
                    guard.RefreshedAtRound = guard.Active && guard.Skill == skill ? res.Round : 0;
                    guard.Turns = applied;
                    guard.Permanent = false;
                    guard.MinimumTurns=guard.MaximumTurns=0;
                    guard.CountdownUnknown = atk.SkillId == A101GuardMechanics.Skill && s.Index != active;
                    guard.Skill = skill;
                    guard.SkillId = atk.SkillId;
                    guard.Scope = GuardFormulaObserver.Supports(atk.SkillId) ? GuardFormulaObserver.Scope(atk.SkillId) : rule?.GuardKnowledgeScope ?? "AllAbnormal";
                    guard.LastSettledRound = res.Round;
                    guard.Source = ruleSource switch
                    {
                        SourceMark.Verified => GuardSource.Verified,
                        SourceMark.Server => GuardSource.Server,
                        _ => GuardSource.Inferred,
                    };
                    setThisRound.Add(guard);
                    if (formulaTurns.HasValue) _guardFormulaApplied[formulaKey] = applied;
                    if(formulaPrimary)_guardCreatedThisRound.Add(formulaKey);
                    trace?.Invoke($"guard-skill 0x{atk.SkillId:X} '{sk?.Name}' turns={applied} round={res.Round}");
                }
        }

        // 原版 PReadHelp 只读取 cause，没有将它用于防控倒计时。
        // 状态图标仍由原始 buff / immBuff 字段绘制，倒数只在真实施放时刷新。
        bool endedWithoutCombat = res.CombatResInfo is { Finished: not 0 } &&
            !res.Blocks.Any(b => b.Value is AttackResInfo { SkillType: 1 or 5 } || b.Value is BuffAffect);
        foreach (var sp in _m.MySpirits.Concat(_m.RivalSpirits))
        {
            foreach (var guard in sp.GuardEffects.Values.ToArray())
            {
            if (guard.SkillId == FieldResourceMechanics.SwordGuardSource) continue; // 由审判剑气的窗口投影倒数。
            if ((guard.Turns > 0 || guard.CountdownUnknown && guard.MaximumTurns>0) && !setThisRound.Contains(guard))
            {
                // 逃跑/纯终局没有后续结算；所有来源都保留时长，不只已列入KO暂停表的技能。
                if (endedWithoutCombat) continue;
                // 震引明光/太初觉醒的个人效果在场下保留，返场继续；天气另按自身规则推进。
                int active = _m.MySpirits.Contains(sp) ? _m.MyActiveIndex : _m.RivalActiveIndex;
                if (ControlGuard.PersistsOnBench(guard.SkillId) && sp.Index != active) continue;
                uint consumed = elapsed;
                uint owner = _m.MySpirits.Contains(sp) ? _m.MyUin : _m.RivalUin;
                // 用户11-14确认：在场宠物被击倒后，尚未执行的防控/连段不会结算。
                // 实际收到该来源的持续块仍可扣一次；不把普通缺块或其他技能miss当作KO。
                if (ControlGuard.PausesWhenInterrupted(guard.SkillId) || _guardInterruptedOwners.Contains(owner))
                {
                    if (res.Round <= guard.LastSettledRound) continue;
                    bool missed = ControlGuard.PausesAfterMiss(guard.SkillId) && _guardMissedSpirits.Contains((owner, sp.Index));
                    bool settled = settledThisFrame.Contains(guard) || !missed && sp.Index == active && guard.StartedAtRound > 0
                        && res.ReportCutoff?.BeforeLethalSlot(owner, (byte)sp.Index, guard.SkillId) == true;
                    if (!settled && (elapsed == 0 || _guardInterruptedOwners.Contains(owner) || missed)) continue;
                    // 普通无KO/miss的缺块回合仍倒数。补帧可首次消耗；每个已见回合最多一次。
                    guard.LastSettledRound = res.Round;
                    consumed = 1;
                }
                if (consumed > 0) guard.LastSettledRound = res.Round;
                if (guard.ElapsedTurns > 0) guard.ElapsedTurns += (int)consumed;
                // 160406：气蕴的防控按实际消耗编号，归零前也要记录这一轮。
                if (guard.SkillId == QiYunSkill && !guard.CountdownUnknown && guard.ElapsedTurns > 1
                    && consumed > 0 && consumed <= (uint)guard.Turns && sp.Index == active && !sp.Died)
                    _guardSettlementNotices.Add(new(res.Round, lastAttackOrder, owner, (byte)sp.Index,
                        guard.SkillId, TimedEffectBroadcastPolicy.GuardPhase(guard), IsGuard: true));
                if(guard.CountdownUnknown&&guard.MaximumTurns>0)
                {
                    if(consumed>=(uint)guard.MaximumTurns)guard.Clear();
                    else
                    {
                        guard.MinimumTurns=Math.Max(0,guard.MinimumTurns-(int)consumed);
                        guard.MaximumTurns-=(int)consumed;
                        if(guard.MinimumTurns==guard.MaximumTurns)
                        {guard.Turns=guard.MinimumTurns;guard.CountdownUnknown=false;guard.MinimumTurns=guard.MaximumTurns=0;}
                    }
                }
                else if (consumed >= (uint)guard.Turns)
                {
                    // 095215 R3：太初仍在场，时光自己的已确认末次正常结算，但没有独立的1605头。
                    if (guard.SkillId == ControlGuard.TimeReversal && guard.ElapsedTurns == 3 && elapsed == 1 && lastAttackOrder > 0
                        && sp.Index == active && !sp.Died && !settledThisFrame.Contains(guard))
                        _guardSettlementNotices.Add(new(res.Round, lastAttackOrder, owner, (byte)sp.Index,
                            guard.SkillId, TimedEffectBroadcastPolicy.GuardPhase(guard), IsGuard: true));
                    guard.Clear();
                }
                else guard.Turns -= (int)consumed;
            }
            }
            // 演算的EV、负载缩短和已见末段共用单一来源，不再另写一个固定2回合计时器。
            uint ownerId = _m.MySpirits.Contains(sp) ? _m.MyUin : _m.RivalUin;
            int? thought = Computation.ThoughtGuardRemaining(ownerId, (byte)sp.Index);
            if (thought is > 0)
            {
                var thoughtGuard = sp.GuardFor(DataComputationMechanics.Thought);
                thoughtGuard.Turns = thought.Value;
                thoughtGuard.MinimumTurns=thoughtGuard.MaximumTurns=0;
                thoughtGuard.Permanent = false;
                thoughtGuard.CountdownUnknown = false;
                thoughtGuard.SkillId = DataComputationMechanics.Thought;
                thoughtGuard.Skill = cat?.Skill(DataComputationMechanics.Thought)?.Name ?? "思维跳跃";
                thoughtGuard.Source = GuardSource.Inferred; thoughtGuard.Scope = "AllAbnormal";
                thoughtGuard.LastSettledRound = res.Round;
            }
            else if (!thought.HasValue || thought == 0)
                sp.RemoveGuard(DataComputationMechanics.Thought);
        }
        foreach(var sp in _m.MySpirits.Concat(_m.RivalSpirits))
        {
            uint owner=_m.MySpirits.Contains(sp)?_m.MyUin:_m.RivalUin;
            if(DessertGuard.WasTerminated(owner,sp.Index))
                sp.RemoveGuard(DessertGuardMechanics.Brew);
        }
        // 原AS只在本技能有superFormID时处理2/4的恢复普通形态；不把其他技能的视觉事件当免疫结束。
        foreach(var action in res.Blocks.Select(b=>b.Value).OfType<AttackResInfo>())
            if(action.SkillId==A101GuardMechanics.Skill && action.SkillType is 1 or 5 && action.SuperformType is 2 or 4
                && !A101Guard.IsConfirmedPrimary(action.OffenseId,action.OffenseIndex))
            {
                var team=action.OffenseId==_m.MyUin?_m.MySpirits:action.OffenseId==_m.RivalUin?_m.RivalSpirits:null;
                var caster=team?.FirstOrDefault(sp=>sp.Index==action.OffenseIndex);
                if(caster is {Id:A101GuardMechanics.Species})
                    caster.RemoveGuard(A101GuardMechanics.Skill);
            }
        UpdatePermanentGuards(cat);
        GuardLifecycle.Apply(cat);
        PublishGangGuard(res.Round);
        GuardFormula.ApplyPrisonRemaining(res.Round,endedWithoutCombat);
        foreach (var spirit in _m.MySpirits.Concat(_m.RivalSpirits)) spirit.ProjectGuard();
        RefreshGuardUnknownMarks();
    }

    private void PublishGangGuard(uint round)
    {
        foreach (var (mine, team) in new[] { (true, _m.MySpirits), (false, _m.RivalSpirits) })
        foreach (var pet in team)
        {
            if (_gangRound != round || pet.Died || pet.Index != (mine ? _m.MyActiveIndex : _m.RivalActiveIndex)
                || !_gangGuardThisRound.Contains((mine, pet.Index)))
            {
                if (pet.GuardEffects.ContainsKey(GangQiGuardSource)) pet.RemoveGuard(GangQiGuardSource);
                continue;
            }
            var guard = pet.GuardFor(GangQiGuardSource);
            guard.SkillId = GangQiGuardSource;
            guard.Skill = "罡气";
            guard.Scope = "AllAbnormal";
            guard.Source = GuardSource.Inferred;
            guard.StartedAtRound = guard.LastSettledRound = round;
            guard.Turns = guard.ElapsedTurns = 1;
        }
    }

    internal IEnumerable<ContinuationEffectNotice> GuardSettlementNotices(uint round) =>
        _guardSettlementNotices.Where(notice => notice.Round == round);

    internal void RefreshGuardUnknownMarks()
    {
        foreach(var sp in _m.MySpirits.Concat(_m.RivalSpirits))
        {
            if(sp.Guard.SkillId==A101GuardMechanics.Skill && sp.Guard.CountdownUnknown)
                sp.TalentDisplayMarks["a101/guard-timing"] = new("a101_guard", "暴走免疫计时\n原文明确退场保留暴走形态与免疫；场下计时是否暂停缺少明确依据，未把上次时长当作当前精确值。\n不延续提升威力伤害与减免固伤的退场效果。", HoverOnly:true, Summary:"暴走免疫计时未定");
            else sp.TalentDisplayMarks.Remove("a101/guard-timing");
            if(sp.Guard.Permanent && sp.Guard.SkillId==GuardLifecycleMechanics.EarthEntrySource)
                sp.TalentDisplayMarks["guard/permanent"] = new("guard_permanent",
                    "天动地坼·入场免疫\n主动使用析界成微、烬灭响绝或沉彩飞光后解除。", HoverOnly:true, Summary:"入场免疫");
            else if(sp.Guard.Permanent)
                sp.TalentDisplayMarks["guard/permanent"] = new("guard_permanent", ControlGuard.ShortScopeLabel(sp.Guard.Scope)+"永久\n来源："+sp.Guard.Skill+"\n免疫范围："+ControlGuard.ScopeLabel(sp.Guard.Scope), HoverOnly:true, Summary:sp.Guard.SkillId==3309&&sp.Guard.Scope=="ControlOnly"?"七控免疫":ControlGuard.ShortScopeLabel(sp.Guard.Scope)+" 永久");
            else if(sp.Guard.CountdownUnknown && sp.Guard.SkillId is 2509 or 2104)
                sp.TalentDisplayMarks["guard/permanent"] = new("guard_permanent", "永久防控状态未定\n当前动作不能唯一判定永久分支或主动退出，不把候选冒充永久生效。", HoverOnly:true, Summary:"永久防控状态未定");
            else sp.TalentDisplayMarks.Remove("guard/permanent");
        }
    }

    private static void ApplyPermanentGuard(SpiritState sp,uint source,bool? permanent,CombatCatalog? cat)
    {
        // 缺轮后可能发生曦光/云涛互切，云涛的旧精确读数也不再成立。
        if (!permanent.HasValue && source == DawnGuardMechanics.Dawn)
            sp.RemoveGuard(DawnGuardMechanics.Cloud);
        var guard = sp.GuardFor(source);
        if(permanent==true)
        {
            guard.Turns=0;guard.Permanent=true;guard.CountdownUnknown=false;
            guard.MinimumTurns=guard.MaximumTurns=0;
            guard.SkillId=source;guard.Skill=cat?.Skill(source)?.Name??(source==2509?"七彩王冠":"曦光霁曙");
            guard.Source=GuardSource.Inferred;guard.Scope="AllAbnormal";
        }
        else if(permanent==false)
        {
            if(guard.Permanent||guard.CountdownUnknown)guard.Clear();
        }
        else
        {
            guard.Turns=0;guard.Permanent=false;guard.CountdownUnknown=true;
            guard.MinimumTurns=guard.MaximumTurns=0;
            guard.SkillId=source;guard.Skill=cat?.Skill(source)?.Name??(source==2509?"七彩王冠":"曦光霁曙");
            guard.Source=GuardSource.Inferred;guard.Scope="AllAbnormal";
        }
    }

    private void UpdatePermanentGuards(CombatCatalog? cat)
    {
        foreach(var sp in _m.MySpirits.Concat(_m.RivalSpirits))
        {
            uint owner=_m.MySpirits.Contains(sp)?_m.MyUin:_m.RivalUin;
            if(sp.Id==CrownGuardMechanics.Species || sp.SkillIds.Contains((ushort)CrownGuardMechanics.Crown) || sp.Guard.SkillId==CrownGuardMechanics.Crown)
                ApplyPermanentGuard(sp,CrownGuardMechanics.Crown,CrownGuard.KnownPermanent(owner,sp.Index),cat);
            if(sp.Id==DawnGuardMechanics.Species || sp.SkillIds.Any(id=>(uint)id is DawnGuardMechanics.Cloud or DawnGuardMechanics.Dawn) || sp.Guard.SkillId==DawnGuardMechanics.Dawn)
                ApplyPermanentGuard(sp,DawnGuardMechanics.Dawn,DawnGuard.KnownPermanent(owner,sp.Index),cat);
        }
    }
}

/// <summary>13 个已知异常/控制类 buff 的名字表（wire 里 id 就是它）；其余 id 交给"未知 buff"逻辑。</summary>
public static class BuffNames
{
    private static readonly byte[] ControlIds = { 1, 2, 4, 7, 8, 11, 13 };

    public static bool IsControl(byte id) => Array.IndexOf(ControlIds, id) >= 0;

    internal static bool IsControlName(string name) => ControlIds.Any(id => Status(id) == name);

    public static string Status(byte id) => id switch
    {
        1 => "睡眠", 2 => "麻醉", 3 => "烧伤", 4 => "冰冻", 5 => "中毒", 6 => "剧毒",
        7 => "混乱", 8 => "恐惧", 9 => "寄生", 10 => "诅咒", 11 => "迷惑", 12 => "恶梦",
        13 => "束缚",
        _ => "",          // 未知 id 会显示成 #id，等实战确认后再补名字
    };
}
