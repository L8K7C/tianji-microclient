using System.Buffers.Binary;

namespace Tianji.Core.Combat;

// One live battle only. All timestamps use the same monotonic clock. No body, account,
// endpoint, serial, handle, exception text or callback to game logic is retained.
internal sealed partial class BattleConnectionTrace(int match, long startedAt)
{
    // Windows SDK mstcpip.h TCP_INFO_v0，使用实际返回长度，不从未填充的尾部读零。
    internal static void ReadTcpProgress(ReadOnlySpan<byte> info, Dictionary<string, object?> sample)
    {
        if (info.Length >= 4) sample["tcpState"] = BinaryPrimitives.ReadUInt32LittleEndian(info);
        if (info.Length < 84) return;
        sample["bytesInFlight"] = BinaryPrimitives.ReadUInt32LittleEndian(info[28..]);
        sample["sendWindow"] = BinaryPrimitives.ReadUInt32LittleEndian(info[36..]);
        sample["receiveWindow"] = BinaryPrimitives.ReadUInt32LittleEndian(info[40..]);
        sample["tcpBytesOut"] = BinaryPrimitives.ReadUInt64LittleEndian(info[48..]);
        sample["tcpBytesIn"] = BinaryPrimitives.ReadUInt64LittleEndian(info[56..]);
        sample["bytesRetransmitted"] = BinaryPrimitives.ReadUInt32LittleEndian(info[68..]);
        sample["timeoutEpisodes"] = BinaryPrimitives.ReadUInt32LittleEndian(info[80..]);
    }

    internal int Match { get; } = match;
    private readonly object _gate = new();
    private bool _closed;
    private uint _round;
    private long? _settled, _readyApplied, _readyParsed, _lastRead, _lastFrame, _lastBattleFrame;
    private long? _lastSample, _readErrorAt, _eof, _emptyAfterFilter;
    private long? _movieRequested, _lastResultParsed, _lastAckParsed;
    private long? _loadRequested, _loadParsed, _loadDecoded;
    private int? _loadCode;
    private bool _loadReportPending;
    private Write? _loadWrite;
    private long? _lastStartRefused;
    private int? _lastStartCode;
    private string? _lastStartMessage;
    private uint? _lastBattleCommand;
    private string? _emptyStage;
    private int? _emptyRawBytes;
    private int? _readyBatchRaw, _readyBatchReturned;
    private bool _slowReady;
    private int? _readError;
    private int _buffered, _resyncs, _readCount, _changedReads, _skippedAsync, _captureErrors;
    private int _parsedReadyCount, _appliedReadyCount, _lastRawBytes, _lastGameBytes;
    private long? _lastReadReturn, _lastWouldBlock;
    private int _readReturns, _wouldBlockReturns;
    private long _recvEntered, _recvNativeReturned, _recvDelivered;
    private bool? _actionBeforeReady;
    private Write? _movie, _action;

    // The offset matters when a single system write contains several frames.
    internal readonly record struct Part(uint Command, int Offset, int Size, int LoadOffset = 0, int LoadSize = 0)
    {
        internal static Part Find(ReadOnlySpan<byte> data)
        {
            Part selected = default, load = default;
            int offset = 0;
            while (data.Length >= Adf.HeadLen && BinaryPrimitives.ReadUInt16BigEndian(data) == Adf.Magic)
            {
                int size = Adf.HeadLen + BinaryPrimitives.ReadUInt16BigEndian(data[18..]);
                if (size > data.Length) break;
                uint command = BinaryPrimitives.ReadUInt32BigEndian(data[4..]);
                if (command == CombatCodec.TResLoad && load.Size == 0) load = new(command, offset, size);
                if (selected.Command != CombatCodec.TReqMvend &&
                    command is CombatCodec.TReqMvend or CombatCodec.TReqFight) selected = new(command, offset, size);
                offset += size;
                data = data[size..];
            }
            if (selected.Size == 0) selected = load;
            return selected with { LoadOffset = load.Offset, LoadSize = load.Size };
        }
    }

    private readonly record struct Write(long At, int Size, int Written, int? Error, bool SameConnection, bool Wsa);

    internal void Written(Part part, int written, int? error, bool sameConnection, bool wsa, long now)
    {
        if (part.Size <= 0) return;
        var result = new Write(now, part.Size, Math.Clamp(written - part.Offset, 0, part.Size), error, sameConnection, wsa);
        lock (_gate)
        {
            if (_closed) return;
            if (part.Command == CombatCodec.TReqMvend) _movie = result;
            if (part.Command == CombatCodec.TReqFight)
            {
                _action = result;
                _actionBeforeReady = _settled.HasValue ? !_readyApplied.HasValue : null;
            }
            if (part.LoadSize > 0)
                _loadWrite = new Write(now, part.LoadSize, Math.Clamp(written - part.LoadOffset, 0, part.LoadSize),
                    error, sameConnection, wsa);
        }
    }

    // Separate a silent reader from a call waiting in Winsock or in our receive hook.
    // Neither the socket thread nor the sampler takes a new lock for these milestones.
    internal void ReceiveEntered() => Interlocked.Increment(ref _recvEntered);
    internal void ReceiveNativeReturned() => Interlocked.Increment(ref _recvNativeReturned);
    internal void ReceiveDelivered() => Interlocked.Increment(ref _recvDelivered);

    // True only when a late ready was processed in this read. Sample after local
    // processing so that the diagnostic includes the actual length returned to Flash.
    internal bool Read(int raw, int returned, int? error, bool asynchronous, bool hasCapacity, long now,
        string? emptyStage = null, bool readyInRead = false)
    {
        lock (_gate)
        {
            if (_closed) return false;
            _lastReadReturn = now;
            _readReturns++;
            if (asynchronous) { _skippedAsync++; return false; }
            if (error.HasValue)
            {
                if (error == 10035)
                {
                    _lastWouldBlock = now;
                    _wouldBlockReturns++;
                }
                // Nonblocking retry / pending IO is not proof of disconnection.
                if (error is not (10035 or 997)) { _readErrorAt = now; _readError = error; }
                return false;
            }
            if (raw == 0 && hasCapacity) _eof ??= now;
            if (raw <= 0) return false;
            _lastRead = now;
            _readCount++;
            _lastRawBytes = raw;
            _lastGameBytes = returned;
            if (raw != returned) _changedReads++;
            if (returned == 0)
            {
                _emptyAfterFilter = now;
                _emptyRawBytes = raw;
                _emptyStage = emptyStage is "scene" or "routine" or "chat" or "mode" or "animation"
                    ? emptyStage : "other";
            }
            if (!readyInRead || !_readyParsed.HasValue) return false;
            _readyBatchRaw = raw;
            _readyBatchReturned = returned;
            bool report = _slowReady;
            _slowReady = false;
            return report;
        }
    }

    internal void Parsed(uint command, int buffered, int resyncs, long now)
    {
        lock (_gate)
        {
            if (_closed) return;
            _buffered = buffered;
            _resyncs = resyncs;
            if (command == 0) return; // incomplete read
            _lastFrame = now;
            if (command is >= CombatCodec.TReqStart and <= CombatCodec.TReqAllMvend)
            {
                _lastBattleFrame = now;
                _lastBattleCommand = command;
            }
            if (command == CombatCodec.TResLoad) _loadParsed ??= now;
            if (command == CombatCodec.TReqFight) _lastAckParsed = now;
            if (command == CombatCodec.TResFight) _lastResultParsed = now;
            if (command == CombatCodec.TReqAllMvend)
            {
                _readyParsed = now;
                _parsedReadyCount++;
                _readyBatchRaw = _readyBatchReturned = null;
            }
        }
    }

    internal void StartRefused(int code, string? message, long now)
    {
        lock (_gate)
        {
            if (_closed) return;
            _lastStartCode = code;
            _lastStartMessage = string.IsNullOrWhiteSpace(message) ? null
                : (message.Length > 120 ? message[..120] : message);
            _lastStartRefused = now;
        }
    }

    internal void CaptureFailed() { lock (_gate) { if (!_closed) _captureErrors++; } }

    internal void LoadRequested(long now)
    {
        lock (_gate) { if (!_closed) _loadRequested ??= now; }
    }

    internal void LoadDecoded(int code, long now)
    {
        lock (_gate)
        {
            if (_closed || _loadCode == 0) return;
            _loadDecoded = now;
            _loadCode = code;
            _loadReportPending |= code != 0 || now - (_loadRequested ?? _loadWrite?.At) >= 15_000;
        }
    }

    internal void MovieRequested(long now)
    {
        lock (_gate) { if (!_closed) _movieRequested ??= now; }
    }

    internal void Settled(uint round, long now)
    {
        lock (_gate)
        {
            if (_closed) return;
            _round = round;
            _settled = now;
            _movie = null;
            _readyParsed = _readyApplied = _movieRequested = null;
            _readyBatchRaw = _readyBatchReturned = null;
            _slowReady = false;
        }
    }

    internal void Ready(long now)
    {
        lock (_gate)
        {
            if (_closed) return;
            if (!_readyApplied.HasValue && now - _settled >= 15_000) _slowReady = true;
            _readyApplied = now;
            _appliedReadyCount++;
        }
    }

    // 可选诊断扩展。直连客户端没有附加传输层，编译器会消去这两个调用。
    partial void IncludeTransportTiming(ref long? submitted, ref bool unhealthy);
    partial void IncludeTransportDetails(Dictionary<string, object?> data, long origin);

    internal Dictionary<string, object?>? Snapshot(long now, bool force = false, bool close = false)
    {
        long? Ms(long? at) => at - startedAt;
        Dictionary<string, object?>? WriteData(Write? value) => value is not { } w ? null : new()
        {
            ["atMs"] = Ms(w.At), ["expected"] = w.Size, ["written"] = w.Written, ["error"] = w.Error,
            ["sameConnection"] = w.SameConnection, ["api"] = w.Wsa ? "WSASend" : "send"
        };
        lock (_gate)
        {
            if (_closed) return null;
            _closed = close;
            bool waiting = _settled.HasValue && !_readyApplied.HasValue;
            // 加载资源可耗时数十秒。只有游戏提交就绪后才开始计确认等待。
            long? submitted = _loadRequested ?? _loadWrite?.At;
            bool unhealthy = _eof.HasValue || _readErrorAt.HasValue || _emptyAfterFilter.HasValue ||
                _captureErrors != 0 || Incomplete(_movie) || Incomplete(_action);
            IncludeTransportTiming(ref submitted, ref unhealthy);
            bool opening = !_settled.HasValue && !_readyApplied.HasValue && !_lastResultParsed.HasValue &&
                !_lastAckParsed.HasValue && !_loadDecoded.HasValue;
            long? openingWait = opening ? now - (submitted ?? startedAt) : null;
            bool loadStalled = openingWait >= (submitted.HasValue ? 15_000 : 60_000);
            long? actionWithoutResult = _action is { } action && action.At > (_lastResultParsed ?? long.MinValue)
                && action.At > (_readyApplied ?? long.MinValue) ? now - action.At : null;
            bool stalled = (waiting && now - _settled >= 15_000) || actionWithoutResult >= 15_000;
            static bool Incomplete(Write? write) => write is { } w && (w.Written != w.Size || !w.SameConnection);
            if (!force && !stalled && !unhealthy && !loadStalled && !_loadReportPending &&
                !(opening && (Incomplete(_loadWrite) || (close && submitted.HasValue)))) return null;
            if (!force && !close && now - _lastSample < 15_000) return null;
            _lastSample = now;
            _loadReportPending = false;
            var data = new Dictionary<string, object?>
            {
                ["match"] = Match, ["round"] = _round, ["elapsedMs"] = Ms(now), ["settledMs"] = Ms(_settled),
                // 只描述最后观测到的阶段，未见写入不等于游戏未发送。
                ["waitStage"] = actionWithoutResult.HasValue
                    ? (_lastAckParsed >= _action?.At ? "ack_without_result" : "action_without_ack")
                    : !waiting ? null : _readyParsed.HasValue ? "ready_not_applied"
                    : _movie is null ? (_movieRequested.HasValue ? "movie_write_unobserved" : "movie_unobserved")
                    : Incomplete(_movie) ? "movie_write_incomplete" : "movie_written_wait_ready",
                ["readIdleMs"] = now - _lastRead,
                ["openingWaitMs"] = openingWait,
                ["openingStage"] = !opening ? null : _loadParsed.HasValue ? "await_load_decode" :
                    submitted.HasValue ? "await_load_ack" : "await_load_submit",
                ["loadRequestedMs"] = Ms(_loadRequested), ["loadWrite"] = WriteData(_loadWrite),
                ["loadParsedMs"] = Ms(_loadParsed), ["loadDecodedMs"] = Ms(_loadDecoded), ["loadCode"] = _loadCode,
                ["waitingMs"] = waiting ? now - _settled : null, ["readyParsedMs"] = Ms(_readyParsed),
                ["readyAppliedMs"] = Ms(_readyApplied), ["parsedReadyCount"] = _parsedReadyCount,
                ["readyBatchRaw"] = _readyBatchRaw, ["readyBatchReturned"] = _readyBatchReturned,
                ["appliedReadyCount"] = _appliedReadyCount, ["movieRequestedMs"] = Ms(_movieRequested),
                ["movieWrite"] = WriteData(_movie), ["lastAckParsedMs"] = Ms(_lastAckParsed),
                ["lastResultParsedMs"] = Ms(_lastResultParsed), ["actionWithoutResultMs"] = actionWithoutResult,
                ["lastActionWrite"] = WriteData(_action), ["lastReadMs"] = Ms(_lastRead), ["readCount"] = _readCount,
                ["actionBeforeReady"] = _actionBeforeReady, ["lastReadReturnMs"] = Ms(_lastReadReturn),
                ["readReturns"] = _readReturns, ["lastWouldBlockMs"] = Ms(_lastWouldBlock),
                ["wouldBlockReturns"] = _wouldBlockReturns,
                ["recvEntered"] = Interlocked.Read(ref _recvEntered),
                ["recvNativeReturned"] = Interlocked.Read(ref _recvNativeReturned),
                ["recvDelivered"] = Interlocked.Read(ref _recvDelivered),
                ["lastFrameMs"] = Ms(_lastFrame), ["lastBattleFrameMs"] = Ms(_lastBattleFrame),
                ["lastBattleCmd"] = _lastBattleCommand is { } bc ? "0x" + bc.ToString("X6") : null,
                ["lastStartRefusedMs"] = Ms(_lastStartRefused), ["lastStartCode"] = _lastStartCode,
                ["lastStartMessage"] = _lastStartMessage,
                ["bufferedBytes"] = _buffered, ["streamResyncs"] = _resyncs, ["asyncSkipped"] = _skippedAsync,
                ["captureErrors"] = _captureErrors, ["lastRawBytes"] = _lastRawBytes, ["lastGameBytes"] = _lastGameBytes,
                ["changedReads"] = _changedReads, ["emptyAfterFilterMs"] = Ms(_emptyAfterFilter),
                ["emptyStage"] = _emptyStage, ["emptyRawBytes"] = _emptyRawBytes,
                ["readErrorMs"] = Ms(_readErrorAt), ["readError"] = _readError, ["eofMs"] = Ms(_eof),
            };
            IncludeTransportDetails(data, startedAt);
            return data;
        }
    }
}
