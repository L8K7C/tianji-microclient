using Tianji.Core.Combat;

namespace Tianji.Core.Combat;

/// <summary>
/// 启动后后台跑一次最小战斗结算，把第一次 ApplyRound 的 JIT 和大表懒加载从实战首招挪走。
/// 只做一次，失败不影响任何功能。
/// </summary>
internal static class CombatWarmup
{
    private static int _done;

    internal static void Start() => _ = Task.Run(Warm);

    private static void Warm()
    {
        if (Interlocked.Exchange(ref _done, 1) != 0) return;
        try
        {
            var start = new StartResponse
            {
                MyInfo = new ObjCombatInfo { Id = 1001, CIndex = 1 },
                RivalInfo = new ObjCombatInfo { Id = 2002, CIndex = 1 },
            };
            start.MyInfo.Spirits.Add(new SpiritInfo { Index = 1, Id = 2949, CurHp = 718, MaxHp = 718 });
            start.RivalInfo.Spirits.Add(new SpiritInfo { Index = 1, Id = 2449, CurHp = 719, MaxHp = 719 });

            var model = new CombatModel();
            model.ApplyStart(start);

            var round = new FightResult { Round = 1 };
            var attack = new AttackResInfo
            {
                OffenseId = 2002, OffenseIndex = 1, DefenseId = 1001, DefenseIndex = 1,
                SkillType = 1, SkillId = 1880, IsHurt = true,
            };
            attack.AttackAffects.Add(new AttackAffect { Id = 1001, Index = 1, HpVar = new HpVar(1, -100, 600) });
            round.Blocks.Add(new FightBlock(1, FightBlockKind.Attack, attack));
            model.ApplyRound(round);
        }
        catch { }
    }
}
