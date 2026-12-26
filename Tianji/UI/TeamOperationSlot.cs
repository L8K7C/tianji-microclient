namespace Tianji.UI;

/// <summary>
/// 一个窗口同一时刻只有一个队伍操作。取消只撤销继续工作的资格，
/// 等原调用的 using 退出才允许下一项开始，避免两个 finally 互相解锁。
/// </summary>
internal sealed class TeamOperationSlot
{
    private Lease? _current;
    internal Lease? Current => Volatile.Read(ref _current);

    internal Lease? TryBegin()
    {
        if (Current is not null) return null;
        var next = new Lease(this);
        if (Interlocked.CompareExchange(ref _current, next, null) is null) return next;
        next.Dispose();
        return null;
    }

    internal void Cancel() => Current?.Cancel();

    internal sealed class Lease : IDisposable
    {
        private readonly TeamOperationSlot _slot;
        private readonly CancellationTokenSource _source = new();
        private int _disposed;

        internal Lease(TeamOperationSlot slot)
        {
            _slot = slot;
            Token = _source.Token;
        }

        internal CancellationToken Token { get; }
        internal bool IsCurrent => !Token.IsCancellationRequested && ReferenceEquals(_slot.Current, this);

        internal void Cancel()
        {
            if (Volatile.Read(ref _disposed) == 0) _source.Cancel();
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            Interlocked.CompareExchange(ref _slot._current, null, this);
            _source.Dispose();
        }
    }
}
