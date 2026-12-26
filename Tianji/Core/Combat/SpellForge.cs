namespace Tianji.Core.Combat;

/// <summary>已移除的会员施法兼容接口；不生成状态帧，不修改技能次数。</summary>
public static class SpellForge
{
    public const ushort MagicFlyWind = 513, MagicWaterBreath = 257, MagicBroomFly = 514;
    public const uint CmdMagicList = 0x030008, CmdStateChange = 0x03000F;
    public const int StateBodyLen = 45;
    public const byte MotionFloat = 2;
    public static bool Enabled { get => false; set { } }
    public static string LastNote => "社区版不提供会员及施法模拟功能。";
    public static bool IsBoostMagic(int id) => false;
    public static bool TryBoostMagicUse(ReadOnlySpan<byte> input, out byte[] output)
    {
        output = input.ToArray();
        return false;
    }
    public static byte[] BuildFlyState(uint uin, byte stateType = MotionFloat, uint vipDays = 30)
        => throw new NotSupportedException(LastNote);
    public static byte[] BuildLandState(uint uin, uint vipDays = 30)
        => throw new NotSupportedException(LastNote);
}
