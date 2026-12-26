using System.Buffers.Binary;
using Tianji.Core.Combat;
using Tianji.Core.Net;
using Tianji.Huiying;

namespace Tianji.Core.Replay;

/// <summary>仅观察游戏正常读取的本人资料。仓库沿官方的普通列表 + 扩展推送收齐。</summary>
internal sealed class HuiyingObservation
{
    private readonly object _gate = new();
    private uint _account;
    private ArchiveProfile _profile = new();
    private uint _profileSerial;
    private long _profileDeadline;
    private readonly HashSet<uint> _profileSerials = new();
    private bool _readingWarehouse, _discardWarehouse, _warehouseBoundaryUnknown;
    private int _pendingWarehouseResponses, _expectedExtraEnds, _receivedExtraEnds;
    private long _warehouseCycle;
    private ArchivePet[]? _normal;
    private readonly List<ArchivePet> _extra = new();
    private readonly Dictionary<string, ArchiveSnapshot> _snapshots = new();

    internal void Reset(uint account)
    {
        lock (_gate)
        {
            _account = account;
            _profile = new(); _profileSerial = 0; _profileDeadline = 0; _profileSerials.Clear();
            ClearWarehouseCycle();
            _snapshots.Clear();
        }
    }

    internal void Sent(uint account, uint command, byte[] body, uint serial = 0)
    {
        if (command == QueryAssistantWire.CmdRank)
        {
            lock (_gate)
            {
                if (account == 0 || account != _account) return;
                _profileSerial = 0; _profileDeadline = 0;
                // 无账号的回包只认本连接未复用的非零串号；不冒领其他玩家的资料。
                if (serial != 0 && _profileSerials.Add(serial) && QueryAssistantWire.DecodeRankTarget(body) == account)
                { _profileSerial = serial; _profileDeadline = Environment.TickCount64 + 20_000; }
            }
            return;
        }
        if (command != 0x0B0067 || body.Length != 4 || BinaryPrimitives.ReadUInt32BigEndian(body) != 0) return;
        lock (_gate)
        {
            if (account == 0 || account != _account) return;
            if (_readingWarehouse || _discardWarehouse)
            {
                _pendingWarehouseResponses++;
                _expectedExtraEnds++;
                DiscardWarehouseCycle();
                return;
            }
            ClearWarehouseCycle();
            _readingWarehouse = true;
            _pendingWarehouseResponses = 1;
            _expectedExtraEnds = 1;
        }
    }

    // 主动读取不经过游戏的send钩子，必须在注入前登记普通仓库和扩展终包边界。
    internal bool BeginOwnWarehouseRead(uint account, out long cycle)
    {
        lock (_gate)
        {
            cycle = 0;
            if (account == 0 || account != _account || _readingWarehouse || _discardWarehouse || _warehouseBoundaryUnknown)
                return false;
            ClearWarehouseCycle();
            _readingWarehouse = true;
            _pendingWarehouseResponses = _expectedExtraEnds = 1;
            cycle = _warehouseCycle;
            return true;
        }
    }

    internal void AbandonOwnWarehouseRead(uint account, long cycle, ArchiveSnapshot? previous)
    {
        lock (_gate)
        {
            if (cycle == 0 || cycle != _warehouseCycle || account != _account ||
                !ReferenceEquals(_snapshots.GetValueOrDefault("warehouse"), previous)) return;
            if (!_readingWarehouse && !_discardWarehouse) return;
            // 失败/取消不证明零字节已发送。保留计数排空迟到响应，不能清空后马上重试。
            DiscardWarehouseCycle();
            FinishWarehouseDrain();
        }
    }

    internal void Received(uint account, uint command, byte[] body, CombatCatalog? catalog, bool inBattle = false, uint serial = 0)
    {
        lock (_gate)
        {
            if (account == 0 || account != _account) return;
            try
            {
                ObserveProfile(account, command, serial, body);
                if (command == 0x0B061A || command == 0x0B0014 && body.Length > 9 || command == CombatCodec.TSwapSpirits && !inBattle)
                {
                    var team = TeamSnapshotCodec.Parse(body);
                    if (team.Count == 0 && !TeamSnapshotCodec.IsEmptySnapshot(body)) return;
                    var pets = team.Select(pet => new ArchivePet((uint)pet.Species, Name(catalog, (uint)pet.Species), pet.Level,
                        pet.Slot, pet.CatchTime == 0 ? null : pet.CatchTime, pet.BagHp, pet.BagMaxHp,
                        pet.Skills.Select(skill => new ArchiveSkill(skill.Id, catalog?.Skill(skill.Id)?.Name ?? $"#{skill.Id}", skill.Pp)).ToArray())).ToArray();
                    _snapshots["bag"] = Snapshot(account, "bag", pets, "游戏背包快照 0x0B061A");
                }
                else if (command == 0x0B0021)
                {
                    var states = ReadPokedex(body, account);
                    if (states is null) return;
                    var dex = states.Select((state, index) => new ArchiveDexEntry((uint)index + 1,
                        Name(catalog, (uint)index + 1), state)).ToArray();
                    _snapshots["pokedex"] = new(account, "pokedex", DateTimeOffset.UtcNow, true,
                        "官方图鉴返回的编号范围", [], dex.Where(entry => entry.State != 0).Select(entry => entry.Species).ToArray(), Pokedex: dex);
                }
                else if ((_readingWarehouse || _discardWarehouse) && command == 0x0B0067)
                {
                    ReceiveNormalWarehouse(account, body, catalog);
                }
                else if ((_readingWarehouse || _discardWarehouse) && command == 0x0B0512)
                {
                    var packet = ReadExtraWarehouse(body, catalog);
                    if (packet is null) { DiscardWarehouseCycle(); return; }
                    if (packet.Value.Finished) _receivedExtraEnds++;
                    if (_receivedExtraEnds > _expectedExtraEnds)
                    {
                        _warehouseBoundaryUnknown = true;
                        DiscardWarehouseCycle();
                    }
                    if (_discardWarehouse) { FinishWarehouseDrain(); return; }
                    if (_extra.Count + packet.Value.Pets.Length > 10000)
                    {
                        DiscardWarehouseCycle();
                        FinishWarehouseDrain();
                        return;
                    }
                    _extra.AddRange(packet.Value.Pets);
                    FinishWarehouse(account);
                }
            }
            catch (CombatDecodeException)
            {
                if (command is 0x0B0067 or 0x0B0512) DiscardWarehouseCycle();
            }
        }
    }

    private void ObserveProfile(uint account, uint command, uint serial, byte[] body)
    {
        var now = DateTimeOffset.UtcNow;
        PlayerProfile? role = null;
        if (command == PlayerMarkCodec.TRoleList && body.Length >= 10 &&
            BinaryPrimitives.ReadUInt32BigEndian(body) == 0 && BinaryPrimitives.ReadUInt16BigEndian(body.AsSpan(4)) == 0 &&
            body.Length == 10 + 181 * BinaryPrimitives.ReadUInt16BigEndian(body.AsSpan(8)))
            role = PlayerMarkCodec.DecodeRoleList(body).FirstOrDefault(item => item.Uin == account);
        else if (command == PlayerMarkCodec.TRoleEnter && body.Length == 181) role = PlayerMarkCodec.DecodeRoleData(body);
        else if (command == PlayerMarkCodec.TUserDetail) role = PlayerMarkCodec.DecodeUserDetail(body);
        bool changed = false;
        if (role is not null && role.Uin == account && role.Level <= 1000 && role.GuardianPetId <= 100000 && role.GuardianPetLevel <= 1000)
        {
            _profile = _profile with { Identity = new(role.Nickname, role.Level, role.TrainerLevel, role.TrainerExp,
                role.GuardianPetId, role.GuardianPetLevel, now, $"本人资料 0x{command:X6}") };
            if (role.Details is { } details)
                _profile = _profile with { Details = new(details.BirthTime, details.Stamina, details.Wisdom, details.Charm,
                    details.TitleId, details.TitleLevel, now, "本人完整资料 0x030015") };
            changed = true;
        }
        if (command == QueryAssistantWire.CmdLadderProfile && QueryAssistantWire.DecodeLadderProfile(body) is { RankLevel: >= 0 and <= 25 } ladder)
        {
            _profile = _profile with { Ladder = ArchiveLadder.Merge(_profile.Ladder,
                new(ladder.RankLevel, now, "本人天梯资料 0x0B0514")) }; changed = true;
        }
        if (command == QueryAssistantWire.CmdRank && _profileSerial != 0 && serial == _profileSerial)
        {
            bool timely = Environment.TickCount64 <= _profileDeadline;
            _profileSerial = 0; _profileDeadline = 0;
            if (timely && QueryAssistantWire.DecodeRank(account, body) is { } rank)
            {
                if (rank.RankLevel is >= 0 and <= 25)
                    _profile = _profile with { Ladder = ArchiveLadder.Merge(_profile.Ladder,
                        new(rank.RankLevel, now, "本人资料卡 0x0B0631", rank.WinTimes, now)) };
                if (rank.MaxStar is { } best && best.IsValid())
                    _profile = _profile with { ElementBest = new(best.Rank, best.SmallRank, best.Star, now,
                        "本人资料卡 0x0B0631", rank.WinNums, rank.FightTimes) };
                else if (rank.MaxStar is null)
                    // 官方本人资料面板：缺 maxStar 显示“学徒魔法师”及 0 星，胜率仍取 winNums/fightTimes。
                    _profile = _profile with { ElementBest = new(0, 0, 0, now,
                        "本人资料卡 0x0B0631", rank.WinNums, rank.FightTimes, HasRank: false) };
                changed = true;
            }
        }
        if (changed) _snapshots["profile"] = new(account, "profile", now, false, "本人正常读取的资料卡", [], [], Profile: _profile);
    }

    private void ReceiveNormalWarehouse(uint account, byte[] body, CombatCatalog? catalog)
    {
        if (_pendingWarehouseResponses <= 0)
        {
            _warehouseBoundaryUnknown = true;
            DiscardWarehouseCycle();
            return;
        }
        _pendingWarehouseResponses--;
        int? extraCapacity = null;
        try
        {
            var reader = new CombatReader(body);
            if (CombatCodec.ReadReturnCode(reader).Code != 0)
            {
                DiscardWarehouseCycle();
                FinishWarehouseDrain();
                return;
            }
            extraCapacity = reader.U16();
            // 官方界面只在 0512 reponseFlag=1 后初始化，容量字段不能代替终包。
            reader.U16();
            reader.U16();
            int count = reader.U16();
            if (count > 10000 || reader.Remaining != count * 16) throw new CombatDecodeException("仓库列表长度不符");
            var pets = new List<ArchivePet>(count);
            for (int i = 0; i < count; i++)
            {
                uint species = reader.U32(), instance = reader.U32();
                reader.U32();
                int level = reader.U8();
                reader.Skip(3);
                if (species is 0 or > 100000 || level is < 1 or > 100) throw new CombatDecodeException("仓库宠物数据无效");
                pets.Add(new(species, Name(catalog, species), level, Instance: instance));
            }
            if (_discardWarehouse) { FinishWarehouseDrain(); return; }
            if (_receivedExtraEnds > _expectedExtraEnds)
            {
                _warehouseBoundaryUnknown = true;
                DiscardWarehouseCycle();
                return;
            }
            _normal = pets.ToArray();
            FinishWarehouse(account);
        }
        catch (CombatDecodeException)
        {
            // 普通头损坏时不能确认响应边界，保持隔离，等重连重置。
            if (extraCapacity is null) _warehouseBoundaryUnknown = true;
            DiscardWarehouseCycle();
            FinishWarehouseDrain();
        }
    }

    private void ClearWarehouseCycle()
    {
        _warehouseCycle++;
        _readingWarehouse = _discardWarehouse = _warehouseBoundaryUnknown = false;
        _pendingWarehouseResponses = _expectedExtraEnds = _receivedExtraEnds = 0;
        _normal = null;
        _extra.Clear();
    }

    private void DiscardWarehouseCycle()
    {
        _readingWarehouse = false;
        _discardWarehouse = true;
        _normal = null;
        _extra.Clear();
    }

    private void FinishWarehouseDrain()
    {
        if (_discardWarehouse && !_warehouseBoundaryUnknown && _pendingWarehouseResponses == 0 &&
            _receivedExtraEnds == _expectedExtraEnds) ClearWarehouseCycle();
    }

    private void FinishWarehouse(uint account)
    {
        if (!_readingWarehouse || _normal is null || _pendingWarehouseResponses != 0 ||
            _receivedExtraEnds != _expectedExtraEnds) return;
        var seen = new HashSet<(uint Species, uint Instance)>();
        var pets = _normal.Concat(_extra).Where(pet => pet.Instance is not > 0 || seen.Add((pet.Species, pet.Instance.Value))).ToArray();
        _snapshots["warehouse"] = Snapshot(account, "warehouse", pets, "官方普通仓库及扩展仓库列表");
        ClearWarehouseCycle();
    }

    internal ArchiveSnapshot[] Snapshots(uint account)
    {
        lock (_gate) return account == _account ? _snapshots.Values.ToArray() : [];
    }

    internal bool WarehouseIdle(uint account)
    {
        lock (_gate) return account != 0 && account == _account && !_readingWarehouse && !_discardWarehouse && !_warehouseBoundaryUnknown;
    }

    private static ArchiveSnapshot Snapshot(uint account, string kind, ArchivePet[] pets, string source) =>
        new(account, kind, DateTimeOffset.UtcNow, true, source, pets, pets.Select(pet => pet.Species).Distinct().ToArray());

    internal static byte[]? ReadPokedex(byte[] body, uint account)
    {
        try
        {
            var reader = new CombatReader(body);
            if (account == 0 || CombatCodec.ReadReturnCode(reader).Code != 0 || reader.U32() != account) return null;
            int count = reader.U16();
            if (reader.Remaining != (count + 3) / 4) return null;
            var packed = reader.Bytes(reader.Remaining);
            var states = new byte[count];
            for (int i = 0; i < count; i++) states[i] = (byte)((packed[i / 4] >> (6 - 2 * (i % 4))) & 3);
            return states;
        }
        catch (CombatDecodeException) { return null; }
    }

    private static (ArchivePet[] Pets, bool Finished)? ReadExtraWarehouse(byte[] body, CombatCatalog? catalog)
    {
        ReadOnlySpan<byte> data = body;
        var pets = new List<ArchivePet>();
        bool finished = false;
        var fields = new HashSet<ulong>();
        while (!data.IsEmpty)
        {
            if (!MatchContinuation.TakeField(ref data, out var tag, out var value, out var bytes)) return null;
            ulong field = tag >> 3;
            if (field is >= 1 and <= 4 && !fields.Add(field)) return null;
            if (field == 1)
            {
                if ((tag & 7) != 2) return null;
                while (!bytes.IsEmpty)
                {
                    if (!MatchContinuation.TakeField(ref bytes, out var codeTag, out var code, out _)) return null;
                    if (codeTag == 8 && code != 0) return null;
                }
            }
            else if (field == 4)
            {
                if ((tag & 7) != 0 || value > 1) return null;
                finished = value == 1;
            }
            else if (field == 5)
            {
                if ((tag & 7) != 2 || pets.Count >= 10000) return null;
                uint species = 0, instance = 0, packed = 0;
                var petFields = new HashSet<ulong>();
                while (!bytes.IsEmpty)
                {
                    if (!MatchContinuation.TakeField(ref bytes, out var petTag, out var number, out _)) return null;
                    ulong petField = petTag >> 3;
                    if (petField is < 1 or > 4) continue;
                    if ((petTag & 7) != 0 || number > uint.MaxValue || !petFields.Add(petField)) return null;
                    if (petField == 1) species = (uint)number;
                    if (petField == 2) instance = (uint)number;
                    if (petField == 4) packed = (uint)number;
                }
                int level = (int)((packed >> 14) & 255);
                if (species is 0 or > 100000 || level is < 1 or > 100) return null;
                pets.Add(new(species, Name(catalog, species), level, Instance: instance));
            }
        }
        return (pets.ToArray(), finished);
    }

    private static string Name(CombatCatalog? catalog, uint species) => catalog?.Spirit(species)?.Name ?? $"#{species}";
}
