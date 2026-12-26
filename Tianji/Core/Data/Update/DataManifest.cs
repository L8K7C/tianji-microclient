using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Tianji.Core.Data.Update;

/// <summary>
/// manifest.json 里 `counts` 区块。行数 = 配置原始行（含重复 id），
/// *Ids = 下游字典实际条数（后写覆盖之后）。
/// </summary>
public sealed class ManifestCounts
{
    [JsonPropertyName("skills")] public int Skills { get; set; }
    [JsonPropertyName("skillIds")] public int SkillIds { get; set; }
    [JsonPropertyName("spirits")] public int Spirits { get; set; }
    [JsonPropertyName("spiritIds")] public int SpiritIds { get; set; }
    [JsonPropertyName("items")] public int Items { get; set; }
    [JsonPropertyName("weathers")] public int Weathers { get; set; }
    [JsonPropertyName("skillDesc")] public int SkillDesc { get; set; }
    [JsonPropertyName("talents")] public int Talents { get; set; }

    [JsonIgnore]
    public bool IsEmpty =>
        Skills == 0 && SkillIds == 0 && Spirits == 0 && SpiritIds == 0 &&
        Items == 0 && Weathers == 0 && SkillDesc == 0 && Talents == 0;

    public static ManifestCounts FromTables(CombatTables tables)
    {
        ArgumentNullException.ThrowIfNull(tables);
        var skillIds = new HashSet<uint>();
        foreach (var row in tables.Skills) skillIds.Add(row.Id);
        var spiritIds = new HashSet<uint>();
        foreach (var row in tables.Spirits) spiritIds.Add(row.Id);
        var descriptionIds = new HashSet<uint>();
        foreach (var row in tables.SkillDescriptions) descriptionIds.Add(row.Id);
        var talentIds = new HashSet<int>();
        foreach (var row in tables.Talents) talentIds.Add(row.Id);

        return new ManifestCounts
        {
            Skills = tables.SkillRows,
            SkillIds = skillIds.Count,
            Spirits = tables.SpiritRows,
            SpiritIds = spiritIds.Count,
            Items = tables.ItemRows,
            Weathers = tables.WeatherRows,
            SkillDesc = descriptionIds.Count,
            Talents = talentIds.Count,
        };
    }

    public bool SameAs(ManifestCounts other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return Skills == other.Skills && SkillIds == other.SkillIds &&
               Spirits == other.Spirits && SpiritIds == other.SpiritIds &&
               Items == other.Items && Weathers == other.Weathers &&
               SkillDesc == other.SkillDesc && Talents == other.Talents;
    }

    public override string ToString() =>
        $"skills={Skills}/{SkillIds}, spirits={Spirits}/{SpiritIds}, items={Items}, " +
        $"weathers={Weathers}, skillDesc={SkillDesc}, talents={Talents}";
}

/// <summary>
/// `next/` 与 `current/` 的完整性标记。旧 current（P0 时代）没有这个文件，
/// 按 legacy schemaVersion=1 处理，不阻断加载；只有 `next/` 缺 manifest 才算坏包。
/// </summary>
public sealed class DataManifest
{
    /// <summary>当前客户端认识的 JSON 结构版本。</summary>
    public const int CurrentSchemaVersion = 1;

    public const string FileName = "manifest.json";

    private static readonly JsonSerializerOptions ReadOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    [JsonPropertyName("schemaVersion")]
    public int SchemaVersion { get; set; } = CurrentSchemaVersion;

    /// <summary>官方 URL 里的版本号，例如 `?60450` → `"60450"`。</summary>
    [JsonPropertyName("sourceVersion")]
    public string SourceVersion { get; set; } = "";

    /// <summary>下载到的 packed 容器原始字节 SHA-256（大写十六进制）。</summary>
    [JsonPropertyName("sourceSha256")]
    public string SourceSha256 { get; set; } = "";

    /// <summary>UTC ISO 8601。</summary>
    [JsonPropertyName("generatedAt")]
    public string GeneratedAt { get; set; } = "";

    [JsonPropertyName("sourceUrl")]
    public string SourceUrl { get; set; } = "";

    [JsonPropertyName("sourceBytes")]
    public long SourceBytes { get; set; }

    [JsonPropertyName("counts")]
    public ManifestCounts Counts { get; set; } = new();

    /// <summary>六份 JSON 的文件名 → SHA-256（不含 manifest 自身）。</summary>
    [JsonPropertyName("files")]
    public Dictionary<string, string> Files { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>读取目录里的 manifest；文件不存在返回 null 且 error=null（legacy），解析失败返回 null 并带 error。</summary>
    public static DataManifest? TryRead(string directory, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(directory)) { error = "目录为空"; return null; }
        var path = Path.Combine(directory, FileName);
        if (!File.Exists(path)) return null;

        try
        {
            var manifest = JsonSerializer.Deserialize<DataManifest>(File.ReadAllText(path), ReadOptions);
            if (manifest is null) { error = "manifest.json 内容为空"; return null; }
            if (manifest.Counts is null) manifest.Counts = new ManifestCounts();
            if (manifest.Files is null) manifest.Files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            return manifest;
        }
        catch (Exception ex)
        {
            error = "manifest.json 解析失败: " + ex.Message;
            return null;
        }
    }

    public static DataManifest? TryRead(string directory) => TryRead(directory, out _);

    public static void Write(string directory, DataManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, FileName);
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(manifest, WriteOptions), new System.Text.UTF8Encoding(false));
        File.Move(temp, path, overwrite: true);
    }

    public void Write(string directory) => Write(directory, this);
}
