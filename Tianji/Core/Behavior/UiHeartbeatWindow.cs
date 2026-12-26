namespace Tianji.Core.Behavior;

/// <summary>Fixed-size UI heartbeat histogram, independent of wall clock and game/packet timing.</summary>
public sealed class UiHeartbeatWindow
{
    private readonly int[] _delays = new int[256];
    private long _last, _start;
    private bool _started;
    private int _count;
    public long WindowMs { get; private set; }
    public int PeakDelayMs { get; private set; }
    public uint Stalls200Ms { get; private set; }
    public int P95DelayMs
    {
        get
        {
            int remaining = (int)Math.Ceiling(_count * 0.95);
            if (remaining == 0) return 0;
            for (int i = 0; i < _delays.Length; i++) if ((remaining -= _delays[i]) <= 0) return i;
            return 255;
        }
    }
    public void Reset(long now)
    {
        Array.Clear(_delays);
        _last = _start = now;
        _started = true;
        _count = 0;
        WindowMs = PeakDelayMs = 0;
        Stalls200Ms = 0;
    }
    public void Observe(long now)
    {
        if (!_started || now < _last) { Reset(now); return; }
        long gap = now - _last;
        _last = now;
        WindowMs = now - _start;
        int delay = (int)Math.Min(int.MaxValue, Math.Max(0, gap - 100));
        _delays[Math.Min(255, delay)]++;
        _count++;
        PeakDelayMs = Math.Max(PeakDelayMs, delay);
        if (delay >= 200) Stalls200Ms++;
    }

    /// <summary>A sample may be taken by a posted message while WM_TIMER is starved. Preserve the last timer tick.</summary>
    public void NextWindow(long now)
    {
        if (!_started || now < _last) { Reset(now); return; }
        Array.Clear(_delays);
        _start = now;
        _count = 0;
        WindowMs = PeakDelayMs = 0;
        Stalls200Ms = 0;
    }
}
