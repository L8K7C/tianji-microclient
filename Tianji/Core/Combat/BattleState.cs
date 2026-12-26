namespace Tianji.Core.Combat;

/// <summary>
/// 数据来源标记（三、硬性要求：默认只显示 server / verified；inferred 要开关；unknown 不显示）。
/// 采集层写 server（服务端下发的原始字段），规则层能标 verified / inferred，未知一律 unknown。
/// </summary>
public enum SourceMark
{
    Unknown = 0,
    Inferred = 1,   // 本地按技能/血脉推的（换宠不清等级之外的推断）
    Verified = 2,   // 有独立证据复核过的推断（例：人工基准回放对上）
    Server = 3,     // 服务端帧里直接带出来的
}

/// <summary>
/// 显示策略（三、硬性要求第 1 条）：默认只显示 server / verified；inferred 要开关；unknown 不显示。
/// 第一步先只落判定函数（展示层还没接开关，接上会改变现有角标，和"不改变任何显示"冲突，留到规则表一起切）。
/// </summary>
public static class SourcePolicy
{
    public static bool Show(SourceMark mark, bool showInferred) => mark switch
    {
        SourceMark.Server or SourceMark.Verified => true,
        SourceMark.Inferred => showInferred,
        _ => false,
    };
}

/// <summary>防控来源：服务端 buff / 技能描述推断 / 无。</summary>
public enum GuardSource
{
    None = 0,       // 没有防控
    Inferred = 1,   // 按技能描述推的（规则层，回合自减）
    Verified = 2,   // 规则表里人工核对过的（仍按回合自减）
    Server = 3,     // 留给有明确时长字段的服务端数据；通用 buff cause 不代表时长。
}

/// <summary>
/// 防控：<see cref="Turns"/> 回合、<see cref="Source"/> 来源、<see cref="Skill"/> 技能名（推断来源才有）。
/// 唯一权威是状态层这一份——计数助手/本阵点兵/播报都读它，不许各自再推。
/// </summary>
public sealed class GuardState
{
    private int _turns;
    /// <summary>可报告的精确剩余回合；计时口径不明时不返回上次读数冒充当前倒计时。</summary>
    public int Turns { get => Permanent || CountdownUnknown ? 0 : _turns; set => _turns = value; }
    public bool Permanent { get; set; }
    public bool CountdownUnknown { get; set; }
    public int MinimumTurns { get; set; }
    public int MaximumTurns { get; set; }
    internal int LastKnownTurns => _turns;
    public GuardSource Source { get; set; }
    public string Skill { get; set; } = "";
    public uint SkillId { get; set; }
    public uint RefreshedAtRound { get; set; }
    public uint LastSettledRound { get; set; }
    public uint StartedAtRound { get; set; }
    /// <summary>已结算到本次施放的第几回合；中断暂停时不前进，0表示未观察到起点。</summary>
    public int ElapsedTurns { get; set; }
    public string Scope { get; set; } = "AllAbnormal";

    public bool Active => Permanent || Turns > 0 || CountdownUnknown && (MinimumTurns > 0 || MaximumTurns > 0);

    public void Clear()
    {
        Turns = 0;
        CountdownUnknown = false;
        MinimumTurns = MaximumTurns = 0;
        Permanent = false;
        Source = GuardSource.None;
        Skill = "";
        SkillId = 0;
        RefreshedAtRound = 0;
        LastSettledRound = 0;
        StartedAtRound = 0;
        ElapsedTurns = 0;
        Scope = "AllAbnormal";
    }

    internal GuardState Copy() { var copy = new GuardState(); copy.CopyFrom(this); return copy; }
    internal void CopyFrom(GuardState other)
    {
        _turns = other._turns; Permanent = other.Permanent; CountdownUnknown = other.CountdownUnknown;
        MinimumTurns = other.MinimumTurns; MaximumTurns = other.MaximumTurns;
        Source = other.Source; Skill = other.Skill; SkillId = other.SkillId;
        RefreshedAtRound = other.RefreshedAtRound; LastSettledRound = other.LastSettledRound;
        StartedAtRound = other.StartedAtRound; ElapsedTurns = other.ElapsedTurns; Scope = other.Scope;
    }

    /// <summary>来源标记（source 字段对外只有 server/verified/inferred/unknown 四档）。</summary>
    public SourceMark Mark => Source switch
    {
        GuardSource.Server => SourceMark.Server,
        GuardSource.Verified => SourceMark.Verified,
        GuardSource.Inferred => SourceMark.Inferred,
        _ => SourceMark.Unknown,
    };
}

/// <summary>
/// 战斗中的单只精灵状态 —— 状态层，战斗显示的唯一真相。
/// 字段只描述"现在是什么"，规则（为什么变、还能持续多久）在规则层（<see cref="CombatRules"/> / CombatModel）。
/// </summary>
public sealed class SpiritState
{
    public int Index { get; init; }               // 1-based 队伍位
    public uint Id { get; set; }                  // species id
    public ushort SkinNumber { get; init; }       // 开局按队伍位置下发，0 为默认外观
    public byte Level { get; set; }
    public byte Sex { get; set; }          // 1=♂ 2=♀
    public byte Affiliation { get; set; }  // 血脉 1-based：1亲密 2不弃 3形影 4灵犀 5友好 6初始
    public byte Closeness { get; set; }
    // 保留旧计数使用的 byte 字段；导出单独区分未观测、无效与真实零值。
    internal IntimacyReading? Intimacy { get; set; }
    internal IntimacyReading ObservedIntimacy => Intimacy ?? OwnTraining?.Intimacy ?? default(IntimacyReading);
    public byte? AddPlan => ObservedIntimacy.AddPlan;
    public OwnBattlePanelEvidence? OwnPanelEvidence { get; set; }
    internal OwnTrainingEvidence? OwnTraining { get; set; }
    public ushort Hp { get; set; }
    public ushort MaxHp { get; set; }
    /// <summary>完整开局的初始在场且从未真正换下；返场不恢复，用于原焰首发n=0的已知边界。</summary>
    public bool IsOpeningEntry { get; set; }

    public byte[] Pps { get; } = new byte[4];     // 4 个技能槽剩余 PP

    private byte _knownPpSlots;
    private byte?[]? _ppDisplayFallback;
    private int _pendingPpSlot = -1;

    /// <summary>需要完整 PP 数组的规则，用此属性区分占位全零与已收到的四槽读数。</summary>
    public bool PpKnown
    {
        get => _knownPpSlots == 0b1111;
        set
        {
            _knownPpSlots = value ? (byte)0b1111 : (byte)0;
            _ppDisplayFallback = null;
            ClearPpPreview();
        }
    }

    public byte? KnownPpAt(int slot) => (uint)slot < (uint)Pps.Length && (_knownPpSlots & (1 << slot)) != 0
        ? Pps[slot] : null;

    // 旧版卡片读数独立保存，预扣和上次显示值都不作为结算凭证。
    private byte? PpDisplayBase(int slot) => KnownPpAt(slot) ?? _ppDisplayFallback?[slot];

    internal byte? DisplayedPpAt(int slot)
    {
        if ((uint)slot >= (uint)Pps.Length) return null;
        byte? pp = PpDisplayBase(slot);
        return slot == _pendingPpSlot && pp is > 0 ? (byte)(pp.Value - 1) : pp;
    }

    internal void PreviewPpUse(int slot) => _pendingPpSlot = slot;

    internal void ClearPpPreview() => _pendingPpSlot = -1;

    internal void RecordPp(int slot, byte pp)
    {
        Pps[slot] = pp;
        _knownPpSlots |= (byte)(1 << slot);
        ClearPpDisplaySlot(slot);
    }

    internal void ForgetPp(int slot)
    {
        _knownPpSlots = (byte)(_knownPpSlots & ~(1 << slot));
        ClearPpDisplaySlot(slot);
    }

    internal void RetainPpDisplay(int slot, bool applyPreview)
    {
        byte? pp = applyPreview ? DisplayedPpAt(slot) : PpDisplayBase(slot);
        _knownPpSlots = (byte)(_knownPpSlots & ~(1 << slot));
        if (pp is byte value) (_ppDisplayFallback ??= new byte?[Pps.Length])[slot] = value;
        if (applyPreview && slot == _pendingPpSlot) ClearPpPreview();
    }

    private void ClearPpDisplaySlot(int slot)
    {
        if (_ppDisplayFallback is not null) _ppDisplayFallback[slot] = null;
        if (slot == _pendingPpSlot) ClearPpPreview();
    }

    /// <summary>防控。服务端 buff 优先；没有 buff 时按技能描述推（source=Inferred）。</summary>
    public GuardState Guard { get; } = new();
    /// <summary>独立技能来源；Guard只是供旧界面读取的当前有效防控投影。</summary>
    public Dictionary<uint, GuardState> GuardEffects { get; } = new();
    // 仅右上摘要消费。每次换成新数组，冻结快照与后续结算互不影响。
    internal SummaryGuardReceipt[] SummaryGuardReceipts { get; set; } = [];
    internal uint SummaryGuardRound { get; set; }
    public IEnumerable<GuardState> Guards => GuardEffects.Count > 0 ? GuardEffects.Values
        : (Guard.Active || Guard.CountdownUnknown) ? new[] { Guard } : Array.Empty<GuardState>();
    internal void CaptureLegacyGuard()
    {
        if (GuardEffects.Count == 0 && (Guard.Active || Guard.CountdownUnknown))
            GuardEffects[Guard.SkillId] = Guard.Copy();
    }
    internal GuardState GuardFor(uint skill)
    {
        CaptureLegacyGuard();
        if (!GuardEffects.TryGetValue(skill, out var guard)) GuardEffects[skill] = guard = new() { SkillId = skill };
        return guard;
    }
    internal void RemoveGuard(uint skill)
    {
        CaptureLegacyGuard(); GuardEffects.Remove(skill);
        if (Guard.SkillId == skill) Guard.Clear();
        ProjectGuard();
    }
    internal void ProjectGuard()
    {
        // 思维跳跃和末段追加免疫都按有限回合结算，旧投影的永久标志不能沿用。
        if (Id == DataComputationMechanics.Species &&
            GuardEffects.TryGetValue(DataComputationMechanics.Thought, out var thought))
            thought.Permanent = false;
        foreach (uint skill in GuardEffects.Where(p => !p.Value.Active && !p.Value.CountdownUnknown).Select(p => p.Key).ToArray())
            GuardEffects.Remove(skill);
        // 优先完整异常免疫；不能把长期的选择性免疫冒充完整防控。
        var selected = GuardEffects.Values.OrderByDescending(g => g.Scope == "AllAbnormal" && g.Active)
            .ThenByDescending(g => g.Active).ThenByDescending(g => g.Permanent)
            .ThenByDescending(g => g.CountdownUnknown ? g.MinimumTurns : g.Turns)
            .ThenByDescending(g => g.MaximumTurns).ThenBy(g => g.SkillId).FirstOrDefault();
        if (selected is null) Guard.Clear(); else Guard.CopyFrom(selected);
    }


    public ushort[] SkillIds { get; } = new ushort[4];
    internal int PanelSkillSlot(uint skill) => PanelSkillSlot(SkillIds, skill);
    internal static int PanelSkillSlot(ushort[] skills, uint skill)
    {
        if (skill is 0 or > ushort.MaxValue) return -1;
        int slot = Array.IndexOf(skills, (ushort)skill);
        return slot >= 0 && Array.LastIndexOf(skills, (ushort)skill) == slot ? slot : -1;
    }

    /// <summary>按技能保存的抓瞎剩余使用次数；-1为次数待确认，0不保留。只供展示，不影响真实技能/PP。</summary>
    public Dictionary<uint, int> BlindUsesBySkill { get; } = new();

    /// <summary>血脉专属资源和目标印记的冻结展示；不同观察器使用独立前缀，互不覆盖。</summary>
    public Dictionary<string, TalentDisplayMark> TalentDisplayMarks { get; } = new(StringComparer.Ordinal);
    internal bool? BoarForm { get; set; } // 猪罗万象按登场瞬间判定，未确认时不显示。
    internal string? NatureTeamReceipt { get; set; }

    /// <summary>异常/控制类 buff。<c>Cause</c> 是服务端给的剩余回合；<c>Source</c> 标来源。</summary>
    public List<BuffInfo> Buffs { get; } = new();
    public ushort Proxy { get; set; }

    /// <summary>装备（通常 3 件）：serverID + 基础/特殊属性，悬停详细直接读它。</summary>
    public List<EquipInfo> Equips { get; } = new();
    public int Yang { get; set; }   // 阳标记层数（奇数位技能获得）
    public int Yin { get; set; }    // 阴标记层数（偶数位技能获得）
    public ushort TalentId { get; set; }   // 双方按各自槽位保留开局实收值。对手 0 表示未公开，200 表示明确卸下。
    /// <summary>有效携带编号且 level=0 为未觉醒。物种候选不改变本局觉醒状态。</summary>
    public ushort TalentLevel { get; set; }
    /// <summary>能力等级：0=物攻 1=物防 2=魔攻 3=魔防 4=速度 5=命中 6=闪避 7=暴击</summary>
    public int[] Stages { get; } = new int[8];
    public int Melody { get; set; }        // 塞勒姆·旋律 0..6
    public int Chorus { get; set; }        // 塞勒姆·吟唱 0..3
    public bool Charmed { get; set; }      // 被魅惑（对方塞勒姆效果）
    /// <summary>魅惑悬停文字（按对面塞勒姆的血脉写效果；BloodRules.Refresh 填）。</summary>
    public string CharmNote { get; set; } = "";
    public int Healed { get; set; }        // 本回合被回复的精力（>0 表示被奶）
    public int Demon { get; set; }         // 潘多拉·魔能 0..4
    public bool PandoraShadowUnlocked { get; set; } // 这只潘多拉本局已经主动用过技能
    public bool PandoraShadow { get; set; } // 已由潘多拉自身消耗精力至半血的厄影状态；全局保留
    public bool WuShengMarked { get; set; } // 被乾坤武圣施加的魔障，按目标宠物保留
    public int WuShengSurvivalSourceIndex { get; set; } // 正数=仅由受击至1血推断的来源槽；0=退场/威光施加。来源换下不代表解除。
    public uint WuShengGlowRound { get; set; } // 威光本轮新施加；同次威光伤害/补帧不能立即回收新标记。
    public int ZhanYe { get; set; }        // 武圣斩业之力候选下界；展示必须读取ZhanYeStates，不能把未知当0
    public int ZhanYeStates { get; set; }  // bit0..4=可能层数；0=未追踪，单bit=确定推断值
    public int ZhanActions { get; set; }   // 兼容保留；斩业不再按游侠的主动行动计数
    /// <summary>斩业三项独立余数的展示候选：bit0=0/2、bit1=1/2；0=未知。仅从已追踪的携带候选投影。</summary>
    public int ZhanActionProgressStates { get; set; }
    public int ZhanResistProgressStates { get; set; }
    public int ZhanWeakProgressStates { get; set; }
    /// <summary>涤尘净心携带候选：bit0=未携带、bit1=携带；0=未追踪。</summary>
    public int ZhanPassiveStates { get; set; }

    // 泷景（3380）/ 灵芽（123）：灵露在灵芽一方，灵能在泷景身上
    public int LingLu { get; set; }        // 灵露 0..3：持有灵芽的宠物每次主动出招 +1，换下清零
    public int LingNeng { get; set; }      // 灵能 0..3：泷景清空对手灵露转化而来
    public int LingNengCount { get; set; } // 灵能累计强化次数 0..4：满 4 次释放灵能
    /// <summary>黛山拾翠本次在场的专属清灵露/驱逐机会已用；不表示驱逐成功。</summary>
    public bool DaiShanExpelUsed { get; set; }
    public bool LingYaGiven { get; set; }  // 泷景已触发灵芽（卡片「芽」标记）

    // 砾尊狂狮（3159）/ 鏖斗（76）：斗气 / 白堕 / 禁锢
    public int DouQi { get; set; }         // 斗气 0..100，受威力伤害时 +10*相邻存活队友数，换下消耗一半
    public int BaiDuo { get; set; }        // 白堕 0..5，新目标/对手阵亡/变化技能/队友阵亡获取
    public HashSet<(int Index, uint Id)> BaiDuoTargets { get; } = new(); // 已打过的目标（新目标 +1 白堕）
    public int LianYunUses { get; set; }   // 连云覆日连续使用计数（第 3 回合结算先/后手）
    public uint LianYunLastRound { get; set; }
    public bool NextPiJiaUnconditional { get; set; }
    public int SealTurns { get; set; }     // 禁锢剩余回合（挂在被禁锢的宠物上）
    public uint SealSourceUin { get; set; }
    public byte SealSourceIndex { get; set; }
    public uint SealSourceSkill { get; set; }
    internal bool SealManagedByRules { get; set; }
    /// <summary>游魂：被鏖斗的相邻 50 固伤 / 披甲错戈打死的队友（胁天怼灵 PP 枯竭时复活这些）。</summary>
    public bool YouHun { get; set; }
    /// <summary>鏖斗上场减伤还剩几次主动技能（上场 = 2，用完解除；只做显示）。</summary>
    public int KsEntryUses { get; set; }
    /// <summary>爱丽赛亚登场免控：普通换入一次主动，队友阵亡后补位两次主动。</summary>
    public int RabbitEntryUses { get; set; }
    /// <summary>兔子最后一次受登场保护的主动出手回合；当轮后手仍免控，下一选招清除。只用于展示。</summary>
    public uint RabbitEntryLastUseRound { get; set; }
    /// <summary>锁强：强化等级被锁定的剩余回合（披甲错戈：相邻 2 名队友均阵亡 → 锁定对手强化 3 回合；推断）。</summary>
    public int StageLockTurns { get; set; }
    public uint StageLockStartRound { get; set; }
    public uint StageLockSourceUin { get; set; }
    public byte StageLockSourceIndex { get; set; }
    public bool StageLockUntilTargetLeaves { get; set; }

    // ---- 服务端在攻击头里直接下发的场上状态（VideoCombatProcessConverter.as:51-80 / 105-258）----
    // 游戏每个攻击块都按 offense 一侧 = my*、另一侧 = other* 刷新两边在场宠的状态图标，0 = 去掉。不是推断。
    /// <summary>锁定强化：位掩码 物攻/物防/魔攻/魔防/速度/命中/闪避/暴击，255 = 全部（游戏图标 buff 16「锁定强化」）。</summary>
    public byte IntensifyLock { get; set; }
    /// <summary>免疫异常：位掩码按异常表（睡眠…束缚），bit15 或 8191 = 全部免疫（buff 17）。</summary>
    public ushort ImmuneStatus { get; set; }
    /// <summary>免疫负面强化（buff 18）。</summary>
    public bool ImmuneDebuff { get; set; }
    /// <summary>技能额外消耗 1PP（buff 19）。</summary>
    public bool ExtraPp { get; set; }
    /// <summary>免疫驱逐（buff 20）。</summary>
    public bool ImmuneExpel { get; set; }
    public bool FieldStatusKnown { get; set; }
    /// <summary>护盾值（buff 14）。</summary>
    public int Shield { get; set; }
    /// <summary>攻击头下发的精力回复效果百分比；null=尚未观察，0=移除该场上提示，1..99=减疗，≥100=非减疗。不是剩余回合。</summary>
    public byte? HealingRate { get; set; }
    public uint SealStartRound { get; set; }

    /// <summary>叠嶂扶影（3016）本回合格挡到的对方威力技能 id：下次用叠嶂扶影按它的威力打（SkillTraits.ApplyRound）。</summary>
    public uint BlockedSkillId { get; set; }

    /// <summary>被南雁思归（3352）记录下的这只的技能 id：流徵揄袂（3454）据它的威力提升（SkillTraits.ApplyRound）。</summary>
    public uint RecordedSkillId { get; set; }

    /// <summary>
    /// 气蕴沧溟已确认的剩余连段回合。首段前冻结 min(5, 2 + 对面全队的罡气 B 层数)。
    /// 换下或阵亡即清除；未确认长度时不发布数字。
    /// </summary>
    public int QiYunTurns { get; set; }

    // ---- 血脉标记（BloodRules 推断写入；展示层只读）----

    /// <summary>这只身上的血脉标记图标 key（shiyuan / equation / chongneng / qingfu）；空 = 没有。</summary>
    public string BloodKey { get; set; } = "";
    /// <summary>血脉标记右下角的数字（-1 = 不画数字）。</summary>
    public int BloodCount { get; set; } = -1;
    public int RuinQi { get; set; }
    public int FireFeathers { get; set; }
    public int MedeaMarks { get; set; }
    internal int MorpheusSketchIndex { get; set; }  // 最近一次已知写生的同侧槽位（1-based）。
    public int HeavenFire { get; set; }
    /// <summary>俄尔普斯标记的可能状态集合：bit0=无音阶，bit1～7=音阶，bit8=本局协奏；0=未标记。</summary>
    public ushort OrpheusStates { get; set; }
    public bool OrpheusTalentAssumed { get; set; }
    /// <summary>俄尔普斯自身形态候选：bit0=无形态，bit1=移调，bit2=转调；0=无形态。</summary>
    public byte OrpheusModeStates { get; set; }
    internal int RuinSplash { get; set; } // 本次离场后经所有波及取得的层数，+2也计入4层总额度。
    internal uint RuinSpentRound { get; set; }
    internal bool FeatherStarted { get; set; }
    internal int FeatherPp { get; set; } // 最近服务端绝对 PP；不随本地出招、ack 或回合末再扣减。
    /// <summary>血脉标记悬停全文（多行）。</summary>
    public string BloodTip { get; set; } = "";
    /// <summary>血脉提供的战况摘要，保留这次快照的读数。</summary>
    public string? BloodSummary { get; set; }
    /// <summary>血脉带来的技能威力永久提升（噬元械龙：掠夺 ≤120 + 限伤 ≤140）；技能详细里写 80 → 80+N。</summary>
    public int PowerBonus { get; set; }
    /// <summary>身上的青蚨层数 0..4（对方赑瑞玄龟「鬻财」打上的；推断）。</summary>
    public int QingFu { get; set; }
    /// <summary>属性方程：「能源倾泻」对当前对手的修正结果（如「克制(+1)」）；空 = 不是女帝 / 算不出。</summary>
    public string EquationNote { get; set; } = "";

    /// <summary>罡气（巴哈姆特）：自身标记 A（-1 = 不是巴哈姆特 / 还没上过场）+ 悬停全文；CombatRules.RefreshGang 写。</summary>
    public int GangA { get; set; } = -1;
    public string GangTip { get; set; } = "";
    /// <summary>罡气：这只身上被打入的标记 B 和单只上限（彻甲 2 / 寸劲 1）。</summary>
    public int GangB { get; set; }
    public int GangCap { get; set; } = 2;

    /// <summary>
    /// 舞伴赠礼（希柯莉【共舞】(2)）：0 无；1 = 裁虹之姿下退场 → 舞伴 100 护盾（受击后清）；
    /// 2 = 烬羽之姿下退场 → 舞伴首次造成的伤害 +20 威力（用过威力技能后清）。推断，服务端不下发。
    /// </summary>
    public int DanceGift { get; set; }

    /// <summary>下场/上场重置能力等级：换宠会清掉强化与弱化（SwitchTo 用；原版 onChangePet 不清）。</summary>
    public void ClearStages() => Array.Clear(Stages);

    /// <summary>
    /// 深拷贝：给战斗快照用（<see cref="BattleSnapshot"/>）。数组/列表/集合全部新建，
    /// 规则层之后再怎么改原对象，快照都不会跟着变——这是"展示层只读一份冻结快照"的前提。
    /// </summary>
    public SpiritState Copy()
    {
        var c = new SpiritState
        {
            Index = Index,
            Id = Id,
            SkinNumber = SkinNumber,
            NatureTeamReceipt = NatureTeamReceipt,
            BoarForm = BoarForm,
            Level = Level,
            Sex = Sex,
            Affiliation = Affiliation,
            Closeness = Closeness,
            Intimacy = Intimacy,
            OwnPanelEvidence = OwnPanelEvidence,
            OwnTraining = OwnTraining,
            TalentId = TalentId,
            TalentLevel = TalentLevel,
            Hp = Hp,
            MaxHp = MaxHp,
            IsOpeningEntry = IsOpeningEntry,
            _knownPpSlots = _knownPpSlots,
            _ppDisplayFallback = _ppDisplayFallback?.ToArray(),
            _pendingPpSlot = _pendingPpSlot,
            Proxy = Proxy,
            Yang = Yang,
            Yin = Yin,
            Melody = Melody,
            Chorus = Chorus,
            Charmed = Charmed,
            CharmNote = CharmNote,
            Healed = Healed,
            Demon = Demon,
            PandoraShadowUnlocked = PandoraShadowUnlocked,
            PandoraShadow = PandoraShadow,
            WuShengMarked = WuShengMarked,
            WuShengSurvivalSourceIndex = WuShengSurvivalSourceIndex,
            WuShengGlowRound = WuShengGlowRound,
            ZhanYe = ZhanYe,
            ZhanYeStates = ZhanYeStates,
            ZhanActions = ZhanActions,
            ZhanActionProgressStates = ZhanActionProgressStates,
            ZhanResistProgressStates = ZhanResistProgressStates,
            ZhanWeakProgressStates = ZhanWeakProgressStates,
            ZhanPassiveStates = ZhanPassiveStates,
            LingLu = LingLu,
            LingNeng = LingNeng,
            LingNengCount = LingNengCount,
            DaiShanExpelUsed = DaiShanExpelUsed,
            LingYaGiven = LingYaGiven,
            DouQi = DouQi,
            BaiDuo = BaiDuo,
            LianYunUses = LianYunUses,
            LianYunLastRound = LianYunLastRound,
            NextPiJiaUnconditional = NextPiJiaUnconditional,
            SealTurns = SealTurns,
            SealStartRound = SealStartRound,
            SealSourceUin = SealSourceUin,
            SealSourceIndex = SealSourceIndex,
            SealSourceSkill = SealSourceSkill,
            SealManagedByRules = SealManagedByRules,
            BlockedSkillId = BlockedSkillId,
            RecordedSkillId = RecordedSkillId,
            QiYunTurns = QiYunTurns,
            BloodKey = BloodKey,
            BloodCount = BloodCount,
            RuinQi = RuinQi,
            RuinSplash = RuinSplash,
            RuinSpentRound = RuinSpentRound,
            FireFeathers = FireFeathers,
            MedeaMarks = MedeaMarks,
            MorpheusSketchIndex = MorpheusSketchIndex,
            HeavenFire = HeavenFire,
            OrpheusStates = OrpheusStates,
            OrpheusTalentAssumed = OrpheusTalentAssumed,
            OrpheusModeStates = OrpheusModeStates,
            BloodTip = BloodTip,
            BloodSummary = BloodSummary,
            PowerBonus = PowerBonus,
            QingFu = QingFu,
            EquationNote = EquationNote,
            GangA = GangA,
            GangTip = GangTip,
            GangB = GangB,
            GangCap = GangCap,
            DanceGift = DanceGift,
            YouHun = YouHun,
            KsEntryUses = KsEntryUses,
            RabbitEntryUses = RabbitEntryUses,
            RabbitEntryLastUseRound = RabbitEntryLastUseRound,
            StageLockTurns = StageLockTurns,
            IntensifyLock = IntensifyLock,
            ImmuneStatus = ImmuneStatus,
            ImmuneDebuff = ImmuneDebuff,
            ExtraPp = ExtraPp,
            ImmuneExpel = ImmuneExpel,
            FieldStatusKnown = FieldStatusKnown,
            SummaryGuardReceipts = SummaryGuardReceipts,
            SummaryGuardRound = SummaryGuardRound,
            Shield = Shield,
            HealingRate = HealingRate,
            StageLockStartRound = StageLockStartRound,
            StageLockSourceUin = StageLockSourceUin,
            StageLockSourceIndex = StageLockSourceIndex,
            StageLockUntilTargetLeaves = StageLockUntilTargetLeaves,
        };
        Array.Copy(Pps, c.Pps, Math.Min(Pps.Length, c.Pps.Length));
        Array.Copy(SkillIds, c.SkillIds, Math.Min(SkillIds.Length, c.SkillIds.Length));
        foreach (var blind in BlindUsesBySkill) c.BlindUsesBySkill.Add(blind.Key, blind.Value);
        foreach (var mark in TalentDisplayMarks) c.TalentDisplayMarks.Add(mark.Key, mark.Value);
        Array.Copy(Stages, c.Stages, Math.Min(Stages.Length, c.Stages.Length));
        c.Guard.CopyFrom(Guard);
        foreach (var (skill, effect) in GuardEffects) c.GuardEffects[skill] = effect.Copy();
        c.Buffs.AddRange(Buffs);
        c.Equips.AddRange(Equips);
        foreach (var t in BaiDuoTargets) c.BaiDuoTargets.Add(t);
        return c;
    }

    /// <summary>
    /// 阵亡判定：必须有最大精力（MaxHp &gt; 0）且当前精力为 0。
    /// 数据还没到的宠（MaxHp == 0）不算阵亡——活着的宠物显示"阵亡"曾经就是这个。
    /// </summary>
    public bool Died => MaxHp > 0 && Hp == 0;
    public int HpPercent => MaxHp == 0 ? 0 : (int)(Hp * 100L / MaxHp);

    /// <summary>
    /// 卡片/浮窗上显示的精力百分比：活着（Hp &gt; 0）最少显示 1%，只有真阵亡才是 0%。
    /// <see cref="HpPercent"/> 是整数截断，1/649 这种残血会被算成 0% → 血条全空、浮窗灰字「0%」，
    /// 看上去和阵亡一模一样（真机 pp-115531 第 27 回合我方 1 号位 1/649 就是这样）。
    /// 规则层（奶位推断等）继续用 <see cref="HpPercent"/>，这里只管显示。
    /// </summary>
    public int DisplayPercent => Hp == 0 || MaxHp == 0 ? 0 : Math.Max(1, HpPercent);
}

public readonly record struct DancePartners(int Ally, int Enemy, bool LatestIsAlly)
{
    public int Latest => LatestIsAlly ? Ally : Enemy;

    public DancePartners Bind(int index, bool ally) => ally
        ? new(index, Enemy, true)
        : new(Ally, index, false);

    public DancePartners OnDeath(int index, bool ally)
    {
        if (ally && Ally == index) return new(0, Enemy, false);
        if (!ally && Enemy == index) return new(Ally, 0, Ally != 0);
        return this;
    }
}

/// <summary>
/// 双方对局状态：开战帧 + 回合结算落到这里；展示层只读它，不再回头读 wire 结构。
/// 规则层（CombatModel）是唯一写入方；状态层不推断。
/// </summary>
public sealed class BattleState
{
    public uint MyUin { get; set; }
    public uint RivalUin { get; set; }
    public byte CombatType { get; set; }

    /// <summary>指令条掩码原始字节（= 最近一次我方 0x0B0007 / 0x0B0004 tag3 的 canCombat）。</summary>
    public int CanCombat { get; set; }

    /// <summary>把 <see cref="CanCombat"/> 解成可读的位（CombatStateUtil.as:16-75）。</summary>
    public CombatBar Bar { get; set; }

    /// <summary>最近一次换宠通知（0x0B0007），对手换宠也会记，判边用 <see cref="IsMine"/>。</summary>
    public ReplaceSpirit? LastSpiritChange { get; set; }
    public uint Round { get; set; }
    public byte Finished { get; set; }
    public int ResultType { get; set; }
    public CombatResultInfo? Result { get; set; }
    public string MyName { get; set; } = "";
    public string RivalName { get; set; } = "";

    public int MyGuardian { get; set; }      // 我方守护兽（帧里 guardian）
    public int RivalGuardian { get; set; }   // 对方守护兽（帧里 guardian）
    public GuardianPetStats? MyGuardianStats { get; set; }
    public GuardianPetStats? RivalGuardianStats { get; set; }
    public DateTime StartedAt { get; set; }  // 开战时间

    /// <summary>我方队伍身上有灵芽（对方泷景触发）；灵露按宠物单独记。</summary>
    public bool MyLingYa { get; set; }
    /// <summary>对方队伍身上有灵芽（我方泷景触发）。</summary>
    public bool RivalLingYa { get; set; }
    public bool MyLingYaGiven { get; set; }
    public bool RivalLingYaGiven { get; set; }

    /// <summary>本回合第一个出手的一方（uin）。0 = 本回合还没有攻击块。</summary>
    public uint FirstActorUin { get; set; }

    /// <summary>
    /// 当前天气 / 环境 id（weathers.json）与结束回合。游戏同款（WeatherUILogic）：
    /// 攻击头 weather≠0 时换天气，剩余回合 = skillBgFlag，结束回合 = 当时回合 + skillBgFlag；剩余 = 结束回合 - 当前回合。
    /// </summary>
    public int WeatherId { get; set; }
    /// <summary>已由圣光祝福重置标记及双侧全锁字段确认的全场永久锁强；换局清除。</summary>
    public bool MyHolyBlessingLock { get; set; }
    public bool RivalHolyBlessingLock { get; set; }
    public bool HolyBlessingLock
    {
        get => MyHolyBlessingLock && RivalHolyBlessingLock;
        set { MyHolyBlessingLock = RivalHolyBlessingLock = value; }
    }
    public bool HolyLocked(uint uid) => uid != 0 && (uid == MyUin ? MyHolyBlessingLock : uid == RivalUin && RivalHolyBlessingLock);

    /// <summary>塞勒姆魅惑进度：对手当前这只已连续在场几个自然回合（满 3 挂魅惑）；目标在哪一边、第几位。</summary>
    public int CharmTurns { get; set; }
    public bool CharmTargetMine { get; set; }
    public int CharmTargetIndex { get; set; }
    public uint WeatherEndRound { get; set; }
    public int WeatherLeft => WeatherId == 0 || WeatherEndRound <= Round ? 0 : (int)(WeatherEndRound - Round);
    /// <summary>本回合第一次出手用的技能 id（先制度对账用，0 = 未知）。</summary>
    public uint FirstActorSkillId { get; set; }
    /// <summary>本回合第二个出手的一方（uin）。0 = 只有一个攻击块（对方换宠/道具/阵亡）。</summary>
    public uint SecondActorUin { get; set; }
    /// <summary>本回合第二个出手用的技能 id（0 = 未知）。两边都有技能才能判先制度差。</summary>
    public uint SecondActorSkillId { get; set; }
    /// <summary>本局对手最近一次主动使用的技能，0 表示还未收到出招。</summary>
    public uint LastRivalSkillId { get; set; }
    public RivalTurnAction RivalTurnAction { get; set; }

    /// <summary>每只希柯莉在己方、敌方各有一个舞伴位。0 表示该侧没有舞伴。</summary>
    public DancePartners MyDancePartners { get; set; }
    public DancePartners RivalDancePartners { get; set; }
    public DancePartners PartnersOf(bool mine) => mine ? MyDancePartners : RivalDancePartners;
    public int MyPartnerIndex => MyDancePartners.Latest;
    public int RivalPartnerIndex => RivalDancePartners.Latest;
    public bool MyPartnerOwnSide => MyDancePartners.LatestIsAlly;
    public bool RivalPartnerOwnSide => RivalDancePartners.LatestIsAlly;
    /// <summary>希柯莉对每个敌方位已经用了几次「作用目标为敌方」的技能（满 3 次成为舞伴）：我方希柯莉 → 对方位；对方希柯莉 → 我方位。</summary>
    public Dictionary<int, int> MyDanceHits { get; set; } = new();
    public Dictionary<int, int> RivalDanceHits { get; set; } = new();

    /// <summary>刚换下场的宠物（高亮提示，下一回合开始清掉）。</summary>
    public uint HighlightUin { get; set; }
    public int HighlightIndex { get; set; }

    /// <summary>本局暴击数（帧里 attack.isShaut；原生状态栏「暴击比=%1:%2」= 我方:对方）。</summary>
    public int MyCrits { get; set; }
    public int RivalCrits { get; set; }

    public List<SpiritState> MySpirits { get; } = new();
    public List<SpiritState> RivalSpirits { get; } = new();
    public int MyActiveIndex { get; set; }
    public int RivalActiveIndex { get; set; }

    public SpiritState? MyActive => Find(MySpirits, MyActiveIndex);
    public SpiritState? RivalActive => Find(RivalSpirits, RivalActiveIndex);

    public static SpiritState? Find(List<SpiritState> list, int oneBased)
    {
        foreach (var s in list) if (s.Index == oneBased) return s;
        return null;
    }

    /// <summary>按 uin 取一侧队伍；两边都不是返回 null。</summary>
    public List<SpiritState>? SideOf(uint uin)
    {
        if (uin == MyUin) return MySpirits;
        if (uin == RivalUin) return RivalSpirits;
        return null;
    }

    /// <summary>换宠判边：ReplaceSpirit.id == 我方 uin（CombatPlugin.as:331），与该包的 type 无关。</summary>
    public bool IsMine(uint uin) => uin == MyUin;

    public SpiritState? ActiveOf(bool mine) => mine ? MyActive : RivalActive;

    public int ActiveIndexOf(bool mine) => mine ? MyActiveIndex : RivalActiveIndex;

    public List<SpiritState> SpiritsOf(bool mine) => mine ? MySpirits : RivalSpirits;

    public IEnumerable<SpiritState> AliveMine => MySpirits.Where(s => !s.Died);
    public bool HasAlive => MySpirits.Any(s => !s.Died);

    /// <summary>
    /// 深拷贝（<see cref="BattleSnapshot"/> 用）：双方队伍逐只复制，其余标量字段原样带走。
    /// 只在持有战斗状态锁时调用，拷完就是一份不会再变的读模型。
    /// </summary>
    public BattleState Copy()
    {
        var c = new BattleState
        {
            MyUin = MyUin,
            RivalUin = RivalUin,
            CombatType = CombatType,
            CanCombat = CanCombat,
            Bar = Bar,
            LastSpiritChange = LastSpiritChange,
            Round = Round,
            Finished = Finished,
            ResultType = ResultType,
            Result = Result,
            MyName = MyName,
            RivalName = RivalName,
            MyGuardian = MyGuardian,
            RivalGuardian = RivalGuardian,
            MyGuardianStats = MyGuardianStats,
            RivalGuardianStats = RivalGuardianStats,
            StartedAt = StartedAt,
            MyLingYa = MyLingYa,
            RivalLingYa = RivalLingYa,
            MyLingYaGiven = MyLingYaGiven,
            RivalLingYaGiven = RivalLingYaGiven,
            FirstActorUin = FirstActorUin,
            WeatherId = WeatherId,
            MyHolyBlessingLock = MyHolyBlessingLock,
            RivalHolyBlessingLock = RivalHolyBlessingLock,
            CharmTurns = CharmTurns,
            CharmTargetMine = CharmTargetMine,
            CharmTargetIndex = CharmTargetIndex,
            WeatherEndRound = WeatherEndRound,
            FirstActorSkillId = FirstActorSkillId,
            SecondActorUin = SecondActorUin,
            SecondActorSkillId = SecondActorSkillId,
            LastRivalSkillId = LastRivalSkillId,
            RivalTurnAction = RivalTurnAction,
            MyDancePartners = MyDancePartners,
            RivalDancePartners = RivalDancePartners,
            MyDanceHits = new Dictionary<int, int>(MyDanceHits),
            RivalDanceHits = new Dictionary<int, int>(RivalDanceHits),
            HighlightUin = HighlightUin,
            HighlightIndex = HighlightIndex,
            MyCrits = MyCrits,
            RivalCrits = RivalCrits,
            MyActiveIndex = MyActiveIndex,
            RivalActiveIndex = RivalActiveIndex,
        };
        foreach (var s in MySpirits) c.MySpirits.Add(s.Copy());
        foreach (var s in RivalSpirits) c.RivalSpirits.Add(s.Copy());
        return c;
    }
}
