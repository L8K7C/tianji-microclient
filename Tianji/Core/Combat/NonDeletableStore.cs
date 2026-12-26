using System.IO.Compression;
using System.Text;
using System.Text.Json;

namespace Tianji.Core.Combat;

/// <summary>
/// 提供 HashSet 给 0xB0005 换技能包拦截。只做本地判定，不校验签名。
/// </summary>
public static class NonDeletableStore
{
    public static readonly HashSet<ushort> Skills = new();
    private static readonly HashSet<ushort> Manual = new();
    private static readonly HashSet<ushort> Excluded = new();
    public static int Uin { get; private set; }
    public static bool Loaded { get; private set; }
    public static bool NeedsMigration { get; private set; }

    public static bool Contains(int skill) => Loaded && skill > 0 && skill <= ushort.MaxValue && Skills.Contains((ushort)skill);

    public static IReadOnlyCollection<ushort> All => Skills;

    public static bool Add(int skill)
    {
        if (skill <= 0 || skill > ushort.MaxValue) return false;
        bool added = Skills.Add((ushort)skill);
        if (added)
        {
            Excluded.Remove((ushort)skill);
            if (!PpImmunity.Contains((uint)skill)) Manual.Add((ushort)skill);
        }
        Loaded = Skills.Count > 0;
        return added;
    }

    public static bool Remove(int skill)
    {
        if (skill <= 0 || skill > ushort.MaxValue) return false;
        bool removed = Skills.Remove((ushort)skill);
        if (removed)
        {
            Manual.Remove((ushort)skill);
            Excluded.Add((ushort)skill);
        }
        Loaded = Skills.Count > 0;
        return removed;
    }

    public static void SaveJson(string path)
    {
        var ids = Skills.OrderBy(x => x).Select(x => (int)x).ToArray();
        var json = JsonSerializer.Serialize(new { schemaVersion = 2, uin = Uin, skills = ids,
            manualSkills = Manual.OrderBy(x => x).ToArray(), excludedSkills = Excluded.OrderBy(x => x).ToArray() });
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, json, Encoding.UTF8);
            File.Move(temporary, path, overwrite: true);
            NeedsMigration = false;
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    /// <summary>恢复对照宝典逐项核定的基线，防止旧的全技能导入污染名单。</summary>
    public static int LoadFromCatalog(CombatCatalog? catalog)
    {
        Skills.Clear();
        Manual.Clear();
        Excluded.Clear();
        NeedsMigration = false;
        Skills.UnionWith(PpImmunity.All);
        Loaded = Skills.Count > 0;
        return Skills.Count;
    }

    private static void ReadIds(JsonElement root, string key, HashSet<ushort> target)
    {
        if (!root.TryGetProperty(key, out var values) || values.ValueKind != JsonValueKind.Array) return;
        foreach (var value in values.EnumerateArray())
            if (value.TryGetInt32(out int id) && id > 0 && id <= ushort.MaxValue) target.Add((ushort)id);
    }

    private static bool Import(JsonElement root, out string message)
    {
        var incoming = new HashSet<ushort>();
        ReadIds(root, "skills", incoming);
        if (!root.TryGetProperty("skills", out var values) || values.ValueKind != JsonValueKind.Array)
        { message = "没有 skills 数组"; return false; }
        Manual.Clear();
        Excluded.Clear();
        bool current = root.TryGetProperty("schemaVersion", out var version) && version.TryGetInt32(out int schema) && schema == 2;
        if (current)
        {
            ReadIds(root, "manualSkills", Manual);
            ReadIds(root, "excludedSkills", Excluded);
        }
        Skills.Clear();
        Skills.UnionWith(PpImmunity.All);
        Skills.ExceptWith(Excluded);
        Skills.UnionWith(Manual);
        if (root.TryGetProperty("uin", out var u) && u.TryGetInt32(out int uin)) Uin = uin;
        Loaded = Skills.Count > 0;
        NeedsMigration = !current;
        int rejected = incoming.Count(id => !PpImmunity.Contains(id) && !Manual.Contains(id));
        message = $"已载入 {Skills.Count} 条" + (rejected > 0 ? $"，已排除 {rejected} 条未经核定的旧记录" : "");
        return true;
    }

    public static bool LoadJson(string path, out string message)
    {
        message = "";
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path, Encoding.UTF8));
            return Import(doc.RootElement, out message);
        }
        catch (Exception ex) { message = "载入失败：" + ex.Message; return false; }
    }

    public static bool LoadKey(string path, out string message)
    {
        message = "";
        try
        {
            var b = File.ReadAllBytes(path);
            byte[] jsonBytes;
            if (Path.GetExtension(path).Equals(".json", StringComparison.OrdinalIgnoreCase))
                return LoadJson(path, out message);
            if (b.Length > 8 && b[0] == 0 && b[1] == 0)
            {
                // qCompress: 4 字节大端原始长度 + zlib
                int rawLen = (b[0] << 24) | (b[1] << 16) | (b[2] << 8) | b[3];
                using var z = new ZLibStream(new MemoryStream(b, 4, b.Length - 4), CompressionMode.Decompress);
                using var ms = new MemoryStream();
                z.CopyTo(ms);
                jsonBytes = ms.ToArray();
                if (rawLen > 0 && jsonBytes.Length != rawLen)
                    message = $"长度头 {rawLen}，实际 {jsonBytes.Length}";
            }
            else
            {
                using var z = new ZLibStream(new MemoryStream(b), CompressionMode.Decompress);
                using var ms = new MemoryStream();
                z.CopyTo(ms);
                jsonBytes = ms.ToArray();
            }

            using var doc = JsonDocument.Parse(jsonBytes);
            return Import(doc.RootElement, out message);
        }
        catch (Exception ex)
        {
            message = "载入失败：" + ex.Message;
            return false;
        }
    }
}
