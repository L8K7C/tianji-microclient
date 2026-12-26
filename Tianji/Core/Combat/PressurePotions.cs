namespace Tianji.Core.Combat;

public readonly record struct PressurePotion(uint ItemId, int Hp, string Name, bool FullHp = false);

public static class PressurePotions
{
    private static readonly PressurePotion Small = new(0x01010002, 30, "小瓶HP药剂");
    private static readonly PressurePotion Large = new(0x01010003, 60, "大瓶HP药剂");
    private static readonly PressurePotion Special = new(0x01010004, 100, "特制HP药剂");

    public const int MaxGuardianHp = 50;
    // 官方11_guardianPet_conf.xml B6041 propertyDes.energy；不能按等级线性推算。
    private static readonly int[] GuardianEnergy =
    [
        0, 1, 2, 3, 4, 7, 8, 9, 10, 11, 13, 14, 15, 16, 17, 20, 21, 22, 23, 24,
        27, 28, 29, 30, 31, 32, 33, 34, 35, 36, 37, 38, 39, 40, 41, 42, 43, 44, 45, 46, 50,
    ];

    /// <summary>仅新鲜本人资料中的已知守护ID/等级可换算；未知不回退到50。</summary>
    public static int? GuardianHpFor(uint id, uint level) => id == 0 && level == 0 ? 0
        : id is 1000001 or 1000002 or 1000003 && level is >= 1 and <= 40
            ? GuardianEnergy[(int)level] : null;
    // 官方01_ItemConfig.xml / protocol/combat/data/items.json。零价的活动药只使用库存，不视为免费商品。
    private static readonly PressurePotion[] AllHp =
    [
        Small, Large, Special,
        new(0x01010005, 150, "特效HP药剂"), new(0x01010006, 200, "超强HP药剂"),
        new(0x01010007, 300, "超级HP药剂"), new(0x01010016, 400, "高级HP药剂"),
        new(0x01010017, 500, "大师HP药剂"),
        new(0x01010009, 30, "小瓶巫医HP药剂"), new(0x0101000A, 60, "中瓶巫医HP药剂"),
        new(0x0101000B, 100, "大瓶巫医HP药剂"), new(0x01010008, 200, "粉色棒棒糖"),
        new(0x0101000D, 0, "黄金HP药剂", true), new(0x01010015, 0, "炫彩HP药剂", true),
    ];
    public static IReadOnlyList<PressurePotion> HpMedicines { get; } = Array.AsReadOnly(AllHp);

    public static int? CoinPrice(uint item) => item switch
    {
        0x01010002 => 10, 0x01010003 or 0x0101000A => 100,
        0x01010004 or 0x0101000B => 200, 0x01010005 => 300,
        0x01010006 => 400, 0x01010007 => 500, 0x01010009 => 60, 0x01010016 => 1000,
        _ => null,
    };

    /// <summary>普通模式输入为战内HP；0单独表示保持阵亡，正目标必须有正裸血。</summary>
    public static int? BagTargetForBattle(int target, int guardianHp) => guardianHp is < 0 or > MaxGuardianHp ? null
        : target == 0 ? 0 : target > guardianHp && target <= ushort.MaxValue + guardianHp ? target - guardianHp : null;

    public static bool CanPrepareBattleTarget(int target, int guardianHp, int? maxHp, int? currentHp = null)
    {
        if (BagTargetForBattle(target, guardianHp) is not { } bag) return false;
        if (bag == 0) return true;
        return maxHp is > 0 and <= ushort.MaxValue && bag <= maxHp.Value
            && (bag == maxHp.Value || ForTarget(bag) is not null ||
                currentHp is >= 0 && currentHp <= bag && ForTarget(bag - currentHp.Value) is not null);
    }

    private static bool Known(PressurePotion potion) => AllHp.Any(p =>
        p.ItemId == potion.ItemId && p.Hp == potion.Hp && p.FullHp == potion.FullHp);

    public static int AfterPotion(int hp, int maxHp, PressurePotion potion)
    {
        if (!Known(potion) || maxHp is <= 0 or > ushort.MaxValue || hp < 0 || hp > maxHp)
            throw new ArgumentException("无法确认HP药剂或用药前血量");
        return potion.FullHp ? maxHp : Math.Min(maxHp, hp + potion.Hp);
    }

    private sealed record DosePath(PressurePotion Potion, int Count, DosePath? Previous);

    /// <summary>从裸0规划精确目标，供原固定准备路线调用。</summary>
    public static PressurePotion[]? ForBagTarget(int hp, int maxHp, IReadOnlyDictionary<uint, int> stock,
        bool allowPurchase = true) => ForBagTargetFrom(0, hp, maxHp, stock, allowPurchase);

    /// <summary>从实际背包HP补至精确目标；有限库存不复用，按洛克贝缺额最少、瓶数最少排序。</summary>
    public static PressurePotion[]? ForBagTargetFrom(int currentHp, int hp, int maxHp,
        IReadOnlyDictionary<uint, int> stock, bool allowPurchase = true)
    {
        if (currentHp < 0 || currentHp > hp || hp > maxHp || maxHp is <= 0 or > ushort.MaxValue) return null;
        foreach (var p in AllHp)
            if (stock.TryGetValue(p.ItemId, out int n) && (n < 0 || n > ushort.MaxValue))
                throw new ArgumentException("HP药剂库存不完整", nameof(stock));
        var cost = Enumerable.Repeat(long.MaxValue, hp + 1).ToArray();
        var bottles = Enumerable.Repeat(int.MaxValue, hp + 1).ToArray();
        var path = new DosePath?[hp + 1];
        cost[currentHp] = bottles[currentHp] = 0;
        void Relax(int from, PressurePotion p, int count, int price)
        {
            if (cost[from] == long.MaxValue || from == hp) return;
            int next = p.FullHp ? maxHp : Math.Min(maxHp, from + p.Hp * count);
            if (next > hp || next <= from) return;
            long candidate = cost[from] + (long)price * count;
            int uses = bottles[from] + count;
            if (candidate > cost[next] || candidate == cost[next] && uses >= bottles[next]) return;
            cost[next] = candidate; bottles[next] = uses;
            path[next] = new DosePath(p, count, path[from]);
        }
        foreach (var p in AllHp)
        {
            if (p.FullHp && hp != maxHp) continue;
            int available = stock.TryGetValue(p.ItemId, out int count) ? count : 0;
            int limit = p.FullHp ? 1 : (hp - currentHp + p.Hp - 1) / p.Hp;
            int left = Math.Min(available, limit);
            // 二进制拆分有限库存；倒序更新保证同一瓶不被本轮再次采用。
            for (int size = 1; left > 0; size *= 2)
            {
                int take = Math.Min(size, left); left -= take;
                for (int from = hp - 1; from >= currentHp; from--) Relax(from, p, take, 0);
            }
        }
        if (allowPurchase)
            foreach (var p in AllHp)
                if (CoinPrice(p.ItemId) is int price)
                    for (int from = currentHp; from < hp; from++) Relax(from, p, 1, price);
        if (cost[hp] == long.MaxValue) return null;
        var result = new List<PressurePotion>();
        for (var at = path[hp]; at is not null; at = at.Previous)
            result.AddRange(Enumerable.Repeat(at.Potion, at.Count));
        result.Reverse();
        return result.ToArray();
    }

    /// <summary>仅补本次计划的缺额；活动药不能购买，拒绝未知商品、伪造药量和未知库存。</summary>
    public static Dictionary<uint, int> Purchases(PressurePotion[] needed, IReadOnlyDictionary<uint, int> stock)
    {
        if (needed.Length > 6 * (ushort.MaxValue / 30 + 1) || needed.Any(p => !Known(p)))
            throw new ArgumentException("不是本次普通HP药剂方案", nameof(needed));
        var result = new Dictionary<uint, int>();
        foreach (var group in needed.GroupBy(p => p.ItemId))
        {
            int have = stock.TryGetValue(group.Key, out int n) ? n : 0;
            if (have < 0 || have > ushort.MaxValue) throw new ArgumentException("HP药剂库存不完整", nameof(stock));
            if (have >= group.Count()) continue;
            if (CoinPrice(group.Key) is null) throw new InvalidOperationException("活动HP药剂库存已变化，请重新开始配药");
            result[group.Key] = group.Count() - have;
        }
        return result;
    }

    /// <summary>既有固定路线的30/60/100配药，供光雪等调用；普通模式使用ForBagTarget识别全部HP药。</summary>
    public static PressurePotion[]? ForTarget(int hp)
    {
        if (hp is < 0 or > ushort.MaxValue) return null;
        for (int special = hp / Special.Hp; special >= 0; special--)
        {
            int remaining = hp - special * Special.Hp;
            if (remaining % Small.Hp != 0) continue;
            return Enumerable.Repeat(Special, special)
                .Concat(Enumerable.Repeat(Large, remaining / Large.Hp))
                .Concat(Enumerable.Repeat(Small, remaining % Large.Hp / Small.Hp)).ToArray();
        }
        return null;
    }

    public const uint InventoryCommand = 0x030023;

    public static Dictionary<uint, int>? ReadInventory(byte[]? body)
    {
        if (body is null) return null;
        try
        {
            var reader = new CombatReader(body);
            if (CombatCodec.ReadReturnCode(reader).Code != 0) return null;
            int count = reader.U16();
            if (reader.Remaining != count * 6) return null;
            var items = new Dictionary<uint, int>();
            for (int i = 0; i < count; i++)
                if (!items.TryAdd(reader.U32(), reader.U16())) return null;
            return items;
        }
        catch (CombatDecodeException) { return null; }
    }
}
