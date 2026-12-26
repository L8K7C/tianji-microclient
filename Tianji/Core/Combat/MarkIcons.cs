using System.Text;

namespace Tianji.Core.Combat;

/// <summary>
/// 标记图标清单（docs/MARK_ICONS.md）：key → assets/combat/marks/{file}.png。
/// 一般标记为 24×24，能力图标为 40×40；共用 16px 逻辑绘制尺寸。
/// 纯数据 + 纯函数，单测钉住 manifest 完整性、缺图兜底与 16px 排版容量。
/// </summary>
public static class MarkIcons
{
    public const string AssetDir = "assets/combat/marks";
    public const int SourceSize = 24;
    public const int DrawSize = 16;
    public const int WorldMapIconSize = 40;

    public sealed record Spec(string Key, string FileName, string Name, string Source);

    /// <summary>历史图标分组，仅用于素材完整性核查；当前显示开关以BattleDisplayOptions为准。</summary>
    public sealed record ToggleSpec(string Name, string[] Keys);

    private static readonly Spec[] Specs =
    {
        // 血脉图标
        new("equation", "equation.png", "属性方程", "talent:59"),
        new("gangqi", "gangqi.png", "罡气·彻甲", "talent:78"),
        new("gangqi_cunjin", "gangqi_cunjin.png", "罡气·寸劲", "talent:79"),
        new("brave_seed", "brave_seed.png", "勇猛种子", "talent:103"),
        new("phoenix_link", "phoenix_link.png", "镜链", "talent:27"),
        new("earth_burst", "earth_burst.png", "地爆", "self:forum-20261219"),
        new("star_dome", "star_dome.png", "星穹阵", "self:forum-20261219"),
        new("gravel", "gravel.png", "碎岩", "self:forum-20261219"),
        new("blood_hunt", "blood_hunt.png", "猎血", "self:forum-20261219"),
        new("lucifer_charm", "lucifer_charm.png", "蛊惑", "self:forum-20261219"),
        new("night_lost", "night_lost.png", "迷失", "self:forum-20261219"),
        new("fox_flame", "fox_flame.png", "火焰", "self:forum-20261219"),
        new("wing_flight", "wing_flight.png", "飞羽", "self:forum-20261219"),
        new("wing_void", "wing_void.png", "装备暴击失效", "self:forum-20261219"),
        new("shell_scar", "shell_scar.png", "弹痕", "self:forum-20261219"),
        new("vine_hook", "vine_hook.png", "螺旋钩", "self:forum-20261219"),
        new("sluggish", "sluggish.png", "迷滞", "self:forum-20261219"),
        new("hera_root", "hera_root.png", "缠绕", "self:forum-20261219"),
        new("pig_star", "pig_star.png", "星星", "self:forum-20261219"),
        new("gear_lock", "gear_lock.png", "禁止换宠", "self:forum-20261219"),
        new("dark_team", "dark_team.png", "全队免概率暴击", "self:forum-20261219"),
        new("light_next", "light_next.png", "下位护盾", "self:forum-20261219"),
        new("duel_trap", "duel_trap.png", "陷阱", "self:forum-20261221"),
        new("death_seal", "death_seal.png", "死亡标记", "self:forum-20261221"),
        new("lotus_burn", "lotus_burn.png", "焚世", "self:forum-20261221"),
        new("bone_etch", "bone_etch.png", "蚀骨", "self:forum-20261221"),
        new("surge_tide", "surge_tide.png", "水涛", "self:forum-20261221"),
        new("drum_thunder", "drum_thunder.png", "天雷", "self:forum-20261221"),
        new("drum_fire", "drum_fire.png", "地火", "self:forum-20261221"),
        new("quanta_blade", "quanta_blade.png", "羽刃", "self:forum-20261221"),
        new("solar_brand", "solar_brand.png", "焱印", "self:forum-20261221"),
        new("silk_web", "silk_web.png", "蛛网", "self:forum-20261221"),
        new("silk_slow", "silk_slow.png", "蛛网减速", "self:forum-20261221"),
        new("dawn_scorch", "dawn_scorch.png", "灼伤标记", "self:forum-20261221"),
        new("grief_chain", "grief_chain.png", "锁链", "self:forum-20261221"),
        new("orchid_seal", "orchid_seal.png", "兰花印", "self:forum-20261221"),
        new("duet_law", "duet_law.png", "律典", "self:forum-20261221"),
        new("white_daisy", "white_daisy.png", "小白菊", "self:forum-20261221"),
        new("dance_cover", "dance_cover.png", "尬舞代受", "self:forum-20261221"),
        new("silk_thread", "silk_thread.png", "蛛丝", "self:forum-20261221"),
        new("winter_power", "winter_power.png", "极冰之力", "self:forum-20261221"),
        new("edict_count", "edict_count.png", "晓谕驱逐", "self:forum-20261221"),
        new("strategy_count", "strategy_count.png", "妙算", "self:forum-20261221"),
        new("summer_seed", "summer_seed.png", "寄生待触发", "self:forum-20261221"),
        new("curse_entry", "curse_entry.png", "入场诅咒", "self:forum-20261221"),
        new("ring_form", "ring_form.png", "对戒形态", "self:forum-20261221"),
        new("star_glint", "star_glint.png", "星光印记", "self:forum-20261221"),
        new("duet_domain", "duet_domain.png", "辉光时域", "self:forum-20261221"),
        new("dawn_mode", "dawn_mode.png", "晨曦形态", "self:forum-20261221"),
        new("rationality", "rationality.png", "理智", "self:forum-20261221"),
        new("medea_backlash", "medea_backlash.png", "反噬", "self:forum-20261221"),
        new("blaze_seal", "blaze_seal.png", "豪炎之印", "self:forum-20261221"),
        new("pitch_exposed", "pitch_exposed.png", "高音易伤", "self:forum-20261221"),
        new("chord_tax", "chord_tax.png", "共鸣耗PP", "self:forum-20261221"),
        new("sun_sigil", "sun_sigil.png", "日曜", "self:forum-20261221"),
        new("pearl_shell", "pearl_shell.png", "珍蚌", "self:forum-20261221"),
        new("order_sigil", "order_sigil.png", "秩序", "self:forum-20261221"),
        new("provocation", "provocation.png", "挑衅", "self:forum-20261221"),
        new("pitch", "pitch.png", "音调", "self:forum-20261221"),
        new("chord", "chord.png", "共鸣曲", "self:forum-20261221"),
        new("justice_power", "justice_power.png", "正义之力", "self:forum-20261221"),
        new("lotus_dew", "lotus_dew.png", "荷露", "self:forum-20261221"),
        new("lotus_relic", "lotus_relic.png", "莲花法宝", "self:forum-20261221"),
        new("lotus_speed", "lotus_speed.png", "记录先手", "self:forum-20261221"),
        new("candy", "candy.png", "糖果", "self:forum-20261221"),
        new("bomb_candy", "bomb_candy.png", "炸弹糖", "self:forum-20261221"),
        new("festival", "festival.png", "庆典值", "self:forum-20261221"),
        new("festival_next", "festival_next.png", "庆典接替", "self:forum-20261221"),
        new("festival_guard", "festival_guard.png", "接替免疫", "self:forum-20261221"),
        new("festival_state", "festival_state.png", "庆典状态", "self:forum-20261221"),
        new("blue_flame", "blue_flame.png", "蓝焰", "self:forum-20261221"),
        new("corrosion_wait", "corrosion_wait.png", "腐蚀待发", "self:forum-20261221"),
        new("corrosion", "corrosion.png", "腐蚀", "self:forum-20261221"),
        new("butterfly", "butterfly.png", "彩蝶", "self:forum-20261221"),
        new("pox", "pox.png", "天花", "self:forum-20261221"),
        new("magic_orbit", "magic_orbit.png", "魔法标记", "self:forum-20261221"),

        // 自行设计的标记素材；字符形状预渲染为透明图以保留颜色。
        new("bud", "bud.png", "花蕾·滋养", "self:author-confirmed"),
        new("bud_2", "bud_2.png", "花蕾·滋养2次", "self:author-confirmed"),
        new("bud_3", "bud_3.png", "花蕾·滋养3次", "self:author-confirmed"),
        new("bud_done", "bud_done.png", "花蕾·已采", "self:author-confirmed"),

        // 状态图标
        new("status_sleep", "status_sleep.png", "睡眠", "EffectPluginLib.swf:ICON_101"),
        new("status_paralysis", "status_paralysis.png", "麻醉", "EffectPluginLib.swf:ICON_102"),
        new("status_burn", "status_burn.png", "烧伤", "EffectPluginLib.swf:ICON_103"),
        new("status_freeze", "status_freeze.png", "冰冻", "EffectPluginLib.swf:ICON_104"),
        new("status_poison", "status_poison.png", "中毒", "EffectPluginLib.swf:ICON_105"),
        new("status_toxic", "status_toxic.png", "剧毒", "EffectPluginLib.swf:ICON_106"),
        new("status_confusion", "status_confusion.png", "混乱", "EffectPluginLib.swf:ICON_107"),
        new("status_fear", "status_fear.png", "恐惧", "EffectPluginLib.swf:ICON_108"),
        new("status_parasite", "status_parasite.png", "寄生", "EffectPluginLib.swf:ICON_109"),
        new("status_curse", "status_curse.png", "诅咒", "EffectPluginLib.swf:ICON_110"),
        new("status_charm", "status_charm.png", "迷惑", "EffectPluginLib.swf:ICON_111"),
        new("status_nightmare", "status_nightmare.png", "恶梦", "EffectPluginLib.swf:ICON_112"),
        new("status_bind", "status_bind.png", "束缚", "EffectPluginLib.swf:ICON_113"),
        new("status_shield", "status_shield.png", "护盾", "EffectPluginLib.swf:ICON_114"),
        new("status_immune", "status_immune.png", "免疫异常", "EffectPluginLib.swf:ICON_117"),
        new("status_immune_debuff", "status_immune_debuff.png", "免疫负面强化", "EffectPluginLib.swf:ICON_118"),
        new("status_extra_pp", "status_extra_pp.png", "额外耗 PP", "EffectPluginLib.swf:ICON_119"),
        new("status_immune_expel", "status_immune_expel.png", "免疫驱逐", "EffectPluginLib.swf:ICON_120"),

        // 魔障用武圣面甲印记，魅惑复用迷惑图。
        new("demon", "demon.png", "魔障", "self"),
        new("charm", "charm.png", "魅惑", "self"),

        // 正负强化共用能力图标。
        new("stat_atk", "stat_atk.png", "攻击", "self:author-confirmed"),
        new("stat_def", "stat_def.png", "防御", "self:author-confirmed"),
        new("stat_spa", "stat_spa.png", "魔攻", "self:author-confirmed"),
        new("stat_spd", "stat_spd.png", "魔防", "self:author-confirmed"),
        new("stat_spe", "stat_spe.png", "速度", "self:author-confirmed"),
        new("stat_hp", "stat_hp.png", "精力", "stats:hp.png"),

        new("stat_hit", "stat_hit.png", "命中", "EffectPluginLib.swf:ICON_194"),
        new("stat_eva", "stat_eva.png", "闪避", "EffectPluginLib.swf:ICON_193"),
        new("stat_crit", "stat_crit.png", "暴击", "EffectPluginLib.swf:ICON_192"),

        // 技能类标记：没有独立 PNG URL，按 docs/MARK_ICONS.md 自绘
        new("dance", "dance.png", "舞伴", "self"),
        new("caihong", "caihong.png", "裁虹之姿", "self"),
        new("jinyu", "jinyu.png", "烬羽之姿", "self"),
        new("yinyang", "yinyang.png", "阴阳", "self"),
        new("douqi", "douqi.png", "斗气", "self"),
        new("linglu", "linglu.png", "灵露", "self"),
        new("layer", "layer.png", "层岚", "self"),
        new("salem", "salem.png", "塞勒姆·歌曲", "self"),
        new("xuanlv", "xuanlv.png", "塞勒姆·旋律", "self"),
        new("zhanye", "zhanye.png", "斩业之力", "self"),
        new("milk", "milk.png", "奶位", "self"),
        new("baiduo", "baiduo.png", "白堕", "self"),
        new("seal", "seal.png", "禁锢", "self"),
        new("lingneng", "lingneng.png", "灵能", "self"),
        new("lingneng_count", "lingneng_count.png", "剩余强化次数", "self"),
        new("lingya", "lingya.png", "灵芽", "self"),
        new("demon_energy", "demon_energy.png", "魔能", "self"),
        new("heaven_fire", "heaven_fire.png", "天火印记", "self"),
        new("medea", "medea.png", "遗音印记", "self"),
        new("morpheus_color", "morpheus_color.png", "着色", "talent:114"),
        new("morpheus_sketch", "morpheus_sketch.png", "写生", "talent:114"),

        // 血脉标记（自绘，BloodRules）：齿轮+绿核 = 噬元械龙；电池 = 充能机甲；方孔铜钱 = 青蚨（鬻财）
        new("shiyuan", "shiyuan.png", "噬元械龙", "self"),
        new("chongneng", "chongneng.png", "充能机甲", "self"),
        new("qingfu", "qingfu.png", "青蚨", "self"),
        new("gangqi_b", "gangqi_b.png", "被打入的罡气", "self:author-confirmed"),
        new("gangqi_b_2", "gangqi_b_2.png", "被打入的罡气2层", "self:author-confirmed"),
        new("qiyun", "qiyun.png", "气蕴沧溟", "self"),            // 深蓝水涡：额外回合剩余
        new("youhun", "youhun.png", "游魂", "self"),             // 鏖斗：被相邻固伤打死的队友
        new("suoqiang", "suoqiang.png", "锁强", "EffectPluginLib.swf:ICON_116"),
        new("yinjie", "yinjie.png", "音阶", "self"),
        new("xiezou", "xiezou.png", "协奏", "self"),
        new("orpheus_scale", "orpheus_scale.png", "音阶·俄尔普斯", "self"),
        new("orpheus_concerto", "orpheus_concerto.png", "协奏·俄尔普斯", "self"),
        new("yidiao", "yidiao.png", "移调", "self"),
        new("zhuandiao", "zhuandiao.png", "转调", "self"),
        // 新血脉只为确实附着于目标的持续效果设计图案；自身资源进入血脉悬停。
        new("healing_down", "healing_down.png", "定额减疗", "self:talent-target-svg"),
        new("healing_rate_down", "healing_rate_down.png", "减疗", "self:healing-plus-svg"),
        new("healing_rate_up", "healing_rate_up.png", "增疗", "self:healing-plus-svg"),
        new("healing_block", "healing_block.png", "禁疗", "self:healing-block-svg"),
        new("crane_hunt", "crane_hunt.png", "狩猎印记", "self:talent-target-svg"),
        new("ice_mark", "ice_mark.png", "冰雪标记", "self:talent-target-svg"),
        new("rewound", "rewound.png", "已被回溯", "self:talent-target-svg"),
        new("bright_light", "bright_light.png", "明光标记", "self:talent-target-svg"),
        new("time_weather", "time_weather.png", "天气回合压缩", "self:talent-target-svg"),
        new("time_departure", "time_departure.png", "易伤", "self:talent-target-svg"),
        new("spirit_lure", "spirit_lure.png", "灵引", "self:talent-target-svg"),
        new("soul_ghost", "soul_ghost.png", "魂链·幽魂", "self:soul-chain-svg"),
        new("healing_invert", "healing_invert.png", "回血倒置", "self:soul-chain-svg"),
        new("ileana_lock", "ileana_lock.png", "锁定·本局", "self:permanent-target-svg"),
        new("slaughter_shadow", "slaughter_shadow.png", "撕裂（戮影）·本局", "self:permanent-target-svg"),
        new("xuanwu_reversal", "xuanwu_reversal.png", "逆转", "self:xuanwu-reversal"),
        new("xiaoyu_hat", "xiaoyu_hat.png", "帽子", "self:xiaoyu-outfit"),
        new("xiaoyu_coat", "xiaoyu_coat.png", "衣裳", "self:xiaoyu-outfit"),
        new("xiaoyu_shoes", "xiaoyu_shoes.png", "鞋子", "self:xiaoyu-outfit"),
        new("frost_sword_qi", "frost_sword_qi.png", "剑气", "self:talent-target-svg"),
        new("pandora_shadow", "pandora_shadow.png", "厄影", "self:talent-target-svg"),
        new("purple_dust", "purple_dust.png", "幽鳞紫尘", "self:imagegen"),
        new("firelight_target", "firelight_target.png", "火光印记", "self:legacy-target"),
        new("guardian_target", "guardian_target.png", "守护印记", "self:legacy-target"),
        new("milk_confusion", "milk_confusion.png", "柴影奶光印记", "self:legacy-target"),
        new("fire_dance", "fire_dance.png", "火舞", "self:fire-dance-vector"),
        new("fuying", "fuying.png", "浮映", "self:fuying-vector"),
        new("reincarnation_circle", "reincarnation_circle.png", "轮回法阵", "self:reincarnation-circle"),
        new("war_illusion", "war_illusion.png", "虚幻", "self:war_illusion"),
        new("earth_hatred", "earth_hatred.png", "仇恨", "self:earth_hatred"),
        new("garbled_code", "garbled_code.png", "乱码", "self:pixel-code"),
        new("crystal_electron", "crystal_electron.png", "电子", "self:crystal-electron"),
    };

    private static readonly Dictionary<string, Spec> ByKey =
        Specs.ToDictionary(s => s.Key, StringComparer.Ordinal);
    private static readonly Dictionary<string, Spec> ByAssetPath =
        Specs.ToDictionary(s => AssetDir + "/" + s.FileName, StringComparer.OrdinalIgnoreCase);

    /// <summary>按清单顺序返回所有图标。</summary>
    public static IReadOnlyList<Spec> List => Specs;

    /// <summary>key → 图标条目。</summary>
    public static IReadOnlyDictionary<string, Spec> All => ByKey;

    /// <summary>历史类别对应的内置资源键，用于检查图标覆盖，不作为当前设置页清单。</summary>
    public static readonly IReadOnlyList<ToggleSpec> Toggles = new ToggleSpec[]
    {
        new("舞伴", new[] { "dance", "caihong", "jinyu" }),
        new("阴阳", new[] { "yinyang" }),
        new("魔障", new[] { "demon", "demon_energy", "pandora_shadow" }),
        new("斗气", new[] { "douqi", "baiduo", "seal", "youhun", "suoqiang" }),
        new("灵露", new[] { "linglu", "lingneng", "lingneng_count", "lingya" }),
        new("魅惑", new[] { "salem", "xuanlv", "charm" }),
        new("斩业", new[] { "zhanye" }),
        new("强化", new[] { "stat_atk", "stat_def", "stat_spa", "stat_spd", "stat_spe", "stat_hit", "stat_eva", "stat_crit" }),
        new("异常", new[]
        {
            "status_sleep", "status_paralysis", "status_burn", "status_freeze", "status_poison",
            "status_toxic", "status_confusion", "status_fear", "status_parasite", "status_curse",
            "status_charm", "status_nightmare", "status_bind",
            "status_shield", "status_immune", "status_immune_debuff", "status_extra_pp", "status_immune_expel",
        }),
        new("奶位高亮", new[] { "milk" }),
        new("属性方程", new[] { "equation" }),
        new("花蕾滋养", new[] { "bud", "bud_2", "bud_3", "bud_done" }),
        new("层岚标记", new[] { "layer" }),
        new("罡气标记", new[] { "gangqi_b", "gangqi_b_2" }),
        // 标记显示开关
        new("气蕴沧溟", new[] { "qiyun" }),
        new("噬元械龙", new[] { "shiyuan" }),
        new("充能机甲", new[] { "chongneng" }),
        new("青蚨标记", new[] { "qingfu" }),
        new("天火印记", new[] { "heaven_fire" }),
        new("遗音印记", new[] { "medea" }),
        new("俄尔普斯", new[] { "orpheus_scale", "orpheus_concerto", "yidiao", "zhuandiao" }),
        new("血脉资源", new[] { "healing_down", "healing_rate_down", "healing_rate_up", "crane_hunt", "ice_mark", "rewound", "bright_light", "time_weather", "time_departure", "spirit_lure", "morpheus_color", "morpheus_sketch", "soul_ghost", "healing_invert", "ileana_lock", "slaughter_shadow", "frost_sword_qi", "fire_dance", "fuying", "reincarnation_circle", "earth_hatred", "war_illusion", "brave_seed", "earth_burst", "star_dome", "gravel", "blood_hunt", "lucifer_charm", "night_lost", "fox_flame", "wing_flight", "wing_void", "shell_scar", "vine_hook", "sluggish", "hera_root", "pig_star", "gear_lock", "dark_team", "light_next", "duel_trap", "death_seal", "lotus_burn", "bone_etch", "surge_tide", "drum_thunder", "drum_fire", "quanta_blade",
            "solar_brand", "silk_web", "silk_slow", "dawn_scorch", "grief_chain",
            "orchid_seal", "duet_law", "white_daisy", "dance_cover", "silk_thread",
            "winter_power", "edict_count", "strategy_count", "summer_seed", "curse_entry",
            "ring_form", "star_glint", "duet_domain", "dawn_mode", "rationality",
            "medea_backlash", "blaze_seal", "pitch_exposed", "chord_tax", "sun_sigil",
            "pearl_shell", "order_sigil", "provocation", "pitch", "chord",
            "justice_power", "lotus_dew", "lotus_relic", "lotus_speed", "candy",
            "bomb_candy", "festival", "festival_next", "festival_guard", "festival_state",
            "blue_flame", "corrosion_wait", "corrosion", "butterfly", "pox",
            "magic_orbit" }),
        new("禁疗标记", new[] { "healing_block" }),
        new("逆转标记", new[] { "xuanwu_reversal" }),
    };

    /// <summary>key → "assets/combat/marks/{key}.png"；未知 key 返回 null。</summary>
    public static string? PathOf(string key) =>
        ByKey.TryGetValue(key == "ridge_rain" ? "linglu" : key, out var spec) ? AssetDir + "/" + spec.FileName : null;

    /// <summary>只接受已登记的标记路径，不把头像、装备或其它文件当成内置标记。</summary>
    public static string? ResourceNameOfPath(string? path) => path is not null
        && ByAssetPath.TryGetValue(path.Replace('\\', '/'), out var spec)
            ? "Tianji.Combat.Marks." + spec.FileName : null;

    /// <summary>调用方负责释放流；逻辑名固定，普通/Pro及单文件发布共用。</summary>
    public static Stream? OpenBundled(string? path) => ResourceNameOfPath(path) is { } name
        ? typeof(MarkIcons).Assembly.GetManifestResourceStream(name) : null;

    /// <summary>同上，但先问 exists：文件缺失时返回 null，UI 据此退回单字 chip。</summary>
    public static string? PathOf(string key, Func<string, bool> exists)
    {
        var path = PathOf(key);
        return path is not null && exists(path) ? path : null;
    }

    public static string NameOf(string key) =>
        key == "ridge_rain" ? "雨露" : ByKey.TryGetValue(key, out var spec) ? spec.Name : "";

    public static string SourceOf(string key) =>
        key == "ridge_rain" ? "enemy:forum-20261224" : ByKey.TryGetValue(key, out var spec) ? spec.Source : "";

    public static bool IsKnown(string key) => key == "ridge_rain" || ByKey.ContainsKey(key);

    /// <summary>缺图兜底：取标签第一个字（按 rune，避免把 emoji 劈成半个）。</summary>
    public static string FallbackText(string? label)
    {
        if (string.IsNullOrWhiteSpace(label)) return "?";
        foreach (var rune in label.Trim().EnumerateRunes()) return rune.ToString();
        return "?";
    }

    /// <summary>从 "层岚2/3" / "斗气20" / "强2/4" 里取第一段连续数字；没有数字返回 null。</summary>
    public static string? CountFromLabel(string? label)
    {
        if (string.IsNullOrEmpty(label)) return null;
        int i = 0;
        while (i < label.Length && (label[i] < '0' || label[i] > '9')) i++;
        int start = i;
        while (i < label.Length && label[i] >= '0' && label[i] <= '9') i++;
        return i > start ? label[start..i] : null;
    }
}
