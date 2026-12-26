namespace Tianji.UI;

/// <summary>确保准备阶段或异步收尾异常时仍释放本窗口的例程展示占用。</summary>
internal sealed class RoutineUiScope : IDisposable
{
    private Action? _release;

    internal RoutineUiScope(Action enter, Action leave, Action clear)
    {
        _release = () =>
        {
            try { leave(); }
            finally { clear(); }
        };
        try { enter(); }
        catch
        {
            Dispose();
            throw;
        }
    }

    public void Dispose() => Interlocked.Exchange(ref _release, null)?.Invoke();
}
