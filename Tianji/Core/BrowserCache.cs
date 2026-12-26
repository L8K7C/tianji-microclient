namespace Tianji.Core;

/// <summary>
/// 「清理缓存」只清浏览器缓存与历史，**不动登录态**：
/// cookie / 本地存储 / IndexedDB / Login Data 一律跳过，所以清完还是登录着的。
/// WebView2 的 user data 目录有两种布局：<c>...\WebView2\EBWebView\Default</c> 与 <c>...\WebView2\Default</c>，都探测。
/// </summary>
public static class BrowserCache
{
    /// <summary>可以安全删除的相对路径（目录或文件）。</summary>
    public static readonly string[] Targets =
    {
        "Cache",
        "Code Cache",
        "GPUCache",
        "ShaderCache",
        "GrShaderCache",
        "DawnCache",
        "DawnGraphiteCache",
        "DawnWebGPUCache",
        "Media Cache",
        "Service Worker/CacheStorage",
        "History",
        "History-journal",
        "Visited Links",
        "Top Sites",
        "Session Storage",
    };

    /// <summary>这些名字出现即跳过（登录态/账号数据）。</summary>
    private static readonly string[] Protected =
    {
        "cookies", "cookies-journal", "login data", "login data-journal",
        "local storage", "indexeddb", "web data", "preferences", "network",
    };

    public static bool IsProtected(string path)
    {
        var name = Path.GetFileName(path.TrimEnd('\\', '/')).ToLowerInvariant();
        foreach (var p in Protected) if (name == p) return true;
        return false;
    }

    /// <summary>列出本次会删的真实路径（只返回存在的）。</summary>
    public static List<string> Plan(string userDataDir)
    {
        var list = new List<string>();
        foreach (var profile in Profiles(userDataDir))
        foreach (var rel in Targets)
        {
            var full = Path.Combine(profile, rel.Replace('/', Path.DirectorySeparatorChar));
            if (IsProtected(full)) continue;
            if (Directory.Exists(full) || File.Exists(full)) list.Add(full);
        }
        return list;
    }

    private static IEnumerable<string> Profiles(string userDataDir)
    {
        yield return Path.Combine(userDataDir, "EBWebView", "Default");
        yield return Path.Combine(userDataDir, "Default");
        yield return userDataDir;   // 旧版直接把 profile 放在根上
    }

    /// <summary>真删；返回删掉的条数。被占用的路径跳过，不影响登录态。</summary>
    public static int Clear(string userDataDir, Action<string>? log = null)
    {
        int n = 0;
        foreach (var path in Plan(userDataDir))
        {
            try
            {
                if (Directory.Exists(path)) Directory.Delete(path, true);
                else if (File.Exists(path)) File.Delete(path);
                n++;
            }
            catch (Exception ex) { log?.Invoke(Path.GetFileName(path) + ": " + ex.Message); }
        }
        return n;
    }
}
