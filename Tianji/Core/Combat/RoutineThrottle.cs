using System.Text.RegularExpressions;

namespace Tianji.Core.Combat;

/// <summary>
/// 服务端「战斗频繁」限流的退避（只用在我们自己的例程里：压防控 / 压精力 / 压血 / 微操）。
/// 普通对局（天梯 / 自由 / 系别 / 野怪）不走这里 —— 这里只是"开局被拒后等多久再试"。
/// </summary>
public static class RoutineThrottle
{
    /// <summary>服务端那句限流提示（实测：「您的操作过于频繁…请您在1个小时后再进行战斗吧！」）。</summary>
    public static bool IsBusyMessage(string? message) =>
        !string.IsNullOrEmpty(message) &&
        (message.Contains("频繁") || message.Contains("1个小时") || message.Contains("稍后再"));

    /// <summary>提示里带秒数/分钟数就照它等，读不出来就按次数退避：15s → 45s → 120s。</summary>
    public static int DelayFor(int attempt, string? message)
    {
        var suggested = ParseSuggestedSeconds(message);
        if (suggested > 0) return Math.Min(suggested, 3600) * 1000;
        return attempt switch { 0 => 15_000, 1 => 45_000, _ => 120_000 };
    }

    /// <summary>从文案里抠秒数：支持「30秒」「30s」「2分钟」「1个小时」。</summary>
    public static int ParseSuggestedSeconds(string? message)
    {
        if (string.IsNullOrEmpty(message)) return 0;
        var m = Regex.Match(message, @"(\d+)\s*(秒|s|S)");
        if (m.Success && int.TryParse(m.Groups[1].Value, out var sec)) return sec;
        m = Regex.Match(message, @"(\d+)\s*分钟");
        if (m.Success && int.TryParse(m.Groups[1].Value, out var min)) return min * 60;
        m = Regex.Match(message, @"(\d+)\s*个?小时");
        if (m.Success && int.TryParse(m.Groups[1].Value, out var hr)) return hr * 3600;
        return 0;
    }
}
