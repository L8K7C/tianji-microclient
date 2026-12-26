using System.Text.RegularExpressions;

namespace Tianji.Core;

/// <summary>
/// 场景表（04_scene_conf.xml）：同一 id 可能有多个 sceneVer（例如 13 有「2013年4月的王国城堡」v1 和「王国城堡」v2）。
/// 资源路径规则（客户端 Loader）：ver==1 → /res/scene/{id}/，ver>1 → /res/scene/{id}.{ver}/。
/// </summary>
public static class SceneCatalog
{
    private static readonly Dictionary<int, (int Ver, string Name)> Map = new();
    private static readonly Dictionary<int, List<(int Ver, string Name)>> Vers = new();
    /// <summary>(场景号, sceneVer) → bgMusic 属性原文（"new_42.swf|amb_1.swf"）。资源预取用。</summary>
    private static readonly Dictionary<(int, int), string> Music = new();
    public static bool Loaded { get; private set; }

    public static void Load(string path)
    {
        try
        {
            if (!File.Exists(path)) return;
            var text = File.ReadAllText(path);
            foreach (Match m in Regex.Matches(text, "<SceneDes\\b[^>]*>"))
            {
                var tag = m.Value;
                var id = Attr(tag, "id");
                var ver = Attr(tag, "sceneVer");
                var name = Attr(tag, "name");
                if (id is null || ver is null) continue;
                if (!int.TryParse(id, out var i) || !int.TryParse(ver, out var v)) continue;
                if (!Map.TryGetValue(i, out var old) || v > old.Ver)
                    Map[i] = (v, name ?? "");
                if (!Vers.TryGetValue(i, out var list)) { list = new List<(int, string)>(); Vers[i] = list; }
                if (!list.Exists(x => x.Item1 == v)) list.Add((v, name ?? ""));
                list.Sort((a, b) => a.Item1.CompareTo(b.Item1));
                if (Attr(tag, "bgMusic") is { Length: > 0 } music) Music[(i, v)] = music;
            }
            Loaded = Map.Count > 0;
        }
        catch { }
    }

    private static string? Attr(string tag, string name)
    {
        var m = Regex.Match(tag, name + "=\"([^\"]*)\"");
        return m.Success ? m.Groups[1].Value : null;
    }

    internal static List<(int Id, int Ver, string Name)> Search(
        IReadOnlyList<(int Id, int Ver, string Name)> scenes, string text)
    {
        string q = text.Trim();
        if (q.Length == 0) return scenes.ToList();
        if (q.All(c => char.IsAsciiDigit(c) || c == '.'))
            return scenes.Where(s => $"{s.Id}.{s.Ver}".StartsWith(q, StringComparison.Ordinal))
                .OrderByDescending(s => s.Id.ToString() == q).ToList();
        const StringComparison comparison = StringComparison.OrdinalIgnoreCase;
        return scenes.Where(s => s.Name.Contains(q, comparison))
            .OrderBy(s => s.Name.Equals(q, comparison) ? 0 : s.Name.StartsWith(q, comparison) ? 1 : 2)
            .ToList();
    }

    // Search 已将同名项集中在最前。多条同名时不能按编号大小替玩家决定。
    internal static bool UniqueName(IReadOnlyList<(int Id, int Ver, string Name)> matches, string query)
    {
        string q = query.Trim();
        return q.Length > 0 && (matches.Count == 1 || matches.Count > 1
            && matches[0].Name.Equals(q, StringComparison.OrdinalIgnoreCase)
            && !matches[1].Name.Equals(q, StringComparison.OrdinalIgnoreCase));
    }

    public static IReadOnlyList<(int Id, int Ver, string Name)> All()
    {
        var list = new List<(int, int, string)>();
        foreach (var kv in Map) list.Add((kv.Key, kv.Value.Ver, kv.Value.Name));
        list.Sort((a, b) => a.Item1 == b.Item1 ? a.Item2.CompareTo(b.Item2) : a.Item1.CompareTo(b.Item1));
        return list;
    }

    /// <summary>设置界面先于游戏窗口时也能用：按需加载 assets/scene_conf.xml。</summary>
    public static void EnsureLoaded()
    {
        if (Loaded) return;
        try { Load(Path.Combine(AppContext.BaseDirectory, "assets", "scene_conf.xml")); } catch { }
    }

    public static int VerOf(int sceneId) { EnsureLoaded(); return Map.TryGetValue(sceneId, out var v) ? v.Ver : 1; }
    public static string NameOf(int sceneId) { EnsureLoaded(); return Map.TryGetValue(sceneId, out var v) ? v.Name : ""; }

    /// <summary>该 id 的全部版本（含旧图），按 sceneVer 升序；用于设置界面的版本选择。</summary>
    public static IReadOnlyList<(int Ver, string Name)> VersionsOf(int sceneId)
    {
        EnsureLoaded();
        return Vers.TryGetValue(sceneId, out var list) ? list : Array.Empty<(int, string)>();
    }

    /// <summary>
    /// 该场景版本的背景音乐属性（形如 "new_42.swf|amb_1.swf"；客户端只拉第一段）。
    /// 资源预取用它拼 <c>res/music/…</c>（实测 scene 13 v2 → res/music/new_42.swf）。没有就返回 null。
    /// </summary>
    public static string? MusicOf(int sceneId, int ver)
    {
        EnsureLoaded();
        if (Music.TryGetValue((sceneId, ver), out var m) && m.Length > 0) return m;
        if (Map.TryGetValue(sceneId, out var top) && Music.TryGetValue((sceneId, top.Ver), out var latest) && latest.Length > 0)
            return latest;
        return null;
    }

    public static string NameOf(int sceneId, int ver)
    {
        var hit = VersionsOf(sceneId).FirstOrDefault(x => x.Ver == ver);
        return string.IsNullOrEmpty(hit.Name) ? NameOf(sceneId) : hit.Name;
    }
}
