namespace Tianji.Core.Combat;

// One 10035 observation window. Count completed calls, not entries into a wait.
// The receiver is the thread that observed 10035, never a fixed UI thread ID.
internal sealed class ReceiveWaitWindow(int reader, long startedAt)
{
    internal enum Api { WaitForMultipleObjects, WaitForSingleObject, WaitForSingleObjectEx, GetMessageW, PeekMessageW }

    internal sealed record PairCounts(long First, long Second, long Other);
    internal sealed record Summary(string Api, long ReaderReturns, long OtherReturns,
        long? FirstOffsetMs, long? LastOffsetMs, long? MaxWaitMs, long? LastResult, PairCounts? WaitPair);

    private sealed class Counts
    {
        internal long Other;
        internal long Reader;
        internal long FirstSlot, SecondSlot;
        internal long? First, Last, MaxWait, Result;
    }

    private static readonly Api[] Kinds = Enum.GetValues<Api>();
    private readonly Counts[] _counts = Kinds.Select(_ => new Counts()).ToArray();

    internal void Returned(Api api, int thread, long endedAt, long elapsed, long result,
        uint? count = null, bool? waitAll = null)
    {
        if (endedAt < startedAt) return;
        var c = _counts[(int)api];
        if (thread != reader)
        {
            Interlocked.Increment(ref c.Other);
            return;
        }

        // Only the reader and the once-per-window snapshot touch these fields.
        lock (c)
        {
            c.Reader++;
            // Only wait-any with two objects has a meaningful first/second index here.
            if (api == Api.WaitForMultipleObjects && count == 2 && waitAll == false)
            {
                if (result == 0) c.FirstSlot++;
                if (result == 1) c.SecondSlot++;
            }
            c.First ??= endedAt - startedAt;
            c.Last = endedAt - startedAt;
            if (api != Api.PeekMessageW)
                c.MaxWait = Math.Max(c.MaxWait ?? 0, elapsed);
            c.Result = result;
        }
    }

    internal Summary[] Snapshot()
    {
        var rows = new Summary[KindCount];
        foreach (var api in Kinds)
        {
            var c = _counts[(int)api];
            lock (c)
                rows[(int)api] = new Summary(api.ToString(), c.Reader, Interlocked.Read(ref c.Other),
                    c.First, c.Last, c.MaxWait, c.Result, api == Api.WaitForMultipleObjects
                        ? new PairCounts(c.FirstSlot, c.SecondSlot, c.Reader - c.FirstSlot - c.SecondSlot)
                        : null);
        }
        return rows;
    }

    internal static int KindCount => Kinds.Length;
}
