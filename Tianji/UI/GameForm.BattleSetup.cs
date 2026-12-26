using Tianji.Core;
using Tianji.Core.Combat;
using Tianji.Core.Net;
using Tianji.Core.Sniff;

namespace Tianji.UI;

public sealed partial class GameForm
{
    // 首次绑定和后续快照读取同一组显示设置，不在这里启动或刷新对局。
    private static void ApplyWatcherDisplayOptions(BattleWatcher watcher)
    {
        watcher.CardProbeEnabled = Program.Config.IsCardModelProbe;
        watcher.SwapFixEnabled = Program.Config.IsSwapFix;   // 换宠卡模自愈
        watcher.SetDeathDedup(Program.Config.IsDedupDeath);               // 按配置合并重复的阵亡事件。
    }

    // 由主窗构造函数调用一次。所有事件仍在 Start 之前按原顺序绑定。
    private void InitializeBattleWatcher()
    {
        _battle = new BattleWatcher();
        // 己方队伍快照锁定开启：每局都采集并随回放上传，不依赖配置，也不提供关闭入口。
        _battle.EnableStateExport(Tianji.Core.AppConfig.WindowDir);
        _battle.BattleSettledForRecovery += OnBattleSettledForRecovery;
        _battle.SetSwapProtection(Program.Config.ResistSwapRefresh);
        ObserveHuiying(_battle);
        _battle.QueryData.RankUploadTrace = Trace;
        _battle.Tap.RejectStallChallenges = Program.Config.RejectStallChallenges;
        SetBlacklistSync(Program.Config.RejectStallChallenges);
        Disposed += (_, _) => SetBlacklistSync(false);
        var matchWatcher = _battle;
        // 2026-12-02 用户要求：黑名单只提醒，不做任何干预——本局照常进行，打不打由玩家自己决定。
        matchWatcher.BlacklistedLadderDetected += (who, kind, reports) =>
        {
            if (IsDisposed || !IsHandleCreated) return;
            try
            {
                BeginInvoke(() =>
                {
                    if (IsDisposed) return;
                    string reason = kind switch
                    {
                        "stall" => "卡加载 / 不进场",
                        "fleet" => "天梯车队",
                        "delay" => "故意拖延",
                        _ => "被多位天机用户标记",
                    };
                    string detail = reports > 0 ? "（" + reports + " 人标记）" : "";
                    SetStatus("对手 " + who + " 在共享黑名单：" + reason + detail + "（仅提醒，打不打由你决定）");
                    ClientMessageBox.Show(this,
                        "对面 QQ " + who + " 在共享黑名单。\r\n\r\n原因：" + reason + detail +
                        "\r\n\r\n本局没有做任何处理：你可以继续打，也可以自己退出换房。",
                        "天机 · 黑名单提醒", MessageBoxButtons.OK, MessageBoxIcon.Information);
                });
            }
            catch (InvalidOperationException) { }
        };
        matchWatcher.Tap.BlacklistedChallengeDetected += (who, outgoing) =>
        {
            if (IsDisposed || !IsHandleCreated) return;
            try
            {
                BeginInvoke(() =>
                {
                    if (IsDisposed || !ReferenceEquals(_battle, matchWatcher) || !matchWatcher.Tap.RejectStallChallenges) return;
                    var message = outgoing
                        ? $"黑名单避让：已拦截发给 QQ {who} 的邀请"
                        : $"黑名单避让：挑战者 QQ {who} 已命中屏蔽名单";
                    ShowToast(message);
                    SetStatus(message);
                });
            }
            catch (InvalidOperationException) { }
        };
        SyncSharedDataSettings();
        _battle.SetDelayDetection(Program.Config.IsStuckMonitor);
        _battle.RecordFrames = Program.Config.RecordBattles;   // 回放助手「录制」开关
        _battle.RecordFilter = (t, rival) => Tianji.Core.Behavior.RecordPolicy.ShouldRecord(t, rival,
            Program.Config.RecordLadder, Program.Config.RecordElement, Program.Config.RecordFree, Program.Config.RecordWild);
        _battle.Broadcast.ShowExtras = true;   // 播报窗口从完整行缓冲区按用户设置显示。
        HookSceneHistory();                    // 娱乐助手「返回场景」：记上一张地图
        HookRecruit();                         // 娱乐助手「洛克征召」：收私聊暗号 / 回执
        _battle.SetVipImitation(Program.Config.VipImitation);   // 模仿会员：默认关，进游戏读到真实 isVip 后问
        _battle.SetAnimBlock(Program.Config.AnimBlock);         // 娱乐助手·动画屏蔽（启动就生效）
        RecordVipImitationSetting();
        _battle.VipStatusKnown += v =>
        {
            if (v != 0) return;                    // 真 VIP 不用问
            try { BeginInvoke(new Action(CheckVipHint)); } catch { }
        };
        ApplyWatcherDisplayOptions(_battle);
        if (NonDeletableStore.All.Count == 0)
        {
            int scanned = NonDeletableStore.LoadFromCatalog(GameData.Current);
            if (scanned > 0) Trace($"non-deletable scan={scanned}");
        }
        try
        {
            var nd = AppConfig.OwnPath("non_deletable.json", seedFromLegacyDirectory: true);
            if (File.Exists(nd) && NonDeletableStore.LoadJson(nd, out _) && NonDeletableStore.NeedsMigration)
            {
                var backup = nd + ".before-v2.bak";
                if (!File.Exists(backup)) File.Copy(nd, backup);
                NonDeletableStore.SaveJson(nd);
            }
        }
        catch { }
        _battle.EmergencyDetected += reason =>
        {
            try { BeginInvoke(new Action(() => ShowEmergencyPanel(reason))); } catch { }
        };
        _battle.Log += s =>
        {
            // 逐帧诊断（card-probe / action-sent / pp-trace…）默认不落盘：
            // 每个战斗帧同步 File.AppendAllText 是实打实的 socket 线程开销。
            // 要排查就开 TIANJI_BATTLE_TRACE=1（docs/PP_REFRESH_UNIFIED.md §4）。
            bool noisy = s.StartsWith("card-probe", StringComparison.Ordinal)
                         || s.StartsWith("action-sent", StringComparison.Ordinal)
                         || s.StartsWith("wire-sent", StringComparison.Ordinal)
                         || s.StartsWith("pp-trace", StringComparison.Ordinal)
                         || s.StartsWith("stage-trace", StringComparison.Ordinal)
                         || s.StartsWith("hp-trace", StringComparison.Ordinal);
            if (BattleTrace || !noisy) Trace(s);
            if (BattleTrace && (noisy || s.StartsWith("swap-", StringComparison.Ordinal))) LogB(s);
        };
        _battle.Notice += s => SetStatus(s);
        _battle.Filter.Enabled = Program.Config.IsCombatMode || EffectiveExtremeSmooth;
        _battle.SetCombatMode(Program.Config.IsCombatMode || EffectiveExtremeSmooth, preserveOfficialGuide: !EffectiveExtremeSmooth);

        _battle.QqMismatch += (gameUin, licensedQq) => BeginInvoke(new Action(() => OnQqMismatch(gameUin, licensedQq)));
        // 模仿会员：游戏自己的 VIP 全队回血被服务端拒了（回包已改成功，不弹错）→ 这里逐只真正回血
        _battle.VipHealRejected += () =>
        {
            // 在事件入队和执行时都检查，避免例程中的恢复回执排到例程结束后补血。
            if (Volatile.Read(ref _routineBusyFlag) || matchWatcher.RoutineBattleLease)
            {
                LogB("vip-imitation: 例程运行中，跳过逐只恢复");
                return;
            }
            int login = _loginAttemptGeneration, load = _loadGameRequest, generation = matchWatcher.Broadcast.Generation;
            try
            {
                BeginInvoke(new Action(() =>
                {
                    if (_windowRefreshStopped || _loginMode || login != _loginAttemptGeneration ||
                        load != _loadGameRequest || generation != matchWatcher.Broadcast.Generation) return;
                    OnVipHealRejected(matchWatcher);
                }));
            }
            catch (InvalidOperationException) { }
        };
        // 战斗状态 → 快照 → 唯一刷新入口。以前三条展示链各自 Refresh（计数助手走 RequestRepaint、
        // 本阵点兵直接 Invalidate、播报逐行 BeginInvoke），刷新时刻对不上，PP 看起来就"慢一拍"。
        _battle.SnapshotChanged += OnBattleSnapshot;
        // 心跳要用的实时状态：场景 / 是否进游戏 / 是否在战斗。
        // 只在服务端授权模式下真正上传（TianjiPresence.Enabled 判断在它自己那边）。
        Tianji.Core.Server.TianjiPresence.StateProvider = () => _battle is { } b
            ? new Tianji.Core.Server.PresenceSnapshot(
                b.Scene,
                b.Scene == 0 ? "" : SceneCatalog.NameOf(b.Scene),
                b.Scene != 0,
                b.InBattle)
            : null;
        _battle.SceneChanged += scene =>
        {
            ResetTheaterFailures(); // 场景已变，解除连续失败锁定。
            ApplyTheaterFree();
            _ = AutoSpellFlyAsync(scene);                          // 模仿会员：进图后自动伪造一次御风术（不用按热键）
            Tianji.Core.Server.TianjiPresence.BeatNow();   // 切场景立刻上报，别等 60 秒
            // 进图就看一眼：这个场景里有没有共享黑名单玩家（场景列表 0x030003/0x03000D 已缓存）
            try { CheckSceneBlacklist(scene); } catch { }
        };
        // 资源旁路：点地图那一下（0x030004 上行）就开始升级目标场景的缓存（只升级、不下载，别抢客户端的带宽）
        _battle.SceneRequested += (from, to) =>
        {
            CancelTheaterForManualNavigation(to);
        };
        // 模仿会员：魔法面板的灰按钮（0x030008 useCount）由 SocketTap 那边等长改写；这里不再需要模板。
        var ok = _battle.Start();
        Trace("sniffer start=" + ok + " err=" + _battle.LastError);
        // 诊断写入在 UI 线程同步执行，间隔设为 30 秒以减少阻塞。
        var stat = new System.Windows.Forms.Timer { Interval = 30000 };
        stat.Tick += (_, _) =>
        {
            if (IsDisposed || _battle is null) return;
            Trace("sniff tap=" + _battle.TapHooked + " bytes/pkts=" + _battle.Packets + " frames=" + _battle.Frames + " inBattle=" + _battle.InBattle);
        };
        Disposed += (_, _) => stat.Dispose();
        stat.Start();
    }
}
