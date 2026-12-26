namespace Tianji.Core.Combat;

/// <summary>
/// 全表复核发现的未被文本提取器接受的初始免疫。逐条完整来源见
/// protocol/combat/rules/guard_runtime_review.json；不把持续技能首段当成每轮刷新。
/// </summary>
internal static class ReviewedGuardRules
{
    // 论坛 20261219 同宠同招的时长优先。3156 实收 5323，沿用控制免疫范围。
    // 不改宝典原始表，不由冰雹/环境的持续时间推算防控。
    internal static int? ForumTurns(uint species, uint skill) => (species, skill) switch
    {
        (2473, 1889) => 4,
        (3049, 2933) or (3127, 3156) or (3129, 3159) => 6,
        _ => null,
    };

    internal static int? Turns(uint id)=>id switch
    {
        1163=>99,
        1085 or 2414 or 2629 or 2861 or 3038=>3,
        1391 or 1434 or 1617 or 1620 or 2307 or 2315 or 2385 or 2397 or 2403
            or 2611 or 2653 or 2679 or 2881 or 3045 or 3212 or 3623 or 3989 or 3993=>5,
        1576 or 2227 or 2228 or 2966 or 3044 or 3074 or 3216 or 3661=>6,
        1833 or 3188=>4,
        1870 or 2482 or 2632=>2,
        1983 or 2549=>1,
        2864=>5,
        _=>null,
    };
    internal static string Scope(uint id)=>id switch
    {
        900=>"PureShield",1163=>"AllExceptCurse",2414=>"NonControl",
        2629=>"AllExceptPoisonParasite",2864 or 3821=>"ControlOnly",3216=>"ControlAndCurse",
        _=>"AllAbnormal",
    };
    internal static bool DespiteMiss(uint id)=>id is 1085 or 1983 or 2549 or 2632 or 2683 or 2797 or 2861 or 3045 or 3214;
    internal static int Continuation(uint id)=>id switch
    {
        1085 or 1870 or 1983 or 2414 or 2632 or 2683 or 2733 or 3038 or 3271 or 3403=>3,
        1833 or 2797 or 3188=>4,2482 or 2521=>5,_=>0,
    };
}
