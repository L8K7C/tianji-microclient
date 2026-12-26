using System.Collections.Concurrent;
using System.Buffers.Binary;

namespace Tianji.Core.Behavior;

/// <summary>只验入站开战成功返回头，不声称已完整解码整场协议。</summary>
internal static class ReplayStartFrame
{
    internal static bool IsIncomingSuccess(uint command, ReadOnlySpan<byte> body, bool sent) =>
        !sent && command == 0x0B0001 && body.Length >= 6 && BinaryPrimitives.ReadInt32BigEndian(body) == 0;
}

/// <summary>一份录制的有界后台会话。创建、首行、格式化、刷盘及关闭均只在自己的worker执行。</summary>
internal sealed class ReplayWriteSession<T>
{
    private readonly BlockingCollection<T> _queue;
    private readonly Func<TextWriter> _writerFactory;
    private readonly Func<string> _header;
    private readonly Func<T, string> _serialize;
    private readonly Action? _publish;
    private readonly Action<ReplayWriteSession<T>>? _ended;
    private readonly TaskCompletionSource<bool> _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _started, _accepting = 1, _finished;
    private long _dropped;

    internal ReplayWriteSession(int capacity, Func<TextWriter> writerFactory, Func<string> header,
        Func<T, string> serialize, Action<ReplayWriteSession<T>>? ended = null, Action? publish = null)
    {
        _queue = new(capacity);
        _writerFactory = writerFactory;
        _header = header;
        _serialize = serialize;
        _publish = publish;
        _ended = ended;
    }

    internal bool Accepting => Volatile.Read(ref _accepting) != 0;
    internal long Dropped => Interlocked.Read(ref _dropped);
    internal Task<bool> Completion => _completion.Task;

    internal bool Start()
    {
        if (Interlocked.Exchange(ref _started, 1) != 0) return false;
        try
        {
            new Thread(Pump) { IsBackground = true, Name = "battle-recorder" }.Start();
            return true;
        }
        catch
        {
            // 没有worker成功启动，不会再有消费者访问队列。
            Volatile.Write(ref _accepting, 0);
            Finish(false);
            return false;
        }
    }

    internal bool TryEnqueue(T entry)
    {
        if (!Accepting) return false;
        try
        {
            if (_queue.TryAdd(entry)) return true;
            if (Accepting) Interlocked.Increment(ref _dropped);
        }
        catch (InvalidOperationException) { } // Complete与生产者并发；包括已结束队列的ObjectDisposedException。
        return false;
    }

    internal void Complete()
    {
        if (Interlocked.Exchange(ref _accepting, 0) == 0) return;
        try { _queue.CompleteAdding(); }
        catch (ObjectDisposedException) { }
    }

    /// <summary>超时只返回未完成；不关闭worker仍在使用的writer/队列，也不补发成功通知。</summary>
    internal async Task<bool> CompleteWithinAsync(TimeSpan timeout)
    {
        Complete();
        var completed = await Task.WhenAny(Completion, Task.Delay(timeout)).ConfigureAwait(false);
        return ReferenceEquals(completed, Completion) && await Completion.ConfigureAwait(false);
    }

    private void Pump()
    {
        TextWriter? writer = null;
        bool healthy = true;
        try
        {
            writer = _writerFactory();
            writer.WriteLine(_header()); // 元数据必须先于队列里的开战首帧。
            foreach (var entry in _queue.GetConsumingEnumerable())
            {
                try
                {
                    writer.WriteLine(_serialize(entry));
                    if (_queue.Count == 0) writer.Flush();
                }
                catch { healthy = false; } // 尽量保留后续本机帧，任何失败都禁止上传这份不完整文件。
            }
            writer.Flush();
        }
        catch { healthy = false; }
        finally
        {
            Volatile.Write(ref _accepting, 0);
            try { writer?.Dispose(); } catch { healthy = false; }
            if (healthy && Dropped == 0)
                try { _publish?.Invoke(); } catch { healthy = false; }
            Finish(healthy && Dropped == 0);
        }
    }

    private void Finish(bool complete)
    {
        if (Interlocked.Exchange(ref _finished, 1) != 0) return;
        _queue.Dispose(); // 唯一正常释放点：worker已停止消费并关闭writer。
        _completion.TrySetResult(complete);
        try { _ended?.Invoke(this); } catch { }
    }
}
