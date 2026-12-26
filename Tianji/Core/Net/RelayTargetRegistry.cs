using System.Collections.Concurrent;
using System.Net;

namespace Tianji.Core.Net;

/// <summary>
/// 「这条 loopback 连接原本要连哪」——connect 钩子和本地中继在同进程里传这个信息。
///
/// 早先走的是 6 字节 preamble（<see cref="AdfRelay.BuildPreamble"/>）：connect 改成 127.0.0.1 之后
/// 还要**等 socket 可写**再把原始地址写进去。Flash 的 socket 是非阻塞的，connect 一律返回
/// WSAEWOULDBLOCK，这一步就卡在等可写上（10-27 的日志「relay connect not writable」），
/// 一旦没等到，preamble 丢了 → relay 干等 5 秒把连接关掉。
///
/// 现在改成登记表：钩子侧 connect 之后立刻 getsockname 拿本地端口，登记「端口 → 原始目标」；
/// relay 侧 accept 之后用 <c>RemoteEndPoint.Port</c> 查同一张表。同一进程、纯内存，没有字节要抢跑。
///
/// 一次登记只被消费一次（<see cref="Resolve"/> 用 TryRemove），避免端口复用拿到上一条连接的旧目标。
/// </summary>
public static class RelayTargetRegistry
{
    private sealed record Entry(IPEndPoint Target, long ExpireAt);

    private static readonly ConcurrentDictionary<int, Entry> Map = new();

    private static long _registered, _resolved, _missed, _expired;

    public static long Registered => Interlocked.Read(ref _registered);
    public static long Resolved => Interlocked.Read(ref _resolved);
    public static long Missed => Interlocked.Read(ref _missed);
    public static long Expired => Interlocked.Read(ref _expired);
    public static int Count => Map.Count;

    /// <summary>登记的默认寿命：connect 失败（没有会话进来）时条目自然过期。</summary>
    public const int DefaultTtlMs = 10_000;

    /// <summary>钩子侧：本地端口 → 原本要连的地址。</summary>
    public static void Register(int clientPort, IPEndPoint target, int ttlMs = DefaultTtlMs)
    {
        if (clientPort <= 0 || clientPort > 65535 || target is null) return;
        Map[clientPort] = new Entry(target, Environment.TickCount64 + Math.Max(1000, ttlMs));
        Interlocked.Increment(ref _registered);
    }

    /// <summary>relay 侧：按客户端端点取原始目标，取到即删除（消费一次）。</summary>
    public static IPEndPoint? Resolve(IPEndPoint client)
    {
        if (client is null) return null;
        if (!Map.TryRemove(client.Port, out var entry))
        {
            Interlocked.Increment(ref _missed);
            return null;
        }
        if (entry.ExpireAt < Environment.TickCount64)
        {
            Interlocked.Increment(ref _expired);
            Interlocked.Increment(ref _missed);
            return null;
        }
        Interlocked.Increment(ref _resolved);
        return entry.Target;
    }

    /// <summary>会话结束时清掉（正常情况下 Resolve 已经消费掉，这里只是兜底）。</summary>
    public static void Forget(int clientPort)
    {
        if (clientPort > 0) Map.TryRemove(clientPort, out _);
    }

    /// <summary>清空（单测用）。</summary>
    public static void Clear()
    {
        Map.Clear();
        Interlocked.Exchange(ref _registered, 0);
        Interlocked.Exchange(ref _resolved, 0);
        Interlocked.Exchange(ref _missed, 0);
        Interlocked.Exchange(ref _expired, 0);
    }

    /// <summary>诊断行（状态栏/日志用）。</summary>
    public static string Diag => $"reg={Registered} hit={Resolved} miss={Missed} exp={Expired} live={Count}";
}
