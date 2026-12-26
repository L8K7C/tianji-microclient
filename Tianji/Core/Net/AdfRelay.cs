using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using BattleConnectionTrace = Tianji.Core.Combat.BattleConnectionTrace;

namespace Tianji.Core.Net;

/// <summary>一条被中继的流属于哪一类。</summary>
public enum RelayStreamKind
{
    /// <summary>首字节 0x95 0x27：ADF 明文帧，relay 参与（切帧 / 丢 / 改 / 造）。</summary>
    Adf,
    /// <summary>首字节 0x16：TLS ClientHello，盲转发，不终止。</summary>
    Tls,
    /// <summary>其它（或首字节等待超时）：原样转发，任何字节都不丢。</summary>
    Raw,
}

/// <summary>
/// 一帧的处置。<see cref="Forward"/> = 原帧照发；<see cref="ToClient"/> / <see cref="ToServer"/>
/// = 额外造出来的帧，明确写明写给哪一侧（对战模式的两个桩包都是写给客户端；代发查询才是给服务器）。
/// 这一层不猜方向，M3 接上来时不用再绕。
/// </summary>
public readonly record struct RelayDecision(
    bool Forward,
    IReadOnlyList<Adf.Frame>? ToClient,
    IReadOnlyList<Adf.Frame>? ToServer)
{
    public static RelayDecision Pass => new(true, null, null);
    public static RelayDecision Drop => new(false, null, null);
    /// <summary>不转发原帧，改为把造好的帧写给客户端（桩回包 / 改包都走这里）。</summary>
    public static RelayDecision Replace(Adf.Frame toClient) => new(false, new[] { toClient }, null);

    /// <summary>原帧照发，额外补一帧给服务器（代发查询）。</summary>
    public static RelayDecision ForwardWith(params Adf.Frame[] toServer) =>
        new(true, null, toServer.Length == 0 ? null : toServer);

    /// <summary>
    /// 原帧照发，额外给客户端补一帧造出来的回包。
    /// 剧院秒切用它：请求照常上行（会话合法），同时本地回一条 0x030004，Flash 不用等服务端。
    /// </summary>
    public static RelayDecision ForwardWithClient(params Adf.Frame[] toClient) =>
        new(true, toClient.Length == 0 ? null : toClient, null);
}

/// <summary>
/// relay 的帧规则。返回 null = 原样转发；返回 <see cref="RelayDecision"/> = 按规则处置。
/// 对战模式（M3）只是这上面的一个实现：C→S 0x03214E 造回包、S→C 0x030024 丢、0x0B0515 改。
/// 规则抛异常时按放行处理（<see cref="AdfRelayStats.RuleErrors"/> 计数），绝不让规则炸掉连接。
/// </summary>
public sealed class AdfRelayPolicy
{
    public static AdfRelayPolicy PassThrough { get; } = new();

    /// <summary>C→S 帧（造出来的帧在 RelayDecision 里写明给客户端还是服务器）。</summary>
    public Func<Adf.Frame, RelayDecision?>? ClientFrame { get; init; }

    /// <summary>S→C 帧。</summary>
    public Func<Adf.Frame, RelayDecision?>? ServerFrame { get; init; }

    public RelayDecision Decide(bool fromClient, Adf.Frame frame) =>
        (fromClient ? ClientFrame : ServerFrame)?.Invoke(frame) ?? RelayDecision.Pass;
}

/// <summary>relay 的运行参数。测试里用 Port=0 拿系统分配的端口。</summary>
public sealed class AdfRelayOptions
{
    public IPAddress ListenAddress { get; init; } = IPAddress.Loopback;

    /// <summary>旧 TCP 回归专用。0 表示让系统分配端口。</summary>
    public int Port { get; init; }

    public AdfRelayPolicy Policy { get; init; } = AdfRelayPolicy.PassThrough;
    internal Func<uint, uint, int>? MatchContinuationGeneration { get; init; }
    internal Action<string>? MatchNotice { get; init; }

    /// <summary>客户端连上来后多久内必须发完 6 字节 preamble。</summary>
    public TimeSpan PreambleTimeout { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>preamble 之后等客户端第一个字节的时限；超时按 Raw 继续转发（服务端先说话的协议）。</summary>
    public TimeSpan FirstByteTimeout { get; init; } = TimeSpan.FromSeconds(15);

    public TimeSpan ConnectTimeout { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>一个方向结束后，等另一个方向的收尾时间。</summary>
    public TimeSpan DrainTimeout { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>单方向 ADF 缓冲上限；超过说明帧边界已经不可信，退化 Raw 原样转发。</summary>
    public int MaxBuffered { get; init; } = 1 << 20;

    /// <summary>
    /// 客户端的进程内通道必须提供 AF_UNIX 路径。路径无效时禁止回退到 TCP 监听。
    /// </summary>
    public string? ListenUnixPath { get; init; }

    /// <summary>
    /// AF_UNIX 客户端连接的目标解析：传入内核给的对端路径，由调用方按该路径查到原目标 IP。
    /// 仅当 ListenUnixPath 非空且客户端是 UnixDomainSocketEndPoint 时使用。
    /// </summary>
    public Func<string, IPEndPoint?>? ResolveUnixTarget { get; init; }

    /// <summary>目标白名单（生产应只放 443；null = 不限制，测试用）。</summary>
    public Func<IPEndPoint, bool>? AllowTarget { get; init; }

    /// <summary>
    /// 同进程目标解析：按客户端端点（127.0.0.1:本地端口）查它原本要连哪。
    /// 非 null 时不再读 6 字节 preamble —— SocketTap 的 connect 钩子会先登记（<see cref="RelayTargetRegistry"/>），
    /// 这样不用等 socket 可写再抢发 preamble（那是 10-27 挂掉的地方）。
    /// </summary>
    public Func<IPEndPoint, IPEndPoint?>? ResolveTarget { get; init; }

    /// <summary>ResolveTarget 还没登记时最多等多久（钩子的登记发生在 connect 返回之后几微秒）。</summary>
    public TimeSpan ResolveTimeout { get; init; } = TimeSpan.FromMilliseconds(500);

    /// <summary>
    /// 防卡换刷：给 S→C 帧算「要扣住多少毫秒」，0/null = 不扣。
    /// 只有本地中继在跑时才可能生效；判定逻辑在 <see cref="Tianji.Core.Combat.ResistSwapRefresh"/>。
    /// </summary>
    public Func<Tianji.Core.Adf.Frame, int>? HoldInboundMs { get; init; }

    /// <summary>扣帧/补发的诊断输出（写 %TEMP%\mx_resist.log）。</summary>
    public Action<string>? HoldLog { get; init; }
}

/// <summary>一次 relay 会话的结局（SessionCompleted 事件里给）。</summary>
public readonly record struct RelaySessionInfo(
    long Id,
    RelayStreamKind Kind,
    IPEndPoint Target,
    long UpFrames,
    long DownFrames,
    long UpBytes,
    long DownBytes,
    string? Error);

/// <summary>计数快照（Interlocked 累计）。</summary>
public readonly record struct AdfRelayStats(
    long Accepted,
    long Active,
    long Completed,
    long Failed,
    long AdfSessions,
    long TlsSessions,
    long RawSessions,
    long UpFrames,
    long DownFrames,
    long UpDropped,
    long DownDropped,
    long Emitted,
    long RuleErrors,
    long Desyncs,
    long UpBytes,
    long DownBytes,
    long Prefaces);

/// <summary>
/// 仅手动开启保护时使用的进程内通道。客户端只允许 AF_UNIX 本地端点，
/// TCP 监听分支仅随历史回归测试编译。
/// </summary>
public sealed class AdfRelay : IDisposable, IAsyncDisposable
{
    public const int PreambleLength = 6;
    private const int ListenBacklog = 64;

    private readonly AdfRelayOptions _opt;
    private readonly Socket _listener;
    private readonly string? _unixPath;
    private readonly CancellationTokenSource _cts = new();
    private readonly ConcurrentDictionary<long, RelaySession> _sessions = new();
    private readonly Task _accept;
    private readonly object _disposeGate = new();
    private bool _disposed;

    private long _nextId, _accepted, _active, _completed, _failed;
    private long _adfSessions, _tlsSessions, _rawSessions;
    private long _upFrames, _downFrames, _upDropped, _downDropped, _emitted, _ruleErrors, _desyncs;
    private long _upBytes, _downBytes, _prefaces;

    public AdfRelay(AdfRelayOptions? options = null)
    {
        _opt = options ?? new AdfRelayOptions();
        if (!string.IsNullOrWhiteSpace(_opt.ListenUnixPath))
        {
            var path = _opt.ListenUnixPath!;
            if (path.Length > 100) throw new IOException("unix socket path too long");
            _listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            try
            {
                try { if (File.Exists(path)) File.Delete(path); } catch { }
                _listener.Bind(new UnixDomainSocketEndPoint(path));
                _listener.Listen(ListenBacklog);
            }
            catch
            {
                _listener.Dispose();
                throw;
            }
            _unixPath = path;
            Port = 0;
        }
        else
        {
#if TIANJI_LEGACY_RELAY_TESTS
            _listener = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            try
            {
                _listener.Bind(new IPEndPoint(_opt.ListenAddress, _opt.Port));
                _listener.Listen(ListenBacklog);
            }
            catch
            {
                _listener.Dispose();
                throw;
            }
            Port = ((IPEndPoint)_listener.LocalEndPoint!).Port;
#else
            throw new InvalidOperationException("进程内通道缺少本地套接字路径。");
#endif
        }
        _accept = Task.Run(AcceptLoopAsync);
    }

    /// <summary>实际监听端口（Port=0 时是系统分配的）。</summary>
    public int Port { get; }

    public bool Running => !_disposed && !_cts.IsCancellationRequested;

    // 仅用于本机对局关联。端口只参与当次比较，歧义、半关闭或已移除的连接均不绑定。
    internal bool ObserveBattle(int localPort, BattleConnectionTrace trace)
    {
        if (localPort is < 1 or > 65535 || trace is null || !Running) return false;
        RelaySession? match = null;
        foreach (var entry in _sessions)
        {
            if (!entry.Value.MatchesLoopback(localPort)) continue;
            if (match is not null) return false;
            match = entry.Value;
        }
        return match is not null && Running && match.TryObserve(trace);
    }

    // 诊断只用本次通道的唯一名称关联。名称不写入日志，匹配失败时不借用其他会话。
    internal bool ObserveChannelBattle(string path, BattleConnectionTrace trace)
    {
        if (string.IsNullOrEmpty(path) || !Running) return false;
        RelaySession? match = null;
        foreach (var entry in _sessions)
        {
            if (!entry.Value.MatchesChannel(path)) continue;
            if (match is not null) return false;
            match = entry.Value;
        }
        return match is not null && Running && match.TryObserve(trace);
    }

    internal Dictionary<string, object?>? SampleUpstream(BattleConnectionTrace trace)
    {
        foreach (var entry in _sessions)
            if (entry.Value.SampleUpstream(trace) is { } sample) return sample;
        return null;
    }

    /// <summary>每条会话结束时回调一次（含失败原因）。</summary>
    public event Action<RelaySessionInfo>? SessionCompleted;

    public AdfRelayStats Stats => new(
        Interlocked.Read(ref _accepted),
        Interlocked.Read(ref _active),
        Interlocked.Read(ref _completed),
        Interlocked.Read(ref _failed),
        Interlocked.Read(ref _adfSessions),
        Interlocked.Read(ref _tlsSessions),
        Interlocked.Read(ref _rawSessions),
        Interlocked.Read(ref _upFrames),
        Interlocked.Read(ref _downFrames),
        Interlocked.Read(ref _upDropped),
        Interlocked.Read(ref _downDropped),
        Interlocked.Read(ref _emitted),
        Interlocked.Read(ref _ruleErrors),
        Interlocked.Read(ref _desyncs),
        Interlocked.Read(ref _upBytes),
        Interlocked.Read(ref _downBytes),
        Interlocked.Read(ref _prefaces));

    /// <summary>等所有会话收尾（测试/退出用）。</summary>
    public async Task<bool> WaitForIdleAsync(TimeSpan timeout, CancellationToken ct = default)
    {
        var clock = Stopwatch.StartNew();
        while (true)
        {
            if (Interlocked.Read(ref _active) == 0) return true;
            if (clock.Elapsed >= timeout) return false;
            await Task.Delay(10, ct).ConfigureAwait(false);
        }
    }

    /// <summary>preamble：[u32be IP][u16be 端口]。</summary>
    public static byte[] BuildPreamble(IPAddress ip, int port)
    {
        ArgumentNullException.ThrowIfNull(ip);
        if (ip.AddressFamily != AddressFamily.InterNetwork)
            throw new ArgumentException("relay preamble 只接受 IPv4", nameof(ip));
        if (port is < 1 or > 65535) throw new ArgumentOutOfRangeException(nameof(port));

        var buf = new byte[PreambleLength];
        ip.GetAddressBytes().CopyTo(buf, 0);
        BinaryPrimitives.WriteUInt16BigEndian(buf.AsSpan(4), (ushort)port);
        return buf;
    }

    public static bool TryParsePreamble(ReadOnlySpan<byte> data, out IPEndPoint target)
    {
        target = null!;
        if (data.Length < PreambleLength) return false;
        var port = BinaryPrimitives.ReadUInt16BigEndian(data[4..]);
        if (port == 0) return false;
        target = new IPEndPoint(new IPAddress(data[..4]), port);
        return true;
    }

    private async Task AcceptLoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            Socket client;
            try
            {
                client = await _listener.AcceptAsync(_cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { return; }
            catch (ObjectDisposedException) { return; }
            catch (SocketException) when (_cts.IsCancellationRequested) { return; }
            catch (SocketException)
            {
                await Task.Delay(20).ConfigureAwait(false);
                continue;
            }

            try { client.NoDelay = true; } catch { }

            var session = new RelaySession(this, Interlocked.Increment(ref _nextId), client);
            _sessions[session.Id] = session;
            Interlocked.Increment(ref _accepted);
            Interlocked.Increment(ref _active);
            _ = Task.Run(() => RunSessionAsync(session));
        }
    }

    private async Task RunSessionAsync(RelaySession session)
    {
        RelaySessionInfo info;
        try
        {
            info = await session.RunAsync(_cts.Token).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            info = session.Info(ex.GetType().Name + ": " + ex.Message);
        }
        finally
        {
            _sessions.TryRemove(session.Id, out _);
        }

        if (info.Error is null) Interlocked.Increment(ref _completed);
        else Interlocked.Increment(ref _failed);
        Interlocked.Decrement(ref _active);

        try { SessionCompleted?.Invoke(info); } catch { }
    }

    public async ValueTask DisposeAsync()
    {
        RelaySession[] live;
        Task accept;
        lock (_disposeGate)
        {
            if (_disposed) return;
            _disposed = true;
            accept = _accept;
            live = _sessions.Values.ToArray();
            try { _cts.Cancel(); } catch (ObjectDisposedException) { }
        }

        try { _listener.Dispose(); } catch { }
        if (_unixPath is not null) { try { if (File.Exists(_unixPath)) File.Delete(_unixPath); } catch { } }
        foreach (var session in live) session.Abort();

        try { await accept.ConfigureAwait(false); } catch { }
        bool idle = false;
        try { idle = await WaitForIdleAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false); } catch { }
        // 还有会话卡在半关闭时先留着 CTS：token 被释放后新注册会抛 ObjectDisposedException。
        if (idle) { try { _cts.Dispose(); } catch { } }
    }

    public void Dispose() => DisposeAsync().AsTask().GetAwaiter().GetResult();

    // ── 单条会话 ────────────────────────────────────────────────────────────

    private sealed class RelaySession
    {
        private readonly AdfRelay _owner;
        private readonly Socket _client;
        private Socket? _upstream;
        private SocketSink? _clientSink;
        private SocketSink? _upSink;
        private InboundHoldQueue? _hold;
#if TIANJI_LEGACY_RELAY_TESTS
        private InboundHoldQueue? _matchTimeout;
        private MatchContinuation? _matchContinuation;
#endif
        private readonly SemaphoreSlim _matchFrames = new(1);
        private RelayStreamKind _kind = RelayStreamKind.Raw;
        private IPEndPoint? _target;
        private string? _error;
        private long _upFrames, _downFrames, _upBytes, _downBytes;
        private readonly object _observationGate = new();
        private volatile bool _closing;
        private volatile BattleConnectionTrace? _battleTrace;

        // 下行泵独立记录，绑定对局前就可能已经在等读。锁内只记数字和固定阶段，不做 I/O。
        private readonly object _progressGate = new();
        private string _phase = "starting";
        private long _phaseSince = Environment.TickCount64, _readsStarted, _readsReturned, _progress, _receivedBytes;
        private int _queuedBytes, _lastBytes;

        private void DownStage(string phase, int queued = -1, int returned = -1)
        {
            lock (_progressGate)
            {
                _phase = phase;
                _phaseSince = Environment.TickCount64;
                _progress++;
                if (queued >= 0) _queuedBytes = queued;
                if (phase == "receive_start") _readsStarted++;
                if (returned >= 0) { _readsReturned++; _lastBytes = returned; _receivedBytes += returned; }
            }
        }

        internal Dictionary<string, object?>? SampleUpstream(BattleConnectionTrace trace)
        {
            if (!ReferenceEquals(trace, _battleTrace) || _upstream is not { } socket) return null;
            var data = new Dictionary<string, object?>();
            long progress;
            lock (_progressGate)
            {
                progress = _progress;
                data["phase"] = _phase;
                data["phaseMs"] = Environment.TickCount64 - _phaseSince;
                data["readsStarted"] = _readsStarted;
                data["readsReturned"] = _readsReturned;
                data["pumpBytesIn"] = _receivedBytes;
                data["lastBytes"] = _lastBytes;
                data["bufferedBytes"] = _queuedBytes;
            }
            _upSink?.SampleWrites(data);
            if (_clientSink is { } toGame)
            {
                var delivery = new Dictionary<string, object?>();
                toGame.SampleWrites(delivery);
                data["toGame"] = delivery;
            }
            try { data["availableBytes"] = socket.Available; }
            catch (SocketException ex) { data["availableError"] = ex.ErrorCode; }
            catch (ObjectDisposedException) { data["disposed"] = true; }
            data["pendingWorkItems"] = ThreadPool.PendingWorkItemCount;
            // 与本机游戏腿使用同一 SIO_TCP_INFO v0。只读已关联的上游，不读 SO_ERROR 或流内容。
            if (OperatingSystem.IsWindows())
            {
                try
                {
                    var info = new byte[128];
                    int size = socket.IOControl(unchecked((int)0xD8000027), new byte[4], info);
                    if ((uint)size <= info.Length) BattleConnectionTrace.ReadTcpProgress(info.AsSpan(0, size), data);
                }
                catch (SocketException ex) { data["tcpQueryError"] = ex.ErrorCode; }
                catch (ObjectDisposedException) { data["disposed"] = true; }
                catch (NotSupportedException) { data["tcpUnsupported"] = true; }
            }
            lock (_progressGate) data["movedDuringSample"] = progress != _progress;
            return ReferenceEquals(trace, _battleTrace) ? data : null;
        }

        public RelaySession(AdfRelay owner, long id, Socket client)
        {
            _owner = owner;
            Id = id;
            _client = client;
        }

        public long Id { get; }

        public bool MatchesChannel(string path)
        {
            try
            {
                return !_closing && _client.RemoteEndPoint is UnixDomainSocketEndPoint peer &&
                    string.Equals(peer.ToString(), path, StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        public bool MatchesLoopback(int localPort)
        {
            try
            {
                return !_closing && _client.RemoteEndPoint is IPEndPoint peer &&
                    peer.Port == localPort && IPAddress.IsLoopback(peer.Address);
            }
            catch { return false; }
        }

        public bool TryObserve(BattleConnectionTrace trace)
        {
            lock (_observationGate)
            {
                if (_closing) return false;
                _battleTrace = trace;
                return true;
            }
        }

        // 只记录方向、命令号、固定阶段和数字错误码；观测异常不能影响转发。
        private void ObserveReceive(bool fromClient)
        {
#if TIANJI_LEGACY_RELAY_TESTS
            try { _battleTrace?.RelayReceive(fromClient); } catch { }
#endif
        }

        private static void ObserveFrame(BattleConnectionTrace? trace, bool fromClient, uint command, string phase)
        {
#if TIANJI_LEGACY_RELAY_TESTS
            try { trace?.RelayFrame(fromClient, command, phase); } catch { }
#endif
        }

        private void ObserveEnd(bool fromClient, string reason, Exception? failure = null)
        {
            if (!fromClient && reason != "desync") DownStage("ended");
            // 帧解析降级后仍按字节流转发。只有泵结束才停止接受新局绑定。
            if (reason != "desync")
            {
                lock (_observationGate) _closing = true;
            }
            try
            {
#if TIANJI_LEGACY_RELAY_TESTS
                var socketError = failure as SocketException ?? failure?.InnerException as SocketException;
                _battleTrace?.RelayEnd(fromClient, reason, socketError?.ErrorCode);
#endif
            }
            catch { }
        }

        public async Task<RelaySessionInfo> RunAsync(CancellationToken ct)
        {
            try
            {
                var target = await ResolveTargetAsync(ct).ConfigureAwait(false);
                _target = target;
                if (_owner._opt.AllowTarget is { } allow && !allow(target))
                    return Info("target rejected: " + target);

                var upstream = new Socket(target.AddressFamily, SocketType.Stream, ProtocolType.Tcp)
                {
                    NoDelay = true,
                };
                _upstream = upstream;
                await ConnectAsync(upstream, target, _owner._opt.ConnectTimeout, ct).ConfigureAwait(false);

                _clientSink = new SocketSink(_client);
                _upSink = new SocketSink(upstream);
                using var pumps = CancellationTokenSource.CreateLinkedTokenSource(ct);
                var sessionToken = pumps.Token;
                if (_owner._opt.HoldInboundMs is not null)
                {
                    // 定时器线程写客户端 socket；SocketSink 自带串行门，不会和泵线程交叉写坏连接。
                    _hold = new InboundHoldQueue(
                        bytes => _clientSink!.WriteAsync(bytes, sessionToken).AsTask().GetAwaiter().GetResult(),
                        _owner._opt.HoldLog);
                }
#if TIANJI_LEGACY_RELAY_TESTS
                if (_owner._opt.MatchContinuationGeneration is { } generation)
                {
                    _matchTimeout = new InboundHoldQueue(
                        bytes => _clientSink!.WriteAsync(bytes, sessionToken).AsTask().GetAwaiter().GetResult());
                    _matchContinuation = new MatchContinuation(generation, _matchTimeout, _owner._opt.MatchNotice);
                }
#endif

                // 车道判定要看两边的第一段数据：游戏上行带 tgw 网关前缀（先原样转给真服），
                // 而 dir/场景服是「服务端先说话」——客户端发完前缀就等 0x070104 "ok"，
                // 只盯客户端会白白等 15 秒（1.0.121 第一次真机就栽在这：目录服 15s 后超时断开）。
                var hs = await HandshakeAsync(ct).ConfigureAwait(false);
                if (hs is null) return Info(null);                    // 客户端连上就关了

                _kind = hs.Kind;
                switch (_kind)
                {
                    case RelayStreamKind.Adf: Interlocked.Increment(ref _owner._adfSessions); break;
                    case RelayStreamKind.Tls: Interlocked.Increment(ref _owner._tlsSessions); break;
                    default: Interlocked.Increment(ref _owner._rawSessions); break;
                }

                var up = GuardAsync(true, () => _kind == RelayStreamKind.Adf
                    ? AdfPumpAsync(true, hs.ClientInitial, pumps.Token)
                    : RawPumpAsync(_client, _upSink, hs.ClientInitial, true, pumps.Token), pumps);
                var down = GuardAsync(false, () => _kind == RelayStreamKind.Adf
                    ? AdfPumpAsync(false, hs.ServerInitial, pumps.Token)
                    : RawPumpAsync(upstream, _clientSink, hs.ServerInitial, false, pumps.Token), pumps);

                // 一个方向正常结束（半关闭）时给另一个方向留收尾窗口，超时才掐断。
                await Task.WhenAny(up, down).ConfigureAwait(false);
                using (var drain = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    drain.CancelAfter(_owner._opt.DrainTimeout);
                    var both = Task.WhenAll(up, down);
                    var timeout = Task.Delay(Timeout.Infinite, drain.Token);
                    if (await Task.WhenAny(both, timeout).ConfigureAwait(false) != both && !both.IsCompleted)
                    {
                        try { pumps.Cancel(); } catch { }
                        // 一侧已经结束且收尾期已尽。先释放两端，避免剩余 I/O 等 finally 关闭
                        // socket，而 finally 又在等该 I/O。正常对局静默不会进入此分支。
                        Abort();
                    }
                    await both.ConfigureAwait(false);
                }

                return Info(_error);
            }
            catch (TimeoutException ex)
            {
                return Info(ex.Message);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return Info(null);
            }
            catch (Exception ex)
            {
                return Info(Describe(ex));
            }
            finally
            {
                Abort();
            }
        }

        public RelaySessionInfo Info(string? error) => new(
            Id,
            _kind,
            _target ?? new IPEndPoint(IPAddress.Loopback, 0),
            Interlocked.Read(ref _upFrames),
            Interlocked.Read(ref _downFrames),
            Interlocked.Read(ref _upBytes),
            Interlocked.Read(ref _downBytes),
            error);

        public void Abort()
        {
            lock (_observationGate) _closing = true;
#if TIANJI_LEGACY_RELAY_TESTS
            try { _matchTimeout?.Dispose(); } catch { }
#endif
            try { _hold?.Dispose(); } catch { }
            _hold = null;
            try { _upstream?.Dispose(); } catch { }
            try { _client.Dispose(); } catch { }
        }

        /// <summary>上行 tgw 网关前缀（实测："tgw_l7_forward\r\nHost: xxx:443\r\n\r\n"）。</summary>
        public const string GatewayPrefix = "tgw_l7_forward";

        /// <summary>
        /// 目标从哪来：配了 <see cref="AdfRelayOptions.ResolveTarget"/> 就查同进程登记表（SocketTap 的 connect 钩子），
        /// 否则读客户端发来的 6 字节 preamble。
        /// </summary>
        private async Task<IPEndPoint> ResolveTargetAsync(CancellationToken ct)
        {
            if (_owner._opt.ResolveUnixTarget is { } resolveUnix &&
                _client.RemoteEndPoint is UnixDomainSocketEndPoint unix)
            {
                var key = unix.ToString();
                var unixClock = Stopwatch.StartNew();
                while (true)
                {
                    var unixHit = resolveUnix(key);
                    if (unixHit is not null) return unixHit;
                    if (unixClock.Elapsed >= _owner._opt.ResolveTimeout) break;
                    await Task.Delay(2, ct).ConfigureAwait(false);
                }
                throw new IOException("relay: no target registered for " + key);
            }

            if (_owner._opt.ResolveTarget is not { } resolve)
                return await ReadPreambleAsync(ct).ConfigureAwait(false);

            var peer = _client.RemoteEndPoint as IPEndPoint;
            var clock = Stopwatch.StartNew();
            while (true)
            {
                var hit = peer is null ? null : resolve(peer);
                if (hit is not null) return hit;
                if (clock.Elapsed >= _owner._opt.ResolveTimeout) break;
                await Task.Delay(2, ct).ConfigureAwait(false);
            }
            throw new IOException("relay: no target registered for " + (peer?.ToString() ?? "?"));
        }

        /// <summary>一次车道判定的结果：两边各自的第一段字节（已经含在流里，泵要原样接着走）。</summary>
        private sealed record Handshake(RelayStreamKind Kind, byte[] ClientInitial, byte[] ServerInitial);

        /// <summary>读一段（调用前已确认有数据）；null = 对端已关。</summary>
        private static async Task<byte[]?> ReadChunkAsync(Socket socket, CancellationToken ct)
        {
            var buf = new byte[16 * 1024];
            var n = await socket.ReceiveAsync(buf, SocketFlags.None, ct).ConfigureAwait(false);
            return n == 0 ? null : buf[..n];
        }

        /// <summary>对端是否已经关了（可读且没有字节可读）。</summary>
        private static bool PeerClosed(Socket socket)
        {
            try { return socket.Available == 0 && socket.Poll(0, SelectMode.SelectRead); }
            catch { return true; }
        }

        /// <summary>
        /// 车道判定：两边谁先说话都行。
        ///
        /// 实测两种都要覆盖（1.0.121 第一次真机就踩了第二条）：
        ///   ① 场景服：客户端一连上先写 tgw 网关前缀，再写 0x070001 —— 前缀要原样转给真服；
        ///   ② 目录服/场景服：客户端发完前缀就等，**服务端先回 0x070104 "ok"**。
        ///      只盯客户端会白等满 FirstByteTimeout，服务端等不到请求就断开（日志：目录服 15s 后 EOF）。
        ///
        /// 判定依据：客户端剥完前缀后的第一个字节，或者服务端第一个字节（0x9527 = ADF、0x16 = TLS、其它 = Raw）。
        /// 两边都不说话（都超时）就按 Raw 原样转发，绝不因为判不出车道就断连接。
        /// </summary>
        private async Task<Handshake?> HandshakeAsync(CancellationToken ct)
        {
            var upstream = _upstream ?? throw new IOException("relay: upstream not connected");
            var cBuf = Array.Empty<byte>();
            var sBuf = Array.Empty<byte>();
            var clock = Stopwatch.StartNew();

            // 注意：不能用「两边各起一个 ReceiveAsync 再 WhenAny」——被判车道的那一边先到之后，
            // 另一边那个没收尾的读会把真服的第一个包吞掉（泵再读就少一段）。这里用 Available 轮询，
            // 只读「确实已经有数据」的那一边，谁先到都不会丢字节。
            while (true)
            {
                if (cBuf.Length == 0 && _client.Available > 0)
                {
                    var chunk = await ReadChunkAsync(_client, ct).ConfigureAwait(false);
                    if (chunk is null) return new(RelayStreamKind.Raw, cBuf, sBuf);
                    cBuf = chunk;
                }

                // 客户端先说话：先剥 tgw 网关前缀（它只出现在这个方向），剩下的才判车道
                if (cBuf.Length > 0)
                {
                    cBuf = await StripGatewayPrefaceAsync(cBuf, ct).ConfigureAwait(false);
                    if (cBuf.Length > 0) return new(Classify(cBuf), cBuf, sBuf);
                    // 只剩前缀：客户端可能在等服务端先说话，接着两边一起等
                }

                if (sBuf.Length == 0 && upstream.Available > 0)
                {
                    var chunk = await ReadChunkAsync(upstream, ct).ConfigureAwait(false);
                    if (chunk is null) return new(RelayStreamKind.Raw, cBuf, sBuf);
                    sBuf = chunk;
                }

                // 服务端先说话（0x070104 "ok"）：直接用它的首字节判车道
                if (sBuf.Length > 0) return new(Classify(sBuf), cBuf, sBuf);

                if (PeerClosed(_client) || PeerClosed(upstream)) return new(RelayStreamKind.Raw, cBuf, sBuf);
                if (clock.Elapsed >= _owner._opt.FirstByteTimeout) return new(RelayStreamKind.Raw, cBuf, sBuf);
                await Task.Delay(2, ct).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// 把上行的 tgw 网关前缀原样写给真服（逐字节不变，服务端靠 Host 分派），返回它后面剩下的字节。
        /// 不是 tgw 前缀就一个字节都不动。
        /// </summary>
        private async Task<byte[]> StripGatewayPrefaceAsync(byte[] initial, CancellationToken ct)
        {
            if (initial.Length == 0 || initial[0] != (byte)'t') return initial;

            var expect = Encoding.ASCII.GetBytes(GatewayPrefix);
            var buf = new List<byte>(initial.Length + 128);
            buf.AddRange(initial);
            while (true)
            {
                if (!PrefixMatches(buf, expect)) return buf.ToArray();   // 不是 tgw：原样当游戏流
                int end = IndexOfHeaderEnd(buf);
                if (end >= 0)
                {
                    var preface = buf.GetRange(0, end + 4).ToArray();
                    var rest = buf.GetRange(end + 4, buf.Count - end - 4).ToArray();
                    await WriteCountedAsync(true, _upSink!, preface, ct).ConfigureAwait(false);
                    Interlocked.Increment(ref _owner._prefaces);
                    return rest;
                }
                if (buf.Count > 1024)      // 异常长：整段转给真服，之后按 Raw 走，别把流卡住
                {
                    var all = buf.ToArray();
                    await WriteCountedAsync(true, _upSink!, all, ct).ConfigureAwait(false);
                    Interlocked.Increment(ref _owner._prefaces);
                    return Array.Empty<byte>();
                }
                byte[]? more;
                try
                {
                    var tmp = new byte[16 * 1024];
                    var n = await ReadAsync(_client, tmp, _owner._opt.FirstByteTimeout, ct, "preface")
                        .ConfigureAwait(false);
                    more = n == 0 ? null : tmp[..n];
                }
                catch (TimeoutException) { more = null; }
                if (more is null || more.Length == 0) return buf.ToArray();
                buf.AddRange(more);
            }
        }

        /// <summary>
        /// 队列开头如果是 tgw 网关前缀，就把它原样写给真服并出队。返回 true = 前缀的事处理完了
        /// （写掉了 / 不是前缀 / 太长放弃），false = 还得多读一点才能判断。
        /// </summary>
        private async Task<bool> TryFlushGatewayPrefaceAsync(ByteQueue queue, SocketSink dst, CancellationToken ct)
        {
            int used = MeasureGatewayPreface(queue);      // 同步里算长度（span 不能出现在 async 方法里）
            if (used < 0) return true;                     // 不是前缀：按游戏流继续
            if (used == 0) return false;                   // 还得多读一点
            var preface = queue.BorrowAndConsume(used);
            await WriteCountedAsync(true, dst, preface, ct).ConfigureAwait(false);
            Interlocked.Increment(ref _owner._prefaces);
            return true;
        }

        /// <summary>队列开头是完整 tgw 前缀 → 返回长度；不够判断 → 0；不是前缀 → -1。</summary>
        private static int MeasureGatewayPreface(ByteQueue queue)
        {
            var span = queue.Span;
            if (span.Length == 0) return 0;
            if (span[0] != (byte)'t') return -1;
            var expect = Encoding.ASCII.GetBytes(GatewayPrefix);
            int n = Math.Min(span.Length, expect.Length);
            for (int i = 0; i < n; i++) if (span[i] != expect[i]) return -1;

            for (int i = 0; i + 3 < span.Length; i++)
            {
                if (span[i] == (byte)'\r' && span[i + 1] == (byte)'\n' && span[i + 2] == (byte)'\r' && span[i + 3] == (byte)'\n')
                    return i + 4;
            }
            return span.Length > 1024 ? -1 : 0;   // 太长：别卡住，按游戏流继续
        }

        private static bool PrefixMatches(List<byte> buf, byte[] expect)
        {
            int n = Math.Min(buf.Count, expect.Length);
            for (int i = 0; i < n; i++) if (buf[i] != expect[i]) return false;
            return true;
        }

        private static int IndexOfHeaderEnd(List<byte> buf)
        {
            for (int i = 0; i + 3 < buf.Count; i++)
                if (buf[i] == (byte)'\r' && buf[i + 1] == (byte)'\n' && buf[i + 2] == (byte)'\r' && buf[i + 3] == (byte)'\n')
                    return i;
            return -1;
        }

        private async Task<IPEndPoint> ReadPreambleAsync(CancellationToken ct)
        {
            var buf = new byte[PreambleLength];
            var got = 0;
            var clock = Stopwatch.StartNew();
            while (got < PreambleLength)
            {
                var remain = _owner._opt.PreambleTimeout - clock.Elapsed;
                if (remain <= TimeSpan.Zero) throw new TimeoutException("preamble timeout");
                var n = await ReadAsync(_client, buf.AsMemory(got), remain, ct, "preamble").ConfigureAwait(false);
                if (n == 0) throw new IOException("client closed before preamble");
                got += n;
            }

            if (!TryParsePreamble(buf, out var target)) throw new IOException("bad preamble");
            return target;
        }

        private async Task GuardAsync(bool fromClient, Func<Task> pump, CancellationTokenSource pumps)
        {
            try
            {
                await pump().ConfigureAwait(false);
                ObserveEnd(fromClient, pumps.IsCancellationRequested ? "cancelled" : "eof");
            }
            catch (Exception ex)
            {
                ObserveEnd(fromClient, pumps.IsCancellationRequested || ex is OperationCanceledException
                    ? "cancelled" : "error", ex);
                if (!pumps.IsCancellationRequested && !IsNormalEnd(ex))
                    _error ??= Describe(ex);
                try { pumps.Cancel(); } catch { }
            }
        }

        // ── ADF 车泵：切帧 → 规则 → 转发/造帧 ───────────────────────────────

        private async Task AdfPumpAsync(bool fromClient, byte[] initial, CancellationToken ct)
        {
            var src = fromClient ? _client : _upstream!;
            var dst = fromClient ? _upSink! : _clientSink!;

            const int readSize = 16 * 1024;
            var queue = new ByteQueue(Math.Max(initial.Length, readSize));
            if (initial.Length > 0) ObserveReceive(fromClient);
            queue.Append(initial);
            var raw = false;
            // 客户端方向的 tgw 网关前缀：车道判定时若被判成「服务端先说话」，前缀会稍后才到，
            // 这里补一次「开头是前缀就原样送给真服」的兜底（否则 ADF 切帧会从前缀开始，直接退化成 Raw）。
            var prefaceDone = !fromClient;

            while (true)
            {
                if (!raw)
                {
                    if (!prefaceDone)
                        prefaceDone = await TryFlushGatewayPrefaceAsync(queue, dst, ct).ConfigureAwait(false);

                    // 前缀还没收全（TCP 可能把它拆成两段，第二段才带 "\r\n\r\n"）：
                    // 这一轮只允许继续读字节，**绝不能拿半截前缀去切 ADF 帧**。
                    // 否则：前缀 ≥20 字节（ADF 头长）但不是 0x9527 → magic 不匹配 → 判 desync → 整条会话
                    // 退化成 Raw，Policy 从此看不到任何客户端帧（1.0.129 那次偶发失败的真正原因）。
                    if (prefaceDone)
                    {
                        while (true)
                        {
                            int used = Adf.TryRead(queue.Span, out var frame);
                            if (used == 0) break;
                            if (used < 0)
                            {
                                // 不是 ADF 了：剩下的一股脑原样转发，之后不再切帧。
                                raw = true;
                                Interlocked.Increment(ref _owner._desyncs);
                                break;
                            }

                            // 当前方向只有一个读循环，转发完成之前绝不再次申请写缓冲。
                            var original = queue.BorrowAndConsume(used);
                            if (!fromClient) DownStage("dispatch", queue.Count);
                            await DispatchAsync(fromClient, frame, original, dst, ct).ConfigureAwait(false);
                            if (!fromClient) DownStage("parse", queue.Count);
                        }

                        if (raw || queue.Count > _owner._opt.MaxBuffered)
                        {
                            ObserveEnd(fromClient, "desync");
                            if (!raw) Interlocked.Increment(ref _owner._desyncs);
                            raw = true;
                            var rest = queue.BorrowAndConsume(queue.Count);
                            if (!fromClient) DownStage("raw_flush", 0);
                            if (rest.Length > 0)
                                await WriteCountedAsync(fromClient, dst, rest, ct).ConfigureAwait(false);
                        }
                    }
                }

                var readBuf = queue.WriteBuffer(readSize);
                if (!fromClient) DownStage("receive_start", queue.Count);
                var read = src.ReceiveAsync(readBuf, SocketFlags.None, ct);
                if (!fromClient) DownStage(raw ? "raw_receive_wait" : "receive_wait");
                var n = await read.ConfigureAwait(false);
                if (!fromClient) DownStage(n == 0 ? "eof_flush" : raw ? "raw_write" : "parse", queue.Count, n);
                if (n == 0)
                {
                    if (!raw && queue.Count > 0)
                    {
                        // 半帧 + EOF：不丢字节，剩下的原样交给对面。
                        var rest = queue.BorrowAndConsume(queue.Count);
                        await WriteCountedAsync(fromClient, dst, rest, ct).ConfigureAwait(false);
                    }
                    dst.ShutdownSend();
                    return;
                }

                ObserveReceive(fromClient);
                if (raw)
                    await WriteCountedAsync(fromClient, dst, readBuf[..n], ct).ConfigureAwait(false);
                else
                    queue.Advance(n);
            }
        }

        private async Task DispatchAsync(bool fromClient, Adf.Frame frame, ReadOnlyMemory<byte> original,
            SocketSink dst, CancellationToken ct)
        {
#if TIANJI_LEGACY_RELAY_TESTS
            if (_matchContinuation is null || !MatchContinuation.Handles(frame.Head.CmdId))
            {
                await DispatchCoreAsync(fromClient, frame, original, dst, ct).ConfigureAwait(false);
                return;
            }
            // 上下行各自有泵。匹配取消与续排请求按同一顺序写进服务器连接。
            if (!fromClient) DownStage("match_lock");
            await _matchFrames.WaitAsync(ct).ConfigureAwait(false);
            try { await DispatchCoreAsync(fromClient, frame, original, dst, ct).ConfigureAwait(false); }
            finally { _matchFrames.Release(); }
#else
            await DispatchCoreAsync(fromClient, frame, original, dst, ct).ConfigureAwait(false);
#endif
        }

        private async Task DispatchCoreAsync(bool fromClient, Adf.Frame frame, ReadOnlyMemory<byte> original,
            SocketSink dst, CancellationToken ct)
        {
            // 一帧只归属一个观察者，跨 await 切到下一局时不把前一局的写入算给新局。
            var trace = _battleTrace;
            ObserveFrame(trace, fromClient, frame.Head.CmdId, "seen");
            if (fromClient)
            {
                Interlocked.Increment(ref _upFrames);
                Interlocked.Increment(ref _owner._upFrames);
            }
            else
            {
                Interlocked.Increment(ref _downFrames);
                Interlocked.Increment(ref _owner._downFrames);
            }

            // 防卡换刷：只处理 S→C。命中就扣住原帧（不转发、也不走策略），由定时器补发。
            if (!fromClient && _hold is not null && _owner._opt.HoldInboundMs is { } holdMsOf)
            {
                DownStage("hold_policy");
                int holdMs = 0;
                try { holdMs = holdMsOf(frame); }
                catch (Exception ex) { _owner._opt.HoldLog?.Invoke("hold policy failed: " + ex.Message); }
                if (holdMs > 0)
                {
                    if (_hold.Hold(original.ToArray(), holdMs))
                    {
                        ObserveFrame(trace, fromClient, frame.Head.CmdId, "held");
                        _owner._opt.HoldLog?.Invoke(
                            $"hold {holdMs}ms cmd=0x{frame.Head.CmdId:X6} len={original.Length}");
                        Interlocked.Increment(ref _owner._downDropped);   // 本帧不当场直传，算一次「压住」
                        return;
                    }
                }
                else _hold.FlushEarly();   // 有帧扣着但这一帧不扣：先补上，保持顺序
            }

            if (!fromClient) DownStage("policy");
            RelayDecision decision;
            try
            {
#if TIANJI_LEGACY_RELAY_TESTS
                decision = _matchContinuation?.Decide(fromClient, frame) ?? _owner._opt.Policy.Decide(fromClient, frame);
#else
                decision = _owner._opt.Policy.Decide(fromClient, frame);
#endif
            }
            catch
            {
                Interlocked.Increment(ref _owner._ruleErrors);
                decision = RelayDecision.Pass;
            }

            var replaces = decision.ToClient is { Count: > 0 } || decision.ToServer is { Count: > 0 };
            if (decision.Forward)
            {
                if (!fromClient) DownStage("client_write");
                await WriteCountedAsync(fromClient, dst, original, ct).ConfigureAwait(false);
            }
            else if (!replaces && fromClient) Interlocked.Increment(ref _owner._upDropped);
            else if (!replaces) Interlocked.Increment(ref _owner._downDropped);

            ObserveFrame(trace, fromClient, frame.Head.CmdId,
                decision.Forward ? "forwarded" : replaces ? "replaced" : "dropped");
            if (!fromClient && decision.ToClient is { Count: > 0 }) DownStage("emit_client");
            await EmitAsync(decision.ToClient, _clientSink!, ct).ConfigureAwait(false);
            if (!fromClient && decision.ToServer is { Count: > 0 }) DownStage("emit_upstream");
            await EmitAsync(decision.ToServer, _upSink!, ct).ConfigureAwait(false);
        }

        private async Task EmitAsync(IReadOnlyList<Adf.Frame>? frames, SocketSink sink, CancellationToken ct)
        {
            if (frames is not { Count: > 0 }) return;
            foreach (var frame in frames)
            {
                await sink.WriteAsync(frame.ToBytes(), ct).ConfigureAwait(false);
                Interlocked.Increment(ref _owner._emitted);
            }
        }

        // ── Raw/TLS 车泵：逐字节原样转发 ────────────────────────────────────

        private async Task RawPumpAsync(Socket src, SocketSink dst, byte[] initial, bool fromClient, CancellationToken ct)
        {
            if (initial.Length > 0)
            {
                if (!fromClient) DownStage("raw_write");
                ObserveReceive(fromClient);
                await WriteCountedAsync(fromClient, dst, initial, ct).ConfigureAwait(false);
            }

            var buf = new byte[16 * 1024];
            while (true)
            {
                if (!fromClient) DownStage("receive_start", 0);
                var read = src.ReceiveAsync(buf, SocketFlags.None, ct);
                if (!fromClient) DownStage("raw_receive_wait");
                var n = await read.ConfigureAwait(false);
                if (!fromClient) DownStage(n == 0 ? "eof_flush" : "raw_write", 0, n);
                if (n == 0) break;
                ObserveReceive(fromClient);
                await WriteCountedAsync(fromClient, dst, buf.AsMemory(0, n), ct).ConfigureAwait(false);
            }

            dst.ShutdownSend();
        }

        private async ValueTask WriteCountedAsync(bool fromClient, SocketSink sink,
            ReadOnlyMemory<byte> data, CancellationToken ct)
        {
            await sink.WriteAsync(data, ct).ConfigureAwait(false);
            if (fromClient)
            {
                Interlocked.Add(ref _upBytes, data.Length);
                Interlocked.Add(ref _owner._upBytes, data.Length);
            }
            else
            {
                Interlocked.Add(ref _downBytes, data.Length);
                Interlocked.Add(ref _owner._downBytes, data.Length);
            }
        }

        // ── 工具 ────────────────────────────────────────────────────────────

        private static RelayStreamKind Classify(ReadOnlySpan<byte> first)
        {
            if (first.Length == 0) return RelayStreamKind.Raw;
            if (first[0] == 0x16) return RelayStreamKind.Tls;
            if (first[0] == 0x95 && (first.Length == 1 || first[1] == 0x27)) return RelayStreamKind.Adf;
            return RelayStreamKind.Raw;
        }

        private static async ValueTask<int> ReadAsync(Socket socket, Memory<byte> buffer, TimeSpan timeout,
            CancellationToken ct, string stage)
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            if (timeout > TimeSpan.Zero) cts.CancelAfter(timeout);
            try
            {
                return await socket.ReceiveAsync(buffer, SocketFlags.None, cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new TimeoutException($"relay {stage} timeout after {timeout.TotalMilliseconds:0} ms");
            }
        }

        private static async Task ConnectAsync(Socket socket, IPEndPoint target, TimeSpan timeout, CancellationToken ct)
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            if (timeout > TimeSpan.Zero) cts.CancelAfter(timeout);
            try
            {
                await socket.ConnectAsync(target, cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new TimeoutException($"relay connect timeout after {timeout.TotalMilliseconds:0} ms");
            }
        }

        private static bool IsNormalEnd(Exception ex) => ex switch
        {
            OperationCanceledException => true,
            ObjectDisposedException => true,
            SocketException se => se.SocketErrorCode is SocketError.ConnectionReset or SocketError.ConnectionAborted
                or SocketError.Shutdown or SocketError.NotConnected or SocketError.OperationAborted
                or SocketError.Disconnecting or SocketError.NetworkReset,
            IOException => true,
            _ => false,
        };

        private static string Describe(Exception ex) => ex switch
        {
            SocketException se => $"socket {se.SocketErrorCode}",
            IOException io => "io: " + io.Message,
            _ => ex.GetType().Name + ": " + ex.Message,
        };
    }

    // ── 写端（同一条 socket 可能被两个方向同时写，序列化到帧粒度）───────────

    private sealed class SocketSink
    {
        private readonly Socket _socket;
        private readonly SemaphoreSlim _gate = new(1, 1);
        private long _sentBytes, _sendingSince;
        private int _waitingWriters;

        internal void SampleWrites(Dictionary<string, object?> data)
        {
            long since = Interlocked.Read(ref _sendingSince);
            data["sendPendingMs"] = since == 0 ? null : Environment.TickCount64 - since;
            data["waitingWriters"] = Volatile.Read(ref _waitingWriters);
            data["pumpBytesOut"] = Interlocked.Read(ref _sentBytes);
        }

        public SocketSink(Socket socket) => _socket = socket;

        public async ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken ct)
        {
            Interlocked.Increment(ref _waitingWriters);
            try { await _gate.WaitAsync(ct).ConfigureAwait(false); }
            finally { Interlocked.Decrement(ref _waitingWriters); }
            try
            {
                Interlocked.Exchange(ref _sendingSince, Environment.TickCount64);
                while (!data.IsEmpty)
                {
                    var n = await _socket.SendAsync(data, SocketFlags.None, ct).ConfigureAwait(false);
                    if (n <= 0) throw new IOException("socket send returned 0");
                    Interlocked.Add(ref _sentBytes, n);
                    data = data[n..];
                }
            }
            finally
            {
                Interlocked.Exchange(ref _sendingSince, 0);
                _gate.Release();
            }
        }

        public void ShutdownSend()
        {
            // 不无限等：对面卡死时宁可关不干净，也别把整个 relay 挂住。
            if (!_gate.Wait(TimeSpan.FromSeconds(1))) return;
            try { _socket.Shutdown(SocketShutdown.Send); } catch { } finally { _gate.Release(); }
        }
    }

    // ByteQueue 已移到 Core/Net/ByteQueue.cs（2026-11-03 修扩容判断漏算 _start 的崩溃）。
}
