using System.Threading;
using Tianji.Core.Net;

namespace Tianji.UI;

public sealed partial class GameForm
{

    private void RefreshTheaterButtons()
    {
        InvalidateChrome(new System.Drawing.Rectangle(0, 0, TjLayout.WinW, TjLayout.Toolbar.Height));
        if (_compactUi) BottomHost.Invalidate();
    }


    // Flash原生导航通知在SocketTap改写场景目标之前同步到达；先撤路由，再排UI更新。
    private void CancelTheaterForManualNavigation(ushort destination)
    {
        if (IsDisposed || _battle is not { } battle) return;
        if (!ExtremeSmoothPolicy.ManualSceneCancelsTheater(destination, battle.InBattle, _routineBusy,
                RoutineSettling, Replaying || battle.ReplayActive, battle.MatchRequestAt != 0, _antiBanPhase != AntiBanPhase.Idle, false)
            || !ExtremeSmoothPolicy.HasTheaterSelection(Volatile.Read(ref _checks[0]), Volatile.Read(ref _theaterFree),
                Program.Config.ExtremeSmooth, _playbackMovie?.ExtremeSmooth == true, false)) return;
        int cancellation = Interlocked.Increment(ref _theaterBackgroundRequest);
        Interlocked.Exchange(ref _manualTheaterExit, 1);
        Volatile.Write(ref _theaterFree, false);
        battle.PauseTheaterSceneRouting();
        void Apply()
        {
            if (IsDisposed || Disposing || cancellation != Volatile.Read(ref _theaterBackgroundRequest)
                || Volatile.Read(ref _manualTheaterExit) == 0) return;
            _checks[0] = false;
            Program.Config.TheaterFree = false;
            SaveInteractiveSetting();
            ClearHeldTheater();
            ResetTheaterFailures();
            UpdateTheaterCurtain();
            RefreshTheaterButtons();
        }
        try { if (IsHandleCreated && InvokeRequired) BeginInvoke((Action)Apply); else Apply(); }
        catch (InvalidOperationException) { }
    }
}
