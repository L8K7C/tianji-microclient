using System.Text.Encodings.Web;
using System.Text.Json;

namespace Tianji.Core.Data.Update;

/// <summary>
/// 把 P2 的 <see cref="CombatTables"/> 写成现有 `protocol/combat/data/*.json` schema。
/// 只负责落盘，不做校验、不碰 current/；字段名与黄金 JSON 逐字对齐。
/// </summary>
public static class CombatTableWriter
{
    public const string SkillsFile = "spirit_skills.json";
    public const string SpiritsFile = "spirits.json";
    public const string ItemsFile = "items.json";
    public const string WeathersFile = "weathers.json";
    public const string SkillDescFile = "skill_desc.json";
    public const string TalentsFile = "talents.json";

    /// <summary>运行期真正读取的六份文件（combat_items.json 不写、不读）。</summary>
    public static readonly IReadOnlyList<string> FileNames = new[]
    {
        SkillsFile, SpiritsFile, ItemsFile, WeathersFile, SkillDescFile, TalentsFile,
    };

    private static readonly JsonWriterOptions Options = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Indented = false,
    };

    public static void Write(CombatTables tables, string directory)
    {
        ArgumentNullException.ThrowIfNull(tables);
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        Directory.CreateDirectory(directory);

        WriteArray(Path.Combine(directory, SkillsFile), tables.Skills, WriteSkill);
        WriteArray(Path.Combine(directory, SpiritsFile), tables.Spirits, WriteSpirit);
        WriteArray(Path.Combine(directory, ItemsFile), tables.Items, WriteItem);
        WriteArray(Path.Combine(directory, WeathersFile), tables.Weathers, WriteWeather);
        WriteSkillDescriptions(Path.Combine(directory, SkillDescFile), tables.SkillDescriptions);
        WriteTalents(Path.Combine(directory, TalentsFile), tables.Talents);
    }

    private static void WriteArray<T>(string path, IReadOnlyList<T> rows, Action<Utf8JsonWriter, T> writeRow)
    {
        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 64 * 1024);
        using var writer = new Utf8JsonWriter(stream, Options);
        writer.WriteStartArray();
        foreach (var row in rows)
        {
            writer.WriteStartObject();
            writeRow(writer, row);
            writer.WriteEndObject();
        }
        writer.WriteEndArray();
        writer.Flush();
    }

    private static void WriteSkill(Utf8JsonWriter w, CombatSkillRow row)
    {
        w.WriteNumber("id", row.Id);
        w.WriteString("name", row.Name);
        w.WriteNumber("property", row.Property);
        w.WriteNumber("attackType", row.AttackType);
        w.WriteNumber("damageType", row.DamageType);
        w.WriteString("power", row.Power);
        w.WriteNumber("ppMax", row.PpMax);
        w.WriteNumber("speed", row.Speed);
        w.WriteNumber("catchRate", row.CatchRate);
        w.WriteNumber("superFormID", row.SuperFormId);
        w.WriteString("superFormSrc", row.SuperFormSrc);
        w.WriteString("src", row.Src);
        w.WriteString("description", row.Description);
        w.WriteString("description2", row.Description2);
    }

    private static void WriteSpirit(Utf8JsonWriter w, CombatSpiritRow row)
    {
        w.WriteNumber("id", row.Id);
        w.WriteString("name", row.Name);
        w.WriteNumber("mType", row.MType);
        w.WriteNumber("mtypeXml", row.MtypeXml);
        w.WriteNumber("mSpeed", row.MSpeed);
        w.WriteNumber("mspeedXml", row.MspeedXml);
        w.WriteNumber("catchrate", row.Catchrate);

        w.WriteStartObject("stats");
        WriteNumber(w, "hp", row.Stats.Hp);
        WriteNumber(w, "atk", row.Stats.Atk);
        WriteNumber(w, "def", row.Stats.Def);
        WriteNumber(w, "ma", row.Stats.Ma);
        WriteNumber(w, "md", row.Stats.Md);
        WriteNumber(w, "spd", row.Stats.Spd);
        w.WriteEndObject();

        WriteIntArray(w, "features", row.Features);
        WriteIntArray(w, "group", row.Group);
        w.WriteString("evolution", row.Evolution);
        w.WriteNumber("evolutionFormID", row.EvolutionFormId);
        w.WriteString("src", row.Src);
        w.WriteString("iconSrc", row.IconSrc);
        w.WriteString("previewSrc", row.PreviewSrc);
        w.WriteString("description", row.Description);
        w.WriteString("getForm", row.GetForm);
    }

    private static void WriteItem(Utf8JsonWriter w, CombatItemRow row)
    {
        w.WriteNumber("id", row.Id);
        w.WriteString("name", row.Name);
        w.WriteNumber("price", row.Price);
        w.WriteString("desc", row.Desc);
        w.WriteNumber("unique", row.Unique);
        w.WriteNumber("type", row.Type);
        w.WriteNumber("subType", row.SubType);
    }

    private static void WriteWeather(Utf8JsonWriter w, CombatWeatherRow row)
    {
        w.WriteNumber("id", row.Id);
        w.WriteString("tooltip", row.Tooltip);
    }

    private static void WriteSkillDescriptions(string path, IReadOnlyList<CodexSkillRow> rows)
    {
        var map = new Dictionary<uint, CodexSkillRow>();
        foreach (var row in rows) map[row.Id] = row;

        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 64 * 1024);
        using var writer = new Utf8JsonWriter(stream, Options);
        writer.WriteStartObject();
        foreach (var (id, row) in map)
        {
            writer.WriteStartObject(id.ToString(System.Globalization.CultureInfo.InvariantCulture));
            writer.WriteString("name", row.Name);
            writer.WriteString("desc", row.Description);
            writer.WriteString("desc2", row.Description2);
            writer.WriteEndObject();
        }
        writer.WriteEndObject();
        writer.Flush();
    }

    private static void WriteTalents(string path, IReadOnlyList<CodexTalentRow> rows)
    {
        var map = new Dictionary<int, CodexTalentRow>();
        foreach (var row in rows) map[row.Id] = row;

        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 64 * 1024);
        using var writer = new Utf8JsonWriter(stream, Options);
        writer.WriteStartObject();
        foreach (var (id, row) in map)
        {
            writer.WriteStartObject(id.ToString(System.Globalization.CultureInfo.InvariantCulture));
            writer.WriteString("name", row.Name);
            writer.WriteString("des", row.Des);
            writer.WriteEndObject();
        }
        writer.WriteEndObject();
        writer.Flush();
    }

    private static void WriteIntArray(Utf8JsonWriter w, string name, IReadOnlyList<int> values)
    {
        w.WriteStartArray(name);
        foreach (var value in values) w.WriteNumberValue(value);
        w.WriteEndArray();
    }

    /// <summary>XML 里六维可能是 86.7；整数写整数，保持与黄金 JSON 同样的数字语义。</summary>
    private static void WriteNumber(Utf8JsonWriter w, string name, double value)
    {
        if (!double.IsFinite(value)) { w.WriteNumber(name, 0); return; }
        var rounded = Math.Round(value);
        if (Math.Abs(value - rounded) < 1e-9 && rounded >= long.MinValue && rounded <= long.MaxValue)
            w.WriteNumber(name, (long)rounded);
        else
            w.WriteNumber(name, value);
    }
}
