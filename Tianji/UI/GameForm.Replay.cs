using Tianji.Core;
using Tianji.Core.Behavior;
using Tianji.Core.Combat;
using Tianji.Core.Diag;
using Tianji.Core.Replay;
using Tianji.Core.Sniff;

namespace Tianji.UI;

/// <summary>
/// 回放助手标签页：
/// 录制开关 / 录制列表 / 开始·暂停·停止 / 回合快进 / 导入·导出 / 删除·清空。
/// 社区版直接播放本地战报，逐回合更新快照。
/// 安全：只在不在战斗时开始；回放期间暂停 PVE 自动回血 / 卡秒监测 / 卡匹配监测（它们会发包）；
/// 真实开战帧一到立即停止回放；结束时清掉回放留下的"在战斗中"，并标记不触发自动回血。
/// </summary>
public sealed partial class GameForm
{
    private ReplayAssistPanel? _replayPanel;
    private BroadcastForm? _replayReport;
    private bool _replayListLoading, _replayListPending;
    private string _replayStorageRoot = BattleRecorder.RootDir;
    private uint _replayLoginAccount, _replayViewedAccount;
    private string[] _viewedReplayFiles = [];
    private readonly HashSet<uint> _prunedReplayAccounts = new();
    private string? _replayListSelection;
    private LadderHistoryForm? _ladderHistory;
    private CancellationTokenSource? _replayCts;
    private volatile bool _replayPaused;
    private volatile int _replaySkip;
    /// <summary>快进目标回合（0 = 不快进）：途中不等动画结束、出招等待缩短，到了就恢复正常节奏。</summary>
    private volatile int _replayJumpTo;

    /// <summary>回放进行中：主循环里会发包的自动功能都要跳过。</summary>
    private bool Replaying => _replayCts is not null;

    private void EnsureReplayPanel()
    {
        if (_replayPanel is not null) return;
        _replayPanel = new ReplayAssistPanel(Program.Config.RecordBattles,
            Program.Config.RecordLadder, Program.Config.RecordElement, Program.Config.RecordFree, Program.Config.RecordVideo, Program.Config.RecordWild,Program.Config.CombatModeData)
        {
            Bounds = S(TjLayout.Content),
            Visible = false,
        };
        _replayPanel.SetUiScale(_ui);
        BottomHost.Controls.Add(_replayPanel);   // 平行视界下在拓展窗
        TjTheme.DarkControlTree(_replayPanel);
        _replayPanel.RefreshRequested += () => RefreshReplayList();
        _replayPanel.AccountSelected += SelectReplayAccount;
        _replayPanel.LocalHistoryRequested += OpenLadderHistory;
        // 天机回影网站已下线，回放助手不再提供跳转回影入口。
        SyncSharedDataSettings();
        // 2026-11-27 用户要求：录制锁死，玩家不能关闭；这里恒按开启处理（录屏走独立开关）。
        _replayPanel.RecordChanged += _ =>
        {
            Program.Config.RecordBattles = true;
            if (_battle is not null) _battle.RecordFrames = true;
            SetStatus("回放助手：对局录制已锁定，始终开启（录屏可自行开关）");
        };
        _replayPanel.VideoChanged += OnVideoToggled;           // 对局录屏（GameForm.Video.cs）
        _replayPanel.OpenVideosRequested += () => OpenVideoFolder();
        _replayPanel.StorageSettingsRequested += ShowRecordingStorage;
        _replayPanel.SetVideoOptions(Program.Config.RecordVideoFps, Program.Config.RecordVideoQuality);
        _replayPanel.ReplayModeChanged+=value=>{Program.Config.CombatModeData=value;try{Program.Config.Save();}catch{}};
        _replayPanel.VideoOptionsChanged += OnVideoOptionsChanged;
        _replayPanel.RangeChanged += (ladder, element, free, wild) =>
        {
            Program.Config.RecordLadder = ladder;
            Program.Config.RecordElement = element;
            Program.Config.RecordFree = free;
            Program.Config.RecordWild = wild;
            try { Program.Config.Save(); } catch { }
            SetStatus(wild ? "回放助手：已开启野怪/NPC录制（需同时勾选“录制”）" : "回放助手：已关闭野怪/NPC录制");
        };
        _replayPanel.StartRequested += (file, mirror) => _ = PlayReplayAsync(file, mirror);
        _replayPanel.PauseRequested += () =>
        {
            _replayPaused = !_replayPaused;
            _replayPanel?.SetPlaying(true, _replayPaused);
        };
        _replayPanel.StopRequested += () => _replayCts?.Cancel();
        _replayPanel.SkipRoundRequested += () => Interlocked.Increment(ref _replaySkip);
        _replayPanel.JumpRequested += n =>
        {
            _replayJumpTo = n;
            if (_replayPaused) { _replayPaused = false; _replayPanel?.SetPlaying(true, false); }   // 快进自动继续
            SetStatus($"回放助手：快进到第 {n} 回合");
        };
        _replayPanel.ImportRequested += ImportReplay;
        _replayPanel.ExportRequested += ExportReplay;
        _replayPanel.DeleteRequested += file => _ = RemoveReplaysAsync([file]);
        _replayPanel.ManageRequested += OpenReplayFilesDialog;
    }

    private void OpenLadderHistory()
    {
        uint account = CurrentReplayAccount();
        if (account == 0)
        {
            SetStatus("本机天梯战绩：请先登录游戏账号。");
            return;
        }
        if (_ladderHistory is { IsDisposed: false } existing && existing.Account == account)
        {
            existing.Activate();
            return;
        }

        _ladderHistory?.Close();
        var history = new LadderHistoryForm(account, _battle?.Catalog ?? GameData.Current,
            () => !IsDisposed && CurrentReplayAccount() == account);
        _ladderHistory = history;
        history.FormClosed += (_, _) => { if (ReferenceEquals(_ladderHistory, history)) _ladderHistory = null; };
        history.Show(this);
    }

    /// <summary>
    /// 第一次打开回放助手时清理没有有效开战帧的空壳；保留有效玩家及野怪/NPC回放。
    /// </summary>
    private void PruneReplaysOnce(uint account)
    {
        if (account == 0 || !_prunedReplayAccounts.Add(account)) return;
        string root = _replayStorageRoot;
        _ = Task.Run(() =>
        {
            int n = 0;
            try { n = Tianji.Core.Behavior.RecordPolicy.Prune(ReplayLibrary.AccountDirectory(root, account), DateTime.Now); } catch { }
            if (n <= 0) return;
            LogB($"replay: pruned {n} invalid / empty recordings");
            try
            {
                BeginInvoke(new Action(() =>
                {
                    if (IsDisposed || Disposing || account != CurrentGameAccount() || account != _replayViewedAccount ||
                        !RecordingStorage.SameFolder(root, BattleRecorder.RootDir)) return;
                    RefreshReplayList();
                    if (_replayPanel?.Visible == true)
                        SetStatus($"回放助手：已清理 {n} 份无效/空录像（有效野怪/NPC回放保留）");
                }));
            }
            catch { }
        });
    }

    private void ShowReplayTab(bool show)
    {
        if (show) EnsureReplayPanel();
        if (_replayPanel is null) return;
        if (show) _replayPanel.BringToFront();
        _replayPanel.Visible = show;
        if (show) RefreshReplayList(queueIfBusy: false);
    }

    private void RefreshReplayList(string? select = null, bool queueIfBusy = true)
    {
        if (_replayPanel is not { IsDisposed: false } panel || IsDisposed || Disposing) return;
        if (select is not null) _replayListSelection = select;
        if (_replayListLoading)
        {
            // 快速离开再进入复用当前读盘。手动刷新、导入或删除需读取最新目录。
            _replayListPending |= queueIfBusy;
            return;
        }
        _ = RefreshReplayListAsync(panel);
    }

    private void SyncReplayAccount(uint account)
    {
        if (_replayLoginAccount == account) return;
        _replayLoginAccount = account;
        ClientDiagnostics.Record("replay_account_sync", ClientDiagnostics.Fields(
            ("ticketAccountKnown", account != 0), ("sceneReady", _battle?.SceneReady == true),
            ("gameAccountMatches", account != 0 && CurrentGameAccount() == account)));
        _replayCts?.Cancel();
        if (_replayPanel is { } panel) SetReplayAccounts(panel, account == 0 ? [] : [new(account)], account, account);
        ChangeReplayView(account);
    }

    private void SelectReplayAccount(uint account)
    {
        uint login = CurrentReplayAccount();
        if (_replayLoginAccount != login) { SyncReplayAccount(login); return; }
        if (login == 0 || account == 0 || account == _replayViewedAccount || Replaying) return;
        ChangeReplayView(account);
    }

    private void ChangeReplayView(uint account)
    {
        _replayViewedAccount = account;
        _viewedReplayFiles = [];
        _replayReport?.Close();
        _replayListSelection = null;
        _replayPanel?.SetFiles([]);
        _replayPanel?.SetState(account == 0 ? "点击「打开录像」直接播放本地战报。" : "选择一份录像，再点「开始回放」。");
        _replayPanel?.SetProgress(0, 0);
        if (_replayListLoading) _replayListPending = true;
        else if (_replayPanel?.Visible == true) RefreshReplayList();
    }

    private void SyncReplayStorageRoot()
    {
        string root = BattleRecorder.RootDir;
        if (Replaying || RecordingStorage.SameFolder(_replayStorageRoot, root)) return;
        _replayStorageRoot = root;
        _prunedReplayAccounts.Clear();
        _ladderHistory?.Close();
        ChangeReplayView(_replayViewedAccount);
    }

    private bool IsOwnReplayView(uint account) =>
        account != 0 && account == _replayLoginAccount && account == _replayViewedAccount && account == CurrentGameAccount()
        && RecordingStorage.SameFolder(_replayStorageRoot, BattleRecorder.RootDir);

    private bool IsViewedReplay(string file) => _replayLoginAccount != 0 && _replayLoginAccount == CurrentReplayAccount()
        && StringComparer.OrdinalIgnoreCase.Equals(file, _replayPanel?.SelectedFile);

    private void SetReplayAccounts(ReplayAssistPanel panel, ReplayAccount[] accounts, uint login, uint viewed)
    {
        var names = accounts.Select(account =>
        {
            string? local = _battle?.NicknameOf(account.Id)?.Trim();
            return (account.Id == login || account.Nickname is null) && !string.IsNullOrEmpty(local) && !local.Any(char.IsControl)
                ? account with { Nickname = local } : account;
        }).ToArray();
        panel.SetAccounts(names, login, viewed);
    }

    private async Task RefreshReplayListAsync(ReplayAssistPanel panel)
    {
        _replayListLoading = true;
        try
        {
            do
            {
                uint account = CurrentReplayAccount();
                SyncReplayAccount(account);
                _replayListPending = false;
                uint viewed = _replayViewedAccount;
                string? keep = _replayListSelection ?? panel.SelectedFile;
                (ReplayAccount[] Accounts, List<(string Label, string Path)> Files, string[] AllPaths) library;
                string root = _replayStorageRoot;
                bool allowMaintenance = account != 0 && account == CurrentGameAccount();
                try { library = await Task.Run(() => ReadReplayList(root, account, viewed, keep, allowMaintenance)); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    if (!panel.IsDisposed && account == CurrentReplayAccount() && viewed == _replayViewedAccount)
                        panel.SetState("暂时读不到本机录像，请点刷新重试。");
                    continue;
                }
                if (IsDisposed || Disposing || panel.IsDisposed || !ReferenceEquals(_replayPanel, panel)) return;
                SyncReplayStorageRoot();
                if (!RecordingStorage.SameFolder(root, _replayStorageRoot)) { _replayListPending = true; continue; }
                if (account != CurrentReplayAccount() || viewed != _replayViewedAccount) { _replayListPending = true; continue; }
                if (_replayListPending) continue; // 目录已变，旧结果不填回界面。
                if (viewed != account && !library.Accounts.Any(item => item.Id == viewed))
                {
                    ChangeReplayView(account);
                    continue;
                }
                var select = _replayListSelection;
                _replayListSelection = null;
                _viewedReplayFiles = library.AllPaths;
                SetReplayAccounts(panel, library.Accounts, account, viewed);
                panel.SetFiles(library.Files, select);
                if (!Replaying && account != 0 && (_battle is not { SceneReady: true } live || live.MyUin != account))
                    panel.SetState(library.Files.Count > 0
                        ? "账号已确认。游戏尚未进场，可查看本机录像和播放战报。"
                        : "账号已确认。当前账号暂无本机录像。");
                if (account != 0 && account == CurrentGameAccount() && !_chromeOnly && !SnapshotMode && viewed == account)
                    PruneReplaysOnce(account);
            }
            while (_replayListPending);
        }
        finally { _replayListLoading = false; }
    }

    /// <summary>后台读取最近300份，也保留本次手动选中的旧回放。</summary>
    private static (ReplayAccount[] Accounts, List<(string Label, string Path)> Files, string[] AllPaths) ReadReplayList(
        string root, uint login, uint viewed, string? keep, bool allowMaintenance)
    {
        if (login == 0) return ([], [], []);
        string? active = BattleRecorder.CurrentPath;
        DateTime now = DateTime.Now;
        if (allowMaintenance && login == viewed) ReplayLibrary.AdoptLegacy(root, login, active, now);
        var library = ReplayLibrary.Browse(root, login, viewed, active, now);
        var files = new List<(string, string)>();
        foreach (var fi in library.Files.OrderByDescending(f => ReplayLibrary.StartedAt(f.FullName, f.LastWriteTime))
            .Where((f, i) => i < 300 || StringComparer.OrdinalIgnoreCase.Equals(f.FullName, keep)))
        {
            var started = ReplayLibrary.StartedAt(fi.FullName, fi.LastWriteTime);
            string label = "[" + ReplayKind(fi.FullName) + "] " + started.ToString("yy/MM/dd-HH:mm:ss") +
                (fi.Directory?.Name == "imported" ? " 导入" : "");
            files.Add((label, fi.FullName));
        }
        return (library.Accounts, files, library.Files.Select(file => file.FullName).ToArray());
    }

    /// <summary>录制类型：17 天梯 / 3 自由 / 其它玩家对战按系别；读不到开战帧给「对战」。</summary>
    private static string ReplayKind(string file)
    {
        try
        {
            foreach (var line in File.ReadLines(file).Take(40))
            {
                if (!line.Contains("\"0x0B0001\"") || !line.Contains("\"dir\":\"r\"")) continue;
                int h = line.IndexOf("\"hex\":\"", StringComparison.Ordinal);
                if (h < 0) break;
                var hex = line.Substring(h + 7, Math.Min(16, line.Length - h - 7));
                if (hex.Length < 14) break;
                int type = Convert.ToInt32(hex.Substring(12, 2), 16);   // ReturnCode(6B) 之后 1 字节 combatType
                return type switch { 17 => "天梯", 3 => "自由", 1 or 2 => "野怪", _ => "系别" };
            }
        }
        catch { }
        return "对战";
    }

    private async Task PlayReplayAsync(string file, bool mirror)
    {
        if (!IsViewedReplay(file)) return;
        await PlayLocalReportAsync(file, mirror);
    }

    private async Task PlayLocalReportAsync(string file, bool mirror)
    {
        var b = _battle;
        if (b is { InBattle: true } or { MatchRequestAt: not 0 } || _routineBusy)
        {
            SetStatus("回放助手：请等对局、匹配或例程结束后再回放");
            return;
        }
        if (_replayCts is not null) return;
        ReplayPlan plan;
        try { plan = ReplayPlan.Load(file); }
        catch (Exception ex) { SetStatus("回放助手：读取失败（" + ex.Message + "）"); return; }
        int i = plan.FirstStart();
        if (i < 0) { SetStatus("回放助手：这份录制里没有开战帧，无法回放"); return; }
        if (!plan.HasRoundInBattleAt(i))
        {
            const string message = "这份录像没有读到任何回合结算，无法回放。";
            _replayPanel?.SetState(message);
            SetStatus("回放助手：" + message);
            return;
        }
        int replayMode=Program.Config.CombatModeData; // 在开始时冻结，本次本地回放使用该设置。
        if (mirror)
        {
            try { plan = ReplayMirror.Apply(plan, i); }
            catch (CombatDecodeException ex) { SetStatus("回放助手：镜像失败（" + ex.Message + "）"); return; }
        }
        try{plan=ReplayVisualMap.Apply(plan,i,replayMode,out _);}
        catch(CombatDecodeException ex){SetStatus("回放助手：显示模式设置失败（"+ex.Message+"）");return;}
        if (!ReferenceEquals(b, _battle) || b is { InBattle: true } or { MatchRequestAt: not 0 } || _routineBusy) return;
        using var session = new CancellationTokenSource();
        _replayCts = session;
        _replayPaused = false;
        _replaySkip = 0;
        _replayJumpTo = 0;
        _replayPanel?.SetPlaying(true, false);
        try
        {
            await PlayReplayBroadcastAsync(file, b, plan.ForBroadcast(i), mirror, session.Token, "本地录像");
        }
        catch (OperationCanceledException) when (session.IsCancellationRequested)
        {
            if (!IsDisposed && !Disposing) SetStatus("回放助手：已停止");
        }
        finally
        {
            _replayCts = null;
            if (_replayPanel is { IsDisposed: false } panel) panel.SetPlaying(false, false);
        }
    }

    private async Task PlayReplayBroadcastAsync(string file, BattleWatcher? b, ReplayPlan plan, bool mirror, CancellationToken ct, string reason)
    {
        if (ct.IsCancellationRequested || IsDisposed || !ReferenceEquals(b, _battle) || b?.InBattle == true) return;
        var replay = new BattleReplay { Catalog = b?.Catalog ?? GameData.Current };
        if (b is not null)
        {
            replay.Broadcast.ShowExtras = b.Broadcast.ShowExtras;
            replay.Broadcast.ShowHits = b.Broadcast.ShowHits;
            replay.Broadcast.ShowGuard = b.Broadcast.ShowGuard;
        }
        int rounds = 0;
        int total = plan.Steps.Count(step => step.Cmd == ReplayPlan.CmdRound);
        int skippedResults = 0;
        int realBattle = 0;
        void OnRealFrame(Adf.Frame f)
        {
            if (f.Head.CmdId != ReplayPlan.CmdStart || f.Body.Length < 4 ||
                System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(f.Body) != 0) return;
            Interlocked.Exchange(ref realBattle, 1);
            _replayCts?.Cancel();
        }
        void AcceptFrame(ReplayPlan.Step step)
        {
            if (mirror && step.Cmd == 0x0B0003) return;
            try { replay.Feed(step.Cmd, step.Body); }
            catch (CombatDecodeException) when (step.Cmd != ReplayPlan.CmdStart)
            {
                if (step.Cmd == ReplayPlan.CmdRound) skippedResults++;
            }
            if (step.Cmd == ReplayPlan.CmdRound) rounds++;
        }

        if (b is not null) b.FrameIn += OnRealFrame;
        string why = "战报回放结束";
        try
        {
            SetStatus($"回放助手：{reason}，正在播放文字战报");
            ct.ThrowIfCancellationRequested();
            var report = new BroadcastForm(replay.Broadcast, syncFromSnapshot: true, fontSizePt: Program.Config.BroadcastFontPt);
            var previousReport = _replayReport;
            _replayReport = report;
            previousReport?.Close();
            report.FormClosed += (_, _) =>
            {
                if (ReferenceEquals(_replayReport, report)) _replayReport = null;
                if (_replayCts is { } active && active.Token == ct) active.Cancel();
            };
            report.SetUiScale(_ui);
            TjTheme.DarkForm(report);
            report.RefreshAppearance();
            report.DockTo(this);
            report.Show(this);
            if (replay.Snapshot is { } initialSnapshot) report.Sync(initialSnapshot);
            _replayPanel?.SetProgress(rounds, total);

            for (int position = 0; position < plan.Steps.Count; position++)
            {
                ct.ThrowIfCancellationRequested();
                if (IsDisposed || !ReferenceEquals(b, _battle) || b?.InBattle == true) throw new OperationCanceledException();
                int wait = position == 0 ? 0 : plan.DelayBefore(position);
                while (true)
                {
                    int skipped = Interlocked.Exchange(ref _replaySkip, 0);
                    if (skipped > 0) _replayJumpTo = Math.Max(_replayJumpTo, Math.Min(total, rounds + skipped));
                    if (_replayJumpTo > rounds || wait <= 0 && !_replayPaused) break;
                    int interval = _replayPaused ? 100 : Math.Min(wait, 100);
                    await Task.Delay(interval, ct);
                    if (!_replayPaused) wait -= interval;
                }
                ct.ThrowIfCancellationRequested();
                if (IsDisposed || !ReferenceEquals(b, _battle) || b?.InBattle == true) throw new OperationCanceledException();
                var step = plan.Steps[position];
                AcceptFrame(step);
                if (replay.Snapshot is { } snapshot) report.Sync(snapshot);
                _replayPanel?.SetState($"战报回放：{Path.GetFileName(file)}\n第 {rounds} / {total} 回合");
                _replayPanel?.SetProgress(rounds, total);
                if (step.Cmd == ReplayPlan.CmdRound && !replay.InBattle) break;
                if ((position + 1) % 32 == 0) await Task.Yield();
            }
            if (replay.InBattle) why = "已播完现有记录，原录缺终局";
            if (skippedResults > 0) why += $"，有 {skippedResults} 段结算无法读取";
        }
        catch (OperationCanceledException)
        {
            why = Volatile.Read(ref realBattle) != 0 ? "检测到真实开战，已停止战报回放" : "战报回放已停止";
        }
        catch (Exception ex) { why = "战报回放出错：" + ex.Message; }
        finally
        {
            if (b is not null) b.FrameIn -= OnRealFrame;
            if (!IsDisposed && (CurrentReplayAccount() == 0 || IsViewedReplay(file)))
            {
                if (_replayPanel is { IsDisposed: false } panel) panel.SetState($"{why}（{rounds}/{total} 回合）");
                SetStatus("回放助手：" + why);
            }
        }
    }
    private void ImportReplay()
    {
        uint account = CurrentGameAccount();
        if (account == 0)
        {
            using var local = new OpenFileDialog { Title = "打开本地战报", Filter = "天机录像 (*.jsonl)|*.jsonl", RestoreDirectory = true };
            if (local.ShowDialog(this) == DialogResult.OK && CurrentGameAccount() == 0 && !IsDisposed)
                _ = PlayLocalReportAsync(local.FileName, _replayPanel?.MirrorSelected == true);
            return;
        }
        if (!IsOwnReplayView(account)) return;
        string root = _replayStorageRoot;
        using var dlg = new OpenFileDialog { Title = "导入回放", Filter = "天机对局录制 (*.jsonl)|*.jsonl",
            ClientGuid = new Guid("e41333d9-3511-49e5-93ae-2e90e6d0bbfd"),
            InitialDirectory = ReplayLibrary.BrowseDirectory(root), RestoreDirectory = true };
        if (dlg.ShowDialog(this) != DialogResult.OK || !IsOwnReplayView(account) || !RecordingStorage.SameFolder(root, BattleRecorder.RootDir)) return;
        try
        {
            var dst = ReplayLibrary.Import(root, account, dlg.FileName);
            RefreshReplayList(dst);
            SetStatus("回放助手：已导入 " + Path.GetFileName(dst));
        }
        catch (Exception ex) { SetStatus("回放助手：导入失败（" + ex.Message + "）"); }
    }

    private void ExportReplay(string file)
    {
        if (!IsViewedReplay(file)) return;
        var started = ReplayLibrary.StartedAt(file);
        string kind = ReplayKind(file);
        string defaultName = started == DateTime.MinValue
            ? Path.GetFileName(file)
            : $"天机回放-{started:yyyyMMdd-HHmmss}-{kind}.jsonl";
        using var dlg = new SaveFileDialog { Title = "导出回放", Filter = "天机对局录制 (*.jsonl)|*.jsonl", FileName = defaultName,
        DefaultExt = "jsonl", RestoreDirectory = true, ClientGuid = new Guid("ce5e4004-f13d-4c44-a264-42fc39ee975e") };
        if (dlg.ShowDialog(this) != DialogResult.OK || !IsViewedReplay(file)) return;
        if (!ReplayLibrary.CanExportTo(dlg.FileName, ".jsonl", VideoDir))
        {
            SetStatus("回放助手：请在录屏文件夹以外的位置保存 JSONL 回放。");
            return;
        }
        try { File.Copy(file, dlg.FileName, overwrite: true); SetStatus("回放助手：已导出到 " + dlg.FileName); }
        catch (Exception ex) { SetStatus("回放助手：导出失败（" + ex.Message + "）"); }
    }

    /// <summary>当前账号删除管理和多账号补传使用独立的选择列表。</summary>
    private void OpenReplayFilesDialog()
    {
        if (_replayPanel is not { } panel) return;
        var files = panel.FileItems;
        if (CurrentReplayAccount() == 0) return;
        using var dialog = new ReplayFilesDialog(files);
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        if (dialog.ClearAll) _ = RemoveReplaysAsync(null);
        else if (dialog.SelectedPaths.Count > 0) _ = RemoveReplaysAsync(dialog.SelectedPaths);
    }

    /// <summary>单独/批量删除本机回放；paths = null 表示清空当前账号全部回放。</summary>
    private async Task RemoveReplaysAsync(IReadOnlyList<string>? paths)
    {
        if (_replayPanel is not { SelectedAccountLabel: { } label } panel) return;
        uint login = _replayLoginAccount, account = _replayViewedAccount;
        string root = _replayStorageRoot;
        bool SameView() => !IsDisposed && !panel.IsDisposed && !Replaying && login != 0 && account != 0
            && _replayLoginAccount == login && CurrentGameAccount() == login && _replayViewedAccount == account
            && RecordingStorage.SameFolder(root, BattleRecorder.RootDir) && RecordingStorage.SameFolder(root, _replayStorageRoot);
        if (!SameView()) return;
        string[] target = paths is null
            ? _viewedReplayFiles
            : paths.Intersect(_viewedReplayFiles, StringComparer.OrdinalIgnoreCase).ToArray();
        if (target.Length == 0) return;
        string count = paths is null ? $"全部 {target.Length} 份" : $"选中的 {target.Length} 份";
        if (GameDialog.Show(this, GameArea, $"确定删除「{label}」的{count}本机游戏回放？删除后无法恢复。",
            "天机 · 回放助手", MessageBoxButtons.YesNo) != DialogResult.Yes || !SameView()) return;
        panel.SetRemoving(true);
        try
        {
            int deleted = await Task.Run(() =>
            {
                int removed = 0;
                foreach (string path in target)
                {
                    try { if (ReplayLibrary.DeleteRecording(root, account, path, BattleRecorder.CurrentPath, DateTime.Now)) removed++; }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { }
                }
                return removed;
            });
            if (SameView())
            {
                RefreshReplayList();
                string skipped = deleted == target.Length ? "" : $"，跳过 {target.Length - deleted} 份";
                SetStatus($"回放助手：已删除「{label}」的 {deleted} 份游戏回放{skipped}");
            }
        }
        finally { if (!panel.IsDisposed) panel.SetRemoving(false); }
    }
}
