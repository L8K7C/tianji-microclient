using Tianji.Core;
using Tianji.Core.Combat;
using Tianji.Core.Pet;
using Tianji.Core.Sniff;

namespace Tianji.UI;

/// <summary>
/// 宠物助手 → 阵容管理。方案存档见 Core/Pet/TeamPlan.cs（TeamPlanStore，只使用天机自己的账号目录）；
/// 入库/带宠封包与流程见 TeamWire / TeamCarryRunner。战斗中一律拒绝（AGENTS.md §1）。
/// </summary>
public sealed partial class GameForm
{
    private TeamPlanStore? _teamStore;
    private uint _teamStoreUin;
    private readonly TeamOperationSlot _teamOperations = new();
    // 旧入口仍按是否有占用决定能否换房或并发操作，只有持有者退出 using 才能释放。
    private TeamOperationSlot.Lease? _teamCts => _teamOperations.Current;
    private TeamOperationSlot.Lease? TryBeginTeamOperation() =>
        _windowRefreshStopped || IsDisposed || Disposing || _loginMode ? null : _teamOperations.TryBegin();

    private void CancelTeamOperation()
    {
        try { _teamOperations.Cancel(); }
        catch (Exception ex) when (ex is ObjectDisposedException or AggregateException)
        { Trace("team cancel " + ex.GetType().Name); }
    }

    private readonly record struct TeamView(int Login, int Load, long Scene, uint Account);
    private TeamView CaptureTeamView(BattleWatcher battle) =>
        new(_loginAttemptGeneration, _loadGameRequest, battle.SceneRevision, battle.MyUin);

    private bool IsCurrentTeamView(BattleWatcher battle, TeamView view) =>
        !_windowRefreshStopped && !IsDisposed && !Disposing && !_loginMode &&
        ReferenceEquals(_battle, battle) && view == CaptureTeamView(battle);

    private void ResetTeamForLogin()
    {
        _teamStore = null;
        _teamStoreUin = 0;
        _teamNow = Array.Empty<TeamPet>();
        _teamPreviewName = null;
        _petAssistant.ClearTeamDisplay();
        if (_equipForm is { IsDisposed: false, Disposing: false } form)
        {
            form.Hide();
            form.SetPets([]);
            form.SetStatus("");
        }
    }

    private void WireTeamPanel()
    {
        _petAssistant.TeamShown += () => { if (TeamStore() is not null) { RefreshTeamPlans(); _ = RefreshTeamNowAsync(); } };
        _petAssistant.TeamPlanSelected += ShowTeamPreview;
        _petAssistant.TeamRefreshRequested += () => _ = RefreshTeamNowAsync();
        _petAssistant.TeamSaveRequested += name => _ = SaveTeamAsync(name);
        _petAssistant.TeamRenameRequested += RenameTeam;
        _petAssistant.TeamDeleteRequested += DeleteTeam;
        _petAssistant.TeamStoreAllRequested += () => _ = RunTeamAsync("一键入库", async (r, ct) =>
        {
            var err = await r.StoreAllAsync(ct);
            return err ?? "一键入库执行完毕~";
        });
        _petAssistant.TeamCarryRequested += name => _ = CarryTeamAsync(name);
        _petAssistant.EquipManagerRequested += OpenEquipManager;   // 装备管理（GameForm.Equip.cs）
        _petAssistant.TeamRecordEquip = Program.Config.TeamRecordEquip;
        _petAssistant.TeamRecordEquipChanged += on =>
        {
            Program.Config.TeamRecordEquip = on;
            try { Program.Config.Save(); } catch { }
        };
        _petAssistant.TeamReorderRequested += order => _ = ReorderTeamAsync(order);
    }

    /// <summary>当前账号的方案库（换号会重新加载）。没登录返回 null 并提示。</summary>
    private TeamPlanStore? TeamStore()
    {
        if (_loginMode || _windowRefreshStopped) return null;
        uint uin = LiveProto.ParseUin(_ticket?.Uin ?? "");
        if (uin == 0) uin = _battle?.Model.MyUin ?? 0;
        if (uin == 0) { SetStatus("阵容管理：请先登录游戏账号"); return null; }
        if (_teamStore is not null && _teamStoreUin == uin) return _teamStore;
        var store = new TeamPlanStore(TeamPlanStore.PathFor(AppConfig.OwnDir, uin.ToString()));
        store.Load();   // 只读天机目录，不自动导入其他微端的阵容方案。
        _teamStore = store;
        _teamStoreUin = uin;
        return store;
    }

    private string PetName(int id) => _battle?.Catalog?.Spirit((uint)id)?.Name ?? id.ToString();

    /// <summary>(名字, 头像文件)；头像还没下载时先返回 null，下载完重画一次阵容格子。</summary>
    private (string Name, string? Icon) PetFace(int id) =>
        (PetName(id), IconStore.TryGet(id, _battle?.Catalog?.Spirit((uint)id)?.IconSrc, OnTeamIconReady));

    private TeamPet[] _teamNow = Array.Empty<TeamPet>();
    private string? _teamPreviewName;

    private void OnTeamIconReady()
    {
        try
        {
            if (IsDisposed || !IsHandleCreated) return;
            BeginInvoke(new Action(() =>
            {
                if (_windowRefreshStopped || IsDisposed || Disposing || _loginMode) return;
                if (_teamCts is null) _petAssistant.SetTeamNow(_teamNow.Select(p => PetFace(p.Species)).ToList());
                if (_teamPreviewName is { } n) ShowTeamPreview(n);
            }));
        }
        catch { }
    }

    private void RefreshTeamPlans(string? select = null)
    {
        var s = TeamStore();
        if (s is null) return;
        _petAssistant.SetTeamPlans(s.Names, select);
        if (_petAssistant.SelectedTeamPlan is { } n) ShowTeamPreview(n);
    }

    private void ShowTeamPreview(string name)
    {
        _teamPreviewName = name;
        var pets = TeamStore()?.Get(name);
        _petAssistant.SetTeamPreview(pets?.Select(p => PetFace(p.Id)).ToList() ?? new List<(string, string?)>());
    }

    /// <summary>要一次背包快照（0xB061A）再显示"当前阵容"。</summary>
    private async Task<bool> RefreshTeamNowAsync(TeamOperationSlot.Lease? owner = null)
    {
        var b = _battle;
        if (b is null) { SetStatus("阵容管理：尚未连接游戏"); return false; }
        var view = CaptureTeamView(b);
        bool Current() => IsCurrentTeamView(b, view) && ReferenceEquals(owner, _teamCts) && owner?.IsCurrent != false;
        if (!Current()) return false;
        if (!b.InBattle && b.CanInject) { b.RequestTeam(); await Task.Delay(600); }
        if (!Current()) return false;
        var team = b.TeamPetsSnapshot().OrderBy(t => t.Slot).ToArray();
        if (_petAssistant.SetTeamNow(team.Select(p => PetFace(p.Species)).ToList())) _teamNow = team;
        return true;
    }

    private async Task SaveTeamAsync(string name)
    {
        var s = TeamStore();
        var b = _battle;
        if (s is null || b is null) return;
        if (b.InBattle) { SetStatus("阵容管理：" + TeamCarryRunner.InBattleText); return; }
        using var operation = TryBeginTeamOperation();
        if (operation is null) { SetStatus("阵容管理：上一个操作还没结束"); return; }
        try
        {
            _petAssistant.SetTeamBusy(true);
            await SaveCurrentTeamAsync(name, s, b, operation);
        }
        finally { if (!IsDisposed && !Disposing) _petAssistant.SetTeamBusy(false); }
    }

    private async Task SaveCurrentTeamAsync(string name, TeamPlanStore s, BattleWatcher b, TeamOperationSlot.Lease operation)
    {
        var view = CaptureTeamView(b);
        bool Current() => operation.IsCurrent && IsCurrentTeamView(b, view) && ReferenceEquals(s, _teamStore);
        if (!await RefreshTeamNowAsync(operation) || !Current()) return;
        var (pets, miss) = TeamCarryRunner.FromBag(b.TeamPetsSnapshot());
        if (miss > 0)
        {
            SetStatus($"阵容管理：有 {miss} 只宠物没读到捕获时间，请打开一次背包后重试");
            return;
        }
        name = (name ?? "").Trim();
        int equipCount = 0;
        if (_petAssistant.TeamRecordEquip)
        {
            // 记录装备：读一次装备列表（0x0B0084，只读），把每只宠物身上的装备挂到方案里
            Dictionary<(int Species, uint Catch), List<PlanEquip>>? worn;
            try { worn = await new EquipRunner(new BattleTeamLink(b), m => Trace(m)).WornByAsync(operation.Token); }
            catch (OperationCanceledException) when (!operation.IsCurrent) { return; }
            if (!Current()) return;
            if (worn is null)
            {
                SetStatus("阵容管理：装备列表没读到，这次没记录装备（宠物照常保存；可以稍后再存一次）");
            }
            else
            {
                pets = pets.Select(p => p with
                {
                    Equips = worn.TryGetValue((p.Id, p.CatchTime), out var eq) ? eq : new List<PlanEquip>(),
                }).ToList();
                equipCount = pets.Sum(p => p.Equips?.Count ?? 0);
            }
        }
        if (!Current()) return;
        var err = s.Save(name, pets, overwrite: false);
        if (err == "存在相同名称方案")
        {
            if (GameDialog.Show(this, GameArea, $"检测到相同名称方案“{name}”已存在，是否将其覆盖？", "天机 · 阵容管理",
                    MessageBoxButtons.YesNo) != DialogResult.Yes) return;
            if (!Current()) return;
            err = s.Save(name, pets, overwrite: true);
        }
        if (err is not null) { SetStatus("阵容管理：" + err); return; }
        RefreshTeamPlans(name);
        SetStatus($"为账号{_teamStoreUin}储存阵容方案“{name}”成功！" + (equipCount > 0 ? $"（记下 {equipCount} 件装备）" : ""));
    }

    private void RenameTeam(string from, string to)
    {
        var s = TeamStore();
        if (s is null) return;
        var err = s.Rename(from, to);
        if (err is not null) { SetStatus("阵容管理：" + err); return; }
        RefreshTeamPlans(to.Trim());
        SetStatus($"已将阵容方案“{from}”重命名为“{to.Trim()}”。");
    }

    private void DeleteTeam(string name)
    {
        var s = TeamStore();
        if (s is null) return;
        if (GameDialog.Show(this, GameArea, $"确定删除阵容方案“{name}”？", "天机 · 阵容管理",
                MessageBoxButtons.YesNo) != DialogResult.Yes) return;
        var err = s.Delete(name);
        if (err is not null) { SetStatus("阵容管理：" + err); return; }
        RefreshTeamPlans();
        SetStatus($"为账号{_teamStoreUin}删除阵容方案“{name}”成功！");
    }

    /// <summary>按当前阵容显示的宠物实例，在背包内调整出战顺序。</summary>
    private async Task ReorderTeamAsync(int[] order)
    {
        var b = _battle;
        if (b is null || b.InBattle || _teamCts is not null)
        {
            SetStatus(b is null ? "阵容管理：尚未连接游戏" : b.InBattle ? "阵容管理：" + TeamCarryRunner.InBattleText : "阵容管理：上一个操作还没结束");
            if (_teamCts is null) await RefreshTeamNowAsync();
            else _petAssistant.SetTeamNow(_teamNow.Select(p => PetFace(p.Species)).ToList());
            return;
        }
        var displayed = _teamNow;
        await RunTeamAsync("调整顺序", async (r, ct) =>
        {
            SetStatus("正在调整出战顺序，请稍候……");
            return await r.ReorderAsync(displayed, order, ct) ?? "出战顺序已调整";
        }, animate: false);
    }

    private Task CarryTeamAsync(string name)
    {
        var plan = TeamStore()?.Get(name);
        if (plan is null) { SetStatus("阵容管理：没有这个方案"); return Task.CompletedTask; }
        return RunTeamAsync("确认带宠", async (r, ct) =>
        {
            SetStatus("正在为您执行带宠，请稍候……");
            var (n, err) = await r.CarryAsync(plan, ct);
            var msg = err is null ? $"自动带宠执行完毕~（{n} 只）" : $"带上 {n} 只；" + err;
            // 方案里记了装备：带完按方案穿回去（同一把「忙」锁里做，战斗中 EquipRunner 自己会停）
            // 穿装备要带「背包位置」（0xB0085 字段 3）：按带完之后的背包快照查每只在第几格
            var bagNow = _battle?.TeamPetsSnapshot() ?? Array.Empty<TeamPet>();
            int IndexOf(TeamPlanPet p) => bagNow.FirstOrDefault(x => x.Species == p.Id && x.CatchTime == p.CatchTime) is { } hit ? hit.Slot - 1 : -1;
            var withEquip = plan.Where(p => p.Equips is { Count: > 0 })
                .Select(p => (p.Id, p.CatchTime, IndexOf(p), (IReadOnlyList<PlanEquip>)p.Equips!)).ToList();
            if (withEquip.Count > 0 && n > 0)
            {
                SetStatus("宠物已带好，正在按方案穿装备……");
                msg += "；" + await new EquipRunner(new BattleTeamLink(_battle!), m => Trace(m)).ApplyPlanAsync(withEquip, ct);
            }
            return msg;
        });
    }

    /// <summary>一次只跑一个阵容操作；按钮置灰；结束后刷新"当前阵容"。</summary>
    private async Task RunTeamAsync(string what, Func<TeamCarryRunner, CancellationToken, Task<string>> body, bool animate = true)
    {
        if (_customRoutineOwnsMute) { SetStatus("阵容管理：请等自定义例程归位后再操作"); return; }
        var b = _battle;
        if (b is null) { SetStatus("阵容管理：尚未连接游戏"); return; }
        if (b.InBattle) { SetStatus("阵容管理：" + TeamCarryRunner.InBattleText); return; }
        using var operation = TryBeginTeamOperation();
        if (operation is null) { SetStatus("阵容管理：上一个操作还没结束"); return; }
        var view = CaptureTeamView(b);
        bool Current() => operation.IsCurrent && IsCurrentTeamView(b, view);
        bool started = false;
        try
        {
            _petAssistant.SetTeamBusy(true);
            if (!Current()) return;
            var runner = new TeamCarryRunner(new BattleTeamLink(b), m => Trace(m))
            {
                // 入库 / 带宠动画：每成功一只播一次。
                // 拖动调顺序时不播（11-02 用户：拖完宠物又「飞回去」再飞回来，看着像出错了）
                Stored = animate ? _ => { if (Current()) _petAssistant.AnimateTeamStore(); } : null,
                Carried = animate ? p =>
                {
                    if (!Current()) return;
                    var f = PetFace(p.Id);
                    _petAssistant.AnimateTeamCarry(f.Name, f.Icon);
                } : null,
            };
            started = true;
            var msg = await body(runner, operation.Token);
            if (Current()) SetStatus(msg);
            Trace($"team {what}: {msg}");
        }
        catch (OperationCanceledException) { if (Current()) SetStatus($"阵容管理：{what}已取消"); }
        catch (Exception ex) { if (Current()) SetStatus($"阵容管理：{what}失败（{ex.Message}）"); }
        finally
        {
            try { if (started && Current()) await RefreshTeamNowAsync(operation); }
            finally
            {
                if (!IsDisposed && !Disposing) _petAssistant.SetTeamBusy(false);
            }
        }
    }

    /// <summary>用 BattleWatcher 实现阵容流程需要的"发一帧 / 等回包"。</summary>
    private sealed class BattleTeamLink : ITeamLink
    {
        private readonly BattleWatcher _b;
        private readonly Func<bool>? _sessionReady;
        public BattleTeamLink(BattleWatcher b, Func<bool>? sessionReady = null)
        {
            _b = b;
            _sessionReady = sessionReady;
        }
        public bool InBattle => _b.InBattle;
        public bool CanSend => _b.CanInject && (_sessionReady?.Invoke() ?? true);
        public bool Send(uint cmd, byte[] body, uint serial) => cmd == CombatCodec.TSwapSpirits
            ? _b.SwapBagSlots(body) : _b.InjectRaw(cmd, body, serial);

        public Task<byte[]?> WaitAsync(uint[] cmds, int timeoutMs, CancellationToken ct) =>
            WaitAsync(cmds, timeoutMs, ct, null);

        public async Task<byte[]?> WaitAsync(uint[] cmds, int timeoutMs, CancellationToken ct, Func<Adf.Head, bool>? matches)
        {
            var tcs = new TaskCompletionSource<byte[]?>(TaskCreationOptions.RunContinuationsAsynchronously);
            void Handler(Adf.Frame f)
            {
                if (Array.IndexOf(cmds, f.Head.CmdId) >= 0 && (matches is null || matches(f.Head)))
                    tcs.TrySetResult(f.Body);
            }
            _b.FrameIn += Handler;
            try
            {
                var done = await Task.WhenAny(tcs.Task, Task.Delay(timeoutMs, ct));
                ct.ThrowIfCancellationRequested();
                return done == tcs.Task ? tcs.Task.Result : null;
            }
            finally { _b.FrameIn -= Handler; }
        }
    }
}
