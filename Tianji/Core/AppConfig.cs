using System.Text.Json;
using System.Text.Json.Nodes;
using Tianji.Core.Behavior;
using Tianji.Core.Combat;
using Tianji.Core.Replay;

namespace Tianji.Core;

/// <summary>
/// 配置模型。键名与原版 %APPDATA%\Tencent\Foreign\TjMicroClient\TjMicroClient.config 完全一致，
/// 因此可以直接读取/写回原版配置做对照测试。
/// </summary>
public sealed class AppConfig : System.Text.Json.Serialization.IJsonOnDeserialized
{
    private static readonly HashSet<string> RetiredResourceKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "MorphStrictMode", "UseMitm", "UseLocalProxy", "OfflineMode", "ResPrefetch",
        "ResPrefetchDefaultApplied", "ProxyRetired", "CompatModeHidden", "ExtremeSmooth"
    };

    void System.Text.Json.Serialization.IJsonOnDeserialized.OnDeserialized()
    {
        if (AdditionalSettings is null) return;
        foreach (var key in AdditionalSettings.Keys.Where(RetiredResourceKeys.Contains).ToArray())
            AdditionalSettings.Remove(key);
    }

    // Older clients can migrate known keys without dropping settings written by a newer client.
    [System.Text.Json.Serialization.JsonExtensionData]
    public Dictionary<string, JsonElement>? AdditionalSettings { get; set; }
    private JsonObject? envelope;
    public bool AttributeEquation { get; set; } = true;
    public bool ElementalEater { get; set; } = true;
    public bool FlowerPicker { get; set; } = true;
    public bool GangQiRecorder { get; set; }
    /// <summary>仅在本窗口目录输出实战快照，启动时读取。</summary>
    public bool ExportBattleState { get; set; }
    /// <summary>己方队伍快照锁定开启：旧配置写 false 也不生效，不提供关闭入口。</summary>
    public bool ExportTeamSnapshot
    {
        get => true;
        set { }
    }
    public long BackgroundSceneCode { get; set; } = 10682369;
    public int CombatModeData { get; set; } = 1;
    public long CombatRecordFlags { get; set; }
    public int ConciseState { get; set; }
    public bool LiveModeEnabled { get; set; }
    public int DefaultQuality { get; set; } = 2;
    public int FrameRateMode { get; set; } = 1;
    public int IdealWorkingSize { get; set; } = 400;
    public bool IsAutoContinuation { get; set; } = true;
    public bool IsAutoManagement { get; set; } = true;
    public bool IsAutoRecovery { get; set; } = true;

    /// <summary>天梯后防禁赛（2026-11-03）：天梯/自由对局结束后自动跳到宠物园，玩家自己打一只野怪，打完自动回大剧院。</summary>
    public bool AntiBanAfterLadder { get; set; } = true;

    /// <summary>防禁赛用的野怪场景。</summary>
    public ushort AntiBanWildScene { get; set; } = 18;

    /// <summary>防禁赛野怪的 rivalID。</summary>
    public uint AntiBanWildRivalId { get; set; } = 10;
    public bool IsCombatMode { get; set; } = true;
    [System.Text.Json.Serialization.JsonIgnore] public bool ExtremeSmooth => false;
    public string ExtremeSmoothBackground { get; set; } = ""; // 兼容旧配置，不再读取；极限流畅统一使用163。
    public string ExtremeBackgroundImageId { get; set; } = ""; // 本机归一化静态PNG的SHA256文件名，空=163；不保存原路径。
    public bool IsCombatRecordEnabled { get; set; }
    public bool IsDetectEnabled { get; set; } = true;
    public bool IsDetectionFloating { get; set; }

    /// <summary>战斗播报浮窗开关（对战助手 → 快捷区那颗勾，2026-11-07 用户要求放到本阵点兵旁边）。</summary>
    public bool IsBroadcastFloating { get; set; }
    public bool IsBroadcastExpanded { get; set; }
    /// <summary>播报首选字号（磅）；每条长消息按窗口宽度缩小，拉宽后恢复。独立窗与直播共用。</summary>
    public float BroadcastFontPt { get; set; } = 10.5f;
    public bool IsStuckMonitor { get; set; } = true;   // 卡秒检测：按回合结算时序判定并提醒
    public bool IsMatchGuard { get; set; } = true;     // 卡匹配监测：0xB0001 后 5s 未进战斗留证据
    public bool MicroPreparationCheck { get; set; }   // 微操检查：只读背包快照
    public bool IsCardModelProbe { get; set; } = true; // 卡模探针：只记录 0xB0003 索引/技能，不改包
    public bool IsSwapFix { get; set; } = true;
    public bool BlockForeignMinimize { get; set; } = true;
    public bool BackgroundGuardAutoStart { get; set; } = true;
    public bool IsEmergencyScheduled { get; set; }       // 兼容旧配置；自动预约已停用，监测不能触发脱战。
    public bool IsNonDeletableMl { get; set; } = true;   // 免删统计：机器学习
    public bool IsNonDeletableBlock { get; set; }
    public bool IsMachineLearning { get; set; } = true;
    public bool IsMediaMuted { get; set; } = true;
    public bool IsPreparednessEnabled { get; set; } = true;
    public bool IsQuickTooltip { get; set; } = true;
    public bool IsToolBarShown { get; set; } = true;

    [System.Text.Json.Serialization.JsonIgnore] public bool IsVipImitationEnabled { get => false; set { } }
    /// <summary>虚空位移：仅抑制完整的原生普通移动请求；默认关闭，不发送补偿帧。</summary>
    public bool IsVirtualMovement { get; set; }

    /// <summary>拒绝共享屏蔽名单内的玩家发来的自由对战邀请。</summary>
    public bool RejectStallChallenges { get; set; } = true;

    /// <summary>
    /// 缩放兼容（下次启动生效）：勾上 = DPI 系统感知，界面按系统 DPI 放大一次（字/图片按真实像素），
    /// 屏幕装不下 959x795 时自动等比缩小；不勾 = 纯 DPI 不感知 + 强制 1:1，Windows 整窗位图拉伸（改之前的行为）。
    /// 见 Core/Behavior/DpiPolicy.cs。
    /// </summary>
    public bool UiAutoScale { get; set; } = true;


    /// <summary>中央倒计时原速补丁（只替换 CombatPluginLib 里的 PromptTxtLogic）。默认开。</summary>
    public bool CombatCountdownFix { get; set; } = true;
    public bool LegacyCombatUi48 { get; set; }

    /// <summary>自定义压血方案（JSON）：槽位 / 目标 HP / 技能 / 最多场次。</summary>
    public string PressurePlansJson { get; set; } = "";
    [System.Text.Json.Serialization.JsonPropertyName("CustomPressurePreferencesJson")]
    public string CustomPressurePreferencesJson { get; set; } = "";
    [System.Text.Json.Serialization.JsonPropertyName("SkillPressurePreferences")]
    public Dictionary<uint, JsonElement> SkillPressurePreferences { get; set; } = new();

    /// <summary>
    /// 回放助手「录制」：对局帧录到 %APPDATA%\Tianji\replays。
    /// 2026-11-27 用户要求：录制锁死，不允许玩家关闭（录屏 RecordVideo 不受影响）。
    /// 读取旧配置里的 false 也按 true 处理，写入时恒为 true。
    /// </summary>
    public bool RecordBattles
    {
        get => true;
        set { }
    }
    public Dictionary<uint, SharedDataAcceptance> SharedDataAcceptances { get; set; } = new();
    public HashSet<uint> SharedDataDefaultsHandled { get; set; } = new();

    /// <summary>QQ 群口令验证：本机通过的时间点、绑定的 QQ 与设备（换设备要重新验证）。</summary>
    public DateTimeOffset? AccessVerifiedUntil { get; set; }
    public uint AccessVerifiedQq { get; set; }
    public string? AccessVerifiedDevice { get; set; }

    /// <summary>2026-11-18：上次验证成功的服务器入口（主域名/国内镜像），同机下次优先用它。30 天有效。</summary>
    public string? PreferredLicenseBaseUrl { get; set; }
    public DateTimeOffset? PreferredLicenseBaseUrlAt { get; set; }

    /// <summary>回放助手「录制范围」：玩家模式默认开启，野怪/NPC须用户手动开启。</summary>
    public bool RecordLadder { get; set; } = true;
    public bool RecordElement { get; set; } = true;
    public bool RecordFree { get; set; } = true;
    public bool RecordWild { get; set; } = false;

    /// <summary>封包例程（压防控/压精力）开关：改成原样发 hex 之前先关着，避免把连接打坏。</summary>
    public bool EnablePacketRoutines { get; set; } = true;

    /// <summary>界面缩放：0 = 按屏幕自动适配；0.4~1.25 = 固定比例（1280×800 这类小屏用）。</summary>
    public double UiScale { get; set; }

    private int _windowScalePercent = 100;
    /// <summary>整窗比例。缺省、旧版自动值和无效值均按 100% 加载。</summary>
    public int WindowScalePercent
    {
        get => _windowScalePercent;
        set => _windowScalePercent = value is 75 or 100 or 125 or 150 or 175 or 200 ? value : 100;
    }

    /// <summary>游戏登录 QQ 与授权 QQ 不一致时提示并退出（防串号）。</summary>
    public bool EnforceQqMatch { get; set; } = true;
    public bool IsWatcherEnabled { get; set; } = true;
    public bool IsWebBrowserSilent { get; set; } = true;

    /// <summary>
    /// 天机聊天默认关闭。手动开启后可在标题栏收信，点击入口才展开聊天窗。
    /// </summary>
    public bool TianjiChatEnabled { get; set; }
    public List<string> TianjiChatPhrases { get; set; } = ["快点啊，等到花都谢啦～", "给一把吧，这把晋级赛兄弟"];
    /// <summary>兼容旧版的默认开启标记，避免旧版再次强制开启。</summary>
    public bool TianjiChatDefaultApplied { get; set; }
    public bool TianjiChatOptInMigrated { get; set; }

    // 基础设置页新增项（原版 config 里没有对应键的，先用独立键保存）
    public bool ReplayOnly { get; set; }

    /// <summary>战斗降质：战斗中高画质自动降到中画质，出战斗恢复（为了战斗稳定 24 帧；默认开）。见 TheaterPolicy.BattleQuality2。</summary>
    public bool BattleLowerQuality { get; set; } = true;
    private int _theaterMode;
    public int TheaterMode { get => _theaterMode; set => _theaterMode = value == 1 ? 1 : 0; }          // 0=默认 1=就地
    public double TheaterScene { get; set; } = 163.1;
    /// <summary>自选剧院背景的 sceneVer：0=自动取该图最新版本，1..9=指定版本（老图/新图）。</summary>
    public int TheaterSceneVer { get; set; }


    [System.Text.Json.Serialization.JsonIgnore] public bool VipImitation { get => false; set { } }
    /// <summary>娱乐助手·动画屏蔽（位标志，见 SocketTap.AnimBlock*）。默认全关。</summary>
    public int AnimBlock { get; set; }
    public bool AutoContinueMatch { get; set; }
    public bool ElementAutoManagement { get; set; }
    public bool LockLadderInElementMode { get; set; }
    /// <summary>洛克征召：上次选的赛制（true = 魔力赛制，每队 ≤ 16）。</summary>
    public bool RecruitMagic { get; set; }
    /// <summary>回放助手「录屏」：PVP 对局自动录成 MP4（显卡编码，默认关），打完可导出。见 Core/Media/GameRecorder.cs。</summary>
    public bool RecordVideo { get; set; }
    /// <summary>宠物助手·阵容管理「记录装备」：存方案时连每只宠物的装备一起记（带宠后自动穿回）。</summary>
    public bool TeamRecordEquip { get; set; }
    /// <summary>录屏帧率：24 / 30 / 60（默认 24，和游戏本身一致）。</summary>
    public int RecordVideoFps { get; set; } = 24;
    /// <summary>录屏画质：0 流畅 720p / 1 高清 1080p / 2 原画（默认流畅）。</summary>
    public int RecordVideoQuality { get; set; }
    /// <summary>一次性迁移标记：模仿会员改成默认关（只强制一次）。</summary>
    public bool VipDefaultApplied { get; set; }

    /// <summary>「加入社群」用的完整加群链接（qun.qq.com/universal-share/…），优先级最高。</summary>
    public string QqGroupUrl { get; set; } = "";
    /// <summary>官方 QQ 群「天机微端」（群号 1125266802）的分享链接：QqGroupUrl 没填时用它。</summary>
    public const string DefaultQqGroupUrl = "https://qm.qq.com/q/UvdB0sNTyK";
    /// <summary>「折叠顶栏」：收起最上面的工具栏（窗口变矮一个工具栏高），记住状态。</summary>
    public bool FoldToolbar { get; set; }
    /// <summary>界面样式 false = 经典（默认）/ true = 紧凑（GameForm.Compact.cs）。</summary>
    public bool CompactUi { get; set; }
    /// <summary>首次启动使用说明已经展示；外观助手仍可随时重新打开。</summary>
    public bool HelpShownOnce { get; set; }
    /// <summary>平行视界—— 主窗只留工具栏 + 游戏画面，下面的标签页 / 计数区拆成独立的「拓展功能」窗口（GameForm.Parallel.cs）。</summary>
    public bool ParallelView { get; set; }
    /// <summary>「加入社群」用的 QQ 群号（走 mqqapi 唤起群卡片）。</summary>
    public string QqGroup { get; set; } = "1125266802";
    /// <summary>「加入社群」用的加群二维码 key（qm.qq.com/cgi-bin/qm/qr?k=… 里的 k），优先于群号。</summary>
    public string QqGroupKey { get; set; } = "";
    public bool WindowSnap { get; set; }
    public bool MisclickGuard { get; set; } = true;   // 2026-11-01 用户：误点保护默认开（刷新重登 / 更换房间会先确认）
    /// <summary>一次性迁移标记：老配置里的误点保护强制开一次（之后玩家关掉不会再被改回来）。</summary>
    public bool MisclickGuardDefaultApplied { get; set; }
    public bool SuppressErrors { get; set; } = true;

    /// <summary>剧院免时：勾选后自动待在 144 大剧院（大剧院内游戏时长暂停，不消耗防沉迷）。</summary>
    public bool TheaterFree { get; set; }

    // 仅兼容旧配置，直连不读取 GameRelay。
    public bool GameRelay { get; set; }
    // 界面写入，连接线程读取。两个选项均由本窗口用户主动开启。
    private volatile bool _resistSwapRefresh, _interceptRoundZero;
    public bool ResistSwapRefresh { get => _resistSwapRefresh; set => _resistSwapRefresh = value; }
    public bool InterceptRoundZero { get => _interceptRoundZero; set => _interceptRoundZero = value; }
    public bool DirectDefaultApplied { get; set; }
    internal bool ProtectionChannelRequested => ResistSwapRefresh || InterceptRoundZero;

    /// <summary>
    /// 阵亡去重：
    /// 同一回合里同一只宠已经 0 血后，后面重复的**伤害记录**不再写血——
    /// 既不重复触发阵亡规则，也不让陈旧的非 0 记录把它写活。回血/全体血量快照不受影响。
    /// 原生不只是播报去重，还涉及本地收到的 HP 记录回写（见 docs/VERIFY_SWAPFIX_20261102.md）。
    /// </summary>
    public bool IsDedupDeath { get; set; }


    public bool QuickHide { get; set; }
    public int OptimizationCycle { get; set; } = 60000;
    public int Scale { get; set; } = 1;
    public decimal SpeedFactor { get; set; } = 1.00m;
    public bool PlaybackSpeedMigrated { get; set; }
    public bool ShowGameFps { get; set; } = true;
    public int GamePresentationRate { get; set; } = 24;
    public RifeLoadProfile GameInterpolationLoad { get; set; } = RifeLoadProfile.Balanced;
    public bool GameReducedInferenceSize { get; set; }
    public GameFrameBackend GameFrameBackend { get; set; }
    public bool MuteGameAudio { get; set; }

    // 对战助手 → 辅助功能：计数助手 / 本阵点兵上的标记开关（默认全开，保持原行为）
    public bool MarkNaiWei { get; set; } = true;      // 奶位高亮（被治疗目标名字深蓝）
    public bool MarkDance { get; set; } = true;       // 希柯莉：舞伴 / 裁虹 / 烬羽
    public bool MarkYinYang { get; set; } = true;     // 游侠：阳 / 阴
    public bool MarkDemon { get; set; } = true;       // 武圣：魔障
    public bool MarkKuangShi { get; set; } = true;    // 狂狮/鏖斗：斗气 / 白堕 / 禁锢
    public bool MarkLingYa { get; set; } = true;      // 泷景/灵芽：灵露 / 灵能 / 强n / 芽
    public bool MarkSalem { get; set; } = true;       // 塞勒姆：旋律 / 吟唱 / 魔能 / 魅惑
    public bool MarkZhanYe { get; set; } = true;      // 斩业
    public bool MarkStages { get; set; } = true;      // 强化 / 弱化层数
    public bool MarkStatus { get; set; } = true;      // 旧版原版状态总开关，给未单独设置的项作默认值
    public bool? MarkControlStatus { get; set; }
    public bool? MarkOtherStatus { get; set; }
    public bool? MarkImmuneStatus { get; set; }
    public bool? MarkImmuneDebuff { get; set; }
    public bool? MarkImmuneExpel { get; set; }
    public bool? MarkExtraPp { get; set; }
    public bool? MarkShield { get; set; }
    public bool MarkEquation { get; set; } = true;    // 属性方程（御械女帝血脉）
    public bool MarkBud { get; set; } = true;         // 花蕾·滋养（辛西娅血脉）
    public bool MarkLayer { get; set; } = true;       // 层岚（层岚风切 2483）
    public bool MarkGangQi { get; set; } = true;      // 罡气（巴哈姆特 3172）
    public bool MarkGuard { get; set; } = true;       // 旧配置兼容：未单独设置时作为防控读数的初始值
    public bool? MarkGuardReadouts { get; set; }      // 战况防控读数与卡片「防」
    // 标记显示开关（对战助手 → 辅助功能）
    public bool MarkQiYun { get; set; } = true;       // 气蕴沧溟剩余回合（卡片「气」+ 播报行）
    public bool MarkShiYuan { get; set; } = true;     // 噬元械龙（圣湮伊莱娜血脉）威力加成
    public bool MarkChongNeng { get; set; } = true;   // 充能机甲（噬元械龙血脉）a / b
    public bool MarkQingFu { get; set; } = true;      // 鬻财 / 青蚨（赑瑞玄龟血脉）
    public bool MarkHeavenFire { get; set; } = true;  // 朱雀火羽与目标身上的天火
    public bool MarkRuinQi { get; set; } = true;      // 煌明火王的墟之气层数
    public bool MarkMedea { get; set; } = true;       // 化奶候选高亮与美狄亚遗音印记
    public bool MarkOrpheus { get; set; } = true;     // 目标音阶 / 本局协奏，以及自身移调 / 转调
    public bool MarkTalentResources { get; set; } = true; // 新血脉自身资源悬停与其施加的目标印记
    /// <summary>新机制逐项显示；缺键继承原血脉资源开关，显式选择独立保存。</summary>
    public Dictionary<string, bool> BattleDisplayMarks { get; set; } = new(StringComparer.Ordinal);
    /// <summary>玩家指定的标记顺序；空列表使用默认分类顺序，只影响展示。</summary>
    public List<string> MarkDisplayOrder { get; set; } = new();
    public List<string>? MarkGroupDisplayOrder { get; set; }
    /// <summary>整组图标显示；null或缺键默认显示，不删除排序偏好。</summary>
    public Dictionary<string, bool>? MarkGroupVisibility { get; set; }
    /// <summary>标记栏固定展开完整空间；默认false，沿用按可见图标数自动展开。</summary>
    public bool FixedMarkBarHeight { get; set; }
    public List<string>? TianjiCounterDisplayOrder { get; set; }
    /// <summary>血脉自身标记的独立顺序；null仅兼容旧混合排序，空列表表示用户恢复血脉默认。</summary>
    public List<string>? BloodlineMarkDisplayOrder { get; set; }
    /// <summary>播报顶部摘要五类内容的顺序；独立于图标与旧血脉悬停排序。</summary>
    public List<string> BattleSummaryOrder { get; set; } = new();
    /// <summary>顶部摘要类别开关；缺键默认显示，独立于图标和血脉悬停。</summary>
    public Dictionary<string, bool> BattleSummaryVisibility { get; set; } = new(StringComparer.Ordinal);
    /// <summary>基础功能·战斗显示·天机计数·禁疗：只影响计数助手/本阵点兵；旧配置缺键默认开，显式false保留。</summary>
    public bool MarkHealingBlock { get; set; } = true;
    public bool MarkHits { get; set; } = true;        // 连段和隐式结算的编号
    // 四项播报默认开启，可在「对战助手 → 辅助功能」中分别关闭。
    public bool MarkWeather { get; set; } = true;      // [天气] 开始 / 剩 N 回合 / 结束
    public bool MarkShieldBreak { get; set; } = true;  // 「X的护盾被打破」
    public bool MarkPpUsed { get; set; } = true;       // 「X的「技能名」PP 用完了」
    public bool MarkHpSum { get; set; } = true;        // 每回合末尾 [精力] 小结
    public string Version { get; set; } = "4.6.6";

    /// <summary>界面字体：空 = 默认 Microsoft YaHei UI；<see cref="UiFontFile"/> 非空时优先用本地字体文件。</summary>
    public string UiFontFamily { get; set; } = "";
    /// <summary>界面字号（磅），默认 9。</summary>
    public float UiFontSize { get; set; } = 9f;
    /// <summary>「本地载入」的字体文件（复制到 %APPDATA%\Tianji\fonts）。</summary>
    public string UiFontFile { get; set; } = "";
    /// <summary>兼容既有字体配置与皮肤包的字号倍率；独立于整窗比例。</summary>
    public int UiFontScale { get; set; } = 100;
    /// <summary>全局设置·高差：文字上下微调像素（-6~6；换字体后基线偏了用）。</summary>
    public int UiTextOffset { get; set; }
    /// <summary>控件色彩：宠物信息（卡片底）/ 当前登场宠物 / 高亮名称（奶位名字）。</summary>
    public string ColorCard { get; set; } = "";
    public string ThemeArtworkId { get; set; } = "";
    public string ThemeChromeStyle { get; set; } = "";
    /// <summary>独立客户端 UI 皮肤；不包含游戏场景、战斗背景或功能设置。</summary>
    public ClientUiSkin? ClientUiTheme { get; set; }
    // 单独保存外壳选择，旧客户端仍能读取白名单内的 ClientUiTheme 配色。
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool ClientUiCardWorkspace { get; set; }
    public string ColorCardHover { get; set; } = "";
    /// <summary>null兼容旧“当前宠物”误存的ColorCardHover；空字符串明确恢复默认黄底。</summary>
    public string? ColorCardActive { get; set; }
    [System.Text.Json.Serialization.JsonIgnore]
    public string EffectiveCardActiveColor => ColorCardActive ?? ColorCardHover ?? "";
    public string ColorMilkName { get; set; } = "";
    /// <summary>工具栏项：隐藏的工具栏按钮（逗号分隔，按钮名）。默认隐藏「修复白屏」。</summary>
    public string ToolbarHidden { get; set; } = "修复白屏";
    /// <summary>全局设置：国风底蕴（暖色宣纸配色）/ 深色适配（窗口深色标题栏）/ 托盘图标。</summary>
    public bool ThemeGuofeng { get; set; }
    public bool ThemeDark { get; set; }
    public bool TrayIcon { get; set; }

    /// <summary>QQ 号（登录后写入，用于“记住上次登录”）。</summary>
    public string LastUin { get; set; } = "";

    /// <summary>
    /// 只用来做一次性导入（配置种子、免删技能库、阵容方案等），天机自己的文件一律写 <see cref="OwnDir"/>。
    /// </summary>
    public static string Dir =>
        Path.Combine(OwnDir, "unused-legacy");

    /// <summary>天机自己的配置目录（%APPDATA%\Tianji）。所有读写都在这里：配置、缓存、头像、日志、登录缓存、阵容方案。</summary>
    public static string OwnDir =>
        Path.Combine(AppContext.BaseDirectory, "community-data");

    internal const int MaxWindows = 10;
    internal static int InstanceSlot { get; set; }
    internal static string WindowDirectory(string root, int slot) =>
        slot <= 1 ? root : Path.Combine(root, "windows", "slot-" + slot);
    internal static string WindowDir => WindowDirectory(OwnDir, InstanceSlot);
    internal static string LoginBrowserDir => Path.Combine(WindowDir, "WebView2");

    /// <summary>
    /// 。之后两边各管各的。
    /// </summary>
    public static string OwnPath(string relative, bool seedFromLegacyDirectory = false)
    {
        var p = Path.Combine(OwnDir, relative);
        if (seedFromLegacyDirectory && !File.Exists(p))
        {
            try
            {
                var src = Path.Combine(Dir, relative);
                if (File.Exists(src))
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(p)!);
                    File.Copy(src, p, overwrite: false);
                }
            }
            catch { }
        }
        return p;
    }

    /// <summary>
    /// 天机配置文件 —— 唯一写入目标。
    /// 。现在只读它做一次性迁移，绝不写。
    /// </summary>
    public static string FilePath => Path.Combine(WindowDir, "tianji.config");

    public static string LegacyFilePath => Path.Combine(Dir, "TjMicroClient.config");

    public static AppConfig Load() => InstanceSlot <= 1
        ? Load(FilePath, LegacyFilePath)
        : Load(FilePath, Path.Combine(OwnDir, "tianji.config"), newWindow: true);

    /// <summary>
    /// 可指定路径的加载（测试/迁移用）。file 不存在时从 seedFile 读一次（只读），并写到 file。
    /// 一次性迁移标记写进 file，不碰 seedFile。
    /// </summary>
    public static AppConfig Load(string file, string? seedFile) => Load(file, seedFile, newWindow: false);

    internal static AppConfig Load(string file, string? seedFile, bool newWindow)
    {
        AppConfig cfg;
        bool seeded = false;
        string? original = null;
        try
        {
            if (File.Exists(file))
            {
                original = File.ReadAllText(file);
                cfg = Parse(original);
            }
            else if (!string.IsNullOrEmpty(seedFile) && File.Exists(seedFile))
            {
                cfg = Parse(File.ReadAllText(seedFile));
                if (newWindow)
                {
                    // 新窗口沿用界面设置和本机群验证，游戏账号及各账号的同意记录由本窗口建立。
                    cfg.LastUin = "";
                    cfg.AdditionalSettings = null;
                    cfg.envelope = null;
                    cfg.SharedDataAcceptances = new();
                    cfg.ExportBattleState = false;
                    cfg.SharedDataDefaultsHandled = new();
                }
                else
                {
                    cfg.ConciseState = 0;
                    cfg.LiveModeEnabled = false;
                }
                seeded = true;
            }
            else
            {
                cfg = new AppConfig();
            }
        }
        catch { cfg = new AppConfig(); }

        bool changed = seeded;
        // 旧版将默认勾选也写为 true，无法区分手选。只迁移一次，新建窗口也从直连开始。
        if (!cfg.DirectDefaultApplied || (seeded && newWindow))
        {
            cfg.ResistSwapRefresh = cfg.InterceptRoundZero = false;
            cfg.DirectDefaultApplied = true;
            changed = true;
        }
        if (!cfg.PlaybackSpeedMigrated)
        {
            cfg.SpeedFactor = 1.00m;   // 旧档位从未改变过 Flash 的播放速度。
            cfg.PlaybackSpeedMigrated = true;
            changed = true;
        }
        if (!cfg.VipDefaultApplied)
        {
            cfg.VipImitation = false;       // 默认关，进游戏里问玩家要不要开
            cfg.VipDefaultApplied = true;
            changed = true;
        }
        if (!cfg.MisclickGuardDefaultApplied)
        {
            cfg.MisclickGuard = true;      // 误点保护默认开（只强制这一次；关掉后不会再被改回来）
            cfg.MisclickGuardDefaultApplied = true;
            changed = true;
        }
        if (!cfg.TianjiChatOptInMigrated)
        {
            // 默认开启时期的配置没有区分自动勾选和手动勾选。更早默认关闭时保存的选择可以沿用。
            if (cfg.TianjiChatDefaultApplied) cfg.TianjiChatEnabled = false;
            cfg.TianjiChatDefaultApplied = true;
            cfg.TianjiChatOptInMigrated = true;
            changed = true;
        }
        if (original != null && ClientNativeServices.Enabled("CONFIG") && NativeConfig.Value is {} normalizer)
        {
            var bytes = ClientNativeServices.Transform(normalizer,System.Text.Encoding.UTF8.GetBytes(original));
            if (bytes != null)
            {
                // Newer managed fields and higher precision settings must survive an older core.
                var candidate = Parse(System.Text.Encoding.UTF8.GetString(bytes));
                if (SameSetting(candidate.SerializeEnvelope(),cfg.SerializeEnvelope()))
                {
                    cfg = candidate;
                    Interlocked.Increment(ref ClientNativeServices.ConfigHits);
                }
            }
        }
        if (changed)
        {
            try { cfg.Save(file); } catch { }
        }
        return cfg;
    }

    private static AppConfig Parse(string json)
    {
        var root = JsonNode.Parse(json)!.AsObject();
        var node = root["config"]?.AsObject();
        if (node is null) return new AppConfig();
        var cfg = node.Deserialize<AppConfig>(new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? new AppConfig();
        cfg.envelope = new JsonObject();
        foreach (var entry in root)
            if (entry.Key is not ("config" or "version" or "lastUin"))
                cfg.envelope[entry.Key] = entry.Value?.DeepClone();
        cfg.LastUin = root["lastUin"]?.GetValue<string>() ?? cfg.LastUin;
        return cfg;
    }

    public void Save() => TrySave(FilePath);

    public bool TrySave() => TrySave(FilePath);

    /// <summary>写天机自己的配置文件（默认 %APPDATA%\Tianji\tianji.config）。</summary>
    public void Save(string file) => TrySave(file);

    private static readonly Lazy<NativeCoreReader.Transform?> NativeConfig = new(() =>
        NativeCoreReader.Bind<NativeCoreReader.Transform>("tjc_config_normalize"));

    private static bool SameSetting(JsonNode? left,JsonNode? right)
    {
        if (left is JsonObject a && right is JsonObject b)
            return a.Count == b.Count && a.All(p=>b.TryGetPropertyValue(p.Key,out var v) && SameSetting(p.Value,v));
        if (left is JsonArray x && right is JsonArray y)
            return x.Count == y.Count && x.Zip(y).All(p=>SameSetting(p.First,p.Second));
        if (JsonNode.DeepEquals(left,right)) return true;
        if (left?.GetValueKind()!=JsonValueKind.Number || right?.GetValueKind()!=JsonValueKind.Number) return false;
        // Decimal JSON can carry formatting-only trailing zeros. Avoid rounding arbitrary extension numbers.
        static string TrimFraction(string number) => number.Contains('.') && number.IndexOfAny(['E','e']) < 0
            ? number.TrimEnd('0').TrimEnd('.') : number;
        return TrimFraction(left.ToJsonString()) == TrimFraction(right.ToJsonString());
    }

    private JsonObject SerializeEnvelope()
    {
        var root = envelope?.DeepClone().AsObject() ?? new JsonObject();
        root["config"] = JsonSerializer.SerializeToNode(this);
        root["version"] = Version;
        root["lastUin"] = LastUin;
        return root;
    }

    public bool TrySave(string file)
    {
        try
        {
            var dir = Path.GetDirectoryName(file);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var root = SerializeEnvelope();
            string temporary = file + ".tmp-" + Guid.NewGuid().ToString("N");
            try
            {
                File.WriteAllText(temporary, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
                File.Move(temporary, file, overwrite: true);
            }
            finally { try { File.Delete(temporary); } catch { } }
            return true;
        }
        catch { return false; }
    }
}
