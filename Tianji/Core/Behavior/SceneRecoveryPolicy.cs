namespace Tianji.Core.Behavior;

internal static class SceneRecoveryPolicy
{
    internal const int LoginGraceMs = 30_000;
    internal const int BridgeProbeLimit = 16;
    internal static bool KeepMovieOnBridgeTimeout(bool busy, bool playing, int percent) =>
        busy || playing || percent >= 100;

    internal static bool WaitForReplay(int attempts, bool enabled, bool scene, bool connection,
        bool accountMatches, bool bridgeReady) =>
        enabled && attempts < 20 && (!scene || !connection || !accountMatches || !bridgeReady);

    // 从本次 Flash 加载完成准备后计时。已确认进房或仍在下载时不打断。
    internal static bool MayOfferRoomList(long idleMs, int percent, bool joinedRoom,
        bool sceneReady, bool busy, NativeNavigationHealth? navigation) =>
        idleMs >= LoginGraceMs && (percent < 0 || percent >= 100) && !joinedRoom && !sceneReady &&
        !busy && navigation is not { World: true } && navigation is not { Battle: true };

    internal static bool CanReturn(ushort home, ushort current, ushort theater,
        bool requested, bool userTheater, bool manualChange) =>
        requested && home != 0 && home != theater && current == theater && !userTheater && !manualChange;

    internal static bool Interactive(NativeNavigationHealth navigation) =>
        navigation.Ready && !navigation.Battle;
}
