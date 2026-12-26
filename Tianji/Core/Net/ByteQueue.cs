using System;

namespace Tianji.Core.Net;

/// <summary>
/// 中继用的环形字节队列（2026-11-03 从 AdfRelay 里拆出来修 bug）。
///
/// 原实现扩容判断只看 `_count + data.Length &gt; _buf.Length`，**没算已消费的 _start**：
/// 一帧被取走后 _start 前移、_count 变小，剩余空间在 _start 之后；这时再来一段数据，
/// 判断以为放得下，实际 `data.CopyTo(_buf.AsSpan(_start + _count))` 目标不够长，
/// 抛 ArgumentException("Destination is too short") → 中继会话直接断 → 游戏提示「网络连接关闭」。
/// 先检查尾部空间，必要时移动有效数据，只有总容量不足才扩容。每条泵独占一个队列。
/// </summary>
internal sealed class ByteQueue
{
    private byte[] _buf;
    private int _start, _count;

    public ByteQueue(int capacity) => _buf = new byte[Math.Max(64, capacity)];

    public int Count => _count;

    public ReadOnlySpan<byte> Span => _buf.AsSpan(_start, _count);

    public void Append(ReadOnlySpan<byte> data)
    {
        if (data.Length == 0) return;
        data.CopyTo(WriteBuffer(data.Length).Span);
        Advance(data.Length);
    }

    // 从申请到 Advance 之间不能再移动队列。接收失败或 EOF 时不提交字节。
    internal Memory<byte> WriteBuffer(int length)
    {
        if (length < 0) throw new ArgumentOutOfRangeException(nameof(length));
        if (length > _buf.Length - _start - _count)
        {
            int needed = checked(_count + length);
            var next = needed <= _buf.Length ? _buf : new byte[Math.Max(needed, checked(_buf.Length * 2))];
            Span.CopyTo(next);
            _buf = next;
            _start = 0;
        }
        return _buf.AsMemory(_start + _count, length);
    }

    internal void Advance(int length)
    {
        if ((uint)length > (uint)(_buf.Length - _start - _count)) throw new ArgumentOutOfRangeException(nameof(length));
        _count += length;
    }

    public byte[] TakeAll() => Take(_count);

    public byte[] Take(int count) => BorrowAndConsume(count).ToArray();

    // 返回值只在下一次写队列之前有效。跨轮保存（例如延迟交付）必须另存副本。
    internal ReadOnlyMemory<byte> BorrowAndConsume(int count)
    {
        if ((uint)count > (uint)_count) throw new ArgumentOutOfRangeException(nameof(count));
        var slice = _buf.AsMemory(_start, count);
        _start += count;
        _count -= count;
        if (_count == 0) _start = 0;
        return slice;
    }
}
