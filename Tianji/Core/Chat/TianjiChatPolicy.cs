using System.Globalization;
using System.Text;

namespace Tianji.Core.Chat;

/// <summary>
/// 天机用户之间「对手名片 + 对局内聊天」的纯规则：只算字/限速/打码/哪些场次才触发，
/// </summary>
internal static class ChatText
{
    /// <summary>单条上限（用户要求 ≤100 字）。</summary>
    public const int MaxChars = 100;

    /// <summary>每人每分钟最多 10 条（服务端还要再拦一次，这里只是先挡住连点）。</summary>
    public const int PerMinute = 10;

    public const int PollIntervalMs = 4000;
    public static int PollDelay(ChatReceiveMode mode) => mode switch
    {
        ChatReceiveMode.Conversation => PollIntervalMs,
        ChatReceiveMode.Notifications => PollIntervalMs * 2,
        _ => Timeout.Infinite,
    };

    /// <summary>
    /// 只有玩家对玩家（天梯 17 / 自由与系别 3 / 系别 21）才查对手名片；
    /// 野怪 1/2、未知 0 一律不打扰，也不产生任何请求。
    /// </summary>
    public static bool IsSupportedBattle(byte combatType) => combatType is 3 or 17 or 21;

    /// <summary>对手 id 得像个真实账号，且不是自己。</summary>
    public static bool IsSupportedRival(uint me, uint rival) => me != 0 && rival >= 10000 && rival != me;

    /// <summary>QQ 脱敏示例（虚构） 4294967295 → 429****295。</summary>
    public static string MaskQq(uint uin)
    {
        string text = uin.ToString(CultureInfo.InvariantCulture);
        if (text.Length <= 4) return text.Length <= 1 ? "***" : text[..1] + "***";
        if (text.Length <= 6) return text[..1] + "***" + text[^1..];
        return text[..3] + "****" + text[^3..];
    }

    /// <summary>
    /// 发出去之前的规范：去首尾空白、把连续空白折成一个空格、丢掉控制字符（换行/制表都不许塞进单行消息），
    /// 超过 100 个字按"字"截断（按 Unicode 标量，不劈开 emoji 的代理对）。空文本返回 null。
    /// </summary>
    public static string? Normalize(string? text, int limit = MaxChars)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var builder = new StringBuilder(Math.Min(text.Length, MaxChars * 2));
        int chars = 0;
        bool pendingSpace = false;
        foreach (var rune in text.EnumerateRunes())
        {
            if (Rune.IsWhiteSpace(rune))
            {
                pendingSpace = builder.Length > 0;
                continue;
            }
            if (Rune.IsControl(rune)) continue;
            if (chars + (pendingSpace ? 2 : 1) > limit) break;
            if (pendingSpace) { builder.Append(' '); chars++; pendingSpace = false; }
            builder.Append(rune);
            chars++;
        }
        var result = builder.ToString().Trim();
        return result.Length == 0 ? null : result;
    }

    /// <summary>输入框里实时显示的字数（按同一个口径数）。</summary>
    public static int Count(string? text) => string.IsNullOrEmpty(text) ? 0 : text.EnumerateRunes().Count();

    public static bool ReadPhrases(IEnumerable<string> lines, out List<string> phrases, out int invalidLine)
    {
        phrases = [];
        invalidLine = 0;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        int line = 0;
        foreach (string raw in lines)
        {
            line++;
            var phrase = Normalize(raw, int.MaxValue);
            if (phrase is null) continue;
            if (Count(phrase) > MaxChars) { invalidLine = line; return false; }
            if (seen.Add(phrase)) phrases.Add(phrase);
        }
        return true;
    }
}

internal enum ChatReceiveMode { Paused, Notifications, Conversation }

internal sealed record ChatLine(long Id, bool Mine, string Body, long At);

/// <summary>游标和未读属于本局。只把界面已经展示的对方消息标为已读。</summary>
internal sealed class ChatHistory
{
    private readonly List<ChatLine> _lines = [];
    private int _readThrough, _unread;
    public long Cursor { get { lock (_lines) return _lines.Count == 0 ? 0 : _lines[^1].Id; } }
    public int Unread { get { lock (_lines) return _unread; } }

    public bool Append(ChatLine line)
    {
        lock (_lines)
        {
            if (line.Id <= (_lines.Count == 0 ? 0 : _lines[^1].Id)) return false;
            _lines.Add(line);
            if (!line.Mine) _unread++;
            return true;
        }
    }

    public IReadOnlyList<ChatLine> LinesFrom(int rendered, int limit, out bool more)
    {
        lock (_lines)
        {
            int count = Math.Min(_lines.Count - rendered, limit);
            more = rendered + count < _lines.Count;
            return count > 0 ? _lines.GetRange(rendered, count) : Array.Empty<ChatLine>();
        }
    }

    public void MarkReadThrough(int rendered)
    {
        lock (_lines)
        {
            int end = Math.Min(rendered, _lines.Count);
            while (_readThrough < end)
            {
                if (!_lines[_readThrough].Mine) _unread--;
                _readThrough++;
            }
        }
    }
}

/// <summary>固定窗口限速：最近 60 秒内已发 N 条就不许再发。只用单调时钟（TickCount64）。</summary>
internal sealed class ChatRateGate
{
    private readonly long _windowMs;
    private readonly int _limit;
    private readonly Queue<long> _sent = new();

    public ChatRateGate(int limit = ChatText.PerMinute, long windowMs = 60_000)
    {
        _limit = Math.Max(1, limit);
        _windowMs = Math.Max(1000, windowMs);
    }

    public bool TryTake(long nowMs)
    {
        lock (_sent)
        {
            while (_sent.Count > 0 && nowMs - _sent.Peek() >= _windowMs) _sent.Dequeue();
            if (_sent.Count >= _limit) return false;
            _sent.Enqueue(nowMs);
            return true;
        }
    }

    /// <summary>还要等多少毫秒才能再发；可以马上发就是 0。</summary>
    public long WaitMs(long nowMs)
    {
        lock (_sent)
        {
            while (_sent.Count > 0 && nowMs - _sent.Peek() >= _windowMs) _sent.Dequeue();
            if (_sent.Count < _limit) return 0;
            return Math.Max(0, _windowMs - (nowMs - _sent.Peek()));
        }
    }
}
