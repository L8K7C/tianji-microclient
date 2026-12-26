namespace Tianji.Core.Combat;

/// <summary>
/// 例程能不能发这一帧。铁律：**战斗中不能发封包**（见仓库根 `AGENTS.md`）。
///
/// 背景（2026-10-29 用户明确要求，反复踩过两次）：
/// 压防控 / 压精力 / 战前微操 / 封包回放都是「战前封包」——必须从「本地不在战斗」的状态自己开局，
/// 然后把整套帧发完；一旦本地已经在战斗里（玩家自己打的、或者上一场没退干净），一帧都不许发。
/// 被否掉、不许再写回来的两种设计：
///   1. 1.0.69「必须先进战斗再执行动作帧」；
///   2. 1.0.79 `skipStart`（要求玩家先点野怪进战斗，例程只补动作帧）。
///
/// 唯一例外：应急操作（人工救卡模/换宠），不占例程入口，走 `InjectRaw`。
/// </summary>
public static class BattlePacketPolicy
{
    public const uint CmdStart = 0x0B0001;   // T_REQ_START 开战
    public const uint CmdReady = 0x0B0002;   // T_RESLOAD 资源就绪
    public const uint CmdFight = 0x0B0003;   // T_REQ_FIGHT 出招 / 换宠 / 逃跑
    public const uint CmdMvEnd = 0x0B0006;   // T_REQ_MVEND 动画结束

    public enum Kind
    {
        Start,
        Action,
        Other,
    }

    public static Kind Classify(uint cmd) => cmd switch
    {
        CmdStart or 0x0B0519 or 0x0B0652 or 0x0B066E => Kind.Start,
        CmdReady or CmdFight or CmdMvEnd => Kind.Action,
        _ => Kind.Other,
    };

    /// <summary>
    /// 例程可以发这一帧吗？
    /// - 开战帧：本地必须在战斗之外（战斗中绝不发）。
    /// - 动作帧：不能处于玩家原生开局待确认窗口；其余仍按原本离战/本局归属规则。
    /// - 其它（0x327F5 闸门、吃药 0xB000F、切图、恢复）：不拦。
    /// </summary>
    public static bool RoutineMaySend(uint cmd, bool inBattle, bool ownsBattle, bool nativeOpeningPending = false) => Classify(cmd) switch
    {
        Kind.Start => !inBattle,
        Kind.Action => !nativeOpeningPending && (!inBattle || ownsBattle),
        _ => true,
    };

    /// <summary>拒发原因（写日志/状态栏用）；能发时返回空串。</summary>
    public static string Why(uint cmd, bool inBattle, bool ownsBattle, bool nativeOpeningPending = false)
    {
        if (RoutineMaySend(cmd, inBattle, ownsBattle, nativeOpeningPending)) return "";
        if (Classify(cmd) == Kind.Action && nativeOpeningPending)
            return $"原生开局尚未确认，不发旧例程动作（0x{cmd:X6}）";
        return Classify(cmd) == Kind.Start
            ? $"战斗中不发开战帧（0x{cmd:X6}）"
            : $"战斗中不发动作帧（0x{cmd:X6}，这场不是本局例程开的）";
    }
}
