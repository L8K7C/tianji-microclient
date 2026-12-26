namespace Tianji.Core.Behavior;

/// <summary>自动软提示的去重与过期状态；由宿主现有维护tick驱动，不创建计时器。</summary>
internal sealed class TransientStatusNotice
{
    internal const int DefaultLifetimeMs = 3500;
    private readonly ISet<string> _shown;
    private string? _activeText;
    private long _startedAt;
    private int _lifetimeMs;

    // 同一进程的多个窗口可共享shown，活动提示及取消状态仍各自独立。
    internal TransientStatusNotice(ISet<string>? shown = null) =>
        _shown = shown ?? new HashSet<string>(StringComparer.Ordinal);

    internal bool TryClaim(string category)
    {
        if (string.IsNullOrWhiteSpace(category)) return false;
        lock (_shown) return _shown.Add(category);
    }

    /// <summary>先让宿主写入提示，再Arm；正常SetStatus可一律调用Cancel。</summary>
    internal void Arm(string text, long now, int lifetimeMs = DefaultLifetimeMs)
    {
        _activeText = string.IsNullOrEmpty(text) ? null : text;
        _startedAt = now;
        _lifetimeMs = Math.Max(0, lifetimeMs);
    }

    internal void Cancel() => _activeText = null;

    // 回合等待会临时覆盖状态栏。自动提示被覆盖后已取消计时，不能再当成常驻消息恢复。
    internal string RestorableText(string currentText) =>
        string.Equals(currentText, _activeText, StringComparison.Ordinal) ? "" : currentText;

    internal bool TryExpire(string currentText, long now)
    {
        if (_activeText is null) return false;
        // 还兼容未经过SetStatus的旧直接赋值；不能清掉其后出现的新消息。
        if (!string.Equals(currentText, _activeText, StringComparison.Ordinal))
        {
            Cancel();
            return false;
        }
        if (now < _startedAt || now - _startedAt < _lifetimeMs) return false;
        Cancel();
        return true;
    }
}
