using System.Globalization;
using System.Collections.Concurrent;
using System.Text.Json;
using Tianji.Core.Behavior;

namespace Tianji.Core.Replay;

internal readonly record struct ReplayAccount(uint Id, string? Nickname = null);

internal static class ReplayLibrary
{
    private static readonly EnumerationOptions Children = new() { AttributesToSkip = FileAttributes.ReparsePoint };
    private static readonly ConcurrentDictionary<(uint, string), DateTime> CheckedLegacyDays = new();
    private static readonly ConcurrentDictionary<string, (DateTime Written, long Length, ReplayAccount Owner)> RecordedOwners =
        new(StringComparer.OrdinalIgnoreCase);

    internal static string AccountDirectory(string root, uint account) => account == 0
        ? throw new ArgumentOutOfRangeException(nameof(account))
        : Path.Combine(root, "accounts", account.ToString(CultureInfo.InvariantCulture));

    /// <summary>录制开始时间（meta.at）；旧文件/导入文件缺字段时退回文件最后写入时间。</summary>
    internal static DateTime StartedAt(string file, DateTime? fallback = null)
    {
        try
        {
            using var reader = File.OpenText(file);
            if (reader.ReadLine() is { } first && first.Contains("\"t\":\"meta\"", StringComparison.Ordinal))
            {
                using var doc = JsonDocument.Parse(first);
                if (doc.RootElement.TryGetProperty("at", out var at) &&
                    DateTimeOffset.TryParse(at.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var start))
                    return start.LocalDateTime;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        return fallback ?? (File.Exists(file) ? File.GetLastWriteTime(file) : DateTime.MinValue);
    }

    internal static string BrowseDirectory(string root) =>
        Directory.Exists(Path.Combine(root, "accounts")) ? Path.Combine(root, "accounts") : root;

    internal static bool CanExportTo(string file, string extension, string otherLibrary)
    {
        if (!string.Equals(Path.GetExtension(file), extension, StringComparison.OrdinalIgnoreCase)) return false;
        string relative = Path.GetRelativePath(otherLibrary, file);
        return Path.IsPathRooted(relative) || relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    internal static IEnumerable<string> DateDirectories(string parent) =>
        Directory.Exists(parent) ? Directory.EnumerateDirectories(parent, "*", Children).Where(path =>
            DateOnly.TryParseExact(Path.GetFileName(path), "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)) : [];

    internal static IEnumerable<string> DayFiles(string root, DateTime day)
    {
        string date = day.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        string accounts = Path.Combine(root, "accounts");
        var parents = Directory.Exists(accounts) ? Directory.EnumerateDirectories(accounts, "*", Children) : Enumerable.Empty<string>();
        return parents.Prepend(root).Select(parent => Path.Combine(parent, date)).Where(Directory.Exists)
            .SelectMany(folder => Directory.EnumerateFiles(folder, "*.jsonl", Children));
    }

    internal static IEnumerable<FileInfo> Files(string root, uint account)
    {
        if (account == 0) yield break;
        string dir = AccountDirectory(root, account);
        if (!Directory.Exists(dir)) yield break;
        foreach (string folder in Directory.EnumerateDirectories(dir, "*", Children))
            foreach (var file in new DirectoryInfo(folder).EnumerateFiles("*.jsonl", Children))
                yield return file;
    }

    // 历史补传只按真实对战类型和对手判断；目录所属账号与开战帧账号不一致也允许，
    // 常见于换号、共号、代练后旧回放仍留在上一个账号目录。
    internal static bool ShareableOpening(uint owner, uint recorded, byte type, uint rival) =>
        owner != 0 && recorded != 0 && rival != owner &&
        RecordPolicy.PvpKindOf(type) != RecordPolicy.PvpKind.Unknown && RecordPolicy.IsPlayer(type, rival);

    internal static uint RecordedOwnerId(string path)
    {
        try { return RecordedOwner(new FileInfo(path)).Id; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { return 0; }
    }

    // 启动器没有登录账号，只列本机录制目录。账号目录不读文件内容，旧日期目录才需要读开战归属。
    internal static uint[] HistoryOwners(string root, CancellationToken ct)
    {
        var ids = new HashSet<uint>();
        if (!Directory.Exists(root) || IsLink(root)) return [];
        var parent = Path.Combine(root, "accounts");
        if (Directory.Exists(parent) && !IsLink(parent))
            foreach (var dir in Directory.EnumerateDirectories(parent, "*", Children))
            {
                ct.ThrowIfCancellationRequested();
                var name = Path.GetFileName(dir);
                if (uint.TryParse(name, NumberStyles.None, CultureInfo.InvariantCulture, out var id) &&
                    id != 0 && name == id.ToString(CultureInfo.InvariantCulture) &&
                    DateDirectories(dir).Any(day => Directory.EnumerateFiles(day, "*.jsonl", Children).Any()))
                    ids.Add(id);
            }
        foreach (var day in DateDirectories(root))
        foreach (var file in new DirectoryInfo(day).EnumerateFiles("*.jsonl", Children))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                if (file.Length is <= 0 or > 16 * 1024 * 1024) continue;
                uint id = RecordedOwner(file).Id;
                if (id != 0) ids.Add(id);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { }
        }
        return ids.OrderBy(id => id).ToArray();
    }

    private static bool IsLink(string path) => (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;

    // 一次只遍历已选择账号的日期目录。早期版本直接按日期存放，按开战帧归属。
    internal static IEnumerable<(uint Owner, string Path)> HistoryForUpload(string root, HashSet<uint> selected,
        string? active, DateTime now, CancellationToken ct, Action<uint, string>? settling = null)
    {
        if (selected.Count == 0 || !Directory.Exists(root) || IsLink(root)) yield break;
        var parent = Path.Combine(root, "accounts");
        foreach (uint account in selected.Where(x => x != 0).Append(0u))
        {
            ct.ThrowIfCancellationRequested();
            string dir = account == 0 ? root : AccountDirectory(root, account);
            if (!Directory.Exists(dir) || account != 0 && (IsLink(parent) || IsLink(dir))) continue;
            foreach (string day in DateDirectories(dir))
            foreach (var file in new DirectoryInfo(day).EnumerateFiles("*.jsonl", Children))
            {
                ct.ThrowIfCancellationRequested();
                uint owner;
                try
                {
                    if (file.Length is <= 0 or > 16 * 1024 * 1024 ||
                        StringComparer.OrdinalIgnoreCase.Equals(file.FullName, active)) continue;
                    owner = account == 0 ? RecordedOwner(file).Id : account;
                    if (owner == 0 || !selected.Contains(owner)) continue;
                    if (!Settled(file, active, now))
                    {
                        settling?.Invoke(owner, file.FullName);
                        continue;
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { continue; }
                yield return (owner, file.FullName);
            }
        }
    }

    internal static bool BelongsTo(string root, uint account, string file) => account != 0 &&
        string.Equals(Path.GetDirectoryName(Path.GetDirectoryName(Path.GetFullPath(file))),
            Path.GetFullPath(AccountDirectory(root, account)), StringComparison.OrdinalIgnoreCase);

    // 浏览只读。按账号存放的导入录像归导入者；旧日期目录则按每份录像的开战记录认领。
    internal static (ReplayAccount[] Accounts, List<FileInfo> Files) Browse(string root, uint login, uint viewed, string? activeFile, DateTime now)
    {
        if (login == 0 || viewed == 0) return ([], []);
        var archives = new Dictionary<uint, List<FileInfo>> { [login] = [] };
        string parent = Path.Combine(root, "accounts");
        if (Directory.Exists(parent))
        {
            foreach (string dir in Directory.EnumerateDirectories(parent, "*", Children))
            {
                string name = Path.GetFileName(dir);
                if (!uint.TryParse(name, NumberStyles.None, CultureInfo.InvariantCulture, out uint id)
                    || id == 0 || name != id.ToString(CultureInfo.InvariantCulture)) continue;
                var files = Files(root, id).ToList();
                if (files.Count > 0) archives[id] = files;
            }
        }
        foreach (string day in DateDirectories(root))
            foreach (var file in new DirectoryInfo(day).EnumerateFiles("*.jsonl", Children))
            {
                try
                {
                    if (!Settled(file, activeFile, now)) continue;
                    uint id = RecordedOwner(file).Id;
                    if (id == 0) continue;
                    if (!archives.TryGetValue(id, out var files)) archives[id] = files = [];
                    files.Add(file);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        var accounts = archives.Keys.OrderBy(id => id != login).ThenBy(id => id)
            .Select(id => new ReplayAccount(id, FindNickname(id, archives[id]))).ToArray();
        return (accounts, archives.GetValueOrDefault(viewed) ?? []);
    }

    private static string? FindNickname(uint id, List<FileInfo> files)
    {
        // 自己录的优先，其次才看导入的；导入别人录像不能借用别人的名字。
        foreach (var file in files.OrderBy(f => string.Equals(f.Directory?.Name, "imported", StringComparison.OrdinalIgnoreCase))
                     .ThenByDescending(f => f.LastWriteTimeUtc).ThenByDescending(f => f.Name, StringComparer.Ordinal))
        {
            try
            {
                var owner = RecordedOwner(file);
                if (owner.Id == id && owner.Nickname is not null) return owner.Nickname;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return null;
    }

    private static bool Settled(FileInfo file, string? activeFile, DateTime now) =>
        !StringComparer.OrdinalIgnoreCase.Equals(file.FullName, activeFile) && now - file.LastWriteTime >= TimeSpan.FromMinutes(3);

    internal static bool DeleteRecording(string root, uint account, string path, string? activeFile, DateTime now)
    {
        var file = new FileInfo(path);
        if (account == 0 || !file.Extension.Equals(".jsonl", StringComparison.OrdinalIgnoreCase)
            || StringComparer.OrdinalIgnoreCase.Equals(file.FullName, activeFile)) return false;
        bool archived = BelongsTo(root, account, file.FullName);
        if (!archived && !(file.Directory?.Parent is { } parent && RecordingStorage.SameFolder(parent.FullName, root)
            && DateOnly.TryParseExact(file.Directory.Name, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)
            && Settled(file, activeFile, now))) return false;

        using var handle = RecordingMigration.OpenForRemoval(file.FullName);
        using var stream = new FileStream(handle, FileAccess.Read);
        if (!archived)
        {
            using var reader = new StreamReader(stream, leaveOpen: true);
            if (LadderHistory.RecordedOwner(reader).Id != account) return false;
        }
        RecordingMigration.MarkForRemoval(handle);
        RecordedOwners.TryRemove(file.FullName, out _);
        return true;
    }

    private static ReplayAccount RecordedOwner(FileInfo file)
    {
        var written = file.LastWriteTimeUtc;
        long length = file.Length;
        if (RecordedOwners.TryGetValue(file.FullName, out var cached) && cached.Written == written && cached.Length == length)
            return cached.Owner;
        var owner = LadderHistory.RecordedOwner(file.FullName);
        RecordedOwners[file.FullName] = (written, length, owner);
        return owner;
    }

    internal static string Import(string root, uint account, string source)
    {
        string dir = Path.Combine(AccountDirectory(root, account), "imported");
        if (BelongsTo(root, account, source)) return source;
        Directory.CreateDirectory(dir);
        string staging = Path.Combine(dir, Guid.NewGuid().ToString("N") + ".part");
        try
        {
            File.Copy(source, staging);
            if (ReplayPlan.Load(staging).FirstStart() < 0)
                throw new InvalidDataException("没有有效的开战帧");
            return MoveInto(staging, dir, Path.GetFileName(source));
        }
        finally { File.Delete(staging); }
    }

    private static string MoveInto(string source, string dir, string name)
    {
        string destination = Path.Combine(dir, name);
        try { File.Move(source, destination); }
        catch (IOException) when (File.Exists(destination))
        {
            destination = Path.Combine(dir, Path.GetFileNameWithoutExtension(name) + "-" + Guid.NewGuid().ToString("N") + ".jsonl");
            File.Move(source, destination);
        }
        return destination;
    }

    // 旧版仅按日期存档。只归档开战记录都属于当前账号的文件，旧公共 imported 没有导入者身份。
    internal static void AdoptLegacy(string root, uint account, string? activeFile, DateTime now)
    {
        if (account == 0) return;
        foreach (string folder in DateDirectories(root))
        {
            var key = (account, folder);
            DateTime stamp = Directory.GetLastWriteTimeUtc(folder);
            if (CheckedLegacyDays.TryGetValue(key, out var checkedStamp) && checkedStamp == stamp) continue;
            bool settled = true;
            foreach (var file in new DirectoryInfo(folder).EnumerateFiles("*.jsonl", Children))
            {
                try
                {
                    if (!Settled(file, activeFile, now))
                    { settled = false; continue; }
                    if (RecordedOwner(file).Id != account) continue;
                    string dir = Path.Combine(AccountDirectory(root, account), Path.GetFileName(folder));
                    Directory.CreateDirectory(dir);
                    MoveInto(file.FullName, dir, file.Name);
                    RecordedOwners.TryRemove(file.FullName, out _);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { settled = false; }
            }
            if (settled) CheckedLegacyDays[key] = stamp;
        }
    }
}
