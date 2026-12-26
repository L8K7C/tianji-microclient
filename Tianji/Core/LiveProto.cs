using System.Buffers.Binary;
using System.Globalization;

namespace Tianji.Core;

public static class LiveProto
{
    public const uint CmdLoginRoom = 0x030001;
    public const uint CmdRoleList = 0x030003;
    public const uint CmdChangeScene = 0x030004;
    public const uint CmdStart = 0x0B0001;

    public static byte[] BuildRoleList(ushort scene)
    {
        var body = new byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(body, scene);
        return body;
    }

    public static byte[] BuildChangeScene(ushort from, ushort to, ushort n = 1)
    {
        var body = new byte[10];
        BinaryPrimitives.WriteUInt16BigEndian(body, from);
        BinaryPrimitives.WriteUInt16BigEndian(body.AsSpan(2), to);
        BinaryPrimitives.WriteUInt16BigEndian(body.AsSpan(8), n);
        return body;
    }

    /// <summary>0x030003/0x030004 成功回包：code(4) + msgLen(2) + msg + scene(2)。失败或截断返回 0。</summary>
    public static ushort SceneOf(byte[] body)
    {
        // 失败回包只有 ReturnCode；把错误正文当 scene 会把“操作失败”的“操”读成 45785。
        if (body.Length < 6 || BinaryPrimitives.ReadInt32BigEndian(body) != 0) return 0;
        int offset = 6 + BinaryPrimitives.ReadUInt16BigEndian(body.AsSpan(4));
        return body.Length >= offset + 2
            ? BinaryPrimitives.ReadUInt16BigEndian(body.AsSpan(offset)) : (ushort)0;
    }
    /// <summary>仅用于0x030004成功回包：官方ChangeSceneP在sceneID后读取ver。</summary>
    public static ushort SceneVersionOf(byte[] body)
    {
        if (SceneOf(body) == 0) return 0;
        int offset = 6 + BinaryPrimitives.ReadUInt16BigEndian(body.AsSpan(4));
        return body.Length >= offset + 4 ? BinaryPrimitives.ReadUInt16BigEndian(body.AsSpan(offset + 2)) : (ushort)0;
    }

    /// <summary>0x030001 回包里的场景号（code(4) + msgLen(2) + room(2) + scene(2)）。</summary>
    public static ushort LoginRoomScene(byte[] body) =>
        body.Length >= 10 ? BinaryPrimitives.ReadUInt16BigEndian(body.AsSpan(8)) : (ushort)0;

    public static ushort LoginRoomRoom(byte[] body) =>
        body.Length >= 8 ? BinaryPrimitives.ReadUInt16BigEndian(body.AsSpan(6)) : (ushort)0;

    // ---- 0x070001 / 0x070002 目录（T_DIR_RECOMMEND_*，换房/选服走这条路） ----
    //
    // 回包 168 B = code u32 + msgLen u16 + count u16 + count×20 B（下面 DirEntry）。

    public const uint CmdDirRecommend = 0x070001;
    public const uint CmdDirRecommendReply = 0x070002;

    /// <summary>0x070002 一条 20 B 目录项。前 5 个字段与末尾端口有实测支撑，<see cref="Raw4"/> 语义待定。</summary>
    public readonly record struct DirEntry(
        byte Group,         // +0  实测 0/1/2（推荐分组）
        ushort RoomId,      // +1  BE（+1 高字节恒 0：实测房间号 4-195，17_RoomList.xml 最大 5780）
        byte Flag,          // +3  恒 0
        ushort Capacity,
        ushort Online,      // +6  可变（122/142/86/104/136/114/74/60…）
        byte Flags,         // +8  恒 0
        uint Raw4,          // +9  BE 读法 0xBCD99F0B…；LE 读法 0x0B9FD9F2/AC/BC、0x1EA0A853
        uint Seq,           // +13 BE 读法 5-8（线路/节点序号，未定）
        ushort Port,        // +17 恒 443
        byte Pad)           // +19 恒 0
    {
        public uint NodeLe => BinaryPrimitives.ReverseEndianness(Raw4);
    }

    public sealed class DirReply
    {
        public uint Code { get; set; }
        public ushort MsgLen { get; set; }
        public ushort Count { get; set; }
        public List<DirEntry> Entries { get; } = new();
        public int Trailing { get; set; }
        public bool Truncated { get; set; }
    }

    /// <summary>0x070002 目录回包：code u32 + msgLen u16 + count u16 + count×20 B。</summary>
    public static DirReply DecodeDirReply(byte[] body)
    {
        var d = new DirReply();
        if (body is null || body.Length < 8) return d;
        d.Code = BinaryPrimitives.ReadUInt32BigEndian(body);
        d.MsgLen = BinaryPrimitives.ReadUInt16BigEndian(body.AsSpan(4));
        d.Count = BinaryPrimitives.ReadUInt16BigEndian(body.AsSpan(6));
        for (int i = 0; i < d.Count; i++)
        {
            int off = 8 + i * 20;
            if (off + 20 > body.Length) { d.Truncated = true; break; }
            var s = body.AsSpan(off, 20);
            d.Entries.Add(new DirEntry(
                s[0],
                BinaryPrimitives.ReadUInt16BigEndian(s[1..]),
                s[3],
                BinaryPrimitives.ReadUInt16BigEndian(s[4..]),
                BinaryPrimitives.ReadUInt16BigEndian(s[6..]),
                s[8],
                BinaryPrimitives.ReadUInt32BigEndian(s[9..]),
                BinaryPrimitives.ReadUInt32BigEndian(s[13..]),
                BinaryPrimitives.ReadUInt16BigEndian(s[17..]),
                s[19]));
        }
        d.Trailing = body.Length - (8 + d.Entries.Count * 20);
        return d;
    }

    public static uint ParseUin(string? raw)
    {
        var s = (raw ?? "").Trim();
        if (s.Length == 0) return 0;
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) s = s[2..];
        if (s.Length == 0) return 0;
        var allDigits = s.All(char.IsAsciiDigit);
        if (allDigits && uint.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out var dec)) return dec;
        if (uint.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var hex)) return hex;
        return 0;
    }
}
