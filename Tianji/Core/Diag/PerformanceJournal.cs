using System.Reflection;
using System.Text;
using System.Text.Json;
using Tianji.Core.Behavior;

namespace Tianji.Core.Diag;

/// <summary>Allowlisted scalars and at most four numeric work categories; no strings, arbitrary dictionaries, account IDs or packet payloads.</summary>
[Obfuscation(Exclude = true, ApplyToMembers = true)]
internal sealed record PerformanceSample
{
    public bool Active { get; init; }
    public bool? VideoRecordingEnabled { get; init; }
    public bool? VideoRecordingActive { get; init; }
    public bool? MemoryAutoEnabled { get; init; }
    public int? MemoryTrimCount { get; init; }
    public long? MemoryTrimmedBytes { get; init; }
    public int GameViewWidth { get; init; }
    public int GameViewHeight { get; init; }
    public bool InBattle { get; init; }
    public bool PresentationActive { get; init; }
    public bool ReducedInference { get; init; }
    public bool FlashHealthAvailable { get; init; }
    public bool NativeDetailsAvailable { get; init; }
    public int NativeStatus { get; init; }
    public uint NativeBusyMs { get; init; }
    public int RequestedRate { get; init; }
    public int EffectiveRate { get; init; }
    public int Backend { get; init; }
    public int LoadProfile { get; init; }
    public decimal SpeedFactor { get; init; } = 1;
    public decimal? PlaybackStageRate { get; init; }
    public int? LadderAnimationPhase { get; init; }
    public long WindowMs { get; init; }
    public long PresentationSession { get; init; }
    public int UiPeakDelayMs { get; init; }
    public int UiP95DelayMs { get; init; }
    public uint UiStalls200Ms { get; init; }
    public int UiPostedSamples { get; init; }
    public int? UiPostedPeakDelayMs { get; init; }
    public uint UiPostedStalls200Ms { get; init; }
    public long? UiTimerAgeMs { get; init; }
    public UiWorkSample[]? HostWork { get; init; }
    public bool? CoachWindowOpen { get; init; }
    public int? CoachQueueDepth { get; init; }
    public int? CoachAnalysisCalls { get; init; }
    public double? CoachAnalysisPeakMs { get; init; }
    public long FlashWindowMs { get; init; }
    public uint FlashFrames { get; init; }
    public uint FlashSlowFrames { get; init; }
    public int FlashPeakGapMs { get; init; }
    public int FlashP95GapMs { get; init; }
    public long? FlashTotalMemoryBytes { get; init; }
    public long? FlashFreeMemoryBytes { get; init; }
    public uint Captured { get; init; }
    public uint Source { get; init; }
    public uint Shown { get; init; }
    public uint Generated { get; init; }
    public uint Inferred { get; init; }
    public uint Late { get; init; }
    public uint Dropped { get; init; }
    public uint CaptureDrops { get; init; }
    public uint QueueDrops { get; init; }
    public uint SwapDrops { get; init; }
    public uint PeakInferUs { get; init; }
    public uint PeakDrawUs { get; init; }
    public uint PeakQueueDelayUs { get; init; }
    public long TraceDropped { get; init; }
    public long TraceFailedBatches { get; init; }
    public long TracePending { get; init; }
    public uint? SourceSkipped { get; init; }
    public uint? SourceQueueDepth { get; init; }
    public uint? PresentationQueueDepth { get; init; }

    public PerformanceSample Normalize() => this with
    {
        RequestedRate = Math.Clamp(RequestedRate, 0, 240), EffectiveRate = Math.Clamp(EffectiveRate, 0, 240),
        GameViewWidth = Math.Clamp(GameViewWidth, 0, 32768), GameViewHeight = Math.Clamp(GameViewHeight, 0, 32768),
        MemoryTrimCount = MemoryTrimCount >= 0 ? MemoryTrimCount : null,
        MemoryTrimmedBytes = MemoryTrimmedBytes >= 0 ? MemoryTrimmedBytes : null,
        Backend = Math.Clamp(Backend, 0, 16), LoadProfile = Math.Clamp(LoadProfile, 0, 16),
        SpeedFactor = Math.Clamp(SpeedFactor, 1, 4), WindowMs = Math.Clamp(WindowMs, 0, 3_600_000),
        PlaybackStageRate = PlaybackStageRate is >= 1 and <= 960 ? PlaybackStageRate : null,
        LadderAnimationPhase = LadderAnimationPhase is >= 0 and <= 2 ? LadderAnimationPhase : null,
        PresentationSession = Math.Max(0, PresentationSession), FlashWindowMs = Math.Clamp(FlashWindowMs, 0, 3_600_000),
        UiPeakDelayMs = Math.Max(0, UiPeakDelayMs), UiP95DelayMs = Math.Clamp(UiP95DelayMs, 0, 255),
        UiPostedSamples = Math.Max(0, UiPostedSamples),
        UiPostedPeakDelayMs = UiPostedSamples > 0 && UiPostedPeakDelayMs >= 0 ? UiPostedPeakDelayMs : null,
        UiPostedStalls200Ms = UiPostedSamples > 0 ? Math.Min(UiPostedStalls200Ms, (uint)UiPostedSamples) : 0,
        UiTimerAgeMs = UiTimerAgeMs >= 0 ? UiTimerAgeMs : null,
        HostWork = HostWork?.Where(x => x is not null && (uint)x.Kind < 4).DistinctBy(x => x.Kind)
            .Take(4).Select(x => x.Normalize()).ToArray(),
        CoachQueueDepth = CoachQueueDepth is { } queue && queue >= 0 ? Math.Min(queue, 64) : null,
        CoachAnalysisCalls = CoachAnalysisCalls is { } calls && calls >= 0 ? Math.Min(calls, 1_000_000) : null,
        CoachAnalysisPeakMs = CoachAnalysisPeakMs is { } peak && double.IsFinite(peak) && peak >= 0
            ? Math.Min(peak, 3_600_000) : null,
        FlashPeakGapMs = Math.Max(0, FlashPeakGapMs), FlashP95GapMs = Math.Clamp(FlashP95GapMs, 0, 255),
        FlashTotalMemoryBytes = FlashTotalMemoryBytes >= 0 ? FlashTotalMemoryBytes : null,
        FlashFreeMemoryBytes = FlashFreeMemoryBytes >= 0 ? FlashFreeMemoryBytes : null,
        TraceDropped = Math.Max(0, TraceDropped), TraceFailedBatches = Math.Max(0, TraceFailedBatches), TracePending = Math.Max(0, TracePending),
    };
}

[Obfuscation(Exclude = true, ApplyToMembers = true)]
internal sealed record PerformanceEntry(long ElapsedMs, long ProcessSampleDelayMs, PerformanceSample Sample, ProcessPerformanceSample? Process);
[Obfuscation(Exclude = true, ApplyToMembers = true)]
internal sealed record PerformanceBattleContext(int Match, int CombatType, long StartedElapsedMs, long EndedElapsedMs, uint Round, bool Interrupted);
[Obfuscation(Exclude = true, ApplyToMembers = true)]
internal sealed record PerformanceHeader(int Format, DateTimeOffset StartedUtc, string? Version, int RetentionMinutes,
    long DroppedPending, long SamplingFailures, long CheckpointFailures, PerformanceBattleContext? Battle = null);
[Obfuscation(Exclude = true, ApplyToMembers = true)]
internal sealed record PerformanceSnapshot(PerformanceHeader Header, PerformanceEntry[] Samples);

/// <summary>60-minute bounded history. UI calls only enqueue; process sampling and checkpoints run off the UI thread.</summary>
internal sealed class PerformanceJournal : IDisposable
{
    internal const int RetentionMinutes = 60;
    internal const int Capacity = 721;
    internal const long RetentionMs = RetentionMinutes * 60 * 1000;
    internal const int MaxFileBytes = 2 * 1024 * 1024;
    internal static readonly string[] FileNames = ["performance-current.jsonl", "performance-previous.jsonl"];
    internal const int MaxBattleArchives = 10;
    private const int MaxPending = 32;
    private static readonly Encoding Utf8 = new UTF8Encoding(false);
    private readonly object _gate = new(), _drainGate = new(), _fileGate = new();
    private sealed record Pending(long At, PerformanceSample? Sample = null, PerformanceBattleContext? Battle = null);
    private readonly Queue<Pending> _pending = new();
    private readonly object _archiveGate = new();
    private int _lastArchiveMatch;
    private readonly Queue<PerformanceEntry> _samples = new();
    private readonly Func<long> _clock;
    private readonly Func<ProcessPerformanceSample?> _sampleProcess;
    private readonly long _startedAt;
    private readonly DateTimeOffset _startedUtc = DateTimeOffset.UtcNow;
    private readonly string _path;
    private readonly System.Threading.Timer? _timer;
    private bool _scheduled, _closed;
    private long _droppedPending, _samplingFailures, _checkpointFailures;

    public int Slot { get; }

    public PerformanceJournal(string folder, int slot, Func<ProcessPerformanceSample?>? sampleProcess = null,
        Func<long>? clock = null, bool checkpointTimer = true)
    {
        Slot = slot;
        _clock = clock ?? (() => Environment.TickCount64);
        _startedAt = _clock();
        _sampleProcess = sampleProcess ?? new ProcessPerformanceSampler().Sample;
        Directory.CreateDirectory(folder);
        _path = Path.Combine(folder, FileNames[0]);
        if (File.Exists(_path)) File.Move(_path, Path.Combine(folder, FileNames[1]), overwrite: true);
        Checkpoint();
        if (checkpointTimer) _timer = new System.Threading.Timer(_ => Checkpoint(), null, 30_000, 30_000);
    }

    public void Add(PerformanceSample sample)
    {
        bool schedule;
        lock (_gate)
        {
            if (_closed) return;
            if (!MakePendingRoom()) return; // 不挤掉已排队的终局边界。
            _pending.Enqueue(new(Math.Max(0, _clock() - _startedAt), Sample: sample.Normalize()));
            schedule = !_scheduled;
            _scheduled = true;
        }
        if (schedule) ThreadPool.QueueUserWorkItem(_ => Drain());
    }

    /// <summary>Socket/UI仅入队数值边界；在同一Drain流中先冻结边界前样本，再写盘。</summary>
    public void ArchiveBattle(int match, int combatType, long startedAt, uint round, bool interrupted)
    {
        if (match <= 0 || combatType != 17) return;
        bool schedule;
        lock (_gate)
        {
            if (_closed || match <= _lastArchiveMatch) return;
            if (!MakePendingRoom()) return;
            long end = Math.Max(0, _clock() - _startedAt);
            var context = new PerformanceBattleContext(match, combatType, Math.Clamp(startedAt - _startedAt, 0, end), end, round, interrupted);
            _pending.Enqueue(new(end, Battle: context)); _lastArchiveMatch = match;
            schedule = !_scheduled; _scheduled = true;
        }
        if (schedule) ThreadPool.QueueUserWorkItem(_ => Drain());
    }

    // 调用方持_gate；过载仍保留最新采样，只淘汰最旧Sample，归档边界不被新样本挤掉。
    private bool MakePendingRoom()
    {
        if (_pending.Count < MaxPending) return true;
        bool removed = false;
        int count = _pending.Count;
        for (int i = 0; i < count; i++)
        {
            var item = _pending.Dequeue();
            if (!removed && item.Sample is not null) { removed = true; _droppedPending++; }
            else _pending.Enqueue(item);
        }
        if (!removed) _droppedPending++;
        return removed;
    }

    private void Drain()
    {
        lock (_drainGate)
        {
            while (true)
            {
                Pending next;
                lock (_gate)
                {
                    if (_pending.Count == 0) { _scheduled = false; return; }
                    next = _pending.Dequeue();
                }
                if (next.Battle is { } boundary)
                {
                    PerformanceSnapshot frozen;
                    lock (_gate) frozen = Snapshot(boundary);
                    WriteBattleArchive(frozen);
                    continue;
                }
                if (next.Sample is not { } sample) continue;
                ProcessPerformanceSample? process = null;
                try { process = _sampleProcess()?.Normalize(); }
                catch { Interlocked.Increment(ref _samplingFailures); }
                long delay = Math.Max(0, _clock() - _startedAt - next.At);
                lock (_gate)
                {
                    _samples.Enqueue(new(next.At, delay, sample, process));
                    while (_samples.Count > Capacity || (_samples.Count != 0 && next.At - _samples.Peek().ElapsedMs > RetentionMs))
                        _samples.Dequeue();
                }
            }
        }
    }

    public PerformanceSnapshot Capture()
    {
        Drain();
        lock (_gate) return Snapshot();
    }

    private PerformanceSnapshot Snapshot(PerformanceBattleContext? battle = null) => new(
        new(1, _startedUtc, typeof(PerformanceJournal).Assembly.GetName().Version?.ToString(), RetentionMinutes,
            _droppedPending, Interlocked.Read(ref _samplingFailures), Interlocked.Read(ref _checkpointFailures), battle),
        _samples.Where(x => battle is null || x.ElapsedMs <= battle.EndedElapsedMs && x.ElapsedMs >= Math.Max(0, battle.EndedElapsedMs - RetentionMs)).ToArray());

    internal static string[] BattleArchivePaths(string folder)
    {
        try
        {
            return Directory.EnumerateFiles(folder, "performance-battle-*.jsonl", SearchOption.TopDirectoryOnly)
                .Where(p => System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(p), @"^performance-battle-[0-9]{19}-[0-9]{10}-[0-9]{14}\.jsonl$"))
                .OrderByDescending(p => Path.GetFileName(p), StringComparer.Ordinal).Take(MaxBattleArchives).ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return []; }
    }

    private void WriteBattleArchive(PerformanceSnapshot snapshot)
    {
        if (snapshot.Header.Battle is not { } battle) return;
        // 与current检查点不同的文件锁：Checkpoint持_fileGate后Capture会等Drain，不能反向获取它。
        lock (_archiveGate)
        {
            string folder = Path.GetDirectoryName(_path)!;
            string path = Path.Combine(folder, $"performance-battle-{_startedUtc.UtcDateTime.Ticks:D19}-{battle.Match:D10}-{battle.EndedElapsedMs:D14}.jsonl");
            string temporary = path + ".tmp";
            try
            {
                string text = JsonLines(snapshot);
                if (Utf8.GetByteCount(text) > MaxFileBytes) throw new IOException("Performance battle archive limit exceeded");
                File.WriteAllText(temporary, text, Utf8); File.Move(temporary, path, overwrite: true);
                // 必须成功取得完整单次列表后才删，不能把容错helper的空结果当作空白名单。
                var all = Directory.EnumerateFiles(folder, "performance-battle-*.jsonl", SearchOption.TopDirectoryOnly)
                    .Where(p => System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(p), @"^performance-battle-[0-9]{19}-[0-9]{10}-[0-9]{14}\.jsonl$"))
                    .OrderByDescending(p => Path.GetFileName(p), StringComparer.Ordinal).ToArray();
                foreach (var old in all.Skip(MaxBattleArchives)) File.Delete(old);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { Interlocked.Increment(ref _checkpointFailures); }
            finally { try { File.Delete(temporary); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } }
        }
    }

    public void Checkpoint() => Checkpoint(final: false);

    private void Checkpoint(bool final)
    {
        lock (_fileGate)
        {
            lock (_gate) if (_closed && !final) return;
            try
            {
                var snapshot = Capture();
                string text = JsonLines(snapshot);
                if (Utf8.GetByteCount(text) > MaxFileBytes) throw new IOException("Performance history limit exceeded");
                string temporary = _path + ".tmp";
                File.WriteAllText(temporary, text, Utf8);
                File.Move(temporary, _path, overwrite: true);
            }
            catch { Interlocked.Increment(ref _checkpointFailures); }
        }
    }

    public void Dispose()
    {
        lock (_gate) _closed = true;
        _timer?.Dispose();
        Checkpoint(final: true);
    }

    public static string JsonLines(PerformanceSnapshot snapshot)
    {
        var text = new StringBuilder(JsonSerializer.Serialize(snapshot.Header)).Append('\n');
        foreach (var entry in snapshot.Samples) text.Append(JsonSerializer.Serialize(entry)).Append('\n');
        return text.ToString();
    }

    public static PerformanceSnapshot? Read(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length is <= 0 or > MaxFileBytes) return null;
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, Utf8);
            string? line = reader.ReadLine();
            if (line is null) return null;
            var header = JsonSerializer.Deserialize<PerformanceHeader>(line);
            if (header is not { Format: 1 }) return null;
            header = header with { Version = Version.TryParse(header.Version, out var version) ? version.ToString() : null,
                RetentionMinutes = header.RetentionMinutes is 30 or 60 ? header.RetentionMinutes : 30,
                DroppedPending = Math.Max(0, header.DroppedPending),
                SamplingFailures = Math.Max(0, header.SamplingFailures), CheckpointFailures = Math.Max(0, header.CheckpointFailures) };
            long retentionMs = header.RetentionMinutes * 60L * 1000;
            int capacity = header.RetentionMinutes * 12 + 1;
            var entries = new Queue<PerformanceEntry>();
            while ((line = reader.ReadLine()) is not null)
            {
                try
                {
                    var entry = JsonSerializer.Deserialize<PerformanceEntry>(line);
                    if (entry is null || entry.Sample is null || entry.ElapsedMs < 0) continue;
                    entry = entry with { ProcessSampleDelayMs = Math.Max(0, entry.ProcessSampleDelayMs),
                        Sample = entry.Sample.Normalize(), Process = entry.Process?.Normalize() };
                    if (entries.Count > 0 && entry.ElapsedMs < entries.Last().ElapsedMs) continue;
                    entries.Enqueue(entry);
                    while (entries.Count > capacity || entry.ElapsedMs - entries.Peek().ElapsedMs > retentionMs) entries.Dequeue();
                }
                catch (JsonException) { /* A crash can leave a partial last line. */ }
            }
            return new(header, entries.ToArray());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException) { return null; }
    }

    internal static uint CounterDelta(uint current, uint previous) => unchecked(current - previous);

    public static Dictionary<string, object?> Summary(PerformanceSnapshot snapshot)
    {
        var all = snapshot.Samples;
        var active = all.Where(x => x.Sample.Active).ToArray();
        var flashActive = active.Where(x => x.Sample.FlashHealthAvailable).ToArray();
        var flash = flashActive.Where(x => x.Sample.FlashWindowMs >= 1000).ToArray();
        long postedSamples = active.Sum(x => (long)x.Sample.UiPostedSamples);
        static (long? First, long? Last, long? Change) Range(IEnumerable<long?> values)
        {
            var known = values.Where(x => x.HasValue).Select(x => x!.Value).ToArray();
            return known.Length == 0 ? (null, null, null) : (known[0], known[^1], known[^1] - known[0]);
        }
        var workingSet = Range(all.Select(x => x.Process?.WorkingSetBytes));
        var privateBytes = Range(all.Select(x => x.Process?.PrivateBytes));
        var managedHeap = Range(all.Select(x => x.Process?.ManagedHeapBytes));
        var managedAllocated = Range(all.Select(x => x.Process?.ManagedAllocatedBytes));
        var gc0 = Range(all.Select(x => (long?)x.Process?.ManagedGc0));
        var gc1 = Range(all.Select(x => (long?)x.Process?.ManagedGc1));
        var gc2 = Range(all.Select(x => (long?)x.Process?.ManagedGc2));
        var trims = Range(all.Select(x => (long?)x.Sample.MemoryTrimCount));
        var trimmedBytes = Range(all.Select(x => x.Sample.MemoryTrimmedBytes));
        var handles = Range(all.Select(x => (long?)x.Process?.Handles));
        var gdi = Range(all.Select(x => (long?)x.Process?.GdiObjects));
        var user = Range(all.Select(x => (long?)x.Process?.UserObjects));
        var flashTotal = Range(flashActive.Select(x => x.Sample.FlashTotalMemoryBytes));
        var flashFree = Range(flashActive.Select(x => x.Sample.FlashFreeMemoryBytes));
        ulong pageFaults = 0, shown = 0, late = 0, drops = 0, skipped = 0;
        bool haveSkippedDelta = false;
        for (int i = 1; i < all.Length; i++)
        {
            var a = all[i - 1]; var b = all[i];
            if (a.Process?.PageFaults is { } oldFaults && b.Process?.PageFaults is { } newFaults)
                pageFaults += CounterDelta(newFaults, oldFaults);
            if (!a.Sample.Active || !b.Sample.Active || !a.Sample.PresentationActive || !b.Sample.PresentationActive ||
                a.Sample.PresentationSession != b.Sample.PresentationSession) continue;
            shown += CounterDelta(b.Sample.Shown, a.Sample.Shown);
            late += CounterDelta(b.Sample.Late, a.Sample.Late);
            drops += CounterDelta(b.Sample.Dropped, a.Sample.Dropped);
            if (a.Sample.SourceSkipped is { } oldSkip && b.Sample.SourceSkipped is { } newSkip)
            {
                skipped += CounterDelta(newSkip, oldSkip);
                haveSkippedDelta = true;
            }
        }
        // Fixed literal keys keep the support format stable through release obfuscation.
        // No caller-supplied strings or dictionaries enter this allowlist.
        return new(StringComparer.Ordinal)
        {
            ["Format"] = 1, ["RetentionMinutes"] = snapshot.Header.RetentionMinutes,
            ["Samples"] = all.Length, ["ActiveSamples"] = active.Length,
            ["FirstElapsedMs"] = all.FirstOrDefault()?.ElapsedMs, ["LastElapsedMs"] = all.LastOrDefault()?.ElapsedMs,
            ["RetainedMs"] = all.Length > 1 ? all[^1].ElapsedMs - all[0].ElapsedMs : 0,
            ["DroppedPending"] = snapshot.Header.DroppedPending, ["SamplingFailures"] = snapshot.Header.SamplingFailures,
            ["CheckpointFailures"] = snapshot.Header.CheckpointFailures,
            ["FirstWorkingSetBytes"] = workingSet.First, ["LastWorkingSetBytes"] = workingSet.Last, ["WorkingSetBytesChange"] = workingSet.Change,
            ["FirstPrivateBytes"] = privateBytes.First, ["LastPrivateBytes"] = privateBytes.Last, ["PrivateBytesChange"] = privateBytes.Change,
            ["FirstManagedHeapBytes"] = managedHeap.First, ["LastManagedHeapBytes"] = managedHeap.Last, ["ManagedHeapBytesChange"] = managedHeap.Change,
            ["ManagedAllocatedBytesIncrease"] = managedAllocated.Change,
            ["ManagedGc0Increase"] = gc0.Change, ["ManagedGc1Increase"] = gc1.Change, ["ManagedGc2Increase"] = gc2.Change,
            ["WorkingSetTrimsIncrease"] = trims.Change, ["TrimmedWorkingSetBytesIncrease"] = trimmedBytes.Change,
            ["FirstHandles"] = handles.First, ["LastHandles"] = handles.Last, ["HandlesChange"] = handles.Change,
            ["FirstGdiObjects"] = gdi.First, ["LastGdiObjects"] = gdi.Last, ["GdiObjectsChange"] = gdi.Change,
            ["FirstUserObjects"] = user.First, ["LastUserObjects"] = user.Last, ["UserObjectsChange"] = user.Change,
            ["FirstActiveFlashTotalMemoryBytes"] = flashTotal.First, ["LastActiveFlashTotalMemoryBytes"] = flashTotal.Last, ["ActiveFlashTotalMemoryBytesChange"] = flashTotal.Change,
            ["FirstActiveFlashFreeMemoryBytes"] = flashFree.First, ["LastActiveFlashFreeMemoryBytes"] = flashFree.Last, ["ActiveFlashFreeMemoryBytesChange"] = flashFree.Change,
            ["LogicalProcessors"] = all.Select(x => x.Process?.LogicalProcessors).LastOrDefault(x => x.HasValue),
            ["PeakCpuPercent"] = all.Where(x => x.Process?.CpuPercent is not null).Select(x => x.Process!.CpuPercent).DefaultIfEmpty().Max(),
            ["PageFaultsIncrease"] = pageFaults,
            ["MinimumActiveFlashFps"] = flash.Length > 0 ? (double?)flash.Min(x => x.Sample.FlashFrames * 1000.0 / x.Sample.FlashWindowMs) : null,
            ["PeakActiveFlashGapMs"] = flashActive.Select(x => (int?)x.Sample.FlashPeakGapMs).DefaultIfEmpty().Max(),
            ["PeakActiveFlashP95GapMs"] = flashActive.Select(x => (int?)x.Sample.FlashP95GapMs).DefaultIfEmpty().Max(),
            ["ActiveFlashSlowFrames"] = flashActive.Length == 0 ? (long?)null : flashActive.Sum(x => (long)x.Sample.FlashSlowFrames),
            ["PeakActiveUiDelayMs"] = active.Select(x => x.Sample.UiPeakDelayMs).DefaultIfEmpty().Max(),
            ["PeakActiveUiP95DelayMs"] = active.Select(x => x.Sample.UiP95DelayMs).DefaultIfEmpty().Max(),
            ["ActiveUiStalls200Ms"] = active.Sum(x => (long)x.Sample.UiStalls200Ms),
            ["PeakActiveUiPostedDelayMs"] = active.Select(x => x.Sample.UiPostedPeakDelayMs).DefaultIfEmpty().Max(),
            ["ActiveUiPostedSamples"] = postedSamples,
            ["ActiveUiPostedStalls200Ms"] = postedSamples > 0 ? active.Sum(x => (long)x.Sample.UiPostedStalls200Ms) : (long?)null,
            ["PeakActiveUiTimerAgeMs"] = active.Select(x => x.Sample.UiTimerAgeMs).DefaultIfEmpty().Max(),
            ["PeakActiveHostFlashCallMs"] = PeakWork(active, UiWorkKind.FlashCall),
            ["PeakActiveHostSnapshotApplyMs"] = PeakWork(active, UiWorkKind.SnapshotApply),
            ["PeakActiveHostBattlePaintMs"] = PeakWork(active, UiWorkKind.BattlePaint),
            ["PeakActiveHostMaintenanceTickMs"] = PeakWork(active, UiWorkKind.MaintenanceTick),
            ["ActiveCoachWindowOpenSamples"] = active.Any(x => x.Sample.CoachWindowOpen.HasValue)
                ? (int?)active.Count(x => x.Sample.CoachWindowOpen == true) : null,
            ["PeakActiveCoachQueueDepth"] = active.Select(x => x.Sample.CoachQueueDepth).DefaultIfEmpty().Max(),
            ["PeakActiveCoachAnalysisMs"] = active.Select(x => x.Sample.CoachAnalysisPeakMs).DefaultIfEmpty().Max(),
            ["ActivePresentationShownIncrease"] = shown, ["ActivePresentationLateIncrease"] = late,
            ["ActivePresentationDropsIncrease"] = drops, ["ActiveSourceSkippedIncrease"] = haveSkippedDelta ? (ulong?)skipped : null,
            ["PeakActiveQueueDelayUs"] = active.Where(x => x.Sample.NativeDetailsAvailable).Select(x => (uint?)x.Sample.PeakQueueDelayUs).DefaultIfEmpty().Max(),
            ["PeakActiveSourceQueueDepth"] = active.Where(x => x.Sample.SourceQueueDepth.HasValue).Select(x => x.Sample.SourceQueueDepth).DefaultIfEmpty().Max(),
            ["PeakActivePresentationQueueDepth"] = active.Where(x => x.Sample.PresentationQueueDepth.HasValue).Select(x => x.Sample.PresentationQueueDepth).DefaultIfEmpty().Max(),
            ["PeakTraceDropped"] = all.Select(x => x.Sample.TraceDropped).DefaultIfEmpty().Max(),
            ["PeakTraceFailedBatches"] = all.Select(x => x.Sample.TraceFailedBatches).DefaultIfEmpty().Max(),
            ["PeakProcessSampleDelayMs"] = all.Select(x => x.ProcessSampleDelayMs).DefaultIfEmpty().Max(),
        };
    }

    private static double? PeakWork(IEnumerable<PerformanceEntry> entries, UiWorkKind kind) =>
        entries.SelectMany(x => x.Sample.HostWork ?? []).Where(x => x.Kind == kind && x.Calls > 0)
            .Select(x => (double?)x.PeakMs).DefaultIfEmpty().Max();

    public static string SummaryText(PerformanceSnapshot snapshot) =>
        "天机画面性能观测摘要\n" + JsonSerializer.Serialize(Summary(snapshot), new JsonSerializerOptions { WriteIndented = true }) +
        "\n\nActive=前台可见游戏；帧率、卡顿汇总仅统计 Active 样本。Process 内存是整个天机进程，Flash 内存来自播放器只读回调。\n" +
        "P95 为 1ms 分桶、最高 255ms 的近似值，Peak 是未截断峰值。缺失字段/null 表示未提供或不可读取，不代表零。\n" +
        "UiPeak 是普通WM_TIMER心跳迟到，不等于连续冻结；UiPostedPeak 是独立投递UI消息的排队耗时。UiTimerAge 大但 UiPostedPeak 小时，应检查计时器调度饥饿。\n" +
        "HostWork 仅统计客户端主动COM调用、卡片构建、同步绘制和每秒维护；各段包含嵌套工作，耗时不可直接相加。它不包含Flash自行执行的所有脚本/绘制。\n" +
        "Coach 字段仅观测对战小助手窗口、待分析队列和本采样窗口分析调用；未提供时为null，不等于未开启或零耗时。\n" +
        "ManagedHeap/ManagedAllocated/ManagedGc 是.NET宿主观测，不是Flash堆；采样不强制垃圾回收，GC次数也不表示停顿时长。\n" +
        "CpuPercent 按全部逻辑处理器总容量归一化；单个繁忙 Flash 线程可能只占总容量的几个百分点，请结合 LogicalProcessors 判断。\n" +
        "Flash/UI Peak 是采样窗口峰值；原生 Peak* 是呈现管线累计峰值，观测到峰值的采样时刻不等于它实际发生的时刻。\n" +
        "FlashSlowFrames 是每个采样窗口的慢帧数；页面缺页计数含软缺页，不能仅据此认定磁盘换页。\n" +
        "原生呈现计数按同一 PresentationSession 求差，已处理32位回绕；会话重建不算作巨量丢帧。\n" +
        "这是观测数据，不会单独判定内存泄漏或具体模块故障；应对比相同场景/负载及前后台状态。\n";
}
