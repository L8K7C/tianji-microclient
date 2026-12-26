namespace Tianji.Core.Combat;

/// <summary>仅区分播报编号：主动后的持续防控/虚弱从下一轮第1次起；真正连续技能保留自己的段数。</summary>
internal static class TimedEffectBroadcastPolicy
{
    private static readonly IReadOnlyDictionary<uint, int> FixedGuards = GuardKnowledgeData.Fixed
        .GroupBy(g => g.Id).ToDictionary(g => g.Key, g => g.Max(v => v.Turns));
    // 真正连续执行包含主动首段；持续防控的显示时钟与模型倒数分开。
    internal static bool UsesGuardClock(uint skill) => skill is 3296 or 3398 or 3448 or 3874;
    internal static bool KeepsCastPhase(uint skill) => !UsesGuardClock(skill)
        && (ContinuationKnowledge.BySkill.ContainsKey(skill) || skill == 1750);

    // 条件是否成立尚未确认、且保证剩余下界为0的Guard候选，不是可编号的生效来源。
    internal static bool HasConfirmedGuardWindow(GuardState guard) =>
        !guard.CountdownUnknown || guard.MinimumTurns > 0;
    internal static bool GuardUsesChainNumber(uint skill) =>
        skill is not (CombatRules.QiYunSkill or SatietyMechanics.Belch) && KeepsCastPhase(skill);
    internal static int GuardPhase(GuardState guard) => HasConfirmedGuardWindow(guard)
        ? Math.Max(0, guard.ElapsedTurns - (GuardUsesChainNumber(guard.SkillId) ? 0 : 1)) : 0;

    // 主动重施会替换同一来源的旧隐式窗口：重施当轮只播主动，旧结算不再补。
    // 1438 虚弱、2623 吹星落雨、2437 沉彩飞光和 3911 湮沦的目标窗口都是这种可重开的持续效果；
    // 防控、保命（2137）、条件窗口（3666）和真正连段仍按各自来源记录保留。
    internal static bool RecastSupersedesSettlement(uint skill) => skill is
        1400 or 1438 or AbnormalPotion or SoulChainMechanics.Prison or Snowfall or ColdMelody or LionArmor or Hongpian or SatietyMechanics.Belch or PermanentTargetMarkMechanics.ColorSkill or PandoraTorrentMechanics.Skill;

    internal static BroadcastContinuationKind KindOf(SkillCastEvent cast)
    {
        if (cast.ContinuationKind != BroadcastContinuationKind.Unspecified) return cast.ContinuationKind;
        if (UsesGuardClock(cast.SkillId) || cast.SkillId is 1750 or 3309) return BroadcastContinuationKind.ImplicitSettlement;
        // 2026-11-22 用户更正：华景长明（2331）没有隐式结算，只有永久免疫；
        // 它在 GuardKnowledge 里被登记成永久防控，因而被目录当成 TimedState，这里单列排除。
        if (cast.SkillId == 2331) return BroadcastContinuationKind.Unspecified;
        if (KeepsCastPhase(cast.SkillId)) return BroadcastContinuationKind.ContinuousSkill;
        var kinds = MultiTurnBroadcastKnowledge.Kinds(cast.SkillId);
        // 混合技能的具体结算块由来源跟踪优先给分类；目录本身不能证明发生了触发/延迟伤害。
        if ((kinds & (MultiTurnKinds.TimedState | MultiTurnKinds.PassiveWindow)) != 0)
            return BroadcastContinuationKind.ImplicitSettlement;
        return cast.ImplicitPhase.HasValue ? BroadcastContinuationKind.ContinuousSkill : BroadcastContinuationKind.Unspecified;
    }

    // 有限窗口目录不是触发证明。TimedEffectBroadcastTracker逐块核条件和来源；
    // 不创建虚弱标记、延长状态或把同名的延迟固伤当成虚弱结算。
    // 来源：protocol/pet_mechanics/skills.jsonl，对应各游戏技能ID的完整rules。
    // “受3次威力伤害”“至换下/标记消失”不是回合窗口，特意不纳入。
    internal static int WeakeningTurns(uint skill) => skill switch
    {
        1252 or 1148 or 1453 or 2963 or 2903 => 2,
        1247 or 1388 or 1405 or 1400 or 1409 or 1426 or 3723 or 3886
            or ShirleyFog or SilverHeart or 2302 or 2008 or 1933 or 1791 or 1744
            or 1646 or 1725 or 1674 or 1438 or 1455 or 3308 or 3437 or 3457 => 3,
        1415 or 1513 => 4,
        1762 or 3484 or FireWeakness or 1640 or 1490 => 1,
        1437 => 2,
        _ => 0,
    };

    internal static int FixedGuardTurns(uint skill, uint species = 0) =>
        ReviewedGuardRules.ForumTurns(species, skill) ?? FixedGuards.GetValueOrDefault(skill);

    // 实录中同源防控在最后一次结算退回的免疫掩码。0 也是已确认的有效读数。
    internal static ushort? LateGuardExpiryMask(uint skill) => skill switch
    {
        3495 or 3497 or 3044 => 0x0203,
        3489 or 3490 => 0x0181,
        3673 => 0x14CB,
        3807 => 0x0108,
        3810 => 0x128B,
        3598 => 0x0030,
        3694 => 0x0080,
        3790 => 0x0640,
        2710 or 3240 => 0,
        _ => null,
    };

    internal static bool HasPhoenixWeatherOpening(AttackResInfo action) =>
        action is { SkillId: 2684, Weather: 1, SkillBgFlag: 6 };

    // 104348 R2、R4 的主动舞火召唤六回合化境；R3 的同名防控续段没有召唤天气。
    internal static bool IsFireDanceWeatherOpening(AttackResInfo action) =>
        action is { SkillId: TimedTargetMechanics.FireDanceWaltz, SkillType: 1, IsHurt: true, IsMiss: false,
            Weather: 1 or 11, SkillBgFlag: 6 };

    internal static bool IsWuShengRecoveryFollowup(uint skill) => skill is 3695 or 3696 or 3698;
    internal const uint WuShengClarity = 3697;

    internal static bool IsGreatImmortalRecovery(AttackResInfo action) => action is { SkillId: 2134, IsMiss: false }
        && action.AttackAffects.Any(affect => affect.Id == action.OffenseId && affect.Index == action.OffenseIndex
            && affect.HpVar.HitTimes > 0 && affect.HpVar.HpV > 0);

    internal const int FoxBellControlTurns = 3, FoxBellImplicitSettlements = 3;
    internal const uint SilverHeart = 2600;
    internal const uint PurpleBarrier = 2035;
    internal const uint AbnormalPotion = 3198;
    internal const uint FireBoost = 2673, FireDoublePp = 2674, FireWeakness = 2675;
    internal const uint DemonShield = 500, HapuCurse = 1593, HapuTsunami = 1596;
    internal const uint ShirleyFog = 2625;
    internal const int A101MinimumTurns = 3, A101MaximumTurns = 4;
    internal const uint AnuraniBook = 2798;
    internal const uint DragonHorse = 3965;
    internal const int DemonShieldFinalPhase = 5;
    internal const int MoonOathSettlements = 7;

    internal static bool HasDemonShieldDefenseChange(AttackResInfo action, int amount)
    {
        var self = action.AttackAffects.Where(f => f.Id == action.OffenseId && f.Index == action.OffenseIndex
            && !f.IsPp && f.HpVar.HpV == 0);
        return self.Any(f => f.ProVars.Pd == amount) && self.Any(f => f.ProVars.Md == amount);
    }

    // 鸣钟的七控分别是睡眠、麻醉、冰冻、混乱、恐惧、迷惑和束缚。
    internal static bool HasFoxBellControl(ushort immunity) => (immunity & 0x14CB) == 0x14CB;

    // 思维续段可带回血、双攻和全槽返PP；同头召唤2至6回合雷暴才是已确认的重施证据。
    internal static bool IsThoughtOpening(AttackResInfo action) =>
        action is { SkillId: DataComputationMechanics.Thought, SkillType: 1, IsMiss: false,
            Weather: 4, SkillBgFlag: >= 2 and <= 6 } && (action.MyImbuff & 0x8000) != 0;

    internal const uint DawnFlow = 2105;
    internal const uint KaliArgument = 3350;
    // 化羽归尘1565：宝典只有“免疫异常1回合”，没有多回合结算条目；
    // 按用户口径补一次合成播报——主动使用后的下一回合报“触发第1次隐式结算”。
    internal const uint FeatherDust = 1565;
    internal const int FeatherDustImplicitTurns = 1;
    // 屏障缔造3146（6回合）与力场庇护3147（5回合）并行：两条窗口各自按来源时钟补缺，
    // 不能只看当场共享的免疫掩码（掩码只反映组合后的一个读数）。
    internal const uint BarrierCreation = 3146, ForceField = 3147;
    internal static bool UsesPerSourceGuardClock(uint skill) => skill is BarrierCreation or ForceField;
    // 残焰幻影1650：宝典为“2回合内每回合至多1次烧伤触发 + 2回合后清除自身护盾”的两段窗口。
    // 旧分类是Unresolved，只能落到“带出技能”无编号；按用户口径改成两段隐式结算（第1、2次按自然回合）。
    internal const uint FlameShadow = 1650;
    internal const int FlameShadowImplicitTurns = 2;
    // 胁天怼灵3228：宝典无隐式结算播报条目，按用户口径——
    // 禁锢（白堕满5消耗2、目标 SealTurns=2）播两段；诱导只播1段且排在被诱导动作之后（复用1757/3350的排序）。
    internal const uint Coercion = 3228;
    internal const int CoercionSealPhases = 2;
    internal static bool IsCoercion(uint skill) => skill == Coercion;
    // 召唤草灵1880：宝典“先手出招时若敌方携带抵抗草系的系别则获得一回合闪避”。
    // 用户口径：主动后的下一自然回合、我方实收主动动作之后补一次“触发第1次隐式结算”。
    internal const uint GrassSpirit = 1880;
    internal const uint VajraStrike = 1661;
    internal const uint FlowerSeeking = 3736;
    internal const uint ColdMelody = 2398;
    internal const uint LionArmor = 3229;
    internal const uint Hongpian = 2591;
    internal const int GrassSpiritImplicitTurns = 1;
    internal const uint RockBoundary = 1842;
    internal const uint LifesavingHair = 2137;
    internal const uint IleanaColor = PermanentTargetMarkMechanics.ColorSkill;
    internal const uint RabbitMaze = 3699;
    internal const uint Snowfall = 2623;
    internal const int RhythmExtraPpTurns = 4;
    internal static bool KeepsExtraPpWindowOnRepeat(uint skill) => skill is IleanaColor or Snowfall;
    // 觉醒流辉的清天气暴击头建立自身的一轮减伤。普通形态的流辉不能建立这个窗口。
    internal static bool IsDawnFlowOpening(AttackResInfo action) => action is
        { SkillId: DawnFlow, SkillType: 1, Weather: 100, SkillBgFlag: 0, IsHurt: true, IsShaut: true, IsMiss: false };

    internal static bool IsFoxBellOpening(AttackResInfo action, bool accepted) =>
        action is { SkillId: 2997, SkillType: 1, IsMiss: false }
        && (HasFoxBellControl(action.MyImbuff) && (accepted || action is { Weather: 4, SkillBgFlag: 3 } || action.AttackAffects.Any(affect =>
            affect.Id == action.OffenseId && affect.Index == action.OffenseIndex
            && affect.HpVar.HitTimes > 0 && affect.HpVar.HpV >= 50))
            || action is { IsHurt: true, Weather: 4, SkillBgFlag: 3 }
                && action.AttackAffects.Any(e => e.Id == action.DefenseId && e.Index == action.DefenseIndex
                    && e.HpVar is { HitTimes: > 0, HpV: <= 0 })
                && action.AttackAffects.Any(e => e.Id == action.OffenseId && e.Index == action.OffenseIndex
                    && e.HpVar is { HitTimes: > 0, HpV: >= 50 }));

    // 振晷首段有独立的大额自疗，期间的变化技能回血归队友。
    internal static bool IsRewindHealingOpening(AttackResInfo action) =>
        action is { SkillId: TimeRewindMechanics.PassiveSkill, SkillType: 1, IsHurt: true, IsMiss: false }
        && action.AttackAffects.Any(e => e.Id == action.OffenseId && e.HasAllHp)
        && action.AttackAffects.Any(e => e.Id == action.OffenseId && e.Index == action.OffenseIndex
            && e.HpVar.HitTimes > 0 && (e.HpVar.HpV >= 260
                || e.HpVar.HpV > 50 && action is { Weather: 22, SkillBgFlag: 6 }));

    internal static bool SameDamageType(int? left, int? right) => left is >= 1 and <= 3 && left == right;

    // 时间咆哮停动、火焰漩涡与炽热齿轮的换宠限制可留下同名空头。
    // 独立状态事件与带实际效果或已确认编号的头各走自己的来源。
    internal static bool IsUnnumberedSnapshot(SkillCastEvent cast) => cast is
        { SkillType: 5, HasAffects: false, IsMiss: false, ImplicitPhase: not > 0,
            SkillId: 300 or 464 or 1569 or 1636 or 1771 or DawnFlow or 2857 or 2997 or 3069 or 3070 or 3482 or 3498 or 3675 or 3677
                or MorpheusMechanics.Sea
                or DataComputationMechanics.Thought or LieMarkMechanics.Words or RefractionMechanics.Light };

    internal enum Condition { Hit, Always, FreezeImmune, NegativeTarget, MagicAboveTwo,
        Lightning, BloodMoon, Rose, PreviousPower, SuperEffectiveHit, ResistedPower, Unresolved,
        Rate70, NegativeImmune, AfterTargetAction, GodTarget, OwnGuard, OwnNegativeGuard,
        CharmedTargetReduction, NoPriorDamageReduction, ExtraPp, HealingDrops25, PotionHealingReduction,
        FirePowerBoost, FirePpPair, FireWeakening, DemonShieldDefense, LowerAfterRecovery, LowerCurrentHp, DragonHorseOpening,
        PuppetMaskOpening, ArmorShieldOpening, DawnFlowOpening, RhythmExtraPp, A101Overdrive,
        ShirleyFogReduction, ShirleyFogWeakness, KaliArgumentOpening, PurpleBarrierExtraPp, FearImmuneRefund, LionStageLock, OwnStageLock }
    internal sealed record Window(string Effect, int Turns, Condition Trigger = Condition.Hit,
        bool TargetBound = true, bool HealingReceipt = false, bool MissApplies = false, bool EmptyStart = false,
        bool GuardReceipt = false, int MinimumTurns = 0,
        BroadcastContinuationKind Kind = BroadcastContinuationKind.ImplicitSettlement, bool TargetActionReceipt = false,
        bool IncomingDamageReceipt = false, bool UseGuardDuration = false)
    {
        // 这些效果的条件在开窗时核实，之后按自然回合持续；每轮无需再次造成伤害或改变数值。
        internal bool SettlesEachRound => Kind == BroadcastContinuationKind.ImplicitSettlement && Effect is
            "weakness" or "self-weakness" or "weakness-and-switch-lock" or "weakness-and-healing"
            or "self-recovery" or "damage-cap" or "power-damage-reduction" or "damage-reduction-or-immunity"
            or "power-damage-boost" or "resisted-healing-reduction" or "lion-stage-lock" or "potion-healing-reduction"
            or "soul-prison" or "self-stage-lock" or "lemon-accuracy";
    }

    // 同技能的窗口分别列出，只有本次头能归属的窗口才参与编号。
    internal static Window[] Windows(uint skill, uint species = 0) => skill switch
    {
        // 唤魂龙谕的自身增威持续六轮，龙阵的覆盖或延长不改变这个窗口。
        DragonSoulMechanics.Call => [new("power-damage-boost", 6, Condition.Always, TargetBound: false)],
        DragonSoulMechanics.Star => [new("resisted-healing-reduction", 3, Condition.ResistedPower)],
        // 184807：囚魂敛雾命中即绑定当前对手；异常与减疗分支共用后三轮的播报。
        SoulChainMechanics.Prison => [new("soul-prison", 3, Condition.Hit, EmptyStart: true)],
        PurpleBarrier => [new("power-damage-immunity", 2, Condition.Always, TargetBound: false),
            new("extra-pp", 3, Condition.PurpleBarrierExtraPp, MissApplies: true)],
        DragonHorse => [new("negative-stage-reversal", 5, Condition.DragonHorseOpening, TargetBound: false,
            Kind: BroadcastContinuationKind.ConditionalSettlement)],
        DawnFlow => [new("power-damage-reduction", 1, Condition.DawnFlowOpening, TargetBound: false)],
        // 雪域按施放后的自然回合计时。望月实际消耗可提供同一回合的另一条证据。
        MoonFluxMechanics.Oath => [new("power-damage-reduction", MoonOathSettlements, TargetBound: false)],
        // 2026-11-22 用户更正：致论精微的诱导效果只有一回合，只播 1 次隐式结算。
        KaliArgument => [new("induced-action", 1, Condition.KaliArgumentOpening, EmptyStart: true)],
        PressureOneHp.Armor => [new("armor-shield", 3, Condition.ArmorShieldOpening, TargetBound: false)],
        DemonShield => [new("temporary-dual-defense", DemonShieldFinalPhase, Condition.DemonShieldDefense,
            TargetBound: false, MissApplies: true, EmptyStart: true)],
        A101GuardMechanics.Skill => [new("a101-overdrive", A101MaximumTurns, Condition.A101Overdrive, TargetBound: false)],
        ShirleyFog => [new("healing-reduction", 3, Condition.ShirleyFogReduction),
            new("weakness", 3, Condition.ShirleyFogWeakness)],
        HapuCurse => [new("guard", 4, Condition.OwnGuard, TargetBound: false, EmptyStart: true, GuardReceipt: true)],
        HapuTsunami => [new("tsunami-guard", 1, Condition.Always, TargetBound: false, MissApplies: true)],
        3044 => [new("guard", 6, Condition.OwnGuard, TargetBound: false, GuardReceipt: true)],
        LieMarkMechanics.Mask => [new("puppet-mask", 4, Condition.PuppetMaskOpening, TargetBound: false, MissApplies: true,
            Kind: BroadcastContinuationKind.ConditionalSettlement)],
        LieMarkMechanics.Words => [new("power-bonus", 2, Condition.LowerAfterRecovery, TargetBound: false, MissApplies: true)],
        1097 => [new("guard", 5, TargetBound: false, EmptyStart: true, GuardReceipt: true)],
        // EV决定2～6轮基础防控，真实末段还可追加2轮；这里只限播报来源上界，绝不冒充实际剩余。
        3915 => [new("guard", 8, Condition.OwnGuard, TargetBound: false, GuardReceipt: true, MinimumTurns: 2)],
        // 原文为无负面时获得4轮免负；双免组合不把其它技能的免异常并成这个来源。
        3494 => [new("negative-immunity", 4, Condition.OwnNegativeGuard, TargetBound: false, GuardReceipt: true, MinimumTurns: 5)],
        2528 => [new("same-type-trigger", 6, Condition.OwnGuard, TargetBound: false,
            Kind: BroadcastContinuationKind.ConditionalSettlement)],
        2269 => [new("delayed-mark-detonation", 4, Condition.Always, TargetBound: false,
            Kind: BroadcastContinuationKind.DelayedSettlement)],
        // 全文只有虚弱/限制换宠的变化招，成功首头可无HP/PP明细；与纯PP补快照分开。
        1426 => [new("weakness", 3, EmptyStart: true, TargetActionReceipt: true),
            new("self-weakness", 3, TargetBound: false, EmptyStart: true)],
        2302 => [new("weakness", 3, EmptyStart: true)],
        1749 => [new("damage-cap", 4, TargetBound: false, IncomingDamageReceipt: true)],
        // 184359：首施不占隐式编号，最后两次分别是第5次结算与第6次免负到期。
        3309 => [new("negative-immunity", 6, Condition.OwnNegativeGuard, TargetBound: false,
            GuardReceipt: true, MinimumTurns: 6)],
        // 184949：下一轮返PP，之后同来源的双防下降仍在，直至第5次结算。
        MirrorPhoenixMechanics.Mirror => [new("target-defense", 5, MissApplies: true),
            new("fear-refund", 1, Condition.FearImmuneRefund, TargetBound: false)],
        // 183347：御临诱导原目标重复原招，千叶闪避独立到下一轮。
        1757 => [new("induce-repeat", 2)],
        // 化羽归尘：只补下一回合一次的合成隐式结算，不冒充多回合连段。
        FeatherDust => [new("feather-dust", FeatherDustImplicitTurns, TargetBound: false, EmptyStart: true)],
        // 残焰幻影：自身护盾/烧伤只认自然回合两段；缺同名头时由Tracker按窗口补第1、2次。
        FlameShadow => [new("flame-shadow", FlameShadowImplicitTurns, TargetBound: false)],
        // 胁天怼灵：窗口上界2段；实际段数由Tracker按白堕分支（禁锢2/诱导1）在创建窗口时写入。
        Coercion => [new("coercion-window", CoercionSealPhases, TargetBound: false)],
        // 召唤草灵：下一自然回合一次必闪结算；同轮真实同名头由Tracker压掉后统一按我方主动动作之后补。
        GrassSpirit => [new("grass-spirit-dodge", GrassSpiritImplicitTurns, TargetBound: false, EmptyStart: true)],
        VajraStrike => [new("evasion", 1, Condition.Always, TargetBound: false, EmptyStart: true)],
        FlowerSeeking => [new("evasion", 1, Condition.LowerCurrentHp, TargetBound: false)],
        ColdMelody => [new("evasion", 1, TargetBound: false), new("extra-pp", 3, Condition.ExtraPp, MissApplies: true)],
        LionArmor => [new("lion-stage-lock", 3, Condition.LionStageLock)],
        Hongpian => [new("self-stage-lock", 3, Condition.OwnStageLock, TargetBound: false)],
        1758 => [new("evasion", 1, TargetBound: false)],
        // 183650 R8：怅语仍在第三次结算，和黯月的独立头共存。
        2647 => [new("guard", 3, Condition.OwnGuard, TargetBound: false, GuardReceipt: true, MinimumTurns: 4)],
        // 双防窗口独立于 GuardFormula 所跟踪的新目标免疫。
        MorpheusMechanics.Sea => [new("power-defense", 1, TargetBound: false)],
        2682 => [new("guard", 6, Condition.OwnGuard, TargetBound: false, GuardReceipt: true)],
        RockBoundary => [new("extra-pp", 3, Condition.ExtraPp)],
        // 205754 R1–R4：仅新目标建立三轮额外耗PP，最后一个同源尾头实收清零。
        IleanaColor => [new("extra-pp", 3, Condition.ExtraPp)],
        // fakedeath R2 首次给原目标额外耗PP，R3–R5 同技能空头仍携带此标记。
        SeaMomentumMechanics.Star => [new("extra-pp", 4, Condition.ExtraPp)],
        2684 => [new("healing-reduction", 3, Condition.HealingDrops25, HealingReceipt: true)],
        // 183548 与用户实测：自己和对手各自抽取减疗，抽中后从下一回合起结算三次。
        AbnormalPotion => [new("potion-healing-reduction", 3, Condition.PotionHealingReduction, EmptyStart: true),
            new("potion-healing-reduction", 3, Condition.PotionHealingReduction, TargetBound: false, EmptyStart: true)],
        // 虚弱无力命中后直接生效，220512后续由原目标正常出招，缺独立结算头。
        1438 => [new("weakness", 3, TargetActionReceipt: true)],
        // 183212 R3：对方没有正强化时，主动忏悔命中也可能没有伤害或属性变动记录。
        1400 => [new("weakness", WeakeningTurns(skill), EmptyStart: true)],
        // 214358 R2：寒冰裁决已命中，原目标正常攻击，此次虚弱结算没有单独的寒冰裁决头。
        1455 => [new("weakness", WeakeningTurns(skill), TargetActionReceipt: true)],
        // 193419 R3/4、R8：原目标正常出招时，干扰的两次虚弱可折入动作，仍独立于尬舞防控。
        1252 => [new("weakness", 2, TargetActionReceipt: true)],
        FireBoost => [new("fire-power-boost", 5, Condition.FirePowerBoost, TargetBound: false)],
        FireDoublePp => [new("fire-double-pp", 4, Condition.FirePpPair)],
        FireWeakness => [new("weakness", 1, Condition.FireWeakening, MissApplies: true)],
        PermanentTargetMarkMechanics.RhythmSkill =>
            [new("guard", FixedGuardTurns(skill, species), TargetBound: false, EmptyStart: true, GuardReceipt: true),
             new("extra-pp", RhythmExtraPpTurns, Condition.RhythmExtraPp)],
        Snowfall => [new("extra-pp", 4, Condition.ExtraPp)],
        1513 => [new("weakness-and-switch-lock", 4, EmptyStart: true)],
        2436 => [new("healing-reduction", 4, HealingReceipt: true)],
        3814 => [new("healing-reduction", 3, Condition.CharmedTargetReduction, HealingReceipt: true)],
        NightKingMechanics.Flame => [new("healing-reduction", 3, Condition.NoPriorDamageReduction, HealingReceipt: true)],
        // 191529：主动当轮已回血，之后4轮继续实收自身回血。被动免控独立，不参与编号。
        2134 => [new("self-recovery", 4, TargetBound: false)],
        // 103558 R2 没有法天头，原目标动作仍报70%；R3 有独立归零结算头。
        2136 => [new("healing-reduction", 2, Condition.Rate70, HealingReceipt: true)],
        // 191529 R3/R8施放，下一轮有独立收尾回执。只跟保命窗口，不跟五轮化境环境。
        LifesavingHair => [new("survival-expiry", 1, Condition.Always, TargetBound: false)],
        // 213755：威力伤害可闪避，减疗仍生效。前四轮见原目标系数，第五轮实收归零。
        FlightDanceMechanics.Fire => [new("healing-reduction", 5, Condition.Always, HealingReceipt: true, MissApplies: true)],
        2502 => [new("healing-reduction", 3, Condition.NegativeImmune)],
        3370 => [new("healing-increase", 5, Condition.Always, TargetBound: false)],
        3466 => [new("healing-reduction", 4)],
        3955 => [new("healing-reduction", 5, Condition.AfterTargetAction)],
        // 般若主动后的两个自然回合各播一次，第三轮仍可能收到同名记录。
        WuShengClarity => [new("power-drain", 2, Condition.Always, TargetBound: false)],
        3771 => [new("negative-immunity", 1, TargetBound: false),
                 new("lemon-accuracy", 4, TargetBound: false)],
        1437 => [new("weakness", 2), new("shield-and-guard", 2, TargetBound: false)],
        1791 => [new("weakness", 3), new("shield", 3, TargetBound: false)],
        3457 => [new("weakness-and-healing", 3, Condition.FreezeImmune)],
        3886 => [new("weakness", 3, Condition.NegativeTarget)],
        2963 => [new("weakness", WeakeningTurns(skill), Condition.FreezeImmune)],
        // 211335 R3–R5：免冻后虚弱已生效，原目标正常出招，服务端未单发银心头。
        SilverHeart => [new("weakness", WeakeningTurns(skill), Condition.FreezeImmune, TargetActionReceipt: true)],
        2903 => [new("weakness", 2, Condition.MagicAboveTwo)],
        1933 => [new("weakness", 3, Condition.Lightning)],
        1674 => [new("weakness", 3, Condition.BloodMoon)],
        1762 => [new("weakness", 1, Condition.Rose, MissApplies: true, TargetActionReceipt: true)],
        3308 => [new("weakness", 3, Condition.PreviousPower)],
        3723 => [new("weakness", 3, Condition.SuperEffectiveHit)],
        1409 => [new("weakness", 3, Condition.GodTarget)],
        // 随机、资源、形态、属性关系没有独立证明时，连空续头也不能证明虚弱成立。
        // 保留完整资料目录，不用最长持续期或“同名”给未知分支强行编号。
        1247 or 1405 or 1415 or 1640 or 1646 =>
            [new("weakness", WeakeningTurns(skill), Condition.Unresolved)],
        1148 or 2008 => [new("weakness", WeakeningTurns(skill), Condition.Always)],
        // 萌态两种伤害下降互斥，但共同的一回合窗口成立；不声称是哪一种。
        3484 => [new("damage-reduction-or-immunity", 1)],
        _ when WeakeningTurns(skill) > 0 => [new("weakness", WeakeningTurns(skill))],
        // 固定防控共用同一播报来源跟踪；即使持续头用type1且带属性/回血，也不抢主招名额。
        _ when FixedGuardTurns(skill, species) > 0 && !KeepsCastPhase(skill) =>
            [new("guard", FixedGuardTurns(skill, species), TargetBound: false, EmptyStart: true, GuardReceipt: true, UseGuardDuration: true)],
        _ => [],
    };
}
