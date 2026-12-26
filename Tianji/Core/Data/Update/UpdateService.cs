using System.Globalization;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Tianji.Core.Data;

namespace Tianji.Core.Data.Update;

public enum UpdatePhase
{
    Idle,
    Disabled,
    Skipped,
    Checking,
    Downloading,
    /// <summary>next/ 已写好，等下次启动切换。</summary>
    Ready,
    UpToDate,
    Offline,
    Failed,
    Blocked,
}

public sealed record UpdateStatus(UpdatePhase Phase, string Text, string? Detail = null)
{
    /// <summary>给状态行用的极短提示；空串表示不改变现有状态。</summary>
    public string ShortNote => Phase switch
    {
        UpdatePhase.Ready => "数据待重启",
        UpdatePhase.Offline => "离线",
        UpdatePhase.Failed => "更新失败",
        UpdatePhase.Blocked => "请更新天机",
        _ => "",
    };
}

public sealed record UpdateOutcome(UpdatePhase Phase, string Text);

public sealed class UpdateServiceOptions
{
    public bool Force { get; set; }
    public bool Disabled { get; set; }
    public string DisabledReason { get; set; } = "自动更新已关闭";
    public TimeSpan CheckInterval { get; set; } = TimeSpan.FromHours(24);
    public TimeSpan RetryBase { get; set; } = TimeSpan.FromMinutes(30);
    public TimeSpan RetryMax { get; set; } = TimeSpan.FromHours(6);
    public int RequiredDocuments { get; set; } = 26;
    public int RequiredWeatherRows { get; set; } = 26;

    /// <summary>仅测试/支持用：限制下载字节必须是这个 SHA-256。</summary>
    public string? ExpectedAngelSha256 { get; set; }

    public static UpdateServiceOptions FromEnvironment()
    {
        var options = new UpdateServiceOptions();
        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("TIANJI_DATA_DIR")))
        {
            options.Disabled = true;
            options.DisabledReason = "开发数据目录，自动更新关闭";
        }
        if (IsTruthy(Environment.GetEnvironmentVariable("TIANJI_NO_UPDATE")))
        {
            options.Disabled = true;
            options.DisabledReason = "自动更新已关闭";
        }
        if (IsTruthy(Environment.GetEnvironmentVariable("TIANJI_FORCE_UPDATE")))
            options.Force = true;
        return options;
    }

    private static bool IsTruthy(string? value) =>
        value is not null &&
        (value.Equals("1", StringComparison.OrdinalIgnoreCase) ||
         value.Equals("true", StringComparison.OrdinalIgnoreCase) ||
         value.Equals("yes", StringComparison.OrdinalIgnoreCase));
}

/// <summary>update-state.json：上次检查/结果/协商信息/失败退避。</summary>
public sealed class UpdateState
{
    public DateTimeOffset? LastCheckUtc { get; set; }
    public DateTimeOffset? LastSuccessUtc { get; set; }
    public string? LastResult { get; set; }
    public string? LastError { get; set; }
    public string? ETag { get; set; }
    public string? LastModified { get; set; }
    public long? ContentLength { get; set; }
    public string? SourceVersion { get; set; }
    public string? SourceSha256 { get; set; }
    public int Failures { get; set; }
    public DateTimeOffset? NextAttemptUtc { get; set; }

    [JsonIgnore]
    public RemoteValidators Validators => new(ETag, LastModified, ContentLength);
}

/// <summary>转换结果的安全阀：空表、天气条数、单表掉量 &gt; 20%。</summary>
public static class DataUpdatePolicy
{
    public const double MaxDropRatio = 0.20;

    public static string? Check(ManifestCounts fresh, ManifestCounts? baseline, int weatherRows, int requiredWeatherRows = 26)
    {
        ArgumentNullException.ThrowIfNull(fresh);

        if (fresh.Skills == 0) return "技能表为空";
        if (fresh.Spirits == 0) return "精灵表为空";
        if (weatherRows != requiredWeatherRows)
            return $"天气表 {weatherRows} 条，应为 {requiredWeatherRows}";
        if (fresh.Weathers != requiredWeatherRows)
            return $"天气表计数 {fresh.Weathers}，应为 {requiredWeatherRows}";
        if (baseline is null) return null;

        var pairs = new (string Name, int Fresh, int Base)[]
        {
            ("技能", fresh.Skills, baseline.Skills),
            ("技能 id", fresh.SkillIds, baseline.SkillIds),
            ("精灵", fresh.Spirits, baseline.Spirits),
            ("精灵 id", fresh.SpiritIds, baseline.SpiritIds),
            ("道具", fresh.Items, baseline.Items),
            ("技能描述", fresh.SkillDesc, baseline.SkillDesc),
            ("天赋", fresh.Talents, baseline.Talents),
        };

        foreach (var (name, current, previous) in pairs)
        {
            if (previous <= 0) continue;
            if (current < previous * (1 - MaxDropRatio))
                return $"{name} {current:N0} 条，较当前 {previous:N0} 条下降超过 20%";
        }
        return null;
    }
}

/// <summary>
/// P1 的调度器：24h TTL（每次客户端启动会强制检查一次）→ 下载/校验/转换 → 写 next/ → 状态事件。
/// 不切表、不重启、不弹窗；战斗中也不会碰 current/。
/// </summary>
public sealed class UpdateService
{
    private static readonly Lazy<UpdateService> LazyDefault = new(() =>
        new UpdateService(DataStore.Default, new AngelUpdateClient(), options: UpdateServiceOptions.FromEnvironment()));

    private static readonly JsonSerializerOptions StateOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
    };

    private readonly DataStore _store;
    private readonly AngelUpdateClient _client;
    private readonly UpdateServiceOptions _options;
    private readonly Func<DateTimeOffset> _now;
    private int _running;

    public UpdateService(
        DataStore store,
        AngelUpdateClient client,
        Func<DateTimeOffset>? clock = null,
        UpdateServiceOptions? options = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _now = clock ?? (() => DateTimeOffset.UtcNow);
        _options = options ?? new UpdateServiceOptions();
    }

    public static UpdateService Default => LazyDefault.Value;

    public UpdateState State { get; private set; } = new();
    public UpdateStatus Status { get; private set; } = new(UpdatePhase.Idle, "尚未检查");

    /// <summary>后台线程触发；订阅方只应改状态文本，不要弹窗。</summary>
    public event Action<UpdateStatus>? StatusChanged;

    /// <summary>窗口起来后调用；立即返回，不阻塞 UI/战斗。</summary>
    public void StartBackground(bool force = false)
    {
        if (_options.Disabled)
        {
            Set(UpdatePhase.Disabled, _options.DisabledReason);
            return;
        }

        _ = Task.Run(async () =>
        {
            try { await RunAsync(force: force).ConfigureAwait(false); }
            catch (Exception ex) { Set(UpdatePhase.Failed, "更新失败: " + ex.Message); }
        });
    }

    public async Task<UpdateOutcome> RunAsync(CancellationToken ct = default, bool force = false, bool discoverOfficialUrl = false)
    {
        if (Interlocked.Exchange(ref _running, 1) == 1)
            return new UpdateOutcome(UpdatePhase.Skipped, "更新已在运行");

        try
        {
            if (_options.Disabled)
                return Set(UpdatePhase.Disabled, _options.DisabledReason);

            var now = _now();
            var state = LoadState();
            State = state;
            force |= _options.Force;

            // schema 检查不联网，放在 TTL 之前：即使刚检查过，也要提示版本不兼容。
            var schemaProblem = CheckCurrentSchema();
            if (schemaProblem is not null)
                return Set(UpdatePhase.Blocked, schemaProblem);

            var pendingManifest = _store.ReadNextManifest(out _);
            if (pendingManifest is not null &&
                pendingManifest.SchemaVersion != DataManifest.CurrentSchemaVersion)
                return Set(UpdatePhase.Blocked, "已有更新版本的数据待切换，请更新天机");

            if (!force)
            {
                if (state.LastCheckUtc is { } lastCheck && now - lastCheck < _options.CheckInterval)
                    return Set(UpdatePhase.Skipped, "24 小时内已检查");
                if (state.NextAttemptUtc is { } nextAttempt && nextAttempt > now)
                    return Set(UpdatePhase.Skipped, "等待下次重试");
            }

            Set(UpdatePhase.Checking, "检查更新…");
            if (SignedCatalogCache.Channel is {} channel)
            {
                try
                {
                    bool updated = await SignedCatalogCache.RefreshAsync(_store, channel, ct).ConfigureAwait(false);
                    state.LastCheckUtc = state.LastSuccessUtc = now;
                    state.LastResult = updated ? "ready" : "unchanged";
                    state.Failures = 0;
                    state.NextAttemptUtc = null;
                    SaveState(state);
                    return updated ? Set(UpdatePhase.Ready,"数据待重启") : Set(UpdatePhase.UpToDate,"已是最新");
                }
                catch (Exception ex) when (!ct.IsCancellationRequested) { return Fail(state,ex,"签名数据表"); }
            }
            UpdateCheck check;
            var sourceUrl = _client.AngelUrl;
            RemoteValidators? validators = state.Validators;
            bool verified = true;
            try
            {
                if (discoverOfficialUrl)
                {
                    sourceUrl = await _client.ReadOfficialAngelUrlAsync(ct).ConfigureAwait(false);
                    var current = _store.ReadCurrentManifest(out _);
                    verified = current is not null && DataStore.VerifyFiles(_store.CurrentDir, current, out _);
                    if (!verified || current is null || current.SourceUrl != sourceUrl || current.SourceSha256 != state.SourceSha256)
                        validators = null;
                }
                check = await _client.CheckAsync(validators, ct, sourceUrl).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                return Fail(state, ex, "检查");
            }

            state.LastCheckUtc = now;

            if (check.Outcome == CheckOutcome.Unchanged && !verified)
                return Fail(state, new InvalidDataException("本地表未通过校验，远端未返回可用数据"), "校验");
            if (check.Outcome == CheckOutcome.Unchanged)
            {
                state.ETag = check.Validators.ETag ?? state.ETag;
                state.LastModified = check.Validators.LastModified ?? state.LastModified;
                state.ContentLength = check.Validators.ContentLength ?? state.ContentLength;
                state.LastResult = "unchanged";
                state.LastError = null;
                state.Failures = 0;
                state.NextAttemptUtc = null;
                SaveState(state);
                Log("未变化");
                return Set(UpdatePhase.UpToDate, "已是最新");
            }

            Set(UpdatePhase.Downloading, "下载数据…");

            byte[] angelBytes;
            long? angelDeclared;
            byte[] weatherBytes;
            try
            {
                if (check.Body is not null)
                {
                    angelBytes = check.Body;
                    angelDeclared = check.Validators.ContentLength;
                }
                else
                {
                    var asset = await _client.DownloadAsync(sourceUrl, ct).ConfigureAwait(false);
                    angelBytes = asset.Bytes;
                    angelDeclared = asset.DeclaredLength;
                }

                var weather = await _client.DownloadAsync(_client.WeatherUrl, ct).ConfigureAwait(false);
                weatherBytes = weather.Bytes;
                if (weather.DeclaredLength is long weatherLength && weatherLength > 0 &&
                    weatherLength != weatherBytes.LongLength)
                    throw new InvalidDataException("天气文件字节长度不符");
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                return Fail(state, ex, "下载");
            }

            // HEAD 可能给 Content-Length: 0；只有正数才拿来对账。
            if (angelDeclared is long declared && declared > 0 && declared != angelBytes.LongLength)
                return Fail(state, new InvalidDataException(
                    $"数据字节长度不符（{angelBytes.LongLength:N0} ≠ {declared:N0}）"), "校验");

            var sha = DataStore.Sha256Bytes(angelBytes);
            if (!string.IsNullOrWhiteSpace(_options.ExpectedAngelSha256) &&
                !string.Equals(sha, _options.ExpectedAngelSha256, StringComparison.OrdinalIgnoreCase))
                return Fail(state, new InvalidDataException("SHA-256 与预期不符"), "校验");

            // 服务端不返回 ETag、HEAD 每次都 200 时，用 SHA 判断内容其实没变，别重复写 next。
            var currentManifest = _store.ReadCurrentManifest(out _);
            if (verified && (!discoverOfficialUrl || currentManifest?.SourceUrl == sourceUrl) &&
                currentManifest?.SourceSha256 is { Length: 64 } currentSha &&
                string.Equals(currentSha, sha, StringComparison.OrdinalIgnoreCase))
            {
                state.LastCheckUtc = now;
                state.LastResult = "unchanged";
                state.LastError = null;
                state.Failures = 0;
                state.NextAttemptUtc = null;
                state.ETag = check.Validators.ETag ?? state.ETag;
                state.LastModified = check.Validators.LastModified ?? state.LastModified;
                state.ContentLength = check.Validators.ContentLength ?? state.ContentLength;
                SaveState(state);
                Log("内容未变（SHA 相同）");
                return Set(UpdatePhase.UpToDate, "已是最新");
            }

            IReadOnlyList<string> documents;
            CombatTables tables;
            try
            {
                documents = AngelConfigReader.ReadDocuments(angelBytes);
                if (documents.Count != _options.RequiredDocuments)
                    throw new InvalidDataException(
                        $"配置文档 {documents.Count} 份，应为 {_options.RequiredDocuments}");

                var weatherXml = Encoding.UTF8.GetString(weatherBytes).TrimStart('\uFEFF');
                tables = CombatTableBuilder.Build(documents, weatherXml);
            }
            catch (Exception ex)
            {
                return Fail(state, ex, "转换");
            }

            var counts = ManifestCounts.FromTables(tables);
            var guard = DataUpdatePolicy.Check(counts, CurrentCounts(), tables.WeatherRows, _options.RequiredWeatherRows);
            if (guard is not null)
                return Fail(state, new InvalidDataException(guard), "安全阀");

            var sourceVersion = AngelUpdateClient.VersionFromUrl(sourceUrl);
            var manifest = new DataManifest
            {
                SchemaVersion = DataManifest.CurrentSchemaVersion,
                SourceVersion = sourceVersion,
                SourceSha256 = sha,
                GeneratedAt = now.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
                SourceUrl = sourceUrl,
                SourceBytes = angelBytes.LongLength,
                Counts = counts,
            };

            ct.ThrowIfCancellationRequested();
            var writeError = _store.WriteNext(tables, manifest);
            if (writeError is not null)
                return Fail(state, new InvalidDataException(writeError), "写入");

            state.LastCheckUtc = now;
            state.LastSuccessUtc = now;
            state.LastResult = "updated";
            state.LastError = null;
            state.Failures = 0;
            state.NextAttemptUtc = null;
            state.SourceVersion = sourceVersion;
            state.SourceSha256 = sha;
            // 只有真正写进 next/ 之后才持久化新的协商信息；否则下载失败后
            // 下一次 HEAD 会拿新 ETag 换来 304，永远重试不到这份数据。
            state.ETag = check.Validators.ETag ?? validators?.ETag;
            state.LastModified = check.Validators.LastModified ?? validators?.LastModified;
            state.ContentLength = check.Validators.ContentLength ?? validators?.ContentLength;
            SaveState(state);
            Log($"已写 next：版本 {sourceVersion}，SHA {sha}");
            return Set(UpdatePhase.Ready, $"数据已下载，重启生效（版本 {sourceVersion}）");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return Set(UpdatePhase.Skipped, "已取消");
        }
        catch (Exception ex)
        {
            return Set(UpdatePhase.Failed, "更新失败: " + ex.Message);
        }
        finally
        {
            Interlocked.Exchange(ref _running, 0);
        }
    }

    private string? CheckCurrentSchema()
    {
        var manifest = _store.ReadCurrentManifest(out _);
        if (manifest is null) return null;
        return manifest.SchemaVersion == DataManifest.CurrentSchemaVersion
            ? null
            : $"当前数据 schemaVersion={manifest.SchemaVersion}，请更新天机";
    }

    private ManifestCounts? CurrentCounts()
    {
        var manifest = _store.ReadCurrentManifest(out _);
        if (manifest?.Counts is { IsEmpty: false } counts) return counts;
        return Directory.Exists(_store.CurrentDir) ? DataStore.TryCountsForDirectory(_store.CurrentDir) : null;
    }

    private UpdateOutcome Fail(UpdateState state, Exception ex, string stage)
    {
        state.LastCheckUtc ??= _now();
        state.Failures++;
        state.LastResult = "failed";
        state.LastError = ex.Message;
        state.NextAttemptUtc = _now() + RetryDelay(state.Failures);
        SaveState(state);

        var offline = ex is TaskCanceledException or OperationCanceledException or SocketException ||
                      ex is HttpRequestException { StatusCode: null };
        var text = offline
            ? "离线，沿用旧数据"
            : $"更新失败（{stage}）：{ex.Message}，沿用旧数据";
        Log(text);
        return Set(offline ? UpdatePhase.Offline : UpdatePhase.Failed, text, ex.Message);
    }

    private TimeSpan RetryDelay(int failures)
    {
        var factor = Math.Pow(2, Math.Min(Math.Max(failures - 1, 0), 8));
        var seconds = Math.Min(_options.RetryBase.TotalSeconds * factor, _options.RetryMax.TotalSeconds);
        return TimeSpan.FromSeconds(Math.Max(seconds, 1));
    }

    private UpdateOutcome Set(UpdatePhase phase, string text, string? detail = null)
    {
        var status = new UpdateStatus(phase, text, detail);
        Status = status;
        try { StatusChanged?.Invoke(status); } catch { /* 状态订阅方自己负责不抛 */ }
        return new UpdateOutcome(phase, text);
    }

    private UpdateState LoadState()
    {
        try
        {
            if (!File.Exists(_store.StatePath)) return new UpdateState();
            var state = JsonSerializer.Deserialize<UpdateState>(File.ReadAllText(_store.StatePath), StateOptions);
            return state ?? new UpdateState();
        }
        catch
        {
            return new UpdateState();
        }
    }

    private void SaveState(UpdateState state)
    {
        try
        {
            Directory.CreateDirectory(_store.Root);
            var temp = _store.StatePath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(state, StateOptions), new UTF8Encoding(false));
            File.Move(temp, _store.StatePath, overwrite: true);
        }
        catch { /* 状态写不进去不能影响游戏 */ }
    }

    /// <summary>单文件滚动：超过 256 KB 转成 update.log.1。</summary>
    private void Log(string message)
    {
        try
        {
            Directory.CreateDirectory(_store.Root);
            var info = new FileInfo(_store.LogPath);
            if (info.Exists && info.Length > 256 * 1024)
                File.Move(_store.LogPath, _store.LogPath + ".1", overwrite: true);
            File.AppendAllText(_store.LogPath,
                _now().ToString("O", CultureInfo.InvariantCulture) + " " + message + Environment.NewLine);
        }
        catch { /* 日志失败忽略 */ }
    }
}
