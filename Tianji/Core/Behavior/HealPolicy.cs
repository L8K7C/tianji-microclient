using System.Text.RegularExpressions;

namespace Tianji.Core.Behavior;

/// <summary>治疗技能的作用面。</summary>
public enum HealScope
{
    None,
    SelfOnly,
    Ally,   // 单个队友
    Team,   // 我方/己方全体
}

/// <summary>技能描述里写的"奶谁"。</summary>
public enum HealPick
{
    Static,        // 没写具体目标：奶"最重要"的那只 = 精力上限最高的存活队友
    First,         // 首位存活宠物（按队伍顺序）
    LowestHp,      // 血量最低 / 受伤最重 / 最虚弱 / 重伤 / 危急
    HighestMaxHp,  // 精力上限最高
    HighestHp,     // 当前精力最高
    LowestMaxHp,   // 最大生命值（精力上限）最低
    LowestHpValue, // 当前血量（绝对值）最低
}

/// <summary>一条技能描述解析出来的奶法：作用面 + 选谁 + 是否只奶场下。</summary>
public readonly record struct HealPlan(HealScope Scope, HealPick Pick, bool BenchOnly, int PreHealPercent = 0)
{
    public static readonly HealPlan None = new(HealScope.None, HealPick.Static, false);

    internal bool ProjectHealerOnField { get; init; }
    internal int? ExtraPpTarget { get; init; }

    /// <summary>会奶队友（单体或全体）。</summary>
    public bool HealsMates => Scope is HealScope.Ally or HealScope.Team;

    /// <summary>描述里写了具体的选人规则（不是"没写，按默认"）。</summary>
    public bool Specific => Pick != HealPick.Static;
}

/// <summary>奶位候选：卡片下标 / 当前精力百分比 / 精力上限 / 是否存活 / 当前精力。</summary>
public readonly record struct HealCandidate(int Index, int HpPercent, int MaxHp, bool Alive, int Hp = 0,
    int HealingRate = 100, int? FlatReduction = 0, bool HealingBlocked = false);

/// <summary>
/// 奶位判定：只看技能描述文本（spirit_skills.json 的 description），不依赖服务器下发。
/// 证据见 docs/modules/HEAL_PREDICT.md：治疗语义写在描述里。
/// 注意：高亮的是**被奶的目标**（首奶），不是奶妈本身。
///
/// 2026-10-30 重写（玩家反馈"全部宠物都变成高亮了"）：
/// - 以前整段描述里只要出现"全体"+"精力"就当全体奶，于是"回复自身全体技能PP""回复自身全体生命值"
///   这类自奶/回 PP 也点亮全队；而且全体奶直接把所有存活宠全部高亮。
/// - 现在按分句解析：治疗动词、精力/生命、队友目标必须在**同一个分句**里；"回复自身…"、吸取、
///   只回 PP、"精力不可恢复"都不算奶队友。
/// - 整队只高亮**一只**：描述写了选谁（首位 / 血量最低 / 精力上限最高 / 精力最高 / 场下）就按它选，
///   没写（包括全体奶）就选"最重要"的那只 = 精力上限最高的存活队友。那只阵亡了就顺位到下一只。
/// </summary>
public static class HealPolicy
{
    private static readonly Regex Clause = new(@"[。；;！!，,]|并|同时|且|则", RegexOptions.Compiled);
    private static readonly Regex SelfHeal = new(@"(回复|恢复)自身(?![与和及、]|队友)", RegexOptions.Compiled);

    private static readonly string[] HealWords = { "回复", "恢复", "治疗", "医治", "回血" };
    private static readonly string[] ImplyHp = { "治疗", "医治", "回血" };
    private static readonly string[] HpWords = { "精力", "生命", "HP", "血量", "血" };
    private static readonly string[] NoHeal = { "不可恢复", "无法恢复", "不可回复", "无法回复" };
    private static readonly string[] Drain = { "汲取", "吸取" };
    private static readonly string[] Foe = { "对手", "对方", "敌方" };
    private static readonly string[] Own = { "队友", "己方", "我方" };
    private static readonly string[] MateWords = { "队友", "场下", "全体", "全员", "宠物" };
    private static readonly string[] SingleMateWords = { "一只", "一名", "单个", "特定", "指定" };
    private static readonly string[] TeamWords = { "全体", "全员" };

    /// <summary>这些是"按队友数量加成"的说明，不是选人规则（例：天界之花"重伤的队友数会提升治疗量"）。</summary>
    private static readonly string[] ScalingWords = { "队友数", "队友数量", "数量", "个数", "数目" };

    private static readonly string[] FirstWords = { "首位" };
    private static readonly string[] LowWords =
        { "血量最低", "血量最少", "生命最低", "生命最少", "精力最低", "精力最少", "受伤最重", "最虚弱", "重伤", "危急", "濒死", "精力不济" };
    private static readonly string[] MaxWords = { "精力上限最高", "血量上限最高", "生命上限最高", "上限最高" };
    private static readonly string[] HighWords = { "精力最高", "血量最高", "生命最高" };
    private static readonly string[] MinMaxWords = { "最大生命值最低", "最大精力最低", "生命上限最低", "精力上限最低", "血量上限最低" };
    private static readonly string[] LowValueWords = { "当前血量最低", "当前精力最低", "当前生命值最低", "当前生命最低" };

    /// <summary>选人短语（判断"回的是不是精力"之前要先去掉：'血量最低的队友回复PP' 回的是 PP）。</summary>
    private static readonly string[] TargetPhrases =
        MinMaxWords.Concat(LowValueWords).Concat(MaxWords).Concat(FirstWords).Concat(LowWords).Concat(HighWords).ToArray();

    private static bool Any(string s, string[] words)
    {
        foreach (var w in words) if (s.Contains(w, StringComparison.Ordinal)) return true;
        return false;
    }

    /// <summary>把一条技能描述解析成奶法。多个分句都奶队友时，写了具体选人规则的那句优先。</summary>
    public static HealPlan Plan(string? description)
    {
        if (string.IsNullOrWhiteSpace(description)) return HealPlan.None;
        HealPlan? best = null;
        bool self = false;
        foreach (var raw in Clause.Split(description))
        {
            if (raw.Length == 0 || !Any(raw, HealWords)) continue;
            if (Any(raw, NoHeal)) continue;
            var c = raw.Replace("自身全体", "自身", StringComparison.Ordinal);

            var bare = c;
            foreach (var k in TargetPhrases) bare = bare.Replace(k, "", StringComparison.Ordinal);
            if (!Any(bare, HpWords) && !Any(c, ImplyHp)) continue;           // 只回 PP

            if (Any(c, Drain) || SelfHeal.IsMatch(c)) { self = true; continue; }   // 吸血 / 回复自身
            if (Any(c, Foe) && !Any(c, Own)) continue;                         // 说的是对手的回复
            if (!Any(c, MateWords)) { self = true; continue; }

            // "重伤的队友数会提升治疗量"是在说加成，不是在说"选重伤的那只"。
            bool scaling = Any(c, ScalingWords);
            var pick = scaling ? HealPick.Static
                : Any(c, MinMaxWords) ? HealPick.LowestMaxHp
                : Any(c, LowValueWords) ? HealPick.LowestHpValue
                : Any(c, FirstWords) ? HealPick.First
                : Any(c, LowWords) ? HealPick.LowestHp
                : Any(c, MaxWords) ? HealPick.HighestMaxHp
                : Any(c, HighWords) ? HealPick.HighestHp
                : HealPick.Static;
            // 未指定单只/选人规则的「场下队友」是群体回复，不预测成某一只奶位。
            bool singleMate = pick != HealPick.Static || Any(c, SingleMateWords);
            bool benchGroup = c.Contains("场下", StringComparison.Ordinal) && !singleMate;
            var scope = (pick == HealPick.Static && Any(c, TeamWords)) || benchGroup ? HealScope.Team : HealScope.Ally;
            // "只奶场下"只对单体奶生效：全体奶里的"场下"多半是"与场下队友联合"这类条件/参与者。
            var benchOnly = scope == HealScope.Ally && c.Contains("场下", StringComparison.Ordinal);
            var plan = new HealPlan(scope, pick, benchOnly);
            if (best is null || Prefer(plan, best.Value)) best = plan;
        }
        if (best is { } b) return b;
        return self ? new HealPlan(HealScope.SelfOnly, HealPick.Static, false) : HealPlan.None;
    }

    /// <summary>
    /// 多条治疗分句的取舍：写了具体选人规则的单体奶优先；都是"没写挑谁"时，全体奶优先于单体奶
    /// （全体覆盖所有人，单体只覆盖一个，玩家更想知道"这口奶主要落在谁身上"时全体奶更有信息量）。
    /// </summary>
    private static bool Prefer(HealPlan candidate, HealPlan current)
    {
        if (candidate.Specific && !current.Specific) return true;
        if (!candidate.Specific && current.Specific) return false;
        return candidate.Scope == HealScope.Team && current.Scope != HealScope.Team;
    }

    /// <summary>
    /// 怅语别吟（美狄亚，2647）：数据文件只有简述"为场下特定宠物提供精力与pp回复"，选谁写在宝典的技能解析里，
    /// 而且随本次用完后的 PP 余量变：余量 2 → 场下最大生命值最低的存活队友；余量 1/0 → 场下当前血量最低的存活队友。
    /// </summary>
    public const int ChangYuBieYin = 2647;
    public const int DiaoLongRuHuaHun = 3748;

    /// <summary>
    /// 按技能 id + 当前 PP 给奶法：有解析覆盖的技能（见上）按解析，其余按描述 <see cref="Plan(string?)"/>。
    /// <paramref name="ppNow"/> = 这个技能当前剩余 PP，-1 = 不知道（按满 PP 算）。
    /// </summary>
    public static HealPlan PlanFor(int skillId, string? description, int ppNow, int ppMax = 3)
    {
        if (ppNow == 0) return HealPlan.None;   // 没有可用 PP，不能预测这一口主动单体奶。
        if (skillId == ChangYuBieYin)
        {
            int now = ppNow >= 0 ? ppNow : ppMax;
            if (now <= 0) return HealPlan.None;               // PP 用完，这口奶出不来
            int after = now - 1;                              // 本次使用扣除后的余量
            return new HealPlan(HealScope.Ally, after >= 2 ? HealPick.LowestMaxHp : HealPick.LowestHpValue, true);
        }
        return Plan(description);
    }

    /// <summary>
    /// 奶位只预测已核定的 PP 回复。时光倒流 / 圣灵滋养先群体回血再挑 PP 位；
    /// 竹影凝弦先选定最低精力队友，再为同一目标回复精力与 PP。
    /// </summary>
    public static HealPlan PpPlanFor(int skillId, int ppNow, bool extraPpCost = false, int sketchTarget = -1)
    {
        if (ppNow == 0) return HealPlan.None;
        // 雕龙入画魂用出招前的 PP 作为储能；额外耗 PP 才额外少一层。
        int charge = ppNow - (extraPpCost ? 1 : 0);
        return skillId switch
        {
            1605 => new HealPlan(HealScope.Ally, HealPick.LowestHpValue, true, 30) { ProjectHealerOnField = true },
            1827 => new HealPlan(HealScope.Ally, HealPick.LowestHpValue, true, 20) { ProjectHealerOnField = true },
            1871 => new HealPlan(HealScope.Ally, HealPick.LowestHpValue, true) { ProjectHealerOnField = true },
            ChangYuBieYin => PlanFor(skillId, null, ppNow) with { ProjectHealerOnField = true },
            DiaoLongRuHuaHun when charge >= 3 => new HealPlan(HealScope.Ally, HealPick.LowestMaxHp, true)
            {
                ProjectHealerOnField = true,
                ExtraPpTarget = charge >= 5 && sketchTarget >= 0 ? sketchTarget : null,
            },
            _ => HealPlan.None
        };
    }

    /// <summary>这条技能描述的治疗作用面。</summary>
    public static HealScope Scope(string? description) => Plan(description).Scope;

    public static bool HealsTeam(string? description) => Plan(description).HealsMates;

    /// <summary>描述里是否指定"受伤最重/生命最低"这类目标。</summary>
    public static bool IsLowestHp(string? description) => Plan(description).Pick == HealPick.LowestHp;

    /// <summary>
    /// 按技能描述选首奶（兼容旧调用）。永远排除奶妈自己；返回卡片下标，没有可选目标返回 -1。
    /// </summary>
    /// <summary>取第一只能治疗的宠物对应的主奶位。</summary>
    public static int PickOneTarget(IReadOnlyList<HealCandidate> allies,
        IEnumerable<(int Index, HealPlan Plan)> healers, int activeIndex = -1) =>
        PickPpTargets(allies, healers, activeIndex).Primary;

    /// <summary>按奶妈队伍顺序选择一个可用方案，保留同一招额外回复的目标。</summary>
    public static (int Primary, int Extra) PickPpTargets(IReadOnlyList<HealCandidate> allies,
        IEnumerable<(int Index, HealPlan Plan)> healers, int activeIndex = -1)
    {
        foreach (var (index, plan) in healers)
        {
            if (!allies.Any(a => a.Index == index && a.Alive)) continue;
            // 需要预判换上出招时，以施法者所在的位置为出战位。
            int activeAtCast = plan.ProjectHealerOnField ? index : activeIndex;
            int target = PickTarget(allies, plan, index, activeAtCast);
            if (target < 0)
            {
                // 有可治疗队友但无法唯一确定本招的奶位时，不改亮下一位奶妈的目标。
                if (plan.PreHealPercent > 0 && allies.Any(a => a.Alive && a.Index != index && a.Index != activeAtCast))
                    return (-1, -1);
                continue;
            }
            int extra = plan.ExtraPpTarget is int sketch && sketch != target && sketch != index && sketch != activeAtCast
                && allies.Any(a => a.Index == sketch && a.Alive) ? sketch : -1;
            return (target, extra);
        }
        return (-1, -1);
    }

    public static int PickTarget(IReadOnlyList<HealCandidate> allies, string? description, int healerIndex) =>
        PickTarget(allies, Plan(description), healerIndex);

    /// <summary>
    /// 按奶法选**一只**首奶：只在存活队友里选（阵亡的自动跳过 = 顺位到下一只），永远排除奶妈自己；
    /// 描述写"场下"就再排除当前出战的那只（<paramref name="activeIndex"/>，卡片下标，-1 = 不排除）。
    /// 平手按卡片顺序（队伍顺序）取靠前的。返回卡片下标，没有可选目标返回 -1。
    /// </summary>
    public static int PickTarget(IReadOnlyList<HealCandidate> allies, HealPlan plan, int healerIndex, int activeIndex = -1)
    {
        // 2026-10-31 玩家确认：全体奶（例：阿努拉尼「亡灵续曲」回复己方全体精力）不亮任何一只，只有单体奶才亮目标。
        if (plan.Scope != HealScope.Ally) return -1;
        var alive = new List<HealCandidate>(allies.Count);
        foreach (var a in allies)
        {
            if (!a.Alive || a.Index == healerIndex) continue;
            if (plan.BenchOnly && a.Index == activeIndex) continue;
            alive.Add(a);
        }
        if (alive.Count == 0) return -1;

        // 双鱼 / 白狐在挑 PP 位前已为场下全体回血；满血封顶后最低精力的队友可能改变。
        int preHeal = plan.PreHealPercent > 0
            ? (int)((long)allies.FirstOrDefault(a => a.Index == healerIndex).MaxHp * plan.PreHealPercent / 100)
            : 0;
        if (preHeal > 0 && plan.Pick == HealPick.LowestHpValue)
        {
            var afterHeal = alive.Select(a => (a.Index, Hp: AfterGroupHeal(a, preHeal))).ToArray();
            var best = afterHeal.OrderBy(a => a.Hp.Max).ThenBy(a => a.Index).First();
            // 治疗顺序不明时，只有各可能值下都选中同一宠物才点亮。
            return afterHeal.Any(a => a.Index != best.Index
                && (a.Hp.Min < best.Hp.Max || a.Hp.Min == best.Hp.Max && a.Index < best.Index)) ? -1 : best.Index;
        }

        IEnumerable<HealCandidate> order = plan.Pick switch
        {
            HealPick.First => alive.OrderBy(a => a.Index),
            HealPick.LowestHp => alive.OrderBy(a => a.HpPercent).ThenByDescending(a => a.MaxHp).ThenBy(a => a.Index),
            HealPick.HighestHp => alive.OrderByDescending(a => a.Hp).ThenBy(a => a.Index),
            HealPick.LowestMaxHp => alive.OrderBy(a => a.MaxHp).ThenBy(a => a.Index),
            HealPick.LowestHpValue => alive.OrderBy(a => a.Hp).ThenBy(a => a.Index),
            _ => alive.OrderByDescending(a => a.MaxHp).ThenBy(a => a.Index),   // Static / HighestMaxHp
        };
        return order.First().Index;
    }

    private static (int Min, int Max) AfterGroupHeal(HealCandidate target, int heal)
    {
        if (target.HealingBlocked) return (target.Hp, target.Hp);
        int cap(int amount) => Math.Min(target.MaxHp, target.Hp + amount);
        int scaled = heal * target.HealingRate / 100;
        if (target.FlatReduction is not int flat) return (target.Hp, cap(scaled));
        if (flat == 0) return (cap(scaled), cap(scaled));
        int before = Math.Max(1, heal - flat) * target.HealingRate / 100;
        int after = Math.Max(1, scaled - flat);
        return (cap(Math.Min(before, after)), cap(Math.Max(before, after)));
    }
}
