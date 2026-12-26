namespace Tianji.Core.Behavior;

/// <summary>
/// 宠物的技能或血脉 ID 的内存快照和单后台持久化器。调用方不能在 load/save 中改写传入数组。
/// 读写委托只在唯一 worker 执行，锁内不等待磁盘、JSON、重试或 worker。
/// </summary>
public sealed class PetSkillCache : IDisposable
{
    private readonly object _sync = new();
    private readonly Dictionary<uint, ushort[]> _map = new();
    private readonly Func<Dictionary<uint, ushort[]>> _load;
    private readonly Action<IReadOnlyDictionary<uint, ushort[]>> _save;
    private readonly SemaphoreSlim _wake = new(0, 1);
    private readonly CancellationTokenSource _stop = new();
    private readonly TaskCompletionSource<bool> _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly int _coalesceMilliseconds, _retryMilliseconds, _maxRetryMilliseconds;
    private Task? _worker;
    private long _version, _savedVersion;
    private bool _loaded, _stopping;

    public PetSkillCache(Func<Dictionary<uint, ushort[]>> load,
        Action<IReadOnlyDictionary<uint, ushort[]>> save,
        int coalesceMilliseconds = 200, int retryMilliseconds = 250, int maxRetryMilliseconds = 30_000)
    {
        _load = load ?? throw new ArgumentNullException(nameof(load));
        _save = save ?? throw new ArgumentNullException(nameof(save));
        _coalesceMilliseconds = Math.Clamp(coalesceMilliseconds, 0, 1000);
        _retryMilliseconds = Math.Clamp(retryMilliseconds, 1, 30_000);
        _maxRetryMilliseconds = Math.Clamp(maxRetryMilliseconds, _retryMilliseconds, 30_000);
    }

    /// <summary>只启动一次；不会在调用线程读取或导入文件。</summary>
    public void Warm()
    {
        lock (_sync) StartWorkerLocked();
    }

    /// <summary>
    /// 成功合并历史才返回 true；临时失败由后台重试。取消只结束本次等待，保留共享预热。
    /// UI 应异步等待并检查窗口/连接身份，实时快照有技能时无需等待本缓存。
    /// </summary>
    public Task<bool> EnsureLoadedAsync(CancellationToken cancellationToken = default)
    {
        Warm();
        return cancellationToken.CanBeCanceled ? _ready.Task.WaitAsync(cancellationToken) : _ready.Task;
    }

    /// <summary>马上更新内存；最多比较四个 ID，重复内容不复制数组、不排额外任务。</summary>
    public void Learn(uint species, ushort[]? skillIds) => LearnIds(species, skillIds);

    internal void LearnSingle(uint species, ushort id)
    {
        Span<ushort> entry = stackalloc ushort[1];
        entry[0] = id;
        LearnIds(species, entry);
    }

    private void LearnIds(uint species, ReadOnlySpan<ushort> skillIds)
    {
        if (species == 0 || skillIds.IsEmpty) return;
        int count = Math.Min(4, skillIds.Length);
        bool any = false;
        for (int i = 0; i < count; i++) any |= skillIds[i] != 0;
        if (!any) return;
        lock (_sync)
        {
            if (_stopping) return;
            if (_map.TryGetValue(species, out var old) && old.Length == count)
            {
                bool equal = true;
                for (int i = 0; i < count; i++) equal &= old[i] == skillIds[i];
                if (equal) return;
            }
            var copy = new ushort[count];
            skillIds[..count].CopyTo(copy);
            _map[species] = copy;
            _version++;
            StartWorkerLocked();
            SignalLocked();
        }
    }

    /// <summary>只读内存；副本不让调用方修改后台即将保存的技能。</summary>
    public ushort[] Known(uint species)
    {
        lock (_sync)
            return _map.TryGetValue(species, out var skills) ? (ushort[])skills.Clone() : Array.Empty<ushort>();
    }

    internal ushort KnownSingle(uint species)
    {
        lock (_sync)
            return _map.TryGetValue(species, out var ids) ? ids[0] : (ushort)0;
    }

    /// <summary>
    /// 停止接收新 Learn，唤醒 worker 尝试保存一次当前脏数据；最多等待一秒。
    /// false 表示仍在 IO 或没有确认保存；绝不改为调用线程写盘。
    /// 同步文件 IO 无法被强制中断，超时后 worker 仍可自然结束。
    /// </summary>
    public bool Shutdown(int timeoutMilliseconds = 200)
    {
        Task? worker;
        lock (_sync)
        {
            _stopping = true;
            worker = _worker;
            _ready.TrySetResult(_loaded);
        }
        _stop.Cancel();
        if (worker is not null)
        {
            try { if (!worker.Wait(Math.Clamp(timeoutMilliseconds, 0, 1000))) return false; }
            catch (AggregateException) { return false; }
        }
        lock (_sync) return _version == _savedVersion;
    }

    public void Dispose() => Shutdown();

    private void StartWorkerLocked()
    {
        if (!_stopping && _worker is null) _worker = Task.Run(WorkAsync);
    }

    private void SignalLocked()
    {
        // 所有 Release 均在同一把锁内，计数最多为一，Learn 不积压任务或旧快照。
        if (_wake.CurrentCount == 0) _wake.Release();
    }

    private async Task WorkAsync()
    {
        int failures = 0;
        try
        {
            while (true)
            {
                bool loaded, stopping;
                lock (_sync) { loaded = _loaded; stopping = _stopping; }
                if (!loaded)
                {
                    if (stopping) return;
                    try
                    {
                        var disk = Normalize(_load());
                        lock (_sync)
                        {
                            // load 未完成前，map 只有本次 Learn；迟到旧数据不能覆盖它。
                            foreach (var entry in disk) _map.TryAdd(entry.Key, entry.Value);
                            _loaded = true;
                        }
                        _ready.TrySetResult(true);
                        failures = 0;
                    }
                    catch (Exception)
                    {
                        // 读失败不是空库成功：保留 dirty，完全禁止先写后读覆盖历史。
                        if (!await BackOffAsync(failures).ConfigureAwait(false)) return;
                        failures = Math.Min(failures + 1, 10);
                        continue;
                    }
                }

                bool dirty;
                lock (_sync) { dirty = _version != _savedVersion; stopping = _stopping; }
                if (!dirty)
                {
                    if (stopping) return;
                    try { await _wake.WaitAsync(_stop.Token).ConfigureAwait(false); }
                    catch (OperationCanceledException) { }
                    continue;
                }

                // 每批只延迟一次；持续 Learn 不会把保存时间不断往后拖。
                if (!stopping && _coalesceMilliseconds > 0)
                {
                    try { await Task.Delay(_coalesceMilliseconds, _stop.Token).ConfigureAwait(false); }
                    catch (OperationCanceledException) { }
                }
                Dictionary<uint, ushort[]> snapshot;
                long version;
                lock (_sync)
                {
                    // 内部数组只替换、不修改；浅复制后可在锁外序列化稳定快照。
                    snapshot = new Dictionary<uint, ushort[]>(_map);
                    version = _version;
                }
                try
                {
                    _save(snapshot);
                    lock (_sync) _savedVersion = version;
                    failures = 0;
                }
                catch (Exception)
                {
                    if (!await BackOffAsync(failures).ConfigureAwait(false)) return;
                    failures = Math.Min(failures + 1, 10);
                }
            }
        }
        finally { _ready.TrySetResult(false); }
    }

    private async Task<bool> BackOffAsync(int failures)
    {
        // 最多一个延迟任务；失败不会创建额外 worker，也不会在 UI 快速重试。
        int milliseconds = (int)Math.Min(_maxRetryMilliseconds,
            (long)_retryMilliseconds << Math.Min(failures, 10));
        try { await Task.Delay(milliseconds, _stop.Token).ConfigureAwait(false); return true; }
        catch (OperationCanceledException) { return false; }
    }

    private static Dictionary<uint, ushort[]> Normalize(Dictionary<uint, ushort[]> source)
    {
        if (source is null) throw new InvalidDataException("技能缓存读取没有返回内容。");
        var result = new Dictionary<uint, ushort[]>();
        foreach (var entry in source)
        {
            var skills = entry.Value;
            if (entry.Key == 0 || skills is null || skills.Length == 0) continue;
            int count = Math.Min(4, skills.Length);
            bool any = false;
            for (int i = 0; i < count; i++) any |= skills[i] != 0;
            if (!any) continue;
            var copy = new ushort[count];
            Array.Copy(skills, copy, count);
            result[entry.Key] = copy;
        }
        return result;
    }
}
