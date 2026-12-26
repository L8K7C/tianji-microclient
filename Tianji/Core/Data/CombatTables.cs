namespace Tianji.Core.Data;

/// <summary>精灵六维（spirit_conf 的 sm/wg/fy/mg/mk/sd）。少数形态在 XML 里是小数。</summary>
public readonly record struct CombatStats(double Hp, double Atk, double Def, double Ma, double Md, double Spd)
{
    public static readonly CombatStats Zero = new(0, 0, 0, 0, 0, 0);
}

/// <summary>spiritSkill_conf 里的一条 &lt;SpiritSkillDes&gt;（保留原始行，含重复 id）。</summary>
public sealed class CombatSkillRow
{
    public uint Id { get; init; }
    public string Name { get; init; } = "";
    public int Property { get; init; }
    public int AttackType { get; init; }
    public int DamageType { get; init; }

    /// <summary>字符串；"--" 表示变化技能（原版 int("")=0）。</summary>
    public string Power { get; init; } = "";
    public int PpMax { get; init; }
    public int Speed { get; init; }
    public int CatchRate { get; init; }
    public int SuperFormId { get; init; }
    public string SuperFormSrc { get; init; } = "";
    public string Src { get; init; } = "";
    public string Description { get; init; } = "";
    public string Description2 { get; init; } = "";
}

/// <summary>spirit_conf 里的一条 &lt;SpiritDes&gt;（保留原始行，含重复 id）。</summary>
public sealed class CombatSpiritRow
{
    public uint Id { get; init; }
    public string Name { get; init; } = "";

    /// <summary>运行时语义：XML 里没有 mType，SpiritDesProxy 读 @mType 恒失败，所以恒 0。</summary>
    public int MType { get; init; }

    /// <summary>XML 原始 Mtype 属性。</summary>
    public int MtypeXml { get; init; }

    /// <summary>运行时语义：XML 里没有 mSpeed，恒 2。</summary>
    public int MSpeed { get; init; } = 2;

    /// <summary>XML 原始 mspeed 属性。</summary>
    public int MspeedXml { get; init; }
    public int Catchrate { get; init; }
    public CombatStats Stats { get; init; } = CombatStats.Zero;
    public int[] Features { get; init; } = Array.Empty<int>();
    public int[] Group { get; init; } = Array.Empty<int>();
    public string Evolution { get; init; } = "";
    public int EvolutionFormId { get; init; }
    public string Src { get; init; } = "";
    public string IconSrc { get; init; } = "";
    public string PreviewSrc { get; init; } = "";
    public string Description { get; init; } = "";
    public string GetForm { get; init; } = "";
}

/// <summary>ItemConfig 里的一条 &lt;Item&gt;。</summary>
public sealed class CombatItemRow
{
    public uint Id { get; init; }
    public string Name { get; init; } = "";
    public int Price { get; init; }
    public string Desc { get; init; } = "";
    public int Unique { get; init; }
    public int Type { get; init; }
    public int SubType { get; init; }
}

/// <summary>CombatConfig.xml 里的一条 &lt;Weather&gt;。</summary>
public sealed class CombatWeatherRow
{
    public int Id { get; init; }
    public string Tooltip { get; init; } = "";
}

/// <summary>skill_desc 的一行：id → name/description/description2。</summary>
public sealed class CodexSkillRow
{
    public uint Id { get; init; }
    public string Name { get; init; } = "";
    public string Description { get; init; } = "";
    public string Description2 { get; init; } = "";
}

/// <summary>spiritSkill_conf 里的一条 &lt;talentDes&gt;。</summary>
public sealed class CodexTalentRow
{
    public int Id { get; init; }
    public string Name { get; init; } = "";
    public string Des { get; init; } = "";
}

/// <summary>
/// Angel.config 转换后的内存表。行保持配置原始顺序（按 id 稳定排序），
/// 重复 id 由下游字典按“后写覆盖”处理。
/// </summary>
public sealed class CombatTables
{
    internal CombatTables(
        IReadOnlyList<CombatSkillRow> skills,
        IReadOnlyList<CombatSpiritRow> spirits,
        IReadOnlyList<CombatItemRow> items,
        IReadOnlyList<CombatWeatherRow> weathers,
        IReadOnlyList<CodexSkillRow> skillDescriptions,
        IReadOnlyList<CodexTalentRow> talents)
    {
        Skills = skills;
        Spirits = spirits;
        Items = items;
        Weathers = weathers;
        SkillDescriptions = skillDescriptions;
        Talents = talents;
    }

    public IReadOnlyList<CombatSkillRow> Skills { get; }
    public IReadOnlyList<CombatSpiritRow> Spirits { get; }
    public IReadOnlyList<CombatItemRow> Items { get; }
    public IReadOnlyList<CombatWeatherRow> Weathers { get; }
    public IReadOnlyList<CodexSkillRow> SkillDescriptions { get; }
    public IReadOnlyList<CodexTalentRow> Talents { get; }

    public int SkillRows => Skills.Count;
    public int SpiritRows => Spirits.Count;
    public int ItemRows => Items.Count;
    public int WeatherRows => Weathers.Count;
    public int SkillDescriptionRows => SkillDescriptions.Count;
    public int TalentRows => Talents.Count;
}
