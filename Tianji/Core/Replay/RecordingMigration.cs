using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;
using Tianji.Core.Behavior;

namespace Tianji.Core.Replay;

internal static class RecordingMigration
{
    internal sealed class Result
    {
        internal int Moved, Duplicates, Kept;
        internal long Bytes;
        internal bool Cancelled;
        private readonly List<string> _details = [];
        internal void Keep(string path, string reason)
        {
            Kept++;
            if (_details.Count < 5) _details.Add($"{Path.GetFileName(path)}：{reason}");
        }
        internal string Summary() => $"{(Cancelled ? "已停止迁移" : "迁移结束")}。搬好 {Moved} 份，核对并去重 {Duplicates} 份，旧位置共腾出 {Bytes / 1048576d:0.##} MB。"
            + (Kept == 0 ? "" : $"\n有 {Kept} 项留在原处，可再次迁移。\n" + string.Join("\n", _details));
    }

    internal static (string Video, string Replay) Sources(RecordingStorage before, RecordingStorage chosen) =>
        (RecordingStorage.SameFolder(before.VideoDirectory, chosen.VideoDirectory) ? before.PreviousVideoDirectory ?? RecordingStorage.Default.VideoDirectory : before.VideoDirectory,
         RecordingStorage.SameFolder(before.ReplayDirectory, chosen.ReplayDirectory) ? before.PreviousReplayDirectory ?? RecordingStorage.Default.ReplayDirectory : before.ReplayDirectory);

    internal static Result SaveAndMove(RecordingStorage before, RecordingStorage chosen, IProgress<string>? progress, CancellationToken token)
    {
        using var settings = Acquire(RecordingStorage.SettingsMutex, "其他窗口正在更改设置或迁移文件。");
        try
        {
            var roots = Sources(before, chosen);
            ValidateRoots(roots.Video, roots.Replay, chosen);
            var saved = RecordingStorage.Save(before, chosen, requireUnchanged: true);
            return Move(roots.Video, roots.Replay, saved, progress, token);
        }
        finally { settings.ReleaseMutex(); }
    }

    private static Mutex Acquire(string name, string busy)
    {
        var mutex = new Mutex(false, name);
        try { if (mutex.WaitOne(2000)) return mutex; }
        catch (AbandonedMutexException) { return mutex; }
        mutex.Dispose();
        throw new IOException(busy);
    }

    private static void ValidateRoots(string oldVideo, string oldReplay, RecordingStorage target)
    {
        target.Checked();
        string[] roots = [oldVideo, oldReplay, target.VideoDirectory, target.ReplayDirectory];
        for (int i = 0; i < roots.Length; i++)
        {
            string path = roots[i];
            string expected = i % 2 == 0 ? "天机录屏" : "天机回放";
            string original = i % 2 == 0 ? RecordingStorage.Default.VideoDirectory : RecordingStorage.Default.ReplayDirectory;
            if (!Path.IsPathFullyQualified(path) || (!RecordingStorage.SameFolder(path, original) && Path.GetFileName(path) != expected))
                throw new IOException("无法确认天机的存储目录：" + path);
            CheckLinks(path);
            for (int j = 0; j < i; j++)
            {
                if (i == j + 2 && RecordingStorage.SameFolder(path, roots[j])) continue;
                if (RecordingStorage.ContainsFolder(path, roots[j]) || RecordingStorage.ContainsFolder(roots[j], path))
                    throw new IOException("旧目录与新目录不能互相包含，请重新选择位置。");
            }
        }
        if (RecordingStorage.SameFolder(oldVideo, target.VideoDirectory) && RecordingStorage.SameFolder(oldReplay, target.ReplayDirectory))
            throw new IOException("请先为录屏或游戏回放选择一个新位置。");
    }

    private static void CheckLinks(string path)
    {
        for (string? part = Path.GetFullPath(path); part != null; part = Path.GetDirectoryName(part))
        {
            try { if ((File.GetAttributes(part) & FileAttributes.ReparsePoint) != 0) throw new IOException("目录或文件是链接，已跳过：" + part); }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
    }

    private sealed record Entry(FileInfo Source, string? Folder, bool LegacyDate = false);
    private static readonly EnumerationOptions Plain = new() { AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false };

    private static IEnumerable<Entry> Replays(string root, Result result)
    {
        foreach (var dir in new DirectoryInfo(root).EnumerateDirectories("*", Plain))
        {
            if (IsDate(dir.Name))
                foreach (var file in dir.EnumerateFiles("*.jsonl", Plain)) yield return new(file, dir.Name, true);
            if (dir.Name.Equals("imported", StringComparison.OrdinalIgnoreCase))
                foreach (var file in dir.EnumerateFiles("*.jsonl", Plain)) result.Keep(file.FullName, "旧公共导入缺少所属账号");
            if (!dir.Name.Equals("accounts", StringComparison.OrdinalIgnoreCase)) continue;
            foreach (var account in dir.EnumerateDirectories("*", Plain))
            {
                if (!uint.TryParse(account.Name, NumberStyles.None, CultureInfo.InvariantCulture, out uint id) || id == 0
                    || account.Name != id.ToString(CultureInfo.InvariantCulture)) continue;
                foreach (var day in account.EnumerateDirectories("*", Plain))
                {
                    if (!IsDate(day.Name) && !day.Name.Equals("imported", StringComparison.OrdinalIgnoreCase)) continue;
                    foreach (var file in day.EnumerateFiles("*.jsonl", Plain))
                        yield return new(file, Path.Combine("accounts", account.Name, day.Name));
                }
            }
        }
    }

    private static bool IsDate(string name) => DateOnly.TryParseExact(name, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _);

    internal static Result Move(string oldVideo, string oldReplay, RecordingStorage target, IProgress<string>? progress, CancellationToken token)
    {
        ValidateRoots(oldVideo, oldReplay, target);
        var result = new Result();
        var buffer = new byte[256 * 1024];
        try
        {
            Process(oldReplay, target.ReplayDirectory, false);
            Process(oldVideo, target.VideoDirectory, true);
        }
        catch (OperationCanceledException) { result.Cancelled = true; }
        return result;

        void Process(string source, string destination, bool video)
        {
            token.ThrowIfCancellationRequested();
            if (RecordingStorage.SameFolder(source, destination)) return;
            try
            {
                if (!Directory.Exists(source))
                {
                    if (!Directory.Exists(Path.GetPathRoot(source))) result.Keep(source, "旧盘暂不可用");
                    return;
                }
                using var trim = video ? Acquire(RecordingStorage.TrimMutex, "录屏正在清理，请稍后再迁移。") : null;
                try
                {
                    var entries = video ? new DirectoryInfo(source).EnumerateFiles("*.mp4", Plain)
                        .Where(f => RecordingStorage.IsAutomaticVideo(f, RecordingStorage.SameFolder(source, RecordingStorage.Default.VideoDirectory)))
                        .Select(f => new Entry(f, null)) : Replays(source, result);
                    long nextUpdate = 0;
                    foreach (var entry in entries)
                    {
                        token.ThrowIfCancellationRequested();
                        if (Environment.TickCount64 >= nextUpdate)
                        {
                            progress?.Report($"正在迁移 {entry.Source.Name}（已处理 {result.Moved + result.Duplicates} 份）");
                            nextUpdate = Environment.TickCount64 + 150;
                        }
                        try { MoveOne(entry, destination, target.LimitBytes, result, buffer, token); }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception)
                        { result.Keep(entry.Source.FullName, ex.Message); }
                    }
                }
                finally { trim?.ReleaseMutex(); }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { result.Keep(source, ex.Message); }
        }
    }

    private static void MoveOne(Entry entry, string root, long limit, Result result, byte[] buffer, CancellationToken token)
    {
        var file = entry.Source;
        // 在同一个句柄上读和标记删除。验证期间禁止写入、改名和替换源路径。
        using var handle = OpenForRemoval(file.FullName);
        using var input = new FileStream(handle, FileAccess.Read, 256 * 1024);
        bool video = entry.Folder is null;
        string dir = video ? root : Path.Combine(root, entry.Folder!);
        if (!video)
        {
            using var reader = new StreamReader(input, Encoding.UTF8, true, 4096, leaveOpen: true);
            if (!RecordPolicy.KeepRecordedFile(reader)) throw new IOException("未找到回放库可保留的开战记录");
            if (entry.LegacyDate)
            {
                reader.DiscardBufferedData();
                input.Position = 0;
                uint id = LadderHistory.RecordedOwner(reader, token).Id;
                if (id == 0) throw new IOException("旧回放缺少唯一的本方账号");
                dir = Path.Combine(ReplayLibrary.AccountDirectory(root, id), entry.Folder!);
            }
            input.Position = 0;
        }
        CheckLinks(dir);
        Directory.CreateDirectory(dir);
        byte[] hash = ReadHash(input, buffer, token);
        string fingerprint = Convert.ToHexString(hash).ToLowerInvariant();
        string alternate = video
            ? string.Join("_", Path.GetFileNameWithoutExtension(file.Name).Split('_').Take(3)) + "_" + fingerprint[..32] + ".mp4"
            : Path.GetFileNameWithoutExtension(file.Name) + "-" + fingerprint + ".jsonl";
        string path = Path.Combine(dir, video && !RecordingStorage.IsAutomaticVideo(file, false) ? alternate : file.Name);
        CheckLinks(path);
        if (File.Exists(path) && !SameContents(path, hash, input.Length, buffer, token)) path = Path.Combine(dir, alternate);
        CheckLinks(path);
        bool duplicate = File.Exists(path);
        if (!duplicate)
        {
            if (video) CheckCapacity(dir, limit, input.Length);
            // 同一份文件重试复用暂存名；意外退出的半份副本不会出现在回放列表。
            string stage = Path.Combine(dir, ".tianji-migrate-" + fingerprint + ".part");
            CheckLinks(stage);
            File.Delete(stage);
            try
            {
                using (var output = new FileStream(stage, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    input.Position = 0;
                    int count;
                    while ((count = input.Read(buffer)) > 0)
                    {
                        token.ThrowIfCancellationRequested();
                        output.Write(buffer, 0, count);
                    }
                    output.Flush(true);
                }
                if (!SameContents(stage, hash, input.Length, buffer, token)) throw new IOException("新盘副本校验失败，已保留原件");
                File.SetLastWriteTimeUtc(stage, file.LastWriteTimeUtc);
                File.Move(stage, path, overwrite: false);
            }
            finally { File.Delete(stage); }
        }
        // 新盘副本在旧盘原件释放之前也禁止删除或写入。
        using var verified = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (verified.Length != input.Length || !hash.AsSpan().SequenceEqual(ReadHash(verified, buffer, token)))
            throw new IOException("目标文件内容不同，已保留原件");
        if (video) CheckCapacity(dir, limit, 0);
        token.ThrowIfCancellationRequested();
        long length = input.Length;
        MarkForRemoval(handle);
        input.Dispose();
        handle.Dispose();
        result.Bytes += length;
        if (duplicate) result.Duplicates++; else result.Moved++;
    }

    private static void CheckCapacity(string directory, long limit, long incoming)
    {
        bool legacy = RecordingStorage.SameFolder(directory, RecordingStorage.Default.VideoDirectory);
        long used = new DirectoryInfo(directory).EnumerateFiles("*.mp4", Plain)
            .Where(f => RecordingStorage.IsAutomaticVideo(f, legacy)).Sum(f => f.Length);
        if (incoming > limit - used) throw new IOException("目标录屏会超过容量上限，可调高上限再迁移");
    }

    private static bool SameContents(string path, byte[] hash, long length, byte[] buffer, CancellationToken token)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return stream.Length == length && hash.AsSpan().SequenceEqual(ReadHash(stream, buffer, token));
    }

    private static byte[] ReadHash(Stream stream, byte[] buffer, CancellationToken token)
    {
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        int count;
        while ((count = stream.Read(buffer)) > 0)
        {
            token.ThrowIfCancellationRequested();
            digest.AppendData(buffer, 0, count);
        }
        return digest.GetHashAndReset();
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, uint sharing, IntPtr security, uint mode, uint flags, IntPtr template);
    internal static SafeFileHandle OpenForRemoval(string path)
    {
        CheckLinks(path);
        var handle = CreateFileW(path, 0x80010000 /* GENERIC_READ | DELETE */, 0, IntPtr.Zero, 3, 0x08200000, IntPtr.Zero);
        if (!handle.IsInvalid) return handle;
        var error = new Win32Exception(Marshal.GetLastWin32Error());
        handle.Dispose();
        throw error;
    }

    internal static void MarkForRemoval(SafeFileHandle handle)
    {
        byte delete = 1;
        if (!SetFileInformationByHandle(handle, 4 /* FileDispositionInfo */, ref delete, 1)) throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle file, int type, ref byte info, uint length);
}
