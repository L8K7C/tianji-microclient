using System.Globalization;

namespace Tianji.Core.Behavior;

/// <summary>Independent, read-only Flash health window; reading never consumes the FPS display's sample.</summary>
public readonly record struct FlashPerformanceSample(long ElapsedMs, uint Frames, uint SlowFrames,
    int PeakGapMs, int P95GapMs, long? TotalMemoryBytes, long? FreeMemoryBytes)
{
    public static bool TryParse(string? text, out FlashPerformanceSample sample)
    {
        sample = default;
        if (text is null || text.Length > 256) return false;
        var fields = text.Split('|');
        if (fields.Length != 8 || fields[0] != "1") return false;
        var numbers = new long[7];
        for (int i = 0; i < numbers.Length; i++)
            if (!long.TryParse(fields[i + 1], NumberStyles.Integer, CultureInfo.InvariantCulture, out numbers[i])) return false;
        if (numbers[0] is < 1 or > int.MaxValue || numbers[1] is < 0 or > uint.MaxValue ||
            numbers[2] < 0 || numbers[2] > numbers[1] || numbers[3] is < 0 or > int.MaxValue ||
            numbers[4] is < 0 or > 255 || numbers[5] < -1 || numbers[6] < -1) return false;
        sample = new(numbers[0], (uint)numbers[1], (uint)numbers[2], (int)numbers[3], (int)numbers[4],
            numbers[5] == -1 ? null : numbers[5], numbers[6] == -1 ? null : numbers[6]);
        return true;
    }
}
