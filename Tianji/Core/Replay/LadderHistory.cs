using System.Text.Json;
using Tianji.Core.Behavior;
using Tianji.Core.Combat;
using Tianji.Huiying;

namespace Tianji.Core.Replay;

/// <summary>只读本机录制，保留录制写入顺序，和游戏内回放入口独立。</summary>
internal static class LadderHistory
{
    internal sealed record Match(string Path, int OpeningLine, DateTimeOffset? OpenedAt,
        uint Account, uint Opponent, string OpponentName, byte Mode = 17);

    internal sealed record Detail(StartResponse Opening, byte? Result, uint? LastRound, IReadOnlyList<Move> Moves,
        HuiyingTimeline? Timeline = null, ArchiveFlashReplay? FlashReplay = null);

    internal sealed record Move(uint Round, uint Player, byte Slot, byte Kind, uint Value, bool Miss, bool Critical, int? StateSequence = null);

    private readonly record struct Frame(uint Account, int? OffsetMs, string Hex);
    internal sealed record FileIndex(uint Account, long Length, DateTime Written, IReadOnlyList<Match> Matches, bool AllModes);

    internal static IReadOnlyList<Match> ReadIndex(string root, string? activePath, uint account, CancellationToken token,
        Dictionary<string, FileIndex>? cache = null, bool allPlayerModes = false)
    {
        var matches = new List<Match>();
        if (account == 0 || !Directory.Exists(root)) return matches;

        var options = new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint };
        foreach (var folder in ReplayLibrary.DateDirectories(ReplayLibrary.AccountDirectory(root, account)).Concat(ReplayLibrary.DateDirectories(root)))
        {
            token.ThrowIfCancellationRequested();
            foreach (var path in Directory.EnumerateFiles(folder, "*.jsonl", options))
            {
                token.ThrowIfCancellationRequested();
                if (string.Equals(path, activePath, StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    var info = new FileInfo(path);
                    long length = info.Length;
                    var written = info.LastWriteTimeUtc;
                    if (cache?.GetValueOrDefault(path) is { } cached && cached.Account == account &&
                        cached.Length == length && cached.Written == written && cached.AllModes == allPlayerModes)
                    {
                        matches.AddRange(cached.Matches);
                        continue;
                    }
                    var found = new List<Match>();
                    using var reader = Open(path);
                    var first = reader.ReadLine();
                    var recordedAt = ReadRecordedAt(first);
                    int lineNumber = 1;
                    for (var line = first; line is not null; line = reader.ReadLine(), lineNumber++)
                    {
                        token.ThrowIfCancellationRequested();
                        if (ReadFrame(line, "0x0B0001") is not { } frame ||
                            ReadOpening(frame) is not { } opening || !IsOwnPlayer(opening, frame, account, allPlayerModes)) continue;
                        found.Add(new Match(path, lineNumber, OpeningTime(recordedAt, frame.OffsetMs), account,
                            opening.RivalInfo.Id, opening.RivalInfo.NickName, opening.CombatType));
                    }
                    matches.AddRange(found);
                    if (cache is not null) cache[path] = new(account, length, written, found, allPlayerModes);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
        return matches.OrderByDescending(match => match.OpenedAt)
            .ThenByDescending(match => match.Path, StringComparer.OrdinalIgnoreCase)
            .ThenByDescending(match => match.OpeningLine).ToArray();
    }

    internal static Detail? ReadDetail(Match match, CancellationToken token, bool includeFlash = false)
    {
        using var reader = Open(match.Path);
        int lineNumber = 0;
        StartResponse? opening = null;
        HuiyingTimeline? timeline = null;
        var moves = new List<Move>();
        var flashFrames = new List<ArchiveFlashFrame>();
        int flashBytes = 0;
        bool flashComplete = includeFlash;
        void CaptureFlash(uint command, string hex, uint round)
        {
            if (!flashComplete) return;
            if (flashFrames.Count >= ArchiveFlashReplay.MaxFrames || hex.Length / 2 > ArchiveFlashReplay.MaxFrameBytes ||
                flashBytes + hex.Length / 2 > ArchiveFlashReplay.MaxTotalBytes)
            { flashComplete = false; flashFrames.Clear(); return; }
            flashFrames.Add(new(command, hex, round)); flashBytes += hex.Length / 2;
        }
        var seenRounds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        uint? lastRound = null;
        while (reader.ReadLine() is { } line)
        {
            token.ThrowIfCancellationRequested();
            if (++lineNumber < match.OpeningLine) continue;
            if (lineNumber == match.OpeningLine)
            {
                if (ReadFrame(line, "0x0B0001") is not { } start || ReadOpening(start) is not { } decoded ||
                    !IsOwnPlayer(decoded, start, match.Account, true) || decoded.CombatType != match.Mode ||
                    decoded.RivalInfo.Id != match.Opponent) return null;
                opening = decoded;
                timeline = new HuiyingTimeline(decoded);
                CaptureFlash(0x0B0001, start.Hex, 0);
                continue;
            }
            if (ReadFrame(line, "0x0B0001") is { } next && ReadOpening(next) is not null) break;
            if (ReadFrame(line, "0x0B0007") is { } swap && (swap.Account == 0 || swap.Account == match.Account))
            {
                try
                {
                    var changed = CombatCodec.DecodeReplaceSpirit(Convert.FromHexString(swap.Hex));
                    timeline?.Replace(changed);
                    if (changed.Trailing != 0) flashComplete = false;
                    else CaptureFlash(0x0B0007, swap.Hex, lastRound ?? 0);
                }
                catch (Exception ex) when (ex is CombatDecodeException or FormatException) { timeline?.MarkGap(); flashComplete = false; }
                continue;
            }
            if (ReadFrame(line, "0x0B0004") is not { } frame ||
                (frame.Account != 0 && frame.Account != match.Account) || !seenRounds.Add(frame.Hex)) continue;

            FightResult round;
            try { round = CombatCodec.DecodeFightResult(Convert.FromHexString(frame.Hex)); }
            catch (Exception ex) when (ex is CombatDecodeException or FormatException) { timeline?.MarkGap(); flashComplete = false; continue; }
            if (lastRound is { } previousRound && round.Round < previousRound) continue;
            if (round.Trailing != 0) { timeline?.MarkGap(); flashComplete = false; }
            lastRound = Math.Max(lastRound ?? 0, round.Round);
            int? stateSequence = timeline?.Apply(round);
            CaptureFlash(0x0B0004, frame.Hex, round.Round);
            foreach (var block in round.Blocks)
            {
                if (block.Value is not AttackResInfo action ||
                    (action.OffenseId != match.Account && action.OffenseId != match.Opponent)) continue;
                moves.Add(new Move(round.Round, action.OffenseId, action.OffenseIndex, action.SkillType,
                    action.SkillId, action.IsMiss, action.IsShaut, stateSequence));
            }
            if (round.CombatResInfo is { Finished: not 0 } result && opening is not null)
            {
                var flash = flashComplete ? new ArchiveFlashReplay(1, flashFrames.ToArray(),
                    opening.MyInfo.Spirits.Concat(opening.RivalInfo.Spirits).Select(pet => pet.Id).Distinct().ToArray(),
                    opening.MyInfo.Spirits.Concat(opening.RivalInfo.Spirits).SelectMany(pet => pet.Skills).Select(skill => (uint)skill.Id)
                        .Concat(moves.Where(move => move.Kind is 1 or 5).Select(move => move.Value)).Where(id => id is > 0 and <= 65535).Distinct().ToArray()) : null;
                return new Detail(opening, result.Finished, lastRound, moves, timeline,
                    ArchiveFlashReplay.IsValid(flash) ? flash : null);
            }
        }
        return opening is null ? null : new Detail(opening, null, lastRound, moves, timeline);
    }

    private static StreamReader Open(string path) => new(new FileStream(path, FileMode.Open, FileAccess.Read,
        FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.SequentialScan));

    internal static ReplayAccount RecordedOwner(string path)
    {
        using var reader = Open(path);
        return RecordedOwner(reader);
    }

    internal static ReplayAccount RecordedOwner(TextReader reader, CancellationToken token = default)
    {
        uint owner = 0;
        string? nickname = null;
        while (reader.ReadLine() is { } line)
        {
            token.ThrowIfCancellationRequested();
            if (ReadFrame(line, "0x0B0001") is not { } frame) continue;
            if (ReadOpening(frame) is not { } opening) return default;
            uint id = opening.MyInfo.Id;
            if (id == 0 || (owner != 0 && owner != id) || (frame.Account != 0 && frame.Account != id)) return default;
            owner = id;
            string name = opening.MyInfo.NickName.Trim();
            if (name.Length > 0 && !name.Any(char.IsControl)) nickname = name;
        }
        return new(owner, nickname);
    }

    private static bool IsOwnPlayer(StartResponse opening, Frame frame, uint account, bool allModes) =>
        account != 0 && opening.MyInfo.Id == account && (frame.Account == 0 || frame.Account == account) &&
        (allModes ? opening.CombatType is 3 or 17 or 21 or 23 : opening.CombatType == 17) && opening.RivalInfo.Id != account &&
        RecordPolicy.IsPlayer(opening.CombatType, opening.RivalInfo.Id);

    private static StartResponse? ReadOpening(Frame frame)
    {
        try
        {
            var opening = CombatCodec.DecodeStartResponse(Convert.FromHexString(frame.Hex));
            return opening.Code.Code == 0 && !opening.IsEmptySuccess ? opening : null;
        }
        catch (Exception ex) when (ex is CombatDecodeException or FormatException) { return null; }
    }

    private static Frame? ReadFrame(string line, string command)
    {
        if (!line.Contains(command, StringComparison.OrdinalIgnoreCase)) return null;
        try
        {
            using var document = JsonDocument.Parse(line);
            var row = document.RootElement;
            if (row.ValueKind != JsonValueKind.Object || !TextIs(row, "dir", "r") || !TextIs(row, "cmd", command) ||
                !row.TryGetProperty("hex", out var hex) || hex.ValueKind != JsonValueKind.String) return null;
            uint account = 0;
            if (row.TryGetProperty("uin", out var uin) &&
                (uin.ValueKind != JsonValueKind.Number || !uin.TryGetUInt32(out account))) return null;
            int? time = row.TryGetProperty("ts", out var ts) && ts.ValueKind == JsonValueKind.Number &&
                ts.TryGetInt32(out int offset) ? offset : null;
            return new Frame(account, time, hex.GetString()!);
        }
        catch (JsonException) { return null; }
    }

    private static DateTimeOffset? ReadRecordedAt(string? line)
    {
        if (line is null) return null;
        try
        {
            using var document = JsonDocument.Parse(line);
            var meta = document.RootElement;
            return meta.ValueKind == JsonValueKind.Object && TextIs(meta, "t", "meta") &&
                meta.TryGetProperty("at", out var at) && at.ValueKind == JsonValueKind.String &&
                at.TryGetDateTimeOffset(out var started) ? started : null;
        }
        catch (JsonException) { return null; }
    }

    private static DateTimeOffset? OpeningTime(DateTimeOffset? recordedAt, int? offsetMs)
    {
        if (recordedAt is not { } time || offsetMs is not { } offset) return null;
        try { return time.AddMilliseconds(offset); }
        catch (ArgumentOutOfRangeException) { return null; }
    }

    private static bool TextIs(JsonElement row, string key, string text) =>
        row.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String &&
        string.Equals(value.GetString(), text, StringComparison.OrdinalIgnoreCase);
}
