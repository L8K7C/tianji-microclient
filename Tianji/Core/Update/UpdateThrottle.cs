using System.Text.Json;

namespace Tianji.Core.Update;

/// <summary>
/// 自动更新节流：避免「刚发版就把所有人踢下来重开」，也避免同一版本反复弹。
///   1) 用户点「稍后」→ 该版本本次不再提示；
///   2) 同一版本每天最多自动更新一次；
///   3) 状态落盘 %APPDATA%\Tianji\update_state.json。
/// 只影响启动器自动更新；手动点「检查更新」不受限制。
/// </summary>
public static class UpdateThrottle
{
    public sealed class State
    {
        public string SnoozedVersion { get; set; } = "";
        public string LastAutoDate { get; set; } = "";
        public string LastAutoVersion { get; set; } = "";
    }

    private static string FilePath
    {
        get
        {
            var dir = Tianji.Core.AppConfig.OwnDir;
            try { Directory.CreateDirectory(dir); } catch { }
            return Path.Combine(dir, "update_state.json");
        }
    }

    public static State Load()
    {
        try
        {
            if (!File.Exists(FilePath)) return new State();
            return JsonSerializer.Deserialize<State>(File.ReadAllText(FilePath)) ?? new State();
        }
        catch { return new State(); }
    }

    public static void Save(State state)
    {
        try { File.WriteAllText(FilePath, JsonSerializer.Serialize(state)); } catch { }
    }

    /// <summary>这个版本现在要不要提示：用户点过「稍后」的不再提示；今天已经自动更新过一次的也不再提示。</summary>
    public static bool ShouldPrompt(string version, out string reason)
    {
        var s = Load();
        string today = DateTime.Now.ToString("yyyy-MM-dd");
        if (!string.IsNullOrEmpty(version) && s.SnoozedVersion == version) { reason = "用户选择稍后"; return false; }
        if (s.LastAutoDate == today && s.LastAutoVersion == version) { reason = "今天已自动更新过一次"; return false; }
        reason = "";
        return true;
    }

    public static void Snooze(string version)
    {
        var s = Load(); s.SnoozedVersion = version ?? ""; Save(s);
    }

    public static void MarkAuto(string version)
    {
        var s = Load(); s.LastAutoDate = DateTime.Now.ToString("yyyy-MM-dd"); s.LastAutoVersion = version ?? ""; s.SnoozedVersion = ""; Save(s);
    }
}
