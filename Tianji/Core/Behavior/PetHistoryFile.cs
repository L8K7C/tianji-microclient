namespace Tianji.Core.Behavior;

/// <summary>技能和血脉历史共用文件读写，各自保留原来的 JSON 格式。只在 PetSkillCache 的后台任务调用。</summary>
internal static class PetHistoryFile
{
    internal static Dictionary<uint, ushort[]> Load(string path, Func<string> legacyPath,
        Func<string, Dictionary<uint, ushort[]>> parse)
    {
        // 仅文件确实缺失时导入。损坏、权限错误或竞争写入都交给缓存重试，不能当成空库保存。
        if (ReadIfPresent(path) is { } local) return parse(local);
        if (ReadIfPresent(legacyPath()) is not { } seed) return new();
        var imported = parse(seed);
        WriteAtomically(path, seed, overwrite: false);
        return imported;
    }

    private static string? ReadIfPresent(string path)
    {
        try { return File.ReadAllText(path); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    internal static void Save(string path, string text) => WriteAtomically(path, text, overwrite: true);

    private static void WriteAtomically(string path, string text, bool overwrite)
    {
        var dir = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(dir);
        string temporary = Path.Combine(dir, $".{Path.GetFileNameWithoutExtension(path)}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp");
        bool created = false;
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                using var writer = new StreamWriter(stream, new System.Text.UTF8Encoding(false), 1024, leaveOpen: true);
                writer.Write(text);
                writer.Flush();
                stream.Flush(flushToDisk: true);
            }
            // 同目录单次替换；失败保留原文件，不先截断当前库。
            File.Move(temporary, path, overwrite);
        }
        catch
        {
            if (created) { try { File.Delete(temporary); } catch { } }
            throw;
        }
    }
}
