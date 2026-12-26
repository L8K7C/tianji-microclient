namespace Tianji.Core.Combat;

/// <summary>压精力的一帧：命令字 + 串号 + 包体；ExpectAck = 服务端应当回 0xB0003，SettleMs = 发完先歇多久。</summary>
public readonly record struct SuppressFrame(string Name, uint Cmd, uint Serial, byte[] Body, bool ExpectAck, int SettleMs)
{
    public string CmdText => "0x" + Cmd.ToString("X");
}

/// <summary>压精力跑完一帧的实测轨迹（状态栏 / tianji_battle.log 用）。</summary>
public readonly record struct SuppressStep(
    string Name, uint Cmd, bool Sent, bool ExpectAck, long AckDelta, int Code, bool Accepted)
{
    public string Text => Name + (Accepted ? "=ok" : Sent ? "=noack" : "=sendfail");
}

/// <summary>
/// 压精力的关键帧序（HANDOFF「关键帧序」）：
/// 0xB0001(ser=0) 开战 → 0xB0002(ser=1297630810) → 0xB0003 换宠 + 0xB0006
/// → 0xB0003 换宠 → 0xB0003 04 逃跑。0xB0002 / 0xB0003 / 0xB0006 共用同一个串号。
/// 所以「压到 0 血」需要多轮，单轮只是换宠 + 逃跑。
/// 抽成纯函数，真机前先由单测钉住顺序与字节；UI 只负责按序发、等 ack。
/// </summary>
public static class EnergySuppressPlan
{
    public const uint StartCmd = 0x0B0001;
    public const uint KeySerial = 1297630810;
    public const uint Rival = 0xC36F5;           // 800501「野怪」

    /// <summary>0x0B0001 包体：combatType=2 + rivalID 大端 4 B + 4 B 0。</summary>
    public static byte[] StartBody(uint rival = Rival) =>
        new byte[] { 2, (byte)(rival >> 24), (byte)(rival >> 16), (byte)(rival >> 8), (byte)rival, 0, 0, 0, 0 };

    /// <summary>被压的那只：换宠目标位。</summary>
    public const int TargetSlot = 2;

    /// <summary>
    /// 一轮打完到下一轮开战之间等多久。
    /// 实测 1.2 s 服务端照收：例程本来就会先等脱战再开下一场，4 s 全是白等。
    /// </summary>
    public const int CycleGapMs = 1200;

    /// <summary>轮数上限：防服务端一直吃开局、槽 2 又打不掉血时无限循环。</summary>
    public const int MaxCycles = 20;

    /// <summary>还要不要再来一轮：槽 2 没到 0 血、也没到轮数上限。</summary>
    public static bool KeepPressing(int cycle, int targetHp) => targetHp > 0 && cycle < MaxCycles;

    /// <summary>
    /// 开战后的 4 帧：换宠 → mvend → 换宠 → 逃跑。
    /// 0xB0002 ready 不在这里发：统一走压防控的 BattleOnce（4 字节 body + 150ms），
    /// 那条路径已实测能生效；我们之前发 0 字节 ready，服务端根本没进动作状态。
    /// </summary>
    public static SuppressFrame[] BattleFrames(int from = 1, int to = 2) => new[]
    {
        new SuppressFrame("swap1", 0x0B0003, KeySerial, new byte[] { 2, (byte)from, 0, 0, 0, (byte)to }, false, 0),
        new SuppressFrame("mvend", 0x0B0006, KeySerial, new byte[4], false, 0),
        new SuppressFrame("swap2", 0x0B0003, KeySerial, new byte[] { 2, (byte)from, 0, 0, 0, (byte)to }, false, 0),
        new SuppressFrame("flee", 0x0B0003, KeySerial, new byte[] { 4, (byte)to, 0, 0, 0, 0 }, false, 0),
    };
}

/// <summary>压精力轨迹的汇总/文本（纯函数，便于单测）。</summary>
public static class SuppressTrace
{
    /// <summary>被服务端接受的帧数（只数 ExpectAck 的帧）。</summary>
    public static int Accepted(IEnumerable<SuppressStep> steps) => steps.Count(s => s.ExpectAck && s.Accepted);

    /// <summary>应当被应答的帧数（换宠×2 + 逃跑 = 3）。</summary>
    public static int Expected(IEnumerable<SuppressStep> steps) => steps.Count(s => s.ExpectAck);

    /// <summary>状态栏摘要：<c>swap1=ok swap2=noack flee=sendfail</c>。</summary>
    public static string Describe(IEnumerable<SuppressStep> steps) =>
        string.Join(" ", steps.Where(s => s.ExpectAck).Select(s => s.Text));

    /// <summary>
    /// 第一帧被服务端回错的（code != 0）。压精力撞上"结算卡死"时，服务端就是先拿错误码回一条 0xB0003
    /// 然后不再理后续帧——看到它就该整轮停手，而不是接着刷下一轮。
    /// </summary>
    public static SuppressStep? FirstReject(IEnumerable<SuppressStep> steps)
    {
        foreach (var s in steps)
            if (s.Sent && s.Code != 0) return s;
        return null;
    }
}

