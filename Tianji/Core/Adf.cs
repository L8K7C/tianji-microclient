using System.Buffers.Binary;

namespace Tianji.Core;

/// <summary>
/// ADF（Angel Data Frame）
/// 头部固定 20 字节，全部大端：
///   magic    u16  = 38183 (0x9527)
///   version  u16
///   cmdID    u32
///   uin      u32
///   serial   u32
///   checkSum i16
///   length   u16   —— body 字节数
/// 之后是 length 字节的 body（protobuf / 原始字节）。
/// </summary>
public static class Adf
{
    public const ushort Magic = 38183;
    public const int HeadLen = 20;

    public readonly record struct Head(ushort Version, uint CmdId, uint Uin, uint Serial, short CheckSum, ushort Length);

    public readonly record struct Frame(Head Head, byte[] Body)
    {
        public byte[] ToBytes()
        {
            var buf = new byte[HeadLen + Body.Length];
            BinaryPrimitives.WriteUInt16BigEndian(buf, Magic);
            BinaryPrimitives.WriteUInt16BigEndian(buf.AsSpan(2), Head.Version);
            BinaryPrimitives.WriteUInt32BigEndian(buf.AsSpan(4), Head.CmdId);
            BinaryPrimitives.WriteUInt32BigEndian(buf.AsSpan(8), Head.Uin);
            BinaryPrimitives.WriteUInt32BigEndian(buf.AsSpan(12), Head.Serial);
            BinaryPrimitives.WriteInt16BigEndian(buf.AsSpan(16), Head.CheckSum);
            BinaryPrimitives.WriteUInt16BigEndian(buf.AsSpan(18), (ushort)Body.Length);
            Body.CopyTo(buf, HeadLen);
            return buf;
        }
    }

    /// <summary>读一帧；返回消耗字节数，0 表示数据不足。</summary>
    public static int TryRead(ReadOnlySpan<byte> buffer, out Frame frame)
    {
        frame = default;
        uint cmd;
        if (buffer.Length < HeadLen) return 0;
        ushort len;
        if (Combat.NativeReadPolicy.TryHeader(buffer, out int consumed, out cmd))
        {
            if (consumed <= 0) return consumed;
            len = (ushort)(consumed - HeadLen);
        }
        else
        {
            if (BinaryPrimitives.ReadUInt16BigEndian(buffer) != Magic) return -1;
            len = BinaryPrimitives.ReadUInt16BigEndian(buffer[18..]);
            if (buffer.Length < HeadLen + len) return 0;
            cmd = BinaryPrimitives.ReadUInt32BigEndian(buffer[4..]);
        }
        var head = new Head(
            BinaryPrimitives.ReadUInt16BigEndian(buffer[2..]),
            cmd,
            BinaryPrimitives.ReadUInt32BigEndian(buffer[8..]),
            BinaryPrimitives.ReadUInt32BigEndian(buffer[12..]),
            BinaryPrimitives.ReadInt16BigEndian(buffer[16..]),
            len);
        frame = new Frame(head, buffer.Slice(HeadLen, len).ToArray());
        return HeadLen + len;
    }

    /// <summary>
    /// 一次缓冲里可能有多帧（也可能前面带 tgw 之类的非 ADF 前缀）：按 magic 扫描逐帧切。
    /// 解析不了/不完整就停（返回已切出的部分），绝不抛给发送路径。
    /// </summary>
    public static IReadOnlyList<Frame> SplitFrames(ReadOnlySpan<byte> data)
    {
        var list = new List<Frame>();
        int off = 0;
        while (off + HeadLen <= data.Length)
        {
            int magic = off;
            while (magic + 1 < data.Length && !(data[magic] == 0x95 && data[magic + 1] == 0x27)) magic++;
            if (magic + 1 >= data.Length) break;
            int used = TryRead(data[magic..], out var frame);
            if (used <= 0) break;
            list.Add(frame);
            off = magic + used;
        }
        return list;
    }

    public static Frame Create(uint cmdId, uint uin, uint serial, ReadOnlySpan<byte> body, ushort version = 0) =>
        new(new Head(version, cmdId, uin, serial, 0, (ushort)body.Length), body.ToArray());

    /// <summary>
    /// 原版客户端 checkSum 恒为 0：
    /// ADFHead.checkSum 默认 0 且全 SWF 无赋值；EXE ADFHandler::send 只读 length/cmdID/serial，不校验 +0x10。
    /// 保留方法仅为字段对齐。
    /// </summary>
    public static short ComputeCheckSum(ReadOnlySpan<byte> body) => 0;

    public static string Describe(Frame f) =>
        $"magic=0x{Magic:X4} cmd=0x{f.Head.CmdId:X6} uin={f.Head.Uin} seq={f.Head.Serial} len={f.Body.Length}";
}
