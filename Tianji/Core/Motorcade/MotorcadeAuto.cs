using System;
using System.Collections.Generic;
using System.Text;

namespace Tianji.Core.Motorcade;

/// <summary>四个玩法。命令号与包体尾不同，其余流程一致。</summary>
public enum MotorcadeMode { Category, Memory, Ladder, Peak }

public sealed class ModeSpec
{
    public uint Match;
    public uint Query;
    public uint Cancel;
    public byte[] Tail = Array.Empty<byte>();

    public static ModeSpec For(MotorcadeMode m) => m switch
    {
        MotorcadeMode.Category => new ModeSpec { Match = 0x000B0652, Query = 0x000B0651, Cancel = 0x000B0653 },
        MotorcadeMode.Memory   => new ModeSpec { Match = 0x000B066E, Query = 0x000B066D, Cancel = 0x000B066F },
        MotorcadeMode.Ladder   => new ModeSpec { Match = 0x000B0519, Query = 0x000B0001, Cancel = 0x000B0517, Tail = new byte[] { 0x10, 0x00 } },
        MotorcadeMode.Peak     => new ModeSpec { Match = 0x000B0519, Query = 0x000B0514, Cancel = 0x000B0517, Tail = new byte[] { 0x10, 0x01 } },
        _ => throw new ArgumentOutOfRangeException(nameof(m))
    };
}

/// <summary>段位快照：段位等级与星数。用于结算前后对比。</summary>
public readonly struct RankSnapshot
{
    public readonly int Level;
    public readonly int Star;
    public RankSnapshot(int level, int star) { Level = level; Star = star; }
    public bool IsValid => Level >= 0;
}

/// <summary>一局的结算判定结果。</summary>
public sealed class SettleResult
{
    /// <summary>是否拿到明确结论（积分有变化）。</summary>
    public bool Decided;
    public int DeltaLevel;
    public int DeltaStar;
    /// <summary>胜 / 负 / 平 / 未确认</summary>
    public string Verdict = "未确认";
}

/// <summary>车队自动匹配的状态机阶段。</summary>
public enum MotorcadePhase
{
    Idle,       // 未启动
    Waiting,    // 等时间窗
    Matching,   // 已发 0519，等回执
    Opening,    // 已发 0001，等开战数据
    Rushing,    // 已开战，正在出招
    Fighting,   // 对局进行中
    Verifying,  // 已收结算，等战绩刷新
    Settled,    // 已结算
    Aborted     // 主动放弃（路人/内鬼/异常）
}

/// <summary>
/// 天机车队模块：自动匹配 + 抢跑。
/// 只做决策，不碰网络层——发包通过注入的委托完成。
/// </summary>
public sealed class MotorcadeAuto
{
    /// <summary>注入发包。参数：命令号、包体、串号。返回是否成功发出。</summary>
    public delegate bool InjectHandler(uint cmdId, byte[] body, uint serial);

    public delegate void LogHandler(int color, string text);

    public sealed class Options
    {
        /// <summary>玩法：系别 / 回忆 / 天梯 / 巅峰。</summary>
        public MotorcadeMode Mode = MotorcadeMode.Ladder;
        /// <summary>匹配 key（会做 varint 编码后拼进包体）。</summary>
        public uint KeyValue;
        /// <summary>计划开打时刻。到达后才发第一个 0519。</summary>
        public DateTime Deadline = DateTime.MinValue;
        /// <summary>自己人名单（对手在里面 → 正常打）。</summary>
        public HashSet<uint> AllMembers = new();
        /// <summary>内鬼名单（对手在里面 → 放弃）。</summary>
        public HashSet<uint> MoleMembers = new();
        /// <summary>匹配最多重试次数。</summary>
        public int MaxMatchTry = 20;
        /// <summary>两次重发之间的间隔（毫秒）。原版几乎不等待，这里留一点余量。</summary>
        public int MatchRetryDelayMs = 50;
        /// <summary>等回执的超时（毫秒）。</summary>
        public int ResponseTimeoutMs = 3000;
        public int ActionIntervalMs = 2500;
        public int MaxRounds = 60;
        /// <summary>撞到名单外的人（路人）时：true = 立刻发逃跑帧结束本局（掉分一样，但不拖时间）。</summary>
        public bool EscapeStrangers = true;
        public ushort[] Skills = new ushort[] { 0x0667 };
        public Func<RankSnapshot>? CaptureRank;
        public Action<SettleResult>? OnSettled;
        public int VerifyDelayMs = 3000;
        public int VerifyTimeoutMs = 30000;
    }

    public const uint CmdMatch  = 0x0B0519;
    public const uint CmdQuery  = 0x0B0001;
    public const uint CmdAction = 0x0B0003;
    public const uint CmdSettle = 0x0B0004;
    public const uint CmdMvEnd  = 0x0B0006;   // 动画结束：每个动作后面必须跟一个（AGENTS.md §2）
    public const uint CmdCancel = 0x0B0517;

    private readonly Options _opt;
    private readonly ModeSpec _spec;
    private readonly InjectHandler _inject;
    private readonly LogHandler _log;

    private uint _serial;
    private long _phaseSince;
    private long _lastSendAt;
    private int _matchTry;
    private byte[]? _matchBody;

    public MotorcadePhase Phase { get; private set; } = MotorcadePhase.Idle;
    public uint OpponentUin { get; private set; }
    public string OpponentName { get; private set; } = "";
    public uint SelfUin { get; private set; }
    public string SelfName { get; private set; } = "";
    public int MatchTry => _matchTry;
    public string LastError { get; private set; } = "";

    public MotorcadeAuto(Options options, InjectHandler inject, LogHandler? log = null)
    {
        _opt = options ?? throw new ArgumentNullException(nameof(options));
        _spec = ModeSpec.For(_opt.Mode);
        _inject = inject ?? throw new ArgumentNullException(nameof(inject));
        _log = log ?? ((_, _) => { });
    }

    public string PhaseText => Phase switch
    {
        MotorcadePhase.Idle     => "未启动",
        MotorcadePhase.Waiting  => "等待开打时间",
        MotorcadePhase.Matching => "匹配中",
        MotorcadePhase.Opening  => "等待开战数据",
        MotorcadePhase.Rushing  => "抢跑中",
        MotorcadePhase.Fighting => "战斗中",
        MotorcadePhase.Verifying => "等待战绩",
        MotorcadePhase.Settled  => "已结束",
        MotorcadePhase.Aborted  => "已放弃",
        _ => "未知"
    };

    public void Start(long nowMs)
    {
        Phase = _opt.Deadline == DateTime.MinValue || DateTime.Now >= _opt.Deadline
            ? MotorcadePhase.Waiting
            : MotorcadePhase.Waiting;
        _phaseSince = nowMs;
        _matchTry = 0;
        LastError = "";
        Log(0, "车队任务启动，目标时刻 " + _opt.Deadline.ToString("HH:mm:ss"));
    }

    public void Stop(string reason)
    {
        if (Phase is MotorcadePhase.Idle or MotorcadePhase.Aborted) return;
        Phase = MotorcadePhase.Aborted;
        LastError = reason;
        Log(0xFF, "车队任务终止：" + reason);
    }

    /// <summary>主循环，外部按 100ms 左右驱动。</summary>
    public void Tick(long nowMs)
    {
        switch (Phase)
        {
            case MotorcadePhase.Waiting:
                if (DateTime.Now >= _opt.Deadline) BeginMatch(nowMs);
                break;

            case MotorcadePhase.Matching:
                if (nowMs - _lastSendAt > _opt.ResponseTimeoutMs)
                {
                    if (!RetryMatch(nowMs, "匹配回执超时")) return;
                }
                else if (nowMs - _lastSendAt >= _opt.MatchRetryDelayMs && _pendingRetry)
                {
                    _pendingRetry = false;
                    SendMatch(nowMs);
                }
                break;

            case MotorcadePhase.Fighting:
                if (nowMs - _lastActionAt >= _opt.ActionIntervalMs) Rush(nowMs);
                break;

            case MotorcadePhase.Verifying:
                if (nowMs - _settleAt >= _opt.VerifyDelayMs) TryResolveRank(nowMs);
                break;

            case MotorcadePhase.Opening:
                if (nowMs - _lastSendAt > _opt.ResponseTimeoutMs)
                    Stop("开战数据超时");
                break;
        }
    }

    private bool _pendingRetry;

    private void BeginMatch(long nowMs)
    {
        Phase = MotorcadePhase.Matching;
        _phaseSince = nowMs;
        _matchTry = 0;
        _matchBody = BuildMatchBody(_opt.KeyValue, _spec.Tail);
        SendMatch(nowMs);
    }

    private void SendMatch(long nowMs)
    {
        _matchTry++;
        _lastSendAt = nowMs;
        if (!_inject(_spec.Match, _matchBody!, NextSerial()))
        {
            Stop("匹配包发送失败");
            return;
        }
        Log(0, "发起匹配 第" + _matchTry + "次");
    }

    private bool RetryMatch(long nowMs, string why)
    {
        if (_matchTry >= _opt.MaxMatchTry)
        {
            Stop("匹配重试已达上限：" + why);
            return false;
        }
        Log(0xFF, why + "，原包重发");
        SendMatch(nowMs);
        return true;
    }

    /// <summary>外部把收到的帧原样喂进来。只关心 0519 / 0001 / 0003 / 0004。</summary>
    public void OnFrame(uint cmd, byte[] body, long nowMs)
    {
        switch (cmd)
        {
            case var c when c == _spec.Match: OnMatchResult(body, nowMs); break;
            case var c when c == _spec.Query: OnOpenWar(body, nowMs);     break;
            case CmdAction: OnActionAck(body, nowMs);   break;
            case CmdSettle: OnSettle(body, nowMs);      break;
        }
    }

    private void OnMatchResult(byte[] body, long nowMs)
    {
        if (Phase != MotorcadePhase.Matching) return;
        var (code, message) = ParseResult(body);
        if (code == 0)
        {
            Log(0x80FF, "匹配成功 第" + _matchTry + "次");
            SendQuery(nowMs);
        }
        else
        {
            Log(0xFF, "匹配失败 code=" + code + " " + message);
            _pendingRetry = true;   // 下一 Tick 里原包重发
        }
    }

    private void SendQuery(long nowMs)
    {
        Phase = MotorcadePhase.Opening;
        _phaseSince = nowMs;
        _lastSendAt = nowMs;
        var body = new byte[9];
        body[0] = 0x11;                    // field 2, 64 位定长，值 0
        if (!_inject(_spec.Query, body, NextSerial())) Stop("开战查询发送失败");
        else Log(0, "请求开战数据");
    }

    private void OnOpenWar(byte[] body, long nowMs)
    {
        if (Phase != MotorcadePhase.Opening) return;
        var info = ParseOpenWar(body);
        if (info is null)
        {
            Stop("开战包结构不符，长度 " + body.Length);
            return;
        }
        _rankBefore = _opt.CaptureRank?.Invoke();
        SelfUin = info.Value.SelfUin;
        SelfName = info.Value.SelfName;
        OpponentUin = info.Value.OppUin;
        OpponentName = info.Value.OppName;
        Log(0x80FF, "开战 对手 " + OpponentName + "(" + OpponentUin + ")");

        var verdict = Decide(OpponentUin);
        if (verdict is "passerby" or "mole")
        {
            // 外人/内鬼：只"停手"会让这局挂着等超时判负（分数一样掉，还拖时间），所以直接发逃跑帧收场。
            string who = verdict == "mole" ? "内鬼" : "路人";
            if (_opt.EscapeStrangers && _inject(CmdAction, EscapeBody, NextSerial()))
            {
                _inject(CmdMvEnd, Tianji.Core.Combat.CombatCodec.EncodeMovieEnd(), NextSerial());
                Log(0x80FF, "判定：" + who + " → 已发逃跑，本局结束（-11）");
            }
            Abort("判定：" + who + "，放弃本轮");
            return;
        }

        Rush(nowMs);
    }

    /// <summary>0x0B0003 type=4 = 逃跑。</summary>
    private static readonly byte[] EscapeBody = { 0x04, 0x04, 0x00, 0x00, 0x00, 0x00 };

    private string Decide(uint opp)
    {
        if (_opt.MoleMembers.Contains(opp)) return "mole";
        if (_opt.AllMembers.Count == 0) return "fight";      // 未配置名单时不拦
        if (_opt.AllMembers.Contains(opp)) return "fight";
        if (opp == SelfUin) return "fight";
        return "passerby";
    }

    private void Abort(string why)
    {
        Log(0xFF, why);
        Phase = MotorcadePhase.Aborted;
        LastError = why;
    }

    /// <summary>抢跑：收到开战包后立即出招，中间不做任何等待。</summary>
    private void Rush(long nowMs)
    {
        Phase = MotorcadePhase.Rushing;
        _rushAt = nowMs;
        _lastActionAt = nowMs;
        ushort skill = _opt.Skills.Length > 0 ? _opt.Skills[_skillIndex % _opt.Skills.Length] : (ushort)0x0667;
        var body = new byte[] { 0x01, 0x01, 0x00, 0x00, (byte)(skill >> 8), (byte)(skill & 0xFF) };   // 类型1 槽1 技能 0x0667
        if (!_inject(CmdAction, body, NextSerial()))
        {
            Stop("出招包发送失败");
            return;
        }
        Log(0, "出招");
    }

    private long _rushAt;
    private long _lastActionAt;
    private int _round;
    private int _pp = -1;
    private int _skillIndex;
    private RankSnapshot? _rankBefore;
    private long _settleAt;
    private readonly SettleResult _lastSettle = new();

    private void OnActionAck(byte[] body, long nowMs)
    {
        if (Phase != MotorcadePhase.Rushing && Phase != MotorcadePhase.Fighting) return;
        if (Phase == MotorcadePhase.Rushing)
        {
            var ms = nowMs - _rushAt;
            Log(0x80FF, "打印成功。回执 " + ms + "ms");
        }
        _round++;
        _pp = ParsePp(body);
        _lastActionAt = nowMs;
        Phase = MotorcadePhase.Fighting;
        Log(0, "回合 " + _round + " 回执 PP=" + _pp);
        if (_round >= _opt.MaxRounds) { Abort("回合已达上限"); return; }
        if (_pp == 0) _skillIndex++;
    }

    /// <summary>
    /// 0x0B0004 = 每回合的结果（不是只有最后一帧）：finished=0 就是普通回合。
    /// 所以 mvend 从这里发，然后立刻出下一招；finished≠0 才是真结算。
    /// </summary>
    private void OnSettle(byte[] body, long nowMs)
    {
        if (Phase is not (MotorcadePhase.Fighting or MotorcadePhase.Rushing)) return;

        int finished = 0;
        try { finished = Tianji.Core.Combat.CombatCodec.DecodeFightResult(body).CombatResInfo?.Finished ?? 0; }
        catch { }

        if (!_inject(CmdMvEnd, Tianji.Core.Combat.CombatCodec.EncodeMovieEnd(), NextSerial()))
        {
            Stop("动画结束帧发送失败");
            return;
        }
        if (finished == 0)
        {
            Rush(nowMs);          // 下个回合：立刻出招，不用等 2.5 秒定时
            return;
        }

        Phase = MotorcadePhase.Verifying;
        _settleAt = nowMs;
        Log(0x80FF, "对局结束 finished=" + finished + "，等待战绩刷新 " + body.Length + " 字节");
    }

    /// <summary>回执里倒数第二字节是剩余 PP（实测 03 09 得到 3）。</summary>
    public static int ParsePp(byte[] body) => body is null || body.Length < 3 ? -1 : body[body.Length - 2];

    /// <summary>用积分差值判定胜负：涨星为胜，掉星为负。</summary>
    private void TryResolveRank(long nowMs)
{
        if (_opt.CaptureRank is null) { FinishSettle(0, 0, "未确认"); return; }
        var after = _opt.CaptureRank();
        if (_rankBefore is { } before && after.IsValid && before.IsValid)
{
            int dl = after.Level - before.Level;
            int ds = after.Star - before.Star;
            if (dl != 0 || ds != 0)
            {
                FinishSettle(dl, ds, ds > 0 || dl > 0 ? "胜" : "负");
                return;
            }
        }
        if (nowMs - _settleAt > _opt.VerifyTimeoutMs) FinishSettle(0, 0, "未确认");
}

    private void FinishSettle(int deltaLevel, int deltaStar, string verdict)
{
        Phase = MotorcadePhase.Settled;
        _lastSettle.Decided = verdict != "未确认";
        _lastSettle.DeltaLevel = deltaLevel;
        _lastSettle.DeltaStar = deltaStar;
        _lastSettle.Verdict = verdict;
        Log(0x80FF, "战绩 " + verdict + " 星数 " + (deltaStar >= 0 ? "+" : "") + deltaStar);
        _opt.OnSettled?.Invoke(_lastSettle);
}

    /// <summary>最近一局的结算结果。</summary>
    public SettleResult LastSettle => _lastSettle;

    /// <summary>换宠命令：包体就是两个字节 from/to。</summary>
    public const uint CmdSwap = 0x000B000C;

    /// <summary>把 from 号位的宠物换到 to 号位。仅在战斗阶段有效。</summary>
    public bool SwapSpirit(byte from, byte to)
    {
        if (Phase is not (MotorcadePhase.Fighting or MotorcadePhase.Rushing)) return false;
        if (from > 5 || to > 5 || from == to) return false;
        bool ok = _inject(CmdSwap, new byte[] { from, to }, NextSerial());
        Log(ok ? 0x80FF : 0xFF, (ok ? "换宠 " : "换宠失败 ") + from + " → " + to);
        return ok;
    }

    private uint NextSerial() => ++_serial;

    private void Log(int color, string text) => _log(color, text);

    // ---- 包体构造 ----

    /// <summary>0519 包体：08 + varint(key) + 10 00</summary>
    /// <summary>天梯默认形态（带 10 00 尾段）。其他玩法请用双参重载。</summary>
    public static byte[] BuildMatchBody(uint key) => BuildMatchBody(key, new byte[] { 0x10, 0x00 });

    /// <summary>按玩法生成包体：08 + varint(key) + 尾段（天梯 10 00 / 巅峰 10 01 / 系别回忆无尾）。</summary>
    public static byte[] BuildMatchBody(uint key, byte[] tail)
    {
        var v = new List<byte>();
        uint n = key;
        while (true)
        {
            byte b = (byte)(n & 0x7F);
            n >>= 7;
            if (n != 0) v.Add((byte)(b | 0x80));
            else { v.Add(b); break; }
        }
        tail ??= Array.Empty<byte>();
        var body = new byte[1 + v.Count + tail.Length];
        body[0] = 0x08;
        for (int i = 0; i < v.Count; i++) body[1 + i] = v[i];
        for (int i = 0; i < tail.Length; i++) body[1 + v.Count + i] = tail[i];
        return body;
    }

    // ---- 响应解析 ----

    private static long ReadVarint(byte[] buf, ref int i)
    {
        long v = 0; int shift = 0;
        while (i < buf.Length)
        {
            byte b = buf[i++];
            v |= (long)(b & 0x7F) << shift;
            if ((b & 0x80) == 0) return v;
            shift += 7;
            if (shift > 63) break;
        }
        return v;
    }

    /// <summary>解析 Result：外层 0A 包裹，内层 08 code / 12 message。</summary>
    public static (long code, string message) ParseResult(byte[] body)
    {
        int i = 0; long code = 0; string message = "";
        while (i < body.Length)
        {
            long tag = ReadVarint(body, ref i);
            int field = (int)(tag >> 3), wt = (int)(tag & 7);
            if (wt == 2)
            {
                int len = (int)ReadVarint(body, ref i);
                if (i + len > body.Length) break;
                if (field == 1)
                {
                    int j = i, end = i + len;
                    while (j < end)
                    {
                        long t2 = ReadVarint(body, ref j);
                        int f2 = (int)(t2 >> 3), w2 = (int)(t2 & 7);
                        if (w2 == 0)
                        {
                            long v = ReadVarint(body, ref j);
                            if (f2 == 1) code = v;
                        }
                        else if (w2 == 2)
                        {
                            int l2 = (int)ReadVarint(body, ref j);
                            if (f2 == 2 && j + l2 <= body.Length)
                                message = Gbk(body, j, l2);
                            j += l2;
                        }
                        else break;
                    }
                }
                i += len;
            }
            else if (wt == 0) ReadVarint(body, ref i);
            else if (wt == 1) i += 8;
            else if (wt == 5) i += 4;
            else break;
        }
        return (code, message);
    }

    public readonly struct OpenWarInfo
{
        public readonly byte Type;
        public readonly uint SelfUin;
        public readonly string SelfName;
        public readonly uint OppUin;
        public readonly string OppName;
        public OpenWarInfo(byte type, uint selfUin, string selfName, uint oppUin, string oppName)
        {
            Type = type; SelfUin = selfUin; SelfName = selfName; OppUin = oppUin; OppName = oppName;
        }
    }

    /// <summary>
    /// 开战包（884 / 892 字节）关键字段：
    ///   0x06 类型（0x11=17）
    ///   0x08 自己账号，0x0E 名字长度，0x0F 名字
    ///   0x16F 对手账号，0x174 名字长度，0x175 名字
    /// </summary>
    /// <summary>
    /// 开战包解析：改用官方解码器 <see cref="Tianji.Core.Combat.CombatCodec.DecodeStartResponse"/>。
    /// 原来按 0x08/0x0E/0x16F/0x174 硬对偏移，实机拿到的对手 uin/昵称是错的——
    /// 一是对手 uin 在 0x0B0001 里做过 XOR（要 ^ 自己的 uin），二是名字是 varint 长度前缀的 GBK，
    /// 落在 0x175 之外。官方解码器两件事都做了，直接用。
    /// </summary>
    public static OpenWarInfo? ParseOpenWar(byte[] body)
    {
        if (body is null || body.Length < 40) return null;
        try
        {
            var start = Tianji.Core.Combat.CombatCodec.DecodeStartResponse(body);
            if (start.Code.Code != 0 || start.CombatType is not (17 or 21)) return null;
            if (start.MyInfo is null || start.RivalInfo is null) return null;
            return new OpenWarInfo(start.CombatType, start.MyInfo.Id, start.MyInfo.NickName,
                start.RivalInfo.Id, start.RivalInfo.NickName);
        }
        catch { return null; }
    }

    private static string Gbk(byte[] b, int off, int len)
    {
        if (len <= 0 || off + len > b.Length) return "";
        try { return Encoding.GetEncoding(936).GetString(b, off, len); }
        catch { return Encoding.ASCII.GetString(b, off, len); }
    }
}
