using System.Buffers.Binary;

namespace Tianji.Core.Behavior;

/// <summary>
/// 不扫描 magic、不拼分片、不重建剩余缓冲；混合或未知发送必须按原路径处理。
/// </summary>
public static class VirtualMovementPolicy
{
    public const uint MovementCommand = 0x030005;

    public static bool ShouldSuppress(ReadOnlySpan<byte> data, bool enabled, uint account)
    {
        if (!enabled || account == 0 || data.Length < Adf.HeadLen || data.Length > Adf.HeadLen + ushort.MaxValue)
            return false;
        return BinaryPrimitives.ReadUInt16BigEndian(data) == Adf.Magic
            && BinaryPrimitives.ReadUInt32BigEndian(data[4..]) == MovementCommand
            && BinaryPrimitives.ReadUInt32BigEndian(data[8..]) == account
            && data.Length == Adf.HeadLen + BinaryPrimitives.ReadUInt16BigEndian(data[18..]);
    }
}
