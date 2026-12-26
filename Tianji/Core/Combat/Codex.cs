using System.Globalization;
using System.Text.Json;
using Tianji.Core.Data;

namespace Tianji.Core.Combat;

/// <summary>图鉴：技能描述 + 血脉天赋描述（从客户端配置里抽出来的 JSON）。</summary>
public static class Codex
{
    public sealed record SkillInfo(string Name, string Desc, string Desc2 = "");
    public sealed record TalentInfo(string Name, string Des);

    private static Dictionary<string, SkillInfo> _skills = new();
    private static Dictionary<string, TalentInfo> _talents = new();
    private static bool _loaded;

    public static int SkillCount => _skills.Count;
    public static int TalentCount => _talents.Count;
    public static IEnumerable<int> TalentIds => _talents.Keys.Select(key =>
        ushort.TryParse(key, out var id) ? (int)id : 0).Where(id => id > 0);

    public static void Load(string dataDir, bool force = false)
    {
        if (_loaded && !force) return;
        _loaded = true;
        try
        {
            var s = JsonSerializer.Deserialize<Dictionary<string, RawSkill>>(File.ReadAllText(Path.Combine(dataDir, "skill_desc.json")));
            if (s is not null)
                    _skills = s.ToDictionary(p => p.Key, p => new SkillInfo(
                        CombatSkill.PublishedName(uint.TryParse(p.Key, out uint id) ? id : 0, p.Value.name ?? ""),
                        p.Value.desc ?? "", p.Value.desc2 ?? ""));
        }
        catch { }
        try
        {
            var t = JsonSerializer.Deserialize<Dictionary<string, RawTalent>>(File.ReadAllText(Path.Combine(dataDir, "talents.json")));
            if (t is not null)
                _talents = t.ToDictionary(p => p.Key, p => new TalentInfo(p.Value.name ?? "", p.Value.des ?? ""));
        }
        catch { }
    }

    /// <summary>
    /// 用 Angel.config 转换出的行装配图鉴；与 <see cref="Load"/> 共用同一份静态索引，
    /// 但不受 <c>_loaded</c> 短路影响（P2/P1 可在不重启进程时换表）。
    /// </summary>
    internal static void LoadFrom(CombatTables tables)
    {
        ArgumentNullException.ThrowIfNull(tables);
        LoadFrom(tables.SkillDescriptions, tables.Talents);
    }

    /// <summary>只要两张 Codex 行表时的入口。</summary>
    internal static void LoadFrom(
        IReadOnlyList<CodexSkillRow> descriptions,
        IReadOnlyList<CodexTalentRow> talents)
    {
        ArgumentNullException.ThrowIfNull(descriptions);
        ArgumentNullException.ThrowIfNull(talents);

        var skills = new Dictionary<string, SkillInfo>(descriptions.Count, StringComparer.Ordinal);
        foreach (var row in descriptions)
            skills[row.Id.ToString(CultureInfo.InvariantCulture)] =
                new SkillInfo(CombatSkill.PublishedName(row.Id, row.Name), row.Description, row.Description2);

        var talentMap = new Dictionary<string, TalentInfo>(talents.Count, StringComparer.Ordinal);
        foreach (var row in talents)
            talentMap[row.Id.ToString(CultureInfo.InvariantCulture)] = new TalentInfo(row.Name, row.Des);

        _skills = skills;
        _talents = talentMap;
        _loaded = true;
    }

    private sealed class RawSkill
    {
        public string? name { get; set; }
        public string? desc { get; set; }
        public string? desc2 { get; set; }
    }

    private sealed class RawTalent
    {
        public string? name { get; set; }
        public string? des { get; set; }
    }

    public static SkillInfo? SkillDesc(uint id) =>
        _skills.TryGetValue(id.ToString(CultureInfo.InvariantCulture), out var v) ? v : null;

    public static TalentInfo? TalentDesc(ushort id) =>
        _talents.TryGetValue(id.ToString(CultureInfo.InvariantCulture), out var v) ? v : null;
}
