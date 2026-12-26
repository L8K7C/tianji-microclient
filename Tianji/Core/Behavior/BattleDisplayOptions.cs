using Tianji.Core.Combat;

namespace Tianji.Core.Behavior;

// Resources保留为旧回归源的同义名，不作为第五个分类入口。
internal enum BattleDisplayCategory { All, Broadcast, OriginalIcons, Counters, Bloodline, Resources = Bloodline }

internal sealed record BattleDisplayOption(string Id, string Name, BattleDisplayCategory Category, string Tip,
    Func<AppConfig, bool> Read, Action<AppConfig, bool> Write, params string[] Keys);

/// <summary>战斗显示清单：设置页、筛选和标记过滤共用；只读展示状态，不修改战斗计数。</summary>
internal static class BattleDisplayOptions
{
    /// <summary>兼容旧回归源；当前面板按实际字高滚动，不按此常量分页。</summary>
    internal const int PageSize = 16;

    internal static readonly BattleDisplayCategory[] Categories =
        { BattleDisplayCategory.Broadcast, BattleDisplayCategory.OriginalIcons, BattleDisplayCategory.Counters, BattleDisplayCategory.Bloodline };
    internal static readonly IReadOnlyList<BattleDisplayOption> Items = Build();
    private static readonly IReadOnlyDictionary<string, BattleDisplayOption> ByKey = Items
        .SelectMany(item => item.Keys.Select(key => (key, item))).ToDictionary(x => x.key, x => x.item, StringComparer.Ordinal);
    internal static string CategoryName(BattleDisplayCategory category) => category switch
    {
        BattleDisplayCategory.Broadcast => "战斗播报", BattleDisplayCategory.OriginalIcons => "通用图标",
        BattleDisplayCategory.Counters => "天机计数", BattleDisplayCategory.Bloodline => "血脉标记", _ => "全部显示",
    };
    internal static BattleDisplayOption? ForKey(string? key) => key is not null && ByKey.TryGetValue(key, out var item) ? item : null;
    internal static bool Enabled(AppConfig cfg, string key) => IsStatusIcon(key) ? StatusEnabled(cfg,key)
        : ForKey(key)?.Read(cfg) ?? cfg.MarkTalentResources;
    private static bool IsStatusIcon(string? key)=>BattleMarkGroups.IsPortraitStatusGroup(BattleMarkGroups.GroupOf(key));
    private static bool StatusEnabled(AppConfig cfg,string key)
    {
        // 分类更名不重置旧开关：烧伤/恶梦原来依赖Other，首次显式选择新组后才按九/四项控制。
        bool wasControl=key is "status_sleep" or "status_paralysis" or "status_freeze" or "status_confusion"
            or "status_fear" or "status_charm" or "status_bind";
        bool legacy=wasControl?(cfg.MarkControlStatus??cfg.MarkStatus):(cfg.MarkOtherStatus??cfg.MarkStatus);
        return Enabled(cfg,BattleMarkGroups.GroupOf(key)=="control"?"control_status":"other_status",legacy);
    }
    private static bool StatusGroupEnabled(AppConfig cfg,string group)=>BattleMarkGroups.FixedKeys(group).All(k=>StatusEnabled(cfg,k));
    // 同名旧图标可代表本宠资源或目标效果；仅区分设置/排序身份，不改图标和结算记录。
    internal static string? DisplayKey(string? key, bool hoverOnly) => !hoverOnly ? key : key switch
    {
        "qingfu" => "qingfu_self", "dance" => "dance_self", "pandora_shadow" => "pandora_shadow_team", _ => key,
    };
    internal static bool Visible(AppConfig cfg, string? key, bool hoverOnly)
    {
        // 登场保护已在生成处按物种读取旧开关；汇总时不能再套一次血脉总开关。
        // 有显式设置时仍优先使用该设置。
        if (key == "entry_immunity") return Enabled(cfg, key, cfg.MarkTalentResources || cfg.MarkKuangShi);
        if (key is not null && IsStatusIcon(key)) return StatusEnabled(cfg,key);
        return ForKey(DisplayKey(key, hoverOnly))?.Read(cfg) ?? true;
    }
    // 登场保护旧版按物种分别依赖斗气/血脉资源；未选择时保留该来源的旧默认值。
    internal static bool Enabled(AppConfig cfg, string key, bool legacyDefault)
    {
        return cfg.BattleDisplayMarks is { } overrides && overrides.TryGetValue(key, out bool value) ? value : legacyDefault;
    }
    internal static BattleReportContent ReportContent(AppConfig cfg)
    {
        var content = BattleReportContent.None;
        if (cfg.MarkHits) content |= BattleReportContent.Count;
        if (Enabled(cfg, "implicit_broadcast", true)) content |= BattleReportContent.Implicit;
        if (Enabled(cfg, "defeat_broadcast", true)) content |= BattleReportContent.Defeat;
        if (Enabled(cfg, "skill_blind_broadcast", true)) content |= BattleReportContent.SkillBlind;
        if (Enabled(cfg, "status_broadcast", true)) content |= BattleReportContent.Status;
        if (cfg.IsStuckMonitor) content |= BattleReportContent.Delay;
        return content;
    }
    internal static bool ShowReportSummary(AppConfig cfg, bool mine) =>
        Enabled(cfg, mine ? "my_report_summary" : "rival_report_summary", true);
    internal static TalentDisplayMark? DisplayMark(AppConfig cfg, TalentDisplayMark mark, bool serverRateKnown)
    {
        if (mark.Key is "status_extra_pp" or HealingRateWindowMechanics.Key || mark.HealingPreviewHidden
            || mark.HiddenByHealingRate(serverRateKnown)) return null;
        var display = HealingDisplay.Marker(mark);
        return Enabled(cfg, display.Key) ? display : null;
    }
    internal static BattleDisplayOption[] Filter(BattleDisplayCategory category, string? query)
    {
        string[] terms = (query ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return Items.Where(item => (category == BattleDisplayCategory.All || item.Category == category)
            && terms.All(term => (item.Name + " " + item.Tip + " " + CategoryName(item.Category))
                .Contains(term, StringComparison.OrdinalIgnoreCase))).ToArray();
    }
    private static IReadOnlyList<BattleDisplayOption> Build()
    {
        var list = new List<BattleDisplayOption>();
        void Legacy(string id, string name, BattleDisplayCategory group, string tip, Func<AppConfig, bool> read,
            Action<AppConfig, bool> write, params string[] keys) => list.Add(new(id, name, group, tip, read, write, keys));
        void Split(string id, string name, BattleDisplayCategory group, string tip, Func<AppConfig, bool> legacy, params string[] keys) =>
            list.Add(new(id, name, group, tip, cfg => Enabled(cfg, id, legacy(cfg)),
                (cfg, on) => (cfg.BattleDisplayMarks ??= new(StringComparer.Ordinal))[id] = on, keys));
        void Mark(string key, string name, BattleDisplayCategory group, string tip, params string[] aliases)
        {
            list.Add(new(key, name, group, tip,
                cfg => Enabled(cfg, key, cfg.MarkTalentResources),
                (cfg, on) => (cfg.BattleDisplayMarks ??= new(StringComparer.Ordinal))[key] = on,
                new[] { key }.Concat(aliases).ToArray()));
        }
        const BattleDisplayCategory B = BattleDisplayCategory.Broadcast, S = BattleDisplayCategory.OriginalIcons,
            P = BattleDisplayCategory.Counters, T = BattleDisplayCategory.Counters, R = BattleDisplayCategory.Bloodline;

        Legacy("hit_broadcast", "连段计数", B, "显示带出的连段和主动技能的连段回合数。", c => c.MarkHits, (c,v) => c.MarkHits=v);
        Split("implicit_broadcast", "隐式结算", B, "显示防控、虚弱、减疗等效果的隐式结算行。", _ => true);
        Split("defeat_broadcast", "阵亡播报", B, "显示我方和对方宠物的战败提示。", _ => true);
        Split("my_report_summary", "我方摘要", B, "显示战斗播报顶部的我方当前宠物摘要。", _ => true);
        Legacy("delay_broadcast", "卡秒检测", B, "逐回合检测卡秒，显示等待结算、卡秒提醒与本局累计。", c => c.IsStuckMonitor,
            (c,v) => c.IsStuckMonitor = v);
        Split("skill_blind_broadcast", "抓瞎提示", B, "显示抓瞎剩余次数和解除提示。", _ => true);
        Split("status_broadcast", "异常提醒", B, "显示双方宠物的异常施加、生效、解除和登场携带提示。", _ => true);
        Split("rival_report_summary", "对方摘要", B, "显示战斗播报顶部的对方当前宠物摘要。", _ => true);
        Legacy("stages", BattleMarkGroups.Name("stages"), S, "攻击、防御、魔攻、魔防、速度、命中、闪避、暴击的正负强化等级；锁强单独设置。", c => c.MarkStages, (c,v) => c.MarkStages=v,
            "stat_atk","stat_def","stat_spa","stat_spd","stat_spe","stat_hit","stat_eva","stat_crit");
        Split("suoqiang", BattleMarkGroups.Name("stage_lock"), S, "强化等级被锁定；独立于强化图标，默认排在免疫异常之前。", c=>c.MarkStages,"suoqiang");
        Split("control_status", BattleMarkGroups.Name("control"), S, "睡眠、麻醉、冰冻、混乱、恐惧、迷惑、束缚、烧伤、恶梦；未全选时仍保留已开启的异常，勾选后统一显示本组。", c=>StatusGroupEnabled(c,"control"),
            BattleMarkGroups.FixedKeys("control"));
        Split("other_status", BattleMarkGroups.Name("damage"), S, "中毒、剧毒、寄生、诅咒。", c=>StatusGroupEnabled(c,"damage"),
            BattleMarkGroups.FixedKeys("damage"));
        Legacy("skill_blind", "抓瞎次数", T, "技能名上的抓瞎剩余使用次数与技能悬停。", c => Enabled(c,"skill_blind",true),
            (c,v) => (c.BattleDisplayMarks ??= new(StringComparer.Ordinal))["skill_blind"]=v,"skill_blind");
        Legacy("immune_status", BattleMarkGroups.Name("immune"), S, "服务端确认的异常免疫及其范围。", c => c.MarkImmuneStatus ?? c.MarkStatus, (c,v) => c.MarkImmuneStatus=v,"status_immune");
        Legacy("immune_debuff", BattleMarkGroups.Name("debuff"), S, "免疫负面强化。", c => c.MarkImmuneDebuff ?? c.MarkStatus, (c,v) => c.MarkImmuneDebuff=v,"status_immune_debuff");
        Legacy("immune_expel", BattleMarkGroups.Name("expel"), S, "免疫强制换宠。", c => c.MarkImmuneExpel ?? c.MarkStatus, (c,v) => c.MarkImmuneExpel=v,"status_immune_expel");
        Legacy("extra_pp", BattleMarkGroups.Name("extra_pp"), S, "额外PP消耗及水流镜等来源。", c => c.MarkExtraPp ?? c.MarkStatus, (c,v) => c.MarkExtraPp=v,"status_extra_pp");
        Legacy("shield", BattleMarkGroups.Name("shield"), S, "服务端护盾值。", c => c.MarkShield ?? c.MarkStatus, (c,v) => c.MarkShield=v,"status_shield");
        Legacy("guard_readout", "防控读数", P, "战况与播报顶部的防控时长、免疫范围。", c => c.MarkGuardReadouts ?? c.MarkGuard, (c,v) => c.MarkGuardReadouts=v);
        Legacy("healing_block", "禁疗", S, "增疗减疗：独立禁疗图标与来源期限；不影响百分比或定额减疗。", c => c.MarkHealingBlock, (c,v) => c.MarkHealingBlock=v,"healing_block");
        Mark("healing_down", "定额减疗", S, "增疗减疗：平波鹤唳、刻笔、漂沦、擎琼引雪等定额减疗与预告。", "pandora_healing_flat");
        Mark("healing_rate_down", "百分比减疗", S, "增疗减疗：服务端回复系数及日月齐光等技能减疗来源。", "healing_rate_window");
        Mark("healing_rate_up", "增疗", S, "增疗减疗：服务端确认的精力回复增幅。");
        Mark("healing_invert", "回血倒置", S, "增疗减疗：魂链囚魂敛雾、时光交错等回复倒置；与禁疗分别控制。");
        Mark("guard_permanent", "永久免疫", P, "永久防控、七控免疫及未确认的永久免疫窗口。");
        Split("entry_immunity", "登场保护", P, "鏖斗、流光转瞬的剩余主动次数与本回合免控；未单独选择时保留旧物种开关。",
            c => c.MarkTalentResources || c.MarkKuangShi, "entry_immunity");
        Legacy("naiwei", "奶位高亮", T, "双鱼、白狐、踏云蹦影、美狄亚、墨菲斯的场下PP回复目标。", c=>c.MarkNaiWei,(c,v)=>c.MarkNaiWei=v,"milk");
        Mark("a101_guard", "暴走免疫", P, "A101暴走形态的免疫计时说明。");

        foreach (var mark in PetMarkDefinition.All)
            Mark(mark.Key, mark.Name, mark.SelfResource ? R : T, mark.Description);

        Split("heaven_fire", "天火印记", T, "朱雀挂在目标上的天火。", c=>c.MarkHeavenFire,"heaven_fire");
        Split("fire_feathers", "火羽印记", R, "朱雀自身火羽资源。", c=>c.MarkHeavenFire,"fire_feathers");
        Split("dance", "舞伴与进度", T, "希柯莉的目标舞伴、被标记进度。", c=>c.MarkDance,"dance");
        Split("xiaoyu_outfit", "小玉搭配", T, "在被搭配的宠物上显示帽子、衣裳和鞋子。换下保留。",
            c => c.MarkTalentResources, XiaoyuOutfitMarks.Hat, XiaoyuOutfitMarks.Coat, XiaoyuOutfitMarks.Shoes);
        Split("dance_self", "裁虹与烬羽", R, "希柯莉自身姿态、舞伴记录与进度。", c=>c.MarkDance,"dance_self","caihong","jinyu");
        Split("demon", "魔障", T, "武圣给目标挂上的魔障。", c=>c.MarkDemon,"demon");
        Split("demon_energy", "魔能", R, "潘多拉自身魔能。", c=>c.MarkDemon,"demon_energy");
        Split("pandora_shadow", "厄影印记", T, "潘多拉挂到队友上的厄影。", c=>c.MarkDemon,"pandora_shadow");
        Split("pandora_shadow_team", "厄影队友", R, "潘多拉自身血脉摘要里的厄影队友记录。", c=>c.MarkDemon,"pandora_shadow_team");
        Split("orpheus", "音阶与协奏", T, "俄尔普斯目标音阶、协奏。", c=>c.MarkOrpheus,"orpheus_scale","orpheus_concerto");
        Split("orpheus_self", "移调与转调", R, "俄尔普斯自身血脉形态。", c=>c.MarkOrpheus,"yidiao","zhuandiao");
        Legacy("layer", "层岚", T, "层岚风切目标叠层。", c=>c.MarkLayer,(c,v)=>c.MarkLayer=v,"layer");
        Split("qingfu", "青蚨", T, "赑瑞玄龟给目标挂上的青蚨层数。", c=>c.MarkQingFu,"qingfu");
        Split("qingfu_self", "鬻财回收", R, "赑瑞玄龟自身回收记录。", c=>c.MarkQingFu,"qingfu_self");
        Split("salem", "歌曲与旋律", R, "塞勒姆自身歌曲和旋律。", c=>c.MarkSalem,"salem","xuanlv");
        Split("charm", "魅惑", T, "塞勒姆的目标魅惑。", c=>c.MarkSalem,"charm");
        Mark("crane_hunt", "狩猎印记", T, "猎手血脉及相关技能施加在目标上的狩猎。");
        Mark("ice_mark", "冰雪印记", T, "超大双筒丁丁施加在目标上的冰雪。");
        Mark("rewound", "回溯印记", T, "艾莉丝贝斯：已被回溯及回溯预告。");
        Mark("time_weather", "天气压缩", T, "羲轮悬斡：目标召唤天气的回合压缩。");
        Mark("time_departure", "易伤", T, "光狐（振晷缓时/回溯）与螣岚（暗殒灭）挂在目标上的易伤：亡语易伤为所有伤害，威力易伤只影响威力伤害。");
        Mark("bright_light", "明光印记", T, "钧霆奥德诺施加在目标上的明光。");
        Mark("spirit_lure", "灵引", T, "螣岚的灵引目标标记与层数。");
        Mark(PurpleDustMechanics.Key, "幽鳞紫尘", T, "虫王、流萤蝶后、盛夏蝶后、锦绣蝶后所用技能的目标层数，受术宠物换下清除。");
        Mark(TimedTargetMechanics.FirelightIcon, "火光印记", T, "火光易伤与火光治愈，以最后挂在目标身上的印记为准。");
        Mark(TimedTargetMechanics.GuardianIcon, "守护印记", T, "守护光环所读的灵蛇一击、雷霆爆捶与不败十字剑目标印记。");
        Mark(TimedTargetMechanics.MilkConfusionIcon, "柴影奶光印记", T, "柴影奶光挂在对手身上的混乱印记，受术宠物换下时清除。");
        Mark(TimedTargetMechanics.FireDanceIcon, "火舞", T, "艾瑟丽贝施加在对手身上的火舞层数，目标换下或阵亡时清除。");
        Mark(TimedTargetMechanics.FuyingIcon, "浮映", T, "浮光映月或泓澄映宇施加给对手的浮映标记。");
        Mark(TimedTargetMechanics.FormationIcon, "轮回法阵", T, "破启幽王用凝灵击和永夜临叠加在对手身上的法阵。");
        Mark(TimedTargetMechanics.IllusionIcon, "虚幻", T, "千脉玄虚首段赋予双方场上宠物的三回合标记。");
        Mark(TimedTargetMechanics.HatredIcon, "仇恨", T, "星月吟留在原目标身上的仇恨标记。");
        Mark(TimedTargetMechanics.GarbleIcon, "乱码", T, "眠境艾拉每段乱码连袭给实际对手叠加的乱码。");
        Mark(TimedTargetMechanics.ElectronIcon, "电子", T, "超强水晶巨人赋予对手的电子及其期限。");
        Mark("morpheus_color", "着色", T, "墨菲斯：着色目标与记录属性。");
        Mark("morpheus_sketch", "写生", T, "墨菲斯：己方存活队友上的写生。");
        Mark("soul_ghost", "魂链幽魂", T, "瑟雷纳斯：链接目标上的幽魂。");
        Mark("ileana_lock", "锁定目标", T, "伊莱娜三生类技能的锁定身份；与强化锁定分别显示。");
        Mark("slaughter_shadow", "撕裂（戮影）", T, "戮影龙皇的杀戮律动施加的撕裂印记。");
        Mark("phoenix_link", "昏镜链接", T, "双凤镜影：链接对象、回复降低与伤害转移。");

        Legacy("ruin_qi", "墟之气", R, "煌明火王：墟之气层数。", c=>c.MarkRuinQi,(c,v)=>c.MarkRuinQi=v,"ruin_qi");
        Legacy("medea", "遗音与化奶", R, "美狄亚：遗音资源、反噬与化奶信息。", c=>c.MarkMedea,(c,v)=>c.MarkMedea=v,"medea");
        Legacy("yinyang", "阴阳", R, "游侠：阳与阴资源。", c=>c.MarkYinYang,(c,v)=>c.MarkYinYang=v,"yinyang");
        Split("kuangshi", "斗气与白堕", R, "狂狮/鏖斗自身斗气和白堕。", c=>c.MarkKuangShi,"douqi","baiduo");
        Split("seal", "禁锢", T, "鏖斗挂给目标的禁锢。", c=>c.MarkKuangShi,"seal");
        Split("youhun", "游魂", T, "鏖斗固伤击倒相邻队友后赋予的游魂。", c=>c.MarkKuangShi,"youhun");
        Split("linglu", "灵露", T, "泷景施加灵芽后，目标主动出招累积的灵露。", c=>c.MarkLingYa,"linglu");
        Split("lingya", "灵能与灵芽", R, "泷景自身灵能、已触发灵芽标志与累计强化。", c=>c.MarkLingYa,"lingneng","lingneng_count","lingya");
        Legacy("zhanye", "斩业之力", R, "武圣：斩业、行动、抵抗与受克制进度。", c=>c.MarkZhanYe,(c,v)=>c.MarkZhanYe=v,"zhanye");
        Split("gangqi", "自身罡气", R, "巴哈姆特自身罡气及彻甲/寸劲。", c=>c.MarkGangQi,"gangqi");
        Split("gangqi_target", "打入罡气", T, "被巴哈姆特打入目标的罡气。", c=>c.MarkGangQi,"gangqi_b","gangqi_b_2");
        Legacy("equation", "属性方程", R, "御械女帝：火力与能源倾泻修正。", c=>c.MarkEquation,(c,v)=>c.MarkEquation=v,"equation");
        Split("bud", "滋养层数", T, "弥迹辛西娅在目标身上留下的滋养层数和已采撷状态。", c=>c.MarkBud,"bud","bud_2","bud_3","bud_done");
        Legacy("shiyuan", "噬元械龙", R, "圣湮伊莱娜：威力加成与技能悬停。", c=>c.MarkShiYuan,(c,v)=>c.MarkShiYuan=v,"shiyuan");
        Legacy("chongneng", "充能机甲", R, "噬元械龙：减伤/限伤形态与参数。", c=>c.MarkChongNeng,(c,v)=>c.MarkChongNeng=v,"chongneng");
        Mark("prison-flame/self", "原焰", R, "神煜修罗王：原焰标记、镇狱期限反校与增威。");
        Mark("panlong", "蟠龙攻防层", R, "战钺蟠龙：攻击/防御叠层、下次主动威力与减免。");
        Mark("panlong-seal", "蟠龙封印", R, "战钺蟠龙：封印√/×/未确认。");
        Mark("mirror_phoenix", "镜影与复起", R, "双凤：镜影资源、上限与复活次数。");
        Mark("time_wheel", "时轮与增幅", R, "爱丽赛亚：时轮值、进度条、迷境与裁光增幅。");
        Mark("crystal_state", "基态与激发态", R, "超强水晶巨人自身的状态与所持电子。");
        Mark("yak_rage", "怒火与焰影", R, "赤翼牦牛 火牛：怒火值、焰影与本次消费。");
        Mark("photography", "相纸与照片", R, "姝绒：相纸、完美照片、残影、满幅、茄子额外回合。");
        Mark("data_computation", "演算", R, "艾克斯菲特：演算与技能准备。");
        Mark("tiger_power", "功力", R, "黑小虎：功力层数，换下保留。");
        Mark("crane_resonance", "共鸣之势", R, "琴澜鸣鹤：共鸣和浮影增幅。");
        Mark(FairytalePetals.Key, "花瓣", R, "萝森米尔自身收藏的花瓣，重新登场时重置。");
        Mark(RedJadeEnergy.Key, "红玉能量", R, "炎蹄战驹的伴生红玉能量。");
        Mark(VeilBloodlineMarks.FogKey, "雾灵", R, "恶灵总长的避匿雾灵标记。");
        Mark(VeilBloodlineMarks.BladeKey, "仗剑", R, "恶灵总长的避匿仗剑标记。");
        Mark("youling", "游灵", R, "华魇萌少：游灵数量、首次技能姿态、下次主动强化和首次保命记录。");
        Mark("garuru_missiles", "导弹与战斧", R, "钢铁加鲁鲁兽：普通导弹、战斧导弹及主动耗弹兑换余数。");
        Mark("diana_eclipse", "月蚀", R, "戴安娜：玉凝期间受伤获得的月蚀及技能阈值，换下清除。");
        Mark("sea_fury", "怒气与战意", R, "海芙约忒：怒气、战意与候选范围。");
        Mark("twin_sonata", "冰晶", R, "超大双筒丁丁：冰晶与双筒奏鸣曲资源。");
        Mark("thunder_tail", "狐尾与雷鸣", R, "青钟翾狐：狐尾、通灵和雷鸣增幅。");
        Mark("jade_deer", "灵珏御光", R, "云举瑶鹿的灵气和增威。");
        Mark("morpheus_energy", "储能", R, "墨菲斯：储能层数与着色目标计数。");
        Mark("dragon_soul", "龙魂", R, "圣裁龙魂：龙魂层数、异常免疫消费。");
        Mark("time_rewind", "时光回溯", R, "艾莉丝贝斯：回溯次数与协律。");
        Mark("shadow_rewind", "暗影回溯", R, "赛诺拉斯：回溯次数、湮影与自身记录。");
        Mark("thunder_angel", "瑜华与天使", R, "钧霆奥德诺：瑜华、力天使与连续技能状态。");
        Mark("refraction", "光彩与折射", R, "伊里斯/伊莉斯：光彩、折射与增威。");
        Mark("moon_flux", "望月", R, "伊西希斯：望月、固伤层、回复与增威。");
        Mark("blood_inheritance", "血传与斩杀", R, "魔王：血之传承与当前目标斩杀线。");
        Mark("lies", "谎言", R, "织魇帅帅：谎言与假面剧幕资源。");
        Mark("sand_gold", "砂金", R, "安麦伦：砂金资源。");
        Mark("soul_chain", "魂链", R, "瑟雷纳斯：魂链、幽魂及自身记录。");
        Mark("satiety", "饱食度", R, "贪吃本性：饱食度、回复与巨口威力。");
        Mark("immortal_seals", "不灭之印", R, "神龙现首：不灭印记、复活及增伤。");
        Mark("feitian", "飞天", R, "圣女：飞天技能资源。");
        Mark("qiwu", "起舞", R, "翼虫：起舞层数与连续技能进度。");
        Split("bud_self", "花蕾", R, "弥迹辛西娅自身摘要中已采撷的花蕾朵数。", c=>c.MarkBud,"bud_self");
        return list.OrderBy(item => item.Id == XuanwuReversalMarks.Key).ToArray();
    }
}
