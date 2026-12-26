using Tianji.Core.Combat;

namespace Tianji.Core.Behavior;

internal sealed record BattleMarkOrderItem(string Key, string Name, BattleDisplayCategory Category, string Search)
{
    public string SourcePet => BattleMarkOrder.SourcePet(Key);
    // 排序页一行代表一种图标，舞伴、虚幻、镜链各自可能出现在不同来源的持有者身上。
    internal string? CounterSourceLabel => Category != BattleDisplayCategory.Counters ? null : Key switch
    {
        "earth_burst" or "star_dome" or "gravel" or "blood_hunt" or "lucifer_charm" or "night_lost"
            or "fox_flame" or "wing_flight" or "wing_void" or "shell_scar" or "vine_hook" or "sluggish"
            or "hera_root" or "pig_star" or "gear_lock" or "death_seal" or "lotus_burn" => "敌",
        "solar_brand" => "敌",
        "silk_web" => "敌",
        "silk_slow" => "敌",
        "dawn_scorch" => "敌",
        "grief_chain" => "敌",
        "orchid_seal" => "敌",
        "duet_law" => "敌",
        "white_daisy" => "敌",
        "blaze_seal" => "敌",
        "pitch_exposed" => "敌",
        "chord_tax" => "敌",
        "corrosion" => "敌",
        "butterfly" => "敌",
        "pox" => "敌",
        "magic_orbit" => "敌",
        "duel_trap" => "敌／自",
        "dance" => "敌／友",
        TimedTargetMechanics.IllusionIcon => "敌／自",
        "phoenix_link" => "敌／友／自",
        "pandora_shadow" => "友",
        "qingfu" or PurpleDustMechanics.Key or XuanwuReversalMarks.Key or TimedTargetMechanics.FirelightIcon
            or TimedTargetMechanics.GuardianIcon or TimedTargetMechanics.MilkConfusionIcon or TimedTargetMechanics.FireDanceIcon
            or TimedTargetMechanics.FormationIcon or TimedTargetMechanics.HatredIcon or TimedTargetMechanics.GarbleIcon
            or TimedTargetMechanics.ElectronIcon or "frost_sword_qi" => "敌",
        _ => BattleSummaryOrder.FixedTargetSource(Key) switch
        {
            BattleSummaryOrder.Enemy => "敌",
            BattleSummaryOrder.Ally => "友",
            _ => null,
        },
    };

    public override string ToString()
    {
        if (Category == BattleDisplayCategory.OriginalIcons)
            return Name + "  ·  " + BattleMarkGroups.NameForKey(Key);

        string sourcePet = SourcePet;
        string sourceSuffix = "·" + sourcePet;
        string markName = Name.EndsWith(sourceSuffix, StringComparison.Ordinal)
            ? Name[..^sourceSuffix.Length].TrimEnd()
            : Name;
        return CounterSourceLabel is { } side
            ? $"[{side}]{markName}·{sourcePet}"
            : markName + "  ·  " + sourcePet;
    }
}

/// <summary>玩家排序只改变呈现；未设置时完整保留既有默认优先级，未知项不会丢失。</summary>
internal static class BattleMarkOrder
{
    // 配置列表展示的是标记类型；通用状态可能由多只宠物施加，不伪造唯一来源。
    internal static string SourcePet(string key) => key switch
    {
        "heaven_fire" or "fire_feathers" => "灵瑞朱雀",
        "dance" or "dance_self" or "caihong" or "jinyu" => "希柯莉",
        "demon" or "zhanye" => "乾坤武圣",
        "demon_energy" or "pandora_shadow" or "pandora_shadow_team" => "厄影潘多拉",
        "orpheus_scale" or "orpheus_concerto" or "yidiao" or "zhuandiao" => "俄尔普斯",
        "qingfu" or "qingfu_self" => "赑瑞玄龟",
        "layer" => "凌羽圣翼王／光明孔雀女王／暗黑孔雀女王",
        "salem" or "xuanlv" or "charm" => "塞勒姆",
        "crane_hunt" => "猎手血脉／相关技能",
        "crane_resonance" => "琴澜鸣鹤",
        FairytalePetals.Key => "萝森米尔",
        RedJadeEnergy.Key => "炎蹄战驹",
        VeilBloodlineMarks.FogKey or VeilBloodlineMarks.BladeKey => "恶灵总长",
        "youling" => "华魇萌少",
        "garuru_missiles" => "钢铁加鲁鲁兽",
        "diana_eclipse" => "戴安娜",
        "ice_mark" or "twin_sonata" => "超大双筒丁丁",
        "rewound" or "time_rewind" => "艾莉丝贝斯",
        "time_weather" or "time_departure" => "艾莉丝贝斯",
        "bright_light" or "thunder_angel" => "钧霆奥德诺",
        "spirit_lure" => "螣岚",
        PurpleDustMechanics.Key => "虫王／流萤蝶后／盛夏蝶后／锦绣蝶后",
        TimedTargetMechanics.FirelightIcon => "治愈火娃／圣光火娃",
        TimedTargetMechanics.GuardianIcon => "妙尔尼／冈尼尔／雷瓦汀等",
        TimedTargetMechanics.MilkConfusionIcon => "倒牛奶柴可",
        TimedTargetMechanics.FireDanceIcon => "艾瑟丽贝",
        TimedTargetMechanics.FuyingIcon => "烁戟锡拉／蓝波法芙",
        TimedTargetMechanics.FormationIcon => "破启幽王",
        TimedTargetMechanics.IllusionIcon => "圣尊武王",
        TimedTargetMechanics.HatredIcon => "辉月土王",
        TimedTargetMechanics.GarbleIcon => "眠境艾拉",
        TimedTargetMechanics.ElectronIcon or "crystal_state" => "超强水晶巨人",
        "morpheus_color" or "morpheus_sketch" or "morpheus_energy" => "墨菲斯",
        "soul_ghost" or "soul_chain" => "瑟雷纳斯",
        "ileana_lock" or "shiyuan" => "圣湮伊莱娜", "chongneng" => "噬元械龙",
        "earth_burst" => "耀阳土王",
        "star_dome" => "镇煞玄武",
        "gravel" => "混沌石王",
        "blood_hunt" => "灵息帕尔／溯夜帕尔",
        "lucifer_charm" => "路西法",
        "night_lost" => "梦魇紫罗／华魇萌少",
        "fox_flame" => "钢铁加鲁鲁兽",
        "wing_flight" or "wing_void" => "蒂洛洛",
        "shell_scar" => "装甲瓢虫",
        "vine_hook" => "钩藤",
        "sluggish" => "吃猫鼠",
        "hera_root" => "赫拉",
        "pig_star" => "拢月猪星",
        "gear_lock" => "安德莉亚",
        "dark_team" => "伊冥",
        "light_next" => "协律迪莫",
        "duel_trap" => "圣萌王者",
        "death_seal" => "塔那托斯",
        "lotus_burn" => "业炎冥古龙",
        "bone_etch" => "遮天骨龙",
        "surge_tide" => "渚雷",
        "drum_thunder" => "轰鼓元帅",
        "drum_fire" => "轰鼓元帅",
        "quanta_blade" => "卡洛里",
        "solar_brand" => "炜煌雷诺",
        "silk_web" => "塞拉",
        "silk_slow" => "塞拉",
        "dawn_scorch" => "晨曦凯露儿",
        "grief_chain" => "谕灵王座",
        "orchid_seal" => "空谷",
        "duet_law" => "协律艾米",
        "white_daisy" => "隐逸",
        "dance_cover" => "赫斯提亚",
        "silk_thread" => "塞拉",
        "winter_power" => "冬至",
        "edict_count" => "谟玛乌图",
        "strategy_count" => "破东风孔明",
        "summer_seed" => "硕果格兰",
        "curse_entry" => "渡风",
        "ring_form" => "形影宝戒",
        "star_glint" => "幻象拉克丝",
        "duet_domain" => "协律迪莫",
        "dawn_mode" => "晨曦凯露儿",
        "rationality" => "诺格佩勒",
        "medea_backlash" => "美狄亚",
        "blaze_seal" => "豪炎战神／吉禄豪炎",
        "pitch_exposed" => "堇晶",
        "chord_tax" => "堇晶",
        "sun_sigil" => "阿波罗",
        "pearl_shell" => "嬉游",
        "order_sigil" => "判官弗兰克",
        "provocation" => "判官弗兰克",
        "pitch" => "堇晶",
        "chord" => "堇晶",
        "justice_power" => "白鸽侦探",
        "lotus_dew" => "荷裳仙灵",
        "lotus_relic" => "荷裳仙灵",
        "lotus_speed" => "荷裳仙灵",
        "candy" => "空灵糖心",
        "bomb_candy" => "空灵糖心",
        "festival" => "橙阳庆灵",
        "festival_next" => "橙阳庆灵",
        "festival_guard" => "橙阳庆灵",
        "festival_state" => "橙阳庆灵",
        "blue_flame" => "恶魔伯爵",
        "corrosion_wait" => "遮天骨龙",
        "corrosion" => "遮天骨龙",
        "butterfly" => "百花灵童",
        "pox" => "灭世之尾",
        "magic_orbit" => "斯比奈鲁·太阳",
        "slaughter_shadow" => "戮影龙皇",
        XuanwuReversalMarks.Key => "逆天玄武",
        BraveSeedMarks.Key => "丰絮蒲公英／卫林勇士",
        XiaoyuOutfitMarks.Hat or XiaoyuOutfitMarks.Coat or XiaoyuOutfitMarks.Shoes => "帽兜小玉",
        "phoenix_link" or "mirror_phoenix" => "乾镜双凤",
        "ruin_qi" => "煌明火王", "medea" => "美狄亚", "yinyang" => "拂影游侠",
        "douqi" or "baiduo" or "seal" or "youhun" => "砾尊狂狮",
        "linglu" => "泷景",
        "ridge_rain" or "ridge_blessing" => "屋脊兽",
        "palace_wood" or "palace_scale" => "神圣青龙·九龙壁",
        "lingneng" or "lingneng_count" or "lingya" => "泷景／灵芽",
        "gangqi" or "gangqi_b" or "gangqi_b_2" => "巴哈姆特",
        "equation" => "御械女帝", "bud" or "bud_2" or "bud_3" or "bud_done" => "弥迹辛西娅",
        "prison-flame/self" => "神煜修罗王", "panlong" or "panlong-seal" => "战钺蟠龙",
        "time_wheel" => "爱丽赛亚", "yak_rage" => "赤翼牦牛",
        "photography" => "姝绒", "data_computation" => "艾克斯菲特",
        "tiger_power" => "黑小虎",
        "sea_fury" => "海芙约忒", "thunder_tail" => "青钟翾狐", "jade_deer" => "云举瑶鹿",
        "gold_spirit" => "独角金颀",
        "frost_pact" or "frost_veil" or "frost_entry" or "frost_ice" or "frost_chain" => "碎镜冰龙王",
        "frost_sword_edge" or "frost_sword_intent" or "frost_sword_qi" => "审判者霜刺",
        "sun_layers" => "骁勇炎阳",
        JinyaoSleepMarks.Key => "锦瑶血脉",
        "sly_layers" => "阿尔贝西、路西法",
        "dragon_soul" => "圣裁龙魂", "shadow_rewind" => "赛诺拉斯",
        "refraction" => "伊里斯／伊莉斯", "moon_flux" => "伊西希斯",
        "blood_inheritance" => "魔王", "lies" => "织魇帅帅", "sand_gold" => "安麦伦",
        "satiety" => "迪斯佩尔", "immortal_seals" => "神龙现首",
        "feitian" => "揽月圣女", "qiwu" => "虹霞翼虫",
        "a101_guard" => "A101", "entry_immunity" => "砾尊狂狮／爱丽赛亚",
        _ => "多宠物",
    };
    internal static bool ActualStatus(string? key) => key is "status_sleep" or "status_paralysis" or "status_freeze"
        or "status_confusion" or "status_fear" or "status_charm" or "status_bind" or "status_burn"
        or "status_poison" or "status_toxic" or "status_parasite" or "status_curse" or "status_nightmare";

    internal static readonly IReadOnlyList<BattleMarkOrderItem> Entries = BattleDisplayOptions.Items
        .SelectMany(option => option.Keys.Where(key => key is not ("milk" or "skill_blind" or "healing_rate_window" or "pandora_healing_flat"))
            .Select(key => new BattleMarkOrderItem(key,
                key switch
                {
                    "bud" or "bud_2" or "bud_3" or "bud_done" => "花蕾·" + BattleSummaryOrder.MarkText(key, "", null, null),
                    "fire_feathers" => "火羽印记",
                    "phoenix_link" => option.Name,
                    _ => MarkIcons.NameOf(key) is { Length: > 0 } name ? name.Replace("·本局", "", StringComparison.Ordinal) : option.Name,
                },
                option.Category, option.Name + " " + option.Tip)))
        .OrderBy(item => BattleBadgeOrder.Priority(item.Key, ActualStatus(item.Key))).ToArray();

    internal static int Priority(string? key, bool actualStatus, IReadOnlyList<string>? customOrder)
    {
        if (customOrder is not { Count: > 0 }) return BattleBadgeOrder.Priority(key, actualStatus);
        if (key is not null)
            for (int i = 0; i < customOrder.Count; i++)
                if (string.Equals(customOrder[i], key, StringComparison.Ordinal)) return i;
        // 旧配置中本体/目标共用一个键；拆分后未单独排序的本体继承原位置。
        string? legacy = key switch { "qingfu_self" => "qingfu", "dance_self" => "dance", "pandora_shadow_team" => "pandora_shadow", _ => null };
        if (legacy is not null)
            for (int i = 0; i < customOrder.Count; i++)
                if (string.Equals(customOrder[i], legacy, StringComparison.Ordinal)) return i;
        return customOrder.Count + 1 + BattleBadgeOrder.Priority(key, actualStatus);
    }

    internal static BattleMarkOrderItem[] Arrange(IReadOnlyList<string>? customOrder) => Entries
        .OrderBy(item => Priority(item.Key, ActualStatus(item.Key), customOrder)).ToArray();

    internal static bool IsBloodline(string? key) => BattleDisplayOptions.ForKey(key)?.Category == BattleDisplayCategory.Bloodline;
    internal static BattleMarkOrderItem[] Arrange(IReadOnlyList<string>? customOrder, bool bloodline) =>
        Arrange(customOrder).Where(item => (item.Category == BattleDisplayCategory.Bloodline) == bloodline).ToArray();
    internal static int ConfiguredPriority(string? key, bool hoverOnly, bool actualStatus, AppConfig config)
    {
        key = BattleDisplayOptions.DisplayKey(key, hoverOnly);
        bool bloodline = IsBloodline(key);
        if(!bloodline)return BattleMarkGroups.Priority(key,config);
        var order = bloodline ? config.BloodlineMarkDisplayOrder ?? config.MarkDisplayOrder : config.MarkDisplayOrder;
        return (bloodline ? 10000 : 0) + Priority(key, actualStatus, order);
    }
    internal static string? IconPath(string key)
    {
        if(key=="qiwu")return "assets/combat/mark-order/pet_3141.png";
        if(key=="crystal_state")return MarkIcons.PathOf(TimedTargetMechanics.ElectronIcon);
        string alias=key switch { "qingfu_self"=>"qingfu", "dance_self"=>"dance", "pandora_shadow_team"=>"pandora_shadow",
            "fire_feathers"=>"heaven_fire", "guard_permanent" or "a101_guard" or "entry_immunity"=>"status_immune", _=>key };
        if(MarkIcons.PathOf(alias)is{} icon)return icon;
        // 自身资源没有独立目标图标时，排序行沿用对应血脉图；仅本机已有素材，不触发下载。
        int talent=key switch
        {
            "prison-flame/self"=>22, "panlong" or "panlong-seal"=>23,
            "mirror_phoenix" or "phoenix_link"=>MirrorPhoenixMechanics.Talent,
            "time_wheel"=>109, "yak_rage"=>YakRageMechanics.Talent,
            "photography"=>PhotographyMechanics.Talent, "data_computation"=>DataComputationMechanics.Talent,
            "tiger_power"=>66,
            "crane_resonance"=>CraneResonanceMechanics.Talent, "sea_fury"=>SeaMomentumMechanics.WaterTalent,
            "youling"=>YoulingMechanics.Talent,
            "garuru_missiles"=>GaruruMissileMechanics.Talent,
            "twin_sonata"=>TwinIceMechanics.Talent, "thunder_tail"=>47, "jade_deer"=>36,
            "gold_spirit"=>113,
            "sly_layers"=>FieldResourceMechanics.SlyTalent,
            "morpheus_energy"=>MorpheusMechanics.Talent, "dragon_soul"=>DragonSoulMechanics.Talent,
            "time_rewind"=>TimeRewindMechanics.Talent, "shadow_rewind"=>ShadowRewindMechanics.Talent,
            "thunder_angel"=>ThunderAngelMechanics.Talent, "refraction"=>RefractionMechanics.Talent,
            "moon_flux"=>MoonFluxMechanics.Talent, "blood_inheritance"=>NightKingMechanics.Talent,
            "lies"=>68, "sand_gold"=>SandGoldMechanics.PoisonTalent, "soul_chain"=>SoulChainMechanics.Talent,
            "satiety"=>75, "ruin_qi"=>CombatModel.RuinTalent, _=>0
        };
        return talent>0?$"assets/combat/mark-order/talent_{talent}.png":null;
    }

    internal static List<string> SaveOrder(IEnumerable<string> arranged, IEnumerable<string>? previous, bool useDefault) =>
        useDefault ? new() : arranged.Concat(previous ?? Array.Empty<string>())
            .Where(key => !string.IsNullOrWhiteSpace(key)).Distinct(StringComparer.Ordinal).ToList();

    // 这是“本队可能施加的专属目标印记”目录，不把携带宠物当成已觉醒/已触发证明。
    // 原版通用异常仍可在完整列表排序；己方队友厄影/写生与自身资源不进对敌快捷列表。
    internal static HashSet<string> QuickTargets(IEnumerable<TeamPet>? team)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        foreach (var pet in team ?? Array.Empty<TeamPet>())
        {
            if (pet.Slot is < 1 or > 6 || pet.Species <= 0) continue;
            string[] keys = pet.Species switch
            {
                3031 => ["heaven_fire"], 3285 => ["dance"], 3316 => ["demon"],
                3244 => ["orpheus_scale", "orpheus_concerto"], 3361 => ["qingfu"], 3362 => ["charm"],
                2889 or 2824 or 2825 => ["layer"], 3266 => ["crane_hunt"], 2900 => ["ice_mark"],
                3308 => ["rewound", "time_weather", "time_departure"], 3220 => ["bright_light"],
                3277 => ["spirit_lure", "time_departure"], 3380 => ["linglu"], 3338 => ["morpheus_color"], 3355 => ["soul_ghost"],
                2560 => ["earth_burst"], 3021 => ["star_dome"], 2456 => ["gravel"],
                2528 or 2811 => ["blood_hunt"], 3307 => ["lucifer_charm"], 2792 or 3297 => ["night_lost"],
                3116 => ["fox_flame"], 3044 => ["wing_flight", "wing_void"], 3053 => ["shell_scar"],
                3276 => ["vine_hook"], 3237 => ["sluggish"], 2445 => ["hera_root"],
                3190 => ["pig_star"], 2309 => ["gear_lock"],
                2396 => ["duel_trap"], 2390 => ["death_seal"], 2757 => ["lotus_burn"],
                2810 => ["ileana_lock"], 3019 => ["slaughter_shadow"], 2030 => ["phoenix_link"],
                3159 or 12942 or 12966 or 12976 or 13027 => ["seal"],
                3172 => ["gangqi_b", "gangqi_b_2"], 3262 => ["bud", "bud_2", "bud_3", "bud_done"],
                1022 or 1023 => [TimedTargetMechanics.FirelightIcon],
                1389 or 1393 or 1404 or 2258 or 2738 or 2749 or 3102 => [TimedTargetMechanics.GuardianIcon],
                3403 => [TimedTargetMechanics.MilkConfusionIcon],
                (int)TimedTargetMechanics.FireDanceSpecies => [TimedTargetMechanics.FireDanceIcon],
                3193 or 3420 => [TimedTargetMechanics.FuyingIcon],
                2806 => [TimedTargetMechanics.FormationIcon],
                2366 => [TimedTargetMechanics.IllusionIcon],
                2559 => [TimedTargetMechanics.HatredIcon],
                3410 => [TimedTargetMechanics.GarbleIcon],
                3300 => [TimedTargetMechanics.ElectronIcon],
                (int)XuanwuReversalMarks.Species => [XuanwuReversalMarks.Key],
                3448 => [PetMarkDefinition.SwordQi.Key],
                3468 => [PetMarkDefinition.RidgeRain.Key, PetMarkDefinition.RidgeBlessing.Key],
                3457 => [PetMarkDefinition.PalaceWood.Key, PetMarkDefinition.PalaceScale.Key],
                (int)XiaoyuOutfitMarks.Species => [XiaoyuOutfitMarks.Hat, XiaoyuOutfitMarks.Coat, XiaoyuOutfitMarks.Shoes],
                _ => [],
            };
            result.UnionWith(keys);
            if (pet.Species is 3225) result.Add("solar_brand");
            if (pet.Species is 3323) result.Add("silk_web");
            if (pet.Species is 3323) result.Add("silk_slow");
            if (pet.Species is 2629) result.Add("dawn_scorch");
            if (pet.Species is 2864) result.Add("grief_chain");
            if (pet.Species is 3087) result.Add("orchid_seal");
            if (pet.Species is 3313 or 3314) result.Add("duet_law");
            if (pet.Species is 3049) result.Add("white_daisy");
            if (pet.Species is 2402 or 3036) result.Add("blaze_seal");
            if (pet.Species is 3233) result.Add("pitch_exposed");
            if (pet.Species is 3233) result.Add("chord_tax");
            if (pet.Species is 3181) result.Add("corrosion");
            if (pet.Species is 3375) result.Add("butterfly");
            if (pet.Species is 2150) result.Add("pox");
            if (pet.Species is 2742) result.Add("magic_orbit");
            if (TalentCatalog.Candidates((uint)pet.Species).Contains(CraneResonanceMechanics.HunterTalent)) result.Add("crane_hunt");
            if (TalentCatalog.Candidates((uint)pet.Species).Contains(BraveSeedMarks.Talent)) result.Add(BraveSeedMarks.Key);
            if (pet.Skills.Any(s => s.Id == 2483)) result.Add("layer");
            if (pet.Skills.Any(s => s.Id == PurpleDustMechanics.Skill)) result.Add(PurpleDustMechanics.Key);
            foreach (var skill in pet.Skills)
                if (TimedTargetMechanics.IconForSkill(skill.Id) is { } icon) result.Add(icon);
        }
        return result;
    }

    // 快排只交换当前子集占用的位置，未显示项和未知旧键的相对位置完整保留。
    internal static List<string> MergeSubset(IEnumerable<string> full, IEnumerable<string> subset)
    {
        var items = full.ToList(); var known = items.ToHashSet(StringComparer.Ordinal);
        var order = subset.Where(known.Contains).Distinct(StringComparer.Ordinal).ToArray();
        var selected = order.ToHashSet(StringComparer.Ordinal); int next = 0;
        for (int i = 0; i < items.Count; i++) if (selected.Contains(items[i])) items[i] = order[next++];
        return items;
    }
}
