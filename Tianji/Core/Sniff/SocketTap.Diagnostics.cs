using System.Diagnostics;
using System.Windows.Forms;
using Tianji.Core.Combat;
using Tianji.Core.Diag;

namespace Tianji.Core.Sniff;

public sealed partial class SocketTap
{
    // M1 只读探针。仅在显式开启诊断时采样，日志不含包体、账号或地址。
    private static readonly bool ReceiveModelTrace =
        Environment.GetEnvironmentVariable("TIANJI_RECV_MODEL_TRACE") == "1";
    private long _receiveModelSamples;

    private const int FionRead = 0x4004667F;
    [System.Runtime.InteropServices.DllImport("ws2_32.dll", ExactSpelling = true)]
    private static extern int ioctlsocket(IntPtr socket, int command, out uint value);

    // M5 observes only our WinForms pump. A shape match is not a confirmed registration.
    // Never consume a message, inspect pointed-to data, or persist any message parameters.
    internal static void ObserveUiReadTiming(Form owner)
    {
        if (!ReceiveWakeTrace || !ReceiveModelTrace) return;
        try
        {
            var observer = new ReadMessageObserver();
            owner.Disposed += (_, _) => Application.RemoveMessageFilter(observer);
            Application.AddMessageFilter(observer);
            ClientDiagnostics.Record("receive_ui_observer", ClientDiagnostics.Fields(
                ("thread", Environment.CurrentManagedThreadId)));
        }
        catch { /* Diagnostics must not prevent startup. */ }
    }

    private sealed class ReadMessageObserver : IMessageFilter
    {
        public bool PreFilterMessage(ref Message m)
        {
            // Candidate only: application message, FD_READ and no reported error.
            if (m.Msg < 0x400 || m.HWnd == IntPtr.Zero || m.LParam != (IntPtr)1) return false;
            try
            {
                var tap = _current;
                if (tap is null || tap.ReplayActive) return false;
                var link = Volatile.Read(ref tap._link);
                if (link is not null && link.Socket == m.WParam)
                    link.ReadTiming?.Candidate(Environment.TickCount64, Environment.CurrentManagedThreadId);
            }
            catch { /* Optional UI diagnostics must always pass through. */ }
            return false;
        }
    }

    private readonly record struct ReadStart(BattleLink? Link, ReceiveReadTiming.Sample? Before, long Tick);

    private ReadStart BeginReadTiming(IntPtr socket)
    {
        try
        {
            var link = Volatile.Read(ref _link);
            if (ReplayActive || link?.Socket != socket) link = null;
            var before = link?.ReadTiming?.Begin(Environment.TickCount64, Environment.CurrentManagedThreadId);
            return new(link, before, Stopwatch.GetTimestamp());
        }
        catch { return default; }
    }

    // M2: a 10035 return does not prove Flash polls recv while the server is silent.
    // This opt-in probe observes the next three seconds without changing the socket or frame.
    private static readonly bool ReceiveIdleTrace =
        Environment.GetEnvironmentVariable("TIANJI_RECV_IDLE_TRACE") == "1";
    private sealed class ReceiveIdleProbe(long startedAt)
    {
        internal readonly int Reader = Environment.CurrentManagedThreadId;
        internal readonly ReceiveWaitWindow? Waits = ReceiveWakeTrace
            ? new ReceiveWaitWindow(Environment.CurrentManagedThreadId, startedAt) : null;
        internal long Calls;
        internal long WouldBlock;
        internal long PositiveReads;
        internal long PositiveBytes;
        internal long LastCallAt;
    }

    private void ObserveReceiveIdle(IntPtr socket, int rawResult, int? readError)
    {
        if (!ReceiveIdleTrace || !ClientDiagnostics.Enabled || ReplayActive || socket == IntPtr.Zero) return;
        var link = Volatile.Read(ref _link);
        if (link is null || link.Socket != socket || link.Route != "direct") return;

        var probe = Volatile.Read(ref link.Idle);
        if (probe is not null)
        {
            Interlocked.Increment(ref probe.Calls);
            Interlocked.Exchange(ref probe.LastCallAt, Environment.TickCount64);
            if (rawResult > 0)
            {
                Interlocked.Increment(ref probe.PositiveReads);
                Interlocked.Add(ref probe.PositiveBytes, rawResult);
            }
            else if (rawResult < 0 && readError == 10035)
                Interlocked.Increment(ref probe.WouldBlock);
            return;
        }

        if (rawResult >= 0 || readError != 10035 || Volatile.Read(ref link.IdleCount) >= 5) return;
        var startedAt = Environment.TickCount64;
        var started = new ReceiveIdleProbe(startedAt);
        if (Interlocked.CompareExchange(ref link.Idle, started, null) is not null) return;
        int ordinal = Interlocked.Increment(ref link.IdleCount);
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(3100).ConfigureAwait(false);
                Interlocked.CompareExchange(ref link.Idle, null, started);
                long windowMs = Environment.TickCount64 - startedAt;
                bool sameLink = ReferenceEquals(Volatile.Read(ref _link), link);
                // No callback into Flash and no WinSock call: this timer is diagnostic only.
                ClientDiagnostics.Record("receive_idle_probe", ClientDiagnostics.Fields(
                    ("match", link.Trace.Match), ("ordinal", ordinal), ("windowMs", windowMs),
                    ("readerThread", started.Reader), ("waitReturns", started.Waits?.Snapshot()),
                    ("callsAfterWouldBlock", Interlocked.Read(ref started.Calls)),
                    ("wouldBlockAfter", Interlocked.Read(ref started.WouldBlock)),
                    ("positiveReadsAfter", Interlocked.Read(ref started.PositiveReads)),
                    ("positiveBytesAfter", Interlocked.Read(ref started.PositiveBytes)),
                    ("lastCallOffsetMs", Interlocked.Read(ref started.LastCallAt) is long last && last > 0
                        ? last - startedAt : (long?)null),
                    ("sameTrackedConnection", sameLink)));
            }
            catch { /* Diagnostic work must not affect recv. */ }
            finally { Interlocked.CompareExchange(ref link.Idle, null, started); }
        });
    }

    private void ObserveReceiveModel(ReadStart start, long returned, string api, int result, int rawBytes, int deliveredBytes,
        IntPtr buffer, int bufferCount, int capacity, bool overlapped, bool completion, int? error)
    {
        if (!ReceiveModelTrace || !ClientDiagnostics.Enabled || ReplayActive || start.Tick == 0) return;
        try
        {
            long processed = Stopwatch.GetTimestamp();
            start.Link?.ReadTiming?.End(Environment.TickCount64);
            long sample = Interlocked.Increment(ref _receiveModelSamples);
            if (start.Before?.KeepGap != true && sample > 64 && (sample > 2048 || sample % 128 != 0)) return;
            string payload = "none";
            if (result == 0 || api == "recv" && result > 0)
            {
                if (!overlapped && buffer != IntPtr.Zero && rawBytes >= 2)
                {
                    byte first = System.Runtime.InteropServices.Marshal.ReadByte(buffer);
                    byte second = System.Runtime.InteropServices.Marshal.ReadByte(buffer, 1);
                    payload = first == 0x95 && second == 0x27 ? "adf" :
                        (first is 0x14 or 0x15 or 0x16 or 0x17) && second == 0x03 ? "tls_record" : "other";
                }
                else if (overlapped) payload = "pending_or_async";
            }
            ClientDiagnostics.Record("receive_model", ClientDiagnostics.Fields(
                ("sample", sample), ("api", api), ("thread", Environment.CurrentManagedThreadId),
                ("battleSocket", start.Link is not null), ("match", start.Link?.Trace.Match),
                ("sameLinkAtEnd", start.Link is not null && ReferenceEquals(start.Link, Volatile.Read(ref _link))),
                ("result", result), ("error", error), ("rawBytes", rawBytes),
                ("waitMs", Stopwatch.GetElapsedTime(start.Tick, returned).TotalMilliseconds),
                ("localMs", Stopwatch.GetElapsedTime(returned, processed).TotalMilliseconds),
                ("beforeRead", start.Before),
                ("deliveredBytes", deliveredBytes), ("bufferCount", bufferCount),
                ("capacity", capacity), ("overlapped", overlapped), ("completion", completion),
                ("overlappedSkipped", Interlocked.Read(ref OverlappedSkipped)), ("payload", payload)));
        }
        catch { /* A diagnostic failure must never affect Flash's receive call. */ }
    }

    // The binding stays in memory. Never pass it to the JSON serializer.
    private sealed record BattleLink(IntPtr Socket, int Port, string Route, BattleConnectionTrace Trace)
    {
        // A late timer from a previous match cannot touch a new match on a reused socket.
        internal ReceiveIdleProbe? Idle;
        internal int IdleCount;
        internal readonly long[] WaitSamples = NewWaitSamples();
        internal readonly ReceiveReadTiming? ReadTiming = ReceiveWakeTrace && ReceiveModelTrace ? new() : null;
    }
    private BattleLink? _link;

    internal bool IsCurrentRoom(IntPtr socket) => socket != IntPtr.Zero && socket == _injectSocket
        && _observedRoom is { Closed: false } room && room.Socket == socket;

    internal void BeginConnectionTrace(IntPtr socket, int match, bool swapEnabled, bool zeroEnabled)
    {
        if (socket == IntPtr.Zero || match == 0 || ReplayActive || !ClientDiagnostics.Enabled ||
            Volatile.Read(ref _link)?.Trace.Match == match) return;
        int saved = WSAGetLastError();
        try
        {
            Interlocked.Exchange(ref _receiveModelSamples, 0);
            Interlocked.Exchange(ref _wakeTraceSamples, 0);
            CaptureConnection("replaced", close: true);
            var trace = new BattleConnectionTrace(match, Environment.TickCount64);
            int port = LocalPort(socket);
            var peer = new byte[28];
            int length = peer.Length;
            bool channel = IsChannelSocket(socket);
            string route = channel ? "inprocess" : getpeername(socket, peer, ref length) == 0 && (uint)length <= peer.Length
                ? BattleRouteDiagnostics.ClassifyPeer(peer.AsSpan(0, length)) : "unknown";
            Volatile.Write(ref _link, new BattleLink(socket, port, route, trace));
            if (channel)
            {
                try
                {
                    string? path;
                    lock (ChannelClientLock)
                        path = ChannelClients.TryGetValue(socket, out var client) ? client.Path : null;
                    if (path is not null) Volatile.Read(ref _channelRelay)?.ObserveChannelBattle(path, trace);
                }
                catch { /* 关联失败仍保留游戏侧诊断。 */ }
            }
            ClientDiagnostics.Record("battle_route", ClientDiagnostics.Fields(
                ("match", match), ("route", route), ("protectionScope", channel ? "inprocess+after_battle" : "after_battle"),
                ("resistEnabled", swapEnabled), ("interceptRoundZero", zeroEnabled)));
        }
        catch { /* Never fail the frame callback for an unavailable diagnostic. */ }
        finally { WSASetLastError(saved); }
    }

    internal BattleConnectionTrace? LiveTrace => ReplayActive ? null : Volatile.Read(ref _link)?.Trace;

    internal void CaptureConnection(string reason, bool force = false, bool close = false)
    {
        var link = close ? Interlocked.Exchange(ref _link, null) : Volatile.Read(ref _link);
        if (link is null || (!close && ReplayActive)) return;
        try
        {
            var data = link.Trace.Snapshot(Environment.TickCount64, force, close);
            if (data is null) return;
            data["reason"] = reason;
            data["route"] = link.Route;
            data["sameBattleSocket"] = link.Socket == _battleSocket;
            data["sameSceneSocket"] = link.Socket == _injectSocket;
            // 同时核对本地端口，防止句柄复用后把新连接记到旧对局。
            int saved = WSAGetLastError();
            try
            {
                if (link.Route == "inprocess")
                {
                    // 本地通道无 TCP 统计，只采样与本局绑定的服务器方向。
                    try { data["upstream"] = Volatile.Read(ref _channelRelay)?.SampleUpstream(link.Trace); }
                    catch { data["upstream"] = null; }
                    data["upstreamObserved"] = data["upstream"] is not null;
                }
                int port = LocalPort(link.Socket);
                bool? same = link.Port == 0 || port == 0 ? null : link.Port == port;
                data["sameLocalPort"] = same;
                if (same == true && link.Route != "inprocess")
                {
                    // 只查 Winsock 已排队的未读字节，不取数据，也不激活 Flash。
                    if (link.Route == "direct" && ioctlsocket(link.Socket, FionRead, out uint unread) == 0)
                        data["socketUnreadBytes"] = unread;
                    uint version = 0;
                    var info = new byte[128];
                    int rc = WSAIoctl(link.Socket, 0xD8000027, ref version, sizeof(uint), info, (uint)info.Length,
                        out uint size, IntPtr.Zero, IntPtr.Zero);
                    if (rc == 0 && size >= sizeof(uint) && size <= info.Length)
                    {
                        data["tcpState"] = BitConverter.ToUInt32(info, 0);
                        // 直连时该 socket 就是游戏服方向。本机回环的字节统计不能充当上游统计。
                        if (link.Route == "direct")
                        {
                            var direct = new Dictionary<string, object?>();
                            BattleConnectionTrace.ReadTcpProgress(info.AsSpan(0, (int)size), direct);
                            data["upstream"] = direct;
                        }
                    }
                    else if (rc != 0) data["tcpQueryError"] = System.Runtime.InteropServices.Marshal.GetLastWin32Error();
                }
            }
            catch { /* Keep the observations even when TCP_INFO is unavailable. */ }
            finally { WSASetLastError(saved); }
            ClientDiagnostics.Record("battle_connection", data);
        }
        catch { }
    }

    private BattleConnectionTrace? TraceFor(IntPtr socket) =>
        !ReplayActive && Volatile.Read(ref _link) is { } link && link.Socket == socket ? link.Trace : null;

    // 'send' and 'WSASend' return different things. Record bytes actually accepted
    // by this call, not the requested size. Preserve the caller's Winsock error.
    private static void TraceWrite(BattleLink? link, IntPtr socket, BattleConnectionTrace.Part part,
        int rc, uint bytes, bool wsa)
    {
        if (link is null || part.Size == 0) return;
        int saved = WSAGetLastError();
        try
        {
            int written = rc < 0 ? 0 : wsa ? (int)bytes : rc;
            link.Trace.Written(part, written, rc < 0 ? saved : null, socket == link.Socket, wsa, Environment.TickCount64);
        }
        catch { }
        finally { WSASetLastError(saved); }
    }
}
