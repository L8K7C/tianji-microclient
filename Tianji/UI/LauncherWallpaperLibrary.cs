using System.Security;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Tianji.UI;

internal sealed record LauncherWallpaperEntry(string Title, string Kind, string? Preview, string? Video,
    string? SourcePreview = null, string? SourceVideo = null)
{
    public override string ToString() => $"{Title}  [{Kind}]";
}

internal static class LauncherWallpaperLibrary
{
    private const int MaxSelectionBytes = 64 * 1024;

    public static LauncherWallpaperEntry? ReadSelection(string path)
    {
        if (!File.Exists(path)) return null;
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        if (file.Length > MaxSelectionBytes) return null;
        using var doc = JsonDocument.Parse(file);
        var selection = doc.RootElement;
        if (selection.ValueKind != JsonValueKind.Object) return null;
        // 兼容已发加密包写出的旧字段。旧混淆名可能随版本变化，唯一的本地媒体路径才可恢复。
        string? preview = ReadString(selection, "Preview") ?? ReadString(selection, "bUhNbMCPbg");
        string? video = ReadString(selection, "Video") ?? ReadString(selection, "VaqNF5WJ1r");
        if (!selection.TryGetProperty("Version", out _)
            && !selection.TryGetProperty("Preview", out _) && !selection.TryGetProperty("Video", out _))
        {
            var paths = selection.EnumerateObject().Where(p => p.Value.ValueKind == JsonValueKind.String)
                .Select(p => p.Value.GetString()!).Where(IsLocalPath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            var previews = paths.Where(p => IsImagePath(p)).ToArray();
            var videos = paths.Where(p => IsVideoPath(p)).ToArray();
            preview ??= previews.Length == 1 ? previews[0] : null;
            video ??= videos.Length == 1 ? videos[0] : null;
        }
        if (preview is null && video is null) return null;
        return new LauncherWallpaperEntry(ReadString(selection, "Title") ?? "Wallpaper Engine",
            ReadString(selection, "Kind") ?? (video is null ? "预览" : "视频"), preview, video,
            ReadString(selection, "SourcePreview"), ReadString(selection, "SourceVideo"));
    }

    public static void SaveSelection(string path, LauncherWallpaperEntry entry)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write))
            {
                using var json = new Utf8JsonWriter(file);
                json.WriteStartObject();
                json.WriteNumber("Version", 2);
                json.WriteString("Title", entry.Title);
                json.WriteString("Kind", entry.Kind);
                json.WriteString("Preview", entry.Preview);
                json.WriteString("Video", entry.Video);
                json.WriteString("SourcePreview", entry.SourcePreview);
                json.WriteString("SourceVideo", entry.SourceVideo);
                json.WriteEndObject();
                json.Flush();
                if (file.Length > MaxSelectionBytes) throw new InvalidDataException("壁纸设置过长。");
            }
            File.Move(temporary, path, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }

    private static bool IsImagePath(string path) =>
        new[] { ".jpg", ".jpeg", ".png", ".gif" }.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);
    private static bool IsVideoPath(string path) => string.Equals(Path.GetExtension(path), ".mp4", StringComparison.OrdinalIgnoreCase);
    private static string CacheDirectory(string selectionPath) => Path.Combine(Path.GetDirectoryName(Path.GetFullPath(selectionPath))!, "launcher-wallpaper-cache");

    public static LauncherWallpaperEntry ResolveSelection(LauncherWallpaperEntry entry) => entry with
    {
        Preview = Usable(entry.Preview, false) ? entry.Preview : Usable(entry.SourcePreview, false) ? entry.SourcePreview : entry.Preview,
        Video = Usable(entry.Video, true) ? entry.Video : Usable(entry.SourceVideo, true) ? entry.SourceVideo : entry.Video,
    };

    private static bool Usable(string? path, bool video) => !string.IsNullOrWhiteSpace(path) && IsLocalPath(path)
        && (video ? IsVideoPath(path) : IsImagePath(path)) && File.Exists(path);

    public static bool IsCachedSelection(string selectionPath, LauncherWallpaperEntry entry) =>
        (entry.Preview is not null || entry.Video is not null)
        && (entry.Preview is null || IsCacheFile(selectionPath, entry.Preview) && Usable(entry.Preview, false))
        && (entry.Video is null || IsCacheFile(selectionPath, entry.Video) && Usable(entry.Video, true));

    private static bool IsCacheFile(string selectionPath, string file)
    {
        if (!IsLocalPath(file)) return false;
        return string.Equals(Path.GetDirectoryName(Path.GetFullPath(file)), CacheDirectory(selectionPath), StringComparison.OrdinalIgnoreCase)
            && Regex.IsMatch(Path.GetFileName(file), @"\A[0-9a-f]{32}\.(?:png|jpe?g|gif|mp4)\z", RegexOptions.IgnoreCase);
    }

    /// <summary>先复制到独立文件，全部成功才原子提交选择；取消或磁盘错误不破坏旧配置。</summary>
    public static LauncherWallpaperEntry CacheSelection(string selectionPath, LauncherWallpaperEntry entry, CancellationToken cancellation = default)
    {
        entry = ResolveSelection(entry);
        string directory = CacheDirectory(selectionPath);
        Directory.CreateDirectory(directory);
        if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("壁纸缓存目录不可用。");
        var created = new List<string>();
        bool committed = false;
        string? Copy(string? source, bool video)
        {
            if (!Usable(source, video)) return null;
            cancellation.ThrowIfCancellationRequested();
            string destination = Path.Combine(directory, Guid.NewGuid().ToString("N") + Path.GetExtension(source!).ToLowerInvariant());
            using var input = new FileStream(source!, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            created.Add(destination);
            var buffer = new byte[128 * 1024];
            int count;
            while ((count = input.Read(buffer, 0, buffer.Length)) > 0)
            {
                cancellation.ThrowIfCancellationRequested();
                output.Write(buffer, 0, count);
            }
            return destination;
        }
        try
        {
            var cached = entry with { Preview = Copy(entry.Preview, false), Video = Copy(entry.Video, true),
                SourcePreview = entry.SourcePreview ?? entry.Preview, SourceVideo = entry.SourceVideo ?? entry.Video };
            if (cached.Preview is null && cached.Video is null) throw new FileNotFoundException("壁纸原文件已不存在，请重新选择一次。");
            // 不因暂时不可用而丢掉视频引用；下次还能从原位置恢复。
            if (entry.Video is not null && cached.Video is null) throw new FileNotFoundException("壁纸视频暂时无法读取，请确认文件所在磁盘可用。");
            cancellation.ThrowIfCancellationRequested();
            SaveSelection(selectionPath, cached);
            committed = true;
            return cached;
        }
        finally
        {
            if (!committed)
                foreach (string file in created) try { File.Delete(file); } catch (Exception ex) when (IsFileError(ex)) { }
        }
    }

    public static void DeleteCachedFiles(string selectionPath, LauncherWallpaperEntry? previous, LauncherWallpaperEntry? current = null)
    {
        if (previous is null) return;
        foreach (string? file in new[] { previous.Preview, previous.Video })
        {
            if (file is null || string.Equals(file, current?.Preview, StringComparison.OrdinalIgnoreCase)
                || string.Equals(file, current?.Video, StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                if (IsCacheFile(selectionPath, file) && File.Exists(file)
                    && (File.GetAttributes(CacheDirectory(selectionPath)) & FileAttributes.ReparsePoint) == 0)
                    File.Delete(file);
            }
            catch (Exception ex) when (IsFileError(ex)) { } // 解码器尚未释放时保留副本，不影响已提交选择。
        }
    }

    public static List<LauncherWallpaperEntry> ReadInstalled()
    {
        var roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        AddRoot(roots, ReadRegistry(RegistryHive.CurrentUser, RegistryView.Default, "SteamPath"));
        AddRoot(roots, ReadRegistry(RegistryHive.LocalMachine, RegistryView.Registry32, "InstallPath"));
        AddRoot(roots, ReadRegistry(RegistryHive.LocalMachine, RegistryView.Registry64, "InstallPath"));
        AddRoot(roots, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Steam"));
        foreach (string root in roots.ToArray())
        {
            try
            {
                string file = Path.Combine(root, "steamapps", "libraryfolders.vdf");
                if (!File.Exists(file) || new FileInfo(file).Length > 1024 * 1024) continue;
                foreach (Match match in Regex.Matches(File.ReadAllText(file), "\"path\"\\s+\"([^\"]+)\"", RegexOptions.IgnoreCase))
                    AddRoot(roots, match.Groups[1].Value.Replace(@"\\", @"\"));
            }
            catch (Exception ex) when (IsFileError(ex)) { }
        }

        var entries = new List<LauncherWallpaperEntry>();
        foreach (string root in roots)
        {
            var apps = Path.Combine(root, "steamapps");
            var projects = Path.Combine(apps, "common", "wallpaper_engine", "projects");
            AddProjects(Path.Combine(apps, "workshop", "content", "431960"), entries);
            AddProjects(Path.Combine(projects, "myprojects"), entries);
            AddProjects(Path.Combine(projects, "defaultprojects"), entries);
        }
        entries.Sort((a, b) => StringComparer.CurrentCultureIgnoreCase.Compare(a.Title, b.Title));
        return entries;
    }

    public static LauncherWallpaperEntry? ReadProject(string manifest)
    {
        try
        {
            if (!IsLocalPath(manifest)) return null;
            string directory = Path.GetDirectoryName(Path.GetFullPath(manifest))!;
            if (((File.GetAttributes(directory) | File.GetAttributes(manifest)) & FileAttributes.ReparsePoint) != 0)
                return null;
            using var file = File.OpenRead(manifest);
            if (file.Length > 1024 * 1024) return null;
            using var doc = JsonDocument.Parse(file);
            var project = doc.RootElement;
            if (project.ValueKind != JsonValueKind.Object) return null;
            string? type = ReadString(project, "type")?.ToLowerInvariant();
            string? kind = type switch { "scene" => "场景预览", "web" => "网页预览", "video" => "视频", _ => null };
            if (kind is null) return null;
            string? preview = LocalFile(directory, ReadString(project, "preview"), ".jpg", ".jpeg", ".png", ".gif");
            string? video = type == "video" ? LocalFile(directory, ReadString(project, "file"), ".mp4") : null;
            if (preview is null && video is null) return null;
            string? title = ReadString(project, "title")?.Trim();
            return new LauncherWallpaperEntry(string.IsNullOrEmpty(title) ? Path.GetFileName(directory) : title, kind, preview, video);
        }
        catch (Exception ex) when (IsFileError(ex) || ex is JsonException) { return null; }
    }

    private static string? ReadString(JsonElement project, string key) =>
        project.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static string? LocalFile(string directory, string? relative, params string[] extensions)
    {
        if (string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative) || relative.Contains(':')
            || !extensions.Contains(Path.GetExtension(relative), StringComparer.OrdinalIgnoreCase)) return null;
        string path = Path.GetFullPath(relative, directory);
        string within = Path.GetRelativePath(directory, path);
        if (Path.IsPathRooted(within) || within == ".." || within.StartsWith(@"..\", StringComparison.Ordinal)
            || !File.Exists(path)) return null;
        for (string current = path; !string.Equals(current, directory, StringComparison.OrdinalIgnoreCase);
             current = Path.GetDirectoryName(current)!)
        {
            if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0) return null;
        }
        return path;
    }

    private static void AddProjects(string directory, List<LauncherWallpaperEntry> entries)
    {
        try
        {
            if (!Directory.Exists(directory)) return;
            foreach (string project in Directory.EnumerateDirectories(directory))
            {
                var entry = ReadProject(Path.Combine(project, "project.json"));
                if (entry is not null) entries.Add(entry);
            }
        }
        catch (Exception ex) when (IsFileError(ex)) { }
    }

    private static void AddRoot(HashSet<string> roots, string? path)
    {
        if (path is null || !IsLocalPath(path)) return;
        try { roots.Add(Path.TrimEndingDirectorySeparator(Path.GetFullPath(path))); }
        catch (Exception ex) when (IsFileError(ex)) { }
    }

    internal static bool IsLocalPath(string path) =>
        path.Length >= 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' && Path.IsPathFullyQualified(path);

    private static string? ReadRegistry(RegistryHive hive, RegistryView view, string name)
    {
        try
        {
            using var root = RegistryKey.OpenBaseKey(hive, view);
            using var steam = root.OpenSubKey(@"Software\Valve\Steam");
            return steam?.GetValue(name) as string;
        }
        catch (Exception ex) when (IsFileError(ex)) { return null; }
    }

    private static bool IsFileError(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or SecurityException;
}
