using System.Runtime.InteropServices;

namespace Tianji.Core.Diag;

/// <summary>Current process and aggregate memory pressure only. No process enumeration.</summary>
internal sealed class ProcessPerformanceSampler
{
    private long _lastAt;
    private ulong _lastCpu;

    public ProcessPerformanceSample? Sample()
    {
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            IntPtr process = GetCurrentProcess();
            var memory = new MemoryCounters { Size = (uint)Marshal.SizeOf<MemoryCounters>() };
            bool haveMemory = GetProcessMemoryInfo(process, ref memory, memory.Size);
            var system = new MemoryStatus { Size = (uint)Marshal.SizeOf<MemoryStatus>() };
            bool haveSystem = GlobalMemoryStatusEx(ref system);
            bool haveHandles = GetProcessHandleCount(process, out uint handles);
            double? cpu = null;
            long now = Environment.TickCount64;
            if (GetProcessTimes(process, out _, out _, out var kernel, out var user))
            {
                ulong ticks = kernel.Ticks + user.Ticks;
                if (_lastAt != 0 && now > _lastAt && ticks >= _lastCpu)
                    cpu = Math.Clamp((ticks - _lastCpu) / (100.0 * (now - _lastAt) * Environment.ProcessorCount), 0, 100);
                _lastCpu = ticks;
                _lastAt = now;
            }
            return new ProcessPerformanceSample
            {
                WorkingSetBytes = haveMemory ? Bytes(memory.WorkingSet) : null,
                PhysicalTotalBytes = haveSystem ? (long)system.Total : null,
                PhysicalAvailableBytes = haveSystem ? (long)system.Available : null,
                CommitHeadroomBytes = haveSystem ? (long)system.AvailableCommit : null,
                PendingWorkItems = ThreadPool.PendingWorkItemCount,
                PrivateBytes = haveMemory ? Bytes(memory.PrivateUsage) : null,
                PageFaults = haveMemory ? memory.PageFaults : null,
                Handles = haveHandles ? handles : null,
                GdiObjects = GuiCount(process, 0),
                UserObjects = GuiCount(process, 1),
                CpuPercent = cpu,
                LogicalProcessors = Environment.ProcessorCount,
                ManagedHeapBytes = GC.GetTotalMemory(forceFullCollection: false),
                ManagedAllocatedBytes = GC.GetTotalAllocatedBytes(precise: false),
                ManagedGc0 = GC.CollectionCount(0), ManagedGc1 = GC.CollectionCount(1), ManagedGc2 = GC.CollectionCount(2),
            };
        }
        catch { return null; }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Size, Load;
        public ulong Total, Available, CommitLimit, AvailableCommit, Virtual, AvailableVirtual, Extended;
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);

    private static long? Bytes(UIntPtr value) => value.ToUInt64() <= long.MaxValue ? (long)value.ToUInt64() : null;
    private static uint? GuiCount(IntPtr process, uint flags)
    {
        uint count = GetGuiResources(process, flags);
        return count == 0 && Marshal.GetLastPInvokeError() != 0 ? null : count;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryCounters
    {
        public uint Size, PageFaults;
        public UIntPtr PeakWorkingSet, WorkingSet, PeakPagedPool, PagedPool, PeakNonPagedPool, NonPagedPool;
        public UIntPtr PagefileUsage, PeakPagefileUsage, PrivateUsage;
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct FileTime
    {
        private readonly uint _low, _high;
        public ulong Ticks => ((ulong)_high << 32) | _low;
    }

    [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentProcess();
    [DllImport("psapi.dll", SetLastError = true)] private static extern bool GetProcessMemoryInfo(IntPtr process, ref MemoryCounters counters, uint size);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GetProcessHandleCount(IntPtr process, out uint count);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GetProcessTimes(IntPtr process, out FileTime created, out FileTime exited, out FileTime kernel, out FileTime user);
    [DllImport("user32.dll", SetLastError = true)] private static extern uint GetGuiResources(IntPtr process, uint flags);
}

[System.Reflection.Obfuscation(Exclude = true, ApplyToMembers = true)]
internal sealed record ProcessPerformanceSample
{
    public long? PhysicalTotalBytes { get; init; }
    public long? PhysicalAvailableBytes { get; init; }
    public long? CommitHeadroomBytes { get; init; }
    public long? PendingWorkItems { get; init; }
    public long? WorkingSetBytes { get; init; }
    public long? PrivateBytes { get; init; }
    public uint? PageFaults { get; init; }
    public uint? Handles { get; init; }
    public uint? GdiObjects { get; init; }
    public uint? UserObjects { get; init; }
    /// <summary>Percent of total logical-CPU capacity. First sample is unknown.</summary>
    public double? CpuPercent { get; init; }
    public int? LogicalProcessors { get; init; }
    public long? ManagedHeapBytes { get; init; }
    public long? ManagedAllocatedBytes { get; init; }
    public int? ManagedGc0 { get; init; }
    public int? ManagedGc1 { get; init; }
    public int? ManagedGc2 { get; init; }

    public ProcessPerformanceSample Normalize() => this with
    {
        PhysicalTotalBytes = PhysicalTotalBytes > 0 ? PhysicalTotalBytes : null,
        PhysicalAvailableBytes = PhysicalAvailableBytes >= 0 && PhysicalAvailableBytes <= PhysicalTotalBytes ? PhysicalAvailableBytes : null,
        CommitHeadroomBytes = CommitHeadroomBytes >= 0 ? CommitHeadroomBytes : null,
        PendingWorkItems = PendingWorkItems >= 0 ? PendingWorkItems : null,
        WorkingSetBytes = WorkingSetBytes >= 0 ? WorkingSetBytes : null,
        PrivateBytes = PrivateBytes >= 0 ? PrivateBytes : null,
        CpuPercent = CpuPercent is { } cpu && double.IsFinite(cpu) ? Math.Clamp(cpu, 0, 100) : null,
        LogicalProcessors = LogicalProcessors is > 0 and <= 4096 ? LogicalProcessors : null,
        ManagedHeapBytes = ManagedHeapBytes >= 0 ? ManagedHeapBytes : null,
        ManagedAllocatedBytes = ManagedAllocatedBytes >= 0 ? ManagedAllocatedBytes : null,
        ManagedGc0 = ManagedGc0 >= 0 ? ManagedGc0 : null, ManagedGc1 = ManagedGc1 >= 0 ? ManagedGc1 : null,
        ManagedGc2 = ManagedGc2 >= 0 ? ManagedGc2 : null,
    };
}
