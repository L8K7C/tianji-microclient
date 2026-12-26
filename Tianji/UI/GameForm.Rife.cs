using System.Runtime.InteropServices;
using Tianji.Core;
using Tianji.Core.Behavior;
using Tianji.Core.Diag;
using Tianji.Core.Media;

namespace Tianji.UI;

public partial class GameForm
{
    private System.Windows.Forms.Timer? _rifePoll;
    private RifeOverlay? _rifeOverlay;
    private IntPtr _rifePipeline;
    private IntPtr _rifeSource;
    private int _rifeRate;
    private RifeLoadProfile _rifeLoad;
    private bool _rifeReducedInference;
    private GameFrameBackend _rifeBackend;
    private bool _rifeExperimentalFallback;
    private Size _rifeSize;
    private bool _rifeStopping;
    private long _rifeLastLog;
    private long _rifeStartedAt;
    private long _rifeInactiveSince;
    private long _rifeLastFrame;
    private uint _rifeLastShown;
    private long _rifeFpsAt;
    private uint _rifeFpsStart;
    private uint _rifeFpsSourceStart;
    private int? _rifeOutputFps;
    private bool _rifeHintShown;
    private bool _rifeWindowMoving;
    private long _rifeMoveEndedAt;
    private long _rifeSceneReadySince;
    private bool _rifeGuardChecked;
    private long _rifeComponentCheckAt;
    private bool _rifeComponentAvailable;
    private RifeSessionGuard? _rifeSession;
    private readonly RifeRecovery _rifeRecovery = new();
    private static string RifeSessionDirectory => AppConfig.OwnPath("rife-sessions");

    private int? VisibleGameFps => _rifeOverlay is { Visible: true } && _rifeOutputFps is int output ? output : GameFps;
    private int EffectiveGamePresentationRate => PlaybackPolicy.EffectivePresentationRate(
        Program.Config.GamePresentationRate, _rifeComponentAvailable);

    private bool RefreshRifeComponentAvailability(long now)
    {
        if (now < _rifeComponentCheckAt) return false;
        _rifeComponentCheckAt = now + 1000;
        bool available = RifeRuntime.Available;
        if (_rifeComponentAvailable == available) return false;
        _rifeComponentAvailable = available;
        if (available) _rifeRecovery.Reset();
        _basicSettings.SyncPresentationRate(available);
        return true;
    }

    private void SelectGamePresentationRate(int rate)
    {
        _rifeComponentCheckAt = 0;
        RefreshRifeComponentAvailability(Environment.TickCount64);
        rate = PlaybackPolicy.EffectivePresentationRate(rate, _rifeComponentAvailable);
        Program.Config.GamePresentationRate = rate;
        Program.Config.Save();
        _basicSettings.SyncPresentationRate(_rifeComponentAvailable);
        SetSpeed(_speedFactor);
        if (rate != 24 && !RifeRuntime.HasSystemVcRuntime())
        {
            SuspendInterpolation("缺少 VC++ 运行库");
            GameDialog.Show(this, GameArea,
                "48 / 60 帧补帧需要微软 VC++ 运行库（x64），当前系统缺少。\n\n"
                + "请用「天机环境管家」一键安装运行库，或安装微软官方 VC++ x64 运行库后再开启。\n"
                + "当前使用原画，保留所选档位的战斗动画提速。",
                "天机 · 缺少运行库", MessageBoxButtons.OK);
            UpdateRifePresentation();
            return;
        }
        _rifeExperimentalFallback = false;
        _rifeRecovery.Reset();
        if (rate == 24)
        {
            SetStatus("画面流畅度 · 已恢复原画");
        }
        else if (_loginMode || _battle is not { SceneReady: true })
        {
            SetStatus($"画面流畅度 · 已选择 {rate} 帧，进入场景后启用");
        }
        else if (!_rifeHintShown)
        {
            _rifeHintShown = true;
            GameDialog.Show(this, GameArea,
                "选择 48 或 60 帧档前，请在游戏内将\n"
                + "「信息模式」「宠物模式」「特效模式」全部设为「标准」。\n\n"
                + "标准模式保留完整战斗动作，画面衔接更自然。",
                "天机 · 画面流畅度", MessageBoxButtons.OK);
        }
        RefreshRifeTimer();
        UpdateRifePresentation();
    }

    private void RefreshRifeTimer()
    {
        if (!_rifeGuardChecked)
        {
            _rifeGuardChecked = true;
            if (!RifeRuntime.IsBundled) _ = Task.Run(RifeComponent.CleanAfterRestart);
            if (RifeSessionGuard.ConsumeInterruptedSession(RifeSessionDirectory))
            {
                ClientDiagnostics.Record("rife_interrupted_session",
                    ClientDiagnostics.Fields(("rate", Program.Config.GamePresentationRate)), critical: true);
                if (EffectiveGamePresentationRate != 24)
                {
                    Trace("rife recovered from interrupted native session");
                    SuspendInterpolation("检测到上次高帧画面意外退出");
                }
            }
        }
        if (EffectiveGamePresentationRate == 24 || _rifePoll is not null) return;
        _rifePoll = new System.Windows.Forms.Timer { Interval = 60 };
        _rifePoll.Tick += (_, _) => UpdateRifePresentation();
        _rifePoll.Start();
    }

    private async void OpenGamePictureSettings()
    {
        var config = Program.Config;
        using var dialog = new GamePictureSettingsDialog(EffectiveGamePresentationRate,
            config.GameReducedInferenceSize, config.GameInterpolationLoad, config.GameFrameBackend,
            RifeRuntime.HasLiteModel, RifeComponent.Installed, RifeRuntime.IsBundled,
            !string.IsNullOrEmpty(config.ExtremeBackgroundImageId), config.LegacyCombatUi48);
        dialog.ChooseStaticBackgroundRequested += async (_, _) =>
        {
            using var picker = new OpenFileDialog { Title = "选择极限模式静态背景", Filter = "静态图片 (*.png;*.jpg;*.jpeg;*.bmp)|*.png;*.jpg;*.jpeg;*.bmp", CheckFileExists = true };
            if (picker.ShowDialog(dialog) != DialogResult.OK) return;
            dialog.SetStaticBackgroundBusy(true);
            try
            {
                byte[] png = await Task.Run(() => StaticBackgroundImage.Prepare(picker.FileName));
                if (!dialog.IsDisposed) dialog.SetStaticBackground(png);
            }
            catch (Exception ex) { if (!dialog.IsDisposed) dialog.StaticBackgroundFailed(); if (!IsDisposed) SetStatus("静态背景：" + ex.Message); }
            finally { if (!dialog.IsDisposed) dialog.SetStaticBackgroundBusy(false); }
        };
        dialog.ImportComponentRequested += async (_, _) =>
        {
            using var picker = new OpenFileDialog
            {
                Title = "导入天机插帧组件",
                Filter = "天机插帧组件 (*.tianjiframe)|*.tianjiframe|插帧组件压缩包 (*.zip)|*.zip",
                CheckFileExists = true,
            };
            if (picker.ShowDialog(dialog) == DialogResult.OK)
                await ChangeRifeComponentAsync(dialog, picker.FileName);
        };
        dialog.RemoveComponentRequested += async (_, _) => await ChangeRifeComponentAsync(dialog, null);
        UiScaling.ApplyForm(dialog, _ui);
        TjTheme.DarkForm(dialog);
        dialog.HandleCreated += (_, _) => AppearanceTheme.ApplyTitleBar(dialog, TjTheme.Dark);
        if (dialog.ShowDialog(this) != DialogResult.OK) return;

        if (dialog.StaticBackgroundChanged)
        {
            try
            {
                var selected = dialog.SelectedStaticBackground;
                string id = selected is null ? "" : await Task.Run(() => StaticBackgroundImage.Save(selected));
                if (IsDisposed) return;
                config.ExtremeBackgroundImageId = id;
            }
            catch (Exception ex) { SetStatus("静态背景保存失败：" + ex.Message); return; }
        }

        bool battleUiChanged = config.LegacyCombatUi48 != dialog.LegacyCombatUi48;
        config.LegacyCombatUi48 = dialog.LegacyCombatUi48;
        if (config.GameInterpolationLoad == dialog.LoadProfile &&
            config.GameReducedInferenceSize == dialog.ReducedInference &&
            config.GameFrameBackend == dialog.Backend && !_rifeExperimentalFallback)
        {
            if (dialog.StaticBackgroundChanged)
            {
                bool saved = config.TrySave();  // 背景配置写入失败时仍尝试应用，并单独提示保存结果。
                SetStatus(saved ? _playbackMovie is { ExtremeSmooth: true, PlaybackEnabled: true }
                    ? "背景设置已保存，正在应用…" : _playbackMovie is { ExtremeSmooth: true }
                    ? "背景设置已保存，播放桥未启用，请刷新重登后应用" : "背景设置已保存，启用极限流畅后应用"
                    : "背景设置写入失败，本次仍尝试应用");
                SyncStaticBackground(force: true);
            }
            else if (battleUiChanged)
                SetStatus(config.TrySave() ? "战斗界面已保存，刷新重登后生效" : "战斗界面设置保存失败");
            return;
        }
        config.GameInterpolationLoad = dialog.LoadProfile;
        config.GameReducedInferenceSize = dialog.ReducedInference;
        config.GameFrameBackend = dialog.Backend;
        bool settingsSaved = config.TrySave();  // 配置写入失败时，画面设置仅对本次运行生效。
        _rifeExperimentalFallback = false;
        _rifeRecovery.Reset();
        SetStatus((dialog.ReducedInference ? "画面设置 · 流畅优先" : "画面设置 · 画质优先")
            + (settingsSaved ? "" : "（设置写入失败，本次运行有效）"));
        RefreshRifeTimer();
        UpdateRifePresentation();
        if (dialog.StaticBackgroundChanged) SyncStaticBackground(force: true);
    }

    private async Task ChangeRifeComponentAsync(GamePictureSettingsDialog dialog, string? packagePath)
    {
        if (RifeRuntime.IsBundled) return;
        var backend = dialog.Backend;
        if (!RifeComponent.Installed && Program.Config.GameFrameBackend == GameFrameBackend.Lite)
            backend = GameFrameBackend.Lite;
        dialog.SetComponentBusy();
        try
        {
            bool filesRemoved = true;
            if (packagePath is not null) await Task.Run(() => RifeComponent.Install(packagePath));
            else filesRemoved = await Task.Run(RifeComponent.Remove);

            if (IsDisposed) return;
            _rifeComponentCheckAt = 0;
            RefreshRifeComponentAvailability(Environment.TickCount64);
            SetSpeed(_speedFactor);
            if (packagePath is not null)
            {
                _rifeExperimentalFallback = false;
                _rifeRecovery.Reset();
                if (EffectiveGamePresentationRate != 24 && !RifeRuntime.HasSystemVcRuntime())
                    SuspendInterpolation("缺少 VC++ 运行库");
                else SetStatus("画面流畅度 · 插帧组件已导入，可在播放控制选择 48 / 60 帧");
                RefreshRifeTimer();
            }
            else
            {
                _rifeRecovery.Suspend();
                SetStatus(filesRemoved ? "画面流畅度 · 插帧组件已移除，已恢复原画"
                    : "画面流畅度 · 已恢复原画，退出所有天机实例后清理插帧组件文件");
            }
            UpdateRifePresentation();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            if (!dialog.IsDisposed)
                ClientMessageBox.Show(dialog, ex is InvalidDataException ? ex.Message : "无法更新插帧组件，请关闭其他天机实例后重试。",
                    "天机 · 插帧组件", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally
        {
            if (!dialog.IsDisposed)
            {
                dialog.UpdateComponent(RifeComponent.Installed, false, RifeRuntime.HasLiteModel, backend);
                dialog.UpdatePresentationRate(EffectiveGamePresentationRate);
            }
        }
    }

    private static string PictureEngineName(GameFrameBackend backend) => backend switch
    {
        GameFrameBackend.NvidiaFlow => "NVIDIA 光流",
        GameFrameBackend.GpuBlocks => "GPU 块匹配",
        GameFrameBackend.Lite => "Lite 模型",
        _ => "经典引擎"
    };

    private void UseStandardPictureEngine(GameFrameBackend backend)
    {
        _rifeExperimentalFallback = true;
        _rifeRecovery.Reset();
        SetStatus($"画面流畅度 · {PictureEngineName(backend)} 暂不可用，正在切回经典引擎");
    }

    private void SetRifeWindowMoving(bool moving)
    {
        _rifeWindowMoving = moving;
        _rifeMoveEndedAt = moving ? 0 : Environment.TickCount64;
        if (_rifePipeline == IntPtr.Zero || !moving) return;
        RifeOverlay.Update(_rifePipeline, 0, 0);
        _rifeOverlay?.Hide();
        _rifeLastFrame = 0;
        UpdateRifeFps(false, default, 0);
    }

    private void UpdateRifePresentation()
    {
        if (SnapshotMode || IsDisposed || !IsHandleCreated) return;
        long now = Environment.TickCount64;
        RefreshRifeComponentAvailability(now);
        var load = Program.Config.GameInterpolationLoad;
        bool reduced = Program.Config.GameReducedInferenceSize;
        var requestedBackend = Program.Config.GameFrameBackend;
        var backend = _rifeExperimentalFallback || !Enum.IsDefined(requestedBackend) ||
            (requestedBackend == GameFrameBackend.Lite &&
                !(RifeRuntime.IsBundled ? RifeRuntime.HasLiteModel : _rifeComponentAvailable))
            ? GameFrameBackend.Standard : requestedBackend;
        int rate = _rifeRecovery.EffectiveRate(EffectiveGamePresentationRate, load, now);
        bool movingOrSettling = _rifeWindowMoving || (_rifeMoveEndedAt != 0 && now - _rifeMoveEndedAt < 180);
        var flash = _flash;
        bool hasSource = flash is { IsDisposed: false, IsHandleCreated: true, Visible: true };
        bool sceneReady = !_loginMode && hasSource && _battle is { SceneReady: true };
        if (!sceneReady) _rifeSceneReadySince = 0;
        else if (_rifeSceneReadySince == 0) _rifeSceneReadySince = now;
        bool canPresent = rate != 24 && sceneReady && now - _rifeSceneReadySince >= 600 &&
            !movingOrSettling && Visible && Enabled && WindowState != FormWindowState.Minimized;
        bool active = canPresent && RifeOverlay.GetForegroundWindow() == Handle;
        bool inBattle = _battleSpeedLocked || _presenceInBattle || _battle?.InBattle == true;
        var bounds = hasSource ? flash!.RectangleToScreen(flash.ClientRectangle) : Rectangle.Empty;
        if (active) _rifeInactiveSince = 0;
        else if (_rifeInactiveSince == 0) _rifeInactiveSince = now;

        if (_rifePipeline != IntPtr.Zero)
        {
            int state = RifeOverlay.GetState(_rifePipeline, out var stats);
            uint exitCode = 0, loaderError = 0, stage = 0;
            if (state is -2 or -6)
            {
                RifeOverlay.GetWorkerStatus(_rifePipeline, out exitCode, out loaderError);
                stage = RifeOverlay.WorkerStage(_rifePipeline);
            }
            string? failure = state switch
            {
                -1 => "暂时无法读取游戏画面",
                -2 when loaderError == 126 => "高帧组件缺少运行依赖，可检查 Visual C++ x64 运行库",
                -2 => "当前设备暂无法启用高帧画面",
                -3 => "当前画面负载较高",
                -4 => "暂时无法切换高帧画面",
                -5 => $"屏幕刷新率低于 {rate} 帧档要求",
                -6 => "高帧组件意外退出",
                -7 => "当前画面可用的中间帧过少",
                0 when active && now - _rifeStartedAt >= 8000 => "高帧画面准备超时",
                _ when stats.BusyForMs >= 750 => "高帧画面响应超时",
                _ => null
            };
            if (failure is not null && !_rifeStopping && rate == _rifeRate &&
                backend == _rifeBackend && reduced == _rifeReducedInference)
            {
                bool moveInterruptedCapture = state == -1 && (_rifeWindowMoving || (_rifeMoveEndedAt != 0 && now - _rifeMoveEndedAt < 700));
                ClientDiagnostics.Record("rife_fallback", ClientDiagnostics.Fields(
                    ("rate", _rifeRate), ("load", (int)_rifeLoad), ("backend", (int)_rifeBackend), ("reduced", _rifeReducedInference),
                    ("status", state), ("workerExit", exitCode), ("loaderError", loaderError), ("stage", stage),
                    ("moving", moveInterruptedCapture), ("inBattle", inBattle), ("shown", stats.Shown), ("generated", stats.Generated),
                    ("inferred", stats.Inferred), ("late", stats.Late), ("dropped", stats.Dropped), ("peakUs", stats.PeakUs),
                    ("busyForMs", stats.BusyForMs)), critical: true);
                var diagnostic = $"rife fallback mode={_rifeRate} load={_rifeLoad} backend={_rifeBackend} status={state} worker_exit=0x{exitCode:X8} loader_error={loaderError} stage={stage} moving={moveInterruptedCapture} in_battle={inBattle} shown={stats.Shown} generated={stats.Generated} inferred={stats.Inferred} late={stats.Late} dropped={stats.Dropped} peak_us={stats.PeakUs}{RifeOverlay.DescribeDrops(_rifePipeline)}";
                Trace(diagnostic);
                if (state is -2 or -3 or -6 or -7) RifeRuntime.WriteDiagnostic(diagnostic);
                bool retryStandard = _rifeBackend != GameFrameBackend.Standard && state is not (-1 or -5);
                if (retryStandard)
                {
                    UseStandardPictureEngine(_rifeBackend);
                    RifeOverlay.Stop(_rifePipeline);
                    _rifeStopping = true;
                }
                else if (moveInterruptedCapture)
                {
                    RifeOverlay.Stop(_rifePipeline);
                    _rifeStopping = true;
                }
                else if (state == -3 || (state == -5 && _rifeRate == 60))
                    SetStatus($"画面流畅度 · {failure}，{_rifeRecovery.OnSlow(_rifeRate, now)}");
                else
                    SuspendInterpolation(failure);
                if (!moveInterruptedCapture && !retryStandard) rate = 24;
                active = false;
            }

            // Keep capture and presentation warm through brief focus changes.
            // Visibility still follows foreground ownership immediately.
            bool inactiveForLong = !active && !movingOrSettling && _rifeInactiveSince != 0 &&
                now - _rifeInactiveSince >= (canPresent ? 5000 : 2000);
            bool keepWarm = canPresent && !inactiveForLong && failure is null;
            string? stopReason = rate != _rifeRate ? "rate_changed" :
                backend != _rifeBackend ? "backend_changed" :
                reduced != _rifeReducedInference ? "strategy_changed" :
                !hasSource ? "source_hidden" : flash!.Handle != _rifeSource ? "source_replaced" :
                !sceneReady ? "scene_loading" : bounds.Size != _rifeSize ? "size_changed" : inactiveForLong ? "inactive" : null;
            if (!_rifeStopping && stopReason is not null)
            {
                Trace($"rife stop reason={stopReason} mode={_rifeRate} shown={stats.Shown} in_battle={inBattle}");
                RifeOverlay.Stop(_rifePipeline);
                _rifeStopping = true;
            }
            if (stats.Done != 0)
            {
                ReleaseRifePresentation();
            }
            else
            {
                if (!_rifeStopping)
                {
                    if (load != _rifeLoad)
                    {
                        RifeOverlay.SetLoad(_rifePipeline, load);
                        _rifeLoad = load;
                    }
                    RifeOverlay.Update(_rifePipeline, keepWarm ? 1 : 0, inBattle ? 1 : 0);
                    if (active && _rifeOverlay!.Bounds != bounds) _rifeOverlay.Bounds = bounds;
                    if (stats.Shown != _rifeLastShown)
                    {
                        _rifeLastShown = stats.Shown;
                        if (keepWarm) _rifeLastFrame = now;
                    }
                    long logInterval = _rifeOutputFps is int fps && fps * 5 < rate * 4 ? 1000 : 5000;
                    if (active && state == 1 && (_rifeLastLog == 0 || now - _rifeLastLog >= logInterval))
                    {
                        if (_rifeLastLog == 0)
                            SetStatus(rate == 48 && Program.Config.GamePresentationRate == 60 && load != RifeLoadProfile.Economy
                                ? $"画面流畅度 · 60 帧自适应，当前使用 48 帧档 · {PictureEngineName(backend)}"
                                : $"画面流畅度 · 已启用 {rate} 帧档 · {PictureEngineName(backend)}");
                        _rifeLastLog = now;
                        Trace($"rife mode={_rifeRate} load={_rifeLoad} in_battle={inBattle} native_fps={GameFps} speed={SpeedFactor:F2} output_fps={_rifeOutputFps} captured={stats.Captured} source={stats.Source} shown={stats.Shown} generated={stats.Generated} inferred={stats.Inferred} late={stats.Late} dropped={stats.Dropped} peak_us={stats.PeakUs}{RifeOverlay.DescribeDrops(_rifePipeline)}");
                    }
                }
                bool showing = !_rifeStopping && active && state == 1 && now - _rifeLastFrame < 600;
                if (!showing && !_rifeStopping && _rifeOverlay!.Visible)
                    Trace($"rife hidden reason={(!active ? (movingOrSettling ? "moving" : "inactive") : state != 1 ? "warming" : "stale_frame")} mode={_rifeRate} in_battle={inBattle} shown={stats.Shown}");
                _rifeOverlay!.Visible = showing;
                UpdateRifeFps(showing, stats, now);
                return;
            }
        }

        if (rate == 24)
        {
            if (_rifeRecovery.IsWaiting && EffectiveGamePresentationRate != 24) return;
            _rifePoll?.Stop();
            _rifePoll?.Dispose();
            _rifePoll = null;
            return;
        }
        if (!active || bounds.Width <= 0 || bounds.Height <= 0) return;
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041))
        {
            SuspendInterpolation("当前 Windows 版本无法安全捕获游戏画面");
            return;
        }
        try
        {
            ClientDiagnostics.Record("rife_start", ClientDiagnostics.Fields(
                ("rate", rate), ("load", (int)load), ("backend", (int)backend), ("reduced", reduced),
                ("width", bounds.Width), ("height", bounds.Height), ("inBattle", inBattle)), critical: true);
            _rifeSession = new RifeSessionGuard(RifeSessionDirectory);
            var modelFolder = RifeRuntime.Ensure();
            if (modelFolder is null) throw new InvalidOperationException("Interpolation runtime unavailable.");
            if (RifeOverlay.WorkerVersion() != 2)
                throw new InvalidOperationException("Isolated interpolation runtime unavailable.");
            _rifeOverlay = new RifeOverlay { Owner = this, Bounds = bounds };
            if (!RifeOverlay.ExcludeFromCapture(_rifeOverlay.Handle))
                throw new InvalidOperationException("Capture exclusion unavailable.");
            _rifePipeline = RifeOverlay.Start(Handle, flash!.Handle, _rifeOverlay.Handle, rate, modelFolder, reduced, backend);
            if (_rifePipeline == IntPtr.Zero) throw new InvalidOperationException("Presenter unavailable.");
            _rifeSource = flash.Handle;
            _rifeRate = rate;
            _rifeLoad = load;
            _rifeReducedInference = reduced;
            _rifeBackend = backend;
            RifeOverlay.SetLoad(_rifePipeline, load);
            _rifeSize = bounds.Size;
            _rifeStartedAt = now;
            _rifeLastLog = 0;
            _rifeLastFrame = 0;
            _rifeLastShown = 0;
            RifeOverlay.Update(_rifePipeline, 1, inBattle ? 1 : 0);
            SetStatus($"画面流畅度 · 正在准备 {rate} 帧档 · {PictureEngineName(backend)}");
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException or InvalidOperationException
            or IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            Trace("rife start: " + ex.Message);
            RifeRuntime.WriteDiagnostic($"rife start mode={rate} backend={backend} hresult=0x{ex.HResult:X8} error={ex.GetType().Name}");
            ClientDiagnostics.Record("rife_start_failed", ClientDiagnostics.Fields(
                ("rate", rate), ("backend", (int)backend), ("hresult", ex.HResult)), critical: true);
            ReleaseRifePresentation();
            if (backend != GameFrameBackend.Standard) UseStandardPictureEngine(backend);
            else SuspendInterpolation("高帧画面暂不可用");
        }
    }

    private void SuspendInterpolation(string reason)
    {
        // 补帧失败只降呈现档。配置档同时决定 Flash 战斗动画倍率。
        _rifeRecovery.Suspend();
        SetStatus($"画面流畅度 · {reason}，已切换原画，保留战斗动画提速");
    }

    private void ReleaseRifePresentation()
    {
        if (_rifePipeline != IntPtr.Zero)
        {
            RifeOverlay.Release(_rifePipeline);
            _rifePipeline = IntPtr.Zero;
        }
        _rifeOverlay?.Dispose();
        _rifeOverlay = null;
        _rifeSession?.Dispose();
        _rifeSession = null;
        _rifeStopping = false;
        UpdateRifeFps(false, default, 0);
    }

    private void UpdateRifeFps(bool showing, RifeOverlay.Stats stats, long now)
    {
        if (!showing)
        {
            if (_rifeFpsAt != 0 && !IsDisposed) Invalidate(TitleBarClientRect);
            _rifeFpsAt = 0;
            _rifeOutputFps = null;
            _rifeRecovery.ResetOutputSamples();
        }
        else if (_rifeFpsAt == 0 || now - _rifeFpsAt >= 1000)
        {
            if (_rifeFpsAt != 0)
            {
                double elapsed = now - _rifeFpsAt;
                double shownFps = unchecked(stats.Shown - _rifeFpsStart) * 1000.0 / elapsed;
                double sourceFps = unchecked(stats.Source - _rifeFpsSourceStart) * 1000.0 / elapsed;
                _rifeOutputFps = (int)Math.Round(shownFps);
                if (elapsed > 1500) _rifeRecovery.ResetOutputSamples();
                else if (_rifeRate == 60 && _rifeRecovery.Observe60Output(shownFps, sourceFps))
                {
                    Trace($"rife adaptive 60->48 output_fps={_rifeOutputFps} source_fps={sourceFps:F1}");
                    SetStatus("画面流畅度 · 60 帧输出持续偏低，正在切换 48 帧档");
                }
            }
            _rifeFpsAt = now;
            _rifeFpsStart = stats.Shown;
            _rifeFpsSourceStart = stats.Source;
            Invalidate(TitleBarClientRect);
        }
    }

    private void DisposeRifePresentation()
    {
        _rifePoll?.Stop();
        _rifePoll?.Dispose();
        _rifePoll = null;
        ReleaseRifePresentation();
    }

    private sealed class RifeOverlay : Form, IClientGameSurface
    {
        private const string Library = "TianjiRifeDisplay.dll";

        public RifeOverlay()
        {
            FormBorderStyle = FormBorderStyle.None;
            AutoScaleMode = AutoScaleMode.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
        }

        protected override bool ShowWithoutActivation => true;
        protected override CreateParams CreateParams
        {
            get
            {
                var parameters = base.CreateParams;
                // NOACTIVATE, NOREDIRECTIONBITMAP, TOOLWINDOW and TRANSPARENT.
                parameters.ExStyle |= 0x08000000 | 0x00200000 | 0x80 | 0x20;
                return parameters;
            }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x0084)
            {
                // HTTRANSPARENT passes hit tests to the game's HWND on this same UI thread.
                m.Result = (IntPtr)(-1);
                return;
            }
            base.WndProc(ref m);
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct Stats
        {
            public uint Shown, Generated, Dropped, PeakUs, Done;
            public uint Captured, Source, Inferred, Late, BusyForMs;
        }

        public static string DescribeDrops(IntPtr pipeline)
        {
            string counters;
            try
            {
                GetDropStats(pipeline, out uint captureQueue, out uint presentationQueue, out uint swapChain);
                counters = $" capture_drop={captureQueue} queue_drop={presentationQueue} swap_drop={swapChain}";
            }
            catch (EntryPointNotFoundException) { return ""; }
            try
            {
                GetPacingStats(pipeline, out uint protectedPairs, out uint resyncs, out uint peakDrawUs, out uint peakQueueDelayUs);
                counters += $" protected_pairs={protectedPairs} resyncs={resyncs} peak_draw_us={peakDrawUs} peak_queue_delay_us={peakQueueDelayUs}";
            }
            catch (EntryPointNotFoundException) { return counters; }
            try
            {
                GetQualityStats(pipeline, out uint rejectedBlends, out uint repairedSeams);
                counters += $" rejected_blends={rejectedBlends} repaired_seams={repairedSeams}";
            }
            catch (EntryPointNotFoundException) { }
            return counters;
        }

        [DllImport(Library, EntryPoint = "rife_display_drop_stats", ExactSpelling = true)]
        private static extern void GetDropStats(IntPtr pipeline, out uint captureQueue, out uint presentationQueue, out uint swapChain);

        [DllImport(Library, EntryPoint = "rife_display_queue_stats", ExactSpelling = true)]
        private static extern void GetQueueStats(IntPtr pipeline, out uint sourceSkipped, out uint sourceQueueDepth, out uint presentationQueueDepth);

        public static bool TryPerformanceDetails(IntPtr pipeline, out uint captureDrops, out uint queueDrops,
            out uint swapDrops, out uint peakDraw, out uint peakDelay, out uint? skipped,
            out uint? sourceDepth, out uint? presentationDepth)
        {
            captureDrops = queueDrops = swapDrops = peakDraw = peakDelay = 0;
            skipped = sourceDepth = presentationDepth = null;
            try
            {
                GetDropStats(pipeline, out captureDrops, out queueDrops, out swapDrops);
                GetPacingStats(pipeline, out _, out _, out peakDraw, out peakDelay);
            }
            catch (EntryPointNotFoundException) { return false; }
            try
            {
                GetQueueStats(pipeline, out uint s, out uint source, out uint presentation);
                skipped = s; sourceDepth = source; presentationDepth = presentation;
            }
            catch (EntryPointNotFoundException) { }
            return true;
        }

        [DllImport(Library, EntryPoint = "rife_display_pacing_stats", ExactSpelling = true)]
        private static extern void GetPacingStats(IntPtr pipeline, out uint protectedPairs, out uint resyncs, out uint peakDrawUs, out uint peakQueueDelayUs);

        [DllImport(Library, EntryPoint = "rife_display_quality_stats", ExactSpelling = true)]
        private static extern void GetQualityStats(IntPtr pipeline, out uint rejectedBlends, out uint repairedSeams);

        [DllImport("user32.dll")]
        public static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetWindowDisplayAffinity(IntPtr window, uint affinity);

        public static bool ExcludeFromCapture(IntPtr window) => SetWindowDisplayAffinity(window, 0x11);

        [DllImport(Library, EntryPoint = "rife_display_start_scaled", ExactSpelling = true, CharSet = CharSet.Unicode)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32)]
        private static extern IntPtr StartScaled(IntPtr owner, IntPtr game, IntPtr overlay, int rate, string models, int reduced);

        [DllImport(Library, EntryPoint = "rife_display_start", ExactSpelling = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr StartOriginal(IntPtr owner, IntPtr game, IntPtr overlay, int rate, string models);

        [DllImport(Library, EntryPoint = "rife_display_start_backend", ExactSpelling = true, CharSet = CharSet.Unicode)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32)]
        private static extern IntPtr StartBackend(IntPtr owner, IntPtr game, IntPtr overlay, int rate, string models,
            int reduced, GameFrameBackend backend);

        public static IntPtr Start(IntPtr owner, IntPtr game, IntPtr overlay, int rate, string models,
            bool reduced, GameFrameBackend backend)
        {
            if (backend != GameFrameBackend.Standard)
                return StartBackend(owner, game, overlay, rate, models, reduced ? 1 : 0, backend);
            return reduced ? StartScaled(owner, game, overlay, rate, models, 1) : StartOriginal(owner, game, overlay, rate, models);
        }

        [DllImport(Library, EntryPoint = "rife_display_worker_version", ExactSpelling = true)]
        public static extern int WorkerVersion();

        [DllImport(Library, EntryPoint = "rife_display_worker_status", ExactSpelling = true)]
        public static extern void GetWorkerStatus(IntPtr pipeline, out uint exitCode, out uint loaderError);

        public static uint WorkerStage(IntPtr pipeline)
        {
            try { return GetWorkerStage(pipeline); }
            catch (EntryPointNotFoundException) { return 0; }
        }

        [DllImport(Library, EntryPoint = "rife_display_worker_stage", ExactSpelling = true)]
        private static extern uint GetWorkerStage(IntPtr pipeline);

        [DllImport(Library, EntryPoint = "rife_display_update", ExactSpelling = true)]
        public static extern void Update(IntPtr pipeline, int active, int battle);

        public static void SetLoad(IntPtr pipeline, RifeLoadProfile load)
        {
            try { SetLoadNative(pipeline, load); }
            catch (EntryPointNotFoundException) { }
        }

        [DllImport(Library, EntryPoint = "rife_display_set_load", ExactSpelling = true)]
        private static extern void SetLoadNative(IntPtr pipeline, RifeLoadProfile load);

        [DllImport(Library, EntryPoint = "rife_display_state", ExactSpelling = true)]
        public static extern int GetState(IntPtr pipeline, out Stats stats);

        [DllImport(Library, EntryPoint = "rife_display_stop", ExactSpelling = true)]
        public static extern void Stop(IntPtr pipeline);

        [DllImport(Library, EntryPoint = "rife_display_release", ExactSpelling = true)]
        public static extern void Release(IntPtr pipeline);
    }
}
