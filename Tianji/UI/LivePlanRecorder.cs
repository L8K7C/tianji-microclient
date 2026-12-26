using System.Buffers.Binary;
using Tianji.Core;
using Tianji.Core.Combat;
using Tianji.Core.Net;
using Tianji.Core.Pet;
using Tianji.Core.Sniff;

namespace Tianji.UI;

/// <summary>把玩家手动操作与服务端回包配对。只观察当前账号，不接管游戏动作。</summary>
internal sealed class LivePlanRecorder : IDisposable
{
    private readonly BattleWatcher _battle;
    private readonly Func<bool> _available;
    private readonly uint _uin;
    private readonly object _gate = new();
    private readonly List<(long Order, PlanStep Step)> _rows = new();
    private sealed record PendingBag(PlanOp Op, long Sent, long Order, uint Serial);
    private readonly Dictionary<uint, Queue<PendingBag>> _bagPending = new();
    private readonly List<PendingBag> _skillAccepted = new();
    private readonly Dictionary<int, int> _battleSpecies = new();
    private TeamPet[] _bag;
    private PlanOp? _action;
    private byte _actionType;
    private byte _actionFrom;
    private bool _actionAccepted;
    private uint _bossPending;
    private long _bossSent;
    private uint _round;
    private long _battleOpened;
    private long _order;
    private bool _recordedBattle;
    private bool _disposed;
    private string? _status;

    public volatile bool RecordBag;
    public bool CanObserveBlood { get; }

    public LivePlanRecorder(BattleWatcher battle, Func<bool> available, bool recordBag)
    {
        _battle = battle;
        _available = available;
        _uin = battle.MyUin;
        _bag = battle.TeamPetsSnapshot();
        RecordBag = recordBag;
        battle.Tap.FrameSent += OnSent;
        battle.FrameIn += OnReply;
        CanObserveBlood = WinInetTap.SetBloodGiftObserver(OnBloodChanged);
    }

    public bool Connected => _available() && _uin != 0 && _battle.MyUin == _uin;

    public (PlanStep[] Rows, string? Status, bool Pending) Drain()
    {
        lock (_gate)
        {
            ExpirePending();
            long firstPending = _bagPending.Values.Where(q => q.Count != 0).Select(q => q.Peek().Order)
                .Concat(_skillAccepted.Select(p => p.Order))
                .DefaultIfEmpty(long.MaxValue).Min();
            var rows = _rows.Where(row => row.Order < firstPending).OrderBy(row => row.Order).Select(row => row.Step).ToArray();
            var status = _status;
            _rows.RemoveAll(row => row.Order < firstPending);
            _status = null;
            return (rows, status, _bossPending != 0 || _recordedBattle || _skillAccepted.Count != 0 || _bagPending.Values.Any(q => q.Count != 0));
        }
    }

    public void Dispose()
    {
        _battle.Tap.FrameSent -= OnSent;
        _battle.FrameIn -= OnReply;
        WinInetTap.SetBloodGiftObserver(null);
        lock (_gate) _disposed = true;
    }

    private void ExpirePending()
    {
        long now = Environment.TickCount64;
        if (_skillAccepted.RemoveAll(p => now - p.Sent > 5_000) > 0)
            _status = "换技能缺少新的背包确认，本次未录入。";
        if (_recordedBattle && now - _battleOpened > 1500 && !_battle.InBattle)
        {
            _recordedBattle = false;
            _action = null;
            _status = "本场离开战斗时没有结算回包，请重录该场。";
        }
        if (_bossPending != 0 && now - _bossSent > 8_000)
        {
            _bossPending = 0;
            _status = "开战回包超时，本次未录入。";
        }
        foreach (var queue in _bagPending.Values)
        {
            if (!queue.TryPeek(out var first) || now - first.Sent <= 5_000) continue;
            queue.Clear();
            _status = "有背包操作未收到回执，本次未录入。";
        }
    }

    private void OnSent(Adf.Frame frame)
    {
        if (frame.Head.Uin != _uin || frame.Head.Serial is 0x4D58465A or 0x4D585042 || !Connected) return;
        lock (_gate)
        {
            if (_disposed) return;
            uint cmd = frame.Head.CmdId;
            byte[] body = frame.Body;
            if (cmd == CombatCodec.TReqStart && !_battle.InBattle)
            {
                if (CustomPlanWire.TryReadNpcStart(body, out _bossPending))
                {
                    _bossSent = Environment.TickCount64;
                    _status = $"等待 BOSS {_bossPending} 开战回包…";
                }
                return;
            }
            if (cmd == CombatCodec.TReqFight && _recordedBattle && _battle.InBattle && body.Length == 6)
            {
                uint value = BinaryPrimitives.ReadUInt32BigEndian(body.AsSpan(2));
                _actionType = body[0];
                _actionFrom = body[1];
                _actionAccepted = false;
                _battleSpecies.TryGetValue(body[1], out int actor);
                _action = body[0] switch
                {
                    1 when actor > 0 && value is > 0 and <= ushort.MaxValue => new(PlanAction.Skill, body[1], actor, value),
                    2 when value is >= 1 and <= 6 && _battleSpecies.TryGetValue((int)value, out int target)
                        => new(PlanAction.Swap, (int)value, target),
                    3 when actor > 0 && PlanOp.IsMedicine(value) => new(PlanAction.Item, body[1], actor, value),
                    4 when value == 0 => new(PlanAction.Escape),
                    _ => null,
                };
                if (_action is null) _status = "这一动作的格式尚未核实，未加入方案。";
                return;
            }
            if (!RecordBag || _battle.InBattle || _battle.MatchRequestAt != 0 || _bossPending != 0 || _recordedBattle) return;

            PlanOp? op = cmd switch
            {
                CombatCodec.TSpiritUseItem => CustomPlanWire.ReadBagItem(body),
                CombatCodec.TSwapSpirits => ReadBagSwap(body),
                BagSkillWire.Command => BagSkillWire.ReadRequest(body, _bag),
                EquipWire.CmdWear or EquipWire.CmdTakeOff => EquipWire.ReadPlanRequest(cmd, body, _bag),
                _ => null,
            };
            if (op is null || !_bag.Any(p => p.Slot == op.Slot && p.Species == op.Species)) return;
            if (!_bagPending.TryGetValue(cmd, out var queue)) _bagPending.Add(cmd, queue = new());
            queue.Enqueue(new(op, Environment.TickCount64, ++_order, frame.Head.Serial));
        }
    }

    private PlanOp? ReadBagSwap(byte[] body)
    {
        if (body.Length != 2 || body[0] == body[1]) return null;
        var from = _bag.FirstOrDefault(p => p.Slot == body[0]);
        var to = _bag.FirstOrDefault(p => p.Slot == body[1]);
        return from is not null && to is not null
            ? new(PlanAction.BagSwap, from.Slot, from.Species, (uint)to.Slot, (uint)to.Species,
                from.CatchTime, OtherCatchTime: to.CatchTime) : null;
    }

    private void OnReply(Adf.Frame frame)
    {
        if (!Connected || frame.Head.Uin != _uin) return;
        lock (_gate)
        {
            if (_disposed) return;
            ExpirePending();
            try
            {
                uint cmd = frame.Head.CmdId;
                byte[] body = frame.Body;
                if (cmd == 0x0B061A)
                {
                    var pets = TeamSnapshotCodec.Parse(body);
                    if (pets.Count > 0 || TeamSnapshotCodec.IsEmptySnapshot(body))
                    {
                        _bag = pets.ToArray();
                        foreach (var pending in _skillAccepted.OrderBy(p => p.Order).ToArray())
                        {
                            if (BagSkillWire.MatchesAfter(pending.Op, _bag))
                                Append(pending.Op, BagDetail(pending.Op), pending.Order);
                            else _status = "换技能后的宠物或技能与回执不符，本次未录入。";
                            _skillAccepted.Remove(pending);
                        }
                    }
                }
                else if (cmd == CombatCodec.TReqStart && _bossPending != 0)
                {
                    uint boss = _bossPending;
                    _bossPending = 0;
                    var start = CombatCodec.DecodeStartResponse(body);
                    if (start.Code.Code != 0) { _status = "服务器拒绝开战，未录入。"; return; }
                    if (start.CombatType != 2 || start.RivalInfo.Id != boss || start.MyInfo.Id != _uin) return;
                    _recordedBattle = true;
                    _battleOpened = Environment.TickCount64;
                    _round = 0;
                    _action = null;
                    _battleSpecies.Clear();
                    foreach (var pet in start.MyInfo.Spirits) _battleSpecies[pet.Index] = (int)pet.Id;
                    Append(new(PlanAction.Start, Value: boss), $"对 BOSS {boss} 发起战斗");
                    _status = $"正在录制 BOSS {boss}。";
                }
                else if (TryRecordBagReply(cmd, body, frame.Head.Serial))
                {
                    return;
                }
                else if (_recordedBattle)
                {
                    if (cmd == CombatCodec.TReqFight && _action is not null && body.Length >= 4)
                    {
                        if (BinaryPrimitives.ReadInt32BigEndian(body) != 0)
                        {
                            _action = null;
                            _status = "服务端拒绝了该动作，未录入。";
                        }
                        else if (body.Length >= 10)
                        {
                            var ack = CombatCodec.DecodeFightAck(body);
                            _actionAccepted = ack.ReqType == _actionType && ack.SpiritIndex == _actionFrom;
                        }
                    }
                    else if (cmd == CombatCodec.TResCs && _action is { Action: PlanAction.Swap } swap)
                    {
                        var changed = CombatCodec.DecodeReplaceSpirit(body);
                        if (changed.Id == _uin && changed.NewIndex == swap.Slot) AppendAction();
                    }
                    else if (cmd == CombatCodec.TResFight)
                    {
                        var result = CombatCodec.DecodeFightResult(body);
                        if (result.CombatResInfo is not { } end || (end.Finished == 0 && result.Round <= _round)) return;
                        _round = result.Round;
                        bool escaped = _action?.Action == PlanAction.Escape;
                        if ((escaped && end.Finished == 3) || (!escaped && _actionAccepted)) AppendAction();
                        else if (_action is not null)
                        {
                            _action = null;
                            _status = "本回合动作缺少对应回执，未录入。";
                        }
                        if (end.Finished == 0) return;
                        _recordedBattle = false;
                        if (!escaped || end.Finished != 3)
                            Append(new(PlanAction.Finish, Value: end.Finished), "服务端确认战斗结束");
                        _action = null;
                        _status = "本场已结算。可以继续录制背包操作。";
                    }
                }
            }
            catch (CombatDecodeException) { _status = "有一条回包未能识别，未录入。"; }
        }
    }

    private bool TryRecordBagReply(uint cmd, byte[] body, uint serial)
    {
        if (!_bagPending.TryGetValue(cmd, out var queue) || !queue.TryPeek(out var pending)) return false;
        if (cmd == BagSkillWire.Command && pending.Serial != serial) return true;
        queue.Dequeue();
        var op = pending.Op;
        var swapped = cmd == CombatCodec.TSwapSpirits ? TeamSnapshotCodec.Parse(body) : null;
        bool accepted = cmd switch
        {
            EquipWire.CmdWear or EquipWire.CmdTakeOff => EquipWire.PlanChangeAccepted(body),
            CombatCodec.TSpiritUseItem => CustomPlanWire.ConfirmsBagItem(op, body),
            BagSkillWire.Command => BagSkillWire.ConfirmsReply(op, body),
            _ => swapped is not null && CustomPlanWire.ConfirmsBagSwap(op, swapped),
        };
        if (accepted)
        {
            if (op.Action == PlanAction.BagSkill) _skillAccepted.Add(pending);
            else Append(op, BagDetail(op), pending.Order);
            if (swapped is not null) _bag = swapped.ToArray();
        }
        else _status = "背包操作未收到成功回执，未录入。";
        return true;
    }

    private void OnBloodChanged(BloodGiftChange change)
    {
        if (change.Uin != _uin || !Connected || !RecordBag || _battle.InBattle || _battle.MatchRequestAt != 0) return;
        lock (_gate)
        {
            if (_disposed || _recordedBattle) return;
            var pet = _bag.FirstOrDefault(p => p.Slot == change.Slot && p.CatchTime != 0);
            if (pet is null) { _status = "血脉操作已确认，但缺少对应宠物的背包数据。"; return; }
            var op = new PlanOp(PlanAction.Blood, pet.Slot, pet.Species, change.Index, CatchTime: pet.CatchTime);
            Append(op, $"【{PetName(pet.Species)}】{op.Kind}" + (change.Index == 4 ? "" : $" {change.Index + 1}"));
        }
    }

    private void AppendAction()
    {
        if (_action is not { } op) return;
        _action = null;
        Append(op, op.Action switch
        {
            PlanAction.Skill => $"{op.Slot} 号宠物使用【{_battle.Catalog?.Skill((ushort)op.Value)?.Name ?? $"技能 {op.Value}"}】",
            PlanAction.Swap => $"换上 {op.Slot} 号【{PetName(op.Species)}】",
            PlanAction.Item => $"{op.Slot} 号宠物使用【{ItemName(op.Value)}】",
            _ => "本场逃跑",
        });
    }

    private string PetName(int species) => _battle.Catalog?.Spirit((uint)species)?.Name ?? $"宠物 {species}";
    private string ItemName(uint item) => _battle.Catalog?.Item(item)?.Name ?? $"药剂 {item}";
    private string BagDetail(PlanOp op) => op.Action switch
    {
        PlanAction.BagItem => $"【{PetName(op.Species)}】使用【{ItemName(op.Value)}】×{op.Count}",
        PlanAction.BagSwap => $"{op.Slot} 号与 {op.Value} 号互换",
        PlanAction.BagSkill => $"【{PetName(op.Species)}】第{op.SkillSlot}技能：" +
            $"【{_battle.Catalog?.Skill((ushort)op.Extra)?.Name ?? op.Extra.ToString()}】→" +
            $"【{_battle.Catalog?.Skill((ushort)op.Value)?.Name ?? op.Value.ToString()}】",
        _ => $"【{PetName(op.Species)}】{op.Kind}【{EquipText.NameOf(op.Value) ?? $"装备 {op.Value}"}】",
    };

    private void Append(PlanOp op, string detail, long? order = null) => _rows.Add((order ?? ++_order, op.ToStep(detail)));
}
