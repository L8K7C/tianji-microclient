namespace Tianji.Core.Combat;

/// <summary>
///
///     就把原帧拷一份、用 QTimer 在「上次刷新 + 3000ms」时再交给本地游戏，当场不再直传；
///     随后把时间戳清 0（同一段刷新只护一次）；
///   - else 分支：两个状态值（+8 / +0x82）任一变化就刷新时间戳。
///
/// 直连版仅计算剩余保护时间。DirectBattleProtection 用于本地战后联动，游戏帧始终直通。
/// </summary>
public sealed class ResistSwapRefresh
{
    /// <summary>原生 3000ms 窗口。</summary>
    public const int WindowMs = 3000;

    /// <summary>0xB0004 结束帧整帧字节数：原生 <c>local_32c == 0x53</c>（83）。</summary>
    public const int EndFrameBytes = 0x53;

    private long _lastRefreshMs;
    private long _lastHoldMs;
    private long _lastHoldAt;
    private int _protected;
    private int _noticePending;

    /// <summary>功能开关（配置 <c>ResistSwapRefresh</c>）。</summary>
    public bool Enabled { get; set; }

    /// <summary>本局是不是受保护类型（天梯 17 / 系别 21）。</summary>
    public bool Protected => Volatile.Read(ref _protected) != 0;

    /// <summary>上次刷新时间（Environment.TickCount64）；0 = 没有。</summary>
    public long LastRefreshMs => Interlocked.Read(ref _lastRefreshMs);

    internal void ClearWindow() => Interlocked.Exchange(ref _lastRefreshMs, 0);

    public static bool IsProtectedType(int type) => type is 17 or 21;

    /// <summary>0xB0001 开战回包：记战斗类型；不是 17/21 就整局不参与。</summary>
    public void OnStart(int combatType)
    {
        Volatile.Write(ref _protected, IsProtectedType(combatType) ? 1 : 0);
        Interlocked.Exchange(ref _lastRefreshMs, 0);
        Interlocked.Exchange(ref _noticePending, 0);
    }

    /// <summary>0xB0007 换宠通知：原生在开关 + 类型符合时刷新同一个时间戳。</summary>
    public void OnSwapNotify(long nowMs)
    {
        if (!Enabled || !Protected) return;
        Interlocked.Exchange(ref _lastRefreshMs, nowMs);
    }

    /// <summary>
    /// 0xB0004 回合帧（2026-11-03 IG5 深挖后按原生重写）：
    /// 原生在解析这一帧前后比较「我方出战位（obj+8）」和「对方出战位（obj+0x82）」：
    ///   - 帧里没有结束（出战位仍有效）→ 只要任一方出战位变化，就把时间戳刷新成 now（换宠发生）；
    ///   - 帧里结束（出战位被置 0xff）→ 走扣帧分支：整帧 0x53 且距上次刷新 &lt;3000ms 就扣住。
    /// </summary>
    public int OnRoundFrame(long nowMs, int frameBytes, bool finished, bool hadSwitch, bool predicate = true)
    {
        if (!Enabled || !Protected) return 0;
        // 原生：谓词真（战斗面板已建 + 我方出战位有效）→ 只刷新，不扣；
        // 谓词假 → 走扣帧分支。
        if (predicate)
        {
            if (hadSwitch) Interlocked.Exchange(ref _lastRefreshMs, nowMs);
            return 0;
        }
        return OnRoundEnd(nowMs, frameBytes);
    }

    /// <summary>
    /// 0xB0004 结束帧：返回要扣住的毫秒数，0 = 不扣。
    /// 不管扣不扣都清时间戳（原生同一分支里把 param_1+8 置 0）。
    /// </summary>
    public int OnRoundEnd(long nowMs, int frameBytes)
    {
        long ts = Interlocked.Exchange(ref _lastRefreshMs, 0);
        if (!Enabled || !Protected || ts <= 0 || frameBytes != EndFrameBytes) return 0;
        long delta = nowMs - ts;
        if (delta < 0 || delta >= WindowMs) return 0;
        int hold = (int)(WindowMs - delta);
        // 记下来给「卡秒监测」补偿：不然我们自己扣的 3 秒会被算成对方卡秒。
        Interlocked.Exchange(ref _lastHoldMs, hold);
        Interlocked.Exchange(ref _lastHoldAt, nowMs);
        if (Interlocked.Exchange(ref _noticePending, 1) == 0) { /* 首次命中：界面提示一次 */ }
        return hold;
    }

    /// <summary>取一次「本局第一次挡住换宠刷新」的提示（界面用，只取到一次）。</summary>
    public bool TakeNotice() => Interlocked.Exchange(ref _noticePending, 0) == 1;

    /// <summary>
    /// 读一次「刚才扣了多少毫秒」并清零（给卡秒监测补偿用）。
    /// 超过 15 秒视为过期，避免上一局的值被下一场消费。
    /// </summary>
    public int TakeLastHoldMs(long nowMs)
    {
        long hold = Interlocked.Exchange(ref _lastHoldMs, 0);
        long at = Interlocked.Exchange(ref _lastHoldAt, 0);
        if (hold <= 0 || at <= 0) return 0;
        long age = nowMs - at;
        return age >= 0 && age <= 15_000 ? (int)hold : 0;
    }

    /// <summary>离场 / 换局 / 关开关。</summary>
    public void Reset()
    {
        Volatile.Write(ref _protected, 0);
        Interlocked.Exchange(ref _lastRefreshMs, 0);
    }

    /// <summary>只读开战回包的 ReturnCode + combatType；解析失败或非成功码返回 false。</summary>
    public static bool TryReadStartType(byte[] body, out int combatType)
    {
        combatType = 0;
        try
        {
            var r = new CombatReader(body);
            if (CombatCodec.ReadReturnCode(r).Code != 0) return false;
            combatType = r.U8();
            return true;
        }
        catch { return false; }
    }
}
