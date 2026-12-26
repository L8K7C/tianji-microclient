using Tianji.Core.Combat;

namespace Tianji.Core.Pet;

internal readonly record struct EffortFruit(uint ItemId, int Count, int Stat);
internal sealed record EffortPlan(bool Reset, int ResetLoss, int[] FromSurplus, EffortFruit[] Fruits);

/// <summary>官方 SpiritBagPluginLib 的 SaveChangeStriveProcessor 和 SpiritPropertiesDetail。</summary>
internal static class EffortAllocation
{
    public const uint Command = 0x0B0068;
    public const uint ResetFruit = 0x010D0003;
    public const int MaxPerStat = 255;
    public const int MaxTotal = 510;
    private static readonly uint[] FruitByStat = [0x010C0004, 0x010C0003, 0x010C0007, 0x010C0006, 0x010C0008, 0x010C0005];
    private static readonly int[] SpendOrder = [1, 0, 5, 3, 2, 4]; // 防御、攻击、精力、魔抗、魔攻、速度

    public static string? Prepare(TeamPet pet, IReadOnlyList<int> target, out EffortPlan? plan)
    {
        plan = null;
        if (pet.Slot is < 1 or > 6 || pet.CatchTime == 0 || pet.Efforts.Count != 6 || pet.EffortAvailable is not { } available)
            return "请先核实背包宠物和剩余努力值";
        if (target.Count != 6 || target.Any(n => n is < 0 or > MaxPerStat) || target.Sum() > MaxTotal)
            return $"单项最多 {MaxPerStat}，六项合计最多 {MaxTotal}";
        if (target.SequenceEqual(pet.Efforts.Select(n => (int)n))) return "目标与当前努力值相同";

        bool reset = target.Where((value, stat) => value < pet.Efforts[stat]).Any();
        int assigned = pet.Efforts.Sum(n => (int)n);
        int loss = reset && assigned > 50 ? assigned - assigned * 9 / 10 : 0;
        int surplus = available + (reset ? assigned - loss : 0);
        var fromSurplus = new int[6];
        var fruits = new List<EffortFruit>();
        foreach (int stat in SpendOrder)
        {
            int needed = target[stat] - (reset ? 0 : pet.Efforts[stat]);
            fromSurplus[stat] = Math.Min(needed, surplus);
            surplus -= fromSurplus[stat];
            int fruitCount = needed - fromSurplus[stat];
            if (fruitCount > 0) fruits.Add(new EffortFruit(FruitByStat[stat], fruitCount, stat));
        }
        plan = new EffortPlan(reset, loss, fromSurplus, fruits.ToArray());
        return null;
    }

    public static byte[] EncodeFruit(TeamPet pet, uint item, int count)
    {
        var body = CombatCodec.EncodeSpiritUseItem((uint)pet.Species, (byte)(pet.Slot - 1), item);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(body.AsSpan(10), checked((ushort)count));
        return body;
    }

    public static byte[] EncodeIncrement(TeamPet pet, IReadOnlyList<int> increments)
    {
        var body = new byte[7];
        body[0] = (byte)pet.Slot;
        for (int i = 0; i < 6; i++) body[i + 1] = checked((byte)increments[i]);
        return body;
    }

    public static ReturnCode? ReadCode(byte[]? body)
    {
        if (body is null) return null;
        try { return CombatCodec.ReadReturnCode(new CombatReader(body)); }
        catch (CombatDecodeException) { return null; }
    }

    public static (ReturnCode Code, TeamPet? Pet)? DecodeReply(byte[]? body, TeamPet expected)
    {
        if (body is null) return null;
        try
        {
            var reader = new CombatReader(body);
            var code = CombatCodec.ReadReturnCode(reader);
            if (code.Code != 0) return (code, null);
            uint species = reader.U32();
            reader.U8(); // 回包槽位只用于显示；以宠物实例和复查的背包槽位确认归属。
            var pet = TeamSnapshotCodec.ParseEntry(body, reader.Position, expected.Slot, out _);
            return species == expected.Species && pet is not null && pet.Species == expected.Species &&
                pet.CatchTime == expected.CatchTime ? (code, pet) : null;
        }
        catch (CombatDecodeException) { return null; }
    }
}
