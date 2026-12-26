namespace Tianji.Core.Combat;

public readonly record struct OpponentRankKey(uint Account, uint Opponent, byte Mode,
    int Generation, DateTime StartedAt);

/// <summary>用户 2026-11-10 授权：每局仅一次官方资料卡查询；不放行任何战斗动作。</summary>
public sealed class OpponentRankQueryGate
{
    public const uint Command = 0x0B0631;
    private OpponentRankKey? _last;

    public static bool MayQuery(uint command, OpponentRankKey requested, OpponentRankKey current,
        bool inBattle, bool liveOpponent, bool replay, bool routine) =>
        command == Command && requested == current && requested.Account != 0 &&
        requested.Opponent != 0 && requested.Opponent != requested.Account &&
        requested.Mode is 17 or 21 && requested.StartedAt != default &&
        inBattle && liveOpponent && !replay && !routine;

    // 由 BattleWatcher 的状态锁串行调用；发送失败/超时也不在同一局重复请求。
    public bool TryBegin(uint command, OpponentRankKey requested, OpponentRankKey current,
        bool inBattle, bool liveOpponent, bool replay, bool routine)
    {
        if (!MayQuery(command, requested, current, inBattle, liveOpponent, replay, routine) ||
            _last == current) return false;
        _last = current;
        return true;
    }
}
