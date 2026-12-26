namespace Tianji.Core.Combat;

/// <summary>图标加载失败的有界冷却；宿主负责同步，只为已登记资源键记录状态。</summary>
internal sealed class MarkIconRetryGate
{
    internal const int InitialCooldownMs = 2000, MaximumCooldownMs = 30000;
    private readonly Dictionary<string, (long At, int Count)> _failures = new(StringComparer.Ordinal);
    internal int PendingCount => _failures.Count;

    internal bool CanAttempt(string resource, long now) => !string.IsNullOrEmpty(resource)
        && (!_failures.TryGetValue(resource, out var failure)
            || now >= failure.At && now - failure.At >= Cooldown(failure.Count));

    internal void RecordFailure(string resource, long now)
    {
        if (string.IsNullOrEmpty(resource)) return;
        int count = _failures.TryGetValue(resource, out var before) ? Math.Min(5, before.Count + 1) : 1;
        _failures[resource] = (now, count);
    }

    internal void RecordSuccess(string resource) => _failures.Remove(resource);
    private static int Cooldown(int count) => Math.Min(MaximumCooldownMs, InitialCooldownMs << Math.Clamp(count - 1, 0, 4));
}
