using System.Reflection;
using System.Text;
using System.Text.Json;
using Tianji.Core.Behavior;
using Tianji.Core.Combat;
using Tianji.Core.Replay;

namespace Tianji.Core.Diag;

[Obfuscation(Exclude = true, ApplyToMembers = true)]
internal sealed record MotorcadeWindow(int Slot, uint Account, string Name, string Status,
    string Lineup, string Rank, string PeakRank);

/// <summary>Local status snapshots. Writes run off the game UI thread and never carry commands.</summary>
internal sealed class MotorcadeWindowFeed : IDisposable
{
    private static string StatusDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Tianji", "motorcade-status");

    private readonly string _path;
    private MotorcadeWindow? _last;
    private Task<bool> _write = Task.FromResult(true);
    private long _lastWriteAt;
    private bool _disposed;

    public MotorcadeWindowFeed(int slot) => _path = SlotPath(slot);

    private static string SlotPath(int slot) => Path.Combine(StatusDirectory, $"window-{slot}.json");

    public void Publish(MotorcadeWindow row)
    {
        if (_disposed || !_write.IsCompleted) return;
        long now = Environment.TickCount64;
        if (_write.IsCompletedSuccessfully && _write.Result && row == _last && now - _lastWriteAt < 10_000) return;
        _last = row;
        _lastWriteAt = now;
        _write = Task.Run(() => Write(row));
    }

    private bool Write(MotorcadeWindow row)
    {
        try
        {
            Directory.CreateDirectory(StatusDirectory);
            LocalMotorcade.WriteAtomically(_path, JsonSerializer.SerializeToUtf8Bytes(row));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Retry on the next sample if another reader held the target open.
            return false;
        }
    }

    public static Task<MotorcadeWindow[]> ReadAsync() => Task.Run(() =>
        Enumerable.Range(1, AppConfig.MaxWindows).Select(ReadSlot).OfType<MotorcadeWindow>().ToArray());

    private static MotorcadeWindow? ReadSlot(int slot)
    {
        try
        {
            string path = SlotPath(slot);
            if (DateTime.UtcNow - File.GetLastWriteTimeUtc(path) > TimeSpan.FromSeconds(25)) return null;
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (file.Length > 4096) return null;
            var row = JsonSerializer.Deserialize<MotorcadeWindow>(file);
            return row?.Slot == slot ? row : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _ = _write.ContinueWith(_ =>
        {
            try { File.Delete(_path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }, TaskScheduler.Default);
    }
}

internal static class LocalMotorcade
{
    internal readonly record struct Totals(int Wins, int Losses, int Other)
    {
        public int Total => Wins + Losses + Other;
    }

    private static string MemberDirectory => Path.Combine(AppConfig.OwnDir, "motorcade", "members");
    public static string ExportDirectory => Path.Combine(AppConfig.OwnDir, "motorcade", "考勤");

    public static Dictionary<uint, string> ReadMembers()
    {
        var result = new Dictionary<uint, string>();
        if (!Directory.Exists(MemberDirectory)) return result;
        foreach (string file in Directory.EnumerateFiles(MemberDirectory, "*.txt"))
        {
            if (!uint.TryParse(Path.GetFileNameWithoutExtension(file), out uint account) || account == 0) continue;
            try
            {
                using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                using var reader = new StreamReader(stream);
                result[account] = reader.ReadToEnd();
            }
            catch (FileNotFoundException) { /* Another Tianji window removed the entry. */ }
        }
        return result;
    }

    public static void SaveMember(uint account, string? name)
    {
        string path = Path.Combine(MemberDirectory, $"{account}.txt");
        if (name is null)
        {
            if (Directory.Exists(MemberDirectory)) File.Delete(path);
            return;
        }

        Directory.CreateDirectory(MemberDirectory);
        WriteAtomically(path, Encoding.UTF8.GetBytes(name));
    }

    internal static void WriteAtomically(string path, byte[] data)
    {
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temporary, data);
            File.Move(temporary, path, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }

    // Use only the recorder's date directories. Imported and shared files do not count as local matches.
    public static Dictionary<uint, Totals> ReadResults(DateTime day, CancellationToken ct)
    {
        var results = new Dictionary<uint, Totals>();
        foreach (string file in ReplayLibrary.DayFiles(BattleRecorder.RootDir, day))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var replay = ReplayPlan.Load(file);
                int first = replay.FirstStart();
                if (first < 0) continue;
                var start = CombatCodec.DecodeStartResponse(replay.Steps[first].Body);
                uint account = start.MyInfo.Id;
                if (account == 0 || start.Code.Code != 0 || !RecordPolicy.IsPlayer(start.CombatType, start.RivalInfo.Id))
                    continue;
                for (int i = first + 1; i < replay.Steps.Count; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    var step = replay.Steps[i];
                    if (step.Cmd == ReplayPlan.CmdStart) break;
                    if (step.Cmd != ReplayPlan.CmdRound) continue;
                    var round = CombatCodec.DecodeFightResult(step.Body);
                    if (round.CombatResInfo is not { Finished: 1 or 2 or 3 } end) continue;
                    var total = results.GetValueOrDefault(account);
                    results[account] = end.Finished switch
                    {
                        1 => total with { Losses = total.Losses + 1 },
                        2 => total with { Wins = total.Wins + 1 },
                        _ => total with { Other = total.Other + 1 }
                    };
                    break;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException
                or FormatException or ArgumentException or OverflowException or CombatDecodeException)
            {
                // A partial or damaged replay contributes no result.
            }
        }
        return results;
    }

    public static void Export(string path, IEnumerable<string> headers, IEnumerable<string[]> rows)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var gbk = Encoding.GetEncoding(936, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
        var csv = new StringBuilder();
        csv.Append(string.Join(",", headers.Select(CsvField))).Append("\r\n");
        foreach (string[] row in rows) csv.Append(string.Join(",", row.Select(CsvField))).Append("\r\n");
        WriteAtomically(path, gbk.GetBytes(csv.ToString()));
    }

    private static string CsvField(string value)
    {
        string trimmed = value.TrimStart();
        if ((trimmed.Length > 0 && trimmed[0] is '=' or '+' or '-' or '@') || value.StartsWith('\t'))
            value = "'" + value;
        return "\"" + value.Replace("\"", "\"\"") + "\"";
    }
}
