using Tianji.Core.Sniff;

namespace Tianji.UI;

// 结算后长时间未收到下一回合就绪时的状态栏提示；只改文案，不参与战斗判定与发包。
public sealed partial class GameForm
{
    private int _readyWaitHintRound;
    private long _readyWaitHintBattleStart;
    private long _readyWaitHintUpdatedAt;
    private string _readyWaitHintText = "";
    private string _statusBeforeReadyWaitHint = "";

    private void UpdateReadyWaitHint()
    {
        var battle = _battle;
        long now = Environment.TickCount64;
        bool hadHint = _readyWaitHintRound != 0 || _readyWaitHintText.Length > 0;

        if (battle is null || !battle.InBattle || Replaying || _routineBusy || _roomChangeInProgress)
        {
            ClearReadyWaitHint();
            return;
        }
        if (hadHint && _readyWaitHintBattleStart != battle.BattleStartedAt)
        {
            ClearReadyWaitHint();
            return;
        }

        var wait = battle.ReadReadyWait(now);
        if (wait is { } state)
        {
            bool newRound = _readyWaitHintRound != (int)state.Round;
            if (newRound)
            {
                ClearReadyWaitHint();
                _readyWaitHintRound = (int)state.Round;
                _readyWaitHintBattleStart = battle.BattleStartedAt;
                _statusBeforeReadyWaitHint = _transientStatusNotice.RestorableText(_status);
            }
            if (_readyWaitHintUpdatedAt == 0)
            {
                ShowReadyWaitHint(state);
                _readyWaitHintUpdatedAt = now;
            }
            else if (_status == _readyWaitHintText && now - _readyWaitHintUpdatedAt >= 5000)
            {
                ShowReadyWaitHint(state);
                _readyWaitHintUpdatedAt = now;
            }
            return;
        }

        if (!hadHint) return;
        ClearReadyWaitHint();
    }

    private void ShowReadyWaitHint(BattleWatcher.ReadyWaitObservation state)
    {
        int seconds = Math.Max(15, (int)(state.WaitingMs / 1000));
        _readyWaitHintText = $"第 {state.Round} 回合等待响应 {seconds} 秒…";
        SetStatus(_readyWaitHintText);
    }

    private void ClearReadyWaitHint()
    {
        if (_readyWaitHintText.Length > 0 && _status == _readyWaitHintText)
            SetStatus(_statusBeforeReadyWaitHint);
        _readyWaitHintRound = 0;
        _readyWaitHintBattleStart = 0;
        _readyWaitHintUpdatedAt = 0;
        _readyWaitHintText = "";
        _statusBeforeReadyWaitHint = "";
    }
}
