using System.Drawing;
using System.Text;
using Tianji.Core.Behavior;
using Tianji.Core.Combat;

namespace Tianji.UI;

public sealed partial class GameForm
{
    private static SpiritState? DancerOf(List<SpiritState> team) =>
        team.FirstOrDefault(x => RuleBook.Is(x, PassiveKind.Dance) && x.Hp > 0);

    private static int DanceSkillPp(SpiritState dancer)
    {
        int slot = Array.IndexOf(dancer.SkillIds, (ushort)3615);
        return dancer.KnownPpAt(slot) is byte pp ? pp : -1;
    }

    private static string StanceText(int pp) => pp switch
    {
        1 => "裁虹之姿：作用目标为敌方的技能之前召唤疾风天气 3 回合",
        2 => "烬羽之姿：下造成的威力伤害提升 20%",
        0 => "妙舞凝睇 PP 已耗尽（没有姿态；上场时 PP=0 免疫异常 2 回合）",
        _ => "妙舞凝睇 PP 未知",
    };

    private void AddDanceBadges(CardVm vm, SpiritState sp, bool mine, BattleState m)
    {
        var myTeam = m.MySpirits;
        var rivalTeam = m.RivalSpirits;
        var myDancer = DancerOf(myTeam);
        var rivalDancer = DancerOf(rivalTeam);

        // ① 这只是谁的舞伴（我方希柯莉的 / 对方希柯莉的；一只宠可能同时是两边的）
        foreach (var (dancer, dancerMine) in new[] { (myDancer, true), (rivalDancer, false) })
        {
            if (dancer is null || sp.Died) continue;
            var partners = m.PartnersOf(dancerMine);
            bool ownSide = dancerMine == mine;
            int pIdx = ownSide ? partners.Ally : partners.Enemy;
            if (pIdx == 0 || pIdx != sp.Index) continue;

            string who = (dancerMine ? "我方" : "对方") + "希柯莉";
            var tip = new System.Text.StringBuilder();
            string? count = null;
            System.Drawing.Color? countColor = null;
            if (ownSide)
            {
                // 己方舞伴：共舞 (3) —— 舞伴在场主动用威力技能后（希柯莉阵亡时不生效）
                bool talentUnpublished = !dancerMine && dancer.TalentId == 0;
                bool gongWu = BloodRules.HasAwakenedTalent(dancer, 102) || talentUnpublished;
                int pp = DanceSkillPp(dancer);
                tip.Append("舞伴（").Append(who).Append("的队友）");
                if (gongWu)
                {
                    tip.Append("\n共舞：舞伴下一次主动用威力技能后");
                    if (pp > 0)
                    {
                        int dmg = 60 + 10 * pp;
                        tip.Append("追加 ").Append(dmg).Append(" 点固伤（60+10×妙舞凝睇PP ").Append(pp)
                           .Append("），并删除妙舞凝睇 1PP");
                        count = dmg.ToString();
                        countColor = DanceAlly;
                    }
                    else if (pp == 0)
                    {
                        tip.Append("：妙舞凝睇回 2PP、其他技能回 1PP，希柯莉魔攻 +1");
                        count = "+";
                        countColor = DanceAlly;
                    }
                    else tip.Append("：妙舞凝睇 PP 未知，算不出");
                    if (talentUnpublished) tip.Append("\n（对方血脉看不到，按共舞推算）");
                }
                if (sp.DanceGift == 1) tip.Append("\n裁虹之姿退场赠礼：护盾 100（受击后视为用掉）");
                else if (sp.DanceGift == 2) tip.Append("\n烬羽之姿退场赠礼：首次造成的伤害 +20 威力");
            }
            else
            {
                // 敌方舞伴：被希柯莉连点 3 次标记
                tip.Append("舞伴（被").Append(who).Append("标记）");
                tip.Append("\n旋裳卷星：场上对手已是舞伴时，对手有异常 / 负面就把它驱逐下场（每次在场 1 次）");
                tip.Append("\n裁虹篝影 / 烬羽谢幕：对它额外造成按舞伴属性计算的固伤");
                count = "3/3";
                countColor = DanceFoe;
            }
            tip.Append("\n己方和敌方各可有一名舞伴。换下保留，同侧新舞伴接替旧舞伴，阵亡后解除。");
            vm.Badges.Add(BadgeVm.Mark("dance", "舞伴 · " + who, count, countColor, tip.ToString())
                with { Origin = ownSide ? MarkOrigin.Ally : MarkOrigin.Enemy });
        }

        // ② 敌方：希柯莉已经对它用了几次（满 3 次成舞伴）—— 只在 1~2 次时画，灰色数字
        var enemyDancer = mine ? rivalDancer : myDancer;
        if (enemyDancer is not null && !sp.Died)
        {
            var hits = mine ? m.RivalDanceHits : m.MyDanceHits;
            bool already = m.PartnersOf(!mine).Enemy == sp.Index;
            if (!already && hits.TryGetValue(sp.Index, out var n) && n > 0)
                vm.Badges.Add(BadgeVm.Mark("dance", "舞伴进度", $"{n}/3", DanceDim,
                    $"{(mine ? "对方" : "我方")}希柯莉已对它用了 {n}/3 次对敌技能。\n满 3 次成为舞伴，未满时任一方换下都会清零。") with { Origin = MarkOrigin.Enemy });
        }

        // ③ 希柯莉自己：姿态（数字 = 妙舞凝睇 PP）+ 舞伴是谁 + 各目标进度
        if (!sp.Died && RuleBook.Is(sp, PassiveKind.Dance))
        {
            int pp = DanceSkillPp(sp);
            var partners = m.PartnersOf(mine);
            var tip = new System.Text.StringBuilder(StanceText(pp));
            var names = new List<string>(2);
            foreach (bool ally in new[] { true, false })
            {
                int pIdx = ally ? partners.Ally : partners.Enemy;
                if (pIdx == 0) continue;
                var team = mine == ally ? myTeam : rivalTeam;
                var partner = team.FirstOrDefault(x => x.Index == pIdx);
                string pname = partner is null ? "#" + pIdx : (_battle?.Catalog?.Spirit(partner.Id)?.Name ?? ("#" + partner.Id));
                names.Add((ally ? "己方 " : "敌方 ") + pname);
            }
            if (names.Count == 0) tip.Append("\n当前没有舞伴");
            else tip.Append("\n当前舞伴：").Append(string.Join("、", names));
            var myHits = mine ? m.MyDanceHits : m.RivalDanceHits;
            var foes = mine ? rivalTeam : myTeam;
            var prog = myHits.Where(kv => kv.Value > 0).Select(kv =>
            {
                var f = foes.FirstOrDefault(x => x.Index == kv.Key);
                return (f is null ? "#" + kv.Key : (_battle?.Catalog?.Spirit(f.Id)?.Name ?? "#" + f.Id)) + " " + kv.Value + "/3";
            }).ToList();
            if (prog.Count > 0) tip.Append("\n成为舞伴进度：").Append(string.Join("，", prog));
            if (BloodRules.HasAwakenedTalent(sp, 102) || (sp.TalentId == 0 && !mine))
                tip.Append("\n共舞：裁虹之姿退场 → 舞伴护盾 100；烬羽之姿退场 → 舞伴首次伤害 +20 威力");
            string key = pp == 1 ? "caihong" : pp == 2 ? "jinyu" : "dance";
            string label = pp == 1 ? "裁虹之姿" : pp == 2 ? "烬羽之姿" : "希柯莉";
            vm.Badges.Add(BadgeVm.Mark(key, label, pp >= 0 ? pp.ToString() : null, null, tip.ToString(), hoverOnly: true));
        }
    }

    /// <summary>鏖斗相邻（队伍位 ±1）里已阵亡的个数。</summary>
    private static int KsAdjacentDead(SpiritState sp, List<SpiritState> side) =>
        side.Count(x => (x.Index == sp.Index - 1 || x.Index == sp.Index + 1) && x.Died);

    private static int KsAdjacentAlive(SpiritState sp, List<SpiritState> side) =>
        side.Count(x => (x.Index == sp.Index - 1 || x.Index == sp.Index + 1) && !x.Died && x.MaxHp > 0);

    /// <summary>斗气悬停：按官方说明把当前能算的数都算出来。</summary>
    private static string KuangShiDouQiTip(SpiritState sp, List<SpiritState> side)
    {
        int dead = KsAdjacentDead(sp, side), alive = KsAdjacentAlive(sp, side);
        double bonus = 10 * dead + sp.DouQi * 0.3;
        var t = $"斗气 {sp.DouQi}/100\n威力伤害 +{bonus:0.#}%（10×相邻阵亡 {dead} + 斗气×0.3）\n" +
                $"受到威力伤害：相邻存活 {alive} 只各吃 50 固伤，斗气 +{10 * alive}\n" +
                $"下场消耗一半（-{sp.DouQi / 2}）";
        if (sp.DouQi >= 100) t += "\n已满 100：凌阵躐敌会召唤沃土环境 4 回合";
        return t;
    }

    /// <summary>白堕悬停。</summary>
    private static string KuangShiBaiDuoTip(SpiritState sp)
    {
        var t = $"白堕 {sp.BaiDuo}/5\n每次使用技能回复 {sp.BaiDuo} 精力\n" +
                "新目标 +1｜对手阵亡 +2｜相邻队友被固伤打死 +2｜白堕≤1 时变化技能 +1";
        if (sp.BaiDuo >= 2) t += "\n≥2：回 PP 的变化技能会多消耗 1 层，额外回复目标技能 1PP";
        if (sp.BaiDuo >= 5) t += "\n已满 5：胁天怼灵消耗 2 层，禁锢对手 2 回合";
        if (sp.KsEntryUses > 0) t += $"\n上场减伤还剩 {sp.KsEntryUses} 次主动技能后解除";
        return t;
    }

    /// <summary>锁定强化悬停（照 VideoCombatProcessConverter.setIntensifyByIndex：255 = 全部，否则按位列出）。</summary>
    private static string IntensifyLockTip(byte mask)
    {
        if (mask == 255) return "锁定强化：所有能力等级都无法提升";
        string[] n = { "物攻", "物防", "魔攻", "魔防", "速度", "命中", "闪避", "暴击" };
        var parts = new List<string>();
        for (int i = 0; i < 8; i++) if ((mask >> i & 1) == 1) parts.Add(n[i]);
        return "锁定强化：" + string.Join("、", parts) + " 无法提升";
    }

    /// <summary>免疫异常悬停（照 setImbuffByIndex：bit15 或 8191 = 全部）。</summary>
    private static string ImmuneStatusTip(ushort mask)
    {
        if ((mask >> 15 & 1) == 1 || mask == 8191) return "免疫异常：所有异常状态";
        var parts = new List<string>();
        for (byte i = 0; i < 13; i++) if ((mask >> i & 1) == 1) parts.Add(BuffName((byte)(i + 1)));
        return "免疫异常：" + string.Join("、", parts);
    }

    private static string StageText(int[] st)
    {
        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < st.Length && i < StageNames.Length; i++)
        {
            if (st[i] == 0) continue;
            if (sb.Length > 0) sb.Append(' ');
            sb.Append(StageNames[i]).Append(st[i] > 0 ? "+" : "").Append(st[i]);
        }
        return sb.ToString();
    }

    /// <summary>异常状态表（VideoCombatProcessConverter.as:173，buffId 从 1 开始）。</summary>
    private static string BuffName(byte id) => id switch
    {
        1 => "睡眠",
        2 => "麻醉",
        3 => "烧伤",
        4 => "冰冻",
        5 => "中毒",
        6 => "剧毒",
        7 => "混乱",
        8 => "恐惧",
        9 => "寄生",
        10 => "诅咒",
        11 => "迷惑",
        12 => "恶梦",
        13 => "束缚",
        _ => "",
    };

    private static string? StatusKey(byte id) => id switch
    {
        1 => "status_sleep",
        2 => "status_paralysis",
        3 => "status_burn",
        4 => "status_freeze",
        5 => "status_poison",
        6 => "status_toxic",
        7 => "status_confusion",
        8 => "status_fear",
        9 => "status_parasite",
        10 => "status_curse",
        11 => "status_charm",
        12 => "status_nightmare",
        13 => "status_bind",
        _ => null,
    };

    private static string? StatusIcon(byte id) => StatusKey(id) is { } key ? MarkIcons.PathOf(key) : null;

    /// <summary>血脉表（客户端数据顺序：亲密/不弃/形影/灵犀/友好/初始，帧里是 1-based）。</summary>
    private static string BloodlineName(byte aff) => aff switch
    {
        1 => "亲密",
        2 => "不弃",
        3 => "形影",
        4 => "灵犀",
        5 => "友好",
        6 => "初始",
        _ => "",
    };

    private static string BloodlineMarkTip(CardVm vm, IReadOnlyList<BadgeVm> orderedMarks, string forumEffect)
    {
        string summary = vm.MarkSummary;
        if (forumEffect.Length > 0)
            summary = summary is "" or "暂无标记" ? forumEffect.TrimStart() : summary + forumEffect;
        string note = BloodlineIconPolicy.Note(vm.BloodlineState);
        if (vm.TalentId != 0 || vm.BloodlineState == BloodlineIconState.Unpublished && vm.TalentIds.Length > 0)
            note = TalentPolicy.MultiTip(vm.TalentIds, id => Codex.TalentDesc(id)?.Name, vm.TalentId != 0) + "\n" + note;
        if (note.Length > 0) summary = note + "\n\n" + summary;
        string detail = "";
        var seenDetail = new HashSet<string>(StringComparer.Ordinal);
        foreach (var badge in orderedMarks)
        {
            // 自身资源/HoverOnly 标记的全部说明都进血脉悬停；不能只保留少数白名单，
            // 否则其它血脉（望月、怒火、演算、海势等）只剩摘要、没有详细数值。
            bool include = badge.HoverOnly || badge.Key == YoulingMechanics.MarkKey || badge.Key is
                ("frost_entry" or "frost_ice" or "frost_veil" or "frost_pact" or "frost_sword_edge"
                    or "frost_sword_intent" or "frost_chain" or "frost_sword_qi" or "salem" or "xuanlv");
            if (!include) continue;
            string line = CompactMarkText.ConfirmedTooltip(badge.Tip, badge.Key);
            if (line.Length == 0 || line == summary || !seenDetail.Add(line)) continue;
            detail += (detail.Length > 0 ? "\n" : "") + line;
        }
        if (detail.Length > 0) return summary.Length > 0 ? summary + "\n\n" + detail : detail;
        return summary.Length > 0 ? summary : "暂无标记";
    }

    private static string PandoraShadowTeamText(SpiritState owner, IEnumerable<SpiritState> team, CombatCatalog? catalog)
    {
        var names = team.Where(sp => sp.Index != owner.Index && sp.PandoraShadow).OrderBy(sp => sp.Index)
            .Select(sp => (catalog?.Spirit(sp.Id)?.Name ?? sp.Id.ToString()) + (sp.Died ? "（已阵亡）" : ""));
        string list = string.Join("，", names);
        return "厄影队友：" + (list.Length > 0 ? list : "无");
    }

    private static string ActiveMarkText(string side, CardVm? vm)
    {
        if (vm is null) return "";
        string summary = BattleSummaryOrder.Join(vm.SummaryParts, Program.Config.BattleSummaryOrder, Program.Config.BattleSummaryVisibility);
        if (vm.TimeWheel is { Display: { } wheelValue, BonusText: { Length: > 0 } bonus })
            summary = summary.Replace("时轮值:" + wheelValue, "时轮值:" + wheelValue + " "
                + bonus.Replace("威力", "", StringComparison.Ordinal).Replace(" · ", " / ", StringComparison.Ordinal), StringComparison.Ordinal);
        return side + " · #" + vm.SlotIndex + " " + vm.PetName + "\n" + (summary.Length > 0 ? summary : "暂无标记");
    }
}
