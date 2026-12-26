using System.Drawing;
using Tianji.Core;
using Tianji.Core.Behavior;
using Tianji.Core.Combat;

namespace Tianji.UI;

public sealed partial class GameForm
{
    // 卡片可以来自上局终盘，是否仍在战斗必须读取当前快照。此上下文只活在一次建卡期间。
    private readonly record struct BattleCardSide(BattleSnapshot View, CombatCatalog? Catalog, bool Mine, bool InBattle)
    {
        public BattleState State => View.State;
        public List<SpiritState> Team => State.SpiritsOf(Mine);
        public int ActiveIndex => State.ActiveIndexOf(Mine);
        public SpiritState? Opponent { get; } = View.State.ActiveOf(!Mine);
    }

    private CardVm[] BuildBattleCards(BattleSnapshot cardView, CombatCatalog? cat, bool inBattle, bool mine, bool activeOnly = false)
    {
        var side = new BattleCardSide(cardView, cat, mine, inBattle);
        var m = side.State;
        var list = side.Team;
        int conversionPick = Program.Config.MarkMedea ? MedeaMechanics.PickConversionCorpse(m, cat, mine) : -1;
        int maxCards = Math.Min(6, list.Count);
        var cards = new List<CardVm>(activeOnly ? 1 : maxCards);
        for (int ci = 0; ci < maxCards; ci++)
        {
            var sp = cardView.CardPet(mine ? m.MyUin : m.RivalUin, list[ci]);
            if (activeOnly && sp.Index != side.ActiveIndex) continue;
            cards.Add(BuildBattleCard(side, sp, ci == conversionPick, activeOnly));
        }

        if (!activeOnly && Program.Config.MarkNaiWei && cards.Count > 0)
            HighlightPpTargets(cards, list, side.ActiveIndex);
        return cards.ToArray();
    }

    private CardVm BuildBattleCard(BattleCardSide side, SpiritState sp, bool highlightConversion, bool activeOnly)
    {
        var m = side.State;
        var list = side.Team;
        var mine = side.Mine;
        var cat = side.Catalog;
        var pet = cat?.Spirit(sp.Id);
        var name = pet?.Name ?? sp.Id.ToString();
        var sex = sp.Sex == 1 ? "♂  " : sp.Sex == 2 ? "♀  " : "";
        var blood = BloodlineName(sp.Affiliation);
        bool carriedTalent = TalentPolicy.IsCarriedId(sp.TalentId);
        if (carriedTalent) TalentStore.Learn(sp.Id, sp.TalentId);
        var talentCandidates = TalentPolicy.ResolveCandidates(sp.TalentId,
            sp.TalentId == 0 ? TalentStore.KnownCandidates(sp.Id) : null);
        bool talentKnownNone = TalentCatalog.KnownNone(sp.Id) && talentCandidates.Length == 0;
        var bloodlineState = BloodlineIconPolicy.Resolve(mine, sp.TalentId, sp.TalentLevel, talentKnownNone);
        ushort iconTalent = BloodlineIconPolicy.IconTalent(bloodlineState, sp.TalentId, talentCandidates);
        bool ShowsBloodlineEffect(ushort talent) => BloodlineIconPolicy.ShowsEffect(bloodlineState, sp.TalentId, talentCandidates, talent);
        if (_bloodLogged.Add((sp.Id, mine)))
            Trace($"blood id=0x{sp.Id:X} aff={sp.Affiliation} name='{blood}' talent={sp.TalentId} mine={mine} idx={sp.Index}");
        var vm = new CardVm
        {
            HighlightConversionPp = highlightConversion,
            SlotIndex = sp.Index,
            PetName = name,
            GuardTurns = sp.Died || !(Program.Config.MarkGuardReadouts ?? Program.Config.MarkGuard) ? 0 : sp.Guard.Turns,
            GuardSummary = (Program.Config.MarkGuardReadouts ?? Program.Config.MarkGuard) ? ControlGuard.ActiveSummary(sp) : "",
            Title = sex + (blood.Length > 0 ? "[" + blood + "] " : "") + name,
            Hp = sp.Hp + "/" + sp.MaxHp,
            Died = sp.Died,
            Pct = sp.DisplayPercent,   // 残血不显示成 0%（看着像阵亡）
            TalentId = carriedTalent ? sp.TalentId : (ushort)0,
            TalentIds = talentCandidates,
            SpeciesId = sp.Id,
            TalentKnownNone = talentKnownNone,
            BloodlineState = bloodlineState,
            TalentInactive = BloodlineIconPolicy.Gray(bloodlineState),
            BattleIconFile = activeOnly ? null : IconStore.RequestBattleIcon((int)sp.Id, pet?.IconSrc, OnBattleIconReady),
            BattleSkinIconFile = activeOnly ? null : IconStore.RequestBattleSkinIcon(sp.Id, sp.SkinNumber, OnBattleIconReady),
            Highlight = !sp.Died && (sp.Index == side.ActiveIndex
                || (m.HighlightUin != 0 && sp.Index == m.HighlightIndex &&
                    (mine ? m.MyUin : m.RivalUin) == m.HighlightUin)),
        };
        for (int j = 0; j < 3 && j < sp.Equips.Count; j++)
        {
            var eq = sp.Equips[j];
            vm.Equips[j] = EquipStore.TryGet(eq.ServerId, j, OnBattleChanged);
            vm.EquipTips[j] = EquipText.Describe(eq);
        }

        // 辅助功能 → 标记开关（对战助手页的勾选框）
        var mk = Program.Config;

        // 防控到期预警只在战斗播报显示，不占卡片标记槽（2026-11-06 用户要求）。
        if (!vm.Died && OrpheusMechanics.DescribeMode(sp) is { Count: not "?" } mode)
            vm.Badges.Add(BadgeVm.Mark(mode.Key, mode.Tip, mode.Count));
        if (!vm.Died && OrpheusMechanics.Describe(sp) is { } music)
            vm.Badges.Add(BadgeVm.Mark(music.Key, music.Tip, music.Count,
                music.NearLimit ? (System.Drawing.Color?)CountDown : null, summary: music.Summary));
        // 气蕴沧溟剩余回合：11-01 用户要求不上卡片，只在战斗播报里写（跟「连段播报」开关）
        // 血脉标记（BloodRules 推断）：噬元械龙 = 威力加成；充能机甲 = a/b；鬻财 = 回收次数。
        // 每只宠的专属机制只占 1 格，细节全在悬停里。
        if ((sp.BloodKey == "shiyuan" && mk.MarkShiYuan && ShowsBloodlineEffect(BloodRules.TalentShiYuan))
            || (sp.BloodKey == "chongneng" && mk.MarkChongNeng && ShowsBloodlineEffect(BloodRules.TalentChongNeng))
            || (sp.BloodKey == "qingfu" && ShowsBloodlineEffect(BloodRules.TalentYuCai)))
            vm.Badges.Add(BadgeVm.Mark(sp.BloodKey, sp.BloodTip,
                sp.BloodCount > 0 || (sp.BloodKey == "shiyuan" && sp.BloodCount == 0) ? sp.BloodCount.ToString() : null,
                hoverOnly: true, summary: sp.BloodSummary));
        // 青蚨：被对方赑瑞玄龟挂上的层数，4 层（可被回收）数字标红
        if (sp.QingFu > 0)
            vm.Badges.Add(BadgeVm.Mark("qingfu",
                $"青蚨 {sp.QingFu}/4" + (sp.QingFu >= 4 ? "（对方玄龟下次威力技能会回收）" : "") + "（推断）",
                sp.QingFu.ToString(), sp.QingFu >= 4 ? (System.Drawing.Color?)CountDown : null));

        // 御械女帝：属性方程血脉标记
        // 属性方程带上火力层数 + 能源倾泻对当前对手的修正（BloodRules）
        if (mk.MarkEquation && sp.BloodKey == "equation" && ShowsBloodlineEffect(BloodRules.TalentEquation))
            vm.Badges.Add(BadgeVm.Mark("equation", sp.BloodTip, sp.BloodCount.ToString(),
                summary: EquationMarkSummary.Build(sp, cat?.Skill(EquationMarkSummary.EnergySkill)?.PowerValue ?? 120)));

        // 卡片沿用各阶段的花蕾图标及提示。
        var readout = side.View.ReadoutOf(mine, sp.Index);
        var bud = readout.Bud;
        if (BattleDisplayOptions.Enabled(mk, "bud"))
        {
            if (bud.Harvested)
                vm.Badges.Add(BadgeVm.Mark("bud_done", "花蕾：已采撷"));
            else if (bud.Nourish > 0)
            {
                var key = bud.Nourish switch { 1 => "bud", 2 => "bud_2", _ => "bud_3" };
                vm.Badges.Add(BadgeVm.Mark(key, $"花蕾：滋养 {bud.Nourish} 次"));
            }
        }

        // 层岚：层岚风切叠在被打的那只身上，1..3 层
        int layer = readout.Layer;
        if (mk.MarkLayer && layer > 0)
            vm.Badges.Add(BadgeVm.Mark("layer", "层岚 " + layer + "/" + LayerPolicy.Max,
                layer.ToString()));

        // 自身罡气只进血脉悬停；被打入目标的罡气仍保留蓝色圈号。
        if (sp.GangA >= 0 && !string.IsNullOrEmpty(sp.GangTip))
            vm.Badges.Add(BadgeVm.Mark("gangqi", sp.GangTip, hoverOnly: true));
        if (sp.GangB > 0)
            vm.Badges.Add(BadgeVm.Mark(sp.GangB == 1 ? "gangqi_b" : "gangqi_b_2",
                $"罡气：{sp.GangB} 层"));

        // 希柯莉 / 舞伴（按官方「妙舞凝睇」「共舞」说明）：放最前面，避免被强化 / 异常挤掉。
        AddDanceBadges(vm, sp, mine, m);

        // 狂狮/鏖斗：斗气、白堕、被禁锢。放最前面，避免被强化标签挤掉。
        // 鏖斗在场时斗气 / 白堕常驻（0 也画，一眼看到资源），数字到阈值变色；
        // 悬停给出当前的实际数值（伤害加成 / 每次回血 / 下场损失 / 上场减伤），被固伤打死的队友挂「游魂」。
        // 本宠资源与目标禁锢/游魂在汇总前分别按显示目录过滤。
        {
            bool ks = RuleBook.Is(sp, PassiveKind.KuangShi);
            bool ksOnField = ks && !sp.Died && sp.Index == side.ActiveIndex;
            if (sp.DouQi > 0 || ksOnField)
                vm.Badges.Add(BadgeVm.Mark("douqi", KuangShiDouQiTip(sp, list),
                    sp.DouQi >= 100 ? "满" : sp.DouQi.ToString(), sp.DouQi >= 100 ? (System.Drawing.Color?)KsFull : null));
            if (sp.BaiDuo > 0 || ksOnField)
                vm.Badges.Add(BadgeVm.Mark("baiduo", KuangShiBaiDuoTip(sp),
                    sp.BaiDuo.ToString(), sp.BaiDuo >= 5 ? (System.Drawing.Color?)CountDown : sp.BaiDuo >= 2 ? KsFull : null));
            if (sp.SealTurns > 0)
                vm.Badges.Add(BadgeVm.Mark("seal", $"禁锢 {sp.SealTurns} 回合：无法主动行动（可穿透反弹效果）",
                    sp.SealTurns.ToString()));
            if (sp.Died && sp.YouHun)
                vm.Badges.Add(BadgeVm.Mark("youhun",
                    "游魂：被鏖斗的相邻固伤打死\n胁天怼灵 PP 枯竭时会复活它（回复 50×白堕 精力）（推断）"));
        }

        if (BattleDisplayOptions.Enabled(mk, "entry_immunity", mk.MarkTalentResources || mk.MarkKuangShi)
            && RuleBook.Is(sp, PassiveKind.KuangShi)
            && EntryImmunityDisplay.For(sp, !sp.Died && sp.Index == side.ActiveIndex) is { } lionEntry)
            vm.Badges.Add(BadgeVm.Mark(lionEntry.Key, lionEntry.Tip, hoverOnly: true, summary: lionEntry.Summary));
        if (BattleDisplayOptions.Enabled(mk, "entry_immunity", mk.MarkTalentResources || mk.MarkKuangShi) && (sp.RabbitEntryUses > 0 || sp.RabbitEntryLastUseRound > 0)
            && EntryImmunityDisplay.For(sp, sp.Index == side.ActiveIndex) is { } rabbitEntry)
            vm.Badges.Add(BadgeVm.Mark(rabbitEntry.Key, rabbitEntry.Tip,
                hoverOnly: true, summary: rabbitEntry.Summary));

        // 泷景/灵芽：已触发标志在前，强化显示本轮资源已累计的次数。
        if (BattleDisplayOptions.Enabled(mk, "linglu") || BattleDisplayOptions.Enabled(mk, "lingya"))
        {
            if (sp.LingYaGiven)
                vm.Badges.Add(BadgeVm.Mark("lingya", "灵芽已触发", summary: "灵芽✓"));
            if (sp.LingLu > 0)
                vm.Badges.Add(BadgeVm.Mark("linglu", "灵露 " + sp.LingLu, sp.LingLu.ToString(), summary: "灵露" + sp.LingLu));
            if (sp.LingNeng > 0)
                vm.Badges.Add(BadgeVm.Mark("lingneng", "灵能 " + sp.LingNeng, sp.LingNeng.ToString(), summary: "灵能" + sp.LingNeng));
            if (sp.LingNeng > 0)
            {
                int used = Math.Clamp(sp.LingNengCount, 0, 4);
                vm.Badges.Add(BadgeVm.Mark("lingneng_count", "累计强化 " + used + "/4",
                    used.ToString(), summary: "强化" + used + "/4"));
            }
        }

        bool yinYangOnField = side.InBattle && sp.Index == side.ActiveIndex;
        if (mk.MarkYinYang && MarkDisplayPolicy.YinYang(sp, bloodlineState, yinYangOnField, mine) is { } yinYang)
            vm.Badges.Add(BadgeVm.Mark(yinYang.Key, yinYang.Tip, hoverOnly: yinYang.HoverOnly, summary: yinYang.Summary)
                with { Origin = yinYang.Origin });

        // 魔障：被武圣标记的那只
        if (sp.WuShengMarked)
            vm.Badges.Add(BadgeVm.Mark("demon", "魔障（武圣标记）"));

        // 魅惑标记（原「塞勒姆标记」，按咏叹调 / 宣叙调说明重做）：
        // 塞勒姆身上 = 音符「歌曲」数（0~3，满 3 金色）+ 五线谱「旋律」数；悬停写威力倍率 / 回血 / 转换门槛 / 魅惑进度；
        // 被魅惑的对手 = 粉心，悬停按对面塞勒姆血脉写效果（85% 回复上限 / 无法克制）。
        // 本宠歌曲与目标魅惑使用独立的显示开关。
        {
            if (sp.BloodKey == "salem")
            {
                vm.Badges.Add(BadgeVm.Mark("salem", sp.BloodTip, sp.Chorus.ToString(),
                    sp.Chorus >= 3 ? (System.Drawing.Color?)KsFull : null));
                if (sp.Melody > 0)
                    vm.Badges.Add(BadgeVm.Mark("xuanlv", "旋律 " + sp.Melody + "/6（出招时攒够就转成歌曲）", sp.Melody.ToString()));
            }
            if (sp.Charmed)
                vm.Badges.Add(BadgeVm.Mark("charm", sp.CharmNote.Length > 0 ? sp.CharmNote : "魅惑（塞勒姆在场 3 回合推断）"));
        }
        bool showShadowBloodline = PandoraMechanics.Eligible(sp, mine);
        if (showShadowBloodline || sp.Demon > 0)
        {
            string demonText = "魔能：" + sp.Demon + "（上限4）";
            vm.Badges.Add(BadgeVm.Mark("demon_energy", demonText, sp.Demon.ToString(), summary: demonText));
        }
        if (sp.PandoraShadow)
            vm.Badges.Add(BadgeVm.Mark("pandora_shadow", "厄影", summary: "厄影"));

        if (mk.MarkZhanYe && WuShengMechanics.Describe(sp) is { } zhan)
            vm.Badges.Add(BadgeVm.Mark("zhanye", zhan.Tip, zhan.Count, summary: zhan.Summary));

        vm.Healed = sp.Healed > 0;
        if (iconTalent != 0)
        {
            vm.TalentIcon = TalentStore.TryGet(iconTalent, OnBattleChanged);
            if (vm.TalentIcon is null) vm.TalentChar = TalentPolicy.FallbackChar(Codex.TalentDesc(iconTalent)?.Name);
        }
        if (mk.MarkRuinQi && !vm.Died && BloodRules.HasAwakenedTalent(sp, CombatModel.RuinTalent))
        {
            vm.Badges.Add(BadgeVm.Mark("ruin_qi", $"墟之气 {sp.RuinQi}/10（推算）", hoverOnly: true));
        }
        else if (!vm.Died && BloodRules.HasAwakenedTalent(sp, CombatModel.PhoenixTalent))
        {
            vm.Badges.Add(BadgeVm.Mark("fire_feathers", $"火羽印记 {sp.FireFeathers}/5（推算）", hoverOnly: true));
        }
        if (!vm.Died && sp.HeavenFire > 0)
            vm.Badges.Add(BadgeVm.Mark("heaven_fire", $"天火印记 {sp.HeavenFire}/5（推算）", sp.HeavenFire.ToString()));
        if (mk.MarkMedea && !vm.Died && MedeaMechanics.IsMedea(sp.Id))
        {
            int deaths = m.MySpirits.Count(s => s.Died) + m.RivalSpirits.Count(s => s.Died);
            bool backlash = MedeaMechanics.Backlash(sp, deaths);
            string tip = $"遗音印记 {sp.MedeaMarks} 枚\n远信遗音每次汲取获得 1～3 枚，换下保留。";
            if (backlash) tip += "\n再次使用远信遗音或鸩羽长锋将触发反噬。";
            vm.TalentMark = BadgeVm.Mark("medea", tip, sp.MedeaMarks.ToString(),
                backlash ? System.Drawing.Color.OrangeRed : null);
            // 美狄亚无独立血脉，遗音仍用原设计图案作为自身资源入口，不降为“印”。
            if (iconTalent == 0 && vm.TalentMark.Icon is { } resourceIcon)
            {
                vm.TalentResourceIcon = resourceIcon;
                vm.TalentInactive = false;
            }
        }
        if (talentCandidates.Length == 0 && _talentMissLogged.Add(sp.Id))
            Trace($"talent-missing id=0x{sp.Id:X} blood={sp.Affiliation} mine={mine} idx={sp.Index}");

        AddCardStatusMarks(vm, sp, mk);
        SetCardSkills(vm, sp, mk, side);
        FinishCardSummary(vm, sp, mk, side, showShadowBloodline, bud.Harvests);
        return vm;
    }

    private static void AddCardStatusMarks(CardVm vm, SpiritState sp, AppConfig mk)
    {
        // 强化与弱化保留服务端最后记录的数值；阵亡只灰化头像，不隐藏已有等级。
        if (mk.MarkStages)
        {
            for (int si = 0; si < sp.Stages.Length && si < StageNames.Length; si++)
            {
                if (sp.Stages[si] == 0) continue;
                var up = sp.Stages[si] > 0;
                var count = Math.Abs(sp.Stages[si]);
                var key = StatKeys[si];
                var tip = MarkIcons.NameOf(key) + (up ? " +" : " -") + count;
                vm.Badges.Add(BadgeVm.Mark(key, tip, up ? count.ToString() : $"-{count}",
                    up ? CountUp : System.Drawing.Color.White));
            }
        }
        // 锁强独立于强化图标；缺少新设置时继承旧强化开关，不改变实际锁定机制。
        if (BattleDisplayOptions.Enabled(mk, "suoqiang"))
        {
            if (!vm.Died && sp.IntensifyLock != 0)
                vm.Badges.Add(BadgeVm.Mark("suoqiang", IntensifyLockTip(sp.IntensifyLock)));
            else if (!vm.Died && sp.StageLockTurns > 0)
                vm.Badges.Add(BadgeVm.Mark("suoqiang", sp.StageLockUntilTargetLeaves
                    ? "锁强：持续至本宠换下（披甲错戈，推断）"
                    : $"锁强 {sp.StageLockTurns} 回合：强化等级被锁定（披甲错戈，推断）",
                    sp.StageLockUntilTargetLeaves ? "∞" : sp.StageLockTurns.ToString()));
        }

        // 原版状态由服务端下发，各自按显示开关过滤。
        if (!vm.Died && sp.ImmuneStatus != 0 && (mk.MarkImmuneStatus ?? mk.MarkStatus))
            vm.Badges.Add(BadgeVm.Mark("status_immune", ImmuneStatusTip(sp.ImmuneStatus)));
        if (!vm.Died && sp.ImmuneDebuff && (mk.MarkImmuneDebuff ?? mk.MarkStatus))
            vm.Badges.Add(BadgeVm.Mark("status_immune_debuff", "免疫负面强化：对方的降低能力等级对它无效"));
        if (!vm.Died && (mk.MarkExtraPp ?? mk.MarkStatus) && TimedTargetMechanics.ExtraPpDisplay(sp) is{} extraPp)
            vm.Badges.Add(BadgeVm.Mark(extraPp.Key, extraPp.Tip, extraPp.Count));
        if (!vm.Died && sp.ImmuneExpel && (mk.MarkImmuneExpel ?? mk.MarkStatus))
            vm.Badges.Add(BadgeVm.Mark("status_immune_expel", "免疫驱逐：不会被强制换下"));
        if (!vm.Died && sp.Shield > 0 && (mk.MarkShield ?? mk.MarkStatus))
            vm.Badges.Add(BadgeVm.Mark("status_shield", "护盾值：" + sp.Shield));

        if (sp.Buffs.Count > 0)
        {
            foreach (var b in sp.Buffs.GroupBy(x => x.Id).Select(x => x.First())
                .OrderBy(x => BattleMarkGroups.Priority(StatusKey(x.Id), mk))
                .ThenBy(x => BuffNames.IsControl(x.Id) ? 0 : 1).ThenBy(x => x.Id))
            {
                // 显示分类与真实控制分开：阵亡仍只保留真正控制，烧伤/恶梦不会因分到控制组而复活。
                var statusKey=StatusKey(b.Id);
                bool showStatus=statusKey is not null?BattleDisplayOptions.Enabled(mk,statusKey)
                    :BuffNames.IsControl(b.Id)?mk.MarkControlStatus??mk.MarkStatus:mk.MarkOtherStatus??mk.MarkStatus;
                if (!MarkDisplayPolicy.ShowStatus(vm.Died,b.Id,true,true)
                    || !showStatus) continue;
                var n = BuffName(b.Id);
                if (n.Length == 0) continue;
                var icon = StatusIcon(b.Id);
                var badge = (icon is null
                    ? BadgeVm.TextChip(n, BadgeStatus, n)
                    : BadgeVm.IconOnly(icon, n)) with {ActualStatus=true, Key=statusKey};
                if (BattleMarkGroups.IsPortraitStatusGroup(BattleMarkGroups.GroupOf(statusKey)))
                {
                    if (BattleMarkGroups.IconVisible(statusKey, mk.MarkGroupVisibility)) vm.AvatarStatus.Add(badge);
                }
                else vm.Badges.Add(badge);
            }
        }
    }

    private static void SetCardSkills(CardVm vm, SpiritState sp, AppConfig mk, BattleCardSide side)
    {
        var cat = side.Catalog;
        var mine = side.Mine;
        var m = side.State;
        var rivalNow = side.Opponent;
        for (int i = 0; i < 4; i++)
        {
            if (sp.SkillIds[i] == 0) { vm.Skill[i] = ""; vm.Pp[i] = ""; continue; }
            var sk = cat?.Skill(sp.SkillIds[i]);
            vm.Skill[i] = sk?.Name ?? "";
            bool showBlind = BattleDisplayOptions.Enabled(mk, "skill_blind");
            (vm.SkillBlindRemaining[i], vm.SkillBlindRounds[i]) = showBlind
                ? SkillBlindDisplay.CardCounts(sp.SkillIds[i],
                    SkillBlindStore.Remaining(sp, sp.SkillIds[i]),
                    SkillBlindStore.RemainingRounds(sp, sp.SkillIds[i]))
                : default;
            int skillPower = sk?.PowerValue ?? 0;
            vm.SkillPower[i] = skillPower;
            vm.SkillIsPower[i] = skillPower > 0;
            // 叠嶂扶影格挡到技能后威力写成 80 → 90；强控技能名标红。
            vm.SkillHardControl[i] = SkillTraits.IsHardControl(sp.SkillIds[i], sk?.Description);
            if (sk is null) vm.SkillTip[i] = "";
            else
            {
                var (powerLine, _) = SkillTraits.PowerLine(sp.SkillIds[i], skillPower, sp, rivalNow,
                    id => cat?.Skill(id) is { } o ? (o.Name, o.PowerValue) : null);
                vm.SkillTip[i] = SkillTraits.Tip(sk.Name, sk.PpMax, sk.Speed, powerLine,
                    SkillTraits.KindText(sk.Property, sk.DamageType), sk.Description, vm.SkillHardControl[i]);
                // 血脉加成：噬元械龙威力提升；属性方程「能源倾泻」对当前对手的修正
                if (Program.Config.MarkShiYuan && sp.PowerBonus > 0 && skillPower > 0)
                    vm.SkillTip[i] += $"\n噬元械龙加成：威力 {skillPower} → {skillPower + sp.PowerBonus}（推断）";
                if (mk.MarkEquation && sk.Name == "能源倾泻" && sp.EquationNote.Length > 0)
                    vm.SkillTip[i] += "\n" + sp.EquationNote;
                if (BattleDisplayOptions.Enabled(mk, "panlong") && sk.DamageType is 1 or 2
                    && sp.TalentDisplayMarks.GetValueOrDefault(PanlongMechanics.Key)?.Panlong is {} panlong
                    && panlong.NextPowerMin == panlong.NextPowerMax)
                    vm.SkillTip[i] += $"\n力释惊天·下次主动威力：{skillPower + panlong.NextPowerMin}（本招结束才增加攻击层）";
            }
            if (mk.MarkTalentResources)
                vm.SkillTip[i] += ForumTalentEffects.Skill(m, mine, sp, sk, cat);
            vm.SkillTip[i] += ForumMarkTips.ForSkill(sp, rivalNow,
                sp.SkillIds[i], cat, key => BattleDisplayOptions.Enabled(mk, key), m);
            if (sp.SkillIds[i] != 3690 || BattleDisplayOptions.Enabled(mk, PetMarkDefinition.Light.Key))
                vm.SkillTip[i] += ForumMarkTips.Team(m, mine, sp, sp.SkillIds[i], cat);
            if (SkillBlindDisplay.Tip(vm.SkillBlindRemaining[i], vm.SkillBlindRounds[i]) is { Length: > 0 } blindTip)
                vm.SkillTip[i] += (vm.SkillTip[i].Length > 0 ? "\n" : "") + blindTip;
            var max = Math.Max(0, sk?.PpMax ?? 0);
            vm.Pp[i] = sp.DisplayedPpAt(i) is byte pp
                ? (max > 0 ? pp + "/" + max : pp.ToString())
                : (max > 0 ? "—/" + max : "—");
        }
    }

    private static void FinishCardSummary(CardVm vm, SpiritState sp, AppConfig mk, BattleCardSide side,
        bool showShadowBloodline, int harvests)
    {
        var cat = side.Catalog;
        var mine = side.Mine;
        var m = side.State;
        var list = side.Team;
        if (vm.Died && mk.MarkMedea)
            vm.CorpseDrainText = MedeaMechanics.CorpseDrainPercent(sp, cat) is int percent ? $"{percent}%" : "—";
        // 新机制逐项过滤；旧总开关仅作为尚未单独选择的默认值，不再阻挡显式打开的项目。
        {
            foreach (var mark in sp.TalentDisplayMarks.Values)
            {
                if (BattleDisplayOptions.DisplayMark(mk, mark, sp.HealingRate.HasValue) is not { } displayMark) continue;
                if (MarkDisplayPolicy.TalentCorner(displayMark) is { Length: > 0 } corner
                    && BattleDisplayOptions.Visible(mk, displayMark.Key, displayMark.HoverOnly))
                    vm.TalentCount = corner;
                if (displayMark.TimeWheel is { Display: not null } wheel) vm.TimeWheel = wheel;
                vm.Badges.Add(BadgeVm.Mark(displayMark.Key, displayMark.Tip, displayMark.Count, hoverOnly: displayMark.HoverOnly, summary: displayMark.Summary)
                    with { Origin = displayMark.Origin });
            }
            if (HealingDisplay.ServerRate(sp.HealingRate, sp.TalentDisplayMarks.Values) is { } healingDisplay
                && BattleDisplayOptions.Enabled(mk, healingDisplay.Key))
            {
                vm.Badges.Add(BadgeVm.Mark(healingDisplay.Key, healingDisplay.Tip, healingDisplay.Count, summary: healingDisplay.Summary));
            }
        }
        if (showShadowBloodline && sp.PandoraShadowUnlocked)
        {
            string shadowTeam = PandoraShadowTeamText(sp, list, cat);
            vm.Badges.Add(BadgeVm.Mark("pandora_shadow", shadowTeam, hoverOnly: true, summary: shadowTeam));
        }
        vm.Badges = vm.Badges.Where(b => BattleDisplayOptions.Visible(mk, b.Key, b.HoverOnly)).OrderBy(b => b.Priority).ToList();
        if (vm.PortraitMark is { } portrait && !BattleDisplayOptions.Visible(mk, portrait.Key, portrait.HoverOnly)) vm.PortraitMark = null;
        if (vm.TalentMark is { } talent && !BattleDisplayOptions.Visible(mk, talent.Key, talent.HoverOnly)) vm.TalentMark = null;
        // 普通标记已按优先级排序。头像或血脉有单独标记时才合并，保持同优先级的原始顺序。
        IReadOnlyList<BadgeVm> orderedMarks = vm.PortraitMark is null && vm.TalentMark is null
            ? vm.Badges : vm.AllMarks.OrderBy(b => b.Priority).ToArray();
        var summaryMarks = orderedMarks.Where(b => CompactMarkText.IncludeInSummary(b.Key) || b.Key == HealingBlockMechanics.Icon);
        string resourceSummary = CompactMarkText.ForSummary(null, vm.TalentResourceTip);
        vm.MarkSummary = CompactMarkText.JoinSummary(summaryMarks
            .Select(b => CompactMarkText.ForSummary(b.Key, b.Tip.Length > 0 ? b.Tip : b.Text, b.Count, b.Summary))
            .Append(resourceSummary));
        vm.TalentTip = BloodlineMarkTip(vm, orderedMarks, mk.MarkTalentResources
            ? ForumTalentEffects.Blood(m, mine, sp, cat) : "");
        if (sp.Id == 3425 && BattleDisplayOptions.Enabled(mk, FairytalePetals.Key))
            vm.TalentTip += ForumMarkTips.Adjacent(sp, list);
        vm.SummaryParts = summaryMarks
            .Where(b => b.Key != "frost_veil" || !vm.GuardSummary.Contains("防控", StringComparison.Ordinal))
            .Select(b => (BattleSummaryOrder.Category(b.Key, b.HoverOnly, sp.Id, b.Origin),
                BattleSummaryOrder.MarkText(b.Key, b.Tip.Length > 0 ? b.Tip : b.Text, b.Count, b.Summary)))
            .Prepend((BattleSummaryOrder.Guard, vm.GuardSummary))
            .Append((BattleSummaryOrder.Self, resourceSummary)).ToList();
        if (mk.MarkTalentResources && sp.BoarForm.HasValue && sp.Index == side.ActiveIndex
            && ForumTalentEffects.Form(sp) is { Length: > 0 } formName)
            vm.SummaryParts.Add((BattleSummaryOrder.Self, formName));
        if (harvests > 0 && BattleDisplayOptions.Enabled(mk, "bud_self"))
            vm.SummaryParts.Add((BattleSummaryOrder.Self, $"花蕾{harvests}朵"));
    }

    // 奶位高亮：只显示同一招的 PP 回复目标，墨菲斯的写生额外回 PP 可以另亮一只。
    // 按核定技能的选人顺序计算，只有回血 / 自身回 PP 的技能不产生奶位。
    private static void HighlightPpTargets(List<CardVm> cards, List<SpiritState> list, int naiActive)
    {
        int naiActiveCi = list.FindIndex(sp => sp.Index == naiActive);
        var activePet = naiActiveCi >= 0 ? list[naiActiveCi] : null;
        var healers = new List<(int Index, HealPlan Plan)>();
        for (int ci = 0; ci < cards.Count; ci++)
        {
            var sp = list[ci];
            if (sp.Died) continue;
            HealPlan? naiBest = null;
            for (int si = 0; si < sp.SkillIds.Length; si++)
            {
                var id = sp.SkillIds[si];
                if (id == 0) continue;
                int ppNow = sp.KnownPpAt(si) is byte pp ? pp : -1;
                int sketchTarget = -1;
                if (id == HealPolicy.DiaoLongRuHuaHun && BloodRules.HasAwakenedTalent(sp, CombatModel.MorpheusColorTalent))
                {
                    // 从后排换上时，存活的原出战宠会成为新写生目标。
                    int sketchSlot = sp.Index != naiActive && activePet is { Id: > 0, Hp: > 0 }
                        ? activePet.Index : sp.MorpheusSketchIndex;
                    if (sketchSlot > 0) sketchTarget = list.FindIndex(p => p.Index == sketchSlot);
                }
                var skPlan = HealPolicy.PpPlanFor(id, ppNow, sp.Index == naiActive && sp.ExtraPp, sketchTarget);
                if (skPlan.Scope != HealScope.Ally) continue;
                if (naiBest is null || (!naiBest.Value.Specific && skPlan.Specific)) naiBest = skPlan;
            }
            if (naiBest is { } naiPlan) healers.Add((ci, naiPlan));
        }
        if (healers.Count > 0)
        {
            var cands = new List<HealCandidate>(cards.Count);
            for (int ci = 0; ci < cards.Count; ci++)
            {
                var pet = list[ci];
                int rate = pet.HealingRate is > 0 ? pet.HealingRate.Value : 100;
                var marks = pet.TalentDisplayMarks.Values;
                int? flat = marks.Any(mark => mark.FlatHealingReduction)
                    ? ResourceHealingEvidence.FlatReduction(pet) : 0;
                bool blocked = marks.Any(mark => mark.Key == HealingBlockMechanics.Icon
                    && CompactMarkText.ConfirmedCount(mark.Count) is not null);
                cands.Add(new HealCandidate(ci, pet.HpPercent, pet.MaxHp, !pet.Died && pet.Hp > 0,
                    pet.Hp, rate, flat, blocked));
            }
            var (primary, extra) = HealPolicy.PickPpTargets(cands, healers, naiActiveCi);
            if (primary >= 0) cards[primary].Milk = true;
            if (extra >= 0) cards[extra].Milk = true;
        }
    }
}
