using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using Tianji.Core.Combat;
using Tianji.Core.Diag;
using Tianji.Core.Net;

namespace Tianji.Core.Sniff;

// 路线 B：进程内本地投递通道。
// Flash 的 WS2_32 socket() 被换成 AF_UNIX 连接，由本进程内的 AdfRelay 接住；
// 天机持有真正的服务器连接，并能在任意时刻（定时器/到期）把帧写回 Flash 的 socket。
// 不新增 TCP 监听，不改连 127.0.0.1；AF_UNIX 的 socket 文件只落在 tianji-* 临时路径。
public sealed partial class SocketTap
{
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate IntPtr ChannelSocketDelegate(int af, int type, int protocol);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate IntPtr ChannelWsaSocketDelegate(int af, int type, int protocol, IntPtr protocolInfo, uint group, uint flags);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int ChannelConnectDelegate(IntPtr s, IntPtr name, int namelen);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int ChannelWsaConnectDelegate(IntPtr s, IntPtr name, int namelen, IntPtr callerData, IntPtr calleeData);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int ChannelBindDelegate(IntPtr s, IntPtr name, int namelen);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int ChannelCloseSocketDelegate(IntPtr s);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int ChannelSetSockOptDelegate(IntPtr s, int level, int optname, IntPtr optval, int optlen);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int ChannelGetSockOptDelegate(IntPtr s, int level, int optname, IntPtr optval, ref int optlen);

    [DllImport("ws2_32.dll", EntryPoint = "socket")]
    private static extern IntPtr ChannelSocketRaw(int af, int type, int protocol);

    [DllImport("ws2_32.dll", EntryPoint = "bind")]
    private static extern int ChannelBindRaw(IntPtr s, byte[] name, int namelen);

    [DllImport("ws2_32.dll", EntryPoint = "connect")]
    private static extern int ChannelConnectRaw(IntPtr s, byte[] name, int namelen);

    [DllImport("ws2_32.dll", EntryPoint = "closesocket")]
    private static extern int ChannelCloseRaw(IntPtr s);

    private const int ChannelAfUnix = 1;
    private const int ChannelAfInet = 2;
    private const int ChannelAfInet6 = 23;
    private const int ChannelSockStream = 1;
    private const int ChannelWsaEwouldblock = 10035;
    private const int ChannelWsaEisconn = 10056;
    private const int ChannelWsaEafnosupport = 10047;

    private sealed class ChannelClient
    {
        internal required string Path { get; init; }
        internal required int LogicalPort { get; init; }
        internal bool Connected;
        internal IPEndPoint? Target;
    }

    private static bool _channelHooksTried;
    private static bool _channelSocketHooked;
    private static bool _channelWsaSocketHooked;
    private static bool _channelConnectHooked;
    private static bool _channelBindHooked;
    private static bool _channelCloseHooked;
    private static bool _channelSetOptHooked;
    private static bool _channelGetOptHooked;
    private static ChannelSocketDelegate? _channelSocketHook;
    private static ChannelWsaSocketDelegate? _channelWsaSocketHook;
    private static ChannelConnectDelegate? _channelConnectHook;
    private static ChannelBindDelegate? _channelBindHook;
    private static ChannelWsaConnectDelegate? _channelWsaConnectHook;
    private static ChannelCloseSocketDelegate? _channelCloseHook;
    private static ChannelSetSockOptDelegate? _channelSetOptHook;
    private static ChannelGetSockOptDelegate? _channelGetOptHook;
    private static IntPtr _origChannelSocket;
    private static IntPtr _origChannelWsaSocket;
    private static IntPtr _origChannelConnect;
    private static IntPtr _origChannelBind;
    private static IntPtr _origChannelWsaConnect;
    private static IntPtr _origChannelClose;
    private static IntPtr _origChannelSetOpt;
    private static IntPtr _origChannelGetOpt;

    private static readonly object ChannelRelayLock = new();
    private static AdfRelay? _channelRelay;
    private static InProcessProtection? _channelProtection;
    private static string? _channelRelayPath;
    private static readonly object ChannelClientLock = new();
    private static readonly Dictionary<IntPtr, ChannelClient> ChannelClients = new();
    private static readonly ConcurrentDictionary<string, IPEndPoint> ChannelTargets = new(StringComparer.OrdinalIgnoreCase);
    private static int _channelClientSequence;
    private static long _channelSockets, _channelConnects, _channelFallbacks, _channelErrors;
    // 连接收发和计时器只入队。慢盘、文件占用及轮换都由独立的后台写入器处理。
    private static readonly Lazy<BufferedTraceWriter> ChannelLog = new(() =>
    {
        var writer = new BufferedTraceWriter(Path.Combine(Path.GetTempPath(), "tianji-resist.log"),
            maxPending: 256, maxPendingChars: 128 * 1024, maxFileBytes: 256 * 1024);
        AppDomain.CurrentDomain.ProcessExit += (_, _) => writer.Dispose();
        return writer;
    });

    internal static bool ChannelRelayActive => Volatile.Read(ref _channelRelay) is not null;

    internal static string ChannelDiag => $"channel={(ChannelRelayActive ? 1 : 0)} sockets={Interlocked.Read(ref _channelSockets)} connects={Interlocked.Read(ref _channelConnects)} fallback={Interlocked.Read(ref _channelFallbacks)} errors={Interlocked.Read(ref _channelErrors)}";

    internal static bool IsChannelSocket(IntPtr socket)
    {
        if (socket == IntPtr.Zero) return false;
        lock (ChannelClientLock) return ChannelClients.ContainsKey(socket);
    }

    internal static int ChannelLocalPort(IntPtr socket)
    {
        if (socket == IntPtr.Zero) return 0;
        lock (ChannelClientLock)
            return ChannelClients.TryGetValue(socket, out var client) ? client.LogicalPort : 0;
    }

    internal static void ResistLog(string line)
    {
        try
        {
            ChannelLog.Value.Enqueue($"{DateTime.Now:HH:mm:ss.fff} {line}{Environment.NewLine}");
        }
        catch { }
    }

    private static (bool swap, bool zero) ChannelSwitches()
    {
        try
        {
            var cfg = Tianji.Program.Config;
            if (!cfg.ProtectionChannelRequested) return default;
            return (cfg.ResistSwapRefresh && Environment.GetEnvironmentVariable("TIANJI_RESIST") != "0",
                cfg.InterceptRoundZero);
        }
        catch { return default; }
    }

    /// <summary>安装 socket/connect/closesocket/setsockopt 钩子；只尝试一次。</summary>
    private static void TryHookInProcessChannel(IntPtr module, IntPtr wsa)
    {
        if (_channelHooksTried) return;
        _channelHooksTried = true;
        if (module == IntPtr.Zero || wsa == IntPtr.Zero) return;

        _channelSocketHook ??= OnChannelSocket;
        _channelWsaSocketHook ??= OnChannelWsaSocket;
        _channelConnectHook ??= OnChannelConnect;
        _channelBindHook ??= OnChannelBind;
        _channelWsaConnectHook ??= OnChannelWsaConnect;
        _channelCloseHook ??= OnChannelCloseSocket;
        _channelSetOptHook ??= OnChannelSetSockOpt;
        _channelGetOptHook ??= OnChannelGetSockOpt;

        try
        {
            var socketProc = GetProcAddress(wsa, "socket");
            if (socketProc != IntPtr.Zero)
                _channelSocketHooked = IatHook.HookByAddress(module, "WS2_32.dll", socketProc, _channelSocketHook, out _origChannelSocket);
            if (!_channelSocketHooked)
                _channelSocketHooked = IatHook.HookOrdinal(module, "WS2_32.dll", 23, _channelSocketHook, out _origChannelSocket);

            var wsaSocketProc = GetProcAddress(wsa, "WSASocketW");
            if (wsaSocketProc != IntPtr.Zero)
                _channelWsaSocketHooked = IatHook.HookByAddress(module, "WS2_32.dll", wsaSocketProc, _channelWsaSocketHook, out _origChannelWsaSocket);

            var connectProc = GetProcAddress(wsa, "connect");
            if (connectProc != IntPtr.Zero)
                _channelConnectHooked = IatHook.HookByAddress(module, "WS2_32.dll", connectProc, _channelConnectHook, out _origChannelConnect);
            if (!_channelConnectHooked)
                _channelConnectHooked = IatHook.HookOrdinal(module, "WS2_32.dll", 4, _channelConnectHook, out _origChannelConnect);

            var bindProc = GetProcAddress(wsa, "bind");
            if (bindProc != IntPtr.Zero)
                _channelBindHooked = IatHook.HookByAddress(module, "WS2_32.dll", bindProc, _channelBindHook, out _origChannelBind);
            if (!_channelBindHooked)
                _channelBindHooked = IatHook.HookOrdinal(module, "WS2_32.dll", 2, _channelBindHook, out _origChannelBind);

            var wsaConnectProc = GetProcAddress(wsa, "WSAConnect");
            if (wsaConnectProc != IntPtr.Zero)
                IatHook.HookByAddress(module, "WS2_32.dll", wsaConnectProc, _channelWsaConnectHook, out _origChannelWsaConnect);

            var closeProc = GetProcAddress(wsa, "closesocket");
            if (closeProc != IntPtr.Zero)
                _channelCloseHooked = IatHook.HookByAddress(module, "WS2_32.dll", closeProc, _channelCloseHook, out _origChannelClose);
            if (!_channelCloseHooked)
                _channelCloseHooked = IatHook.HookOrdinal(module, "WS2_32.dll", 3, _channelCloseHook, out _origChannelClose);

            var setOptProc = GetProcAddress(wsa, "setsockopt");
            if (setOptProc != IntPtr.Zero)
                _channelSetOptHooked = IatHook.HookByAddress(module, "WS2_32.dll", setOptProc, _channelSetOptHook, out _origChannelSetOpt);
            if (!_channelSetOptHooked)
                _channelSetOptHooked = IatHook.HookOrdinal(module, "WS2_32.dll", 21, _channelSetOptHook, out _origChannelSetOpt);

            var getOptProc = GetProcAddress(wsa, "getsockopt");
            if (getOptProc != IntPtr.Zero)
                _channelGetOptHooked = IatHook.HookByAddress(module, "WS2_32.dll", getOptProc, _channelGetOptHook, out _origChannelGetOpt);
            if (!_channelGetOptHooked)
                _channelGetOptHooked = IatHook.HookOrdinal(module, "WS2_32.dll", 7, _channelGetOptHook, out _origChannelGetOpt);

            var line = $"channel-hook socket={_channelSocketHooked} wsaSocket={_channelWsaSocketHooked} connect={_channelConnectHooked} bind={_channelBindHooked} close={_channelCloseHooked} setopt={_channelSetOptHooked} getopt={_channelGetOptHooked}";
            CombatDiag(line);
            ResistLog(line);
            try
            {
                ClientDiagnostics.Record("channel_hook", ClientDiagnostics.Fields(
                    ("socket", _channelSocketHooked), ("wsaSocket", _channelWsaSocketHooked),
                    ("connect", _channelConnectHooked), ("bind", _channelBindHooked),
                    ("close", _channelCloseHooked), ("setopt", _channelSetOptHooked), ("getopt", _channelGetOptHooked)));
            }
            catch { }
        }
        catch (Exception ex)
        {
            Interlocked.Increment(ref _channelErrors);
            ResistLog("channel hook failed: " + ex.Message);
            try { ClientDiagnostics.Record("channel_hook", ClientDiagnostics.Fields(("error", ex.GetType().Name))); } catch { }
        }
    }

    private static bool ChannelCanIntercept => _channelConnectHooked && (_channelSocketHooked || _channelWsaSocketHooked);

    private static bool EnsureChannelRelay()
    {
        if (!ChannelCanIntercept) return false;
        if (Volatile.Read(ref _channelRelay) is not null) return true;
        lock (ChannelRelayLock)
        {
            var (swap, zero) = ChannelSwitches();
            if (!swap && !zero) return false;
            if (_channelRelay is not null) return true;
            var temp = Path.GetTempPath();
            var relayPath = Path.Combine(temp, $"tianji-relay-{Environment.ProcessId}.sock");
            if (Encoding.UTF8.GetByteCount(relayPath) > 100)
            {
                ResistLog("channel listener path too long: " + relayPath);
                return false;
            }
            try
            {
                var protection = new InProcessProtection(
                    () => ChannelSwitches().swap,
                    () => ChannelSwitches().zero,
                    s => { try { _current?.Notice?.Invoke(s); } catch { } },
                    ResistLog);
                var relay = new AdfRelay(new AdfRelayOptions
                {
                    ListenUnixPath = relayPath,
                    ResolveUnixTarget = path => ChannelTargets.TryRemove(path, out var target) ? target : null,
                    ResolveTimeout = TimeSpan.FromSeconds(5),
                    Policy = protection.CreatePolicy(),
                    HoldInboundMs = protection.HoldInboundMs,
                    HoldLog = ResistLog,
                });
                relay.SessionCompleted += info =>
                {
                    if (info.Error is not null)
                        ResistLog($"channel session error id={info.Id} target={info.Target} err={info.Error}");
                };
                _channelProtection = protection;
                _channelRelayPath = relayPath;
                Volatile.Write(ref _channelRelay, relay);
                var line = $"in-process channel listen unix:{relayPath} swap={swap} zero={zero}";
                CombatDiag(line);
                ResistLog(line);
                try { ClientDiagnostics.Record("channel_relay", ClientDiagnostics.Fields(("listening", true), ("swap", swap), ("zero", zero))); } catch { }
                return true;
            }
            catch (Exception ex)
            {
                _channelRelayPath = null;
                Interlocked.Increment(ref _channelErrors);
                ResistLog("in-process channel start failed: " + ex.Message);
                try { ClientDiagnostics.Record("channel_relay", ClientDiagnostics.Fields(("listening", false), ("error", ex.GetType().Name))); } catch { }
                return false;
            }
        }
    }

    private static byte[] ChannelUnixAddress(string path)
    {
        var bytes = Encoding.UTF8.GetBytes(path);
        var buffer = new byte[2 + bytes.Length + 1];
        buffer[0] = (byte)ChannelAfUnix;
        buffer[1] = 0;
        Buffer.BlockCopy(bytes, 0, buffer, 2, bytes.Length);
        return buffer;
    }

    private static bool TryRegisterChannelSocket(out IntPtr handle)
    {
        handle = IntPtr.Zero;
        // 每次创建套接字都先看当前选择。旧连接仍可使用已有通道，主动直连不计故障回退。
        if (ChannelSwitches() == (false, false)) return false;
        if (TryRegisterRequestedChannelSocket(out handle)) return true;
        Interlocked.Increment(ref _channelFallbacks);
        return false;
    }

    private static bool TryRegisterRequestedChannelSocket(out IntPtr handle)
    {
        handle = IntPtr.Zero;
        if (!EnsureChannelRelay()) return false;
        int sequence = Interlocked.Increment(ref _channelClientSequence);
        var path = Path.Combine(Path.GetTempPath(), $"tianji-c-{Environment.ProcessId}-{sequence}.sock");
        if (Encoding.UTF8.GetByteCount(path) > 100) return false;
        var raw = ChannelSocketRaw(ChannelAfUnix, ChannelSockStream, 0);
        if (raw == IntPtr.Zero || raw == new IntPtr(-1)) return false;
        try
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
            var address = ChannelUnixAddress(path);
            if (ChannelBindRaw(raw, address, address.Length) != 0)
            {
                Interlocked.Increment(ref _channelErrors);
                ChannelCloseRaw(raw);
                try { if (File.Exists(path)) File.Delete(path); } catch { }
                return false;
            }
        }
        catch
        {
            Interlocked.Increment(ref _channelErrors);
            ChannelCloseRaw(raw);
            try { if (File.Exists(path)) File.Delete(path); } catch { }
            return false;
        }
        lock (ChannelClientLock)
            ChannelClients[raw] = new ChannelClient { Path = path, LogicalPort = 40000 + (sequence % 20000) };
        Interlocked.Increment(ref _channelSockets);
        handle = raw;
        return true;
    }

    private static IntPtr OnChannelSocket(int af, int type, int protocol)
    {
        var cur = _current;
        if (cur is not null && ChannelCanIntercept && type == ChannelSockStream &&
            (af == ChannelAfInet || af == ChannelAfInet6) && (protocol == 0 || protocol == 6))
        {
            if (TryRegisterChannelSocket(out var handle)) return handle;
        }
        try
        {
            return _origChannelSocket == IntPtr.Zero ? ChannelSocketRaw(af, type, protocol)
                : Marshal.GetDelegateForFunctionPointer<ChannelSocketDelegate>(_origChannelSocket)(af, type, protocol);
        }
        catch { return ChannelSocketRaw(af, type, protocol); }
    }

    private static IntPtr OnChannelWsaSocket(int af, int type, int protocol, IntPtr protocolInfo, uint group, uint flags)
    {
        var cur = _current;
        if (cur is not null && ChannelCanIntercept && type == ChannelSockStream &&
            (af == ChannelAfInet || af == ChannelAfInet6) && (protocol == 0 || protocol == 6))
        {
            if (TryRegisterChannelSocket(out var handle)) return handle;
        }
        if (_origChannelWsaSocket == IntPtr.Zero) return IntPtr.Zero;
        return Marshal.GetDelegateForFunctionPointer<ChannelWsaSocketDelegate>(_origChannelWsaSocket)(
            af, type, protocol, protocolInfo, group, flags);
    }

    private static int OnChannelBind(IntPtr s, IntPtr name, int namelen)
    {
        // 被接管 socket 已绑定到进程内 AF_UNIX 路径；忽略 Flash 对原 IPv4 地址的显式 bind。
        if (IsChannelSocket(s)) return 0;
        if (_origChannelBind == IntPtr.Zero) { WSASetLastError(10022); return -1; }
        return Marshal.GetDelegateForFunctionPointer<ChannelBindDelegate>(_origChannelBind)(s, name, namelen);
    }

    private static IPEndPoint? ChannelSockaddrToEndPoint(IntPtr name, int namelen)
    {
        if (name == IntPtr.Zero || namelen < 4) return null;
        var bytes = new byte[namelen];
        Marshal.Copy(name, bytes, 0, namelen);
        int family = bytes[0] | (bytes[1] << 8);
        int port = (bytes[2] << 8) | bytes[3];
        if (port <= 0) return null;
        if (family == ChannelAfInet && namelen >= 16)
            return new IPEndPoint(new IPAddress(bytes.AsSpan(4, 4)), port);
        if (family == ChannelAfInet6 && namelen >= 28)
        {
            var ip = new IPAddress(bytes.AsSpan(8, 16));
            if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
            return new IPEndPoint(ip, port);
        }
        return null;
    }

    private static int OnChannelConnect(IntPtr s, IntPtr name, int namelen)
    {
        if (TryChannelConnect(s, name, namelen, out int rc)) return rc;
        if (_origChannelConnect == IntPtr.Zero) return -1;
        return Marshal.GetDelegateForFunctionPointer<ChannelConnectDelegate>(_origChannelConnect)(s, name, namelen);
    }

    private static int OnChannelWsaConnect(IntPtr s, IntPtr name, int namelen, IntPtr callerData, IntPtr calleeData)
    {
        if (TryChannelConnect(s, name, namelen, out int rc)) return rc;
        if (_origChannelWsaConnect == IntPtr.Zero) { WSASetLastError(10022); return -1; }
        return Marshal.GetDelegateForFunctionPointer<ChannelWsaConnectDelegate>(_origChannelWsaConnect)(s, name, namelen, callerData, calleeData);
    }

    private static bool TryChannelConnect(IntPtr s, IntPtr name, int namelen, out int rc)
    {
        ChannelClient? client;
        lock (ChannelClientLock) ChannelClients.TryGetValue(s, out client);
        if (client is null) { rc = 0; return false; }
        if (client.Connected)
        {
            WSASetLastError(ChannelWsaEisconn);
            rc = -1;
            return true;
        }
        var target = ChannelSockaddrToEndPoint(name, namelen);
        var relayPath = _channelRelayPath;
        if (target is null || relayPath is null)
        {
            Interlocked.Increment(ref _channelErrors);
            WSASetLastError(ChannelWsaEafnosupport);
            rc = -1;
            return true;
        }
        ChannelTargets[client.Path] = target;
        var address = ChannelUnixAddress(relayPath);
        int connected = ChannelConnectRaw(s, address, address.Length);
        if (connected != 0)
        {
            int error = WSAGetLastError();
            if (error != ChannelWsaEwouldblock)
            {
                ChannelTargets.TryRemove(client.Path, out _);
                Interlocked.Increment(ref _channelErrors);
                ResistLog($"channel connect relay failed target={target} err={error}");
                WSASetLastError(error);
                rc = -1;
                return true;
            }
            WSASetLastError(error);
        }
        client.Connected = true;
        client.Target = target;
        Interlocked.Increment(ref _channelConnects);
        ResistLog($"channel connect target={target}");
        rc = connected;
        return true;
    }

    private static int OnChannelCloseSocket(IntPtr s)
    {
        ChannelClient? client = null;
        lock (ChannelClientLock)
        {
            if (ChannelClients.Remove(s, out var found)) client = found;
        }
        int rc;
        if (_origChannelClose != IntPtr.Zero)
            rc = Marshal.GetDelegateForFunctionPointer<ChannelCloseSocketDelegate>(_origChannelClose)(s);
        else
            rc = ChannelCloseRaw(s);
        if (client is not null)
        {
            ChannelTargets.TryRemove(client.Path, out _);
            try { if (File.Exists(client.Path)) File.Delete(client.Path); } catch { }
        }
        return rc;
    }

    private static int OnChannelGetSockOpt(IntPtr s, int level, int optname, IntPtr optval, ref int optlen)
    {
        int requested = optlen;
        if (_origChannelGetOpt == IntPtr.Zero) return 0;
        int rc = Marshal.GetDelegateForFunctionPointer<ChannelGetSockOptDelegate>(_origChannelGetOpt)(s, level, optname, optval, ref optlen);
        if (rc != 0 && IsChannelSocket(s))
        {
            int error = WSAGetLastError();
            if (error is 10042 or 10045 or 10022)
            {
                // Flash 查询 TCP_NODELAY/SO_KEEPALIVE 等选项时，AF_UNIX 不支持。返回零值成功，
                // 不让选项差异被 Flash 当连接错误。SO_ERROR 等通用选项本来就能成功。
                int length = Math.Max(0, Math.Min(requested, 16));
                if (optval != IntPtr.Zero && length > 0)
                    Marshal.Copy(new byte[length], 0, optval, length);
                optlen = requested;
                WSASetLastError(0);
                return 0;
            }
        }
        return rc;
    }

    private static int OnChannelSetSockOpt(IntPtr s, int level, int optname, IntPtr optval, int optlen)
    {
        if (_origChannelSetOpt == IntPtr.Zero) return 0;
        int rc = Marshal.GetDelegateForFunctionPointer<ChannelSetSockOptDelegate>(_origChannelSetOpt)(s, level, optname, optval, optlen);
        if (rc != 0 && IsChannelSocket(s))
        {
            int error = WSAGetLastError();
            if (error is 10042 or 10045 or 10022)
            {
                // AF_UNIX 不支持部分 TCP 专属选项；通道语义由本地泵和真实上游连接承担。
                WSASetLastError(0);
                return 0;
            }
        }
        return rc;
    }

    private static void DisposeInProcessChannel()
    {
        lock (ChannelRelayLock)
        {
            try { _channelRelay?.Dispose(); } catch { }
            Volatile.Write(ref _channelRelay, null);
            _channelProtection = null;
            var path = _channelRelayPath;
            _channelRelayPath = null;
            if (!string.IsNullOrEmpty(path))
            {
                try { if (File.Exists(path)) File.Delete(path); } catch { }
            }
        }
        List<ChannelClient> clients;
        lock (ChannelClientLock)
        {
            clients = ChannelClients.Values.ToList();
            ChannelClients.Clear();
        }
        foreach (var client in clients)
        {
            ChannelTargets.TryRemove(client.Path, out _);
            try { if (File.Exists(client.Path)) File.Delete(client.Path); } catch { }
        }
        ChannelTargets.Clear();
    }
}
