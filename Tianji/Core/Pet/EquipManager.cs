using System.Buffers.Binary;
using Tianji.Core.Combat;

namespace Tianji.Core.Pet;

/// <summary>
///
/// 0x0B0084 查装备列表：上行空包体（serial MXPB）；回包 protobuf { 1:{…}, 2: 条数, 3: bytes 明细, 4/5/6… }。
///   字段 3 是定长 20 字节一条：u32 装备编号 serverId | u32 实例号 | u8 基础属性 | u8 基础值 | u8 特殊属性 | u8 特殊值
///                              | u32 穿戴宠物种类 | u32 穿戴宠物捕捉时间（没穿 = 0）。
///   实证：dist/_equip84.bin 170 条；第一条 0x0200007D / 589 / 魔攻90 抗暴25 / 穿在 2315 朝曦冰夕 0x644CA3CD 身上，
///   和仓库全卸第一条 0x0B0086 `08FD808010 10CD04 188B12 20CDC7B2A206` 逐字段吻合。
/// 0x0B0085 穿：protobuf { 1: serverId, 2: 实例号, 3: 背包位置（0 起）, 4: 宠物种类, 5: 宠物捕捉时间 }。
/// 0x0B0086 卸：protobuf { 1: serverId, 2: 实例号, 3: 宠物种类, 4: 宠物捕捉时间 }。
/// 回执都是同 cmd 的 `0A0408001200`；但不是每条都回，所以只短等，最后重拉列表核对。
/// serverId 拆法同 EquipText：type = (sid >> 20) &amp; 7（0 武器 / 1 防具 / 2 饰品），id = 低 20 位。
/// </summary>
public sealed record EquipItem(uint ServerId, uint Uid, int BaseAttr, int BaseValue, int SpecialAttr, int SpecialValue,
    int WearerSpecies, uint WearerCatch)
{
    public int Type => EquipText.TypeOf(ServerId);
    public bool Worn => WearerSpecies != 0;
    public bool WornBy(int species, uint catchTime) => WearerSpecies == species && WearerCatch == catchTime;
    public string Name => EquipText.NameOf(ServerId) is { Length: > 0 } n ? n : "装备#" + EquipText.IdOf(ServerId);
}

public static class EquipWire
{
    public const uint CmdList = 0x0B0084, CmdWear = 0x0B0085, CmdTakeOff = 0x0B0086;
    public const int RecLen = 20;

    /// <summary>解 0x0B0084 回包；看不懂返回 null。</summary>
    public static List<EquipItem>? ParseList(byte[]? body)
    {
        if (body is null) return null;
        byte[]? blob = null;
        int i = 0;
        while (i < body.Length)
        {
            if (!ReadVarint(body, ref i, out var key)) return null;
            int no = (int)(key >> 3), wt = (int)(key & 7);
            if (wt == 0) { if (!ReadVarint(body, ref i, out _)) return null; }
            else if (wt == 2)
            {
                if (!ReadVarint(body, ref i, out var len) || len > (ulong)(body.Length - i)) return null;
                if (no == 3 && blob is null) blob = body.AsSpan(i, (int)len).ToArray();
                i += (int)len;
            }
            else return null;
        }
        if (blob is null || blob.Length % RecLen != 0) return null;
        var list = new List<EquipItem>(blob.Length / RecLen);
        for (int k = 0; k < blob.Length; k += RecLen)
        {
            var r = blob.AsSpan(k, RecLen);
            list.Add(new EquipItem(BinaryPrimitives.ReadUInt32BigEndian(r), BinaryPrimitives.ReadUInt32BigEndian(r[4..]),
                r[8], r[9], r[10], r[11],
                (int)BinaryPrimitives.ReadUInt32BigEndian(r[12..]), BinaryPrimitives.ReadUInt32BigEndian(r[16..])));
        }
        return list;
    }

    /// <param name="bagIndex">目标宠物在背包里的位置，0 = 第 1 只。</param>
    public static byte[] WearBody(EquipItem e, int bagIndex, int species, uint catchTime) =>
        Proto((1, e.ServerId), (2, e.Uid), (3, (ulong)Math.Max(0, bagIndex)), (4, (ulong)species), (5, catchTime));

    public static byte[] TakeOffBody(EquipItem e) =>
        Proto((1, e.ServerId), (2, e.Uid), (3, (ulong)e.WearerSpecies), (4, e.WearerCatch));

    internal static PlanOp? ReadPlanRequest(uint cmd, byte[] body, IReadOnlyList<TeamPet> team)
    {
        bool wear = cmd == CmdWear;
        int fields = wear ? 5 : 4;
        var values = new uint[fields];
        int offset = 0;
        for (int i = 0; i < fields; i++)
        {
            if (!ReadVarint(body, ref offset, out ulong tag) || tag != (ulong)((i + 1) << 3) ||
                !ReadVarint(body, ref offset, out ulong value) || value > uint.MaxValue) return null;
            values[i] = (uint)value;
        }
        if (offset != body.Length || values[0] == 0 || values[1] == 0 || values[^1] == 0) return null;
        var pet = team.FirstOrDefault(p => p.Species == values[^2] && p.CatchTime == values[^1]);
        if (pet is null || (wear && values[2] != pet.Slot - 1)) return null;
        return new PlanOp(wear ? PlanAction.Equip : PlanAction.Unequip, pet.Slot, pet.Species, values[0], values[1], pet.CatchTime);
    }

    internal static bool PlanChangeAccepted(byte[] body) =>
        body.AsSpan().SequenceEqual(new byte[] { 0x0A, 0x04, 0x08, 0x00, 0x12, 0x00 });

    private static byte[] Proto(params (int No, ulong V)[] fields)
    {
        var ms = new MemoryStream();
        foreach (var (no, v) in fields)
        {
            Write(ms, (ulong)(no << 3));
            Write(ms, v);
        }
        return ms.ToArray();
    }

    private static void Write(Stream s, ulong v)
    {
        while (v >= 0x80) { s.WriteByte((byte)(v | 0x80)); v >>= 7; }
        s.WriteByte((byte)v);
    }

    private static bool ReadVarint(byte[] b, ref int i, out ulong v)
    {
        v = 0;
        for (int s = 0; s < 64 && i < b.Length; s += 7)
        {
            byte x = b[i++];
            v |= (ulong)(x & 0x7F) << s;
            if ((x & 0x80) == 0) return true;
        }
        return false;
    }
}

/// <summary>「立即穿戴」的选项。</summary>
public sealed record EquipWish(int WeaponBase, int ArmorBase, int SpecialAttr, bool FromStorage, bool FromBagBack, bool FromAll);

/// <summary>装备管理执行流程（走 ITeamLink，和阵容管理同一条连接 / 同样的战斗中拦截）。</summary>
public sealed class EquipRunner
{
    private readonly ITeamLink _link;
    private readonly Action<string>? _log;
    public int ReplyMs { get; init; } = 1500;
    public int GapMs { get; init; } = 150;

    public EquipRunner(ITeamLink link, Action<string>? log = null) { _link = link; _log = log; }

    private string? Guard() =>
        _link.InBattle ? TeamCarryRunner.InBattleText : !_link.CanSend ? "还没进场景，暂时不能操作装备。" : null;

    public async Task<List<EquipItem>?> ListAsync(CancellationToken ct)
    {
        var wait = _link.WaitAsync(new[] { EquipWire.CmdList }, 4000, ct);
        if (!_link.Send(EquipWire.CmdList, Array.Empty<byte>(), TeamWire.SerialMxpb)) return null;
        return EquipWire.ParseList(await wait);
    }

    private async Task SendAndWait(uint cmd, byte[] body, CancellationToken ct)
    {
        var wait = _link.WaitAsync(new[] { cmd }, ReplyMs, ct);
        if (!_link.Send(cmd, body, TeamWire.SerialMxpb)) throw new InvalidOperationException("发送失败（连接不可用）。");
        await wait;   // 不是每条都回：等不到也继续，最后重拉列表核对
        await Task.Delay(GapMs, ct);
    }

    /// <summary>
    /// 卸下符合条件的宠物身上的全部装备。bag = 背包里的宠物（种类, 捕捉时间）；fromBag=true 卸背包的，false 卸仓库的。
    /// 返回提示文字。
    /// </summary>
    public async Task<string> TakeOffAllAsync(IReadOnlyCollection<(int Species, uint Catch)> bag, bool fromBag, CancellationToken ct)
    {
        if (Guard() is { } g) return g;
        var list = await ListAsync(ct);
        if (list is null) return "装备列表没回包或看不懂，已停止。";
        var inBag = bag.ToHashSet();
        var todo = list.Where(e => e.Worn && inBag.Contains((e.WearerSpecies, e.WearerCatch)) == fromBag).ToList();
        if (todo.Count == 0) return fromBag ? "背包宠物身上没有装备。" : "仓库宠物身上没有装备。";
        foreach (var e in todo)
        {
            if (Guard() is { } g2) return g2;
            await SendAndWait(EquipWire.CmdTakeOff, EquipWire.TakeOffBody(e), ct);
            _log?.Invoke($"equip takeoff {e.Name} sid=0x{e.ServerId:X} uid={e.Uid} from={e.WearerSpecies}");
        }
        var after = await ListAsync(ct);
        int left = after?.Count(e => e.Worn && inBag.Contains((e.WearerSpecies, e.WearerCatch)) == fromBag) ?? -1;
        var where = fromBag ? "背包" : "仓库";
        return left switch
        {
            0 => $"已为您卸下{where}各宠物的装备（{todo.Count} 件）~",
            < 0 => $"{where}卸装执行完毕（{todo.Count} 件，复查列表没回包）",
            _ => $"{where}卸装执行完毕，还有 {left} 件没卸下（可再点一次）",
        };
    }

    /// <summary>
    /// 「记录装备」：读一次装备列表，返回每只宠物（种类, 捕捉时间）身上穿的装备。列表没回包返回 null。
    /// </summary>
    public async Task<Dictionary<(int Species, uint Catch), List<PlanEquip>>?> WornByAsync(CancellationToken ct)
    {
        if (Guard() is not null) return null;
        var list = await ListAsync(ct);
        if (list is null) return null;
        return list.Where(e => e.Worn)
            .GroupBy(e => (e.WearerSpecies, e.WearerCatch))
            .ToDictionary(g => g.Key, g => g.Select(e => new PlanEquip(e.ServerId, e.Uid)).ToList());
    }

    /// <summary>
    /// 带宠后一键穿回方案里记下的装备（2026-11-02 用户：导入方案时记住宠物穿什么，下次带出来直接装好）。
    /// 每件：已经穿在这只身上就跳过；目标身上同类（武器 / 防具 / 饰品）的另一件先卸；在别的宠物身上就先从那只卸下来；再穿。
    /// 记下的装备不见了（卖了 / 分解了）就跳过并在结果里说明。返回给玩家看的一句话。
    /// </summary>
    /// <param name="plan">每只：种类、捕捉时间、背包位置（0 起；-1 = 没在背包里，跳过）、要穿的装备。</param>
    public async Task<string> ApplyPlanAsync(IReadOnlyList<(int Species, uint Catch, int BagIndex, IReadOnlyList<PlanEquip> Equips)> plan, CancellationToken ct)
    {
        if (Guard() is { } g) return g;
        var list = await ListAsync(ct);
        if (list is null) return "装备列表没回包或看不懂，没穿装备。";
        int changed = 0, kept = 0, missing = 0, notInBag = 0;
        foreach (var (species, catchTime, bagIndex, equips) in plan)
        {
            if (bagIndex < 0) { notInBag += equips.Count; continue; }
            foreach (var want in equips)
            {
                if (Guard() is { } g2) return g2;
                var item = list.FirstOrDefault(e => e.ServerId == want.ServerId && e.Uid == want.Uid);
                if (item is null) { missing++; continue; }
                if (item.WornBy(species, catchTime)) { kept++; continue; }

                foreach (var cur in list.Where(e => e.Type == item.Type && e.WornBy(species, catchTime)).ToList())
                {
                    await SendAndWait(EquipWire.CmdTakeOff, EquipWire.TakeOffBody(cur), ct);
                    Mark(list, cur, 0, 0);
                }
                if (item.Worn)
                    await SendAndWait(EquipWire.CmdTakeOff, EquipWire.TakeOffBody(item), ct);
                await SendAndWait(EquipWire.CmdWear, EquipWire.WearBody(item, bagIndex, species, catchTime), ct);
                Mark(list, item, species, catchTime);
                _log?.Invoke($"equip plan-wear {item.Name} sid=0x{item.ServerId:X} uid={item.Uid} to={species}#{bagIndex + 1}");
                changed++;
            }
        }

        // 复查：方案里每件是不是都穿在该穿的宠物身上了
        var after = await ListAsync(ct);
        int wrong = after is null ? -1 : plan.Where(p => p.BagIndex >= 0).Sum(p => p.Equips.Count(w =>
            after.FirstOrDefault(x => x.ServerId == w.ServerId && x.Uid == w.Uid) is { } hit && !hit.WornBy(p.Species, p.Catch)));
        var msg = $"装备已按方案穿好（换了 {changed} 件，原本就穿着 {kept} 件）";
        if (missing > 0) msg += $"；有 {missing} 件记录的装备已经不在了";
        if (notInBag > 0) msg += $"；有宠物没带上，它的 {notInBag} 件装备没穿";
        if (wrong > 0) msg += $"；还有 {wrong} 件没穿上（可以再点一次「确认带宠」或用装备管理）";
        if (wrong < 0) msg += "（复查列表没回包）";
        return msg;
    }

    /// <summary>本地列表跟着改（同一次流程里后面的判断要用最新的穿戴关系）。</summary>
    private static void Mark(List<EquipItem> list, EquipItem item, int species, uint catchTime)
    {
        int i = list.IndexOf(item);
        if (i >= 0) list[i] = item with { WearerSpecies = species, WearerCatch = catchTime };
    }

    /// <summary>
    /// 立即穿戴：给目标宠物按「武器基础属性 / 防具基础属性 / 附加属性」每类挑一件最好的穿上。
    /// 打分：附加属性对上的先比特殊值，再比基础值。别的宠物身上的装备只在「允许脱卸」范围内才拿，拿之前先从那只身上卸下。
    /// bag 按背包顺序（第 1 只 = 首发）；「背包后位」= 背包里除首发外、且不是目标的宠物。
    /// </summary>
    public async Task<string> WearBestAsync(int bagIndex, int species, uint catchTime, EquipWish wish,
        IReadOnlyList<(int Species, uint Catch)> bag, CancellationToken ct)
    {
        if (Guard() is { } g) return g;
        var list = await ListAsync(ct);
        if (list is null) return "装备列表没回包或看不懂，已停止。";
        var inBag = bag.ToHashSet();
        var lead = bag.Count > 0 ? bag[0] : default;

        bool Allowed(EquipItem e)
        {
            if (!e.Worn || e.WornBy(species, catchTime)) return true;
            if (wish.FromAll) return true;
            var w = (e.WearerSpecies, e.WearerCatch);
            if (wish.FromStorage && !inBag.Contains(w)) return true;
            if (wish.FromBagBack && inBag.Contains(w) && w != lead) return true;
            return false;
        }

        int done = 0;
        var notes = new List<string>();
        foreach (var (type, baseAttr, label) in new[] { (0, wish.WeaponBase, "武器"), (1, wish.ArmorBase, "防具"), (2, 0, "饰品") })
        {
            if (Guard() is { } g2) return g2;
            var best = list.Where(e => e.Type == type && (baseAttr == 0 || e.BaseAttr == baseAttr) && Allowed(e))
                .OrderByDescending(e => wish.SpecialAttr != 0 && e.SpecialAttr == wish.SpecialAttr ? e.SpecialValue : -1)   // 0 = 不限
                .ThenByDescending(e => e.BaseValue)
                .ThenByDescending(e => e.SpecialValue)
                .FirstOrDefault();
            if (best is null) { notes.Add($"{label}：装备不够，可以换个条件或放宽「允许脱卸」"); continue; }
            if (best.WornBy(species, catchTime)) { notes.Add($"{label}：已穿 {best.Name}"); continue; }

            // 目标身上同类那件先卸（腾位置），再把要穿的那件从别的宠物身上卸下（如果有）
            foreach (var cur in list.Where(e => e.Type == type && e.WornBy(species, catchTime)).ToList())
                await SendAndWait(EquipWire.CmdTakeOff, EquipWire.TakeOffBody(cur), ct);
            if (best.Worn)
                await SendAndWait(EquipWire.CmdTakeOff, EquipWire.TakeOffBody(best), ct);
            await SendAndWait(EquipWire.CmdWear, EquipWire.WearBody(best, bagIndex, species, catchTime), ct);
            _log?.Invoke($"equip wear {best.Name} sid=0x{best.ServerId:X} uid={best.Uid} to={species}#{bagIndex + 1} " +
                         $"base={EquipText.AttrName(best.BaseAttr)}{best.BaseValue} sp={EquipText.AttrName(best.SpecialAttr)}{best.SpecialValue}");
            done++;
            notes.Add($"{label}：{best.Name}（{EquipText.AttrName(best.BaseAttr)}{best.BaseValue}" +
                      (best.SpecialValue > 0 ? $"，{EquipText.AttrName(best.SpecialAttr)}{best.SpecialValue}" : "") + "）");
        }

        var after = await ListAsync(ct);
        int worn = after?.Count(e => e.WornBy(species, catchTime)) ?? -1;
        return $"立即穿戴完成（换了 {done} 件，现在身上 {(worn < 0 ? "?" : worn.ToString())} 件）：" + string.Join("；", notes);
    }
}
