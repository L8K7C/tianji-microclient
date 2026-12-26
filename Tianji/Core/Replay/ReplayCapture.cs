using System.Text;
using System.Text.Json;
using Tianji.Core.Combat;

namespace Tianji.Core.Replay;

// 保持录制顺序（同毫秒不重排）。请求、成功回执和实际结算分开保留，不从结算生成请求。
internal static class ReplayCapture
{
    internal static bool IsRecordedEvent(uint cmd) => cmd is 0x0B0001 or 0x0B0002 or 0x0B0004 or 0x0B0007 or 0x0B0008 or 0x0B001F or 0x0B0062;
    internal static bool Choice(bool sent, byte[] body)
    {
        if (sent)
            return body is [1, >= 1 and <= 6, 0, 0, _, _] && (body[4] != 0 || body[5] != 0)
                || body is [2, >= 1 and <= 6, 0, 0, 0, >= 1 and <= 6] && body[1] != body[5];
        try
        {
            var ack = CombatCodec.DecodeFightAck(body);
            return ack is { Code.Code: 0, Trailing: 0, SpiritIndex: >= 1 and <= 6 }
                && (ack.ReqType == 2 || ack is { ReqType: 1, SkillIndex: >= 1 and <= 4 });
        }
        catch (CombatDecodeException) { return false; }
    }

    internal static byte[]? Build(TextReader input, string? source, uint owner, CancellationToken ct)
    {
        if (owner == 0 || source is not ("human" or "auto" or "unknown" or "mixed")) return null;
        using var stream = new MemoryStream();
        using var writer = new StreamWriter(stream, new UTF8Encoding(false), leaveOpen: true);
        writer.WriteLine(JsonSerializer.Serialize(new { t = "meta", captureVersion = 2, source }));
        bool started = false, finished = false;
        int segment = 0;
        string? current = null;
        while (input.ReadLine() is { } line)
        {
            ct.ThrowIfCancellationRequested();
            using var doc = JsonDocument.Parse(line);
            var row = doc.RootElement;
            string? declared = row.GetProperty("source").GetString();
            if (declared is not ("human" or "auto" or "unknown")) return null;
            if (current != declared) { current = declared; segment++; }
            if (segment != row.GetProperty("segment").GetInt32()) return null;
            string? dir = row.GetProperty("dir").GetString();
            if (dir is not ("s" or "r")) return null;
            uint cmd = Convert.ToUInt32(row.GetProperty("cmd").GetString(), 16);
            if (cmd != 0x0B0003 && (dir != "r" || !IsRecordedEvent(cmd))) continue;
            if (finished && cmd != ReplayPlan.CmdStart) continue;
            uint uin = row.GetProperty("uin").GetUInt32();
            if (uin != 0 && uin != owner) return null;
            byte[] body = Convert.FromHexString(row.GetProperty("hex").GetString()!);
            if (cmd == ReplayPlan.CmdStart)
            {
                if (started) return null;
                var start = CombatCodec.DecodeStartResponse(body);
                if (start.Code.Code != 0 || start.MyInfo.Id != owner || !ReplayLibrary.ShareableOpening(owner, start.MyInfo.Id,
                    start.CombatType, start.RivalInfo.Id)) return null;
                started = true;
            }
            if (!started || cmd == 0x0B0003 && (uin != owner || !Choice(dir == "s", body))) continue;
            writer.WriteLine(JsonSerializer.Serialize(new
            {
                ts = row.GetProperty("ts").GetInt32(), dir, cmd = $"0x{cmd:X6}", uin,
                serial = row.GetProperty("serial").GetUInt32(), hex = Convert.ToHexString(body),
                source = declared, segment,
                voluntary = dir == "s" && row.TryGetProperty("voluntary", out var flag) &&
                    flag.ValueKind is JsonValueKind.True or JsonValueKind.False ? (bool?)flag.GetBoolean() : null
            }));
            if (cmd == ReplayPlan.CmdRound && CombatCodec.DecodeFightResult(body).CombatResInfo is { Finished: not 0 })
                finished = true;
        }
        if (!finished || source != (segment > 1 ? "mixed" : current)) return null;
        writer.Flush();
        return stream.ToArray();
    }
}
