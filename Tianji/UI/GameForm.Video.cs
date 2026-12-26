using System.Drawing;
using Tianji.Core;
using Tianji.Core.Diag;
using Tianji.Core.Media;
using Tianji.Core.Replay;

namespace Tianji.UI;

/// <summary>
/// 对局录屏默认关闭，开启后可在对局结束时导出视频。
/// 开关在回放助手「战斗数据」里（录屏），配置 <see cref="AppConfig.RecordVideo"/>。
///
/// 流程：PVP 对战（天梯 / 系别 / 自由对战；野怪、例程不录；回放助手重播也录，方便把旧对局转成视频）一开打就开录，
/// 结束 2 秒后停（留一点结算画面），右下角弹「导出视频 / 打开文件夹 / 丢弃」。
/// 自动录屏按「存储设置」的目录和总容量保存，帧率和画质在「录屏设置」中选择。
/// 截取区域 = 天机主窗 + 贴边的战斗播报 / 本阵点兵浮窗（计数助手在主窗里）。编码细节见 Core/Media/GameRecorder.cs。
/// 只读屏幕，不发包、不碰 Flash。
/// </summary>
public sealed partial class GameForm
{
    private GameRecorder? _recorder;
    private long _recBattle;            // 正在录 / 已经录过的那一场（BattleStartedAt），一场只录一次
    private bool _videoHooked;
    private bool _videoProbed;          // 本次运行探测过显卡编码器且可用
    private VideoSavedBar? _videoBar;
    private long _nextVideoTrim;
    private Task _videoTrim = Task.CompletedTask;

    private static string VideoDir => RecordingStorage.Current.VideoDirectory;

    private void ShowRecordingStorage()
    {
        var previous = RecordingStorage.Current;
        using var form = new RecordingStorageForm(previous);
        TjTheme.DarkForm(form);
        if (form.ShowDialog(this) != DialogResult.OK) return;
        var saved = RecordingStorage.Current;
        SyncReplayStorageRoot();
        if (form.Migration is { } migration)
        {
            RefreshReplayList();
            SetStatus($"旧文件迁移：已搬 {migration.Moved} 份，去重 {migration.Duplicates} 份，保留 {migration.Kept} 项。");
            return;
        }
        if (saved.VideoLimitGb != previous.VideoLimitGb || !RecordingStorage.SameFolder(previous.VideoDirectory, saved.VideoDirectory))
            _ = Task.Run(() => TrimSavedVideos(saved));
        SetStatus($"存储设置已保存，自动录屏上限 {saved.VideoLimitGb:0.#} GB。");
    }

    private static void TrimSavedVideos(RecordingStorage startedWith)
    {
        var current = RecordingStorage.Current;
        long limit = RecordingStorage.SameFolder(startedWith.VideoDirectory, current.VideoDirectory) ? current.LimitBytes : startedWith.LimitBytes;
        RecordingStorage.TrimVideos(startedWith.VideoDirectory, limit);
    }

    /// <summary>1 秒心跳里调：开录 / 停录 / 刷新截取区域。</summary>
    private void TryGameRecorder()
    {
        SyncReplayStorageRoot();
        var b = _battle;
        var rec = _recorder;
        if (rec is not null)
        {
            var storage = RecordingStorage.Current;
            if (RecordingStorage.SameFolder(Path.GetDirectoryName(rec.FilePath)!, storage.VideoDirectory))
            {
                rec.LimitBytes = storage.LimitBytes;
                long now = Environment.TickCount64;
                if (now >= _nextVideoTrim && _videoTrim.IsCompleted)
                {
                    _nextVideoTrim = now + 15_000;
                    _videoTrim = Task.Run(() => TrimSavedVideos(storage));
                }
            }
            rec.Paused = WindowState == FormWindowState.Minimized;
            if (!rec.Paused) rec.SetRegion(VideoRegion());
            bool over = b is null || !b.InBattle || b.BattleStartedAt != _recBattle;
            bool tailDone = b is null || b.BattleEndedAt == 0 || Environment.TickCount64 - b.BattleEndedAt >= 2000;
            if (over && tailDone) StopGameRecorder();
            return;
        }

        if (!Program.Config.RecordVideo || b is null || !b.InBattle || b.BattleStartedAt == 0 || b.BattleStartedAt == _recBattle) return;
        bool pvp = !b.LastBattleWild && !b.CurrentBattleByRoutine && !_routineBusy;
        if (!pvp && !Replaying) return;
        if (WindowState == FormWindowState.Minimized) return;
        _recBattle = b.BattleStartedAt;

        if (!_videoProbed)
        {
            if (GameRecorder.Probe() is { } why)
            {
                Program.Config.RecordVideo = false;
                try { Program.Config.Save(); } catch { }
                _replayPanel?.SetVideo(false);
                SetStatus("对局录屏已关闭：" + why);
                LogB("video probe failed: " + why);
                return;
            }
            _videoProbed = true;
        }
        StartGameRecorder(b.LastCombatType);
    }

    private void StartGameRecorder(byte combatType)
    {
        HookVideoOnce();
        _videoBar?.Hide();   // 上一场的小条别录进这一场
        var kind = Replaying ? "回放" : combatType == 17 ? "天梯" : "对战";
        var storage = RecordingStorage.Current;
        var file = Path.Combine(storage.VideoDirectory, RecordingStorage.VideoName(kind, DateTime.Now));
        var rec = new GameRecorder(file, VideoRegion(), CurrentVideoPreset(), storage.LimitBytes);
        rec.Finished += r =>
        {
            TrimSavedVideos(storage);
            try { BeginInvoke(new Action(() => OnRecorderFinished(r))); } catch { }
        };
        _recorder = rec;
        rec.Start();
        LogB($"video start {rec.Width}x{rec.Height} {rec.Settings} {file}");
    }

    private void StopGameRecorder()
    {
        var rec = _recorder;
        _recorder = null;
        rec?.Stop();
    }

    private void OnRecorderFinished(GameRecorder r)
    {
        if (ReferenceEquals(_recorder, r)) _recorder = null;
        long bytes = 0;
        try { bytes = new FileInfo(r.FilePath).Length; } catch { }
        LogB($"video done frames={r.Frames} dur={r.Duration} bytes={bytes} fastScale={r.Downgraded} err={r.Error}");
        if (r.Error is not null)
        {
            if (r.Frames == 0) { try { File.Delete(r.FilePath); } catch { } }
            SetStatus("对局录屏失败：" + r.Error);
            return;
        }
        if (IsDisposed) return;
        if (!File.Exists(r.FilePath)) { SetStatus("录屏已按容量上限清理。"); return; }
        if (r.StoppedAtLimit) SetStatus("这场录屏已达容量上限，已保存录到的部分。");
        _videoBar ??= CreateVideoBar();
        _videoBar.ShowFor(this, Bounds, r.FilePath, r.Duration, bytes);
    }

    private VideoSavedBar CreateVideoBar()
    {
        var bar = new VideoSavedBar();
        bar.ExportRequested += ExportVideo;
        bar.OpenRequested += f => OpenVideoFolder(f);
        bar.DiscardRequested += f =>
        {
            try { File.Delete(f); SetStatus("已丢弃本场录像"); } catch (Exception ex) { SetStatus("删除录像失败：" + ex.Message); }
        };
        return bar;
    }

    private void ExportVideo(string file)
    {
        if (!File.Exists(file)) { SetStatus("录像文件不在了（可能已被自动清理）"); return; }
        using var dlg = new SaveFileDialog
        {
            Title = "导出对局视频",
            Filter = "MP4 视频|*.mp4",
            DefaultExt = "mp4", RestoreDirectory = true,
            ClientGuid = new Guid("187cf421-9ba1-4b34-a521-5021d4892efc"),
            FileName = Path.GetFileName(file),
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) { SetStatus("录屏仍在「录屏设置 → 打开录屏文件夹」里。"); return; }
        var dest = dlg.FileName;
        if (!ReplayLibrary.CanExportTo(dest, ".mp4", BattleRecorder.RootDir))
        {
            SetStatus("请在游戏回放文件夹以外的位置保存 MP4 录屏。");
            return;
        }
        if (StringComparer.OrdinalIgnoreCase.Equals(Path.GetFullPath(file), Path.GetFullPath(dest)))
        {
            SetStatus("录屏已保存在这里：" + file);
            return;
        }
        SetStatus("正在导出视频……");
        _ = Task.Run(() =>
        {
            string msg;
            try
            {
                File.Move(file, dest, overwrite: true);
                msg = "视频已导出：" + dest;
            }
            catch (Exception ex) { msg = "导出失败：" + ex.Message; }
            try { BeginInvoke(new Action(() => SetStatus(msg))); } catch { }
        });
    }

    private void OpenVideoFolder(string? select = null)
    {
        try
        {
            var directory = VideoDir;
            bool showFile = select is not null && File.Exists(select);
            if (!showFile) Directory.CreateDirectory(directory);
            var args = showFile ? $"/select,\"{select}\"" : $"\"{directory}\"";
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", args) { UseShellExecute = true });
        }
        catch (Exception ex) { SetStatus("打不开录像文件夹：" + ex.Message); }
    }

    /// <summary>截取区域：主窗 + 可见的战斗播报 / 本阵点兵浮窗（屏幕坐标并集）。</summary>
    private Rectangle VideoRegion()
    {
        var r = Bounds;
        if (_broadcastForm is { IsDisposed: false, Visible: true } bf) r = Rectangle.Union(r, bf.Bounds);
        if (_floating is { IsDisposed: false, Visible: true } fw) r = Rectangle.Union(r, fw.Bounds);
        // 别截到屏幕外（黑块）
        var screen = SystemInformation.VirtualScreen;
        var clipped = Rectangle.Intersect(r, screen);
        return clipped.Width > 16 && clipped.Height > 16 ? clipped : r;
    }

    /// <summary>回放助手「录屏」开关。打开时先探测显卡编码器，没有就拒绝并说明原因。</summary>
    private void OnVideoToggled(bool on)
    {
        if (on && !_videoProbed)
        {
            if (GameRecorder.Probe() is { } why)
            {
                _replayPanel?.SetVideo(false);
                Program.Config.RecordVideo = false;
                try { Program.Config.Save(); } catch { }
                SetStatus("不能开启对局录屏：" + why);
                return;
            }
            _videoProbed = true;
        }
        Program.Config.RecordVideo = on;
        try { Program.Config.Save(); } catch { }
        if (!on) StopGameRecorder();
        SetStatus(on
            ? $"对局录屏已开启（{VideoOptionsText()}）：天梯 / 系别 / 自由对战自动录，打完可导出视频"
            : "对局录屏已关闭");
    }

    private static GameRecorder.VideoPreset CurrentVideoPreset() =>
        GameRecorder.Preset(Program.Config.RecordVideoQuality, Program.Config.RecordVideoFps);

    private static string VideoOptionsText()
    {
        var p = CurrentVideoPreset();
        return $"{GameRecorder.QualityNames[Math.Clamp(Program.Config.RecordVideoQuality, 0, 2)]} · {p.Fps} 帧";
    }

    /// <summary>回放助手「录屏设置」改了帧率 / 画质：下一场生效（正在录的这场不变，换参数要重开编码器）。</summary>
    private void OnVideoOptionsChanged(int fps, int quality)
    {
        Program.Config.RecordVideoFps = fps;
        Program.Config.RecordVideoQuality = quality;
        try { Program.Config.Save(); } catch { }
        SetStatus($"录屏设置：{VideoOptionsText()}" + (_recorder is not null ? "（下一场生效）" : ""));
    }

    private void HookVideoOnce()
    {
        if (_videoHooked) return;
        _videoHooked = true;
        FormClosed += (_, _) =>
        {
            StopGameRecorder();   // 分片 MP4：就算进程先退出，已录部分也能播
            try { _videoBar?.Close(); _videoBar?.Dispose(); } catch { }
        };
    }
}
