namespace Tianji.Core.Combat;

/// <summary>
/// 战斗 UI 的**唯一刷新入口**：所有状态变更先变成 <see cref="BattleSnapshot"/> 投进来，
/// 由它按渲染间隔（33 / 16 / 0 ms）合并，再把**最新那一份**交给一个 apply 回调。
///
/// 它替代了以前三条各自排队的展示链（计数助手走 RequestRepaint 单槽合并、本阵点兵直接 Invalidate、
/// 播报逐行 BeginInvoke），把"谁来重画、什么时候重画"收成一处。
///
/// 关键约定：
/// - 只应用最新的一份，中间版本可以合并掉（界面只有一帧，合并中间态本来就是对的），
///   被节流挡住的版本留在 <see cref="Pending"/>，等下一次 tick；
/// - apply 在调用者线程、锁外执行。期间可以投递更新，但不允许嵌套应用；
/// - 回调成功才提交版本。失败抛回宿主记录，仅在没有新版时保留一次自动重试；
/// - 用 <see cref="Posted"/>/<see cref="Applied"/>/<see cref="Coalesced"/> 可核对"事件到了、画面到了"。
/// </summary>
public sealed class BattleRefreshPump
{
    private readonly object _gate = new();
    private readonly Action<BattleSnapshot> _apply;
    private readonly Func<long> _clock;

    private BattleSnapshot? _pending;
    private BattleSnapshot? _lastApplied;
    private long _highestPosted = long.MinValue;
    private bool _applying;
    private bool _retryPending;
    private long _lastApplyMs;

    public BattleRefreshPump(Action<BattleSnapshot> apply, Func<long>? clock = null, int throttleMs = 33)
    {
        _apply = apply ?? throw new ArgumentNullException(nameof(apply));
        _clock = clock ?? (() => Environment.TickCount64);
        ThrottleMs = Math.Max(0, throttleMs);
    }

    /// <summary>合并窗口（毫秒）。由渲染策略给 33 / 16 / 0；0 = 下一 tick 立刻应用。</summary>
    public int ThrottleMs { get; set; }

    /// <summary>投进来的快照数。</summary>
    public long Posted { get { lock (_gate) return _posted; } }
    private long _posted;

    /// <summary>回调成功完成的次数，不含失败尝试。</summary>
    public long Applied { get { lock (_gate) return _applied; } }
    private long _applied;

    public long FailedAttempts { get { lock (_gate) return _failedAttempts; } }
    private long _failedAttempts;

    /// <summary>被更新的那一份取代、没有单独画出去的中间快照数（诊断用；不是丢更新）。</summary>
    public long Coalesced { get { lock (_gate) return _coalesced; } }
    private long _coalesced;

    /// <summary>手里等着画的最新一份（null = 没有待办）。</summary>
    public BattleSnapshot? Pending { get { lock (_gate) return _pending; } }

    /// <summary>最后一次真正应用的快照（换边/开关重画时拿它，保证还是同一份）。</summary>
    public BattleSnapshot? LastApplied { get { lock (_gate) return _lastApplied; } }

    public bool HasPending { get { lock (_gate) return _pending is not null; } }

    /// <summary>投一份新快照。迟到的通知不能覆盖已应用或仍在等待的更新版本。</summary>
    public void Post(BattleSnapshot snapshot)
    {
        if (snapshot is null) return;
        lock (_gate)
        {
            // 重试耗尽也不回退到更早版本。显式重投同一失败版本仍可恢复。
            if (snapshot.Version < _highestPosted) return;
            if (snapshot.Version == _highestPosted &&
                (_pending is not null || _applying || _lastApplied?.Version == snapshot.Version)) return;
            if (_pending is not null) _coalesced++;
            _highestPosted = snapshot.Version;
            _pending = snapshot;
            _retryPending = false;
            _posted++;
        }
    }

    /// <summary>到点才应用；被节流挡住的仍留在 <see cref="Pending"/>，返回 false。</summary>
    public bool TryFlush() => Flush(force: false);

    /// <summary>忽略节流（开战/收尾/用户点了开关时要立刻看到）。</summary>
    public bool FlushNow() => Flush(force: true);

    private bool Flush(bool force)
    {
        BattleSnapshot? snap;
        bool retry;
        long now;
        lock (_gate)
        {
            snap = _pending;
            if (snap is null || _applying) return false;
            now = _clock();
            if (!force && _lastApplied is not null && now - _lastApplyMs < ThrottleMs) return false;
            _applying = true;
            retry = _retryPending;
            _retryPending = false;
            _pending = null;
        }

        // 锁外执行：apply 里会做卡片/播报/重绘，不能把状态锁带过去。
        bool success = false;
        try
        {
            _apply(snap);
            success = true;
            return true;
        }
        finally
        {
            lock (_gate)
            {
                _applying = false;
                if (success)
                {
                    _lastApplied = snap;
                    _lastApplyMs = now;
                    _applied++;
                }
                else
                {
                    _failedAttempts++;
                    if (_pending is not null) _coalesced++;
                    else if (!retry)
                    {
                        _pending = snap;
                        _retryPending = true;
                    }
                }
            }
        }
    }
}
