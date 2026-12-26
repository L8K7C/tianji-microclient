namespace Tianji.Core.Behavior;

/// <summary>界面延迟切图时用于核对原会话、场景和对局的快照。</summary>
internal readonly record struct BattleNavigationState(uint Account, int Room, int ConnectionEpoch, int Generation, ushort Scene,
    bool SceneReady, bool InBattle, bool OpeningPending, bool Wild, bool Settled)
{
    public bool SameSession(BattleNavigationState earlier) =>
        Account != 0 && Account == earlier.Account && Room == earlier.Room && ConnectionEpoch == earlier.ConnectionEpoch;
    public bool SameBattle(BattleNavigationState earlier) => SameSession(earlier) && Generation == earlier.Generation;

    public bool CanNavigate => Account != 0 && SceneReady && Scene != 0 && !InBattle && !OpeningPending;
    public bool CanNavigateFrom(BattleNavigationState earlier) =>
        CanNavigate && SameBattle(earlier) && Scene == earlier.Scene;

    public bool IsNewWildBattle(BattleNavigationState earlier, ushort garden) =>
        SameSession(earlier) && Generation != earlier.Generation && IsWildBattleIn(garden);

    public bool IsSameWildBattle(BattleNavigationState earlier) => SameBattle(earlier) && IsWildBattleIn(earlier.Scene);

    private bool IsWildBattleIn(ushort scene) => SceneReady && Scene == scene && Wild &&
        !OpeningPending && (InBattle || Settled);
}
