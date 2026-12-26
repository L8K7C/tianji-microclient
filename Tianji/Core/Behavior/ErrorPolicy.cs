using System.Text;

namespace Tianji.Core.Behavior;

/// <summary>
/// 屏蔽报错（基础设置 → 微端设置 → 屏蔽报错）的纯策略：
/// 异常归类、日志行格式、日志文件名、去重计数。真正的对话框/日志落盘在 UI 层。
/// </summary>
public static class ErrorPolicy
{
    /// <summary>同类异常判定键：类型 + 抛出方法，用于去重。</summary>
    public static string Tag(Exception? e)
    {
        if (e is null) return "unknown@-";
        var site = "";
        try { site = e.TargetSite?.Name ?? ""; } catch { }
        return e.GetType().Name + "@" + (site.Length == 0 ? "-" : site);
    }

    public static string OneLine(Exception? e) =>
        e is null ? "(null)" : e.GetType().Name + ": " + (e.Message ?? "");

    public static string Format(Exception? e, string where, DateTime now)
    {
        var sb = new StringBuilder();
        sb.Append('[').Append(now.ToString("yyyy-MM-dd HH:mm:ss.fff")).Append("] ");
        sb.Append('[').Append(string.IsNullOrWhiteSpace(where) ? "-" : where).Append("] ");
        sb.Append(OneLine(e)).Append("  (tag=").Append(Tag(e)).Append(')');
        var stack = e?.StackTrace;
        if (!string.IsNullOrEmpty(stack)) sb.Append(Environment.NewLine).Append(stack);
        return sb.ToString();
    }

    public static string FileNameFor(DateTime date) => "error-" + date.ToString("yyyyMMdd") + ".log";

    public static string PathFor(string dir, DateTime date) => System.IO.Path.Combine(dir, FileNameFor(date));

    /// <summary>屏蔽报错时给状态栏的提示（比弹窗轻，不打断对战）。</summary>
    public static string StatusFor(Exception? e) => "已屏蔽报错：" + OneLine(e);
}

/// <summary>同类异常去重：窗口内第 1 次、以及每第 N 次返回 true（值得提示），其余静默落盘。</summary>
public sealed class ErrorDigest
{
    private readonly Queue<(string tag, long ms)> _window = new();
    private readonly Dictionary<string, int> _counts = new(StringComparer.Ordinal);

    public int WindowMs { get; init; } = 60_000;
    public int RepeatEvery { get; init; } = 10;

    public int Total { get; private set; }

    /// <summary>登记一次异常；返回窗口内该 tag 的出现次数（1 = 首次）。</summary>
    public int Record(string tag, long nowMs)
    {
        Total++;
        _counts[tag] = _counts.TryGetValue(tag, out var c) ? c + 1 : 1;
        _window.Enqueue((tag, nowMs));
        while (_window.Count > 0 && nowMs - _window.Peek().ms > WindowMs) _window.Dequeue();

        int inWindow = 0;
        foreach (var item in _window) if (item.tag == tag) inWindow++;
        return inWindow == 0 ? 1 : inWindow;
    }

    public int CountOf(string tag) => _counts.TryGetValue(tag, out var c) ? c : 0;

    public bool ShouldSurface(int inWindow) => inWindow <= 1 || (RepeatEvery > 0 && inWindow % RepeatEvery == 0);
}
