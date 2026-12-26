namespace Tianji.Core.Combat;

// One instance per tracked connection. Only numeric timings survive the UI callback.
internal sealed class ReceiveReadTiming
{
    internal readonly record struct Sample(long? GapMs, int Candidates, long? LastCandidateAgeMs,
        bool? SameThread, bool KeepGap);

    private readonly object _gate = new();
    private long? _lastEnd, _candidateAt;
    private int _candidateThread, _count, _kept;

    internal void Candidate(long now, int thread)
    {
        lock (_gate)
        {
            _candidateAt = now;
            _candidateThread = thread;
            _count++;
        }
    }

    internal Sample Begin(long now, int thread)
    {
        lock (_gate)
        {
            long? gap = _lastEnd is long end && end <= now ? now - end : null;
            bool keep = gap >= 3100 && _kept < 8;
            if (keep) _kept++;
            if (_candidateAt is not long at || at > now)
                return new(gap, 0, null, null, keep);
            var sample = new Sample(gap, _count, now - at, thread == _candidateThread, keep);
            _count = 0;
            _candidateAt = null;
            return sample;
        }
    }

    internal void End(long now)
    {
        lock (_gate)
            if (!_lastEnd.HasValue || now > _lastEnd.Value) _lastEnd = now;
    }
}
