namespace Tianji.Core.Combat;

/// <summary>例程前置检查的结论：Ok 才发帧；否则 Reason 是直接给用户看的一句话。</summary>
public readonly record struct RoutineGate(bool Ok, string Reason)
{
    public static readonly RoutineGate Pass = new(true, "");
    public bool Blocked => !Ok;
    public static RoutineGate Block(string reason) => new(false, reason);
    public override string ToString() => Ok ? "pass" : "block:" + Reason;
}

/// <summary>
/// 一条 WPE 脚本对队伍的硬要求，全部从 0xB0003 帧体反推（不按方案名猜）：
/// <c>type=1</c> 出招 → 那个槽位得有这个技能；<c>type=2</c> 换宠 → 两端槽位都得有宠；
/// <c>type=3</c> 吃药 → 槽位；<c>type=4</c> 逃跑。
/// 字节布局与 <see cref="EnergySuppressPlan"/> / ActStage 一致：
/// 技能 [1,slot,skill 4B]、换宠 [2,from,0,0,0,to]、道具 [3,slot,item 4B]、逃跑 [4,slot,0,0,0,0]。
/// </summary>
public sealed class RoutineNeeds
{
    public string Name { get; init; } = "";
    public List<(int From, int To)> Swaps { get; } = new();
    public List<(int Slot, uint Skill)> Skills { get; } = new();
    public List<(int Slot, uint Item)> Items { get; } = new();
    public List<int> FleeSlots { get; } = new();

    /// <summary>脚本会碰到的槽位（换宠两端 + 出招/吃药位），1-based。</summary>
    public IEnumerable<int> Slots =>
        Swaps.SelectMany(s => new[] { s.From, s.To })
             .Concat(Skills.Select(s => s.Slot))
             .Concat(Items.Select(s => s.Slot))
             .Where(s => s is >= 1 and <= 6)
             .Distinct()
             .OrderBy(s => s);

    public static RoutineNeeds Of(string name, IEnumerable<WpeStep>? frames)
    {
        var needs = new RoutineNeeds { Name = name };
        if (frames is null) return needs;
        foreach (var f in frames)
        {
            if (f.Kind != WpeStepKind.Frame || f.Cmd != 0x0B0003) continue;
            var b = f.Body;
            if (b is null || b.Length < 6) continue;
            switch (b[0])
            {
                case 1: needs.Skills.Add((b[1], Be32(b, 2))); break;
                case 2: needs.Swaps.Add((b[1], b[5])); break;
                case 3: needs.Items.Add((b[1], Be32(b, 2))); break;
                case 4: needs.FleeSlots.Add(b[1]); break;
            }
        }
        return needs;
    }

    private static uint Be32(byte[] b, int o) =>
        (uint)(b[o] << 24 | b[o + 1] << 16 | b[o + 2] << 8 | b[o + 3]);
}

/// <summary>
/// 对战例程（压精力 / 压防控 / WPE 方案）发帧前的队伍检查。
///
/// 为什么要有：2026-10-28 两次真机（16:17、16:39）把客户端打到「结算卡死」——日志是
/// <c>0B0001 → 0B0003/4 → 0B0008</c> 之后再无收发，两次都是 Lv6~10 的队伍。
/// 脚本是按高等级队伍录的死帧序：低等级宠吃一下就倒，接下来的「换宠 → 逃跑」对不上服务端状态机，
/// 服务端直接不理，客户端在结算等不到回包。所以在按钮入口先验：快照在、等级够、脚本要的槽位/技能都在。
///
/// 只用 0xB061A 的队伍快照（进游戏就有）判断，不依赖先打一场；快照没带技能（561 B 版）时
/// 技能类检查自动放行，交给 <see cref="CombatModel"/> 里的真实等级/技能在做战中再验一次。
/// </summary>
public static class RoutineGuard
{
    /// <summary>
    /// 队伍最低等级。实测 Lv6~10 会被服务端拒绝并卡结算；高等级宠吃一下不会立刻倒下，
    /// 脚本里「换宠 → 逃跑」的顺序才对得上服务端状态机。经验值，不是服务端硬规则。
    /// </summary>
    public const int MinLevel = 20;

    /// <summary>首发 = 快照里最小槽位的那只（压精力压的就是首发）。</summary>
    public static TeamPet? Lead(IReadOnlyList<TeamPet>? team) =>
        team is { Count: > 0 } ? team.OrderBy(p => p.Slot).First() : null;

    private static TeamPet? At(IReadOnlyList<TeamPet>? team, int slot) =>
        team?.FirstOrDefault(p => p.Slot == slot);

    /// <summary>快照在 + 首发等级够。所有例程共用。</summary>
    public static RoutineGate CheckTeam(IReadOnlyList<TeamPet>? team)
    {
        if (team is null || team.Count == 0)
            return RoutineGate.Block("还没收到 0xB061A 队伍快照：进一次宠物/背包界面刷新，再点这个按钮");

        var lead = Lead(team)!;
        if (lead.Level is > 100) return RoutineGate.Pass;      // 等级字节解错（布局不对）→ 不拿它拦人
        if (lead.Level is > 0 and < MinLevel)
            return RoutineGate.Block($"首发 Lv{lead.Level} < {MinLevel}：低等级队会被服务端拒绝、客户端卡在结算（实测 Lv6~10）");
        return RoutineGate.Pass;
    }

    /// <summary>按 WPE 方案检查：物种/技能对得上，脚本要换到的槽位都有宠、等级够、PP 不空。</summary>
    public static RoutineGate CheckPreset(IReadOnlyList<TeamPet>? team, RoutinePreset preset, IEnumerable<WpeStep>? frames)
    {
        var gate = CheckTeam(team);
        if (gate.Blocked) return gate;

        var lead = Lead(team)!;
        if (preset.Species != 0 && lead.Species != (int)preset.Species)
            return RoutineGate.Block($"首发不是「{preset.Name}」要的宠物（0x{preset.Species:X}）：先把它换到 1 号位");

        if (preset.Skills.Length > 0 && lead.Skills.Count > 0 &&
            !preset.Skills.Any(s => lead.Skills.Any(k => k.Id == s)))
            return RoutineGate.Block($"首发没有「{preset.Name}」要的技能（0x{string.Join("/0x", preset.Skills.Select(s => s.ToString("X")))}）：脚本按别的技能组录的");

        var needs = RoutineNeeds.Of(preset.Name, frames);
        foreach (var (from, to) in needs.Swaps)
        {
            foreach (var slot in new[] { from, to })
            {
                var pet = At(team, slot);
                if (pet is null)
                    return RoutineGate.Block($"脚本要换到 {slot} 号位，队伍里没有这只（快照只有 {team!.Count} 只）");
                if (pet.Level is > 0 and < MinLevel)
                    return RoutineGate.Block($"{slot} 号位 Lv{pet.Level} < {MinLevel}：低等级队会被服务端拒绝、客户端卡在结算");
            }
        }

        foreach (var (slot, skill) in needs.Skills)
        {
            var pet = At(team, slot);
            if (pet is null)
                return RoutineGate.Block($"脚本要在 {slot} 号位出招，队伍里没有这只");
            if (pet.Skills.Count == 0) continue;                 // 561 B 快照没带技能 → 放行
            var hit = pet.Skills.FirstOrDefault(k => k.Id == skill);
            if (hit.Id == 0)
                return RoutineGate.Block($"{slot} 号位没有技能 0x{skill:X}：脚本按别的技能组录的，服务端会拒绝");
            if (hit.Pp <= 0)
                return RoutineGate.Block($"{slot} 号位技能 0x{skill:X} 的 PP 已空：先回 PP 再压");
        }
        return RoutineGate.Pass;
    }

    /// <summary>压精力的老链路（自己选技能）：首发的技能得在本地技能表里，且至少有一个 &lt;14 速。</summary>
    public static RoutineGate CheckSuppress(IReadOnlyList<TeamPet>? team, CombatCatalog? catalog)
    {
        var gate = CheckTeam(team);
        if (gate.Blocked) return gate;

        var lead = Lead(team)!;
        if (lead.Skills.Count == 0) return RoutineGate.Pass;      // 快照没带技能 → 放过，战斗中再按真实技能验

        var known = lead.Skills.Select(k => catalog?.Skill(k.Id)).Where(s => s is not null).ToList();
        if (catalog is not null && known.Count == 0)
            return RoutineGate.Block("首发的技能都不在本地技能表：先更新战斗数据，否则发不出动作（服务端不理）");
        if (known.Count > 0 && !known.Any(s => s!.Speed < 14))
            return RoutineGate.Block("首发没有 <14 速的技能（天怒神罚 14 速）：野怪抢不到先手，压不动血");
        return RoutineGate.Pass;
    }
}
