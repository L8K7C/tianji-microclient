using Tianji.Core;
using Tianji.Core.Diag;
using Tianji.Core.Net;
using Tianji.Core.Sniff;

namespace Tianji.UI;

public sealed partial class GameForm
{
    // 旧剧院黑幕不再绘制。平行视界和界面校对仍按这个隐藏控件识别主窗口布局。
    private void UpdateTheaterCurtain()
    {
        if (_theaterCurtain is not null) _theaterCurtain.Visible = false;
    }

    private void InitializeTheaterSelection() => _theaterFree = _checks[0];
    private void ClearHeldTheater() => _theaterHeldOnScreen = false;

    private void ResetTheaterFailures()
    {
        _theaterFails = 0;
        _theaterBlocked = false;
    }

    private int _theaterBackgroundRequest;

    private void TryReturnExtremeToTheater()
    {
        if (_theaterFails >= 3)
        {
            if (!_theaterBlocked)
            { _theaterBlocked = true; SetStatus("极限流畅：剧院跳转未成功，已停止自动重试，可手动选择场景。"); }
            return;
        }
        if (_battle is not { } battle || IsDisposed || SnapshotMode || _extremeReloadPending
            || !ExtremeSmoothPolicy.ReturnToTheater(Program.Config.ExtremeSmooth, _playbackMovie?.ExtremeSmooth == true, battle.Scene, Volatile.Read(ref _manualTheaterExit) != 0)
            || !CanApplyExtremeSmooth() || _antiBanPhase != AntiBanPhase.Idle || !battle.IdleForInject
            || Environment.TickCount64 - battle.LastStartReplyAt < 5000
            || Environment.TickCount64 - _lastTheaterJump < 8000) return;
        if (!battle.TryJumpNow(TheaterSceneId, sceneVersion: 1)) return;
        _theaterFails++;
        _lastTheaterJump = Environment.TickCount64;
        HoldShield(SceneSettleMs);
        SetStatus("极限流畅：正在返回大剧院");
    }

    /// <summary>
    /// 点开剧院免时那一刻游戏还在收发（IdleForInject=false）时，短间隔重试到空闲再发，别等 5s 巡检。
    /// 轮询粒度 50ms：空闲门槛本身是 150ms，用 150ms 轮询会多拖一整拍（真机日志里第一次点击因此等了 705ms）。
    /// </summary>
    private async Task RetryTheaterJumpAsync(bool keep, int request)
    {
        for (int i = 0; i < 60 && _theaterFree && !IsDisposed; i++)
        {
            await Task.Delay(50);
            if (IsDisposed || !_theaterFree || _routineBusy || request != Volatile.Read(ref _theaterBackgroundRequest)) return;
            if (_battle is not { SceneReady: true, InBattle: false, MatchRequestAt: 0 } b ||
                b.Scene == TheaterSceneId) return;
            if (!b.IdleForInject) continue;
            if (!b.TryJumpNow(TheaterSceneId, keep, sceneVersion: 1)) continue;
            _lastTheaterJump = Environment.TickCount64;
            SetStatus(keep
                ? $"剧院免时：已发送（就地，画面保持 {b.Scene}）"
                : $"剧院免时：已发送跳转 {b.Scene} → 144，等待场景…");
            return;
        }
    }

    /// <summary>剧院免时：自动待在大剧院（该场景内游戏时长暂停，不消耗防沉迷）。</summary>
    private void ToggleTheaterFree(bool on)
    {
        int request = Interlocked.Increment(ref _theaterBackgroundRequest);
        if (on && Program.Config.TheaterMode == 2) { _checks[0] = false; RefreshTheaterButtons(); SetStatus("社区版不替换场景背景，请选择默认背景"); return; }
        if (on)
        { Interlocked.Exchange(ref _manualTheaterExit, 0); _battle?.ResumeTheaterSceneRouting(); }
        _theaterFree = on;
        RefreshTheaterButtons();
        ResetTheaterFailures();
        Program.Config.TheaterFree = on;
        SaveInteractiveSetting();
        // 「秒切」计时起点：%TEMP%\tianji_battle.log 里
        //   theater request / reply / rolelist 的 dt_click 都相对这一行（任务书 §3 M0）。
        Tianji.Core.Diag.TheaterTrace.Click(on ? "click on" : "click off");
        if (!on)
        {
            _battle?.DisarmSceneHijack();

            var back = _theaterReturnScene;
            if (!_routineBusy && _battle is { SceneReady: true, InBattle: false, MatchRequestAt: 0 } &&
                _battle.Scene == TheaterSceneId
                && back != 0 && back != TheaterSceneId && _battle.JumpRaw(back,
                    _theaterReturnSceneVersion != 0 ? _theaterReturnSceneVersion : (ushort)SceneCatalog.VerOf(back)))
            {
                SetStatus($"剧院免时：已关闭，正在返回地图 {back}");
                return;
            }
            SetStatus("剧院免时：已关闭");
            return;
        }
        // 一键：按真帧发 0x030004；诊断里带上 from，方便定位"为什么这个场景跳不动"
        var from = _battle?.Scene ?? 0;
        if (from != 0 && from != TheaterSceneId)
        { _theaterReturnScene = (ushort)from; _theaterReturnSceneVersion = _battle?.SceneVersion ?? 0; }
        if (IsDisposed || Disposing || request != Volatile.Read(ref _theaterBackgroundRequest) || !_theaterFree || _routineBusy) return;
        if (_battle is { SceneReady: true, InBattle: false, MatchRequestAt: 0 } &&
            from is not 0 and not TheaterSceneId)
        {
            var keep = Program.Config.TheaterMode == 1;   // 就地：画面留在当前地图
            var ok = _battle.TryJumpNow(TheaterSceneId, keep, sceneVersion: 1);
            if (ok)
            {
                _lastTheaterJump = Environment.TickCount64;
                SetStatus(keep
                    ? $"剧院免时：已发送（就地，画面保持 {from}）"
                    : $"剧院免时：已发送跳转 {from} → 144，等待场景…");
                return;
            }
            Tianji.Core.Diag.TheaterTrace.Note($"jump deferred from={from} idle={_battle?.IdleForInject}");
            // 刚进服/刚从战斗出来时游戏还在收发，IdleForInject 为假。别让用户等 5 秒的巡检，
            // 这里自己短间隔重试（游戏一空闲就发），最多 3 秒。
            SetStatus("剧院免时：已开启，正在等游戏空闲后跳转…");
            _ = RetryTheaterJumpAsync(keep, request);
            return;
        }
        SetStatus($"剧院免时：已开启（from={from}），在地图上点任意场景就会跳到 144");
        ApplyTheaterFree(force: true);
    }

    /// <summary>
    /// 剧院免时：不自己造包（服务端会判非法断线）。改为"改写客户端自己发出的 0x030004"：
    /// 在地图上点任意场景，目标会被替换成 144，包由 Flash 自己组，会话合法。
    /// </summary>
    private const ushort BattleFallbackScene = 446;

    /// <summary>
    /// 开战前确保不在大剧院：144 必回 0x0A，开战帧等于白发。
    /// 已经在别的地图就一帧不动（用户要的"原地压"）；只有在剧院里才切到 446。
    /// </summary>
    private async Task<bool> EnsureNotInTheaterAsync(CancellationToken ct)
    {
        var b = _battle;
        if (b is null || !b.SceneReady || b.Scene != TheaterSceneId) return true;
        if (!await JumpToAsync(BattleFallbackScene, ct)) return false;
        return _battle?.Scene != TheaterSceneId;
    }

    /// <summary>切场景并等它真的到（发帧前用）。已经在目标图就直接返回 true。</summary>
    private async Task<bool> JumpToAsync(ushort scene, CancellationToken ct)
    {
        var b = _battle;
        if (b is null || !b.SceneReady) return false;
        if (b.Scene == scene) return true;
        for (int i = 0; i < 10 && !b.IdleForInject; i++) await Task.Delay(40, ct);
        if (!ReferenceEquals(b, _battle) || !b.SceneReady || b.InBattle || b.MatchRequestAt != 0) return false;
        if (b.Scene == scene) return true;
        // 静默切图：画面留在原地，服务端已经过去（免时压 / 微操都走这里）
        bool fromTheater = b.Scene == TheaterSceneId;
        // 绿野擂台用 v2，355/446/144 用 v1；不能沿用上一条切图模板的版本。
        ushort sceneVersion = (ushort)SceneCatalog.VerOf(scene);
        long beforeRevision = b.SceneRevision;
        long beforeDrop = Interlocked.Read(ref b.Tap.DroppedSceneFrames);
        bool silent = b.TryJumpNow(scene, keepCurrentScene: true, sceneVersion: sceneVersion);
        if (silent)
        {
            b.KeepClientScene(scene);
            if (fromTheater) _theaterHeldOnScreen = true;
        }
        else if (b.JumpRaw(scene, sceneVersion)) _theaterHeldOnScreen = false;   // 普通注入会切画面：画面已离开 144
        else return false;
        for (int i = 0; i < 120 && b.Scene != scene; i++) await Task.Delay(25, ct);
        // 状态观察先于缓冲改写；给同一回包的隐藏计数短暂落地时间。
        for (int i = 0; i < 4 && silent && b.Scene == scene && Interlocked.Read(ref b.Tap.DroppedSceneFrames) == beforeDrop; i++)
            await Task.Delay(10, ct);
        bool confirmedHidden = silent && b.Scene == scene && Interlocked.Read(ref b.Tap.DroppedSceneFrames) > beforeDrop;
        ObserveRoutineSceneMove(b, beforeRevision, confirmedHidden);
        if (_routineBusy && (fromTheater || scene == TheaterSceneId))
        {
            RecordRoutineTheaterMove(fromTheater, confirmedHidden);
            if (!fromTheater)
            {
                if (b.Scene == TheaterSceneId) _theaterHeldOnScreen = false;
            }
        }
        LogB($"jump want={scene} ver={sceneVersion} now={b.Scene}");
        return b.Scene == scene;
    }

    private async Task RestoreRoutineFallbackSceneAsync(string title, BattleWatcher battle, object? ticket, ushort scene)
    {
        // 剧院仍由原有收尾负责。这里只还原本次 0x0A 重试临时离开的普通地图。
        if (scene is 0 or TheaterSceneId or BattleFallbackScene || IsDisposed || Disposing || Replaying ||
            !ReferenceEquals(battle, _battle) || !ReferenceEquals(ticket, _ticket) ||
            battle.Scene != BattleFallbackScene || !battle.CanInject || battle.InBattle ||
            battle.MatchRequestAt != 0 || battle.ServerBattleStuck) return;
        try
        {
            if (!await JumpToAsync(scene, CancellationToken.None))
                SetStatus(title + "：例程已停止，返回原场景失败，请手动切图");
        }
        catch (Exception ex)
        {
            LogB($"{title} restore scene={scene} failed: {ex.Message}");
            SetStatus(title + "：返回原场景失败：" + ex.Message);
        }
    }

    /// <summary>
    /// 例程从 144 静默切到 446 后，服务端在 446、画面在 144。
    /// 以前要等剧院免时定时器（收尾 3.5 s + 最多 5 s 一拍）才切回；20:37:15 例程结束、20:37:21 玩家就点了天梯，
    /// 服务端还在 446 → 这把天梯没模型、没技能栏。现在例程一结束就静默切回 144，切回之前点击盾一直盖着。
    /// 不依赖「剧院免时」开关：号是例程自己拉走的，就由例程还回来。
    /// </summary>
    private async Task RestoreHeldTheaterAsync()
    {
        var b = _battle;
        if (b is null) return;
        long endedAt = _routineEndedAt;
        uint account = b.MyUin;
        var ticket = _ticket;
        int login = _loginAttemptGeneration, load = _loadGameRequest;
        bool SameRoutine() => endedAt == _routineEndedAt && !_routineBusy &&
            !IsDisposed && !Disposing && !_loginMode &&
            ReferenceEquals(b, _battle) && b.MyUin == account && ReferenceEquals(ticket, _ticket) &&
            login == _loginAttemptGeneration && load == _loadGameRequest;
        HoldShield(6000);
        bool done = false;
        bool confirmedHidden = false;
        try
        {
            for (int i = 0; i < 100 && !IsDisposed; i++)        // 最多等 5 s 找空档
            {
                await Task.Delay(50);
                if (!SameRoutine()) return;
                if (!b.SceneReady) continue;
                if (b.Scene == TheaterSceneId) { done = true; break; }
                if (b.InBattle || b.MatchRequestAt != 0 || b.ServerBattleStuck || !b.IdleForInject) continue;
                // 静默切回：玩家一直停在天梯赛面板上，重载大剧院会把面板打掉（12.18 的 resync 已撤回，见 12.19）
                long beforeDrop = Interlocked.Read(ref b.Tap.DroppedSceneFrames);
                if (!b.TryJumpNow(TheaterSceneId, keepCurrentScene: true, sceneVersion: 1)) continue;
                b.KeepClientScene(TheaterSceneId, 5000);
                _lastTheaterJump = Environment.TickCount64;
                for (int k = 0; k < 120 && SameRoutine() && b.Scene != TheaterSceneId; k++) await Task.Delay(25);
                done = SameRoutine() && b.Scene == TheaterSceneId;
                confirmedHidden = done && Interlocked.Read(ref b.Tap.DroppedSceneFrames) > beforeDrop;
                LogB($"routine-end back to 144 silent=True ok={done} muted={b.RoutineMutedFrames}");
                break;
            }
        }
        finally
        {
            if (SameRoutine())
            {
                if (done) _theaterHeldOnScreen = false;
                else LogB("routine-end back to 144 FAILED (定时器会再试)");
                bool settled = (b.BattleStartedAt == _routineStartBattle ||
                    (_routineSettledBattleAt != 0 && b.BattleStartedAt == _routineSettledBattleAt)) &&
                    !b.InBattle && b.MatchRequestAt == 0 && !b.ServerBattleStuck;
                CompleteRoutineShieldReturn(confirmedHidden, settled, b.RoutineMuteEndsAt, endedAt);
            }
        }
    }

    /// <summary>进图/切图检查：场景里有共享黑名单玩家就记台账，并首次弹窗提示。</summary>
    private void CheckSceneBlacklist(ushort scene)
    {
        if (_battle is not { } battle) return;
        var hits = battle.BlacklistedInScene();
        if (hits.Count == 0) return;
        foreach (var h in hits)
        {
            try { Tianji.Core.Server.BlacklistLedger.Record(scene, h.Uin, h.Kind, h.Reports); } catch { }
        }
        // 2026-11-30 用户要求：显示对应账号的洛克游戏 ID（带昵称，方便认出是谁），不要只写"洛克ID"四个字。
        string who = string.Join("、", hits.Take(3).Select(h =>
        {
            string nick = _battle.NicknameOf(h.Uin);
            return (nick.Length > 0 ? nick + " " : "") + "（洛克ID " + h.Uin + "）" +
                   "（" + (h.Kind switch { "stall" => "卡加载", "fleet" => "车队", "delay" => "拖延", _ => "已标记" }) +
                   (h.Reports > 0 ? "·" + h.Reports + "人" : "") + "）";
        }));
        SetStatus("本场景有共享黑名单玩家 " + hits.Count + " 人：" + who + "，注意别被卡");
        if (!_blacklistSceneToasted.Add(scene)) return;   // 同一场景只弹一次
        string sceneName = SceneCatalog.NameOf(scene);
        string ledger = "";
        try
        {
            var today = Tianji.Core.Server.BlacklistLedger.Today();
            if (today.Count > 0)
                ledger = "\r\n\r\n今日已在 " + today.Sum(x => x.Count) + " 个场景遇到黑名单（"
                    + string.Join("、", today.Take(3).Select(x => SceneCatalog.NameOf(x.Scene) + " " + x.Count + " 人")) + "）";
        }
        catch { }
        ClientMessageBox.Show(this,
            "当前场景：" + (string.IsNullOrEmpty(sceneName) ? "场景 " + scene : sceneName) + "\r\n\r\n"
            + "这里有共享黑名单玩家 " + hits.Count + " 人：\r\n" + who + ledger
            + "\r\n\r\n建议换个场景/服务器，别在这里跟他们排到。",
            "天机 · 场景黑名单提醒", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    private void ApplyTheaterFree(bool force = false)
    {
        if (!_theaterFree || Volatile.Read(ref _manualTheaterExit) != 0 || _battle is null || IsDisposed || SnapshotMode) return;
        // 极限模式保留乐园培养，不让旧免时复选项把玩家拉离乐园。
        if (Program.Config.ExtremeSmooth && _playbackMovie?.ExtremeSmooth == true && _battle.Scene == 10009)
        { _battle.DisarmSceneHijack(); return; }
        // 防禁赛流程进行中（跳宠物园 / 等玩家点怪 / 打野怪）：不要把号拉回大剧院。
        if (_antiBanPhase != AntiBanPhase.Idle) return;
        // 例程跑着的时候别把号拉回剧院：144 开不了战，「免时压」会被这一下打断。
        // 例程结束后定时器会自己再拉一次（那时才回剧院）。
        if (_routineBusy) return;
        // 1.3 秒后开天梯 → 天梯画面没模型、没技能栏（玩家点不了技能，服务端干等 17.7 秒）。例程结束后先等游戏收完尾。
        if (RoutineSettling) return;

        // 战斗中 / 刚收到开战回包：绝不切图（19:39:42.327 开天梯，42.858 这里注入 446→144，客户端被拽回大剧院）。
        if (_battle.InBattle || _battle.MatchRequestAt != 0 ||
            Environment.TickCount64 - _battle.LastStartReplyAt < 5000) return;

        if (_battle.SceneReady && _battle.Scene == TheaterSceneId)
        {
            _theaterHeldOnScreen = false;
            _battle.DisarmSceneHijack();
            UpdateTheaterCurtain();
            if (force) SetStatus("剧院免时：已在大剧院");
            return;
        }

        var keep = Program.Config.TheaterMode == 1;
        if (!keep && !_theaterBlocked && _theaterFails < 3
            && _battle is { SceneReady: true } && _battle.Scene is not 0 and not TheaterSceneId
            && Environment.TickCount64 - _lastTheaterJump > 8000 && _battle.IdleForInject)
        {
            // 画面本来就停在 144（例程静默切走的）：静默切回，不让 Flash 重载场景。
            // 只有号还在例程的 446 时才算「画面停在 144」；换服 / 走到别的图后这个标记已经不成立（20:43:14 从 13 静默切回过一次）
            if (_battle.Scene != BattleFallbackScene) _theaterHeldOnScreen = false;
            bool silent = _theaterHeldOnScreen;
            if (_battle.TryJumpNow(TheaterSceneId, silent, sceneVersion: 1))
            {
                if (silent) _battle.KeepClientScene(TheaterSceneId, 5000);
                LogB($"theater-free back to 144 silent={silent}");
                _lastTheaterJump = Environment.TickCount64;
                HoldShield(SceneSettleMs);   // 切图后游戏要重载场景：这段时间别让玩家开天梯
                _theaterFails++;
                SetStatus($"剧院免时：重试跳转 {_battle.Scene} → 144（{_theaterFails}/3）…");
                return;
            }
        }
        if (!keep && _theaterFails >= 3 && !_theaterBlocked)
        {
            _theaterBlocked = true;
            SetStatus("剧院免时：服务器未接受跳转（擂台/战斗场景可能禁止切图），先离开再试");
        }

        _battle.ArmSceneHijack(TheaterSceneId);
        UpdateTheaterCurtain();
        if (force) SetStatus("剧院免时：已开启（" + _battle.InjectDiag + "）—— 在地图上点任意场景就会落到 144");
    }
}
