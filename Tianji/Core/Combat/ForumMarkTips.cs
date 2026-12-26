using D = Tianji.Core.Combat.PetMarkDefinition;

namespace Tianji.Core.Combat;

/// <summary>读取与卡片同一份冻结快照。只解释技能规则，不写入 HP、PP、护盾或先手值。</summary>
internal static class ForumMarkTips
{
    private static int BurstBase(int layers) => 50 + 5 * Math.Min(5, layers);

    // 儒雅按双方此刻仍存活的宠物计数。资料未齐时不将未知槽当作阵亡。
    private static int? HuntDamage(BattleState? state)
    {
        if (state is null || state.MySpirits.Count == 0 || state.RivalSpirits.Count == 0) return null;
        int alive = 0;
        foreach (var pet in state.MySpirits.Concat(state.RivalSpirits))
        {
            if (pet.Id == 0 || pet.MaxHp == 0) return null;
            if (!pet.Died) alive++;
        }
        return Math.Max(60, 15 * alive);
    }

    internal static string Bonus(D mark, int n)
    {
        if (mark == D.EarthBurst) return $"\n本层地爆固伤、回复基础值各{BurstBase(n)}点。圣辉地焰威力增加{20 * n}。";
        if (mark == D.Dome) return $"\n元斗期间威力命中叠盾{5 * n}，续段出手前未受伤时回复额外增加{15 * n}。玄宫删除本回合技能{DomePp(n)}点PP。";
        if (mark == D.Hunt) return $"\n下次猎血诅咒按{(n + 1) * 10}%最大精力吸取，首领除外。全技能按相同比例删除最大PP，向上取整。";
        if (mark == D.Hook) return n == 1 ? "\n下次提升双防各1级。对手有克制水或草的属性时，删除最近技能3点PP。" :
            "\n下次回复空技能1点PP，强化每级加20威力，最多90。追加威力伤害的一半，最多120，重置自身强化并清层。";
        if (mark == D.Flame) return n == 1 ? "\n下次命中倒置正面强化、必定暴击并删上回合技能2点PP。" :
            "\n下次命中驱逐，施加者回复200精力并清层。";
        if (mark == D.Sluggish) return $"\n锤鳄重击消耗全部，追加威力伤害的{20 * n}%为固伤。";
        if (mark == D.Bullet) return $"\n本层对应施加者最大精力的{8 * n}%固伤，迷宫下等额波及敌方场下。";
        if (mark == D.Wing) return $"\n触发时回复{n}点精力。满层后装备附加暴击与抗暴本局失效。";
        return "";
    }

    internal static string Adjacent(SpiritState actor, List<SpiritState> side)
    {
        if (!actor.TalentDisplayMarks.ContainsKey(FairytalePetals.Key)) return "";
        var neighbors = side.Where(p => Math.Abs(p.Index - actor.Index) == 1 && p.Hp > 0)
            .Select(p => $"第{p.Index}只").ToArray();
        return neighbors.Length == 0 ? "" :
            "\n双方任一方主动使用作用于自身的技能后，" + string.Join("、", neighbors) + "各回复120点精力。";
    }

    internal static string Team(BattleState state, bool mine, SpiritState actor, uint skill, CombatCatalog? catalog)
    {
        if (actor.Id == 2982 && skill == 1735)
            return "\n结算后本技能PP为奇数时全队存活宠物提升双攻，偶数时提升双防。" + actor.NatureTeamReceipt;
        if (state.ActiveIndexOf(mine) != actor.Index) return "";
        var side = mine ? state.MySpirits : state.RivalSpirits;
        if (actor.Id == 3368 && skill == 3820)
        {
            var living = side.Where(p => p.Index != actor.Index && p.Hp > 0).Select(p => $"第{p.Index}只").ToArray();
            return living.Length == 0 ? "" : "\n护盾被击破时，" + string.Join("、", living) + "各回复施加者最大精力的15%。";
        }
        if (catalog is null) return "";
        if (actor.Id == 3313 && skill == 3690 && actor.TalentDisplayMarks.ContainsKey(D.Light.Key))
        {
            var eligible = side.Where(p => p.Index != actor.Index && p.Hp > 0 &&
                catalog.Spirit(p.Id)?.Features.Any(e => e is 4 or 18) == true)
                .Select(p => $"第{p.Index}只" + (p.Id == 3314 ? "（500点）" : "")).ToArray();
            return eligible.Length == 0 ? "" : "\n符合下次登场条件的队友有" + string.Join("、", eligible) + "。";
        }
        if (actor.Id != 2328 || skill != 1726 || state.MyActive is null || state.RivalActive is null) return "";
        var bench = state.MySpirits.Where(p => p.Index != state.MyActiveIndex)
            .Concat(state.RivalSpirits.Where(p => p.Index != state.RivalActiveIndex)).Where(p => p.Id != 0).ToArray();
        if (bench.Any(p => p.MaxHp == 0 || catalog.Spirit(p.Id) is not { Features.Length: > 0 })) return "";
        var dragons = bench.Where(p => p.Hp > 0 && catalog.Spirit(p.Id)!.Features.Contains(15)).ToArray();
        if (dragons.Length == 0) return "";
        int limit = dragons.Sum(p => Math.Min(100, p.Hp - 1));
        return $"\n双方场下存活龙系共{dragons.Length}只。按当前精力，首段吸取基数为{limit}点，各留至少1点。回复与护盾按实吸量结算。";
    }

    private static int DomePp(int n) => 2 + (n >= 3 ? 1 : 0) + (n >= 7 ? 1 : 0);

    internal static string ForSkill(SpiritState actor, SpiritState? foe, uint skill, CombatCatalog? cat,
        Func<string, bool> enabled, BattleState? state = null)
    {
        string text = "";
        void Add(string line) => text += "\n" + line;
        if (actor.TalentDisplayMarks.ContainsKey(D.Gravel.Key) && enabled(D.Gravel.Key)
            && cat?.Skill(skill) is { Property: > 0 and not 13 })
            Add("碎岩·使用本技能额外消耗1点PP。");
        if (skill == 3670 && enabled(D.Charm.Key) && actor.TalentDisplayMarks.TryGetValue(ForumMarks.RecordKey, out var rec))
            Add(rec.Tip);
        if (skill == 3690 && enabled(D.Light.Key) && actor.TalentDisplayMarks.TryGetValue(D.Light.Key, out var pending))
            Add(pending.Tip);
        bool Has(D d) => enabled(d.Key) && actor.TalentDisplayMarks.ContainsKey(d.Key);
        int? Read(D d) => enabled(d.Key) ? actor.TalentDisplayMarks.GetValueOrDefault(d.Key)?.ResourceLayers : null;
        if (Has(D.SilkSlow)) Add("蛛网减速·本次在场技能先手值降低1。");
        if (Has(D.ChordTax)) Add("共鸣曲·使用本技能额外消耗1点PP，任一方换下解除。");
        if (Read(D.OrchidSeal) is int seals && cat?.Skill(skill)?.DamageType is 1 or 2)
            Add($"兰花印·首次使用威力技能后额外消耗4点PP，受到{15 * seals}点固伤。");
        if (actor.Id == 3257 && Read(D.BombCandy) is int bombs)
        {
            if (skill == 3474) Add($"炸弹糖·本招威力提升{Math.Min(120, 7 * bombs)}点。");
            if (skill == 3475 && Read(D.Candy) is int candy)
                Add($"出手前受伤时失去{candy / 2}颗糖果，额外回合按届时炸弹糖数提升威力。");
        }
        if (actor.Id == 3368 && skill == 3820 && Read(D.LotusDew) is int dew && enabled(D.LotusRelic.Key))
            Add($"荷露{dew}滴，每回合基础回复{dew * (Has(D.LotusRelic) ? 30 : 20)}点。");
        if (actor.Id == 3368 && skill == 3822 && Read(D.LotusSpeed) is int speed)
            Add($"对手技能基础先手值低于{speed}时，额外删1点PP并强化自身1级魔攻。");
        if (actor.Id == 3228 && skill == 3407 && Read(D.StarGlint) is int stars)
            Add($"先手消耗{stars}层星光，威力提升{50 * (1 + stars)}点。");
        if (actor.Id == 3175 && skill is 3287 or 3288 && Read(D.OrderSigil) is int order)
            Add($"消耗{order}层秩序，删除对手当回合技能{order}点PP，追加{order}段固伤。");
        if (actor.Id == 3175 && skill == 3288 && Read(D.Provocation) is int anger)
            Add($"消耗挑衅，基础回复{50 + 30 * anger}点精力。");
        if (actor.Id == 3251 && skill == 3467 && Read(D.JusticePower) is int justice)
            Add($"消耗正义之力，后手每次受到的伤害降低{Math.Min(100, 50 + 10 * justice)}点。");
        if (actor.Id == 2941 && skill == 2635 && Read(D.BlueFlame) is int fire)
            Add($"蓝焰·防控期间任意伤害降低{Math.Min(70, 10 * fire)}%。");
        if (actor.Id == 3181 && skill is 3293 or 3294 && Read(D.Bone) is int bone)
            Add($"蚀骨{bone}层，本招先手值{(skill == 3293 ? "提高" : "降低")}{bone}，基础回复{15 * bone}点。");
        if (actor.Id == 3139 && skill == 3183 && Read(D.Tide) is int tide)
            Add($"先造成固伤时消耗水涛{tide}层，叠加{50 + 25 * tide}点护盾。");
        if (actor.Id == 3320 && skill == 3707 && Read(D.Blade) is int blades)
            Add($"羽刃{blades}层，威力增加{5 * blades}，结算后清空。"
                + (blades >= 5 ? "威力伤害前物攻置为1级，删除对方全技能1点PP。" : "")
                + (blades == 10 ? "触发额外两段固伤时额度提升40%。" : ""));
        if (actor.Id == 3249)
        {
            if (skill == 3459 && Has(D.Thunder)) Add("对手无正面强化时消耗天雷，提升其1级命中并锁定敌方全队强化3回合。");
            if (skill == 3460 && Has(D.Thunder)) Add("天雷计入20点威力，合计增幅上限100点。对抵抗电系的目标威力伤害提高100%。");
            if (skill == 3460 && Has(D.EarthFire)) Add("地火计入20点威力，合计增幅上限100点。本次伤害按火系计算。");
            if (skill == 3461 && Has(D.EarthFire)) Add("对手有双防正面强化时消耗地火并清除其双防正面强化，不能穿透锁强。");
        }
        if (foe is null) return text;
        int? Target(D d) => enabled(d.Key) ? foe.TalentDisplayMarks.GetValueOrDefault(d.Key)?.ResourceLayers : null;
        if (actor.Id == 3225 && skill == 3401 && Target(D.SolarBrand) == 1)
            Add("焱印满层清除，追加本技能近两次威力伤害总和的50%固伤。");
        if (actor.Id == 3314 && skill == 3691 && Target(D.DuetLaw) is int law)
            Add($"律典·按当前层数追加{40 * law}点固伤。");
        if (actor.Id == 3375 && Target(D.Butterfly) is int butterflies)
        {
            if (skill == 3841 && butterflies == 6) Add("彩蝶满6只，回复自身全技能1点PP和全体存活宠物240点精力，随后清除。");
            if (skill == 3842) Add($"彩蝶·额外提升{5 * butterflies}点威力，全体存活宠物回复{35 * butterflies}点精力。");
        }
        if (actor.Id == 2742 && skill == 2317 && Target(D.MagicOrbit) == 2)
            Add("命中叠至3层时，追加对手当前精力50%的固伤，首领固定200点，随后清除。");
        if (actor.Id == 2757 && skill == 2392 && enabled(D.Lotus.Key)
            && foe.TalentDisplayMarks.GetValueOrDefault(D.Lotus.Key)?.ResourceLayers == 1)
            Add("焚世再叠即满，额外删除1点PP，追加最近两次伤害总和的30%固伤并回复100点精力。");
        D? mark = (actor.Id, skill) switch
        {
            (2560, 2040 or 2041) => D.EarthBurst, (3021, 2865 or 2882) => D.Dome,
            (2456, 1840) => D.Gravel, (2528 or 2811, 1992) or (2811, 2448) => D.Hunt,
            (3307, 3672) => D.Charm, (3116, 3111) => D.Flame, (3276, 3591) => D.Hook,
            (3237, 3444) => D.Sluggish, (2445, 1820) => D.Root, (3053, 2951) => D.Bullet,
            (3190, 3314) => D.PigStar, _ => null
        };
        if (mark is null || !enabled(mark.Key) || !foe.TalentDisplayMarks.TryGetValue(mark.Key, out var found)) return text;
        if (skill == 3444 && found.ResourceLayers is null) Add("锤鳄重击将清除迷滞并追加固伤。");
        else if (skill == 1820) Add("缠绕·必定暴击，额外回复本技能1点PP。对手抵抗草系时必中。");
        else if (skill == 1840) Add("碎岩·额外删除对手全技能1点PP。");
        else if (skill == 3672) Add("蛊惑·威力伤害提升20%。");
        else if (skill == 3314) Add("星星·追加固伤增加，最多增加70点。");
        else if (skill == 2448)
        {
            if (HuntDamage(state) is int damage)
                Add($"猎血·按双方当前存活数追加基础固伤{damage}点，未命中仍生效。");
            if (found.ResourceLayers == 1) Add("猎血·强化1级魔防。");
            if (found.ResourceLayers == 2)
                Add("猎血·精力低于30%时必闪1回合，期间每次受到威力伤害删除对方全技能1点PP。");
        }
        else if (found.ResourceLayers is int n)
        {
            if (skill == 2882) Add($"星穹阵{n}层，删除本回合技能{DomePp(n)}点PP。");
            else if (skill == 2865)
            {
                int after = Math.Min(8, n + 1);
                Add($"元斗再叠后{after}层，威力命中叠盾{5 * after}，续段出手前未受伤时额外回复{15 * after}。");
            }
            else if (skill == 2041) Add($"地爆本段叠至{Math.Min(5, n + 1)}层，固伤、回复基础值各{BurstBase(n + 1)}点。");
            else if (skill == 2951) Add($"烧伤失败后弹痕达到{Math.Min(3,n+1)}层，场上双方受到自身最大精力的{8 * Math.Min(3,n+1)}%固伤。");
            else Add(mark.Name + n + "层" + Bonus(mark, n) + (skill == 1992 && n == 2 ? "满层后自身全技能回复1点PP并清层。" : ""));
        }
        return text;
    }
}
