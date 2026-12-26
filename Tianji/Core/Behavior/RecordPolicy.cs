namespace Tianji.Core.Behavior;

/// <summary>
/// 回放助手「录制范围」：玩家按原勾选；2026-11-14新增手动开启的野怪/NPC录制，默认关闭。
/// 依据：用户的录制目录里 1729 份 b2（combatType=2）全是野怪，对手 id 落在 0xC3500..0xFFFFF；
/// type=1 / 2 可使用小编号表示 NPC。玩家标识示例为虚构的 4294967295。
/// combatType 对齐：**17 = 天梯**（用户 10-30 打的天梯，6 份完整录制开战帧 +8 全是 0x11）；
/// 系别 / 自由 还没对齐（见过 PVP 的 3，未确认是哪种）—— 未知类型按"三个勾任意一个开着就录"处理，对齐后在 <see cref="PvpKindOf"/> 里填表。
/// </summary>
public static class RecordPolicy
{
    public enum PvpKind { Unknown, Ladder, Element, Free }

    public static bool IsPlayer(byte combatType, uint rival) =>
        !RecoveryPolicy.IsWildBattle(combatType, rival) && rival >= 10_000_000u;

    /// <summary>
    /// combatType → 天梯 / 系别 / 自由。
    /// 17 = 天梯；3 = 自由对战（RecoveryPolicy「自由对战（3）」、聊天支持类型 3/17/21）；
    /// 21 = 系别（ResistSwapRefresh「17、21 受保护」、RoutineAutoEscape「系别(21)」）。
    /// 2026-11-30 用户反馈「取消自由对战勾选仍在录」：旧表把 3 当 Unknown → 三项任一勾选都会录；
    /// </summary>
    public static PvpKind PvpKindOf(byte combatType) => combatType switch
    {
        17 => PvpKind.Ladder,
        3 => PvpKind.Free,
        21 => PvpKind.Element,
        _ => PvpKind.Unknown,
    };

    public static bool IsWildRecording(byte combatType, uint rival) =>
        !IsPlayer(combatType, rival) && (combatType is 1 or 2 || RecoveryPolicy.IsWildBattle(combatType, rival));

    internal static bool ShouldRecordLiveBattle(byte combatType, uint rival, bool byRoutine,
        Func<byte, uint, bool>? filter)
    {
        if (byRoutine && IsWildRecording(combatType, rival)) return false;
        return filter?.Invoke(combatType, rival) ?? IsPlayer(combatType, rival);
    }

    public static bool ShouldRecord(byte combatType, uint rival, bool ladder, bool element, bool free, bool wild = false)
    {
        if (!IsPlayer(combatType, rival)) return wild && IsWildRecording(combatType, rival);
        return PvpKindOf(combatType) switch
        {
            PvpKind.Ladder => ladder,
            PvpKind.Element => element,
            PvpKind.Free => free,
            _ => ladder || element || free,
        };
    }

    /// <summary>
    /// 前80行找入站开战帧；成功的玩家和野怪/NPC回放均保留，关闭野怪录制也不删除已有有效回放。
    /// 没有开战帧的空壳仍清理。2026-11-14用户授权野怪录制，撤销旧的有效野怪自动删除策略。
    /// 行解析失败跳过；开战帧解不全按「留」处理；整份没有开战帧按空壳处理。
    /// </summary>
    public static bool KeepRecording(IEnumerable<string> lines)
    {
        foreach (var line in lines.Take(80))
        {
            if (!line.Contains("0x0B0001", StringComparison.Ordinal)) continue;
            byte[] body;
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(line);
                var r = doc.RootElement;
                if (r.GetProperty("dir").GetString() != "r") continue;
                body = Convert.FromHexString(r.GetProperty("hex").GetString() ?? "");
            }
            catch { continue; }
            try
            {
                var st = Tianji.Core.Combat.CombatCodec.DecodeStartResponse(body);
                return st.Code.Code == 0 && !st.IsEmptySuccess
                    && (IsPlayer(st.CombatType, st.RivalInfo.Id) || IsWildRecording(st.CombatType, st.RivalInfo.Id));
            }
            catch { return true; }   // 开战帧解不全（格式变了）：宁可留着，别误删真对局
        }
        return false;
    }

    /// <summary>
    /// 清理录制目录：删掉 <see cref="KeepRecording"/> 不要的文件（最近 3 分钟写过的跳过：可能正在录），再删空的日期目录。
    /// 返回删了几份。只动 <paramref name="root"/> 下的 *.jsonl。
    /// </summary>
    public static int Prune(string root, DateTime now)
    {
        int n = 0;
        if (!Directory.Exists(root) || (File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0) return 0;
        var files = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
        foreach (var f in Directory.EnumerateFiles(root, "*.jsonl", files).ToList())
        {
            try
            {
                if (now - File.GetLastWriteTime(f) < TimeSpan.FromMinutes(3)) continue;
                bool keep;
                using (var sr = new StreamReader(f)) keep = KeepRecordedFile(sr);
                if (keep) continue;
                File.Delete(f);
                n++;
            }
            catch { }
        }
        foreach (var d in Directory.EnumerateDirectories(root, "*", new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint }).ToList())
        {
            try { if (!Directory.EnumerateFileSystemEntries(d).Any()) Directory.Delete(d); } catch { }
        }
        return n;
    }

    internal static bool KeepRecordedFile(StreamReader reader) => KeepRecording(ReadLines(reader));

    private static IEnumerable<string> ReadLines(StreamReader sr)
    {
        string? l;
        while ((l = sr.ReadLine()) is not null) yield return l;
    }
}
