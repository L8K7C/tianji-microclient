using Tianji.Core.Net;

namespace Tianji.Core.Combat;

/// <summary>
/// 进程内本地通道上的两项保护（路线 B）：
///  - 0 回合失败回执替换：0xB0004(round=0, finished=1) → 本地 0x0B0001(code=-1)，独立于防卡开关；
///  - 防卡换刷：复用 ResistSwapRefresh 的 17/21 + 3 秒判定；由 AdfRelay 的定时队列在到期后经通道交付。
/// 所有判定都在 S→C 泵线程调用；这里加锁，防止多条连接同时回调。
/// </summary>
internal sealed class InProcessProtection
{
    internal const string RoundZeroNotice = "检测到对方恶意卡匹配（0 回合判负），已为您拦截";

    private readonly ResistSwapRefreshGate _gate = new();
    private readonly Func<bool> _swapEnabled;
    private readonly Func<bool> _zeroEnabled;
    private readonly Action<string>? _notice;
    private readonly Action<string>? _log;
    private readonly object _gateLock = new();

    internal InProcessProtection(Func<bool> swapEnabled, Func<bool> zeroEnabled,
        Action<string>? notice = null, Action<string>? log = null)
    {
        _swapEnabled = swapEnabled ?? throw new ArgumentNullException(nameof(swapEnabled));
        _zeroEnabled = zeroEnabled ?? throw new ArgumentNullException(nameof(zeroEnabled));
        _notice = notice;
        _log = log;
    }

    internal ResistSwapRefreshGate Gate => _gate;

    internal AdfRelayPolicy CreatePolicy() => new() { ServerFrame = Replace };

    /// <summary>AdfRelay 的 HoldInboundMs 回调；返回要扣住的毫秒数，0 = 不扣。</summary>
    internal int HoldInboundMs(Tianji.Core.Adf.Frame frame)
    {
        string? notice = null;
        string? log = null;
        int hold = 0;
        lock (_gateLock)
        {
            bool swap = Read(_swapEnabled);
            bool zero = Read(_zeroEnabled);
            _gate.Enabled = swap;
            // 0 回合帧必须走替换，不能被防卡窗口先扣住。
            if (zero && _gate.TryInterceptRound0(frame, out _)) return 0;

            long now = Environment.TickCount64;
            try { hold = _gate.Decide(frame, now); }
            catch (Exception ex) { _log?.Invoke("hold policy failed: " + ex.Message); return 0; }
            if (frame.Head.CmdId == CombatCodec.TReqStart)
            {
                log = $"start protected={(_gate.Protected ? 1 : 0)} my={_gate.MyActive} rival={_gate.RivalActive}";
            }
            else if (frame.Head.CmdId == CombatCodec.TResCs && _gate.Protected)
            {
                log = "swap-refresh";
            }
            else if (hold > 0)
            {
                log = $"round-end hold {hold}ms len={Tianji.Core.Adf.HeadLen + frame.Body.Length} my={_gate.MyActive} rival={_gate.RivalActive}";
                if (_gate.TakeNotice())
                {
                    var who = string.IsNullOrEmpty(_gate.RivalName) ? "对方" : "对方「" + _gate.RivalName + "」";
                    notice = $"检测到{who}试图卡「换宠刷新」，已为您抵御（回合结束帧延后交付）";
                }
            }
            else if (frame.Head.CmdId == CombatCodec.TResFight && _gate.Protected)
            {
                log = $"round -> no hold (my={_gate.MyActive} rival={_gate.RivalActive})";
            }
        }
        if (log is not null) _log?.Invoke(log);
        if (notice is not null) Notify(notice);
        return hold;
    }

    /// <summary>AdfRelay 的 ServerFrame 策略：只在 0 回合开关开启时替换原帧。</summary>
    internal RelayDecision? Replace(Tianji.Core.Adf.Frame frame)
    {
        if (!Read(_zeroEnabled)) return null;
        Tianji.Core.Adf.Frame reply;
        string notice;
        lock (_gateLock)
        {
            if (!_gate.TryInterceptRound0(frame, out var message)) return null;
            byte[] body;
            try { body = new CombatWriter().I32(-1).Str(message).ToArray(); }
            catch (Exception ex) { _log?.Invoke("round0 build failed: " + ex.Message); return null; }
            reply = Tianji.Core.Adf.Create(CombatCodec.TReqStart, frame.Head.Uin, 0, body, 0x4ADF);
            notice = RoundZeroNotice;
        }
        _log?.Invoke($"round0 intercepted uin={frame.Head.Uin} reply={Tianji.Core.Adf.HeadLen + (reply.Body?.Length ?? 0)}B");
        Notify(notice);
        return RelayDecision.Replace(reply);
    }

    private static bool Read(Func<bool> getter)
    {
        try { return getter(); } catch { return false; }
    }

    private void Notify(string text)
    {
        _log?.Invoke("notice: " + text);
        try { _notice?.Invoke(text); } catch { }
    }
}
