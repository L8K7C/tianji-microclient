using System.Diagnostics;
using System.Reflection;

namespace Tianji.Core.Behavior;

public enum UiWorkKind { FlashCall, SnapshotApply, BattlePaint, MaintenanceTick }

/// <summary>Only fixed numeric categories; no COM names, arguments, paths or account data.</summary>
[Obfuscation(Exclude = true, ApplyToMembers = true)]
public sealed record UiWorkSample(UiWorkKind Kind, long Calls, double TotalMs, double PeakMs, long SlowCalls)
{
    public UiWorkSample Normalize() => this with
    {
        Calls = Math.Max(0, Calls), SlowCalls = Math.Clamp(SlowCalls, 0, Math.Max(0, Calls)),
        TotalMs = double.IsFinite(TotalMs) ? Math.Max(0, TotalMs) : 0,
        PeakMs = double.IsFinite(PeakMs) ? Math.Max(0, PeakMs) : 0,
    };
}

/// <summary>UI-thread-owned counters. Scopes are structs; recording does no I/O and allocates no objects.</summary>
public sealed class UiWorkMeter
{
    private readonly Func<long> _clock;
    private readonly double _ticksPerMs;
    private readonly long[] _calls = new long[4], _total = new long[4], _peak = new long[4], _slow = new long[4];

    public UiWorkMeter(Func<long>? clock = null)
    {
        _clock = clock ?? (() => Stopwatch.GetTimestamp());
        _ticksPerMs = clock is null ? Stopwatch.Frequency / 1000.0 : 1.0;
    }

    public Scope Measure(UiWorkKind kind) => (uint)kind < 4 ? new(this, kind, _clock()) : default;

    private void Complete(UiWorkKind kind, long began)
    {
        int i = (int)kind;
        long elapsed = Math.Max(0, _clock() - began);
        _calls[i]++;
        _total[i] += elapsed;
        _peak[i] = Math.Max(_peak[i], elapsed);
        if (elapsed / _ticksPerMs >= 50) _slow[i]++;
    }

    public UiWorkSample[] CaptureAndReset()
    {
        var result = new UiWorkSample[4];
        for (int i = 0; i < result.Length; i++)
            result[i] = new((UiWorkKind)i, _calls[i], _total[i] / _ticksPerMs, _peak[i] / _ticksPerMs, _slow[i]);
        Array.Clear(_calls); Array.Clear(_total); Array.Clear(_peak); Array.Clear(_slow);
        return result;
    }

    public readonly struct Scope : IDisposable
    {
        private readonly UiWorkMeter? _owner;
        private readonly UiWorkKind _kind;
        private readonly long _began;
        internal Scope(UiWorkMeter owner, UiWorkKind kind, long began) => (_owner, _kind, _began) = (owner, kind, began);
        public void Dispose() => _owner?.Complete(_kind, _began);
    }
}
