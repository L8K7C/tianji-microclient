using Tianji.Core.Behavior;
using Tianji.Core.Combat;
using Tianji.Core.Diag;

namespace Tianji.UI;

public sealed partial class GameForm
{
    // 只在控件接受新 Movie 后重置已应用值。准备失败或取消时，旧画面仍使用原有速度和战斗锁。
    private void ResetPlaybackForAcceptedMovie()
    {
        _battleSpeedLocked = false;
        _lastGameFps = null;
        _configuredSceneFrameRate = null;
        _appliedSpeed = null;
        _configuredBattleSpeed = null;
        _flashRenderBudget.SetBattle(0);
        _playbackState = null;
        _playbackTraceState = null;
        _basicSettings.SetBattleSpeedState(false);
    }

    public void SetSpeed(decimal factor)
    {
        factor = Math.Clamp(factor, 1m, 4m);
        if (_speedFactor != factor) _flashRenderBudget.SetBattle(0);
        _speedFactor = factor;
        int sceneRate = PlaybackPolicy.SceneFrameRate(Program.Config.FrameRateMode);
        if (_playbackMovie is { PlaybackEnabled: true } && _configuredSceneFrameRate != sceneRate &&
            _flash?.TrySetSceneFrameRate(sceneRate) == true)
            _configuredSceneFrameRate = sceneRate;
        if (_playbackMovie is { PlaybackEnabled: true } && _appliedSpeed != _speedFactor && _flash?.TrySetPlaybackSpeed(_speedFactor) == true)
            _appliedSpeed = _speedFactor;
        decimal battleSpeed = WantedBattleSpeed;
        if (_playbackMovie is { PlaybackEnabled: true } && _configuredBattleSpeed != battleSpeed &&
            _flash?.TrySetBattlePlaybackSpeed(battleSpeed) == true)
            _configuredBattleSpeed = battleSpeed;
    }

    private decimal WantedBattleSpeed => PlaybackPolicy.BattleSpeedForRate(
        EffectiveGamePresentationRate, _speedFactor, Replaying, false);

    internal void ChangePlaybackSpeed(decimal factor)
    {
        SetSpeed(Program.Config.ReplayOnly && !Replaying ? 1m : factor);
        RefreshBattlePlaybackLock();
        if (_presenceInBattle) ApplyBattleQuality();
        SetStatus(Program.Config.ReplayOnly && !Replaying ? $"游戏变速：{factor:F2}x 仅在回放时应用"
            : _battleSpeedLocked && _configuredBattleSpeed is { } applied ? $"招式动画：{applied:F2}x，选招按实际秒数计时"
            : _appliedSpeed == _speedFactor || factor == 1m ? $"游戏变速：{factor:F2}x"
            : $"游戏变速：已保存 {factor:F2}x，当前 Flash 未接通变速");
    }

    public decimal SpeedFactor => _battleSpeedLocked
        ? _playbackState is { BattleState: 1 } state ? Math.Round(state.EffectiveFactor, 2) : 1m
        : _speedFactor;

    private void RefreshBattlePlaybackLock()
    {
        if (_playbackMovie is { PlaybackEnabled: true })
        {
            _flash?.SetHostBattleState(_battle?.InBattle);
            _playbackState = _flash?.ReadPlaybackState();
        }
        bool? native = _playbackState is { BattleState: >= 0 } state
            ? state.BattleState == 1 : _playbackMovie is { PlaybackEnabled: true } ? _flash?.IsBattlePlaybackLocked() : null;
        _battleSpeedLocked = native ?? (_battle?.InBattle == true);
        if (_battleSpeedLocked) _lastFlashBattleAt = Environment.TickCount64;
        _basicSettings.SetBattleSpeedState(_battleSpeedLocked, _playbackState is { BattleState: 1 });
    }

    private void UpdateFlashPlayback()
    {
        if (!Visible || WindowState == FormWindowState.Minimized || _flash is null) return;
        RefreshBattlePlaybackLock();
        if (_playbackMovie is not { } movie) return;
        if (Program.Config.ShowGameFps || (movie.PlaybackEnabled && _appliedSpeed != _speedFactor && _speedFactor != 1m))
        {
            double? measured = _flash.SamplePlaybackFps();
            if (measured is >= 0 and <= 240)
                _lastGameFps = ((int)Math.Round(measured.Value), Environment.TickCount64);
        }
        if (!movie.PlaybackEnabled) return;
        SyncStaticBackground();
        if (_configuredSceneFrameRate != PlaybackPolicy.SceneFrameRate(Program.Config.FrameRateMode) ||
            _appliedSpeed != _speedFactor || _configuredBattleSpeed != WantedBattleSpeed)
        {
            SetSpeed(_speedFactor);
            RefreshBattlePlaybackLock();
        }
        TracePlaybackState();
    }

    private void TracePlaybackState()
    {
        decimal wanted = WantedBattleSpeed;
        string state = _playbackState is { } clock
            ? FormattableString.Invariant($"state={clock.BattleState} base={clock.BaseRate:F2} stage={clock.StageRate:F2} effective={clock.EffectiveFactor:F2} battle_factor={clock.BattleFactor:F2} wanted_battle={wanted:F2} ladder_phase={clock.LadderPhase}")
            : $"state=unavailable wanted_battle={wanted:F2}";
        long now = Environment.TickCount64;
        if (_playbackTraceState == state && (!_battleSpeedLocked || now - _playbackLastTrace < 5000)) return;
        _playbackTraceState = state;
        _playbackLastTrace = now;
        Trace($"playback {state} selected_rate={Program.Config.GamePresentationRate} native_fps={GameFps} host_battle={_battle?.InBattle} combat_type={_battle?.CurrentCombatType}");
    }

    /// <summary>写画质：优先 Quality2 字符串，写不进再退回整数 Quality（0 Low / 1 High）。</summary>
    private void SetFlashQuality(string q2)
    {
        if (_flash is null) return;
        if (!_flash.Set("Quality2", q2))
            _flash.Set("Quality", TheaterPolicy.FlashQualityLegacy(q2 == "low" ? 0 : q2 == "medium" ? 1 : 2));
    }

    private int _qualityFixes;

    /// <summary>当前应写给 Flash 的画质：设置里的档位，战斗中按「战斗降质」降一档（TheaterPolicy.BattleQuality2）。</summary>
    private string WantQuality2()
    {
        var normal = TheaterPolicy.FlashQuality2(PlaybackPolicy.Resolve(Program.Config.FrameRateMode, Program.Config.DefaultQuality).Quality);
        var preferred = TheaterPolicy.BattleQuality2(normal, _presenceInBattle, Program.Config.BattleLowerQuality);
        // 2026-11-30（诊断：天梯 2.5x 时桥要求 60 帧，但特效全开实际只有 18~36 帧）：
        // 只在用户开了「战斗降质」时，倍率 ≥1.5 才强制低画质拉真实帧数；
        // 没开战斗降质就尊重用户画质设置，不主动降画质。
        if (_presenceInBattle && Program.Config.BattleLowerQuality && _speedFactor >= 1.5m) return "low";
        return _presenceInBattle && Program.Config.BattleLowerQuality ? _flashRenderBudget.LimitQuality(preferred) : preferred;
    }

    private System.Windows.Forms.Timer? _battleQualityRecheck;

    /// <summary>
    /// 开战/脱战时切画质。战斗插件加载时游戏可能自己写一次 stage.quality，所以开战后 2 秒再核对一次（只一次，不轮询：
    /// 每秒写画质会让 Flash 整屏重绘，见 EnforceFlashQuality 的注释）。
    /// </summary>
    private void ApplyBattleQuality()
    {
        if (_flash is null || !_flash.Ready) return;
        var want = WantQuality2();
        SetFlashQuality(want);
        ClientTraceFiles.Flash(DateTime.Now.ToString("HH:mm:ss.fff") + $" battle-quality inBattle={_presenceInBattle} want={want}");
        if (!_presenceInBattle) { _battleQualityRecheck?.Stop(); return; }
        _battleQualityRecheck ??= new System.Windows.Forms.Timer { Interval = 2000 };
        _battleQualityRecheck.Stop();
        _battleQualityRecheck.Tick -= BattleQualityRecheck;
        _battleQualityRecheck.Tick += BattleQualityRecheck;
        _battleQualityRecheck.Start();
    }

    private void BattleQualityRecheck(object? sender, EventArgs e)
    {
        _battleQualityRecheck?.Stop();
        if (_flash is null || !_flash.Ready || IsDisposed) return;
        var want = WantQuality2();
        var have = (_flash.Get("Quality2")?.ToString() ?? "?").Trim().ToLowerInvariant();
        if (have != want) SetFlashQuality(want);
    }

    /// <summary>
    /// 画质守护（2026-10-31 用户反馈"开了高画质还是和低画质一样糊"）：
    /// Quality 以前只在 LoadMovie 之前设一次；SWF 加载后/切场景时游戏自己写 stage.quality，会把它改回低档。
    /// 这里游戏加载完成时补设一次（不再每秒设：每秒写 Quality 会让 Flash 重绘整屏，用户反馈画面抖动）；前 20 次改写记到 %TEMP%\mx_flash_trace.log 方便核对。
    /// </summary>
    private void EnforceFlashQuality()
    {
        if (_flash is null || !_flash.Ready) return;
        var want = WantQuality2();
        var have = (_flash.Get("Quality2")?.ToString() ?? "?").Trim().ToLowerInvariant();
        ClientTraceFiles.Flash(DateTime.Now.ToString("HH:mm:ss.fff") + $" quality check have={have} want={want}");
        if (have == want) return;
        SetFlashQuality(want);
        if (_qualityFixes++ < 20)
            ClientTraceFiles.Flash(DateTime.Now.ToString("HH:mm:ss.fff") + $" quality {have}->{want}");
    }

    /// <summary>把设置页里"能立刻生效"的项推到 Flash（画质 / 缩放 / 变速）。</summary>
    private void ApplyGameSettings()
    {
        var cfg = Program.Config;
        var playback = PlaybackPolicy.Resolve(cfg.FrameRateMode, cfg.DefaultQuality);
        if (_flash is not null) SetFlashQuality(WantQuality2());   // 战斗中按「战斗降质」
        _flash?.Set("ScaleMode", TheaterPolicy.FlashScaleMode(cfg.Scale));
        _runtime?.ApplyPlayback(playback);
        SyncBattleThrottle();                       // 33/16/0ms 只保留一处节流（刷新泵）
        SetSpeed(cfg.ReplayOnly && !Replaying ? 1m : cfg.SpeedFactor);
    }
}
