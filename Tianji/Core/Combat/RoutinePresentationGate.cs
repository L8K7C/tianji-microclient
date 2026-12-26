namespace Tianji.Core.Combat;

/// <summary>仅决定旧例程的本机呈现隔离；不授权动作，不改战斗栏，不发送数据。由Watcher状态锁保护。</summary>
internal sealed class RoutinePresentationGate
{
    private long _sequence, _pending;
    private uint _pendingAccount;
    private RoutineBattleStamp _nativeBattle;

    public long PendingToken => _pending;

    public void NativeOpening(uint account)
    {
        _pending = account == 0 ? 0 : ++_sequence;
        _pendingAccount = account;
        _nativeBattle = default;
    }

    // 只认先前真实原生请求的账号与代次；空成功、拒绝、坏包不调用本方法。
    public bool Confirm(long token, RoutineBattleStamp battle, uint headerAccount,
        bool alreadyInBattle, bool byRoutine, bool replay, byte combatType)
    {
        uint expectedAccount = _pendingAccount;
        if (token == 0 || token != _pending || expectedAccount == 0
            || headerAccount != expectedAccount || battle.Account != expectedAccount) return false;
        _pending = 0;
        _pendingAccount = 0;
        if (replay || alreadyInBattle || byRoutine || combatType is not (3 or 17 or 21)
            || battle.StartedAt <= 0 || battle.Generation <= 0) return false;
        _nativeBattle = battle;
        return true;
    }

    public bool Refused(long token, uint headerAccount)
    {
        if (token == 0 || token != _pending || headerAccount == 0 || headerAccount != _pendingAccount) return false;
        _pending = 0;
        _pendingAccount = 0;
        return true;
    }

    public bool Protects(RoutineBattleStamp current, bool inBattle, bool replay) =>
        !replay && current.Account != 0 &&
        (_pending != 0 && _pendingAccount == current.Account
            || inBattle && _nativeBattle.StartedAt > 0 && _nativeBattle == current);

    public void Clear()
    {
        _pending = 0;
        _pendingAccount = 0;
        _nativeBattle = default;
    }
}
