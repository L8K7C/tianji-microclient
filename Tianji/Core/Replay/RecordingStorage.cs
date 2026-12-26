using System.Globalization;
using System.Text.Json;

namespace Tianji.Core.Replay;

[System.Reflection.Obfuscation(Exclude = true, ApplyToMembers = true)]
internal sealed record RecordingStorage(string VideoDirectory, string ReplayDirectory, decimal VideoLimitGb)
{
    internal static RecordingStorage Default => new(Path.Combine(AppConfig.OwnDir, "videos"), Path.Combine(AppConfig.OwnDir, "replays"), 10m);
    internal const decimal MinGb = 0.1m, MaxGb = 1_000_000m;
    internal long LimitBytes => (long)(VideoLimitGb * 1024 * 1024 * 1024);
    public string? PreviousVideoDirectory { get; init; }
    public string? PreviousReplayDirectory { get; init; }
    internal const string SettingsMutex = @"Local\Tianji.RecordingStorage.Settings";
    internal const string TrimMutex = @"Local\Tianji.RecordingStorage.Trim";

    // 多开共用一份设置。录制线程只读内存，其他窗口在后台更新目录。
    private static class Shared
    {
        internal static readonly string FileName = Path.Combine(AppConfig.OwnDir, "recording-storage.json");
        internal static readonly object Gate = new();
        internal static RecordingStorage Value = Default;
        private static DateTime _lastRead;
        internal static readonly System.Threading.Timer Poll;
        static Shared()
        {
            Refresh();
            Poll = new(_ => Refresh(), null, 5000, 5000);
        }
        private static void Refresh()
        {
            lock (Gate)
            {
                try
                {
                    DateTime written = File.GetLastWriteTimeUtc(FileName);
                    if (written == _lastRead) return;
                    Volatile.Write(ref Value, ReadFile(FileName));
                    _lastRead = written;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException) { }
            }
        }
    }

    internal static RecordingStorage Current => Volatile.Read(ref Shared.Value);

    private static RecordingStorage ReadFile(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return (JsonSerializer.Deserialize<RecordingStorage>(stream) ?? throw new JsonException()).Checked();
        }
        catch (FileNotFoundException) { return Default; }
        catch (DirectoryNotFoundException) { return Default; }
    }

    internal RecordingStorage Checked()
    {
        if (VideoLimitGb < MinGb || VideoLimitGb > MaxGb) throw new ArgumentException("请填写有效的录屏上限。");
        if (!Path.IsPathFullyQualified(VideoDirectory) || !Path.IsPathFullyQualified(ReplayDirectory))
            throw new ArgumentException("请选择完整的文件夹路径。");
        var video = Path.TrimEndingDirectorySeparator(Path.GetFullPath(VideoDirectory));
        var replay = Path.TrimEndingDirectorySeparator(Path.GetFullPath(ReplayDirectory));
        if (ContainsFolder(video, replay) || ContainsFolder(replay, video))
            throw new ArgumentException("录屏和游戏回放要分别存放，两个文件夹不能相同或互相包含。");
        return this with { VideoDirectory = video, ReplayDirectory = replay };
    }

    internal static bool ContainsFolder(string parent, string path)
    {
        string relative = Path.GetRelativePath(parent, path);
        return !Path.IsPathRooted(relative) && relative != ".." && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    internal static string PickFolder(string selected, bool video)
    {
        var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(selected));
        string leaf = video ? "天机录屏" : "天机回放";
        string original = video ? Default.VideoDirectory : Default.ReplayDirectory;
        return SameFolder(path, original) || Path.GetFileName(path) == leaf ? path : Path.Combine(path, leaf);
    }

    internal static bool SameFolder(string a, string b) => StringComparer.OrdinalIgnoreCase.Equals(a, b);

    internal static RecordingStorage Save(RecordingStorage before, RecordingStorage chosen, bool requireUnchanged = false)
    {
        using var mutex = new Mutex(false, SettingsMutex);
        try { if (!mutex.WaitOne(3000)) throw new IOException("其他窗口正在保存，请再点一次保存。"); }
        catch (AbandonedMutexException) { }
        try
        {
            lock (Shared.Gate)
            {
                var latest = ReadFile(Shared.FileName);
                if (requireUnchanged && before != latest) throw new IOException("存储设置已在其他窗口修改，请重新打开确认迁移位置。");
                var next = new RecordingStorage(SameFolder(before.VideoDirectory, chosen.VideoDirectory) ? latest.VideoDirectory : chosen.VideoDirectory,
                    SameFolder(before.ReplayDirectory, chosen.ReplayDirectory) ? latest.ReplayDirectory : chosen.ReplayDirectory,
                    before.VideoLimitGb == chosen.VideoLimitGb ? latest.VideoLimitGb : chosen.VideoLimitGb).Checked();
                next = next with
                {
                    PreviousVideoDirectory = SameFolder(latest.VideoDirectory, next.VideoDirectory) ? latest.PreviousVideoDirectory : latest.VideoDirectory,
                    PreviousReplayDirectory = SameFolder(latest.ReplayDirectory, next.ReplayDirectory) ? latest.PreviousReplayDirectory : latest.ReplayDirectory
                };
                if (!SameFolder(latest.VideoDirectory, next.VideoDirectory)) CheckWritable(next.VideoDirectory);
                if (!SameFolder(latest.ReplayDirectory, next.ReplayDirectory)) CheckWritable(next.ReplayDirectory);
                Directory.CreateDirectory(AppConfig.OwnDir);
                string temp = Shared.FileName + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    File.WriteAllText(temp, JsonSerializer.Serialize(next));
                    File.Move(temp, Shared.FileName, true);
                }
                finally { File.Delete(temp); }
                Volatile.Write(ref Shared.Value, next);
                return next;
            }
        }
        finally { mutex.ReleaseMutex(); }
    }

    private static void CheckWritable(string directory)
    {
        Directory.CreateDirectory(directory);
        using var probe = new FileStream(Path.Combine(directory, Guid.NewGuid().ToString("N") + ".tmp"),
            FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
        probe.WriteByte(0);
    }

    internal static string VideoName(string kind, DateTime now) =>
        $"天机{kind}_{now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture)}_{Guid.NewGuid():N}.mp4";

    internal static bool IsAutomaticVideo(FileInfo file, bool allowLegacy)
    {
        if ((file.Attributes & FileAttributes.ReparsePoint) != 0) return false;
        string[] parts = Path.GetFileNameWithoutExtension(file.Name).Split('_');
        return (parts.Length is 3 or 4) && (parts[0] is "天机天梯" or "天机对战" or "天机回放")
            && DateTime.TryParseExact(parts[1] + "_" + parts[2], "yyyyMMdd_HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)
            && (parts.Length == 3 ? allowLegacy : Guid.TryParseExact(parts[3], "N", out _));
    }

    // 只清理已关闭的自动录屏。独占打开和删除是同一次操作，另一个窗口仍在写时会跳过。
    internal static void TrimVideos(string directory, long limit)
    {
        if (!Directory.Exists(directory)) return;
        using var mutex = new Mutex(false, TrimMutex);
        try { if (!mutex.WaitOne(5000)) return; }
        catch (AbandonedMutexException) { }
        try
        {
            bool legacy = SameFolder(directory, Default.VideoDirectory);
            var options = new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint };
            var videos = new DirectoryInfo(directory).EnumerateFiles("*.mp4", options).Where(f => IsAutomaticVideo(f, legacy))
                .OrderBy(f => f.LastWriteTimeUtc).ThenBy(f => f.Name, StringComparer.Ordinal).ToList();
            long total = videos.Sum(f => f.Length);
            foreach (var file in videos)
            {
                if (total <= limit) break;
                try
                {
                    using (new FileStream(file.FullName, FileMode.Open, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose)) { }
                    total -= file.Length;
                }
                catch (FileNotFoundException) { total -= file.Length; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        finally { mutex.ReleaseMutex(); }
    }
}
