using System.Text.RegularExpressions;

namespace Tianji.Core.Combat;

/// <summary>
/// 防控提醒：从技能描述判断"免疫异常 N 回合"这类防控技能，并解析持续回合。
/// 术语见 protocol/lkb_terms.json：防控 = 一定回合内免疫异常/负面强化。
/// 只负责判定与解析；回合倒计时在 BattleWatcher 里按 0xB0004 推进。
/// </summary>
public static class ControlGuard
{
    /// <summary>完整解析明确互相终止的防控；不把所有不同技能都当互斥。</summary>
    public static bool ReplacesGuard(uint skillId, uint previousSkillId) => (skillId, previousSkillId) is
        (2393, 2394) or (2394, 2393) or (1838, 1839) or (1839, 1838)
        or (3942, 3943) or (3943, 3942) or (3069, 3070) or (3070, 3069)
        or (3240, 3241) or (3241, 3240) or (2227,2228) or (2228,2227)
        or (2861,2859) or (3189,3188);

    /// <summary>震引明光原文、太初觉醒11-14用户确认：换下保留并暂停，返场继续剩余结算。</summary>
    public static bool PersistsOnBench(uint skillId) => skillId is 3383 or 1604;
    internal const uint TimeReversal = 1605;
    /// <summary>A101只明确退场保留免疫，场下是否停表缺证；不能借用震引的暂停结算策略。</summary>
    public static bool KeepsGuardOnLeave(uint skillId) => skillId == 2622 || PersistsOnBench(skillId);

    public static string DurationLabel(GuardState? guard) => guard is null ? "无"
        : guard.Permanent ? "永久" : guard.CountdownUnknown ? "未定"
            : guard.Turns > 0 ? guard.Turns.ToString() : "无";

    public static string ScopeLabel(string scope) => scope switch
    {
        "ControlOnly" => "睡眠、冰冻、恐惧、麻醉、迷惑、混乱、束缚",
        "ControlExceptBind" => "睡眠、冰冻、恐惧、麻醉、迷惑、混乱",
        "ControlExceptBindAndDebuff" => "睡眠、冰冻、恐惧、麻醉、迷惑、混乱与负面强化",
        "SleepFreezeFear" => "睡眠、冰冻、恐惧",
        "SleepFreezeFearBindAndDebuff" => "睡眠、冰冻、恐惧、束缚与负面强化",
        "ControlExceptConfusion" => "睡眠、冰冻、恐惧、麻醉、迷惑、束缚",
        "AllExceptBurn" => "除烧伤外的异常状态",
        "AllExceptCurse" => "除诅咒外的异常状态",
        "AllExceptPoisonParasite" => "除中毒、剧毒、寄生外的异常状态",
        "ControlAndCurse" => "七种控制异常与诅咒",
        "ConfusionAndCurse" => "混乱、诅咒",
        "NonControl" => "烧伤、诅咒、寄生、中毒、剧毒",
        "PureShield" => "冰冻、睡眠、烧伤、中毒、寄生",
        _ => "所有异常状态",
    };
    public static string ShortScopeLabel(string scope) => scope switch
    {
        "NonControl"=>"部分免疫",
        "ControlOnly"=>"控制免疫",
        "ControlExceptBind"=>"控制免疫（束缚除外）",
        "ControlExceptBindAndDebuff"=>"六控及负面免疫",
        "SleepFreezeFear"=>"睡眠、冰冻、恐惧免疫",
        "SleepFreezeFearBindAndDebuff"=>"四控及负面免疫",
        "PureShield"=>"冰冻睡眠及三种掉血异常免疫",
        "ControlExceptConfusion"=>"控制免疫（混乱除外）",
        "AllExceptBurn"=>"异常免疫（烧伤除外）",
        "AllExceptCurse"=>"异常免疫（诅咒除外）",
        "AllExceptPoisonParasite"=>"异常免疫（毒与寄生除外）",
        "ControlAndCurse"=>"控制及诅咒免疫",
        "ConfusionAndCurse"=>"混乱诅咒免疫",
        _=>"防控",
    };
    // 仅供右上角摘要；各来源仍独立倒数，动作播报和悬停不合并。
    public static string ActiveSummary(SpiritState pet)
    {
        if(pet.Died)return "";
        // 181526 R6/R13：服务端只剩恐惧、诅咒时，摘要不再把光守末段算成在场全防控。
        bool partialReceipt = pet.FieldStatusKnown && pet.ImmuneStatus is not (0 or 8191)
            && (pet.ImmuneStatus & 32768) == 0;
        // 天动的低PP登场免疫独立展示，不能盖过天动或析界主动施放的有限防控。
        var active=pet.Guards.Where(g=>g.Active && g.SkillId != GuardLifecycleMechanics.EarthEntrySource
            && !(partialReceipt && g.SkillId == 1097 && g.Scope == "AllAbnormal")).ToArray();
        var full=active.Where(g=>g.Scope=="AllAbnormal").ToArray();
        if ((full.Length == 0 || full.All(g => !g.Permanent && g.CountdownUnknown
                && pet.SummaryGuardReceipts.Any(r => r.Skill == g.SkillId && r.Exact)))
            && GuardSummaryEvidence.Label(pet) is { } confirmed) return confirmed;
        if(full.Length>0)active=full; // 完整防控已覆盖部分免疫，摘要不重复列出。
        var labels = active.GroupBy(g=>g.Scope).OrderBy(g=>g.Key=="NonControl"?1:0).ThenBy(g=>g.Key)
            .Where(g=>!g.Any(x=>x.Permanent)).Select(g=>ShortScopeLabel(g.Key)+LongestDuration(g, pet));
        // 轮回空间仅跟随破启幽王自己的轮回阵，其他来源的防控不会延长空间。
        if (pet.Id == 2806 && active.Any(g => g.SkillId == 2429 &&
            (g.Turns > 0 || g.CountdownUnknown && g.MinimumTurns > 0)))
            labels = labels.Append("轮回");
        return string.Join("·", labels);
    }
    private static string LongestDuration(IGrouping<string, GuardState> guards, SpiritState pet)
    {
        // 不同来源取仍有效的最长时间。同招优先用实际计时（含停表），仅用精确回执补未知值。
        var receipts = guards.Key == "AllAbnormal" && pet.FieldStatusKnown
            && (pet.ImmuneStatus == 8191 || (pet.ImmuneStatus & 32768) != 0)
            ? pet.SummaryGuardReceipts : Array.Empty<SummaryGuardReceipt>();
        int min = 0, max = 0;
        foreach (var g in guards)
        {
            if (g.CountdownUnknown && receipts.Any(r => r.Skill == g.SkillId && r.Exact
                && r.EndsAt > pet.SummaryGuardRound)) continue;
            if (g.CountdownUnknown && g.MaximumTurns <= 0) return "";
            min = Math.Max(min, g.CountdownUnknown ? g.MinimumTurns : g.Turns);
            max = Math.Max(max, g.CountdownUnknown ? g.MaximumTurns : g.Turns);
        }
        foreach (var r in receipts)
        {
            if (r.EndsAt <= pet.SummaryGuardRound || guards.Any(g => g.SkillId == r.Skill && !g.CountdownUnknown)) continue;
            if (!r.Exact) return "";
            int turns = (int)(r.EndsAt - pet.SummaryGuardRound);
            min = Math.Max(min, turns);
            max = Math.Max(max, turns);
        }
        return min > 0 && min == max ? min + "回合" : "";
    }

    /// <summary>原焰首发不获得上场标记，镇狱为2+n=2；非首发n尚未追踪，不猜固定时长。</summary>
    public static int KnownVariableTurns(uint skillId, SpiritState? caster) =>
        skillId == 2393 && caster is { IsOpeningEntry: true } ? 2 : 0;

    /// <summary>
    /// 已有同宠防控期间 KO/持续结算证据的技能。普通回合照常倒数，
    /// 只有已核对的中断且后续结算未执行时暂停；不是“缺同名块就停表”。
    /// 样本与未纳入项见 docs/GUARD_COUNTDOWN_20261111.md。
    /// </summary>
    // 11-14用户补充：朝曦/渚雷双来源在击杀截断时均不结算，分别保留当前轮次。
    public static bool PausesWhenInterrupted(uint skillId) => skillId is
        1541 or 1604 or 1605 or 2682 or 2710 or 2891 or 3037 or 3044 or 3146 or 3180 or 3183 or 3240 or 3267 or
        3383 or 3402 or 3489 or 3490 or 3495 or 3497 or 3598 or 3615 or 3673 or
        3694 or 3768 or 3790 or 3807 or 3810 or 3811 or 3910;

    /// <summary>211041回放的虚实：本宠前段未命中也会跳过后续；不扩展到无证据的其他技能。</summary>
    public static bool PausesAfterMiss(uint skillId) => skillId == 3240;

    /// <summary>在模型应用结算前读取真实 HP。前段在场宠 KO 可能中断双方后续队列。</summary>
    public static HashSet<uint> InterruptedOwners(BattleState state, FightResult result)
    {
        var interrupted = new HashSet<uint>();
        var active = new Dictionary<uint, int> { [state.MyUin] = state.MyActiveIndex, [state.RivalUin] = state.RivalActiveIndex };
        var hp = new Dictionary<(uint, int), int>();
        foreach (var sp in state.MySpirits) if (sp.Id > 0) hp[(state.MyUin, sp.Index)] = sp.Hp;
        foreach (var sp in state.RivalSpirits) if (sp.Id > 0) hp[(state.RivalUin, sp.Index)] = sp.Hp;
        void Observe(uint owner, int index, int after)
        {
            if (!active.TryGetValue(owner, out int current)) return;
            if (index == current && after == 0 && hp.TryGetValue((owner, index), out int before) && before > 0)
            {
                interrupted.Add(state.MyUin);
                interrupted.Add(state.RivalUin);
            }
            hp[(owner, index)] = after;
        }
        foreach (var block in result.Blocks)
        {
            if (block.Value is not AttackResInfo attack) continue;
            // 与 CombatModel.AttackActiveIndex 一致，也覆盖只有头部位号的隐式换入。
            foreach (uint owner in new[] { state.MyUin, state.RivalUin })
            {
                int next = attack.OffenseId == owner && attack.SkillType == CombatSession.SkillTypeChangeSpirit &&
                    attack.SkillId is >= 1 and <= 6 ? (int)attack.SkillId :
                    attack.OffenseId == owner && attack.OffenseIndex > 0 ? attack.OffenseIndex :
                    attack.DefenseId == owner && attack.DefenseIndex > 0 ? attack.DefenseIndex : active[owner];
                if (hp.ContainsKey((owner, next))) active[owner] = next;
            }
            foreach (var affect in attack.AttackAffects)
            {
                // PP-only/空效果里的默认 HP=0 不是击杀；只读确实存在的 HP 信息。
                if (affect.HasHpReceipt())
                    Observe(affect.Id, affect.Index, affect.HpVar.HpLeft);
                if (affect.HasAllHp && affect.AllSpiritsHp.Count >= 6)
                    for (int i = 0; i < affect.AllSpiritsHp.Count; i++)
                        Observe(affect.Id, i + 1, affect.AllSpiritsHp[i]);
            }
        }
        return interrupted;
    }

    private static readonly Regex Turns = new(@"([0-9]+)\s*回合", RegexOptions.Compiled);
    private const string Immunity = @"(?:免疫(?:所有)?(?:异常(?:状态)?|控制(?:类?异常)?)|不会被控制|获得防控)";
    private const string Duration = @"(?<turns>[0-9]{1,2}|[一二三四五六七八九十])\s*回合";
    private static readonly Regex SpecifiedDuration = new(
        Duration + @"(?:(?:内|中)[，、]?)?\s*(?:自身|自己)?\s*" + Immunity + "|" +
        Immunity + @"(?:(?:及|与|和|、)负面(?:强化)?)?" +
        @"(?:(?:并)?召唤[^，。；、：]{1,18}?(?:均持续|持续)|[，,]?(?:均持续|持续))?\s*" + Duration,
        RegexOptions.Compiled);
    private static readonly Regex ConditionalLead = new(
        @"若|如果|则|几率|概率|先手时|后手时|成功时|失败时|首回合|次回合|末回合|后续回合|短暂|暂时|短时间|对手(?:可|会)?$|使对手|忽视对手",
        RegexOptions.Compiled);
    private static readonly char[] ClauseEnd = ['。', '！', '；', ';', '：', ':', '\n'];

    /// <summary>只认与免疫直接相连的明确时长。天气、护盾或连招的时长不参与推断。</summary>
    public static int SpecifiedTurns(string? description)
    {
        if (string.IsNullOrEmpty(description) ||
            !description.Contains("免疫", StringComparison.Ordinal) &&
            !description.Contains("防控", StringComparison.Ordinal) &&
            !description.Contains("不会被控制", StringComparison.Ordinal)) return 0;
        int result = 0;
        foreach (Match match in SpecifiedDuration.Matches(description))
        {
            int start = description.LastIndexOfAny(ClauseEnd, match.Index) + 1;
            if (ConditionalLead.IsMatch(description[start..match.Index])) continue;
            var text = match.Groups["turns"].Value;
            int turns = int.TryParse(text, out var n) ? n : "一二三四五六七八九十".IndexOf(text, StringComparison.Ordinal) + 1;
            if (turns is < 1 or > 12) continue;
            if (result != 0 && result != turns) return 0;
            result = turns;
        }
        return result;
    }

    /// <summary>技能描述是不是防控（免疫异常 + 有持续回合）。</summary>
    public static bool IsControlSkill(string? description) =>
        !string.IsNullOrEmpty(description)
        && description.Contains("免疫异常")
        && description.Contains("回合");

    /// <summary>从描述里取持续回合（阿拉伯/中文都认），取不到给 fallback。</summary>
    public static int ParseTurns(string? description, int fallback = 5)
    {
        if (string.IsNullOrEmpty(description)) return fallback;
        var m = Turns.Match(description);
        if (m.Success && int.TryParse(m.Groups[1].Value, out var n) && n is > 0 and <= 12) return n;

        for (int i = 1; i <= 10; i++)
        {
            var ch = i switch
            {
                1 => "一", 2 => "二", 3 => "三", 4 => "四", 5 => "五",
                6 => "六", 7 => "七", 8 => "八", 9 => "九", _ => "十",
            };
            if (description.Contains(ch + "回合")) return i;
        }
        return fallback;
    }

    /// <summary>
    /// 防控即将消失：回合尾剩 1 回合、且这一方本回合先手
    /// → 下回合照样先手出手后防控就没了。先后手按本回合首个攻击块推（BattleState.FirstActorUin），
    /// 下回合换宠/先制度变了会不准，所以只当提醒，不改任何判定。
    /// </summary>
    public static bool ExpiringSoon(int turnsLeft, bool actedFirst) => turnsLeft == 1 && actedFirst;

    /// <summary>即将消失的提示文字（播报红字 / 卡片红角标悬停共用）。</summary>
    public static string ExpiringText(bool mine) =>
        $"⚠ {(mine ? "我方" : "对方")}防控即将消失（剩 1 回合，先手出手后消失）";

    /// <summary>战况面板的一句话提醒。</summary>
    public static string Describe(int myTurns, int rivalTurns) =>
        rivalTurns > 0
            ? $"防控：对方 {rivalTurns} 回合（免疫中）· 我方 {myTurns}"
            : $"防控：对方无（可控）· 我方 {myTurns}";
}
