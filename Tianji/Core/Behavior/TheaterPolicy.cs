namespace Tianji.Core.Behavior;

/// <summary>
/// 剧院背景（基础设置 → 游戏选项 → 剧院背景）。
/// 0=默认（用配置里的官方场景码）1=就地（不切换场景）2=自选（用 TheatreScene）。
/// </summary>
public static class TheaterPolicy
{
    /// <summary>原版 config 的 BackgroundSceneCode 默认值。</summary>
    public const long OfficialScene = 10682369;

    /// <summary>返回要写进 FlashVars 的场景码；0 = 保持当前场景，不切换。</summary>
    public static long Resolve(int mode, double theaterScene, long officialScene = OfficialScene)
    {
        switch (mode)
        {
            case 1: return 0;                                  // 就地
            case 2:
            {
                var v = (long)Math.Round(theaterScene);
                return v > 0 && v <= int.MaxValue ? v : 0;      // 非法自选值退回"就地"
            }
            default: return officialScene > 0 ? officialScene : OfficialScene;
        }
    }

    public static string Name(int mode) => mode switch { 0 => "默认", 1 => "就地", 2 => "自选", _ => "默认" };

    /// <summary>
    /// 原版 config 的 DefaultQuality 档位 → 下拉框下标（低/中/高/极致）。
    /// 实测原版 DefaultQuality=2 就是「中品质」（TjMicroClient.config + 面板截图一致）。
    /// </summary>
    public static int QualityIndex(int defaultQuality) => defaultQuality switch
    {
        0 => 0,   // 低
        2 => 1,   // 中
        3 => 2,   // 高
        4 => 2,   // 旧版「极致」并入高，不再有 Best 档
        _ => 1,
    };

    /// <summary>下拉框下标 → 原版 config 值（低=0 / 中=2 / 高=3 / 极致=4）。</summary>
    public static int QualityValue(int comboIndex) => comboIndex switch
    {
        0 => 0,
        1 => 2,
        2 => 3,
        _ => 2,
    };

    /// <summary>画质档位下标（0 低 / 1 中 / 2 高），状态栏和 PlaybackPreset 用；真正写给 Flash 的见 <see cref="FlashQuality2"/>。</summary>
    public static int FlashQuality(int defaultQuality) => QualityIndex(defaultQuality);

    /// <summary>
    /// 2026-10-31 修正：以前把下标直接写进整数属性 <c>Quality</c>，但它的枚举是 0 Low / 1 High / 2 AutoLow / 3 AutoHigh，
    /// 不是 Low/Medium/High/Best —— 选「高品质」实际写的是 2 = AutoLow（自动低画质），所以高画质和低画质一样糊。
    /// </summary>
    public static string FlashQuality2(int index) => index switch { 0 => "low", 1 => "medium", _ => "high" };

    /// <summary>
    /// 战斗画质：开了「战斗降质」时，战斗中把 high 降到 medium，
    /// 「允许主动降低游戏画质，可显著提高对战流畅度。」low/medium 本来就不高于 medium，原样返回。
    /// </summary>
    public static string BattleQuality2(string normal, bool inBattle, bool lowerInBattle) =>
        inBattle && lowerInBattle && normal == "high" ? "medium" : normal;

    /// <summary>整数 <c>Quality</c> 兜底（Quality2 写不进去时）：只有 0 Low / 1 High 两档是固定画质。</summary>
    public static int FlashQualityLegacy(int index) => index <= 0 ? 0 : 1;

    public static string QualityName(int flashQuality) => flashQuality switch
    {
        0 => "Low", 1 => "Medium", 2 => "High", 3 => "Best", _ => "Medium",
    };

    /// <summary>缩放兼容（Scale=0 开）→ Flash ScaleMode 整数值：0 ShowAll / 1 NoBorder。</summary>
    public static int FlashScaleMode(int scale) => scale == 0 ? 0 : 1;
}
