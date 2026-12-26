using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace Tianji.Core;

/// <summary>
/// ADF 入站粘包/拆包。与原生 SocketProxy 的读缓冲同构（docs/NATIVE_ADF_PROXY.md §2.2）：
/// 按 magic 0x9527 重同步、按 +0x12 的长度切包、跨 TCP 段拼接。
/// 纯逻辑，无 socket 依赖，便于单测。
/// </summary>
public sealed class AdfStream
{
    private readonly List<byte> _buf = new();

    /// <summary>非 magic 字节丢弃并重同步的次数（原生同样是按 magic 扫描）。</summary>
    public int Resyncs { get; private set; }

    public int BufferedBytes => _buf.Count;

    /// <summary>喂一段 TCP 数据，返回这次能切出的完整帧（可能 0 个或多个）。</summary>
    public IReadOnlyList<Adf.Frame> Push(ReadOnlySpan<byte> chunk)
    {
        foreach (var b in chunk) _buf.Add(b);

        var frames = new List<Adf.Frame>();
        var span = CollectionsMarshal.AsSpan(_buf);
        var offset = 0;
        while (offset < span.Length)
        {
            var used = Adf.TryRead(span[offset..], out var frame);
            if (used == 0) break;                 // 头/体不全，等下一段
            if (used < 0) { offset++; Resyncs++; continue; }   // 不是本协议，丢 1 字节重同步
            frames.Add(frame);
            offset += used;
        }
        if (offset > 0) _buf.RemoveRange(0, offset);
        return frames;
    }

    /// <summary>把整段字节切成帧。</summary>
    public static List<Adf.Frame> Split(ReadOnlySpan<byte> raw)
    {
        var s = new AdfStream();
        var frames = new List<Adf.Frame>(s.Push(raw));
        return frames;
    }
}
