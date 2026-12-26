using System.Text.Json;
using System.Text.Json.Serialization;

namespace Tianji.Core.Combat;

/// <summary>方案里的一步操作（照空灵的「操作类型 / 具体内容」两列）。</summary>
public sealed record PlanStep(string Kind, string Detail, PlanOp? Operation = null);

/// <summary>
/// 自定义方案（对标空灵「自定义方案制作」）：
/// 名称 + BOSS 编号 + 关键帧 + 所需宠物 + 记录到的操作。
/// 存 JSON，和阵容方案放同一个目录，方便备份/迁移。
/// </summary>
public sealed record CustomPlan(
    string Name,
    uint BossId = 800501,
    bool Enabled = true,
    bool RecordOps = true,
    bool RecordBag = true,
    string[]? Pets = null,
    PlanStep[]? Steps = null)
{
    public static string Dir =>
        Path.Combine(Tianji.Core.AppConfig.OwnDir, "plans");

    internal bool ChecksPostBattlePp()
    {
        bool started = false;
        foreach (var step in Steps ?? [])
        {
            if (step is null) continue;
            var op = PlanOp.Read(step, BossId);
            if (op?.Action == PlanAction.Start) started = true;
            if (started && op is { Action: PlanAction.BagSkill, ExpectedSkill: > 0, ExpectedPp: >= 0 })
                return true;
        }
        return false;
    }

    private static string PathOf(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 100 || name != name.Trim()
            || name.EndsWith('.') || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new ArgumentException("方案名不能包含路径或文件名中的保留字符");
        return Path.Combine(Dir, name + ".json");
    }

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>保存；返回空串=成功，否则=失败原因。</summary>
    public string Save()
    {
        if (string.IsNullOrWhiteSpace(Name)) return "方案名不能为空";
        string? temp = null;
        try
        {
            var path = PathOf(Name);
            Directory.CreateDirectory(Dir);
            temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(this, Json));
            File.Move(temp, path, overwrite: true);
            return "";
        }
        catch (Exception ex) { return "保存失败：" + ex.Message; }
        finally
        {
            try { if (temp is not null) File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    public static CustomPlan? Load(string name)
    {
        try
        {
            var p = PathOf(name);
            return File.Exists(p) ? JsonSerializer.Deserialize<CustomPlan>(File.ReadAllText(p), Json) : null;
        }
        catch { return null; }
    }

    /// <summary>列出已有方案名（按文件排序）。</summary>
    public static string[] List()
    {
        try
        {
            return Directory.Exists(Dir)
                ? Directory.GetFiles(Dir, "*.json").Select(Path.GetFileNameWithoutExtension).OfType<string>().Where(n => n.Length > 0).OrderBy(n => n).ToArray()
                : Array.Empty<string>();
        }
        catch { return Array.Empty<string>(); }
    }

    public static string Delete(string name)
    {
        try { File.Delete(PathOf(name)); return ""; }
        catch (Exception ex) { return "删除失败：" + ex.Message; }
    }

    /// <summary>校验：所需宠物是否都在队伍里（空灵那颗「校验方案所需宠物」）。</summary>
    public string Verify(IEnumerable<uint> teamSpecies)
    {
        if (Pets is null || Pets.Length == 0) return "";
        var have = teamSpecies.ToHashSet();
        var missing = Pets.Where(s => uint.TryParse(s, out var id) && !have.Contains(id)).ToArray();
        return missing.Length == 0 ? "" : "缺少宠物：" + string.Join("、", missing);
    }
}
