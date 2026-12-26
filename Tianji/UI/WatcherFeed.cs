using System.Collections.Concurrent;
using System.Drawing;
using System.Text.Json;
using Tianji.Core;
using Tianji.Core.Diag;

namespace Tianji.UI;

internal sealed class WatcherState
{
    public string Weather = "";
    public string Crit = "";
    public string Rival = "";
    public List<CardVm> Cards = new();
}

/// <summary>
/// 计数助手数据源：监听 %APPDATA%\Tianji\watcher.json。
/// 文件缺失表示空态。读到半截或被占用时保留上一份成功读取的数据。
/// </summary>
internal sealed class WatcherFeed : IDisposable
{
    private readonly string _file;
    private FileSystemWatcher? _fsw;

    // 文件变化和头像就绪均可能触发读取。单槽区分“没有更新”和“文件删除”。
    private sealed record Update(WatcherState? State);
    private readonly object _readGate = new();
    private Update? _pending;
    private volatile bool _disposed;
    public event Action? Changed;
    public bool HasPending => Volatile.Read(ref _pending) is not null;

    public bool TryTake(out WatcherState? state)
    {
        var update = Interlocked.Exchange(ref _pending, null);
        state = update?.State;
        return update is not null;
    }

    public WatcherFeed(string? file = null) =>
        _file = file ?? Path.Combine(AppConfig.OwnDir, "watcher.json");

    public void Start()
    {
        try
        {
            var dir = Path.GetDirectoryName(_file)!;
            Directory.CreateDirectory(dir);
            _fsw = new FileSystemWatcher(dir, Path.GetFileName(_file))
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName
            };
            _fsw.Changed += (_, _) => Reload();
            _fsw.Created += (_, _) => Reload();
            _fsw.Renamed += (_, _) => Reload();
            _fsw.Deleted += (_, _) => Reload();
            _fsw.EnableRaisingEvents = true;
        }
        catch { }
        Reload();
    }

    private void Reload() => ReloadFrom(() => File.ReadAllText(_file));

    private void ReloadFrom(Func<string> read)
    {
        // 在读之前串行化，避免慢的旧读取覆盖新结果。UI 取数不等文件锁。
        lock (_readGate)
        {
            if (_disposed) return;
            string? json;
            try { json = read(); }
            catch (FileNotFoundException) { json = null; }
            catch (DirectoryNotFoundException) { json = null; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return; }

            WatcherState? state = null;
            if (json is not null)
            {
                try
                {
                    using var doc = JsonDocument.Parse(json);
                    state = Parse(doc.RootElement);
                }
                catch (Exception ex) when (ex is JsonException or InvalidOperationException or IOException or UnauthorizedAccessException)
                {
                    return;
                }
            }
            Interlocked.Exchange(ref _pending, new Update(state));
            if (_disposed) { Interlocked.Exchange(ref _pending, null); return; }
        }
        Changed?.Invoke();
    }

    private WatcherState Parse(JsonElement root)
    {
        var st = new WatcherState
        {
            Weather = Str(root, "weather"),
            Crit = Str(root, "crit"),
            Rival = Str(root, "rival"),
        };
        if (!root.TryGetProperty("cards", out var cards) || cards.ValueKind != JsonValueKind.Array) return st;

        foreach (var c in cards.EnumerateArray())
        {
            if (st.Cards.Count >= 6) break;
            var vm = new CardVm
            {
                Title = TitleOf(Str(c, "gender"), Str(c, "nature"), Str(c, "name")),
                Hp = Int(c, "hp").ToString(),
            };
            int max = Int(c, "maxHp");
            vm.Pct = max > 0 ? (int)Math.Round(100.0 * Int(c, "hp") / max) : 0;

            var skills = StrArray(c, "skills");
            var pp = IntArray(c, "pp");
            var red = BoolArray(c, "ppRed");
            for (int i = 0; i < 4; i++)
            {
                vm.Skill[i] = i < skills.Count ? skills[i] : "";
                vm.Pp[i] = i < pp.Count ? pp[i].ToString() : "";
                vm.PpRed[i] = i < red.Count && red[i];
            }

            int id = Int(c, "id");
            var iconSrc = GameData.Current?.Spirit((uint)id)?.IconSrc;
            vm.Icon = id > 0 ? IconStore.TryGet(id, iconSrc, Reload) : null;
            int skin = Int(c, "skinNumber");
            if (id > 0 && skin is > 0 and <= ushort.MaxValue)
                vm.BattleSkinIconFile = IconStore.RequestBattleSkinIcon((uint)id, (ushort)skin, Reload);
            st.Cards.Add(vm);
        }
        return st;
    }

    private static string TitleOf(string gender, string nature, string name)
    {
        if (string.IsNullOrEmpty(gender) && string.IsNullOrEmpty(nature)) return name;
        return (gender + "  [" + nature + "]  " + name).Trim();
    }

    private static string Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    private static int Int(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i) ? i : 0;

    private static List<string> StrArray(JsonElement e, string name)
    {
        var list = new List<string>();
        if (e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array)
            foreach (var x in v.EnumerateArray()) list.Add(x.ValueKind == JsonValueKind.String ? x.GetString() ?? "" : "");
        return list;
    }

    private static List<int> IntArray(JsonElement e, string name)
    {
        var list = new List<int>();
        if (e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array)
            foreach (var x in v.EnumerateArray()) list.Add(x.ValueKind == JsonValueKind.Number && x.TryGetInt32(out var i) ? i : 0);
        return list;
    }

    private static List<bool> BoolArray(JsonElement e, string name)
    {
        var list = new List<bool>();
        if (e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array)
            foreach (var x in v.EnumerateArray()) list.Add(x.ValueKind == JsonValueKind.True);
        return list;
    }

    public void Dispose()
    {
        _disposed = true;
        Changed = null;
        Interlocked.Exchange(ref _pending, null);
        try { _fsw?.Dispose(); } catch { }
        _fsw = null;
    }
}

/// <summary>宠物头像：https://res.17roco.qq.com/res/combat/icons/{id}-.png，本地缓存到配置目录。</summary>
internal static class IconStore
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(12) };
    private static readonly ConcurrentDictionary<string, string> Resolved = new(StringComparer.OrdinalIgnoreCase);
    private static readonly object DownloadGate = new();
    private static readonly Dictionary<string, HashSet<Action>> Pending = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, long> SkinRetryAfter = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, byte> FailedReported = new(StringComparer.OrdinalIgnoreCase);
    private static readonly object DirGate = new();
    private static string? _dir;

    /// <summary>
    /// AppData 不可写（受限/沙箱进程）时，退回临时目录或程序目录，并把已有缓存复制过去，
    /// 否则新宠头像永远下载不下来。
    /// </summary>
    public static string Dir
    {
        get
        {
            if (_dir is { } ready) return ready;
            lock (DirGate) return _dir ??= ResolveDir();
        }
    }

    private static string ResolveDir()
    {
        var primary = Path.Combine(AppConfig.OwnDir, "icons");
        if (CanWriteDirectory(primary)) return primary;
        foreach (var candidate in new[]
        {
            Path.Combine(Path.GetTempPath(), "tianji-icons"),
            Path.Combine(AppContext.BaseDirectory, "icons"),
        })
        {
            if (!CanWriteDirectory(candidate)) continue;
            SeedFrom(primary, candidate);
            try
            {
                ClientDiagnostics.Record("icon_cache_fallback", ClientDiagnostics.Fields(
                    ("fallback", true), ("candidate", candidate == Path.Combine(Path.GetTempPath(), "tianji-icons") ? "temp" : "app")));
            }
            catch { }
            return candidate;
        }
        return primary;
    }

    private static bool CanWriteDirectory(string directory)
    {
        try
        {
            Directory.CreateDirectory(directory);
            var probe = Path.Combine(directory, ".write-" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                using (new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose)) { }
            }
            finally { try { if (File.Exists(probe)) File.Delete(probe); } catch { } }
            return true;
        }
        catch { return false; }
    }

    private static void SeedFrom(string source, string target)
    {
        try
        {
            if (!Directory.Exists(source)) return;
            foreach (var sub in new[] { source, Path.Combine(source, "release-20261213") })
            {
                if (!Directory.Exists(sub)) continue;
                var relative = Path.GetRelativePath(source, sub);
                var destination = relative == "." ? target : Path.Combine(target, relative);
                Directory.CreateDirectory(destination);
                foreach (var file in Directory.EnumerateFiles(sub, "*.png"))
                {
                    var copy = Path.Combine(destination, Path.GetFileName(file));
                    if (!File.Exists(copy)) File.Copy(file, copy);
                }
            }
        }
        catch { }
    }

    internal static void RefreshCachedPortraits()
    {
        if (GameData.IconEpochUtc == default) return;
        _ = Task.Run(async () =>
        {
            try
            {
                // 仅更新已经用过的头像，按新宠优先串行执行。与战斗请求共用待办，避免重复下载。
                if (GameData.Current is not { } catalog) return;
                foreach (var pet in catalog.AllSpirits.OrderByDescending(p => p.Id))
                {
                    string file = FileName((int)pet.Id, pet.IconSrc);
                    string path = CachePath(file);
                    if (!File.Exists(path) || Fresh(path)) continue;
                    lock (DownloadGate)
                    {
                        if (Resolved.ContainsKey(file) || Pending.ContainsKey(file)) continue;
                        Pending.Add(file, new HashSet<Action>());
                    }
                    await ResolveAsync(file, checkLocalCache: true, skin: false);
                    await Task.Delay(100);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            { /* 个别目录不可用时，仍可在卡片显示时按需加载。 */ }
        });
    }

    public static string RequestBattleIcon(int id, string? iconSrc, Action onReady)
    {
        string file = FileName(id, iconSrc);
        if (!Resolved.ContainsKey(file))
            QueueResolve(file, onReady, checkLocalCache: true);
        return file;
    }

    public static string? GetReady(string file) => Resolved.TryGetValue(file, out var path) ? path : null;

    public static string? RequestBattleSkinIcon(uint species, ushort skinNumber, Action onReady)
    {
        if (skinNumber == 0 || species == 0) return null;
        // 与游戏 readSpiritSkin / CombatResModule 的头像资源编号相同。
        string file = FormattableString.Invariant($"{100000L + species * 10L + skinNumber - 1}-.png");
        if (!Resolved.ContainsKey(file))
            QueueResolve(file, onReady, checkLocalCache: true, skin: true);
        return file;
    }

    public static string? TryGet(int id, string? iconSrc, Action onReady, bool fetch = true)
    {
        try
        {
            string file = FileName(id, iconSrc);
            if (Resolved.TryGetValue(file, out var cached)) return cached;
            string path = CachePath(file);
            lock (DownloadGate)
            {
                if (Resolved.TryGetValue(file, out cached)) return cached;
                if (Pending.TryGetValue(file, out var waiting))
                {
                    if (fetch) waiting.Add(onReady);
                    return null;
                }
            }
            // 本地头像可能需要冷盘访问。即使同步调用者也不能在公共锁内验图。
            if (CanDecode(path) && Fresh(path)) return Resolved.GetOrAdd(file, path);
            if (fetch) QueueResolve(file, onReady, checkLocalCache: false);
            return GetReady(file);
        }
        catch { return null; }
    }

    // 这两个文件在正式上线前后同名换图。保留文件名供头像布局和诊断使用。
    private static bool HasReleasePortrait(string file) => file is "3447-.png" or "3448-.png";
    private static bool Fresh(string path) => File.GetLastWriteTimeUtc(path) >= GameData.IconEpochUtc;
    private static string CachePath(string file) => HasReleasePortrait(file)
        ? Path.Combine(Dir, "release-20261213", file) : Path.Combine(Dir, file);

    private static string FileName(int id, string? iconSrc)
    {
        // 同一只宠的不同形态 id 可能共用一张官方头像（如 2392/10008）。
        var file = string.IsNullOrWhiteSpace(iconSrc) ? id.ToString("D3") + "-.png" : Path.GetFileName(iconSrc);
        return file.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ? file : file + ".png";
    }

    private static void QueueResolve(string file, Action onReady, bool checkLocalCache, bool skin = false)
    {
        lock (DownloadGate)
        {
            if (Resolved.ContainsKey(file)) return;
            if (Pending.TryGetValue(file, out var waiting))
            {
                waiting.Add(onReady);
                return;
            }
            if (skin && SkinRetryAfter.TryGetValue(file, out long retry))
            {
                if (Environment.TickCount64 < retry) return;
                SkinRetryAfter.Remove(file);
            }
            Pending.Add(file, new HashSet<Action> { onReady });
        }
        _ = Task.Run(() => ResolveAsync(file, checkLocalCache, skin));
    }

    private static async Task ResolveAsync(string file, bool checkLocalCache, bool skin)
    {
        string? temp = null;
        HashSet<Action>? callbacks;
        try
        {
            string path = CachePath(file);
            if (!Resolved.ContainsKey(file) && (!checkLocalCache || !Fresh(path) || !CanDecode(path)))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                using var portrait = HasReleasePortrait(file)
                    ? typeof(IconStore).Assembly.GetManifestResourceStream("Tianji.Combat.Portraits." + file)
                    : null;
                byte[] bytes;
                if (portrait is not null)
                {
                    using var buffer = new MemoryStream();
                    await portrait.CopyToAsync(buffer);
                    bytes = buffer.ToArray();
                }
                else
                    bytes = await Http.GetByteArrayAsync("https://res.17roco.qq.com/res/combat/icons/" + Uri.EscapeDataString(file));
                using (var stream = new MemoryStream(bytes))
                    ValidateImage(stream);
                temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                await File.WriteAllBytesAsync(temp, bytes);
                File.Move(temp, path, overwrite: true);
            }
            Resolved[file] = path;
        }
        catch (Exception ex)
        {
            // CDN 暂不可用时保留能正常解码的旧图，不修改其时间，下次启动重试。
            string fallback = CachePath(file);
            if (CanDecode(fallback)) Resolved[file] = fallback;
            // 皮肤资源暂缺时卡片继续用原头像，避免每次刷新都重新下载。
            if (skin) lock (DownloadGate) SkinRetryAfter[file] = Environment.TickCount64 + 60_000;
            if (FailedReported.TryAdd(file, 0))
            {
                try { ClientDiagnostics.Record("icon_resolve_failed", ClientDiagnostics.Fields(("file", file), ("error", ex.GetType().Name))); }
                catch { }
            }
        }
        finally
        {
            if (temp is not null) try { File.Delete(temp); } catch { }
            lock (DownloadGate) Pending.Remove(file, out callbacks);
        }
        if (Resolved.ContainsKey(file) && callbacks is not null)
            foreach (var callback in callbacks) try { callback(); } catch { }
    }

    private static bool CanDecode(string file)
    {
        if (!File.Exists(file)) return false;
        try
        {
            using var stream = File.OpenRead(file);
            ValidateImage(stream);
            return true;
        }
        catch { return false; }
    }

    private static void ValidateImage(Stream stream)
    {
        using var image = Image.FromStream(stream, useEmbeddedColorManagement: false, validateImageData: true);
    }

    public static string? TryGet(int id, Action onReady) => TryGet(id, null, onReady);
}
