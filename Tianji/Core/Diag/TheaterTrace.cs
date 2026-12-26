using System.Diagnostics;

namespace Tianji.Core.Diag;

/// <summary>
/// 剧院免时「秒切」的三段计时（任务书 docs/TASK_THEATER_INSTANT_20261031.md §3 M0）：
///
///   点击 → 发 0x030004（切场景请求） → 收到 0x030004 回包 → 客户端发 0x030003（场景建好）
///
/// 全部写 %TEMP%\tianji_battle.log，一行一个事件；`dt_*` 都是相对**点击**的毫秒。
/// 判断「秒切」看最后一行 `theater rolelist` 的 `dt_click`：
///   ≤ 300ms = 达标（其中 220~241ms 是 Flash 自己建场景，我们够不到）；
///   400ms 以上说明还在等服务端回包（没开中继/没伪造成功）。
///
/// 只在切场景时写几行，socket 线程上一次性 AppendAllText，代价可忽略。
/// </summary>
public static class TheaterTrace
{
    private static readonly object Gate = new();
    private static long _clickAt, _reqAt, _replyAt;

    /// <summary>用户点「剧院免时」/程序自己发起跳转：计时起点。</summary>
    public static void Click(string why = "click")
    {
        lock (Gate)
        {
            _clickAt = Stopwatch.GetTimestamp();
            _reqAt = 0;
            _replyAt = 0;
        }
        Line("theater " + why);
    }

    private static double Ms(long from)
    {
        if (from == 0) return -1;
        return Stopwatch.GetElapsedTime(from).TotalMilliseconds;
    }

    private static string F(double v) => v < 0 ? "-" : v.ToString("0.0");

    /// <summary>客户端发出 0x030004（整条链路的第一段）。</summary>
    public static void Request(ushort from, ushort to, uint serial, bool forged, string via)
    {
        long now = Stopwatch.GetTimestamp();
        double dt;
        lock (Gate)
        {
            _reqAt = now;
            dt = Ms(_clickAt);
        }
        Line($"theater request from={from} to={to} ser=0x{serial:X} forge={(forged ? 1 : 0)} via={via} dt_click={F(dt)}");
    }

    /// <summary>客户端收到 0x030004 回包（伪造的那条或服务端真回包）。</summary>
    public static void Reply(ushort scene, bool forged)
    {
        long now = Stopwatch.GetTimestamp();
        double dtClick, dtReq;
        lock (Gate)
        {
            _replyAt = now;
            dtClick = Ms(_clickAt);
            dtReq = Ms(_reqAt);
        }
        Line($"theater reply scene={scene} forge={(forged ? 1 : 0)} dt_click={F(dtClick)} dt_req={F(dtReq)}");
    }

    /// <summary>客户端自己发 0x030003（= 新场景建好了，画面这一拍就该换）。</summary>
    public static void RoleList(ushort scene)
    {
        double dtClick, dtReq, dtReply;
        lock (Gate)
        {
            dtClick = Ms(_clickAt);
            dtReq = Ms(_reqAt);
            dtReply = Ms(_replyAt);
        }
        Line($"theater rolelist scene={scene} dt_click={F(dtClick)} dt_req={F(dtReq)} dt_reply={F(dtReply)}");
    }

    /// <summary>中继吞掉服务端真回包（只记一行，便于核对 serial 配对）。</summary>
    public static void Swallow(ushort scene, uint code, string kind)
    {
        double dtReq;
        lock (Gate) dtReq = Ms(_reqAt);
        Line($"theater swallow scene={scene} code={code} kind={kind} dt_req={F(dtReq)}");
    }

    /// <summary>其它诊断（中继启动、跳转被延后等）。</summary>
    public static void Note(string line) => Line("theater " + line);

    public static void Line(string line)
    {
        try
        {
            lock (Gate)
            {
                var path = Path.Combine(Path.GetTempPath(), "tianji_battle.log");
                var info = new FileInfo(path);
                if (info.Exists && info.Length > 4 * 1024 * 1024)
                {
                    var bak = path + ".1";
                    try { File.Delete(bak); } catch { }
                    try { File.Move(path, bak); } catch { }
                }
                File.AppendAllText(path, $"{DateTime.Now:HH:mm:ss.fff} {line}{Environment.NewLine}");
            }
        }
        catch { }
    }
}

