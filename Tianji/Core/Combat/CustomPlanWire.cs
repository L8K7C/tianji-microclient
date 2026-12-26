using System.Buffers.Binary;

namespace Tianji.Core.Combat;

public static class CustomPlanWire
{
    public const ushort SkyCity = 20;
    public const uint SkyDragonBoss = 117000;

    public static bool IsSkyDragonStart(ReadOnlySpan<byte> body) =>
        TryReadNpcStart(body, out var boss) && boss == SkyDragonBoss;

    public static bool TryReadNpcStart(ReadOnlySpan<byte> body, out uint boss)
    {
        boss = 0;
        if (body.Length != 9 || body[0] != 2 || BinaryPrimitives.ReadUInt32BigEndian(body[5..]) != 0)
            return false;
        boss = BinaryPrimitives.ReadUInt32BigEndian(body[1..]);
        return boss > 0;
    }

    public static PlanOp? ReadBagItem(byte[] body)
    {
        if (body.Length != 12 || body[4] is < 1 or > 6 || body[5] != 1) return null;
        uint species = BinaryPrimitives.ReadUInt32BigEndian(body);
        uint item = BinaryPrimitives.ReadUInt32BigEndian(body.AsSpan(6));
        ushort count = BinaryPrimitives.ReadUInt16BigEndian(body.AsSpan(10));
        return species is > 0 and <= int.MaxValue && PlanOp.IsMedicine(item) && count > 0
            ? new PlanOp(PlanAction.BagItem, body[4], (int)species, item, Count: count) : null;
    }

    public static byte[] EncodeBagItem(PlanOp op)
    {
        byte[] body = CombatCodec.EncodeSpiritUseItem((uint)op.Species, (byte)(op.Slot - 1), op.Value);
        BinaryPrimitives.WriteUInt16BigEndian(body.AsSpan(10), op.Count);
        return body;
    }

    public static bool ConfirmsBagItem(PlanOp op, byte[]? body)
    {
        if (body is null) return false;
        try
        {
            var reader = new CombatReader(body);
            return CombatCodec.ReadReturnCode(reader).Code == 0 && reader.Remaining >= 5 &&
                reader.U32() == op.Species && reader.U8() == op.Slot;
        }
        catch (CombatDecodeException) { return false; }
    }

    public static bool ConfirmsBagSwap(PlanOp op, IReadOnlyList<TeamPet> team) =>
        team.Any(p => p.Slot == op.Value && p.Species == op.Species &&
            (op.CatchTime == 0 || p.CatchTime == op.CatchTime)) &&
        team.Any(p => p.Slot == op.Slot && p.Species == op.Extra &&
            (op.OtherCatchTime == 0 || p.CatchTime == op.OtherCatchTime));

    public static bool ConfirmsBagItemInstance(PlanOp op, byte[] body) =>
        body.Length == 118 && body[11] == 1 &&
        BinaryPrimitives.ReadUInt32BigEndian(body.AsSpan(43)) == op.Species &&
        op.CatchTime != 0 && BinaryPrimitives.ReadUInt32BigEndian(body.AsSpan(54)) == op.CatchTime;
}
