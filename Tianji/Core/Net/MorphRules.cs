using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Tianji.Core.Net;

/// <summary>
/// 「移花接木」规则：JSON 数组，字段 id / name / enabled / match / mode / localPath / remoteUrl。
/// 字段：id / name / enabled / match / mode(local|remote|block) / localPath / remoteUrl。
/// match：以 / 开头结尾按正则；否则按普通字符串转义后做“包含”匹配。
/// </summary>
public sealed class MorphRule
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("enabled")] public bool Enabled { get; set; } = true;
    [JsonPropertyName("match")] public string Match { get; set; } = "";
    [JsonPropertyName("mode")] public string Mode { get; set; } = "local";
    [JsonPropertyName("localPath")] public string LocalPath { get; set; } = "";
    [JsonPropertyName("remoteUrl")] public string RemoteUrl { get; set; } = "";

    [JsonIgnore] internal Regex? Compiled { get; set; }

    /// <summary>两条地址是否指向同一个资源（忽略 query 与大小写）。</summary>
    private static bool SameEndpoint(string? a, string? b)
    {
        static string Key(string? s)
        {
            if (string.IsNullOrWhiteSpace(s)) return "";
            var t = s.Trim();
            var q = t.IndexOf('?');
            if (q >= 0) t = t[..q];
            return t.TrimEnd('/').ToLowerInvariant();
        }
        var ka = Key(a);
        return ka.Length != 0 && ka == Key(b);
    }

    /// <summary>编辑后重新编译匹配串。</summary>
    public void Recompile() => Compiled = MorphRuleSet.CompileFor(Match);

    /// <summary>规则本身是否可用；返回空串表示正常，否则是原因。</summary>
    [JsonIgnore]
    public string Problem
    {
        get
        {
            if (string.IsNullOrWhiteSpace(Match)) return "匹配串为空";
            if (Compiled is null) return "匹配串不是合法正则";
            switch (Mode)
            {
                case "local" when string.IsNullOrWhiteSpace(LocalPath): return "本地模式未选择文件";
                case "local" when !File.Exists(LocalPath): return "本地文件不存在";
                case "remote" when !Regex.IsMatch(RemoteUrl ?? "", "^https?://", RegexOptions.IgnoreCase): return "远程地址格式不正确";
                case "remote" when SameEndpoint(Match, RemoteUrl): return "远程地址和匹配地址相同，等于没替换";
            }
            return "";
        }
    }
}

public sealed class MorphRuleSet
{
    private readonly List<MorphRule> _rules = new();

    public IReadOnlyList<MorphRule> Rules => _rules;
    public string Path { get; }
    public int Hits;

    public MorphRuleSet(string path) => Path = path;

    private static MorphRuleSet? _current;

    /// <summary>全局规则集（首次访问时从 %APPDATA%\Tianji\morph-rules.json 载入）。</summary>
    public static MorphRuleSet Current => _current ??= Load();

    public static void Reload() => _current = Load();

    public static string DefaultPath => System.IO.Path.Combine(Tianji.Core.AppConfig.OwnDir, "morph-rules.json");

    /// <summary>规则文件是 JSON 数组；读不到或格式不对就当空规则集。</summary>
    public static MorphRuleSet Load(string? path = null)
    {
        var set = new MorphRuleSet(path ?? DefaultPath);
        try
        {
            if (!File.Exists(set.Path)) return set;
            var text = File.ReadAllText(set.Path);
            var list = JsonSerializer.Deserialize<List<MorphRule>>(text, JsonOptions);
            if (list is null) return set;
            foreach (var rule in list)
            {
                Normalize(rule);
                set._rules.Add(rule);
            }
        }
        catch { }
        return set;
    }

    /// <summary>Mutation paths must distinguish an absent file from unreadable or malformed rules.</summary>
    public static bool TryLoadForMutation(out MorphRuleSet set, out string error, string? path = null)
    {
        set = new MorphRuleSet(path ?? DefaultPath);
        error = "";
        try
        {
            string text;
            try { text = File.ReadAllText(set.Path); }
            catch (FileNotFoundException) { return true; }
            catch (DirectoryNotFoundException) { return true; }
            var rules = JsonSerializer.Deserialize<List<MorphRule>>(text, JsonOptions)
                ?? throw new JsonException("规则文件不是有效数组。");
            foreach (var rule in rules)
            {
                if (rule is null) throw new JsonException("规则含空记录。");
                Normalize(rule);
                set._rules.Add(rule);
            }
            return true;
        }
        catch (Exception ex) { error = ex.Message; return false; }
    }

    /// <summary>用界面里编辑过的一份规则覆盖内存集合（保存前调用）。</summary>
    public void ReplaceAll(IEnumerable<MorphRule> rules)
    {
        _rules.Clear();
        foreach (var rule in rules)
        {
            if (string.IsNullOrWhiteSpace(rule.Id)) rule.Id = "rule-" + Guid.NewGuid().ToString("N")[..10];
            rule.Match = (rule.Match ?? "").Trim();
            rule.Mode = rule.Mode is "remote" or "block" ? rule.Mode : "local";
            rule.Recompile();
            _rules.Add(rule);
        }
    }

    public bool Save()
    {
        try
        {
            var dir = System.IO.Path.GetDirectoryName(Path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            string temporary = Path + ".tmp-" + Guid.NewGuid().ToString("N");
            try
            {
                File.WriteAllText(temporary, JsonSerializer.Serialize(_rules, JsonOptions));
                File.Move(temporary, Path, overwrite: true);
            }
            finally { try { File.Delete(temporary); } catch { } }
            return true;
        }
        catch { return false; }
    }

    /// <summary>按 URL 找第一条命中且可用的规则。</summary>
    public MorphRule? Match(string url)
    {
        if (string.IsNullOrEmpty(url)) return null;
        foreach (var rule in _rules)
        {
            if (!rule.Enabled || rule.Compiled is null) continue;
            if (rule.Problem.Length != 0) continue;
            if (!rule.Compiled.IsMatch(url)) continue;
            Hits++;
            return rule;
        }
        return null;
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static void Normalize(MorphRule rule)
    {
        if (string.IsNullOrWhiteSpace(rule.Id)) rule.Id = "rule-" + Guid.NewGuid().ToString("N")[..10];
        rule.Match = (rule.Match ?? "").Trim();
        rule.Mode = rule.Mode is "remote" or "block" ? rule.Mode : "local";
        rule.Compiled = Compile(rule.Match);
    }

    internal static Regex? CompileFor(string match) => Compile(match);

    private static Regex? Compile(string match)
    {
        if (string.IsNullOrWhiteSpace(match)) return null;
        var text = match.Trim();
        try
        {
            if (text.Length >= 2 && text[0] == '/' && text[^1] == '/')
                return new Regex(text[1..^1], RegexOptions.CultureInvariant);
            return new Regex(Regex.Escape(text), RegexOptions.CultureInvariant);
        }
        catch { return null; }
    }

    private static readonly Dictionary<string, string> MimeByExt = new(StringComparer.OrdinalIgnoreCase)
    {
        [".swf"] = "application/x-shockwave-flash",
        [".png"] = "image/png",
        [".jpg"] = "image/jpeg",
        [".jpeg"] = "image/jpeg",
        [".gif"] = "image/gif",
        [".webp"] = "image/webp",
        [".xml"] = "text/xml",
        [".json"] = "application/json",
        [".txt"] = "text/plain",
        [".mp3"] = "audio/mpeg",
        [".mp4"] = "video/mp4",
    };

    public static string MimeOfPath(string path)
    {
        var ext = System.IO.Path.GetExtension(path ?? "");
        return ext.Length != 0 && MimeByExt.TryGetValue(ext, out var mime) ? mime : "application/octet-stream";
    }
}
