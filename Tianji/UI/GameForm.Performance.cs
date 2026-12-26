using Tianji.Core.Behavior;
using Tianji.Core.Diag;
using Tianji.Core.Net;
using Tianji.Core.Sniff;

namespace Tianji.UI;

public sealed partial class GameForm
{
    private System.Windows.Forms.Timer? _performanceTimer;
    private readonly UiHeartbeatWindow _performanceHeartbeat = new();
    private bool _performanceWasActive;
    private long _performanceLastRecord, _performanceLastPresentationStart, _performancePresentationSession;
    private FlashHost? _performanceFlash;
    private UiWorkMeter? _performanceWork;
    private UiDispatchProbe? _performanceDispatch;
    private System.Threading.Timer? _performanceDispatchTimer;
    private int _performancePostedSamples, _performancePostedPeakMs;
    private uint _performancePostedStalls;
    private long _performanceLastTimerAt;
    private bool _performanceCapturing;
    private BattlePlaybackObservation? _lastPlaybackDiagnostic;
    private BattleWatcher.RivalVisualRepairTarget? _lastRivalVisualRepair;
    private long _lastFlashBattleAt;
    private readonly FlashRenderBudget _flashRenderBudget = new();
    private FlashHost? _bridgeContractFlash;
    private FlashPlaybackMovie? _bridgeContractMovie;
    private int _bridgeContractRequest = -1;
    private bool _readingBridgeContract;

    // 每个成功进场的加载实例只读一次，不用版本文字推断主桥接口是否实际存在。
    private void RecordBridgeContract()
    {
        if (_readingBridgeContract || _flash is not { IsDisposed: false, IsHandleCreated: true } flash) return;
        int request = _activeGameLoadRequest;
        var movie = _playbackMovie;
        if (ReferenceEquals(_bridgeContractFlash, flash) && ReferenceEquals(_bridgeContractMovie, movie)
            && _bridgeContractRequest == request) return;

        // Flash 的 COM 调用可能重入消息循环。每次返回后先核对加载身份，避免把两次进场拼在一起。
        bool Unavailable() => !ClientDiagnostics.Enabled || IsDisposed || Disposing || SnapshotMode
            || _gameLoadsInProgress != 0 || _resourceClosePending || _resourceCloseVerified
            || _roomChangeInProgress || _guideRepairBusy || _battle is not { SceneReady: true }
            || flash.IsDisposed || !flash.IsHandleCreated || !ReferenceEquals(flash, _flash)
            || !ReferenceEquals(movie, _playbackMovie) || request != _loadGameRequest || request != _activeGameLoadRequest;
        if (Unavailable()) return;
        _readingBridgeContract = true;
        try
        {
            bool? stateProbe = movie is { PlaybackEnabled: true } ? flash.ReadCombatStateProbe() is not null : null;
            if (Unavailable()) return;
            bool? navigationProbe = movie is not null ? flash.ReadNativeNavigationHealth() is not null : null;
            if (Unavailable()) return;
            ClientDiagnostics.Record("flash_bridge_contract", ClientDiagnostics.Fields(
                ("metadataVersion", ClientDiagnostics.MetadataVersion), ("loadRequest", request),
                ("privateBridgePrepared", movie is not null), ("preparedBridgeSha256", movie?.PreparedSha256),
                ("playbackEnabled", movie?.PlaybackEnabled), ("extremeSmooth", movie?.ExtremeSmooth),
                ("combatStateProbeObserved", stateProbe), ("navigationV4Observed", navigationProbe)));
            _bridgeContractFlash = flash;
            _bridgeContractMovie = movie;
            _bridgeContractRequest = request;
        }
        catch (Exception ex)
        {
            // 只留异常类型，诊断失败不能中断主窗维护或输出 Flash 返回内容。
            System.Diagnostics.Debug.WriteLine("Flash bridge observation: " + ex.GetType().Name);
        }
        finally { _readingBridgeContract = false; }
    }

    private bool HoldAutomaticMemoryTrim()
    {
        var battle = _battle;
        long lastBattleAt = Math.Max(_lastFlashBattleAt,
            Math.Max(battle?.BattleEndedAt ?? 0, battle?.ServerBattleClosedAt ?? 0));
        // 前台大厅/选宠也要保留已加载资源页，避免每个优化周期清空后开局重新缺页。
        return PerformanceActive || Replaying || _battleSpeedLocked || _routineBusy || battle?.InBattle == true ||
            MemoryPolicy.HoldForBattleTransition(Environment.TickCount64, lastBattleAt, battle?.MatchRequestAt ?? 0);
    }

    private bool PerformanceActive => !SnapshotMode && !IsDisposed && Visible &&
        WindowState != FormWindowState.Minimized && !_loginMode && _battle?.SceneReady == true &&
        _flash is { IsDisposed: false, IsHandleCreated: true, Visible: true } &&
        RifeOverlay.GetForegroundWindow() == Handle;

    private void InitPerformanceDiagnostics()
    {
        if (SnapshotMode) return;
        // 采样也供流畅度保护使用；诊断目录不可写时保护仍要工作。
        _performanceWork = ClientDiagnostics.Enabled ? new UiWorkMeter() : null;
        _performanceHeartbeat.Reset(Environment.TickCount64);
        _performanceLastRecord = Environment.TickCount64;
        _performanceTimer = new System.Windows.Forms.Timer { Interval = 100 };
        _performanceTimer.Tick += (_, _) =>
        {
            try
            {
                if (SnapshotMode || IsDisposed) return;
                long now = Environment.TickCount64;
                bool changed = UpdatePerformanceActivity(now);
                _performanceLastTimerAt = now;
                if (!changed && _performanceWasActive) _performanceHeartbeat.Observe(now);
                if (now - _performanceLastRecord >= 5000) CapturePerformanceDiagnostics();
            }
            catch { /* Diagnostics cannot interrupt gameplay. */ }
        };
        _performanceDispatch = new UiDispatchProbe(action =>
        {
            // BeginInvoke queues one message; no Flash COM calls on the timer thread.
            BeginInvoke(action);
        }, delay =>
        {
            if (SnapshotMode || IsDisposed) return;
            long now = Environment.TickCount64;
            bool changed = UpdatePerformanceActivity(now);
            if (!changed && _performanceWasActive)
            {
                _performancePostedSamples++;
                _performancePostedPeakMs = Math.Max(_performancePostedPeakMs, (int)Math.Min(int.MaxValue, delay));
                if (delay >= 200) _performancePostedStalls++;
            }
            // WM_TIMER can be starved while other UI messages still run. Keep sampling via this independent path.
            if (now - _performanceLastRecord >= 5000) CapturePerformanceDiagnostics();
        });
        var dispatch = _performanceDispatch;
        _performanceDispatchTimer = new System.Threading.Timer(_ => dispatch.Pulse(), null, 250, 250);
        DiagnosticsExportDialog.CapturePerformanceRequested += CaptureExportDiagnostics;
        _performanceTimer.Start();
    }

    private bool UpdatePerformanceActivity(long now)
    {
        bool active = PerformanceActive;
        if (active == _performanceWasActive && _performanceFlash == _flash) return false;
        _performanceDispatch?.ResetWindow();
        _performanceWasActive = active;
        _performanceFlash = _flash;
        _flashRenderBudget.Interrupt();
        if (_flash is not null) _flash.WorkMeter = _performanceWork;
        _performanceHeartbeat.Reset(now);
        _performanceLastTimerAt = _performanceLastRecord = now;
        _performancePostedSamples = _performancePostedPeakMs = 0;
        _performancePostedStalls = 0;
        _performanceWork?.CaptureAndReset();
        if (active && _playbackMovie is { PlaybackEnabled: true }) _flash?.ReadPerformanceSample();
        return true;
    }

    private void CaptureExportDiagnostics()
    {
        _battle?.CaptureConnectionDiagnostics(export: true);
        CapturePerformanceDiagnostics();
    }

    private void CapturePerformanceDiagnostics()
    {
        if (_performanceCapturing) return;
        _performanceCapturing = true;
        try { CapturePerformanceDiagnosticsCore(); }
        catch { /* A failed diagnostic must never interrupt gameplay or export. */ }
        finally { _performanceCapturing = false; }
    }


    private void CapturePerformanceDiagnosticsCore()
    {
        if (SnapshotMode || IsDisposed) return;
        _battle?.CaptureConnectionDiagnostics(export: false);
        long now = Environment.TickCount64;
        UpdatePerformanceActivity(now);
        bool active = _performanceWasActive;
        FlashPerformanceSample? flash = _playbackMovie is { PlaybackEnabled: true } && _flash is { IsDisposed: false }
            ? _flash.ReadPerformanceSample() : null;
        // WM_TIMER可能几十秒未执行，不能把上次tick的时钟当成这份性能窗口的目标。
        FlashPlaybackState? clock = active && _playbackMovie is { PlaybackEnabled: true } ? _flash?.ReadPlaybackState() : null;
        var stats = default(RifeOverlay.Stats);
        int nativeStatus = 0;
        uint captureDrops = 0, queueDrops = 0, swapDrops = 0, peakDraw = 0, peakDelay = 0;
        uint? skipped = null, sourceDepth = null, presentationDepth = null;
        bool details = false;
        if (_rifePipeline != IntPtr.Zero)
        {
            nativeStatus = RifeOverlay.GetState(_rifePipeline, out stats);
            details = RifeOverlay.TryPerformanceDetails(_rifePipeline, out captureDrops, out queueDrops,
                out swapDrops, out peakDraw, out peakDelay, out skipped, out sourceDepth, out presentationDepth);
            if (_rifeStartedAt != _performanceLastPresentationStart)
            {
                _performanceLastPresentationStart = _rifeStartedAt;
                _performancePresentationSession++;
            }
        }
        var sample = new PerformanceSample
        {
            Active = active, InBattle = _battleSpeedLocked || _presenceInBattle || _battle?.InBattle == true,
            VideoRecordingEnabled = Program.Config.RecordVideo, VideoRecordingActive = _recorder?.Running == true,
            MemoryAutoEnabled = Program.Config.IsAutoManagement, MemoryTrimCount = _runtime?.TrimCount,
            MemoryTrimmedBytes = _runtime?.TrimmedBytes,
            GameViewWidth = _flash?.ClientSize.Width ?? 0, GameViewHeight = _flash?.ClientSize.Height ?? 0,
            PresentationActive = _rifePipeline != IntPtr.Zero && !_rifeStopping && _rifeOverlay is { Visible: true },
            RequestedRate = Program.Config.GamePresentationRate, EffectiveRate = _rifePipeline != IntPtr.Zero ? _rifeRate : 24,
            Backend = (int)_rifeBackend, LoadProfile = (int)Program.Config.GameInterpolationLoad,
            ReducedInference = Program.Config.GameReducedInferenceSize, SpeedFactor = SpeedFactor,
            PlaybackStageRate = clock?.StageRate, LadderAnimationPhase = clock?.LadderPhase,
            PresentationSession = _performancePresentationSession, WindowMs = now - _performanceLastRecord,
            UiPeakDelayMs = _performanceHeartbeat.PeakDelayMs, UiP95DelayMs = _performanceHeartbeat.P95DelayMs,
            UiStalls200Ms = _performanceHeartbeat.Stalls200Ms,
            UiPostedSamples = _performancePostedSamples, UiPostedPeakDelayMs = _performancePostedSamples > 0 ? _performancePostedPeakMs : null,
            UiPostedStalls200Ms = _performancePostedStalls,
            UiTimerAgeMs = active ? Math.Max(0, now - _performanceLastTimerAt) : null,
            HostWork = active ? _performanceWork?.CaptureAndReset() : null,
            FlashHealthAvailable = flash.HasValue, FlashWindowMs = flash?.ElapsedMs ?? 0,
            FlashFrames = flash?.Frames ?? 0, FlashSlowFrames = flash?.SlowFrames ?? 0,
            FlashPeakGapMs = flash?.PeakGapMs ?? 0, FlashP95GapMs = flash?.P95GapMs ?? 0,
            FlashTotalMemoryBytes = flash?.TotalMemoryBytes, FlashFreeMemoryBytes = flash?.FreeMemoryBytes,
            Captured = stats.Captured, Source = stats.Source, Shown = stats.Shown, Generated = stats.Generated,
            Inferred = stats.Inferred, Late = stats.Late, Dropped = stats.Dropped, PeakInferUs = stats.PeakUs,
            NativeStatus = nativeStatus, NativeBusyMs = stats.BusyForMs, NativeDetailsAvailable = details,
            CaptureDrops = captureDrops, QueueDrops = queueDrops, SwapDrops = swapDrops,
            PeakDrawUs = peakDraw, PeakQueueDelayUs = peakDelay, SourceSkipped = skipped,
            SourceQueueDepth = sourceDepth, PresentationQueueDepth = presentationDepth,
            TraceDropped = TraceWriter.DroppedLines, TraceFailedBatches = TraceWriter.FailedBatches,
            TracePending = TraceWriter.PendingLines
        };
        ClientDiagnostics.RecordPerformance(sample);
        _performanceLastRecord = now;
        _performanceHeartbeat.NextWindow(now);
        _performancePostedSamples = _performancePostedPeakMs = 0;
        _performancePostedStalls = 0;
        if (!active) _performanceWork?.CaptureAndReset();
        CaptureBattlePlaybackDiagnostics(now);
        RepairMissingRivalVisual(now);
        ObserveFlashRenderBudget(now, active, clock, flash);
    }

    private void ObserveFlashRenderBudget(long now, bool active, FlashPlaybackState? clock, FlashPerformanceSample? flash)
    {
        var battle = _battle;
        long startedAt = battle?.BattleStartedAt ?? 0;
        if (_flashRenderBudget.SetBattle(battle?.InBattle == true ? startedAt : 0)) ApplyBattleQuality();
        bool eligible = active && Program.Config.BattleLowerQuality && !Replaying && !_routineBusy &&
            battle is { InBattle: true, CurrentBattleByRoutine: false, RoutineBattleLease: false,
                CurrentCombatType: 3 or 17 or 21 } && flash is { } window &&
            startedAt > 0 && now - startedAt >= window.ElapsedMs;
        string? actual = eligible ? _flash?.Get("Quality2")?.ToString() : null;
        var wanted = _flashRenderBudget.Observe(battle?.InBattle == true ? startedAt : 0, eligible, clock, flash, actual);
        if (wanted is null || _flash is null) return;
        SetFlashQuality(wanted);
        string? after = _flash.Get("Quality2")?.ToString()?.Trim().ToLowerInvariant();
        bool applied = after == wanted || (wanted == "medium" && after == "low");
        decimal? measuredFps = flash is { ElapsedMs: > 0 } s ? Math.Round(s.Frames * 1000m / s.ElapsedMs, 2) : null;
        ClientDiagnostics.Record("flash_render_budget", ClientDiagnostics.Fields(
            ("from", actual), ("wanted", wanted), ("actual", after), ("applied", applied),
            ("stageRate", clock?.StageRate), ("ladderPhase", clock?.LadderPhase), ("measuredFps", measuredFps)));
        if (applied) ShowStatusHintOnce("flash_render_budget", "已自动减轻战斗画面负载，保持当前帧率设置");
    }

    private void RepairMissingRivalVisual(long now)
    {
        var battle = _battle;
        var flash = _flash;
        var movie = _playbackMovie;
        if (battle is null || _routineBusy || RoutineSettling || ShieldWanted || Replaying || movie is not { PlaybackEnabled: true } ||
            flash is not { IsDisposed: false, IsHandleCreated: true } ||
            battle.ReadRivalVisualRepairTarget(now) is not { } target || _lastRivalVisualRepair == target)
            return;
        // −1 仅代表探针读不到角色。桥内再次确认角色对象实际不存在后才创建。
        if (flash.ReadCombatStateProbe() is not { Available: 1, CombatStageAttached: 1, PluginState: 9, Task: 3,
            Mine.Attached: 1, Rival.Attached: -1 }) return;
        if (IsDisposed || !ReferenceEquals(battle, _battle) || !ReferenceEquals(flash, _flash) ||
            !ReferenceEquals(movie, _playbackMovie) || battle.ReadRivalVisualRepairTarget(Environment.TickCount64) != target)
            return;
        _lastRivalVisualRepair = target;
        bool restored = flash.TryRestoreRivalVisual(target.Round, target.Rival, target.Slot, target.Species);
        ClientDiagnostics.Record("battle_rival_visual_restore", ClientDiagnostics.Fields(
            ("round", target.Round), ("slot", target.Slot), ("species", target.Species), ("restored", restored)));
    }

    private void CaptureBattlePlaybackDiagnostics(long now)
    {
        var battle = _battle;
        if (!ClientDiagnostics.Enabled || battle?.ReadSlowPlayback(now) is not { } playback || _lastPlaybackDiagnostic == playback) return;
        var flash = _flash;
        var movie = _playbackMovie;
        long startedAt = battle.BattleStartedAt, sceneRevision = battle.SceneRevision;
        int generation = battle.Broadcast.Generation;
        bool canProbe = movie is { PlaybackEnabled: true } && flash is { IsDisposed: false, IsHandleCreated: true };
        var events = canProbe ? flash!.ReadCombatEvents() : null;
        var combatState = canProbe ? flash!.ReadCombatStateProbe() : null;
        // Flash COM can reenter the window. Never attach the old observation to a replacement scene or battle.
        if (!ReferenceEquals(battle, _battle) || !ReferenceEquals(flash, _flash) || !ReferenceEquals(movie, _playbackMovie) || IsDisposed ||
            battle.BattleStartedAt != startedAt || battle.SceneRevision != sceneRevision || battle.Broadcast.Generation != generation) return;
        long sampledAt = Environment.TickCount64;
        long tailMs = (playback.ReadyAt ?? sampledAt) - playback.SettledAt;
        long muteUntil = battle.RoutineMuteEndsAt;
        var localState = ClientDiagnostics.Fields(
            ("routineBusy", _routineBusy), ("routineSettling", RoutineSettling),
            ("shieldWanted", ShieldWanted), ("shieldVisible", _routineShield is { IsDisposed: false, Visible: true }),
            ("shieldRemainingMs", Math.Max(0, _shieldHoldUntil - sampledAt)),
            ("muteActive", muteUntil > sampledAt), ("muteIndefinite", muteUntil == long.MaxValue),
            ("muteEndsRemainingMs", muteUntil == long.MaxValue ? (long?)null : Math.Max(0, muteUntil - sampledAt)),
            ("mutedFrames", battle.RoutineMutedFrames), ("sceneRevision", sceneRevision), ("generation", generation),
            ("snapshotRound", battle.Snapshot?.State.Round),
            ("modelInBattle", battle.InBattle), ("presenceInBattle", _presenceInBattle), ("flashBattleLocked", _battleSpeedLocked),
            ("nativePresentationProtected", battle.NativeBattlePresentationProtected),
            ("replaying", Replaying || battle.ReplayActive), ("routineLease", battle.RoutineBattleLease),
            ("routineOrigin", battle.CurrentBattleByRoutine));
        var observed = events?.Select(e => (e.Name, Offset: sampledAt - playback.SettledAt - e.AgeMs))
            .Where(e => e.Offset >= 0 && e.Offset <= tailMs)
            .Select(e => ClientDiagnostics.Fields(("event", e.Name), ("afterResultMs", e.Offset))).ToArray();
        ClientDiagnostics.Record("battle_playback_visual", ClientDiagnostics.Fields(
            ("metadataVersion", ClientDiagnostics.MetadataVersion), ("preparedBridgeSha256", movie?.PreparedSha256),
            ("match", playback.Match), ("round", playback.Round), ("waitingForReady", playback.ReadyAt is null),
            ("durationMs", tailMs), ("movieEndObservedAfterMs", playback.MovieEndAt - playback.SettledAt),
            ("sampledAfterResultMs", Math.Max(0, sampledAt - playback.SettledAt)),
            ("flashEvents", observed), ("combatState", combatState), ("localState", localState)));
        _lastPlaybackDiagnostic = playback;
    }

    private void DisposePerformanceDiagnostics()
    {
        _bridgeContractFlash = null;
        _bridgeContractMovie = null;
        _bridgeContractRequest = -1;
        DiagnosticsExportDialog.CapturePerformanceRequested -= CaptureExportDiagnostics;
        _performanceDispatch?.Dispose();
        _performanceDispatchTimer?.Dispose();
        _performanceDispatchTimer = null;
        _performanceDispatch = null;
        if (_performanceFlash is not null) _performanceFlash.WorkMeter = null;
        if (_flash is not null) _flash.WorkMeter = null;
        _performanceTimer?.Stop();
        _performanceTimer?.Dispose();
        _performanceTimer = null;
        _performanceFlash = null;
    }
}
