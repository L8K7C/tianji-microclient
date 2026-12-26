using Tianji.Core.Combat;
using Tianji.Core.Data.Update;

namespace Tianji.Core;

/// <summary>
/// 战斗数据的唯一入口：启动时加载一次，全进程复用。
/// 加载顺序：TIANJI_DATA_DIR（开发后门）→ current → prev（上一代）→ 仓库 protocol/combat/data。
/// 启动器先同步并切换数据，再加载本进程使用的资料；对战期间只读。
/// </summary>
public static class GameData
{
    private static readonly object Gate = new();
    private static string _baseShort = "数据库未加载";
    private static DataStore _store = DataStore.Default;

    public static CombatCatalog? Current { get; private set; }
    public static bool Ready => Current is not null;
    internal static DateTime IconEpochUtc { get; private set; }
    public static string SourceDir { get; private set; } = "";
    public static string StatusText { get; private set; } = "未加载";
    public static string StatusShort { get; private set; } = "数据库未加载";

    /// <summary>
    /// 不含后台更新提示的基础状态（已加载 / 上一代 / 加载失败）。
    /// 设置页把它和 <see cref="UpdateNote"/> 分两行、分颜色绘制，避免长文本压到相邻面板。
    /// </summary>
    public static string BaseShort => _baseShort;

    /// <summary>后台更新追加到状态行的短提示（待重启 / 离线 / 更新失败 / 请更新天机）。</summary>
    public static string? UpdateNote { get; private set; }

    /// <summary>加载完成（成功或失败）或后台更新提示变化后触发；订阅方只刷新文本，不要重新加载。</summary>
    public static event Action? Changed;

    /// <summary>幂等：已加载就直接返回；失败时不反复重试。</summary>
    public static bool EnsureInitialized()
    {
        if (Current is not null) return true;
        return Initialize();
    }

    internal static async Task<string> InitializeForLaunchAsync(CancellationToken cancellationToken,
        DataStore? store = null, UpdateService? service = null)
    {
        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("TIANJI_DATA_DIR")))
            return Initialize() ? "数据库 · 已加载开发资料" : "数据库 · 加载失败";

        store ??= DataStore.Default;
        var channel = SignedCatalogCache.Channel;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        FileStream? lease = null;
        bool synced = false;
        string status;
        string? note = null;
        try
        {
            // 多开共用 next/current，只有持有此锁的启动器可以同步和切换。
            Directory.CreateDirectory(store.Root);
            var lockPath = Path.Combine(store.Root, "launch-update.lock");
            while (lease is null)
            {
                deadline.Token.ThrowIfCancellationRequested();
                try { lease = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
                catch (IOException ex) when ((ex.HResult & 0xFFFF) is 32 or 33)
                { await Task.Delay(150, deadline.Token).ConfigureAwait(false); }
            }

            var promoted = store.PromoteIfReady();
            var update = await (service ?? UpdateService.Default).RunAsync(deadline.Token, force: true,
                discoverOfficialUrl: true).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (update.Phase == UpdatePhase.Ready && channel is null)
                promoted = store.PromoteIfReady();
            synced = update.Phase == UpdatePhase.UpToDate ||
                update.Phase == UpdatePhase.Ready && (channel is not null || promoted.Outcome == PromoteOutcome.Promoted);

            (status, note) = (update.Phase, promoted.Outcome) switch
            {
                (UpdatePhase.Ready, _) when channel is not null => ("数据库 · 已同步", null),
                (_, PromoteOutcome.Promoted) => ("数据库 · 已同步", null),
                (_, PromoteOutcome.Rejected or PromoteOutcome.RolledBack) => ("数据库 · 切换失败，沿用本地资料", "更新失败"),
                (UpdatePhase.UpToDate, _) => ("数据库 · 已是最新", null),
                (UpdatePhase.Disabled, _) => ("数据库 · 使用本地资料", null),
                (UpdatePhase.Blocked, _) => ("数据库 · 需更新天机，沿用本地资料", "请更新天机"),
                (UpdatePhase.Offline, _) => ("数据库 · 离线，沿用本地资料", "离线"),
                (UpdatePhase.Skipped, _) when deadline.IsCancellationRequested => ("数据库 · 同步超时，沿用本地资料", "同步超时"),
                _ => ("数据库 · 更新未完成，沿用本地资料", "更新未完成"),
            };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            lease?.Dispose();
            throw;
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested)
        {
            status = "数据库 · 同步超时，沿用本地资料";
            note = "同步超时";
        }
        catch (Exception)
        {
            status = "数据库 · 更新未完成，沿用本地资料";
            note = "更新未完成";
        }

        using (lease)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!Initialize(force: true, store: store)) return "数据库 · 加载失败";
            if ((synced || status == "数据库 · 已同步") && !(channel is null
                ? SamePath(SourceDir, store.CurrentDir) : SignedCatalogCache.IsGeneration(store, SourceDir)))
            {
                status = "数据库 · 新资料未加载，沿用本地资料";
                note = "新资料未加载";
            }
            IconEpochUtc = default;
            if (lease is not null && synced && note is null)
            {
                try
                {
                    if (channel is null && SamePath(SourceDir, store.CurrentDir) &&
                        store.ReadCurrentManifest(out _) is { } current && DataStore.VerifyFiles(SourceDir, current, out _))
                    {
                        IconEpochUtc = File.GetLastWriteTimeUtc(Path.Combine(SourceDir, DataManifest.FileName));
                        DataStore.RetireTables(store.PrevDir, DataManifest.FileName, signed:false);
                    }
                    else if (channel is not null && SignedCatalogCache.IsGeneration(store, SourceDir))
                    {
                        IconEpochUtc = File.GetLastWriteTimeUtc(Path.Combine(SourceDir, "signed-manifest.json"));
                        SignedCatalogCache.Prune(store, channel, SourceDir);
                    }
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                { System.Diagnostics.Trace.WriteLine("旧资料回收延后：" + e.GetType().Name); }
            }
            SetUpdateNote(note);
            return status;
        }
    }

    /// <summary>
    /// 依次尝试候选目录；current 坏就读 prev，再坏读仓库内置。
    /// <paramref name="store"/> 仅供测试指向临时缓存根目录。
    /// </summary>
    public static bool Initialize(string? dataDir = null, bool force = false, DataStore? store = null)
    {
        lock (Gate)
        {
            if (Current is not null && !force) return true;

            store ??= DataStore.Default;
            _store = store;
            var candidates = ResolveCandidates(dataDir, store);
            var failures = new List<string>();

            foreach (var dir in candidates)
            {
                try
                {
                    if (!DataStore.IsDataDirComplete(dir, out var incomplete))
                        throw new InvalidDataException(incomplete ?? "数据目录不完整");

                    var catalog = CombatCatalog.Load(dir, SignedCatalogCache.IsGeneration(store,dir));
                    if (catalog.SkillCount == 0 || catalog.SpiritCount == 0)
                        throw new InvalidDataException("技能表或精灵表为空");

                    // Codex.Load 内部吞异常，调用前确认两份 JSON 可解析。
                    if (!DataStore.ValidateCodexFiles(dir, out var codexError))
                        throw new InvalidDataException(codexError ?? "图鉴数据不可读");

                    if (SignedCatalogCache.IsGeneration(store, dir)) SignedCatalogCache.Pin(dir);
                    Codex.Load(dir, force);

                    Current = catalog;
                    SourceDir = dir;
                    var isPrev = dataDir is null && !SamePath(dir, store.CurrentDir) && SamePath(dir, store.PrevDir);
                    _baseShort = isPrev
                        ? $"已加载 · 上一代 {catalog.SkillRows:N0} 技能"
                        : $"已加载 · {catalog.SkillRows:N0} 技能";
                    StatusText = _baseShort + $" / {catalog.SpiritRows:N0} 精灵 · {dir}";
                    UpdateNote = dataDir is null ? PendingNote(store) : null;
                    if (dataDir is null && UpdateNote is null)
                        UpdateNote = CurrentSchemaNote(store, dir);
                    StatusShort = string.IsNullOrEmpty(UpdateNote) ? _baseShort : _baseShort + " · " + UpdateNote;
                    Changed?.Invoke();
                    return true;
                }
                catch (Exception ex)
                {
                    failures.Add(Path.GetFileName(dir.TrimEnd(Path.DirectorySeparatorChar)) + ": " + ex.Message);
                }
            }

            Current = null;
            SourceDir = candidates.FirstOrDefault() ?? "";
            StatusText = failures.Count == 0
                ? "未找到 protocol/combat/data"
                : "加载失败: " + string.Join("；", failures);
            StatusShort = failures.Count == 0 ? "数据库未找到" : "数据库加载失败";
            UpdateNote = null;
            _baseShort = StatusShort;
            Changed?.Invoke();
            return false;
        }
    }

    /// <summary>
    /// 后台更新状态变化时调用；只改文本并通知 UI 重绘，不触发重新加载。
    /// 如果 next/ 还等着重启，保留「数据待重启」，不被 TTL/离线提示覆盖。
    /// </summary>
    public static void SetUpdateNote(string? note)
    {
        lock (Gate)
        {
            var pending = PendingNote(_store);
            var effective = string.IsNullOrWhiteSpace(note) ? pending : note;
            if (string.IsNullOrWhiteSpace(effective))
                effective = CurrentSchemaNote(_store, SourceDir);
            if (!string.IsNullOrEmpty(pending) &&
                !string.Equals(effective, pending, StringComparison.Ordinal))
                effective = (effective ?? "") + " · " + pending;

            UpdateNote = string.IsNullOrWhiteSpace(effective) ? null : effective;
            StatusShort = UpdateNote is null ? _baseShort : _baseShort + " · " + UpdateNote;
        }
        Changed?.Invoke();
    }

    private static string? PendingNote(DataStore store)
    {
        // 开发数据目录模式不碰正式缓存，也不提示待重启。
        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("TIANJI_DATA_DIR"))) return null;
        return store.PendingNote();
    }

    /// <summary>当前加载的就是 current/，但 manifest 的 schemaVersion 本客户端不认识。</summary>
    private static string? CurrentSchemaNote(DataStore store, string dir)
    {
        if (!SamePath(dir, store.CurrentDir)) return null;
        var manifest = store.ReadCurrentManifest(out _);
        return manifest is not null && manifest.SchemaVersion != DataManifest.CurrentSchemaVersion
            ? "请更新天机"
            : null;
    }

    private static IReadOnlyList<string> ResolveCandidates(string? dataDir, DataStore store)
    {
        if (!string.IsNullOrWhiteSpace(dataDir))
            return new[] { Path.GetFullPath(dataDir) };

        var list = new List<string>();

        var env = Environment.GetEnvironmentVariable("TIANJI_DATA_DIR");
        if (!string.IsNullOrWhiteSpace(env))
        {
            try { list.Add(Path.GetFullPath(env)); }
            catch { /* 非法路径忽略，继续用缓存 */ }
        }

        if (SignedCatalogCache.Channel is {} channel && SignedCatalogCache.Resolve(store,channel) is {} signed)
            list.Add(signed);
        list.Add(store.CurrentDir);
        list.Add(store.PrevDir);

        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (var i = 0; i < 8 && dir is not null; i++, dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "protocol", "combat", "data");
            if (Directory.Exists(candidate))
            {
                list.Add(candidate);
                break;
            }
        }

        return list
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(Directory.Exists)
            .ToArray();
    }

    private static bool SamePath(string a, string b)
    {
        try { return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase); }
        catch { return false; }
    }
}
