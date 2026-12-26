using System.Reflection;
using System.Text.Json;
using Tianji.Core;
using Tianji.Core.Combat;
using Tianji.Core.Pet;
using Tianji.Huiying;

namespace Tianji.UI;

public sealed partial class GameForm
{
    [Obfuscation(Exclude = true, ApplyToMembers = true)]
    private sealed record OneHpRecovery(uint Account, OneHpPetKey[] Original, OneHpPetKey[] Allowed);

    /// <summary>只移动本次登记的实例；每步以服务端新背包核对，退出前尽力恢复，失败保留恢复单。</summary>
    private sealed class OneHpRoster(GameForm host, CustomPveBattle fight, TeamPet[] original)
    {
        private readonly HashSet<OneHpPetKey> _allowed = original.Select(OneHpPetKey.Of).ToHashSet();
        private OneHpPetKey[] _original = original.OrderBy(p => p.Slot).Select(OneHpPetKey.Of).ToArray();
        private bool _mutated;
        private readonly uint _account = fight.Watcher.MyUin;
        private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
        private string RecoveryPath => Path.Combine(AppConfig.OwnDir, "users", _account.ToString(System.Globalization.CultureInfo.InvariantCulture), "PressureOneHpRecovery.json");

        private void Idle()
        {
            if (!fight.Connected || !fight.CanManageBag || host.Replaying)
                throw new InvalidOperationException("账号、连接或对局已变化，未继续移动宠物。请脱战后检查阵容。");
        }

        public void Allow(OneHpPetKey pet)
        {
            if (pet.Species <= 0 || pet.CatchTime == 0) throw new InvalidOperationException("候选宠物实例不完整");
            _allowed.Add(pet);
            if (_mutated) SaveRecovery();
        }

        private void BeforeMutation()
        {
            Idle();
            SaveRecovery(); // 发出后即使超时，也保留原阵容，不能假定未成功。
            _mutated = true;
        }

        private void SaveRecovery()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(RecoveryPath)!);
            string pending = RecoveryPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllBytes(pending, JsonSerializer.SerializeToUtf8Bytes(new OneHpRecovery(_account, _original, _allowed.ToArray()), Json));
                File.Move(pending, RecoveryPath, true);
            }
            finally { if (File.Exists(pending)) File.Delete(pending); }
        }

        private async Task<byte[]?> Exchange(uint command, byte[] body, uint serial, uint[] replies, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested(); Idle();
            var link = new BattleTeamLink(fight.Watcher);
            using var pending = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var wait = link.WaitAsync(replies, 3500, pending.Token, head => head.Uin == _account);
            try
            {
                Idle();
                if (!fight.Watcher.InjectCustomPlanBag(command, body, serial)) throw new InvalidOperationException("背包请求未发送");
                var result = await wait;
                Idle();
                return result;
            }
            finally { pending.Cancel(); }
        }

        public async Task<TeamPet[]> Read(CancellationToken ct)
        {
            var bytes = await Exchange(TeamWire.CmdBag, TeamWire.BagBody(), TeamWire.SerialMxpb, [TeamWire.CmdBag], ct);
            if (bytes is null) throw new InvalidOperationException("背包未回包，已停止");
            var team = TeamSnapshotCodec.Parse(bytes).ToArray();
            if (team.Length == 0 && !TeamSnapshotCodec.IsEmptySnapshot(bytes)) throw new InvalidOperationException("背包回包格式不完整");
            if (team.Any(p => p.CatchTime == 0) || team.Select(OneHpPetKey.Of).Distinct().Count() != team.Length)
                throw new InvalidOperationException("无法确认每只背包宠物的实例");
            if (team.Any(p => !_allowed.Contains(OneHpPetKey.Of(p))))
                throw new InvalidOperationException("背包出现本次任务以外的宠物，已停止调整，请手动核对");
            return team;
        }

        public async Task<ArchivePet[]> Warehouse(CancellationToken ct)
        {
            Idle();
            long idleDeadline = Environment.TickCount64 + 3500;
            while (!host._huiyingObserved.WarehouseIdle(_account))
            {
                if (Environment.TickCount64 >= idleDeadline)
                    throw new InvalidOperationException("仓库列表仍在读取或边界未确认，请关闭仓库后重试");
                await Task.Delay(100, ct);
                Idle();
            }
            var previous = host._huiyingObserved.Snapshots(_account).FirstOrDefault(s => s.Kind == "warehouse");
            long cycle = 0;
            try
            {
                ct.ThrowIfCancellationRequested(); Idle();
                // 直接注入不会广播FrameSent。必须在发送前登记这一轮，否则所有仓库回包都会被忽略。
                if (!fight.Watcher.RequestOneHpWarehouse(_account, host._huiyingObserved, out cycle))
                    throw new InvalidOperationException("仓库读取请求未发送，当前可能有其他仓库请求，请稍后重试");
                long until = Environment.TickCount64 + 12_000;
                while (Environment.TickCount64 < until)
                {
                    ct.ThrowIfCancellationRequested(); Idle();
                    var current = host._huiyingObserved.Snapshots(_account).FirstOrDefault(s => s.Kind == "warehouse");
                    if (current is { Complete: true } && !ReferenceEquals(current, previous))
                        return current.Pets.Where(p => p.Instance is > 0).ToArray();
                    await Task.Delay(20, ct);
                }
                throw new InvalidOperationException("仓库普通/扩展列表未收齐，未按残缺列表取宠，请稍后重试");
            }
            finally
            {
                if (cycle != 0) host._huiyingObserved.AbandonOwnWarehouseRead(_account, cycle, previous);
            }
        }

        public async Task<TeamPet[]> Set(OneHpPetKey[] desired, CancellationToken ct)
        {
            if (desired.Length is < 1 or > 6 || desired.Distinct().Count() != desired.Length || desired.Any(p => !_allowed.Contains(p)))
                throw new InvalidOperationException("本次临时阵容无效");
            var current = await Read(ct);
            foreach (var pet in current.OrderByDescending(p => p.Slot).ToArray())
            {
                if (desired.Contains(OneHpPetKey.Of(pet))) continue;
                BeforeMutation();
                var expected = current.Where(p => OneHpPetKey.Of(p) != OneHpPetKey.Of(pet)).Select(OneHpPetKey.Of).ToArray();
                await Exchange(TeamWire.CmdStore, TeamWire.StoreBody(pet.Slot), TeamWire.SerialMxfz, [TeamWire.CmdStore], ct);
                current = await Read(ct);
                if (!PressureOneHp.HasExactRoster(current, expected)) throw new InvalidOperationException("未确认指定宠物入库，已停止");
            }
            foreach (var want in desired)
            {
                if (current.Any(p => OneHpPetKey.Of(p) == want)) continue;
                BeforeMutation();
                var expected = current.Select(OneHpPetKey.Of).Append(want).ToArray();
                await Exchange(TeamWire.CmdCarry, TeamWire.CarryBody(want.Species, want.CatchTime), TeamWire.SerialMxpb,
                    [TeamWire.CmdCarry, TeamWire.CmdCarryAck], ct);
                current = await Read(ct);
                if (!PressureOneHp.HasExactRoster(current, expected)) throw new InvalidOperationException("未确认借出的宠物实例，已停止");
            }
            for (int i = 0; i < desired.Length; i++)
            {
                if (OneHpPetKey.Of(current[i]) == desired[i]) continue;
                int from = Array.FindIndex(current, p => OneHpPetKey.Of(p) == desired[i]);
                if (from < 0) throw new InvalidOperationException("临时阵容缺少实例");
                var expected = current.Select(OneHpPetKey.Of).ToArray();
                (expected[from], expected[i]) = (expected[i], expected[from]);
                BeforeMutation();
                await Exchange(CombatCodec.TSwapSpirits, CombatCodec.EncodeSwapSpirits((byte)from, (byte)i), 0, [CombatCodec.TSwapSpirits], ct);
                current = await Read(ct);
                if (!PressureOneHp.HasExactRoster(current, expected)) throw new InvalidOperationException("未确认宠物换位，已停止");
            }
            Idle();
            if (!fight.Watcher.InjectCustomPlanBag(TeamWire.CmdCarryDone, [], TeamWire.SerialMxpb))
                throw new InvalidOperationException("带宠结束确认未发送");
            return current;
        }

        public async Task Restore()
        {
            if (!_mutated) return;
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(45));
            await Set(_original, cleanup.Token);
            if (!PressureOneHp.HasExactRoster(await Read(cleanup.Token), _original)) throw new InvalidOperationException("原阵容未能逐只确认");
            File.Delete(RecoveryPath);
            _mutated = false;
        }

        public async Task<bool> ResumeRecovery(CancellationToken ct)
        {
            if (!File.Exists(RecoveryPath)) return false;
            var info = new FileInfo(RecoveryPath);
            if (info.Length > 64 * 1024 || (info.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException("上次压血恢复单异常，请保留文件并核对原阵容");
            var saved = JsonSerializer.Deserialize<OneHpRecovery>(File.ReadAllBytes(RecoveryPath), Json);
            if (saved is null || saved.Account != _account || saved.Original is not { Length: > 0 and <= 6 } || saved.Allowed is null ||
                saved.Original.Any(p => p.Species <= 0 || p.CatchTime == 0) || saved.Original.Distinct().Count() != saved.Original.Length)
                throw new InvalidOperationException("上次压血恢复单不完整，请保留并核对阵容");
            _allowed.Clear();
            foreach (var pet in saved.Allowed) _allowed.Add(pet);
            _original = saved.Original;
            _mutated = true;
            // 先恢复旧任务，不能用这次按钮看到的临时阵容覆盖旧原阵容。
            await Set(saved.Original, ct);
            File.Delete(RecoveryPath);
            _mutated = false;
            return true;
        }

        public async Task ReviveTarget(OneHpPetKey target, CancellationToken ct)
        {
            var pet = (await Read(ct)).Single(p => OneHpPetKey.Of(p) == target);
            if (await PrepareLivingPet(pet, ct) is null)
                throw new InvalidOperationException("目标为0血，需要一瓶小瓶HP药剂复活后再压");
        }

        // 目标没有复活药需要停止；可替换的辅助则允许继续找下一只。
        public async Task<TeamPet?> PrepareLivingPet(TeamPet pet, CancellationToken ct)
        {
            if (pet.BagHp is > 0) return pet;
            if (pet.BagHp is null) throw new InvalidOperationException("没有读到目标当前血量");
            var items = await fight.ReadPressureInventoryAsync(ct);
            if (items.GetValueOrDefault(PlanOp.SmallHpPotion) < 1) return null;
            await fight.ApplyBagAsync(new PlanOp(PlanAction.BagItem, pet.Slot, pet.Species, PlanOp.SmallHpPotion, CatchTime: pet.CatchTime),
                ct, expectedBagHp: 0);
            int expected = Math.Min(30, (int)(pet.BagMaxHp ?? 0));
            var recovered = (await Read(ct)).Single(p => OneHpPetKey.Of(p) == OneHpPetKey.Of(pet));
            if (expected <= 0 || recovered.BagHp != expected)
                throw new InvalidOperationException("复活用药后血量与药剂/上限不符，已停止");
            return recovered;
        }

        public async Task<TeamPet?> EnsurePp(OneHpPetKey key, ushort skill, int minimum, CancellationToken ct, string title = "压1血")
        {
            var pet = (await Read(ct)).Single(p => OneHpPetKey.Of(p) == key);
            if (PressureOneHp.HasSkill(pet, skill, minimum)) return pet;
            if (!PressureOneHp.HasSkill(pet, skill, 0)) return null;
            uint item = PressureOneHp.PpItem(await fight.ReadPressureInventoryAsync(ct));
            if (item == 0) return null;
            host.SetStatus($"{title} · {host.CustomSpeciesLabel(key.Species)}补充PP…");
            await fight.ApplyBagAsync(new PlanOp(PlanAction.BagItem, pet.Slot, pet.Species, item, CatchTime: pet.CatchTime), ct);
            pet = (await Read(ct)).Single(p => OneHpPetKey.Of(p) == key);
            return PressureOneHp.HasSkill(pet, skill, minimum) ? pet : null;
        }
    }
}
