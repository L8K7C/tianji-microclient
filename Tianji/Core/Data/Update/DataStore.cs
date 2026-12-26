using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Tianji.Core.Combat;

namespace Tianji.Core.Data.Update;

public enum PromoteOutcome
{
    /// <summary>没有 next/，什么都没做。</summary>
    None,
    Promoted,
    /// <summary>next 不完整/不合法，已隔离，current 未动。</summary>
    Rejected,
    /// <summary>schemaVersion 不认识，保留 next 等新客户端。</summary>
    Blocked,
    /// <summary>移动过程中失败，已把 prev 还原成 current。</summary>
    RolledBack,
}

public sealed record PromoteResult(PromoteOutcome Outcome, string Message, DataManifest? Manifest = null);

/// <summary>
/// `%APPDATA%\Tianji\data` 的目录管家：current / next / prev / source 路径、
/// next 的完整性校验、启动时原子切换、坏 next 隔离。
/// 运行期只写 next/（以及 update-state.json 自身），从不写 current/。
/// </summary>
public sealed class DataStore
{
    private static readonly object DefaultGate = new();
    private static DataStore? _default;

    private readonly object _gate = new();

    public DataStore(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        Root = Path.GetFullPath(root);
    }

    /// <summary>`%APPDATA%\Tianji\data`；测试用构造函数指定临时根目录。</summary>
    public static DataStore Default
    {
        get
        {
            lock (DefaultGate)
            {
                return _default ??= new DataStore(Path.Combine(Tianji.Core.AppConfig.OwnDir, "data"));
            }
        }
    }

    public string Root { get; }
    public string CurrentDir => Path.Combine(Root, "current");
    public string NextDir => Path.Combine(Root, "next");
    public string PrevDir => Path.Combine(Root, "prev");
    public string SourceDir => Path.Combine(Root, "source");
    public string StatePath => Path.Combine(Root, "update-state.json");
    public string LogPath => Path.Combine(Root, "update.log");

    public static IReadOnlyList<string> DataFileNames => CombatTableWriter.FileNames;

    // ---------------- 基础校验 ----------------

    /// <summary>六份运行期 JSON 是否齐全且非空（不解析内容）。</summary>
    public static bool IsDataDirComplete(string? dir, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(dir)) { error = "数据目录为空"; return false; }
        try
        {
            if (!Directory.Exists(dir)) { error = "数据目录不存在: " + dir; return false; }
            foreach (var name in DataFileNames)
            {
                var path = Path.Combine(dir, name);
                if (!File.Exists(path)) { error = "缺少 " + name; return false; }
                if (new FileInfo(path).Length == 0) { error = name + " 为空"; return false; }
            }
            return true;
        }
        catch (Exception ex)
        {
            error = "数据目录不可读: " + ex.Message;
            return false;
        }
    }

    /// <summary>六份 JSON 的顶层结构（数组 / 对象）。</summary>
    public static bool ValidateJsonFiles(string? dir, out string? error)
    {
        if (!IsDataDirComplete(dir, out error)) return false;
        try
        {
            foreach (var name in new[] { CombatTableWriter.SkillsFile, CombatTableWriter.SpiritsFile, CombatTableWriter.ItemsFile, CombatTableWriter.WeathersFile })
            {
                using var doc = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(dir!, name)));
                if (doc.RootElement.ValueKind != JsonValueKind.Array)
                {
                    error = name + " 不是数组";
                    return false;
                }
            }
            foreach (var name in new[] { CombatTableWriter.SkillDescFile, CombatTableWriter.TalentsFile })
            {
                using var doc = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(dir!, name)));
                if (doc.RootElement.ValueKind != JsonValueKind.Object)
                {
                    error = name + " 不是对象";
                    return false;
                }
            }
            return true;
        }
        catch (Exception ex)
        {
            error = "JSON 不可读: " + ex.Message;
            return false;
        }
    }

    /// <summary>
    /// Codex 的两份 JSON 单独校验。`Codex.Load` 有 `_loaded` 短路且内部吞异常，
    /// 所以必须先在调用前确认这两份能解析，否则失败后无法回退。
    /// </summary>
    public static bool ValidateCodexFiles(string? dir, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(dir)) { error = "数据目录为空"; return false; }
        try
        {
            foreach (var name in new[] { CombatTableWriter.SkillDescFile, CombatTableWriter.TalentsFile })
            {
                var path = Path.Combine(dir, name);
                if (!File.Exists(path)) { error = "缺少 " + name; return false; }
                using var doc = JsonDocument.Parse(File.ReadAllBytes(path));
                if (doc.RootElement.ValueKind != JsonValueKind.Object)
                {
                    error = name + " 不是对象";
                    return false;
                }
            }
            return true;
        }
        catch (Exception ex)
        {
            error = "图鉴 JSON 不可读: " + ex.Message;
            return false;
        }
    }

    public static string Sha256File(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    public static string Sha256Bytes(ReadOnlySpan<byte> bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    // ---------------- manifest ----------------

    public DataManifest? ReadManifest(string dir, out string? error) => DataManifest.TryRead(dir, out error);
    public DataManifest? ReadCurrentManifest(out string? error) => DataManifest.TryRead(CurrentDir, out error);
    public DataManifest? ReadNextManifest(out string? error) => DataManifest.TryRead(NextDir, out error);

    public bool HasPendingNext()
    {
        if (!Directory.Exists(NextDir)) return false;
        try { return Directory.EnumerateFileSystemEntries(NextDir).Any(); }
        catch { return false; }
    }

    /// <summary>给状态行用的短提示：有 next 时提示「数据待重启」，schema 不认识时提示更新客户端。</summary>
    public string? PendingNote()
    {
        if (!HasPendingNext()) return null;
        var manifest = ReadNextManifest(out _);
        if (manifest is null) return "数据待重启";
        return manifest.SchemaVersion == DataManifest.CurrentSchemaVersion ? "数据待重启" : "请更新天机";
    }

    /// <summary>当前数据的条数基准；优先 manifest，旧 current（无 manifest）直接数 JSON。</summary>
    public static ManifestCounts? TryCountsForDirectory(string dir)
    {
        if (!Directory.Exists(dir)) return null;
        var manifest = DataManifest.TryRead(dir, out _);
        if (manifest?.Counts is { IsEmpty: false } counts) return counts;

        try
        {
            var skills = CountArray(Path.Combine(dir, CombatTableWriter.SkillsFile), out var skillIds);
            var spirits = CountArray(Path.Combine(dir, CombatTableWriter.SpiritsFile), out var spiritIds);
            var items = CountArray(Path.Combine(dir, CombatTableWriter.ItemsFile), out _);
            var weathers = CountArray(Path.Combine(dir, CombatTableWriter.WeathersFile), out _);
            return new ManifestCounts
            {
                Skills = skills, SkillIds = skillIds,
                Spirits = spirits, SpiritIds = spiritIds,
                Items = items, Weathers = weathers,
                SkillDesc = CountObject(Path.Combine(dir, CombatTableWriter.SkillDescFile)),
                Talents = CountObject(Path.Combine(dir, CombatTableWriter.TalentsFile)),
            };
        }
        catch
        {
            return null;
        }
    }

    private static int CountArray(string path, out int distinctIds)
    {
        distinctIds = 0;
        using var doc = JsonDocument.Parse(File.ReadAllBytes(path));
        if (doc.RootElement.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException(Path.GetFileName(path) + " 不是数组");

        var ids = new HashSet<string>(StringComparer.Ordinal);
        var count = 0;
        foreach (var element in doc.RootElement.EnumerateArray())
        {
            count++;
            if (element.ValueKind == JsonValueKind.Object && element.TryGetProperty("id", out var id))
                ids.Add(id.GetRawText());
        }
        distinctIds = ids.Count;
        return count;
    }

    private static int CountObject(string path)
    {
        using var doc = JsonDocument.Parse(File.ReadAllBytes(path));
        if (doc.RootElement.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException(Path.GetFileName(path) + " 不是对象");
        var count = 0;
        foreach (var _ in doc.RootElement.EnumerateObject()) count++;
        return count;
    }

    internal static bool VerifyFiles(string dir, DataManifest manifest, out string? error)
    {
        error = null;
        foreach (var name in DataFileNames)
        {
            if (!manifest.Files.TryGetValue(name, out var expected) || string.IsNullOrWhiteSpace(expected))
            {
                error = "manifest 缺少 " + name + " 的哈希";
                return false;
            }
            var path = Path.Combine(dir, name);
            if (!File.Exists(path)) { error = "缺少 " + name; return false; }
            var actual = Sha256File(path);
            if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
            {
                error = name + " 哈希不符";
                return false;
            }
        }
        return true;
    }

    // 仅回收由本程序写入的已退役表，不递归，不跟随目录链接，也不碰用户附加文件。
    internal static void RetireTables(string dir, string receipt, bool signed)
    {
        var folder = new DirectoryInfo(dir);
        if (!folder.Exists || folder.Attributes.HasFlag(FileAttributes.ReparsePoint)) return;
        var names = DataFileNames.Append(receipt).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (signed) names.Add("attr_chart.json");
        var files = folder.GetFileSystemInfos();
        if (!File.Exists(Path.Combine(dir, receipt)) || files.Any(f => !names.Contains(f.Name)
            || (f.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)) return;
        // 签名代可能仍由其他窗口延迟读表，先删除收据，遇到共享锁即停止。
        File.Delete(Path.Combine(dir, receipt));
        foreach (var file in files)
            if (!file.Name.Equals(receipt, StringComparison.OrdinalIgnoreCase)) File.Delete(file.FullName);
        Directory.Delete(dir, recursive: false);
    }

    /// <summary>manifest + 六份 JSON 的完整回读：哈希、CombatCatalog 条数、Codex 两份条数。</summary>
    public static bool VerifyDataDir(string dir, DataManifest manifest, out string? error)
    {
        error = null;
        if (manifest.SchemaVersion != DataManifest.CurrentSchemaVersion)
        {
            error = $"schemaVersion={manifest.SchemaVersion}，本客户端只支持 {DataManifest.CurrentSchemaVersion}";
            return false;
        }
        if (string.IsNullOrWhiteSpace(manifest.SourceSha256) || manifest.SourceSha256.Length != 64)
        {
            error = "manifest 缺少有效的 sourceSha256";
            return false;
        }
        if (!VerifyFiles(dir, manifest, out error)) return false;

        CombatCatalog catalog;
        try
        {
            catalog = CombatCatalog.Load(dir);
        }
        catch (Exception ex)
        {
            error = "CombatCatalog 回读失败: " + ex.Message;
            return false;
        }

        var c = manifest.Counts;
        if (catalog.SkillRows != c.Skills || catalog.SkillCount != c.SkillIds ||
            catalog.SpiritRows != c.Spirits || catalog.SpiritCount != c.SpiritIds ||
            catalog.ItemCount != c.Items || catalog.WeatherCount != c.Weathers)
        {
            error = $"条数与 manifest 不符（catalog {catalog.SkillRows}/{catalog.SkillCount} 技能, " +
                    $"{catalog.SpiritRows}/{catalog.SpiritCount} 精灵, {catalog.ItemCount} 道具, {catalog.WeatherCount} 天气）";
            return false;
        }

        if (c.SkillDesc <= 0 || c.Talents <= 0)
        {
            error = "manifest 的 skillDesc/talents 条数无效";
            return false;
        }
        try
        {
            if (CountObject(Path.Combine(dir, CombatTableWriter.SkillDescFile)) != c.SkillDesc)
            {
                error = "skill_desc.json 条数与 manifest 不符";
                return false;
            }
            if (CountObject(Path.Combine(dir, CombatTableWriter.TalentsFile)) != c.Talents)
            {
                error = "talents.json 条数与 manifest 不符";
                return false;
            }
        }
        catch (Exception ex)
        {
            error = "Codex JSON 不可读: " + ex.Message;
            return false;
        }
        return true;
    }

    // ---------------- 写 next ----------------

    /// <summary>
    /// 写临时目录 → 六份 JSON + manifest → 回读校验 → rename 成 next。
    /// 返回 null 表示成功；否则返回错误文本（临时目录已清理，next/current 都没动）。
    /// </summary>
    public string? WriteNext(CombatTables tables, DataManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(tables);
        ArgumentNullException.ThrowIfNull(manifest);

        lock (_gate)
        {
            string? temp = null;
            try
            {
                Directory.CreateDirectory(Root);
                temp = Path.Combine(Root, ".next-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(temp);

                CombatTableWriter.Write(tables, temp);

                manifest.SchemaVersion = DataManifest.CurrentSchemaVersion;
                if (string.IsNullOrWhiteSpace(manifest.GeneratedAt))
                    manifest.GeneratedAt = DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
                manifest.Counts = ManifestCounts.FromTables(tables);
                manifest.Files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var name in DataFileNames)
                    manifest.Files[name] = Sha256File(Path.Combine(temp, name));
                DataManifest.Write(temp, manifest);

                if (!VerifyDataDir(temp, manifest, out var verifyError))
                    throw new InvalidDataException(verifyError ?? "写后回读校验失败");

                if (Directory.Exists(NextDir))
                {
                    // 更新版本客户端写下的 next 不归本客户端管：保留，等用户升级。
                    var existing = DataManifest.TryRead(NextDir, out _);
                    if (existing is not null &&
                        existing.SchemaVersion != DataManifest.CurrentSchemaVersion)
                        throw new InvalidDataException("已有更新版本的数据待切换，保留不动");

                    if (QuarantineNext("被新的 next 替换") is null)
                        throw new IOException("旧 next 无法隔离，放弃本次写入");
                }

                Directory.Move(temp, NextDir);
                temp = null;
                return null;
            }
            catch (Exception ex)
            {
                return ex.Message;
            }
            finally
            {
                if (temp is not null) TryDelete(temp);
            }
        }
    }

    /// <summary>把坏 next 挪到 `next.bad-时间戳`，保留现场但不参与加载。</summary>
    public string? QuarantineNext(string reason) => QuarantineDirectory(NextDir, "next.bad-", reason);

    private string? QuarantineDirectory(string source, string prefix, string reason)
    {
        lock (_gate)
        {
            if (!Directory.Exists(source)) return null;
            try
            {
                var stamp = DateTime.UtcNow.ToString("yyyyMMddHHmmssfff", CultureInfo.InvariantCulture);
                var target = Path.Combine(Root, prefix + stamp);
                for (var i = 1; Directory.Exists(target); i++)
                    target = Path.Combine(Root, prefix + stamp + "-" + i.ToString(CultureInfo.InvariantCulture));
                Directory.Move(source, target);
                try
                {
                    File.AppendAllText(Path.Combine(target, "quarantine.txt"),
                        DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture) + " " + reason + Environment.NewLine);
                }
                catch { /* 现场备注写不进去不影响隔离 */ }
                return target;
            }
            catch
            {
                return null;
            }
        }
    }

    // ---------------- 启动切换 ----------------

    /// <summary>
    /// 启动器在加载资料前调用：next 完整 → current 变 prev（清旧 prev）→ next 变 current。
    /// 任何一步失败都把 prev 还原回来；坏 next 隔离，current 保持原样。
    /// </summary>
    public PromoteResult PromoteIfReady()
    {
        lock (_gate)
        {
            try
            {
                return PromoteCore();
            }
            catch (Exception ex)
            {
                return new PromoteResult(PromoteOutcome.Rejected, "切换失败: " + ex.Message);
            }
        }
    }

    private PromoteResult PromoteCore()
    {
        if (!Directory.Exists(NextDir))
            return new PromoteResult(PromoteOutcome.None, "没有待切换数据");

        var nextManifest = DataManifest.TryRead(NextDir, out var readError);
        if (nextManifest is null)
        {
            var reason = readError ?? "next 缺少 manifest.json";
            QuarantineNext(reason);
            return new PromoteResult(PromoteOutcome.Rejected, reason);
        }

        if (nextManifest.SchemaVersion != DataManifest.CurrentSchemaVersion)
            return new PromoteResult(PromoteOutcome.Blocked,
                $"数据版本 {nextManifest.SchemaVersion} 需要更新天机，保留旧数据", nextManifest);

        var currentManifest = DataManifest.TryRead(CurrentDir, out _);
        if (currentManifest is not null && currentManifest.SchemaVersion != DataManifest.CurrentSchemaVersion)
            return new PromoteResult(PromoteOutcome.Blocked,
                $"当前数据版本 {currentManifest.SchemaVersion} 需要更新天机，不切换", nextManifest);

        if (!VerifyDataDir(NextDir, nextManifest, out var error))
        {
            QuarantineNext(error ?? "next 校验失败");
            return new PromoteResult(PromoteOutcome.Rejected, error ?? "next 校验失败", nextManifest);
        }

        var hadCurrent = Directory.Exists(CurrentDir);
        var currentLoadable = hadCurrent && IsLoadableDataDir(CurrentDir);

        // 切换前的第二道安全阀：即使 next 自身完整，也不允许相对 current 掉量 >20%。
        var currentCounts = currentLoadable ? TryCountsForDirectory(CurrentDir) : null;
        var guard = DataUpdatePolicy.Check(nextManifest.Counts, currentCounts, nextManifest.Counts.Weathers);
        if (guard is not null)
        {
            QuarantineNext(guard);
            return new PromoteResult(PromoteOutcome.Rejected, guard, nextManifest);
        }

        if (hadCurrent)
        {
            if (currentLoadable)
            {
                TryDelete(PrevDir);
                Directory.Move(CurrentDir, PrevDir);
            }
            else
            {
                // 当前表本来就坏：隔离 current，保留现有的 prev 作为回退。
                if (QuarantineDirectory(CurrentDir, "current.bad-", "current 不可加载，切换时隔离") is null)
                    return new PromoteResult(PromoteOutcome.Rejected,
                        "current 不可加载且无法隔离，保留 next", nextManifest);
                hadCurrent = false;
            }
        }

        try
        {
            Directory.Move(NextDir, CurrentDir);
        }
        catch (Exception ex)
        {
            if (hadCurrent && !Directory.Exists(CurrentDir))
            {
                try { Directory.Move(PrevDir, CurrentDir); } catch { /* 尽力还原 */ }
            }
            return new PromoteResult(PromoteOutcome.RolledBack, "切换到 current 失败，已回滚: " + ex.Message, nextManifest);
        }

        var version = string.IsNullOrWhiteSpace(nextManifest.SourceVersion) ? "?" : nextManifest.SourceVersion;
        return new PromoteResult(PromoteOutcome.Promoted, $"已切换到新数据（版本 {version}）", nextManifest);
    }

    private static bool IsLoadableDataDir(string dir)
    {
        if (!IsDataDirComplete(dir, out _)) return false;
        try
        {
            var catalog = CombatCatalog.Load(dir);
            if (catalog.SkillCount == 0 || catalog.SpiritCount == 0) return false;
            return ValidateCodexFiles(dir, out _);
        }
        catch
        {
            return false;
        }
    }

    private static bool TryDelete(string dir)
    {
        try
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
