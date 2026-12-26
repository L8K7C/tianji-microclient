using System.Buffers.Binary;
using System.Globalization;
using System.Text.Json;
using Tianji.Core.Combat;

namespace Tianji.Core.Replay;

// Read-only archival input shared by the timeline, managed reference and native diagnostic.
internal static class ReplayArchive
{
    internal sealed record Frame(int Ordinal, uint Cmd, bool Sent, byte[] Body, long? Timestamp, uint Uin, bool WallClock);
    private static IEnumerable<JsonElement> Records(string file, bool strict)
    {
        using var stream = File.OpenRead(file);
        var header = new byte[8];
        if (stream.Length >= 8)
        {
            stream.ReadExactly(header);
            if (header.AsSpan().SequenceEqual("TJR1\r\n\u001a\n"u8))
            {
                foreach (var row in ReadBinary(stream)) yield return row;
                yield break;
            }
        }
        stream.Position = 0;
        using var reader = new StreamReader(stream);
        while (reader.Peek() >= 0 && char.IsWhiteSpace((char)reader.Peek())) reader.Read();
        if (reader.Peek() == '[')
        {
            using var array = JsonDocument.Parse(reader.ReadToEnd());
            foreach (var item in array.RootElement.EnumerateArray()) yield return item;
        }
        else
            while (reader.ReadLine() is { } line)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                JsonDocument doc;
                try { doc = JsonDocument.Parse(line); }
                catch (JsonException) when (!strict) { continue; }
                using (doc) { yield return doc.RootElement; }
            }
    }

    private static IEnumerable<JsonElement> ReadBinary(Stream stream)
    {
        if (stream.Length > 64 * 1024 * 1024) throw new InvalidDataException("录制超过 64 MiB。");
        using var reader = new BinaryReader(stream);
        while (stream.Position < stream.Length)
        {
            int meta = reader.ReadInt32(), payload = reader.ReadInt32(), casing = reader.ReadByte();
            if (meta is <0 or >8*1024*1024 || payload is <0 or >8*1024*1024 ||
                casing>2 || casing==0 && payload!=0 || stream.Length-stream.Position<(long)meta+payload)
                throw new InvalidDataException("录制记录的边界无效。");
            var row = System.Text.Json.Nodes.JsonNode.Parse(reader.ReadBytes(meta))?.AsObject()
                ?? throw new InvalidDataException("录制记录缺少元数据。");
            if (casing!=0)
            {
                if (row.ContainsKey("hex")) throw new InvalidDataException("录制记录包含重复正文。");
                string hex = Convert.ToHexString(reader.ReadBytes(payload));
                row["hex"] = casing==1 ? hex : hex.ToLowerInvariant();
            }
            yield return JsonSerializer.SerializeToElement(row);
        }
    }

    internal static void ConvertRecording(string command,string source,string destination)
    {
        string export = command == "--pack-recording" ? "tjc_recording_pack" : "tjc_recording_unpack";
        var transform = NativeCoreReader.Bind<NativeCoreReader.Transform>(export) ?? throw new NotSupportedException(export);
        if (new FileInfo(source).Length>64*1024*1024) throw new InvalidDataException("录制超过 64 MiB。");
        byte[] bytes = ClientNativeServices.Transform(transform, File.ReadAllBytes(source),
            allowEmpty:command == "--unpack-recording") ?? throw new InvalidDataException("录制转换失败。");
        string temp = destination+"."+Guid.NewGuid().ToString("N")+".tmp";
        try { File.WriteAllBytes(temp,bytes); File.Move(temp,destination); }
        finally { File.Delete(temp); }
    }


    internal static IEnumerable<Frame> Read(string file, bool battleOnly = true, bool strict = true)
    {
        int ordinal = 0;
        long day = 0;
        int? lastTimeOfDay = null;
        foreach (var row in Records(file, strict))
        {
            ordinal++;
            Frame frame;
            try
            {
                if (!row.TryGetProperty("cmd", out var command)) continue;
                uint cmd = Convert.ToUInt32(command.GetString(), 16);
                if (battleOnly && !BattleReplay.IsBattleFrame(cmd)) continue;
                if (!row.TryGetProperty("dir", out _) && !BattleReplay.IsBattleFrame(cmd)) continue;
                uint uin = row.TryGetProperty("uin", out var account) ? account.GetUInt32() : 0;
                byte[] body = Convert.FromHexString(row.GetProperty("hex").GetString()!);
                if (body.Length >= 20 && BinaryPrimitives.ReadUInt16BigEndian(body) == 0x9527
                    && BinaryPrimitives.ReadUInt32BigEndian(body.AsSpan(4)) == cmd
                    && BinaryPrimitives.ReadUInt16BigEndian(body.AsSpan(18)) + 20 == body.Length)
                {
                    if (uin == 0) uin = BinaryPrimitives.ReadUInt32BigEndian(body.AsSpan(8));
                    body = body[20..];
                }
                bool sent = row.TryGetProperty("dir", out var dir) ? dir.GetString() switch
                {
                    "s" => true, "r" => false, _ => throw new InvalidDataException("未知帧方向")
                } : Direction(cmd, body);
                long? ts = null;
                if (row.TryGetProperty("ts", out var time))
                {
                    if (time.ValueKind == JsonValueKind.Number) ts = time.GetInt64();
                    else if (time.ValueKind == JsonValueKind.String && TimeOnly.TryParseExact(time.GetString(),
                        "HH:mm:ss.fff", CultureInfo.InvariantCulture, DateTimeStyles.None, out var local))
                    {
                        int milliseconds = (int)local.ToTimeSpan().TotalMilliseconds;
                        if (lastTimeOfDay - milliseconds > 43_200_000) day += 86_400_000;
                        lastTimeOfDay = milliseconds;
                        ts = day + milliseconds;
                    }
                    else throw new InvalidDataException("记录时钟格式不支持");
                }
                frame = new(ordinal, cmd, sent, body, ts, uin, time.ValueKind == JsonValueKind.String);
            }
            catch (Exception ex) when (ex is ArgumentException or FormatException or JsonException or InvalidOperationException or InvalidDataException or KeyNotFoundException or OverflowException or InvalidCastException)
            {
                if (strict) throw new InvalidDataException($"{file} record={ordinal}", ex);
                continue;
            }
            yield return frame;
        }
    }

    // The undirected stream8 archive has fixed-size requests. Ambiguous shapes need a recorded direction.
    private static bool Direction(uint cmd, byte[] body) => cmd switch
    {
        CombatCodec.TReqStart when body.Length == 9 && body[0] != 0 => true,
        CombatCodec.TResLoad when body.Length == 4 => true,
        CombatCodec.TReqFight when body.Length == 6 && body[0] is >= 1 and <= 4 => true,
        CombatCodec.TReqStart or CombatCodec.TResLoad or CombatCodec.TReqFight when body.Length >= 6 => false,
        CombatCodec.TResFight or CombatCodec.TResCs or CombatCodec.TReqAllMvend => false,
        _ => throw new InvalidDataException("帧方向不明")
    };

}
