namespace Tianji.Core.Combat;

/// <summary>
/// 卡加载黑名单：自由对战里对面收到挑战后故意不发 0x0B0002（资源就绪），
/// 服务端等约 47 秒判「对方加载资源超时」把整局作废——白白浪费一次挑战。
///
/// 邀请链是 <c>0x0B0103</c>(挑战，带挑战者 uin) → 我方 <c>0x0B0104</c>(body 末字节 1=接受) → 服务端 0x0B0001 开战。
/// 所以在他卡之前就能拒：挑战者在这个名单里 → 把应答改成 0。
/// </summary>
public static class BattleChallengeBlacklist
{
    private static readonly object Gate = new();
    private static Dictionary<uint, (string Reason, DateTime At)>? _entries;

    public static string FilePath
    {
        get
        {
            var dir = Tianji.Core.AppConfig.OwnDir;
            try { Directory.CreateDirectory(dir); } catch { }
            return Path.Combine(dir, "battle_blacklist.txt");
        }
    }

    private static Dictionary<uint, (string Reason, DateTime At)> Load()
    {
        if (_entries is not null) return _entries;
        var map = new Dictionary<uint, (string, DateTime)>();
        try
        {
            if (File.Exists(FilePath))
                foreach (var raw in File.ReadAllLines(FilePath))
                {
                    var line = raw.Trim();
                    if (line.Length == 0 || line[0] == '#') continue;
                    int cut = line.IndexOfAny(new[] { ' ', '\t', '#' });
                    var id = cut < 0 ? line : line[..cut];
                    if (uint.TryParse(id, out uint uin) && uin != 0)
                        map[uin] = (cut < 0 ? "" : line[(cut + 1)..].Trim().TrimStart('#').Trim(), DateTime.Now);
                }
        }
        catch { }
        return _entries = map;
    }

    public static bool Contains(uint uin) => uin != 0 && Load().ContainsKey(uin);

    public static int Count => Load().Count;

    /// <summary>加入黑名单（已存在就刷新时间）。</summary>
    public static void Add(uint uin, string reason)
    {
        if (uin == 0) return;
        lock (Gate)
        {
            var map = Load();
            map[uin] = (reason, DateTime.Now);
            try
            {
                var lines = new List<string> { "# 卡加载黑名单：uin 原因（天机自动维护，可手动删行）" };
                foreach (var kv in map.OrderByDescending(k => k.Value.At))
                    lines.Add($"{kv.Key} {kv.Value.At:yyyy-MM-dd HH:mm} {kv.Value.Reason}");
                File.WriteAllLines(FilePath, lines);
            }
            catch { }
        }
    }

    /// <summary>(uin, 原因, 时间) 列表，供「挑战名单」窗口展示。</summary>
    public static (uint Uin, string Reason, DateTime At)[] List()
    {
        var map = Load();
        return map.OrderByDescending(k => k.Value.At)
            .Select(kv => (kv.Key, kv.Value.Reason, kv.Value.At)).ToArray();
    }

    /// <summary>整表覆盖写回（窗口保存用）。</summary>
    public static bool Save(IEnumerable<(uint Uin, string Reason, DateTime At)> rows)
    {
        try
        {
            lock (Gate)
            {
                var lines = new List<string> { "# 卡加载黑名单：uin 原因（天机自动维护，可手动删行）" };
                foreach (var (uin, reason, at) in rows.Where(r => r.Uin != 0))
                    lines.Add($"{uin} {at:yyyy-MM-dd HH:mm} {reason}");
                File.WriteAllLines(FilePath, lines);
                _entries = null;
                return true;
            }
        }
        catch { return false; }
    }

    public static void Remove(uint uin)
    {
        var rows = List().Where(r => r.Uin != uin).ToArray();
        Save(rows);
    }

    public static string[] Snapshot()
    {
        var map = Load();
        return map.OrderByDescending(k => k.Value.At)
            .Select(kv => $"{kv.Key} {kv.Value.At:MM-dd HH:mm} {kv.Value.Reason}").ToArray();
    }
}
