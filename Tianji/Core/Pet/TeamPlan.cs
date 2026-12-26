using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Tianji.Core.Combat;

namespace Tianji.Core.Pet;

/// <summary>
/// 阵容方案里的一只宠：物种 id + 捕获时间（= 宠物实例 UID，0xB0013 带宠就靠它）。
/// <paramref name="Equips"/>：「记录装备」勾上存方案时，这只宠物身上穿的装备（null / 空 = 没记录）。
/// </summary>
public readonly record struct TeamPlanPet(int Id, uint CatchTime, IReadOnlyList<PlanEquip>? Equips = null);

/// <summary>方案里记下的一件装备：0x0B0084 的装备编号 serverId + 实例号（两个一起才唯一，见 EquipManager.cs）。</summary>
public readonly record struct PlanEquip(uint ServerId, uint Uid);

/// <summary>
/// <code>{"方案名":[{"catchTime":1690850640,"id":3092}, ...], ...}</code>
/// 天机扩展（2026-11-02「记录装备」）：宠物对象可以多一个 <c>"equips":[{"sid":33554557,"uid":589}, ...]</c>，没有就是没记录。
/// 按账号分文件：%APPDATA%\Tianji\users\&lt;QQ号&gt;\TeamConfig.json。
/// 产品入口只加载天机自己的文件，不自动读取或导入其他微端目录。
/// 纯文件逻辑，单测直接测。
/// </summary>
public sealed class TeamPlanStore
{
    private readonly string _file;
    private readonly List<(string Name, List<TeamPlanPet> Pets)> _plans = new();

    public TeamPlanStore(string file) { _file = file; }

    public string FilePath => _file;

    public static string PathFor(string baseDir, string uin) =>
        Path.Combine(baseDir, "users", uin, "TeamConfig.json");

    public IReadOnlyList<string> Names => _plans.Select(p => p.Name).ToList();

    public IReadOnlyList<TeamPlanPet>? Get(string name) =>
        _plans.FirstOrDefault(p => p.Name == name).Pets;

    /// <summary>默认只读自身文件；仅显式指定 <paramref name="importFrom"/> 时才导入该文件。返回是否发生显式导入。</summary>
    public bool Load(string? importFrom = null)
    {
        _plans.Clear();
        bool imported = false;
        string? src = File.Exists(_file) ? _file
            : importFrom is not null && File.Exists(importFrom) ? importFrom : null;
        if (src is null) return false;
        try { Parse(File.ReadAllText(src, Encoding.UTF8)); }
        catch { _plans.Clear(); return false; }
        if (src != _file && _plans.Count > 0) { imported = true; TrySave(); }
        return imported;
    }

    public void Parse(string json)
    {
        _plans.Clear();
        if (JsonNode.Parse(json) is not JsonObject root) return;
        foreach (var (name, node) in root)
        {
            if (node is not JsonArray arr) continue;
            var pets = new List<TeamPlanPet>();
            foreach (var item in arr)
            {
                if (item is not JsonObject o) continue;
                int id = o["id"]?.GetValue<int>() ?? 0;
                long ct = o["catchTime"]?.GetValue<long>() ?? 0;
                List<PlanEquip>? equips = null;
                if (o["equips"] is JsonArray ea)
                {
                    equips = new List<PlanEquip>();
                    foreach (var e in ea)
                        if (e is JsonObject eo && eo["sid"]?.GetValue<long>() is long sid && eo["uid"]?.GetValue<long>() is long uid
                            && sid > 0 && sid <= uint.MaxValue && uid >= 0 && uid <= uint.MaxValue)
                            equips.Add(new PlanEquip((uint)sid, (uint)uid));
                }
                if (id > 0 && ct > 0 && ct <= uint.MaxValue) pets.Add(new TeamPlanPet(id, (uint)ct, equips));
            }
            if (pets.Count > 0) _plans.Add((name, pets));
        }
    }

    public string ToJson()
    {
        var root = new JsonObject();
        foreach (var (name, pets) in _plans)
        {
            var arr = new JsonArray();
            foreach (var p in pets)
            {
                var o = new JsonObject { ["catchTime"] = p.CatchTime, ["id"] = p.Id };
                if (p.Equips is { Count: > 0 } eq)
                {
                    var ea = new JsonArray();
                    foreach (var e in eq) ea.Add(new JsonObject { ["sid"] = e.ServerId, ["uid"] = e.Uid });
                    o["equips"] = ea;
                }
                arr.Add(o);
            }
            root[name] = arr;
        }
        return root.ToJsonString(new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
    }

    /// <summary>存方案。返回 null = 成功；否则是给玩家看的原因。</summary>
    public string? Save(string name, IReadOnlyList<TeamPlanPet> pets, bool overwrite)
    {
        name = (name ?? "").Trim();
        if (name.Length == 0) return "阵容方案名不允许为空，请输入后再保存。";
        if (pets is null || pets.Count == 0) return "当前背包未携带任何宠物，储存空阵容无意义。";
        int i = _plans.FindIndex(p => p.Name == name);
        if (i >= 0 && !overwrite) return "存在相同名称方案";
        var copy = pets.ToList();
        if (i >= 0) _plans[i] = (name, copy); else _plans.Add((name, copy));
        return TrySave();
    }

    public string? Rename(string from, string to)
    {
        to = (to ?? "").Trim();
        if (to.Length == 0) return "阵容方案名不允许为空，请输入后再保存。";
        int i = _plans.FindIndex(p => p.Name == from);
        if (i < 0) return "没有这个方案";
        if (from == to) return null;
        if (_plans.Any(p => p.Name == to)) return "存在相同名称方案";
        _plans[i] = (to, _plans[i].Pets);
        return TrySave();
    }

    public string? Delete(string name)
    {
        int i = _plans.FindIndex(p => p.Name == name);
        if (i < 0) return "没有这个方案";
        _plans.RemoveAt(i);
        return TrySave();
    }

    private string? TrySave()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
            File.WriteAllText(_file, ToJson(), new UTF8Encoding(false));
            return null;
        }
        catch { return "无文件写入权限，阵容保存失败。"; }
    }
}

/// <summary>
/// 阵容操作使用背包槽位和宠物标识。
/// <list type="bullet">
/// <item>0x0B0014 入库：body = [u8 背包格号，1 起]；帧头 serial = MXFZ。回包同 0xB061A 布局，+8 = 背包剩余只数。
/// 批量入库时等待每次操作完成。</item>
/// <item>0x0B0013 带宠：body = [u32 物种][u32 捕获时间][u8 0]（BE）；serial = MXPB。回包 0xB0513（有时先回一份 0xB0013 全量表）。</item>
/// <item>背包快照用于核对队伍数量。</item>
/// <item>0x0B0651 带宠结束收尾刷新：body 空；serial = MXPB。</item>
/// </list>
/// 战斗中禁止调整阵容。
/// </summary>
public static class TeamWire
{
    public const uint CmdStore = 0x0B0014;
    public const uint CmdCarry = 0x0B0013;
    public const uint CmdCarryAck = 0x0B0513;
    public const uint CmdBag = 0x0B061A;
    public const uint CmdCarryDone = 0x0B0651;
    /// <summary>仓库列表。</summary>
    public const uint CmdWarehouse = 0x0B0067;
    public const uint SerialMxfz = 0x4D58465A;
    public const uint SerialMxpb = 0x4D585042;

    public static byte[] StoreBody(int slot1Based) => new[] { (byte)Math.Clamp(slot1Based, 1, 6) };

    public static byte[] CarryBody(int species, uint catchTime)
    {
        var b = new byte[9];
        BinaryPrimitives.WriteUInt32BigEndian(b, (uint)species);
        BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(4), catchTime);
        return b;
    }

    public static byte[] BagBody() => new byte[4];

    /// <summary>0xB061A / 0xB0014 回包里的背包只数（+8）；解析不了返回 -1。</summary>
    public static int BagCount(byte[]? body) => body is { Length: > 8 } && body[8] <= 6 ? body[8] : -1;
}

/// <summary>阵容执行要用到的连接能力（GameForm 用 BattleWatcher 实现；单测用假的）。</summary>
public interface ITeamLink
{
    bool InBattle { get; }
    bool CanSend { get; }
    bool Send(uint cmd, byte[] body, uint serial);
    /// <summary>等下一帧指定 cmd 的回包（任一）；超时返回 null。</summary>
    Task<byte[]?> WaitAsync(uint[] cmds, int timeoutMs, CancellationToken ct);
}

/// <summary>背包排序、一键入库和确认带宠。</summary>
public sealed class TeamCarryRunner
{
    private readonly ITeamLink _link;
    private readonly Action<string>? _log;
    public int TimeoutMs { get; init; } = 4000;
    public int GapMs { get; init; } = 250;
    /// <summary>每入库成功一只（参数 = 背包还剩几只）；界面播入库动画用。</summary>
    public Action<int>? Stored { get; init; }
    /// <summary>每带出成功一只；界面播进背包动画用。</summary>
    public Action<TeamPlanPet>? Carried { get; init; }

    public TeamCarryRunner(ITeamLink link, Action<string>? log = null) { _link = link; _log = log; }

    public const string InBattleText = "检测到当前处于对局中，不可操作。";

    private string? Guard() =>
        _link.InBattle ? InBattleText : !_link.CanSend ? "还没进场景，暂时不能操作背包。" : null;

    /// <summary>在背包内换位。order 的每一项是目标槽对应的原下标。</summary>
    public async Task<string?> ReorderAsync(IReadOnlyList<TeamPet> displayed, IReadOnlyList<int> order, CancellationToken ct)
    {
        if (Guard() is { } blocked) return blocked;
        int count = displayed.Count;
        if (count is < 2 or > 6 || order.Count != count || order.Distinct().Count() != count ||
            order.Any(index => index < 0 || index >= count)) return "背包已变化，请刷新后重试。";

        var current = displayed.Select(p => (p.Species, p.CatchTime)).ToArray();
        if (current.Any(p => p.CatchTime == 0) || current.Distinct().Count() != count)
            return "暂时无法确认每只宠物，请刷新背包后重试。";
        var target = order.Select(index => current[index]).ToArray();
        if (current.SequenceEqual(target)) return null;

        bool Matches(byte[]? response) => response is not null && TeamSnapshotCodec.Parse(response)
            .Select(p => (p.Species, p.CatchTime)).SequenceEqual(current);

        if (!Matches(await ExchangeAsync(TeamWire.CmdBag, TeamWire.BagBody(), ct)))
            return Guard() ?? "背包状态有变化或未能确认，请刷新后重试。";

        for (int slot = 0; slot < count; slot++)
        {
            if (current[slot] == target[slot]) continue;
            if (Guard() is { } interrupted) return interrupted;
            int from = Array.IndexOf(current, target[slot], slot + 1);
            (current[slot], current[from]) = (current[from], current[slot]);

            // 超时后的交换结果未知，重复发送同一操作可能把宠物换回去。
            var body = CombatCodec.EncodeSwapSpirits((byte)from, (byte)slot);
            var reply = await ExchangeAsync(CombatCodec.TSwapSpirits, body, ct);
            if (!Matches(reply)) return Guard() ?? "出战顺序未能确认，已停止调整。";
        }
        return null;
    }

    /// <summary>只交换所选实例和首发。先确认换位，再运行；即使运行失败也核对并恢复原顺序。</summary>
    public async Task WithTemporaryLeadAsync(TeamPet[] original, TeamPet target, Func<Task> run, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (Guard() is { } blocked) throw new InvalidOperationException(blocked);
        int index = target.Slot - 1;
        var originalIds = original.Select(p => (p.Species, p.CatchTime)).ToArray();
        if (original.Length is < 1 or > 6 || index < 0 || index >= original.Length ||
            !original.Select(p => p.Slot).SequenceEqual(Enumerable.Range(1, original.Length)) ||
            original.Any(p => p.CatchTime == 0) || originalIds.Distinct().Count() != original.Length ||
            (original[index].Species, original[index].CatchTime) != (target.Species, target.CatchTime))
            throw new InvalidOperationException("无法确认所选宠物的背包位置，请刷新队伍。");
        if (index == 0)
        {
            await run();
            return;
        }

        var order = Enumerable.Range(0, original.Length).ToArray();
        (order[0], order[index]) = (order[index], order[0]);
        var arranged = order.Select((from, i) => original[from] with { Slot = i + 1 }).ToArray();
        async Task<(int Species, uint CatchTime)[]> ReadOrderAsync()
        {
            var reply = await ExchangeAsync(TeamWire.CmdBag, TeamWire.BagBody(), CancellationToken.None);
            if (reply is null) throw new InvalidOperationException("未能确认原位，请查看当前背包顺序。");
            return TeamSnapshotCodec.Parse(reply).Select(p => (p.Species, p.CatchTime)).ToArray();
        }
        try
        {
            if (await ReorderAsync(original, order, ct) is { } error) throw new InvalidOperationException(error);
            ct.ThrowIfCancellationRequested();
            if (Guard() is { } interrupted) throw new InvalidOperationException(interrupted);
            await run();
        }
        finally
        {
            // 换位回执丢失时，两种顺序都有可能；只在确认仍是本次临时顺序时换回。
            var actual = await ReadOrderAsync();
            if (!actual.SequenceEqual(originalIds))
            {
                if (!actual.SequenceEqual(arranged.Select(p => (p.Species, p.CatchTime))))
                    throw new InvalidOperationException("背包已被另外调整，请查看当前顺序。");
                if (await ReorderAsync(arranged, order, CancellationToken.None) is { } restoreError &&
                    !(await ReadOrderAsync()).SequenceEqual(originalIds))
                    throw new InvalidOperationException("未能确认恢复原位：" + restoreError);
            }
        }
    }

    private async Task<byte[]?> ExchangeAsync(uint cmd, byte[] body, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var pending = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var wait = _link.WaitAsync(new[] { cmd }, TimeoutMs, pending.Token);
        try
        {
            return Guard() is null && _link.Send(cmd, body, 0) ? await wait : null;
        }
        finally { pending.Cancel(); }
    }

    /// <summary>问一次背包只数（0xB061A）。-1 = 没回。</summary>
    public async Task<int> BagCountAsync(CancellationToken ct)
    {
        var wait = _link.WaitAsync(new[] { TeamWire.CmdBag }, TimeoutMs, ct);
        if (!_link.Send(TeamWire.CmdBag, TeamWire.BagBody(), TeamWire.SerialMxpb)) return -1;
        return TeamWire.BagCount(await wait);
    }

    /// <summary>一键入库：背包里的宠物全部放进仓库。返回 null = 成功，否则原因。</summary>
    public async Task<string?> StoreAllAsync(CancellationToken ct)
    {
        if (Guard() is { } g) return g;
        int left = await BagCountAsync(ct);
        if (left < 0) return "背包数据没回包，请稍后重试。";
        for (int i = 0; i < 6 && left > 0; i++)
        {
            if (Guard() is { } g2) return g2;
            var wait = _link.WaitAsync(new[] { TeamWire.CmdStore }, TimeoutMs, ct);
            if (!_link.Send(TeamWire.CmdStore, TeamWire.StoreBody(1), TeamWire.SerialMxfz)) return "发送失败（连接不可用）。";
            var r = await wait;
            int n = TeamWire.BagCount(r);
            _log?.Invoke($"team store#{i + 1} left={n}");
            if (n < 0) return "入库没回包，已停止。";
            if (n >= left) return "仓库可能已满，入库没有生效。";
            for (int k = n; k < left; k++) Stored?.Invoke(n);
            left = n;
            await Task.Delay(GapMs, ct);
        }
        return left == 0 ? null : "背包没有清空。";
    }

    /// <summary>确认带宠：先清空背包，再按方案顺序逐只从仓库带出。返回 (成功只数, 失败原因或 null)。</summary>
    public async Task<(int Carried, string? Error)> CarryAsync(IReadOnlyList<TeamPlanPet> plan, CancellationToken ct)
    {
        if (plan is null || plan.Count == 0) return (0, "方案里没有宠物。");
        var err = await StoreAllAsync(ct);
        if (err is not null) return (0, err);
        int carried = 0, expect = 0;
        var missing = new List<int>();
        foreach (var p in plan.Take(6))
        {
            if (Guard() is { } g) return (carried, g);
            var ack = _link.WaitAsync(new[] { TeamWire.CmdCarryAck, TeamWire.CmdCarry }, TimeoutMs, ct);
            if (!_link.Send(TeamWire.CmdCarry, TeamWire.CarryBody(p.Id, p.CatchTime), TeamWire.SerialMxpb))
                return (carried, "发送失败（连接不可用）。");
            var a = await ack;
            int n = await BagCountAsync(ct);
            _log?.Invoke($"team carry id={p.Id} ct={p.CatchTime} ack={(a is null ? "none" : a.Length.ToString())} bag={n}");
            if (n > expect) { expect = n; carried++; Carried?.Invoke(p); } else missing.Add(p.Id);
            await Task.Delay(GapMs, ct);
        }
        _link.Send(TeamWire.CmdCarryDone, Array.Empty<byte>(), TeamWire.SerialMxpb);
        return (carried, missing.Count == 0 ? null : $"有 {missing.Count} 只没带上（可能已放生/交易，或不在仓库）：" + string.Join(",", missing));
    }

    /// <summary>
    /// 按宠物种类带宠（洛克征召选完用）：先一键入库，再要一次仓库列表，
    /// 每种挑等级最高的那只带出。带出用记录里的第一个时间（推断为捕捉时间）；背包只数没涨就换第二个时间再试一次。
    /// 返回 (成功只数, 失败原因或 null)。
    /// </summary>
    public async Task<(int Carried, string? Error)> CarrySpeciesAsync(IReadOnlyList<int> species, CancellationToken ct)
    {
        if (species is null || species.Count == 0) return (0, "没有要带的宠物。");
        var err = await StoreAllAsync(ct);
        if (err is not null) return (0, err);
        if (Guard() is { } g0) return (0, g0);

        var wait = _link.WaitAsync(new[] { TeamWire.CmdWarehouse }, TimeoutMs, ct);
        if (!_link.Send(TeamWire.CmdWarehouse, new byte[4], 0)) return (0, "发送失败（连接不可用）。");
        var list = WarehouseList.Parse(await wait);
        if (list is null) return (0, "仓库列表没回包或看不懂，已停止（宠物都在仓库里，可手动带）。");
        _log?.Invoke($"team warehouse count={list.Count}");

        int carried = 0, expect = 0;
        var used = new HashSet<(int, uint)>();
        var missing = new List<int>();
        foreach (var sp in species.Take(6))
        {
            if (Guard() is { } g) return (carried, g);
            var pet = list.Where(w => w.Species == sp && !used.Contains((w.Species, w.Time1)))
                          .OrderByDescending(w => w.Level).FirstOrDefault();
            if (pet is null) { missing.Add(sp); _log?.Invoke($"team carry-species {sp}: 仓库里没有"); continue; }
            used.Add((pet.Species, pet.Time1));
            bool ok = false;
            foreach (var t in pet.Time2 != pet.Time1 ? new[] { pet.Time1, pet.Time2 } : new[] { pet.Time1 })
            {
                var ack = _link.WaitAsync(new[] { TeamWire.CmdCarryAck, TeamWire.CmdCarry }, TimeoutMs, ct);
                if (!_link.Send(TeamWire.CmdCarry, TeamWire.CarryBody(sp, t), TeamWire.SerialMxpb))
                    return (carried, "发送失败（连接不可用）。");
                await ack;
                int n = await BagCountAsync(ct);
                _log?.Invoke($"team carry-species id={sp} lv={pet.Level} t=0x{t:X8} bag={n}");
                if (n > expect) { expect = n; carried++; ok = true; Carried?.Invoke(new TeamPlanPet(sp, t)); break; }
                await Task.Delay(GapMs, ct);
            }
            if (!ok) missing.Add(sp);
            await Task.Delay(GapMs, ct);
        }
        _link.Send(TeamWire.CmdCarryDone, Array.Empty<byte>(), TeamWire.SerialMxpb);
        return (carried, missing.Count == 0 ? null : $"有 {missing.Count} 只没带上（仓库里没有这种宠物，或带出失败）：" + string.Join(",", missing));
    }

    /// <summary>从背包快照生成方案（储存方案用）。捕获时间缺失的宠物不收，返回缺的只数。</summary>
    public static (List<TeamPlanPet> Pets, int MissingCatch) FromBag(IEnumerable<TeamPet> bag)
    {
        var list = new List<TeamPlanPet>();
        int miss = 0;
        foreach (var t in bag.OrderBy(t => t.Slot))
        {
            if (t.CatchTime == 0) { miss++; continue; }
            list.Add(new TeamPlanPet(t.Species, t.CatchTime));
        }
        return (list, miss);
    }
}


/// <summary>仓库里的一只：种类、两个时间（第一个推断为捕捉时间，第二个像入库时间）、等级。</summary>
public sealed record WarehousePet(int Species, uint Time1, uint Time2, int Level);

/// <summary>
/// 0x0B0067 仓库列表：
///   包头 14 字节：[0..5] 0、[6..7] u16 只数（323）、[8..9] u16 上限（2000）、[10..13] 其它；
///   之后每只 16 字节：u32 种类 + u32 时间1 + u32 时间2 + u8 等级 + 3 字节标志。
/// 同时下发的 0x0B0512 是 protobuf 版本（字段 1 种类 / 2 时间 / 3 时间 / 4 标志），这里不用。
/// 格式对不上（只数不合理、长度不够、种类越界）就返回 null，调用方停下来，不乱带。
/// </summary>
public static class WarehouseList
{
    public const int HeadLen = 14, RecLen = 16;

    public static List<WarehousePet>? Parse(byte[]? body)
    {
        if (body is null || body.Length < HeadLen) return null;
        int count = BinaryPrimitives.ReadUInt16BigEndian(body.AsSpan(6));
        if (count > 5000 || HeadLen + count * RecLen > body.Length) return null;
        var list = new List<WarehousePet>(count);
        for (int i = 0; i < count; i++)
        {
            var r = body.AsSpan(HeadLen + i * RecLen, RecLen);
            uint sp = BinaryPrimitives.ReadUInt32BigEndian(r);
            if (sp == 0 || sp > 100000) return null;
            list.Add(new WarehousePet((int)sp, BinaryPrimitives.ReadUInt32BigEndian(r[4..]),
                BinaryPrimitives.ReadUInt32BigEndian(r[8..]), r[12]));
        }
        return list;
    }
}
