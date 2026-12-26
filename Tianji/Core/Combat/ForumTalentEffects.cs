namespace Tianji.Core.Combat;

// 论坛 20261219。只读已觉醒的本物种分支；同名、同属性及缺失的觉醒编号不能互相代替。
// 只给出满足条件的规则读数，不修改真实伤害、属性、强化、精力或技能消耗。
internal static class ForumTalentEffects
{
    private static int BoostElement(SpiritState p) => p.TalentLevel == 0 ? 0 : (p.Id, p.TalentId) switch
    {
        (3122, 7) => 5,                    // 嬉游 · 茂盛
        (3175, 72) => 17,                  // 判官弗兰克 · 超频
        (3195, 67) => 11,                  // 形影宝戒 · 童真
        (3228, 90) or (3327, 90) => 10,    // 幻象拉克丝、巡光仙子 · 翱翔
        _ => 0
    };

    private static bool Frost(SpiritState? p) =>
        p is { Id: 3120 or 3322, TalentId: 12, TalentLevel: > 0, Died: false };

    internal static bool? BoarOnEntry(SpiritState p) =>
        p is { Id: 3214, TalentId: 85, TalentLevel: > 0, Hp: > 0, MaxHp: > 0 }
            ? p.Hp * 2 >= p.MaxHp : null;

    internal static string Form(SpiritState p) =>
        p is { Id: 3214, TalentId: 85, TalentLevel: > 0, Died: false }
            ? p.BoarForm switch { true => "猪神形态", false => "曼陀罗形态", _ => "" } : "";

    private static int? PowerBonus(BattleState state, CombatCatalog? catalog)
    {
        if (catalog == null || state.MyActive is not { Died: false } mine
            || state.RivalActive is not { Died: false } rival) return null;
        int count = 0;
        foreach (var p in new[] { mine, rival })
            foreach (var id in p.SkillIds)
            {
                if (id == 0 || catalog.Skill(id) is not { DamageType: 1 or 2 or 3 } skill) return null;
                if (skill.DamageType is 1 or 2) ++count;
            }
        return Math.Min(70, count * 10);
    }

    internal static string Skill(BattleState state, bool mine, SpiritState actor, CombatSkill? skill, CombatCatalog? catalog)
    {
        if (actor.Died || skill is not { DamageType: 1 or 2 }) return "";
        int element = BoostElement(actor);
        string tip = element != 0 && skill.Property == element
            ? "\n血脉加成：" + SkillTraits.ElementName(element) + "系威力伤害提升25%。" : "";
        if (actor is { Id: 3314, TalentId: 8, TalentLevel: > 0 } && skill.Property == 18)
            tip += "\n圣光审判：使用后有40%概率降低对手双防各1级，非强制。";
        if (state.ActiveIndexOf(mine) != actor.Index) return tip;
        if (actor.BoarForm == true && Form(actor).Length != 0 && PowerBonus(state, catalog) is int bonus)
            tip += $"\n猪神形态：当前威力增加{bonus}点。";
        if (Frost(state.ActiveOf(!mine)) && skill.Property is >= 1 and <= 21)
            tip += "\n寒冰护甲：造成威力伤害后，自身有50%概率冰冻，本招下次使用"
                + (skill.Property is 3 or 21 ? "视为冰系。" : "先手值降低2。");
        return tip;
    }

    internal static string Blood(BattleState state, bool mine, SpiritState actor, CombatCatalog? catalog)
    {
        if (actor.TalentLevel == 0 || actor.Died) return "";
        int element = BoostElement(actor);
        if (element != 0) return "\n" + SkillTraits.ElementName(element) + "系技能造成的威力伤害提升25%。";
        if (Frost(actor)) return "\n受到威力伤害时有50%概率冰冻对手。水、神水招式下次视为冰系，其他属性下次先手值降低2。";
        if (actor is { Id: 3314, TalentId: 8 }) return "\n使用光系威力技能后有40%概率降低对手双防各1级，非强制。";
        if (actor is { Id: 3166, TalentId: 9, MaxHp: > 0, Hp: > 0 })
        {
            int limit = (45 * actor.MaxHp - 1) / 100;
            return $"\n使用技能后精力不高于{limit}时，回复最大精力的25%。"
                + (actor.Hp > 0 && actor.Hp <= limit ? "当前精力已达触发条件。" : "");
        }
        if (state.ActiveIndexOf(mine) != actor.Index) return "";
        if (actor is { Id: 3169, TalentId: 68 }) return Gene(actor, catalog);
        string form = Form(actor);
        if (form.Length == 0) return "";
        if (actor.BoarForm == true)
            return PowerBonus(state, catalog) is int n ? $"\n{form}：当前威力增加{n}点。" : "\n" + form;
        var side = mine ? state.MySpirits : state.RivalSpirits;
        if (side.Any(p => p.MaxHp == 0 || p.Id == 0)) return "\n" + form;
        int living = side.Count(p => p.Id > 0 && p.Index != actor.Index && p.Hp > 0);
        return $"\n{form}：受到的威力伤害降低{15 + 3 * living}%，先手时免疫对手后手的概率性暴击。";
    }

    private static string Gene(SpiritState actor, CombatCatalog? catalog)
    {
        bool control = actor.Buffs.Any(b => b.Source == SourceMark.Server && BuffNames.IsControl(b.Id));
        bool other = actor.Buffs.Any(b => b.Source == SourceMark.Server && b.Id is >= 1 and <= 13 && !BuffNames.IsControl(b.Id));
        if (!control && !other) return "";
        string tip = control ? "\n控制异常：受到的伤害降低50%。" : "";
        if (other) tip += "\n非控制异常：主动使用技能后回复已损精力的10%。";
        tip += "\n带异常阵亡时对对手造成固伤";
        long power = 0, pp = 0, maximum = 0;
        for (int i = 0; i < actor.SkillIds.Length; i++)
        {
            if (actor.SkillIds[i] == 0 || actor.KnownPpAt(i) is not byte left || catalog?.Skill(actor.SkillIds[i]) is not { PpMax: > 0 } skill
                || left > skill.PpMax || skill.DamageType is not (1 or 2 or 3)
                || skill.DamageType != 3 && skill.PowerValue <= 0) return tip + "。";
            if (skill.DamageType != 3) power += skill.PowerValue;
            pp += left;
            maximum += skill.PpMax;
        }
        // 只显示无需猜测取整方式的精确结果。
        return maximum > 0 && power * pp % maximum == 0
            ? tip + $"，按当前技能和PP计算为{power * pp / maximum}点。" : tip + "。";
    }
}
