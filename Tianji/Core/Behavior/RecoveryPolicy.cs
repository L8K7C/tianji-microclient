using Tianji.Core.Combat;

namespace Tianji.Core.Behavior;

/// <summary>
/// 恢复 / 回血的纯判定（不碰 socket、不碰 UI，便于单测）。
/// 证据链：
/// - 野怪 / NPC 开战帧 0x0B0001 body = combatType + rivalID；实测 combatType=2、rivalID=800501(0xC36F5)/803648(0xC4340)、名「野怪」
/// - 场景 57 = 宠物医院（game_swf/config_xml/04_scene_conf.xml：id="57" name="宠物医院"）。
/// - 0x0B000F type=2 = VIP/免费恢复；type=1 + 道具 = 背包药。
/// </summary>
public static class RecoveryPolicy
{
    /// <summary>宠物医院场景号（04_scene_conf.xml: id=57）。</summary>
    public const ushort HospitalScene = 57;

    internal static bool NeedsTeamRecovery(IReadOnlyList<SpiritState> team, CombatCatalog? catalog)
    {
        if (team.Count == 0) return true;
        foreach (var pet in team)
        {
            if (pet.Hp < pet.MaxHp) return true;
            for (int slot = 0; slot < pet.SkillIds.Length; slot++)
            {
                ushort skill = pet.SkillIds[slot];
                if (skill == 0 || pet.KnownPpAt(slot) is not byte pp) continue;
                if (pp == 0 || catalog?.Skill(skill) is { PpMax: > 0 } entry && pp < entry.PpMax) return true;
            }
        }
        return false;
    }

    /// <summary>
    /// 身份规则和 <see cref="ShouldAutoRecover"/> 完全相同（真 VIP 全队 / 开模仿会员逐只 / 其余跳过），
    /// 但没有 1.5s 延迟和 10s 窗口；例程场、野怪、非 PvP 一律不在这里发。
    /// </summary>
    public static bool ShouldInstantRecover(bool enabled, bool byRoutine, byte combatType, uint rival,
        int realVip, bool imitateVip)
        => enabled && !byRoutine && rival >= 10_000_000u && combatType is 3 or 17 or 21
           && (realVip == 1 || (realVip == 0 && imitateVip));

    /// <summary>结算到发恢复帧之间的空档：躲开结算动画和连遇。</summary>
    public const int AutoRecoverDelayMs = 1500;

    /// <summary>结算后多久还算"这一场"。战斗结束会重进场景（0x030004/0x030005），所以不能一见换图就丢场次。</summary>
    public const int AutoRecoverMaxAgeMs = 10_000;

    /// <summary>
    /// 野怪 / PVE 局：combatType==2，或对手 id 落在 800000..1048575（0x000C3500..0x000FFFFF，实测 800501/803648）。
/// 玩家标识使用虚构示例 4294967295，与此处的 NPC 区间不同。
    /// </summary>
    public static bool IsWildBattle(byte combatType, uint rivalUin) =>
        combatType == 2 || (rivalUin >= 0x000C3500u && rivalUin <= 0x000FFFFFu);

    /// <summary>
    /// 自动恢复：开关开着、已经脱离战斗、上一场是 PVE、这场还没补过、结算后过了 <paramref name="delayMs"/>。
    /// </summary>
    public static bool ShouldAutoRecover(bool enabled, bool inBattle, bool wild, bool alreadyDone,
        long endedAt, long now, int delayMs = AutoRecoverDelayMs, int maxAgeMs = AutoRecoverMaxAgeMs,
        bool includePvp = false) =>
        enabled && !inBattle && (wild || includePvp) && !alreadyDone && endedAt != 0
        && now - endedAt >= delayMs && now - endedAt <= maxAgeMs;

    /// <summary>
    /// 防禁赛提醒只认玩家自己打的天梯（17）和自由对战（3）。
    /// </summary>
    public static bool IsLadderOrFree(byte combatType, uint rival, bool byRoutine) =>
        !byRoutine && rival >= 10_000_000u && combatType is 17 or 3;

    public enum MatchRecovery { None, PerPet, VipTeam }

    public static MatchRecovery PlanMatchRecovery(byte combatType, uint rival, bool byRoutine, int realVip, bool imitateVip)
    {
        if (byRoutine || rival < 10_000_000u || combatType is not (3 or 17 or 21)) return MatchRecovery.None;
        return realVip switch
        {
            1 => MatchRecovery.VipTeam,
            0 when imitateVip => MatchRecovery.PerPet,
            _ => MatchRecovery.None
        };
    }

    /// <summary>医院回血的下一步。</summary>
    public enum HospitalStep
    {
        InBattle,   // 战斗中，不能回血
        NoScene,    // 还没进场景（没 socket / 场景号 0）
        Jump,       // 先跳 57 宠物医院
        Heal        // 已经在医院，直接发 0x0B000F
    }

    public static HospitalStep PlanHospital(bool inBattle, bool sceneReady, ushort scene,
        ushort hospital = HospitalScene) =>
        inBattle ? HospitalStep.InBattle
        : !sceneReady || scene == 0 ? HospitalStep.NoScene
        : scene == hospital ? HospitalStep.Heal
        : HospitalStep.Jump;
}
