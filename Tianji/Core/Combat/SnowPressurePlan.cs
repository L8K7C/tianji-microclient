namespace Tianji.Core.Combat;

/// <summary>只描述固定扣血路线；不是战斗执行权，也不代表服务器已接受任何一步。</summary>
public sealed record SnowPressureRoute(ushort Skill, int InitialBagHp, int DrainPerCast, int Casts, string Name);
public sealed record SnowPressureHelper(TeamPet Pet, SnowPressureRoute Route);

/// <summary>
/// 光之雪莉裸40 / 守护+50后90的纯规划。宿主须先确认原背包勾选的实例，并在每次药品、
/// 结算及退战后读取服务端新值；这些比较函数本身不能证明来源账号、回包新鲜度或执行权。
/// 不读文件、不发包、不购买、不学习技能，也不以种族学习表代替实际已配技能。
/// </summary>
public static class SnowPressurePlan
{
    public const int TargetSpecies = 2368;
    public const ushort Blessing = 1750; // 官方名称：圣光祝福。用户保存的方案也记录1750。
    public const ushort Shadow = 1650, Emperor = 1270, Siphon = 3093;
    public const int GuardianHp = 50, TargetBagHp = 40, TargetBattleHp = TargetBagHp + GuardianHp;
    // 用户记录为放1750后等待NPC结算到0；圣光祝福自身不是固定自爆技能，非0必须停。
    public const uint PrepBoss = 800501, DrainBoss = CustomPlanWire.SkyDragonBoss;

    // 数值来源：protocol/lkb_skills.json 的官方论坛测试式。仅首次残焰路线已有用户方案；
    // 另外两条须严格逐次验收，不能把文案或预计数值冒充本次NPC场结算成功。
    private static readonly SnowPressureRoute ShadowRoute = new(Shadow, 190, 150, 1, "残焰幻影");
    private static readonly SnowPressureRoute EmperorRoute = new(Emperor, 240, 100, 2, "唯我独尊");
    private static readonly SnowPressureRoute SiphonRoute = new(Siphon, 100, 60, 1, "灵魂虹吸");
    public static IReadOnlyList<SnowPressureRoute> Routes { get; } =
        Array.AsReadOnly(new[] { ShadowRoute, EmperorRoute, SiphonRoute });
    public static IReadOnlyList<int> CandidateSpecies { get; } =
        Array.AsReadOnly(new[] { 2330, 2604, 2370, 1906, 3001, 2841, 3349 });

    public static bool IsTarget(TeamPet pet) =>
        pet.Species == TargetSpecies && pet.CatchTime != 0 && pet.Slot is >= 1 and <= 6 && pet.Level is >= 1 and <= 100;

    /// <summary>只返回确证学习范围对应的技能ID；用于提示手动配技能，不代表实例已携带。</summary>
    public static ushort ExpectedSkill(int species) => species switch
    {
        2330 or 2604 or 2370 or 2841 or 3349 => Shadow,
        1906 => Emperor,
        3001 => Siphon,
        _ => 0,
    };

    /// <summary>
    /// requirePp=false只允许已配该技能的实例进入补PP流程。尚未确认存活的辅助仍须由宿主复活、回读，
    /// 不得根据此结果直接开战；候选从仓库借出后也必须重新读取背包实际技能。
    /// </summary>
    public static SnowPressureRoute? RouteFor(TeamPet helper, bool requirePp = true)
    {
        if (helper.CatchTime == 0 || helper.Species <= 0 || helper.Level is < 1 or > 100 || helper.Skills is null) return null;
        var route = RouteBySkill(ExpectedSkill(helper.Species));
        if (route is null || !helper.Skills.Any(s => s.Id == route.Skill && s.Pp >= (requirePp ? route.Casts : 0))) return null;
        return route;
    }

    /// <summary>
    /// 白鄂三种优先，其次海皇、冥焱，最后朱莉/橙阳。只选辅助；target必须由宿主原背包勾选确定。
    /// 重复UID的冲突观察不参与自动选择，避免从两个不同快照中挑一份有利PP。
    /// </summary>
    public static SnowPressureHelper? SelectHelper(IEnumerable<TeamPet> pool, OneHpPetKey target, bool requirePp = true)
    {
        if (target.Species != TargetSpecies || target.CatchTime == 0) return null;
        return pool.Where(p => p.CatchTime != 0 && OneHpPetKey.Of(p) != target)
            .GroupBy(OneHpPetKey.Of).Where(g => g.Count() == 1).Select(g => g.Single())
            .Select(p => (Pet: p, Route: RouteFor(p, requirePp))).Where(x => x.Route is not null)
            .OrderBy(x => Priority(x.Pet.Species)).ThenBy(x => x.Pet.Slot is >= 1 and <= 6 ? x.Pet.Slot : int.MaxValue)
            .ThenBy(x => x.Pet.CatchTime)
            .Select(x => new SnowPressureHelper(x.Pet, x.Route!)).FirstOrDefault();
    }

    /// <summary>
    /// 默认必须已配圣光祝福且PP足够。宿主已经新读回裸0时可传false跳过准备技能，
    /// 非0不能借此绕过技能检查；未知/越界HP、上限不足和未知UID始终不通过。
    /// </summary>
    public static bool ValidateTarget(TeamPet target, SnowPressureRoute route, bool requirePreparationSkill = true) =>
        IsSupported(route) && IsTarget(target) && TryReadBagHp(target, out int hp, out int max) &&
        max >= route.InitialBagHp && ((!requirePreparationSkill && hp == 0) ||
            target.Skills is not null && target.Skills.Any(s => s.Id == Blessing && s.Pp > 0));

    /// <summary>必须先由宿主读回裸0，再逐瓶使用普通30/60/100药；返回值不包含虚构的50或随机回复药。</summary>
    public static PressurePotion[] Potions(SnowPressureRoute route)
    {
        if (!IsSupported(route)) throw new ArgumentException("不是光雪裸40的已支持固定扣血路线", nameof(route));
        // 优先路线保留用户已录制的100+30+30+30；不为少一瓶额外改买60血药。
        if (route.Skill == Shadow)
            return [new(0x01010004, 100, "特制HP药剂"), new(0x01010002, 30, "小瓶HP药剂"),
                new(0x01010002, 30, "小瓶HP药剂"), new(0x01010002, 30, "小瓶HP药剂")];
        return PressurePotions.ForTarget(route.InitialBagHp)!;
    }

    /// <summary>只补本步骤缺少的普通HP药。最多4瓶（录制路线所需），拒绝其他商品及未知库存。</summary>
    public static Dictionary<uint, int> HpPurchases(PressurePotion[] needed, IReadOnlyDictionary<uint, int> stock)
    {
        if (needed.Length is < 1 or > 4 || needed.Any(p => !OrdinaryPotion(p)))
            throw new ArgumentException("仅能补购本方案所需的普通30/60/100血药", nameof(needed));
        var missing = new Dictionary<uint, int>();
        foreach (var group in needed.GroupBy(p => p.ItemId))
        {
            int have = stock.TryGetValue(group.Key, out int count) ? count : 0;
            if (have < 0 || have > ushort.MaxValue) throw new ArgumentException("药品库存不完整", nameof(stock));
            if (have < group.Count()) missing.Add(group.Key, group.Count() - have);
        }
        return missing;
    }

    /// <summary>completedCasts=0用于开局确认真实守护加血；每次主动结算后再核对1..Casts。</summary>
    public static int ExpectedBattleHp(SnowPressureRoute route, int completedCasts)
    {
        if (!IsSupported(route)) throw new ArgumentException("不是光雪裸40的已支持固定扣血路线", nameof(route));
        if (completedCasts < 0 || completedCasts > route.Casts) throw new ArgumentOutOfRangeException(nameof(completedCasts));
        return route.InitialBagHp + GuardianHp - route.DrainPerCast * completedCasts;
    }

    public static bool VerifyBattleHp(SnowPressureRoute route, int completedCasts, int actualHp) =>
        actualHp >= 0 && IsSupported(route) && completedCasts >= 0 && completedCasts <= route.Casts &&
        actualHp == ExpectedBattleHp(route, completedCasts);

    public static bool VerifyZeroBag(TeamPet beforeTarget, TeamPet afterTarget) =>
        SameTarget(beforeTarget, afterTarget) && afterTarget.BagHp == 0;

    /// <summary>只接受同槽同实例、同上限的新回读；到上限时按真实药效夹值，不允许HP漂移被掩盖。</summary>
    public static bool VerifyPotion(TeamPet before, TeamPet after, PressurePotion potion)
    {
        if (!SameTarget(before, after) || before.Slot != after.Slot || !OrdinaryPotion(potion) ||
            !TryReadBagHp(before, out int hp, out int max) || !TryReadBagHp(after, out int actual, out _)) return false;
        return actual == Math.Min(max, hp + potion.Hp);
    }

    /// <summary>最终按目标物种+UID验裸40；不要求技能仍有PP，也不把更换后的槽位当成另一个实例。</summary>
    public static bool VerifyFinalBag(TeamPet beforeTarget, TeamPet afterTarget) =>
        SameTarget(beforeTarget, afterTarget) && afterTarget.BagHp == TargetBagHp;

    /// <summary>普通PP药补所有技能；只有补满恰好返还本次消耗的1点时才可用。</summary>
    public static bool CanRefundBlessing(TeamPet beforeCast, TeamPet afterPressure, Func<ushort, int> ppMax)
    {
        if (!VerifyFinalBag(beforeCast, afterPressure) ||
            beforeCast.Skills.Count != afterPressure.Skills.Count ||
            beforeCast.Skills.Count(s => s.Id == Blessing) != 1) return false;

        for (int slot = 0; slot < beforeCast.Skills.Count; slot++)
        {
            var before = beforeCast.Skills[slot];
            var after = afterPressure.Skills[slot];
            if (before.Id != after.Id) return false;
            if (before.Id == 0) continue;
            int max = ppMax(before.Id);
            if (max <= 0 || before.Pp != max || after.Pp != max - (before.Id == Blessing ? 1 : 0))
                return false;
        }
        return true;
    }

    public static bool VerifyBlessingRefund(TeamPet beforeCast, TeamPet afterPressure) =>
        VerifyFinalBag(beforeCast, afterPressure) && beforeCast.Skills.SequenceEqual(afterPressure.Skills);

    private static bool SameTarget(TeamPet before, TeamPet after) =>
        IsTarget(before) && IsTarget(after) && OneHpPetKey.Of(before) == OneHpPetKey.Of(after) &&
        TryReadBagHp(before, out _, out int max) && max >= TargetBagHp &&
        TryReadBagHp(after, out _, out int afterMax) && afterMax == max;

    private static bool TryReadBagHp(TeamPet pet, out int hp, out int max)
    {
        hp = max = 0;
        if (pet.BagHp is not { } observed || pet.BagMaxHp is not { } cap) return false;
        // 当前协议字段为ushort?；先提升到int再显式验范围，后续若模型改为有符号值也不能放行负血。
        hp = observed; max = cap;
        return hp >= 0 && max > 0 && hp <= max;
    }

    private static bool OrdinaryPotion(PressurePotion potion) => (potion.ItemId, potion.Hp) is
        (0x01010002, 30) or (0x01010003, 60) or (0x01010004, 100);

    private static SnowPressureRoute? RouteBySkill(ushort skill) => skill switch
    {
        Shadow => ShadowRoute, Emperor => EmperorRoute, Siphon => SiphonRoute, _ => null,
    };

    private static bool IsSupported(SnowPressureRoute? route) => route is not null &&
        RouteBySkill(route.Skill) is { } known && route.InitialBagHp == known.InitialBagHp &&
        route.DrainPerCast == known.DrainPerCast && route.Casts == known.Casts;

    private static int Priority(int species) => species switch
    {
        2330 or 2604 or 2370 => 0, 1906 => 1, 3001 => 2, 2841 or 3349 => 3, _ => int.MaxValue,
    };
}
