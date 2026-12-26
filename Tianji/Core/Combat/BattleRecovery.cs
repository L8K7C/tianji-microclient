namespace Tianji.Core.Combat;

/// <summary>
/// 「服务端认为你还在对局中」的判定与强制脱战帧序。
///
/// 证据：
///   1. 我们的 0x0B0001 包体 `02000C36F500000000` 与服务端接受过的完全一致
/// ；
///      被拒的那次回包 ReturnCode=0x3D、正文「当前状态不能进行战斗，可能有人正在邀请你战斗或你正在战斗。」
///      → 拒绝与帧头/包体/场景无关，只取决于服务端那边有没有未结束的对局。
///      提示「检测到上局对战尚未结束，正在尝试为您逃离」→ 发 0xB0006(0) + 对 6 个槽发 0xB0003 type=4 逃跑，
///      没确认就逐槽 type=2 换宠 + type=4 逃跑。
///   3. 服务端对无人推进的对局约 60s 无活动后自行关闭：
///      实测 19:44:35 最后一次回包 → 19:45:41 开战被接受（66s）；19:45:58 → 19:46:49 仍被 0x3D 拒（51s）。
///
/// 结论：0x3D 只能「逃离」或「等超时」，没有单独的「放弃对局」包；被抓到一次 0x3D 就不要再连点，
/// 连点只会把服务端的对局一直续着（每次动作都会刷新活动时间）。
/// </summary>
public static class BattleRecovery
{
    /// <summary>服务端 ReturnCode：「当前状态不能进行战斗」。</summary>
    public const int StuckInBattleCode = 0x3D;

    public const uint CmdFight = 0x0B0003;
    public const uint CmdMvEnd = 0x0B0006;

    /// <summary>强制脱战用的串号（与压精力关键帧序同一个值）。</summary>
    public const uint Serial = EnergySuppressPlan.KeySerial;

    public const int ActionWaitMs = 1200;

    /// <summary>强制脱战每帧间隔。</summary>
    public const int FrameGapMs = 120;

    /// <summary>一轮强制脱战后等服务端结算的时间。</summary>
    public const int SettleMs = 1200;

    /// <summary>强制脱战最多打几轮。</summary>
    public const int MaxRounds = 3;

    /// <summary>回包错误码/正文是否等于「你还在对局里」。</summary>
    public static bool LooksStuckInBattle(int code, string? message = null)
    {
        if (code == StuckInBattleCode) return true;
        if (string.IsNullOrEmpty(message)) return false;
        return message.Contains("正在战斗") || message.Contains("对局之中") || message.Contains("不能进行战斗");
    }

    /// <summary>一帧强制脱战：命令字 + 串号 + 包体。</summary>
    public readonly record struct Frame(string Name, uint Cmd, uint Serial, byte[] Body);

    /// <summary>0xB0006 跳动画（4 字节 0；0 字节会被服务端当坏帧）。</summary>
    public static Frame MvEnd() => new("mvend", CmdMvEnd, Serial, new byte[4]);

    /// <summary>0xB0003 type=4 逃跑。</summary>
    public static Frame Escape(int slot) => new("flee" + slot, CmdFight, Serial, new byte[] { 4, (byte)slot, 0, 0, 0, 0 });

    /// <summary>0xB0003 type=2 换宠（from→to）。</summary>
    public static Frame Swap(int from, int to) =>
        new("swap" + from + ">" + to, CmdFight, Serial, new byte[] { 2, (byte)from, 0, 0, 0, (byte)to });

    /// <summary>
    /// 一轮强制脱战：mvend → 逐槽逃跑 → 逐槽换宠 + 逃跑。
    /// 与服务端还有对局时，任一条逃跑被受理就会回 0xB0004 finished!=0，对局随之关闭。
    /// </summary>
    public static Frame[] Round(int activeIndex = 1, int slots = 6)
    {
        var list = new List<Frame>(2 + slots * 2) { MvEnd() };
        for (int slot = 1; slot <= slots; slot++) list.Add(Escape(slot));
        for (int slot = 1; slot <= slots; slot++)
        {
            if (slot == activeIndex) continue;
            list.Add(Swap(activeIndex, slot));
            list.Add(Escape(slot));
        }
        return list.ToArray();
    }

    /// <summary>服务端「服务器忙，请求战斗失败」（实测在大剧院 144 开战必回这个）。</summary>
    public const int ServerBusyCode = 0x0A;

    /// <summary>状态栏/弹窗用的一句话。</summary>
    public static string Hint(int code) => code switch
    {
        StuckInBattleCode =>
            "上一场对局尚未结束（0x3D）。请等约 1 分钟再试，连续点击会延长等待。",
        // 实测：站在大剧院（144）开战，服务端回 0x0A「服务器忙，请求战斗失败」；
        ServerBusyCode =>
            "服务端忙 / 这个场景不能开战（0x0A，大剧院 144 必回）。先切到战斗地图（脚本里的 355）再开。",
        _ => "开战被服务端拒绝（0x" + code.ToString("X") + "）。",
    };
}

