using System.Security.Cryptography;
using System.Text;
using Tianji.Core;
using Tianji.Core.Behavior;
using Tianji.Core.Combat;
using Tianji.Core.Diag;
using Tianji.Core.Replay;
using Tianji.Core.Server;
using Tianji.Core.Sniff;

namespace Tianji.UI;

/// <summary>
/// 娱乐助手 / 查询助手两页的宿主逻辑。页面第一次切过来才建。
/// </summary>
public sealed partial class GameForm
{
    private FunPanel? _funPanel;
    private QueryPanel? _queryPanel;
    private uint _sharedDataAccount;
    private bool _calibratingOnline;
    private ushort _curMapScene, _prevMapScene;   // 「返回场景」：当前 / 上一张地图（剧院不算）
    private bool _funFlightExplicitOff;

    private const ushort SkyCityScene = 20;        // scene_conf.xml：id=20 name="天空城"

    private string BattlePlayerStatus(BattleSnapshot snapshot, bool showMine)
    {
        var state = snapshot.State;
        uint uin = showMine ? state.MyUin : state.RivalUin;
        string name = showMine ? state.MyName : state.RivalName;
        string? tag;
        if (state.CombatType == 17)
            tag = showMine && snapshot.MyLadderRank is int rank ? TrainerRank.Text(rank) : null;
        else if (state.CombatType == 21)
            tag = showMine && snapshot.MyElementRank is { Length: > 0 } star ? "系别最高 " + star : null;
        else
        {
            int level = showMine ? snapshot.MyTrainerLevel : snapshot.RivalTrainerLevel;
            tag = level <= 0 ? null : TrainerRank.Text(level);
        }
        return BattleIdentityStatus.Format(showMine, name, uin, tag);
    }
    /// <summary>构造时挂一次：记场景历史（返回场景用）。</summary>
    private void HookSceneHistory()
    {
        if (_battle is null) return;
        _battle.SceneChanged += scene =>
        {
            if (scene == 0 || scene == TheaterSceneId || scene == _curMapScene) return;
            _prevMapScene = _curMapScene;
            _curMapScene = scene;
        };
    }

    private Rectangle PageBounds() => S(new Rectangle(0, 612, TjLayout.WinW, 133));

    private void ShowFunTab(bool show)
    {
        if (show && _funPanel is null)
        {
            _funPanel = new FunPanel(SetStatus, Program.Config.VipImitation, Program.Config.AnimBlock,
                Program.Config.AutoContinueMatch, Program.Config.IsVirtualMovement) { Bounds = PageBounds(), Visible = false };
            _funPanel.AutoContinueMatchChanged += on =>
            {
                if (Program.Config.AutoContinueMatch != on) _matchOptionGeneration++;
                Program.Config.AutoContinueMatch = on;
                Program.Config.Save();
                SetStatus(on ? "自续匹配已开启，仅在游戏支持原生匹配按钮时生效。" : "自续匹配已关闭。");
            };
            _funPanel.RecruitRequested += StartRecruit;
            _funPanel.AnimBlockChanged += mask =>
            {
                Program.Config.AnimBlock = mask;
                Program.Config.Save();
                _battle?.SetAnimBlock(mask);
                SetStatus("动画屏蔽：" + (mask == 0 ? "全部关闭" : "已更新（人物交互要换一次图才会清掉已经在场的人）"));
            };
            _funPanel.SetUiScale(_ui);
            _funPanel.SkyCityRequested += JumpToSkyCity;
            _funPanel.SimulationChanged += boss =>
            {
                if (!SetPlanBoss(boss, fromFun: true))
                {
                    SetPlanBoss(0, fromFun: true);
                    _funPanel.ResetSimulation();
                    SetStatus("模拟对战：请在非战斗场景操作，并先关闭方案编辑器的 BOSS 生效。");
                    return;
                }
                SetStatus(boss == 0 ? "模拟对战已关闭" : $"已设置 BOSS {boss}，请去天空城点击小火龙。");
            };
            _funPanel.BackSceneRequested += BackToPreviousScene;
            _funPanel.CalibrateOnlineRequested += () => _ = CalibrateOnlineAsync();
            _funPanel.DisconnectRequested += DisconnectFromFun;
            _funPanel.GenerateLoginCodeRequested += () => ShowQuickLoginSettings(true);
            _funPanel.PasswordlessLoginRequested += () => ShowQuickLoginSettings(false);
            _funPanel.VipImitationChanged += on =>
            {
                Program.Config.VipImitation = on;
                Program.Config.Save();
                OnSettingsChanged();
                RefreshFunFlight();
            };
            _funPanel.SimFlyChanged += SetFunFlight;
            _funPanel.VirtualMovementChanged += SetFunVirtualMovement;
            BottomHost.Controls.Add(_funPanel);   // 平行视界下在拓展窗
        }
        if (_funPanel is null) return;
        _funPanel.Visible = show;
        if (show)
        {
            _funPanel.SyncVip(Program.Config.VipImitation);
            SyncFunVirtualMovement();
            RefreshFunFlight();
            _funPanel.BringToFront();
        }
    }

    // 主宿主在创建/替换 BattleWatcher 后也调用，不能等用户打开娱乐页才应用。
    private void SyncFunVirtualMovement()
    {
        bool enabled = Program.Config.IsVirtualMovement;
        if (_battle is { } battle) battle.Tap.VirtualMovementEnabled = enabled;
        _funPanel?.SyncVirtualMovement(enabled);
    }

    private void SetFunVirtualMovement(bool enabled)
    {
        var config = Program.Config;
        bool previous = config.IsVirtualMovement;
        if (enabled == previous) { SyncFunVirtualMovement(); return; }
        config.IsVirtualMovement = enabled;
        if (!config.TrySave())
        {
            config.IsVirtualMovement = previous;
            SyncFunVirtualMovement();
            SetStatus("虚空位移未保存，已保留原设置，请稍后重试。");
            return;
        }
        SyncFunVirtualMovement();
        SetStatus(enabled ? "虚空位移已开启" : "虚空位移已关闭，普通走动恢复同步");
    }

    private bool CanChangeFunFlight(BattleWatcher battle) => !IsDisposed && !Disposing && !SnapshotMode
        && !_resourceClosePending && !_resourceCloseVerified && !_roomChangeInProgress && !_guideRepairBusy
        && _gameLoadsInProgress == 0 && _activeGameLoadRequest == _loadGameRequest
        && Program.Config.VipImitation && Environment.GetEnvironmentVariable("TIANJI_NO_SPELL_FORGE") != "1"
        && battle.SceneReady && battle.Scene != 0 && battle.MyUin != 0 && CurrentGameAccount() == battle.MyUin
        && !battle.InBattle && !battle.ReplayActive && !Replaying && !battle.NativeOpeningPending
        && battle.MatchRequestAt == 0 && !battle.RoutineBattleLease && battle.PendingInbound == 0
        && !_routineBusy && !RoutineSettling && _antiBanPhase == AntiBanPhase.Idle;

    private static FunFlightState? ReadFunFlight(FlashHost flash, uint account, bool? enabled = null)
    {
        string callback = enabled.HasValue ? "tianjiFunSetFlightV1" : "tianjiFunFlightStateV1";
        string number = account.ToString(System.Globalization.CultureInfo.InvariantCulture);
        string change = enabled.HasValue ? "<number>" + (enabled.Value ? "1" : "0") + "</number>" : "";
        string xml = "<invoke name=\"" + callback + "\" returntype=\"xml\"><arguments><number>"
            + number + "</number>" + change + "</arguments></invoke>";
        return flash.Invoke("CallFunction", xml) is string result && FunFlightState.TryParseCallback(result, out var state)
            ? state : null;
    }

    // 仅在打开页面、用户操作及既有飞行完成处回读；不新增轮询计时器。
    private void RefreshFunFlight()
    {
        if (_funPanel is not { IsDisposed: false, Visible: true } panel) return;
        if (_battle is not { SceneReady: true, MyUin: > 0 } battle
            || _flash is not { IsDisposed: false, IsHandleCreated: true } flash || _playbackMovie is null
            || CurrentGameAccount() != battle.MyUin || _gameLoadsInProgress != 0 || _activeGameLoadRequest != _loadGameRequest)
        { panel.SyncFly(null, false); return; }
        int request = _loadGameRequest;
        var movie = _playbackMovie;
        var ticket = _ticket;
        uint account = battle.MyUin;
        long scene = battle.SceneRevision;
        var state = ReadFunFlight(flash, account);
        if (!ReferenceEquals(battle, _battle) || !ReferenceEquals(flash, _flash) || !ReferenceEquals(movie, _playbackMovie)
            || !ReferenceEquals(ticket, _ticket)
            || request != _loadGameRequest || request != _activeGameLoadRequest || account != battle.MyUin
            || scene != battle.SceneRevision || IsDisposed || Disposing || _gameLoadsInProgress != 0) return;
        panel.SyncFly(state?.Flying, state?.CanChange == true && CanChangeFunFlight(battle));
    }

    private void SetFunFlight(bool enabled)
    {
        if (!enabled) _funFlightExplicitOff = true; // 队列暂忙也保留取消意图；此处不改变游戏状态。
        if (_battle is not { } battle || !CanChangeFunFlight(battle)
            || _flash is not { IsDisposed: false, IsHandleCreated: true } flash || _playbackMovie is null)
        { RefreshFunFlight(); SetStatus("仿真飞行：请在空闲场景并开启模仿会员后切换"); return; }
        int request = _loadGameRequest;
        var movie = _playbackMovie;
        var ticket = _ticket;
        uint account = battle.MyUin;
        long scene = battle.SceneRevision;
        bool Current() => ReferenceEquals(battle, _battle) && ReferenceEquals(flash, _flash)
            && ReferenceEquals(movie, _playbackMovie) && ReferenceEquals(ticket, _ticket)
            && request == _loadGameRequest && request == _activeGameLoadRequest
            && account == battle.MyUin && scene == battle.SceneRevision && CanChangeFunFlight(battle);
        var before = ReadFunFlight(flash, account);
        if (!Current() || before?.CanChange != true)
        { RefreshFunFlight(); SetStatus("仿真飞行：当前角色状态不可切换，请稍后重试"); return; }
        // 取消后阻止旧的自动补飞任务；只记录本窗口的用户意图，不写配置。
        _funFlightExplicitOff = !enabled;
        Interlocked.Increment(ref _autoSpellVisit);
        var observed = ReadFunFlight(flash, account, enabled);
        if (!Current()) { RefreshFunFlight(); return; }
        _funPanel?.SyncFly(observed?.Flying, observed?.CanChange == true);
        SetStatus(observed?.Flying == enabled
            ? enabled ? "仿真飞行已开启（仅本地显示）" : "仿真飞行已取消，角色已落地"
            : "仿真飞行状态未确认，已按实际读数同步；请重新打开后再试");
    }

    private void ShowQueryTab(bool show)
    {
        if (show && _queryPanel is null)
        {
            _queryPanel = new QueryPanel(SetStatus, RunQueryAsync, DefaultQueryTarget,
                OpenSharedDataAgreement,
                () => EnsureSharedDataAgreement(CurrentGameAccount()), OpenMotorcade)
            {
                Bounds = PageBounds(),
                Visible = false,
            };
            _queryPanel.SetUiScale(_ui);
            BottomHost.Controls.Add(_queryPanel);
        }
        if (_queryPanel is null) return;
        _queryPanel.Visible = show;
        if (show)
        {
            SyncSharedDataSettings();
            _queryPanel.BringToFront();
        }
    }

    private void JumpFromFun(ushort scene, string what)
    {
        if (_battle is not { } b || !b.SceneReady) { SetStatus(what + "：还没进游戏场景"); return; }
        if (b.InBattle || b.MatchRequestAt != 0 || _routineBusy
            || Replaying)
        {
            SetStatus(what + "：请等当前对战、匹配或操作结束");
            return;
        }
        if (b.Scene == scene) { SetStatus(what + "：已经在 " + SceneCatalog.NameOf(scene)); return; }
        CancelTheaterForManualNavigation(scene);
        SetStatus(b.JumpRaw(scene)
            ? $"{what}：正在前往 {SceneCatalog.NameOf(scene)}（{scene}）"
            : $"{what}：没跳成（场景 {scene}）");
    }

    /// <summary>返回场景：在剧院就回进剧院前的地图；否则回上一张地图。</summary>
    private void BackToPreviousScene()
    {
        ushort target = 0;
        if (_battle is { } b && b.Scene == TheaterSceneId && _theaterReturnScene != 0) target = _theaterReturnScene;
        else if (_battle is { } b2 && b2.Scene == _curMapScene) target = _prevMapScene;
        else target = _curMapScene;
        if (target == 0 || target == TheaterSceneId) { SetStatus("返回场景：还没有可返回的地图（先换一张图再用）"); return; }
        JumpFromFun(target, "返回场景");
    }

    private void ResetOnlineClock() => _onlineFrom = DateTime.Now;

    private async Task CalibrateOnlineAsync()
    {
        if (_calibratingOnline) return;
        if (_routineBusy || Replaying ||
            _battle is not { CanInject: true, InBattle: false, MatchRequestAt: 0 } battle ||
            _ticket is not { } ticket)
        {
            SetStatus("校准在线：请进入游戏场景并结束当前对战或操作后再试");
            return;
        }
        _calibratingOnline = true;
        var previousClock = _onlineFrom;
        long sceneRevision = battle.SceneRevision;
        uint account = battle.MyUin;
        int login = _loginAttemptGeneration, load = _loadGameRequest;
        bool Current() => !IsDisposed && !Disposing && !_windowRefreshStopped && !_loginMode &&
            ReferenceEquals(battle, _battle) && ReferenceEquals(ticket, _ticket) &&
            login == _loginAttemptGeneration && load == _loadGameRequest &&
            previousClock == _onlineFrom && sceneRevision == battle.SceneRevision && account == battle.MyUin &&
            !Replaying && battle.SceneReady;
        try
        {
            uint? seconds = await battle.QueryOnlineSecondsAsync();
            if (!Current()) return;
            if (seconds is not { } elapsed) { SetStatus("校准在线：游戏服务器未返回有效时长"); return; }
            _onlineFrom = DateTime.Now.AddSeconds(-elapsed);
            Invalidate(TitleBarClientRect);
            // 显示查询实际返回的值；标题会在本地继续计时，不能用它判断剧院是否免时。
            var serverTime = TimeSpan.FromSeconds(elapsed);
            TheaterTrace.Note($"online-calibrated scene={battle.Scene} seconds={elapsed}");
            SetStatus($"在线时长已校准：服务端 {(int)serverTime.TotalHours:D2}:{serverTime.Minutes:D2}:{serverTime.Seconds:D2}（场景 {battle.Scene}）");
        }
        catch (Exception ex)
        {
            if (Current()) SetStatus("校准在线失败：" + ex.Message);
        }
        finally { _calibratingOnline = false; }
    }

    private void DisconnectFromFun()
    {
        if (_routineBusy || Replaying ||
            _battle is not { CanInject: true, InBattle: false, MatchRequestAt: 0 } battle)
        {
            SetStatus("断开连接：请进入场景，并等对战、匹配或当前操作结束");
            return;
        }
        if (!ConfirmLeaveGame("断开连接", "会断开当前游戏房间连接，保留登录状态。")) return;
        if (_routineBusy || Replaying || !ReferenceEquals(battle, _battle) || !battle.TryDisconnectScene())
        {
            SetStatus("断开连接未完成");
            return;
        }
        ClearPlanBoss();
        SetStatus("已断开当前房间连接");
    }

    // ---------------- 查询助手 ----------------

    private uint DefaultQueryTarget(QueryKind kind) =>
        kind is not (QueryKind.RecordLadder or QueryKind.RecordElement) &&
        _battle is { LastCombatType: 3 or 17 or 21 or 23, LastRivalId: > 0 } b
            ? b.LastRivalId : CurrentGameAccount();

    private uint CurrentReplayAccount()
    {
        if (_ticket is not { } ticket) return 0;
        return uint.TryParse(ticket.AngelUin, out var angel) && angel != 0 ? angel
            : uint.TryParse(ticket.Uin, out var login) ? login : 0;
    }

    private uint CurrentGameAccount()
    {
        if (_ticket is null) return 0;
        uint account = CurrentReplayAccount();
        uint live = _battle is { SceneReady: true } battle ? battle.MyUin : 0;
        return live == 0 ? account : account == 0 || live == account ? live : 0;
    }

    private void SyncSharedDataSettings()
    {
        uint account = CurrentGameAccount();
        uint replayAccount = CurrentReplayAccount();
        BattleRecorder.OnAccountChanged(account);
        SyncReplayAccount(replayAccount);
        if (account != 0 && !SharedDataConsent.EnsureExperienceDefaults(Program.Config, account))
            SetStatus("默认服务设置未保存，请检查本机配置目录权限。");
        if (_ladderHistory is { } history && history.Account != replayAccount) history.Close();
        bool accountChanged = account != _sharedDataAccount;
        if (accountChanged)
        {
            EndSharedDataSession();
            _sharedDataAccount = account;
        }
        var consent = SharedDataConsent.Current(Program.Config, account);
        _battle?.QueryData.SetSharing(SharedDataConsent.Capture(Program.Config, account, SharedDataAccess.QueryUpload));
        _queryPanel?.SetSharing(consent?.ShareQueryData == true, consent is not null, accountChanged);
    }

    private void EndSharedDataSession()
    {
        SharedDataConsent.EndSession(_sharedDataAccount);
        _sharedDataAccount = 0;
        _battle?.QueryData.SetSharing(null);
    }

    private void OpenSharedDataAgreement() => ShowSharedDataAgreement(CurrentGameAccount());

    private bool EnsureSharedDataAgreement(uint account) =>
        SharedDataConsent.Current(Program.Config, account) is not null || ShowSharedDataAgreement(account);

    private bool ShowSharedDataAgreement(uint account)
    {
        bool accepted = SharedDataConsent.Current(Program.Config, account) is not null;
        using var dialog = new SharedDataAgreementDialog(account != 0, accepted);
        var result = dialog.ShowDialog(this);
        if (account == 0 || account != CurrentGameAccount()) return false;
        if (result == DialogResult.Yes)
        {
            bool saved = SharedDataConsent.TryAccept(Program.Config, account);
            SyncSharedDataSettings();
            SetStatus(saved ? "已同意数据协议，共享数据已开启"
                : "协议同意保存失败，线上功能未启用");
            return saved;
        }
        return accepted;
    }

    private async Task<string> RunQueryAsync(QueryKind kind, uint target, CancellationToken ct)
    {
        var permit = SharedDataConsent.Capture(Program.Config, CurrentGameAccount(), SharedDataAccess.QueryLookup);
        if (permit is null) return "请先同意数据协议，再使用查询助手。";
        using var scope = CancellationTokenSource.CreateLinkedTokenSource(ct, permit.Revoked);
        try
        {
            string result = await RunAgreedQueryAsync(kind, target, permit, scope.Token);
            scope.Token.ThrowIfCancellationRequested();
            return result;
        }
        catch (OperationCanceledException) when (permit.Revoked.IsCancellationRequested)
        {
            return "查询已停止。";
        }
    }

    private async Task<string> RunAgreedQueryAsync(QueryKind kind, uint target, SharedDataPermit permit, CancellationToken ct)
    {
        if (kind == QueryKind.Room) return await QueryRoomsAsync(ct);
        if (kind == QueryKind.LadderBoard) return "社区版不保存其他玩家的榜单资料。";
        if (target == 0) return "请在右边填写要查询的 QQ 号。";
        if (await GameQueryResultAsync(kind, target, ct) is { } gameResult) return gameResult;
        bool supportsLocalReplay = kind is QueryKind.LastLineup or QueryKind.RecordLadder or QueryKind.RecordElement;
        string route = kind switch
        {
            QueryKind.Nickname => "nickname",
            QueryKind.RankNumber => "rank-number",
            QueryKind.LastLineup => "lineup",
            QueryKind.RankLadder => "rank-ladder",
            QueryKind.RankElement => "rank-element",
            QueryKind.RecordLadder => "record-ladder",
            QueryKind.RecordElement => "record-element",
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };
        QueryAnswer answer;
        try
        {
            answer = await TianjiQueryClient.LookupAsync(route, target, permit, ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested &&
                                   ex is (System.Net.Http.HttpRequestException or OperationCanceledException
                                       or InvalidOperationException or System.Text.Json.JsonException))
        {
            answer = new("天机共享查询暂不可用。", null, false);
        }
        ct.ThrowIfCancellationRequested();
        if (answer.Found == false)
        {
            if (supportsLocalReplay)
            {
                var local = await LocalReplayQueryAsync(kind, target, ct);
                return local ?? answer.Text + "\n本机回放也没有查到可用记录。";
            }
            return answer.Text;
        }
        if (answer.Team is not { Length: > 0 } team) return answer.Text;
        var catalog = _battle?.Catalog;
        return answer.Text + "\n" + string.Join("\n", team.Select((id, index) =>
            $"{index + 1}. {catalog?.Spirit(id)?.Name ?? $"#{id}"}"));
    }

    private async Task<string?> GameQueryResultAsync(QueryKind kind, uint target, CancellationToken ct)
    {
        if (_battle is not { } battle)
            return kind == QueryKind.RankLadder ? "进入游戏后可查询官方天梯段位。" : null;
        if (kind == QueryKind.RankLadder)
        {
            int? cached = battle.QueryData.LocalLadderRank(battle.MyUin, target, Environment.TickCount64);
            if (cached is null && !Replaying &&
                await battle.QueryRankAsync(target, ct) is { RankLevel: >= 0 and <= 25 } officialRank)
                cached = officialRank.RankLevel;
            return cached is { } level
                ? $"官方天梯段位（{target}）\n{TrainerRank.Text(level)}\n" +
                  (battle.QueryData.CurrentLadderProfile?.Season is { } season ? $"第{season}赛季" : "赛季未知")
                : battle.InBattle || battle.MatchRequestAt != 0
                    ? "官方天梯段位暂未查到。请在对局结束后查询。"
                    : "官方天梯段位暂未查到。";
        }
        if (kind == QueryKind.Nickname)
        {
            var player = battle.Mark(target);
            if (player is null && !Replaying)
                player = await battle.QueryPlayerAsync(target, ct);
            if (player is not null)
                return $"游戏玩家资料 · {player.Nickname}（{target}）\n{TrainerRank.Text(player.TrainerLevel)}";
        }
        if (kind == QueryKind.RankNumber)
        {
            var rows = battle.QueryData.LocalLadder;
            if (rows.Length == 0 && !Replaying)
                rows = await battle.QueryLadderAsync(ct);
            var ranked = rows.FirstOrDefault(row => (uint)row.Rank == target);
            if (ranked.Uin != 0) return FormatRankedPlayer(ranked);
            if (rows.Length > 0) return $"本次官方榜单提供前 {rows.Length} 名，未找到第 {target} 名。";
        }
        if (kind == QueryKind.RankElement && !Replaying &&
            battle.QueryData.LocalRank(battle.MyUin, target, Environment.TickCount64)?.MaxStar is { } knownStar && knownStar.IsValid())
            return $"系别最高段位（{target}）\n{knownStar.Label()}\n来源：近期官方资料缓存";
        if (kind == QueryKind.RankElement && !Replaying &&
            await battle.QueryRankAsync(target, ct) is { MaxStar: { } star })
            return $"系别最高段位（{target}）\n{star.Label()}\n来源：游戏玩家资料";
        return null;
    }

    private static string FormatRankedPlayer(QueryLadder row) =>
        $"游戏天梯榜第 {row.Rank} 名 · {row.Nickname}（{row.Uin}）\n胜点 {row.WinPoint} · 胜场 {row.WinNums}" +
        (row.RankLevel is { } level ? "\n段位 " + TrainerRank.Text(level) : "");

    private Task<string?> LocalReplayQueryAsync(QueryKind kind, uint target, CancellationToken ct)
    {
        var catalog = _battle?.Catalog;
        if (kind == QueryKind.LastLineup && !Replaying && _snap?.State is { } state &&
            state.CombatType is 17 or 21 && state.RivalUin == target && state.RivalSpirits.Count > 0)
            return Task.FromResult<string?>($"本机最近对局 · {state.RivalName}（{target}）\n" +
                string.Join("\n", state.RivalSpirits.Select(p => $"{p.Index}. {catalog?.Spirit(p.Id)?.Name ?? $"#{p.Id}"}")));
        uint account = CurrentGameAccount();
        return Task.Run(() => ReadLocalReplayResult(kind, target, account, catalog, ct), ct);
    }

    private static string? ReadLocalReplayResult(QueryKind kind, uint target, uint account, CombatCatalog? catalog, CancellationToken ct)
    {
        const int scanLimit = 150;
        ReplayLibrary.AdoptLegacy(BattleRecorder.RootDir, account, BattleRecorder.CurrentPath, DateTime.Now);
        int wins = 0, losses = 0, escapes = 0;
        foreach (var file in ReplayLibrary.Files(BattleRecorder.RootDir, account)
                     .OrderByDescending(f => f.LastWriteTimeUtc).Take(scanLimit))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var replay = ReplayPlan.Load(file.FullName);
                int first = replay.FirstStart();
                if (first < 0) continue;
                var start = CombatCodec.DecodeStartResponse(replay.Steps[first].Body);
                if (start.Code.Code != 0 || start.CombatType is not (17 or 21)) continue;
                if (kind == QueryKind.LastLineup)
                {
                    var player = start.MyInfo.Id == target ? start.MyInfo : start.RivalInfo.Id == target ? start.RivalInfo : null;
                    if (player is null || player.Spirits.Count == 0) continue;
                    return $"本机回放阵容 · {player.NickName}（{target}）\n{file.LastWriteTime:yyyy-MM-dd HH:mm}\n" +
                        string.Join("\n", player.Spirits.OrderBy(p => p.Index)
                            .Select(p => $"{p.Index}. {catalog?.Spirit(p.Id)?.Name ?? $"#{p.Id}"}"));
                }
                int type = kind == QueryKind.RecordLadder ? 17 : 21;
                if (start.MyInfo.Id != target || start.CombatType != type) continue;
                for (int i = first + 1; i < replay.Steps.Count; i++)
                {
                    var step = replay.Steps[i];
                    if (step.Cmd == ReplayPlan.CmdStart) break;
                    if (step.Cmd != ReplayPlan.CmdRound) continue;
                    var round = CombatCodec.DecodeFightResult(step.Body);
                    if (round.CombatResInfo is not { Finished: not 0 } end) continue;
                    if (end.Finished == 1) losses++;
                    if (end.Finished == 2) wins++;
                    if (end.Finished == 3) escapes++;
                    break;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // 跳过仍在写入或无法解析的单份回放。
            }
        }
        int total = wins + losses + escapes;
        if (total == 0) return null;
        string mode = kind == QueryKind.RecordLadder ? "天梯" : "系别";
        return $"本机{mode}战绩（{target}） · {total} 场\n胜 {wins} · 负 {losses} · 逃跑 {escapes}\n统计最近最多 {scanLimit} 份本机回放中的完整结算";
    }

    private async Task<string> QueryRoomsAsync(CancellationToken ct)
    {
        if (Replaying || _battle is { InBattle: true }) return "请在对局或回放结束后查询房间。";
        if (_battle is not { } battle || _ticket is not { } gameTicket) return "请先登录游戏后再查询房间。";
        uint account = CurrentGameAccount();
        if (account == 0) return "游戏账号还未就绪，请进入房间后再试。";
        byte[]? ticket = battle.QueryData.RoomToken(account);
        // Flash 登录把 angel_key 填入 64 字节 sessionKey；优先用游戏实际发出的票据（可能刷新过）。
        if (ticket is null && gameTicket.AngelKey.Length == 64 && gameTicket.AngelKey.All(char.IsAsciiHexDigit))
            ticket = Encoding.ASCII.GetBytes(gameTicket.AngelKey);
        if (ticket is null) return "游戏票据还未就绪，请进入房间后再试。";
        IReadOnlyList<LiveProto.DirEntry> rooms;
        try { rooms = await QueryAssistantWire.QueryRoomsAsync(account, ticket, ct); }
        catch (Exception ex) when (!ct.IsCancellationRequested &&
                                   ex is (System.Net.Sockets.SocketException or IOException or InvalidDataException or OperationCanceledException))
        {
            if (!ReferenceEquals(_ticket, gameTicket)) return "游戏账号已切换，请重新查询房间。";
            return "官方房间目录暂未返回结果，请稍后再试。";
        }
        finally { Array.Clear(ticket); }
        if (!ReferenceEquals(_ticket, gameTicket)) return "游戏账号已切换，请重新查询房间。";
        if (rooms.Count == 0) return "房间目录没有返回可用房间。";
        var most = rooms.MaxBy(room => room.Online);
        var least = rooms.MinBy(room => room.Online);
        return $"总在线人数  {rooms.Sum(room => room.Online):N0} 人\r\n" +
               $"人数最多  {most.RoomId} 区（{most.Online} 人）\r\n" +
               $"人数最少  {least.RoomId} 区（{least.Online} 人）";
    }
}
