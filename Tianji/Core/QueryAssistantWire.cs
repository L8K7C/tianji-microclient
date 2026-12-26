using System.Buffers.Binary;
using System.Net.Sockets;
using System.Reflection;
using System.Text.Json.Serialization;
using Tianji.Core.Combat;

namespace Tianji.Core;

[Obfuscation(Exclude = true, ApplyToMembers = true)]
internal readonly record struct QueryLadder(uint Uin, int Rank, int WinPoint, int WinNums,
    [property: JsonIgnore] string Nickname = "",
    // 官方 0x0B0515 行里的 UserSimpleInfo.rankLevel（0..25），null = 该行没带。
    // 会随 ladder 行上报，服务端并进段位库（对局中的“对手段位”就是从那儿来的）。
    int? RankLevel = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] uint? Season = null);
[Obfuscation(Exclude = true, ApplyToMembers = true)]
internal readonly record struct QueryStar(int Rank, int SmallRank, int Star)
{
    public bool IsValid() => Rank is >= 0 and <= 5 && SmallRank is >= 0 and <= 4 && Star is >= 0 and <= 10_000_000;

    public string Label()
    {
        if (Rank == 5) return $"圣魔导师{Star}星";
        string[] tiers = ["学徒魔法师", "初级魔法师", "中级魔法师", "高级魔法师", "魔导士"];
        return Rank is >= 0 and <= 4 ? $"{tiers[Rank]}{SmallRank + 1}段{Star}星" : "未知段位";
    }
}
[Obfuscation(Exclude = true, ApplyToMembers = true)]
internal readonly record struct QueryRank(uint Uin, int RankLevel, QueryStar? MaxStar, int WinNums, int WinTimes, int FightTimes,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Source = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] uint? Season = null);

/// <summary>0x0B0514 个人战绩里算天梯匹配 key 需要的那三个字段（外加段位，方便日志）。</summary>
[Obfuscation(Exclude = true, ApplyToMembers = true)]
internal readonly record struct LadderFightRecord(uint Win, uint Score, uint Round, uint MyPoint, uint OtherPoint,
    uint[] MySpirit, uint[] OtherSpirit, uint FType);
internal readonly record struct LadderProfile(uint WinPoint, uint AllNums, uint LeftPlayTimes, int RankLevel, uint? Season = null,
    LadderFightRecord[]? Records = null);

internal static class QueryAssistantWire
{
    public const uint CmdLadder = 0x0B0515;
    public const uint CmdLadderProfile = 0x0B0514;   // 个人战绩：匹配 key 的三个输入都在这
    public const uint CmdRank = 0x0B0631;
    public const uint CmdRoomRange = 0x070003;
    public const uint CmdRoomRangeReply = 0x070004;

    private const string DirectoryHost = "dir.17roco.qq.com";
    private const int DirectoryPort = 443;
    private const int RoomPageSize = 8;
    private const int RoomEntrySize = 20;
    private const int MaxRoomPages = 1024;
    private const int DirectoryTicketSize = 64;

    public static async Task<IReadOnlyList<LiveProto.DirEntry>> QueryRoomsAsync(
        uint uin, byte[] activeToken, CancellationToken ct)
    {
        if (uin == 0 || activeToken is not { Length: DirectoryTicketSize } ||
            !Array.TrueForAll(activeToken, b => b is >= (byte)'0' and <= (byte)'9'
                or >= (byte)'A' and <= (byte)'F' or >= (byte)'a' and <= (byte)'f'))
            throw new InvalidOperationException("缺少当前游戏登录凭据，请重新进房间后查询");

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(25));
        var token = timeout.Token;
        var rooms = new SortedDictionary<ushort, LiveProto.DirEntry>();
        ushort cursor = 1;
        int pages = 0;
        int consecutiveDisconnects = 0;
        while (pages < MaxRoomPages)
        {
            using var client = new TcpClient { NoDelay = true };
            try
            {
                await client.ConnectAsync(DirectoryHost, DirectoryPort, token).ConfigureAwait(false);
                using var stream = client.GetStream();
                while (pages < MaxRoomPages)
                {
                    var response = await ReadRoomPageAsync(stream, uin, cursor, activeToken, token).ConfigureAwait(false);
                    if (!TryDecodeRoomPage(response, out ushort first, out var entries))
                        throw new InvalidDataException("目录服拒绝查询或房间列表不完整");
                    if (entries.Count == 0) return rooms.Values.ToArray();
                    int next = first + entries.Count;
                    if (next == cursor) return rooms.Values.ToArray();
                    if (first < cursor || next > ushort.MaxValue || entries.Count > RoomPageSize)
                        throw new InvalidDataException("目录服返回了无效的分页位置");
                    foreach (var entry in entries)
                        rooms[entry.RoomId] = entry;
                    cursor = (ushort)next;
                    pages++;
                    consecutiveDisconnects = 0;
                }
            }
            catch (Exception ex) when (!token.IsCancellationRequested && consecutiveDisconnects < 2 &&
                                       ex is not InvalidDataException && (ex is SocketException or IOException))
            {
                consecutiveDisconnects++;
            }
        }
        throw new InvalidDataException("目录服没有确认房间列表结束");
    }

    private static async Task<byte[]> ReadRoomPageAsync(NetworkStream stream, uint uin, ushort cursor,
        byte[] activeToken, CancellationToken ct)
    {
        byte[] body = BuildRoomRange(cursor, RoomPageSize, activeToken);
        byte[] request = Adf.Create(CmdRoomRange, uin, 0, body).ToBytes();
        try
        {
            await stream.WriteAsync(request, ct).ConfigureAwait(false);
        }
        finally
        {
            Array.Clear(body);
            Array.Clear(request);
        }

        var header = new byte[Adf.HeadLen];
        while (true)
        {
            await stream.ReadExactlyAsync(header, ct).ConfigureAwait(false);
            if (BinaryPrimitives.ReadUInt16BigEndian(header) != Adf.Magic)
                throw new InvalidDataException("目录服没有返回有效的游戏帧");
            uint cmd = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(4));
            uint responseUin = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(8));
            int len = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(18));
            var response = new byte[len];
            await stream.ReadExactlyAsync(response, ct).ConfigureAwait(false);
            if (cmd == 0x070104) continue;
            if (cmd != CmdRoomRangeReply || (responseUin != 0 && responseUin != uin))
                throw new InvalidDataException("目录服返回了不匹配的房间列表");
            return response;
        }
    }

    public static byte[] BuildRoomRange(ushort start, ushort count, ReadOnlySpan<byte> activeToken)
    {
        if (activeToken.Length != DirectoryTicketSize)
            throw new ArgumentException("目录服登录凭据长度错误", nameof(activeToken));
        var body = new byte[4 + DirectoryTicketSize];
        BinaryPrimitives.WriteUInt16BigEndian(body, start);
        BinaryPrimitives.WriteUInt16BigEndian(body.AsSpan(2), count);
        activeToken.CopyTo(body.AsSpan(4));
        return body;
    }

    public static bool TryDecodeRoomPage(ReadOnlySpan<byte> body, out ushort first,
        out IReadOnlyList<LiveProto.DirEntry> entries)
    {
        first = 0;
        entries = Array.Empty<LiveProto.DirEntry>();
        if (body.Length < 10 || BinaryPrimitives.ReadUInt32BigEndian(body) != 0) return false;
        int messageLength = BinaryPrimitives.ReadUInt16BigEndian(body[4..]);
        if (messageLength > body.Length - 10) return false;
        int rangeStart = 6 + messageLength;
        int count = BinaryPrimitives.ReadUInt16BigEndian(body[(rangeStart + 2)..]);
        if (body.Length != rangeStart + 4 + count * RoomEntrySize) return false;

        // 070004 比 070002 多一个起始索引，两者的 20 字节房间项相同。
        byte[] recommendShape = new byte[8 + count * RoomEntrySize];
        body[(rangeStart + 2)..].CopyTo(recommendShape.AsSpan(6));
        var decoded = LiveProto.DecodeDirReply(recommendShape);
        if (decoded.Truncated || decoded.Trailing != 0 || decoded.Entries.Any(e => e.RoomId == 0))
            return false;
        first = BinaryPrimitives.ReadUInt16BigEndian(body[rangeStart..]);
        entries = decoded.Entries;
        return true;
    }

    // 官方 PTB_0x0B0515_LadderFightQueryRankMessage_S2C（LadderMatchPluginLib 里的 AS 类）：
    //   f1 retInfo，f2 repeated UserSimpleInfo，f3 我方 rankLevel，f4 我方 rankChange。
    // UserSimpleInfo：f1 uin，f2 name，f3 winNums，f4 winPoint，f5 rankNum，
    //                 f6 medalList，f7 achivementNum，f8 showAchivement，**f9 rankLevel**。
    // 后 51 行是名次 26991–27041 / rankLevel 全是 8，顶层 f3=8 与自己那一段一致 ——
    // 所以 f9 是段位不是“类别”，以前按 category==25 过滤会把“我附近名次”那一段整段丢掉。
    public static QueryLadder[] DecodeLadder(ReadOnlySpan<byte> body)
    {
        var result = new List<QueryLadder>();
        var reader = new ProtoFields(body);
        bool accepted = false;
        while (reader.MoveNext())
        {
            if (reader.Field == 1 && reader.Wire == 2)
            {
                if (!IsSuccess(reader.Bytes)) return Array.Empty<QueryLadder>();
                accepted = true;
            }
            else if (reader.Field == 2 && reader.Wire == 2 &&
                DecodeLadderRow(reader.Bytes) is { } row)
                result.Add(row);
        }
        return accepted && reader.Valid ? result.OrderBy(r => r.Rank).ToArray() : Array.Empty<QueryLadder>();
    }

    private static QueryLadder? DecodeLadderRow(ReadOnlySpan<byte> body)
    {
        var reader = new ProtoFields(body);
        uint uin = 0;
        int rank = 0, wins = -1, points = -1, rankLevel = -1;
        string nickname = "";
        bool hasLevel = false;
        while (reader.MoveNext())
        {
            if (reader.Field == 2 && reader.Wire == 2)
            {
                nickname = CombatText.Decode(reader.Bytes);
                continue;
            }
            if (reader.Wire != 0 || reader.Value > uint.MaxValue) continue;
            if (reader.Field == 1) uin = (uint)reader.Value;
            if (reader.Value > int.MaxValue) continue;
            switch (reader.Field)
            {
                case 3: wins = (int)reader.Value; break;
                case 4: points = (int)reader.Value; break;
                case 5: rank = (int)reader.Value; break;
                case 9: rankLevel = (int)reader.Value; hasLevel = true; break;
            }
        }
        return reader.Valid && uin != 0 && rank > 0 && wins >= 0 && points >= 0
            ? new QueryLadder(uin, rank, points, wins, nickname,
                hasLevel && rankLevel is >= 0 and <= 25 ? rankLevel : null) : null;
    }

    // 0x0B0514（PTB_0x0B0514_LadderFightQueryPersonalMessage_S2C）：f1 retInfo，f2 winNums，f3 winPoint，
    // f8 rankLevel，f9 leftPlayTimes，f20 allNums…… 官方 requestMatch 正是拿 winPoint/allNums/leftPlayTimes 算匹配 key。
public static LadderProfile? DecodeLadderProfile(ReadOnlySpan<byte> body)
{
var reader = new ProtoFields(body);
bool accepted = false;
uint winPoint = 0, allNums = 0, leftPlayTimes = 0;
uint? season = null;
int rankLevel = -1;
List<LadderFightRecord>? records = null;
while (reader.MoveNext())
{
            if (reader.Field == 1 && reader.Wire == 2)
            {
                if (!IsSuccess(reader.Bytes)) return null;
                accepted = true;
                continue;
            }
            if (reader.Wire != 0 || reader.Value > uint.MaxValue) continue;
            switch (reader.Field)
            {
                case 3: winPoint = (uint)reader.Value; break;
                case 20: allNums = (uint)reader.Value; break;
                case 9: leftPlayTimes = (uint)reader.Value; break;
                case 8: rankLevel = (int)reader.Value; break;
case 19 when reader.Value > 0: season = (uint)reader.Value; break;
case 18 when reader.Wire == 2:
    if (DecodeFightRecord(reader.Bytes) is not { } record) continue;
    (records ??= []).Add(record);
    break;
}
}
return accepted && reader.Valid ? new LadderProfile(winPoint, allNums, leftPlayTimes, rankLevel, season, records?.ToArray()) : null;
}

private static LadderFightRecord? DecodeFightRecord(ReadOnlySpan<byte> body)
{
    var reader = new ProtoFields(body);
    uint win = 0, score = 0, round = 0, myPoint = 0, otherPoint = 0, ftype = 0;
    var mySpirit = new List<uint>();
    var otherSpirit = new List<uint>();
    while (reader.MoveNext())
    {
        if (reader.Field is 6 or 7)
        {
            var list = reader.Field == 6 ? mySpirit : otherSpirit;
            if (reader.Wire == 0 && reader.Value <= uint.MaxValue) list.Add((uint)reader.Value);
            else if (reader.Wire == 2) ReadPackedUInt32(reader.Bytes, list);
            continue;
        }
        if (reader.Wire != 0 || reader.Value > uint.MaxValue) continue;
        switch (reader.Field)
        {
            case 1: win = (uint)reader.Value; break;
            case 2: score = (uint)reader.Value; break;
            case 3: round = (uint)reader.Value; break;
            case 4: myPoint = (uint)reader.Value; break;
            case 5: otherPoint = (uint)reader.Value; break;
            case 8: ftype = (uint)reader.Value; break;
        }
    }
    return reader.Valid ? new LadderFightRecord(win, score, round, myPoint, otherPoint,
        mySpirit.ToArray(), otherSpirit.ToArray(), ftype) : null;
}

private static void ReadPackedUInt32(ReadOnlySpan<byte> bytes, List<uint> result)
{
    int offset = 0;
    while (offset < bytes.Length)
    {
        ulong value = 0;
        int shift = 0;
        bool complete = false;
        for (; offset < bytes.Length && shift <= 63; shift += 7)
        {
            byte b = bytes[offset++];
            if (shift == 63 && b > 1) return;
            value |= (ulong)(b & 0x7f) << shift;
            if (b < 0x80) { complete = true; break; }
        }
        if (!complete) return;
        if (value <= uint.MaxValue) result.Add((uint)value);
    }
}

    public static byte[] BuildRankTarget(uint target)
    {
        if (target == 0) throw new ArgumentOutOfRangeException(nameof(target));
        Span<byte> result = stackalloc byte[6];
        result[0] = 0x08;
        int length = 1;
        while (target > 0x7f)
        {
            result[length++] = (byte)((target & 0x7f) | 0x80);
            target >>= 7;
        }
        result[length++] = (byte)target;
        return result[..length].ToArray();
    }

    public static uint DecodeRankTarget(ReadOnlySpan<byte> body)
    {
        var reader = new ProtoFields(body);
        if (!reader.MoveNext() || reader.Field != 1 || reader.Wire != 0 || reader.Value > uint.MaxValue)
            return 0;
        uint target = (uint)reader.Value;
        return reader.MoveNext() || !reader.Valid ? 0 : target;
    }

    public static QueryRank? DecodeRank(uint target, ReadOnlySpan<byte> body)
    {
        if (target == 0) return null;
        var reader = new ProtoFields(body);
        bool accepted = false;
        int rankLevel = -1, winTimes = -1, winNums = -1, fightTimes = -1;
        QueryStar? maxStar = null;
        while (reader.MoveNext())
        {
            if (reader.Field == 1 && reader.Wire == 2)
            {
                if (!IsSuccess(reader.Bytes)) return null;
                accepted = true;
            }
            else if (reader.Field == 4)
            {
                // 字段缺失才是官方的无系别段位；损坏的嵌套消息不能清掉已知段位。
                if (reader.Wire != 2 || DecodeStar(reader.Bytes) is not { } star || !star.IsValid()) return null;
                maxStar = star;
            }
            else if (reader.Wire == 0 && reader.Value <= int.MaxValue)
            {
                switch (reader.Field)
                {
                    case 2: winTimes = (int)reader.Value; break;
                    case 3: rankLevel = (int)reader.Value; break;
                    case 5: winNums = (int)reader.Value; break;
                    case 6: fightTimes = (int)reader.Value; break;
                }
            }
        }
        return accepted && reader.Valid && rankLevel >= 0 && winTimes >= 0 && winNums >= 0 && fightTimes >= 0
            ? new QueryRank(target, rankLevel, maxStar, winNums, winTimes, fightTimes) : null;
    }

    private static QueryStar? DecodeStar(ReadOnlySpan<byte> body)
    {
        var reader = new ProtoFields(body);
        int rank = -1, smallRank = -1, star = -1;
        while (reader.MoveNext())
        {
            if (reader.Wire != 0 || reader.Value > int.MaxValue) continue;
            switch (reader.Field)
            {
                case 1: rank = (int)reader.Value; break;
                case 2: smallRank = (int)reader.Value; break;
                case 3: star = (int)reader.Value; break;
            }
        }
        return reader.Valid && rank >= 0 && smallRank >= 0 && star >= 0
            ? new QueryStar(rank, smallRank, star) : null;
    }

    private static bool IsSuccess(ReadOnlySpan<byte> body)
    {
        var reader = new ProtoFields(body);
        bool code = false;
        while (reader.MoveNext())
        {
            if (reader.Field != 1 || reader.Wire != 0) continue;
            if (reader.Value != 0) return false;
            code = true;
        }
        return reader.Valid && code;
    }

    private ref struct ProtoFields
    {
        private ReadOnlySpan<byte> _remaining;

        public ProtoFields(ReadOnlySpan<byte> body) { _remaining = body; Valid = true; }
        public bool Valid { get; private set; }
        public int Field { get; private set; }
        public int Wire { get; private set; }
        public ulong Value { get; private set; }
        public ReadOnlySpan<byte> Bytes { get; private set; }

        public bool MoveNext()
        {
            if (!Valid || _remaining.IsEmpty) return false;
            if (!ReadVarint(out ulong tag) || tag >> 3 is 0 or > 0x1fffffff) return Invalid();
            Field = (int)(tag >> 3);
            Wire = (int)(tag & 7);
            Value = 0;
            Bytes = default;
            switch (Wire)
            {
                case 0: return ReadVarint(out ulong value) ? SetValue(value) : Invalid();
                case 1: return ReadBytes(8);
                case 2: return ReadVarint(out ulong length) && length <= int.MaxValue
                    ? ReadBytes((int)length) : Invalid();
                case 5: return ReadBytes(4);
                default: return Invalid();
            }
        }

        private bool SetValue(ulong value) { Value = value; return true; }
        private bool Invalid() { Valid = false; return false; }

        private bool ReadBytes(int length)
        {
            if (length > _remaining.Length) return Invalid();
            Bytes = _remaining[..length];
            _remaining = _remaining[length..];
            return true;
        }

        private bool ReadVarint(out ulong value)
        {
            value = 0;
            for (int shift = 0; shift <= 63 && !_remaining.IsEmpty; shift += 7)
            {
                byte b = _remaining[0];
                _remaining = _remaining[1..];
                if (shift == 63 && b > 1) return false;
                value |= (ulong)(b & 0x7f) << shift;
                if (b < 0x80) return true;
            }
            return false;
        }
    }
}
