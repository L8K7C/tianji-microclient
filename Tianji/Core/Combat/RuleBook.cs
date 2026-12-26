namespace Tianji.Core.Combat;

/// <summary>被动规则种类（按物种/血脉匹配）。</summary>
public enum PassiveKind
{
    Salem,      // 塞勒姆 血脉：旋律/吟唱/魅惑
    LingYa,     // 泷景/灵芽：灵露/灵能
    KuangShi,   // 砾尊狂狮/鏖斗：斗气/白堕/禁锢
    WuSheng,    // 乾坤武圣：魔障 / 斩业之力
    Dance,      // 希柯莉：舞伴
    YinYang,    // 拂影游侠：阴阳
    Demon,      // 厄影潘多拉：魔能
    Bud,        // 弥迹辛西娅：花蕾
    GangQi,     // 巴哈姆特：罡气
    Equation,   // 御械女帝：属性方程（显示标记）
}

/// <summary>技能效果种类（按技能 id 匹配）。</summary>
public enum SkillEffectKind
{
    Guard,               // 防控：持续 Turns 回合
    BudStar,             // 星临苏物
    BudSprout,           // 翠芽扶疏
    Layer,               // 层岚风切
    KuangShiBaiDuoHalf,  // 絷药援反
    KuangShiLianYun,     // 连云覆日
    KuangShiSeal,        // 胁天怼灵
    KuangShiAdjacent,    // 披甲错戈
    KuangShiBonus,       // 凌阵躐敌
}

/// <summary>效果目标。</summary>
public enum EffectTarget
{
    Self,          // 自身
    EnemyActive,   // 对方当前宠
    EnemyTarget,   // 对方被本次技能命中的宠
    EnemySide,     // 对方全队/场下
    AllyActive,    // 我方当前宠
    Team,          // 己方全队
    Field,         // 场地/天气
}

/// <summary>一条技能效果：kind + 目标 + 持续回合/数值。</summary>
public sealed record SkillEffect(SkillEffectKind Kind, int Turns = 0, int Value = 0,
    EffectTarget Target = EffectTarget.Self);

/// <summary>
/// 技能库条目：条件（用文字写清楚）、效果列表、来源标记。
/// 数据来自 <c>protocol/combat/rules/skill_rules.json</c> + 由 <c>tools/gen_skill_rules.mjs</c>
/// 从 <c>spirit_skills.json</c> 描述生成的 guard 条目（source=inferred）。
/// </summary>
public sealed class SkillRule
{
    public SkillRule(uint id, string name, SourceMark source, string condition, SkillEffect[] effects)
    {
        Id = id;
        Name = name;
        Source = source;
        Condition = condition;
        Effects = effects;
    }

    public uint Id { get; }
    public string Name { get; }
    public SourceMark Source { get; }
    public string Condition { get; }
    public IReadOnlyList<SkillEffect> Effects { get; }

    /// <summary>完整宝典防控解析来源；与人工实录Verified区分，空值表示没有该层定义。</summary>
    public string GuardKnowledgeSource { get; init; } = "";
    /// <summary>完整解析的异常免疫范围；控制类/除烧伤外不能冒充全异常。</summary>
    public string GuardKnowledgeScope { get; init; } = "AllAbnormal";

    public SkillEffect? Effect(SkillEffectKind kind)
    {
        foreach (var e in Effects) if (e.Kind == kind) return e;
        return null;
    }

    public bool Has(SkillEffectKind kind) => Effect(kind) is not null;

    /// <summary>防控持续回合（没有 Guard 效果返回 0）。</summary>
    public int GuardTurns => Effect(SkillEffectKind.Guard)?.Turns ?? 0;
}

/// <summary>被动条目：物种/血脉条件 + 参数（上限、阈值等），来源标记。</summary>
public sealed class PassiveRule
{
    public PassiveRule(PassiveKind kind, SourceMark source, string condition,
        uint[] species, ushort[] talents, Dictionary<string, int> parameters)
    {
        Kind = kind;
        Source = source;
        Condition = condition;
        Species = species;
        Talents = talents;
        Parameters = parameters;
    }

    public PassiveKind Kind { get; }
    public SourceMark Source { get; }
    public string Condition { get; }
    public IReadOnlyList<uint> Species { get; }
    public IReadOnlyList<ushort> Talents { get; }
    public IReadOnlyDictionary<string, int> Parameters { get; }

    public int P(string key, int fallback = 0) =>
        Parameters.TryGetValue(key, out var v) ? v : fallback;

    public bool Matches(SpiritState sp) =>
        Species.Contains(sp.Id) || (sp.TalentId != 0 && Talents.Contains(sp.TalentId));
}

/// <summary>
/// 规则层入口：采集层/状态层不直接认识"哪只宠有什么被动、哪个技能是防控"，
/// 统一查这里。规则表由 <c>SkillRules.g.cs</c> 生成（勿手改生成文件）。
/// </summary>
public static class RuleBook
{
    private static readonly Dictionary<uint, SkillRule> Skills = new();
    private static readonly List<PassiveRule> Passives = new();

    static RuleBook()
    {
        foreach (var p in SkillRulesData.Passives) Passives.Add(p);
        foreach (var s in SkillRulesData.Skills) Skills[s.Id] = s;
        foreach (var definition in GuardKnowledgeData.Fixed)
        {
            Skills.TryGetValue(definition.Id, out var existing);
            // 已有人工实录或服务端时长优先，知识库补充不覆盖它们。
            if (existing is { GuardTurns: > 0, Source: SourceMark.Verified or SourceMark.Server }) continue;
            var effects = existing?.Effects.Where(e => e.Kind != SkillEffectKind.Guard).ToList() ?? new();
            effects.Add(new SkillEffect(SkillEffectKind.Guard, definition.Turns));
            Skills[definition.Id] = new SkillRule(definition.Id, definition.Name,
                existing?.Source ?? SourceMark.Inferred, "宝典完整解析：自身固定防控", effects.ToArray())
                { GuardKnowledgeSource = definition.Source, GuardKnowledgeScope = definition.Scope };
        }
    }

    public static SkillRule? Skill(uint id) => Skills.TryGetValue(id, out var v) ? v : null;

    /// <summary>按物种/血脉找被动；没有返回 null。</summary>
    public static PassiveRule? PassiveFor(SpiritState? sp)
    {
        if (sp is null) return null;
        foreach (var p in Passives) if (p.Matches(sp)) return p;
        return null;
    }

    public static PassiveRule? PassiveFor(uint speciesId)
    {
        foreach (var p in Passives) if (p.Species.Contains(speciesId)) return p;
        return null;
    }

    public static bool Is(SpiritState? sp, PassiveKind kind) => PassiveFor(sp)?.Kind == kind;

    /// <summary>属性方程（御械女帝）：UI 标记也走规则表，不在界面里写死 id。</summary>
    public static bool IsEquation(SpiritState sp) => Is(sp, PassiveKind.Equation);

    /// <summary>技能是不是防控；是则返回持续回合（来自技能库条目）。</summary>
    public static int GuardTurns(uint skillId) => Skill(skillId)?.GuardTurns ?? 0;

    public static IReadOnlyList<PassiveRule> AllPassives => Passives;
    public static IReadOnlyCollection<SkillRule> AllSkills => Skills.Values;
}
