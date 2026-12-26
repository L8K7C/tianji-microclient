
namespace Tianji.Core.Net;

/// <summary>只控制本Flash的资源/入口；绝不参与战斗封包判定。</summary>
internal static class ExtremeSmoothPolicy
{
    internal static bool CanApply(bool inBattle, bool routineBusy, bool settling, bool replay, bool matching, bool loading) =>
        !inBattle && !routineBusy && !settling && !replay && !matching && !loading;
    internal static bool ReadyOrRestoring(bool sceneReady, bool loadedExtreme, bool requestedExtreme, int scene) =>
        sceneReady || loadedExtreme && !requestedExtreme && scene == 0;
    internal static int EntryScene(bool extreme, int normalScene) => extreme ? 144 : normalScene;
    // 乐园由玩家主动进入，不能被驻留大剧院打断；例程/匹配等另由调用处安全闸门拒绝。
    internal static bool ReturnToTheater(bool requestedExtreme, bool loadedExtreme, int scene, bool manualExit = false) =>
        !manualExit && requestedExtreme && loadedExtreme && scene is not (0 or 144 or 10009);
    internal static bool ManualSceneCancelsTheater(int target, bool inBattle, bool routine, bool settling, bool replay, bool matching,
        bool recovery, bool replayTheater = false) => target is not (0 or 144) && !routine && !settling && !matching && !recovery
        && (replay && replayTheater || !inBattle && !replay);
    // 自选背景加载期间，勾选状态先于驻留状态生效。手动离开时两者都要取消。
    internal static bool HasTheaterSelection(bool selected, bool active, bool requestedExtreme, bool loadedExtreme,
        bool replayTheater) => selected || active || requestedExtreme || loadedExtreme || replayTheater;
}
