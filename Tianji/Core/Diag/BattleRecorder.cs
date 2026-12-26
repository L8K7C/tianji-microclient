using System.Text;
using System.Text.Json;
using Tianji.Core.Behavior;
using Tianji.Core.Replay;

namespace Tianji.Core.Diag;

/// <summary>
/// 对局回放录制：战斗期间把收发帧（0x0B00xx）写成本机 JSONL。
/// 已同意回影协议的账号可在结算后上传可回放的帧。
///
/// 2026-10-30：改成**后台写盘**。以前每一帧都在 Flash 的 socket 钩子线程上
/// <c>JsonSerializer.Serialize + File.AppendAllText</c>，战斗中等于给收包路径加了几十微秒到几毫秒的抖动。
/// 现在 Frame() 只做一次入队（满队列直接丢，绝不阻塞），格式化/写盘/刷盘全在后台线程。
/// </summary>
public static class BattleRecorder
{
    private readonly record struct Entry(int Ts, bool Sent, uint Cmd, uint Uin, uint Serial, byte[]? Body,
        string Source, int Segment, bool? Voluntary);

    private const int QueueCapacity = 4096;

    private static readonly object Gate = new();
    private sealed record Session(string Path, uint Account, long StartTick, SharedDataPermit? Permit,
        ReplayWriteSession<Entry> Writer, ReplaySource Source)
    {
        internal string? PendingSource;
        internal bool SawFirstFrame, StartsWithBattle;
        internal Entry? Opening;
    }
    private static Session? _session;
    private static string _declared = ReplaySource.Parse(Environment.GetCommandLineArgs());
    internal static string DeclaredSource
    {
        get { lock (Gate) return _session?.PendingSource ?? _session?.Source.Current ?? _declared; }
        set
        {
            lock (Gate)
            {
                _declared = value is "human" or "auto" ? value : "unknown";
                if (_session is { } active) active.PendingSource = _declared;
            }
        }
    }
    private static long _lastDropped;

    public static bool Recording { get { lock (Gate) return _session?.Writer.Accepting == true; } }
    public static string? CurrentPath { get { lock (Gate) return _session?.Path; } }

    /// <summary>因为队列满被丢掉的帧数（诊断：非 0 说明写盘跟不上，回放会缺帧）。</summary>
    public static long Dropped { get { lock (Gate) return _session?.Writer.Dropped ?? _lastDropped; } }

    public static string RootDir => RecordingStorage.Current.ReplayDirectory;

    /// <summary>还没开始录就开录（开战帧本身也要落盘，否则回放里没有 talents）。</summary>
    public static void EnsureStarted(string tag, uint uin, bool allowUpload = true)
    {
        Start(tag, uin, allowUpload);
    }

    public static void Start(string tag, uint uin, bool allowUpload = true)
        => StartCore(tag, uin, allowUpload, false);

    private static void StartCore(string tag, uint uin, bool allowUpload, bool routine)
    {
        lock (Gate)
        {
            if (uin == 0) return;
            OnAccountChanged(uin);
            if (_session is not null) return;
            try
            {
                var started = DateTimeOffset.Now;
                var dir = Path.Combine(ReplayLibrary.AccountDirectory(RootDir, uin), started.ToString("yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture));
                var name = started.ToString("HHmmss") + "-" + Safe(tag) + "-" + Guid.NewGuid().ToString("N")[..6] + ".jsonl";
                string path = Path.Combine(dir, name);
                var permit = allowUpload ? SharedDataConsent.Capture(Program.Config, uin, SharedDataAccess.ReplayUpload) : null;
                var source = new ReplaySource(routine ? "auto" : _declared);
                var writer = new ReplayWriteSession<Entry>(QueueCapacity,
                    () => OpenWriter(dir, path + ".tmp"), () => Header(started, tag, source.Initial),
                    Serialize, WriterEnded, () => source.Publish(path));
                _session = new(path, uin, Environment.TickCount64, permit, writer, source);
                _lastDropped = 0;
                writer.Start(); // 首帧可以立即排队；worker初始化文件期间不阻塞收包线程。
            }
            catch
            {
                _session = null;
            }
        }
    }

    internal static void OnAccountChanged(uint account)
    {
        lock (Gate)
        {
            if (_session is { } previous && previous.Account != account) FinishLocalOnlyLocked();
        }
    }

    /// <summary>换房、重登或场景中断没有终局结算。旧文件由原写线程排空，不等待、不上传。</summary>
    internal static void Interrupt()
    {
        lock (Gate) FinishLocalOnlyLocked();
    }

    private static void FinishLocalOnlyLocked()
    {
        if (_session is not { } previous) return;
        _session = null;
        _lastDropped = previous.Writer.Dropped;
        previous.Writer.Complete();
    }

    /// <summary>只由实战完整开局调用。旧局漏收终局时，同号新局也要重新判断录制范围和上传许可。</summary>
    internal static void BeginLiveBattle(uint account, uint frameAccount, uint serial, byte[] body,
        bool alreadyInBattle, bool record, bool allowUpload, bool routine = false)
    {
        lock (Gate)
        {
            // 同局同一开场回包重复到达，不重复写首帧，也不切文件。
            if (record && alreadyInBattle && _session is { Opening: Entry first } current && current.Account == account &&
                first.Uin == frameAccount && first.Serial == serial && first.Body is { } prior &&
                prior.AsSpan().SequenceEqual(body)) return;

            FinishLocalOnlyLocked();
            if (!record || account == 0) return;
            // 在同一把锁内完成开录和首帧入队，其他收发回调不能抢在开战帧之前。
            StartCore("battle", account, allowUpload, routine);
            Frame(0x0B0001, body, false, frameAccount, serial);
        }
    }

    private static TextWriter OpenWriter(string dir, string path)
    {
        Directory.CreateDirectory(dir);
        return new StreamWriter(new FileStream(path, FileMode.CreateNew, FileAccess.Write), new UTF8Encoding(false));
    }

    private static string Header(DateTimeOffset started, string tag, string source) => JsonSerializer.Serialize(new
    {
        t = "meta", at = started.ToString("O"), tag, source, captureVersion = 2,
        ver = typeof(BattleRecorder).Assembly.GetName().Version?.ToString(), device = TianjiLicense.DeviceId(),
    });

    private static string Serialize(Entry e) => JsonSerializer.Serialize(new
    {
        ts = e.Ts, dir = e.Sent ? "s" : "r", cmd = "0x" + e.Cmd.ToString("X6"), uin = e.Uin,
        source = e.Source, segment = e.Segment, voluntary = e.Voluntary,
        serial = e.Serial, hex = e.Body is null ? "" : Convert.ToHexString(e.Body),
    });

    private static void WriterEnded(ReplayWriteSession<Entry> writer)
    {
        lock (Gate)
        {
            if (!ReferenceEquals(_session?.Writer, writer)) return;
            _lastDropped = writer.Dropped;
            _session = null; // 只清本会话；旧worker失败/收尾不能清掉后来开录的新场。
        }
    }

    public static void Frame(uint cmd, byte[]? body, bool sent, uint uin = 0, uint serial = 0, bool? voluntary = null)
    {
        lock (Gate)
        {
            var session = _session;
            if (session is null) return;
            if (cmd < 0x0B0000 || cmd > 0x0B0FFF) return;   // 只留战斗相关
            int elapsed = (int)Math.Min(Environment.TickCount64 - session.StartTick, int.MaxValue);
            if (session.PendingSource is { } change)
            {
                session.Source.Declare(change);
                session.PendingSource = null;
            }
            var e = new Entry(elapsed, sent, cmd, uin, serial, body, session.Source.Current, session.Source.Segment, voluntary);
            // 满就丢：宁可回放缺帧，也不能让 socket 线程等 IO。
            if (session.Writer.TryEnqueue(e) && !session.SawFirstFrame)
            {
                session.SawFirstFrame = true;
                session.StartsWithBattle = ReplayStartFrame.IsIncomingSuccess(cmd, body ?? Array.Empty<byte>(), sent);
                if (session.StartsWithBattle) session.Opening = e;
            }
        }
    }

    /// <summary>结束录制：把队列写完（后台线程），再上传服务端（失败也保留本地文件）。</summary>
    public static async Task StopAndUploadAsync()
    {
        Session? session;
        lock (Gate)
        {
            session = _session;
            _session = null;
            if (session is not null) _lastDropped = session.Writer.Dropped;
        }
        if (session is null) return;
        bool complete;
        try
        {
            complete = await session.Writer.CompleteWithinAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        }
        catch { return; }
        // 超时、缺帧、写入或关闭失败都只保留本机文件，不能上传尚未完整关闭的半文件。
        if (!complete || !session.StartsWithBattle || session.Permit is null) return;
        try { await ReplayUploader.UploadAsync(session.Path, session.Permit).ConfigureAwait(false); } catch { }
    }

    private static string Safe(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var ch in s)
            sb.Append(char.IsLetterOrDigit(ch) || ch is '-' or '_' ? ch : '_');
        return sb.ToString();
    }
}
