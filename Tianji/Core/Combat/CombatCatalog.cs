using System.Text.Json;
using System.Text.Json.Serialization;
using Tianji.Core.Data;

namespace Tianji.Core.Combat;

public sealed class CombatSkill
{
    public uint Id { get; init; }
    private readonly string _name = "";
    public string Name { get => PublishedName(Id, _name); init => _name = value; }

    // 只纠正已确认的占位符。正式服后续改名以新表为准，签名原表不改写。
    internal static string PublishedName(uint id, string name) => (id, name) switch
    {
        (3997, "BB1") => "冰霜映魄", (3998, "BB2") => "碎琼乱玉",
        (3999, "BB3") => "裂镜封川", (4000, "BB4") => "断岳凝天",
        (4001, "BB5") => "衔溟缀凇", (4002, "AA1") => "易气澄心",
        (4003, "AA2") => "剑意裁芒", (4004, "AA3") => "镇煞折锐",
        (4005, "AA4") => "霜锋净域", _ => name
    };
    public int Property { get; init; }
    public int AttackType { get; init; }
    public int DamageType { get; init; }
    public string Power { get; init; } = "--";
    public int PpMax { get; init; }
    public int Speed { get; init; }
    public int CatchRate { get; init; }
    public int SuperFormId { get; init; }
    public string Src { get; init; } = "";
    public string Description { get; init; } = "";

    /// <summary>技能表里变化技能写 "--"，原版 int("")=0。</summary>
    public int PowerValue => int.TryParse(Power, out var v) ? v : 0;
}

public sealed class CombatSpirit
{
    public uint Id { get; init; }
    private readonly string _name = "";
    public string Name
    {
        get => (Id, _name) switch { (3447, "BB") => "碎镜冰龙王", (3448, "AA") => "审判者霜刺", _ => _name };
        init => _name = value;
    }
    public int MType { get; init; }
    public int MtypeXml { get; init; }
    public int MSpeed { get; init; }
    public int MspeedXml { get; init; }
    public int Catchrate { get; init; }
    public string Description { get; init; } = "";
    public string IconSrc { get; init; } = "";

    /// <summary>种族六维（spirits.json 的 stats）。面板速度、伤害区间都要它，之前模型里没接等于白导出。</summary>
    public CombatStats Stats { get; init; } = CombatStats.Zero;

    public int[] Features { get; init; } = Array.Empty<int>();

    /// <summary>系别 id（spirits.json 的 features[0]；技能 property 与它同一套编号）。</summary>
    public int Element => Features.Length > 0 ? Features[0] : 0;
}

public sealed class CombatItem
{
    public uint Id { get; init; }
    public string Name { get; init; } = "";
    public int Type { get; init; }
    public int SubType { get; init; }
    public string? SubTypeName { get; init; }
    public string Desc { get; init; } = "";
}

public sealed class CombatWeather
{
    public int Id { get; init; }
    public string Tooltip { get; init; } = "";
}

/// <summary>
/// protocol/combat/data/*.json 的只读索引（tools/export_combat_data.mjs 生成）。
/// 技能表 = SpiritSkillDesProxy（spiritSkill_conf），精灵表 = SpiritDesProxy（spirit_conf）。
/// </summary>
public sealed class CombatCatalog
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
    };

    private readonly Dictionary<uint, CombatSkill> _skills = new();

    public IEnumerable<CombatSkill> AllSkills => _skills.Values;
    private readonly Dictionary<uint, CombatSpirit> _spirits = new();

    /// <summary>全部精灵（改模助手的宠物下拉 / 按名字查编号用）。</summary>
    public IEnumerable<CombatSpirit> AllSpirits => _spirits.Values;
    private readonly Dictionary<uint, CombatItem> _items = new();
    private readonly Dictionary<int, CombatWeather> _weathers = new();
    private Lazy<int>? itemRows, weatherRows;

    private CombatCatalog() { }
    private Lazy<bool>? nativeTables;
    internal bool HasNativeTables => nativeTables?.Value == true;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<uint,CombatSkill> nativeSkills = new();
    private readonly System.Collections.Concurrent.ConcurrentDictionary<uint,CombatSpirit> nativeSpirits = new();

    /// <summary>
    /// 用 Angel.config 转换出的内存行装配；与 <see cref="Load"/> 走同一套模型与后写覆盖语义。
    /// </summary>
    internal static CombatCatalog FromRows(CombatTables tables)
    {
        ArgumentNullException.ThrowIfNull(tables);
        return FromRows(tables.Skills, tables.Spirits, tables.Items, tables.Weathers);
    }

    /// <summary>只要四张行表时的入口（便于 P1 从缓存直接装配）。</summary>
    internal static CombatCatalog FromRows(
        IReadOnlyList<CombatSkillRow> skills,
        IReadOnlyList<CombatSpiritRow> spirits,
        IReadOnlyList<CombatItemRow> items,
        IReadOnlyList<CombatWeatherRow> weathers)
    {
        ArgumentNullException.ThrowIfNull(skills);
        ArgumentNullException.ThrowIfNull(spirits);
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(weathers);

        var catalog = new CombatCatalog
        {
            SkillRows = skills.Count,
            SpiritRows = spirits.Count,
        };

        foreach (var row in skills)
        {
            catalog._skills[row.Id] = new CombatSkill
            {
                Id = row.Id,
                Name = row.Name,
                Property = row.Property,
                AttackType = row.AttackType,
                DamageType = row.DamageType,
                Power = row.Power,
                PpMax = row.PpMax,
                Speed = row.Speed,
                CatchRate = row.CatchRate,
                SuperFormId = row.SuperFormId,
                Src = row.Src,
                Description = row.Description,
            };
        }

        foreach (var row in spirits)
        {
            catalog._spirits[row.Id] = new CombatSpirit
            {
                Id = row.Id,
                Name = row.Name,
                MType = row.MType,
                MtypeXml = row.MtypeXml,
                MSpeed = row.MSpeed,
                MspeedXml = row.MspeedXml,
                Catchrate = row.Catchrate,
                Description = row.Description,
                IconSrc = row.IconSrc,
                Stats = row.Stats,
                Features = (int[])row.Features.Clone(),
            };
        }

        foreach (var row in items)
        {
            catalog._items[row.Id] = new CombatItem
            {
                Id = row.Id,
                Name = row.Name,
                Type = row.Type,
                SubType = row.SubType,
                Desc = row.Desc,
            };
        }

        foreach (var row in weathers)
            catalog._weathers[row.Id] = new CombatWeather { Id = row.Id, Tooltip = row.Tooltip };

        return catalog;
    }

    public int SkillCount => _skills.Count;
    public int SpiritCount => _spirits.Count;
    public int ItemCount { get { _ = itemRows?.Value; return _items.Count; } }
    public int WeatherCount { get { _ = weatherRows?.Value; return _weathers.Count; } }

    /// <summary>配置原始行数（spiritSkill_conf 4,033 / spirit_conf 6,400，含重复 id）。</summary>
    public int SkillRows { get; private set; }
    public int SpiritRows { get; private set; }

    public static CombatCatalog Load(string dataDirectory) => Load(dataDirectory, false);

    internal static CombatCatalog Load(string dataDirectory, bool lazyAuxiliaryTables)
    {
        var catalog = new CombatCatalog();
        catalog.SkillRows = catalog.Read<CombatSkill>(dataDirectory, "spirit_skills.json", s => catalog._skills[s.Id] = s);
        catalog.SpiritRows = catalog.Read<CombatSpirit>(dataDirectory, "spirits.json", s => catalog._spirits[s.Id] = s);
        var directory = Path.GetFullPath(dataDirectory);
        catalog.itemRows = new(() => catalog.Read<CombatItem>(directory, "items.json", s => catalog._items[s.Id] = s));
        catalog.weatherRows = new(() => catalog.Read<CombatWeather>(directory, "weathers.json", s => catalog._weathers[s.Id] = s));
        if (!lazyAuxiliaryTables) { _ = catalog.ItemCount; _ = catalog.WeatherCount; }
        catalog.nativeTables = new(() => ClientNativeServices.OpenTables(directory));
        return catalog;
    }

    private int Read<T>(string directory, string fileName, Action<T> add)
    {
        var json = File.ReadAllText(Path.Combine(directory, fileName));
        var rows = JsonSerializer.Deserialize<List<T>>(json, JsonOptions) ?? new List<T>();
        foreach (var row in rows) add(row);
        return rows.Count;
    }

    public CombatSkill? Skill(uint id) => _skills.TryGetValue(id, out var row)
        ? HasNativeTables ? nativeSkills.GetOrAdd(id, key => ClientNativeServices.ReadRow("skill",key,row)) : row : null;
    public CombatSpirit? Spirit(uint id) => _spirits.TryGetValue(id, out var row)
        ? HasNativeTables ? nativeSpirits.GetOrAdd(id, key => ClientNativeServices.ReadRow("spirit",key,row)) : row : null;
    public CombatItem? Item(uint id) { _ = itemRows?.Value; return _items.GetValueOrDefault(id); }
    public CombatWeather? Weather(int id) { _ = weatherRows?.Value; return _weathers.GetValueOrDefault(id); }
}
