namespace Tianji.Core.Combat;

// 单窗口。战斗状态线程顺序提交已解码事件，界面只读结果。没有帧队列、定时器或网络依赖。
internal sealed class DirectBattleProtection
{
    private readonly ResistSwapRefresh _swap = new();
    private bool _live;
    private volatile bool _zeroLoss;
    private long _until;

    internal bool SwapEnabled => _swap.Enabled;
    internal bool ZeroLoss => _zeroLoss;
    internal string AfterBattleGate(long now) =>
        ZeroLoss ? "zero_loss" : CoolingDown(now) ? "swap_cooldown" : "none";
    internal bool CoolingDown(long now) => now < Interlocked.Read(ref _until);
    internal bool BlockAfterBattle(long now) => ZeroLoss || CoolingDown(now);
    internal static bool ChangedSlot(int before, int after) =>
        before is >= 1 and <= 6 && after is >= 1 and <= 6 && before != after;

    internal void Start(int type, bool livePlayer)
    {
        _live = livePlayer;
        _zeroLoss = false;
        Interlocked.Exchange(ref _until, 0);
        _swap.OnStart(livePlayer ? type : 0);
    }

    internal void SetSwapEnabled(bool enabled)
    {
        _swap.Enabled = enabled;
        if (!enabled)
        {
            _swap.ClearWindow();
            Interlocked.Exchange(ref _until, 0);
        }
    }

    internal void Switched(long now)
    {
        if (_live) _swap.OnSwapNotify(now);
    }

    // 仅首次有效终局可触发。0 回合判负优先，保留官方结算、统计与原始回放。
    internal void Finish(long now, int bytes, bool zeroLoss, bool intercept)
    {
        if (!_live) return;
        _live = false;
        _zeroLoss = intercept && zeroLoss;
        int remaining = _swap.OnRoundEnd(now, bytes);
        if (!_zeroLoss && remaining > 0) Interlocked.Exchange(ref _until, now + remaining);
    }
}

internal sealed class ElementMatchLock
{
    // 仅缓存本次进房、当前角色的有效阵容。自动管理期间不能把临时判定写回手动配置。
    private sealed record Team(uint Account, bool Locked);
    private volatile Team? _team;
    internal void Clear() => _team = null;
    internal void Observe(uint account, uint current, bool locked)
    {
        if (account != 0 && account == current) _team = new(account, locked);
    }
    internal bool? Observed(uint account) =>
        _team is { } team && team.Account == account ? team.Locked : null;
    internal bool Blocks(string mode, uint account, bool automatic, bool manual) =>
        mode == "ladder" && account != 0 && (automatic ? Observed(account) == true : manual);
}
