using Tianji.Core.Net;

namespace Tianji.Core.Combat;

internal sealed record GuardianSelection(uint Species, uint Level);

/// <summary>官方守护UI只读查询；人物详情中的守护ID仅可见外观，不能代替此资料。</summary>
internal static class GuardianUiCodec
{
    internal const uint Command = 0x03227A;

    internal static GuardianSelection? Decode(ReadOnlySpan<byte> body)
    {
        if (body.IsEmpty || body.Length > 4096) return null;
        bool? success = null;
        uint? species = null, level = null;
        while (!body.IsEmpty)
        {
            if (!MatchContinuation.TakeField(ref body, out ulong tag, out ulong value, out var bytes)
                || tag >> 3 > 0x1fffffff) return null;
            switch (tag >> 3)
            {
                case 1:
                    if ((tag & 7) != 2 || success.HasValue) return null;
                    success = Success(bytes);
                    break;
                case 2:
                    if ((tag & 7) != 0 || species.HasValue || value > uint.MaxValue) return null;
                    species = (uint)value;
                    break;
                case 3:
                    if ((tag & 7) != 0 || level.HasValue || value > uint.MaxValue) return null;
                    level = (uint)value;
                    break;
            }
        }
        return success == true && species.HasValue && level.HasValue ? new(species.Value, level.Value) : null;
    }

    private static bool Success(ReadOnlySpan<byte> body)
    {
        bool seen = false;
        while (!body.IsEmpty)
        {
            if (!MatchContinuation.TakeField(ref body, out ulong tag, out ulong value, out _)
                || tag >> 3 > 0x1fffffff) return false;
            if (tag >> 3 != 1) continue;
            if ((tag & 7) != 0 || seen || value != 0) return false;
            seen = true;
        }
        return seen;
    }
}
