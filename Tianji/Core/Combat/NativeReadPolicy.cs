using System.Buffers;

namespace Tianji.Core.Combat;

internal static class NativeReadPolicy
{
    internal static readonly RuleDisplayMode Mode = NativeRuleDisplay.ParseMode(
        Environment.GetEnvironmentVariable("TIANJI_NATIVE_DECODE") ?? Environment.GetEnvironmentVariable("TIANJI_NATIVE_RULES") ?? "0");
    internal static long Fights, Headers, Differences, Fallbacks;

    internal static FightResult Fight(byte[] body)
    {
        if (Mode != RuleDisplayMode.Managed && body.Length <= ushort.MaxValue)
        {
            if (NativeCoreReader.FightView.Value is { } decode)
            {
                var view = ArrayPool<byte>.Shared.Rent(body.Length);
                try
                {
                    int n = NativeCoreReader.Call(decode, body, view.AsSpan(0, body.Length));
                    if (n >= 4 && n <= body.Length)
                    {
                        var typed = CombatCodec.ReadFight(new CombatReader(view, n, Mode == RuleDisplayMode.Shadow ? body : null));
                        if (typed.Trailing != 0 || n < body.Length && typed.CombatResInfo == null)
                            throw new InvalidDataException("native view length");
                        typed.Trailing = body.Length - n;
                        Interlocked.Increment(ref Fights);
                        return typed;
                    }
                    // Classify a rejection only if the managed decoder accepts the same input.
                    var managed = CombatCodec.DecodeFightResult(body, null);
                    Interlocked.Increment(ref Differences);
                    return managed;
                }
                catch (InvalidDataException) { Interlocked.Increment(ref Differences); }
                catch (CombatDecodeException) when (body.Length >= 4)
                {
                    // Preserve the reference exception for malformed wire input.
                    var managed = CombatCodec.DecodeFightResult(body, null);
                    Interlocked.Increment(ref Differences);
                    return managed;
                }
                finally { ArrayPool<byte>.Shared.Return(view); }
            }
            Interlocked.Increment(ref Fallbacks);
        }
        return CombatCodec.DecodeFightResult(body, null);
    }

    internal static unsafe bool TryHeader(ReadOnlySpan<byte> input, out int consumed, out uint cmd)
    {
        consumed = 0; cmd = 0;
        if (Mode == RuleDisplayMode.Managed || NativeCoreReader.Adf.Value is not { } parse) return false;
        fixed (byte* ptr = input)
        {
            consumed = parse(new((nint)ptr,input.Length), out cmd, out var body);
            if (Mode == RuleDisplayMode.Shadow)
            {
                int expected = System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(input) != Tianji.Core.Adf.Magic
                    ? -1 : Tianji.Core.Adf.HeadLen + System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(input[18..]);
                if (expected > input.Length) expected = 0;
                if (consumed != expected || consumed > 0 && (cmd != System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(input[4..])
                    || body.Length != consumed - Tianji.Core.Adf.HeadLen || body.Pointer != (nint)(ptr + Tianji.Core.Adf.HeadLen)))
                    Interlocked.Increment(ref Differences);
                Interlocked.Increment(ref Headers);
                return false;
            }
            if (consumed <= 0) return consumed is -1 or 0;
            if (consumed < Tianji.Core.Adf.HeadLen || consumed > input.Length ||
                body.Pointer != (nint)(ptr + Tianji.Core.Adf.HeadLen) || body.Length != consumed - Tianji.Core.Adf.HeadLen)
            {
                Interlocked.Increment(ref Differences);
                return false;
            }
            Interlocked.Increment(ref Headers);
            return true;
        }
    }
}
