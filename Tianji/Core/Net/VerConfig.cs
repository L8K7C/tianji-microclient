using System.IO.Compression;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using Tianji.Core.Data.Update;

namespace Tianji.Core.Net;

/// <summary>
/// ver.config（zip 里的 ver.xml）：客户端给每个资源拼 ?fileVersion=202011231232_311878 用。
/// 前缀是客户端构建戳（实测固定 202011231232，跨会话不变），不是 ver.xml 的 from；
/// 后缀来自 &lt;file path version&gt;。前缀会从代理看到的真实请求里自学习，改版也能跟上。
/// 走 DoH 直连真实 CDN（hosts 被改成 127.0.0.1 时也能取到）。
/// </summary>
public static class VerConfig
{
    private const string Host = "https://res.17roco.qq.com";
    private static readonly SemaphoreSlim Gate = new(1, 1);
    // 场景资源可并行查版本，刷新时一次发布填好的表，已发布的字典只读。
    private static volatile Dictionary<string, int> Versions = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Regex FileTagRe = new("<file\\b[^>]*>", RegexOptions.Compiled);
    private static readonly Regex PathAttrRe = new("path=\"([^\"]+)\"", RegexOptions.Compiled);
    private static readonly Regex VerAttrRe = new("version=\"(\\d+)\"", RegexOptions.Compiled);
    private static readonly Regex StampRe = new("fileVersion=(\\d{12})(?:_|&|$)", RegexOptions.Compiled);
    private const string DefaultStamp = "202011231232";   // 客户端构建戳（所有真实请求一致）
    private static readonly Lazy<HttpClient> Http = new(() =>
        new HttpClient(AngelUpdateClient.CreateDirectHandler()) { Timeout = TimeSpan.FromSeconds(25) });

    private static string _stamp = DefaultStamp;
    private static long _fetchedAt;

    public static bool Ready => Versions.Count > 0;
    public static string Stamp => _stamp;
    // Flash DEFINE.setVersionXML直接从ver.xml的from计算，不使用代理自学习构建戳。
    public static string SourceStamp { get; private set; } = "";

    /// <summary>拉取并解析 ver.config；10 分钟内复用内存里的结果。</summary>
    public static async Task<bool> EnsureAsync(CancellationToken ct = default)
    {
        if (Ready && Environment.TickCount64 - _fetchedAt < 10 * 60_000) return true;
        await Gate.WaitAsync(ct);
        try
        {
            if (Ready && Environment.TickCount64 - _fetchedAt < 10 * 60_000) return true;

            var url = Host + "/ver.config?fileVersion=0." + Random.Shared.Next(100000, 999999);
            var zipBytes = await Http.Value.GetByteArrayAsync(url, ct);
            using var zip = new ZipArchive(new MemoryStream(zipBytes), ZipArchiveMode.Read);
            var entry = zip.Entries.FirstOrDefault(e => e.Name.EndsWith(".xml", StringComparison.OrdinalIgnoreCase));
            if (entry is null) { Log("ver.config 里没有 xml"); return false; }

            using var reader = new StreamReader(entry.Open(), Encoding.UTF8);
            var xml = await reader.ReadToEndAsync(ct);
            var from = Regex.Match(xml, @"<[^!?][^>]*\bfrom=[""']([^""']+)[""']");
            string sourceStamp = Regex.Replace(from.Success ? from.Groups[1].Value : "", @"\D", "");
            if (!Regex.IsMatch(sourceStamp, @"^[0-9]{1,20}$")) return false;

            var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (Match tag in FileTagRe.Matches(xml))
            {
                var path = PathAttrRe.Match(tag.Value);
                var ver = VerAttrRe.Match(tag.Value);
                if (!path.Success || !ver.Success) continue;
                if (int.TryParse(ver.Groups[1].Value, out var v)) map[path.Groups[1].Value] = v;
            }
            if (map.Count == 0) { Log("ver.xml 没有 file 条目"); return false; }

            SourceStamp = sourceStamp;
            _fetchedAt = Environment.TickCount64;
            Versions = map;
            Log($"ver.config ok entries={Versions.Count} stamp={_stamp}");
            return true;
        }
        catch (Exception ex)
        {
            Log("ver.config fail " + ex.Message);
            return false;
        }
        finally { Gate.Release(); }
    }

    /// <summary>ver.config 里全部资源路径（形如 res/combat/spirits/3432-.swf）。</summary>
    public static IReadOnlyList<string> AllPaths => Versions.Keys.ToList();

    public static int VersionOf(string path) =>
        Versions.TryGetValue(path.TrimStart('/'), out var v) ? v : 0;

    /// <summary>拼查询串：有版本号 → ?fileVersion=stamp_ver，没有 → ?fileVersion=stamp。</summary>
    public static string Query(string path)
    {
        var v = VersionOf(path);
        return v > 0 ? $"?fileVersion={_stamp}_{v}" : $"?fileVersion={_stamp}";
    }

    public static string Url(string path) => Host + "/" + path.TrimStart('/') + Query(path);

    /// <summary>显式给定查询串（规则里带了 ?fileVersion=... 时用，不再自动补版本戳）。</summary>
    public static string UrlWithQuery(string path, string query) => Host + "/" + path.TrimStart('/') + query;

    public static async Task<byte[]?> GetAsync(string path, CancellationToken ct = default)
    {
        // 屏蔽原资源必须发生在HTTP之前；不能先下载再丢弃。
        try
        {
            var bytes = await Http.Value.GetByteArrayAsync(Url(path), ct);
            // 直连 handler 关了自动解压，个别响应可能是 gzip：按魔数兜底解掉再写缓存
            if (bytes.Length > 2 && bytes[0] == 0x1F && bytes[1] == 0x8B)
            {
                using var gz = new System.IO.Compression.GZipStream(new MemoryStream(bytes), System.IO.Compression.CompressionMode.Decompress);
                using var outMs = new MemoryStream();
                await gz.CopyToAsync(outMs, ct);
                return outMs.ToArray();
            }
            return bytes;
        }
        catch (Exception ex) { Log("GET fail " + path + " " + ex.Message); return null; }
    }

    /// <summary>从真实请求的 query（?fileVersion=202011231232_311878）里学构建戳。</summary>
    public static void LearnStamp(string? query)
    {
        if (string.IsNullOrEmpty(query) || query.IndexOf("fileVersion=", StringComparison.Ordinal) < 0) return;
        var m = StampRe.Match(query);
        if (!m.Success) return;
        var stamp = m.Groups[1].Value;
        if (stamp == _stamp) return;
        Log($"stamp {_stamp} -> {stamp}");
        _stamp = stamp;
    }

    private static void Log(string line)
    {
        try
        {
            File.AppendAllText(Path.Combine(Path.GetTempPath(), "tianji_cache.log"),
                $"{DateTime.Now:HH:mm:ss.fff} ver: {line}{Environment.NewLine}");
        }
        catch { }
    }
}
