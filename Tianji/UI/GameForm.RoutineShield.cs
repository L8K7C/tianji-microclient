using System.Drawing;
using System.Windows.Forms;
using Tianji.Core.Sniff;

namespace Tianji.UI;

/// <summary>
/// 战前例程完成前阻止用户误点匹配入口。
/// 例程在跑的时候，在游戏画面上盖一层透明点击盾（ClickShield，肉眼看不见），点游戏里任何地方都不生效，
/// 只弹提示「例程进行中」。这样玩家没法在两场例程之间点天梯 / 匹配，避免天梯开局被例程打乱（HANDOFF 12.10）。
/// 点击盾根据结算、静音窗口和切图状态决定何时撤掉。
/// </summary>
public sealed partial class GameForm
{
    private ClickShield? _routineShield;
    private long _routineShieldToastAt;
    private string? _routineShieldToastText;

    // 压防控 14.852 逃跑收尾 → 15.214 剧院免时把号拉回 144（游戏重载场景）→ 16.58 天梯开局 → 游戏开战画面没模型、没技能栏，
    // 服务端 0x0B0002（双方就绪）20.63 就到了，后面 17.7 秒是在等玩家出招（技能栏没出来，点不了）。
    // 结算或画面状态未确认时用 RoutineSettleMs。可见切图保留独立的 SceneSettleMs。
    private const int RoutineSettleMs = 3500;
    private const int SceneSettleMs = 2500;
    private long _routineEndedAt;
    private BattleWatcher? _routineStartWatcher;
    private uint _routineStartUin;
    private ushort _routineStartScene;
    private long _routineStartSceneRevision;
    private long _routineLastSceneRevision;
    private bool _routineScenePathHidden;
    private long _routineStartBattle;
    private long _routineSettledBattleAt;
    private bool _routineLeftTheaterSilently, _routineReturnedToTheaterSilently;
    private long _shieldHoldUntil;
    private System.Windows.Forms.Timer? _shieldTimer;

    private bool RoutineSettling => _routineEndedAt != 0 && Environment.TickCount64 < _shieldHoldUntil;

    private void CaptureRoutineStart()
    {
        _routineStartWatcher = _battle;
        _routineStartUin = _battle?.MyUin ?? 0;
        _routineStartScene = _battle?.Scene ?? 0;
        _routineStartSceneRevision = _battle?.SceneRevision ?? 0;
        _routineLastSceneRevision = _routineStartSceneRevision;
        _routineScenePathHidden = true;
        _routineStartBattle = _battle?.BattleStartedAt ?? 0;
        _routineSettledBattleAt = 0;
        _routineLeftTheaterSilently = _routineReturnedToTheaterSilently = false;
    }

    private void ObserveRoutineSceneMove(BattleWatcher watcher, long beforeRevision, bool hidden)
    {
        if (!_routineBusy || !ReferenceEquals(watcher, _routineStartWatcher) || watcher.MyUin != _routineStartUin) return;
        // 一次请求只接受一次场景确认；夹入额外切图/重载时保守走原等待。
        _routineScenePathHidden &= hidden && beforeRevision == _routineLastSceneRevision && watcher.SceneRevision == beforeRevision + 1;
        _routineLastSceneRevision = watcher.SceneRevision;
    }

    private void RecordRoutineTheaterMove(bool leaving, bool hidden)
    {
        if (leaving) _routineLeftTheaterSilently = hidden;
        else _routineReturnedToTheaterSilently = hidden && _routineLeftTheaterSilently;
    }

    private void CompleteRoutineShieldReturn(bool hidden, bool settled, long muteEndsAt, long endedAt)
    {
        long ready = hidden && _routineLeftTheaterSilently && settled
            ? muteEndsAt + 100 : endedAt + RoutineSettleMs;
        _shieldHoldUntil = Math.Min(_shieldHoldUntil, Math.Max(ready, Environment.TickCount64 + 200));
        HoldShield(0);
    }

    private void OnRoutineEnded()
    {
        _routineEndedAt = Environment.TickCount64;
        var b = _battle;
        int delay = RoutineSettleMs;
        // 只缩短原地完成或确认画面未重载的静默往返。
        if (b is { SceneReady: true, InBattle: false, MatchRequestAt: 0, ServerBattleStuck: false }
            && ReferenceEquals(b, _routineStartWatcher) && _routineStartUin != 0 && b.MyUin == _routineStartUin)
        {
            if (b.BattleStartedAt != _routineStartBattle && b.SettledRoutineBattle == b.BattleStartedAt)
                _routineSettledBattleAt = b.BattleStartedAt;
            bool stayed = b.Scene == _routineStartScene && b.SceneRevision == _routineStartSceneRevision;
            bool settledOrNoBattle = b.BattleStartedAt == _routineStartBattle || _routineSettledBattleAt != 0;
            // 普通地图13→20→13同样可能全程隐藏，不能只把大剧院144往返当作已确认。
            bool silentRoundTrip = b.Scene == _routineStartScene && _routineScenePathHidden &&
                b.SceneRevision == _routineLastSceneRevision && _routineLastSceneRevision != _routineStartSceneRevision;
            if (!_theaterHeldOnScreen && (!_theaterFree || b.Scene == TheaterSceneId) &&
                settledOrNoBattle && (silentRoundTrip || stayed))
            {
                long tail = Math.Max(0, b.RoutineMuteEndsAt - _routineEndedAt);
                delay = (int)Math.Min(RoutineSettleMs, tail + 100);
            }
        }
        _routineStartWatcher = null;
        HoldShield(delay);
        LogB($"routine-settle hold={Math.Max(0, _shieldHoldUntil - _routineEndedAt)}ms scene={b?.Scene} hidden={_routineScenePathHidden} settled={_routineSettledBattleAt != 0}");
    }

    /// <summary>点击盾至少再盖 ms 毫秒（例程收尾 / 切图后的缓冲）。</summary>
    private void DisposeShieldTimer()
    {
        var timer = _shieldTimer;
        _shieldTimer = null;
        timer?.Dispose();
    }

    private void HoldShield(int ms)
    {
        if (_windowRefreshStopped || _chromeOnly || IsDisposed || Disposing) return;
        if (InvokeRequired) { try { BeginInvoke(new Action(() => HoldShield(ms))); } catch { } return; }
        _shieldHoldUntil = Math.Max(_shieldHoldUntil, Environment.TickCount64 + ms);
        if (_shieldTimer is null)
        {
            _shieldTimer = new System.Windows.Forms.Timer { Interval = 50 };
            _shieldTimer.Tick += (_, _) =>
            {
                if (Environment.TickCount64 >= _shieldHoldUntil) { _shieldTimer?.Stop(); UpdateRoutineShield(); }
            };
        }
        _shieldTimer.Start();
        UpdateRoutineShield();
    }

    private bool ShieldWanted => _battle?.NativeBattlePresentationProtected != true
        && (_routineBusy || Environment.TickCount64 < _shieldHoldUntil);

    private void UpdateRoutineShield()
    {
        if (_chrome is null || _chromeOnly || IsDisposed || Disposing) return;
        if (InvokeRequired) { try { BeginInvoke(new Action(UpdateRoutineShield)); } catch { } return; }
        // 普通战斗的每帧都经过这里。没有遮罩需要撤时，不为刷新界面获取战斗状态锁。
        // 父窗口隐藏会令子控件 Visible 返回 false，此时仍需显式撤掉旧遮罩。
        if (!_routineBusy && Environment.TickCount64 >= _shieldHoldUntil
            && (_routineShield is null || (_chrome.Visible && !_routineShield.Visible))) return;
        if (ShieldWanted)
        {
            if (_routineShield is null)
            {
                _routineShield = new ClickShield { Visible = false };
                _routineShield.ShieldClick += (_, _) =>
                {
                    long now = Environment.TickCount64;
                    if (now - _routineShieldToastAt < 800) return;
                    _routineShieldToastAt = now;
                    _routineShieldToastText = _routineBusy ? "例程进行中，跑完才能操作游戏（防止天梯开局被打乱）" :
                        _theaterHeldOnScreen ? "正在确认返回原场景…" : $"正在解锁游戏，约{Math.Max(1, (_shieldHoldUntil - now + 999) / 1000)}秒";
                    ShowToast(_routineShieldToastText);
                    SetStatus(_routineBusy ? "例程进行中，完成后自动解锁游戏画面" : "例程已结束，等待游戏画面解锁");
                };
                _chrome.Controls.Add(_routineShield);
            }
            if (_routineShield.Visible) return; // 缩放时由窗口布局更新尺寸，连续快照无需反复置顶。
            _routineShield.Bounds = S(TjLayout.GameArea);
            _routineShield.Visible = true;
            _routineShield.BringToFront();
            _toast?.BringToFront();
        }
        else if (_routineShield is not null)
        {
            _routineShield.Visible = false;
            if (_routineShieldToastText is not null && _toastLabel?.Text == _routineShieldToastText)
            {
                if (_toast is not null) _toast.Visible = false;
                _toastTimer?.Stop();
            }
            _routineShieldToastText = null;
        }
    }
}
