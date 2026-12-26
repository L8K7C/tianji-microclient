using System.Drawing;
using Tianji.Core;
using Tianji.Core.Behavior;
using Tianji.Core.Diag;
using Tianji.Core.Net;

namespace Tianji.UI;

public sealed partial class GameForm
{
    // ---------------- 游戏区（沿用原 Flash 容器逻辑） ----------------

    private bool _extremeReloadPending;
    private bool CanApplyExtremeSmooth(bool loading = true) => _battle is { } battle
        && ExtremeSmoothPolicy.ReadyOrRestoring(battle.SceneReady, _playbackMovie?.ExtremeSmooth == true, Program.Config.ExtremeSmooth, battle.Scene)
        && ExtremeSmoothPolicy.CanApply(battle.InBattle, _routineBusy, RoutineSettling, Replaying || battle.ReplayActive,
            battle.MatchRequestAt != 0, loading && _gameLoadsInProgress > 0);
    private void TryApplyExtremeSmooth()
    {
        if (_extremeFallbackHold || !_extremeReloadPending || !CanApplyExtremeSmooth() || _ticket is null || IsDisposed) return;
        _extremeReloadPending = false;
        _ = LoadGameAsync(withScene: true, safeModeChange: true);
    }

    // 设置变更和异步准备期间撤回变更，都按仍在显示的画面判断是否需要重载。
    private bool RefreshExtremeReloadRequest()
    {
        bool wanted = Program.Config.ExtremeSmooth;
        if (_officialGuideFallback && wanted != _fallbackRequestedExtreme)
        {
            _extremeFallbackHold = false;
            _fallbackRequestedExtreme = wanted;
        }
        _extremeReloadPending = NeedsExtremeReload(wanted, _playbackMovie?.ExtremeSmooth,
            _officialGuideFallback, _extremeFallbackHold);
        return _extremeReloadPending;
    }

    private static bool NeedsExtremeReload(bool wanted, bool? loaded, bool fallback, bool hold) =>
        !hold && (loaded.HasValue ? loaded.Value != wanted : fallback && wanted);

    public async void LoadGame(bool withScene = true) => await LoadGameAsync(withScene);

    private async Task ChangeRoomAsync()
    {
        if (_roomChangeInProgress)
        {
            SetStatus("换服正在进行，请勿重复点击");
            return;
        }
        if (_gameLoadsInProgress != 0)
        {
            SetStatus("换服：当前窗口正在加载，请稍后再试");
            return;
        }
        if (_intimacyCts is not null || _teamCts is not null)
        {
            SetStatus("换服：请等当前宠物操作结束");
            return;
        }
        _roomChangeInProgress = true;
        try
        {
            SetStatus("换服：正在检查当前窗口…");
            // Movie 属性赋值成功不代表旧实例已经退出或列表就绪。
            // 完整路径先核对本窗续签，再释放旧控件、清房间记录并加载列表。
            await LoadGameAsync(withScene: false, renewForRoomChange: true, fastRoomSwitch: false);
        }
        catch (Exception ex)
        {
            if (!IsDisposed && !Disposing)
            {
                Trace("room change failed: " + ex.GetType().Name);
                SetStatus("换服：服务器列表加载失败，请重试");
            }
        }
        finally { _roomChangeInProgress = false; }
    }

    private async Task LoadGameAsync(bool withScene, bool renewForRoomChange = false, bool safeModeChange = false,
        bool guideRepair = false, Func<bool>? replayRecoveryAllowed = null, bool fastRoomSwitch = false, Func<bool>? loginFallbackAllowed = null,
        bool bridgeFallback = false)
    {
        _gameLoadsInProgress++;
        try { await LoadGameCoreAsync(withScene, renewForRoomChange, safeModeChange, guideRepair, replayRecoveryAllowed, fastRoomSwitch, loginFallbackAllowed, bridgeFallback); }
        finally { _gameLoadsInProgress--; }
    }

    private async Task LoadGameCoreAsync(bool withScene, bool renewForRoomChange, bool safeModeChange, bool guideRepair,
        Func<bool>? replayRecoveryAllowed, bool fastRoomSwitch, Func<bool>? loginFallbackAllowed, bool bridgeFallback)
    {
        // 换服在资源预检后读取同窗续签一次，直接使用最新的确认结果。
        // 快速换服沿用当前有效票据和现有 Flash 控件，省掉续签、资源预检和重建播放器的等待；
        // 票据失效时由 LoadGameCore 走原失败提示，刷新重登仍可重新授权。
        string? recentLogin = renewForRoomChange ? (fastRoomSwitch ? "current" : null) : AdoptRecentLogin();
        if (_flash is not { } player || _ticket is not { } ticket || _resourceClosePending || _resourceCloseVerified) return;
        // 换房准备期间原游戏仍在运行。失败、取消或被新加载取代时，不能留下一个没有对应游戏的编号。
        int request = renewForRoomChange || loginFallbackAllowed is not null ? _loadGameRequest : ++_loadGameRequest;
        var repairBattle = guideRepair ? _battle : null;
        uint repairAccount = repairBattle?.MyUin ?? 0;
        long repairScene = repairBattle?.SceneRevision ?? 0, repairStarted = repairBattle?.BattleStartedAt ?? 0;
        long confirmedBattle = _battle is { InBattle: true } battle ? battle.BattleStartedAt : 0;
        bool Current() => !IsDisposed && !Disposing && !_resourceClosePending && !_resourceCloseVerified &&
            request == _loadGameRequest && ReferenceEquals(_flash, player) && ReferenceEquals(_ticket, ticket);
        bool TryUseRecentLogin()
        {
            if (!Current()) return false;
            recentLogin = AdoptRecentLogin();
            if (request == _loadGameRequest && ReferenceEquals(_flash, player) && _ticket is { } currentTicket)
                ticket = currentTicket;
            return recentLogin is not null && Current();
        }
        bool MayLeave()
        {
            if (replayRecoveryAllowed?.Invoke() == false || loginFallbackAllowed?.Invoke() == false) return false;
            if (guideRepair && (!CanRepairGuideCache(ignoreOwnLoad: true) || !ReferenceEquals(_battle, repairBattle)
                || repairBattle is null || repairBattle.MyUin != repairAccount || repairBattle.SceneRevision != repairScene
                || repairBattle.BattleStartedAt != repairStarted))
            { SetStatus("修复指南已停止：请在对局、匹配、回放和战前操作结束后重试"); return false; }
            if (safeModeChange && !CanApplyExtremeSmooth(loading: false))
            {
                if (RefreshExtremeReloadRequest()) SetStatus("极限流畅：等待对局、匹配和战前操作结束后生效");
                return false;
            }
            if (!renewForRoomChange || _battle is not { InBattle: true } active || active.BattleStartedAt == confirmedBattle)
                return true;
            SetStatus("换服已取消：等待期间开启了新对局");
            return false;
        }
        if (!MayLeave()) return;
        if (!Current() || !MayLeave()) return;
        if (renewForRoomChange)
        {
            // 资源修复等待期间可能恰好完成官方续签，或旧成功已超过可复用窗口。
            TryUseRecentLogin();
            if (!Current() || !MayLeave()) return;
        }

        if (renewForRoomChange && recentLogin is null && !fastRoomSwitch)
        {
            if (!uint.TryParse(ticket.AngelUin, out uint account) || account == 0)
            {
                SetStatus("换服：当前账号凭证不可用，请刷新重登");
                return;
            }
            SetStatus("换服：正在续签登录凭证…");
            ClientDiagnostics.Record("room_change", new { stage = "renew_started" });
            long renewalStarted = Environment.TickCount64;
            LoginTicket? renewed;
            try { renewed = await RenewWindowLoginAsync(ticket, CancellationToken.None); }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException or
                                      InvalidDataException or System.Xml.XmlException)
            {
                Trace("room ticket renewal unavailable: " + ex.GetType().Name);
                RecordSessionRenewal("room_change", "renew_unavailable", renewalStarted, ex);
                if (!TryUseRecentLogin())
                {
                    if (Current()) SetStatus($"换服未完成：{WindowRenewalFailure.From(ex).Hint}，仍在原房间。");
                    return;
                }
                renewed = ticket;
            }
            if (!Current()) return;
            if (renewed is null && TryUseRecentLogin())
            {
                renewed = ticket;
            }
            if (!Current()) return;
            ClientDiagnostics.Record("room_change", new
            {
                stage = renewed is null ? "renew_not_accepted" : "renew_succeeded",
                rotated = renewed is not null && renewed.AngelKey != ticket.AngelKey,
                login = _loginAttemptGeneration,
                load = request,
                elapsedMs = Environment.TickCount64 - renewalStarted,
            });
            if (renewed is not null)
            {
                _ticket = ticket = renewed;
            }
            if (!MayLeave()) return;
            if (renewed is null)
            {
                Trace("room ticket renewal did not return a key; keeping current game");
                SetStatus("换服未完成：本窗口未取得新登录，可点刷新重登重新授权。");
                return;
            }
            Trace("room ticket renewed");
        }

        bool extreme = Program.Config.ExtremeSmooth;
        FlashPlaybackMovie? movie = null;
        {
            if (!Current() || !MayLeave()) return;
            if (safeModeChange && extreme != Program.Config.ExtremeSmooth)
            {
                RefreshExtremeReloadRequest();
                return;
            }
            bool officialFallback = movie is null;
            string fallbackReason = "社区版仅支持本地战报回放";
            if (renewForRoomChange)
            {
                SetStatus("换服：正在检查战斗资源…");
                bool cacheReady = await Task.Run(CombatPlaybackPatch.PrepareCached);
                if (!Current() || !MayLeave()) return;
                if (!cacheReady)
                {
                    SetStatus("换服未完成：旧版黑屏资源仍被占用，已保留当前游戏。请关闭旧客户端后重试。");
                    return;
                }
                request = ++_loadGameRequest;
                ClientDiagnostics.Record("room_change", ClientDiagnostics.Fields(("stage", "reload"),
                    ("load", request), ("login", _loginAttemptGeneration), ("fromRoom", _battle?.Room),
                ("usedGameRenewal", recentLogin == "game_renewal"), ("loginSource", recentLogin ?? "requested"),
                ("fast", fastRoomSwitch)));
                _probe.Stop();
                SetStatus("换服：正在重置房间选择…");
                long resetStart = Environment.TickCount64;
                // 快速换服直接复用现有 Flash 控件原地重载，省掉重建播放器的近一秒等待；
                // 清理房间记录后立即加载服务器列表。
                if (!fastRoomSwitch) RecreateFlashPlayer();
                var emptyHost = _flash;
                long scanStart = Environment.TickCount64;
                int failures = uint.TryParse(ticket.AngelUin, out uint roomAccount) && roomAccount != 0
                    ? await Task.Run(() => ClearRoomMemory(roomAccount)) : 1;
                bool superseded = IsDisposed || Disposing || _resourceClosePending || _resourceCloseVerified ||
                    request != _loadGameRequest || !ReferenceEquals(emptyHost, _flash) || !ReferenceEquals(ticket, _ticket);
                ClientDiagnostics.Record("room_change", new { stage = "room_memory", failures, superseded,
                playerMs = fastRoomSwitch ? 0 : scanStart - resetStart, scanMs = Environment.TickCount64 - scanStart,
                fast = fastRoomSwitch });
                if (superseded) return;
                SetStatus(failures == 0 ? "换服：正在加载服务器列表…" : "换服：部分房间记录未清除，正在尝试加载服务器列表…");
            }
            else if (replayRecoveryAllowed is not null)
            {
                _probe.Stop();
                RecreateFlashPlayer();
            }
            else if (loginFallbackAllowed is not null)
            {
                if (!Current() || !MayLeave()) return;
                request = ++_loadGameRequest;
                SetStatus("[天机辅助]场景尚未进入，正在加载服务器列表");
            }
            long flashDispatchStarted = Environment.TickCount64;
            LoadGameCore(withScene, movie, extreme, guideRepair ? () => Current() && MayLeave() : null, guideRepair, request,
                officialFallback, fallbackReason, cacheAlreadyPrepared: renewForRoomChange);
            if (renewForRoomChange)
                ClientDiagnostics.Record("room_change", new { stage = "flash_load_returned",
                    elapsedMs = Environment.TickCount64 - flashDispatchStarted });
        }
    }

    private void LoadGameCore(bool withScene, FlashPlaybackMovie? movie, bool requestedExtreme, Func<bool>? mayReload = null,
        bool guideRepair = false, int loadRequest = 0, bool officialFallback = false, string fallbackReason = "",
        bool cacheAlreadyPrepared = false)
    {
        if (_flash is not { } target || _ticket is null) return;
        bool Superseded() => loadRequest != _loadGameRequest || !ReferenceEquals(target, _flash) || IsDisposed || Disposing;
        if (Superseded() || mayReload?.Invoke() == false) return;
        _flash.WorkMeter = _performanceWork;
        _flash.ExternalCall = HandleFlashExternalCall;
        if (_flash.ExternalCallSinkError.Length > 0) Trace("flash-call bridge unavailable: " + _flash.ExternalCallSinkError);
        if (!cacheAlreadyPrepared && !CombatPlaybackPatch.PrepareCached())
        {
            SetStatus("旧版黑屏资源仍被占用，请关闭旧客户端后点刷新重登重试");
            ShowFail("已阻止加载旧版黑屏资源。请关闭旧客户端后重试。");
            return;
        }
        if (mayReload?.Invoke() == false || Superseded()) return;
        void ResetGameConnection()
        {
            ClearPlanBoss();
            _battle?.ResetScene();             // 新连接：旧的场景 socket 不能再用
            ResetEffortBagForConnection();
            ResetHuiyingObservation();
            SyncSharedDataSettings();
            ResetBattleDisplay();
            _floating?.Hide();
            ResetOnlineClock();
            UpdateTheaterCurtain();
        }
        if (!guideRepair) ResetGameConnection();
        try
        {
            HideFail();
            _flash.CreateControl();
            try { _flash.Set("menu", false); } catch { }   // 关掉 Flash 的右键菜单（缩小/显示全部/品质…）
            _battle?.AttachFlash();
            EnsureNewsShield();
            var scene = TheaterPolicy.Resolve(Program.Config.TheaterMode, Program.Config.TheaterScene);
            // 沿用DSH修正后的bool参数；本次官方回退必须按实际加载模式，不能仍按配置强行进极限场。
            var code = ExtremeSmoothPolicy.EntryScene(movie?.ExtremeSmooth == true, scene > 0 ? (int)scene : (int)Program.Config.BackgroundSceneCode);
            // 「更换房间」用新凭证并去掉 scene，让 SWF 回到服务器列表
            var vars = RocoApi.BuildFlashVars(_ticket, withScene ? code : (int?)null, null);
            bool legacyCombatUi = false;
            ApplyGameSettings();
            var swfUrl = RocoApi.MainSwf;
            if (Superseded() || mayReload?.Invoke() == false) return;
            // 指南修复的旧连接尽量保留到全部文件准备结束；不能提早Reset抹掉新匹配标志。
            if (guideRepair) ResetGameConnection();
            if (Superseded()) return;
            // 控件可能同步回调请求旧版界面，因此只提前设置这一项，拒绝或抛错时恢复。
            bool previousLegacyPending = SetLegacyCombatUiPending(legacyCombatUi);
            bool accepted = false;
            string log;
            try
            {
                if (!_flash.TryLoadMovie(swfUrl, vars, out log))
                {
                    if (!Superseded()) SetStatus("游戏控件未接受新资源，原资源已保留；请稍后刷新重登");
                    return;
                }
                accepted = true;
            }
            finally
            {
                if (!accepted && !Superseded()) SetLegacyCombatUiPending(previousLegacyPending);
            }
            if (Superseded()) return;
            _loadGameWithScene = withScene;
            _loadGameGuideRepair = guideRepair;
            _activeGameLoadRequest = loadRequest;
            if (_playbackMovie is { ExtremeSmooth: true } previous)
            {
                var cleanup = previous.RetireAsync();
                _retiredSceneCleanup = _retiredSceneCleanup.IsCompleted ? cleanup : Task.WhenAll(_retiredSceneCleanup, cleanup);
            }
            else _playbackMovie?.Dispose();
            _playbackMovie = movie;
            _officialGuideFallback = officialFallback;
            _extremeFallbackHold = officialFallback;
            _fallbackRequestedExtreme = Program.Config.ExtremeSmooth;
            _extremeReloadPending = !officialFallback && requestedExtreme != Program.Config.ExtremeSmooth;
            _guideFallbackReason = officialFallback
                ? fallbackReason
                : "";
            if (_battle is { } active)
            {
                active.Filter.Enabled = Program.Config.IsCombatMode || EffectiveExtremeSmooth;
                active.SetCombatMode(Program.Config.IsCombatMode || EffectiveExtremeSmooth, preserveOfficialGuide: !EffectiveExtremeSmooth);
            }
            if (officialFallback) Trace("guide official fallback: " + fallbackReason);
            ResetPlaybackForAcceptedMovie();
            try
            {
                File.WriteAllText(Path.Combine(Path.GetTempPath(), "tianji_flash_state.txt"), "load: " + log);
            }
            catch { }
            ClientTraceFiles.Flash(DateTime.Now.ToString("HH:mm:ss.fff") + " LoadGame " + log + $" playback={movie is not null}");
            _probeCount = 0;
            _probe.Start();
            SetStatus(officialFallback ? _guideFallbackReason :
                Program.Config.LegacyCombatUi48 && !legacyCombatUi ? "本次使用默认战斗界面，旧版播放组件未就绪" :
                withScene ? "" : "换服：正在加载服务器列表…");
        }
        catch (Exception ex)
        {
            if (Superseded()) return;
            if (movie is { PlaybackEnabled: true })
            {
                RetryWithoutPlaybackBridge(loadRequest, withScene, guideRepair);
                return;
            }
            SetStatus("加载游戏失败：" + ex.Message);
        }
    }

    private void RetryWithoutPlaybackBridge(int request, bool withScene, bool guideRepair)
    {
        if (request != _loadGameRequest || IsDisposed || Disposing) return;
        _probe.Stop();
        if (guideRepair && !CanRepairGuideCache(ignoreOwnLoad: true))
        { SetStatus("指南修复的播放桥回退已停止：当前对局／匹配保留，请空闲后重试"); return; }
        Trace("playback bridge unavailable, reload with guide isolation only");
        _ = LoadGameAsync(withScene, guideRepair: guideRepair, bridgeFallback: true);
    }

    /// <summary>每 1.5 秒检查播放器。桥未注册时给同一 Movie 留出重试时间。</summary>
    private void ProbeFlash()
    {
        if (_flash is not { } host || _roomChangeInProgress) return;
        int request = _activeGameLoadRequest;
        if (request != _loadGameRequest)
        {
            // 新请求准备中暂停旧探测。若已经取消且没有接管者，不再让旧计时器空转。
            if (_gameLoadsInProgress == 0) _probe.Stop();
            return;
        }
        bool CurrentProbe() => !IsDisposed && !Disposing && ReferenceEquals(host, _flash)
            && request == _activeGameLoadRequest && request == _loadGameRequest;
        _probeCount++;
        int pct = host.PercentLoaded();
        var playing = host.IsPlaying();
        if (!CurrentProbe()) return;
        if (pct >= 60) EnsureNewsShield();     // Flash 窗口建好后挂新闻点击盾
        var state = "p=" + pct + (playing ? " playing" : "");
        try
        {
            File.WriteAllText(Path.Combine(Path.GetTempPath(), "tianji_flash_state.txt"), state);
        }
        catch { }
        ClientTraceFiles.Flash(DateTime.Now.ToString("HH:mm:ss.fff") + " probe#" + _probeCount + " " + state);

        bool waitingForBridge = _playbackMovie is { PlaybackEnabled: true } && !host.PlaybackBridgeReady();
        if (!CurrentProbe()) return;
        if (waitingForBridge)
        {
            bool busy = _battle is { SceneReady: true } or { InBattle: true } or { MatchRequestAt: not 0 }
                || Replaying || _routineBusy || !_loadGameWithScene;
            if (_probeCount < SceneRecoveryPolicy.BridgeProbeLimit) return;
            if (SceneRecoveryPolicy.KeepMovieOnBridgeTimeout(busy, playing, pct))
            {
                _probe.Stop();
                Trace("playback bridge pending; keeping current movie");
                EnforceFlashQuality();
                return;
            }
            RetryWithoutPlaybackBridge(request, _loadGameWithScene, _loadGameGuideRepair);
            return;
        }
        if (pct >= 100 || playing) { _probe.Stop(); SetStatus(_guideFallbackReason); EnforceFlashQuality(); return; }
        if (_probeCount >= 7)
        {
            _probe.Stop();
            ShowFail(state);
        }
    }

    private void ShowFail(string state)
    {
        if (_failPanel is null)
        {
            _failPanel = new Panel { Bounds = TjLayout.GameArea, BackColor = Color.FromArgb(0x16, 0x1B, 0x1F) };
            var title = new Label
            {
                Text = "游戏没有启动起来", ForeColor = Color.White, AutoSize = false,
                Bounds = new Rectangle(0, 200, TjLayout.GameArea.Width, 34),
                TextAlign = ContentAlignment.MiddleCenter,
                Font = UiFont.Pt("Microsoft YaHei UI", 15f, FontStyle.Bold)
            };
            var info = new Label
            {
                Name = "info", ForeColor = Color.FromArgb(0xB8, 0xC4, 0xCC), AutoSize = false,
                Bounds = new Rectangle(60, 240, TjLayout.GameArea.Width - 120, 90),
                TextAlign = ContentAlignment.TopCenter,
                Font = UiFont.Pt("Microsoft YaHei UI", 9f)
            };
            var retry = new Button
            {
                Text = "重新加载", Bounds = new Rectangle(TjLayout.GameArea.Width / 2 - 90, 350, 90, 32),
                FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(0x2E, 0x9E, 0x6B), ForeColor = Color.White
            };
            retry.FlatAppearance.BorderSize = 0;
            retry.Click += (_, _) =>
            {
                if (_loadGameWithScene) LoadGame();
                else _ = ChangeRoomAsync();
            };
            var copy = new Button
            {
                Text = "复制诊断", Bounds = new Rectangle(TjLayout.GameArea.Width / 2 + 6, 350, 90, 32),
                FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(0x2A, 0x31, 0x37), ForeColor = Color.White
            };
            copy.FlatAppearance.BorderSize = 0;
            copy.Click += (_, _) =>
            {
                try { Clipboard.SetText((info.Text ?? "") + "\nstate=" + ((string?)info.Tag ?? "")); } catch { }
            };
            _failPanel.Controls.Add(title);
            _failPanel.Controls.Add(info);
            _failPanel.Controls.Add(retry);
            _failPanel.Controls.Add(copy);
            _chrome.Controls.Add(_failPanel);
            if (Math.Abs(_ui - 1f) >= 0.001f)
            {
                _failPanel.Bounds = S(TjLayout.GameArea);
                UiScaling.Apply(_failPanel, _ui);
            }
        }
        var lbl = _failPanel.Controls["info"] as Label;
        if (lbl is not null)
        {
            lbl.Tag = state;
            lbl.Text = "Flash 状态：" + state + "\n" +
                       "常见原因：票据失效（重新登录）／本机 Flash 被组策略禁用／访问 res.17roco.qq.com 失败。\n" +
                       "也可以在登录窗用「票据直连」换一份 angel_key 再试。";
        }
        _failPanel.Bounds = S(TjLayout.GameArea);
        _failPanel.Visible = true;
        _failPanel.BringToFront();
        SetStatus("游戏未就绪：" + state);
    }

    private void HideFail() => _failPanel?.Hide();

    public void ReloadWithRemotePage() => LoadGame();

    /// <summary>Flash 容器没有 JS 层；保留空实现给旧调用方（ToolbarPanel/JsBridge）。</summary>
    public void ExecScript(string js) { }

    /// <summary>只清本次登录账号的 Flash 本地记录（AngelLocalDataProxy 以账号命名）。</summary>
    private void ClearGameSharedObjects()
    {
        if (!uint.TryParse(_ticket?.AngelUin, out uint account) || account == 0) return;
        ClearRoomMemory(account);
    }

    private static int ClearRoomMemory(uint account)
    {
        int failures = 0;
        string filename = $"localDataProxy_{account}.sol";
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint };
        foreach (var root in new[]
                 {
                     Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                         "Macromedia", "Flash Player", "#SharedObjects"),
                     Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                         "Adobe", "Flash Player", "#SharedObjects"),
                 })
        {
            if (!Directory.Exists(root)) continue;
            try
            {
                foreach (var file in Directory.EnumerateFiles(root, filename, options))
                {
                    var parts = Path.GetRelativePath(root, file).Split(Path.DirectorySeparatorChar);
                    if (parts.Any(p => p.Equals("17roco.qq.com", StringComparison.OrdinalIgnoreCase) ||
                        p.EndsWith(".17roco.qq.com", StringComparison.OrdinalIgnoreCase)))
                    {
                        try { File.Delete(file); }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { failures++; }
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { failures++; }
        }
        return failures;
    }

    private FlashHost MountFlashPlayer()
    {
        var player = new FlashHost { Bounds = S(TjLayout.GameArea) };
        _flash = player;
        _chrome.Controls.Add(player);
        return player;
    }

    private void ReleaseFlashPlayer()
    {
        var previous = _flash;
        _flash = null;
        try { previous?.Dispose(); }
        catch (Exception ex) { Trace("flash dispose " + ex.GetType().Name); }
    }

    /// <summary>重开 Flash 播放器：让 SharedObject / 场景状态从磁盘重新读，不再沿用内存里的房间。</summary>
    private void RecreateFlashPlayer()
    {
        ReleaseFlashPlayer();
        var player = MountFlashPlayer();
        player.BringToFront();
        try { player.CreateControl(); } catch { }
    }
}
