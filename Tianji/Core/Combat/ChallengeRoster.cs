namespace Tianji.Core.Combat;

/// <summary>
/// 挑战判定名单：自己人 / 替补 / 内鬼 / 其余（路人）。
///
/// 用在自由对战的邀请帧 0x0B0103（带挑战者 uin）上：判定完再回 0x0B0104，
/// 路人、内鬼一律回 0（拒绝），自己人、替补回 1（接受）。
/// 名单按 uin 存——昵称会改，uin 不会。
/// </summary>
public static class ChallengeRoster
{
    public static string FilePath
    {
        get
        {
            var dir = Tianji.Core.AppConfig.OwnDir;
            try { Directory.CreateDirectory(dir); } catch { }
            return Path.Combine(dir, "challenge_roster.ini");
        }
    }

    private static readonly object Gate = new();
    private static HashSet<uint> _self = new();
    private static HashSet<uint> _mole = new();
    private static HashSet<uint> _alternate = new();
    private static DateTime _loadedAt = DateTime.MinValue;

    /// <summary>名单为空 = 判定不启用（照常接受），避免误配成"谁都不接"。</summary>
    public static bool Enabled
    {
        get { Reload(); return _self.Count + _alternate.Count > 0 || _mole.Count > 0; }
    }

    public static int SelfCount { get { Reload(); return _self.Count; } }
    public static int MoleCount { get { Reload(); return _mole.Count; } }
    public static int AlternateCount { get { Reload(); return _alternate.Count; } }

    /// <summary>名单文件改动 2 秒内自动生效（手编文件不用重启）。</summary>
    private static void Reload()
    {
        try
        {
            var info = new FileInfo(FilePath);
            var stamp = info.Exists ? info.LastWriteTimeUtc : DateTime.MinValue;
            lock (Gate)
            {
                if (_loadedAt == stamp) return;
                _loadedAt = stamp;
                var self = new HashSet<uint>();
                var mole = new HashSet<uint>();
                var alt = new HashSet<uint>();
                if (!info.Exists)
                {
                    try
                    {
                        File.WriteAllLines(FilePath, new[]
                        {
                            "# 挑战判定名单：决定自由对战要不要接这个人的邀请",
                            "# [self]      自己人（必接）",
                            "# [alternate] 替补（必接）",
                            "# [mole]      内鬼（必拒）",
                            "# 其余一律按「路人」处理（拒）。三段全空 = 不启用判定。",
                            "# 每行一个 uin，空格后可以写备注；也可以在「挑战名单」窗口里改",
                            "[self]",
                            "[alternate]",
                            "[mole]",
                        });
                    }
                    catch { }
                }
                if (info.Exists)
                {
                    var bucket = self;
                    foreach (var raw in File.ReadAllLines(FilePath))
                    {
                        var line = raw.Trim();
                        if (line.Length == 0) continue;
                        if (line[0] == '[')
                        {
                            var name = line.Trim('[', ']', ' ').ToLowerInvariant();
                            bucket = name switch
                            {
                                "mole" or "内鬼" => mole,
                                "alternate" or "替补" => alt,
                                _ => self,
                            };
                            continue;
                        }
                        if (line[0] == '#' || line[0] == ';') continue;
                        int cut = line.IndexOfAny(new[] { ' ', '\t', '#', ',' });
                        var id = cut < 0 ? line : line[..cut];
                        if (uint.TryParse(id, out uint uin) && uin != 0) bucket.Add(uin);
                    }
                }
                _self = self; _mole = mole; _alternate = alt;
            }
        }
        catch { }
    }

    // ---------------- 编辑接口（「挑战名单」窗口用） ----------------

    public static readonly string[] Sections = { "self", "alternate", "mole" };

    private static string SectionOf(string section) => section?.Trim().ToLowerInvariant() switch
    {
        "alternate" or "替补" => "alternate",
        "mole" or "内鬼" => "mole",
        _ => "self",
    };

    /// <summary>某一段的 (uin, 备注) 列表。</summary>
    public static (uint Uin, string Note)[] List(string section)
    {
        Reload();
        var name = SectionOf(section);
        var source = name switch { "mole" => _mole, "alternate" => _alternate, _ => _self };

        var notes = new Dictionary<uint, string>();
        try
        {
            if (File.Exists(FilePath))
                foreach (var raw in File.ReadAllLines(FilePath))
                {
                    var line = raw.Trim();
                    if (line.Length == 0 || line[0] is '#' or ';' or '[') continue;
                    int cut = line.IndexOfAny(new[] { ' ', '\t', ',', '#' });
                    if (cut < 0) continue;
                    if (uint.TryParse(line[..cut], out uint uin)) notes[uin] = line[(cut + 1)..].Trim().TrimStart('#').Trim();
                }
        }
        catch { }

        return source.OrderBy(u => u).Select(u => (u, notes.TryGetValue(u, out var n) ? n : "")).ToArray();
    }

    /// <summary>把三段整体写回文件（窗口保存时一次调用）。</summary>
    public static bool Save((uint Uin, string Note)[] self, (uint Uin, string Note)[] alternate,
        (uint Uin, string Note)[] mole)
    {
        try
        {
            var lines = new List<string>
            {
                "# 挑战判定名单：决定自由对战要不要接这个人的邀请",
                "# [self]      自己人（必接）",
                "# [alternate] 替补（必接）",
                "# [mole]      内鬼（必拒）",
                "# 其余一律按「路人」处理（拒）。三段全空 = 不启用判定。",
                "# 每行一个 uin，空格后可以写备注",
            };
            void Block(string header, (uint Uin, string Note)[] rows)
            {
                lines.Add("");
                lines.Add(header);
                foreach (var (uin, note) in rows.Where(r => r.Uin != 0).OrderBy(r => r.Uin))
                    lines.Add(string.IsNullOrWhiteSpace(note) ? uin.ToString() : $"{uin} {note}");
            }
            Block("[self]", self);
            Block("[alternate]", alternate);
            Block("[mole]", mole);
            File.WriteAllLines(FilePath, lines);
            _loadedAt = DateTime.MinValue;
            Reload();
            return true;
        }
        catch { return false; }
    }

    /// <summary>self / alternate / mole / passerby / disabled。</summary>
    public static string Verdict(uint uin)
    {
        Reload();
        if (!Enabled) return "disabled";
        if (_mole.Contains(uin)) return "mole";
        if (_self.Contains(uin) || _alternate.Contains(uin)) return "self";
        return "passerby";
    }
}
