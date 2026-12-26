namespace Tianji.UI;

/// <summary>每窗共享一次续签。先登记请求再执行，重入者只加入等待，取消仅影响对应等待者。</summary>
internal sealed class WindowRenewalGate<T> where T : class
{
    private Pending? _pending;
    internal bool IsPending => _pending is { Completion.Task.IsCompleted: false };

    private sealed class Pending(object owner, object host, int login, int movie)
    {
        internal readonly object Owner = owner, Host = host;
        internal readonly int Login = login, Movie = movie;
        internal readonly TaskCompletionSource<T?> Completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    internal void Reset() => _pending = null;

    internal Task<T?> Run(object owner, object host, int login, int movie,
        Func<Func<bool>, Task<T?>> start, CancellationToken waiter)
    {
        waiter.ThrowIfCancellationRequested();
        var current = _pending;
        if (current is { Completion.Task.IsCompleted: false } && ReferenceEquals(current.Owner, owner) && ReferenceEquals(current.Host, host)
            && current.Login == login && current.Movie == movie)
            return current.Completion.Task.WaitAsync(waiter);
        var request = new Pending(owner, host, login, movie);
        _pending = request;
        _ = CompleteAsync(request, start);
        return request.Completion.Task.WaitAsync(waiter);
    }

    private async Task CompleteAsync(Pending request, Func<Func<bool>, Task<T?>> start)
    {
        bool Current() => ReferenceEquals(_pending, request);
        try
        {
            var result = await start(Current);
            request.Completion.TrySetResult(Current() ? result : null);
        }
        catch (OperationCanceledException ex) { request.Completion.TrySetCanceled(ex.CancellationToken); }
        catch (Exception ex)
        {
            request.Completion.TrySetException(ex);
            // 所有等待者都已取消时也观察异常，等待者仍会取得原异常。
            _ = request.Completion.Task.Exception;
        }
        finally { Interlocked.CompareExchange(ref _pending, null, request); }
    }
}
