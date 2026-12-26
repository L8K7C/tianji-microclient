using System.Globalization;

namespace Tianji.Core.Behavior;

/// <summary>慢播放时只读的固定数字快照。Available 不是健康结论；未知值不当作停止或空队列。</summary>
[System.Reflection.Obfuscation(Exclude = true, ApplyToMembers = true)]
internal sealed record CombatStateObservation(int Version, int Available, int PluginState, int Task,
    int Segment, int CombatStageAttached, CombatActorObservation Mine, CombatActorObservation Rival)
{
    internal const int FieldCount = 50;
    internal const int MaxPayloadChars = 512;

    // Callback must be a plain Flash string; do not parse arbitrary XML or retain rejected text.
    internal static bool TryParseCallback(string? xml, out CombatStateObservation? observation)
    {
        observation = null;
        return xml is { Length: >= 17 and <= MaxPayloadChars + 17 } &&
            xml.StartsWith("<string>", StringComparison.Ordinal) && xml.EndsWith("</string>", StringComparison.Ordinal) &&
            TryParse(xml[8..^9], out observation);
    }

    internal static bool TryParse(string? value, out CombatStateObservation? observation)
    {
        observation = null;
        if (value is null || value.Length > MaxPayloadChars) return false;
        var fields = value.Split('|');
        if (fields.Length != FieldCount) return false;
        var numbers = new int[FieldCount];
        for (int i = 0; i < numbers.Length; i++)
        {
            string field = fields[i];
            if (field == "-1") { numbers[i] = -1; continue; }
            if (field.Length is < 1 or > 5 || (field.Length > 1 && field[0] == '0')) return false;
            foreach (char c in field) if (c is < '0' or > '9') return false;
            if (!int.TryParse(field, NumberStyles.None, CultureInfo.InvariantCulture, out numbers[i])) return false;
        }
        if (numbers[0] != 1 || numbers[1] is < 0 or > 1 || numbers[2] is < 0 or > 12 ||
            numbers[3] is < 0 or > 12 || numbers[4] != -1 || numbers[5] is < -1 or > 1 ||
            (numbers[1] == 1 && numbers[5] != 1) ||
            !TryActor(numbers, 6, out var mine) || !TryActor(numbers, 28, out var rival)) return false;
        observation = new(1, numbers[1], numbers[2], numbers[3], -1, numbers[5], mine!, rival!);
        return true;
    }

    private static bool TryActor(int[] values, int offset, out CombatActorObservation? actor)
    {
        actor = null;
        int attached = values[offset], label = values[offset + 1], frame = values[offset + 2], total = values[offset + 3];
        int playing = values[offset + 4], scanned = values[offset + 5], captured = values[offset + 6];
        if (attached is < -1 or > 1 || label is < 0 or > 15 || !Frames(frame, total) ||
            playing is < -1 or > 1 || scanned is < -1 or > 8 || captured is < -1 or > 3) return false;
        if (scanned == -1 || captured == -1)
        {
            if (attached != -1 || label != 0 || frame != -1 || total != -1 || playing != -1 ||
                scanned != -1 || captured != -1) return false;
        }
        else if (attached == -1 || captured > scanned) return false;
        var clips = new List<CombatClipObservation>(Math.Max(0, captured));
        int previousIndex = -1;
        for (int i = 0; i < 3; i++)
        {
            int at = offset + 7 + i * 5;
            int index = values[at], childLabel = values[at + 1], childFrame = values[at + 2];
            int childTotal = values[at + 3], childPlaying = values[at + 4];
            if (i >= captured)
            {
                if (index != -1 || childLabel != 0 || childFrame != -1 || childTotal != -1 || childPlaying != -1) return false;
                continue;
            }
            if (index <= previousIndex || index is < 0 or > 7 || index >= scanned || childLabel is < 0 or > 15 ||
                !Frames(childFrame, childTotal) || childPlaying is < -1 or > 1) return false;
            clips.Add(new(index, childLabel, childFrame, childTotal, childPlaying));
            previousIndex = index;
        }
        actor = new(attached, label, frame, total, playing, scanned, captured, clips.ToArray());
        return true;
    }

    private static bool Frames(int frame, int total) => frame == -1 && total == -1 ||
        frame is >= 1 and <= 65535 && total is >= 1 and <= 65535 && frame <= total;
}

[System.Reflection.Obfuscation(Exclude = true, ApplyToMembers = true)]
internal sealed record CombatActorObservation(int Attached, int Label, int Frame, int TotalFrames,
    int Playing, int ScannedChildren, int CapturedClips, CombatClipObservation[] Clips);

[System.Reflection.Obfuscation(Exclude = true, ApplyToMembers = true)]
internal sealed record CombatClipObservation(int Index, int Label, int Frame, int TotalFrames, int Playing);
