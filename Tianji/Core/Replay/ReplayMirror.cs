using System.Buffers.Binary;
using Tianji.Core.Combat;

namespace Tianji.Core.Replay;

/// <summary>Switches the local viewpoint in a playback plan. The recording remains untouched.</summary>
internal static class ReplayMirror
{
    public static ReplayPlan Apply(ReplayPlan plan, int start)
    {
        var steps = plan.Steps.Take(start + 1).ToList();
        steps[start] = steps[start] with { Body = SwapStart(steps[start].Body) };
        for (int i = start + 1; i < plan.Steps.Count; i++)
        {
            var step = plan.Steps[i];
            if (step.Cmd == ReplayPlan.CmdStart) break;
            if (step.Cmd is 0x0B001F or 0x0B0062) continue; // Only the recorder's bag has these updates.
            steps.Add(step.Cmd == ReplayPlan.CmdRound ? step with { Body = SwapRound(step.Body) } : step);
        }
        return new ReplayPlan(steps);
    }

    private static byte[] SwapStart(byte[] body)
    {
        var reader = new CombatReader(body);
        if (CombatCodec.ReadReturnCode(reader).Code != 0)
            throw new CombatDecodeException("开战帧无效");
        reader.U8();
        reader.U8();
        int ownStart = reader.Position;
        var ownInfo = CombatCodec.ReadObjCombatInfo(reader);
        int rivalStart = reader.Position;
        var rivalInfo = CombatCodec.ReadObjCombatInfo(reader);
        int extras = reader.Position;
        if (ownInfo.Type is not (3 or 9 or 17 or 21) || rivalInfo.Type is not (3 or 9 or 17 or 21) ||
            ownInfo.Id == 0 || rivalInfo.Id == 0 || reader.Remaining < 168)
            throw new CombatDecodeException("该录制缺少可交换的双方资料");

        uint original = ownInfo.Id;
        uint rival = rivalInfo.Id ^ original;
        if (rival == 0) throw new CombatDecodeException("对手资料无效");

        var output = (byte[])body.Clone();
        int rivalLength = extras - rivalStart;
        int newRivalStart = ownStart + rivalLength;
        body.AsSpan(rivalStart, rivalLength).CopyTo(output.AsSpan(ownStart));
        body.AsSpan(ownStart, rivalStart - ownStart).CopyTo(output.AsSpan(newRivalStart));
        // ReqCombatStartP: the first ID is plain. The second is XORed with the first.
        BinaryPrimitives.WriteUInt32BigEndian(output.AsSpan(ownStart + 1), rival);
        BinaryPrimitives.WriteUInt32BigEndian(output.AsSpan(newRivalStart + 1), original ^ rival);
        int newMode = ownStart + 7 + BinaryPrimitives.ReadUInt16BigEndian(output.AsSpan(ownStart + 5));
        output[newMode] = (byte)((rivalInfo.ModeData & 7) | (ownInfo.ModeData & 0xf8));

        // Talent, skin and four equipment tables each contain adjacent blocks for both teams.
        SwapPair(output, extras, 24);
        for (int offset = extras + 48; offset < extras + 168; offset += 24)
            SwapPair(output, offset, 12);
        return output;
    }

    private static byte[] SwapRound(byte[] body)
    {
        var output = (byte[])body.Clone();
        var result = CombatCodec.DecodeFightResult(body, (kind, offset) =>
        {
            if (kind == FightBlockKind.Attack)
            {
                // Actor IDs and attack order stay intact. These packed fields are viewer-relative.
                SwapPair(output, offset + 23, 2);
                SwapPair(output, offset + 27, 1);
                SwapPair(output, offset + 29, 1);
                SwapPair(output, offset + 31, 2);
                SwapPair(output, offset + 35, 2);
            }
            else if (kind == FightBlockKind.Result)
            {
                byte finished = body[offset + 1];
                if (body[offset] == 0 && finished != 0)
                    output[offset + 1] = finished == 2 ? (byte)1 : (byte)2;
                else output[offset] = 0xff;
            }
        });
        if (result.CombatResInfo is null)
            throw new CombatDecodeException("镜像回放缺少回合结算");
        // FightResultP reads the last two side-relative blocks as UID, base stats and capture ratio.
        SwapPair(output, output.Length - result.Trailing - 32, 16);
        return output;
    }

    private static void SwapPair(byte[] bytes, int offset, int width)
    {
        for (int i = offset; i < offset + width; i++)
            (bytes[i], bytes[i + width]) = (bytes[i + width], bytes[i]);
    }
}
