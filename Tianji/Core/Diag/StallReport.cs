using System.Diagnostics;

namespace Tianji.Core.Diag;

internal sealed record DelayReport(uint Opponent, string Name, int Count, DateTime At);

/// <summary>
/// 卡加载举报证据包：对局作废时把「谁卡你、几点、我方多快就绪、服务端原话」落成一份 txt，
/// 玩家可以直接复制粘贴到群里或游戏内举报框；也方便事后核对。
/// 目录：%APPDATA%\Tianji\reports\
/// </summary>
public static class StallReport
{
    public static string Directory
    {
        get
        {
            var dir = Path.Combine(Tianji.Core.AppConfig.OwnDir, "reports");
            try { System.IO.Directory.CreateDirectory(dir); } catch { }
            return dir;
        }
    }

    /// <summary>写一份证据包，返回文件路径；失败返回 null。</summary>
    public static string? Record(uint rivalUin, string rivalName, long? sinceReadyMs, string replyHex, string replyText)
    {
        try
        {
            var at = DateTime.Now;
            var path = Path.Combine(Directory, $"卡加载_{rivalUin}_{at:yyyyMMdd-HHmmss}.txt");
            var lines = new[]
            {
                $"时间：{at:yyyy-MM-dd HH:mm:ss}",
                $"对手 uin：{rivalUin}",
                $"对手昵称：{rivalName}",
                sinceReadyMs >= 0 ? $"我方发出加载完成通知后 {sinceReadyMs} 毫秒收到此回执" : "未记录到我方发出加载完成通知的时间",
                $"服务端回包：{replyHex}",
                $"服务端原文：{(string.IsNullOrWhiteSpace(replyText) ? "回执未附文字" : replyText)}",
                "",
                "说明：本场在开局加载阶段收到失败回执，具体原因请结合双方记录核查。",
            };
            File.WriteAllLines(path, lines);
            return path;
        }
        catch { return null; }
    }

    /// <summary>最近 N 份证据包的路径（按时间倒序）。</summary>
    public static string[] Recent(int count = 20)
    {
        try
        {
            return System.IO.Directory.GetFiles(Directory, "卡加载_*.txt")
                .OrderByDescending(File.GetLastWriteTime)
                .Take(count)
                .ToArray();
        }
        catch { return Array.Empty<string>(); }
    }

    /// <summary>把最近一份证据包读成一段可直接粘贴的文字。</summary>
    public static string LatestSummary()
    {
        var files = Recent(1);
        if (files.Length == 0) return "";
        try { return File.ReadAllText(files[0]).Trim(); } catch { return ""; }
    }

    public static void OpenDirectory()
    {
        try { Process.Start(new ProcessStartInfo(Directory) { UseShellExecute = true }); } catch { }
    }

    public static void OpenFile(string path)
    {
        try
        {
            if (File.Exists(path)) Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch { }
    }
}
