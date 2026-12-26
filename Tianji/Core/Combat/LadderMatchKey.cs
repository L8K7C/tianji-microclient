namespace Tianji.Core.Combat;

/// <summary>
/// 天梯匹配 key —— 官方 <c>LadderMatchSystemDP.generateKey(uin, score, battleCount, dailyChallengeCount)</c>
/// 。
///
/// 它不是常量：把「自己的 uin + 胜点 + 总场数 + 今日剩余次数」压成一个 u32，填进 0x0B0519 C2S 的 uin 字段。
/// 四个输入里 uin 本地有，另三个都在 0x0B0514 的个人战绩回包里（winPoint / allNums / leftPlayTimes）。
/// </summary>
public static class LadderMatchKey
{
    public static uint Compute(uint uin, uint score, uint battleCount, uint dailyChallengeCount)
    {
        uint low = dailyChallengeCount & 0x0F;
        uint mixed = (uin ^ (battleCount << 13)) + ((score & 0x03FF) << 10) + (low << 6);
        mixed ^= mixed >> 16;
        return mixed ^ (mixed >> 13);
    }
}
