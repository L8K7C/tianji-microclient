namespace Tianji.Core.Behavior;

/// <summary>
/// 误点保护（基础设置 → 微端设置 → 误点保护）。
/// 同一个目标在短时间内的第二次点击被吞掉，避免客户端连点双发（换宠/用药最怕这个）。
/// </summary>
public sealed class ClickGuard
{
    private readonly Dictionary<string, long> _last = new(StringComparer.Ordinal);
    private string _lastKey = "";
    private long _lastMs = long.MinValue;

    public int WindowMs { get; set; } = 250;

    /// <summary>返回 true = 这次点击要被吞掉。</summary>
    public bool Block(string key, long nowMs)
    {
        if (_last.TryGetValue(key, out var prev) && nowMs - prev < WindowMs && nowMs >= prev) return true;
        _last[key] = nowMs;
        _lastKey = key;
        _lastMs = nowMs;
        return false;
    }

    public void Reset()
    {
        _last.Clear();
        _lastKey = "";
        _lastMs = long.MinValue;
    }

    public string LastKey => _lastKey;
    public long LastMs => _lastMs;
}
