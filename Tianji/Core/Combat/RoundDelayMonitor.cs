namespace Tianji.Core.Combat;

/// <summary>
/// 040ec0/B0002、041ef0/B0008 记回合起点，042980/B0003 记操作回执；
/// 042180/B0004：分别严格超过 9000ms、1000ms 才计一次，随后清空本回合。
/// 041c00/B0007：我方补位检查后重置两个时间。使用单调时钟避免系统校时跳变。
/// </summary>
public sealed class RoundDelayMonitor
{
    private bool _enabled, _eligible;
    private long? _readyAt, _ackAt;
    public int Count { get; private set; }
    public bool Enabled
    {
        get => _enabled;
        set { if (_enabled == value) return; _enabled = value; ClearWindow(); }
    }
    public RoundDelaySnapshot Snapshot => new(_enabled && _eligible, _readyAt, _ackAt, Count);
    public void Begin(bool eligible) { _eligible = eligible; Count = 0; ClearWindow(); }
    public void Stop() { _eligible = false; ClearWindow(); }
    private void ClearWindow() { _readyAt = _ackAt = null; }
    public void Ready(long now) { if (_enabled && _eligible) _readyAt = now; }
    public void ActionAck(long now) { if (_enabled && _eligible) _ackAt = now; }
    public bool Settle(long now)
    {
        bool delayed = _enabled && _eligible && _readyAt is { } start && _ackAt is { } ack
            && now - start > 9000 && now - ack > 1000;
        if (delayed) Count++;
        ClearWindow();
        return delayed;
    }
    public bool MyReplacement(long now)
    {
        if (!_enabled || !_eligible || _readyAt is not { } start) return false;
        // 原生补位分支允许尚无操作回执；但已结算的空窗口不能重新累计。
        bool delayed = now - start > 9000 && (_ackAt is not { } ack || now - ack > 1000);
        if (delayed) Count++;
        _readyAt = _ackAt = now;
        return delayed;
    }
}

public readonly record struct RoundDelaySnapshot(bool Active, long? ReadyAt, long? AckAt, int Count)
{
    public string Status(long now) => Active && ReadyAt is not null && AckAt is { } ack
        ? $"等待结算 {Math.Max(0, now - ack) / 60000:00}:{Math.Max(0, now - ack) / 1000 % 60:00}"
        : "";
}
