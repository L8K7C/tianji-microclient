namespace Tianji.Core.Behavior;

public readonly record struct CacheFile(string Path, long Bytes);

public sealed class CleanPlan
{
    public List<CacheFile> Files { get; } = new();
    public List<CacheFile> Protected { get; } = new();
    public long Bytes { get; private set; }
    public long ProtectedBytes { get; private set; }

    public void Add(CacheFile f)
    {
        if (CleanPolicy.IsProtected(f.Path)) { Protected.Add(f); ProtectedBytes += f.Bytes; }
        else { Files.Add(f); Bytes += f.Bytes; }
    }
}

public readonly record struct CleanReport(int Scanned, int Deleted, long Bytes, int Failed, int Protected, long ProtectedBytes);

/// <summary>
/// 删除资源（基础设置 → 其它操作）的纯策略：哪些能删、删多少、怎么描述。
/// 账号 / 卡密 / 证书 / 日志一律不碰。
/// </summary>
public static class CleanPolicy
{
    private static readonly string[] ProtectedExtensions = { ".config", ".key", ".cer", ".pfx", ".pem" };

    private static readonly string[] ProtectedNames = { "mxmicroclient.config", "tianji.config", "license.key" };

    public static bool IsProtected(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return true;
        var name = System.IO.Path.GetFileName(path).ToLowerInvariant();
        foreach (var n in ProtectedNames) if (name == n) return true;
        var ext = System.IO.Path.GetExtension(name);
        foreach (var e in ProtectedExtensions) if (ext == e) return true;
        // 日志目录整块跳过：删资源不该把排障线索一起删掉
        var dir = System.IO.Path.GetDirectoryName(path) ?? "";
        if (dir.EndsWith("logs", StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    public static CleanPlan Build(IEnumerable<CacheFile> candidates)
    {
        var plan = new CleanPlan();
        foreach (var f in candidates)
        {
            if (string.IsNullOrWhiteSpace(f.Path)) continue;
            plan.Add(f);
        }
        return plan;
    }

    public static string FormatBytes(long bytes)
    {
        if (bytes < 1024) return bytes + "B";
        if (bytes < 1024L * 1024) return (bytes / 1024.0).ToString("F1") + "KB";
        if (bytes < 1024L * 1024 * 1024) return (bytes / (1024.0 * 1024)).ToString("F1") + "MB";
        return (bytes / (1024.0 * 1024 * 1024)).ToString("F2") + "GB";
    }

    public static string Describe(CleanReport r)
    {
        var s = "资源清理完成：删除 " + r.Deleted + " 个文件 / " + FormatBytes(r.Bytes);
        if (r.Protected > 0) s += "（跳过 " + r.Protected + " 个受保护文件）";
        if (r.Failed > 0) s += "，" + r.Failed + " 个删除失败";
        if (r.Deleted == 0 && r.Failed == 0) s = "没有可清理的资源（账号与卡密不受影响）";
        return s;
    }
}

/// <summary>
/// 缓存目录布局（与 AppConfig.OwnDir 对齐，但不依赖它，方便单测）。
/// </summary>
public static class CacheLayout
{
    public static string Root => Tianji.Core.AppConfig.OwnDir;

    /// <summary>「删除资源」的作用范围：只清缓存，不清配置目录本身。</summary>
    public static IEnumerable<string> DefaultRoots()
    {
        yield return System.IO.Path.Combine(Root, "cache");
        yield return System.IO.Path.Combine(Root, "assets");
        yield return System.IO.Path.Combine(System.IO.Path.GetTempPath(), "tianji-cache");
        yield return System.IO.Path.Combine(System.IO.Path.GetTempPath(), "tianjicache");
    }
}

/// <summary>真正落盘的清理器：只读枚举 + 逐个删除，失败计入报告。</summary>
public static class AssetCleaner
{
    public static CleanReport Clean(IEnumerable<string> roots)
    {
        var candidates = new List<CacheFile>();
        int scanned = 0;
        foreach (var root in roots)
        {
            if (string.IsNullOrWhiteSpace(root) || !System.IO.Directory.Exists(root)) continue;
            IEnumerable<string> files;
            try { files = System.IO.Directory.EnumerateFiles(root, "*", System.IO.SearchOption.AllDirectories); }
            catch { continue; }
            foreach (var f in files)
            {
                scanned++;
                long size = 0;
                try { size = new System.IO.FileInfo(f).Length; } catch { }
                candidates.Add(new CacheFile(f, size));
            }
        }

        var plan = CleanPolicy.Build(candidates);
        int deleted = 0, failed = 0;
        long bytes = 0;
        foreach (var f in plan.Files)
        {
            try { System.IO.File.Delete(f.Path); deleted++; bytes += f.Bytes; }
            catch { failed++; }
        }
        return new CleanReport(scanned, deleted, bytes, failed, plan.Protected.Count, plan.ProtectedBytes);
    }

    public static CleanReport CleanDefault() => Clean(CacheLayout.DefaultRoots());
}
