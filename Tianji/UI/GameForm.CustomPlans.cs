using System.Buffers.Binary;
using System.Text.Json;
using Tianji.Core;
using Tianji.Core.Combat;
using Tianji.Core.Pet;
using Tianji.Core.Sniff;

namespace Tianji.UI;

public sealed partial class GameForm
{
    private PlanEditorDialog? _planEditor;
    private SocketTap? _planBossTap;
    private bool _funOwnsBoss;
    private long _lastCustomBattleRequest;
    private long _pressureRetryAfter;
    private uint _pressureCooldownAccount;
    private bool _customRoutineOwnsMute;

    private RoutineUiScope BeginRoutinePresentation(bool ownsMute, bool pressure = false,
        CancellationTokenSource? cancellation = null)
    {
        _customRoutineOwnsMute = ownsMute;
        _customPressureRunning = pressure;
        return new RoutineUiScope(
            () =>
            {
                _routineBusy = true;
                if (cancellation is not null) _routineCts = cancellation;
            },
            () =>
            {
                if (cancellation is not null && ReferenceEquals(_routineCts, cancellation)) _routineCts = null;
                _routineBusy = false;
            },
            () =>
            {
                _customPressureRunning = false;
                _customRoutineOwnsMute = false;
            });
    }
    private bool _customPressureRunning;
    private bool _pressureGuardianChecking;
    private readonly Dictionary<uint, PressureDialog.Preferences> _pressureSessionPreferences = new();
    // 私有DTO也必须保留JSON成员及构造参数名，外发Reactor包与普通包使用同一格式。
    [System.Reflection.Obfuscation(Exclude = true, ApplyToMembers = true)]
    private sealed class PressureMemory
    {
        public string Format { get; set; } = "custom-pressure-v1";
        public Dictionary<uint, PressureDialog.Preferences> Accounts { get; set; } = new();
        public PressureMemory() { }
    }
    private static PressureMemory ReadPressureMemory()
    {
        foreach (string json in new[] { Program.Config.CustomPressurePreferencesJson, Program.Config.PressurePlansJson })
        {
            try
            {
                if (string.IsNullOrWhiteSpace(json)) continue;
                using var document = JsonDocument.Parse(json);
                // 旧PressurePlan只有Target/Slots，不能借Format的默认值误读成空的账户方案。
                if (document.RootElement.ValueKind != JsonValueKind.Object
                    || !document.RootElement.TryGetProperty("Format", out var format)
                    || format.ValueKind != JsonValueKind.String || format.GetString() != "custom-pressure-v1"
                    || !document.RootElement.TryGetProperty("Accounts", out var accounts) || accounts.ValueKind != JsonValueKind.Object) continue;
                if (JsonSerializer.Deserialize<PressureMemory>(json) is { } saved)
                { saved.Accounts ??= new(); return saved; }
            }
            catch (JsonException) { }
            catch (NotSupportedException) { }
        }
        return new();
    }
    private void RememberPressure(uint account, PressureDialog.Preferences preferences)
    {
        if (account == 0) return;
        _pressureSessionPreferences[account] = preferences;
        var saved = ReadPressureMemory(); saved.Accounts[account] = preferences;
        Program.Config.CustomPressurePreferencesJson = JsonSerializer.Serialize(saved);
        if (!Program.Config.TrySave()) Trace("pressure-memory save failed; preferences retained for this session");
    }

    internal TeamPet[] CustomPlanTeam() =>
        _battle?.TeamPetsSnapshot().Where(p => p.Slot is >= 1 and <= 6 && p.Species > 0).OrderBy(p => p.Slot).ToArray()
        ?? Array.Empty<TeamPet>();

    internal async Task<TeamPet[]?> RefreshCustomPlanTeamAsync()
    {
        if (_routineBusy || Replaying || _battle is not { } battle || !await RequestPetBagAsync(battle)) return null;
        return CustomPlanTeam();
    }

    internal string CustomPetLabel(TeamPet pet) =>
        $"{pet.Slot} 号位 · {CustomSpeciesLabel(pet.Species)} Lv{pet.Level}";

    internal string CustomSpeciesLabel(int species) =>
        _battle?.Catalog?.Spirit((uint)species)?.Name ?? $"宠物 {species}";

    internal string? CustomPlanPortrait(int species, bool fetch) =>
        IconStore.TryGet(species, _battle?.Catalog?.Spirit((uint)species)?.IconSrc, () => { }, fetch);

    internal TeamPet? CustomBloodStepPet(int slot) =>
        _battle is { CanInject: true, InBattle: false, MatchRequestAt: 0 } && !_routineBusy && !Replaying
            ? CustomPlanTeam().FirstOrDefault(p => p.Slot == slot && p.CatchTime != 0) : null;

    internal async Task<EquipItem[]?> ReadCustomPlanEquipsAsync(TeamPet pet)
    {
        if (_teamCts is not null || _battle is not { } battle ||
            CustomBloodStepPet(pet.Slot) is not { } before || !SamePressurePet(before, pet)) return null;
        uint uin = battle.MyUin;
        using var cts = TryBeginTeamOperation();
        if (cts is null) return null;
        try
        {
            var items = await new EquipRunner(new BattleTeamLink(battle)).ListAsync(cts.Token);
            if (!cts.IsCurrent || !ReferenceEquals(battle, _battle) || battle.MyUin != uin ||
                CustomBloodStepPet(pet.Slot) is not { } after || !SamePressurePet(after, pet)) return null;
            return items?.Where(item => item.WornBy(pet.Species, pet.CatchTime)).ToArray();
        }
        catch (OperationCanceledException) { return null; }
    }

    internal bool SetPlanBoss(uint boss, bool fromFun = false)
    {
        if (_planBossTap is not null && _funOwnsBoss != fromFun) return boss == 0;
        if (boss == 0)
        {
            if (_planBossTap is { } previous) previous.CustomPlanBossTarget = null;
            _planBossTap = null;
            return true;
        }
        if (Replaying || _routineBusy ||
            _battle is not { MyUin: not 0, SceneReady: true, CanInject: true, InBattle: false, MatchRequestAt: 0 } battle)
            return false;
        uint uin = battle.MyUin;
        if (_planBossTap is { } oldTap && !ReferenceEquals(oldTap, battle.Tap))
            oldTap.CustomPlanBossTarget = null;
        _planBossTap = battle.Tap;
        _funOwnsBoss = fromFun;
        _planBossTap.CustomPlanBossTarget = from => from == uin && battle.MyUin == uin &&
            ReferenceEquals(_battle, battle) && !_routineBusy && !Replaying && battle.CanInject &&
            !battle.InBattle && battle.MatchRequestAt == 0 && battle.Scene == CustomPlanWire.SkyCity ? boss : 0;
        return true;
    }

    private void ClearPlanBoss()
    {
        if (_planBossTap is { } tap) tap.CustomPlanBossTarget = null;
        _planBossTap = null;
        _funPanel?.ResetSimulation();
        if (_planEditor is { IsDisposed: false } editor) editor.ResetBoss();
    }

    internal async Task<LivePlanRecorder?> BeginPlanRecordingAsync(PlanEditorDialog editor, bool recordBag)
    {
        if (Replaying || _routineBusy || _battle is not { MyUin: not 0, CanInject: true, InBattle: false, MatchRequestAt: 0 } battle)
            return null;
        uint uin = battle.MyUin;
        if (!await RequestPetBagAsync(battle) || !ReferenceEquals(_planEditor, editor) || editor.IsDisposed ||
            uin != battle.MyUin || battle.InBattle || battle.MatchRequestAt != 0)
            return null;
        return new LivePlanRecorder(battle, () => ReferenceEquals(_battle, battle) && battle.CanInject && !_routineBusy && !Replaying, recordBag);
    }

    internal void StopCustomRoutine()
    {
        if (_customRoutineOwnsMute) _routineCts?.Cancel();
    }

    internal void JumpToSkyCity()
    {
        if (_routineBusy || Replaying) { SetStatus("天空城：请等当前操作结束"); return; }
        JumpFromFun(SkyCityScene, "天空城");
    }

    private void OpenPlanPicker()
    {
        if (_planEditor is { IsDisposed: false } editor) { editor.Activate(); return; }
        var area = Screen.FromControl(this).WorkingArea;
        _planEditor = new PlanEditorDialog(this, _ui, area.Size);
        _planEditor.StartPosition = FormStartPosition.Manual;
        _planEditor.Location = new Point(Math.Max(area.Left, Math.Min(Bounds.Right + 8, area.Right - _planEditor.Width)),
            Math.Max(area.Top, Math.Min(Bounds.Top, area.Bottom - _planEditor.Height)));
        TjTheme.DarkForm(_planEditor);
        _planEditor.Show(this);
    }

    private async Task<int?> ReadPressureGuardianHpAsync(BattleWatcher battle)
    {
        uint account = battle.MyUin;
        long scene = battle.SceneRevision, started = battle.BattleStartedAt;
        bool Current() => !IsDisposed && !Disposing && ReferenceEquals(_battle, battle) && account != 0
            && battle.MyUin == account && battle.SceneRevision == scene && battle.BattleStartedAt == started
            && battle.SceneReady && battle.CanInject && !battle.InBattle && battle.MatchRequestAt == 0
            && !battle.RoutineBattleLease && !battle.ServerBattleStuck && !_routineBusy && !Replaying && _teamCts is null;
        if (!Current()) return null;
        try
        {
            // 030015的守护ID为外观，隐藏外观时会是0；用官方守护UI查询取得本人真实物种/等级。
            var guardian = await battle.QueryOwnGuardianAsync(account, CancellationToken.None);
            if (!Current()) return null;
            int? hp = guardian is null ? null : PressurePotions.GuardianHpFor(guardian.Species, guardian.Level);
            if (hp is null) Trace(guardian is null ? "pressure guardian query unavailable"
                : $"pressure guardian unsupported species={guardian.Species} level={guardian.Level}");
            return hp;
        }
        catch (Exception ex)
        {
            Trace("pressure guardian read failed: " + ex.GetType().Name);
            return null;
        }
    }

    private bool TryOpenCustomPressure()
    {
        if (_pressureGuardianChecking) { SetStatus("自定义压血 · 正在核对守护加血…"); return true; }
        if (_customPressureRunning)
        {
            StopCustomRoutine();
            SetStatus("自定义压精力 · 正在收尾…");
            return true;
        }
        if (_routineBusy || Replaying || _battle is { InBattle: true })
        {
            SetStatus("自定义压精力：请在脱战后操作");
            return false;
        }
        if (_battle is not { MyUin: not 0 } battle)
        { SetStatus("自定义压精力：请先进入游戏并读取背包"); return false; }
        uint account = battle.MyUin;
        TeamPet[]? SameAccountTeam() => battle.ObservedTeamPets(account)?.Where(p => p.Slot is >= 1 and <= 6 && p.Species > 0)
            .OrderBy(p => p.Slot).ToArray();
        var remembered = _pressureSessionPreferences.GetValueOrDefault(account)
            ?? ReadPressureMemory().Accounts.GetValueOrDefault(account);
        PressureMode mode = remembered is not null && Enum.IsDefined(remembered.Mode) ? remembered.Mode : PressureMode.Potions;
        async Task<PressureDialog.Snapshot?> RefreshSameAccountAsync()
        {
            if (!ReferenceEquals(_battle, battle) || battle.MyUin != account) return null;
            long scene = battle.SceneRevision, started = battle.BattleStartedAt;
            int? guardianHp = await ReadPressureGuardianHpAsync(battle);
            if (await RefreshCustomPlanTeamAsync() is null) return null;
            var team = SameAccountTeam();
            return ReferenceEquals(_battle, battle) && battle.MyUin == account && !battle.InBattle
                && battle.MatchRequestAt == 0 && battle.SceneRevision == scene && battle.BattleStartedAt == started && team is not null
                ? new PressureDialog.Snapshot(team, guardianHp) : null;
        }
        using var dialog = new PressureDialog(SameAccountTeam() ?? Array.Empty<TeamPet>(), CustomPetLabel, RefreshSameAccountAsync, mode, remembered);
        UiScaling.ApplyForm(dialog, _ui);
        TjTheme.DarkForm(dialog);
        if (dialog.ShowDialog(this) != DialogResult.OK || dialog.Result is not { } plan) return false;
        if (!ReferenceEquals(_battle, battle) || battle.MyUin != account)
        { SetStatus("账号已变化，请重新打开自定义压精力"); return false; }
        if (plan.Mode == PressureMode.Potions && dialog.GuardianHp is null)
        { SetStatus("未读到当前守护加血，请刷新后重试"); return false; }
        if (dialog.SavedPreferences is { } preferences) RememberPressure(account, preferences);
        var selected = dialog.SelectedPets;
        int guardianHp = dialog.GuardianHp.GetValueOrDefault(); // 仅普通分支使用，前面已拒绝未知。
        _ = plan.Mode switch
        {
            PressureMode.OneHp => RunCustomBattleAsync("压背包一血", (fight, ct) => RunOneHpPressureAsync(fight, selected, ct),
                theaterDestination: CustomPlanWire.SkyCity, requireDestination: true),
            PressureMode.SnowForty => RunCustomBattleAsync("光雪压90血", (fight, ct) => RunSnowFortyPressureAsync(fight, selected, ct),
                theaterDestination: CustomPlanWire.SkyCity, requireDestination: true),
            _ => RunCustomBattleAsync("自定义压精力", (fight, ct) => RunPressureAsync(fight, plan, selected, guardianHp, ct),
                theaterDestination: 355, pressureGuardian: (battle, account, guardianHp)),
        };
        return true;
    }

    internal Task<string> RunCustomPlanAsync(CustomPlan plan) =>
        RunCustomBattleAsync("自定义方案", async (fight, ct) =>
        {
            var original = CustomPlanTeam();
            var error = PlanOp.AlignTeam(plan, original, out var arranged, out var operations);
            if (error.Length != 0) throw new InvalidOperationException(error);
            bool movesRoster = !SamePlanRoster(original, arranged) || operations.Any(op => op.Action == PlanAction.BagSwap);
            if (movesRoster) fight.TrackPlanRoster(original);
            fight.TrackPlanSkillRestores(operations);
            string? runError = null;
            try
            {
                if (movesRoster) await fight.ArrangePlanRosterAsync(arranged, ct);
                for (int i = 0; i < operations.Length; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    var op = operations[i];
                    SetStatus($"自定义方案 · {i + 1}/{operations.Length} {op.Kind}");
                    switch (op.Action)
                    {
                        case PlanAction.Start:
                            await fight.StartAsync(op.Value, ct);
                            break;
                        case PlanAction.Swap:
                            await fight.SwitchAsync(op.Slot, op.Species, ct);
                            break;
                        case PlanAction.Skill:
                            await fight.UseSkillAsync(op.Slot, op.Species, (ushort)op.Value, ct);
                            break;
                        case PlanAction.Item:
                            await fight.UsePotionAsync(op.Slot, op.Species, op.Value, ct);
                            break;
                        case PlanAction.Hp:
                            if (fight.Pet(op.Slot, op.Species).Hp <= op.Value)
                                return ($"{op.Slot} 号位已到血量阈值，方案结束。", true);
                            break;
                        case PlanAction.Escape:
                            await fight.CloseAsync();
                            fight.ConfirmFinished(3);
                            break;
                        case PlanAction.Finish:
                            fight.ConfirmFinished(op.Value);
                            break;
                        default:
                            await fight.ApplyBagAsync(op, ct);
                            break;
                    }
                }
                return (movesRoster ? "方案执行完成，已恢复原出战顺序。" : "方案执行完成。", true);
            }
            catch (Exception ex)
            {
                runError = ct.IsCancellationRequested ? "已停止执行" : ex.Message;
                throw;
            }
            finally
            {
                if (movesRoster || operations.Any(op => op.Action == PlanAction.BagSkill))
                {
                    try
                    {
                        await fight.CloseAsync();
                        await fight.RestorePlanSkillsAsync();
                        if (movesRoster) await fight.RestorePlanRosterAsync(original);
                    }
                    catch (InvalidOperationException ex)
                    {
                        throw new InvalidOperationException((runError is null ? "" : runError + "\n") + "未能恢复方案的技能或阵容：" + ex.Message);
                    }
                }
            }
        }, pauseVipRecovery: plan.ChecksPostBattlePp());

    private async Task<(string Message, bool Ok)> RunPressureAsync(
        CustomPveBattle fight, PressurePlan plan, PressureDialog.Selection[] selected, int guardianHp, CancellationToken ct)
    {
        if (selected.Length == 0) throw new InvalidOperationException("没有勾选宠物");
        var initial = CustomPlanTeam();
        var originalLead = initial.FirstOrDefault(p => p.Slot == 1);
        if (originalLead is null || originalLead.CatchTime == 0 ||
            selected.Any(s => s.Pet.CatchTime == 0 ||
                !initial.Any(now => SamePressurePet(now, s.Pet) && now.Slot == s.Pet.Slot)))
            throw new InvalidOperationException("背包宠物或位置已变化，请刷新后重新选择");
        var bagTargets = new Dictionary<int, int>();
        foreach (var selection in selected)
        {
            var pet = selection.Pet;
            var now = initial.Single(p => SamePressurePet(p, pet));
            if (now.BagHp is null || now.BagMaxHp is not > 0 || now.BagHp > now.BagMaxHp)
                throw new InvalidOperationException("未能确认目标宠物的背包精力");
            if (!PressurePotions.CanPrepareBattleTarget(selection.TargetHp, guardianHp, now.BagMaxHp, now.BagHp))
                throw new InvalidOperationException($"{pet.Slot}号位的对局目标无法精确配药，请核对守护+{guardianHp}与背包上限");
            bagTargets.Add(pet.Slot, PressurePotions.BagTargetForBattle(selection.TargetHp, guardianHp)!.Value);
        }

        var summary = new List<string>();
        foreach (var selection in selected)
        {
            ct.ThrowIfCancellationRequested();
            var pet = selection.Pet;
            var name = CustomPetLabel(pet);
            int target = bagTargets[pet.Slot];
            try
            {
                var current = await fight.ReadPressureBagPetAsync(pet);
                if (current.BagHp is not { } hp || current.BagMaxHp is not > 0 || hp > current.BagMaxHp.Value)
                    throw new InvalidOperationException("未能确认当前背包血量或上限");
                LogB($"custom pressure prepare slot={pet.Slot} species={pet.Species} targetBattle={selection.TargetHp} targetBag={target} bagHp={hp}/{current.BagMaxHp}");
                var stock = hp < target ? await fight.ReadPressureInventoryAsync(ct) : new Dictionary<uint, int>();
                var medicine = PressurePotions.ForBagTargetFrom(hp, target, current.BagMaxHp.Value, stock);
                // 能直接补到目标就不再压低；否则每只仍最多开一场，旧MaxBattles不启用重试。
                if (medicine is null && hp > 0)
                {
                    int previousBagHp = hp;
                    PressureBloodlineScope? bloodline = null;
                    try
                    {
                        if (pet.Slot != 1)
                            await fight.ApplyBagAsync(new PlanOp(PlanAction.BagSwap, pet.Slot, pet.Species, 1,
                                (uint)originalLead.Species, pet.CatchTime), CancellationToken.None, originalLead.CatchTime);
                        // 候选表只决定是否查询；恢复用CGI实际dressInfo，绝不把血脉ID当选项号。
                        if (TalentStore.KnownCandidates((uint)pet.Species).Count > 0)
                        {
                            bloodline = new PressureBloodlineScope(this, fight, pet with { Slot = 1 });
                            await bloodline.PauseAsync(ct);
                        }
                        ct.ThrowIfCancellationRequested();
                        SetStatus($"自定义压血 · {name} · 仅此1场，目标背包{target}血");
                        await fight.StartAsync(EnergySuppressPlan.Rival, ct, pressureLead: pet);
                        var read = fight.Pet(1, pet.Species);
                        if (read.MaxHp == 0) throw new InvalidOperationException($"{name} 未读到有效血量");
                        if (selection.TargetHp > 0 && fight.State.MyGuardian != guardianHp)
                            throw new InvalidOperationException($"本局守护加成{fight.State.MyGuardian}，与准备时{guardianHp}不符，已停止并还原");
                        int initialHp = read.Hp;
                        if (initialHp > 0) await fight.PressLeadAsync(pet.Species, ct);
                        await fight.ClosePressureAsync();
                        int battleHp = fight.Pet(1, pet.Species).Hp;
                        var bag = await fight.ReadPressureBagPetAsync(pet with { Slot = 1 });
                        hp = bag.BagHp ?? throw new InvalidOperationException($"{name} 未读到结算后的背包血量");
                        LogB($"custom pressure slot={pet.Slot} attempt=1 battleHp={initialHp}->{battleHp} bagHp={previousBagHp}->{hp} targetBattle={selection.TargetHp} targetBag={target}");
                    }
                    finally
                    {
                        string? bloodWarning = null;
                        try
                        {
                            try { await fight.ClosePressureAsync(); }
                            finally
                            {
                                if (bloodline is not null) bloodWarning = await bloodline.RestoreAsync();
                            }
                        }
                        finally
                        {
                            try
                            {
                                if (pet.Slot != 1) await fight.RestorePressureLeadAsync(pet, originalLead, initial);
                            }
                            finally
                            {
                                bloodline?.Dispose();
                                if (bloodWarning is not null) throw new InvalidOperationException(bloodWarning);
                            }
                        }
                    }
                    // 恢复原槽位后重新读实际HP和库存；未归零也可精确补药。
                    current = await fight.ReadPressureBagPetAsync(pet);
                    if (current.BagHp != hp || current.BagMaxHp is not > 0 || hp > current.BagMaxHp.Value)
                        throw new InvalidOperationException("归位后的背包血量或上限已变化");
                    stock = hp < target ? await fight.ReadPressureInventoryAsync(ct) : new Dictionary<uint, int>();
                    medicine = PressurePotions.ForBagTargetFrom(hp, target, current.BagMaxHp.Value, stock);
                }
                if (medicine is null)
                    throw new InvalidOperationException($"背包{hp}血，目标{target}血，无法用HP药剂精确补齐（每只最多压1场）");
                await EnsurePressureHpStockAsync(fight, medicine, ct);
                // 逐只补完再处理下一只；后续目标失败不能跳过前一只已压低目标的用药。
                foreach (var potion in medicine)
                {
                    ct.ThrowIfCancellationRequested();
                    var before = await fight.ReadPressureBagPetAsync(pet);
                    if (before.BagHp != hp || before.BagMaxHp != current.BagMaxHp || before.BagMaxHp is not > 0)
                        throw new InvalidOperationException("用药前的背包血量或上限已变化");
                    int expected = PressurePotions.AfterPotion(hp, before.BagMaxHp.Value, potion);
                    if (expected > target)
                        throw new InvalidOperationException("本次药剂会超过背包目标，已停止");
                    SetStatus($"自定义压血 · {name} · 使用{potion.Name}");
                    await fight.ApplyBagAsync(new PlanOp(PlanAction.BagItem, pet.Slot, pet.Species,
                        potion.ItemId, CatchTime: pet.CatchTime), ct, expectedBagHp: hp);
                    var actual = (await fight.ReadPressureBagPetAsync(pet)).BagHp;
                    if (actual != expected)
                        throw new InvalidOperationException($"用药后读到 {actual?.ToString() ?? "未知"} HP，预期 {expected} HP");
                    LogB($"custom pressure potion slot={pet.Slot} item=0x{potion.ItemId:X8} bagHp={hp}->{actual.Value} targetBag={target}");
                    hp = actual.Value;
                }
                if (hp != target) throw new InvalidOperationException("背包血量未达到目标");
                summary.Add(selection.TargetHp == 0 ? $"{name} · 背包0血 ✓"
                    : $"{name} · 背包{hp}血／对局目标{selection.TargetHp}（守护+{guardianHp}）✓");
            }
            catch (InvalidOperationException ex)
            {
                summary.Add($"{name} · {ex.Message}，已停止");
                return (string.Join("\n", summary), false);
            }
        }
        ct.ThrowIfCancellationRequested();
        await fight.ReadPressureBagPetAsync(selected[0].Pet);
        var final = CustomPlanTeam();
        if (!fight.Connected || !fight.CanManageBag || selected.Any(s => !final.Any(p =>
            p.Slot == s.Pet.Slot && SamePressurePet(p, s.Pet) && p.BagHp == bagTargets[s.Pet.Slot])))
            return (string.Join("\n", summary) + "\n最终背包精力核对不符，请检查宠物。", false);
        return (string.Join("\n", summary), true);
    }

    private static bool SamePressurePet(TeamPet a, TeamPet b) =>
        a.Species == b.Species && a.CatchTime == b.CatchTime;

    internal static bool SamePlanRoster(TeamPet[] a, TeamPet[] b) =>
        a.Length == b.Length && a.Zip(b).All(pair =>
            pair.First.Slot == pair.Second.Slot && SamePressurePet(pair.First, pair.Second));

    private async Task<string> RunCustomBattleAsync(string title,
        Func<CustomPveBattle, CancellationToken, Task<(string Message, bool Ok)>> run,
        ushort? theaterDestination = null, bool toolbarPressure = false, bool requireDestination = false,
        (BattleWatcher Source, uint Account, int Hp)? pressureGuardian = null, bool pauseVipRecovery = false)
    {
        if (!await EnsureIntimacyTeamReadyAsync(title)) return "未能同步培养后的队伍数据。";
        if (_routineBusy || Replaying || _teamCts is not null ||
            _battle is not { CanInject: true, InBattle: false, MyUin: not 0, MatchRequestAt: 0 } battle)
        {
            const string reason = "请进入游戏场景，等当前对局和例程结束后再执行。";
            SetStatus(title + " · " + reason);
            return reason;
        }
        if (pressureGuardian is { } guardian)
        {
            _pressureGuardianChecking = true;
            try
            {
                // 在任何例程发令权、换宠、卸血脉、压低或用药之前再新读一次，守护升级/切换不套旧目标。
                if (!ReferenceEquals(battle, guardian.Source) || battle.MyUin != guardian.Account
                    || await ReadPressureGuardianHpAsync(battle) != guardian.Hp)
                {
                    const string reason = "守护加血已变化或未读到，请重新打开自定义压血。";
                    SetStatus(title + " · " + reason);
                    return reason;
                }
            }
            finally { _pressureGuardianChecking = false; }
            if (_routineBusy || Replaying || _teamCts is not null || !ReferenceEquals(_battle, battle)
                || battle.MyUin != guardian.Account || !battle.CanInject || battle.InBattle || battle.MatchRequestAt != 0)
                return "当前状态已变化，请脱战后重新打开自定义压血。";
        }
        using var cts = new CancellationTokenSource();
        using var presentation = BeginRoutinePresentation(true, theaterDestination.HasValue && !toolbarPressure, cts);
        using var lease = battle.TakeRoutineBattleLease();
        var recovery = theaterDestination.HasValue || pauseVipRecovery ? new RoutineVipPause(this, battle) : null;
        // 自定义压血逐场确认结算和背包。动作超时与服务端限频由各自的闸门处理。
        using var fight = new CustomPveBattle(this, battle,
            toolbarPressure ? EnergySuppressPlan.CycleGapMs :
                theaterDestination.HasValue ? 0 : CustomPveBattle.OpenGapMs,
            pressure: theaterDestination.HasValue);
        ushort initialScene = battle.Scene;
        bool moved = false;
        string message = "已停止。";
        bool ok = false;
        try
        {
            CheckPressureCooldown(battle.MyUin);
            if (toolbarPressure && !await ClearStuckBattleIfAny(title)) return "服务端上一场对局尚未结束。";
            if (recovery is not null) await recovery.PauseAsync();
            bool fresh = await RequestPetBagAsync(battle);
            if (!fresh && theaterDestination.HasValue && _theaterFree && fight.Connected &&
                initialScene != TheaterSceneId && battle.Scene == TheaterSceneId)
            {
                // 刚启动时可能仍有一条已经发送的进剧院请求。
                initialScene = TheaterSceneId;
                fresh = await RequestPetBagAsync(battle);
            }
            if (!fresh || !fight.Connected)
                throw new InvalidOperationException("未能核实当前背包，请刷新后重试");
            if (theaterDestination.HasValue && battle.Scene == TheaterSceneId)
                initialScene = TheaterSceneId;
            if ((initialScene == TheaterSceneId || requireDestination) &&
                theaterDestination is ushort destination && initialScene != destination)
            {
                if (battle.InBattle || battle.MatchRequestAt != 0)
                    throw new InvalidOperationException("当前正在匹配或战斗");
                cts.Token.ThrowIfCancellationRequested();
                moved = true;
                if (!await JumpToAsync(destination, CancellationToken.None))
                    throw new InvalidOperationException("未能切到压血场景");
            }
            (message, ok) = await run(fight, cts.Token);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { message = ex.Message; }
        finally
        {
            try
            {
                try { await fight.CloseAsync(); }
                catch (Exception ex)
                {
                    if (!message.EndsWith(ex.Message, StringComparison.Ordinal)) message += "\n" + ex.Message;
                    ok = false;
                }
                try
                {
                    if (moved && fight.Connected && !battle.InBattle && battle.MatchRequestAt == 0 && !battle.ServerBattleStuck
                        && !await JumpToAsync(initialScene, CancellationToken.None))
                        throw new InvalidOperationException("没有收到切场回包");
                }
                catch (Exception ex) { message += "\n返回原场景失败：" + ex.Message; ok = false; }
                if (recovery is not null && await recovery.RestoreAsync() is { } warning)
                {
                    message += "\n" + warning;
                    ok = false;
                }
            }
            finally { presentation.Dispose(); }
        }
        LogB($"{title} ok={ok} {message.Replace('\n', ' ')}");
        if (!IsDisposed && !Disposing)
        {
            SetStatus(title + " · " + message.Split('\n')[0]);
            ShowDonePopup("天机 · " + title, message, ok);
        }
        return message.Replace('\n', ' ');
    }

    private void CheckPressureCooldown(uint account)
    {
        long remaining = _pressureRetryAfter - Environment.TickCount64;
        if (_pressureCooldownAccount == account && remaining > 0)
            throw new InvalidOperationException($"服务端要求暂缓开战，约 {(remaining + 999) / 1000} 秒后再试。");
    }

    private sealed class CustomPveBattle : IDisposable
    {
        private const uint Serial = 0x4D58465A;
        public const int OpenGapMs = 0; // 收齐脱战和新背包即可继续，不固定等12秒；服务端限频另行遵守。
        private readonly GameForm host;
        private readonly BattleWatcher battle;
        private readonly uint _uin;
        private readonly object? _ticket;
        private readonly int _loadRequest, _room;
        private readonly int _openGapMs;
        private readonly bool _pressure;
        private long _openedAt;
        private uint _rival;
        private bool _escapeSent;
        private bool _finished;
        private uint _finishCode;
        private int _pressureReserve;
        private TeamPet[]? _planRoster;
        private TeamPet[]? _pendingPlanRoster;
        private volatile uint _mutedRival;
        private volatile bool _unexpectedStart;

        public CustomPveBattle(GameForm host, BattleWatcher battle, int openGapMs, bool pressure)
        {
            this.host = host;
            this.battle = battle;
            _uin = battle.MyUin;
            _ticket = host._ticket; _loadRequest = host._loadGameRequest; _room = battle.Room;
            _openGapMs = openGapMs;
            _pressure = pressure;
            battle.FrameIn += KeepOtherStartsVisible;
        }

        public void Dispose()
        {
            battle.FrameIn -= KeepOtherStartsVisible;
            if (_mutedRival != 0) battle.MuteRoutineBattle(false, tail: false);
        }

        // FrameIn 先于转发给 Flash。只有本次请求的野怪场使用例程静音。
        private void KeepOtherStartsVisible(Adf.Frame frame)
        {
            if (frame.Head.CmdId != CombatCodec.TReqStart) return;
            try
            {
                var start = CombatCodec.DecodeStartResponse(frame.Body);
                if (start.Code.Code != 0) return;
                if (_mutedRival != 0 && start.CombatType is 1 or 2 && start.RivalInfo.Id == _mutedRival) return;
            }
            catch (CombatDecodeException) { }
            _unexpectedStart = true;
            _mutedRival = 0;
            battle.MuteRoutineBattle(false, tail: false);
        }

        public bool Connected => !host.IsDisposed && !host.Disposing && ReferenceEquals(host._battle, battle)
            && ReferenceEquals(host._ticket, _ticket) && host._loadGameRequest == _loadRequest && battle.Room == _room
            && battle.CanInject && battle.MyUin == _uin;

        public BattleWatcher Watcher => battle;
        public bool CanManageBag => BagIdle;

        private bool SameBattle => Connected && _openedAt != 0 && battle.BattleStartedAt == _openedAt
            && battle.LastRivalId == _rival;
        private bool OwnBattle => SameBattle && !_unexpectedStart && battle.InBattle &&
            RoutineAutoEscape.MayEscape(battle.CurrentBattleByRoutine, battle.CurrentCombatType);

        public BattleState State => SameBattle && battle.Snapshot is { } snapshot
            && snapshot.CapturedAtMs >= _openedAt && snapshot.State.MyUin == _uin
            ? snapshot.State : throw new InvalidOperationException("没有收到本场战斗的队伍数据");

        public SpiritState Pet(int slot, int species)
        {
            var pet = State.MySpirits.FirstOrDefault(s => s.Index == slot);
            if (pet is null || (species > 0 && pet.Id != species))
                throw new InvalidOperationException($"{slot} 号位宠物与方案不符");
            return pet;
        }

        public async Task StartAsync(uint rival, CancellationToken ct, TeamPet? pressureLead = null)
        {
            if (!Connected || _unexpectedStart || battle.InBattle || battle.MatchRequestAt != 0 || battle.ServerBattleStuck)
                throw new InvalidOperationException("当前连接或对局状态不允许开战");
            long gap = Math.Max(host._lastCustomBattleRequest, battle.LastStartReplyAt) + _openGapMs - Environment.TickCount64;
            if (gap > 0)
            {
                host.SetStatus($"正在等待下一场开战保护间隔（约 {(gap + 999) / 1000} 秒）");
                await Task.Delay((int)gap, ct);
            }
            if (pressureLead is not null) await ReadPressureLeadAsync(pressureLead);
            if (_planRoster is not null && (!await host.RequestPetBagAsync(battle) ||
                !SamePlanRoster(host.CustomPlanTeam(), _planRoster)))
                throw new InvalidOperationException("开战前背包顺序已变化");
            ct.ThrowIfCancellationRequested();
            if (!Connected || _unexpectedStart || battle.InBattle || battle.MatchRequestAt != 0 || battle.ServerBattleStuck)
                throw new InvalidOperationException("等待开战期间对局状态已变化");
            host.CheckPressureCooldown(_uin);
            if (_pressure)
            {
                host.CheckPressureCooldown(_uin);
                if (battle.Scene == TheaterSceneId)
                    throw new InvalidOperationException("服务端仍在大剧院，已停止开战请求");
            }
            long lastReply = battle.LastStartReplyAt;
            long version = battle.SnapshotVersion;
            _openedAt = 0;
            _rival = rival;
            _escapeSent = _finished = false;
            _finishCode = 0;
            _pressureReserve = 0;
            host._lastCustomBattleRequest = Environment.TickCount64;
            _mutedRival = rival;
            battle.MuteRoutineBattle(true);
            if (!battle.InjectRoutine(CombatCodec.TReqStart, CombatCodec.EncodeReqStart(2, rival)))
                throw new InvalidOperationException("开战请求发送失败");
            // 开战已发出，先确认服务端有没有开局，才能安全处理取消。
            await WaitAsync(() => battle.LastStartReplyAt != lastReply, "开战没有回包，等待游戏确认当前对局后再试");
            if (battle.LastStartCode != 0)
            {
                if (RoutineThrottle.IsBusyMessage(battle.LastStartMessage))
                {
                    int seconds = RoutineThrottle.DelayFor(0, battle.LastStartMessage) / 1000;
                    if (seconds > 0)
                    {
                        host._pressureCooldownAccount = _uin;
                        host._pressureRetryAfter = Environment.TickCount64 + (long)seconds * 1000;
                    }
                }
                throw new InvalidOperationException(battle.LastStartMessage.Length > 0
                    ? battle.LastStartMessage : $"服务器拒绝开战（0x{battle.LastStartCode:X}）");
            }
            await WaitAsync(() => battle.InBattle && battle.SnapshotVersion > version, "未收到本场战斗快照");
            _openedAt = battle.BattleStartedAt;
            if (!OwnBattle) throw new InvalidOperationException("收到的对局与本次 NPC 开战不符，已停止");

            int code;
            var reply = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            void OnReady(Adf.Frame frame)
            {
                if (frame.Head.CmdId == CombatCodec.TResLoad && frame.Body.Length >= 4)
                    reply.TrySetResult(BinaryPrimitives.ReadInt32BigEndian(frame.Body));
            }
            battle.FrameIn += OnReady;
            try
            {
                long readyAcks = battle.ReadyAcks;
                Send(CombatCodec.TResLoad, CombatCodec.EncodeResLoad(true));
                await WaitAsync(() => reply.Task.IsCompleted && battle.ReadyAcks != readyAcks,
                    "就绪没有回包");
                code = await reply.Task;
            }
            finally { battle.FrameIn -= OnReady; }
            if (code != 0) throw new InvalidOperationException($"服务端拒绝就绪（0x{code:X}）");
            ct.ThrowIfCancellationRequested();
        }

        public async Task SwitchAsync(int slot, int species, CancellationToken ct)
        {
            if (!OwnBattle || Pet(slot, species).Hp == 0)
                throw new InvalidOperationException($"{slot} 号位无法上场");
            if (State.MyActiveIndex == slot) return;
            await ActAsync(2, (uint)slot, "换宠", ct);
            if (State.MyActiveIndex != slot)
                throw new InvalidOperationException($"服务端未确认换到 {slot} 号位");
        }

        public Task<FightResult?> UseSkillAsync(int slot, int species, ushort skill, CancellationToken ct)
        {
            var pet = RequireActive(slot, species);
            int index = Array.IndexOf(pet.SkillIds, skill);
            if (index < 0 || (pet.PpKnown && pet.Pps[index] == 0))
                throw new InvalidOperationException($"{slot} 号位技能未装备或 PP 已耗尽");
            return ActAsync(1, skill, "出招", ct);
        }

        public Task UsePotionAsync(int slot, int species, uint medicine, CancellationToken ct)
        {
            RequireActive(slot, species);
            return ActAsync(3, medicine, "回合用药", ct);
        }

        public void ConfirmFinished(uint expected)
        {
            if (!_finished || _finishCode != expected)
                throw new InvalidOperationException("本场结算与录制时不同，方案已停止");
        }

        private bool BagIdle => Connected && !_unexpectedStart && !battle.InBattle &&
            battle.MatchRequestAt == 0 && !battle.ServerBattleStuck;

        private void RequireBagIdle()
        {
            if (!BagIdle)
                throw new InvalidOperationException("当前对局状态不允许执行背包操作");
        }

        public async Task ApplyBagAsync(PlanOp op, CancellationToken ct, uint otherCatchTime = 0, int? expectedBagHp = null,
            IReadOnlyList<TeamSkill>? expectedBagSkills = null)
        {
            ct.ThrowIfCancellationRequested();
            RequireBagIdle();
            if (!await host.RequestPetBagAsync(battle)) throw new InvalidOperationException("未能核对背包宠物");
            var team = host.CustomPlanTeam();
            var pet = team.FirstOrDefault(p => p.Slot == op.Slot && p.Species == op.Species);
            if (pet is null || (op.CatchTime != 0 && pet.CatchTime != op.CatchTime))
                throw new InvalidOperationException($"背包 {op.Slot} 号位宠物与方案不符");
            if (expectedBagHp.HasValue && pet.BagHp != expectedBagHp.Value)
                throw new InvalidOperationException("用药前血量已变化");
            if (expectedBagSkills is not null && !pet.Skills.SequenceEqual(expectedBagSkills))
                throw new InvalidOperationException("用药前技能或PP已变化");
            var link = new BattleTeamLink(battle);
            switch (op.Action)
            {
                case PlanAction.BagSkill:
                {
                    if (!BagSkillWire.MatchesBefore(op, pet))
                        throw new InvalidOperationException("换技能前的宠物实例、技能位置或原技能已变化");
                    // 发送后即保留恢复意图；回执超时也不能假定服务端没有换成功。
                    _pendingSkillChanges[(op.Species, op.CatchTime, op.SkillSlot)] = op;
                    var reply = await SendBagAsync(link, BagSkillWire.Command, BagSkillWire.Encode(op), 0, ct);
                    if (!BagSkillWire.ConfirmsReply(op, reply) || !await host.RequestPetBagAsync(battle) ||
                        !BagSkillWire.MatchesAfter(op, host.CustomPlanTeam()))
                        throw new InvalidOperationException("未确认换技能成功或目标技能PP不符，已停止");
                    break;
                }
                case PlanAction.BagItem:
                {
                    var body = CustomPlanWire.EncodeBagItem(op);
                    var reply = await SendBagAsync(link, CombatCodec.TSpiritUseItem, body, 0, ct);
                    if (!CustomPlanWire.ConfirmsBagItem(op, reply))
                        throw new InvalidOperationException("未确认背包用药成功，已停止");
                    if (expectedBagHp.HasValue && reply is { Length: 118 } &&
                        !CustomPlanWire.ConfirmsBagItemInstance(op, reply))
                        throw new InvalidOperationException("用药回包中的实际宠物与本次目标不符");
                    break;
                }
                case PlanAction.BagSwap:
                {
                    if (otherCatchTime == 0) otherCatchTime = op.OtherCatchTime;
                    var other = team.FirstOrDefault(p => p.Slot == (int)op.Value && p.Species == op.Extra &&
                        (otherCatchTime == 0 || p.CatchTime == otherCatchTime));
                    if (other is null) throw new InvalidOperationException("背包换位的目标宠物不符");
                    if (_planRoster is not null)
                    {
                        if (!SamePlanRoster(team, _planRoster)) throw new InvalidOperationException("执行期间背包顺序已变化");
                        _pendingPlanRoster = team.Select(p => p.Slot == pet.Slot ? p with { Slot = other.Slot }
                            : p.Slot == other.Slot ? p with { Slot = pet.Slot } : p).OrderBy(p => p.Slot).ToArray();
                    }
                    var body = CombatCodec.EncodeSwapSpirits((byte)(pet.Slot - 1), (byte)(other.Slot - 1));
                    var reply = await SendBagAsync(link, CombatCodec.TSwapSpirits, body, 0, ct);
                    if (reply is null || !CustomPlanWire.ConfirmsBagSwap(op, TeamSnapshotCodec.Parse(reply)) ||
                        !await host.RequestPetBagAsync(battle))
                        throw new InvalidOperationException("未确认背包换位成功，已停止");
                    var after = host.CustomPlanTeam();
                    if (!after.Any(p => p.Slot == other.Slot && p.Species == pet.Species && p.CatchTime == pet.CatchTime) ||
                        !after.Any(p => p.Slot == pet.Slot && p.Species == other.Species && p.CatchTime == other.CatchTime))
                        throw new InvalidOperationException("换位后的宠物与方案不符");
                    if (_pendingPlanRoster is not null)
                    {
                        if (!SamePlanRoster(after, _pendingPlanRoster)) throw new InvalidOperationException("换位后的背包顺序异常");
                        _planRoster = after;
                        _pendingPlanRoster = null;
                    }
                    break;
                }
                case PlanAction.Equip:
                case PlanAction.Unequip:
                    await ApplyEquipAsync(link, pet, op, ct);
                    break;
                case PlanAction.Blood:
                {
                    var client = host.SpiritClient(expectedUin: _uin);
                    if (client is null || !await client.ChangeBloodGiftAsync(_uin, pet.Slot, op.Value,
                        () => BagIdle && host.CustomPlanTeam().Any(p => p.Slot == pet.Slot && p.CatchTime == pet.CatchTime
                            && p.Species == pet.Species), ct))
                        throw new InvalidOperationException("未确认血脉操作成功，已停止");
                    break;
                }
            }
        }

        private readonly Dictionary<(int Species, uint CatchTime, byte SkillSlot), ushort> _skillOriginals = new();
        private readonly Dictionary<(int Species, uint CatchTime, byte SkillSlot), PlanOp> _pendingSkillChanges = new();

        public void TrackPlanSkillRestores(PlanOp[] ops)
        {
            // 仅对有成对还原步骤的方案兜底；单向配置操作仍保留其最终结果。
            foreach (var group in ops.Where(op => op.Action == PlanAction.BagSkill)
                .GroupBy(op => (op.Species, op.CatchTime, op.SkillSlot)))
            {
                var first = group.First();
                if (group.Count() > 1 && group.Last().Value == first.Extra)
                    _skillOriginals[group.Key] = (ushort)first.Extra;
            }
        }

        public async Task RestorePlanSkillsAsync()
        {
            if (_skillOriginals.Count == 0 || _pendingSkillChanges.Count == 0) return;
            RequireBagIdle();
            if (!await host.RequestPetBagAsync(battle)) throw new InvalidOperationException("未收到恢复技能所需的背包数据");
            foreach (var entry in _skillOriginals)
            {
                if (!_pendingSkillChanges.TryGetValue(entry.Key, out var last)) continue;
                var pet = host.CustomPlanTeam().FirstOrDefault(p => p.Species == entry.Key.Species &&
                    p.CatchTime == entry.Key.CatchTime);
                if (pet is null || entry.Key.SkillSlot > pet.Skills.Count)
                    throw new InvalidOperationException("恢复技能的宠物实例已变化");
                ushort current = pet.Skills[entry.Key.SkillSlot - 1].Id;
                if (current == entry.Value) continue;
                if (current != last.Value && current != last.Extra)
                    throw new InvalidOperationException("技能发生了额外更改，请手动检查后还原");
                await ApplyBagAsync(new PlanOp(PlanAction.BagSkill, pet.Slot, pet.Species, entry.Value,
                    current, pet.CatchTime, SkillSlot: entry.Key.SkillSlot), CancellationToken.None);
            }
        }

        public void TrackPlanRoster(TeamPet[] roster)
        {
            if (roster.Any(p => p.CatchTime == 0) ||
                roster.Select(p => (p.Species, p.CatchTime)).Distinct().Count() != roster.Length)
                throw new InvalidOperationException("无法确认换位后要归位的宠物实例");
            _planRoster = roster;
        }

        public async Task ArrangePlanRosterAsync(TeamPet[] desired, CancellationToken ct)
        {
            foreach (var want in desired)
            {
                ct.ThrowIfCancellationRequested();
                var current = _planRoster!;
                var atSlot = current.Single(p => p.Slot == want.Slot);
                if (SamePressurePet(atSlot, want)) continue;
                var from = current.Single(p => SamePressurePet(p, want));
                await ApplyBagAsync(new PlanOp(PlanAction.BagSwap, from.Slot, from.Species, (uint)want.Slot,
                    (uint)atSlot.Species, from.CatchTime, OtherCatchTime: atSlot.CatchTime), CancellationToken.None);
            }
        }

        public async Task RestorePlanRosterAsync(TeamPet[] original)
        {
            RequireBagIdle();
            if (!await host.RequestPetBagAsync(battle)) throw new InvalidOperationException("未收到背包顺序");
            var current = host.CustomPlanTeam();
            if (SamePlanRoster(current, original)) return;
            if ((_planRoster is null || !SamePlanRoster(current, _planRoster)) &&
                (_pendingPlanRoster is null || !SamePlanRoster(current, _pendingPlanRoster)))
                throw new InvalidOperationException("背包顺序发生了额外变化，请检查宠物位置");
            _planRoster = current;
            _pendingPlanRoster = null;
            await ArrangePlanRosterAsync(original, CancellationToken.None);
        }

        public async Task<Dictionary<uint, int>> ReadPressureInventoryAsync(CancellationToken ct)
        {
            var link = new BattleTeamLink(battle);
            var reply = await SendBagAsync(link, PressurePotions.InventoryCommand, new byte[] { 1, 0 }, 0, ct);
            return PressurePotions.ReadInventory(reply) ?? throw new InvalidOperationException("未能确认背包药剂库存");
        }

        public async Task<TeamPet> ReadPressureBagPetAsync(TeamPet expected)
        {
            RequireBagIdle();
            if (!await host.RequestPetBagAsync(battle)) throw new InvalidOperationException("未能读取背包血量");
            return host.CustomPlanTeam().FirstOrDefault(p => p.Slot == expected.Slot && SamePressurePet(p, expected))
                ?? throw new InvalidOperationException($"{expected.Slot} 号位宠物已变化");
        }

        private async Task ReadPressureLeadAsync(TeamPet pet)
        {
            RequireBagIdle();
            if (!await host.RequestPetBagAsync(battle) ||
                !host.CustomPlanTeam().Any(p => p.Slot == 1 && SamePressurePet(p, pet)))
                throw new InvalidOperationException("服务端未确认勾选的宠物在首发，已停止压血");
        }

        public async Task RestorePressureLeadAsync(TeamPet pet, TeamPet originalLead, TeamPet[] original)
        {
            if (!BagIdle || !await host.RequestPetBagAsync(battle))
                throw new InvalidOperationException("未能确认脱战或背包状态，请检查宠物顺序");
            var current = host.CustomPlanTeam();
            bool Matches(bool swapped) => current.Length == original.Length && original.All(want =>
            {
                int slot = !swapped ? want.Slot : want.Slot == 1 ? pet.Slot : want.Slot == pet.Slot ? 1 : want.Slot;
                return current.Any(p => p.Slot == slot && SamePressurePet(p, want));
            });
            if (Matches(false)) return;
            if (!Matches(true)) throw new InvalidOperationException("阵容已变化，请检查宠物顺序");
            await ApplyBagAsync(new PlanOp(PlanAction.BagSwap, 1, pet.Species, (uint)pet.Slot,
                (uint)originalLead.Species, pet.CatchTime), CancellationToken.None, originalLead.CatchTime);
        }

        public async Task PressLeadAsync(int species, CancellationToken ct)
        {
            RequireActive(1, species);
            var before = State.MySpirits.Where(p => p.Index != 1).ToDictionary(p => p.Index, p => p.Hp);
            _pressureReserve = FindPressureReserve();
            if (_pressureReserve == 0)
                throw new InvalidOperationException("压血需要一只存活替补用于脱战");
            // mx_pressure2/mx_pressure3：首发承受本回合攻击，替补只用于逃跑。
            await ActAsync(2, (uint)_pressureReserve, "压血", ct);
            if (State.MySpirits.Any(p => p.Index != 1 && before.TryGetValue(p.Index, out var hp) && p.Hp < hp))
                throw new InvalidOperationException("服务端结算显示替补掉血，已停止压血");
        }

        public async Task ClosePressureAsync(bool recover = false)
        {
            if (_openedAt == 0 || _finished) return;
            if (recover && ConfirmPressureEnd()) return;
            if (!OwnBattle || _escapeSent) throw new InvalidOperationException("未确认本场已结束");
            _escapeSent = true;
            try
            {
                if (State.MyActiveIndex == 1 && State.MyActive?.Hp == 0)
                {
                    int reserve = _pressureReserve != 0 ? _pressureReserve : FindPressureReserve();
                    if (reserve != 0) await SwitchAsync(reserve, 0, CancellationToken.None);
                }
                await ActAsync(4, 0, "压血脱战", CancellationToken.None, allowBlockedEscape: true);
                if (!_finished) throw new InvalidOperationException("服务端未确认压血脱战");
            }
            catch (InvalidOperationException ex) when (recover && SameBattle && !_unexpectedStart)
            {
                LogB($"yajingli close recovery opened={_openedAt}: {ex.Message}");
                if (OwnBattle)
                    await host.RoutineEscapeOrSkip("压精力收尾", _pressureReserve);
                if (!ConfirmPressureEnd())
                    throw new InvalidOperationException("服务端未确认脱战，暂时无法打开背包。请等对局结束后再试。", ex);
            }
        }

        private bool ConfirmPressureEnd()
        {
            if (!SameBattle || battle.InBattle || battle.SettledRoutineBattle != _openedAt) return false;
            _finished = true;
            _mutedRival = 0;
            battle.MuteRoutineBattle(false);
            return true;
        }

        private int FindPressureReserve() => State.MySpirits.Where(p => p.Index != 1 && p.Hp > 0)
            .OrderBy(p => p.Index).FirstOrDefault()?.Index ?? 0;

        private async Task ApplyEquipAsync(BattleTeamLink link, TeamPet pet, PlanOp op, CancellationToken ct)
        {
            RequireBagIdle();
            var runner = new EquipRunner(link);
            var list = await runner.ListAsync(ct);
            var equip = list?.FirstOrDefault(e => e.ServerId == op.Value && e.Uid == op.Extra);
            bool wear = op.Action == PlanAction.Equip;
            if (equip is null)
                throw new InvalidOperationException("找不到方案中的装备实例");
            bool wornByTarget = equip.WornBy(pet.Species, pet.CatchTime);
            if (wear ? wornByTarget : !equip.Worn) return;
            if (wear ? equip.Worn : !wornByTarget)
                throw new InvalidOperationException("装备实例或当前穿戴者与方案不符");
            var body = wear ? EquipWire.WearBody(equip, pet.Slot - 1, pet.Species, pet.CatchTime) : EquipWire.TakeOffBody(equip);
            await SendBagAsync(link, wear ? EquipWire.CmdWear : EquipWire.CmdTakeOff, body, TeamWire.SerialMxpb, ct);
            RequireBagIdle();
            var updated = await runner.ListAsync(ct);
            if (updated?.FirstOrDefault(e => e.ServerId == op.Value && e.Uid == op.Extra) is not { } changed ||
                (wear ? !changed.WornBy(pet.Species, pet.CatchTime) : changed.Worn))
                throw new InvalidOperationException("未确认装备操作成功，已停止");
        }

        private async Task<byte[]?> SendBagAsync(BattleTeamLink link, uint cmd, byte[] body, uint serial, CancellationToken ct)
        {
            RequireBagIdle();
            using var waitCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var reply = link.WaitAsync(new[] { cmd }, 1500, waitCts.Token,
                cmd == BagSkillWire.Command ? head => head.Uin == _uin && head.Serial == serial : null);
            if (battle.InjectCustomPlanBag(cmd, body, serial)) return await reply;
            waitCts.Cancel();
            try { await reply; } catch (OperationCanceledException) { }
            throw new InvalidOperationException("背包操作发送失败");
        }

        private SpiritState RequireActive(int slot, int species)
        {
            if (!OwnBattle || State.MyActiveIndex != slot || Pet(slot, species).Hp == 0)
                throw new InvalidOperationException($"{slot} 号位没有在本场出战");
            return Pet(slot, species);
        }

        private async Task<FightResult?> ActAsync(byte type, uint value, string name, CancellationToken ct, bool allowBlockedEscape = false)
        {
            ct.ThrowIfCancellationRequested();
            if (!OwnBattle || State.MyActiveIndex is < 1 or > 6 || (!State.Bar.Allows(type) && !(type == 4 && allowBlockedEscape)))
                throw new InvalidOperationException($"当前战斗状态无法{name}");
            long version = battle.SnapshotVersion;
            uint roundBefore = State.Round;
            bool replacingFainted = type == 2 && State.MyActive?.Hp == 0;
            int nextReady = 0;
            var reply = new TaskCompletionSource<(int Code, uint Round, uint Finished, FightResult? Result)>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            void OnAction(Adf.Frame frame)
            {
                if (frame.Head.CmdId == CombatCodec.TReqFight && frame.Body.Length >= 4)
                {
                    int code = BinaryPrimitives.ReadInt32BigEndian(frame.Body);
                    if (code != 0) reply.TrySetResult((code, 0, 0, null));
                }
                if (frame.Head.CmdId == CombatCodec.TResFight)
                {
                    try
                    {
                        var result = CombatCodec.DecodeFightResult(frame.Body);
                        if (result.CombatResInfo is { } end && (result.Round > roundBefore || end.Finished != 0))
                            reply.TrySetResult((0, result.Round, end.Finished, result));
                    }
                    catch (CombatDecodeException) { }
                }
                if (replacingFainted && frame.Head.CmdId == CombatCodec.TResCs)
                {
                    try
                    {
                        var replacement = CombatCodec.DecodeReplaceSpirit(frame.Body);
                        if (replacement.Id == _uin && replacement.NewIndex == value) reply.TrySetResult((0, roundBefore, 0, null));
                    }
                    catch (CombatDecodeException) { }
                }
                if (frame.Head.CmdId == CombatCodec.TReqAllMvend && frame.Body.Length >= 4 && reply.Task.IsCompleted)
                    Volatile.Write(ref nextReady, 1);
            }
            battle.FrameIn += OnAction;
            try
            {
                Send(CombatCodec.TReqFight, CombatCodec.EncodeReqFight(type, (byte)State.MyActiveIndex, value));
                Send(CombatCodec.TReqMvend, CombatCodec.EncodeMovieEnd());
                await WaitAsync(() => reply.Task.IsCompleted &&
                    (reply.Task.Result.Code != 0 || (battle.Snapshot is { } snapshot && snapshot.Version > version
                        && snapshot.State.Round == reply.Task.Result.Round
                        && (reply.Task.Result.Finished != 0 ? !snapshot.InBattle
                            : (replacingFainted && snapshot.State.MyActiveIndex == value)
                                || Volatile.Read(ref nextReady) != 0))),
                    $"{name}后 {RoutineAutoEscape.SilentMs / 1000} 秒未收到完整结算或下一回合就绪，已停止");
                var response = await reply.Task;
                if (response.Code != 0)
                    throw new InvalidOperationException($"{name}被服务端拒绝（0x{response.Code:X}）");
                if (!SameBattle || (battle.InBattle && !OwnBattle))
                    throw new InvalidOperationException("对局已变化，已停止");
                _finishCode = response.Finished;
                _finished = response.Finished != 0 && !battle.InBattle;
                if (_finished)
                {
                    _mutedRival = 0;
                    battle.MuteRoutineBattle(false);
                }
                ct.ThrowIfCancellationRequested();
                return response.Result;
            }
            finally { battle.FrameIn -= OnAction; }
        }

        public async Task CloseAsync()
        {
            if (_openedAt == 0 || _finished) return;
            if (!OwnBattle || _escapeSent)
                throw new InvalidOperationException("未确认本场已结束");
            _escapeSent = true;
            await ActAsync(4, 0, "脱战", CancellationToken.None);
            if (!_finished || _finishCode != 3)
                throw new InvalidOperationException("服务端未确认脱战，已停止");
        }

        public async Task CloseOneHpAsync()
        {
            if (_openedAt == 0 || _finished) return;
            if (OwnBattle && State.MyActive?.Hp == 0)
            {
                var live = State.MySpirits.Where(p => p.Hp > 0).OrderBy(p => p.Index).FirstOrDefault();
                if (live is not null) await SwitchAsync(live.Index, (int)live.Id, CancellationToken.None);
            }
            await CloseAsync();
        }

        private void Send(uint cmd, byte[] body)
        {
            if (!OwnBattle || !battle.InjectRoutine(cmd, body, Serial))
                throw new InvalidOperationException($"当前对局无法发送 0x{cmd:X6}");
        }

        private async Task WaitAsync(Func<bool> done, string timeout)
        {
            long end = Environment.TickCount64 + RoutineAutoEscape.SilentMs;
            while (!done())
            {
                if (!Connected || _unexpectedStart) throw new InvalidOperationException("游戏连接或对局已变化，已停止");
                if (Environment.TickCount64 >= end) throw new InvalidOperationException(timeout);
                await Task.Delay(15);
            }
        }
    }
}
