using System.Collections.Concurrent;

namespace Tianji.Core.Net;

/// <summary>
/// 扣住一帧、到点再交给本地游戏（防卡换刷的投递端）。
///
/// 约束（见 docs/RESIST_NATIVE_AUDIT_20261102.md 的验收条件）：
///   - 同一时刻最多扣一帧；新帧到来时先把扣着的补发，保证交付顺序；
///   - 到期由本类自己的定时器触发，不依赖「下一次真实收包」；
///   - 会话结束直接丢弃，不会把上一局的帧送进下一局；
///   - 字节原样交付，不重写、不复制给服务器。
/// 线程安全：relay 泵线程和定时器线程都会进来。
/// </summary>
public sealed class InboundHoldQueue : IDisposable
{
    private readonly Action<byte[]> _deliver;
    private readonly Action<string>? _log;
    private readonly object _gate = new();

    private byte[]? _pending;
    private CancellationTokenSource? _cts;
    private bool _disposed;

    private long _held, _delivered, _flushedEarly, _dropped;

    public InboundHoldQueue(Action<byte[]> deliver, Action<string>? log = null)
    {
        _deliver = deliver ?? throw new ArgumentNullException(nameof(deliver));
        _log = log;
    }

    public long Held => Interlocked.Read(ref _held);
    public long Delivered => Interlocked.Read(ref _delivered);
    public long FlushedEarly => Interlocked.Read(ref _flushedEarly);
    public long Dropped => Interlocked.Read(ref _dropped);

    public bool HasPending
    {
        get { lock (_gate) return _pending is not null; }
    }

    /// <summary>扣一帧，<paramref name="delayMs"/> 后原样交付。</summary>
    public bool Hold(byte[] frame, int delayMs)
    {
        ArgumentNullException.ThrowIfNull(frame);
        byte[]? previous = null;
        CancellationTokenSource cts;
        lock (_gate)
        {
            if (_disposed) return false;
            if (_pending is not null)
            {
                previous = _pending;
                _pending = null;
                DropTimerLocked();
            }
            _pending = frame;
            _cts = cts = new CancellationTokenSource();
        }
        Interlocked.Increment(ref _held);
        if (previous is not null)
        {
            Interlocked.Increment(ref _flushedEarly);
            _log?.Invoke($"hold flush-early {previous.Length}B");
            Deliver(previous);
        }
        _ = Task.Run(async () =>
        {
            try { await Task.Delay(Math.Max(0, delayMs), cts.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
            catch (ObjectDisposedException) { return; }
            TakeAndDeliver(cts);
        });
        return true;
    }

    /// <summary>下一帧不等了：把扣着的先补发，保持顺序。</summary>
    public void FlushEarly()
    {
        byte[]? frame;
        lock (_gate)
        {
            frame = _pending;
            _pending = null;
            DropTimerLocked();
        }
        if (frame is null) return;
        Interlocked.Increment(ref _flushedEarly);
        _log?.Invoke($"hold flush-early {frame.Length}B");
        Deliver(frame);
    }

    internal bool DiscardPending()
    {
        lock (_gate)
        {
            if (_pending is null) return false;
            _pending = null;
            DropTimerLocked();
            Interlocked.Increment(ref _dropped);
            return true;
        }
    }

    private void TakeAndDeliver(CancellationTokenSource cts)
    {
        byte[]? frame;
        lock (_gate)
        {
            if (_disposed || _pending is null || !ReferenceEquals(_cts, cts)) return;
            frame = _pending;
            _pending = null;
            DropTimerLocked();
        }
        Deliver(frame);
    }

    private void Deliver(byte[] frame)
    {
        try
        {
            _deliver(frame);
            Interlocked.Increment(ref _delivered);
        }
        catch (Exception ex)
        {
            _log?.Invoke("hold deliver failed: " + ex.Message);
        }
    }

    private void DropTimerLocked()
    {
        try { _cts?.Cancel(); } catch { }
        try { _cts?.Dispose(); } catch { }
        _cts = null;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            if (_pending is not null)
            {
                _pending = null;
                Interlocked.Increment(ref _dropped);
            }
            DropTimerLocked();
        }
    }
}
