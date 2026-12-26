using Tianji.Core;
using Tianji.Core.Behavior;
using Tianji.Core.Combat;
using Tianji.Core.Diag;
using Tianji.Core.Pet;
using Tianji.Core.Sniff;

namespace Tianji.UI;

public sealed partial class GameForm
{
    private void WirePetAssistant()
    {
        _petAssistant.GetRequested += RefreshPetList;
        _petAssistant.StartRequested += () => _ = StartIntimacyAsync();
        _petAssistant.StopRequested += () =>
        {
            if (_intimacyCts is not { IsCancellationRequested: false } run) return;
            SetStatus("宠物助手：正在停止当前操作…");
            run.Cancel();
        };
        _petAssistant.ForgetRequested += () => _ = ForgetIntimacyAsync();
        _petAssistant.TalentBagRequested += RefreshPetList;
        _petAssistant.TalentStartRequested += () => _ = StartTalentAsync();
        _petAssistant.TalentStopRequested += StopTalent;
        _petAssistant.TalentPetChanged += () => ShowSelectedPetTalent(_battle?.TeamPetsSnapshot() ?? Array.Empty<TeamPet>());
    }

    private async void RefreshPetList()
    {
        var b = _battle;
        if (b is null) { SetStatus("宠物助手：尚未连接游戏"); return; }
        bool fresh = await RequestPetBagAsync(b);
        if (IsDisposed || !ReferenceEquals(b, _battle)) return;
        var team = b.ObservedTeamPets(b.MyUin) ?? [];
        ShowPetBag(team, b.Catalog);
        SetStatus(fresh
            ? $"宠物助手：已刷新背包列表（{team.Length} 只）"
            : team.Length > 0 ? "宠物助手：使用已收到的背包列表" : "宠物助手：还没收到背包数据，请打开游戏宠物背包再试");
    }

    private void ShowPetBag(IReadOnlyList<TeamPet> team, CombatCatalog? catalog)
    {
        _petAssistant.SetPets(team.Select(p => new PetOption(
            p.Species, catalog?.Spirit((uint)p.Species)?.Name ?? p.Species.ToString(), p.Slot, p.CatchTime)));
        ShowSelectedPetTalent(team);
        ShowSelectedPetEffort(team);
    }

    private void ShowSelectedPetTalent(IReadOnlyList<TeamPet> team)
    {
        var selected = _petAssistant.TalentPet;
        var pet = selected is null ? null : team.FirstOrDefault(p => p.Slot == selected.Slot && p.Species == selected.Id);
        _petAssistant.SetTalentNow(pet?.Talents ?? Array.Empty<ushort>());
    }

    private async Task<bool> RequestPetBagAsync(BattleWatcher battle, int maxPolls = 25)
    {
        var ticket = _ticket;
        uint account = battle.MyUin;
        long sceneRevision = battle.SceneRevision;
        var room = battle.Room;
        long startedAt = battle.BattleStartedAt;
        bool SameIdleSession() => !IsDisposed && !Disposing && !Replaying &&
            ReferenceEquals(battle, _battle) && ReferenceEquals(ticket, _ticket) &&
            account != 0 && battle.MyUin == account && battle.Room == room &&
            battle.SceneRevision == sceneRevision && battle.BattleStartedAt == startedAt &&
            battle.CanInject && !battle.InBattle && battle.MatchRequestAt == 0;
        if (!SameIdleSession()) return false;
        long revision = battle.TeamSnapshotRevision;
        if (!battle.RequestTeam(account)) return false;
        for (int i = 0; i < maxPolls; i++)
        {
            await Task.Delay(40);
            if (!SameIdleSession()) return false;
            if (battle.HasNewTeamSnapshot(account, revision)) return true;
        }
        return false;
    }

    private bool CanStartIntimacy(string title)
    {
        if (_intimacyCts is not null || _intimacyTeamRefreshing) return false;
        if (!PetSessionReady())
        {
            SetStatus(title + "：请等本窗口的账号进入地图后再试");
            return false;
        }
        if (!_routineBusy && !Replaying && _teamCts is null &&
            _battle is not { InBattle: true } && _battle?.MatchRequestAt is null or 0) return true;
        SetStatus(title + "：请等当前对局或例程结束");
        return false;
    }

    private bool PetSessionReady() =>
        !_loginMode && !_roomChangeInProgress && _gameLoadsInProgress == 0 &&
        _battle is { SceneReady: true, MyUin: > 0 } battle &&
        uint.TryParse(_ticket?.AngelUin, out uint account) && account == battle.MyUin;

    private async Task<bool> RefreshIntimacyTeamAsync()
    {
        var ticket = _intimacyTeamPending;
        if (ticket is null || !ReferenceEquals(ticket, _ticket)) return true;
        if (_intimacyTeamRefreshing || _battle is not { } battle) return false;
        _intimacyTeamRefreshing = true;
        try
        {
            if (!await RequestPetBagAsync(battle)) return false;
            _intimacyTeamPending = null;
            ShowPetBag(battle.TeamPetsSnapshot(), battle.Catalog);
            return true;
        }
        catch (Exception ex) { Trace("[spirit] 刷新背包失败 " + ex.Message); return false; }
        finally { _intimacyTeamRefreshing = false; }
    }

    private async Task<bool> EnsureIntimacyTeamReadyAsync(string title)
    {
        if (_intimacyCts is not null || _intimacyTeamRefreshing)
        {
            SetStatus(title + "：请等亲密培养或遗忘结束");
            return false;
        }
        if (await RefreshIntimacyTeamAsync()) return true;
        SetStatus(title + "：还未收到培养后的背包数据，请回到游戏场景后重试");
        return false;
    }

    private async Task FinishIntimacyAsync()
    {
        try { await RefreshIntimacyTeamAsync(); }
        finally
        {
            _intimacyCts = null;
            if (!IsDisposed && !Disposing) _petAssistant.SetRunning(false);
        }
    }

    private bool CanResolveIntimacyPet(PetOption pet, string title)
    {
        if (_battle is { } battle && battle.ObservedTeamPets(battle.MyUin) is { } team &&
            team.Count(p => p.Species == pet.Id && (pet.CatchTime == 0 || p.CatchTime == pet.CatchTime)) == 1)
            return true;
        SetStatus(title + "：请刷新当前账号的背包，重新选择宠物");
        return false;
    }

    private async Task StartIntimacyAsync()
    {
        if (!CanStartIntimacy("亲密培养")) return;
        var pet = _petAssistant.SelectedPet;
        if (pet is null || pet.Id <= 0) { SetStatus("亲密培养：请先获取并选择宠物"); return; }
        if (!CanResolveIntimacyPet(pet, "亲密培养")) return;
        bool autoForget = _petAssistant.AutoForget;

        using var runCts = new CancellationTokenSource();
        _intimacyCts = runCts;
        var ct = runCts.Token;
        _petAssistant.SetRunning(true);
        var trainingTicket = _ticket;
        bool mayHaveChangedPet = false;
        string? confirmationFailure = null;

        var trainingBattle = _battle!;
        uint account = trainingBattle.MyUin;
        var scene = trainingBattle.SceneRevision;
        bool StillTrainingHere() => !IsDisposed && !Disposing && !ct.IsCancellationRequested &&
            ReferenceEquals(trainingTicket, _ticket) && ReferenceEquals(trainingBattle, _battle) &&
            PetSessionReady() && trainingBattle.MyUin == account && trainingBattle.SceneRevision == scene &&
            !trainingBattle.InBattle && trainingBattle.MatchRequestAt == 0 && !Replaying && !_routineBusy &&
            _petAssistant.SelectedPet is { } selected && selected.Id == pet.Id && selected.CatchTime == pet.CatchTime &&
            CanResolveIntimacyPet(pet, "亲密培养");

        async Task<SpiritTrainClient?> RenewTrainingLogin(SpiritTrainClient? previous)
        {
            if (!StillTrainingHere() || trainingTicket == null || pet.CatchTime == 0) return null;
            string phase = previous is null ? "after_idle" : "recheck";
            SetStatus("亲密培养：正在更新本窗口的登录");
            SpiritTrainClient? ReadChangedGameLogin()
            {
                if (!StillTrainingHere()) return null;
                if (AdoptRecentLogin() is null) return null;
                trainingTicket = _ticket;
                if (!StillTrainingHere()) return null;
                var currentClient = SpiritClient(Log, expectedUin: account, trainingQuery: phase);
                return currentClient != null && (previous is null || !previous.UsesSameCredentialsAs(currentClient)) ? currentClient : null;
            }

            if (ReadChangedGameLogin() is { } latest) return latest;
            if (trainingTicket == null || !StillTrainingHere()) return null;
            long renewalStarted = Environment.TickCount64;
            LoginTicket? renewed;
            try { renewed = await RenewWindowLoginAsync(trainingTicket, ct); }
            catch (Exception ex) when (!ct.IsCancellationRequested && ex is
                (HttpRequestException or OperationCanceledException or IOException or InvalidDataException or System.Xml.XmlException))
            {
                Log("培养登录续签未完成：" + ex.GetType().Name);
                RecordSessionRenewal("training_renewal", "renew_unavailable", renewalStarted, ex);
                // 手动续签等待期间，当前窗口的游戏可能刚好自己续签成功。
                var recovered = ReadChangedGameLogin();
                if (recovered is null && StillTrainingHere()) confirmationFailure = WindowRenewalFailure.From(ex).Hint;
                return recovered;
            }
            if (renewed is null)
            {
                RecordSessionRenewal("training_renewal", "renew_not_accepted", renewalStarted);
                return ReadChangedGameLogin();
            }
            if (!StillTrainingHere() || !uint.TryParse(renewed.AngelUin, out var renewedAccount) ||
                renewedAccount != account) return null;
            trainingTicket = _ticket = renewed;
            ClientDiagnostics.Record("training_renewal", ClientDiagnostics.Fields(("stage", "renew_succeeded"),
                ("phase", phase), ("elapsedMs", Environment.TickCount64 - renewalStarted)));
            return SpiritClient(Log, expectedUin: account, trainingQuery: phase);
        }

        // 全程落到 %TEMP%\tianji_login_trace.log，命令行里带 [spirit] 便于过滤。
        void Log(string s) => Trace("[spirit] " + s);

        Log("==== 开始 宠物=" + pet.Id + "/" + pet.Name +
            " 目标序号=" + _petAssistant.TargetIndex +
            " 自动购买=" + _petAssistant.AutoBuy + " 自动遗忘=" + _petAssistant.AutoForget);
        Log("方案 食物=" + _petAssistant.FoodItemName + "(id=" + _petAssistant.FoodItemId +
            " type=" + _petAssistant.FoodItemType + " index=" + _petAssistant.FoodItemIndex + " ×" + _petAssistant.FoodCount + ")" +
            " 健康=" + _petAssistant.HealthItemName + "(id=" + _petAssistant.HealthItemId +
            " type=" + _petAssistant.HealthItemType + " index=" + _petAssistant.HealthItemIndex + " ×" + _petAssistant.HealthCount + ")" +
            " 活力=" + _petAssistant.ActivityItemName + "(id=" + _petAssistant.ActivityItemId +
            " type=" + _petAssistant.ActivityItemType + " index=" + _petAssistant.ActivityItemIndex + " ×" + _petAssistant.ActivityCount + ")");
        Log("五维：攻=" + _petAssistant.Atk +
            " 魔攻=" + _petAssistant.Ma + " 精力=" + _petAssistant.Hp + " 防御=" + _petAssistant.Def + " 魔抗=" + _petAssistant.Md);

        try
        {
            var client = SpiritClient(Log, expectedUin: account, trainingQuery: "first");
            bool idleRenewal = client is not null && _sessionRenewal.NeedsConfirmation(account, Environment.TickCount64);
            if (idleRenewal)
            {
                if (pet.CatchTime == 0)
                {
                    SetStatus("亲密培养：请先获取当前背包，重新选中要培养的宠物。");
                    return;
                }
                ClientDiagnostics.Record("training_renewal", ClientDiagnostics.Fields(("stage", "idle_before_query")));
                client = await RenewTrainingLogin(null);
                ct.ThrowIfCancellationRequested();
                if (IsDisposed || Disposing) return;
                if (!StillTrainingHere())
                {
                    SetStatus("亲密培养：本窗口的账号、对战状态或宠物已变化，培养已停止。");
                    return;
                }
                if (client is null)
                {
                    SetStatus($"亲密培养：{confirmationFailure ?? "未能确认本窗口的登录"}，尚未开始培养。请检查连接或在本窗口刷新重登。");
                    return;
                }
            }
            if (client is null)
            {
                Log("当前游戏登录会话不可用");
                SetStatus("亲密培养：当前游戏登录会话不可用，请重新登录游戏后再试");
                return;
            }
            // 新扫码首次培养通常直接查询背包，不经过闲置续签。只允许首次只读查询在同窗重试。
            client.CanRetryFirstQuery = () => !InvokeRequired && StillTrainingHere();

            var slots = new[]
            {
                // type 是槽位编号（实测：食物=0、健康=1、活力=2），与选了哪个道具无关。
                new SpiritTrainPlanSlot("食物", _petAssistant.FoodItemName, 0,
                    _petAssistant.FoodItemIndex, _petAssistant.FoodItemId, _petAssistant.FoodCount),
                new SpiritTrainPlanSlot("健康", _petAssistant.HealthItemName, 1,
                    _petAssistant.HealthItemIndex, _petAssistant.HealthItemId, _petAssistant.HealthCount),
                new SpiritTrainPlanSlot("活力", _petAssistant.ActivityItemName, 2,
                    _petAssistant.ActivityItemIndex, _petAssistant.ActivityItemId, _petAssistant.ActivityCount),
            };

            var targetType = SpiritRelation.FromUiIndex(_petAssistant.TargetIndex);
            // 自动推荐只填写方案，分配时按实际选择的五项数值换算编号。
            if (AddTypeTable.Lookup(_petAssistant.Atk, _petAssistant.Ma, _petAssistant.Hp,
                _petAssistant.Def, _petAssistant.Md) is not { } addType)
            {
                SetStatus("亲密培养：五项加点合计必须为 50");
                return;
            }
            Log("目标关系：" + SpiritRelation.NameOf(targetType) + "（type=" + targetType +
                " addtype=" + addType + "） 自动遗忘=" + autoForget);

            SetStatus($"亲密培养：正在处理 {pet.Name}，可点「停止培养」");
            var run = await SpiritTrainRunner.RunAsync(client, pet.Id, slots,
                new SpiritTrainOptions(
                    AutoBuy: _petAssistant.AutoBuy,
                    AutoForget: autoForget,
                    AddType: addType,
                    TargetType: targetType,
                    MaxRounds: autoForget ? null : 1,
                    ExpectedCatchTime: pet.CatchTime),
                Log, ct, report: SetStatus, beforePetMutation: () => mayHaveChangedPet = true,
                renewLogin: idleRenewal ? null : () => RenewTrainingLogin(client), loginJustConfirmed: idleRenewal);

            if (run.After is { } after)
                Log("映射证据：目标关系=" + SpiritRelation.NameOf(targetType) +
                    " vs 服务端 PetInfo/type=" + after.Type +
                    " → " + SpiritRelation.NameOf(after.Type));

            SetStatus(confirmationFailure is null ? run.Summary : $"亲密培养：{confirmationFailure}，尚未开始培养。");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { SetStatus("亲密培养：已停止"); }
        catch (OperationCanceledException) { SetStatus("亲密培养：游戏接口响应超时，请稍后再试"); }
        catch (Exception ex) { Trace("[spirit] 异常 " + ex); SetStatus("亲密培养失败：" + ex.Message); }
        finally
        {
            // 请求发出后即使失败或取消，游戏也可能已变更宠物数据。
            if (mayHaveChangedPet && ReferenceEquals(trainingTicket, _ticket)) _intimacyTeamPending = trainingTicket;
            await FinishIntimacyAsync();
        }
    }

    private void StopTalent()
    {
        if (_talentCts is not { IsCancellationRequested: false } run) return;
        _petAssistant.SetTalentRunning(true, stopping: true);
        SetStatus("天赋改造：正在停止，已发出的这次可能仍会完成");
        run.Cancel();
    }

    /// <summary>
    /// 天赋改造：发 0xB000F（body 里 itemId=0x010900xx），等 0xB0062 推送，读末尾 6 字节六维。
    /// 六项顺序：攻击 / 防御 / 魔攻 / 魔抗 / 速度 / 精力。
    /// 目前只支持果儿糖(0x01090005)和开心豆(0x01090004) —— 另两个道具没有实测 id。
    /// </summary>
    private async Task StartTalentAsync()
    {
        if (_talentCts is not null) return;
        var b = _battle;
        var pet = _petAssistant.TalentPet;
        if (b is null || pet is not { Slot: > 0 }) { SetStatus("天赋改造：先点「获取背包」选宠物"); return; }

        uint item = _petAssistant.TalentItemName switch
        {
            "果儿糖" => 0x01090005,
            "开心豆" => 0x01090004,
            _ => 0,
        };
        if (item == 0)
        {
            SetStatus("天赋改造：这个道具的 id 还没实测过（目前只支持果儿糖 / 开心豆）");
            return;
        }

        var lo = _petAssistant.TalentLo;
        var hi = _petAssistant.TalentHi;
        int limit = _petAssistant.TalentLimit;
        int cool = _petAssistant.TalentCooldown;

        _talentCts = new CancellationTokenSource();
        var ct = _talentCts.Token;
        _petAssistant.SetTalentRunning(true);
        void Log(string s) => Trace("[talent] " + s);
        Log("==== 开始 宠物=" + pet.Id + "/" + pet.Name + " 道具=" + _petAssistant.TalentItemName +
            " itemId=0x" + item.ToString("X8") + " 上限=" + limit + " 冷却=" + cool + "ms" +
            " 范围=" + string.Join(" ", Enumerable.Range(0, 6).Select(i => lo[i] + "~" + hi[i])));
        try
        {
            for (int i = 0; i < limit; i++)
            {
                ct.ThrowIfCancellationRequested();
                if (b.InBattle || _routineBusy)
                {
                    SetStatus("天赋改造：请等对局或战前例程结束");
                    return;
                }
                if (!ReferenceEquals(_battle, b) ||
                    !b.TeamPetsSnapshot().Any(p => p.Slot == pet.Slot && p.Species == pet.Id))
                {
                    SetStatus("天赋改造：所选宠物已换位，请重新获取背包");
                    return;
                }
                long mark = b.LastTalentAt;
                if (!b.UseItemOnPet(pet.Id, pet.Slot - 1, item))
                {
                    Log("发送失败 " + b.InjectDiag);
                    SetStatus("天赋改造：发送失败（" + b.InjectDiag + "）");
                    return;
                }

                ushort[]? six = null;
                for (int w = 0; w < 60; w++)   // 3 秒
                {
                    // 当前请求已经发出，等它收尾再开放「开始」，防止下一次误读这一包的结果。
                    await Task.Delay(50);
                    if (b.LastTalentAt != mark && b.LastTalent is { } cur) { six = cur; break; }
                }
                if (six is not null && !IsDisposed && _petAssistant.TalentPet == pet)
                    _petAssistant.SetTalentNow(six);
                ct.ThrowIfCancellationRequested();
                if (six is null)
                {
                    Log("第 " + (i + 1) + " 次没等到 0xB0062 推送");
                    SetStatus($"天赋改造：第 {i + 1} 次没等到推送（可能道具不足或宠物不符）");
                    return;
                }

                bool hit = true;
                for (int k = 0; k < 6; k++) if (six[k] < lo[k] || six[k] > hi[k]) { hit = false; break; }
                Log("第 " + (i + 1) + " 次 → " + string.Join("/", six) + (hit ? " 命中" : ""));
                string displayTalents = PetAssistantPanel.FormatTalentValues(six);
                SetStatus($"天赋改造：第 {i + 1}/{limit} 次 → {displayTalents}{(hit ? " ✔" : "")}");
                if (hit)
                {
                    SetStatus($"天赋改造完成：{pet.Name} 第 {i + 1} 次命中 {displayTalents}");
                    return;
                }
                await Task.Delay(cool, ct);
            }
            SetStatus($"天赋改造：跑了 {limit} 次没命中");
        }
        catch (OperationCanceledException) { SetStatus("天赋改造：已停止"); }
        catch (Exception ex) { Trace("[talent] 异常 " + ex); SetStatus("天赋改造失败：" + ex.Message); }
        finally
        {
            _petAssistant.SetTalentRunning(false);
            _talentCts.Dispose();
            _talentCts = null;
        }
    }

    /// <summary>从当前游戏登录票据取 CGI 凭证。每次操作重新核对账号。</summary>
    private SpiritTrainClient? SpiritClient(Action<string>? log = null, uint? expectedUin = null, HttpClient? http = null,
        string? trainingQuery = null)
    {
        if (_ticket is not { } ticket || !uint.TryParse(ticket.AngelUin, out uint account) || account == 0)
            return null;
        uint liveUin = _battle is { SceneReady: true } battle ? battle.MyUin : 0;
        if ((expectedUin.HasValue && expectedUin.Value != account) || (liveUin != 0 && liveUin != account))
            return null;

        var angelKey = ticket.AngelKey;
        string loginSource = "window_ticket";
        int? gameRenewalAgeMs = null;
        if (IsHandleCreated && !InvokeRequired && !_roomChangeInProgress && _gameLoadsInProgress == 0 &&
            SyncOfficialSession(force: true, replaceTicket: false, out var renewal) && renewal.Account == account)
        {
            angelKey = renewal.Key;
            gameRenewalAgeMs = renewal.AgeMs;
            loginSource = "game_renewal";
        }
        else if (IsHandleCreated && !InvokeRequired && ConfirmedWindowKey(ticket, account) is { } confirmedKey)
        {
            angelKey = confirmedKey;
            loginSource = "window_renewal";
        }
        if (IsDisposed || Disposing || !ReferenceEquals(_ticket, ticket)) return null;

        var cred = new SpiritTrainCredentials(ticket.AngelUin, angelKey, ticket.Skey,
            string.IsNullOrEmpty(ticket.Pskey) ? ticket.Skey : ticket.Pskey);
        if (!cred.IsComplete) return null;
        var client = new SpiritTrainClient(cred, http)
        {
            LoginRoute = ticket.Route,
            Trace = ticket.Route == FlashLoginRoute.Official ? log : null
        };
        if (trainingQuery is not null && ClientDiagnostics.Enabled)
        {
            int login = _loginAttemptGeneration, load = _loadGameRequest;
            int? room = _battle?.Room;
            client.ObserveFirstQuery = timing => ClientDiagnostics.Record(trainingQuery == "recheck" ? "training_recheck" : "training_first_query",
                ClientDiagnostics.Fields(("login", login), ("load", load), ("room", room),
                    ("phase", trainingQuery),
                    ("source", loginSource),
                    ("renewalAgeMs", gameRenewalAgeMs), ("outcome", timing.Outcome), ("http", timing.HttpStatus),
                    ("elapsedMs", timing.ElapsedMs), ("httpDateMinusStartMs", timing.HttpDateMinusStartMs)));
        }
        return client;
    }

    /// <summary>手动「遗忘」：cmd=0 拿 catchtime → cmd=8 重置 → cmd=0 复查（手册 3.2 / 3.4）。</summary>
    private async Task ForgetIntimacyAsync()
    {
        if (!CanStartIntimacy("遗忘")) return;
        var pet = _petAssistant.SelectedPet;
        if (pet is null || pet.Id <= 0) { SetStatus("遗忘：请先获取并选择宠物"); return; }
        if (!CanResolveIntimacyPet(pet, "遗忘")) return;
        void Log(string s) => Trace("[spirit] " + s);
        var client = SpiritClient(Log);
        if (client is null) { SetStatus("遗忘：当前游戏登录会话不可用，请重新登录游戏后再试"); return; }
        using var runCts = new CancellationTokenSource();
        _intimacyCts = runCts;
        var ct = runCts.Token;
        _petAssistant.SetRunning(true);
        try
        {
            SetStatus("遗忘：正在读取宠物培养状态…");
            var before = await client.QueryAsync(pet.Id, 0, ct, pet.CatchTime);
            Log("遗忘前 cmd=0 → " + before.Describe());
            if (!before.Ok) { SetStatus("遗忘：cmd=0 失败 " + before.Message); return; }
            if (before.PetId != pet.Id || before.CatchTime <= 0)
            {
                SetStatus("遗忘：无法确认所选宠物，请重新获取背包");
                return;
            }

            ct.ThrowIfCancellationRequested();
            _intimacyTeamPending = _ticket;
            var r = await client.ResetAsync(pet.Id, before.CatchTime, ct);
            Log("cmd=8 → ok=" + r.Ok + " msg=" + r.Message + " raw=" + r.Raw);
            if (!r.Ok) { SetStatus("遗忘失败：" + r.Message); return; }

            var after = await client.QueryAsync(pet.Id, 0, ct, before.CatchTime);
            Log("遗忘后 cmd=0 → " + after.Describe());
            SetStatus(after.Ok && after.PetId == pet.Id && after.CatchTime == before.CatchTime &&
                after.Type == SpiritRelation.None ? "遗忘完成" : "游戏尚未确认遗忘结果");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { SetStatus("遗忘：已停止"); }
        catch (OperationCanceledException) { SetStatus("遗忘：游戏接口响应超时，请稍后再试"); }
        catch (Exception ex) { Trace("[spirit] 遗忘异常 " + ex); SetStatus("遗忘失败：" + ex.Message); }
        finally { await FinishIntimacyAsync(); }
    }

    private void OpenNonDeletableForm()
    {
        using var f = new NonDeletableForm(id => _battle?.Catalog?.Skill(id)?.Name ?? "");
        UiScaling.ApplyForm(f, _ui);
        f.ShowDialog(this);
    }
}
