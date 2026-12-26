using System.Diagnostics;
using System.Runtime.InteropServices;
using Tianji.Core;
using Tianji.Core.Behavior;
using Tianji.Core.Diag;

namespace Tianji.UI;

/// <summary>
/// 基础设置的"底层行为"执行体：把 Core/Behavior 里的纯策略接到进程与窗口上。
/// 每个开关都在 <see cref="Apply"/> 里生效；<see cref="Tick"/> 由 1s 定时器驱动。
/// </summary>
internal sealed class SettingsRuntime : IDisposable
{
    public const int QuickHideHotkeyId = 0x4D58;   // 'MX'
    /// <summary>模仿会员的「御风术/避水咒/扫帚飞行」本地伪造热键（Ctrl+Alt+Y）。</summary>
    public const int SpellHotkeyId = 0x4D59;       // 'MY'
    private const int MOD_ALT = 0x1;
    private const int MOD_CONTROL = 0x2;
    private const int VK_H = 0x48;
    private const int VK_Y = 0x59;

    [DllImport("psapi.dll", SetLastError = true)] private static extern bool EmptyWorkingSet(IntPtr hProcess);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool SetProcessWorkingSetSize(IntPtr hProcess, IntPtr min, IntPtr max);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool RegisterHotKey(IntPtr hWnd, int id, int modifiers, int vk);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
    [DllImport("winmm.dll")] private static extern uint timeBeginPeriod(uint milliseconds);
    [DllImport("winmm.dll")] private static extern uint timeEndPeriod(uint milliseconds);

    private readonly AppConfig _cfg;
    private readonly Action<string> _status;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly System.Windows.Forms.Timer _flush = new();
    private Action? _pending;
    private long _lastPaintMs;
    private long _lastTrimMs;
    private int _timerPeriod;          // 0 = 系统默认；>0 = timeBeginPeriod 的粒度
    private int _repaintMs = 33;       // 渲染策略给宿主重绘的节流间隔
    private IntPtr _hotkeyHwnd;
    private bool _hotkeyRegistered;
    private bool _spellHotkeyRegistered;

    public SettingsRuntime(AppConfig cfg, Action<string> status)
    {
        _cfg = cfg;
        _status = status;
        _flush.Tick += (_, _) =>
        {
            _flush.Stop();
            var act = _pending;
            _pending = null;
            if (act is null) return;
            _lastPaintMs = Now;
            act();
        };
    }

    public long Now => _clock.ElapsedMilliseconds;
    public int TrimCount { get; private set; }
    public long TrimmedBytes { get; private set; }
    public string LastTrimReason { get; private set; } = "";

    // ---------------- 内存自动优化 ----------------

    /// <param name="hold">战斗、回放或切换期间传 true：这一拍不压（见 <see cref="MemoryPolicy.Evaluate"/>）。</param>
    public MemoryPlan Tick(bool hold = false)
    {
        // 关着 / 战斗中 / 没到周期：根本不用读工作集（这个 Tick 每秒在 UI 线程上跑一次）。
        var idle = Now - _lastTrimMs;
        if (!_cfg.IsAutoManagement || hold || idle < MemoryPolicy.ClampCycle(_cfg.OptimizationCycle))
            return MemoryPolicy.Evaluate(0, _cfg.IsAutoManagement, _cfg.IdealWorkingSize, _cfg.OptimizationCycle, idle, hold);
        var plan = MemoryPolicy.Evaluate(WorkingSet, _cfg.IsAutoManagement,
            _cfg.IdealWorkingSize, _cfg.OptimizationCycle, idle, hold);
        if (!plan.Trim) return plan;
        Trim("auto");
        _lastTrimMs = Now;
        return plan;
    }

    /// <summary>工具栏「优化内存」/设置页联动：立刻压一次。</summary>
    public MemoryPlan ForceTrim(bool report)
    {
        var plan = MemoryPolicy.Manual(WorkingSet, _cfg.IdealWorkingSize);
        var before = WorkingSet;
        Trim("manual");
        _lastTrimMs = Now;
        if (report) _status(MemoryPolicy.Describe(MemoryPolicy.Manual(before, _cfg.IdealWorkingSize)));
        return plan;
    }

    private void Trim(string source)
    {
        long startedAt = Now;
        var before = WorkingSet;
        var h = GetCurrentProcess();   // 伪句柄，不用 new Process 对象
        if (!EmptyWorkingSet(h)) SetProcessWorkingSetSize(h, new IntPtr(-1), new IntPtr(-1));
        var after = WorkingSet;
        TrimCount++;
        TrimmedBytes += Math.Max(0, before - after);
        LastTrimReason = MemoryPolicy.FormatMb(before) + "→" + MemoryPolicy.FormatMb(after);
        if (ClientDiagnostics.Enabled)
            ClientDiagnostics.Record("memory_trim", ClientDiagnostics.Fields(("source", source),
                ("beforeBytes", before), ("afterBytes", after), ("durationMs", Now - startedAt)));
    }

    /// <summary>
    /// 本进程工作集。以前用 <c>Process.GetCurrentProcess().Refresh().WorkingSet64</c>，
    /// .NET 在 Windows 上取这个值要 NtQuerySystemInformation 枚举**全系统所有进程和线程**再过滤（几 MB 缓冲、几十 ms），
    /// 现在直接 GetProcessMemoryInfo 读自己，微秒级。
    /// </summary>
    public static long WorkingSet
    {
        get
        {
            try
            {
                var c = new ProcessMemoryCounters { cb = (uint)Marshal.SizeOf<ProcessMemoryCounters>() };
                return GetProcessMemoryInfo(GetCurrentProcess(), ref c, c.cb) ? (long)c.WorkingSetSize : 0;
            }
            catch { return 0; }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessMemoryCounters
    {
        public uint cb;
        public uint PageFaultCount;
        public UIntPtr PeakWorkingSetSize;
        public UIntPtr WorkingSetSize;
        public UIntPtr QuotaPeakPagedPoolUsage;
        public UIntPtr QuotaPagedPoolUsage;
        public UIntPtr QuotaPeakNonPagedPoolUsage;
        public UIntPtr QuotaNonPagedPoolUsage;
        public UIntPtr PagefileUsage;
        public UIntPtr PeakPagefileUsage;
    }

    [DllImport("psapi.dll", SetLastError = true)]
    private static extern bool GetProcessMemoryInfo(IntPtr hProcess, ref ProcessMemoryCounters counters, uint cb);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    // ---------------- 渲染策略（我们自己的宿主侧优化） ----------------

    /// <summary>
    /// 应用播放控制预设：Windows 定时器精度 + 进程优先级 + 宿主重绘间隔。
    /// 不碰 Flash 内部帧率（那需要播放器层补丁，见 docs/PLAYBACK.md）。
    /// </summary>
    public void ApplyPlayback(PlaybackPreset preset)
    {
        if (preset.TimerMs != _timerPeriod)
        {
            if (_timerPeriod > 0) timeEndPeriod((uint)_timerPeriod);
            _timerPeriod = preset.TimerMs;
            if (_timerPeriod > 0) timeBeginPeriod((uint)_timerPeriod);
        }
        _repaintMs = Math.Max(0, preset.RepaintMs);
        try
        {
            using var proc = Process.GetCurrentProcess();
            var want = preset.BoostPriority ? ProcessPriorityClass.AboveNormal : ProcessPriorityClass.Normal;
            if (proc.PriorityClass != want) proc.PriorityClass = want;
        }
        catch { /* 权限/策略不允许就保持原样 */ }
    }

    /// <summary>渲染策略给宿主的重绘间隔（33 / 16 / 0 ms）。战斗刷新泵用它做同一套节流。</summary>
    public int RepaintMs => _repaintMs;

    /// <summary>
    /// 请求重绘：由渲染策略给出 33 / 16 / 0ms；被节流的那次会在下一个 tick 补齐。
    ///
    /// 注意适用范围：这里**只有一个待办槽**，只适合"同一块区域反复重画"的场景（watcher.json 兜底链路）。
    /// 战斗刷新已经改走 <see cref="Tianji.Core.Combat.BattleRefreshPump"/>：三处展示共用一份快照、
    /// 最新一份保证送达，不再和别处的 repaint 抢这一个槽位。
    /// </summary>
    public void RequestRepaint(Action repaint)
    {
        if (repaint is null) return;
        var interval = _repaintMs;
        if (interval <= 0)
        {
            ClearPending();
            _lastPaintMs = Now;
            repaint();
            return;
        }
        var elapsed = Now - _lastPaintMs;
        if (elapsed >= interval)
        {
            // 立刻画的是最新状态，槽里那份更旧的就没有意义了；不清掉会让计时器醒来再画一次旧区域。
            ClearPending();
            _lastPaintMs = Now;
            repaint();
            return;
        }
        _pending = repaint;   // 合并：只保留最后一次
        if (!_flush.Enabled)
        {
            _flush.Interval = (int)Math.Max(1, interval - elapsed);
            _flush.Start();
        }
    }

    private void ClearPending()
    {
        _pending = null;
        _flush.Stop();
    }

    // ---------------- 窗口贴边 ----------------

    public SnapResult SnapTo(Rectangle window)
    {
        var screen = Screen.FromRectangle(window);
        var work = screen.WorkingArea;
        var result = SnapPolicy.Evaluate(window, work);
        return result;
    }

    // ---------------- 快捷隐藏（全局热键） ----------------

    public void AttachWindow(IntPtr hwnd)
    {
        _hotkeyHwnd = hwnd;
        Apply();
    }

    private void SyncHotkey()
    {
        var hwnd = _hotkeyHwnd;
        if (hwnd == IntPtr.Zero) return;
        if (_cfg.QuickHide && !_hotkeyRegistered)
        {
            _hotkeyRegistered = RegisterHotKey(hwnd, QuickHideHotkeyId, MOD_CONTROL | MOD_ALT, VK_H);
            if (!_hotkeyRegistered) _status("快捷隐藏：热键被占用（Ctrl+Alt+H）");
        }
        else if (!_cfg.QuickHide && _hotkeyRegistered)
        {
            UnregisterHotKey(hwnd, QuickHideHotkeyId);
            _hotkeyRegistered = false;
        }

        // 模仿会员开着就挂「御风术」热键（Ctrl+Alt+Y）：客户端魔法书对非会员直接禁用，
        // 连 0x030009 都不发，所以只能由我们自己伪造服务器那句「御风术施法成功。」（见 Core/Combat/SpellForge.cs）。
        if (_cfg.VipImitation && !_spellHotkeyRegistered)
        {
            _spellHotkeyRegistered = RegisterHotKey(hwnd, SpellHotkeyId, MOD_CONTROL | MOD_ALT, VK_Y);
            if (!_spellHotkeyRegistered) _status("御风术：热键被占用（Ctrl+Alt+Y）");
        }
        else if (!_cfg.VipImitation && _spellHotkeyRegistered)
        {
            UnregisterHotKey(hwnd, SpellHotkeyId);
            _spellHotkeyRegistered = false;
        }
    }

    public bool HotkeyRegistered => _hotkeyRegistered;

    /// <summary>设置页任一开关变了：把"需要立即生效"的部分过一遍。</summary>
    public void Apply()
    {
        SyncHotkey();
        // 周期变短时不要立刻触发，等下一个周期
        if (_cfg.OptimizationCycle < MemoryPolicy.MinCycleMs) _cfg.OptimizationCycle = MemoryPolicy.MinCycleMs;
    }

    public void Dispose()
    {
        if (_timerPeriod > 0) { try { timeEndPeriod((uint)_timerPeriod); } catch { } _timerPeriod = 0; }
        _flush.Dispose();
        if (_hotkeyRegistered && _hotkeyHwnd != IntPtr.Zero) UnregisterHotKey(_hotkeyHwnd, QuickHideHotkeyId);
        if (_spellHotkeyRegistered && _hotkeyHwnd != IntPtr.Zero) UnregisterHotKey(_hotkeyHwnd, SpellHotkeyId);
        _hotkeyRegistered = false;
        _spellHotkeyRegistered = false;
    }
}
