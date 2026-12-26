namespace Tianji.Core.Behavior;

internal enum GameConnectionNotice { None, LocalOffline, GameDisconnected, WaitingForResult, WaitingForResultLong }

internal sealed class GameConnectionMonitor
{
    private long _skillSentAt;
    internal long WaitingMs { get; private set; }

    internal void SkillSent(long now) => Interlocked.Exchange(ref _skillSentAt, now);
    internal void ClearWait() => Interlocked.Exchange(ref _skillSentAt, 0);

    internal GameConnectionNotice Read(bool localOffline, bool gameDisconnected, bool inBattle, long now)
    {
        if (localOffline) { WaitingMs = 0; return GameConnectionNotice.LocalOffline; }
        if (gameDisconnected) { WaitingMs = 0; return GameConnectionNotice.GameDisconnected; }
        long since = Interlocked.Read(ref _skillSentAt);
        long wait = inBattle && since > 0 ? now - since : 0;
        WaitingMs = wait >= 10_000 ? wait : 0;
        return wait < 10_000 ? GameConnectionNotice.None
            : wait >= 60_000 ? GameConnectionNotice.WaitingForResultLong
            : GameConnectionNotice.WaitingForResult;
    }
}
