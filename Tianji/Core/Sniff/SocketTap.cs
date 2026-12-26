using Tianji.Core.Server;
using Tianji.Core.Replay;
using Tianji.Core.Diag;
using System.Diagnostics;
using System.Buffers.Binary;
using System.Net;
using System.Runtime.InteropServices;
using Tianji.Core.Combat;
using Tianji.Core.Behavior;
using Tianji.Core.Net;

namespace Tianji.Core.Sniff;

/// <summary>
/// 进程内 socket 旁路：钩 Flash OCX 的 WSARecv，拿到原始字节再按 ADF 切帧。
/// </summary>
public sealed partial class SocketTap : IDisposable
{
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int WSARecvDelegate(IntPtr s, IntPtr lpBuffers, uint dwBufferCount,
        out uint lpNumberOfBytesRecvd, ref uint lpFlags, IntPtr lpOverlapped, IntPtr lpCompletionRoutine);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int RecvDelegate(IntPtr s, IntPtr buf, int len, int flags);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int SendDelegate(IntPtr s, IntPtr buf, int len, int flags);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int WSASendDelegate(IntPtr s, IntPtr buffers, uint count, out uint bytesSent,
        uint flags, IntPtr overlapped, IntPtr completion);

    [StructLayout(LayoutKind.Sequential)]
    private struct WSABUF
    {
        public int len;
        public IntPtr buf;
    }

    [DllImport("ws2_32.dll", SetLastError = true)]
    private static extern int send(IntPtr s, IntPtr buf, int len, int flags);

    [DllImport("kernel32.dll", CharSet = CharSet.Ansi)]
    private static extern IntPtr LoadLibrary(string name);

    [DllImport("kernel32.dll", CharSet = CharSet.Ansi)]
    private static extern IntPtr GetProcAddress(IntPtr module, string name);

    private static WSARecvDelegate? _wsaRecvHook;   // 必须保住引用，否则 GC 后崩
    private static RecvDelegate? _recvHook;
    private static SendDelegate? _sendHook;
    private static WSASendDelegate? _wsaSendHook;
    private static IntPtr _origWSARecv;
    private static IntPtr _origRecv;
    private static IntPtr _origSend;
    private static IntPtr _origWSASend;
    private static SocketTap? _current;

    private readonly Dictionary<IntPtr, AdfStream> _streams = new();
    // 游戏连接由 Flash 自行建立。这里只保留现有进程内数据通路。
    private volatile bool _virtualMovementEnabled;
    public bool VirtualMovementEnabled
    {
        get => _virtualMovementEnabled;
        set => _virtualMovementEnabled = value;
    }

    private long _bytes;
    private long _frames;
    private static long _diagHits;
    private static long _diagFrames;
    private static long _diagSends;

    [DllImport("ws2_32.dll", SetLastError = true)]
    private static extern int getpeername(IntPtr s, byte[] name, ref int namelen);

    [DllImport("ws2_32.dll", SetLastError = true)]
    private static extern int getsockname(IntPtr s, byte[] name, ref int namelen);

    [DllImport("ws2_32.dll", SetLastError = true)]
    private static extern int WSAIoctl(IntPtr s, uint code, ref uint version, uint inputSize,
        [Out] byte[] output, uint outputSize, out uint returned, IntPtr overlapped, IntPtr completion);

    [DllImport("ws2_32.dll")]
    private static extern int shutdown(IntPtr s, int how);

    /// <summary>直接问 ws2_32 要 last error：从函数指针调过来的 connect 走不了 Marshal.GetLastWin32Error。</summary>
    [DllImport("ws2_32.dll")]
    private static extern int WSAGetLastError();

    [DllImport("ws2_32.dll")]
    private static extern void WSASetLastError(int err);

    private static string PeerOf(IntPtr s)
    {
        if (IsChannelSocket(s)) return "inprocess";
        try
        {
            var buf = new byte[28];
            int len = buf.Length;
            if (getpeername(s, buf, ref len) != 0 || len < 8) return "?";
            var port = (buf[2] << 8) | buf[3];
            return $"{buf[4]}.{buf[5]}.{buf[6]}.{buf[7]}:{port}";
        }
        catch { return "?"; }
    }

    /// <summary>ADF magic 0x9527 是网络字节序；Marshal.ReadInt16 是小端，不能直接比。</summary>
    private static bool IsAdf(IntPtr buf, int len) =>
        len >= 2 && buf != IntPtr.Zero
        && Marshal.ReadByte(buf) == 0x95 && Marshal.ReadByte(buf, 1) == 0x27;

    private static string HeadOf(IntPtr buf, int len)
    {
        try
        {
            var n = Math.Min(8, len);
            var sb = new System.Text.StringBuilder(n * 2);
            for (var i = 0; i < n; i++) sb.Append(Marshal.ReadByte(buf, i).ToString("X2"));
            return sb.ToString();
        }
        catch { return "?"; }
    }

    public event Action<Adf.Frame>? Frame;

    /// <summary>带 socket 的帧回调（场景包用它定位"该往哪条连接发"）。</summary>
    public event Action<IntPtr, Adf.Frame>? FrameFrom;

    /// <summary>客户端（含我们注入以外的真实上行）发出的 ADF 帧；卡匹配监测用。</summary>
    public event Action<Adf.Frame>? FrameSent;

    /// <summary>对战模式过滤器；null 或 Enabled=false 时只旁听不改包。</summary>
    public CombatModeFilter? Filter { get; set; }

    /// <summary>
    /// 是否允许改**上行**（活动/任务查询换成桩）。
    /// 只保留入站丢 0x030024（防沉迷推送），这一条是安全的。
    /// </summary>
    public bool CombatUpstream { get; set; }

    /// <summary>改写/丢弃时的提示（原版那几句"已屏蔽活动组件…"）。</summary>
    public Action<string>? Notice;

    public long Rewritten;
    public long HijackedFrames;
    public long OutFrames;
    public long DroppedSceneFrames;
    public long OutScene;
    public long HijackTries;
    public long DroppedFrames;
    public long RewriteErrors;

    public bool SendHooked => _origSend != IntPtr.Zero;
    public bool WsaSendHooked => _origWSASend != IntPtr.Zero;
    public bool HasSocket => _lastSocket != IntPtr.Zero;
    public string Diag => $"hooked={Hooked} send={SendHooked} wsasend={WsaSendHooked} sock={HasSocket} bat=0x{_battleSocket:X} inj=0x{_injectSocket:X} in={Frames} out={OutFrames} scn={OutScene} try={HijackTries} hit={HijackedFrames} drop={DroppedSceneFrames} {ChannelDiag}";

    private IntPtr _lastSocket;
    private IntPtr _injectSocket;
    private IntPtr _battleSocket;   // 收到 0xB0001/0xB0004 的那条连接（战斗动作要发这里）
    private ushort _wireVersion;          // 从真实上行帧学到的 ADF version
    private byte[]? _sceneTemplate;       // 客户端自己发过的 0x030004 原始帧（含头）
    private uint _sceneSerial;            // 真实切场景帧的 serial（实测 0）
    private long _lastIoSend, _lastIoRecv;
    private long _injectSerial = 0x40000000;

    /// <summary>最近一次 ADF 上行帧里的 uin（注入帧要带同一个）。</summary>
    public uint LastUin { get; private set; }

    /// <summary>能不能代发：send 钩子挂上了、且见过游戏 socket。</summary>
    /// <summary>只有收到过 0x030004/0x030005 场景帧的那条连接才允许代发。</summary>
    public bool CanInject => _injectSocket != IntPtr.Zero;
    internal long BattleSocketIdentity => _battleSocket.ToInt64();

    /// <summary>socket 空闲毫秒数：注入要等对方没在写，避免和 Flash 自己的分片写交错。</summary>
    public long IdleMs
    {
        get
        {
            var last = Math.Max(Interlocked.Read(ref _lastIoSend), Interlocked.Read(ref _lastIoRecv));
            return last == 0 ? long.MaxValue : Environment.TickCount64 - last;
        }
    }

    public ushort WireVersion => _wireVersion;

    /// <summary>非 0 时：把客户端自己发出的 0x030004 目标改成这个场景（跳转地图用）。</summary>
    public ushort SceneHijackTarget { get; set; }
    internal Func<uint, uint>? CustomPlanBossTarget { get; set; }

    /// <summary>非 null 时：把入站 0x03214E（活动/公告推送）换成这个 body（对战模式用）。</summary>
    public byte[]? ActivityPushStub { get; set; }

    /// <summary>非 null 时：把入站 0x0B0515（活动数组/排行）换成这个空回包（对战模式用）。</summary>
    public byte[]? ActivityStub { get; set; }

    /// <summary>非 null 时：把入站 0x0E0001（任务列表回包）换成 [u32 -1][u16 0] 空桩（对战模式用）。</summary>
    public byte[]? TaskStub { get; set; }

    public byte[]? NewsStub { get; set; }

    /// <summary>
    /// 改模助手：非 null 且 Active 时，入站**最后一步**把 0x0B0001 / 0x0B001F 里的精灵编号、皮肤按规则等长改写。
    /// 计数助手在这之前就抓到了原始字节（Capture），所以计数用的还是原 id。

    /// <summary>非 null 时：把入站 0x0E000A（任务列表数据，4KB）清空（对战模式用）。</summary>
    public byte[]? TaskListStub { get; set; }

    /// <summary>实验：把入站 0x0B0001 回包的 canCombat 改成这个掩码（只影响客户端，服务端校验不变）。</summary>
    public byte? ForceCanCombat { get; set; }

    /// <summary>「就地」：这段时间内丢掉这个场景的切图帧，客户端不切图。</summary>
    public ushort SuppressScene { get; private set; }
    private long _suppressUntil;

    /// <summary>
    /// 重复交替执行例程与天梯对战时，需避免下一局模型和技能栏缺失。
    /// 例程自己开的野怪战，战斗帧（0x0B0001~0x0B0008）以前原样交给了游戏，可游戏画面一直停在天梯面板，
    /// 而且这场战斗结束帧从来没到（例程直接逃跑）。打过一把天梯后游戏的战斗模块已经加载，收到这些帧就以为自己还在一场野怪战里，
    /// 下一把天梯开战帧来了也进不去。所以例程期间（及结束后 1 秒）这些帧只给天机自己看（CaptureOne 在改写之前），不交给游戏。
    /// TickCount64；long.MaxValue = 例程进行中。
    /// </summary>
    public long RoutineMuteUntil;
    public int RoutineMutedFrames;

    // 只改交给游戏的下行内容，天机自己照样解析（CaptureOne 在改写之前）。
    public const int AnimBlockExperience = 1;
    public const int AnimBlockTalent = 2;
    public const int AnimBlockInteract = 4;
    public const int AnimBlockCritical = 8;     // 暴击特效：战斗动作里的 isShaut。
    public const int AnimBlockChange = 16;      // 强化升降：战斗动作的八个属性变化值。
    // 整段被屏蔽时用的占位帧命令号：游戏没有处理分支，Flash 收到会直接忽略。
    public const uint AnimBlockFillerCmd = 0x0B7FFF;
    public volatile int AnimBlock;

    // 洛克征召：天机 BP 走游戏私聊，暗号消息和天机代发私聊的回执都别交给游戏，
    // 不然玩家聊天框里会冒出 "[Tianji]BP-…"，游戏也会收到一个它没发过的私聊回执。天机自己照样能看到（CaptureOne 在改写之前）。
    public int PendingChatAcks;
    public long LastChatInjectAt;

    public void SuppressSceneArrival(ushort scene, int ms)
    {
        SuppressScene = scene;
        _suppressUntil = Environment.TickCount64 + ms;
    }

    private sealed record RoomConnection(IntPtr Socket, int Port)
    {
        public volatile bool Closed;
    }

    private volatile RoomConnection? _observedRoom;

    public void RememberSceneSocket(IntPtr s)
    {
        if (s == IntPtr.Zero) return;
        _injectSocket = s;
        if (ReplayActive) return;
        // WinSock 的句柄可被另一个连接复用。场景来包时重新核对本地端口。
        int savedError = WSAGetLastError();
        try
        {
            int port = LocalPort(s);
            var room = _observedRoom;
            if (port != 0 && (room is null || room.Socket != s || room.Port != port || room.Closed))
                _observedRoom = new RoomConnection(s, port);
        }
        finally { WSASetLastError(savedError); }
    }

    public void ClearSceneSocket()
    {
        CaptureConnection("room_reset", close: true);
        _observedRoom = null;
        _injectSocket = IntPtr.Zero;
        _battleSocket = IntPtr.Zero;
    }

    internal bool RoomConnectionClosed()
    {
        var room = _observedRoom;
        if (room is null) return false;
        if (!room.Closed && IsChannelSocket(room.Socket))
        {
            int channelPort = ChannelLocalPort(room.Socket);
            if (channelPort == 0 || channelPort != room.Port) room.Closed = true;
            return ReferenceEquals(room, _observedRoom) && room.Closed;
        }
        if (!room.Closed)
        {
            // SIO_TCP_INFO 只读这一条现有连接，不探测外网。TCPSTATE 0=关闭，4=已建立，5–10=正在关闭。
            uint version = 0;
            var info = new byte[128];
            int rc = WSAIoctl(room.Socket, 0xD8000027, ref version, sizeof(uint), info, (uint)info.Length,
                out uint size, IntPtr.Zero, IntPtr.Zero);
            bool closed;
            if (rc == 0 && size >= sizeof(uint))
                closed = BitConverter.ToUInt32(info, 0) is 0 or (>= 5 and <= 10);
            else if (rc != 0 && IsDisconnectedError(Marshal.GetLastWin32Error()))
                closed = true;
            else
            {
                // 老系统可能不支持 TCP_INFO。只有系统明确说连接已断才提示。
                var address = new byte[28];
                int length = address.Length;
                closed = getpeername(room.Socket, address, ref length) != 0 &&
                    IsDisconnectedError(Marshal.GetLastWin32Error());
            }
            int port = LocalPort(room.Socket);
            if (closed || (port != 0 && port != room.Port)) room.Closed = true;
        }
        return ReferenceEquals(room, _observedRoom) && room.Closed;
    }

    private static bool IsDisconnectedError(int error) => error is 10038 or 10053 or 10054 or 10057;

    internal bool DisconnectSceneSocket()
    {
        // Flash still owns the handle and closes it after shutdown.
        IntPtr sceneSocket = _injectSocket;
        return sceneSocket != IntPtr.Zero && PeerOf(sceneSocket) != "?" && shutdown(sceneSocket, 2) == 0;
    }

    /// <summary>战斗帧（0xB0001 开场 / 0xB0004 结算）来自哪条连接；动作帧必须发回同一条。</summary>
    public void RememberBattleSocket(IntPtr s) { if (s != IntPtr.Zero) _battleSocket = s; }

    private void NoteGameSocket(IntPtr s, uint uin)
    {
        _lastSocket = s;
        if (uin != 0)
        {
            // 换号（同一进程登别的号）时真实 VIP 状态要重读，否则沿用上一个号的
            if (LastUin != 0 && uin != LastUin) RealIsVip = -1;
            LastUin = uin;
            TianjiIdentity.SetQq(uin);
            TianjiIdentity.SetGameUin(uin);   // 游戏帧头里的真实账号：在线页只认这个（2026-11-02）
        }
    }

    /// <summary>把一帧代发到游戏自己的 socket。</summary>
    public bool Inject(uint cmdId, byte[] body) => Inject(cmdId, body, (uint)Interlocked.Increment(ref _injectSerial));

    /// <summary>
    /// 切场景：优先原样复用客户端自己发过的 0x030004 帧（连头带体），只改 from/to。
    /// 这样 uin/serial/version/校验全是客户端真实值，服务端不会当外来帧拒掉。
    /// </summary>
    /// <summary>实测切场景帧固定用这个 serial（capture 里两帧都是 4D58465A）。</summary>
    public const uint SceneSerial = 0x4D58465A;

    public bool InjectHealPet(int species, int idx, byte type = 2, uint item = 0)
    {
        var sock = _injectSocket != IntPtr.Zero ? _injectSocket : _lastSocket;
        if (sock == IntPtr.Zero || LastUin == 0) return false;
        var body = new byte[12];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(body, (uint)species);
        body[4] = (byte)(idx + 1);
        body[5] = type;                               // 2=免费/VIP，1=背包药
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(body.AsSpan(6), item);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(body.AsSpan(10), 1);
        var bytes = Adf.Create(0x0B000F, LastUin, InjSerial, body, 0).ToBytes();
        var h = GCHandle.Alloc(bytes, GCHandleType.Pinned);
        try
        {
            int off = 0;
            while (off < bytes.Length)
            {
                int rc = send(sock, h.AddrOfPinnedObject() + off, bytes.Length - off, 0);
                if (rc > 0) { off += rc; continue; }
                return false;
            }
            return true;
        }
        finally { h.Free(); }
    }

    public bool InjectAllRecover()
    {
        return false;
    }

    public bool InjectUseItem(int species, int idx, uint itemId)
    {
        var sock = _injectSocket != IntPtr.Zero ? _injectSocket : _lastSocket;
        if (sock == IntPtr.Zero || LastUin == 0) return false;
        var body = new byte[12];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(body, (uint)species);
        body[4] = (byte)(idx + 1);
        body[5] = 1;
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(body.AsSpan(6), itemId);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(body.AsSpan(10), 1);
        var bytes = Adf.Create(0x0B000F, LastUin, InjSerial, body, 0).ToBytes();
        var h = GCHandle.Alloc(bytes, GCHandleType.Pinned);
        try
        {
            int off = 0;
            while (off < bytes.Length)
            {
                int rc = send(sock, h.AddrOfPinnedObject() + off, bytes.Length - off, 0);
                if (rc > 0) { off += rc; continue; }
                return false;
            }
            return true;
        }
        finally { h.Free(); }
    }

    public bool InjectBatch(IReadOnlyList<(uint Cmd, byte[] Body, uint Serial)> frames)
    {
        var sock = _injectSocket != IntPtr.Zero ? _injectSocket : _lastSocket;
        if (sock == IntPtr.Zero || LastUin == 0 || frames.Count == 0) return false;
        int total = 0;
        var parts = new List<byte[]>(frames.Count);
        foreach (var f in frames)
        {
            var b = Adf.Create(f.Cmd, LastUin, f.Serial, f.Body, 0).ToBytes();
            parts.Add(b);
            total += b.Length;
        }
        var buf = new byte[total];
        int off = 0;
        foreach (var p in parts) { p.CopyTo(buf, off); off += p.Length; }
        return SendRaw(buf,"batch");
    }

    public bool VipImitation { get => false; set { } }

    /// <summary>
    /// 换宠卡模自愈（<see cref="Tianji.Core.Combat.SwapFix"/>）：BattleWatcher 发布服务端视角，
    /// 发送钩子在 FrameSent 之前就地改 0xB0003（等长），这样本地扣 PP / 录制看到的也是改后的帧。
    /// </summary>
    public bool SwapFixEnabled { get; set; } = true;
    public Tianji.Core.Combat.SwapFixView? SwapFixState;
    public long SwapFixHits;
    private bool _swapFixWarned;

    /// <summary>每场卡模只提示一次；BattleWatcher 换宠/开战时复位。</summary>
    public void ResetSwapFixNotice() => _swapFixWarned = false;

    /// <summary>就地校正：改了返回 true（调用方负责把 data 写回原缓冲）。</summary>
    private bool TrySwapFix(IntPtr socket, byte[] data)
    {
        if (!SwapFixEnabled || ReplayActive) return false;
        var view = Volatile.Read(ref SwapFixState);
        if (socket != _battleSocket || !SwapFix.MatchesConnection(view, LastUin, socket.ToInt64(), ReplayActive))
            return false;
        if (!Tianji.Core.Combat.SwapFix.TryPatch(data, view, Environment.TickCount64, out var hit,h=>
            Tianji.Core.Diag.ClientDiagnostics.Record("battle_action_index_correction",
                Tianji.Core.Diag.ClientDiagnostics.Fields(("type",h.Type),("fromIndex",h.FlashIdx),
                    ("toIndex",h.RealIdx),("requestedValue",h.OldValue),("sentValue",h.NewValue))))) return false;
        Interlocked.Increment(ref SwapFixHits);
        CombatDiag($"swap-fix type={hit.Type} idx {hit.FlashIdx}->{hit.RealIdx} value {hit.OldValue}->{hit.NewValue}");
        if (!_swapFixWarned)
        {
            _swapFixWarned = true;
            try { Notice?.Invoke("检测到卡模状态，已校正出战位；保留所选技能和换宠目标"); } catch { }
        }
        return true;
    }

    public bool VipHealFix { get => false; set { } }


    /// <summary>
    /// 额外本地入站帧的兼容队列：
    /// 搭在下一次真实入站缓冲的末尾一起交；
    /// 15 秒没搭上就丢掉（别让过期帧突然冒出来）。
    /// </summary>
    private readonly System.Collections.Concurrent.ConcurrentQueue<(byte[] Frame, long At)> _pendingInbound = new();

    public int PendingInboundCount => _pendingInbound.Count;

    public void QueueInbound(byte[] frame)
    {
        if (frame is { Length: > Adf.HeadLen }) _pendingInbound.Enqueue((frame, Environment.TickCount64));
    }

    public bool ReplayActive => false;
    public int RealIsVip { get => -1; private set { } }

    // 保留事件签名；社区版不读取或发布会员状态。
    public event Action<int>? RealVipKnown { add { } remove { } }

    public const uint InjSerial = 0x4D58465A;

    /// <summary>
    /// 原样发送一帧（封包脚本用）：包体不动，改写 20 字节帧头里该改的三处 ——
    /// uin=当前账号、version=0、serial=开战帧 0 / 其余 MXFZ。
    /// 以前只换 uin，把脚本里的占位串号 0xFBFBFBFB 直接发了出去，服务端一条动作都不回（2026-10-29 实测）。
    /// </summary>
    public bool InjectFrameBytes(byte[] frame,string origin="frame")
    {
        if (!CanInject || frame is null || frame.Length < Adf.HeadLen) return false;
        try
        {
            var bytes = (byte[])frame.Clone();
            if (LastUin != 0)
                System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(8), LastUin);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(2), 0);   // version
            uint cmd = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(4));
            uint serial = cmd == 0x0B0001 ? 0u : InjSerial;
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(12), serial);
            var sock = _battleSocket != IntPtr.Zero ? _battleSocket : _injectSocket;
            if (sock == IntPtr.Zero) return false;
            bool ok=WriteInjected(sock,bytes,origin);
            if(ok)Interlocked.Increment(ref OutFrames);
            return ok;
        }
        catch { Interlocked.Increment(ref RewriteErrors); return false; }
    }

    public bool InjectSceneChange(ushort from, ushort to, ushort? sceneVersion = null)
    {
        if (_injectSocket == IntPtr.Zero || LastUin == 0) return false;
        Tianji.Core.Diag.TheaterTrace.Request(from, to, SceneSerial, forged: false, via: "inject");
        try
        {
            System.IO.File.AppendAllText(
                System.IO.Path.Combine(System.IO.Path.GetTempPath(), "mx_scene.log"),
                $"{DateTime.Now:HH:mm:ss.fff} inject from={from} to={to} route=direct\n");
        }
        catch { }
        if (_sceneTemplate is { Length: >= Adf.HeadLen + 4 } tpl
            && (!sceneVersion.HasValue || tpl.Length == Adf.HeadLen + 10))
        {
            var copy = (byte[])tpl.Clone();
            var bodySpan = copy.AsSpan(Adf.HeadLen);
            if (sceneVersion is ushort ver)
            {
                // 公共地图的目标 UIN 为 0，版本在标准 10 字节请求的末尾。
                LiveProto.BuildChangeScene(from, to, ver).CopyTo(bodySpan);
            }
            else
            {
                BinaryPrimitives.WriteUInt16BigEndian(bodySpan, from);
                BinaryPrimitives.WriteUInt16BigEndian(bodySpan[2..], to);
            }
            BinaryPrimitives.WriteUInt32BigEndian(copy.AsSpan(8), LastUin);   // uin 用当前的
            return SendRaw(copy);
        }
        var body = LiveProto.BuildChangeScene(from, to, sceneVersion ?? 1);
        var bytes = Adf.Create(LiveProto.CmdChangeScene, LastUin, SceneSerial, body, 0).ToBytes();
        return SendRaw(bytes);
    }

    /// <summary>模仿会员「立即生效」：重拉一次当前场景的角色列表（和客户端进场景时发的同一帧，纯读；serial=0 实测）。</summary>
    public bool RequestRoleList(ushort scene)
    {
        if (scene == 0 || LastUin == 0 || _injectSocket == IntPtr.Zero) return false;
        var body = new byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(body, scene);
        var bytes = Adf.Create(LiveProto.CmdRoleList, LastUin, 0, body, 0).ToBytes();
        return SendRaw(bytes);
    }

    /// <summary>完整发送：处理非阻塞 socket 的 WSAEWOULDBLOCK(10035) 与短写。</summary>
    private bool SendRaw(byte[] bytes,string origin="raw_buffer") => WriteInjected(_injectSocket,bytes,origin,true);
    private static bool WriteInjected(IntPtr socket,byte[] bytes,string origin,bool retryWouldBlock=false)
    {
        var handle = GCHandle.Alloc(bytes, GCHandleType.Pinned);
        int off = 0;
        try
        {
            var deadline = Environment.TickCount64 + 300;
            while (off < bytes.Length)
            {
                int rc = send(socket, handle.AddrOfPinnedObject() + off, bytes.Length - off, 0);
                if (rc > 0) { off += rc; continue; }
                if (retryWouldBlock && Marshal.GetLastWin32Error() == 10035 && Environment.TickCount64 < deadline)
                {
                    Thread.Sleep(1);
                    continue;
                }
                return false;
            }
            return true;
        }
        finally { handle.Free();Tianji.Core.Diag.BattleActionTrace.Written(bytes,off,origin); }
    }

    /// <summary>指定 serial 代发（场景包实测 serial=0，别用假序号）。</summary>
    /// <summary>
    /// 防禁赛：主动发起一场野怪战。body = [u8 combatType=1][u32 rivalID][u32 catchTime=0]，
    /// 串号 0。只允许在本地不在战斗时调用。
    /// </summary>
    public bool StartWildBattle(uint rivalId)
    {
        if (LastUin == 0 || _battleSocket != IntPtr.Zero) return false;
        var body = new byte[9];
        body[0] = 1;
        BinaryPrimitives.WriteUInt32BigEndian(body.AsSpan(1), rivalId);
        BinaryPrimitives.WriteUInt32BigEndian(body.AsSpan(5), 0);
        return Inject(0x0B0001, body, 0);
    }

    /// <summary>战斗资源就绪：0x0B0002 + 4 字节 0，串号 MXFZ。</summary>
    public bool SendBattleReady() => Inject(0x0B0002, new byte[4], InjSerial);

    public bool Inject(uint cmdId, byte[] body, uint serial, bool sceneOnly = false,string origin="direct_inject")
    {
        if (!CanInject) return false;
        try
        {
            // 0x0B06xx（资料卡/队伍这类区域查询）：帧头 version 用从游戏自己上行帧学到的会话版本，
            ushort version = (cmdId >> 8) == 0x0B06 && _wireVersion != 0 ? _wireVersion : (ushort)0;
            var bytes = Adf.Create(cmdId, LastUin, serial, body, version).ToBytes();
            var sock = !sceneOnly && _battleSocket != IntPtr.Zero ? _battleSocket : _injectSocket;
            if (sock == IntPtr.Zero) return false;
            if (LastUin == 0) return false;            // 没抓到上行 uin 就别发，服务端会断
            // 直接用 ws2_32!send 写自己进程里的 socket，不依赖 send 钩子是否挂上
            return WriteInjected(sock,bytes,origin);
        }
        catch
        {
            Interlocked.Increment(ref RewriteErrors);
            return false;
        }
    }
    public bool Hooked { get; private set; }
    public string LastError { get; private set; } = "";
    public string ModuleName { get; private set; } = "";
    public long Bytes => Interlocked.Read(ref _bytes);
    public long Frames => Interlocked.Read(ref _frames);
    public long OverlappedSkipped;

    public bool TryHook()
    {
        if (Hooked) return true;
        var module = IatHook.FindFlashModule(out var name);
        if (module == IntPtr.Zero) { LastError = "Flash OCX 未加载"; return false; }
        ModuleName = name;

        _current = this;

        _wsaRecvHook ??= OnWSARecv;
        _recvHook ??= OnRecv;

        _sendHook ??= OnSend;
        _wsaSendHook ??= OnWSASend;

        var wsa = LoadLibrary("ws2_32.dll");
        var recvProc = GetProcAddress(wsa, "recv");
        var wsaRecvProc = GetProcAddress(wsa, "WSARecv");
        var sendProc = GetProcAddress(wsa, "send");
        var wsaSendProc = GetProcAddress(wsa, "WSASend");

        // 不猜序号：谁的槽指向 recv / WSARecv 就钩谁（名字导入、序号导入都覆盖）
        var ok = false;
        if (recvProc != IntPtr.Zero) ok |= IatHook.HookByAddress(module, "WS2_32.dll", recvProc, _recvHook, out _origRecv);
        if (wsaRecvProc != IntPtr.Zero) ok |= IatHook.HookByAddress(module, "WS2_32.dll", wsaRecvProc, _wsaRecvHook, out _origWSARecv);
        if (sendProc != IntPtr.Zero) IatHook.HookByAddress(module, "WS2_32.dll", sendProc, _sendHook, out _origSend);
        if (wsaSendProc != IntPtr.Zero) IatHook.HookByAddress(module, "WS2_32.dll", wsaSendProc, _wsaSendHook, out _origWSASend);
        if (!ok)
        {
            ok = IatHook.HookOrdinal(module, "WS2_32.dll", 16, _recvHook, out _origRecv);
        }
        if (ok) TryHookInProcessChannel(module, wsa);
        Hooked = ok;
        if (!ok) LastError = "WSARecv/recv 导入项没找到";
        if (ok && ReceiveWakeTrace)
        {
            try { InstallWakeModelTrace(module, wsa); }
            catch { /* Optional M3 probe must never prevent the recv hook. */ }
        }
        CombatDiag($"hook ok={ok} module={name} err={LastError}");
        return ok;
    }

    private static int OnWSARecv(IntPtr s, IntPtr buffers, uint count, out uint bytes, ref uint flags, IntPtr overlapped, IntPtr completion)
    {
        var trace = _current?.TraceFor(s);
        var receive = Marshal.GetDelegateForFunctionPointer<WSARecvDelegate>(_origWSARecv);
        ReadStart start = ReceiveModelTrace && _current is { } tap ? tap.BeginReadTiming(s) : default;
        trace?.ReceiveEntered();
        var rc = receive(s, buffers, count, out bytes, ref flags, overlapped, completion);
        int? readError = rc < 0 && (trace is not null || ReceiveModelTrace) ? WSAGetLastError() : null;
        trace?.ReceiveNativeReturned();
        long returned = ReceiveModelTrace ? Stopwatch.GetTimestamp() : 0;
        int raw = rc == 0 ? (int)bytes : 0;
        string? emptyStage = null;
        bool readyInRead = false;
        var cur = _current;
        if (Interlocked.Increment(ref _diagHits) <= 240)
            CombatDiag($"wsa rc={rc} bytes={bytes} ovl={(overlapped == IntPtr.Zero ? 0 : 1)} count={count} peer={PeerOf(s)}");
        try
        {
            if (rc == 0 && bytes > 0)
            {
                if (overlapped == IntPtr.Zero)
                {
                    readyInRead = cur?.Capture(s, buffers, count, bytes) == true;

                    // 与 recv 共用同一套入站改写（活动推送/活动数组/任务/防沉迷）；
                    // 单缓冲、非异步才动手。
                    if (count == 1 && buffers != IntPtr.Zero)
                    {
                        var ptr = Marshal.ReadIntPtr(buffers + 8);
                        int cap = Marshal.ReadInt32(buffers);
                        if (ptr != IntPtr.Zero && bytes <= (uint)cap)
                        {
                            bytes = (uint)ApplyInbound(ptr, (int)bytes, "wsa", out emptyStage);


                            bytes = (uint)AppendPendingInbound(s, ptr, (int)bytes, cap);
                        }
                    }
                }
                else
                {
                    Interlocked.Increment(ref _current!.OverlappedSkipped);
                }
            }
        }
        catch
        {
            trace?.CaptureFailed();
            NoteError(cur);
        }
        if (trace is not null)
        {
            try
            {
                // A zero-capacity read or pending overlapped operation is not EOF.
                bool capacity = raw > 0 || (rc == 0 && overlapped == IntPtr.Zero && count != 0 &&
                    buffers != IntPtr.Zero && Marshal.ReadInt32(buffers) > 0);
                if (trace.Read(raw, rc == 0 ? (int)bytes : 0, readError, overlapped != IntPtr.Zero,
                    capacity, Environment.TickCount64, emptyStage, readyInRead) && cur is not null && cur.LiveTrace == trace)
                    cur.CaptureConnection("ready_after_wait", force: true);
            }
            catch { }
            finally { if (readError.HasValue) WSASetLastError(readError.Value); }
        }
        if (cur is not null && ReceiveModelTrace)
        {
            try
            {
                IntPtr data = count == 1 && buffers != IntPtr.Zero ? Marshal.ReadIntPtr(buffers + 8) : IntPtr.Zero;
                int capacity = count == 1 && buffers != IntPtr.Zero ? Marshal.ReadInt32(buffers) : 0;
                cur.ObserveReceiveModel(start, returned, "WSARecv", rc, raw, rc == 0 ? (int)bytes : 0,
                    data, (int)count, capacity, overlapped != IntPtr.Zero, completion != IntPtr.Zero,
                    readError);
            }
            catch { }
        }
        trace?.ReceiveDelivered();
        if (readError.HasValue) WSASetLastError(readError.Value);
        return rc;
    }

    private static int OnRecv(IntPtr s, IntPtr buf, int len, int flags)
    {
        var trace = _current?.TraceFor(s);
        var receive = Marshal.GetDelegateForFunctionPointer<RecvDelegate>(_origRecv);
        ReadStart start = ReceiveModelTrace && _current is { } tap ? tap.BeginReadTiming(s) : default;
        trace?.ReceiveEntered();
        int rc = receive(s, buf, len, flags);
        int? readError = rc < 0 && (trace is not null || ReceiveModelTrace || ReceiveIdleTrace) ? WSAGetLastError() : null;
        trace?.ReceiveNativeReturned();
        long returned = ReceiveModelTrace ? Stopwatch.GetTimestamp() : 0;
        int raw = rc;
        string? emptyStage = null;
        bool readyInRead = false;
        if (_current is not null) Interlocked.Exchange(ref _current._lastIoRecv, Environment.TickCount64);
        var cur = _current;
        if (Interlocked.Increment(ref _diagHits) <= 240)
            CombatDiag($"recv rc={rc} peer={PeerOf(s)} head={(rc > 0 && buf != IntPtr.Zero ? HeadOf(buf, rc) : "-")}");
        try
        {
            if (rc > 0 && buf != IntPtr.Zero)
            {
                if (cur is not null && rc >= Adf.HeadLen && IsAdf(buf, rc))
                    cur.NoteGameSocket(s, 0);
                readyInRead = cur?.Feed(s, buf, rc) == true;
                rc = ApplyInbound(buf, rc, "recv", out emptyStage);


                rc = AppendPendingInbound(s, buf, rc, len);
            }
        }
        catch
        {
            trace?.CaptureFailed();
            NoteError(cur);
        }
        if (trace is not null)
        {
            try
            {
                if (trace.Read(raw, rc, readError, false, len > 0, Environment.TickCount64, emptyStage, readyInRead)
                    && cur is not null && cur.LiveTrace == trace)
                    cur.CaptureConnection("ready_after_wait", force: true);
            }
            catch { }
            finally { if (readError.HasValue) WSASetLastError(readError.Value); }
        }
        if (cur is not null && ReceiveModelTrace)
            cur.ObserveReceiveModel(start, returned, "recv", raw, Math.Max(raw, 0), Math.Max(rc, 0),
                buf, 1, len, false, false, readError);
        if (cur is not null && ReceiveIdleTrace)
        {
            try { cur.ObserveReceiveIdle(s, raw, readError); }
            catch { /* Read-only probe must never change recv behavior. */ }
        }
        trace?.ReceiveDelivered();
        if (readError.HasValue) WSASetLastError(readError.Value);
        return rc;
    }
    /// <summary>见 <see cref="RoutineMuteUntil"/>：去掉缓冲里的战斗帧 0x0B0001~0x0B0008，其它帧原样保留。</summary>
    private static bool TryDropRoutineBattle(byte[] input, out byte[] output, out int dropped)
    {
        output = input;
        dropped = 0;
        int start = 0;
        while (start + 1 < input.Length && !(input[start] == 0x95 && input[start + 1] == 0x27)) start++;
        if (start + Adf.HeadLen > input.Length) return false;
        if (!CombatModeWire.TryParseAll(input.AsSpan(start), out var frames)) return false;   // 半帧：不动
        var keep = new List<Adf.Frame>(frames.Count);
        foreach (var f in frames)
        {
            if (f.Head.CmdId is >= 0x0B0001 and <= 0x0B0008) { dropped++; continue; }
            keep.Add(f);
        }
        if (dropped == 0) return false;
        var ms = new System.IO.MemoryStream();
        ms.Write(input, 0, start);
        foreach (var f in keep) { var b = f.ToBytes(); ms.Write(b, 0, b.Length); }
        output = ms.ToArray();
        return true;
    }

    /// <summary>见 <see cref="PendingChatAcks"/>。</summary>
    private static bool TryHideRecruitChat(SocketTap cur, byte[] input, out byte[] output)
    {
        output = input;
        int start = 0;
        while (start + 1 < input.Length && !(input[start] == 0x95 && input[start + 1] == 0x27)) start++;
        if (start + Adf.HeadLen > input.Length) return false;
        if (!CombatModeWire.TryParseAll(input.AsSpan(start), out var frames)) return false;
        if (!frames.Exists(f => f.Head.CmdId is Tianji.Core.Combat.RecruitWire.CmdChatDown or Tianji.Core.Combat.RecruitWire.CmdChatUp)) return false;
        bool changed = false;
        var ms = new System.IO.MemoryStream();
        ms.Write(input, 0, start);
        foreach (var f in frames)
        {
            bool drop = false;
            if (f.Head.CmdId == Tianji.Core.Combat.RecruitWire.CmdChatDown && Tianji.Core.Combat.RecruitWire.BodyHasTag(f.Body))
                drop = true;
            else if (f.Head.CmdId == Tianji.Core.Combat.RecruitWire.CmdChatUp && Volatile.Read(ref cur.PendingChatAcks) > 0)
            {
                if (Environment.TickCount64 - Interlocked.Read(ref cur.LastChatInjectAt) < 5000) drop = true;
                else Interlocked.Exchange(ref cur.PendingChatAcks, 0);   // 太久没回：不再吞，免得吃掉玩家自己的私聊回执
                if (drop) Interlocked.Decrement(ref cur.PendingChatAcks);
            }
            if (drop)
            {
                changed = true;
                var kind = f.Head.CmdId == Tianji.Core.Combat.RecruitWire.CmdChatDown ? "chat" : "ack";
                var txt = "";
                if (kind == "chat" && Tianji.Core.Combat.RecruitWire.TryParseChat(f.Body, out var from, out _, out var t)) txt = $" from={from} text={t}";
                else if (kind == "ack" && Tianji.Core.Combat.RecruitWire.TryParseAck(f.Body, out var ok, out var why)) txt = $" ok={ok} {why}";
                CombatDiag($"recruit-chat hidden {kind}{txt}");
                continue;
            }
            var b = f.ToBytes();
            ms.Write(b, 0, b.Length);
        }
        if (!changed) return false;
        output = ms.ToArray();
        CombatDiag($"recruit-chat hidden rc={input.Length}->{output.Length}");
        return true;
    }

    /// <summary>见 <see cref="AnimBlock"/>：按开关去掉 / 改写交给游戏的帧；没动就返回 false。</summary>
    public static bool TryAnimBlock(byte[] input, int mask, uint selfUin, out byte[] output)
    {
        output = input;
        int start = 0;
        while (start + 1 < input.Length && !(input[start] == 0x95 && input[start + 1] == 0x27)) start++;
        if (start + Adf.HeadLen > input.Length) return false;
        if (!CombatModeWire.TryParseAll(input.AsSpan(start), out var frames)) return false;
        bool changed = false;
        var ms = new System.IO.MemoryStream();
        ms.Write(input, 0, start);
        foreach (var f in frames)
        {
            uint cmd = f.Head.CmdId;
            byte[]? keep = f.ToBytes();
            if ((mask & AnimBlockExperience) != 0 && cmd == 0x0B001F) keep = null;
            else if ((mask & AnimBlockTalent) != 0 && cmd == 0x0B0062) keep = null;
            else if (cmd == 0x0B0004 && (mask & (AnimBlockCritical | AnimBlockChange)) != 0)
            {
                var display = CombatCodec.FilterFightDisplay(f.Body, (mask & AnimBlockCritical) != 0, (mask & AnimBlockChange) != 0);
                if (!ReferenceEquals(f.Body, display))
                {
                    keep = (f with { Body = display }).ToBytes();
                    changed = true;
                }
            }
            else if ((mask & AnimBlockInteract) != 0)
            {
                if (cmd is 0x030006 or 0x03000A or 0x03000C or 0x03000D or 0x03000E) keep = null;
                else if (cmd == 0x03000F && f.Body.Length >= 4 && selfUin != 0
                         && System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(f.Body) != selfUin) keep = null;
                else if (cmd == 0x030003 && selfUin != 0 && TrimRoleListToSelf(f, selfUin) is { } trimmed) keep = trimmed;
            }
            if (keep is null || keep.Length != Adf.HeadLen + f.Body.Length) changed = true;
            if (keep is not null) ms.Write(keep, 0, keep.Length);
        }
        // Returning an empty successful recv makes Flash treat a filtered notification as a socket close.
        if (!changed) return false;
        if (ms.Length == 0)
        {
            // 整段都被屏蔽（例如单独一个 0x0B0062）：不能返回 0 字节，否则 Flash 当断线。
            // 补一个「未知命令」的空帧占位：Flash 分发到未知命令会直接忽略，等价于整帧不给。
            var filler = Adf.Create(AnimBlockFillerCmd, frames.Count > 0 ? frames[0].Head.Uin : selfUin, 0, ReadOnlySpan<byte>.Empty);
            var bytes = filler.ToBytes();
            ms.Write(bytes, 0, bytes.Length);
        }
        output = ms.ToArray();
        return true;
    }

    /// <summary>0x030003 角色列表：body[8..9] 人数（u16 BE），从 body[10] 起每人 181 字节、开头 4 字节 uin（同 TryReadSelfVip）。
    /// 只留自己那条；列表里没有自己就留 0 人。返回整帧字节，格式不认识返回 null（原样放行）。</summary>
    private static byte[]? TrimRoleListToSelf(Adf.Frame f, uint selfUin)
    {
        const int Head = 10, Rec = 181;
        var body = f.Body;
        if (body.Length < Head) return null;
        int n = (body[8] << 8) | body[9];
        if (n <= 1 || Head + n * Rec != body.Length) return null;   // 0/1 人不用裁；长度对不上就别动
        int self = -1;
        for (int i = 0; i < n; i++)
            if (System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(body.AsSpan(Head + i * Rec)) == selfUin) { self = i; break; }
        var nb = new byte[Head + (self >= 0 ? Rec : 0)];
        Array.Copy(body, nb, Head);
        nb[8] = 0; nb[9] = (byte)(self >= 0 ? 1 : 0);
        if (self >= 0) Array.Copy(body, Head + self * Rec, nb, Head, Rec);
        return new Adf.Frame(new Adf.Head(f.Head.Version, f.Head.CmdId, f.Head.Uin, f.Head.Serial, 0, (ushort)nb.Length), nb).ToBytes();
    }



    /// <summary>
    /// 把 <see cref="QueueInbound"/> 排队的帧补到入站缓冲末尾（模仿会员·御风术用）；返回新的有效长度。
    /// 只追加、不改原有字节；过期（15 秒）直接丢。
    /// </summary>
    private static int AppendPendingInbound(IntPtr socket, IntPtr buf, int rc, int cap)
    {
        var cur = _current;
        if (cur is null || buf == IntPtr.Zero) return rc;
        var decline = Volatile.Read(ref cur._pendingChallengeDecline);
        if (cur._pendingInbound.IsEmpty && decline?.Socket != socket) return rc;
        if (rc < Adf.HeadLen || !IsAdf(buf, rc) || cur.LastUin == 0)
        {
            CombatDiag($"inbound-queued skip: not-adf rc={rc} uin={cur.LastUin}");
            return rc;
        }
        var data = new byte[rc];
        Marshal.Copy(buf, data, 0, rc);
        if (!CombatModeWire.TryParseAll(data, out var frames))
        {
            CombatDiag($"inbound-queued skip: partial rc={rc}");
            return rc;
        }
        byte verHi = Marshal.ReadByte(buf, 2), verLo = Marshal.ReadByte(buf, 3);   // version 跟服务端帧一致（0x4ADF）
        int total = rc, appended = 0;
        if (decline is not null && decline.Socket == socket)
        {
            bool superseded = Environment.TickCount64 - decline.At > 4000 ||
                frames.Exists(frame => frame.Head.CmdId == CombatCodec.TReqStart);
            if ((superseded || decline.Reply.Length <= cap - total) &&
                ReferenceEquals(Interlocked.CompareExchange(ref cur._pendingChallengeDecline, null, decline), decline) &&
                !superseded)
            {
                decline.Reply[2] = verHi;
                decline.Reply[3] = verLo;
                Marshal.Copy(decline.Reply, 0, buf + total, decline.Reply.Length);
                total += decline.Reply.Length;
                appended++;
            }
        }
        while (cur._pendingInbound.TryDequeue(out var item))
        {
            if (Environment.TickCount64 - item.At > 15000) continue;
            var frame = item.Frame;
            if (total + frame.Length > cap)
            {
                CombatDiag($"inbound-queued skip: cap rc={rc} frame={frame.Length} cap={cap}");
                cur._pendingInbound.Enqueue(item);
                break;
            }
            if (frame.Length > 4) { frame[2] = verHi; frame[3] = verLo; }
            Marshal.Copy(frame, 0, buf + total, frame.Length);
            total += frame.Length;
            appended++;
        }
        if (appended > 0)
            CombatDiag($"inbound-queued appended={appended} rc={rc}->{total} left={cur._pendingInbound.Count}");
        return total;
    }

    /// <summary>
    /// 入站字节的统一改写入口：recv 与 WSARecv（非 overlapped、单缓冲）共用。
    /// 只有缓冲区以 ADF magic 开头才动手；返回改写后的有效长度。
    /// </summary>
    // 排障开关：TIANJI_TAP_PASSIVE=1 时钩子只记账、任何入站改写都不做。
    private static readonly bool PassiveInbound =
        Environment.GetEnvironmentVariable("TIANJI_TAP_PASSIVE") == "1";

    private static int ApplyInbound(IntPtr buf, int rc, string src, out string? emptyStage)
    {
        emptyStage = null;
        var cur = _current;
        if (cur is null || buf == IntPtr.Zero || rc < Adf.HeadLen) return rc;
        if (!IsAdf(buf, rc)) return rc;
        if (PassiveInbound) return rc;

        var before = rc;
        var cmd = BinaryPrimitives.ReverseEndianness(Marshal.ReadInt32(buf + 4));

        // 0x0B05xx（天梯/系别这些只读查询：0514 个人信息、0515 榜单…）一律直通，不进改写链。
        // 11-10 实机对照：改写链全开 → 游戏内「赛季排行」弹"你不在排行榜中"、只有 1 页、底部胜点胜场 0；
        // 改写链全关 → 12 页正常。这条链是按战斗/场景帧写的，这类只读帧不该被碰。
        if ((cmd >> 8) == 0x0B05)
        {
            CombatDiag($"inbound passthrough cmd=0x{cmd:X6} rc={rc}");
            return rc;
        }

        // 剧院切图计时，记录服务端回包。
        if (cmd == 0x030004 && rc >= Adf.HeadLen + 8)
        {
            int bodyLength = (Marshal.ReadByte(buf, 18) << 8) | Marshal.ReadByte(buf, 19);
            var sceneBody = new byte[Math.Min(bodyLength, rc - Adf.HeadLen)];
            Marshal.Copy(buf + Adf.HeadLen, sceneBody, 0, sceneBody.Length);
            ushort scn = LiveProto.SceneOf(sceneBody);
            if (scn != 0)
                Tianji.Core.Diag.TheaterTrace.Reply(scn, false);
            else if (sceneBody.Length >= 4)
                Tianji.Core.Diag.TheaterTrace.Note($"reply rejected/invalid code={BinaryPrimitives.ReadInt32BigEndian(sceneBody)}");
        }
        // 挑战邀请：0x0B0103 body = 05 <挑战者uin 4B> <类型>，记下来给 0x0B0104 的应答用。
        if (cmd == 0x0B0103 && rc >= Adf.HeadLen + 5 &&
            Marshal.ReadByte(buf, Adf.HeadLen - 2) == 0 && Marshal.ReadByte(buf, Adf.HeadLen - 1) == 5)
        {
            uint who = BinaryPrimitives.ReverseEndianness(unchecked((uint)Marshal.ReadInt32(buf, Adf.HeadLen)));
            bool listed = SharedBlacklist.Contains(who);
            bool notify = listed && cur.RejectStallChallenges && !cur.ReplayActive;
            Volatile.Write(ref cur._pendingChallenge, new PendingChallenge(who, notify));
            ChallengeDiag($"invite from={who} type={Marshal.ReadByte(buf, Adf.HeadLen + 4)} shared={listed}");
            if (notify) cur.BlacklistedChallengeDetected?.Invoke(who, false);
        }
        if (rc > Adf.HeadLen && (WireTrace || Interlocked.Read(ref _diagFrames) <= 200000))
        {
            var n = Math.Min(rc, 8192);
            var dump = new byte[n];
            Marshal.Copy(buf, dump, 0, n);
            FrameDiag(WireTrace ? $"R cmd=0x{cmd:X6} len={rc} hex={Convert.ToHexString(dump)}"
                                : $"cmd=0x{cmd:X6} len={rc} hex={Convert.ToHexString(dump)}");
        }

        if (cur.SuppressScene != 0 && Environment.TickCount64 < cur._suppressUntil && rc > Adf.HeadLen)
        {
            var scn = new byte[rc];
            Marshal.Copy(buf, scn, 0, rc);
            if (CombatModeWire.TryDropScene(scn, cur.SuppressScene, out var scnOut) && scnOut.Length <= rc)
            {
                Marshal.Copy(scnOut, 0, buf, scnOut.Length);
                rc = scnOut.Length;
                if (rc == 0) emptyStage = "scene";
                Interlocked.Increment(ref cur.DroppedSceneFrames);
            }
        }

        if (rc > Adf.HeadLen && Environment.TickCount64 < Interlocked.Read(ref cur.RoutineMuteUntil))
        {
            var rb = new byte[rc];
            Marshal.Copy(buf, rb, 0, rc);
            if (TryDropRoutineBattle(rb, out var rbOut, out int nDrop) && rbOut.Length <= rc)
            {
                Marshal.Copy(rbOut, 0, buf, rbOut.Length);
                rc = rbOut.Length;
                if (rc == 0) emptyStage = "routine";
                Interlocked.Add(ref cur.RoutineMutedFrames, nDrop);
                CombatDiag($"routine-mute dropped={nDrop} rc->{rc}");
            }
        }

        if (rc > Adf.HeadLen)
        {
            var cb = new byte[rc];
            Marshal.Copy(buf, cb, 0, rc);
            if (TryHideRecruitChat(cur, cb, out var cbOut) && cbOut.Length <= rc)
            {
                Marshal.Copy(cbOut, 0, buf, cbOut.Length);
                rc = cbOut.Length;
                if (rc == 0) emptyStage = "chat";
            }
        }

        int anim = cur.AnimBlock;
        if (anim != 0 && rc > Adf.HeadLen)
        {
            var ab = new byte[rc];
            Marshal.Copy(buf, ab, 0, rc);
            if (TryAnimBlock(ab, anim, cur.LastUin, out var abOut) && abOut.Length <= rc)
            {
                Marshal.Copy(abOut, 0, buf, abOut.Length);
                rc = abOut.Length;
                if (rc == 0) emptyStage = "animation";
            }
        }

        if (cur.ForceCanCombat is { } mask && rc > Adf.HeadLen)
        {
            var start = new byte[rc];
            Marshal.Copy(buf, start, 0, rc);
            if (CombatModeWire.TryRewriteCanCombat(start, mask, out var startOut) && startOut.Length <= rc)
            {
                Marshal.Copy(startOut, 0, buf, startOut.Length);
                rc = startOut.Length;
            }
        }





        if (cur.ActivityPushStub is { } pushStub && rc >= Adf.HeadLen)
        {
            var push = new byte[rc];
            Marshal.Copy(buf, push, 0, rc);
            if (CombatModeWire.TryReplaceBody(push, CombatModeFilter.QueryActivities, pushStub, out var pushOut)
                && pushOut.Length <= rc)
            {
                Marshal.Copy(pushOut, 0, buf, pushOut.Length);
                rc = pushOut.Length;
            }
        }

        if (cur.ActivityStub is { } stub && rc > Adf.HeadLen)
        {
            var act = new byte[rc];
            Marshal.Copy(buf, act, 0, rc);
            if (CombatModeWire.TryReplaceActivity(act, stub, out var actOut) && actOut.Length <= rc)
            {
                Marshal.Copy(actOut, 0, buf, actOut.Length);
                rc = actOut.Length;
            }
        }

        if (cur.TaskStub is { } tstub && rc > Adf.HeadLen)
        {
            var task = new byte[rc];
            Marshal.Copy(buf, task, 0, rc);
            if (CombatModeWire.TryReplaceTask(task, tstub, out var taskOut) && taskOut.Length <= rc)
            {
                Marshal.Copy(taskOut, 0, buf, taskOut.Length);
                rc = taskOut.Length;
            }
        }

        if (cur.NewsStub is { } nstub && rc > Adf.HeadLen)
        {
            var news = new byte[rc];
            Marshal.Copy(buf, news, 0, rc);
            if (CombatModeWire.TryReplaceBody(news, CombatModeFilter.NewsQuery, nstub, out var newsOut)
                && newsOut.Length <= rc)
            {
                Marshal.Copy(newsOut, 0, buf, newsOut.Length);
                rc = newsOut.Length;
            }
        }



        if (cur.TaskListStub is { } tlstub && rc > Adf.HeadLen)
        {
            var list = new byte[rc];
            Marshal.Copy(buf, list, 0, rc);
            if (CombatModeWire.TryReplaceBody(list, CombatModeFilter.TaskListData, tlstub, out var listOut)
                && listOut.Length <= rc)
            {
                Marshal.Copy(listOut, 0, buf, listOut.Length);
                rc = listOut.Length;
            }
        }

        if (cur.Filter is { Enabled: true } f)
        {
            var data = new byte[rc];
            Marshal.Copy(buf, data, 0, rc);
            if (CombatModeWire.TryFilterIncoming(data, f, out var filtered, out var dropped)
                && filtered.Length <= rc)
            {
                Marshal.Copy(filtered, 0, buf, filtered.Length);
                Interlocked.Add(ref cur.DroppedFrames, dropped);
                rc = filtered.Length;
                if (rc == 0 && data.Length > 0) emptyStage = "mode";
            }
        }


        if (Interlocked.Increment(ref _diagFrames) <= 600)
            CombatDiag($"apply src={src} cmd=0x{cmd:X6} in={before} out={rc} " +
                       $"push={(cur.ActivityPushStub is null ? 0 : 1)} act={(cur.ActivityStub is null ? 0 : 1)} " +
                       $"task={(cur.TaskStub is null ? 0 : 1)} filter={(cur.Filter?.Enabled == true ? 1 : 0)}");

        return rc;
    }

    private static void CombatDiag(string line)
    {
        try
        {
            ClientTraceFiles.Combat($"{DateTime.Now:HH:mm:ss.fff} {line}{Environment.NewLine}");
        }
        catch { }
    }

    /// <summary>超限的日志滚一份 .1（覆盖旧的 .1），别让诊断在关键时刻静默。</summary>
    internal static void RotateLog(string path)
    {
        try
        {
            var bak = path + ".1";
            try { File.Delete(bak); } catch { }
            try { File.Move(path, bak); } catch { }
        }
        catch { }
    }

    /// <summary>
    /// 双向诊断（TIANJI_WIRE_TRACE=1）：跳过入站计数上限 200000，单次接收仍最多记录 8192 字节。
    /// 写入 %TEMP%\tianji_frames.log（R=入站 / S=出站）。默认关，只给诊断用。
    /// </summary>
    private static readonly bool WireTrace =
        Environment.GetEnvironmentVariable("TIANJI_WIRE_TRACE") == "1";

    /// <summary>
    /// 智能保护中的「黑名单避让」，双向检查自由对战邀请。
    /// </summary>
    internal bool RejectStallChallenges { get; set; }

    /// <summary>天梯遇到屏蔽名单里的人时置真：吞掉客户端自己的 0x0B0002（资源就绪），这局就开不起来。</summary>
    internal bool SuppressBattleReady { get; set; }
    internal event Action<uint, bool>? BlacklistedChallengeDetected;

    private sealed record PendingChallenge(uint Uin, bool Notified);
    private PendingChallenge? _pendingChallenge;
    private sealed record LocalChallengeDecline(IntPtr Socket, byte[] Reply, long At);
    private LocalChallengeDecline? _pendingChallengeDecline;

    private static void ChallengeDiag(string line)
    {
        try
        {
            File.AppendAllText(Path.Combine(Path.GetTempPath(), "mx_challenge.log"),
                $"{DateTime.Now:HH:mm:ss.fff} {line}{Environment.NewLine}");
        }
        catch { }
    }

    private static void FrameDiag(string line)
    {
        try
        {
            ClientTraceFiles.Frames($"{DateTime.Now:HH:mm:ss.fff} {line}{Environment.NewLine}");
        }
        catch { }
    }

    private bool ShouldSuppressVirtualMovement(IntPtr socket, ReadOnlySpan<byte> data) =>
        !ReplayActive && socket != IntPtr.Zero && socket == _injectSocket
        && VirtualMovementPolicy.ShouldSuppress(data, _virtualMovementEnabled, LastUin);

    private static int OnSend(IntPtr s, IntPtr buf, int len, int flags)
    {
        if (_origSend == IntPtr.Zero) return -1;
        Interlocked.Exchange(ref _current!._lastIoSend, Environment.TickCount64);
        if (Interlocked.Increment(ref _diagSends) <= 160)
            CombatDiag($"send len={len} peer={PeerOf(s)} head={(len > 0 && buf != IntPtr.Zero ? HeadOf(buf, len) : "-")}");
        var orig = Marshal.GetDelegateForFunctionPointer<SendDelegate>(_origSend);
        var cur = _current;
        var link = cur is { ReplayActive: false } ? Volatile.Read(ref cur._link) : null;
        BattleConnectionTrace.Part part = default;
        if (cur is { VirtualMovementEnabled: true, ReplayActive: false } && flags == 0
            && len >= Adf.HeadLen && len <= Adf.HeadLen + ushort.MaxValue && IsAdf(buf, len))
        {
            try
            {
                if (s == cur._injectSocket
                    && BinaryPrimitives.ReverseEndianness(unchecked((uint)Marshal.ReadInt32(buf, 4)))
                        == VirtualMovementPolicy.MovementCommand)
                {
                    var movement = new byte[len];
                    Marshal.Copy(buf, movement, 0, len);
                    if (cur.ShouldSuppressVirtualMovement(s, movement)) return len;
                }
            }
            catch { NoteError(cur); }
        }
        if (cur is { CustomPlanBossTarget: not null } && buf != IntPtr.Zero && len == Adf.HeadLen + 9)
        {
            try
            {
                var start = new byte[len];
                Marshal.Copy(buf, start, 0, len);
                if (cur.TryRewriteCustomPlanBoss(s, start)) Marshal.Copy(start, 0, buf, len);
            }
            catch { NoteError(cur); }
        }
        // 换宠卡模自愈：必须在 FrameSent 之前（BattleWatcher 按上报的帧扣 PP，要扣到真实出战那只）
        if (cur is { SwapFixEnabled: true, SwapFixState: not null } && len >= Adf.HeadLen && buf != IntPtr.Zero
            && IsAdf(buf, len))
        {
            try
            {
                var fix = new byte[len];
                Marshal.Copy(buf, fix, 0, len);
                if (cur.TrySwapFix(s, fix)) Marshal.Copy(fix, 0, buf, len);   // 等长，直接写回 Flash 的发送缓冲
            }
            catch { }
        }
        if (cur is not null && len >= Adf.HeadLen && buf != IntPtr.Zero
            && IsAdf(buf, len))
        {
            try
            {
                uint cmd = BinaryPrimitives.ReverseEndianness(unchecked((uint)Marshal.ReadInt32(buf, 4)));
                if (cmd == CombatCodec.TReqStart && len == Adf.HeadLen + 9)
                {
                    var request = new byte[len];
                    Marshal.Copy(buf, request, 0, len);
                    if (cur.BlockOutgoingChallenge(s, request)) return len;
                }
                // 游戏的邀请应答是大端 u32（1 接受、2 拒绝）。只改当前帧的应答字段。
                if (cmd == 0x0B0104 && !cur.ReplayActive && len >= Adf.HeadLen + 4 &&
                    Marshal.ReadByte(buf, Adf.HeadLen - 2) == 0 && Marshal.ReadByte(buf, Adf.HeadLen - 1) == 4)
                {
                    var challenge = Interlocked.Exchange(ref cur._pendingChallenge, null);
                    var who = challenge?.Uin ?? 0;
                    if (cur.RejectStallChallenges &&
                        BinaryPrimitives.ReverseEndianness(Marshal.ReadInt32(buf, Adf.HeadLen)) == 1)
                    {
                        bool decline = SharedBlacklist.Contains(who);
                        if (decline)
                        {
                            Marshal.WriteByte(buf, Adf.HeadLen + 3, 2);
                            if (challenge is { Notified: false }) cur.BlacklistedChallengeDetected?.Invoke(who, false);
                        }
                        ChallengeDiag($"invite from={who} shared={decline} -> {(decline ? "拒绝" : "接受")}");
                    }
                }
                if (WireTrace)
                {
                    int n = Math.Min(len, 900);
                    var dump = new byte[n];
                    Marshal.Copy(buf, dump, 0, n);
                    FrameDiag($"S cmd=0x{cmd:X6} len={len} hex={Convert.ToHexString(dump)}");
                }
                // 登录房间是 66 B，目录推荐是 72 B。截在 64 B 会让 TryRead 丢掉整个登录帧。
                int bodyLimit = cmd is LiveProto.CmdLoginRoom or LiveProto.CmdDirRecommend ? 72 : 64;
                var frameLen = Math.Min(len, Adf.HeadLen + bodyLimit);
                var probe = new byte[frameLen];
                Marshal.Copy(buf, probe, 0, frameLen);
                if (link is not null) part = BattleConnectionTrace.Part.Find(probe);
                if (Adf.TryRead(probe, out var headFrame) > 0)
                {
                    // 天梯避开屏蔽名单：吞掉客户端自己的资源就绪帧，这局作废（我们不掉分）。
                    if (headFrame.Head.CmdId == 0x0B0002 && cur.SuppressBattleReady)
                    {
                        ChallengeDiag("suppress 0x0B0002（天梯避开屏蔽名单）");
                        return len;
                    }
                    cur.NoteGameSocket(s, headFrame.Head.Uin);
                    cur._wireVersion = headFrame.Head.Version;      // 学 version
                    if (headFrame.Head.CmdId == LiveProto.CmdChangeScene)
                    {
                        cur._sceneSerial = headFrame.Head.Serial;   // 学切场景用的 serial
                        int magic = 0;
                        while (magic + 1 < len && !(probe[magic] == 0x95 && probe[magic + 1] == 0x27)) magic++;
                        int flen = Adf.HeadLen + headFrame.Head.Length;
                        if (magic + flen <= probe.Length)
                        {
                            var tpl = new byte[flen];
                            Array.Copy(probe, magic, tpl, 0, flen);
                            cur._sceneTemplate = tpl;
                        }
                    }
                    Interlocked.Increment(ref cur.OutFrames);
                    try { cur.FrameSent?.Invoke(headFrame); } catch { }
                    // 诊断：客户端自己吃药/用道具的帧留档（0xB000F 是背包药，0xB0003 type=3 是战斗内嗑药）。
                    // 我们对 0xB000F 的包体布局还没有线上实证，用户手动吃一次药就能抓到真包。
                    if (headFrame.Head.CmdId == 0x0B000F
                        || (headFrame.Head.CmdId == 0x0B0003 && headFrame.Body.Length >= 1 && headFrame.Body[0] == 3))
                    {
                        try
                        {
                            System.IO.File.AppendAllText(
                                System.IO.Path.Combine(System.IO.Path.GetTempPath(), "tianji_battle.log"),
                                $"{DateTime.Now:HH:mm:ss.fff} item-sent cmd=0x{headFrame.Head.CmdId:X6} body={Convert.ToHexString(headFrame.Body)}{Environment.NewLine}");
                        }
                        catch { }
                    }
                    // 免删技能库：客户端要换掉/删掉白名单技能时，直接吞掉 0xB0005。
                    if (headFrame.Head.CmdId == 0x0B0005 && headFrame.Body.Length >= 3)
                    {
                        int oldSkill = (headFrame.Body[1] << 8) | headFrame.Body[2];
                        if (Tianji.Program.Config.IsNonDeletableBlock && NonDeletableStore.Contains(oldSkill))
                        {
                            cur.Notice?.Invoke($"免删库：已拦截换技能 0x{oldSkill:X}");
                            return len;
                        }
                    }
                    NoteRoleListSent(headFrame);
                    if (headFrame.Head.CmdId == LiveProto.CmdChangeScene)
                    {
                        Interlocked.Increment(ref cur.OutScene);
                        if (headFrame.Body.Length >= 4)
                            Tianji.Core.Diag.TheaterTrace.Request(
                                (ushort)((headFrame.Body[0] << 8) | headFrame.Body[1]),
                                (ushort)((headFrame.Body[2] << 8) | headFrame.Body[3]),
                                headFrame.Head.Serial, forged: false, via: "tap");
                        try
                        {
                            System.IO.File.AppendAllText(
                                System.IO.Path.Combine(System.IO.Path.GetTempPath(), "mx_scene.log"),
                                $"{DateTime.Now:HH:mm:ss.fff} send 0x030004 body={headFrame.Head.Length} buf={len} hij={cur.SceneHijackTarget}\n");
                        }
                        catch { }
                    }
                }
            }
            catch { }
        }


        if (cur is not null && cur.SceneHijackTarget != 0 && len > 0 && buf != IntPtr.Zero)
        {
            try
            {
                var data = new byte[len];
                Marshal.Copy(buf, data, 0, len);
                if (SceneHijack.TryRewrite(data, cur.SceneHijackTarget, out var hijacked))
                {
                    Interlocked.Increment(ref cur.Rewritten);
                    return SendAll(orig, s, hijacked, flags);
                }
            }
            catch { NoteError(cur); }
        }

        if (cur is { CombatUpstream: true, Filter: { Enabled: true } f } && len > 0 && buf != IntPtr.Zero)
        {
            try
            {
                var data = new byte[len];
                Marshal.Copy(buf, data, 0, len);
                var r = CombatModeWire.RewriteOutgoing(data, f);
                if (r.Changed)
                {
                    Interlocked.Increment(ref cur.Rewritten);
                    if (r.Notice is not null) cur.Notice?.Invoke(r.Notice);
                    return SendAll(orig, s, r.Bytes, flags);
                }
            }
            catch
            {
                NoteError(cur);
            }
        }
        int result = orig(s, buf, len, flags);
        TraceWrite(link, s, part, result, 0, false);
        return result;
    }

    /// <summary>改写连续失败 20 次就自动关掉，避免把游戏写坏。</summary>
    private static void NoteError(SocketTap? cur)
    {
        if (cur is null) return;
        var n = Interlocked.Increment(ref cur.RewriteErrors);
        if (n == 20 && cur.Filter is { Enabled: true })
        {
            cur.Filter.Enabled = false;
            cur.Notice?.Invoke("对战模式：包改写异常，已自动关闭");
        }
    }

    private static bool SendWsaBytes(IntPtr socket, byte[] data, out uint sent)
    {
        sent = 0;
        if (_origWSASend == IntPtr.Zero) return false;
        var orig = Marshal.GetDelegateForFunctionPointer<WSASendDelegate>(_origWSASend);
        var handle = GCHandle.Alloc(data, GCHandleType.Pinned);
        var wsa = Marshal.AllocHGlobal(Marshal.SizeOf<WSABUF>());
        try
        {
            var one = new WSABUF { len = data.Length, buf = handle.AddrOfPinnedObject() };
            Marshal.StructureToPtr(one, wsa, false);
            return orig(socket, wsa, 1, out sent, 0, IntPtr.Zero, IntPtr.Zero) == 0;
        }
        finally
        {
            Marshal.FreeHGlobal(wsa);
            handle.Free();
        }
    }

    private bool SendOneWsa(byte[] data)
    {
        if (_origWSASend == IntPtr.Zero) return false;
        var orig = Marshal.GetDelegateForFunctionPointer<WSASendDelegate>(_origWSASend);
        var handle = GCHandle.Alloc(data, GCHandleType.Pinned);
        var wsa = Marshal.AllocHGlobal(Marshal.SizeOf<WSABUF>());
        try
        {
            var one = new WSABUF { len = data.Length, buf = handle.AddrOfPinnedObject() };
            Marshal.StructureToPtr(one, wsa, false);
            return orig(_lastSocket, wsa, 1, out _, 0, IntPtr.Zero, IntPtr.Zero) == 0;
        }
        finally
        {
            Marshal.FreeHGlobal(wsa);
            handle.Free();
        }
    }

    private static int SendAll(SendDelegate orig, IntPtr s, byte[] data, int flags)
    {
        var handle = GCHandle.Alloc(data, GCHandleType.Pinned);
        try
        {
            int off = 0;
            while (off < data.Length)
            {
                int rc = orig(s, handle.AddrOfPinnedObject() + off, data.Length - off, flags);
                if (rc <= 0) return off > 0 ? off : rc;
                off += rc;
            }
            return off;
        }
        finally { handle.Free(); }
    }

    private static int OnWSASend(IntPtr s, IntPtr buffers, uint count, out uint bytesSent, uint flags,
        IntPtr overlapped, IntPtr completion)
    {
        if (_origWSASend == IntPtr.Zero) { bytesSent = 0; return -1; }
        var orig = Marshal.GetDelegateForFunctionPointer<WSASendDelegate>(_origWSASend);
        var cur = _current;
        var link = cur is { ReplayActive: false } ? Volatile.Read(ref cur._link) : null;
        BattleConnectionTrace.Part part = default;
        if (cur is not null && overlapped == IntPtr.Zero && count >= 1 && buffers != IntPtr.Zero)
        {
            try
            {
                int total = 0;
                bool movementLayoutValid = flags == 0 && completion == IntPtr.Zero;
                for (uint i = 0; i < count; i++)
                {
                    int length = Marshal.ReadInt32(buffers + (int)(i * 16));
                    if (length < 0) movementLayoutValid = false;
                    total += Math.Max(0, length);
                }
                if (total > 0)
                {
                    var data = new byte[total];
                    int off = 0;
                    for (uint i = 0; i < count; i++)
                    {
                        int l = Math.Max(0, Marshal.ReadInt32(buffers + (int)(i * 16)));
                        var ptr = Marshal.ReadIntPtr(buffers + (int)(i * 16) + 8);
                        if (l > 0 && ptr == IntPtr.Zero) movementLayoutValid = false;
                        if (l > 0 && ptr != IntPtr.Zero) Marshal.Copy(ptr, data, off, l);
                        off += l;
                    }

                    if (movementLayoutValid && cur.ShouldSuppressVirtualMovement(s, data))
                    {
                        bytesSent = (uint)total;
                        return 0;
                    }

                    if (cur.BlockOutgoingChallenge(s, data))
                    {
                        bytesSent = (uint)total;
                        return 0;
                    }

                    // 换宠卡模自愈：同 send 那条路，先改再报 FrameSent；等长，按段写回原 WSABUF。
                    bool rewritten = cur.TryRewriteCustomPlanBoss(s, data);
                    if (rewritten || (cur.SwapFixState is not null && cur.TrySwapFix(s, data)))
                    {
                        int back = 0;
                        for (uint i = 0; i < count; i++)
                        {
                            int l = Math.Max(0, Marshal.ReadInt32(buffers + (int)(i * 16)));
                            var ptr = Marshal.ReadIntPtr(buffers + (int)(i * 16) + 8);
                            if (l > 0 && ptr != IntPtr.Zero) Marshal.Copy(data, back, ptr, l);
                            back += l;
                        }
                    }

                    // Flash 多数帧走 WSASend：出站帧也必须报 FrameSent，
                    // 否则本地扣 PP（BattleWatcher.FrameSent）和回放录制都看不到出招帧。
                    if (link is not null) part = BattleConnectionTrace.Part.Find(data);
                    RaiseSentFrames(cur, data);


                    if (cur.SceneHijackTarget != 0)
                    {
                        Interlocked.Increment(ref cur.HijackTries);
                        // 场景改写：Flash 多数帧走 WSASend，这条路也要接
                        if (SceneHijack.TryRewrite(data, cur.SceneHijackTarget, out var hijScene))
                        {
                            Interlocked.Increment(ref cur.HijackedFrames);
                            if (SendWsaBytes(s, hijScene, out var sentScene)) { bytesSent = sentScene; return 0; }
                        }
                    }

                    if (cur.Filter is { Enabled: true } f)
                    {
                        var r = CombatModeWire.RewriteOutgoing(data, f);
                        if (r.Changed)
                        {
                            Interlocked.Increment(ref cur.Rewritten);
                            if (r.Notice is not null) cur.Notice?.Invoke(r.Notice);

                            var handle = GCHandle.Alloc(r.Bytes, GCHandleType.Pinned);
                            var wsa = Marshal.AllocHGlobal(Marshal.SizeOf<WSABUF>());
                            try
                            {
                                var one = new WSABUF { len = r.Bytes.Length, buf = handle.AddrOfPinnedObject() };
                                Marshal.StructureToPtr(one, wsa, false);
                                var actual = link is null ? default : BattleConnectionTrace.Part.Find(r.Bytes);
                                int rewrittenResult = orig(s, wsa, 1, out bytesSent, flags, overlapped, completion);
                                TraceWrite(link, s, actual, rewrittenResult, bytesSent, true);
                                return rewrittenResult;
                            }
                            finally
                            {
                                Marshal.FreeHGlobal(wsa);
                                handle.Free();
                            }
                        }
                    }
                }
            }
            catch
            {
                NoteError(cur);
            }
        }
        int result = orig(s, buffers, count, out bytesSent, flags, overlapped, completion);
        TraceWrite(link, s, part, result, bytesSent, true);
        return result;
    }

    private bool BlockOutgoingChallenge(IntPtr socket, ReadOnlySpan<byte> data)
    {
        // 游戏主动邀请使用单独的 P_ReqStart，PVP=3，带目标 QQ，catchTime=0。
        if (data.Length != Adf.HeadLen + 9 || Adf.TryRead(data, out var frame) != data.Length ||
            frame.Head.CmdId != CombatCodec.TReqStart || frame.Body.Length != 9)
            return false;

        var previous = Volatile.Read(ref _pendingChallengeDecline);
        if (previous?.Socket == socket)
            Interlocked.CompareExchange(ref _pendingChallengeDecline, null, previous);
        if (!RejectStallChallenges || ReplayActive || frame.Body[0] != 3 ||
            BinaryPrimitives.ReadUInt32BigEndian(frame.Body.AsSpan(5)) != 0)
            return false;

        uint who = BinaryPrimitives.ReadUInt32BigEndian(frame.Body.AsSpan(1));
        if (who == frame.Head.Uin || !SharedBlacklist.Contains(who)) return false;
        // 只给当前连接上的本机 Flash 关闭等待框。取消结果随下一次正常入站交付。
        var body = new CombatWriter().I32(-1).Str("对方在天机屏蔽名单内，邀请已取消。").ToArray();
        var reply = Adf.Create(CombatCodec.TReqStart, frame.Head.Uin, frame.Head.Serial, body, 0x4ADF);
        Volatile.Write(ref _pendingChallengeDecline, new LocalChallengeDecline(socket, reply.ToBytes(), Environment.TickCount64));
        ChallengeDiag($"outgoing invite to={who} shared=True -> 本机拦截");
        try { BlacklistedChallengeDetected?.Invoke(who, true); } catch { }
        return true;
    }

    private bool TryRewriteCustomPlanBoss(IntPtr socket, byte[] data)
    {
        var target = CustomPlanBossTarget;
        if (target is null || ReplayActive || socket != _injectSocket || data.Length != Adf.HeadLen + 9 ||
            Adf.TryRead(data, out var frame) != data.Length || frame.Head.CmdId != CombatCodec.TReqStart ||
            frame.Head.CheckSum != 0 || !CustomPlanWire.IsSkyDragonStart(frame.Body))
            return false;
        uint boss = target(frame.Head.Uin);
        if (boss == 0 || boss == CustomPlanWire.SkyDragonBoss) return false;
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(Adf.HeadLen + 1, 4), boss);
        return true;
    }

    /// <summary>
    /// 一次 WSASend 里可能有多帧（也可能前面带 tgw 前缀）：按 magic 扫描，逐帧报 FrameSent。
    /// 只读缓冲，不改内容；解析不了就停，绝不因为上报失败影响发送。
    /// </summary>
    /// <summary>客户端自己发 0x030003（新场景已建好），供剧院切图计时。</summary>
    private static void NoteRoleListSent(Adf.Frame f)
    {
        if (f.Head.CmdId != LiveProto.CmdRoleList || f.Body.Length < 2) return;
        Tianji.Core.Diag.TheaterTrace.RoleList((ushort)((f.Body[0] << 8) | f.Body[1]));
    }

    private static void RaiseSentFrames(SocketTap cur, byte[] data)
    {
        foreach (var frame in Adf.SplitFrames(data))
        {
            Interlocked.Increment(ref cur.OutFrames);
            NoteRoleListSent(frame);
            try { cur.FrameSent?.Invoke(frame); } catch { }
        }
    }

    private bool Capture(IntPtr socket, IntPtr buffers, uint count, uint bytes)
    {
        uint left = bytes;
        bool ready = false;
        for (uint i = 0; i < count && left > 0; i++)
        {
            var len = (uint)Marshal.ReadInt32(buffers + (int)(i * 16));
            var ptr = Marshal.ReadIntPtr(buffers + (int)(i * 16) + 8);
            if (len == 0 || ptr == IntPtr.Zero) continue;
            var take = Math.Min(len, left);
            ready |= Feed(socket, ptr, (int)take);
            left -= take;
        }
        return ready;
    }

    private bool Feed(IntPtr socket, IntPtr buf, int len)
    {
        var data = new byte[len];
        Marshal.Copy(buf, data, 0, len);
        Interlocked.Add(ref _bytes, len);

        if (!_streams.TryGetValue(socket, out var stream))
        {
            stream = new AdfStream();
            _streams[socket] = stream;
        }
        var parsed = stream.Push(data);
        bool ready = false;
        var trace = TraceFor(socket);
        if (parsed.Count == 0) trace?.Parsed(0, stream.BufferedBytes, stream.Resyncs, Environment.TickCount64);
        if (parsed.Count > 0) NoteGameSocket(socket, parsed[0].Head.Uin);
        foreach (var f in parsed)
        {
            ready |= f.Head.CmdId == CombatCodec.TReqAllMvend;
            trace?.Parsed(f.Head.CmdId, stream.BufferedBytes, stream.Resyncs, Environment.TickCount64);
            Interlocked.Increment(ref _frames);
            try { Frame?.Invoke(f); }
            catch
            {
                // 一帧的观察器异常不应跳过同一次读取中的后续帧和入站处理。
                trace?.CaptureFailed();
            }
            try { FrameFrom?.Invoke(socket, f); } catch { }
            if (f.Head.CmdId == CombatCodec.TReqStart) trace = TraceFor(socket);
        }
        return ready;
    }

    /// <summary>取一个已 connect（或正在 connect）的 socket 的本地端口。</summary>
    private static int LocalPort(IntPtr s)
    {
        int channelPort = ChannelLocalPort(s);
        if (channelPort != 0) return channelPort;
        try
        {
            var buf = new byte[28];
            int len = buf.Length;
            if (getsockname(s, buf, ref len) != 0 || len < 8 || buf[0] != 2) return 0;
            return (buf[2] << 8) | buf[3];
        }
        catch { return 0; }
    }

    public void Dispose()
    {
        CaptureConnection("dispose", close: true);
        DisposeInProcessChannel();
        _current = null;
    }
}
