using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace Tianji.Core.Data;

/// <summary>
/// Angel.config 容器与 AMF3 XML 分帧。只做字节 → 文档字符串，不碰 XML/网络/文件。
/// </summary>
public static class AngelConfigReader
{
    private const byte Amf3XmlMarker = 0x0B;

    /// <summary>
    /// 接受两种输入：
    /// <list type="bullet">
    /// <item>packed 容器：1 B 版本 + u32be 压缩长度 + u16be 文档数 + zlib；</item>
    /// <item>raw 载荷：首字节 0x0B，N 份 AMF3 XML 首尾相接。</item>
    /// </list>
    /// </summary>
    public static IReadOnlyList<string> ReadDocuments(byte[] packedOrRaw)
    {
        ArgumentNullException.ThrowIfNull(packedOrRaw);
        if (packedOrRaw.Length == 0)
            throw new InvalidDataException("Angel.config 为空");

        if (packedOrRaw[0] == Amf3XmlMarker)
            return ParsePayload(packedOrRaw, packedOrRaw.Length, expectedCount: null);

        return ReadContainer(packedOrRaw);
    }

    private static IReadOnlyList<string> ReadContainer(byte[] data)
    {
        if (data.Length < 7)
            throw new InvalidDataException($"Angel.config 容器头不完整: {data.Length} B");

        var declared = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(1, 4));
        var count = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(5, 2));
        var actual = (uint)(data.Length - 7);
        if (declared != actual)
            throw new InvalidDataException($"Angel.config 压缩段长度不符: header={declared}, file={actual}");

        using (var input = new MemoryStream(data, 7, (int)actual, writable: false))
        using (var zlib = new ZLibStream(input, CompressionMode.Decompress))
        using (var output = new MemoryStream((int)declared))
        {
            zlib.CopyTo(output);
            if (output.Length == 0)
                throw new InvalidDataException("Angel.config 解压结果为空");

            // TryGetBuffer 避免 ToArray 再复制一份 10.4 MB。
            if (output.TryGetBuffer(out var buffer))
                return ParsePayload(buffer.Array!, (int)output.Length, count);
            return ParsePayload(output.ToArray(), (int)output.Length, count);
        }
    }

    private static IReadOnlyList<string> ParsePayload(byte[] payload, int length, int? expectedCount)
    {
        var docs = new List<string>(expectedCount ?? 32);
        var pos = 0;

        while (pos < length)
        {
            var start = pos;
            if (payload[pos] != Amf3XmlMarker)
                throw new InvalidDataException(
                    $"文档 #{docs.Count} 缺少 AMF3 XML 标记: offset={start}, byte=0x{payload[pos]:X2}");

            pos++;
            var header = ReadU29(payload, length, ref pos);
            if ((header & 1u) == 0)
                throw new InvalidDataException($"文档 #{docs.Count} 是 AMF3 引用，不是字面量: offset={start}");

            var docLength = header >> 1;
            if (docLength > (uint)(length - pos))
                throw new InvalidDataException(
                    $"文档 #{docs.Count} 长度越界: length={docLength}, remaining={length - pos}, offset={start}");

            docs.Add(Encoding.UTF8.GetString(payload, pos, (int)docLength));
            pos += (int)docLength;
        }

        if (expectedCount is { } expected && docs.Count != expected)
            throw new InvalidDataException($"Angel.config 文档数不符: header={expected}, actual={docs.Count}");

        if (pos != length)
            throw new InvalidDataException($"Angel.config 有尾随字节: trailing={length - pos}");

        return docs;
    }

    /// <summary>AMF3 U29：前三字节每字节 7 bit，第四字节 8 bit；bit0 为 1 表示字面量。</summary>
    private static uint ReadU29(byte[] data, int limit, ref int pos)
    {
        uint value = 0;
        for (var i = 0; i < 3; i++)
        {
            if (pos >= limit)
                throw new InvalidDataException("AMF3 U29 截断");
            var b = data[pos++];
            value = (value << 7) | (uint)(b & 0x7F);
            if ((b & 0x80) == 0) return value;
        }

        if (pos >= limit)
            throw new InvalidDataException("AMF3 U29 截断");
        return (value << 8) | data[pos++];
    }
}
