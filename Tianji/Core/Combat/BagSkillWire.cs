using System.Buffers.Binary;

namespace Tianji.Core.Combat;

/// <summary>官方 CSSwitchSkill / SCSwitchSkill；B000E，非战后学习技能的B0005。</summary>
public static class BagSkillWire
{
    public const uint Command = 0x0B000E;

    public static bool MatchesBefore(PlanOp op, TeamPet pet) =>
        op.Action == PlanAction.BagSkill && op.Slot is >= 1 and <= 6 &&
        op.Value is > 0 and <= ushort.MaxValue && op.Extra is > 0 and <= ushort.MaxValue &&
        op.Value != op.Extra && op.CatchTime != 0 && pet.CatchTime == op.CatchTime &&
        pet.Species == op.Species && pet.Slot == op.Slot && op.SkillSlot is >= 1 and <= 4 &&
        op.SkillSlot <= pet.Skills.Count && pet.Skills[op.SkillSlot - 1].Id == op.Extra;

    public static PlanOp? ReadRequest(byte[] body, IReadOnlyList<TeamPet> team)
    {
        if (body.Length != 8) return null;
        uint species = BinaryPrimitives.ReadUInt32BigEndian(body);
        var pet = team.FirstOrDefault(p => p.Slot == body[4] && p.Species == species);
        byte index = body[5];
        if (pet is null || index is < 1 or > 4 || index > pet.Skills.Count) return null;
        var op = new PlanOp(PlanAction.BagSkill, pet.Slot, pet.Species,
            BinaryPrimitives.ReadUInt16BigEndian(body.AsSpan(6)), pet.Skills[index - 1].Id,
            pet.CatchTime, SkillSlot: index);
        return MatchesBefore(op, pet) ? op : null;
    }

    public static byte[] Encode(PlanOp op)
    {
        if (op.Species <= 0 || op.Slot is < 1 or > 6 || op.SkillSlot is < 1 or > 4 ||
            op.Value is 0 or > ushort.MaxValue) throw new ArgumentException("换技能参数有误");
        byte[] body = new byte[8];
        BinaryPrimitives.WriteUInt32BigEndian(body, (uint)op.Species);
        body[4] = (byte)op.Slot;
        body[5] = op.SkillSlot;
        BinaryPrimitives.WriteUInt16BigEndian(body.AsSpan(6), (ushort)op.Value);
        return body;
    }

    public static bool ConfirmsReply(PlanOp op, byte[]? body)
    {
        if (body is null) return false;
        try
        {
            var r = new CombatReader(body);
            return CombatCodec.ReadReturnCode(r).Code == 0 && r.Remaining == 8 &&
                r.U32() == op.Species && r.U8() == op.Slot && r.U8() == op.SkillSlot && r.U16() == op.Value;
        }
        catch (CombatDecodeException) { return false; }
    }

    public static bool MatchesAfter(PlanOp op, IReadOnlyList<TeamPet> team)
    {
        var p = team.FirstOrDefault(p => p.Slot == op.Slot && p.Species == op.Species &&
            op.CatchTime != 0 && p.CatchTime == op.CatchTime);
        return p is not null && op.SkillSlot is >= 1 and <= 4 && op.SkillSlot <= p.Skills.Count &&
            p.Skills[op.SkillSlot - 1].Id == op.Value &&
            (op.ExpectedSkill == 0 || p.Skills.Any(s => s.Id == op.ExpectedSkill && s.Pp == op.ExpectedPp));
    }
}
