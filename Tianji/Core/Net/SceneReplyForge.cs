using System.Buffers.Binary;
using Tianji.Core.Diag;

namespace Tianji.Core.Net;

/// <summary>
/// 剧院「秒切」：在本地中继（<see cref="AdfRelay"/>）上给 0x030004 抢一条本地回包。
///
/// 切场景不用等服务端。我们照同样的三招做，只做最小的一条：
///
///   上行 0x030004（客户端请求切场景）
///     ├─ 原帧照常转发给服务端（会话合法，服务端照旧记账）
///     └─ 立刻给客户端回一条 code=0 的成功回包 → Flash 这一拍就开始建场景
///   下行 0x030004（服务端真回包，晚 40~150ms 到）
///     └─ serial 配对命中 → 吞掉，避免切两次场景
///
/// 实测（%TEMP%\tianji_frames.log，1.0.120）：客户端收到 0x030004 回包 → 发 0x030003 是 220~241ms，
/// 这段是 Flash 自己建场景，动不了；能省的就是「等服务端回包」那一段 RTT。
///
/// 回包模板取最近一次**真实**的同场景成功回包（byte 级复用，只改 scene/ver/uin），
/// 并落盘到 %APPDATA%\Tianji\theater_reply.bin —— 这样连本次登录的第一次跳转也不用等真实回包。
///
/// 红线：只在「目标 = 剧院 144 且剧院免时开着、且本地不在战斗」时伪造；战斗里一帧都不造。
/// </summary>
public sealed class SceneReplyForge
{
    public const uint CmdChangeScene = 0x030004;

    /// <summary>成功回包 body 固定长度：code(4) + msgLen(2) + scene(2) + ver(2) + RoleData(181)。</summary>
    public const int ReplyBodyLen = 191;

    /// <summary>回包体里自己那条 RoleData 的下标（头 4 字节是自己的 uin）。</summary>
    public const int RoleDataOffset = 10;

    /// <summary>剧院场景号（<c>GameForm.TheaterSceneId</c>）；模板落盘按这个场景记。</summary>
    public const ushort TheaterScene = 144;

    /// <summary>伪造回包后等真回包来吞的上限。</summary>
    public const int SwallowTtlMs = 5000;

    private sealed record CachedReply(byte[] Body, ushort Scene, ushort Version);

    private sealed record Pending(uint Serial, ushort Scene, long ExpireAt);

    private readonly object _gate = new();
    private readonly Dictionary<ushort, CachedReply> _byScene = new();
    private CachedReply? _last;
    private readonly List<Pending> _pending = new();
    private readonly string? _persistPath;

    private ushort _serverScene;      // 服务端确认过的场景（拒绝时用来把客户端拉回去）
    private bool _persistTried;
    private long _lastForgeAt;
    private ushort _lastForgeScene;

    public SceneReplyForge(string? persistPath = null)
    {
        _persistPath = persistPath;
        if (!string.IsNullOrEmpty(persistPath)) Load(persistPath!);
    }

    /// <summary>剧院免时开着 + 目标场景（0 = 关）。</summary>
    public bool Enabled { get; set; }

    public ushort TargetScene { get; set; } = TheaterScene;

    /// <summary>本地在战斗里就不伪造（红线：战斗中不造任何帧）。</summary>
    public Func<bool>? InBattle { get; set; }

    private long _forged, _swallowed, _rejected, _skipped;

    /// <summary>
    /// 「这个 from 场景跳剧院，服务端认不认」—— 只伪造**服务端已经接受过**的跳转。
    ///
    /// 1.0.122 真机教训（植物园遗址 26 → 144）：服务端回 code=-8 拒绝，可我们已经先给客户端回了成功，
    /// 客户端于是去建 144、再被纠偏回 26，来回重载场景，看着就是「一直加载进不去」。
    /// 现在第一次（没记录）一律走真回包，拿到 code 之后才决定以后能不能抢跑。
    /// </summary>
    private readonly Dictionary<ushort, (bool Ok, long At)> _verdict = new();

    /// <summary>服务端接受过的记忆时长。</summary>
    public const int AcceptedTtlMs = 30 * 60 * 1000;

    /// <summary>服务端拒绝过的记忆时长（这段时间内不再伪造这条路线）。</summary>
    public const int RefusedTtlMs = 10 * 60 * 1000;

    private ushort _pendingFrom;      // 最近一条「目标=剧院」请求的 from（等回包配对）
    private long _pendingAt;

    /// <summary>服务端拒绝了「from 场景 → 剧院」（socket 线程触发；主窗据此提示用户）。</summary>
    public Action<ushort, uint>? Refused;

    public long Forged => Interlocked.Read(ref _forged);
    public long Swallowed => Interlocked.Read(ref _swallowed);
    public long Rejected => Interlocked.Read(ref _rejected);
    public long Skipped => Interlocked.Read(ref _skipped);

    /// <summary>最近一次说明（状态栏/日志用）。</summary>
    public string LastNote { get; private set; } = "";

    public bool HasTemplate
    {
        get { lock (_gate) return _last is not null || _byScene.Count > 0; }
    }

    public bool HasTemplateFor(ushort scene)
    {
        lock (_gate) return _byScene.ContainsKey(scene);
    }

    public string Diag
    {
        get
        {
            lock (_gate)
                return $"forge={(Enabled ? 1 : 0)} tpl={_byScene.Count} ok={_verdict.Count(kv => kv.Value.Ok)} no={_verdict.Count(kv => !kv.Value.Ok)} forged={Forged} swallow={Swallowed} rej={Rejected} skip={Skipped}";
        }
    }

    // ── 中继规则入口 ────────────────────────────────────────────────────────

    /// <summary>上行帧：命中「客户端请求切到剧院」就造一条回包给客户端（原帧照旧转发）。</summary>
    public RelayDecision? OnClientFrame(Adf.Frame f)
    {
        if (f.Head.CmdId != CmdChangeScene) return null;
        if (!TryReadRequest(f, out var from, out var to)) return null;

        bool toTheater = TargetScene != 0 && to == TargetScene;
        if (toTheater)
        {
            lock (_gate)
            {
                _pendingFrom = from;                 // 回包不带 from，靠这条配对
                _pendingAt = Environment.TickCount64;
            }
        }

        string? why = null;
        Adf.Frame? reply = null;
        if (!Enabled || TargetScene == 0) why = "off";
        else if (!toTheater) why = "not-theater";
        else if (InBattle?.Invoke() == true) why = "in-battle";
        else if (!ForgeAllowed(from, out why)) { }                // why = not-verified-yet / server-refused-before
        else if (!TryBuildReply(f, to, out reply, out why)) { }   // why 由 TryBuildReply 填（no-template）

        if (why is not null || reply is null)
        {
            Interlocked.Increment(ref _skipped);
            LastNote = why ?? "no-template";
            TheaterTrace.Request(from, to, f.Head.Serial, forged: false, via: "relay:" + LastNote);
            return null;      // 放行：走真实回包
        }

        lock (_gate)
        {
            _pending.Add(new Pending(f.Head.Serial, to, Environment.TickCount64 + SwallowTtlMs));
            _lastForgeAt = Environment.TickCount64;
            _lastForgeScene = to;
        }
        Interlocked.Increment(ref _forged);
        LastNote = "forged";
        TheaterTrace.Request(from, to, f.Head.Serial, forged: true, via: "relay");
        return RelayDecision.ForwardWithClient(reply.Value);
    }

    /// <summary>下行帧：缓存真实成功回包当模板；配对命中伪造过的 serial 就吞掉。</summary>
    public RelayDecision? OnServerFrame(Adf.Frame f)
    {
        if (f.Head.CmdId != CmdChangeScene) return null;
        var body = f.Body;
        if (body.Length < RoleDataOffset) return null;

        uint code = BinaryPrimitives.ReadUInt32BigEndian(body);
        ushort scene = BinaryPrimitives.ReadUInt16BigEndian(body.AsSpan(6));
        ushort ver = BinaryPrimitives.ReadUInt16BigEndian(body.AsSpan(8));

        if (code == 0 && body.Length == ReplyBodyLen) Remember(f, scene, ver);
        if (code == 0 && scene != 0) _serverScene = scene;
        RecordVerdict(code);

        Pending? hit = null;
        lock (_gate)
        {
            var now = Environment.TickCount64;
            _pending.RemoveAll(p => p.ExpireAt < now);
            int idx = f.Head.Serial != 0 ? _pending.FindIndex(p => p.Serial == f.Head.Serial) : -1;
            if (idx < 0 && _pending.Count > 0) idx = 0;     // serial 对不上（服务端换了序号）也按先来后到配
            if (idx >= 0) { hit = _pending[idx]; _pending.RemoveAt(idx); }
        }
        if (hit is null) return null;                        // 没伪造过这一条：真实回包照发

        Interlocked.Increment(ref _swallowed);
        if (code != 0)
        {
            Interlocked.Increment(ref _rejected);
            TheaterTrace.Swallow(scene, code, "rejected");
            LastNote = $"server-rejected code={code}";
            var fix = BuildCorrection(f.Head, hit.Serial);
            return fix is null ? RelayDecision.Drop : RelayDecision.Replace(fix.Value);
        }

        TheaterTrace.Swallow(scene, code, "ok");
        return RelayDecision.Drop;
    }

    /// <summary>客户端收包侧判定：这一条 0x030004 是不是我们刚伪造的那条（日志标 forge=1 用）。</summary>
    public bool IsRecentForge(ushort scene)
    {
        lock (_gate) return _lastForgeScene == scene && Environment.TickCount64 - _lastForgeAt < 2000;
    }

    /// <summary>能不能伪造这条「from → 剧院」：只有服务端接受过的才放行。</summary>
    private bool ForgeAllowed(ushort from, out string? why)
    {
        lock (_gate)
        {
            if (_verdict.TryGetValue(from, out var v))
            {
                long age = Environment.TickCount64 - v.At;
                if (v.Ok && age < AcceptedTtlMs) { why = null; return true; }
                if (!v.Ok && age < RefusedTtlMs) { why = "server-refused-before"; return false; }
                _verdict.Remove(from);
            }
        }
        why = "not-verified-yet";
        return false;
    }

    /// <summary>把这条 0x030004 回包的成败记到「最近一条剧院请求的 from」上。</summary>
    private void RecordVerdict(uint code)
    {
        ushort from;
        lock (_gate)
        {
            from = _pendingFrom;
            if (from == 0 || Environment.TickCount64 - _pendingAt > 5000) return;
            _pendingFrom = 0;
        }
        bool ok = code == 0;
        lock (_gate) _verdict[from] = (ok, Environment.TickCount64);
        if (!ok)
        {
            LastNote = $"server-refused from={from} code={code}";
            try { Refused?.Invoke(from, code); } catch { }
        }
    }

    /// <summary>这条 from 场景的结论（0 = 没记录 / 1 = 服务端接受过 / 2 = 拒绝过）。</summary>
    public int VerdictOf(ushort from)
    {
        lock (_gate)
        {
            if (!_verdict.TryGetValue(from, out var v)) return 0;
            long age = Environment.TickCount64 - v.At;
            if (v.Ok) return age < AcceptedTtlMs ? 1 : 0;
            return age < RefusedTtlMs ? 2 : 0;
        }
    }

    /// <summary>关掉（剧院免时关掉时调用）。</summary>
    public void Disarm()
    {
        Enabled = false;
        lock (_gate) _pending.Clear();
    }

    // ── 回包构造 ────────────────────────────────────────────────────────────

    private bool TryBuildReply(Adf.Frame request, ushort scene, out Adf.Frame? reply, out string? why)
    {
        reply = null;
        CachedReply? tpl;
        lock (_gate)
        {
            if (!_byScene.TryGetValue(scene, out tpl)) tpl = _last;
        }
        if (tpl is null) { why = "no-template"; return false; }

        uint uin = request.Head.Uin != 0 ? request.Head.Uin : BinaryPrimitives.ReadUInt32BigEndian(tpl.Body.AsSpan(RoleDataOffset));
        var body = BuildReplyBody(tpl.Body, tpl.Scene, scene, (ushort)Tianji.Core.SceneCatalog.VerOf(scene), uin);
        reply = Adf.Create(CmdChangeScene, uin, request.Head.Serial, body, tpl.Version);
        why = null;
        return true;
    }

    /// <summary>把模板回包改成「scene 场景、uin 的我」：只动 scene / ver（换场景时） / RoleData 的 uin。</summary>
    public static byte[] BuildReplyBody(byte[] template, ushort templateScene, ushort scene, ushort ver, uint uin)
    {
        var body = (byte[])template.Clone();
        if (body.Length < RoleDataOffset) return body;
        BinaryPrimitives.WriteUInt16BigEndian(body.AsSpan(6), scene);
        if (scene != templateScene && body.Length >= 10)
            BinaryPrimitives.WriteUInt16BigEndian(body.AsSpan(8), ver);
        if (body.Length >= RoleDataOffset + 4)
            BinaryPrimitives.WriteUInt32BigEndian(body.AsSpan(RoleDataOffset), uin);
        return body;
    }

    /// <summary>
    /// 服务端拒绝了这次跳转（code≠0）：我们已经先给客户端回过成功，只能再补一条「你在 X 场景」把它拉回去，
    /// 让客户端和服务端重新对齐。拿不到可靠场景就不发（只记日志）。
    /// </summary>
    private Adf.Frame? BuildCorrection(Adf.Head head, uint serial)
    {
        ushort scene = _serverScene;
        if (scene == 0 || scene == TargetScene) return null;
        CachedReply? tpl;
        lock (_gate)
        {
            if (!_byScene.TryGetValue(scene, out tpl)) tpl = _last;
        }
        if (tpl is null) return null;
        var body = BuildReplyBody(tpl.Body, tpl.Scene, scene, (ushort)Tianji.Core.SceneCatalog.VerOf(scene), head.Uin);
        return Adf.Create(CmdChangeScene, head.Uin, serial, body, tpl.Version);
    }

    private void Remember(Adf.Frame f, ushort scene, ushort ver)
    {
        if (scene == 0) return;
        var body = (byte[])f.Body.Clone();
        var cached = new CachedReply(body, scene, f.Head.Version);
        lock (_gate)
        {
            _byScene[scene] = cached;
            _last = cached;
        }
        if (scene == TheaterScene) Save(body, f.Head.Version);
    }

    // ── 模板落盘（第一次跳转也不用等真实回包）────────────────────────────────

    private void Save(byte[] body, ushort version)
    {
        if (string.IsNullOrEmpty(_persistPath)) return;
        try
        {
            var dir = Path.GetDirectoryName(_persistPath!);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var buf = new byte[2 + body.Length];
            BinaryPrimitives.WriteUInt16BigEndian(buf, version);
            body.CopyTo(buf, 2);
            File.WriteAllBytes(_persistPath!, buf);
        }
        catch { }
    }

    private void Load(string path)
    {
        if (_persistTried) return;
        _persistTried = true;
        try
        {
            if (!File.Exists(path)) return;
            var buf = File.ReadAllBytes(path);
            if (buf.Length != 2 + ReplyBodyLen) return;
            var body = buf[2..];
            if (BinaryPrimitives.ReadUInt32BigEndian(body) != 0) return;   // code 必须是 0
            var scene = BinaryPrimitives.ReadUInt16BigEndian(body.AsSpan(6));
            var cached = new CachedReply(body, scene, BinaryPrimitives.ReadUInt16BigEndian(buf));
            lock (_gate)
            {
                _byScene[scene] = cached;
                _last = cached;
            }
        }
        catch { }
    }

    private static bool TryReadRequest(Adf.Frame f, out ushort from, out ushort to)
    {
        from = to = 0;
        if (f.Body.Length < 4) return false;
        from = BinaryPrimitives.ReadUInt16BigEndian(f.Body);
        to = BinaryPrimitives.ReadUInt16BigEndian(f.Body.AsSpan(2));
        return true;
    }
}
