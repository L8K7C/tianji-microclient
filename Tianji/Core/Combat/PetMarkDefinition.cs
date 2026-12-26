namespace Tianji.Core.Combat;

/// <summary>新增自身资源用 Self，挂给目标的计数用 Target。设置页直接读取这些定义，无需先打一局。</summary>
internal sealed class PetMarkDefinition
{
    private static readonly Dictionary<string, PetMarkDefinition> Definitions = new(StringComparer.Ordinal);
    internal static IEnumerable<PetMarkDefinition> All => Definitions.Values;
    internal static bool IsSelfResource(string? key) =>
        key is not null && Definitions.TryGetValue(key, out var mark) && mark.SelfResource;

    internal static readonly PetMarkDefinition Sly = Self("sly_layers", "狡黠", "已觉醒狡黠血脉的宠物持有的印记。");
    internal static readonly PetMarkDefinition Spirit = Self("gold_spirit", "灵力", "独脚金颀（独角金颀）的灵曜血脉所积累的灵力。");
    internal static readonly PetMarkDefinition FrostPact = Self("frost_pact", "霜契", "碎镜冰龙王的血脉层数，上限15层。");
    internal static readonly PetMarkDefinition FrostEntry = Self("frost_entry", "登场霜契", "按登场时的霜契确定护盾、双防、免驱、魔攻和回复增益。");
    internal static readonly PetMarkDefinition FrostIce = Self("frost_ice", "冰霜", "下次登场只消耗冰霜，保留霜契。");
    internal static readonly PetMarkDefinition FrostChain = Self("frost_chain", "裂镜封川", "裂镜段数、下次裂镜获得霜契及末段先手加成。");
    internal static readonly PetMarkDefinition FrostVeil = Self("frost_veil", "冰霜映魄", "碎镜冰龙王的六回合防护。");
    internal static readonly PetMarkDefinition SwordEdge = Self("frost_sword_edge", "剑意裁芒", "审判者霜刺的四回合技能窗口。");
    internal static readonly PetMarkDefinition SwordIntent = Self("frost_sword_intent", "剑意", "审判者霜刺自己的剑意。");
    internal static readonly PetMarkDefinition SwordQi = Target("frost_sword_qi", "剑气", "审判者霜刺赋予敌宠的剑气。");
    internal static readonly PetMarkDefinition Sun = Self("sun_layers", "炎阳", "骁勇炎阳自身持有的炎阳层数。");
    internal static readonly PetMarkDefinition Sleep = Self(JinyaoSleepMarks.Key, "寐与寤", "锦瑶血脉的寐和寤计数。");
    internal static readonly PetMarkDefinition Reversal = Target(XuanwuReversalMarks.Key, "逆转", "逆天玄武的断彖施加给对手，每只宠物最多8层。");
    internal static readonly PetMarkDefinition BraveSeed = Target(BraveSeedMarks.Key, "勇猛种子", "种子之链给场下队友的种子，每只最多一颗。换下保留。");

    internal static readonly PetMarkDefinition EarthBurst = Target("earth_burst", "地爆", "耀阳土王·地爆天星，每段叠一层，最多5层。换下清除。");
    internal static readonly PetMarkDefinition Dome = Target("star_dome", "星穹阵", "镇煞玄武·元斗，每段叠一层，全局最多8层。");
    internal static readonly PetMarkDefinition Gravel = Target("gravel", "碎岩", "混沌石王·孤壑分疆，非石系技能额外消耗1点PP。");
    internal static readonly PetMarkDefinition Hunt = Target("blood_hunt", "猎血", "灵息帕尔、溯夜帕尔·猎血诅咒，满3层消费，换下清除。");
    internal static readonly PetMarkDefinition Charm = Target("lucifer_charm", "蛊惑", "路西法·腐化蛊惑，原目标重复主动使用记录技能，换下清除。");
    internal static readonly PetMarkDefinition Lost = Target("night_lost", "迷失", "寒音萦绕或掠魂，使用技能后使另一方混乱，换下解除。");
    internal static readonly PetMarkDefinition Flame = Target("fox_flame", "火焰", "钢铁加鲁鲁兽·妖狐火焰，满3层消费，换下清除。");
    internal static readonly PetMarkDefinition Wing = Target("wing_flight", "飞羽", "蒂洛洛·轻翼成舞，受伤触发，最多6层，换下清除。");
    internal static readonly PetMarkDefinition EquipVoid = Target("wing_void", "装备暴击失效", "飞羽叠满后，装备附加暴击与抗暴失效至战斗结束。");
    internal static readonly PetMarkDefinition Bullet = Target("shell_scar", "弹痕", "装甲瓢虫·蒸沙烁石，烧伤失败叠层，最多3层，换下清除。");
    internal static readonly PetMarkDefinition Hook = Target("vine_hook", "螺旋钩", "钩藤·螺旋钩，满3层消费，换下清除。");
    internal static readonly PetMarkDefinition Sluggish = Target("sluggish", "迷滞", "吃猫鼠·迷滞毒尾叠层，锤鳄重击消费。");
    internal static readonly PetMarkDefinition Root = Target("hera_root", "缠绕", "赫拉·缠绕之根，命中首段持续3回合，赫拉退场解除。");
    internal static readonly PetMarkDefinition PigStar = Target("pig_star", "星星", "拢月猪星·星星相随，全局最多1层，不猜测场下随机目标。");
    internal static readonly PetMarkDefinition Gear = Target("gear_lock", "禁止换宠", "安德莉亚·炽热齿轮，持续4回合，施加方离场解除。");
    internal static readonly PetMarkDefinition Dark = Self("dark_team", "全队免概率暴击", "伊冥·黑暗权能，6回合内提前退场则延至本局结束。");
    internal static readonly PetMarkDefinition Light = Self("light_next", "下位护盾", "协律迪莫·辉光时域，仅下一只上场的光系或电系队友获得护盾。");

    internal static readonly PetMarkDefinition DuelTrap = Target("duel_trap", "陷阱", "圣萌王者·决胜千里。双方分别持有，换下清除。施放后第3回合结算时双方仍有陷阱才触发9999点固伤，对首领无效。");
    internal static readonly PetMarkDefinition DeathSeal = Target("death_seal", "死亡标记", "塔那托斯·死亡绝境。施放后第2回合结算时仍携带则受到最大精力100%的固伤，换下解除，斩杀对首领无效。");
    internal static readonly PetMarkDefinition Lotus = Target("lotus_burn", "焚世", "业炎冥古龙·红莲焚世。满2层清除，额外删1点PP，追加近两次伤害总和的30%固伤并回复施加者100点精力。换下清除。");
    internal static readonly PetMarkDefinition Bone = Self("bone_etch", "蚀骨", "遮天骨龙·蚀骨。全局最多5层。蚀骨防控期间主动使用其他技能后消耗1层。");
    internal static readonly PetMarkDefinition Tide = Self("surge_tide", "水涛", "渚雷·聚水成涛。主动技能先造成威力伤害时叠1层，最多5层，先造成固伤时清层转盾，换下清除。");
    internal static readonly PetMarkDefinition Thunder = Self("drum_thunder", "天雷", "轰鼓元帅·擂鼓鸣笳。主动物理或变化技能后获得，回复效果提升15%。最多1层，换下清除。");
    internal static readonly PetMarkDefinition EarthFire = Self("drum_fire", "地火", "轰鼓元帅·擂鼓鸣笳。主动魔法或变化技能后获得，暴击强化变为2级。最多1层，换下清除。");
    internal static readonly PetMarkDefinition Blade = Self("quanta_blade", "羽刃", "卡洛里·瞬影袭。全局最多10层，按提示性回复确认。量子羽刃结算后清空。");

    internal static readonly PetMarkDefinition SolarBrand = Target("solar_brand", "焱印", "炜煌雷诺·聚点阳炎在没有焱印时施加。赤焱环叠满两层后清除，追加近两次威力伤害之和的50%。");
    internal static readonly PetMarkDefinition SilkWeb = Target("silk_web", "蛛网", "塞拉·换下时令下一名上场队友在场期间先手值降低1。");
    internal static readonly PetMarkDefinition SilkSlow = Target("silk_slow", "蛛网减速", "塞拉·接替带网队友上场，本次在场先手值降低1。换下或被吞网布阵解除后消失。");
    internal static readonly PetMarkDefinition DawnScorch = Target("dawn_scorch", "灼伤标记", "晨曦凯露儿·晨曦形态红镜灼炎首回合施加。初阳形态的扶光东起可波及场下标记者。");
    internal static readonly PetMarkDefinition GriefChain = Target("grief_chain", "锁链", "谕灵王座·苦楚锁链出手前受对手伤害时施加。全局有效，每只最多一层。");
    internal static readonly PetMarkDefinition OrchidSeal = Target("orchid_seal", "兰花印", "空谷·场下精力最高者承受，上场首次用威力技能额外消耗4PP，每层受到15点固伤。");
    internal static readonly PetMarkDefinition DuetLaw = Target("duet_law", "律典", "协律艾米·协律圣裁命中过的目标主动出招后叠层。同队携带协律迪莫时该次增加两层。换下清除。");
    internal static readonly PetMarkDefinition WhiteDaisy = Target("white_daisy", "小白菊", "隐逸·如花沐蕊每回合赋予一层，上限六层。夏虫朝菌召唤失败也能增加，换下清除。");
    internal static readonly PetMarkDefinition DanceCover = Self("dance_cover", "尬舞代受", "赫斯提亚·换下后优先承受敌方造成的伤害，直至赫斯提亚阵亡。");
    internal static readonly PetMarkDefinition SilkThread = Self("silk_thread", "蛛丝", "塞拉·悬丝织梦叠满三层且对手没有蛛网时清空并结网。换下清除。");
    internal static readonly PetMarkDefinition WinterPower = Self("winter_power", "极冰之力", "冬至·极地冰封首段及凌寒傲雪增加一层，第三层触发技能追加效果后清除。换下清除。");
    internal static readonly PetMarkDefinition EdictCount = Self("edict_count", "晓谕驱逐", "谟玛乌图·连续主动施放的偶数次触发驱逐。累计三次后失稳，受到对手先手攻击后会被驱逐。");
    internal static readonly PetMarkDefinition StrategyCount = Self("strategy_count", "妙算", "破东风孔明·出手前未受伤时在主动技能后获得一层。至少两层时主动威力技能打出克制伤害消耗一层。");
    internal static readonly PetMarkDefinition SummerSeed = Self("summer_seed", "寄生待触发", "硕果格兰·夏木阴阴触发后五回合内，对手下一只换上的宠物也会被寄生。");
    internal static readonly PetMarkDefinition CurseEntry = Self("curse_entry", "入场诅咒", "渡风·亚特共生体生效期间，对手换上的宠物自动获得诅咒。");
    internal static readonly PetMarkDefinition RingForm = Self("ring_form", "对戒形态", "形影宝戒·首格为魔法时以折扇登场，否则为水剑。对戒化形后切换。");
    internal static readonly PetMarkDefinition StarGlint = Self("star_glint", "星光印记", "幻象拉克丝·飞羽流光后手获得一层，先手消耗全部，每层增加50威力。");
    internal static readonly PetMarkDefinition DuetDomain = Self("duet_domain", "辉光时域", "协律迪莫·受到对手非主动技能伤害时赋予律典，同时携带协律艾米时该项增加两层。");
    internal static readonly PetMarkDefinition DawnMode = Self("dawn_mode", "晨曦形态", "晨曦凯露儿·华景长明有1点PP时为晨曦，耗尽或未携带时为初阳。");
    internal static readonly PetMarkDefinition Rationality = Self("rationality", "理智", "诺格佩勒·王权不落觉醒后按乾明四至的已知剩余PP显示。");
    internal static readonly PetMarkDefinition MedeaBacklash = Self("medea_backlash", "反噬", "美狄亚·远信遗音清空阵亡队友PP时获得。全局有效，自身阵亡清除。");
    internal static readonly PetMarkDefinition BlazeSeal = Target("blaze_seal", "豪炎之印", "豪炎战神、吉禄豪炎·仅显示能确定的目标。敌方至少四只存活且全体带印时清空。");
    internal static readonly PetMarkDefinition PitchExposed = Target("pitch_exposed", "高音易伤", "堇晶·受到来自施加方的伤害提升20%，换下解除。");
    internal static readonly PetMarkDefinition ChordTax = Target("chord_tax", "共鸣耗PP", "堇晶·出招额外消耗1PP，任一方换下解除。");
    internal static readonly PetMarkDefinition SunSigil = Self("sun_sigil", "日曜", "阿波罗·羲曜期间每次受伤叠层。日曜达到4层时相应技能必中，8层且有天气时必定暴击。");
    internal static readonly PetMarkDefinition PearlShell = Self("pearl_shell", "珍蚌", "嬉游·源远流长期间受伤获得珍蚌，达到六层时删除对手全技能1PP。");
    internal static readonly PetMarkDefinition OrderSigil = Self("order_sigil", "秩序", "判官弗兰克·双方技能类型、基础先手值、属性每项相同各增加一层。");
    internal static readonly PetMarkDefinition Provocation = Self("provocation", "挑衅", "判官弗兰克·守护秩序期间受伤叠层，最多五层。换下清除。");
    internal static readonly PetMarkDefinition Pitch = Self("pitch", "音调", "堇晶·先手获得高音，后手获得低音，互相替代。");
    internal static readonly PetMarkDefinition Chord = Self("chord", "共鸣曲", "堇晶·双方技能基础先手值相同时获得，换下解除。");
    internal static readonly PetMarkDefinition JusticePower = Self("justice_power", "正义之力", "白鸽侦探·和平使者后续回合造成不超过100点、受到至少200点伤害时各加一层，每回合各限一次。");
    internal static readonly PetMarkDefinition LotusDew = Self("lotus_dew", "荷露", "荷裳仙灵·先手时对方使用变化技能加一滴，使用威力技能减一滴。三滴可转莲花法宝。");
    internal static readonly PetMarkDefinition PalaceWood = Self("palace_wood", "尺木", "九龙壁·影响自身回复效果，尺木成璃未受伤分支将其全部转换为璃鳞。");
    internal static readonly PetMarkDefinition PalaceScale = Self("palace_scale", "璃鳞", "九龙壁·六层起凝彩拼鳞期间还会将物理伤害转为魔法伤害。九层时升龙乘云消耗六层，再按尺木补充。");
    internal static readonly PetMarkDefinition RidgeBlessing = Self("ridge_blessing", "瑞泽", "屋脊兽·携带祈瑞布泽时每次登场获得一层。龙魂覆雨消耗一层，雨落归墟末段清空。");
    internal static readonly PetMarkDefinition RidgeRain = Target("ridge_rain", "雨露", "屋脊兽·龙魂覆雨在两层起回复其他技能使用次数，三层起加强威力伤害。雨落归墟首段清空。");
    internal static readonly PetMarkDefinition LotusRelic = Self("lotus_relic", "莲花法宝", "荷裳仙灵·本局有效，玉立碧荷每滴荷露的基础回复为30点。");
    internal static readonly PetMarkDefinition LotusSpeed = Self("lotus_speed", "记录先手", "荷裳仙灵·记录本回合对方主动技能的基础先手值。");
    internal static readonly PetMarkDefinition Candy = Self("candy", "糖果", "空灵糖心·糖果总量取四个技能的PP上限之和。受伤和额外消耗PP会转化糖果。");
    internal static readonly PetMarkDefinition BombCandy = Self("bomb_candy", "炸弹糖", "空灵糖心·由糖果转化，每颗提升甜圈怒吼7点威力，上限120点。");
    internal static readonly PetMarkDefinition Festival = Self("festival", "庆典值", "橙阳庆灵·最多三点，两点起可为下一名上场队友提供免疫。");
    internal static readonly PetMarkDefinition FestivalNext = Self("festival_next", "庆典接替", "橙阳庆灵·下位队友获得一回合免疫，三点时单属性队友另获庆典状态。");
    internal static readonly PetMarkDefinition FestivalGuard = Self("festival_guard", "接替免疫", "橙阳庆灵·接替上场时获得一回合免疫。");
    internal static readonly PetMarkDefinition FestivalState = Self("festival_state", "庆典状态", "橙阳庆灵·单属性队友接替后，克制伤害的30%转为护盾，上限350，换下结束。");
    internal static readonly PetMarkDefinition BlueFlame = Self("blue_flame", "蓝焰", "恶魔伯爵·防控期间受伤每回合最多获得一层。每层减伤10%，上限70%。");
    internal static readonly PetMarkDefinition CorrosionWait = Self("corrosion_wait", "腐蚀待发", "遮天骨龙·对方下一只上场宠物获得腐蚀。");
    internal static readonly PetMarkDefinition Corrosion = Target("corrosion", "腐蚀", "遮天骨龙·受到伤害提高20%，造成伤害降低20%。换下或无间龙息后手命中时解除。");
    internal static readonly PetMarkDefinition Butterfly = Target("butterfly", "彩蝶", "百花灵童·主动技能按伤害段数赋予，每只宠物最多6只，换下保留。");
    internal static readonly PetMarkDefinition Pox = Target("pox", "天花", "灭世之尾·全队持续3回合，换宠不刷新期限。");
    internal static readonly PetMarkDefinition MagicOrbit = Target("magic_orbit", "魔法标记", "斯比奈鲁·太阳·疾风视界第三层触发额外固伤并清除，换下清除。");

    internal string Key { get; }
    internal string Name { get; }
    internal string Description { get; }
    internal bool SelfResource { get; }

    private PetMarkDefinition(string key, string name, string description, bool selfResource)
    {
        Key = key;
        Name = name;
        Description = description;
        SelfResource = selfResource;
        Definitions.Add(key, this);
    }

    private static PetMarkDefinition Self(string key, string name, string description) => new(key, name, description, true);
    private static PetMarkDefinition Target(string key, string name, string description) => new(key, name, description, false);

    internal TalentDisplayMark Create(string tip, string summary, string? count = null, MarkOrigin origin = MarkOrigin.Unspecified)
        => new(Key, tip, count, HoverOnly: SelfResource, Summary: summary) { Origin = origin };
}
