using System.Buffers.Binary;
using System.Text.RegularExpressions;

namespace Tianji.Core.Net;

internal static class StaticBackgroundPolicy
{
    internal const int Width = 960, Height = 560, MaxPngBytes = 3 * 1024 * 1024;
    internal static bool IsId(string? id) => id is not null && Regex.IsMatch(id, "^[a-f0-9]{64}\\.png$");
    internal static bool IsPng(ReadOnlySpan<byte> b) => b.Length is >= 33 and <= MaxPngBytes
        && b[..8].SequenceEqual(new byte[] { 137,80,78,71,13,10,26,10 })
        && b.Slice(12,4).SequenceEqual("IHDR"u8)
        && BinaryPrimitives.ReadInt32BigEndian(b.Slice(16,4)) == Width
        && BinaryPrimitives.ReadInt32BigEndian(b.Slice(20,4)) == Height;
}
