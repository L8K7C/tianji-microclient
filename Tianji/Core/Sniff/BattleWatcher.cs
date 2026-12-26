using System.Collections.Concurrent;
using Tianji.Core.Behavior;
using Tianji.Core.Combat;
using Tianji.Core.Diag;
using Tianji.Core.Net;
using Tianji.Core.Pet;
using Tianji.Core.Server;
using Tianji.Core.Replay;

namespace Tianji.Core.Sniff;

/// <summary>指定账号最后一份成功背包快照；ObservedAt 只由完整背包回包更新。</summary>
internal sealed record TeamObservation(uint Account, long Revision, DateTimeOffset ObservedAt, TeamPet[] Pets);

/// <summary>
/// 把嗅探到的 ADF 帧解成战斗状态：0x0B0001 = 开战，0x0B0004 = 回合结算。
/// 另外被动缓存 0x030003 / 0x03000D / 0x030015 里的玩家段位（trainerLevel）。
/// 只用 CombatCodec + CombatModel，不跑 CombatSession 的状态机（它默认会回包，我们只旁观）。
/// </summary>
public sealed class BattleWatcher : IDisposable
{
    private const uint CmdStart = 0x0B0001;
    private const uint CmdFightResult = 0x0B0004;

    private readonly SocketTap _tap = new();
    private readonly GameConnectionMonitor _connectionMonitor = new();
    internal GameConnectionNotice ReadConnectionNotice(bool localOffline) =>
        _connectionMonitor.Read(localOffline, !localOffline && _tap.RoomConnectionClosed(),
            InBattle, Environment.TickCount64);
    internal long ConnectionWaitMs => _connectionMonitor.WaitingMs;
    private readonly CombatModel _model = new();
    private readonly BattleSupportEvents _support = new();
    internal QueryAssistantCollector QueryData { get; } = new();

    /// <summary>规则层：花蕾/层岚/罡气/防控这些推断集中在这里；BattleWatcher 只做 I/O 与状态转发。</summary>
    private readonly CombatRules _rules;

    private volatile PlayerProfile? _ownProfile;
    private bool _tapHooked;
    private static readonly bool TapDebug = Environment.GetEnvironmentVariable("TIANJI_TAP_DEBUG") == "1";

    public BattleWatcher()
    {
        _rules = new CombatRules(_model);
        _tap.RealVipKnown += v => VipStatusKnown?.Invoke(v);
    }

    /// <summary>第一次读到真实 isVip（0 = 非 VIP，1 = 真 VIP）：主窗据此立刻弹「是否开启模仿会员」。</summary>
    public event Action<int>? VipStatusKnown;

    public CombatCatalog? Catalog { get; private set; }

    public BattleBroadcast Broadcast { get; } = new();

    // ── 战斗快照（展示层唯一读模型） ──────────────────────────────────────
    //
    // 规则层在 Flash 的 socket 钩子线程上改状态；展示层在 UI 线程读。以前两边没有同步手段，
    // 读到半更新状态、或者 foreach 里撞上"集合已修改"，整个 OnBattleChanged 被 catch 吞掉，
    // 界面就停在上一帧（"PP 要再按一次技能才动"）。
    // 现在：所有状态变更都在 _stateLock 里做，改完立刻捕获一份不可变快照并广播版本号；
    // UI 只读快照，版本号只增不减。

    private readonly object _stateLock = new();
    private bool _disposed;
    private BattleSnapshot? _snapshot;
    private readonly NativeRuleDisplay? _displayRules = NativeRuleDisplay.Create();
    private long _snapshotVersion;
    private BattleStateExporter? _stateExport;
    internal void EnableStateExport(string directory)
    {
        try { _stateExport ??= new BattleStateExporter(directory); }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"Battle export disabled: {ex.GetType().Name}"); }
    }
    private bool _dirty;
    private bool _urgent;      // 开战/结算/换宠/本地出招：要当拍画，不等节流窗口

    /// <summary>最新一份冻结快照（UI 只读它；null = 还没有过任何战斗状态）。</summary>
    public BattleSnapshot? Snapshot => Volatile.Read(ref _snapshot);

    /// <summary>快照版本号（单调递增）。</summary>
    public long SnapshotVersion => Volatile.Read(ref _snapshotVersion);

    /// <summary>新快照（socket 线程触发；订阅方只许存下来 + marshal 到 UI，不许在这里画）。</summary>
    public event Action<BattleSnapshot>? SnapshotChanged;

    /// <summary>对战模式的包过滤器（默认开启，跟随设置里的「对战模式」）。</summary>
    public CombatModeFilter Filter { get; } = new();

    /// <summary>过滤器给的提示（已屏蔽活动组件 / 屏蔽任务档案…），由主窗写到状态栏。</summary>
    public event Action<string>? Notice;

    /// <summary>当前场景号（0x030001/0x030004/0x030005 里读到的）。</summary>
    public ushort Scene { get; private set; }
    public ushort SceneVersion { get; private set; }
    public long SceneRevision { get; private set; }
    private int _navigationConnectionEpoch;

    /// <summary>场景变了（切场景/进场）。</summary>
    public event Action<ushort>? SceneChanged;

    /// <summary>
    /// 客户端发出 0x030004（点地图 / 我们注入的跳转）。(from, to)
    /// socket 线程触发，订阅方只许入队，不许在这里等 IO。
    /// </summary>
    public event Action<ushort, ushort>? SceneRequested;

    /// <summary>最近一次 0xB0018 回包 code==0 的时间（VIP 恢复成功）。</summary>
    public long RecoverOkAt { get; private set; }

    /// <summary>最近一次战斗相关帧的时间（用来判断 InBattle 是否已过期）。</summary>
    public long LastBattleAt { get; private set; }

    /// <summary>最近一条 ADF 帧（任意命令）到达的时刻；用来判「服务端再无回包」的结算卡死。</summary>
    public long LastFrameAt { get; private set; }

    /// <summary>当前这场的 combatType（不在战斗时给上一场的）：17 天梯 / 3 玩家对战 / 21 系别 / 1、2 野怪。</summary>
    public byte CurrentCombatType => InBattle ? _model.State.CombatType : LastCombatType;

    /// <summary>
    /// 比 <see cref="BattleSilent"/> 更适合例程：轮间的正常空档不会被算成卡住（看的是「发了之后有没有回」）。
    /// </summary>
    public bool NoReplySinceInject(int silentMs) =>
        InBattle && LastInjectAt != 0 && LastFrameAt < LastInjectAt &&
        Environment.TickCount64 - LastInjectAt >= silentMs;

    /// <summary>
    /// 还在战斗、但已经 silentMs 没收到任何帧 = 结算卡住（0B0001 → 0B0003/4 → 0B0008 之后再无收发）。
    /// 例程看到它就该停手，别继续往死掉的战局里注入动作。
    /// </summary>
    public bool BattleSilent(int silentMs) =>
        InBattle && Environment.TickCount64 - LastFrameAt > silentMs;

    /// <summary>服务端对 0xB0003 的 ack 数量（判断出招是否被接受）。</summary>
    public long ActionAcks { get; private set; }

    public long ReadyAcks { get; private set; }

    /// <summary>最近一次 0xB0003 回包的错误码（0 = 成功）。</summary>
    public int LastActionCode { get; private set; }

    /// <summary>最近一次 0xB000F 回包 code==0 的时间。</summary>
    public long HealOkAt { get; private set; }

    /// <summary>花蕾/滋养（辛西娅 3262）：规则层推断值，展示层只读。</summary>
    public BudState BudOf(bool mine, int index) => _rules.BudOf(mine, index);

    /// <summary>罡气（巴哈姆特 3172）：规则层推断值，展示层只读。</summary>
    public string GangQiLabel(bool mine, int index) => _rules.GangQiLabel(mine, index);

    /// <summary>层岚（层岚风切 2483）：规则层推断值，展示层只读。</summary>
    public int LayerOf(bool mine, int index) => _rules.LayerOf(mine, index);

    /// <summary>战况面板的防控读数（和播报共用状态层 SpiritState.Guard）。</summary>
    public int MyControlTurns => _model.State.MyActive?.Guard.Turns ?? 0;
    public int RivalControlTurns => _model.State.RivalActive?.Guard.Turns ?? 0;

    /// <summary>上一场是不是 PVE（野怪 / NPC）：开战帧 combatType==2，或对手 id 落在野怪区间。</summary>
    public bool LastBattleWild { get; private set; }

    /// <summary>上一场开战帧的 combatType（17 天梯 / 3 玩家对战 / 1、2 野怪）与对手 id；自动回血按它判断（RecoveryPolicy.IsLadderOrFree）。</summary>
    public byte LastCombatType { get; private set; }
    public uint LastRivalId { get; private set; }

    /// <summary>上一场是不是例程（压防控 / 压精力 / 战前微操）自己开的：开战回包到达时持有例程发令权。</summary>
    public bool LastBattleByRoutine { get; private set; }

    /// <summary>
    /// 模仿会员下游戏自己发的 0xB0018（VIP 全队恢复）被服务端拒了：回包已在 SocketTap 改成成功（游戏不弹错），
    /// 主窗收到后逐只 0xB000F type=2 真正回血。
    /// </summary>
    public event Action? VipHealRejected { add { } remove { } }

    /// <summary>
    /// 同步通知主窗立刻回血，不等 UI 的 1s 轮询。参数是当前 watcher，方便主窗核对身份。
    /// 只在结算完成后发；野怪/例程/非 PvP 由主窗判定跳过。
    /// </summary>
    public event Action<BattleWatcher>? BattleSettledForRecovery;

    public bool HealAllRecoverInstant()
    {
        return false;
    }

    /// <summary>上一场结束（0x0B0004 finished!=0）的时刻；只在新开战 / 重登时清零，有效期由 AutoRecoverMaxAgeMs 控制。</summary>
    public long BattleEndedAt { get; private set; }
    /// <summary>天梯自动对战开关（默认关）。打开后例程可以接管玩家对战的动作帧。</summary>
    private static readonly bool RoutinePvpAllowed =
        Environment.GetEnvironmentVariable("TIANJI_MOTORCADE_PVP") == "1";

    /// <summary>
    /// 卡加载探针（TIANJI_LOAD_PROBE=1，实验用）：自由对战里对面故意不发 0x0B0002，
    /// 服务端等约 47 秒就判"对方加载资源超时"把整局作废。探针在我方发完 0x0B0002 后 6 秒
    /// 仍没等到回包时，替玩家发一帧 0x0B0003，看服务端认不认——认了就说明战斗其实已成立。
    /// </summary>
    private static readonly bool LoadProbe =
        Environment.GetEnvironmentVariable("TIANJI_LOAD_PROBE") == "1";

    private bool _resourceAcked;
    private long _readySentAt;                 // 我方 0x0B0002 发出的时刻（举报证据里写"多快就绪"）
    private int _loadProbeState;          // 0=待发 1=已发 2=跳过

    /// <summary>
    /// 秒就绪（TIANJI_FAST_READY=1，实验用）：开战包一到就替客户端发 0x0B0002，
    /// 把本地资源加载那 6 秒压到 ~0.15 秒。注意：进入对局的总闸在服务端——
    /// 要等**双方**都就绪，所以这只能消掉我们这半边，对面的就绪帧替他发不了。
    /// </summary>
    private static readonly bool FastReady =
        Environment.GetEnvironmentVariable("TIANJI_FAST_READY") == "1";

    /// <summary>天梯遇到屏蔽名单里的玩家时提醒（只提示，不改变本局）。默认开。</summary>
    public bool AvoidBlacklistedLadder { get; set; } = true;

    /// <summary>天梯匹配到屏蔽名单里的人时触发（对手 uin、标记类型、次数）——仅提醒，玩家自行决定打或退。</summary>
    public event Action<uint, string, int>? BlacklistedLadderDetected;
    /// <summary>保留的空事件：旧调用方兼容用，不再触发。</summary>
    public event Action<uint, string, int>? BlacklistQuotaExhausted;

    /// <summary>本局已被放弃（对面是屏蔽玩家）：我们自己也不许出招，让对方吃作废。</summary>
    public bool AbandonThisBattle => _abandonBattle;
    private bool _abandonBattle;

    private static void InjectAbandonLog(string line)
    {
        try
        {
            File.AppendAllText(Path.Combine(Path.GetTempPath(), "mx_avoid.log"),
                $"{DateTime.Now:HH:mm:ss.fff} {line}{Environment.NewLine}");
        }
        catch { }
    }

    private static void LadderCountLog(string line)
    {
        try
        {
            File.AppendAllText(Path.Combine(Path.GetTempPath(), "mx_ladder_count.log"),
                $"{DateTime.Now:HH:mm:ss.fff} {line}{Environment.NewLine}");
        }
        catch { }
    }

    private static void AvoidLog(string line)
    {
        try
        {
            File.AppendAllText(Path.Combine(Path.GetTempPath(), "mx_avoid.log"),
                $"{DateTime.Now:HH:mm:ss.fff} {line}{Environment.NewLine}");
        }
        catch { }
    }

    private static void FastReadyLog(string line)
    {
        try
        {
            File.AppendAllText(Path.Combine(Path.GetTempPath(), "mx_fast_ready.log"),
                $"{DateTime.Now:HH:mm:ss.fff} {line}{Environment.NewLine}");
        }
        catch { }
    }

    private void ScheduleFastReady()
    {
        if (!FastReady || !RoutinePvpAllowed || !CurrentBattleByRoutine || !RoutineBattleLease) return;
        long expectedBattle=BattleStartedAt;
        var startedAt = Environment.TickCount64;
        FastReadyLog("开战包已到，150ms 后替客户端发 0x0B0002");
        _ = Task.Run(async () =>
        {
            await Task.Delay(150);
            try
            {
                RunState(() =>
                {
                    if (!InBattle || !CanInject || _tap.ReplayActive || BattleStartedAt!=expectedBattle
                        || !CurrentBattleByRoutine || !RoutineBattleLease)
                    {
                        FastReadyLog($"跳过：inBattle={InBattle} canInject={CanInject}");
                        return;
                    }
                    // 2026-12-02 用户要求：黑名单只提醒，不做任何干预——
                    // 照常报就绪、照常打，是否换房/退由玩家自己决定。
                    var rivalUin = _model.RivalUin;
                    _tap.SuppressBattleReady = false;
                    _abandonBattle = false;
                    if (AvoidBlacklistedLadder && rivalUin != 0 &&
                        Tianji.Core.Server.SharedBlacklist.Contains(rivalUin))
                    {
                        Tianji.Core.Server.SharedBlacklist.TryDescribe(rivalUin, out string kind, out int reports);
                        AvoidLog($"提醒 rival={rivalUin} 在屏蔽名单（不干预本局）");
                        Log?.Invoke($"天梯对手 {rivalUin} 在屏蔽名单，仅提醒，不影响本局");
                        try { BlacklistedLadderDetected?.Invoke(rivalUin, kind, reports); } catch { }
                    }

                    _readySentAt = Environment.TickCount64;
                    bool ok = InjectRoutine(CombatCodec.TResLoad, new byte[4], 0);
                    FastReadyLog($"0x0B0002 -> {(ok ? "已发" : "被拦")} 距开战 {Environment.TickCount64 - startedAt}ms");
                });
            }
            catch (Exception ex) { FastReadyLog("异常 " + ex.GetType().Name); }
        });
    }
    private static void LoadProbeLog(string line)
    {
        try
        {
            File.AppendAllText(Path.Combine(Path.GetTempPath(), "mx_load_probe.log"),
                $"{DateTime.Now:HH:mm:ss.fff} {line}{Environment.NewLine}");
        }
        catch { }
    }

    private void ScheduleLoadProbe()
    {
        if (!LoadProbe) return;
        _resourceAcked = false;
        _loadProbeState = 0;
        if (_readySentAt == 0) _readySentAt = Environment.TickCount64;
        LoadProbeLog("我方 0x0B0002 已发，6 秒后探针（若仍无回包）");
        _ = Task.Run(async () =>
        {
            await Task.Delay(6000);
            try { RunState(TryLoadProbe); } catch { }
        });
    }

    private void TryLoadProbe()
    {
        if (_resourceAcked || _loadProbeState != 0) return;
        _loadProbeState = 2;
        // 诊断不能代替玩家选招，也不能事后认领玩家已开的对局。
        LoadProbeLog($"仅观察加载等待：inBattle={InBattle} routine={CurrentBattleByRoutine}；不发送动作");
    }

    private bool _liveRankedOpponent;
    private long _profilePrewarmAt;                     // 上次登录后预取本人天梯战绩的 TickCount64
    // 榜单一次请求就能拿回 100 条左右，比逐人扫便宜得多，所以把刷新做勤：
    // 5 分钟一次 + 0~60 秒抖动。逐人扫才需要压到 12 次/分钟那种低频。
    private static readonly long ProfilePrewarmCooldownMs = 600_000;

    /// <summary>补查诊断独立落盘：不依赖 UI 的 Log 回调，出问题能直接看文件。</summary>
    private string _lastMarkDump = "";
    private long _lastMarkDumpVersion = -1;

    /// <summary>
    /// 把"画在卡片上的目标印记"变化写进 %TEMP%\mx_marks.log，方便事后核对图标有没有出来。
    /// 只记非悬停（HoverOnly=false）的标记，也就是真正画图标的那些。
    /// </summary>
    internal void DumpVisibleMarks()
    {
        try
        {
            var snapshot = Snapshot;
            if (snapshot is null || snapshot.Version == _lastMarkDumpVersion) return;
            _lastMarkDumpVersion = snapshot.Version;
            var lines = new List<string>();
            void Collect(string side, System.Collections.Generic.IReadOnlyList<Tianji.Core.Combat.SpiritState> spirits)
            {
                for (int i = 0; i < spirits.Count; i++)
                {
                    var sp = spirits[i];
                    if (sp.TalentDisplayMarks.Count == 0) continue;
                    foreach (var pair in sp.TalentDisplayMarks.OrderBy(p => p.Key, StringComparer.Ordinal))
                    {
                        if (pair.Value.HoverOnly) continue;
                        var first = pair.Value.Tip.Split('\n')[0];
                        lines.Add($"{side}{i + 1} {pair.Key} count={pair.Value.Count} tip={first}");
                    }
                }
            }
            Collect("我方", snapshot.State.MySpirits);
            Collect("对方", snapshot.State.RivalSpirits);
            var current = string.Join("\n", lines);
            if (current == _lastMarkDump) return;
            _lastMarkDump = current;
            if (lines.Count == 0) return;
            ClientTraceFiles.Marks(
                $"{DateTime.Now:HH:mm:ss.fff} round={snapshot.State.Round}{Environment.NewLine}" +
                string.Join(Environment.NewLine, lines) + Environment.NewLine);
        }
        catch { }
    }

    private static void BackfillLog(string line)
    {
        try
        {
            File.AppendAllText(Path.Combine(Path.GetTempPath(), "mx_backfill.log"),
                $"{DateTime.Now:HH:mm:ss.fff} {line}{Environment.NewLine}");
        }
        catch { }
    }


    /// <summary>服务端确认上一场结算（0x0B0004 finished!=0）的时刻；强制脱战拿它当成功凭据。</summary>
    public long ServerBattleClosedAt { get; private set; }
    public long SettledRoutineBattle { get; private set; }

    // 对方出招等待检测使用回合时序，统计结果按对局归集。
    // 回合开头双方都在看上一回合动画，所以不从回合开始计时，而是从「我方游戏自己发出 0x0B0003 出招」起算；
    // 卡秒改由 CombatRules.Delay 按入站 ready/ack/result 判定；此处仅保留诊断时戳。
    private readonly List<(uint Account, Tianji.Core.Diag.DelayReport Report)> _delayReports = new();

    internal Tianji.Core.Diag.DelayReport[] DelayReportsFor(uint account)
    {
        if (account == 0) return Array.Empty<Tianji.Core.Diag.DelayReport>();
        lock (_stateLock)
            return _delayReports.Where(entry => entry.Account == account).Select(entry => entry.Report).ToArray();
    }
    /// <summary>本场开战（0x0B0001 成功）时刻；换场就变，用来清零累计。</summary>
    public long BattleStartedAt { get; private set; }
    /// <summary>本回合我方（游戏自己）出招时刻；天机注入的帧不算。</summary>
    public long MyActedAt { get; private set; }
    /// <summary>最近一次回合结算 / 换宠帧到达时刻。</summary>
    public long RoundResolvedAt { get; private set; }

    /// <summary>最近一次 0x0B0001 回包的 ReturnCode：0=开战成功，0x3D=服务端认为你还在对局中。</summary>
    public int LastStartCode { get; private set; }

    /// <summary>最近一次 0x0B0001 回包的正文（服务端拒绝时会带原因）。</summary>
    public string LastStartMessage { get; private set; } = "";

    /// <summary>最近一次 0x0B0001 回包的时刻。</summary>
    public long LastStartReplyAt { get; private set; }

    /// <summary>最近 60s 内服务端明确拒绝过开战（非 0 码）。</summary>
    public bool StartRefusedRecently =>
        LastStartCode != 0 && Environment.TickCount64 - LastStartReplyAt < 60_000;

    /// <summary>
    /// 本地不在战斗、服务端却还在战斗里（本地/服务端状态错位）：
    /// 典型就是 0x3D「当前状态不能进行战斗，可能有人正在邀请你战斗或你正在战斗」。
    /// </summary>
    public bool ServerBattleStuck =>
        !InBattle && StartRefusedRecently && ServerBattleClosedAt < LastStartReplyAt &&
        BattleRecovery.LooksStuckInBattle(LastStartCode, LastStartMessage);

    /// <summary>服务端没回 0xB0004 finished（例如首发 0 血自动换宠）时，例程用它清掉卡住的 InBattle。</summary>
    public void ForceEndBattle(string reason,int? expectedGeneration=null)
    {
        if (!InBattle) return;
        RunState(() =>
        {
            if(expectedGeneration.HasValue&&Broadcast.Generation!=expectedGeneration.Value)return;
            InBattle = false;
            QueryData.ClearBattle();
            _rules.Delay.Stop();
            BattleEndedAt = Environment.TickCount64;
            Log?.Invoke("battle force-end: " + reason);
            _dirty = true;
        });
    }

    /// <summary>原始注入一帧（战斗例程用）。</summary>
    /// <summary>最后一次成功注入的时刻（仅诊断；卡秒不再按注入时刻判定）。</summary>
    public long LastInjectAt { get; private set; }

    /// <summary>最后一次上行 0xB0001 开战/匹配请求的时刻；卡匹配监测用。</summary>
    public long MatchRequestAt { get; private set; }
    // 手动排队也会置 MatchRequestAt。只有真正的开战请求在等待回执时才挡住原界面重排。
    private bool _waitingForCombatStart;
    private const uint LadderCancelCommand = 0x0B0517;
    private bool _nativeLadderQueued;
    private long _nativeLadderOpening;
    private Adf.Head? _nativeLadderCancel;
    internal DirectBattleProtection Protection { get; } = new();
    internal ElementMatchLock ElementLock { get; } = new();
    internal void SetSwapProtection(bool enabled)
    {
        lock (_stateLock) Protection.SetSwapEnabled(enabled);
    }

    internal bool CanUseMatchButtons(uint account)
    {
        lock (_stateLock)
            return account != 0 && account == MyUin && SceneReady && !InBattle && !_waitingForCombatStart
                && !ServerBattleStuck && !ReplayActive && !RoutineBattleLease;
    }

    /// <summary>卡模探针：只记录入站 0xB0003 的 type/index/skill，不改包。</summary>
    public bool CardProbeEnabled { get; set; } = true;

    /// <summary>
    /// 对局录制开关（默认开）。离线回放/回归工具必须关掉：<see cref="FeedRaw"/> 走的是同一段
    /// 开战/结算代码，不关的话每喂一局就往用户 %APPDATA%\Tianji\replays 里写一份空录制。
    /// </summary>
    public bool RecordFrames { get; set; } = true;

    /// <summary>检测到卡模/换宠刷新时通知 UI 自动打开应急操作。</summary>
    public event Action<string>? EmergencyDetected;
    private int _pendingSwapFrom, _pendingSwapTo;
    private uint _emergencyReadyRound;  // 0x0B0008 确认就绪时，最近一个已结算的回合号。
    private bool _emergencyReadySeen;
    private uint? _emergencySkillRound;
    private uint? _emergencySkillSubmittedRound;
    private int _emergencyConfirmedSwapIndex;
    private uint? _emergencyFollowupRound;
    private int _emergencyFollowupIndex, _emergencyFollowupBattle = -1;
    private int _emergencyContextBattle = -1;
    private uint _emergencyContextRound;
    private long _emergencyRequestToken;
    private readonly record struct EmergencyRequest(long Token, long UiRequest, int Battle, uint Round, int Index, ushort Skill);
    private EmergencyRequest _emergencyCurrentRequest, _emergencyLastSentRequest;

    // Round 是最近已结算回合。就绪通知到达后，玩家正在为 Round + 1 选招。
    internal readonly record struct EmergencyActionWindow(
        int Battle, uint Round, bool Ready, bool ActionChosen, bool Allowed, uint Mine, uint Rival, uint TargetSpecies);

    internal EmergencyActionWindow? ReadEmergencyActionWindow(int index, ushort skill, int swapIndex = 0)
    {
        lock (_stateLock)
        {
            if (_disposed || !InBattle || !SceneReady || _model.Finished != 0 || _tap.ReplayActive ||
                CurrentBattleByRoutine || RoutineBattleLease || _model.MyActiveIndex != index ||
                index is < 1 or > 6 || _model.MyActive is not { Hp: > 0, Died: false } pet)
                return null;
            uint targetSpecies = 0;
            if (swapIndex != 0)
            {
                if (swapIndex is < 1 or > 6 || swapIndex == index ||
                    CombatModel.Find(_model.MySpirits, swapIndex) is not { Id: > 0, Hp: > 0, Died: false } target)
                    return null;
                targetSpecies = target.Id;
            }
            else if (skill == 0 || !pet.SkillIds.Contains(skill)) return null;
            return new EmergencyActionWindow(Broadcast.Generation, _model.Round,
                _emergencyReadySeen && _emergencyReadyRound == _model.Round,
                _emergencySkillRound == _model.Round, swapIndex == 0 ? _model.State.Bar.CanAttack : _model.State.Bar.CanChangeSpirit,
                _model.MyUin, _model.RivalUin, targetSpecies);
        }
    }

    public bool InjectRaw(uint cmd, byte[] body, uint serial = 0,string origin="raw")
    {
        lock(_stateLock)
        {
        if(!BattlePacketPolicy.RoutineMaySend(cmd,InBattle,RoutineOwnsBattle,_routineOrigin.NativeOpeningPending))
        {BlockRoutineInject(cmd);return false;}
        if(RoutineBattleOrigin.IsOpening(cmd))_routineOrigin.NativeOpening(cmd);
        return InjectRawCore(cmd,body,serial,origin);
        }
    }
    private bool InjectRawCore(uint cmd, byte[] body, uint serial,string origin)
    {
        bool ok = _tap.Inject(cmd, body, serial,origin:origin);
        if (ok)
        {
            LastInjectAt = Environment.TickCount64;
            if (cmd == CombatCodec.TReqStart)
            {
                ResetNativeLadderWait();
                _waitingForCombatStart = true;
                MatchRequestAt = LastInjectAt;
                StartTeamSnapshotRetry(MyUin);
            }
        }
        return ok;
    }

    /// <summary>一次人工技能点击只对应当时对局、当时回合的所选技能。</summary>
    internal string SendEmergencySkill(int index, ushort skill, BattleSnapshot expected, long uiRequest = 0)
    {
        lock (_stateLock)
        {
            var request = BeginEmergencyRequest(index, skill, uiRequest);
            if (!CanSendEmergencySkill()) return EmergencyResult(request, "当前无法应急出招");
            if (!expected.InBattle || expected.BroadcastGeneration != request.Battle || expected.State.Round != request.Round)
                return EmergencyResult(request, "对局或回合已变化，本次未提交，请确认后重新点击");
            if (_model.MyActiveIndex != index)
                return EmergencyResult(request, "请先点换宠，确认目标上场后再点技能");
            uint round = request.Round;
            bool replacementReady = CanFollowEmergencySwap(round, index);
            // 真正的边界只剩对局/回合已变化（IsCurrentEmergencyRequest）和注入通道不可用。
            // 本回合第一次提交时 replacementReady 之外的重复点击也照发。
            // 不再要求技能栏「还能点」——倒计时一结束游戏就关选招，等检测到已经来不及。
            // 真正挡住重复提交的是下面的 _emergencySkillRound / ObserveNativeEmergencySkill。
            if (CombatModel.Find(_model.MySpirits, index) is not { Id: > 0, Hp: > 0, Died: false } pet ||
                skill == 0 || !pet.SkillIds.Contains(skill)) return EmergencyResult(request, "所选宠物或技能当前不可用");
            return SendEmergencySkill(request);
        }
    }

    private bool CanSendEmergencySkill() =>
        !_disposed && InBattle && CanInject && !CurrentBattleByRoutine && !RoutineBattleLease && !_tap.ReplayActive;

    // 明确换宠后，仅在服务端确认目标上场且可以攻击时接受下一次人工技能点击。
    private bool CanFollowEmergencySwap(uint round, int index) =>
        _emergencyReadySeen && _emergencyFollowupBattle == Broadcast.Generation &&
        _emergencyFollowupRound == round && _model.Round == round && _emergencySkillSubmittedRound != round &&
        _emergencyFollowupIndex == index && _emergencyConfirmedSwapIndex == index &&
        _model.MyActiveIndex == index && _model.State.Bar.CanAttack;

    private bool IsCurrentEmergencyRequest(EmergencyRequest request) =>
        request.Token == _emergencyRequestToken && request.Battle == Broadcast.Generation && request.Round == _model.Round;

    private bool IsEmergencyRoundReady(uint round, bool replacementReady) =>
        _emergencyReadySeen && (round == _emergencyReadyRound || replacementReady);

    private void ReserveEmergencySwap(uint round, int target)
    {
        _emergencySkillRound = round;
        _emergencyConfirmedSwapIndex = 0;
        _emergencyFollowupBattle = Broadcast.Generation;
        _emergencyFollowupRound = round;
        _emergencyFollowupIndex = target;
    }

    private void ClearEmergencyFollowup()
    {
        _emergencyFollowupRound = null;
        _emergencyFollowupIndex = 0;
        _emergencyFollowupBattle = -1;
    }

    private void ResetEmergencyContext(bool newBattle)
    {
        _emergencyContextBattle = Broadcast.Generation;
        _emergencyContextRound = _model.Round;
        ++_emergencyRequestToken;
        _emergencySkillRound = _emergencySkillSubmittedRound = null;
        _emergencyConfirmedSwapIndex = 0;
        _emergencyCurrentRequest = _emergencyLastSentRequest = default;
        ClearEmergencyFollowup();
        if (newBattle) { _emergencyReadySeen = false; _emergencyReadyRound = 0; }
    }

    private void EnsureEmergencyContext()
    {
        if (_emergencyContextBattle != Broadcast.Generation) ResetEmergencyContext(newBattle: true);
        else if (_emergencyContextRound != _model.Round) ResetEmergencyContext(newBattle: false);
    }

    private EmergencyRequest BeginEmergencyRequest(int index, ushort skill, long uiRequest)
    {
        EnsureEmergencyContext();
        // 用独立编号关联人工点击、现场状态和实际写入结果。
        var request = new EmergencyRequest(++_emergencyRequestToken, uiRequest, Broadcast.Generation, _model.Round, index, skill);
        _emergencyCurrentRequest = request;
        TraceEmergency("request", request);
        return request;
    }

    private string EmergencyResult(EmergencyRequest request, string result)
    {
        TraceEmergency("result", request, result);
        return result;
    }

    private void TraceEmergency(string phase, EmergencyRequest request, string? result = null,
        byte? type = null, int? code = null, FightAck? ack = null, int? observedIndex = null)
    {
        try
        {
            _support.Emergency(_model, ClientDiagnostics.Fields(
                ("phase", phase), ("generation", Broadcast.Generation), ("token", request.Token), ("currentToken", _emergencyRequestToken), ("uiRequest", request.UiRequest),
                ("requestGeneration", request.Battle), ("requestRound", request.Round), ("slot", request.Index), ("skill", request.Skill),
                ("type", type), ("inBattle", InBattle), ("canInject", CanInject), ("sceneReady", SceneReady),
                ("routine", CurrentBattleByRoutine), ("lease", RoutineBattleLease), ("replay", _tap.ReplayActive),
                ("readySeen", _emergencyReadySeen), ("readyRound", _emergencyReadyRound), ("submittedRound", _emergencySkillRound),
                ("skillSubmittedRound", _emergencySkillSubmittedRound), ("active", _model.MyActiveIndex), ("bar", _model.State.Bar.Raw),
                ("confirmed", _emergencyConfirmedSwapIndex), ("followupRound", _emergencyFollowupRound), ("followupSlot", _emergencyFollowupIndex),
                ("result", result), ("code", code), ("ackType", ack?.ReqType), ("ackIndex", ack?.SpiritIndex),
                ("ackSkillSlot", ack?.SkillIndex), ("ackPp", ack?.PpLeft), ("ackPaired", false), ("observedIndex", observedIndex),
                ("localWriteOnly", phase is "sent" or "native_sent")));
        }
        catch { }
    }

    /// <summary>人工单独换宠也使用同局状态锁和同回合名额；不抢先跳过客户端换宠动画。</summary>
    internal string SendEmergencySwap(int target, long uiRequest = 0)
    {
        lock (_stateLock)
        {
            var request = BeginEmergencyRequest(target, 0, uiRequest);
            if (!CanSendEmergencySkill()) return EmergencyResult(request, "当前无法应急换宠");
            uint round = _model.Round;
            if (_emergencySkillRound == round) return EmergencyResult(request, "本回合已提交应急操作，请等待游戏确认");
            int active = _model.MyActiveIndex;
            if (active is < 1 or > 6 || !_model.State.Bar.CanChangeSpirit) return EmergencyResult(request, "当前无法换宠");
            if (target is < 1 or > 6 || target == active ||
                CombatModel.Find(_model.MySpirits, target) is not { Id: > 0, Hp: > 0, Died: false })
                return EmergencyResult(request, "请选择存活的后排宠物");
            // 当前宠可已阵亡；独立补位不能被普通出招的就绪条件挡住。
            if (!InjectEmergencyAction(CombatSession.SkillTypeChangeSpirit, active, (uint)target))
                return EmergencyResult(request, "换宠请求发送失败，可重试");
            ReserveEmergencySwap(round, target);
            _emergencyLastSentRequest = request;
            TraceEmergency("sent", request, type: CombatSession.SkillTypeChangeSpirit);
            Log?.Invoke($"emergency swap from={active} to={target} round={round + 1} playback=client");
            return EmergencyResult(request, $"已发送换上 {target} 号宠物的请求，等待游戏确认");
        }
    }

    private string SendEmergencySkill(EmergencyRequest request)
    {
        if (!IsCurrentEmergencyRequest(request))
            return EmergencyResult(request, "请求已替代或回合已变化，本次未提交");
        if (!InjectEmergencyAction(CombatSession.SkillTypeSkill, request.Index, request.Skill))
            return EmergencyResult(request, _emergencySkillRound == request.Round ? "换宠请求已发送，补招发送失败，可人工重试" : "技能发送失败，可重试");

        MarkEmergencySkillSubmitted(request.Round);
        _rules.SpiritLure.NoteRequestedUse((byte)request.Index, request.Skill);
        _rules.Morpheus.NoteRequestedUse((byte)request.Index, request.Skill);
        _emergencyLastSentRequest = request;
        TraceEmergency("sent", request, type: CombatSession.SkillTypeSkill);
        Log?.Invoke($"emergency skill pet={request.Index} skill=0x{request.Skill:X} round={request.Round + 1} playback=client");
        return EmergencyResult(request, "技能请求已发送，等待游戏结算（不代表服务端已接受）");
    }

    private void MarkEmergencySkillSubmitted(uint round)
    {
        _emergencySkillRound = _emergencySkillSubmittedRound = round;
        ClearEmergencyFollowup();
    }

    // 游戏自身已发技能也占用本轮名额，避免人工应急再提交一次。
    private void ObserveNativeEmergencySkill(int index, uint skill)
    {
        if (!InBattle || CurrentBattleByRoutine || RoutineBattleLease || _tap.ReplayActive) return;
        EnsureEmergencyContext();
        ++_emergencyRequestToken;
        MarkEmergencySkillSubmitted(_model.Round);
        var observed = new EmergencyRequest(_emergencyRequestToken, 0, Broadcast.Generation, _model.Round,
            index, skill <= ushort.MaxValue ? (ushort)skill : (ushort)0);
        _emergencyCurrentRequest = _emergencyLastSentRequest = observed;
        TraceEmergency("native_sent", observed, "normal_game_request", type: CombatSession.SkillTypeSkill);
    }

    private bool InjectEmergencyAction(byte type, int index, uint value)
    {
        if (!CanSendEmergencySkill() || type is not (CombatSession.SkillTypeSkill or CombatSession.SkillTypeChangeSpirit))
            return false;
        var body = CombatCodec.EncodeReqFight(type, (byte)index, value);
        // 人工应急仍只提交所选动作。完整0B0004回合由Flash在ALL_VIDEO_END之后发0B0006；
        // 提前发会令0B0008取消尚未播放完的换宠段，数据换上但模型仍旧。独立0B0007按原生补位流程结束。
        return InjectRawCore(CombatCodec.TReqFight, body, EnergySuppressPlan.KeySerial,"manual_emergency");
    }
    internal bool InjectRecoveryFrame(uint cmd,byte[] body,uint serial)
    {
        lock(_stateLock)
        {
        // 显式清场例外：只准既有逐槽换宠/逃跑/动画结束；玩家对局一律不自动清场。
        bool escape=cmd==CombatCodec.TReqFight&&body.Length==6&&body[0]==CombatSession.SkillTypeEscape;
        bool swap=cmd==CombatCodec.TReqFight&&body.Length==6&&body[0]==CombatSession.SkillTypeChangeSpirit
            &&body[1] is >=1 and <=6&&body[2]==0&&body[3]==0&&body[4]==0&&body[5] is >=1 and <=6;
        if(!escape&&!swap&&cmd!=CombatCodec.TReqMvend)return false;
        if(InBattle&&!RoutineAutoEscape.MayEscape(CurrentBattleByRoutine,CurrentCombatType))return false;
        return InjectRawCore(cmd,body,serial,"recovery");
        }
    }

    private int _routineLease;

    /// <summary>
    /// 本局例程持有「这场是它自己开的」的发令权。见 BattlePacketPolicy / 仓库根 AGENTS.md：
    /// **战斗中不能发封包** —— 例程必须在本地不在战斗时开局，之后只有它开的这场才允许发动作帧。
    /// </summary>
    public bool RoutineBattleLease => Volatile.Read(ref _routineLease) > 0;

    // 例程尚未结束时进入天梯，可能导致开局画面停滞。
    // 以前「持有发令权」= 例程在跑，不管现在这场是谁开的 —— 例程跑到一半玩家点了天梯，天梯这场也会被当成例程的场，
    // 例程的就绪 / 出招 / 逃跑帧照样发进天梯，游戏开战流程被打乱。现在发令权要同时满足：
    //   例程在跑 + 这场开战前最后一个开战请求是例程发的（不是游戏自己发的匹配）+ 对手不是玩家。
    private readonly RoutineBattleOrigin _routineOrigin=new();
    private readonly RoutinePresentationGate _routinePresentation = new();

    public bool NativeOpeningPending { get { lock (_stateLock) return _routineOrigin.NativeOpeningPending; } }
    public bool NativeBattlePresentationProtected { get { lock (_stateLock) return ProtectNativePresentation; } }
    private bool ProtectNativePresentation => _routinePresentation.Protects(
        new(BattleStartedAt, Broadcast.Generation, _model.MyUin), InBattle, _tap.ReplayActive);

    private void ReleaseRoutinePresentation(string reason)
    {
        long previous = Interlocked.Exchange(ref _tap.RoutineMuteUntil, 0);
        if (previous <= Environment.TickCount64) return;
        ClientDiagnostics.Record("routine_presentation_released", ClientDiagnostics.Fields(
            ("reason", reason), ("generation", Broadcast.Generation), ("inBattle", InBattle),
            ("mutedFrames", _tap.RoutineMutedFrames)));
    }

    /// <summary>当前这场是不是例程自己开的（开战回包到达时判定）。</summary>
    public bool CurrentBattleByRoutine { get; private set; }

    /// <summary>例程此刻能不能往「当前这场」发动作帧：不在战斗（准备开局）或这场确实是它开的。</summary>
    private bool RoutineOwnsBattle => RoutineBattleLease && (!InBattle || CurrentBattleByRoutine);

    /// <summary>例程入口取一份发令权（可重入，退出时 Dispose）。</summary>
    public IDisposable TakeRoutineBattleLease()
    {
        Interlocked.Increment(ref _routineLease);
        return new RoutineLeaseHandle(this);
    }

    private sealed class RoutineLeaseHandle : IDisposable
    {
        private BattleWatcher? _owner;
        public RoutineLeaseHandle(BattleWatcher owner) => _owner = owner;
        public void Dispose()
        {
            var o = Interlocked.Exchange(ref _owner, null);
            if (o is not null && Interlocked.Decrement(ref o._routineLease)==0) o._routineOrigin.Release();
        }
    }

    private long _blockedBattleInjects;

    /// <summary>被「战斗中不能发封包」拦下来的帧数（诊断用）。</summary>
    public long BlockedBattleInjects => Interlocked.Read(ref _blockedBattleInjects);

    /// <summary>
    /// 例程发帧的唯一入口：铁律「战斗中不能发封包」在这里落地。
    /// 战斗里发开战帧、或者往不是本局例程开的场里发动作帧，一律拒发并写 tianji_battle.log。
    /// </summary>
    public bool InjectRoutine(uint cmd, byte[] body, uint serial = 0)
    {
        lock(_stateLock)
        {
        // 已放弃的局（对面是屏蔽玩家）：动作帧一律不发，免得把作废变成我方判负。
        if (_abandonBattle && cmd is CombatCodec.TReqFight or CombatCodec.TReqMvend)
        {
            InjectAbandonLog($"本局已放弃，拦下发帧 0x{cmd:X6}");
            return false;
        }
        if (!BattlePacketPolicy.RoutineMaySend(cmd, InBattle, RoutineOwnsBattle, _routineOrigin.NativeOpeningPending))
        {
            BlockRoutineInject(cmd);
            return false;
        }
        if(InBattle&&RoutineBattleOrigin.IsOpening(cmd)){BlockRoutineInject(cmd);return false;}
        long opening=RecordRoutineOpening(cmd,body);
        if (RoutineBattleOrigin.IsOpening(cmd) && opening == 0)
        {
            BlockRoutineInject(cmd, _routineOrigin.NativeOpeningPending ? "原生开局尚未确认" :
                !RoutineBattleLease ? "例程已结束" : "开局参数未识别");
            return false;
        }
        bool ok=InjectRawCore(cmd, body, serial, "routine");
        if (!ok)
        {
            _routineOrigin.Failed(opening);
            if (opening != 0) ClientDiagnostics.Record("routine_start_failed",
                new { reason = "send_failed", sceneReady = SceneReady, connected = _tap.CanInject });
        }
        return ok;
        }
    }

    /// <summary>原样帧版的例程发帧入口（封包脚本用），同样受「战斗中不能发封包」约束。</summary>
    public bool InjectRoutineFrame(byte[] frame)
    {
        lock(_stateLock)
        {
        if (!IsSingleFrame(frame)) return false;
        uint cmd = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(frame.AsSpan(4));
        if (!BattlePacketPolicy.RoutineMaySend(cmd, InBattle, RoutineOwnsBattle, _routineOrigin.NativeOpeningPending))
        {
            BlockRoutineInject(cmd);
            return false;
        }
        long opening=RecordRoutineOpening(cmd,frame.AsSpan(Adf.HeadLen));
        if(RoutineBattleOrigin.IsOpening(cmd)&&opening==0){BlockRoutineInject(cmd);return false;}
        bool ok=InjectFrameCore(frame,"routine_frame");
        if(!ok)_routineOrigin.Failed(opening);
        return ok;
        }
    }

    private void BlockRoutineInject(uint cmd, string? reason = null)
    {
        Interlocked.Increment(ref _blockedBattleInjects);
        var why = reason ?? BattlePacketPolicy.Why(cmd, InBattle, RoutineOwnsBattle, _routineOrigin.NativeOpeningPending);
        if (RoutineBattleOrigin.IsOpening(cmd))
            ClientDiagnostics.Record("routine_start_failed", new { reason = why, inBattle = InBattle,
                pending = _routineOrigin.NativeOpeningPending, lease = RoutineBattleLease });
        Log?.Invoke("battle-inject blocked: " + why);
        try
        {
            File.AppendAllText(Path.Combine(Path.GetTempPath(), "tianji_battle.log"),
                DateTime.Now.ToString("HH:mm:ss.fff ") + "battle-inject blocked: " + why + Environment.NewLine);
        }
        catch { }
    }
    private long RecordRoutineOpening(uint cmd,ReadOnlySpan<byte> body)
    {
        byte type=cmd switch {0x0B0519=>17,0x0B0652=>21,_=>0};uint rival=0;
        if(cmd==CombatCodec.TReqStart&&body.Length==9)
        {type=body[0];rival=System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(body[1..]);}
        if(!RoutineBattleOrigin.IsOpening(cmd)||type==0)return 0;
        return _routineOrigin.RoutineOpening(cmd,RoutineBattleLease,type,rival,MyUin);
    }

    /// <summary>旧例程动作与动画结束必须在同一状态锁里确认原局；不接管玩家场或新局。</summary>
    internal bool InjectRoutineActionAndMovieEnd(byte[] body, uint serial, RoutineBattleStamp expected)
    {
        lock (_stateLock)
        {
            var current = new RoutineBattleStamp(BattleStartedAt, Broadcast.Generation, MyUin);
            if (_disposed || !CanInject || body.Length != 6 || !RoutineActionGate.MaySend(expected, current,
                InBattle, RoutineBattleLease, CurrentBattleByRoutine, CurrentCombatType,
                _tap.ReplayActive, _routineOrigin.NativeOpeningPending))
            {
                BlockRoutineInject(CombatCodec.TReqFight, "例程原局身份已变化或连接不可用，不发送旧动作/动画结束");
                return false;
            }
            return InjectRoutine(CombatCodec.TReqFight, body, serial)
                && InjectRoutine(CombatCodec.TReqMvend, CombatCodec.EncodeMovieEnd(), serial);
        }
    }

    /// <summary>实验：强改客户端看到的 canCombat；null=关闭。</summary>
    public byte? ForceCanCombat { get => _tap.ForceCanCombat; set => _tap.ForceCanCombat = value; }

    /// <summary>改模助手：入站最后一步改精灵编号 / 皮肤；null = 关。只改下行显示，不发包。</summary>

    public bool InjectBatch(IReadOnlyList<(uint Cmd, byte[] Body, uint Serial)> frames)
    {
        lock(_stateLock)
        {
        foreach(var frame in frames)
            if(!BattlePacketPolicy.RoutineMaySend(frame.Cmd,InBattle,RoutineOwnsBattle,_routineOrigin.NativeOpeningPending))
            {BlockRoutineInject(frame.Cmd);return false;}
        foreach(var frame in frames)if(RoutineBattleOrigin.IsOpening(frame.Cmd))_routineOrigin.NativeOpening(frame.Cmd);
        return _tap.InjectBatch(frames);
        }
    }
    private static bool IsSingleFrame(byte[]? frame)=>frame is {Length:>=Adf.HeadLen}
        &&frame[0]==0x95&&frame[1]==0x27
        &&frame.Length==Adf.HeadLen+System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(frame.AsSpan(18));

    /// <summary>原样发送一帧（封包脚本；只把帧头 uin 换成当前账号）。</summary>
    public bool InjectFrame(byte[] frame,string origin="frame")
    {
        lock(_stateLock)
        {
        if(!IsSingleFrame(frame))return false;
        uint cmd=System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(frame.AsSpan(4));
        if(!BattlePacketPolicy.RoutineMaySend(cmd,InBattle,RoutineOwnsBattle,_routineOrigin.NativeOpeningPending)){BlockRoutineInject(cmd);return false;}
        if(RoutineBattleOrigin.IsOpening(cmd))_routineOrigin.NativeOpening(cmd);
        return InjectFrameCore(frame,origin);
        }
    }
    private bool InjectFrameCore(byte[] frame,string origin)
    {
        bool ok = _tap.InjectFrameBytes(frame,origin);
        if (ok) { LastInjectAt = Environment.TickCount64; }
        return ok;
    }

    public bool TryAllRecover()
    {
        return false;
    }


    public uint MyUin => _tap.LastUin;

    internal readonly record struct RivalVisualRepairTarget(long BattleAt, long SceneRevision, long SettledAt,
        uint Round, uint Rival, int Slot, uint Species);

    internal RivalVisualRepairTarget? ReadRivalVisualRepairTarget(long now)
    {
        if (!Monitor.TryEnter(_stateLock)) return null;
        try
        {
            // 原生结果状态持续异常后才检查画面。例程、回放、旧场和已倒下的宠物均无补绘目标。
            if (!InBattle || _model.State.CombatType != 17 || !ProtectNativePresentation ||
                CurrentBattleByRoutine || RoutineBattleLease || _tap.ReplayActive || _model.Round == 0 ||
                RoundResolvedAt <= BattleStartedAt || now - RoundResolvedAt is < 15_000 or > 60_000 ||
                _model.RivalUin == 0 || _model.RivalUin == _model.MyUin ||
                _model.RivalActive is not { Index: >= 1 and <= 6, Id: > 0, Hp: > 0, MaxHp: > 0 } pet)
                return null;
            return new(BattleStartedAt, SceneRevision, RoundResolvedAt, _model.Round, _model.RivalUin, pet.Index, pet.Id);
        }
        finally { Monitor.Exit(_stateLock); }
    }

    internal void CaptureConnectionDiagnostics(bool export)
    {
        if (ClientDiagnostics.Enabled && !_tap.ReplayActive)
            _tap.CaptureConnection(export ? "export" : "sample", force: export);
    }

    internal BattlePlaybackObservation? ReadSlowPlayback(long now)
    {
        if (!Monitor.TryEnter(_stateLock)) return null;
        try { return _tap.ReplayActive ? null : _support.SlowPlayback(now); }
        finally { Monitor.Exit(_stateLock); }
    }

    /// <summary>结算后长时间没有收到 0x0B0008 就绪时的只读状态，用于提示玩家在等对端/服务端。</summary>
    internal readonly record struct ReadyWaitObservation(uint Round, long WaitingMs);

    internal ReadyWaitObservation? ReadReadyWait(long now)
    {
        if (!Monitor.TryEnter(_stateLock)) return null;
        try
        {
            if (_disposed || !InBattle || _tap.ReplayActive || RoundResolvedAt == 0 || _model.Round == 0)
                return null;
            long waiting = now - RoundResolvedAt;
            if (waiting < 15_000) return null;
            if (_emergencyReadySeen && _emergencyReadyRound == _model.Round) return null;
            return new(_model.Round, waiting);
        }
        finally { Monitor.Exit(_stateLock); }
    }

    public bool ReplayActive => false;

    /// <summary>把一帧直接排在客户端下一次入站缓冲末尾交给 Flash（模仿会员·御风术用）。</summary>
    public void QueueInbound(byte[] frame) => _tap.QueueInbound(frame);

    /// <summary>还有多少帧没搭上车。</summary>
    public int PendingInbound => _tap.PendingInboundCount;

    /// <summary>模仿会员「立即生效」：重拉当前场景角色列表（战斗中不发；进场景后才有 Scene）。</summary>
    public bool RequestRoleListRefresh()
    {
        if (InBattle || !SceneReady || Scene == 0) return false;
        return _tap.RequestRoleList(Scene);
    }

    /// <summary>最近一次单只回血请求（species/index）：回包只带 code，成功时靠它落到具体那只。</summary>
    private (int Species, int Index) _pendingHeal;

    /// <summary>对某只宠物走"type=2 免费/VIP 回血"。</summary>
    public bool HealPet(int species, int idx, byte type = 2, uint item = 0)
    {
        bool ok = _tap.InjectHealPet(species, idx, type, item);
        if (ok) _pendingHeal = (species, idx);
        return ok;
    }

    internal bool HealHospitalPet(uint account, int species, int idx)
    {
        lock (_stateLock)
        {
            if (account == 0 || MyUin != account || InBattle || MatchRequestAt != 0
                || _routineOrigin.NativeOpeningPending || _tap.ReplayActive || !SceneReady
                || Scene != RecoveryPolicy.HospitalScene) return false;
            return HealPet(species, idx);
        }
    }

    internal bool JumpHospitalIfIdle(uint account)
    {
        lock (_stateLock)
        {
            if (account == 0 || MyUin != account || InBattle || MatchRequestAt != 0
                || _routineOrigin.NativeOpeningPending || _tap.ReplayActive || !SceneReady) return false;
            return JumpRaw(RecoveryPolicy.HospitalScene);
        }
    }

    internal BattleNavigationState CaptureBattleNavigation()
    {
        lock (_stateLock) return BattleNavigationStateCore();
    }

    private BattleNavigationState BattleNavigationStateCore() => new(MyUin, Room, _navigationConnectionEpoch,
        Broadcast.Generation, Scene, SceneReady, InBattle, MatchRequestAt != 0, LastBattleWild && !LastBattleByRoutine,
        !InBattle && BattleEndedAt != 0 && _model.Finished != 0);

    internal bool TryJumpForAntiBan(BattleNavigationState expected, ushort destination)
    {
        lock (_stateLock)
        {
            // 与开战、匹配和场景回执共用状态锁，避免 UI 读到空闲后使用旧场景发起切换。
            if (_disposed || _tap.ReplayActive || RoutineBattleLease || !CanInject || !IdleForInject ||
                destination == 0 || !BattleNavigationStateCore().CanNavigateFrom(expected)) return false;
            DisarmSceneHijack();
            return TryJumpNow(destination);
        }
    }

    /// <summary>背包队伍（0xB061A 快照）：槽位 → 物种 id。写入在 socket 线程，读用 <see cref="TeamSnapshot"/>。</summary>
    public List<(int Index, int Species)> Team { get; } = new();

    /// <summary>0xB061A 的完整快照：槽位 / 物种 / 等级 / 4 个技能与当前 PP。</summary>
    public List<TeamPet> TeamPets { get; } = new();

    private readonly object _teamLock = new();
    private uint _teamSnapshotAccount;
    private long _teamSnapshotRevision;
    private long _teamObservationRevision;
    private DateTimeOffset _teamSnapshotObservedAt;
    private int _teamRetryToken;
    // 旧调用方用它确认完整背包回包已到，局部面板失效不能推进此版本。
    public long TeamSnapshotRevision => Interlocked.Read(ref _teamSnapshotRevision);
    internal long TeamObservationRevision => Interlocked.Read(ref _teamObservationRevision);
    private long _effortBagMutation;
    internal long EffortBagMutation => Interlocked.Read(ref _effortBagMutation);

    /// <summary>队伍快照（跨线程安全）：读出来再遍历，避免和 0xB061A 的写入打架。</summary>
    public (int Index, int Species)[] TeamSnapshot()
    {
        lock (_teamLock) return Team.ToArray();
    }

    /// <summary>带技能/PP 的队伍快照（战前微操面板用）。</summary>
    public TeamPet[] TeamPetsSnapshot()
    {
        lock (_teamLock) return TeamPets.ToArray();
    }

    /// <summary>当前连接中指定账号的已确认背包。null 表示尚未观察到，有效空背包返回空数组。</summary>
    internal TeamPet[]? ObservedTeamPets(uint account)
    {
        lock (_teamLock)
            return account != 0 && _teamSnapshotAccount == account ? TeamPets.ToArray() : null;
    }

    internal bool HasNewTeamSnapshot(uint account, long previousRevision)
    {
        lock (_teamLock)
            return account != 0 && _teamSnapshotAccount == account && _teamSnapshotRevision != previousRevision;
    }

    /// <summary>账号、版本、最后完整观察时间和宠物在同一把锁内读取；未知账号返回 null。</summary>
    internal TeamObservation? ObservedTeamDetails(uint account)
    {
        lock (_teamLock)
            return account != 0 && _teamSnapshotAccount == account && _teamSnapshotObservedAt != default
                ? new TeamObservation(account, _teamObservationRevision, _teamSnapshotObservedAt, TeamPets.ToArray())
                : null;
    }

    private static bool HasObservedPanel(TeamPet pet) => pet.PanelAttack is not null || pet.PanelDefense is not null ||
        pet.PanelMagic is not null || pet.PanelMagicDefense is not null || pet.PanelSpeed is not null;

    private static TeamPet WithoutObservedPanel(TeamPet pet) => pet with
    {
        PanelAttack = null, PanelDefense = null, PanelMagic = null, PanelMagicDefense = null, PanelSpeed = null
    };

    // 培养/装备回执不能证明旧面板仍有效；只降为未知，不把回执时间冒充完整背包的观察时间。
    private void InvalidateObservedTeamPanels(uint account)
    {
        lock (_teamLock)
        {
            if (account == 0 || _teamSnapshotAccount != account) return;
            bool changed = false;
            for (int i = 0; i < TeamPets.Count; i++)
            {
                if (!HasObservedPanel(TeamPets[i])) continue;
                TeamPets[i] = WithoutObservedPanel(TeamPets[i]);
                changed = true;
            }
            if (changed) Interlocked.Increment(ref _teamObservationRevision);
        }
    }

    // 同房重登也算一次，避免把上一连接残留的 Room 当成本次已进房。
    private long _roomJoinRevision;
    internal long RoomJoinRevision => Interlocked.Read(ref _roomJoinRevision);
    /// <summary>当前房间号（0x030001 回包）。</summary>
    public int Room { get; private set; }

    /// <summary>自己的昵称（从角色数据缓存里取）。</summary>
    public string MyNickname { get; private set; } = "";

    /// <summary>确实在场景里（收到过 0x030004/0x030005 的场景号）。</summary>
    public bool SceneReady { get; private set; }

    /// <summary>能不能代发：必须有"场景 socket"（只在这条连接上发，避免把登录连接写坏）。</summary>
    public bool CanInject => SceneReady && _tap.CanInject;

    /// <summary>对某只宠物用道具（回血用）。</summary>
    public bool UseItemOnPet(int species, int idx, uint itemId) => _tap.InjectUseItem(species, idx, itemId);

    /// <summary>对战模式：把活动回包换成 63B 空包、任务回包换成 -1 空桩；剧院视频/活动列表/任务档案就没有数据。</summary>
    public void SetCombatMode(bool on, bool preserveOfficialGuide = true)
    {
        // 普通对战额外保留官方2539指南；极限仍用原精简表，只改本连接的活动替换体。
        // 先更新当前过滤器的指南设置，再读取活动替换内容。
        Filter.PreserveOfficialGuide = preserveOfficialGuide;
        _tap.ActivityPushStub = on ? Filter.ActivityBody : null;
        _tap.NewsStub = on ? CombatModeFilter.NewsBlockedBody : null;
        _tap.ActivityStub = on ? CombatModeWire.EmptyActivity : null; // 0x0B0515 活动数组：63B 空回包
        _tap.TaskStub = on ? CombatModeFilter.TaskProbeBody : null;   // 0x0E0001 任务列表回包
        _tap.TaskListStub = on ? Array.Empty<byte>() : null;          // 0x0E000A 任务列表数据

    }

    /// <summary>重新载入游戏时清掉场景状态，避免拿旧 socket 去发。</summary>
    public void ResetScene() => RunState(ResetSceneState);

    private void ResetSceneState()
    {
        Protection.Start(0, false);
        ElementLock.Clear();
        if (_tapHooked) BattleRecorder.Interrupt();
        _connectionMonitor.ClearWait();
        _navigationConnectionEpoch++;
        _routineOrigin.Clear();
        _routinePresentation.Clear();
        lock (_teamLock)
        {
            _teamSnapshotAccount = 0;
            _teamSnapshotObservedAt = default;
            Interlocked.Increment(ref _teamObservationRevision);
        }
        QueryData.ResetConnection();
        _ownProfile = null;
        _rules.Delay.Stop();
        Scene = 0;
        SceneRevision++;
        SceneReady = false;
        MatchRequestAt = 0;   // 换连接时不继承上一场待匹配请求。
        _waitingForCombatStart = false;
        ResetNativeLadderWait();
        BattleEndedAt = 0;
        _liveRankedOpponent = false;
        _model.State.LastRivalSkillId = 0;
        _model.State.RivalTurnAction = default;
        LastBattleWild = false;
        _dirty = true;                 // InBattle 也会被切场景清掉，快照要跟上
        _tap.ClearSceneSocket();
    }

    internal bool TryDisconnectScene()
    {
        bool disconnected = false;
        RunState(() =>
        {
            if (!CanInject || InBattle || MatchRequestAt != 0 || RoutineBattleLease || _tap.ReplayActive ||
                !_tap.DisconnectSceneSocket()) return;
            ResetSceneState();
            disconnected = true;
        });
        return disconnected;
    }

    /// <summary>注入链路诊断（状态栏/日志用）。</summary>
    public string InjectDiag => _tap.Diag;

    /// <summary>直接跳场景（不启用"就地"抑制）：用于取消剧院免时返回原地图。</summary>
    public bool JumpRaw(ushort to, ushort? sceneVersion = null)
    {
        // 指定版本时允许同一场景号切换版本，且只在非战斗状态执行。
        if (!SceneReady || Scene == 0 || (sceneVersion.HasValue ? InBattle : Scene == to)) return false;
        _tap.SuppressSceneArrival(0, 0);
        return _tap.InjectSceneChange(Scene, to, sceneVersion);
    }

    /// <summary>socket 空闲够久才注入（避免和 Flash 自己的分片写交错）。</summary>
    public bool IdleForInject => _tap.IdleMs >= 150;

    public void SetVipImitation(bool on)
    {
    }
    /// <summary>真实 VIP 状态：-1 未知 / 0 否 / 1 是。</summary>
    public int RealIsVip => _tap.RealIsVip;

    private readonly object _manualSceneGate = new();
    private bool _manualSceneNavigationPaused;
    public void ArmSceneHijack(ushort target)
    { lock (_manualSceneGate) if (!_manualSceneNavigationPaused) _tap.SceneHijackTarget = target; }
    public void PauseTheaterSceneRouting()
    {
        lock (_manualSceneGate)
        {
            _manualSceneNavigationPaused = true;
            _tap.SceneHijackTarget = 0;
        }
    }
    public void ResumeTheaterSceneRouting()
    { lock (_manualSceneGate) _manualSceneNavigationPaused = false; }

    /// <summary>例程期间的战斗帧不交给游戏（见 SocketTap.RoutineMuteUntil）；结束后再挡 1 秒收尾帧。</summary>
    public void MuteRoutineBattle(bool on, bool tail = true)
    {
        lock (_stateLock)
        {
            if (ProtectNativePresentation) { ReleaseRoutinePresentation("old_routine_mute_refused"); return; }
            Interlocked.Exchange(ref _tap.RoutineMuteUntil, on ? long.MaxValue : tail ? Environment.TickCount64 + 1000 : 0);
        }
    }

    public int RoutineMutedFrames => _tap.RoutineMutedFrames;
    internal long RoutineMuteEndsAt => Interlocked.Read(ref _tap.RoutineMuteUntil);

    /// <summary>
    /// 洛克征召：用游戏私聊给 toQq 发一条天机 BP 暗号。
    /// 战斗中不发（AGENTS.md §1 精神：对局里不额外发包）。回执会被 SocketTap 瞒住不给游戏，天机从 FrameIn 自己读。
    /// </summary>
    public bool SendRecruitChat(uint toQq, string text)
    {
        if (InBattle || toQq == 0 || !SceneReady) return false;
        for (int i = 0; i < 10 && !IdleForInject; i++) Thread.Sleep(40);
        Interlocked.Increment(ref _tap.PendingChatAcks);
        Interlocked.Exchange(ref _tap.LastChatInjectAt, Environment.TickCount64);
        bool ok = _tap.Inject(Tianji.Core.Combat.RecruitWire.CmdChatUp, Tianji.Core.Combat.RecruitWire.ChatBody(toQq, text), 0);
        if (!ok) Interlocked.Decrement(ref _tap.PendingChatAcks);
        Log?.Invoke($"recruit send to={toQq} text={text} ok={ok}");
        return ok;
    }

    /// <summary>娱乐助手·动画屏蔽（位标志见 SocketTap.AnimBlock*）。</summary>
    public void SetAnimBlock(int mask) => _tap.AnimBlock = mask;
    public void DisarmSceneHijack() => _tap.SceneHijackTarget = 0;

    /// <summary>
    /// 切场景：单帧 0x030004，version/serial 用客户端真实帧学到的值。
    /// （早先直接发单帧 + 自增 serial 会被服务端断线；三帧序列也不是必须，0x030003 是入场角色列表请求）
    /// </summary>
    /// <summary>
    /// 立即跳（复用客户端自己的切图帧模板），一键用。
    /// keepCurrentScene=true 时抑制 144 的到达帧，画面留在当前地图（「就地」模式）；
    /// </summary>
    public bool TryJumpNow(ushort to, bool keepCurrentScene = false, ushort? sceneVersion = null)
    {
        if (!SceneReady || Scene == 0 || Scene == to || !IdleForInject) return false;
        _tap.SceneHijackTarget = to;              // 到达时 SetScene 会提示并清标记
        if (keepCurrentScene) _tap.SuppressSceneArrival(to, 20000);
        else _tap.SuppressSceneArrival(0, 0);
        if (!_tap.InjectSceneChange(Scene, to, sceneVersion))
        {
            _tap.SuppressSceneArrival(0, 0);
            _tap.SceneHijackTarget = 0;
            return false;
        }
        return true;
    }

    /// <summary>请求完整背包列表（SPIRIT_BAG_DATA = 0xB000A），用于宠物助手“获取”。</summary>
    public bool RequestBag() => _tap.Inject(0x0B000A, Array.Empty<byte>(), 0);

    /// <summary>让服务端重发队伍快照（0x0B061A，客户端平时也是这么要的）。回包带每只技能的剩余 PP。</summary>
    public bool RequestTeam(uint expectedAccount = 0)
    {
        lock (_stateLock)
            return !_disposed && !InBattle && MatchRequestAt == 0 && !_tap.ReplayActive && CanInject &&
            (expectedAccount == 0 || MyUin == expectedAccount) && _tap.Inject(0x0B061A, new byte[4], 0);
    }

    /// <summary>快照专用只读队伍查询：仅在缺性格/努力/亲密加点时重试；不发战斗动作/结算帧。</summary>
    private bool RequestTeamForSnapshot(uint expectedAccount)
    {
        lock (_stateLock)
            return !_disposed && !_tap.ReplayActive && CanInject &&
                (expectedAccount == 0 || MyUin == expectedAccount) && _tap.Inject(0x0B061A, new byte[4], 0);
    }

    /// <summary>
    /// 匹配等待/开战初期若还缺己方完整配置，重试只读 0xB061A；最多 10 次、每次 240ms。
    /// 成功后由 ParseTeam 更新；开战期间收到时补抓 OwnTraining 并强制发布开局快照。
    /// </summary>
    private void StartTeamSnapshotRetry(uint account)
    {
        if (account == 0) return;
        int token = Interlocked.Increment(ref _teamRetryToken);
        _ = Task.Run(async () =>
        {
            try
            {
                for (int i = 0; i < 10; i++)
                {
                    if (Volatile.Read(ref _teamRetryToken) != token || _disposed || _tap.ReplayActive) return;
                    if (!InBattle && ObservedTeamDetails(account) is { } before &&
                        DateTimeOffset.UtcNow - before.ObservedAt <= TimeSpan.FromSeconds(2)) return;
                    if (!RequestTeamForSnapshot(account)) { await Task.Delay(120).ConfigureAwait(false); continue; }
                    await Task.Delay(240).ConfigureAwait(false);
                }
                if (InBattle && !_disposed) RunState(() => { }, force: true);
            }
            catch { }
        });
    }

    internal async Task<QueryRank?> QueryRankAsync(uint target, CancellationToken ct)
    {
        if (target == 0) return null;
        uint serial = QuerySerial();
        var reply = await RequestQueryFrameAsync(QueryAssistantWire.CmdRank, QueryAssistantWire.BuildRankTarget(target),
            serial, candidate => candidate.Head.Serial == serial, ct, sceneOnly: true).ConfigureAwait(false);
        return reply is { } frame ? QueryAssistantWire.DecodeRank(target, frame.Body) : null;
    }


    /// <summary>
    /// 登录进场景后空闲时预取一次本人官方天梯战绩（0x0B0514），取得当前赛季、段位和胜点。
    /// 只读、脱战/不匹配/空闲才发；回包由 QueryAssistantCollector 采集并上传，再作为同季查询依据。
    /// </summary>
    internal async Task PrewarmOwnProfileAsync()
    {
        long now = Environment.TickCount64;
        if (_profilePrewarmAt != 0 && now - _profilePrewarmAt < ProfilePrewarmCooldownMs) return;
        if (_disposed || !_tapHooked || _tap.ReplayActive || InBattle || MatchRequestAt != 0 ||
            RoutineBattleLease || !CanInject || !SceneReady || !IdleForInject) return;
        _profilePrewarmAt = now;
        try
        {
            var profile = await QueryOwnLadderProfileAsync(default).ConfigureAwait(false);
            BackfillLog(profile is null
                ? "profile 本人战绩空回包"
                : $"profile 本人战绩 rankLevel={profile.Value.RankLevel} season={profile.Value.Season?.ToString() ?? "unknown"}");
        }
        catch (Exception ex)
        {
            _profilePrewarmAt = 0;
            BackfillLog("profile 本人战绩查询失败 " + ex.GetType().Name);
        }
    }

    /// <summary>只读查询本人天梯战绩（0x0B0514，空请求体）；返回当前段位与赛季等信息。</summary>
    internal async Task<LadderProfile?> QueryOwnLadderProfileAsync(CancellationToken ct)
    {
        uint serial = QuerySerial();
        var reply = await RequestQueryFrameAsync(QueryAssistantWire.CmdLadderProfile, [], serial,
            candidate => candidate.Head.Serial == serial &&
                QueryAssistantWire.DecodeLadderProfile(candidate.Body) is not null,
            ct, sceneOnly: true).ConfigureAwait(false);
        return reply is { } frame ? QueryAssistantWire.DecodeLadderProfile(frame.Body) : QueryData.CurrentLadderProfile;
    }


    /// <summary>场外本人守护UI资料；空请求、场景连接，只接受本次身份和串号。</summary>
    internal async Task<GuardianSelection?> QueryOwnGuardianAsync(uint account, CancellationToken ct)
    {
        long scene = SceneRevision, started = BattleStartedAt;
        bool Current() => account != 0 && !_disposed && _tapHooked && MyUin == account && SceneReady
            && SceneRevision == scene && BattleStartedAt == started && CanInject && !InBattle
            && MatchRequestAt == 0 && !RoutineBattleLease && !_tap.ReplayActive && !ServerBattleStuck;
        lock (_stateLock) { if (!Current()) return null; }
        uint serial = QuerySerial();
        var reply = await RequestQueryFrameAsync(GuardianUiCodec.Command, [], serial,
            candidate => Current() && candidate.Head.Serial == serial && GuardianUiCodec.Decode(candidate.Body) is not null,
            ct, sceneOnly: true, stillCurrent: Current).ConfigureAwait(false);
        lock (_stateLock)
            return Current() && reply is { } matched ? GuardianUiCodec.Decode(matched.Body) : null;
    }

    internal async Task<PlayerProfile?> QueryPlayerAsync(uint target, CancellationToken ct)
    {
        if (target == 0) return null;
        var body = new byte[4];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(body, target);
        uint serial = QuerySerial();
        var reply = await RequestQueryFrameAsync(PlayerMarkCodec.TUserDetail, body, serial,
            candidate => candidate.Head.Serial == serial &&
                         PlayerMarkCodec.DecodeUserDetail(candidate.Body)?.Uin == target, ct).ConfigureAwait(false);
        return reply is { } frame ? PlayerMarkCodec.DecodeUserDetail(frame.Body) : null;
    }

    /// <summary>回影本人资料只读入口：固定本人目标，不接收任意包体；战斗、匹配、回放和例程期间拒绝。</summary>
    internal bool RequestOwnHuiyingRead(uint account, uint command, long sceneRevision, long startedAt,
        HuiyingObservation observation, out bool attempted, out long warehouseCycle)
    {
        attempted = false;
        warehouseCycle = 0;
        if (command is not (PlayerMarkCodec.TUserDetail or 0x0B061A or 0x0B0021 or 0x0B0067)) return false;
        lock (_stateLock)
        {
            if (_disposed || !_tapHooked || !SceneReady || !CanInject || InBattle || MatchRequestAt != 0 ||
                RoutineBattleLease || _tap.ReplayActive || ServerBattleStuck || !IdleForInject ||
                account == 0 || MyUin != account || _tap.LastUin != account || SceneRevision != sceneRevision || BattleStartedAt != startedAt)
                return false;
            var body = new byte[4];
            if (command is PlayerMarkCodec.TUserDetail or 0x0B0021)
                System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(body, account);
            if (command == 0x0B0067 && !observation.BeginOwnWarehouseRead(account, out warehouseCycle)) return false;
            attempted = true;
            return _tap.Inject(command, body, command == 0x0B0067 ? 0 : QuerySerial(), sceneOnly: true);
        }
    }

    internal async Task<QueryLadder[]> QueryLadderAsync(CancellationToken ct)
    {
        //   1) sceneOnly:true —— 0x0B0515 是区域服上的读查询，别走 _battleSocket；
        //   2) 用自己的随机 serial —— 游戏自己发这帧时用的是 serial=0，撞号会让服务端把两次查询当成一次。
        uint serial = QuerySerial();
        var reply = await RequestQueryFrameAsync(QueryAssistantWire.CmdLadder, [], serial,
            candidate => candidate.Head.Serial == serial &&
                         QueryAssistantWire.DecodeLadder(candidate.Body).Length > 0, ct,
            sceneOnly: true).ConfigureAwait(false);
        return reply is { } frame ? QueryAssistantWire.DecodeLadder(frame.Body) : QueryData.LocalLadder;
    }

    private static uint QuerySerial() => (uint)Random.Shared.NextInt64(1, 1L + uint.MaxValue);

    internal async Task<uint?> QueryOnlineSecondsAsync()
    {
        const uint serial = 0x4D585042;
        var frame = await RequestQueryFrameAsync(0x030033, [], serial,
            candidate => candidate.Head.Serial == serial && candidate.Body.Length == 10, default, sceneOnly: true)
            .ConfigureAwait(false);
        if (frame is not { } reply) return null;
        try
        {
            var reader = new CombatReader(reply.Body);
            return CombatCodec.ReadReturnCode(reader).Code == 0 && reader.Remaining == 4 ? reader.U32() : null;
        }
        catch (CombatDecodeException) { return null; }
    }

    /// <summary>发送只读查询，匹配、对局、回放和例程期间一律拒绝。</summary>
    private async Task<Adf.Frame?> RequestQueryFrameAsync(uint cmd, byte[] body, uint serial,
        Func<Adf.Frame, bool> matches, CancellationToken ct, bool sceneOnly = false, Func<bool>? stillCurrent = null)
    {
        if (!_tapHooked || _tap.ReplayActive || InBattle || !CanInject) return null;
        uint uin = MyUin;
        if (uin == 0) return null;
        var reply = new TaskCompletionSource<Adf.Frame>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Receive(Adf.Frame frame)
        {
            if (_tap.ReplayActive || frame.Head.CmdId != cmd || frame.Head.Uin != uin || !matches(frame)) return;
            reply.TrySetResult(frame);
        }

        FrameIn += Receive;
        try
        {
            lock (_stateLock)
            {
                if (ct.IsCancellationRequested || InBattle || MatchRequestAt != 0 || RoutineBattleLease ||
                    _tap.ReplayActive || !CanInject || MyUin != uin || stillCurrent?.Invoke() == false) return null;
                if (cmd == QueryAssistantWire.CmdRank)
                    QueryData.ObserveSent(Adf.Create(cmd, uin, serial, body));
                if (!_tap.Inject(cmd, body, serial, sceneOnly)) return null;
            }
            var frame = await reply.Task.WaitAsync(TimeSpan.FromSeconds(3), ct).ConfigureAwait(false);
            return MyUin == uin ? frame : null;
        }
        catch (TimeoutException) { return null; }
        finally { FrameIn -= Receive; }
    }

    /// <summary>原地交换两个背包槽。和开战回包使用同一状态锁。</summary>
    public bool SwapBagSlots(byte[] body)
    {
        lock (_stateLock)
            return !InBattle && CanInject && InjectRaw(CombatCodec.TSwapSpirits, body, 0);
    }

    internal bool SendEffortRequest(uint cmd, byte[] body, uint serial, uint account, long sceneRevision,
        long startedAt, TeamPet? expected, long bagMutation)
    {
        lock (_stateLock)
        {
            if (!CanInject || InBattle || MatchRequestAt != 0 || ServerBattleStuck || RoutineBattleLease ||
                _tap.ReplayActive || MyUin != account || SceneRevision != sceneRevision || BattleStartedAt != startedAt)
                return false;
            if (expected is not null)
            {
                lock (_teamLock)
                {
                    if (EffortBagMutation != bagMutation || !TeamPets.Any(p => p.Slot == expected.Slot &&
                        p.Species == expected.Species && p.CatchTime == expected.CatchTime &&
                        p.EffortAvailable == expected.EffortAvailable && p.Efforts.SequenceEqual(expected.Efforts)))
                        return false;
                }
            }
            return InjectRaw(cmd, body, serial);
        }
    }

    internal bool InjectCustomPlanBag(uint cmd, byte[] body, uint serial)
    {
        lock (_stateLock)
        {
            if (InBattle || MatchRequestAt != 0 || !CanInject) return false;
            // 背包换技能只走场景连接；绝不借用上一次野怪场的battleSocket。
            if (cmd == BagSkillWire.Command)
                return SceneReady && !ServerBattleStuck && RoutineBattleLease && !_tap.ReplayActive &&
                    MyUin != 0 && _tap.LastUin == MyUin &&
                    _tap.Inject(cmd, body, serial, sceneOnly: true);
            return InjectRoutine(cmd, body, serial);
        }
    }

    /// <summary>压1血脱战读取仓库：在同一把状态锁内登记收包周期并发送，不经过自然send事件。</summary>
    internal bool RequestOneHpWarehouse(uint account, HuiyingObservation observation, out long cycle)
    {
        cycle = 0;
        lock (_stateLock)
        {
            if (_disposed || !_tapHooked || !SceneReady || !CanInject || InBattle || MatchRequestAt != 0 ||
                !RoutineBattleLease || _tap.ReplayActive || ServerBattleStuck || account == 0 || MyUin != account || _tap.LastUin != account)
                return false;
            var body = new byte[4];
            if (!observation.BeginOwnWarehouseRead(account, out cycle)) return false;
            // 仓库是区域服查询；退战后旧battleSocket仍可能存在，必须固定场景连接。
            return _tap.Inject(TeamWire.CmdWarehouse, body, 0, sceneOnly: true);
        }
    }

    /// <summary>
    /// 「就地」跳图：服务端把你当到目标图，但客户端收不到到达帧 → 画面不切。
    /// ms 给足，例程跑多久就抑制多久（默认 2 分钟，例程每轮会续一次）。
    /// </summary>
    public void KeepClientScene(ushort scene, int ms = 120000)
    {
        if (scene != 0) _tap.SuppressSceneArrival(scene, ms);
    }

    /// <summary>静默切图：优先 TryJumpNow 的不切画面模式，失败就用普通注入（会切画面）。</summary>
    public bool JumpSilent(ushort to)
    {
        if (!SceneReady || Scene == 0 || Scene == to) return false;
        for (int i = 0; i < 10 && !IdleForInject; i++) Thread.Sleep(40);
        bool ok = TryJumpNow(to, keepCurrentScene: true);
        if (ok) KeepClientScene(to);
        return ok;
    }

    /// <summary>防禁赛：主动发起野怪战（本地不在战斗时才能发）。</summary>
    public bool StartWildBattle(uint rivalId) => !InBattle && _tap.StartWildBattle(rivalId);

    /// <summary>防禁赛：补一条战斗资源就绪。</summary>
    public bool SendBattleReady() => _tap.SendBattleReady();

    public bool InjectChangeScene(ushort to)
    {
        if (!SceneReady || Scene == 0) return false;
        _tap.SuppressSceneArrival(to, 20000);
        if (!_tap.InjectSceneChange(Scene, to)) { _tap.SuppressSceneArrival(0, 0); return false; }
        return true;
    }

    /// <summary>0xB061A 队伍/背包快照 → Team + TeamPets（带技能与当前 PP），布局见 TeamSnapshotCodec。</summary>
    private void ParseTeam(byte[] body, uint account)
    {
        try
        {
            var pets = TeamSnapshotCodec.Parse(body);
            Log?.Invoke($"team-snapshot len={body.Length} count={(body.Length > 8 ? body[8] : -1)} parsed={pets.Count}");
            if (pets.Count == 0 && !TeamSnapshotCodec.IsEmptySnapshot(body)) return;
            lock (_teamLock)
            {
                Team.Clear();
                foreach (var p in pets) Team.Add((p.Slot - 1, p.Species)); // 旧 Team 用 0 基下标
                TeamPets.Clear();
                TeamPets.AddRange(pets);
                _teamSnapshotAccount = account;
                _teamSnapshotObservedAt = DateTimeOffset.UtcNow;
                Interlocked.Increment(ref _teamSnapshotRevision);
                Interlocked.Increment(ref _teamObservationRevision);
            }
            if (InBattle && account != 0 && account == _model.MyUin) ScheduleLateTeamCapture(account);
        }
        catch { }
    }

    /// <summary>开战初期才到的 0xB061A：补抓己方性格/努力/个体并强制刷新一次快照，让开局快照带上。</summary>
    private void ScheduleLateTeamCapture(uint account)
    {
        _ = Task.Run(async () =>
        {
            await Task.Delay(30).ConfigureAwait(false);
            try
            {
                if (_disposed || !InBattle) return;
                RunState(() =>
                {
                    if (!InBattle || ObservedTeamDetails(account) is not { } own) return;
                    long observed = own.ObservedAt.ToUnixTimeMilliseconds();
                    long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                    OwnBattlePanelEvidence.Capture(_model, account, own.Pets, observed, now);
                    _rules.Computation.SetOwnEvidence(own.Account, own.Pets, observed, now);
                }, force: true);
            }
            catch { }
        });
    }

    private void SetScene(ushort scene, bool recordSupport, ushort version = 0, uint sourceCommand = 0)
    {
        if (scene == 0) return;
        if (scene != Scene || version != 0) SceneVersion = version;
        SceneRevision++;
        if (scene == Scene) return;
        if (recordSupport && _tapHooked) BattleRecorder.Interrupt();
        if (recordSupport && InBattle)
        {
            ClientDiagnostics.Record("battle_scene_interruption", ClientDiagnostics.Fields(
                ("sourceCommand", sourceCommand), ("previousScene", Scene), ("nextScene", scene),
                ("generation", Broadcast.Generation), ("round", _model.Round),
                ("byRoutine", CurrentBattleByRoutine), ("nativePresentationProtected", ProtectNativePresentation),
                ("mutedFrames", _tap.RoutineMutedFrames)));
            _tap.CaptureConnection("scene_change", close: true);
            _support.Interrupted(_model.Round);
        }
        QueryData.ClearBattle();
        Scene = scene;
        InBattle = false;                       // 切场景一定不在战斗里
        _rules.Delay.Stop();
        LastBattleAt = 0;
        // 战斗结束会重进场景，这里不能清 BattleEndedAt（PVE恢复 还要用）；靠 AutoRecoverMaxAgeMs 过期
        if (_tap.SceneHijackTarget != 0 && scene == _tap.SceneHijackTarget)
        {
            _tap.SceneHijackTarget = 0;
            Notice?.Invoke("剧院免时：已到达 144 大剧院");
        }
        _dirty = true;                          // InBattle 被清掉，展示层要看到"已脱战"
        SceneChanged?.Invoke(scene);
    }
    public CombatModel Model => _model;

    /// <summary>底层 socket 钩子（方案录制用，只读）。</summary>
    public SocketTap Tap => _tap;
    public bool InBattle { get; private set; }
    public string LastError { get; private set; } = "";
    public long Frames => _tap.Frames;
    public long Packets => _tap.Bytes;
    public bool TapHooked => _tapHooked;
    public string TapModule => _tap.ModuleName;

    public string NicknameOf(uint uin) => Mark(uin)?.Nickname ?? "";
    public PlayerProfile? Mark(uint uin) => uin != 0 && uin == MyUin && _ownProfile is { } own && own.Uin == uin ? own : null;
    public IReadOnlyList<PlayerProfile> SeenInScene(ushort scene, long withinMs) => [];

    /// <summary>
    /// 所有会改战斗状态（或改展示输入：段位/天赋/场景）的入口都从这里走：
    /// 进锁执行 → 需要时捕获一份快照 → 出锁后再通知订阅方（不在锁里回调 UI / 画界面）。
    /// </summary>
    private void RunState(Action body, bool force = false)
    {
        BattleSnapshot? snap = null;
        lock (_stateLock)
        {
            body();
            PublishSwapFix();
            if (force) _dirty = true;
            if (_dirty)
            {
                _dirty = false;
                bool urgent = _urgent;
                _urgent = false;
                long version = _snapshotVersion + 1;
                _snapshotVersion = version;
                var s = BattleSnapshotBuilder.Capture(_model, _rules, Broadcast, InBattle, version,
                    Environment.TickCount64, TrainerLevelOf, urgent, LadderRankOf, ElementRankOf, _liveRankedOpponent,
                    interceptedZeroLoss: !_tap.ReplayActive && Protection.ZeroLoss);
                s.CaptureDisplay(_displayRules, _rules);
                // 刷新泵可能把终局与紧随的回血合并成一次绘制，必须在发布前保留终局。
                if (BattleEndedAt != 0) s.RetainSettledCards(_snapshot);
                Volatile.Write(ref _snapshot, s);
                // 在版本发布顺序内只交接引用。序列化及文件操作全部在独立线程。
                _stateExport?.Publish(s, Catalog, !ReplayActive && !CurrentBattleByRoutine);
                snap = s;
            }
        }
        if (snap is not null)
        {
            try { SnapshotChanged?.Invoke(snap); } catch { /* 订阅方自己负责不抛 */ }
        }
    }

    // ---- 换宠卡模自愈：把「服务端认定的出战位 + 各位技能」发布给发送钩子（SwapFix） ----
    private int _sfActive, _sfPrev;
    private long _sfAt;

    /// <summary>阵亡去重开关（辅助功能 → 进阶 → 智能保护 → 阵亡去重，默认关）。</summary>
    public void SetDeathDedup(bool enabled) => _model.DedupDeath = enabled;

    /// <summary>卡模自愈开关（辅助功能 → 进阶 → 智能保护）。</summary>
    public void SetDelayDetection(bool enabled)
    {
        if (_rules.Delay.Enabled == enabled) return;
        RunState(() => { _rules.Delay.Enabled = enabled; _dirty = true; });
    }

    public bool SwapFixEnabled { get => _tap.SwapFixEnabled; set => _tap.SwapFixEnabled = value; }

    /// <summary>本次运行里校正过几帧（诊断用）。</summary>
    public long SwapFixHits => Interlocked.Read(ref _tap.SwapFixHits);

    /// <summary>
    /// 在状态锁里调：入站帧（0xB0001 / 0xB0007 / 回合帧）处理完立刻更新，发送钩子在 Flash 线程读。
    /// 入站帧是在 Flash 收包之前同步喂给我们的，所以这里的出战位不会比 Flash 晚。
    /// </summary>
    private void PublishSwapFix()
    {
        if (!InBattle || _tap.ReplayActive || _model.MyUin == 0 || _model.MySpirits.Count == 0 || _model.MyActiveIndex <= 0)
        {
            if (_tap.SwapFixState is not null) Volatile.Write(ref _tap.SwapFixState, null);
            _sfActive = _sfPrev = 0;
            return;
        }
        int active = _model.MyActiveIndex;
        var published = Volatile.Read(ref _tap.SwapFixState);
        bool sameBattle = published is not null && published.Account == _model.MyUin
            && published.Connection == _tap.BattleSocketIdentity && published.BattleStartedAt == BattleStartedAt
            && published.Generation == Broadcast.Generation;
        bool sameSkills = SwapFix.MatchesRoster(published, _model.MySpirits, _model.MyUin,
            _tap.BattleSocketIdentity, BattleStartedAt, Broadcast.Generation);
        if (active == _sfActive && sameSkills) return;
        if (active != _sfActive || !sameBattle)
        {
            _sfPrev = sameBattle ? _sfActive : 0;
            _sfActive = active;
            _sfAt = Environment.TickCount64;
            _tap.ResetSwapFixNotice();
        }
        int max = 0;
        foreach (var sp in _model.MySpirits) max = Math.Max(max, sp.Index);
        var skills = new ushort[Math.Min(max, 16) + 1][];
        for (int i = 0; i < skills.Length; i++) skills[i] = Array.Empty<ushort>();
        foreach (var sp in _model.MySpirits)
            if (sp.Index > 0 && sp.Index < skills.Length) skills[sp.Index] = (ushort[])sp.SkillIds.Clone();
        Volatile.Write(ref _tap.SwapFixState, new SwapFixView(_sfActive, _sfPrev, _sfAt, skills,
            _model.MyUin, _tap.BattleSocketIdentity, BattleStartedAt, Broadcast.Generation));
    }

    /// <summary>强制捕获并广播一份新快照：界面上改了标记开关 / 换边 / 重设来源时用。</summary>
    public void Republish() => RunState(() => { }, force: true);

    private int TrainerLevelOf(uint uin) => Mark(uin)?.TrainerLevel ?? 0;

    private int? LadderRankOf(uint uin) => QueryData.LocalLadderRank(_model.MyUin, uin, BattleStartedAt);

    private string? ElementRankOf(uint uin) =>
        QueryData.LocalRank(_model.MyUin, uin, BattleStartedAt)?.MaxStar is { } star && star.IsValid()
            ? star.Label() : null;

    /// <summary>
    /// 最近一次 0xB0062（天赋刷新推送）的六维：物攻 / 物防 / 魔攻 / 魔防 / 速度 / 精力。
    /// 包体最后 6 字节就是改后的天赋，1 字节 1 项，无编码；有时前面还跟 6 字节"改前"。
    /// </summary>
    public ushort[]? LastTalent { get; private set; }
    public long LastTalentAt { get; private set; }
    public event Action<ushort[]>? TalentRefreshed;
    public Action<string>? Log;

    /// <summary>
    /// 挂技能/精灵数据表：只赋 <see cref="Catalog"/> 与两个判定委托，不碰 socket。
    /// 变化技能用 damageType==3，不要用 PowerValue==0：固定伤害/一击必杀等 426 条也是 0 威力。
    /// </summary>
    public void AttachCatalog(CombatCatalog? catalog)
    {
        Catalog = catalog;
        _model.IsChangeSkill = id => Catalog?.Skill(id) is { } sk && sk.DamageType == 3;
        _model.IsPowerSkill = id => Catalog?.Skill(id) is { } sk && sk.PowerValue > 0;
    }

    public bool Start()
    {
        // 数据由 GameData 统一加载；这里只取当前快照，不再重复读 JSON。
        GameData.EnsureInitialized();
        AttachCatalog(GameData.Current);
        if (Catalog is null) LastError = "catalog: " + GameData.StatusText;
        // 默认只走内存回调（BattleWatcher.Log），落盘要显式开 TIANJI_PP_TRACE=1。
        // 以前每次 PP 变化都同步 AppendAllText 两次，战斗中属于纯浪费。
        bool ppToFile = Environment.GetEnvironmentVariable("TIANJI_PP_TRACE") == "1"
                        || Environment.GetEnvironmentVariable("TIANJI_BATTLE_TRACE") == "1";
        CombatModel.PpTrace = s =>
        {
            Log?.Invoke("pp-trace " + s);
            if (!ppToFile) return;
            try
            {
                ClientTraceFiles.Pp(
                    DateTime.Now.ToString("HH:mm:ss.fff") + " " + s + Environment.NewLine);
            }
            catch { }
        };
        CombatModel.StageTrace = s => Log?.Invoke("stage-trace " + s);
        CombatModel.HpTrace = s => Log?.Invoke("hp-trace " + s);
        _rules.Blood.Trace = s => Log?.Invoke(s);   // 血脉推断（blood: …）进 tianji_battle.log，女帝/械龙数据不对时有据可查
        _tap.Frame += OnFrame;
        _tap.FrameSent += frame =>
        {
            if (!_tap.ReplayActive) QueryData.ObserveSent(frame);
        };
        _tap.FrameSent += frame => RunState(() =>
        {
            _displayRules?.Record(frame.Head.CmdId, frame.Body, true, Environment.TickCount64);
            if (!_tap.ReplayActive && frame.Head.CmdId is CombatCodec.TSwapSpirits or TeamWire.CmdStore or TeamWire.CmdCarry
                or CombatCodec.TSpiritUseItem or EffortAllocation.Command)
                Interlocked.Increment(ref _effortBagMutation);
            if (RecordFrames && !_tap.ReplayActive && frame.Head.CmdId != CmdStart)
            {
                // 当场区分主动选择与被迫补位。发出不代表成功，也不代表操作人身份。
                bool? voluntary = null;
                if (frame.Head.CmdId == 0x0B0003 && InBattle && frame.Head.Uin == _model.MyUin &&
                    frame.Body.Length == 6 && frame.Body[1] == _model.MyActiveIndex)
                    voluntary = frame.Body[0] switch
                    {
                        1 when _model.Bar.CanAttack => true,
                        2 when _model.Bar.CanChangeSpirit => _model.Bar.Raw != 1 && _model.MyActive is { Hp: > 0 },
                        _ => null
                    };
                BattleRecorder.Frame(frame.Head.CmdId, frame.Body, true, frame.Head.Uin, frame.Head.Serial, voluntary);
            }
            BattleActionTrace.Native(frame);
            if (frame.Head.CmdId == CombatCodec.TResLoad) ScheduleLoadProbe();
            if (InBattle && !_tap.ReplayActive)
            {
                if (frame.Head.CmdId == CombatCodec.TResLoad)
                {
                    long now = Environment.TickCount64;
                    _tap.LiveTrace?.LoadRequested(now);
                    _support.Opening(BattleOpeningStep.ResourceSent, now, frame.Body.Length >= 4
                        ? System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(frame.Body) : null);
                }
                else if (frame.Head.CmdId == CombatCodec.TReqMvend)
                {
                    long now = Environment.TickCount64;
                    _support.Opening(BattleOpeningStep.MovieEndSent, now);
                    _support.MovieEndObserved(now);
                    _tap.LiveTrace?.MovieRequested(now);
                }
            }
            if (frame.Head.CmdId == 0x0B0003 && frame.Body.Length >= 6 && frame.Body[0] == 1)
            {
                long? actionObservedAt = _model.Round == 0 && InBattle && !_tap.ReplayActive && _support.Active
                    ? Environment.TickCount64 : null;
                // 用请求里的 1-based 精灵位登记选招，换宠后的第一发也能配对。
                uint skill = (uint)((frame.Body[2] << 24) | (frame.Body[3] << 16) | (frame.Body[4] << 8) | frame.Body[5]);
                _model.NoteSkillSent(skill, (byte)frame.Body[1], playbackClick: _tap.ReplayActive);
                ObserveNativeEmergencySkill(frame.Body[1], skill);
                if (InBattle && !_tap.ReplayActive)
                {
                    _rules.SpiritLure.NoteRequestedUse(frame.Body[1], skill);
                    _rules.Satiety.NoteRequestedUse(frame.Body[1], skill);
                    // 人工注入的MXFZ帧在成功发送处单独登记，钩子回报不重复算第二次实际请求。
                    if (frame.Head.Serial != EnergySuppressPlan.KeySerial)
                        _rules.Morpheus.NoteRequestedUse(frame.Body[1], skill);
                }
                if (InBattle && !_tap.ReplayActive) _support.Skill(_model, frame.Body[1], skill, actionObservedAt);
                _dirty = true;
                _urgent = true;
            }
            // 回放的本地开战已被拦截，不应留下一个永远等不到真实回执的待匹配状态。
            if (RoutineBattleOrigin.IsOpening(frame.Head.CmdId))
            {
                MatchRequestAt = Environment.TickCount64;
                StartTeamSnapshotRetry(MyUin);
                ResetNativeLadderWait();
                _nativeLadderQueued = !_tap.ReplayActive && frame.Head.CmdId == MatchContinuation.Ladder
                    && frame.Head.Uin != 0 && frame.Head.Uin == MyUin;
                if (frame.Head.CmdId == CombatCodec.TReqStart) _waitingForCombatStart = true;
                // 原生发送与本机注入是不同通道；不以300ms巧合把玩家匹配认成例程。
                long nativeOpening = _routineOrigin.NativeOpening(frame.Head.CmdId);
                if (_nativeLadderQueued) _nativeLadderOpening = nativeOpening;
                if (!_tap.ReplayActive)
                {
                    _routinePresentation.NativeOpening(frame.Head.Uin);
                    if (ProtectNativePresentation) ReleaseRoutinePresentation("native_opening_observed");
                    _dirty = _urgent = true;
                }
            }
            if(!InBattle&&frame.Head.CmdId is LadderCancelCommand or 0x0B0653 or 0x0B066F)_routineOrigin.Release();
            if (frame.Head.CmdId == LadderCancelCommand && !_tap.ReplayActive && !InBattle &&
                _nativeLadderQueued && !_waitingForCombatStart && frame.Head.Uin == MyUin)
                _nativeLadderCancel = frame.Head;


            if (frame.Head.CmdId is 0x0B0005 or BagSkillWire.Command or 0x0B000F or 0x0B0012 or 0x0B0014)
            {
                Log?.Invoke($"wire-sent cmd=0x{frame.Head.CmdId:X6} len={frame.Body.Length} " +
                            $"hex={Convert.ToHexString(frame.Body)}");
            }
            if (frame.Head.CmdId == 0x0B0003 && frame.Body.Length >= 6)
            {
                int type = frame.Body[0], idx = frame.Body[1], to = frame.Body[5];
                if (_stateExport is { } export && InBattle && !ReplayActive && !CurrentBattleByRoutine && type is >= 1 and <= 4)
                {
                    export.Action.Sent(_model.Round);
                    _dirty = true;
                }
                if (type == 1 && InBattle && !ReplayActive && !RoutineBattleLease && !CurrentBattleByRoutine)
                    _connectionMonitor.SkillSent(Environment.TickCount64);
                else
                    _connectionMonitor.ClearWait();
                if (InBattle) MyActedAt = Environment.TickCount64;   // 对方卡秒检测：从我方出招起算
                Log?.Invoke($"action-sent type={type} idx={idx} to={to} " +
                            $"len={frame.Body.Length} hex={Convert.ToHexString(frame.Body)}");
                if (type == 2)
                {
                    _pendingSwapFrom = idx;
                    _pendingSwapTo = to;
                }
            }
        });
        // 切场景请求：单独一条订阅（不动上面那条已经背了录制/扣 PP/诊断的 lambda）。
        _tap.FrameSent += frame =>
        {
            if (frame.Head.CmdId is 0x0B0001 or 0x0B0519 or 0x0B0652)
                _support.Outgoing(frame.Head.CmdId, InBattle);
            if (frame.Head.CmdId != LiveProto.CmdChangeScene || frame.Body.Length < 4) return;
            ushort from = (ushort)((frame.Body[0] << 8) | frame.Body[1]);
            ushort to = (ushort)((frame.Body[2] << 8) | frame.Body[3]);
            if (to == 0) return;
            try { SceneRequested?.Invoke(from, to); } catch { }
        };
        _tap.FrameFrom += (socket, frame) =>
        {
            // 0x030001 登录房间 / 0x030003 角色列表 也带场景：登录后直接进图时没有切场景包，
            // 只认 0x030004/0x030005 会拿不到 socket，点「剧院免时」就只能干等（1.0.122 真机日志里的 jump deferred）。
            if (frame.Head.CmdId == LiveProto.CmdChangeScene || frame.Head.CmdId == 0x030005
                || frame.Head.CmdId == LiveProto.CmdLoginRoom || frame.Head.CmdId == LiveProto.CmdRoleList)
                _tap.RememberSceneSocket(socket);
            if (frame.Head.CmdId == MatchContinuation.ElementTeam && !_tap.ReplayActive &&
                MatchContinuation.TryElementLadderLock(frame.Body, out bool locked))
            {
                lock (_stateLock)
                    if (_tap.IsCurrentRoom(socket) && !_tap.ReplayActive)
                        ElementLock.Observe(frame.Head.Uin, MyUin, locked);
            }
            if (frame.Head.CmdId is 0x0B0001 or 0x0B0004 or 0x0B0007 or 0x0B0008)
                _tap.RememberBattleSocket(socket);   // 战斗动作要发回这条连接
            // FrameFrom runs after the live opening has been decoded and assigned a match.
            if (frame.Head.CmdId == CmdStart && InBattle && !CurrentBattleByRoutine && !_tap.ReplayActive)
                _tap.BeginConnectionTrace(socket, _support.ActiveMatch,
                    Protection.SwapEnabled, Program.Config.InterceptRoundZero);
        };
        _tap.Filter = Filter;
        _tap.Notice = s => Notice?.Invoke(s);
        // 排障开关：TIANJI_TAP_OFF=1 时完全不钩 socket（纯启动器），用来判断某个游戏功能
        // 是不是被我们的收发包层影响了。日常不要开，开了就没有状态栏/宠物/战斗信息。
        if (Environment.GetEnvironmentVariable("TIANJI_TAP_OFF") == "1")
        {
            _tapHooked = false;
            Log?.Invoke("socket-tap disabled by TIANJI_TAP_OFF=1");
            return false;
        }
        _tapHooked = _tap.TryHook();
        Log?.Invoke("socket-tap hooked=" + _tapHooked + " module=" + _tap.ModuleName + " err=" + _tap.LastError);
        return _tapHooked;
    }

    /// <summary>Flash 控件创建之后再试一次钩子（OCX 是懒加载的）。</summary>
    public bool AttachFlash()
    {
        if (Environment.GetEnvironmentVariable("TIANJI_TAP_OFF") == "1") return false;
        if (_tapHooked) return true;
        _tapHooked = _tap.TryHook();
        Log?.Invoke("socket-tap retry hooked=" + _tapHooked + " module=" + _tap.ModuleName + " err=" + _tap.LastError);
        if (_tapHooked) return true;
        LastError = _tap.LastError;
        return false;
    }

    /// <summary>离线验证/回放用：直接喂一条帧体（和在线路径同锁同快照）。</summary>
    public void FeedRaw(uint cmd, byte[] body)
    {
        RunState(() => { try { FeedCore(cmd, body); } catch { } });
    }
    internal int FeedLocalReplay(uint cmd,byte[] body,CancellationToken cancellation)
    {
        int generation=-1;
        RunState(()=>
        {
            if(cancellation.IsCancellationRequested)return;
            FeedCore(cmd,body);generation=Broadcast.Generation;
        });
        return generation;
    }


    private uint _uinCandidate;
    private int _uinSeen;

    /// <summary>游戏账号（帧头 uin）与授权 QQ 不一致：(游戏 UIN, 授权 QQ)。</summary>
    public event Action<uint, string>? QqMismatch;

    /// <summary>帧头 uin 连出 5 次才认作游戏账号，避免把杂项当账号误判。</summary>
    private void TrackUin(uint uin)
    {
        if (uin < 10000) return; // uin is uint; all values already fit the wire field.
        if (uin == _uinCandidate) _uinSeen++;
        else { _uinCandidate = uin; _uinSeen = 1; return; }
        if (_uinSeen != 5) return;

        if (!Program.Config.EnforceQqMatch) return;
        var licensed = Tianji.Core.Server.TianjiIdentity.Qq;
        if (string.IsNullOrWhiteSpace(licensed)) return;
        if (!uint.TryParse(licensed, out var qq) || qq == uin) return;
        QqMismatch?.Invoke(uin, licensed);
    }

    /// <summary>每一帧入站原样转发（阵容管理等"发一帧等回包"的流程用；在 socket 线程触发，别在里面做重活）。</summary>
    public event Action<Adf.Frame>? FrameIn;

    /// <summary>回放助手「录制范围」；null维持仅玩家，野怪须UI显式开启。见RecordPolicy。</summary>
    public Func<byte, uint, bool>? RecordFilter { get; set; }

    /// <summary>最近一次收到场景类帧（0x030003/4/5/D/85）的时刻：战斗结束回到场景后才会更新。</summary>
    public long LastSceneFrameAt { get; private set; }

    /// <summary>0x0B0002 拒绝正文里有没有 GBK「加载」（BCD3 D4D8）。</summary>
    private static bool ContainsLoadKeyword(byte[] body)
    {
        for (int i = 4; i + 3 < body.Length; i++)
            if (body[i] == 0xBC && body[i + 1] == 0xD3 && body[i + 2] == 0xD4 && body[i + 3] == 0xD8)
                return true;
        return false;
    }

    private void OnFrame(Adf.Frame f)
    {
        TrackUin(f.Head.Uin);
        if (f.Head.CmdId is 0x030003 or 0x030004 or 0x030005 or 0x03000D or 0x030085)
            LastSceneFrameAt = Environment.TickCount64;
        try { FrameIn?.Invoke(f); } catch { }
        uint updatedRankUin = 0;
        if (_tapHooked && !_tap.ReplayActive)
        {
            try { updatedRankUin = QueryData.ObserveReceived(f); } catch { }
        }
        // 天梯榜诊断：每一帧 0x0B0515 都留一行——谁的回包、多少行、自己在不在榜内。
        if (f.Head.CmdId == QueryAssistantWire.CmdLadder)
        {
            try
            {
                var rows = QueryAssistantWire.DecodeLadder(f.Body);
                int selfAt = -1;
                for (int i = 0; i < rows.Length; i++)
                    if (rows[i].Uin == f.Head.Uin) { selfAt = i; break; }
                Log?.Invoke(selfAt >= 0
                    ? $"board-recv ser=0x{f.Head.Serial:X8} rows={rows.Length} " +
                      $"self=#{rows[selfAt].Rank} lvl={rows[selfAt].RankLevel?.ToString() ?? "-"}"
                    : $"board-recv ser=0x{f.Head.Serial:X8} rows={rows.Length} self=不在榜内");
            }
            catch { }
        }
        // 卡加载作废（0x0B0002 回 code<0 且正文含"加载"）→ 把本局对手写进黑名单，下次直接拒挑战。
        if (f.Head.CmdId == 0x0B0002 && f.Body.Length >= 8 && f.Body[0] == 0xFF && ContainsLoadKeyword(f.Body))
        {
            var rival = _model.RivalUin;
            if (_abandonBattle)
            {
                // 本局是我方主动放弃（黑名单避让），这条超时回执不能算到对手头上，
                // 否则会把自己的超时写成"对手卡加载"并污染共享黑名单。
                Log?.Invoke($"卡加载回执：本局我方已放弃避让，不记对手 {rival} 到黑名单");
            }
            else if (rival != 0)
            {
                Tianji.Core.Combat.BattleChallengeBlacklist.Add(rival, "卡加载");
                long resourceSentAt = _support.ResourceSentAt;
                long? sinceReadyMs = InBattle && resourceSentAt > 0 && resourceSentAt >= BattleStartedAt
                    ? Environment.TickCount64 - resourceSentAt : null;
                var replyHex = Convert.ToHexString(f.Body, 0, Math.Min(f.Body.Length, 24));
                string replyText = "未能读取回执文字";
                try { replyText = CombatCodec.DecodeResLoadedAck(f.Body).Code.Message; }
                catch (CombatDecodeException) { }
                var reportPath = Tianji.Core.Diag.StallReport.Record(rival,
                    _model.RivalName ?? "", sinceReadyMs, replyHex, replyText);
                // 上报天机共享黑名单（stall）——别人也会自动避开这个人。
                _ = Tianji.Core.Server.SharedBlacklist.ReportAsync(rival, "stall", CancellationToken.None);
                // 弱证据：对方从未就绪导致整局作废，既可能是卡加载，也可能是车队判我路人。
                // 两条一起发，服务端按 uin 计数，人工复核后再决定要不要升成 fleet。
                int elapsedMs = _readySentAt == 0 ? 0 : (int)Math.Min(600_000, Environment.TickCount64 - _readySentAt);
                int readyMs = _readySentAt > 0 && BattleStartedAt > 0
                    ? (int)Math.Min(600_000, Math.Max(0, _readySentAt - BattleStartedAt)) : 0;
                _ = Tianji.Core.Server.SharedBlacklist.ReportAbandonAsync(rival, MyUin,
                    readyMs, elapsedMs, 0, CancellationToken.None);
                Log?.Invoke($"卡加载：对手 {rival} 已加入黑名单（下次直接拒挑战）" +
                            (reportPath is null ? "" : $"；举报证据：{reportPath}"));
            }
        }
        // 今日剩余次数留档：用来判断"天梯避让/放弃"到底扣不扣次数（0x0B0514 的 f9）。
        if (f.Head.CmdId == 0x0B0514)
        {
            try
            {
                if (QueryAssistantWire.DecodeLadderProfile(f.Body) is { } profile)
                    LadderCountLog($"leftPlayTimes={profile.LeftPlayTimes} 胜点={profile.WinPoint} 总场={profile.AllNums} 段位={profile.RankLevel}");
            }
            catch { }
        }
        if (f.Head.CmdId == 0x0B0002 && FastReady)
            FastReadyLog($"收到 0x0B0002 回包 len={f.Body.Length} hex={Convert.ToHexString(f.Body, 0, Math.Min(f.Body.Length, 12))}");
        if (f.Head.CmdId == 0x0B0002 && LoadProbe)
        {
            _resourceAcked = true;
            LoadProbeLog($"收到 0x0B0002 回包 len={f.Body.Length} hex={Convert.ToHexString(f.Body, 0, Math.Min(f.Body.Length, 24))}");
        }
        if (f.Head.CmdId == 0x0B0003 && LoadProbe && _loadProbeState == 1)
        {
            LoadProbeLog($"探针回包 0x0B0003 len={f.Body.Length} hex={Convert.ToHexString(f.Body, 0, Math.Min(f.Body.Length, 24))}");
        }
        // 开战帧由 FeedCore 判定本局来源后开录，并把它写为首帧。
        if (RecordFrames && !_tap.ReplayActive && f.Head.CmdId != CmdStart)
            Tianji.Core.Diag.BattleRecorder.Frame(f.Head.CmdId, f.Body, false, f.Head.Uin, f.Head.Serial);
        // 默认不逐帧写调试 JSONL：每个战斗帧都同步开文件是中期卡顿的主要来源之一。
        if (TapDebug)
        {
            try
            {
                File.AppendAllText(Path.Combine(Path.GetTempPath(), "mx_tap.jsonl"),
                    "{\"cmd\":\"0x" + f.Head.CmdId.ToString("X6") + "\",\"hex\":\"" + Convert.ToHexString(f.Body) + "\"}" + Environment.NewLine);
            }
            catch { }
        }
        // 解码 + 落状态 + 捕获快照都在锁里：UI 只会读到"某一帧处理完"的完整状态。
        RunState(() =>
        {
            if (updatedRankUin != 0 && _model.State.CombatType is (17 or 21) &&
                (updatedRankUin == _model.MyUin || updatedRankUin == _model.RivalUin))
            {
                _dirty = true;
                _urgent = true;
            }
            try
            {
                bool live = !_tap.ReplayActive;
                if (live && f.Head.CmdId == LadderCancelCommand) ObserveNativeLadderCancel(f);
                FeedCore(f.Head.CmdId, f.Body, recordSupport: live, teamAccount: live ? f.Head.Uin : 0,
                    frameSerial: f.Head.Serial);
            }
            catch (Exception ex)
            {
                if (!_tap.ReplayActive) _support.DecodeFailed(f.Head.CmdId, ex);
                LastError = ex.Message;
                Log?.Invoke("frame 0x" + f.Head.CmdId.ToString("X6") + " decode failed: " + ex.Message);
            }
        });
    }

    /// <summary>
    /// 当前场景里最近出现过的共享黑名单玩家（默认 5 分钟内）。
    /// 用场景玩家列表（0x030003/0x03000D）算"随时查"：进图就能看到谁在，不必等到匹配。
    /// </summary>
    public IReadOnlyList<(uint Uin, string Kind, int Reports)> BlacklistedInScene(int withinSeconds = 300) => [];

    /// <summary>0x030003 / 0x03000D / 0x030015 只要出现就缓存；命中当前对战双方时刷新界面。</summary>
    private void Remember(PlayerProfile p, bool collect)
    {
        if (p.Uin == 0 || p.Uin != MyUin) return;
        _ownProfile = p;
        MyNickname = p.Nickname;
        if (collect && _tapHooked) TianjiIdentity.ObserveGameNickname(p.Uin, p.Nickname);
        _dirty = true;
    }

    private void ResetNativeLadderWait()
    {
        _nativeLadderQueued = false;
        _nativeLadderOpening = 0;
        _nativeLadderCancel = null;
    }

    private void ObserveNativeLadderCancel(Adf.Frame reply)
    {
        if (InBattle || _waitingForCombatStart || !_nativeLadderQueued ||
            _nativeLadderCancel is not { } request || request.Uin != MyUin ||
            reply.Head.Uin != request.Uin || reply.Head.Serial != request.Serial ||
            !MatchContinuation.IsLadderCancelSuccess(reply.Body)) return;

        if (!_routineOrigin.ConfirmCancellation(_nativeLadderOpening)) return;
        _routinePresentation.Refused(_routinePresentation.PendingToken, request.Uin);
        MatchRequestAt = 0;
        ResetNativeLadderWait();
        _dirty = _urgent = true;
        Log?.Invoke("match-wait cleared: ladder cancel confirmed");
    }

    private void FeedCore(uint cmdId, byte[] body, bool recordSupport = false, uint teamAccount = 0, uint frameSerial = 0)
    {
        _displayRules?.Record(cmdId, body, false, Environment.TickCount64);
        LastFrameAt = Environment.TickCount64;
        // 收到结算就结束等待，即使这一帧后续无法解码，也不能继续提示网络等待。
        // 开战拒绝（0x0B0001 code!=0）不结束出招等待；只有成功开战才清。
        if (recordSupport && (cmdId is CmdFightResult or CombatCodec.TResCs or CombatCodec.TReqAllMvend
            || (cmdId == CombatCodec.TReqFight && body.Length >= 4 &&
                System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(body) != 0)))
            _connectionMonitor.ClearWait();
        switch (cmdId)
        {
            case PlayerMarkCodec.TRoleList:
            {
                ushort scene = LiveProto.SceneOf(body);
                if (scene != 0)
                {
                    SetScene(scene, recordSupport, sourceCommand: cmdId);
                    SceneReady = true;
                    foreach (var p in PlayerMarkCodec.DecodeRoleList(body)) Remember(p, recordSupport);
                }
                break;
            }
            case PlayerMarkCodec.TRoleEnter:
            {
                var p = PlayerMarkCodec.DecodeRoleData(body);
                if (p is not null) Remember(p, recordSupport);
                break;
            }
            case PlayerMarkCodec.TUserDetail:
            {
                var p = PlayerMarkCodec.DecodeUserDetail(body);
                if (p is not null) Remember(p, recordSupport);
                break;
            }
            case 0x0B000A:
                Log?.Invoke($"bag-data len={body.Length} hex={Convert.ToHexString(body)}");
                break;
            case 0x0B0002:
                if (InBattle)
                {
                    int code = CombatCodec.DecodeResLoadedAck(body).Code.Code;
                    long now = Environment.TickCount64;
                    if (recordSupport)
                    {
                        _tap.LiveTrace?.LoadDecoded(code, now);
                        _support.Opening(BattleOpeningStep.ResourceAck, now, code);
                    }
                    if (code == 0)
                    {
                        // 首次选招在资源就绪后开放，首轮之前不一定有动画结束通知。
                        if (_model.Round == 0) _stateExport?.Action.Ready(0);
                        _urgent |= CombatRound.Ready(_model, _rules, Broadcast, Catalog, now);
                        _dirty = true;
                    }
                }
                ReadyAcks++;
                LastBattleAt = Environment.TickCount64;
                break;
            case 0x0B0003:
                // 原生 042980 对任何有效 ReturnCode 回执记时（包括拒绝），不是按鼠标/发包计时。
                if (InBattle)
                {
                    try
                    {
                        CombatCodec.DecodeResLoadedAck(body); // 仅验证共用 ReturnCode，不改既有 PP 解码
                        _rules.Delay.ActionAck(Environment.TickCount64);
                        _dirty = true;
                    }
                    catch (CombatDecodeException) { }
                }
                if (CardProbeEnabled && body.Length >= 8)
                {
                    // 真机 5 次换宠：body=[i32 code][00][00][type][index][tail0][tail1]
                    // type 在 body[6]，index 在 body[7]；index 和 MyActiveIndex 都是 1-based。
                    int type = body[6], idx = body[7];
                    int tail0 = body.Length > 8 ? body[8] : 0;
                    int tail1 = body.Length > 9 ? body[9] : 0;
                    int active = _model.MyActiveIndex;
                    // 0x0B0003 的 idx 是「换之前」的出战位，不是换宠目标；拿它判换宠被吞会误报。
                    // 真正是否换上以 0x0B0004 / 0x0B0007 的状态为准，这里只留探针日志。
                    Log?.Invoke($"card-probe len={body.Length} hex={Convert.ToHexString(body)} " +
                                $"type={type} idx={idx} active={active} tail={tail0:X2}{tail1:X2}" +
                                (type == 2 && _pendingSwapTo != 0 ? $"  swap-ack(old) req={_pendingSwapFrom}->{_pendingSwapTo}" : ""));
                }
                if (body.Length >= 4)
                {
                    int code = (body[0] << 24) | (body[1] << 16) | (body[2] << 8) | body[3];
                    LastActionCode = code;
                    if (_stateExport is { } export && InBattle && !ReplayActive && !CurrentBattleByRoutine)
                    {
                        export.Action.Reply(_model.Round, code == 0);
                        _dirty = true;
                    }
                    if (code == 0)
                    {
                        ActionAcks++;
                        // ack 里带 ppLeft：用解码器读（ReturnCode 是 I32 + 变长字符串，后面才是
                        // reqType/spiritIndex/skillIndex/ppLeft）。以前直接取 body[4..7]，读到的是
                        // 回包里的填充字节，reqType 恒 0 → NoteActionAck 直接 return，PP 从来没更新过。
                        try
                        {
                            var ack = CombatCodec.DecodeFightAck(body);
                            // ack 带的是"扣完之后剩多少 PP"，比 0x0B0004 早一个动画的时间到。
                            // 以前只改模型不通知界面，数字要等到结算帧/下一次操作才刷新（玩家看到"第二招前才结算"）。
                            bool applied = _model.NoteActionAck(ack.ReqType, ack.SpiritIndex, ack.SkillIndex, ack.PpLeft);
                            if (applied && InBattle && !_tap.ReplayActive)
                            {
                                _rules.SpiritLure.NoteConfirmedUse(ack.SpiritIndex, ack.SkillIndex, ack.PpLeft);
                                _rules.Morpheus.NoteConfirmedUse(ack.SpiritIndex, ack.SkillIndex, ack.PpLeft);
                            }
                            if (applied)
                            {
                                _dirty = true;   // ack 带绝对 PP：立刻发快照，别等下一帧
                                _urgent = true;
                            }
                            if (recordSupport && InBattle)
                            {
                                _support.ActionAck(_model, code, ack, applied);
                                TraceEmergency("ack", _emergencyLastSentRequest, code: code, ack: ack);
                            }
                        }
                        catch
                        {
                            if (recordSupport && InBattle) TraceEmergency("ack", _emergencyLastSentRequest, "decode_incomplete", code: code);
                        }
                    }
                    else if (recordSupport && InBattle)
                    {
                        _support.ActionAck(_model, code, null, false);
                        // 回执无可靠请求配对；只记录拒绝，不释放任何技能名额。
                        TraceEmergency("ack", _emergencyLastSentRequest, "unpaired_rejection", code: code);
                    }
                }
                else ActionAcks++;
                LastBattleAt = Environment.TickCount64;
                break;
            case CombatCodec.TReqAllMvend:
                if (InBattle && body.Length >= 4)
                {
                    EnsureEmergencyContext();
                    _emergencyReadySeen = true;
                    _emergencyReadyRound = _model.Round;
                    _stateExport?.Action.Ready(_model.Round);
                    if (recordSupport) TraceEmergency("ready", _emergencyCurrentRequest);
                    long now = Environment.TickCount64;
                    if (recordSupport)
                    {
                        _support.Opening(BattleOpeningStep.FirstReady, now);
                        _support.PlaybackReady(now);
                    }
                    _urgent |= CombatRound.Ready(_model, _rules, Broadcast, Catalog, now);
                    if (recordSupport) _tap.LiveTrace?.Ready(Environment.TickCount64);
                    _dirty = true;
                }
                LastBattleAt = Environment.TickCount64;
                break;
            case 0x0B000F:
                if (body.Length >= 4 && body[0] == 0 && body[1] == 0 && body[2] == 0 && body[3] == 0)
                {
                    // 同一回包也用于努力果等培养道具；无法从成功回执证明旧面板未变。
                    InvalidateObservedTeamPanels(teamAccount);
                    HealOkAt = Environment.TickCount64;
                    // 真实恢复继续更新模型。两处战斗卡片单独保留终局读数。
                    if (_pendingHeal.Species != 0 || _pendingHeal.Index != 0)
                    {
                        if (_model.NotePetHealed(_pendingHeal.Species, _pendingHeal.Index))
                        {
                            _dirty = true;
                            _urgent = true;
                        }
                        _pendingHeal = default;
                    }
                }
                break;
            case EquipWire.CmdWear:
            case EquipWire.CmdTakeOff:
                if (EquipWire.PlanChangeAccepted(body)) InvalidateObservedTeamPanels(teamAccount);
                break;
            case EffortAllocation.Command:
                if (EffortAllocation.ReadCode(body) is { Code: 0 }) InvalidateObservedTeamPanels(teamAccount);
                break;
            case CombatCodec.TSpiritUpgrade:
                // 升级推送不含这里所需的整队五维面板，等待下一份完整背包确认。
                InvalidateObservedTeamPanels(teamAccount);
                break;
            case 0x0B0062:
            {
                // 天赋刷新推送：末尾 6 字节 = 物攻/物防/魔攻/魔防/速度/精力
                if (body.Length >= 6)
                {
                    var t6 = new ushort[6];
                    int off = body.Length - 6;
                    for (int i = 0; i < 6; i++) t6[i] = body[off + i];
                    if (body.Length == 37 && t6.All(t => t <= 31))
                    {
                        // 先应用已确认的改造结果，切换宠物时无需等待接下来的整队刷新。
                        lock (_teamLock)
                        {
                            int index = TeamPets.FindIndex(p => p.Slot == body[0]);
                            if (teamAccount != 0 && _teamSnapshotAccount == teamAccount && index >= 0)
                            {
                                var pet = TeamPets[index];
                                bool confirmed = pet.Talents.SequenceEqual(
                                    body.Skip(off - 6).Take(6).Select(value => (ushort)value));
                                if (confirmed || HasObservedPanel(pet))
                                {
                                    TeamPets[index] = WithoutObservedPanel(confirmed ? pet with { Talents = t6 } : pet);
                                    Interlocked.Increment(ref _teamObservationRevision);
                                }
                            }
                        }
                    }
                    LastTalent = t6;
                    LastTalentAt = Environment.TickCount64;
                    TalentRefreshed?.Invoke(t6);
                    Log?.Invoke("talent push " + string.Join(",", t6));
                    _dirty = true;   // 状态变了：这一帧结束时捕获快照（不是立刻重画）
                }
                break;
            }
            case 0x0B0018:


                if (body.Length >= 4 && body[0] == 0 && body[1] == 0 && body[2] == 0 && body[3] == 0)
                {
                    RecoverOkAt = Environment.TickCount64;
                    if (_model.NoteAllHealed() > 0)
                    {
                        _dirty = true;
                        _urgent = true;
                    }
                }
                break;
            case CombatCodec.TSwapSpirits when !InBattle:
            case 0x0B061A:
                ParseTeam(body, teamAccount);
                break;
            case 0x0B0014 when body.Length > 9:   // 入库回包：布局同 0xB061A（剩余背包），一起更新背包快照
                ParseTeam(body, teamAccount);
                break;
            case LiveProto.CmdLoginRoom:
                if (recordSupport)
                {
                    ElementLock.Clear();
                    Protection.Start(0, false);
                }
                Room = LiveProto.LoginRoomRoom(body);
                if (Room > 0) Interlocked.Increment(ref _roomJoinRevision);
                break;
            case LiveProto.CmdChangeScene:
            {
                ushort scene = LiveProto.SceneOf(body);
                if (scene != 0)
                {
                    SetScene(scene, recordSupport, LiveProto.SceneVersionOf(body), cmdId);
                    SceneReady = true;
                }
                break;
            }
            case 0x030005:
                if (body.Length >= 2)
                {
                    var sc = (ushort)(body[0] << 8 | body[1]);
                    if (sc != 0) { SetScene(sc, recordSupport, sourceCommand: cmdId); SceneReady = true; }
                }
                break;
            case CmdStart:
            {
                bool alreadyInBattle = InBattle;
                long presentationToken = _routinePresentation.PendingToken;
                var start = CombatCodec.DecodeStartResponse(body);
                // 空成功应答没有本局数据，不能覆盖已收到的开战阵容和回合状态。
                if (start.IsEmptySuccess)
                {
                    if (recordSupport) BattleSupportEvents.EmptyStartAck(InBattle, body.Length);
                    return;
                }
                // 回包码要留档：0x3D = 服务端认为你还在上一场对局里（本地却已经不在战斗）。
                LastStartCode = start.Code.Code;
                LastStartMessage = start.Code.Message;
                LastStartReplyAt = Environment.TickCount64;
                MatchRequestAt = 0;   // 成功/拒绝均已回执，旧请求不再触发卡匹配。
                _waitingForCombatStart = false;
                ResetNativeLadderWait();
                if (start.Code.Code != 0)
                {
                    _routineOrigin.Release();
                    if (recordSupport && !_tap.ReplayActive) _routinePresentation.Refused(presentationToken, teamAccount);
                    if (recordSupport) BattleSupportEvents.Refused(start.Code.Code, start.Code.Message, InBattle);
                    if (recordSupport) _tap.LiveTrace?.StartRefused(start.Code.Code, start.Code.Message, Environment.TickCount64);
                    Log?.Invoke($"start refused code=0x{start.Code.Code:X} msg={start.Code.Message}");
                    _dirty = true;   // 状态变了：这一帧结束时捕获快照（不是立刻重画）
                    return;
                }
                _connectionMonitor.ClearWait();
                CombatRound.Start(_model, _rules, Broadcast, start, Catalog);
                _stateExport?.Action.Reset();
                // 只使用当前账号已有的背包观察，不增加战斗查询或其他出站数据。
                if (ObservedTeamDetails(_model.MyUin) is { } ownEvidence)
                    _rules.Computation.SetOwnEvidence(ownEvidence.Account, ownEvidence.Pets,
                        ownEvidence.ObservedAt.ToUnixTimeMilliseconds(), DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
                LastBattleWild = RecoveryPolicy.IsWildBattle(start.CombatType, start.RivalInfo.Id);
                LastCombatType = start.CombatType;
                LastRivalId = start.RivalInfo.Id;
                // 2026-11-10 用户明确授权：天梯/玩家对战允许例程接管（默认关，TIANJI_MOTORCADE_PVP=1 打开）。
                // 打开后"本局是不是例程开的"只认发令权 + 开战帧先后，不再按 IsPlayer 一票否决。
                CurrentBattleByRoutine = _routineOrigin.Consume(RoutineBattleLease,start.CombatType,start.RivalInfo.Id,start.MyInfo.Id)
                    && (RoutinePvpAllowed && start.CombatType==17 ||
                        !Tianji.Core.Behavior.RecordPolicy.IsPlayer(start.CombatType, start.RivalInfo.Id));
                if (RoutineBattleLease && !CurrentBattleByRoutine)
                    Log?.Invoke($"routine lease: battle type={start.CombatType} rival={start.RivalInfo.Id} is NOT the routine's → routine frames blocked");
                LastBattleByRoutine = CurrentBattleByRoutine;
                Protection.Start(start.CombatType, _tapHooked && recordSupport && !_tap.ReplayActive &&
                    !CurrentBattleByRoutine && Tianji.Core.Behavior.RecordPolicy.IsPlayer(start.CombatType, start.RivalInfo.Id));
                if (_tapHooked && recordSupport)
                {
                    // 即使本局不录，也必须关闭漏掉终局的旧文件，避免把本局帧和上传资格串到上一局。
                    BattleRecorder.BeginLiveBattle(start.MyInfo.Id, teamAccount, frameSerial, body, alreadyInBattle,
                        record: RecordFrames && RecordPolicy.ShouldRecordLiveBattle(
                            start.CombatType, start.RivalInfo.Id, CurrentBattleByRoutine, RecordFilter),
                        allowUpload: RecordPolicy.IsPlayer(start.CombatType, start.RivalInfo.Id),
                routine: CurrentBattleByRoutine);
        }
        // 只读快照：绑定本局开头录制文件，供开局快照与回放对齐；不打开/不改录制，不发包。
        if (_stateExport is { } stateExport)
        {
            string? replayFile = null;
            if (_tapHooked && recordSupport && BattleRecorder.CurrentPath is { Length: > 0 } recorded)
            {
                try { replayFile = Path.GetRelativePath(BattleRecorder.RootDir, recorded); }
                catch { replayFile = null; }
            }
                bool trainingReady = _model.State.MySpirits.Count > 0 &&
                    _model.State.MySpirits.All(p => p.OwnTraining?.Nature != null && p.OwnTraining?.Effort != null);
                stateExport.BeginBattle(replayFile, holdStart: !trainingReady);
                if (!trainingReady) StartTeamSnapshotRetry(_model.MyUin);
            }
        if (CurrentBattleByRoutine) _rules.Delay.Stop();
                if (_tapHooked && recordSupport && !CurrentBattleByRoutine)
                    QueryData.StartBattle(start, MyUin, _rules.Delay.Snapshot.Active);
                else
                    QueryData.ClearBattle();
                InBattle = true;
                ResetEmergencyContext(newBattle: true);
                BattleStartedAt = Environment.TickCount64;
                // 同步收包先于SocketTap.ApplyInbound：在原开局交给Flash之前解除旧隔离。
                if (recordSupport && _routinePresentation.Confirm(presentationToken,
                    new(BattleStartedAt, Broadcast.Generation, start.MyInfo.Id), teamAccount,
                    alreadyInBattle, CurrentBattleByRoutine, _tap.ReplayActive, start.CombatType))
                    ReleaseRoutinePresentation("native_battle_confirmed");
                MyActedAt = 0;
                RoundResolvedAt = 0;
                MatchRequestAt = 0;   // 已开战，不再是“卡匹配”
                BattleEndedAt = 0;
                _liveRankedOpponent = _tapHooked && recordSupport && start.CombatType is (17 or 21) &&
                    start.RivalInfo.Type is (3 or 9 or 17 or 21) && start.RivalInfo.Id != 0 &&
                    start.RivalInfo.Id != start.MyInfo.Id;
                LastBattleAt = Environment.TickCount64;
                if (recordSupport)
                {
                    _support.Start(_model, start, false, false, Tianji.Program.Config.AutoContinueMatch,
                        _tap.AnimBlock, _tap.ReplayActive);
                }
                if(FastReady&&!_tap.ReplayActive)ScheduleFastReady();
                DumpStart(start);
                _dirty = true;
                _urgent = true;       // 开战：当拍出卡片
                break;
            }
            case 0x0B0007 when InBattle:   // TResCs：换宠（带上场精灵的 HP/PP）
            {
                var cs = Tianji.Core.Combat.CombatCodec.DecodeReplaceSpirit(body);
                CombatRound.Switch(_model, _rules, Broadcast, cs, Catalog);
                if (recordSupport && DirectBattleProtection.ChangedSlot(cs.OldIndex, cs.NewIndex) &&
                    (cs.Id == _model.MyUin || cs.Id == _model.RivalUin))
                    Protection.Switched(LastFrameAt);
                if (_model.IsMine(cs.Id) && cs.OldIndex != cs.NewIndex && _model.State.Bar.CanAttack)
                {
                    _stateExport?.Action.Reset();
                    _stateExport?.Action.Ready(_model.Round);
                }
                EnsureEmergencyContext();
                if (_model.IsMine(cs.Id))
                {
                    if (_emergencyFollowupIndex != 0 && _emergencyFollowupIndex != cs.NewIndex)
                    {
                        ++_emergencyRequestToken;
                        ClearEmergencyFollowup();
                    }
                    _emergencyConfirmedSwapIndex = cs.NewIndex;
                }
                LastBattleAt = Environment.TickCount64;
                RoundResolvedAt = LastBattleAt;
                if (recordSupport)
                {
                    _support.Swap(_model, cs);
                    TraceEmergency("replacement", _emergencyCurrentRequest, _model.IsMine(cs.Id) ? "mine" : "other", observedIndex: cs.NewIndex);
                }
                Log?.Invoke("replace id=" + cs.Id + " old=" + cs.OldIndex + " new=" + cs.NewIndex +
                            " myActive=" + _model.MyActiveIndex + " rivalActive=" + _model.RivalActiveIndex);
                _dirty = true;
                _urgent = true;       // 换宠：当拍出卡片
                break;
            }
            case CmdFightResult:
            {
                long? decodeStartedAt = recordSupport && InBattle && _model.Round <= 1 && _support.Active
                    ? Environment.TickCount64 : null;
                var res = CombatCodec.DecodeFightResult(body);
                long? firstRoundDecodedAt = res.Round == 1 && decodeStartedAt.HasValue ? Environment.TickCount64 : null;
                if (!InBattle)
                {
                    // 本地已经不在战斗（切图 / 强制清过），服务端还在补发结算：
                    // 只记「服务端确认这场结束」，不要把数据灌进已经清空的模型。
                    LastBattleAt = Environment.TickCount64;
                    if (res.CombatResInfo is { Finished: not 0 })
                    {
                        ServerBattleClosedAt = Environment.TickCount64;
                        Log?.Invoke($"fight-result finished={res.CombatResInfo.Finished} 本地不在战斗 → 服务端已结算");
                        _dirty = true;
                        _urgent = true;
                    }
                    break;
                }
                // 旧回合或完全重复的补包不重复触发播报、计数或快照。
                if (res.Round < _model.Round || _rules.HasSettledFrame(res.Round, body)) break;
                long settledAt = Environment.TickCount64;
                bool delayMeasured = _rules.Delay.Snapshot.Active;
                var beforeMine = _model.MyActiveIndex;
                var beforeRival = _model.RivalActiveIndex;
                if (!CombatRound.Receive(_model, _rules, Broadcast, res, Catalog, Log)) break;
                long? firstRoundProcessedAt = firstRoundDecodedAt.HasValue ? Environment.TickCount64 : null;
                string? afterBattleGate = null;
                if (recordSupport && !_tap.ReplayActive)
                {
                    if (res.CombatResInfo is { Finished: not 0 } end)
                    {
                        Protection.Finish(settledAt, body.Length + Adf.HeadLen,
                            res.Round == 0 && end.Finished == 1, Program.Config.InterceptRoundZero);
                        // 在战后回调前取值，只记录本地联动限制。
                        afterBattleGate = Protection.AfterBattleGate(settledAt);
                    }
                    else if (DirectBattleProtection.ChangedSlot(beforeMine, _model.MyActiveIndex)
                        || DirectBattleProtection.ChangedSlot(beforeRival, _model.RivalActiveIndex))
                        Protection.Switched(settledAt);
                }
                EnsureEmergencyContext();
                _rules.RememberSettledFrame(res.Round, body);
                _displayRules?.MarkSettled();
                if (_tapHooked && recordSupport)
                    QueryData.Settle(res, delayMeasured, _rules.Delay.Count);
                LastBattleAt = settledAt;
                RoundResolvedAt = LastBattleAt;
                if (res.CombatResInfo is { Finished: not 0 })
                {
                    if (_tapHooked && recordSupport && !CurrentBattleByRoutine && _rules.Delay.Count > 10 &&
                        _model.MyUin != 0 && _model.MyUin != _model.RivalUin &&
                        Tianji.Core.Behavior.RecordPolicy.IsPlayer(CurrentCombatType, _model.RivalUin))
                    {
                        _delayReports.Insert(0, (_model.MyUin, new(_model.RivalUin, _model.RivalName ?? "",
                            _rules.Delay.Count, DateTime.Now)));
                        if (_delayReports.Count > 20) _delayReports.RemoveAt(20);
                    }
                    if (RoutineAutoEscape.MayEscape(CurrentBattleByRoutine, CurrentCombatType))
                        SettledRoutineBattle = BattleStartedAt;
                    InBattle = false;
                    BattleEndedAt = Environment.TickCount64;   // 给「PVE恢复」用
                    try { BattleSettledForRecovery?.Invoke(this); }
                    catch (Exception ex) { Log?.Invoke("recover-hook: " + ex.Message); }
                    if (recordSupport && Tianji.Core.Diag.BattleRecorder.Recording)
                        _ = Tianji.Core.Diag.BattleRecorder.StopAndUploadAsync();
                }
                if (recordSupport) _support.Round(_model, res, settledAt,
                    firstRoundDecodedAt - decodeStartedAt, firstRoundProcessedAt - settledAt, afterBattleGate);
                if (recordSupport)
                {
                    if (InBattle) _tap.LiveTrace?.Settled(res.Round, settledAt);
                    else _tap.CaptureConnection("finished", close: true);
                }
                // 回合结算：HP/PP/强化全在这帧里，必须当拍画出去（玩家点完技能看到的就是这一下）
                _dirty = true;
                _urgent = true;
                break;
            }
        }
    }

    /// <summary>把开战帧里跟「装备/血脉」有关的原始字段写进 trace，方便对齐。</summary>
    private void DumpStart(StartResponse start)
    {
        try
        {
            Log?.Invoke($"start type={start.CombatType} canCombat=0x{start.CanCombat:X2} bar={CombatBar.From(start.CanCombat)}");
            var r = start.RivalInfo;
            if (r is null) return;
            Log?.Invoke("start rival=" + r.NickName + " uin=" + r.Id + " mode=" + r.ModeData + " cindex=" + r.CIndex);
            foreach (var sp in r.Spirits.Take(2))
                Log?.Invoke("  sp" + sp.Index + " id=" + sp.Id + " sex=" + sp.Sex + " close=" + sp.Closeness + " aff=" + sp.Affiliation +
                            " eq=[" + string.Join(";", sp.Equips.Select(e => e.ServerId + " " + e.BaseAttr + ":" + e.BaseValue + " " + e.SpecialAttr + ":" + e.SpecialValue)) + "]");
            Log?.Invoke("  equipSlots=[" + string.Join(",", r.EquipSlots.Select(e => e.Slot + ":" + e.ItemId)) + "]");
            Log?.Invoke("  talents=[" + string.Join(",", r.Talents.Select(t => t.Type + ":" + t.Level)) + "]");
            Log?.Invoke("  guardian=" + r.Guardian?.Energy);
            Log?.Invoke("  trainer me=" + TrainerLevelText(start.MyInfo.Id) + " rival=" + TrainerLevelText(r.Id));
        }
        catch { }
    }

    private string TrainerLevelText(uint uin)
    {
        var p = Mark(uin);
        return p is null ? "-" : p.TrainerLevel + "(" + TrainerRank.Text(p.TrainerLevel) + ")";
    }

    public void Dispose()
    {
        lock (_stateLock) _disposed = true;
        _stateExport?.Dispose();
        _tap.Dispose();
    }
}
