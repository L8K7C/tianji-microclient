using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Tianji.Core.Diag;

/// <summary>Local support journal. Callers supply small, allowlisted values, never raw logs.</summary>
internal static class ClientDiagnostics
{
    internal const int MetadataVersion = 2;
    private const int MaxFileBytes = 768 * 1024;
    private const int MaxPending = 256;
    private const int MaxHistorySegments = 32;
    private static readonly string[] LogNames = ["current.1.jsonl", "current.jsonl", "previous.1.jsonl", "previous.jsonl",
        "connection.1.jsonl", "connection.jsonl"];
    private static readonly Encoding Utf8 = new UTF8Encoding(false);
    private static readonly object LifecycleGate = new();
    private static string? _directory;
    private static Journal? _journal;
    private static PerformanceJournal? _performance;

    public static bool Enabled => Volatile.Read(ref _journal) is not null;

    public static void Start(string directory, int slot)
    {
        lock (LifecycleGate)
        {
            Interlocked.Exchange(ref _performance, null)?.Dispose();
            Interlocked.Exchange(ref _journal, null)?.Close();
            _directory = directory;
            try { Volatile.Write(ref _journal, new Journal(SlotPath(directory, slot), slot)); }
            catch (Exception ex) when (IsFileError(ex)) { }
            try { Volatile.Write(ref _performance, new PerformanceJournal(SlotPath(directory, slot), slot)); }
            catch (Exception ex) when (IsFileError(ex)) { }
        }
    }

    public static void Stop()
    {
        lock (LifecycleGate)
        {
            Interlocked.Exchange(ref _performance, null)?.Dispose();
            Interlocked.Exchange(ref _journal, null)?.Close();
        }
    }

    /// <summary>Enqueue a numeric observation; process counters and disk work run in the background.</summary>
    public static void RecordPerformance(PerformanceSample sample) => Volatile.Read(ref _performance)?.Add(sample);
    public static void ArchiveBattlePerformance(int match, int combatType, long startedAt, uint round, bool interrupted) =>
        Volatile.Read(ref _performance)?.ArchiveBattle(match, combatType, startedAt, round, interrupted);

    public static void Record(string kind, object data, bool critical = false) =>
        Volatile.Read(ref _journal)?.Add(kind, data, critical);

    public static Dictionary<string, object?> Fields(params (string Key, object? Value)[] fields)
    {
        var result = new Dictionary<string, object?>(fields.Length, StringComparer.Ordinal);
        foreach (var (key, value) in fields) result.Add(key, value);
        return result;
    }

    public static void RecordException(Exception? exception, string source, bool fatal)
    {
        if (!Enabled) return;
        try
        {
            var root = exception?.GetBaseException();
            var stack = root is null ? [] : new StackTrace(root, false).GetFrames().Take(16)
                .Select(frame => frame.GetMethod())
                .Where(method => method is not null)
                .Select(method => Fields(("Type", method!.DeclaringType?.FullName), ("Name", method.Name)))
                .ToArray();
            Record("exception", Fields(("Source", source), ("Fatal", fatal), ("Type", exception?.GetType().FullName),
                ("RootType", root?.GetType().FullName), ("HResult", root?.HResult), ("Stack", stack)), critical: fatal);
        }
        catch { /* A diagnostic failure must not escape the exception handler. */ }
    }

    public static int Export(string destination)
    {
        // Export runs off UI. Serialize lifecycle changes so a new session cannot rotate
        // files halfway through this package; normal diagnostic producers never take this lock.
        lock (LifecycleGate) return ExportCore(destination);
    }

    private static int ExportCore(string destination)
    {
        Volatile.Read(ref _journal)?.Flush();
        var performance = Volatile.Read(ref _performance);
        performance?.Checkpoint();
        var directory = _directory;
        if (directory is null) return 0;
        string temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        int count = 0;
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var zip = new ZipArchive(file, ZipArchiveMode.Create))
            {
                for (int slot = 1; slot <= AppConfig.MaxWindows; slot++)
                {
                    var folder = SlotPath(directory, slot);
                    foreach (var name in LogNames)
                    {
                        string? content = ReadCompleteLog(Path.Combine(folder, name));
                        if (string.IsNullOrEmpty(content)) continue;
                        WriteEntry(zip, $"slot-{slot}/{name}", content);
                        count++;
                    }
                    foreach (var segment in HistorySegments(Path.Combine(folder, "history")).TakeLast(MaxHistorySegments))
                    {
                        string? content = ReadCompleteLog(segment);
                        if (string.IsNullOrEmpty(content)) continue;
                        WriteEntry(zip, $"slot-{slot}/history/{Path.GetFileName(segment)}", content);
                        count++;
                    }
                    foreach (var name in PerformanceJournal.FileNames.Concat(PerformanceJournal.BattleArchivePaths(folder).Select(p => Path.GetFileName(p))))
                    {
                        var snapshot = performance?.Slot == slot && name == PerformanceJournal.FileNames[0]
                            ? performance.Capture() : PerformanceJournal.Read(Path.Combine(folder, name));
                        if (snapshot is null || snapshot.Samples.Length == 0) continue;
                        string stem = Path.GetFileNameWithoutExtension(name);
                        WriteEntry(zip, $"slot-{slot}/{name}", PerformanceJournal.JsonLines(snapshot));
                        WriteEntry(zip, $"slot-{slot}/{stem}-summary.json", JsonSerializer.Serialize(PerformanceJournal.Summary(snapshot)));
                        WriteEntry(zip, $"slot-{slot}/{stem}-summary.txt", PerformanceJournal.SummaryText(snapshot));
                        count++;
                    }
                }
                if (count == 0) return 0;
                WriteEntry(zip, "core-summary.json", Tianji.Core.Combat.ClientNativeServices.DiagnosticSummary());
                WriteEntry(zip, "说明.txt", "天机诊断包 · 格式 1\n" +
                    "current 是最近一次运行，previous 是前一次运行，.1 是同次运行较早的分段。\n" +
                    $"history 保存更早轮换的诊断分段，每个窗口最多 {MaxHistorySegments} 份。按每条 TimeUtc 对齐窗口与回合。\n" +
                    "journal-gap 表示高峰时后台队列发生丢弃。导出包含本机仍保留的诊断事件，不含原始封包和登录凭证。\n" +
                    "时间为 UTC。上次未正常结束仅表示未写入退出记录，强退、系统关机或进程崩溃均可能出现。\n" +
                    "记录包括客户端版本、异常类型和方法名、画面组件状态，以及最近对局的技能、PP 与标记编号。\n");
                WriteEntry(zip, "卡顿诊断说明.txt", "感觉卡顿时请尽快导出，保留卡顿前后的观测。导出过程不会重建播放器或断开游戏。\n" +
                    "connection 为独立保留的连接快照副本，按窗口和 UTC 时间与普通日志去重，.1 较早。\n" +
                    "waitStage 标注观测阶段。movie_unobserved 表示未见动画完成通知，不能据此判定 Flash 停帧。upstream 未知时不判定网络。\n" +
                    "性能样本 Process 内 PhysicalAvailableBytes 为系统可用物理内存，CommitHeadroomBytes 为进程可用提交余量，PendingWorkItems 为线程池待处理数。\n" +
                    "performance-current 是本次运行最近约60分钟的性能记录（旧版本约30分钟，实际以Header.RetentionMinutes为准），performance-previous 是上一次运行的最后一份后台检查点。\n" +
                    "performance-battle 是每场天梯结束时冻结的最近60分钟窗口，每槽最多10份；窗口可重叠，按StartedUtc/ElapsedMs去重，不代表10份独立采样。\n" +
                    "性能记录含前后台/战斗状态、原画帧间隔、画面呈现计数、进程内存/CPU/句柄及队列观测；不包含原始登录日志、登录凭证或封包内容。\n" +
                    "battle_opening 记录首回合前的资源完成上报与回执、开场动画结束上报和首次就绪。\n" +
                    "battle_playback_visual 记录战斗结算后等待至少 15 秒时的回合、等待时长及实际观测到的 Flash 动画事件。\n" +
                    "battle_connection 在实战长等待、连接异常和手动导出时采样。用 match 和 round 对照战斗日志，时间点从本局连接诊断开始计毫秒，waitingMs 是等待时长。空值表示未观测。\n" +
                    "第0回合 openingStage 区分等待加载提交、等待确认、已拆帧待解码。openingWaitMs 在提交后重新计时。loadRequestedMs 只表示观察到提交，loadWrite 为本机写入，loadParsedMs / loadDecodedMs / loadCode 为拆帧、解码及结果。无记录不能证明服务端未发。\n" +
                    "lastActionWrite、lastAckParsedMs、lastResultParsedMs 分别记录最近动作写入、回执和结算。actionWithoutResultMs 只计最近一次写入后尚未观测到结算的时长。\n" +
                    "movieRequestedMs 为动画完成通知发起时间，movieWrite 为本机写入结果。written 等于 expected 只表示本机接受。\n" +
                    "battle_route 记录对端分类。inprocess 为本进程内 AF_UNIX 本地通道（路线 B），direct 为未接管时的非回环对端，local_unknown 为回环，unknown 为无法判断。未检测进程监听端口。\n" +
                    "resistEnabled 和 interceptRoundZero 为开局开关。after_battle 仅限制战后联动。battle_round 的 afterBattleGate 记录终局限制，zero_loss 为零回合判负，swap_cooldown 为换宠冷却，none 为无限制，空值为未记录。\n" +
                    "同一对局且 sameLocalPort 为真时采样 TCP 状态，直连的收发统计见 upstream。\n" +
                    "lastReadMs 为最近读到字节，lastFrameMs 为最近拼出完整帧，readyParsedMs 与 readyAppliedMs 分别记录就绪帧解析和天机处理。readyBatchRaw、readyBatchReturned 是该批次收取和交给游戏的总字节数，不能证明游戏已消费就绪帧。\n" +
                    "同一连接看相邻样本增量。tcpBytesIn/Out 为游戏连接累计收发，TCP 写入成功不表示服务端业务已经处理。\n" +
                    "bytesInFlight 为在途字节，bytesRetransmitted 和 timeoutEpisodes 为累计重传字节和超时次数，sendWindow、receiveWindow 为收发窗口。系统不支持时缺省。\n" +
                    "eofMs 为系统读到流结束。emptyAfterFilterMs 为有数据却经本地处理后返回零字节，emptyStage 记录处理环节。asyncSkipped 为未跟踪完成的异步读取次数。\n" +
                    "flashEvents 为空列表表示该时段未观测到列出的动画事件，null 表示 Flash 事件采样不可用。事件记录不包含画面。\n" +
                    "ElapsedMs 是运行内相对时间；摘要是观测汇总，不能单独证明内存泄漏或某模块故障。后台检查点每30秒更新，导出会补入当前可用尾部。\n");
            }
            File.Move(temporary, destination, overwrite: true);
            return count;
        }
        finally
        {
            try { File.Delete(temporary); }
            catch (Exception ex) when (IsFileError(ex)) { }
        }
    }

    private static string SlotPath(string directory, int slot) => Path.Combine(directory, $"slot-{slot}");

    private static string[] HistorySegments(string folder)
    {
        try
        {
            var options = new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true };
            return Directory.EnumerateFiles(folder, "*.jsonl", options).Where(path =>
            {
                string name = Path.GetFileNameWithoutExtension(path);
                return name.Length == 52 && name[19] == '-' && name.AsSpan(0, 19).IndexOfAnyExceptInRange('0', '9') < 0
                    && Guid.TryParseExact(name.AsSpan(20), "N", out _);
            }).Order(StringComparer.Ordinal).ToArray();
        }
        catch (Exception ex) when (IsFileError(ex)) { return []; }
    }

    private static string? ReadCompleteLog(string path)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            long length = file.Length;
            if (length is <= 0 or > MaxFileBytes) return null;
            var bytes = new byte[(int)length];
            file.ReadExactly(bytes);
            int end = Array.LastIndexOf(bytes, (byte)'\n');
            return end < 0 ? null : Utf8.GetString(bytes, 0, end + 1);
        }
        catch (Exception ex) when (IsFileError(ex)) { return null; }
    }

    private static void WriteEntry(ZipArchive zip, string name, string text)
    {
        using var writer = new StreamWriter(zip.CreateEntry(name, CompressionLevel.Fastest).Open(), Utf8);
        writer.Write(text);
    }

    private static bool IsFileError(Exception ex) => ex is IOException or UnauthorizedAccessException;

    private sealed record Entry(
        [property: JsonPropertyName("TimeUtc")] DateTimeOffset TimeUtc,
        [property: JsonPropertyName("Kind")] string Kind,
        [property: JsonPropertyName("Data")] object Data);

    private sealed class Journal
    {
        private readonly object _pendingLock = new();
        private readonly object _fileLock = new();
        private readonly Queue<Entry> _pending = new();
        private readonly Queue<Entry> _connections = new();
        private readonly string _connectionFile, _connectionRoll;
        private readonly string _current, _rolled;
        private readonly string _history;
        private readonly string _header;
        private readonly System.Threading.Timer _timer;
        private bool _closed;
        private int _dropped;

        public Journal(string folder, int slot)
        {
            Directory.CreateDirectory(folder);
            _current = Path.Combine(folder, "current.jsonl");
            _rolled = Path.Combine(folder, "current.1.jsonl");
            _history = Path.Combine(folder, "history");
            _connectionFile = Path.Combine(folder, "connection.jsonl");
            _connectionRoll = Path.Combine(folder, "connection.1.jsonl");
            string latest = File.Exists(_current) ? _current : _rolled;
            var previous = ReadCompleteLog(latest);
            bool previousUnclean = File.Exists(latest) && (previous is null || !previous.TrimEnd().Split('\n')[^1]
                .Contains("\"Kind\":\"session-end\"", StringComparison.Ordinal));
            if (File.Exists(latest))
            {
                string previousFile = Path.Combine(folder, "previous.jsonl");
                string previousRoll = Path.Combine(folder, "previous.1.jsonl");
                ArchiveSegment(previousRoll);
                ArchiveSegment(previousFile);
                File.Move(latest, previousFile, overwrite: true);
                if (File.Exists(_rolled)) File.Move(_rolled, previousRoll, overwrite: true);
                else File.Delete(previousRoll);
            }
            var assembly = typeof(ClientDiagnostics).Assembly;
            _header = Line(new(DateTimeOffset.UtcNow, "session-start", Fields(
                ("MetadataVersion", MetadataVersion), ("CombatObservationSchema", 1),
                ("Slot", slot), ("Session", Guid.NewGuid()), ("PreviousUnclean", previousUnclean),
                ("Version", assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion),
                ("Build", assembly.ManifestModule.ModuleVersionId), ("Windows", Environment.OSVersion.Version.ToString()),
                ("Runtime", Environment.Version.ToString()), ("Architecture", RuntimeInformation.ProcessArchitecture.ToString()))));
            File.WriteAllText(_current, _header, Utf8);
            _timer = new System.Threading.Timer(_ => Flush(), null, 500, 500);
        }

        private void ArchiveSegment(string path)
        {
            if (!File.Exists(path)) return;
            try
            {
                Directory.CreateDirectory(_history);
                string stamp = DateTime.UtcNow.Ticks.ToString("D19", System.Globalization.CultureInfo.InvariantCulture);
                File.Move(path, Path.Combine(_history, $"{stamp}-{Guid.NewGuid():N}.jsonl"));
                var files = HistorySegments(_history);
                foreach (string old in files.Take(Math.Max(0, files.Length - MaxHistorySegments))) File.Delete(old);
            }
            catch (Exception ex) when (IsFileError(ex)) { /* 原轮换仍可继续。 */ }
        }

        public void Add(string kind, object data, bool critical)
        {
            lock (_pendingLock)
            {
                if (_closed) return;
                if (_pending.Count == MaxPending) { _pending.Dequeue(); _dropped++; }
                var entry = new Entry(DateTimeOffset.UtcNow, kind, data);
                _pending.Enqueue(entry);
                if (kind == "battle_connection")
                {
                    if (_connections.Count == 64) _connections.Dequeue();
                    _connections.Enqueue(entry);
                }
            }
            if (critical) Flush(includeConnections: false);
        }

        public void Close()
        {
            lock (_pendingLock)
            {
                _closed = true;
                _pending.Enqueue(new Entry(DateTimeOffset.UtcNow, "session-end", Fields()));
            }
            _timer.Dispose();
            Flush();
        }

        // 稀疏的连接观测单独轮换。高频技能、卡片日志不会覆盖它，也不在 Record 调用方写盘。
        private void SaveConnections(Entry[] entries)
        {
            if (entries.Length == 0) return;
            try
            {
                var file = new FileInfo(_connectionFile);
                long length = file.Exists ? file.Length : 0;
                foreach (var entry in entries)
                {
                    string line = Line(entry);
                    int bytes = Utf8.GetByteCount(line);
                    if (bytes > 24 * 1024) continue;
                    if (length + bytes > MaxFileBytes)
                    {
                        File.Move(_connectionFile, _connectionRoll, overwrite: true);
                        length = 0;
                    }
                    File.AppendAllText(_connectionFile, line, Utf8);
                    length += bytes;
                }
            }
            catch { /* 归档失败不影响普通日志。 */ }
        }

        public void Flush(bool includeConnections = true)
        {
            lock (_fileLock)
            {
                Entry[] batch;
                Entry[] connections;
                int dropped;
                lock (_pendingLock)
                {
                    if (_pending.Count == 0 && (!includeConnections || _connections.Count == 0)) return;
                    connections = includeConnections ? _connections.ToArray() : [];
                    if (includeConnections) _connections.Clear();
                    batch = _pending.ToArray();
                    _pending.Clear();
                    dropped = _dropped;
                    _dropped = 0;
                }
                SaveConnections(connections);
                if (batch.Length == 0) return;
                try
                {
                    var payload = new StringBuilder();
                    if (dropped != 0) payload.Append(Line(new(DateTimeOffset.UtcNow, "journal-gap", Fields(("Dropped", dropped)))));
                    long length = new FileInfo(_current).Exists ? new FileInfo(_current).Length : 0;
                    int bytes = Utf8.GetByteCount(payload.ToString());
                    foreach (var entry in batch)
                    {
                        string line = Line(entry);
                        int lineBytes = Utf8.GetByteCount(line);
                        if (lineBytes > 24 * 1024) continue;
                        if (length + bytes + lineBytes > MaxFileBytes)
                        {
                            File.AppendAllText(_current, payload.ToString(), Utf8);
                            ArchiveSegment(_rolled);
                            File.Move(_current, _rolled, overwrite: true);
                            File.WriteAllText(_current, _header, Utf8);
                            length = Utf8.GetByteCount(_header);
                            payload.Clear();
                            bytes = 0;
                        }
                        payload.Append(line);
                        bytes += lineBytes;
                    }
                    if (payload.Length != 0) File.AppendAllText(_current, payload.ToString(), Utf8);
                }
                catch { /* Filesystem and serialization failures cannot affect the client. */ }
            }
        }

        private static string Line(Entry entry) => JsonSerializer.Serialize(entry) + "\n";
    }
}
