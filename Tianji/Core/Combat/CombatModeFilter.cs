namespace Tianji.Core.Combat;

public enum CombatModeDecision
{
    /// <summary>放行原帧。</summary>
    Pass,
    /// <summary>吞掉原帧，改发 <see cref="CombatModeResult.Replacement"/>。</summary>
    Replace,
}

/// <summary>拦截结果：替换体 + 需要追加发送的帧 + 给 UI 的提示文案。</summary>
public sealed record CombatModeResult(
    CombatModeDecision Decision,
    byte[]? Replacement,
    IReadOnlyList<(uint CmdId, byte[] Body)> FollowUps,
    string? Notice)
{
    public static readonly CombatModeResult Pass = new(CombatModeDecision.Pass, null, Array.Empty<(uint, byte[])>(), null);
}

/// <summary>
///
/// 证据：
///  - 活动拦截：cmdID 0x03214E（PTB_QueryActivities）→ 构造固定活动 ID {0x78B,0x934,0xC1D}
/// 并代发 0x0B0515、0x0B0651
///  - 任务拦截：cmdID 0x0E0001（SKT_QueryTaskInfoList）→ 发 [u32 -1][u16 0]，第 3 次起提示
/// </summary>
public sealed class CombatModeFilter
{
    public const uint QueryActivities = 0x03214E;   // PTB_QueryActivities
    public const uint QueryTaskList = 0x0E0001;     // SKT_QueryTaskInfoList
    /// <summary>任务列表数据（登录/查询后服务端推的 4KB 包；只挡 0x0E0001 不够）。</summary>
    public const uint TaskListData = 0x0E000A;
    public const uint ActivitiesFollowUp1 = 0x0B0515;
    public const uint ActivitiesFollowUp2 = 0x0B0651;

    /// <summary>入站拦截：0x030024 = T_CHINESE_PROTECTION（防沉迷推送）。
    /// </summary>
    public const uint ChineseProtection = 0x030024;

    // 以下三项属于对战模式的附加过滤规则。
    // 改成丢对应的**下行回包**：客户端看到的效果一样——发了请求、永远没回音。
    public const uint MagicGrowupInfo = 0x0E000C;   // SKT_QueryMagicGrowupInfo
    public const uint ActivityQuery228D = 0x03228D; // 0x0322xx 活动查询段，名字未知
    public const uint Query181000 = 0x181000;

    public const uint NewsQuery = 0x0326EF;

    /// <summary>
    /// 文案「对战模式屏蔽活动新闻，请关闭后再试！」。
    /// </summary>
    public static readonly byte[] NewsBlockedBody =
    {
        0x0A, 0x2C, 0x08, 0xFF, 0xFF, 0xFF, 0xFF, 0x0F, 0x12, 0x24,
        0xB6, 0xD4, 0xD5, 0xBD, 0xC4, 0xA3, 0xCA, 0xBD, 0xC6, 0xC1, 0xB1, 0xCE, 0xBB, 0xEE, 0xB6, 0xAF, 0xD0, 0xC2,
        0xCE, 0xC5, 0xA3, 0xAC, 0xC7, 0xEB, 0xB9, 0xD8, 0xB1, 0xD5, 0xBA, 0xF3, 0xD4, 0xD9, 0xCA, 0xD4, 0xA3, 0xA1,
    };

    /// <summary>对应 isCombatMode，默认开启（原版设置里“推荐”）。</summary>
    public bool Enabled { get; set; } = true;
    /// <summary>普通对战保留官方游玩指南；极限模式仍使用精简活动表。</summary>
    public bool PreserveOfficialGuide { get; set; } = true;

    /// <summary>任务查询被拦截的次数（原版 &gt;2 时弹“屏蔽任务档案”）。</summary>
    public int TaskQueryCount { get; private set; }

    /// <summary>极限活动替换体：原有1931/2356/3101和1112「修正性格」。
    /// 普通对战再保留2539官方指南；只恢复入口，不代发技能、修正或指南动作。</summary>
    public static readonly byte[] ExtremeActivitiesProbeBody = { 0x08, 0x8B, 0x0F, 0x08, 0xB4, 0x12, 0x08, 0x9D, 0x18, 0x08, 0xD8, 0x08 };
    // 2539为本机官方ActiveConfig/ui2539，protobuf field1 varint=08 EB 13；不新增上行请求。
    public static readonly byte[] ActivitiesProbeBody = { 0x08, 0x8B, 0x0F, 0x08, 0xB4, 0x12, 0x08, 0x9D, 0x18, 0x08, 0xD8, 0x08, 0x08, 0xEB, 0x13 };
    public byte[] ActivityBody => PreserveOfficialGuide ? ActivitiesProbeBody : ExtremeActivitiesProbeBody;

    public static readonly byte[] TaskProbeBody = { 0xFF, 0xFF, 0xFF, 0xFF, 0x00, 0x00 };

    /// <summary>入站帧是否转发给 Flash。对战模式开启时吞掉防沉迷推送。</summary>
    public bool ShouldForward(uint cmdId) => !(Enabled && cmdId is ChineseProtection or MagicGrowupInfo or ActivityQuery228D or Query181000);

    public CombatModeResult Intercept(uint cmdId)
    {
        if (!Enabled) return CombatModeResult.Pass;

        if (cmdId == QueryActivities)
        {
            var followUps = new (uint, byte[])[]
            {
                (ActivitiesFollowUp1, Array.Empty<byte>()),
                (ActivitiesFollowUp2, Array.Empty<byte>()),
            };
            return new CombatModeResult(CombatModeDecision.Replace, ActivityBody, followUps,
                "对战模式生效中，已屏蔽活动组件以显著优化对战流畅度。");
        }

        if (cmdId == QueryTaskList)
        {
            TaskQueryCount++;
            var notice = TaskQueryCount > 2
                ? "对战模式屏蔽任务档案，请关闭并重进游戏后再试。"
                : null;
            return new CombatModeResult(CombatModeDecision.Replace, TaskProbeBody,
                Array.Empty<(uint, byte[])>(), notice);
        }

        return CombatModeResult.Pass;
    }
}
