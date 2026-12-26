namespace Tianji.Core.Behavior;

/// <summary>Measures posted UI-message latency separately from WM_TIMER scheduling. At most one callback is queued.</summary>
public sealed class UiDispatchProbe : IDisposable
{
    private readonly Action<Action> _post;
    private readonly Action<long> _observed;
    private readonly Func<long> _clock;
    private int _pending, _disposed, _generation;

    public UiDispatchProbe(Action<Action> post, Action<long> observed, Func<long>? clock = null)
    {
        _post = post;
        _observed = observed;
        _clock = clock ?? (() => Environment.TickCount64);
    }

    // Call from a background timer; never inspect a Control or call Flash here.
    public bool Pulse()
    {
        if (Volatile.Read(ref _disposed) != 0 || Interlocked.CompareExchange(ref _pending, 1, 0) != 0) return false;
        int generation = Volatile.Read(ref _generation);
        long posted = _clock();
        try
        {
            _post(() =>
            {
                try
                {
                    if (Volatile.Read(ref _disposed) == 0 && generation == Volatile.Read(ref _generation))
                        _observed(Math.Max(0, _clock() - posted));
                }
                catch { /* A failed observation must not escape the UI dispatcher. */ }
                finally { Volatile.Write(ref _pending, 0); }
            });
            return true;
        }
        catch
        {
            Volatile.Write(ref _pending, 0);
            return false;
        }
    }

    // A foreground/player transition invalidates old latency, but must not allow another queued callback.
    public void ResetWindow() => Interlocked.Increment(ref _generation);

    public void Dispose() => Interlocked.Exchange(ref _disposed, 1);
}
