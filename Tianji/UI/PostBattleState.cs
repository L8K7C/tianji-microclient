namespace Tianji.UI;

/// <summary>
/// 每个窗口独立。结算回调和 UI 定时检查可能交错，竞争者直接返回，不等待收包线程。
/// BattleEndedAt 使用同一进程的 TickCount64，重连时的 0 不是一次结算。
/// </summary>
internal sealed class PostBattleState
{
    private long _completed;
    private long _active;
    private PendingNotice? _pending;

    internal sealed record PendingNotice(long EndedAt, long SentAt);
    internal PendingNotice? Pending => Volatile.Read(ref _pending);

    internal bool Handled(long ended) => ended <= Volatile.Read(ref _completed);

    internal Work? TryBegin(long ended)
    {
        if (Handled(ended) || Interlocked.CompareExchange(ref _active, ended, 0) != 0) return null;
        // 第一次读和占用之间，另一个线程可能恰好已处理完同一局。
        if (!Handled(ended)) return new Work(this, ended);
        Interlocked.CompareExchange(ref _active, 0, ended);
        return null;
    }

    internal void Remember(long ended)
    {
        long before;
        while (ended > (before = Volatile.Read(ref _completed)))
            if (Interlocked.CompareExchange(ref _completed, ended, before) == before) return;
    }

    internal sealed class Work : IDisposable
    {
        private PostBattleState? _owner;
        private readonly long _ended;

        internal Work(PostBattleState owner, long ended) => (_owner, _ended) = (owner, ended);
        internal void Complete() => _owner?.Remember(_ended);

        public void Dispose()
        {
            var owner = Interlocked.Exchange(ref _owner, null);
            if (owner is not null) Interlocked.CompareExchange(ref owner._active, 0, _ended);
        }
    }

    // 一次发布两个时间，旧回调只能清掉自己实际观察到的那一份。
    internal void WaitForNotice(long ended, long sent) =>
        Volatile.Write(ref _pending, new PendingNotice(ended, sent));
    internal bool TryClear(PendingNotice notice) =>
        ReferenceEquals(Interlocked.CompareExchange(ref _pending, null, notice), notice);
    internal void ResetNotice() => Interlocked.Exchange(ref _pending, null);
}
