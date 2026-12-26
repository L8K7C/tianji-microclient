using Tianji.Core;
using Tianji.Core.Combat;
using Tianji.Core.Diag;
using Tianji.Core.Motorcade;

namespace Tianji.UI;

public sealed partial class GameForm
{
    private MotorcadeWindowFeed? _motorcadeFeed;
    private System.Windows.Forms.Timer? _motorcadeTimer;
    private MotorcadeForm? _motorcadeForm;
    private MotorcadeAuto? _motorcadeAuto;
    private FarmAuto? _farmAuto;
    private MagicLedger? _magicLedger;
    private IDisposable? _motorcadeLease;   // 自动化整场持有的例程发令权（铁律：动作帧必须在例程开的场里发）

    /// <summary>
    /// 车队/农场/账本整套只在 Pro 版启用（2026-11-10 用户要求：普通版先隐藏，留给 Pro）。
    /// 普通版连 1 秒状态轮询都不跑，避免白读本机窗口。
    /// </summary>
    private static readonly bool MotorcadeUiEnabled =
        Environment.GetEnvironmentVariable("TIANJI_MOTORCADE_UI") == "1";

    private void StartMotorcadeStatus()
    {
        if (!MotorcadeUiEnabled) return;
        if (SnapshotMode || _chromeOnly || Program.InstanceSlot == 0) return;
        _motorcadeFeed = new MotorcadeWindowFeed(Program.InstanceSlot);
        _motorcadeTimer = new System.Windows.Forms.Timer { Interval = 1000 };
        _motorcadeTimer.Tick += (_, _) =>
        {
            PublishMotorcadeStatus();
            _motorcadeAuto?.Tick(Environment.TickCount64);
            _farmAuto?.Tick(Environment.TickCount64);
        };
        PublishMotorcadeStatus();
        _motorcadeTimer.Start();
    }

    private void StopMotorcadeStatus()
    {
        _motorcadeTimer?.Dispose();
        _motorcadeFeed?.Dispose();
    }

    /// <summary>
    /// 启动自动匹配/抢跑（MotorcadeAuto）。由界面「开始」按钮调用。
    /// 与补丁文档的唯一差别：发帧走 <see cref="BattleWatcher.InjectRoutine"/>，不用 InjectRaw。
    /// InjectRaw 是"人工应急"通道，绕过 BattlePacketPolicy；交给自动化用就成了
    /// AGENTS.md §1 明令禁止的"战斗中发封包"。这里整套持一份 TakeRoutineBattleLease：
    /// 匹配帧不受限、开战帧要求本地不在战斗、动作帧要求这场确实是本局例程开的。
    /// </summary>
    internal void StartMotorcadeAuto(MotorcadeAuto.Options options)
    {
        if (_battle is null || _motorcadeAuto is not null || options is null) return;
        options.AllMembers ??= new HashSet<uint>();
        options.MoleMembers ??= new HashSet<uint>();

        // 三个输入都在 0x0B0514 个人战绩里，所以要先把天梯界面开过一次。
        if (options.KeyValue == 0)
        {
            if (_battle.QueryData.CurrentLadderProfile is not { } profile)
            {
                SetStatus("车队：先打开一次游戏里的天梯界面（要读你的战绩才能算匹配 key）");
                return;
            }
            options.KeyValue = LadderMatchKey.Compute(_battle.MyUin,
                profile.WinPoint, profile.AllNums, profile.LeftPlayTimes);
            SetStatus($"车队：key=0x{options.KeyValue:X8}（胜点 {profile.WinPoint} · 总场 {profile.AllNums} · 今日 {profile.LeftPlayTimes}）");
        }

        // 11-10 实机结论：天梯（combatType 17）的对手是玩家，BattleWatcher 的
        //     CurrentBattleByRoutine = … && !RecordPolicy.IsPlayer(type, rival)
        // 会把"玩家对战"一律判成"不是本局例程开的场"，动作帧全拒（tianji_battle.log: battle-inject blocked）。
        // 结果就是：匹配成功 → 开战 → 第一帧出招被拦 → 模块终止 → 这局没人出手 → 判负掉分。
        // 所以这里直接关闸，别再送分；要恢复必须显式放开那条 IsPlayer 判定（属于改铁律）。
        if (Environment.GetEnvironmentVariable("TIANJI_MOTORCADE_PVP") != "1")
        {
            SetStatus("车队：天梯是玩家对战，铁律不允许例程接管动作帧（会白掉分）；已拦截");
            MotorcadeTrace("start refused: pvp routine is blocked by BattleWatcher.CurrentBattleByRoutine");
            return;
        }

        var lease = _motorcadeLease ??= _battle.TakeRoutineBattleLease();
        MotorcadeTrace($"start key=0x{options.KeyValue:X8} deadline={options.Deadline:HH:mm:ss}");
        _motorcadeAuto = new MotorcadeAuto(options,
            (cmd, body, serial) =>
            {
                bool ok = _battle.InjectRoutine(cmd, body, serial);
                MotorcadeTrace($"tx 0x{cmd:X6} len={body.Length} serial=0x{serial:X8} -> {(ok ? "已发" : "被拦")}");
                return ok;
            },
            (_, text) =>
            {
                SetStatus("车队：" + text);
                MotorcadeTrace("log " + text);
            });
        if (_battle.Tap is { } tap) tap.Frame += OnMotorcadeFrame;
        _motorcadeAuto.Start(Environment.TickCount64);
        SetStatus("车队：" + _motorcadeAuto.PhaseText);
    }

    /// <summary>车队诊断日志：只记发帧/阶段，落 %TEMP%\mx_motorcade.log（不逐帧刷）。</summary>
    private static void MotorcadeTrace(string line)
    {
        try
        {
            File.AppendAllText(Path.Combine(Path.GetTempPath(), "mx_motorcade.log"),
                DateTime.Now.ToString("HH:mm:ss.fff ") + line + Environment.NewLine);
        }
        catch { }
    }

    private void OnMotorcadeFrame(Adf.Frame f)
    {
        if (_motorcadeAuto is not { } auto) return;
        var before = auto.Phase;
        auto.OnFrame(f.Head.CmdId, f.Body, Environment.TickCount64);
        if (auto.Phase != before)
            MotorcadeTrace($"phase {before} -> {auto.Phase} (cmd=0x{f.Head.CmdId:X6})");
        if (auto.Phase is MotorcadePhase.Settled or MotorcadePhase.Aborted)
        {
            SetStatus("车队：" + auto.PhaseText + (auto.LastError.Length > 0 ? "（" + auto.LastError + "）" : ""));
            StopMotorcadeAuto();
        }
    }

    /// <summary>
    /// 走 InjectRoutine：这两条命令在 BattlePacketPolicy 里属于"其它"，不占战斗发令权；
    /// 但只在非战斗时启动，避免和战斗帧抢同一个 socket。
    /// </summary>
    internal bool StartFarmAuto()
    {
        if (_battle is not { } battle || _farmAuto is { Running: true }) return false;
        if (battle.InBattle || battle.MatchRequestAt != 0) return false;
        _farmAuto = new FarmAuto(
            (cmd, body, serial) => battle.InjectRoutine(cmd, body, serial),
            (_, text) => SetStatus("农场：" + text));
        _farmAuto.Start(CurrentGameAccount(), Environment.TickCount64);
        SetStatus("农场：开始一轮（16 块）");
        return true;
    }

    internal void StopFarmAuto(string reason) => _farmAuto?.Stop(reason);

    /// <summary>魔法账本：用当前登录票据走一次官方 CGI 领奖，返回结果文案。</summary>
    internal async Task<string> ClaimMagicLedgerAsync(CancellationToken ct = default)
    {
        if (_ticket is not { } ticket || string.IsNullOrEmpty(ticket.AngelKey))
            return "请先在游戏里登录，再领奖。";
        _magicLedger ??= new MagicLedger(log: (_, text) => SetStatus("账本：" + text));
        var result = await _magicLedger.ClaimAsync(ticket.AngelUin, ticket.AngelKey, ticket.Skey, ct, ticket.Route)
            .ConfigureAwait(false);
        return result.Ok
            ? "领奖成功" + (result.Money > 0 ? "，获得 " + result.Money : "")
            : "领奖失败：" + (string.IsNullOrEmpty(result.Message) ? "无返回" : result.Message);
    }

    internal void StopMotorcadeAuto()
    {
        if (_battle is { } battle) battle.Tap.Frame -= OnMotorcadeFrame;
        _motorcadeAuto = null;
        _motorcadeLease?.Dispose();
        _motorcadeLease = null;
    }

    private void PublishMotorcadeStatus()
    {
        if (_motorcadeFeed is null) return;
        var battle = _battle;
        uint account = CurrentGameAccount();
        if (battle is not { SceneReady: true } || account == 0 || battle.MyUin != account)
        {
            _motorcadeFeed.Publish(new(Program.InstanceSlot, 0, "", "等待登录或进图", "阵容未观察到", "", ""));
            return;
        }

        string status = "等待";
        if (Replaying || battle.ReplayActive) status = "本地回放";
        else if (battle.InBattle) status = "战斗中";
        else if (battle.MatchRequestAt != 0) status = "匹配中";
        else if (battle.BattleEndedAt > 0 && _snap is { InBattle: false, State.Result.Finished: 1 or 2 or 3 })
            status = "已结束";

        var slots = battle.TeamSnapshot().Where(p => p.Species > 0 && p.Index is >= 0 and < 6)
            .Select(p => p.Index).ToHashSet();
        string lineup = battle.TeamSnapshotRevision == 0
            ? "阵容未观察到"
            : slots.Count == 6 ? "6/6 槽已观察到"
            : $"{slots.Count}/6 · 缺槽 {string.Join("、", Enumerable.Range(0, 6).Where(i => !slots.Contains(i)).Select(i => i + 1))}";

        var rank = battle.QueryData.LocalRank(account, account, Environment.TickCount64);
        int? level = rank?.RankLevel;
        if (level is not (>= 0 and <= 25))
            level = battle.QueryData.LocalLadder.FirstOrDefault(row => row.Uin == account).RankLevel;
        _motorcadeFeed.Publish(new(Program.InstanceSlot, account, battle.MyNickname, status, lineup,
            level is >= 0 and <= 25 ? TrainerRank.Text(level.Value) : "",
            rank?.MaxStar is { } peak && peak.IsValid() ? peak.Label() : ""));
    }

    private void OpenMotorcade()
    {
        if (_motorcadeForm is null || _motorcadeForm.IsDisposed)
        {
            _motorcadeForm = new MotorcadeForm(StartMotorcadeAuto, StartFarmAuto,
            () => ClaimMagicLedgerAsync());
            _motorcadeForm.Show(this);
        }
        if (_motorcadeForm.WindowState == FormWindowState.Minimized)
            _motorcadeForm.WindowState = FormWindowState.Normal;
        _motorcadeForm.Activate();
    }
}

