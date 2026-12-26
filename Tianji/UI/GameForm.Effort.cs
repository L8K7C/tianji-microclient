using Tianji.Core.Combat;
using Tianji.Core.Diag;
using Tianji.Core.Pet;
using Tianji.Core.Sniff;

namespace Tianji.UI;

public sealed partial class GameForm
{
    private bool _effortBagRequested, _effortBagReading;
    private long _effortBagRevision = -1;

    private void RecordEffort(string outcome, uint? command = null, int? gameCode = null, long? startedAt = null)
    {
        if (!ClientDiagnostics.Enabled) return;
        long? elapsedMs = startedAt is { } start ? Environment.TickCount64 - start : null;
        ClientDiagnostics.Record("effort_operation", ClientDiagnostics.Fields(("outcome", outcome),
            ("login", _loginAttemptGeneration), ("load", _loadGameRequest), ("room", _battle?.Room),
            ("sceneRevision", _battle?.SceneRevision), ("sceneReady", _battle?.SceneReady),
            ("canSend", _battle?.CanInject), ("inBattle", _battle?.InBattle),
            ("matching", _battle is { MatchRequestAt: not 0 }), ("battleStuck", _battle?.ServerBattleStuck),
            ("command", command), ("gameCode", gameCode), ("elapsedMs", elapsedMs)));
    }

    private void WireEffortPanel()
    {
        _petAssistant.EffortShown += RequestEffortBag;
        _petAssistant.EffortBagRequested += RequestEffortBag;
        _petAssistant.VisibleChanged += (_, _) => { if (_petAssistant.EffortVisible) RequestEffortBag(); };
        _petAssistant.EffortPetChanged += () => ShowSelectedPetEffort(
            _battle is { } battle ? battle.ObservedTeamPets(battle.MyUin) ?? [] : []);
        _petAssistant.EffortApplyRequested += () => _ = AllocateEffortAsync();
    }

    private void ResetEffortBagForConnection()
    {
        _petAssistant.SetPets(Array.Empty<PetOption>());
        _effortBagRevision = -1;
        _effortBagRequested = true;
    }

    private void RequestEffortBag()
    {
        if (_effortBagReading) return;
        _effortBagRequested = true;
        UpdateEffortBag();
    }

    private void UpdateEffortBag()
    {
        if (IsDisposed || !_petAssistant.EffortVisible || Replaying) return;
        if (!PetSessionReady() || _battle is not { } battle)
        {
            _petAssistant.SetEffortBagStatus("登录并进入地图后自动读取背包");
            return;
        }
        if (_teamCts is not null || _effortBagReading) return;
        long revision = battle.TeamSnapshotRevision;
        if (revision != _effortBagRevision)
        {
            _effortBagRevision = revision;
            var team = battle.ObservedTeamPets(battle.MyUin) ?? [];
            ShowPetBag(team, battle.Catalog);
            if (revision != 0)
                _petAssistant.SetEffortBagStatus(team.Length == 0 ? "背包没有宠物" : "选中的宠物缺少努力值数据，请刷新背包");
        }
        if (!_effortBagRequested) return;
        if (_routineBusy || _intimacyCts is not null || _intimacyTeamRefreshing || _talentCts is not null ||
            !battle.CanInject || battle.InBattle || battle.MatchRequestAt != 0 || battle.ServerBattleStuck)
        {
            _petAssistant.SetEffortBagStatus("当前操作结束后自动读取背包");
            return;
        }
        _ = RefreshEffortBagAsync(battle);
    }

    private async Task RefreshEffortBagAsync(BattleWatcher battle)
    {
        _effortBagRequested = false;
        _effortBagReading = true;
        _petAssistant.SetEffortBagStatus("正在读取背包…", reading: true);
        var ticket = _ticket;
        uint account = battle.MyUin;
        var room = battle.Room;
        long sceneRevision = battle.SceneRevision;
        bool fresh = false;
        try
        {
            fresh = await RequestPetBagAsync(battle, maxPolls: 63);
        }
        catch (Exception ex)
        {
            Trace("[effort] 读取背包失败 " + ex.Message);
        }
        finally
        {
            _effortBagReading = false;
            if (!IsDisposed && !Disposing)
            {
                if (PetSessionReady() && ReferenceEquals(battle, _battle) && ReferenceEquals(ticket, _ticket) &&
                    account == battle.MyUin && room == battle.Room && sceneRevision == battle.SceneRevision)
                {
                    _effortBagRevision = battle.TeamSnapshotRevision;
                    var team = battle.ObservedTeamPets(account) ?? [];
                    ShowPetBag(team, battle.Catalog);
                    _petAssistant.SetEffortBagStatus(fresh
                        ? team.Length == 0 ? "背包没有宠物" : "选中的宠物缺少努力值数据，请刷新背包"
                        : "未收到背包数据，点「刷新背包」重试");
                }
                else
                {
                    _effortBagRequested = true;
                    _petAssistant.SetEffortBagStatus("登录并进入地图后自动读取背包");
                }
            }
        }
    }

    private void ShowSelectedPetEffort(IReadOnlyList<TeamPet> team) =>
        _petAssistant.SetEffortCurrent(FindEffortPet(team, _petAssistant.EffortPet));

    private static TeamPet? FindEffortPet(IReadOnlyList<TeamPet> team, PetOption? selected)
    {
        if (selected is not { CatchTime: not 0 }) return null;
        var matches = team.Where(p => p.Species == selected.Id && p.CatchTime == selected.CatchTime).Take(2).ToArray();
        return matches.Length == 1 ? matches[0] : null;
    }

    private async Task AllocateEffortAsync()
    {
        if (!PetSessionReady())
        {
            RecordEffort("session_not_ready");
            SetStatus("努力分配：请等本窗口的账号进入地图后再试");
            return;
        }
        if (_effortBagReading || _teamCts is not null || _routineBusy || _intimacyCts is not null || _intimacyTeamRefreshing ||
            _talentCts is not null || Replaying || _battle is not { CanInject: true, InBattle: false,
                MatchRequestAt: 0, ServerBattleStuck: false, MyUin: > 10000 } battle)
        {
            RecordEffort("local_operation_blocked");
            SetStatus("努力分配：请在登录游戏后，等当前对局或宠物操作结束");
            return;
        }
        var selected = _petAssistant.EffortPet;
        if (selected is not { CatchTime: not 0 })
        {
            SetStatus("努力分配：请先刷新背包并选择宠物");
            return;
        }

        var target = _petAssistant.EffortTargets;
        var ticket = _ticket;
        uint account = battle.MyUin;
        var room = battle.Room;
        long sceneRevision = battle.SceneRevision;
        long battleStartedAt = battle.BattleStartedAt;
        var link = new BattleTeamLink(battle);
        using var operation = TryBeginTeamOperation();
        if (operation is null) return;

        bool SameSession() => !IsDisposed && !Disposing && ReferenceEquals(_ticket, ticket) &&
            ReferenceEquals(_battle, battle) && battle.MyUin == account && battle.Room == room &&
            battle.SceneRevision == sceneRevision && battle.BattleStartedAt == battleStartedAt &&
            battle.CanInject && !battle.InBattle && battle.MatchRequestAt == 0 && !battle.ServerBattleStuck &&
            !_routineBusy && !Replaying && _intimacyCts is null && !_intimacyTeamRefreshing && _talentCts is null;

        bool unconfirmed = false;
        long bagMutation = 0;
        async Task<byte[]?> Exchange(uint cmd, byte[] body, uint serial, TeamPet? expected = null)
        {
            if (!SameSession())
            {
                RecordEffort("session_changed_before_send", cmd);
                throw new InvalidOperationException("游戏会话或对局状态已变化");
            }
            long startedAt = Environment.TickCount64;
            using var pending = CancellationTokenSource.CreateLinkedTokenSource(operation.Token);
            var reply = link.WaitAsync(new[] { cmd }, 2500, pending.Token,
                head => head.Uin == account && head.Serial == serial);
            try
            {
                if (!battle.SendEffortRequest(cmd, body, serial, account, sceneRevision, battleStartedAt, expected, bagMutation))
                {
                    RecordEffort("send_rejected_locally", cmd, startedAt: startedAt);
                    throw new InvalidOperationException(expected is null ? "请求发送失败" : "宠物位置或努力值已变化，请核对后重试");
                }
                if (expected is not null) unconfirmed = true;
                var result = await reply;
                if (!SameSession())
                {
                    RecordEffort("session_changed_after_send", cmd, startedAt: startedAt);
                    throw new InvalidOperationException("游戏会话或对局状态已变化");
                }
                RecordEffort(result is null ? "reply_missing" : "reply_received", cmd, startedAt: startedAt);
                return result;
            }
            finally { pending.Cancel(); }
        }

        string? lastCompleted = null;
        async Task<TeamPet> ReadPet()
        {
            long revision = battle.TeamSnapshotRevision;
            long mutations = battle.EffortBagMutation;
            uint serial = (uint)Random.Shared.NextInt64(1, (long)uint.MaxValue + 1);
            var body = await Exchange(TeamWire.CmdBag, TeamWire.BagBody(), serial);
            IReadOnlyList<TeamPet> team = body is null ? [] : TeamSnapshotCodec.Parse(body);
            if (FindEffortPet(team, selected) is not { } pet)
            {
                if (body is not null) RecordEffort("bag_pet_unconfirmed", TeamWire.CmdBag, EffortAllocation.ReadCode(body)?.Code);
                throw new InvalidOperationException("未能从背包确认同一只宠物");
            }
            // FrameIn 先通知等待方，再把同一回包写进队伍缓存。
            for (int i = 0; i < 25 && battle.TeamSnapshotRevision == revision; i++)
                await Task.Delay(20, operation.Token);
            if (!SameSession() || battle.TeamSnapshotRevision == revision || battle.EffortBagMutation != mutations)
            {
                RecordEffort("bag_snapshot_unconfirmed", TeamWire.CmdBag);
                throw new InvalidOperationException("背包缓存还未更新，请稍后核对");
            }
            bagMutation = mutations;
            ShowPetBag(team, battle.Catalog);
            return pet;
        }

        async Task<TeamPet> ApplyStep(TeamPet pet, uint cmd, byte[] body, int[] expected, string label)
        {
            SetStatus("努力分配：正在" + label + "…");
            const uint serial = 0x4D58465A;
            byte[]? reply = await Exchange(cmd, body, serial, pet);
            var code = cmd == EffortAllocation.Command
                ? EffortAllocation.DecodeReply(reply, pet)?.Code
                : EffortAllocation.ReadCode(reply);
            if (code is { Code: not 0 })
            {
                unconfirmed = false;
                RecordEffort("game_rejected", cmd, code.Code);
                string reason = string.IsNullOrWhiteSpace(code.Message) ? "" : "：" + code.Message;
                throw new InvalidOperationException($"游戏拒绝{label}（0x{code.Code:X}）{reason}");
            }

            // 只发一次。回包缺失时也只回读背包，避免重复消耗果实或点数。
            var updated = await ReadPet();
            unconfirmed = false;
            if (!updated.Efforts.Select(n => (int)n).SequenceEqual(expected))
            {
                RecordEffort("readback_mismatch", cmd);
                throw new InvalidOperationException(label + "后数值与预期不符，已显示最新背包数据");
            }
            lastCompleted = label;
            return updated;
        }

        string ItemName(uint id) => battle.Catalog?.Item(id)?.Name ?? $"道具 #{id:X8}";
        string? MissingStock(EffortPlan plan, Dictionary<uint, int> inventory)
        {
            if (plan.Reset && inventory.GetValueOrDefault(EffortAllocation.ResetFruit) < 1) return "缺少遗忘果实";
            foreach (var fruit in plan.Fruits)
                if (inventory.GetValueOrDefault(fruit.ItemId) < fruit.Count)
                    return $"{ItemName(fruit.ItemId)}需要 {fruit.Count} 个，背包只有 {inventory.GetValueOrDefault(fruit.ItemId)} 个";
            return null;
        }

        try
        {
            _petAssistant.SetEffortBusy(true);
            _petAssistant.SetTeamBusy(true);
            if (!operation.IsCurrent) return;
            SetStatus("努力分配：正在核对背包和剩余点数…");
            var pet = await ReadPet();
            string? problem = EffortAllocation.Prepare(pet, target, out var plan);
            if (plan is null) throw new InvalidOperationException(problem);
            var inventory = new Dictionary<uint, int>();
            if (plan.Reset || plan.Fruits.Length > 0)
            {
                inventory = PressurePotions.ReadInventory(await Exchange(PressurePotions.InventoryCommand, [1, 0], 0))
                    ?? throw new InvalidOperationException("未能核实努力果实库存");
                if (MissingStock(plan, inventory) is { } missing) throw new InvalidOperationException(missing);
            }

            if (plan.Reset)
            {
                var approved = plan.Fruits.ToDictionary(fruit => fruit.ItemId, fruit => fruit.Count);
                string fruits = string.Join("、", plan.Fruits.Select(fruit => $"{ItemName(fruit.ItemId)} ×{fruit.Count}"));
                string confirmation = $"为 {selected.Name} 使用 1 个遗忘果实，清空已分配努力值并返还可分配点。";
                if (plan.ResetLoss > 0) confirmation += $"\n本次会损失 {plan.ResetLoss} 点努力值。";
                if (fruits.Length > 0) confirmation += $"\n重分时还会使用 {fruits}。";
                if (ClientMessageBox.Show(this, confirmation + "\n确定分配？", "天机 · 努力分配",
                        MessageBoxButtons.OKCancel, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.OK)
                {
                    SetStatus("努力分配：已取消");
                    return;
                }
                pet = await ApplyStep(pet, CombatCodec.TSpiritUseItem,
                    EffortAllocation.EncodeFruit(pet, EffortAllocation.ResetFruit, 1), new int[6], "重置努力值");
                if (!pet.Efforts.Select(n => (int)n).SequenceEqual(target))
                {
                    problem = EffortAllocation.Prepare(pet, target, out plan);
                    if (plan is null) throw new InvalidOperationException(problem);
                    if (plan.Fruits.Any(fruit => fruit.Count > approved.GetValueOrDefault(fruit.ItemId)))
                        throw new InvalidOperationException("实际返还点数少于预计，请重新核对果实用量");
                    if (MissingStock(plan, inventory) is { } missing) throw new InvalidOperationException(missing);
                }
                else
                    plan = new EffortPlan(false, 0, new int[6], []);
            }

            if (plan.FromSurplus.Any(n => n > 0))
            {
                var expected = pet.Efforts.Select((value, stat) => value + plan.FromSurplus[stat]).ToArray();
                pet = await ApplyStep(pet, EffortAllocation.Command,
                    EffortAllocation.EncodeIncrement(pet, plan.FromSurplus), expected, "分配剩余努力值");
            }
            foreach (var fruit in plan.Fruits)
            {
                var expected = pet.Efforts.Select(n => (int)n).ToArray();
                expected[fruit.Stat] += fruit.Count;
                pet = await ApplyStep(pet, CombatCodec.TSpiritUseItem,
                    EffortAllocation.EncodeFruit(pet, fruit.ItemId, fruit.Count), expected, "使用" + ItemName(fruit.ItemId));
            }
            if (!operation.IsCurrent || IsDisposed || Disposing) return;
            _petAssistant.SetEffortCurrent(pet, keepDraft: false);
            RecordEffort("completed");
            SetStatus($"努力分配完成：{selected.Name}，剩余 {pet.EffortAvailable} 点");
        }
        catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException)
        {
            if (operation.IsCurrent && !IsDisposed && !Disposing)
            {
                if (unconfirmed) _petAssistant.SetEffortCurrent(null);
                string progress = lastCompleted is null ? "" : $"已完成{lastCompleted}。";
                SetStatus("努力分配：" + progress + ex.Message);
            }
        }
        finally
        {
            if (!IsDisposed && !Disposing)
            {
                try { _petAssistant.SetEffortBusy(false); }
                finally { _petAssistant.SetTeamBusy(false); }
            }
        }
    }
}
