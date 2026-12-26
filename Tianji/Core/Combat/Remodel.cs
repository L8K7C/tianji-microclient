using System.Buffers.Binary;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Tianji.Core.Combat;

/// <summary>改模作用对象。</summary>
public enum RemodelScope
{
    Both = 0,
    Mine = 1,
    Rival = 2,
}

/// <summary>外观。</summary>
public enum RemodelLook
{
    Keep = 0,
    Apply = 1,
    Hide = 2,
}

/// <summary>改模规则：原编号 → 新编号（精灵 species id）。</summary>
public sealed class RemodelRule
{
    public uint From { get; set; }
    public uint To { get; set; }
    public string Note { get; set; } = "";
}

/// <summary>外观规则：宠物（改模后的 species id）→ 皮肤序号（1 起；0 = 默认外观）。</summary>
public sealed class RemodelLookRule
{
    public uint Pet { get; set; }
    public int Skin { get; set; }
}

/// <summary>
/// 改模助手：只改**下行**帧里的精灵编号 / 皮肤，纯本地显示，服务器无感。
/// 规则存 %APPDATA%\Tianji\remodel.json；导入 / 导出同一格式。
/// </summary>
public sealed class RemodelConfig
{
    /// <summary>「修改生效」勾选。关掉时编号规则不生效（外观规则看各自的三档）。</summary>
    public bool Enabled { get; set; }
    public RemodelScope Scope { get; set; } = RemodelScope.Both;
    public List<RemodelRule> Rules { get; set; } = new();
    public RemodelLook MineLook { get; set; } = RemodelLook.Keep;
    public RemodelLook RivalLook { get; set; } = RemodelLook.Keep;
    public List<RemodelLookRule> Looks { get; set; } = new();

    [JsonIgnore]
    public bool Active => (Enabled && Rules.Count > 0) || MineLook != RemodelLook.Keep || RivalLook != RemodelLook.Keep;

    public bool AppliesTo(bool mine) => Scope switch
    {
        RemodelScope.Mine => mine,
        RemodelScope.Rival => !mine,
        _ => true,
    };

    /// <summary>编号映射：只认第一条匹配（列表顺序 = 界面顺序）；不链式替换，避免 A→B→A 打转。</summary>
    public uint Map(uint species)
    {
        if (!Enabled || species == 0) return species;
        foreach (var r in Rules)
            if (r.From == species && r.To != 0) return r.To;
        return species;
    }

    /// <summary>某一侧某只宠最终的皮肤字节：null = 不改。</summary>
    public ushort? SkinFor(bool mine, uint finalSpecies)
    {
        var mode = mine ? MineLook : RivalLook;
        if (mode == RemodelLook.Hide) return 0;
        if (mode != RemodelLook.Apply) return null;
        foreach (var l in Looks)
            if (l.Pet == finalSpecies) return (ushort)Math.Clamp(l.Skin, 0, ushort.MaxValue);
        return null;
    }

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,   // 备注里的中文原样写
        Converters = { new JsonStringEnumConverter() },
    };

    public static string DefaultPath => AppConfig.OwnPath("remodel.json");

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    public static RemodelConfig FromJson(string json) =>
        JsonSerializer.Deserialize<RemodelConfig>(json, Json) ?? new RemodelConfig();

    public static RemodelConfig Load(string? path = null)
    {
        try
        {
            var p = path ?? DefaultPath;
            if (File.Exists(p)) return FromJson(File.ReadAllText(p));
        }
        catch { }
        return new RemodelConfig();
    }

    public bool TrySave(string? path = null)
    {
        try
        {
            var p = Path.GetFullPath(path ?? DefaultPath);
            Directory.CreateDirectory(Path.GetDirectoryName(p)!);
            string temporary = p + ".tmp-" + Guid.NewGuid().ToString("N");
            try
            {
                File.WriteAllText(temporary, ToJson());
                File.Move(temporary, p, overwrite: true);
            }
            finally { try { File.Delete(temporary); } catch { } }
            return true;
        }
        catch { return false; }
    }
}
